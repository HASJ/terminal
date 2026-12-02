// probe.exe: the program that runs inside every pane of the UI smoke test.
//
//   probe.exe <name> <dir> [--bracketed]
//
// - Sets the console title to <name> (so the tab header and the TermControl's
//   UIA HelpText show it) and prints a banner.
// - Writes "<pid> <counter>" to <dir>\<name>.hb every 200 ms, so the harness
//   can tell that the very same process keeps running after a pane moved.
// - Puts the console input in raw VT mode (no line input, no echo, no
//   processed input, ENABLE_VIRTUAL_TERMINAL_INPUT) and appends every input
//   character it reads, unchanged, to <dir>\<name>.in (UTF-8). That includes
//   ESC [ 200 ~ / ESC [ 201 ~ around a bracketed paste.
// - With --bracketed, turns on bracketed paste mode (ESC [ ? 2004 h).
// - Writes <dir>\<name>.ready once the console modes are set.
//
// Built with the in-box .NET Framework csc.exe, so this file sticks to C# 5.
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

internal static class Probe
{
    private const int STD_INPUT_HANDLE = -10;
    private const int STD_OUTPUT_HANDLE = -11;
    private const uint ENABLE_PROCESSED_OUTPUT = 0x1;
    private const uint ENABLE_WRAP_AT_EOL_OUTPUT = 0x2;
    private const uint ENABLE_VIRTUAL_TERMINAL_PROCESSING = 0x4;
    private const uint ENABLE_VIRTUAL_TERMINAL_INPUT = 0x200;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool ReadConsoleW(IntPtr hConsoleInput, [Out] char[] lpBuffer, uint nNumberOfCharsToRead, out uint lpNumberOfCharsRead, IntPtr pInputControl);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WriteConsoleW(IntPtr hConsoleOutput, string lpBuffer, uint nNumberOfCharsToWrite, out uint lpNumberOfCharsWritten, IntPtr lpReserved);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetConsoleTitleW(string lpConsoleTitle);

    private static IntPtr _out;
    private static string _name;
    private static string _dir;
    private static int _counter;

    private static void Write(string s)
    {
        uint written;
        WriteConsoleW(_out, s, (uint)s.Length, out written, IntPtr.Zero);
    }

    private static string Visible(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
        {
            if (c == '\x1b') sb.Append("<ESC>");
            else if (c == '\r') sb.Append("<CR>");
            else if (c == '\n') sb.Append("<LF>");
            else if (c < ' ' || c == '\x7f') sb.AppendFormat("<{0:X2}>", (int)c);
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static void WriteAllTextAtomic(string path, string text)
    {
        var tmp = path + ".tmp";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                File.WriteAllText(tmp, text);
                if (File.Exists(path))
                {
                    File.Replace(tmp, path, null);
                }
                else
                {
                    File.Move(tmp, path);
                }
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(20);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(20);
            }
        }
    }

    private static void Heartbeat()
    {
        var pid = Process.GetCurrentProcess().Id;
        var path = Path.Combine(_dir, _name + ".hb");
        while (true)
        {
            _counter++;
            WriteAllTextAtomic(path, pid + " " + _counter);
            Thread.Sleep(200);
        }
    }

    private static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("usage: probe.exe <name> <dir> [--bracketed]");
            return 2;
        }

        _name = args[0];
        _dir = args[1];
        var bracketed = false;
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--bracketed") bracketed = true;
        }
        Directory.CreateDirectory(_dir);

        var input = GetStdHandle(STD_INPUT_HANDLE);
        _out = GetStdHandle(STD_OUTPUT_HANDLE);

        uint outMode;
        GetConsoleMode(_out, out outMode);
        SetConsoleMode(_out, ENABLE_PROCESSED_OUTPUT | ENABLE_WRAP_AT_EOL_OUTPUT | ENABLE_VIRTUAL_TERMINAL_PROCESSING);

        uint inMode;
        GetConsoleMode(input, out inMode);
        var inOk = SetConsoleMode(input, ENABLE_VIRTUAL_TERMINAL_INPUT);
        uint inModeNow;
        GetConsoleMode(input, out inModeNow);

        SetConsoleTitleW(_name);
        var pid = Process.GetCurrentProcess().Id;
        Write("PROBE " + _name + "  pid=" + pid + "  bracketed=" + (bracketed ? "on" : "off") + "\r\n");
        Write("input mode 0x" + inModeNow.ToString("X") + (inOk ? "" : " (SetConsoleMode failed)") + "\r\n");
        if (bracketed)
        {
            Write("\x1b[?2004h");
        }

        var inPath = Path.Combine(_dir, _name + ".in");
        File.WriteAllText(inPath, "");

        var hb = new Thread(Heartbeat);
        hb.IsBackground = true;
        hb.Start();

        WriteAllTextAtomic(Path.Combine(_dir, _name + ".ready"), pid + " 0x" + inModeNow.ToString("X") + (bracketed ? " bracketed" : ""));

        var buffer = new char[4096];
        using (var stream = new FileStream(inPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            var utf8 = new UTF8Encoding(false);
            while (true)
            {
                uint read;
                if (!ReadConsoleW(input, buffer, (uint)buffer.Length, out read, IntPtr.Zero))
                {
                    Thread.Sleep(50);
                    continue;
                }
                if (read == 0)
                {
                    continue;
                }
                var chunk = new string(buffer, 0, (int)read);
                var bytes = utf8.GetBytes(chunk);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
                Write("got: " + Visible(chunk) + "\r\n");
            }
        }
    }
}
