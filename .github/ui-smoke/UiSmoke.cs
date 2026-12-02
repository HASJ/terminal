// UiSmoke.cs: the UI smoke test of Windows Terminal dev builds.
//
// run-ui-smoke.ps1 compiles this file and the *Scenarios.cs files with
// Add-Type and calls UiSmoke.Runner.Run on a GitHub Actions runner (see
// .github/workflows/ui-smoke.yml). Never run it on a developer machine: it
// moves the mouse, types, changes the screen resolution and kills every
// WindowsTerminal.exe, OpenConsole.exe and probe.exe of the build under test.
//
// Every scenario launches the portable Terminal of the build artifact with a
// settings.json of its own, whose profiles run probe.exe (see probe.cs). It
// drives Terminal with real input (SendInput), reads its tabs and panes through
// UI Automation, and reads from the probe files what the apps in the panes
// received and whether they kept running.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace UiSmoke
{
    public struct Pt
    {
        public int X, Y;
        public Pt(int x, int y) { X = x; Y = y; }
        public Pt Offset(int dx, int dy) { return new Pt(X + dx, Y + dy); }
        public override string ToString() { return "(" + X + "," + Y + ")"; }
    }

    public struct Rc
    {
        public int X, Y, W, H;
        public Rc(int x, int y, int w, int h) { X = x; Y = y; W = w; H = h; }
        public int Right { get { return X + W; } }
        public int Bottom { get { return Y + H; } }
        public int CX { get { return X + W / 2; } }
        public int CY { get { return Y + H / 2; } }
        public bool IsEmpty { get { return W <= 0 || H <= 0; } }
        public Pt Center { get { return new Pt(CX, CY); } }
        public Pt At(double fx, double fy) { return new Pt(X + (int)Math.Round(W * fx), Y + (int)Math.Round(H * fy)); }
        public Rc Inset(double f)
        {
            var dx = (int)(W * f);
            var dy = (int)(H * f);
            return new Rc(X + dx, Y + dy, W - 2 * dx, H - 2 * dy);
        }
        public Rc LeftHalf { get { return new Rc(X, Y, W / 2, H); } }
        public Rc RightHalf { get { return new Rc(X + W / 2, Y, W - W / 2, H); } }
        public Rc TopHalf { get { return new Rc(X, Y, W, H / 2); } }
        public Rc BottomHalf { get { return new Rc(X, Y + H / 2, W, H - H / 2); } }
        public static Rc Union(IEnumerable<Rc> rects)
        {
            int l = int.MaxValue, t = int.MaxValue, r = int.MinValue, b = int.MinValue;
            foreach (var x in rects)
            {
                if (x.IsEmpty) continue;
                l = Math.Min(l, x.X); t = Math.Min(t, x.Y); r = Math.Max(r, x.Right); b = Math.Max(b, x.Bottom);
            }
            return l == int.MaxValue ? new Rc() : new Rc(l, t, r - l, b - t);
        }
        public static Rc From(System.Windows.Rect r)
        {
            if (r.IsEmpty || double.IsInfinity(r.Width) || double.IsInfinity(r.Height) || double.IsNaN(r.X)) return new Rc();
            return new Rc((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height));
        }
        public bool Same(Rc o, int tol)
        {
            return Math.Abs(X - o.X) <= tol && Math.Abs(Y - o.Y) <= tol && Math.Abs(W - o.W) <= tol && Math.Abs(H - o.H) <= tol;
        }
        public override string ToString() { return "(" + X + "," + Y + " " + W + "x" + H + ")"; }
    }

    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)] public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public InputUnion u; }
        [StructLayout(LayoutKind.Sequential)] public struct CURSORINFO { public int cbSize; public int flags; public IntPtr hCursor; public POINT pt; }
        [StructLayout(LayoutKind.Sequential)] public struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
        [StructLayout(LayoutKind.Sequential)] public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public int dmFields;
            public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
            public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }

        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool GetCursorInfo(ref CURSORINFO ci);
        [DllImport("user32.dll")] public static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr id);
        [DllImport("user32.dll")] public static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO info);
        [DllImport("user32.dll")] public static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr hIcon, int cx, int cy, int step, IntPtr brush, int flags);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(IntPtr hwnd, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr hwnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
        [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] public static extern uint MapVirtualKeyW(uint code, uint mapType);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern short VkKeyScanW(char ch);
        [DllImport("user32.dll")] public static extern bool PeekMessageW(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] public static extern bool SystemParametersInfoW(uint action, uint param, ref RECT r, uint winIni);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool EnumDisplaySettingsW(string device, int mode, ref DEVMODE dm);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int ChangeDisplaySettingsW(ref DEVMODE dm, uint flags);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] public static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder name, ref int size);
        [DllImport("advapi32.dll", SetLastError = true)] public static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)] public static extern bool GetTokenInformation(IntPtr token, int cls, out int value, int length, out int returned);
        [DllImport("advapi32.dll", SetLastError = true)] public static extern bool GetTokenInformation(IntPtr token, int cls, IntPtr buffer, int length, out int returned);
        [DllImport("advapi32.dll")] public static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
        [DllImport("advapi32.dll")] public static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);
        [DllImport("advapi32.dll", SetLastError = true)] public static extern bool CreateWellKnownSid(int type, IntPtr domain, byte[] sid, ref uint size);
        [DllImport("advapi32.dll", SetLastError = true)] public static extern bool CheckTokenMembership(IntPtr token, byte[] sid, out bool isMember);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr h);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool CreateRestrictedToken(IntPtr existing, uint flags, uint disableCount, SID_AND_ATTRIBUTES[] disable, uint deleteCount, IntPtr delete, uint restrictCount, IntPtr restrict, out IntPtr newToken);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetTokenInformation(IntPtr token, int cls, IntPtr info, int length);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool ConvertStringSidToSidW(string sid, out IntPtr psid);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool ConvertSidToStringSidW(IntPtr sid, out IntPtr str);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out IntPtr sd, out uint size);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetSecurityDescriptorDacl(IntPtr sd, out bool present, out IntPtr dacl, out bool defaulted);
        [DllImport("advapi32.dll")] static extern int GetLengthSid(IntPtr sid);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr h);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateProcessAsUserW(IntPtr token, string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateProcessWithTokenW(IntPtr token, uint logonFlags, string app, StringBuilder cmd, uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

        [StructLayout(LayoutKind.Sequential)]
        struct SID_AND_ATTRIBUTES
        {
            public IntPtr Sid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO
        {
            public int cb;
            public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        static BlockedException TokenError(string what)
        {
            return new BlockedException(what + " failed, error " + Marshal.GetLastWin32Error());
        }

        // Starts `commandLine` with this process's token made into a basic
        // user's: the Administrators group for deny only, no privileges but
        // the plain ones, medium integrity, and the user as the owner of what
        // the process creates. That is the token runas /trustlevel:0x20000 is
        // meant to give, which it does not on a runner with UAC off. Returns
        // the pid, and says how it started the process. (In run 46908069419
        // runas exited 0 and Terminal still ran elevated at high integrity.)
        public static int StartRestricted(string exe, string commandLine, string dir, out string how)
        {
            IntPtr token = IntPtr.Zero, restricted = IntPtr.Zero, admins = IntPtr.Zero, medium = IntPtr.Zero, sd = IntPtr.Zero, userText = IntPtr.Zero;
            IntPtr label = IntPtr.Zero, user = IntPtr.Zero, owner = IntPtr.Zero, dacl = IntPtr.Zero;
            try
            {
                // TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ADJUST_DEFAULT
                if (!OpenProcessToken(GetCurrentProcess(), 0x1 | 0x2 | 0x8 | 0x80, out token)) throw TokenError("OpenProcessToken");
                if (!ConvertStringSidToSidW("S-1-5-32-544", out admins)) throw TokenError("ConvertStringSidToSid(Administrators)");
                // DISABLE_MAX_PRIVILEGE | LUA_TOKEN
                if (!CreateRestrictedToken(token, 0x1 | 0x4, 1, new[] { new SID_AND_ATTRIBUTES { Sid = admins } }, 0, IntPtr.Zero, 0, IntPtr.Zero, out restricted)) throw TokenError("CreateRestrictedToken");

                // TokenIntegrityLevel: a TOKEN_MANDATORY_LABEL of medium, SE_GROUP_INTEGRITY.
                if (!ConvertStringSidToSidW("S-1-16-8192", out medium)) throw TokenError("ConvertStringSidToSid(medium)");
                var labelSize = 2 * IntPtr.Size + GetLengthSid(medium);
                label = Marshal.AllocHGlobal(labelSize);
                Marshal.WriteIntPtr(label, medium);
                Marshal.WriteInt32(label, IntPtr.Size, 0x20);
                if (!SetTokenInformation(restricted, 25, label, labelSize)) throw TokenError("SetTokenInformation(TokenIntegrityLevel)");

                // TokenOwner and TokenDefaultDacl: the user, since the
                // Administrators group can no longer own or open anything.
                user = Marshal.AllocHGlobal(256);
                int len;
                if (!GetTokenInformation(token, 1, user, 256, out len)) throw TokenError("GetTokenInformation(TokenUser)");
                var userSid = Marshal.ReadIntPtr(user);
                owner = Marshal.AllocHGlobal(IntPtr.Size);
                Marshal.WriteIntPtr(owner, userSid);
                if (!SetTokenInformation(restricted, 4, owner, IntPtr.Size)) throw TokenError("SetTokenInformation(TokenOwner)");
                if (!ConvertSidToStringSidW(userSid, out userText)) throw TokenError("ConvertSidToStringSid");
                uint sdSize;
                if (!ConvertStringSecurityDescriptorToSecurityDescriptorW("D:(A;;GA;;;" + Marshal.PtrToStringUni(userText) + ")(A;;GA;;;SY)", 1, out sd, out sdSize)) throw TokenError("ConvertStringSecurityDescriptorToSecurityDescriptor");
                bool present, defaulted;
                IntPtr acl;
                if (!GetSecurityDescriptorDacl(sd, out present, out acl, out defaulted)) throw TokenError("GetSecurityDescriptorDacl");
                dacl = Marshal.AllocHGlobal(IntPtr.Size);
                Marshal.WriteIntPtr(dacl, acl);
                if (!SetTokenInformation(restricted, 6, dacl, IntPtr.Size)) throw TokenError("SetTokenInformation(TokenDefaultDacl)");

                var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)) };
                PROCESS_INFORMATION pi;
                if (CreateProcessAsUserW(restricted, exe, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, dir, ref si, out pi))
                {
                    how = "CreateProcessAsUser with a restricted token";
                }
                else
                {
                    var asUser = Marshal.GetLastWin32Error();
                    if (!CreateProcessWithTokenW(restricted, 0, exe, new StringBuilder(commandLine), 0, IntPtr.Zero, dir, ref si, out pi))
                    {
                        throw new BlockedException("CreateProcessAsUser failed, error " + asUser + ", and CreateProcessWithToken, error " + Marshal.GetLastWin32Error());
                    }
                    how = "CreateProcessWithToken with a restricted token (CreateProcessAsUser failed, error " + asUser + ")";
                }
                CloseHandle(pi.hThread);
                CloseHandle(pi.hProcess);
                return pi.dwProcessId;
            }
            finally
            {
                foreach (var h in new[] { token, restricted })
                {
                    if (h != IntPtr.Zero) CloseHandle(h);
                }
                foreach (var p in new[] { admins, medium, sd, userText })
                {
                    if (p != IntPtr.Zero) LocalFree(p);
                }
                foreach (var p in new[] { label, user, owner, dacl })
                {
                    if (p != IntPtr.Zero) Marshal.FreeHGlobal(p);
                }
            }
        }

        public static bool IsTopmost(IntPtr hwnd)
        {
            // GWL_EXSTYLE, WS_EX_TOPMOST
            return (GetWindowLongPtr(hwnd, -20).ToInt64() & 0x8) != 0;
        }

        // The visible top-level windows of the class.
        public static List<IntPtr> TopWindows(string cls)
        {
            var list = new List<IntPtr>();
            EnumWindows((hwnd, l) =>
            {
                if (IsWindowVisible(hwnd) && ClassOf(hwnd) == cls) list.Add(hwnd);
                return true;
            }, IntPtr.Zero);
            return list;
        }

        // The top-level window under the point.
        public static IntPtr RootAt(Pt p)
        {
            // GA_ROOT
            return GetAncestor(WindowFromPoint(new POINT { X = p.X, Y = p.Y }), 2);
        }

        public sealed class TokenInfo
        {
            public bool Ok, Elevated;
            public int Type, Integrity;
            public string Text;
        }

        // The elevation and integrity level of another process.
        public static TokenInfo TokenOf(int pid)
        {
            var t = new TokenInfo();
            // PROCESS_QUERY_LIMITED_INFORMATION
            var h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero)
            {
                t.Text = "OpenProcess failed, error " + Marshal.GetLastWin32Error();
                return t;
            }
            try
            {
                IntPtr token;
                // TOKEN_QUERY
                if (!OpenProcessToken(h, 0x8, out token))
                {
                    t.Text = "OpenProcessToken failed, error " + Marshal.GetLastWin32Error();
                    return t;
                }
                try
                {
                    int elevated, len;
                    GetTokenInformation(token, 18, out t.Type, 4, out len);
                    GetTokenInformation(token, 20, out elevated, 4, out len);
                    t.Elevated = elevated != 0;
                    var buffer = Marshal.AllocHGlobal(256);
                    try
                    {
                        // TokenIntegrityLevel: a TOKEN_MANDATORY_LABEL, whose SID ends in the level.
                        if (GetTokenInformation(token, 25, buffer, 256, out len))
                        {
                            var sid = Marshal.ReadIntPtr(buffer);
                            var count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                            t.Integrity = Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buffer);
                    }
                    t.Ok = true;
                    t.Text = "elevation type " + t.Type + ", elevated " + t.Elevated + ", integrity level 0x" + t.Integrity.ToString("X4");
                    return t;
                }
                finally
                {
                    CloseHandle(token);
                }
            }
            finally
            {
                CloseHandle(h);
            }
        }

        public static string ClassOf(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            GetClassNameW(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string TitleOf(IntPtr hwnd)
        {
            var sb = new StringBuilder(512);
            GetWindowTextW(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public static Rc WindowRect(IntPtr hwnd)
        {
            RECT r;
            return GetWindowRect(hwnd, out r) ? new Rc(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : new Rc();
        }

        public static int PidOf(IntPtr hwnd)
        {
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            return (int)pid;
        }

        // The full path of the process's executable, or null.
        public static string ImageOf(int pid)
        {
            // PROCESS_QUERY_LIMITED_INFORMATION
            var h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                var size = sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
            }
            finally
            {
                CloseHandle(h);
            }
        }

        public static void PerMonitorAware()
        {
            // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2: every coordinate we
            // read or send is in physical pixels.
            SetThreadDpiAwarenessContext(new IntPtr(-4));
        }
    }

    public sealed class BlockedException : Exception
    {
        public BlockedException(string message) : base(message) { }
    }

    public static class Log
    {
        static readonly object Lock = new object();
        static StreamWriter _w;

        public static void Open(string path)
        {
            _w = new StreamWriter(path, true, new UTF8Encoding(false));
            _w.AutoFlush = true;
        }

        public static void W(string s)
        {
            var line = DateTime.UtcNow.ToString("HH:mm:ss.fff") + " " + s;
            lock (Lock)
            {
                if (_w != null) _w.WriteLine(line);
                Console.WriteLine(line);
            }
        }
    }

    public static class Text
    {
        // Shows control characters, so that "ESC[200~" and "<CR>" are visible.
        public static string Vis(string s)
        {
            if (s == null) return "(null)";
            var sb = new StringBuilder();
            foreach (var c in s)
            {
                if (c == '\x1b') sb.Append("<ESC>");
                else if (c == '\r') sb.Append("<CR>");
                else if (c == '\n') sb.Append("<LF>");
                else if (c == '\t') sb.Append("<TAB>");
                else if (c < ' ' || c == '\x7f') sb.Append("<" + ((int)c).ToString("X2") + ">");
                else sb.Append(c);
            }
            return sb.ToString();
        }

        public static string Json(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder("\"");
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ') sb.Append("\\u" + ((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        public static string Md(string s)
        {
            return (s ?? "").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
        }
    }

    // Global state of the run.
    public static class H
    {
        public static string Build, Exe, ProbeExe, OutDir, RunDir, ShotDir;
        public static Rc Work;
        public static int Dpi = 96;
        public static double Scale { get { return Dpi / 96.0; } }
        public static bool CanDragDrop = true;
        public static string EnvText = "";
        public static CancellationTokenSource Cts = new CancellationTokenSource();

        public static void Sleep(int ms)
        {
            if (Cts.Token.WaitHandle.WaitOne(Math.Max(0, ms)))
            {
                throw new OperationCanceledException("scenario cancelled");
            }
        }

        public static bool WaitUntil(Func<bool> condition, int timeoutMs, int pollMs = 150)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                bool ok;
                try { ok = condition(); }
                catch (ElementNotAvailableException) { ok = false; }
                catch (COMException) { ok = false; }
                if (ok) return true;
                if (sw.ElapsedMilliseconds >= timeoutMs) return false;
                Sleep(pollMs);
            }
        }

        public static int Dip(double v) { return (int)Math.Round(v * Scale); }

        // The visible windows of the build under test. The runner's own console
        // is hosted by the Windows Terminal of the OS, whose windows have the
        // same class, so the windows are told apart by their executable.
        public static List<IntPtr> TermWindows()
        {
            var list = new List<IntPtr>();
            var dir = Path.GetDirectoryName(Exe) + Path.DirectorySeparatorChar;
            var ours = new Dictionary<int, bool>();
            Native.EnumWindows((hwnd, l) =>
            {
                if (Native.IsWindowVisible(hwnd) && Native.ClassOf(hwnd) == "CASCADIA_HOSTING_WINDOW_CLASS")
                {
                    var pid = Native.PidOf(hwnd);
                    bool mine;
                    if (!ours.TryGetValue(pid, out mine))
                    {
                        var image = Native.ImageOf(pid);
                        mine = image != null && image.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
                        ours[pid] = mine;
                    }
                    var r = Native.WindowRect(hwnd);
                    if (mine && r.W > 100 && r.H > 100) list.Add(hwnd);
                }
                return true;
            }, IntPtr.Zero);
            return list;
        }

        // The visible Terminal windows of other executables, like the one
        // that hosts the runner's console.
        public static int ForeignTermWindows()
        {
            var n = 0;
            var dir = Path.GetDirectoryName(Exe) + Path.DirectorySeparatorChar;
            Native.EnumWindows((hwnd, l) =>
            {
                if (Native.IsWindowVisible(hwnd) && Native.ClassOf(hwnd) == "CASCADIA_HOSTING_WINDOW_CLASS")
                {
                    var image = Native.ImageOf(Native.PidOf(hwnd));
                    if (image == null || !image.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) n++;
                }
                return true;
            }, IntPtr.Zero);
            return n;
        }

        public static void KillAll()
        {
            var roots = new[] { Path.GetDirectoryName(Exe), Path.GetDirectoryName(ProbeExe) };
            for (var round = 0; round < 4; round++)
            {
                var any = false;
                foreach (var name in new[] { "WindowsTerminal", "OpenConsole", "probe" })
                {
                    foreach (var p in Process.GetProcessesByName(name))
                    {
                        string path = null;
                        try { path = p.MainModule.FileName; } catch { }
                        if (path == null || !roots.Any(r => path.StartsWith(r, StringComparison.OrdinalIgnoreCase))) continue;
                        any = true;
                        try { p.Kill(true); } catch { }
                    }
                }
                if (!any) return;
                Thread.Sleep(800);
            }
        }
    }

    public enum Btn { Left, Right }

    public sealed class Via
    {
        public Pt At;
        public int HoverMs;
        // Called after hovering, with the milliseconds since the pointer got there.
        public Action<long> Then;
        public Via(Pt at, int hoverMs, Action<long> then) { At = at; HoverMs = hoverMs; Then = then; }
    }

    public sealed class DragPlan
    {
        public Btn Button = Btn.Left;
        public List<Via> Via = new List<Via>();
        public int HoverMs = 400;
        public Action AtTarget;
        public bool Escape;
        public int SettleMs = 900;
    }

    public static class Input
    {
        const uint MOVE = 0x1, LEFTDOWN = 0x2, LEFTUP = 0x4, RIGHTDOWN = 0x8, RIGHTUP = 0x10, VIRTUALDESK = 0x4000, ABSOLUTE = 0x8000;
        const uint KEYUP = 0x2, EXTENDED = 0x1, UNICODE = 0x4;
        public const ushort VK_RETURN = 0x0D, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_ESCAPE = 0x1B;
        static readonly int Size = Marshal.SizeOf(typeof(Native.INPUT));
        static readonly HashSet<ushort> Extended = new HashSet<ushort> { 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x5C, 0x5D, 0x6F, 0x90, 0xA3, 0xA5 };
        static readonly HashSet<ushort> Down = new HashSet<ushort>();
        static bool _left, _right;

        static void Send(Native.INPUT input)
        {
            var sent = Native.SendInput(1, new[] { input }, Size);
            if (sent != 1) Log.W("SendInput failed, error " + Marshal.GetLastWin32Error());
        }

        static Native.INPUT Mouse(uint flags, int dx, int dy)
        {
            var i = new Native.INPUT { type = 0 };
            i.u.mi = new Native.MOUSEINPUT { dx = dx, dy = dy, dwFlags = flags };
            return i;
        }

        public static Pt Pos()
        {
            Native.POINT p;
            Native.GetCursorPos(out p);
            return new Pt(p.X, p.Y);
        }

        public static void MoveTo(int x, int y)
        {
            var vx = Native.GetSystemMetrics(76);
            var vy = Native.GetSystemMetrics(77);
            var vw = Math.Max(1, Native.GetSystemMetrics(78));
            var vh = Math.Max(1, Native.GetSystemMetrics(79));
            x = Math.Max(vx, Math.Min(vx + vw - 1, x));
            y = Math.Max(vy, Math.Min(vy + vh - 1, y));
            var nx = (int)Math.Round((x - vx + 0.5) * 65536.0 / vw);
            var ny = (int)Math.Round((y - vy + 0.5) * 65536.0 / vh);
            Send(Mouse(MOVE | ABSOLUTE | VIRTUALDESK, nx, ny));
            var p = Pos();
            if (Math.Abs(p.X - x) > 1 || Math.Abs(p.Y - y) > 1)
            {
                Native.SetCursorPos(x, y);
            }
        }

        public static void MoveTo(Pt p) { MoveTo(p.X, p.Y); }

        // Moves the pointer there in small steps, like a hand would.
        public static void Glide(Pt to, int step = 10, int delayMs = 12)
        {
            var from = Pos();
            double dx = to.X - from.X, dy = to.Y - from.Y;
            var n = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(dx * dx + dy * dy) / step));
            for (var i = 1; i <= n; i++)
            {
                MoveTo(from.X + (int)Math.Round(dx * i / n), from.Y + (int)Math.Round(dy * i / n));
                H.Sleep(delayMs);
            }
        }

        public static void Press(Btn b)
        {
            Send(Mouse(b == Btn.Left ? LEFTDOWN : RIGHTDOWN, 0, 0));
            if (b == Btn.Left) _left = true; else _right = true;
        }

        public static void Release(Btn b)
        {
            Send(Mouse(b == Btn.Left ? LEFTUP : RIGHTUP, 0, 0));
            if (b == Btn.Left) _left = false; else _right = false;
        }

        public static void Click(Pt p, Btn b = Btn.Left)
        {
            Glide(p);
            H.Sleep(100);
            Press(b);
            H.Sleep(70);
            Release(b);
            H.Sleep(200);
        }

        public static void Key(ushort vk, bool down)
        {
            var i = new Native.INPUT { type = 1 };
            i.u.ki = new Native.KEYBDINPUT
            {
                wVk = vk,
                wScan = (ushort)Native.MapVirtualKeyW(vk, 0),
                dwFlags = (down ? 0 : KEYUP) | (Extended.Contains(vk) ? EXTENDED : 0),
            };
            Send(i);
            if (down) Down.Add(vk); else Down.Remove(vk);
        }

        public static void Tap(ushort vk)
        {
            Key(vk, true);
            H.Sleep(40);
            Key(vk, false);
            H.Sleep(40);
        }

        static ushort Vk(string name)
        {
            switch (name)
            {
                case "enter": return VK_RETURN;
                case "esc": return VK_ESCAPE;
                case "tab": return 0x09;
                case "space": return 0x20;
                case "backspace": return 0x08;
                case "insert": return 0x2D;
                case "delete": return 0x2E;
                case "home": return 0x24;
                case "end": return 0x23;
                case "left": return 0x25;
                case "up": return 0x26;
                case "right": return 0x27;
                case "down": return 0x28;
                case ",": return 0xBC;
                case ".": return 0xBE;
            }
            if (name.Length == 1 && char.IsLetterOrDigit(name[0])) return (ushort)char.ToUpperInvariant(name[0]);
            if (name.Length > 1 && name[0] == 'f') return (ushort)(0x70 + int.Parse(name.Substring(1)) - 1);
            throw new ArgumentException("unknown key " + name);
        }

        // Presses a chord like "ctrl+shift+v".
        public static void Combo(string chord)
        {
            Log.W("keys " + chord);
            var parts = chord.ToLowerInvariant().Split('+');
            var mods = new List<ushort>();
            for (var i = 0; i < parts.Length - 1; i++)
            {
                switch (parts[i])
                {
                    case "ctrl": mods.Add(VK_CONTROL); break;
                    case "shift": mods.Add(VK_SHIFT); break;
                    case "alt": mods.Add(VK_MENU); break;
                    default: throw new ArgumentException("unknown modifier " + parts[i]);
                }
            }
            foreach (var m in mods) { Key(m, true); H.Sleep(30); }
            Tap(Vk(parts[parts.Length - 1]));
            for (var i = mods.Count - 1; i >= 0; i--) { Key(mods[i], false); H.Sleep(30); }
            H.Sleep(150);
        }

        public static void Type(string text)
        {
            Log.W("type " + Text.Vis(text));
            foreach (var ch in text)
            {
                if (ch == '\r' || ch == '\n')
                {
                    Tap(VK_RETURN);
                    continue;
                }
                var scan = Native.VkKeyScanW(ch);
                if (scan != -1 && (scan & 0xff) != 0xff && (scan & 0x600) == 0)
                {
                    var shift = (scan & 0x100) != 0;
                    if (shift) Key(VK_SHIFT, true);
                    Tap((ushort)(scan & 0xff));
                    if (shift) Key(VK_SHIFT, false);
                }
                else
                {
                    var i = new Native.INPUT { type = 1 };
                    i.u.ki = new Native.KEYBDINPUT { wScan = ch, dwFlags = UNICODE };
                    Send(i);
                    i.u.ki.dwFlags = UNICODE | KEYUP;
                    Send(i);
                }
                H.Sleep(25);
            }
        }

        // Lets go of every button and key we pressed, even after a failure.
        public static void ReleaseAll()
        {
            if (_left) Release(Btn.Left);
            if (_right) Release(Btn.Right);
            foreach (var vk in Down.ToList()) Key(vk, false);
            foreach (var vk in new[] { VK_SHIFT, VK_CONTROL, VK_MENU })
            {
                var i = new Native.INPUT { type = 1 };
                i.u.ki = new Native.KEYBDINPUT { wVk = vk, wScan = (ushort)Native.MapVirtualKeyW(vk, 0), dwFlags = KEYUP };
                Native.SendInput(1, new[] { i }, Size);
            }
        }

        static void Hover(Pt p, int ms)
        {
            var sw = Stopwatch.StartNew();
            var k = 0;
            while (sw.ElapsedMilliseconds < ms)
            {
                k++;
                var d = (k % 4) < 2 ? 2 : -2;
                MoveTo(k % 2 == 0 ? p.X + d : p.X, k % 2 == 1 ? p.Y + d : p.Y);
                H.Sleep(45);
            }
            MoveTo(p);
            H.Sleep(30);
        }

        // A drag the way a hand does it: press, nudge past the drag threshold,
        // wait for the drag to start, glide over, hover, release.
        public static void Drag(Pt from, Pt to, DragPlan plan)
        {
            plan = plan ?? new DragPlan();
            Log.W("drag " + plan.Button + " " + from + " -> " + string.Join(" -> ", plan.Via.Select(v => v.At.ToString())) + (plan.Via.Count > 0 ? " -> " : "") + to + (plan.Escape ? " (Esc)" : ""));
            Glide(from);
            H.Sleep(200);
            Press(plan.Button);
            try
            {
                H.Sleep(150);
                var first = plan.Via.Count > 0 ? plan.Via[0].At : to;
                double dx = first.X - from.X, dy = first.Y - from.Y;
                var len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1) { dx = 1; dy = 0; len = 1; }
                for (var i = 1; i <= 5; i++)
                {
                    MoveTo(from.X + (int)Math.Round(dx / len * 3 * i), from.Y + (int)Math.Round(dy / len * 3 * i));
                    H.Sleep(40);
                }
                H.Sleep(300);
                foreach (var v in plan.Via)
                {
                    Glide(v.At);
                    var arrived = Stopwatch.StartNew();
                    Hover(v.At, v.HoverMs);
                    if (v.Then != null) v.Then(arrived.ElapsedMilliseconds);
                }
                Glide(to);
                Hover(to, plan.HoverMs);
                if (plan.AtTarget != null) plan.AtTarget();
                if (plan.Escape)
                {
                    Tap(VK_ESCAPE);
                    H.Sleep(500);
                }
            }
            finally
            {
                Release(plan.Button);
            }
            H.Sleep(plan.SettleMs);
        }
    }

    public static class Cur
    {
        static readonly int[] Ids = { 32512, 32513, 32514, 32515, 32516, 32642, 32643, 32644, 32645, 32646, 32648, 32649, 32650, 32651 };
        static readonly string[] Names = { "ARROW", "IBEAM", "WAIT", "CROSS", "UPARROW", "SIZENWSE", "SIZENESW", "SIZEWE", "SIZENS", "SIZEALL", "NO", "HAND", "APPSTARTING", "HELP" };

        public static string Name()
        {
            var ci = new Native.CURSORINFO { cbSize = Marshal.SizeOf(typeof(Native.CURSORINFO)) };
            if (!Native.GetCursorInfo(ref ci)) return "error" + Marshal.GetLastWin32Error();
            if (ci.hCursor == IntPtr.Zero) return "none(flags=" + ci.flags + ")";
            for (var i = 0; i < Ids.Length; i++)
            {
                if (Native.LoadCursorW(IntPtr.Zero, new IntPtr(Ids[i])) == ci.hCursor) return Names[i];
            }
            return "0x" + ci.hCursor.ToInt64().ToString("X");
        }
    }

    public static class Shots
    {
        public static Bitmap Grab()
        {
            int vx = Native.GetSystemMetrics(76), vy = Native.GetSystemMetrics(77);
            int vw = Native.GetSystemMetrics(78), vh = Native.GetSystemMetrics(79);
            var bmp = new Bitmap(vw, vh, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(vx, vy, 0, 0, new Size(vw, vh), CopyPixelOperation.SourceCopy);
                var ci = new Native.CURSORINFO { cbSize = Marshal.SizeOf(typeof(Native.CURSORINFO)) };
                if (Native.GetCursorInfo(ref ci) && ci.hCursor != IntPtr.Zero)
                {
                    Native.ICONINFO info;
                    int hx = 0, hy = 0;
                    if (Native.GetIconInfo(ci.hCursor, out info))
                    {
                        hx = info.xHotspot; hy = info.yHotspot;
                        if (info.hbmMask != IntPtr.Zero) Native.DeleteObject(info.hbmMask);
                        if (info.hbmColor != IntPtr.Zero) Native.DeleteObject(info.hbmColor);
                    }
                    var hdc = g.GetHdc();
                    try { Native.DrawIconEx(hdc, ci.pt.X - vx - hx, ci.pt.Y - vy - hy, ci.hCursor, 0, 0, 0, IntPtr.Zero, 3); }
                    finally { g.ReleaseHdc(hdc); }
                }
            }
            return bmp;
        }

        // The share of the pixels in the screen area `r` that differ clearly
        // between the two screenshots.
        public static double ChangedFraction(Bitmap a, Bitmap b, Rc r, int threshold = 40)
        {
            int vx = Native.GetSystemMetrics(76), vy = Native.GetSystemMetrics(77);
            int l = Math.Max(0, r.X - vx), t = Math.Max(0, r.Y - vy);
            int rr = Math.Min(Math.Min(a.Width, b.Width), r.Right - vx), bb = Math.Min(Math.Min(a.Height, b.Height), r.Bottom - vy);
            int changed = 0, total = 0;
            for (var y = t; y < bb; y += 3)
            {
                for (var x = l; x < rr; x += 3)
                {
                    var p = a.GetPixel(x, y);
                    var q = b.GetPixel(x, y);
                    total++;
                    if (Math.Abs(p.R - q.R) + Math.Abs(p.G - q.G) + Math.Abs(p.B - q.B) > threshold) changed++;
                }
            }
            return total == 0 ? double.NaN : (double)changed / total;
        }
    }

    public static class Clip
    {
        static T Sta<T>(Func<T> f)
        {
            var result = default(T);
            Exception error = null;
            var t = new Thread(() =>
            {
                try { result = f(); }
                catch (Exception e) { error = e; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            if (!t.Join(15000)) throw new BlockedException("clipboard thread hung");
            if (error != null) throw new BlockedException("clipboard: " + error.Message);
            return result;
        }

        public static void Set(string s)
        {
            Sta(() =>
            {
                System.Windows.Forms.Clipboard.SetText(s, System.Windows.Forms.TextDataFormat.UnicodeText);
                return true;
            });
            Log.W("clipboard set to " + Text.Vis(s));
        }

        public static string Get()
        {
            return Sta(() => System.Windows.Forms.Clipboard.ContainsText() ? System.Windows.Forms.Clipboard.GetText(System.Windows.Forms.TextDataFormat.UnicodeText) : null);
        }
    }

    public sealed class TabInfo
    {
        public string Name;
        public bool Selected;
        public Rc Rect;
        public AutomationElement El;
    }

    public sealed class TermInfo
    {
        public string Id;
        public string Name;
        public string Title;
        public Rc Rect;
        public AutomationElement El;
    }

    // What one window shows: its tabs, and the panes of its selected tab.
    public sealed class Snap
    {
        public List<TabInfo> Tabs = new List<TabInfo>();
        public List<TermInfo> Terms = new List<TermInfo>();
        public TermInfo T(string id) { return Terms.FirstOrDefault(t => t.Id == id); }
        public TabInfo Tab(string name) { return Tabs.FirstOrDefault(t => t.Name == name); }
        public string TabNames { get { return string.Join(",", Tabs.Select(t => t.Name)); } }
        public int SelectedIndex { get { return Tabs.FindIndex(t => t.Selected); } }
        public string TermIds { get { return string.Join(",", Terms.Select(t => t.Id).OrderBy(x => x, StringComparer.Ordinal)); } }
        public Rc Content { get { return Rc.Union(Terms.Select(t => t.Rect)); } }
        public string Describe()
        {
            return "tabs=[" + string.Join(",", Tabs.Select(t => (t.Selected ? "*" : "") + t.Name)) + "] panes=[" +
                   string.Join(" ", Terms.OrderBy(t => t.Id, StringComparer.Ordinal).Select(t => t.Id + t.Rect)) + "]";
        }
        public bool SameLayout(Snap o, int tol)
        {
            if (Tabs.Count != o.Tabs.Count || TermIds != o.TermIds) return false;
            return Terms.All(t => o.T(t.Id) != null && o.T(t.Id).Rect.Same(t.Rect, tol));
        }
    }

    public static class Uia
    {
        static List<AutomationElement> All(AutomationElement root, Condition c)
        {
            var list = new List<AutomationElement>();
            foreach (AutomationElement e in root.FindAll(TreeScope.Descendants, c)) list.Add(e);
            return list;
        }

        public static string Ident(string s)
        {
            s = (s ?? "").Trim();
            var i = s.LastIndexOf(": ", StringComparison.Ordinal);
            return i >= 0 ? s.Substring(i + 2).Trim() : s;
        }

        public static List<TabInfo> Tabs(IntPtr hwnd)
        {
            var list = new List<TabInfo>();
            var root = AutomationElement.FromHandle(hwnd);
            foreach (var e in All(root, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem)))
            {
                try
                {
                    var rect = Rc.From(e.Current.BoundingRectangle);
                    if (rect.IsEmpty) continue;
                    object pattern;
                    var selected = e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern) && ((SelectionItemPattern)pattern).Current.IsSelected;
                    list.Add(new TabInfo { Name = e.Current.Name, Selected = selected, Rect = rect, El = e });
                }
                catch (ElementNotAvailableException) { }
            }
            list.Sort((x, y) => x.Rect.X.CompareTo(y.Rect.X));
            return list;
        }

        public static string SelectedTabName(IntPtr hwnd)
        {
            var t = Tabs(hwnd).FirstOrDefault(x => x.Selected);
            return t == null ? null : t.Name;
        }

        public static List<TermInfo> Terms(IntPtr hwnd)
        {
            var list = new List<TermInfo>();
            var root = AutomationElement.FromHandle(hwnd);
            foreach (var e in All(root, new PropertyCondition(AutomationElement.ClassNameProperty, "TermControl")))
            {
                try
                {
                    var rect = Rc.From(e.Current.BoundingRectangle);
                    if (rect.IsEmpty) continue;
                    var name = e.Current.Name;
                    var help = e.Current.HelpText;
                    list.Add(new TermInfo { Id = Ident(string.IsNullOrEmpty(help) ? name : help), Name = name, Title = help, Rect = rect, El = e });
                }
                catch (ElementNotAvailableException) { }
            }
            return list;
        }

        public static Snap Snap(IntPtr hwnd)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return new Snap { Tabs = Tabs(hwnd), Terms = Terms(hwnd) };
                }
                catch (Exception e) when ((e is ElementNotAvailableException || e is COMException) && attempt < 3)
                {
                    H.Sleep(200);
                }
            }
        }

        static List<AutomationElement> Roots(int pid)
        {
            var list = new List<AutomationElement>();
            foreach (AutomationElement e in AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, pid))) list.Add(e);
            return list;
        }

        // Looks through every top-level window of the process, because popups
        // like menus and dialogs may live in windows of their own.
        public static AutomationElement Find(int pid, string name, ControlType type = null)
        {
            Condition c = new PropertyCondition(AutomationElement.NameProperty, name);
            if (type != null) c = new AndCondition(c, new PropertyCondition(AutomationElement.ControlTypeProperty, type));
            foreach (var root in Roots(pid))
            {
                try
                {
                    var e = root.FindFirst(TreeScope.Descendants, c);
                    if (e != null && !Rc.From(e.Current.BoundingRectangle).IsEmpty) return e;
                }
                catch (ElementNotAvailableException) { }
            }
            return null;
        }

        public static List<string> Names(int pid, ControlType type)
        {
            var names = new List<string>();
            foreach (var root in Roots(pid))
            {
                try
                {
                    foreach (var e in All(root, new PropertyCondition(AutomationElement.ControlTypeProperty, type)))
                    {
                        try { names.Add(e.Current.Name); } catch (ElementNotAvailableException) { }
                    }
                }
                catch (ElementNotAvailableException) { }
            }
            return names;
        }

        public static void Click(AutomationElement e)
        {
            var r = Rc.From(e.Current.BoundingRectangle);
            if (!r.IsEmpty)
            {
                Input.Click(r.Center);
                return;
            }
            object p;
            if (e.TryGetCurrentPattern(InvokePattern.Pattern, out p)) ((InvokePattern)p).Invoke();
        }

        public static void Dump(int pid, string path)
        {
            using (var w = new StreamWriter(path, false, new UTF8Encoding(false)))
            {
                var count = 0;
                var walker = TreeWalker.ControlViewWalker;
                Action<AutomationElement, int> walk = null;
                walk = (e, depth) =>
                {
                    if (count++ > 4000 || depth > 40) return;
                    try
                    {
                        var c = e.Current;
                        w.WriteLine(new string(' ', depth * 2) + c.ControlType.ProgrammaticName.Replace("ControlType.", "") +
                                    " name=" + Text.Json(c.Name) + " class=" + Text.Json(c.ClassName) + " id=" + Text.Json(c.AutomationId) +
                                    (string.IsNullOrEmpty(c.HelpText) ? "" : " help=" + Text.Json(c.HelpText)) + " rect=" + Rc.From(c.BoundingRectangle));
                    }
                    catch (ElementNotAvailableException) { return; }
                    for (var child = walker.GetFirstChild(e); child != null; child = walker.GetNextSibling(child)) walk(child, depth + 1);
                };
                foreach (var root in Roots(pid)) walk(root, 0);
            }
        }
    }

    // IUIAutomationNotificationEventHandler. The managed UI Automation client
    // has no notification events, so they come through the COM client.
    [ComImport, ComVisible(true), Guid("C7CB2637-E6C2-4D0C-85DE-4948C02175C7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IUiaNotificationHandler
    {
        void HandleNotificationEvent(IntPtr sender, int kind, int processing,
                                     [MarshalAs(UnmanagedType.BStr)] string displayString,
                                     [MarshalAs(UnmanagedType.BStr)] string activityId);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class UiaNotifyHandler : IUiaNotificationHandler
    {
        readonly UiaNotify _owner;
        readonly string _source;
        internal UiaNotifyHandler(UiaNotify owner, string source) { _owner = owner; _source = source; }

        public void HandleNotificationEvent(IntPtr sender, int kind, int processing, string displayString, string activityId)
        {
            _owner.Got(_source, kind, processing, displayString, activityId);
        }
    }

    public sealed class UiaEv
    {
        public string Source, Display, Activity;
        public int Kind, Processing;
        public long Ms;
    }

    // The UIA notification events (what Narrator reads out) that a window
    // raises, caught on the window and on the desktop.
    public sealed class UiaNotify : IDisposable
    {
        [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved, int coinit);
        [DllImport("ole32.dll")] static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, int context, ref Guid iid, out IntPtr ppv);
        [DllImport("oleaut32.dll", CharSet = CharSet.Unicode, PreserveSig = false)] static extern ComTypes.ITypeLib LoadTypeLibEx(string file, int regKind);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetRootFn(IntPtr self, out IntPtr root);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FromHandleFn(IntPtr self, IntPtr hwnd, out IntPtr element);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int AddFn(IntPtr self, IntPtr element, int scope, IntPtr cacheRequest, IntPtr handler);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int RemoveAllFn(IntPtr self);

        static readonly Guid ClsidCUIAutomation8 = new Guid("e22ad333-b25f-460c-83d0-0581107395c9");
        static readonly Guid IidIUIAutomation = new Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee");
        static readonly Guid IidIUIAutomation5 = new Guid("25F700C8-D816-4057-A9DC-3CBDEE77E256");

        readonly object _lock = new object();
        readonly List<UiaEv> _events = new List<UiaEv>();
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly List<UiaNotifyHandler> _handlers = new List<UiaNotifyHandler>();
        readonly List<IntPtr> _handlerPtrs = new List<IntPtr>();
        IntPtr _uia, _window, _root;
        int _removeAll = 41;
        public string Info = "";

        public static UiaNotify Start(IntPtr hwnd)
        {
            var n = new UiaNotify();
            try
            {
                n.Open(hwnd);
            }
            catch (BlockedException)
            {
                n.Dispose();
                throw;
            }
            catch (Exception e)
            {
                n.Dispose();
                throw new BlockedException("UIA notification events: " + e.GetType().Name + ": " + e.Message);
            }
            Log.W("UIA notifications: " + n.Info);
            return n;
        }

        static T Fn<T>(IntPtr obj, int slot)
        {
            var vtbl = Marshal.ReadIntPtr(obj);
            return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size));
        }

        // The vtable slots of the interface's own methods, from the type
        // library in UIAutomationCore.dll.
        static Dictionary<string, int> Slots(ComTypes.ITypeLib lib, Guid iid)
        {
            var map = new Dictionary<string, int>();
            ComTypes.ITypeInfo ti;
            lib.GetTypeInfoOfGuid(ref iid, out ti);
            IntPtr pAttr;
            ti.GetTypeAttr(out pAttr);
            try
            {
                var attr = Marshal.PtrToStructure<ComTypes.TYPEATTR>(pAttr);
                for (var i = 0; i < attr.cFuncs; i++)
                {
                    IntPtr pFd;
                    ti.GetFuncDesc(i, out pFd);
                    try
                    {
                        var fd = Marshal.PtrToStructure<ComTypes.FUNCDESC>(pFd);
                        string name, doc, file;
                        int context;
                        ti.GetDocumentation(fd.memid, out name, out doc, out context, out file);
                        if (name != null && fd.invkind == ComTypes.INVOKEKIND.INVOKE_FUNC) map[name] = fd.oVft / IntPtr.Size;
                    }
                    finally
                    {
                        ti.ReleaseFuncDesc(pFd);
                    }
                }
            }
            finally
            {
                ti.ReleaseTypeAttr(pAttr);
            }
            return map;
        }

        void Open(IntPtr hwnd)
        {
            // COINIT_MULTITHREADED; UIA wants its event handlers added from an MTA.
            CoInitializeEx(IntPtr.Zero, 0);
            // What the type library of Windows 11 24H2 says, in case it can't be read.
            int getRoot = 5, fromHandle = 6, add = 68;
            try
            {
                var lib = LoadTypeLibEx(Path.Combine(Environment.SystemDirectory, "UIAutomationCore.dll"), 2);
                var a = Slots(lib, IidIUIAutomation);
                var b = Slots(lib, IidIUIAutomation5);
                int v;
                if (a.TryGetValue("GetRootElement", out v)) getRoot = v;
                if (a.TryGetValue("ElementFromHandle", out v)) fromHandle = v;
                if (a.TryGetValue("RemoveAllEventHandlers", out v)) _removeAll = v;
                if (b.TryGetValue("AddNotificationEventHandler", out v)) add = v;
                Info = "vtable slots from the type library (" + a.Count + "+" + b.Count + " methods): ";
            }
            catch (Exception e)
            {
                Info = "type library not read (" + e.Message + "), fixed vtable slots: ";
            }
            Info += "GetRootElement " + getRoot + ", ElementFromHandle " + fromHandle + ", RemoveAllEventHandlers " + _removeAll + ", AddNotificationEventHandler " + add;

            var clsid = ClsidCUIAutomation8;
            var iid = IidIUIAutomation5;
            // CLSCTX_INPROC_SERVER
            var hr = CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out _uia);
            if (hr != 0 || _uia == IntPtr.Zero) throw new BlockedException("CoCreateInstance(CUIAutomation8, IUIAutomation5) failed: 0x" + hr.ToString("X8"));
            hr = Fn<FromHandleFn>(_uia, fromHandle)(_uia, hwnd, out _window);
            Info += "; ElementFromHandle 0x" + hr.ToString("X8");
            hr = Fn<GetRootFn>(_uia, getRoot)(_uia, out _root);
            Info += ", GetRootElement 0x" + hr.ToString("X8");
            var ok = Register(_window, "window", add);
            ok |= Register(_root, "desktop", add);
            if (!ok) throw new BlockedException("no UIA notification event handler could be added: " + Info);
        }

        bool Register(IntPtr element, string source, int slot)
        {
            if (element == IntPtr.Zero) return false;
            var h = new UiaNotifyHandler(this, source);
            var p = Marshal.GetComInterfaceForObject(h, typeof(IUiaNotificationHandler));
            _handlers.Add(h);
            _handlerPtrs.Add(p);
            // TreeScope_Subtree
            var hr = Fn<AddFn>(_uia, slot)(_uia, element, 7, IntPtr.Zero, p);
            Info += ", " + source + " handler 0x" + hr.ToString("X8");
            return hr == 0;
        }

        internal void Got(string source, int kind, int processing, string display, string activity)
        {
            var e = new UiaEv { Source = source, Kind = kind, Processing = processing, Display = display, Activity = activity, Ms = _clock.ElapsedMilliseconds };
            lock (_lock) _events.Add(e);
            Log.W("  UIA notification (" + source + "): " + Text.Json(display) + " activity " + Text.Json(activity) + " kind " + kind + " processing " + processing);
        }

        public int Mark()
        {
            lock (_lock) return _events.Count;
        }

        public List<UiaEv> Since(int mark)
        {
            lock (_lock) return _events.Skip(mark).ToList();
        }

        // Waits up to `ms` for an event that matches, then a little longer
        // for the ones that come with it; returns every event since `mark`.
        public List<UiaEv> WaitSince(int mark, Func<UiaEv, bool> match, int ms)
        {
            if (H.WaitUntil(() => Since(mark).Any(match), ms, 100)) H.Sleep(500);
            return Since(mark);
        }

        // "text" (activity id; window+desktop), one entry per distinct event.
        public static string Describe(List<UiaEv> events)
        {
            if (events.Count == 0) return "no notification";
            return string.Join(" / ", events.GroupBy(e => e.Display + "\u0001" + e.Activity).Select(g =>
                Text.Json(g.First().Display) + " (" + g.First().Activity + "; " + string.Join("+", g.Select(e => e.Source).Distinct()) + ")"));
        }

        public void Dispose()
        {
            if (_uia != IntPtr.Zero)
            {
                try { Fn<RemoveAllFn>(_uia, _removeAll)(_uia); } catch (Exception e) { Log.W("RemoveAllEventHandlers: " + e.Message); }
            }
            foreach (var p in _handlerPtrs) Marshal.Release(p);
            _handlerPtrs.Clear();
            if (_window != IntPtr.Zero) { Marshal.Release(_window); _window = IntPtr.Zero; }
            if (_root != IntPtr.Zero) { Marshal.Release(_root); _root = IntPtr.Zero; }
            if (_uia != IntPtr.Zero) { Marshal.Release(_uia); _uia = IntPtr.Zero; }
        }
    }

    public sealed class Probes
    {
        public readonly string Dir;
        public Probes(string dir) { Dir = dir; }

        static string Read(string path)
        {
            for (var attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var sr = new StreamReader(fs, new UTF8Encoding(false)))
                    {
                        return sr.ReadToEnd();
                    }
                }
                catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) { return null; }
                catch (IOException) { Thread.Sleep(30); }
                catch (UnauthorizedAccessException) { Thread.Sleep(30); }
            }
            return null;
        }

        string F(string name, string ext) { return Path.Combine(Dir, name + ext); }
        public string In(string name) { return Read(F(name, ".in")) ?? ""; }
        public int Len(string name) { return In(name).Length; }
        public string Delta(string name, int from)
        {
            var s = In(name);
            return s.Length >= from ? s.Substring(from) : s;
        }

        // Waits for the app to receive `expect`, then a little longer, so that
        // whatever comes after it shows up too.
        public string WaitDelta(string name, int from, string expect, int timeoutMs)
        {
            H.WaitUntil(() => Delta(name, from).Length >= expect.Length, timeoutMs, 100);
            H.Sleep(500);
            return Delta(name, from);
        }

        public bool Ready(string name) { return File.Exists(F(name, ".ready")); }
        public string ReadyText(string name) { return Read(F(name, ".ready")); }

        public int Pid(string name)
        {
            var s = ReadyText(name);
            int pid;
            return s != null && int.TryParse(s.Split(' ')[0], out pid) ? pid : -1;
        }

        public long[] Heartbeat(string name)
        {
            var s = Read(F(name, ".hb"));
            if (s == null) return null;
            var parts = s.Trim().Split(' ');
            long pid, counter;
            return parts.Length == 2 && long.TryParse(parts[0], out pid) && long.TryParse(parts[1], out counter) ? new[] { pid, counter } : null;
        }
    }

    public sealed class Cfg
    {
        public bool? TabDragDrop;
        public bool RightClickMenu;
        // A setting whose effect the harness can see from outside (the
        // window's WS_EX_TOPMOST), to tell when Terminal has reloaded.
        public bool AlwaysOnTop;
        public string CloseOnExit = "never";
        // Extra key bindings, as (keys, action id).
        public List<string[]> Keys = new List<string[]>();
        // User actions, as (id, command JSON). Each has an id of its own, so
        // that Terminal has no reason to rewrite the file.
        public List<string[]> Actions = new List<string[]>();
        public static readonly string[] Profiles = { "A", "B", "C", "D", "E", "F", "R", "RB" };

        public Cfg Bind(string keys, string id)
        {
            Keys.Add(new[] { keys, id });
            return this;
        }

        public Cfg Action(string id, string commandJson, string keys)
        {
            Actions.Add(new[] { id, commandJson });
            return keys == null ? this : Bind(keys, id);
        }

        public static string Guid(string name)
        {
            return "{5eed0000-0000-4000-8000-0000000000" + (Array.IndexOf(Profiles, name) + 1).ToString("x2") + "}";
        }

        public string Json(string probeExe, string dir)
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"defaultProfile\": \"" + Guid("A") + "\",\n");
            sb.Append("  \"disabledProfileSources\": [\"Windows.Terminal.Wsl\", \"Windows.Terminal.Azure\", \"Windows.Terminal.PowershellCore\", \"Windows.Terminal.VisualStudio\", \"Windows.Terminal.SSH\"],\n");
            sb.Append("  \"warning.confirmOnClose\": \"never\",\n");
            sb.Append("  \"firstWindowPreference\": \"defaultProfile\",\n");
            sb.Append("  \"windowingBehavior\": \"useNew\",\n");
            sb.Append("  \"disableAnimations\": true,\n");
            sb.Append("  \"initialCols\": 100,\n");
            sb.Append("  \"initialRows\": 30,\n");
            if (TabDragDrop.HasValue) sb.Append("  \"enableTabDragDrop\": " + (TabDragDrop.Value ? "true" : "false") + ",\n");
            if (AlwaysOnTop) sb.Append("  \"alwaysOnTop\": true,\n");
            if (Actions.Count > 0)
            {
                sb.Append("  \"actions\": [\n");
                sb.Append(string.Join(",\n", Actions.Select(a => "    { \"command\": " + a[1] + ", \"id\": " + Text.Json(a[0]) + " }")));
                sb.Append("\n  ],\n");
            }
            var keys = new List<string[]> { new[] { "ctrl+alt+z", "Terminal.TogglePaneZoom" }, new[] { "ctrl+alt+r", "Terminal.ToggleReadOnlyMode" } };
            keys.AddRange(Keys);
            sb.Append("  \"keybindings\": [\n");
            sb.Append(string.Join(",\n", keys.Select(k => "    { \"keys\": " + Text.Json(k[0]) + ", \"id\": " + Text.Json(k[1]) + " }")));
            sb.Append("\n  ],\n");
            sb.Append("  \"profiles\": {\n");
            sb.Append("    \"defaults\": { \"closeOnExit\": " + Text.Json(CloseOnExit) + ", \"bellStyle\": \"none\", \"rightClickContextMenu\": " + (RightClickMenu ? "true" : "false") + " },\n");
            sb.Append("    \"list\": [\n");
            for (var i = 0; i < Profiles.Length; i++)
            {
                var name = Profiles[i];
                var cmd = "\"" + probeExe + "\" " + name + " \"" + dir + "\"" + (name == "RB" ? " --bracketed" : "");
                sb.Append("      { \"guid\": \"" + Guid(name) + "\", \"name\": \"" + name + "\", \"commandline\": " + Text.Json(cmd) +
                          ", \"startingDirectory\": " + Text.Json(dir) + " }" + (i + 1 < Profiles.Length ? "," : "") + "\n");
            }
            sb.Append("    ]\n");
            sb.Append("  }\n");
            sb.Append("}\n");
            return sb.ToString();
        }
    }

    // One Terminal process, started with its own settings, and its windows.
    public sealed class Session
    {
        public Ctx C;
        public Probes P;
        public string Dir;
        public IntPtr Hwnd;
        public int Pid;
        // The window as it appeared, before Start moved and fronted it: its
        // rectangle, whether it was the foreground window, and how long after
        // the launch it was found (including WaitWindow's 300 ms).
        public Rc FirstRect;
        public bool FirstForeground;
        public long FirstMs;

        // Start Terminal as a basic user (Native.StartRestricted), without
        // the administrator's rights the harness has.
        public static bool BasicUser;

        // The portable build reads its settings from next to the executable.
        public static string SettingsPath
        {
            get { return Path.Combine(Path.GetDirectoryName(H.Exe), "settings", "settings.json"); }
        }

        public static Rc DefaultPlace()
        {
            var w = Math.Min(1000, H.Work.W - 40);
            var h = Math.Min(720, H.Work.H - 40);
            return new Rc(H.Work.X + 20, H.Work.Y + 20, w, h);
        }

        // quiet: the launch goes to the log only, with no note and no
        // screenshot, for a scenario that launches Terminal many times.
        public static Session Start(Ctx c, Cfg cfg, string commandline, string[] probes, int tabs, string[] terms, Rc? place = null, bool quiet = false)
        {
            H.KillAll();
            c.Launches++;
            var dir = Path.Combine(H.RunDir, c.Id + "-" + c.Launches);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            c.ProbeDirs.Add(dir);

            var json = cfg.Json(H.ProbeExe, dir);
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
            File.WriteAllText(SettingsPath, json, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dir, "settings.json"), json, new UTF8Encoding(false));

            var s = new Session { C = c, P = new Probes(dir), Dir = dir };
            var before = H.TermWindows();
            var launched = Stopwatch.StartNew();
            s.Launch(commandline.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            s.Hwnd = s.WaitWindow(before, 30000);
            s.FirstMs = launched.ElapsedMilliseconds;
            s.FirstRect = Native.WindowRect(s.Hwnd);
            s.FirstForeground = Native.GetForegroundWindow() == s.Hwnd;
            s.Pid = Native.PidOf(s.Hwnd);
            if (BasicUser)
            {
                var token = Native.TokenOf(s.Pid);
                c.Note("Terminal (pid " + s.Pid + ") runs with " + token.Text);
                if (!token.Ok || token.Elevated) throw new BlockedException("Terminal did not start without elevation: " + token.Text);
            }
            H.Dpi = (int)Math.Max(96, Native.GetDpiForWindow(s.Hwnd));
            s.Place(s.Hwnd, place ?? DefaultPlace());
            s.Front();

            foreach (var p in probes)
            {
                if (!H.WaitUntil(() => s.P.Ready(p), 25000))
                {
                    c.Shot("probe-not-ready");
                    throw new BlockedException("probe " + p + " did not start within 25 s");
                }
            }

            Snap snap = null;
            if (!H.WaitUntil(() =>
            {
                snap = s.Snap();
                return snap.Tabs.Count == tabs && snap.Terms.Count == terms.Length && terms.All(t => snap.T(t) != null);
            }, 20000, 250))
            {
                c.Shot("layout-not-ready");
                try { Uia.Dump(s.Pid, Path.Combine(H.OutDir, "uia-dump-" + c.Id + "-" + c.Launches + ".txt")); } catch (Exception e) { Log.W("UIA dump failed: " + e.Message); }
                throw new BlockedException("Terminal did not show " + tabs + " tab(s) with panes [" + string.Join(",", terms) + "]: " + (snap == null ? "no snapshot" : snap.Describe()));
            }
            H.Sleep(500);
            var line = "launch " + c.Launches + " `" + commandline + "`: " + s.Snap().Describe() + " window " + Native.WindowRect(s.Hwnd) + " dpi " + H.Dpi;
            if (quiet)
            {
                Log.W("  " + line);
                return s;
            }
            c.Note(line);
            c.Shot("start");
            return s;
        }

        // Rewrites settings.json under the running Terminal, which reloads it.
        public void Rewrite(Cfg cfg, string label)
        {
            var json = cfg.Json(H.ProbeExe, Dir);
            File.WriteAllText(SettingsPath, json, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(Dir, "settings-" + label + ".json"), json, new UTF8Encoding(false));
            Log.W("settings.json rewritten: " + label);
        }

        public void Launch(params string[] args)
        {
            if (BasicUser)
            {
                // The arguments are split on spaces, so none needs quoting.
                var line = "\"" + H.Exe + "\" " + string.Join(" ", args);
                if (args.Any(a => a.Contains('"'))) throw new BlockedException("cannot pass a quote to the basic user's Terminal: " + line);
                Log.W("launch as a basic user: " + line);
                string how;
                var pid = Native.StartRestricted(H.Exe, line, Dir, out how);
                C.Note("started WindowsTerminal.exe as a basic user (pid " + pid + ") by " + how);
                return;
            }
            var psi = new ProcessStartInfo(H.Exe) { UseShellExecute = false, WorkingDirectory = Dir };
            foreach (var a in args) psi.ArgumentList.Add(a);
            Log.W("launch WindowsTerminal.exe " + string.Join(" ", args));
            using (Process.Start(psi)) { }
        }

        public IntPtr WaitWindow(List<IntPtr> before, int timeoutMs)
        {
            var hwnd = IntPtr.Zero;
            if (!H.WaitUntil(() =>
            {
                hwnd = H.TermWindows().FirstOrDefault(w => before == null || !before.Contains(w));
                return hwnd != IntPtr.Zero;
            }, timeoutMs, 200))
            {
                C.Shot("no-window");
                throw new BlockedException("no new Terminal window appeared within " + timeoutMs / 1000 + " s");
            }
            H.Sleep(300);
            return hwnd;
        }

        public void Place(IntPtr hwnd, Rc r)
        {
            if (Native.IsIconic(hwnd) || Native.IsZoomed(hwnd)) Native.ShowWindow(hwnd, 9);
            // SWP_NOZORDER | SWP_NOACTIVATE
            Native.SetWindowPos(hwnd, IntPtr.Zero, r.X, r.Y, r.W, r.H, 0x4 | 0x10);
            H.Sleep(700);
        }

        public bool Front() { return Front(Hwnd); }

        public bool Front(IntPtr hwnd)
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (Native.GetForegroundWindow() == hwnd) return true;
                Native.MSG msg;
                Native.PeekMessageW(out msg, IntPtr.Zero, 0, 0, 0);
                var fg = Native.GetForegroundWindow();
                uint ignored;
                var fgThread = fg == IntPtr.Zero ? 0 : Native.GetWindowThreadProcessId(fg, out ignored);
                var me = Native.GetCurrentThreadId();
                var attached = fgThread != 0 && fgThread != me && Native.AttachThreadInput(me, fgThread, true);
                try
                {
                    if (Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, 9);
                    Native.BringWindowToTop(hwnd);
                    Native.SetForegroundWindow(hwnd);
                }
                finally
                {
                    if (attached) Native.AttachThreadInput(me, fgThread, false);
                }
                H.Sleep(300);
            }
            if (Native.GetForegroundWindow() == hwnd) return true;

            // Last resort: a click on the empty part of the title bar.
            var r = Native.WindowRect(hwnd);
            Input.Click(new Pt(r.Right - H.Dip(170), r.Y + H.Dip(10)));
            H.Sleep(300);
            var ok = Native.GetForegroundWindow() == hwnd;
            Log.W("foreground by title bar click: " + ok);
            return ok;
        }

        public Snap Snap() { return Uia.Snap(Hwnd); }
        public Snap Snap(IntPtr hwnd) { return Uia.Snap(hwnd); }
    }

    public sealed class Check
    {
        public string Name, Verdict, Expected, Observed;
    }

    public sealed class Result
    {
        public string Id, Title, Verdict, Error;
        public long Ms;
        public List<Check> Checks = new List<Check>();
        public List<string> Notes = new List<string>();
        public List<string> Shots = new List<string>();
    }

    // What a scenario reports: its checks, notes and screenshots.
    public sealed class Ctx
    {
        public Result R;
        public int Launches;
        public List<string> ProbeDirs = new List<string>();
        // Put in front of every check name and note, when a scenario runs
        // another one's steps under different conditions.
        public string Prefix = "";
        int _shot;
        public string Id { get { return R.Id; } }

        public void Add(string name, string verdict, string expected, string observed)
        {
            name = Prefix + name;
            R.Checks.Add(new Check { Name = name, Verdict = verdict, Expected = expected, Observed = observed });
            Log.W("  [" + verdict + "] " + name + " | expected: " + expected + " | observed: " + observed);
        }

        public bool Expect(string name, bool ok, string expected, string observed)
        {
            Add(name, ok ? "PASS" : "FAIL", expected, observed);
            if (!ok) Shot("fail");
            return ok;
        }

        public bool Eq(string name, string expected, string observed)
        {
            return Expect(name, expected == observed, Text.Vis(expected), Text.Vis(observed));
        }

        public void Blocked(string name, string expected, string why)
        {
            Add(name, "BLOCKED", expected, why);
        }

        public void Note(string s)
        {
            s = Prefix + s;
            R.Notes.Add(s);
            Log.W("  note: " + s);
        }

        // Runs another build's checks on this one, to tell a regression from
        // what the build it was made from does too: what they record passes
        // or fails by the other build's expectation, so it becomes INFO.
        public void AsControl(string otherBuild, Action body)
        {
            var from = R.Checks.Count;
            try
            {
                body();
            }
            finally
            {
                foreach (var k in R.Checks.Skip(from).Where(k => k.Verdict == "PASS" || k.Verdict == "FAIL"))
                {
                    k.Observed = "(" + k.Verdict + " by the " + otherBuild + " build's expectation) " + k.Observed;
                    k.Verdict = "INFO";
                }
            }
        }

        public string Save(Bitmap bmp, string label)
        {
            var name = Id + "-" + (++_shot).ToString("00") + "-" + new string(label.Select(ch => char.IsLetterOrDigit(ch) || ch == '-' ? ch : '-').ToArray()) + ".png";
            bmp.Save(Path.Combine(H.ShotDir, name), ImageFormat.Png);
            R.Shots.Add(name);
            Log.W("  shot " + name);
            return name;
        }

        public string Shot(string label)
        {
            try
            {
                using (var bmp = Shots.Grab()) return Save(bmp, label);
            }
            catch (Exception e)
            {
                Note("screenshot failed: " + e.Message);
                return null;
            }
        }
    }

    public sealed class Scenario
    {
        public string Id, Title;
        public Action<Ctx> Run;
        public int TimeoutSec = 180;
        public bool SelfCheck;
        public bool NeedsDragDrop;
        public Scenario(string id, string title, Action<Ctx> run) { Id = id; Title = title; Run = run; }
    }

    public static class Runner
    {
        public static int Run(string build, string exe, string probeExe, string outDir, string runDir, string only)
        {
            Native.PerMonitorAware();
            H.Build = build;
            H.Exe = exe;
            H.ProbeExe = probeExe;
            H.OutDir = outDir;
            H.RunDir = runDir;
            H.ShotDir = Path.Combine(outDir, "shots");
            Directory.CreateDirectory(outDir);
            Directory.CreateDirectory(H.ShotDir);
            Directory.CreateDirectory(runDir);
            Log.Open(Path.Combine(outDir, "log.txt"));
            Log.W("UI smoke test of the " + build + " build: " + exe);

            Env.Collect();
            Log.W("environment: " + H.EnvText);

            var scenarios = build == "paste" ? Scenarios.Paste() : Scenarios.Mouse();
            var filter = string.IsNullOrWhiteSpace(only) ? null : new HashSet<string>(only.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
            var results = new List<Result>();
            var selfCheckPassed = true;
            foreach (var sc in scenarios)
            {
                if (filter != null && !sc.SelfCheck && !filter.Contains(sc.Id)) continue;
                Result r;
                if (!selfCheckPassed)
                {
                    r = new Result { Id = sc.Id, Title = sc.Title, Verdict = "BLOCKED" };
                    r.Checks.Add(new Check { Name = "harness", Verdict = "BLOCKED", Expected = "harness self-check passes", Observed = "the harness self-check failed, so nothing it would observe can be trusted" });
                }
                else
                {
                    r = RunOne(sc);
                }
                if (sc.SelfCheck && r.Verdict != "PASS") selfCheckPassed = false;
                if (sc.NeedsDragDrop && !H.CanDragDrop && r.Verdict == "FAIL")
                {
                    r.Verdict = "BLOCKED";
                    r.Notes.Add("Terminal disables drag and drop when it runs as an administrator with UAC on (Utils::CanUwpDragDrop), which is how it ran here.");
                }
                results.Add(r);
                Write(results);
            }
            Write(results);
            H.KillAll();
            return results.Count(r => r.Verdict == "FAIL");
        }

        static Result RunOne(Scenario sc)
        {
            var r = new Result { Id = sc.Id, Title = sc.Title };
            var c = new Ctx { R = r };
            H.Cts = new CancellationTokenSource();
            var sw = Stopwatch.StartNew();
            Log.W("=== " + sc.Id + ": " + sc.Title);
            var t = new Thread(() =>
            {
                Native.PerMonitorAware();
                try
                {
                    sc.Run(c);
                }
                catch (BlockedException e)
                {
                    c.Add("harness", "BLOCKED", "the scenario can be set up and observed", e.Message);
                }
                catch (OperationCanceledException)
                {
                    c.Add("timeout", "BLOCKED", "the scenario finishes within " + sc.TimeoutSec + " s", "it was stopped after " + sc.TimeoutSec + " s");
                }
                catch (Exception e)
                {
                    r.Error = e.ToString();
                    c.Add("harness", "BLOCKED", "no harness exception", e.GetType().Name + ": " + e.Message);
                }
                finally
                {
                    try { Input.ReleaseAll(); } catch { }
                    c.Shot("end");
                }
            });
            t.IsBackground = true;
            t.Start();
            if (!t.Join(sc.TimeoutSec * 1000))
            {
                H.Cts.Cancel();
                H.KillAll();
                if (!t.Join(20000)) c.Add("timeout", "BLOCKED", "the scenario stops when it is cancelled", "its thread did not stop");
            }
            try { Input.ReleaseAll(); } catch { }
            H.KillAll();
            r.Ms = sw.ElapsedMilliseconds;
            r.Verdict = r.Checks.Any(x => x.Verdict == "FAIL") ? "FAIL" :
                        r.Checks.Any(x => x.Verdict == "BLOCKED") ? "BLOCKED" :
                        r.Checks.Any(x => x.Verdict == "PASS") ? "PASS" :
                        r.Checks.Any(x => x.Verdict == "INFO") ? "INFO" : "BLOCKED";
            if (r.Checks.Count == 0) r.Checks.Add(new Check { Name = "harness", Verdict = "BLOCKED", Expected = "checks", Observed = "the scenario recorded no checks" });
            Log.W("=== " + sc.Id + " " + r.Verdict + " (" + r.Ms / 1000 + " s)");

            // Keep what the apps received, for the record.
            foreach (var dir in c.ProbeDirs)
            {
                try
                {
                    var dest = Path.Combine(H.OutDir, "probes", Path.GetFileName(dir));
                    Directory.CreateDirectory(dest);
                    foreach (var f in Directory.GetFiles(dir)) File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), true);
                }
                catch (Exception e) { Log.W("copying " + dir + " failed: " + e.Message); }
            }
            return r;
        }

        static void Write(List<Result> results)
        {
            var sb = new StringBuilder();
            sb.Append("{\n  \"build\": " + Text.Json(H.Build) + ",\n  \"exe\": " + Text.Json(H.Exe) + ",\n  \"environment\": " + Text.Json(H.EnvText) + ",\n  \"scenarios\": [\n");
            for (var i = 0; i < results.Count; i++)
            {
                var r = results[i];
                sb.Append("    {\n      \"id\": " + Text.Json(r.Id) + ", \"title\": " + Text.Json(r.Title) + ", \"verdict\": " + Text.Json(r.Verdict) + ", \"seconds\": " + r.Ms / 1000 + ",\n");
                sb.Append("      \"error\": " + Text.Json(r.Error) + ",\n");
                sb.Append("      \"checks\": [\n");
                for (var j = 0; j < r.Checks.Count; j++)
                {
                    var k = r.Checks[j];
                    sb.Append("        { \"name\": " + Text.Json(k.Name) + ", \"verdict\": " + Text.Json(k.Verdict) + ", \"expected\": " + Text.Json(k.Expected) + ", \"observed\": " + Text.Json(k.Observed) + " }" + (j + 1 < r.Checks.Count ? "," : "") + "\n");
                }
                sb.Append("      ],\n      \"notes\": [" + string.Join(", ", r.Notes.Select(Text.Json)) + "],\n");
                sb.Append("      \"shots\": [" + string.Join(", ", r.Shots.Select(Text.Json)) + "]\n    }" + (i + 1 < results.Count ? "," : "") + "\n");
            }
            sb.Append("  ]\n}\n");
            File.WriteAllText(Path.Combine(H.OutDir, "results.json"), sb.ToString(), new UTF8Encoding(false));

            var md = new StringBuilder();
            md.Append("### UI smoke test: " + H.Build + " build\n\n");
            md.Append("| ID | Scenario | Verdict | Checks that did not pass, and what controls saw |\n|---|---|---|---|\n");
            foreach (var r in results)
            {
                var bad = r.Checks.Where(k => k.Verdict != "PASS").Select(k => "**" + k.Verdict + "** " + k.Name + ": expected " + k.Expected + "; observed " + k.Observed);
                md.Append("| " + r.Id + " | " + Text.Md(r.Title) + " | " + r.Verdict + " | " + Text.Md(string.Join(" / ", bad)) + " |\n");
            }
            md.Append("\nEnvironment: " + Text.Md(H.EnvText) + "\n");
            File.WriteAllText(Path.Combine(H.OutDir, "summary.md"), md.ToString(), new UTF8Encoding(false));
        }
    }

    public static class Env
    {
        public static void Collect()
        {
            var parts = new List<string>();
            parts.Add("resolution " + SetResolution(1920, 1080));
            var work = new Native.RECT();
            Native.SystemParametersInfoW(0x30, 0, ref work, 0);
            H.Work = new Rc(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top);
            parts.Add("screen " + Native.GetSystemMetrics(0) + "x" + Native.GetSystemMetrics(1) + ", work area " + H.Work + ", system dpi " + Native.GetDpiForSystem());

            int type = 0, elevated = 0, len;
            IntPtr token;
            if (Native.OpenProcessToken(Native.GetCurrentProcess(), 0x8, out token))
            {
                Native.GetTokenInformation(token, 18, out type, 4, out len);
                Native.GetTokenInformation(token, 20, out elevated, 4, out len);
                Native.CloseHandle(token);
            }
            var sid = new byte[68];
            var size = (uint)sid.Length;
            var admin = false;
            if (Native.CreateWellKnownSid(26, IntPtr.Zero, sid, ref size)) Native.CheckTokenMembership(IntPtr.Zero, sid, out admin);
            // The same test as Utils::CanUwpDragDrop, which Terminal uses to
            // turn drag and drop off: an admin can't drag and drop, unless UAC
            // is off altogether (an elevated token of the default type).
            H.CanDragDrop = (type == 1 && elevated != 0) || !admin;
            parts.Add("token elevation type " + type + ", elevated " + (elevated != 0) + ", admin " + admin + ", Terminal drag and drop possible " + H.CanDragDrop);
            parts.Add("cursor " + Cur.Name() + ", mouse present " + (Native.GetSystemMetrics(19) != 0));
            parts.Add("Terminal windows of other executables (not counted) " + H.ForeignTermWindows());
            parts.Add("OS " + Environment.OSVersion.VersionString);
            H.EnvText = string.Join("; ", parts);
        }

        static string SetResolution(int width, int height)
        {
            try
            {
                var dm = new Native.DEVMODE { dmSize = (short)Marshal.SizeOf(typeof(Native.DEVMODE)) };
                if (!Native.EnumDisplaySettingsW(null, -1, ref dm)) return "unknown (EnumDisplaySettings failed)";
                var current = dm.dmPelsWidth + "x" + dm.dmPelsHeight;
                if (dm.dmPelsWidth >= width && dm.dmPelsHeight >= height) return current;

                int bestW = 0, bestH = 0;
                var modes = new SortedSet<string>();
                for (var i = 0; i < 500; i++)
                {
                    var m = new Native.DEVMODE { dmSize = (short)Marshal.SizeOf(typeof(Native.DEVMODE)) };
                    if (!Native.EnumDisplaySettingsW(null, i, ref m)) break;
                    modes.Add(m.dmPelsWidth + "x" + m.dmPelsHeight);
                    if (m.dmPelsWidth <= width && m.dmPelsHeight <= height && (long)m.dmPelsWidth * m.dmPelsHeight > (long)bestW * bestH)
                    {
                        bestW = m.dmPelsWidth;
                        bestH = m.dmPelsHeight;
                    }
                }
                if ((long)bestW * bestH <= (long)dm.dmPelsWidth * dm.dmPelsHeight) return current + " (kept; modes " + string.Join(" ", modes) + ")";
                dm.dmPelsWidth = bestW;
                dm.dmPelsHeight = bestH;
                dm.dmFields = 0x80000 | 0x100000;
                var rc = Native.ChangeDisplaySettingsW(ref dm, 0);
                Thread.Sleep(2000);
                return current + " -> " + bestW + "x" + bestH + " (ChangeDisplaySettings " + rc + ")";
            }
            catch (Exception e)
            {
                return "unchanged (" + e.Message + ")";
            }
        }
    }

    public static partial class Scenarios
    {
        const string MultiLine = "a\r\nb\nc";
        const string ESC = "\x1b";

        static Cfg PasteCfg(bool menu = false) { return new Cfg { RightClickMenu = menu }; }
        static Cfg MouseCfg(bool drag = true, bool menu = false) { return new Cfg { TabDragDrop = drag, RightClickMenu = menu }; }
        static string[] Ids(params string[] ids) { return ids; }

        static TermInfo Need(Snap s, string id)
        {
            var t = s.T(id);
            if (t == null) throw new BlockedException("pane " + id + " is not in the UIA tree: " + s.Describe());
            return t;
        }

        static TabInfo NeedTab(Snap s, string name)
        {
            var t = s.Tab(name);
            if (t == null) throw new BlockedException("tab " + name + " is not in the UIA tree: " + s.Describe());
            return t;
        }

        static bool Near(int a, int b, int tol) { return Math.Abs(a - b) <= tol; }

        // Where the grab handle of a pane is: centred at the top of it.
        static Pt HandleOf(TermInfo t) { return new Pt(t.Rect.CX, t.Rect.Y + H.Dip(4)); }

        // The middle of the splitter between two panes side by side.
        static Pt VSplit(TermInfo left, TermInfo right)
        {
            return new Pt((left.Rect.Right + right.Rect.X) / 2, (Math.Max(left.Rect.Y, right.Rect.Y) + Math.Min(left.Rect.Bottom, right.Rect.Bottom)) / 2);
        }

        // The middle of the splitter between two panes on top of each other.
        static Pt HSplit(TermInfo top, TermInfo bottom)
        {
            return new Pt((Math.Max(top.Rect.X, bottom.Rect.X) + Math.Min(top.Rect.Right, bottom.Rect.Right)) / 2, (top.Rect.Bottom + bottom.Rect.Y) / 2);
        }

        static void Focus(Session s, string id)
        {
            s.Front();
            Input.Click(Need(s.Snap(), id).Rect.Center);
            H.Sleep(300);
        }

        static string TypeInto(Session s, string id, string text)
        {
            var from = s.P.Len(id);
            Input.Type(text);
            return s.P.WaitDelta(id, from, text, 4000);
        }

        static Snap ShowTab(Session s, int index)
        {
            s.Front();
            Input.Combo("ctrl+alt+" + (index + 1));
            Snap snap = null;
            H.WaitUntil(() => { snap = s.Snap(); return snap.SelectedIndex == index; }, 3000);
            H.Sleep(300);
            return s.Snap();
        }

        static int Windows() { return H.TermWindows().Count; }

        static Dictionary<string, int> Pids(Session s, params string[] ids)
        {
            return ids.ToDictionary(i => i, i => s.P.Pid(i));
        }

        // Every app still runs: the same process, whose heartbeat goes on.
        static void ExpectAlive(Ctx c, Session s, Dictionary<string, int> pids)
        {
            var first = pids.Keys.ToDictionary(k => k, k => s.P.Heartbeat(k));
            H.Sleep(1000);
            foreach (var k in pids.Keys)
            {
                var a = first[k];
                var b = s.P.Heartbeat(k);
                var ok = a != null && b != null && b[0] == pids[k] && b[1] > a[1];
                c.Expect(k + " keeps running in the same process", ok, "pid " + pids[k] + " with an advancing heartbeat",
                         b == null ? "no heartbeat" : "pid " + b[0] + ", heartbeat " + (a == null ? "?" : a[1].ToString()) + " -> " + b[1]);
            }
        }

        sealed class PasteWatch
        {
            public string Delta = "";
            public bool Dialog;
        }

        // Watches what the app receives after a paste, and whether the
        // multi-line paste warning shows up meanwhile.
        static PasteWatch WatchPaste(Ctx c, Session s, string id, int from, string expect, int ms)
        {
            var w = new PasteWatch();
            var sw = Stopwatch.StartNew();
            var shot = false;
            while (sw.ElapsedMilliseconds < ms)
            {
                if (!w.Dialog && Uia.Find(s.Pid, "Paste anyway", ControlType.Button) != null)
                {
                    w.Dialog = true;
                    c.Shot("warning-dialog");
                }
                w.Delta = s.P.Delta(id, from);
                if (!shot && w.Delta.Length >= expect.Length)
                {
                    shot = true;
                    c.Shot("received");
                }
                if (w.Dialog || (w.Delta.Length >= expect.Length && sw.ElapsedMilliseconds > 1500)) break;
                H.Sleep(150);
            }
            H.Sleep(300);
            w.Delta = s.P.Delta(id, from);
            if (!shot) c.Shot("received");
            return w;
        }

        static AutomationElement WaitFor(Session s, string name, ControlType type, int ms)
        {
            AutomationElement e = null;
            H.WaitUntil(() => (e = Uia.Find(s.Pid, name, type)) != null, ms);
            return e;
        }

        static void AnswerDialog(Session s, string button)
        {
            var b = Uia.Find(s.Pid, button, ControlType.Button);
            if (b == null) return;
            Uia.Click(b);
            H.WaitUntil(() => Uia.Find(s.Pid, "Paste anyway", ControlType.Button) == null, 3000);
        }

        // Opens the command palette, types `query`, and returns the names of
        // the commands it lists.
        static List<string> Palette(Session s, string query)
        {
            s.Front();
            Input.Combo("ctrl+shift+p");
            H.WaitUntil(() => Uia.Names(s.Pid, ControlType.ListItem).Count > 0, 4000);
            H.Sleep(300);
            Input.Type(query);
            H.Sleep(900);
            return Uia.Names(s.Pid, ControlType.ListItem);
        }
    }
}
