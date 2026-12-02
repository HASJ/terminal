// The rest of the test checklist of the mouse build (dev/tab-split-mouse), on
// top of MouseScenarios.cs: how a splitter drag ends, the split ratio and the
// resize cursor; Esc after a spring-load, text and file drags, where a pane can
// and can't be dropped; Move pane to new tab on a parent pane; the setting
// toggled live, zoomed sources and non-terminal panes; Terminal not elevated;
// what Narrator is told, and which elements take the keyboard focus; and how
// often a startup race makes ThreeSplits split the wrong pane.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;
using WF = System.Windows.Forms;

namespace UiSmoke
{
    public static partial class Scenarios
    {
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool SpiGet(uint action, uint param, out int value, uint winIni);
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool SpiSet(uint action, uint param, IntPtr value, uint winIni);

        const string MergedText = "\"{0}\" tab merged into \"{1}\" tab";
        const string MovedToNewTab = "Active pane moved to new tab";

        // ---- Helpers ----------------------------------------------------

        static int WidthOf(Session s, string id)
        {
            var t = s.Snap().T(id);
            return t == null ? -1 : t.Rect.W;
        }

        // Waits for the panes to stop moving, and returns them.
        static Snap Settled(Session s, int ms = 3000)
        {
            var last = s.Snap();
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                H.Sleep(300);
                var now = s.Snap();
                if (now.SameLayout(last, 0)) return now;
                last = now;
            }
            return last;
        }

        static double Ratio(Snap s)
        {
            var a = s.T("A");
            var b = s.T("B");
            return a == null || b == null ? double.NaN : (double)a.Rect.W / (a.Rect.W + b.Rect.W);
        }

        // Selects a tab through UIA, so it works whatever has the keyboard
        // focus (key bindings may not reach Terminal from a non-terminal pane).
        static Snap PickTab(Session s, int index)
        {
            object p;
            if (!TabAt(s.Snap(), index).El.TryGetCurrentPattern(SelectionItemPattern.Pattern, out p)) throw new BlockedException("tab " + (index + 1) + " has no SelectionItemPattern");
            ((SelectionItemPattern)p).Select();
            H.WaitUntil(() => s.Snap().SelectedIndex == index, 3000);
            H.Sleep(300);
            return s.Snap();
        }

        static bool Unreadable(string cursor) { return cursor.StartsWith("none") || cursor.StartsWith("error"); }

        // Windows hides the pointer while one types (SPI_GETMOUSEVANISH),
        // which hides the cursor from GetCursorInfo after a key press: keep it
        // shown while `body` runs.
        static void PointerShown(Ctx c, Action body)
        {
            int vanish;
            var known = SpiGet(0x1020, 0, out vanish, 0);
            if (known && vanish != 0) SpiSet(0x1021, 0, IntPtr.Zero, 0);
            c.Note("hide the pointer while typing: " + (known ? (vanish != 0 ? "on, turned off for this scenario" : "off") : "unknown"));
            try
            {
                body();
            }
            finally
            {
                if (known && vanish != 0) SpiSet(0x1021, 0, new IntPtr(1), 0);
            }
        }

        static void ExpectNoResizeCursor(Ctx c, string name, Pt at)
        {
            var cur = CursorAt(at);
            if (Unreadable(cur)) c.Blocked(name, "no resize cursor at " + at, "the cursor can't be read: " + cur);
            else c.Expect(name, !cur.StartsWith("SIZE"), "no resize cursor at " + at, cur);
        }

        static string RunHidden(string exe, params string[] args)
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using (var p = Process.Start(psi))
            {
                var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                if (!p.WaitForExit(60000)) return "did not exit within 60 s";
                return "exit " + p.ExitCode + (output.Trim().Length > 0 ? ": " + output.Trim() : "");
            }
        }

        static void Parts(Ctx c, params Action<Ctx>[] parts)
        {
            foreach (var part in parts)
            {
                try
                {
                    part(c);
                }
                catch (BlockedException e)
                {
                    c.Blocked(part.Method.Name + ": harness", "the part can be set up and observed", e.Message);
                }
            }
        }

        // ---- A1: how a splitter drag ends -------------------------------

        static void M14(Ctx c)
        {
            PointerShown(c, () => M14Run(c));
        }

        static void M14Run(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), TwoPanes, Ids("A", "B"), 1, Ids("A", "B"));
            var pids = Pids(s, "A", "B");
            Focus(s, "B");
            var s0 = s.Snap();
            var a0 = Need(s0, "A").Rect.W;
            var vb = VSplit(Need(s0, "A"), Need(s0, "B"));
            var fromB = s.P.Len("B");
            int w1, wEsc, w2;
            Input.Glide(vb);
            H.Sleep(200);
            Input.Press(Btn.Left);
            try
            {
                H.Sleep(150);
                Input.Glide(vb.Offset(-60, 0), 5, 15);
                H.Sleep(400);
                w1 = WidthOf(s, "A");
                Input.Tap(Input.VK_ESCAPE);
                H.Sleep(500);
                wEsc = WidthOf(s, "A");
                Input.Glide(vb.Offset(-120, 0), 5, 15);
                H.Sleep(400);
                w2 = WidthOf(s, "A");
                c.Shot("moved-on-after-esc");
            }
            finally
            {
                Input.Release(Btn.Left);
            }
            H.Sleep(400);
            var w3 = WidthOf(s, "A");
            Input.Glide(vb.Offset(150, 0), 8, 12);
            Input.Glide(vb.Offset(-200, 0), 8, 12);
            H.Sleep(400);
            var w4 = WidthOf(s, "A");
            c.Note("A's width: " + a0 + " at the start, " + w1 + " 60 px into the drag, " + wEsc + " after Esc, " + w2 + " after 60 px more with the button still down, " +
                   w3 + " after the release, " + w4 + " after moving across without the button; B received " + Text.Vis(s.P.Delta("B", fromB)));
            c.Expect("Esc: the splitter follows the drag before Esc", Near(w1 - a0, -60, 20), "A 60 px narrower (+-20)", "A " + (w1 - a0) + " px");
            c.Expect("Esc ends the splitter drag", w2 >= 0 && Near(w2, wEsc, 3), "after Esc, moving on with the button down leaves A at " + wEsc + " px (+-3)", "A " + w2 + " px after 60 px more");
            c.Expect("Esc: after the release, a move without the button does not resize", Near(w4, w3, 2), "A stays at " + w3 + " px (+-2)", "A " + w4 + " px");
            ExpectNoResizeCursor(c, "Esc: no resize cursor over A afterwards", Need(s.Snap(), "A").Rect.Center);
            Focus(s, "A");
            var fromB2 = s.P.Len("B");
            c.Eq("Esc: a click on A focuses A (nothing holds the mouse)", "e14", TypeInto(s, "A", "e14"));
            c.Eq("Esc: B gets nothing", "", s.P.Delta("B", fromB2));

            // The button let go of outside the window.
            s0 = s.Snap();
            vb = VSplit(Need(s0, "A"), Need(s0, "B"));
            var win = Native.WindowRect(s.Hwnd);
            var outside = new Pt(Math.Max(H.Work.X + 2, win.X - 60), vb.Y);
            if (outside.X >= win.X)
            {
                c.Blocked("outside: released outside the window", "room left of the window", "the window starts at " + win.X);
                ExpectAlive(c, s, pids);
                return;
            }
            Input.Drag(vb, outside, new DragPlan { HoverMs = 300, AtTarget = () => c.Shot("before-release-outside") });
            var r1 = s.Snap();
            var ra = Need(r1, "A");
            var rb = Need(r1, "B");
            var wOut = ra.Rect.W;
            var vb2 = VSplit(ra, rb);
            Input.Glide(vb2.Offset(150, 0), 8, 12);
            Input.Glide(rb.Rect.Center, 8, 12);
            Input.Glide(vb2.Offset(-3, 0), 8, 12);
            Input.Glide(rb.Rect.Center, 8, 12);
            H.Sleep(400);
            var r2 = s.Snap();
            c.Note("outside: A " + Rects(r1, "A") + " after the release at " + outside + ", " + Rects(r2, "A") + " after moving across without the button");
            c.Expect("outside: a move without the button after the release does not resize", r2.SameLayout(r1, 2), Rects(r1, "A", "B"), Rects(r2, "A", "B"));
            ExpectNoResizeCursor(c, "outside: no resize cursor over B afterwards", rb.Rect.Center);
            Focus(s, "A");
            fromB2 = s.P.Len("B");
            c.Eq("outside: a click on A focuses A (nothing holds the mouse)", "o14", TypeInto(s, "A", "o14"));
            c.Eq("outside: B gets nothing", "", s.P.Delta("B", fromB2));
            c.Note("outside: A was " + wOut + " px wide after the release");
            ExpectAlive(c, s, pids);
        }

        // ---- A2: the split ratio and the window size --------------------

        static void M15(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), TwoPanes, Ids("A", "B"), 1, Ids("A", "B"));
            var pids = Pids(s, "A", "B");
            var s0 = s.Snap();
            var vb = VSplit(Need(s0, "A"), Need(s0, "B"));
            Input.Drag(vb, vb.Offset(-180, 0), new DragPlan { HoverMs = 300 });
            var s1 = Settled(s);
            var r0 = Ratio(s1);
            c.Note("after the drag: " + Rects(s1, "A", "B") + ", ratio " + r0.ToString("F3") + ", window " + Native.WindowRect(s.Hwnd));
            if (double.IsNaN(r0) || r0 > 0.45)
            {
                c.Blocked("the drag sets a ratio", "A about a third of the width after dragging the splitter 180 px left", Rects(s1, "A", "B"));
                return;
            }
            var win = Native.WindowRect(s.Hwnd);
            foreach (var want in new[] { 1500, 700, 1000 })
            {
                var w = Math.Min(want, H.Work.Right - win.X - 10);
                s.Place(s.Hwnd, new Rc(win.X, win.Y, w, win.H));
                var sn = Settled(s);
                var r = Ratio(sn);
                var a = sn.T("A");
                var b = sn.T("B");
                var total = a == null || b == null ? 0 : a.Rect.W + b.Rect.W;
                // The panes snap to whole character cells: allow for a cell.
                var tol = 0.01 + 16.0 * H.Scale / Math.Max(1, total);
                c.Expect("at a window width of " + w + " px the ratio stays", !double.IsNaN(r) && Math.Abs(r - r0) <= tol,
                         "A / (A + B) = " + r0.ToString("F3") + " (+-" + tol.ToString("F3") + ")",
                         r.ToString("F3") + ": " + Rects(sn, "A", "B") + ", window " + Native.WindowRect(s.Hwnd));
            }
            ExpectAlive(c, s, pids);
        }

        // ---- A3: the resize cursor when the splitter goes ---------------

        static void M16(Ctx c)
        {
            PointerShown(c, () => Parts(c, M16Switch, M16Close, M16Exit));
        }

        // Hovers the splitter, then does `act` without moving the mouse, and
        // checks that the cursor is no resize cursor once `done` holds.
        static void CursorStuck(Ctx c, Session s, string label, Pt splitter, Action act, Func<bool> done)
        {
            var before = CursorAt(splitter);
            if (!before.StartsWith("SIZE"))
            {
                c.Blocked(label + ": the resize cursor goes", "a resize cursor over the splitter at " + splitter + " first", before);
                return;
            }
            var at = Input.Pos();
            act();
            if (!H.WaitUntil(done, 5000))
            {
                c.Blocked(label + ": the resize cursor goes", "the splitter goes away", "it did not within 5 s: " + s.Snap().Describe());
                return;
            }
            H.Sleep(800);
            var still = Cur.Name();
            var now = Input.Pos();
            c.Shot(label + "-cursor");
            Input.MoveTo(now.Offset(1, 0));
            H.Sleep(350);
            var nudged = Cur.Name();
            Input.MoveTo(now);
            var observed = still + " at " + now + (now.X != at.X || now.Y != at.Y ? " (the pointer was at " + at + ")" : "") + "; after a 1 px move " + nudged;
            if (Unreadable(still)) c.Blocked(label + ": the resize cursor goes without a mouse move", "no resize cursor", "the cursor can't be read: " + observed);
            else c.Expect(label + ": the resize cursor goes without a mouse move", !still.StartsWith("SIZE"), "no resize cursor, with the pointer where it was", observed);
            if (!Unreadable(nudged)) c.Expect(label + ": no resize cursor after a 1 px move either", !nudged.StartsWith("SIZE"), "no resize cursor", nudged);
        }

        static void M16Switch(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), TwoTabs, Ids("A", "B", "C"), 2, Ids("A", "B"));
            var s0 = s.Snap();
            var tab2 = TabAt(s0, 1).El;
            // Selected through UIA: neither the mouse nor the keyboard.
            CursorStuck(c, s, "tab switch", VSplit(Need(s0, "A"), Need(s0, "B")), () =>
            {
                object p;
                if (!tab2.TryGetCurrentPattern(SelectionItemPattern.Pattern, out p)) throw new BlockedException("tab 2 has no SelectionItemPattern");
                ((SelectionItemPattern)p).Select();
            }, () => s.Snap().SelectedIndex == 1);
        }

        static void M16Close(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), TwoPanes, Ids("A", "B"), 1, Ids("A", "B"));
            Focus(s, "B");
            var s0 = s.Snap();
            CursorStuck(c, s, "pane closed with ctrl+shift+w", VSplit(Need(s0, "A"), Need(s0, "B")),
                        () => Input.Combo("ctrl+shift+w"), () => s.Snap().Terms.Count == 1);
        }

        static void M16Exit(Ctx c)
        {
            var cfg = MouseCfg();
            cfg.CloseOnExit = "always";
            var s = Session.Start(c, cfg, TwoPanes, Ids("A", "B"), 1, Ids("A", "B"));
            var pid = s.P.Pid("B");
            var s0 = s.Snap();
            CursorStuck(c, s, "pane closed by its app exiting", VSplit(Need(s0, "A"), Need(s0, "B")), () =>
            {
                try
                {
                    using (var p = Process.GetProcessById(pid)) p.Kill();
                }
                catch (Exception e)
                {
                    throw new BlockedException("could not end probe B (pid " + pid + "): " + e.Message);
                }
            }, () => s.Snap().Terms.Count == 1);
        }

        // ---- B4: Esc after a spring-load --------------------------------

        static void M17(Ctx c)
        {
            Parts(c, M17Tab, M17Pane, M17Strip);
        }

        static void M17Strip(Ctx c)
        {
            EscOnStrip(c, MouseCfg());
        }

        // Esc while a tab is dragged along the tab strip, over no other tab, so
        // nothing springs: tells whether Esc after a spring-load does anything
        // that a plain Esc does not. The paste build runs it too (P7).
        static void EscOnStrip(Ctx c, Cfg cfg)
        {
            var s = Session.Start(c, cfg, "new-tab -p A ; new-tab -p B", Ids("A", "B"), 2, Ids("B"));
            var s0 = s.Snap();
            var pids = Pids(s, "A", "B");
            var tab = TabAt(s0, 1).Rect;
            Input.Drag(tab.Center, tab.At(0.9, 0.5), new DragPlan { HoverMs = 400, Escape = true, AtTarget = () => c.Shot("strip-before-esc") });
            var n = WindowsAfter(1500);
            c.Expect("strip: no window torn out", n == 1, "1 window", n + " windows");
            var s1 = s.Snap();
            c.Expect("strip: tab 2 is still selected", s1.SelectedIndex == 1 && s1.TermIds == "B", "tab 2 selected, showing B", s1.Describe());
            c.Eq("strip: nothing merged or moved", "A | B", Layout(s));
            ExpectAlive(c, s, pids);
        }

        static void M17Tab(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), "new-tab -p A ; split-pane -V -p C ; new-tab -p B", Ids("A", "C", "B"), 2, Ids("B"));
            var s0 = s.Snap();
            var pids = Pids(s, "A", "B", "C");
            Snap mid = null;
            var plan = new DragPlan { HoverMs = 600, Escape = true, AtTarget = () => c.Shot("tab-before-esc") };
            plan.Via.Add(new Via(TabAt(s0, 0).Rect.Center, 1100, ms => mid = s.Snap()));
            Input.Drag(TabAt(s0, 1).Rect.Center, s0.Content.At(0.92, 0.5), plan);
            var switched = mid != null && mid.SelectedIndex == 0;
            c.Expect("tab: hovering over tab 1 shows it", switched, "tab 1 selected during the drag", mid == null ? "no snapshot" : mid.Describe());
            if (switched)
            {
                H.WaitUntil(() => s.Snap().SelectedIndex == 1, 2000);
                var s1 = s.Snap();
                c.Expect("tab: Esc goes back to tab 2", s1.SelectedIndex == 1 && s1.TermIds == "B", "tab 2 selected again, showing B", s1.Describe());
            }
            var n = WindowsAfter(1500);
            c.Expect("tab: no window torn out", n == 1, "1 window", n + " windows");
            c.Eq("tab: nothing merged or moved", "A,C | B", Layout(s));
            ExpectAlive(c, s, pids);
        }

        static void M17Pane(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), TwoTabs, Ids("A", "B", "C"), 2, Ids("A", "B"));
            var s0 = s.Snap();
            var pids = Pids(s, "A", "B", "C");
            Snap mid = null;
            var plan = new DragPlan { HoverMs = 600, Escape = true, AtTarget = () => c.Shot("pane-before-esc") };
            plan.Via.Add(new Via(TabAt(s0, 1).Rect.Center, 2000, ms => mid = s.Snap()));
            Input.Drag(HandleOf(Need(s0, "B")), s0.Content.At(0.92, 0.5), plan);
            var switched = mid != null && mid.SelectedIndex == 1 && mid.TermIds == "C";
            c.Expect("pane: hovering over tab 2 shows it", switched, "tab 2 selected with C during the drag", mid == null ? "no snapshot" : mid.Describe());
            if (switched)
            {
                H.WaitUntil(() => s.Snap().SelectedIndex == 0, 2000);
                var s1 = s.Snap();
                c.Expect("pane: Esc goes back to tab 1", s1.SelectedIndex == 0 && s1.TermIds == "A,B", "tab 1 selected again, showing A and B", s1.Describe());
            }
            var n = WindowsAfter(1500);
            c.Expect("pane: no window torn out", n == 1, "1 window", n + " windows");
            c.Eq("pane: nothing merged or moved", "A,B | C", Layout(s));
            ExpectAlive(c, s, pids);
        }

        // ---- B7: text and file drags onto a pane ------------------------

        // A window of the harness that starts an OLE drag of its data when the
        // mouse is pressed on it, the way a text editor or a file manager does.
        sealed class DragSource : IDisposable
        {
            readonly Thread _thread;
            readonly ManualResetEventSlim _shown = new ManualResetEventSlim();
            WF.Form _form;
            WF.Label _label;
            public volatile string Result = "no drag";
            public Rc Rect;

            public DragSource(string caption, Func<WF.DataObject> data, Rc place)
            {
                _thread = new Thread(() =>
                {
                    Native.PerMonitorAware();
                    var f = new WF.Form
                    {
                        Text = "ui-smoke drag source",
                        FormBorderStyle = WF.FormBorderStyle.FixedToolWindow,
                        StartPosition = WF.FormStartPosition.Manual,
                        Bounds = new Rectangle(place.X, place.Y, place.W, place.H),
                        TopMost = true,
                        ShowInTaskbar = false,
                    };
                    var label = new WF.Label
                    {
                        Dock = WF.DockStyle.Fill,
                        Text = caption,
                        TextAlign = ContentAlignment.MiddleCenter,
                        Font = new Font(FontFamily.GenericSansSerif, 14f),
                        BackColor = Color.LightYellow,
                    };
                    label.MouseDown += (o, e) =>
                    {
                        if (e.Button != WF.MouseButtons.Left) return;
                        try { Result = label.DoDragDrop(data(), WF.DragDropEffects.Copy | WF.DragDropEffects.Move).ToString(); }
                        catch (Exception ex) { Result = "DoDragDrop failed: " + ex.Message; }
                    };
                    f.Controls.Add(label);
                    f.Shown += (o, e) => _shown.Set();
                    _form = f;
                    _label = label;
                    WF.Application.Run(f);
                });
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.IsBackground = true;
                _thread.Start();
                if (!_shown.Wait(10000)) throw new BlockedException("the drag source window did not show");
                H.Sleep(300);
                var r = (Rectangle)_form.Invoke(new Func<Rectangle>(() => _label.RectangleToScreen(_label.ClientRectangle)));
                Rect = new Rc(r.X, r.Y, r.Width, r.Height);
            }

            public void Dispose()
            {
                try
                {
                    if (_form != null && !_form.IsDisposed) _form.BeginInvoke(new Action(() => _form.Close()));
                }
                catch (Exception e)
                {
                    Log.W("closing the drag source: " + e.Message);
                }
                _thread.Join(5000);
            }
        }

        static void M18(Ctx c)
        {
            Parts(c, M18Text, M18File);
        }

        // Drags from `from` onto pane A and checks that A gets `expectIn`, that
        // no drop preview shows over the content, and that no pane moves.
        // `dragging`, when given, says whether the source's drag is under way
        // while over A; when it is not, A getting nothing proves nothing.
        static void DropOnPane(Ctx c, Session s, Snap s0, Pt from, string label, string expectIn, Func<string> sourceSays, Func<bool> dragging = null)
        {
            var pids = Pids(s, "A");
            var fromA = s.P.Len("A");
            bool? live = null;
            Bitmap baseline = Shots.Grab(), over = null;
            try
            {
                c.Save(baseline, label + "-before");
                Input.Drag(from, Need(s0, "A").Rect.Center, new DragPlan
                {
                    HoverMs = 900,
                    AtTarget = () =>
                    {
                        over = Shots.Grab();
                        c.Save(over, label + "-over-A");
                        c.Note(label + ": cursor over A " + Cur.Name());
                        if (dragging != null)
                        {
                            live = dragging();
                            c.Note(label + ": the drag is under way while over A: " + live);
                        }
                    },
                });
                var got = s.P.WaitDelta("A", fromA, expectIn, 4000);
                c.Note(label + ": the drag source says " + sourceSays());
                if (live == false && !got.Contains(expectIn))
                {
                    c.Blocked(label + ": the drop pastes into A", "A receives " + Text.Vis(expectIn), "the drag did not start, so nothing was dropped; A received " + Text.Vis(got));
                }
                else
                {
                    c.Expect(label + ": the drop pastes into A", got.Contains(expectIn), "A receives " + Text.Vis(expectIn), Text.Vis(got));
                }
                // The drag image and its caption next to the pointer are small.
                var area = s0.Content.Inset(0.12);
                var changed = over == null ? double.NaN : Shots.ChangedFraction(baseline, over, area);
                if (double.IsNaN(changed)) c.Blocked(label + ": no drop preview over the content", "a screenshot while over A", "none");
                else c.Expect(label + ": no drop preview over the content", changed < 0.2, "< 20% of " + area + " changes while over A", changed.ToString("P0") + " changed");
                var s1 = s.Snap();
                c.Expect(label + ": nothing merged or moved", s1.SameLayout(s0, 3), s0.Describe(), s1.Describe());
                var n = WindowsAfter(1500);
                c.Expect(label + ": one window", n == 1, "1 window", n + " windows");
                ExpectAlive(c, s, pids);
            }
            finally
            {
                baseline.Dispose();
                if (over != null) over.Dispose();
            }
        }

        static Rc SourcePlace(Session s, int w, int h)
        {
            var x = Math.Min(Native.WindowRect(s.Hwnd).Right + 60, H.Work.Right - w - 10);
            return new Rc(x, H.Work.Y + 150, w, h);
        }

        static void M18Text(Ctx c) { TextDrop(c, MouseCfg()); }

        static void M18File(Ctx c) { FileDrop(c, MouseCfg()); }

        // The paste build runs these too (P6), as a control.
        static void TextDrop(Ctx c, Cfg cfg)
        {
            var s = Session.Start(c, cfg, "new-tab -p A", Ids("A"), 1, Ids("A"));
            var s0 = s.Snap();
            const string text = "dragged-text-18";
            using (var src = new DragSource("drag me (text)", () => new WF.DataObject(WF.DataFormats.UnicodeText, text), SourcePlace(s, 320, 160)))
            {
                c.Shot("text-source");
                DropOnPane(c, s, s0, src.Rect.Center, "text", text, () => src.Result);
            }
        }

        static void FileDrop(Ctx c, Cfg cfg)
        {
            var s = Session.Start(c, cfg, "new-tab -p A", Ids("A"), 1, Ids("A"));
            var s0 = s.Snap();
            var dir = Path.Combine(H.RunDir, c.Id + "-files");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "drop-me.txt");
            File.WriteAllText(file, "ui smoke\r\n");

            // A file of an Explorer window, if there is a shell to open one.
            var shell = Native.TopWindows("Shell_TrayWnd").Count > 0;
            c.Note("file: Explorer shell (Shell_TrayWnd) " + (shell ? "present" : "absent"));
            var explorer = shell ? OpenExplorer(c, s, dir, SourcePlace(s, 820, 600)) : IntPtr.Zero;
            try
            {
                if (explorer != IntPtr.Zero)
                {
                    var from = ExplorerItem(explorer, "drop-me");
                    if (from.HasValue)
                    {
                        c.Shot("file-explorer");
                        // Over the pane, a drag shows the no-drop cursor or a
                        // drop cursor of OLE's, not the arrow; the shell may
                        // also show its image in a window of class SysDragImage
                        // (it did not on the runner, run 46921308398).
                        DropOnPane(c, s, s0, from.Value, "file from Explorer", "drop-me.txt", () => "Explorer", () =>
                        {
                            var cur = Cur.Name();
                            return cur == "NO" || cur.StartsWith("0x") || Native.TopWindows("SysDragImage").Count > 0;
                        });
                        return;
                    }
                    c.Note("file: Explorer shows no drop-me item in its UIA tree: " + string.Join(" | ", ExplorerNames(explorer).Take(20)));
                }
            }
            finally
            {
                // WM_CLOSE
                if (explorer != IntPtr.Zero) Native.PostMessageW(explorer, 0x10, IntPtr.Zero, IntPtr.Zero);
            }

            // Otherwise a file list (CF_HDROP) of the harness's own window.
            using (var src = new DragSource("drag me (file)", () =>
            {
                var d = new WF.DataObject();
                d.SetData(WF.DataFormats.FileDrop, new[] { file });
                return d;
            }, SourcePlace(s, 320, 160)))
            {
                c.Shot("file-source");
                DropOnPane(c, s, s0, src.Rect.Center, "file (CF_HDROP from the harness, no Explorer)", "drop-me.txt", () => src.Result);
            }
        }

        static IntPtr OpenExplorer(Ctx c, Session s, string dir, Rc place)
        {
            var before = Native.TopWindows("CabinetWClass");
            var psi = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false };
            psi.ArgumentList.Add(dir);
            try
            {
                using (Process.Start(psi)) { }
            }
            catch (Exception e)
            {
                c.Note("file: explorer.exe did not start: " + e.Message);
                return IntPtr.Zero;
            }
            var w = IntPtr.Zero;
            if (!H.WaitUntil(() => (w = Native.TopWindows("CabinetWClass").FirstOrDefault(x => !before.Contains(x))) != IntPtr.Zero, 15000, 300))
            {
                c.Note("file: no Explorer window appeared within 15 s");
                return IntPtr.Zero;
            }
            H.Sleep(1000);
            s.Place(w, place);
            s.Front(w);
            return w;
        }

        static IEnumerable<string> ExplorerNames(IntPtr w)
        {
            var names = new List<string>();
            try
            {
                foreach (AutomationElement e in AutomationElement.FromHandle(w).FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)))
                {
                    try { names.Add(e.Current.Name); } catch (ElementNotAvailableException) { }
                }
            }
            catch (Exception e)
            {
                names.Add("(" + e.Message + ")");
            }
            return names;
        }

        // Where to press to drag the item: the start of its name. The name's
        // element spans the whole Name column, and a press on the empty part
        // of it starts a rubber-band selection instead of a drag, which is
        // what M18 did in run 46917151885.
        static Pt? ExplorerItem(IntPtr w, string prefix)
        {
            Pt? at = null;
            H.WaitUntil(() =>
            {
                foreach (AutomationElement e in AutomationElement.FromHandle(w).FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)))
                {
                    if (!(e.Current.Name ?? "").StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    var name = e.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "System.ItemNameDisplay"));
                    var r = Rc.From((name ?? e).Current.BoundingRectangle);
                    if (r.IsEmpty) continue;
                    at = new Pt(r.X + Math.Min(H.Dip(28), r.W / 2), r.CY);
                    Log.W("Explorer item " + e.Current.Name + ": " + (name != null ? "name " : "item ") + r + ", pressed at " + at);
                    return true;
                }
                return false;
            }, 8000, 300);
            return at;
        }

        // ---- C8: pane drops outside the window --------------------------

        // A point of the screen that no Terminal window covers.
        static Pt? FreePoint()
        {
            var w = H.Work;
            foreach (var p in new[] { new Pt(w.Right - 120, w.Y + 120), new Pt(w.Right - 120, w.Bottom - 120), new Pt(w.Right - 120, w.CY), new Pt(w.Right - 400, w.CY) })
            {
                if (Native.ClassOf(Native.RootAt(p)) != "CASCADIA_HOSTING_WINDOW_CLASS") return p;
            }
            return null;
        }

        static void M19(Ctx c)
        {
            Rc p1, p2;
            TwoWindowPlaces(out p1, out p2);
            var s = Session.Start(c, MouseCfg(), TwoPanes, Ids("A", "B"), 1, Ids("A", "B"), p1);
            var w1 = s.Hwnd;
            var w2 = OpenSecondWindow(c, s, "window 2", p2, "C");
            var pids = Pids(s, "A", "B", "C");
            foreach (var where in new[] { "outside", "window 2 content", "window 2 strip" })
            {
                try
                {
                    s.Front(w1);
                    var a0 = s.Snap(w1);
                    var b0 = s.Snap(w2);
                    Pt to;
                    if (where == "outside")
                    {
                        var free = FreePoint();
                        if (!free.HasValue)
                        {
                            c.Blocked("outside: both windows stay as they were", "a point of the screen that no Terminal window covers", "none found");
                            continue;
                        }
                        to = free.Value;
                    }
                    else
                    {
                        to = where == "window 2 content" ? b0.Content.At(0.3, 0.5) : TabAt(b0, 0).Rect.At(0.9, 0.5);
                    }
                    var root = Native.RootAt(to);
                    c.Note(where + ": the drop point " + to + " is over a " + Native.ClassOf(root) + " window (pid " + Native.PidOf(root) + ")");
                    Input.Drag(HandleOf(Need(a0, "B")), to, new DragPlan
                    {
                        HoverMs = 700,
                        AtTarget = () =>
                        {
                            c.Note(where + ": cursor " + Cur.Name());
                            c.Shot(where.Replace(' ', '-') + "-over");
                        },
                    });
                    H.Sleep(300);
                    var a1 = s.Snap(w1);
                    var b1 = s.Snap(w2);
                    var n = Windows();
                    c.Expect(where + ": window 1 is unchanged", a1.SameLayout(a0, 3), a0.Describe(), a1.Describe());
                    c.Expect(where + ": window 2 is unchanged", b1.SameLayout(b0, 3), b0.Describe(), b1.Describe());
                    c.Expect(where + ": still two windows", n == 2, "2 windows", n + " windows");
                }
                catch (BlockedException e)
                {
                    c.Blocked(where + ": harness", "the drop can be set up and observed", e.Message);
                }
            }
            ExpectAlive(c, s, pids);
        }

        // ---- C9: a pane dropped on the strip ----------------------------

        static void M20(Ctx c)
        {
            const string cmd = "new-tab -p A ; split-pane -V -p B ; new-tab -p C ; new-tab -p D ; focus-tab -t 0";
            var cases = new[]
            {
                new { Tab = 1, Fx = 0.1, Layout = "A | B | C | D", What = "on the left part of tab 2" },
                new { Tab = 0, Fx = 0.1, Layout = "B | A | C | D", What = "on the left part of tab 1" },
                new { Tab = 2, Fx = 0.92, Layout = "A | C | D | B", What = "on the right part of tab 3" },
            };
            foreach (var k in cases)
            {
                try
                {
                    var s = Session.Start(c, MouseCfg(), cmd, Ids("A", "B", "C", "D"), 3, Ids("A", "B"));
                    var s0 = s.Snap();
                    var pids = Pids(s, "A", "B", "C", "D");
                    Input.Drag(HandleOf(Need(s0, "B")), TabAt(s0, k.Tab).Rect.At(k.Fx, 0.5), new DragPlan
                    {
                        HoverMs = 400,
                        AtTarget = () => c.Shot("over-tab-" + (k.Tab + 1)),
                    });
                    var s1 = s.Snap();
                    c.Expect(k.What + ": exactly one new tab", s1.Tabs.Count == 4, "4 tabs", s1.Describe());
                    c.Eq(k.What + ": the new tab is where B was dropped", k.Layout, Layout(s));
                    ExpectAlive(c, s, pids);
                }
                catch (BlockedException e)
                {
                    c.Blocked(k.What + ": harness", "the drop can be set up and observed", e.Message);
                }
            }
        }

        // ---- D10: Move pane to new tab on a parent pane ------------------

        static void M21(Ctx c)
        {
            var cfg = MouseCfg().Bind("ctrl+alt+p", "Terminal.MoveFocusParent").Bind("ctrl+alt+m", "Terminal.MovePaneToNewTab");
            const string cmd = ThreeSplits;
            var s = Session.Start(c, cfg, cmd, Ids("A", "B", "C"), 1, Ids("A", "B", "C"));
            var s0 = s.Snap();
            var pids = Pids(s, "A", "B", "C");
            // `split-pane -H` splits whichever pane has the focus then, which
            // was B in one launch and A in another, so find the pane that
            // stayed whole and the two stacked ones.
            var lone = Ids("A", "B", "C").OrderByDescending(x => Need(s0, x).Rect.H).First();
            var pair = Ids("A", "B", "C").Where(x => x != lone).OrderBy(x => Need(s0, x).Rect.Y).ToArray();
            string top = pair[0], bottom = pair[1];
            var top0 = Need(s0, top).Rect;
            var bottom0 = Need(s0, bottom).Rect;
            c.Note("stacked: " + top + " above " + bottom + ", whole: " + lone);
            Focus(s, bottom);
            Input.Combo("ctrl+alt+p");
            H.Sleep(400);
            c.Shot("parent-focused");
            Input.Combo("ctrl+alt+m");
            H.WaitUntil(() => s.Snap().Tabs.Count == 2, 3000);
            var s1 = s.Snap();
            if (c.Expect("the parent of " + top + " and " + bottom + " moved to a new tab", s1.Tabs.Count == 2, "2 tabs", s1.Describe()))
            {
                c.Eq("tab 1 keeps " + lone + ", tab 2 has " + top + " and " + bottom, lone + " | " + string.Join(",", pair.OrderBy(x => x, StringComparer.Ordinal)), Layout(s));
                var t2 = ShowTab(s, 1);
                var top1 = t2.T(top);
                var bottom1 = t2.T(bottom);
                var shape = top1 != null && bottom1 != null && top1.Rect.Bottom <= bottom1.Rect.Y + 2 && Near(top1.Rect.X, bottom1.Rect.X, 3) && Near(top1.Rect.W, bottom1.Rect.W, 3);
                c.Expect(top + " is still above " + bottom, shape, top + " above " + bottom + ", with the same left edge and width", Rects(t2, top, bottom));
                double before = (double)top0.H / (top0.H + bottom0.H);
                double after = top1 != null && bottom1 != null ? (double)top1.Rect.H / (top1.Rect.H + bottom1.Rect.H) : double.NaN;
                c.Expect("the split between " + top + " and " + bottom + " keeps its ratio", !double.IsNaN(after) && Math.Abs(after - before) <= 0.05,
                         top + " / (" + top + " + " + bottom + ") = " + before.ToString("F3") + " (+-0.05)", after.ToString("F3") + ": " + Rects(t2, top, bottom));
                c.Note("after the move, typed keys (no click) reach " + WhoGets(s, s.Hwnd, "p21", "A", "B", "C"));
            }
            ExpectAlive(c, s, pids);

            // With the root focused there is nothing to move.
            // The baseline is taken with the root focused: its focus border
            // insets the panes by a few pixels and the tab is then titled
            // "Multiple panes".
            s = Session.Start(c, cfg, cmd, Ids("A", "B", "C"), 1, Ids("A", "B", "C"));
            Focus(s, "C");
            Input.Combo("ctrl+alt+p");
            H.Sleep(300);
            Input.Combo("ctrl+alt+p");
            H.Sleep(400);
            s0 = s.Snap();
            c.Shot("root-focused");
            Input.Combo("ctrl+alt+m");
            H.Sleep(1000);
            s1 = s.Snap();
            var n = WindowsAfter(1500);
            c.Expect("with the root focused, nothing moves", n == 1 && s1.SameLayout(s0, 3), "1 window, " + s0.Describe(), n + " windows, " + s1.Describe());
            ExpectAlive(c, s, Pids(s, "A", "B", "C"));
        }

        // ---- E11: enableTabDragDrop while Terminal runs -----------------

        static void M22(Ctx c)
        {
            var on = MouseCfg();
            var s = Session.Start(c, on, TwoTabs, Ids("A", "B", "C"), 2, Ids("A", "B"));
            var pids = Pids(s, "A", "B", "C");
            var hwnd = s.Hwnd;
            c.Note("topmost at the start: " + Native.IsTopmost(hwnd));

            // Off. alwaysOnTop goes with it, to see when Terminal has reloaded.
            var off = MouseCfg(drag: false);
            off.AlwaysOnTop = true;
            s.Rewrite(off, "drag-off");
            if (!H.WaitUntil(() => Native.IsTopmost(hwnd), 10000))
            {
                c.Blocked("off: Terminal reloads settings.json", "the window turns topmost (alwaysOnTop) within 10 s", "it did not");
                return;
            }
            H.Sleep(1000);
            c.Shot("drag-off");
            var s0 = ShowTab(s, 0);
            var hb = HandleOf(Need(s0, "B"));
            c.Note("off: cursor where B's handle was: " + CursorAt(hb));
            Input.Drag(hb, TabAt(s0, 1).Rect.At(0.92, 0.5), new DragPlan { HoverMs = 400 });
            var s1 = s.Snap();
            c.Expect("off: no pane drag", s1.SameLayout(s0, 3), s0.Describe(), s1.Describe());
            s0 = s.Snap();
            Input.Drag(TabAt(s0, 1).Rect.Center, TabAt(s0, 0).Rect.Center, new DragPlan { HoverMs = 400 });
            s1 = s.Snap();
            c.Expect("off: a tab dropped on another tab's header does not merge", s1.Tabs.Count == 2, "2 tabs", s1.Describe());
            s0 = s.Snap();
            var order = s0.TabNames;
            Input.Drag(TabAt(s0, 0).Rect.Center, TabAt(s0, 1).Rect.At(0.92, 0.5), new DragPlan { HoverMs = 400 });
            s1 = s.Snap();
            c.Expect("off: the tabs cannot be reordered", s1.TabNames == order, order, s1.TabNames);
            var n = WindowsAfter(1500);
            c.Expect("off: no window torn out", n == 1, "1 window", n + " windows");

            // On again.
            s.Rewrite(on, "drag-on");
            if (!H.WaitUntil(() => !Native.IsTopmost(hwnd), 10000))
            {
                c.Blocked("on: Terminal reloads settings.json", "the window is no longer topmost within 10 s", "it still is");
                return;
            }
            H.Sleep(1000);
            c.Shot("drag-on");
            s0 = ShowTab(s, 0);
            Input.Drag(HandleOf(Need(s0, "B")), TabAt(s0, 1).Rect.At(0.92, 0.5), new DragPlan { HoverMs = 400 });
            s1 = s.Snap();
            if (c.Expect("on: the pane drag works again", s1.Tabs.Count == 3, "3 tabs", s1.Describe()))
            {
                c.Eq("on: B is a tab of its own at the end", "A | C | B", Layout(s));
                s0 = s.Snap();
                Input.Drag(TabAt(s0, 2).Rect.Center, TabAt(s0, 0).Rect.Center, new DragPlan { HoverMs = 300 });
                s1 = s.Snap();
                if (c.Expect("on: a header merge works again", s1.Tabs.Count == 2, "2 tabs", s1.Describe()))
                {
                    c.Eq("on: B merged back into tab 1", "A,B | C", Layout(s));
                }
            }
            n = WindowsAfter(1500);
            c.Expect("the same window and process throughout", n == 1 && Native.IsWindow(hwnd) && Native.PidOf(hwnd) == s.Pid,
                     "1 window, 0x" + hwnd.ToInt64().ToString("X") + " of pid " + s.Pid, n + " windows, the first one " + (Native.IsWindow(hwnd) ? "still open" : "gone"));
            ExpectAlive(c, s, pids);
        }

        // ---- E12: a zoomed source ---------------------------------------

        static void M23(Ctx c)
        {
            Parts(c, M23Tab, M23Command);
        }

        static bool Zoom(Ctx c, Session s, string label)
        {
            Input.Combo("ctrl+alt+z");
            if (H.WaitUntil(() => s.Snap().Terms.Count == 1, 3000))
            {
                c.Shot(label + "-zoomed");
                return true;
            }
            c.Blocked(label + ": the tab is zoomed", "1 pane shown after ctrl+alt+z", s.Snap().Describe());
            return false;
        }

        static void M23Tab(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), TwoTabs, Ids("A", "B", "C"), 2, Ids("A", "B"));
            var pids = Pids(s, "A", "B", "C");
            Focus(s, "B");
            if (!Zoom(c, s, "tab")) return;
            var s0 = s.Snap();
            Input.Drag(TabAt(s0, 0).Rect.Center, TabAt(s0, 1).Rect.Center, new DragPlan { HoverMs = 300, AtTarget = () => c.Shot("zoomed-tab-over-tab-2") });
            var s1 = s.Snap();
            c.Expect("tab: the zoomed tab merged into tab 2", s1.Tabs.Count == 1, "1 tab", s1.Describe());
            c.Expect("tab: all of its panes came along, shown", s1.TermIds == "A,B,C", "A,B,C", s1.TermIds);
            c.Expect("tab: one window", WindowsAfter(1500) == 1, "1 window", Windows() + " windows");
            ExpectAlive(c, s, pids);
        }

        static void M23Command(Ctx c)
        {
            var cfg = MouseCfg().Bind("ctrl+alt+m", "Terminal.MovePaneToNewTab");
            var s = Session.Start(c, cfg, ThreeSplits, Ids("A", "B", "C"), 1, Ids("A", "B", "C"));
            var pids = Pids(s, "A", "B", "C");
            Focus(s, "C");
            if (!Zoom(c, s, "command")) return;
            Input.Combo("ctrl+alt+m");
            H.WaitUntil(() => s.Snap().Tabs.Count == 2, 3000);
            var s1 = s.Snap();
            if (c.Expect("command: the zoomed pane C moved to a new tab", s1.Tabs.Count == 2, "2 tabs", s1.Describe()))
            {
                c.Eq("command: tab 1 is unzoomed with A and B, tab 2 has C", "A,B | C", Layout(s));
            }
            ExpectAlive(c, s, pids);
        }

        // ---- E13: panes that aren't terminals ---------------------------

        static void M24(Ctx c)
        {
            var cfg = MouseCfg()
                .Action("User.SmokeScratchpad", "{ \"action\": \"splitPane\", \"type\": \"scratchpad\", \"split\": \"right\" }", "ctrl+alt+s")
                .Action("User.SmokeSnippets", "{ \"action\": \"splitPane\", \"type\": \"snippets\", \"split\": \"right\" }", "ctrl+alt+k")
                .Action("User.SmokeMarkdown", "{ \"action\": \"splitPane\", \"type\": \"x-markdown\", \"split\": \"right\" }", "ctrl+alt+d");
            foreach (var kind in new[] { new[] { "scratchpad", "ctrl+alt+s" }, new[] { "snippets", "ctrl+alt+k" }, new[] { "markdown", "ctrl+alt+d" } })
            {
                try
                {
                    M24Kind(c, cfg, kind[0], kind[1]);
                }
                catch (BlockedException e)
                {
                    c.Blocked(kind[0] + ": harness", "the pane can be opened and observed", e.Message);
                }
            }
        }

        static void M24Kind(Ctx c, Cfg cfg, string kind, string keys)
        {
            var s = Session.Start(c, cfg, "new-tab -p A", Ids("A"), 1, Ids("A"));
            var pids = Pids(s, "A");
            var full = Need(s.Snap(), "A").Rect;
            Focus(s, "A");
            Input.Combo(keys);
            Snap s0 = null;
            if (!H.WaitUntil(() =>
            {
                s0 = s.Snap();
                var a = s0.T("A");
                return a != null && a.Rect.W < full.W * 0.7;
            }, 5000))
            {
                c.Blocked(kind + ": the pane opens", "A narrower after " + keys + ", with the " + kind + " pane right of it",
                          (s0 == null ? "no snapshot" : s0.Describe()) + "; the window is " + (Native.IsWindow(s.Hwnd) ? "open" : "gone"));
                return;
            }
            H.Sleep(800);
            s0 = s.Snap();
            c.Shot(kind + "-open");
            var a0 = Need(s0, "A").Rect;
            var x = new Rc(a0.Right + H.Dip(4), a0.Y, full.Right - a0.Right - H.Dip(4), a0.H);
            c.Note(kind + ": A " + a0 + ", the " + kind + " pane about " + x);

            // The splitter between A and it.
            var vb = new Pt((a0.Right + x.X) / 2, a0.CY);
            Input.Drag(vb, vb.Offset(-80, 0), new DragPlan { HoverMs = 300 });
            var s1 = s.Snap();
            var dA = Need(s1, "A").Rect.W - a0.W;
            c.Expect(kind + ": the splitter next to it resizes", Near(dA, -80, 20), "A 80 px narrower (+-20)", "A " + dA + " px");

            // Its handle, to the strip.
            s0 = s.Snap();
            a0 = Need(s0, "A").Rect;
            x = new Rc(a0.Right + H.Dip(4), a0.Y, full.Right - a0.Right - H.Dip(4), a0.H);
            var handle = new Pt(x.CX, x.Y + H.Dip(4));
            c.Note(kind + ": cursor at its handle " + handle + ": " + CursorAt(handle));
            c.Shot(kind + "-handle");
            Input.Drag(handle, TabAt(s0, 0).Rect.At(0.9, 0.5), new DragPlan { HoverMs = 500, AtTarget = () => c.Shot(kind + "-over-strip") });
            H.Sleep(300);
            var s2 = s.Snap();
            if (s2.Tabs.Count == 2)
            {
                var t1 = PickTab(s, 0);
                var t2 = PickTab(s, 1);
                c.Expect(kind + ": moved by its handle to a tab of its own", t1.TermIds == "A" && t2.Terms.Count == 0,
                         "tab 1 with A alone, tab 2 with the " + kind + " pane and no terminal", "tab 1 " + t1.Describe() + "; tab 2 " + t2.Describe());
                c.Shot(kind + "-own-tab");
                var m0 = s.Snap();
                Input.Drag(TabAt(m0, 1).Rect.Center, TabAt(m0, 0).Rect.Center, new DragPlan { HoverMs = 300, AtTarget = () => c.Shot(kind + "-tab-over-A") });
                var m1 = s.Snap();
                if (m1.Tabs.Count == 1)
                {
                    var a = m1.T("A");
                    c.Expect(kind + ": its tab merges into A's", a != null && a.Rect.W < full.W * 0.8, "1 tab, A sharing it", m1.Describe());
                }
                else
                {
                    c.Expect(kind + ": merging its tab is refused cleanly", m1.Tabs.Count == 2 && m1.SameLayout(m0, 3), "both tabs as they were: " + m0.Describe(), m1.Describe());
                }
            }
            else if (s2.SameLayout(s0, 3))
            {
                c.Add(kind + ": a drag of its handle is refused cleanly", "PASS", "moved to a tab of its own, or nothing changed", "nothing changed: " + s2.Describe());
            }
            else
            {
                c.Expect(kind + ": a drag of its handle", false, "moved to a tab of its own, or nothing changed", s2.Describe());
            }
            var n = WindowsAfter(1500);
            c.Expect(kind + ": one window, Terminal still runs", n == 1 && Native.IsWindow(s.Hwnd), "1 window", n + " windows");
            ExpectAlive(c, s, pids);
        }

        // ---- E14: Terminal not elevated ---------------------------------

        static void M25(Ctx c)
        {
            // A basic user's token has the Administrators group for deny only,
            // so let everyone write where Terminal and the probes write.
            foreach (var dir in new[] { H.RunDir, Path.GetDirectoryName(H.Exe) })
            {
                c.Note("icacls " + dir + ": " + RunHidden(Path.Combine(Environment.SystemDirectory, "icacls.exe"), dir, "/grant", "*S-1-1-0:(OI)(CI)M", "/T", "/Q"));
            }
            Session.BasicUser = true;
            try
            {
                foreach (var run in new[] { new KeyValuePair<string, Action<Ctx>>("M3", M3), new KeyValuePair<string, Action<Ctx>>("M4", M4), new KeyValuePair<string, Action<Ctx>>("M7", M7) })
                {
                    c.Prefix = "not elevated, " + run.Key + ": ";
                    var stop = false;
                    try
                    {
                        run.Value(c);
                    }
                    catch (BlockedException e)
                    {
                        c.Blocked("harness", "the scenario can be set up and observed", e.Message);
                        stop = e.Message.Contains("elevation") || e.Message.Contains("no new Terminal window") || e.Message.Contains("failed, error");
                    }
                    finally
                    {
                        Input.ReleaseAll();
                        c.Prefix = "";
                    }
                    if (stop)
                    {
                        c.Note("Terminal did not come up as a basic user, so the rest is skipped");
                        break;
                    }
                }
            }
            finally
            {
                Session.BasicUser = false;
                c.Prefix = "";
            }
        }

        // ---- F15: what Narrator is told ---------------------------------

        static Cfg AnnounceCfg() { return MouseCfg().Bind("ctrl+alt+m", "Terminal.MovePaneToNewTab"); }

        static bool IsPaneMoved(UiaEv e) { return e.Display != null && e.Display.StartsWith("Active pane moved to "); }

        static void ExpectHeard(Ctx c, UiaNotify n, string name, List<UiaEv> events, Func<UiaEv, bool> match, string expected)
        {
            if (events.Any(match)) c.Add(name, "PASS", expected, UiaNotify.Describe(events));
            else if (n.Mark() == 0) c.Blocked(name, expected, "no UIA notification came from this Terminal at all, so the harness may not get them");
            else c.Expect(name, false, expected, UiaNotify.Describe(events));
        }

        static void M26(Ctx c)
        {
            Parts(c, M26Merge, M26PaneMoves, M26EdgeAndCommand, M26FromWindow);
        }

        static void M26Merge(Ctx c)
        {
            var s = Session.Start(c, AnnounceCfg(), "new-tab -p A ; new-tab -p B", Ids("A", "B"), 2, Ids("B"));
            using (var n = UiaNotify.Start(s.Hwnd))
            {
                c.Note("UIA notifications: " + n.Info);
                var s0 = s.Snap();
                var want = string.Format(MergedText, "B", "A");
                var mark = n.Mark();
                Input.Drag(NeedTab(s0, "B").Rect.Center, NeedTab(s0, "A").Rect.Center, new DragPlan { HoverMs = 300 });
                var heard = n.WaitSince(mark, e => e.Display == want, 3000);
                var s1 = s.Snap();
                if (!c.Expect("header merge: the tabs merged", s1.Tabs.Count == 1 && s1.TermIds == "A,B", "1 tab with A,B", s1.Describe())) return;
                ExpectHeard(c, n, "header merge: Narrator is told", heard, e => e.Display == want, Text.Json(want));
            }
        }

        static void M26PaneMoves(Ctx c)
        {
            var s = Session.Start(c, AnnounceCfg(), TwoTabs, Ids("A", "B", "C"), 2, Ids("A", "B"));
            using (var n = UiaNotify.Start(s.Hwnd))
            {
                var s0 = s.Snap();
                var mark = n.Mark();
                Input.Drag(HandleOf(Need(s0, "B")), TabAt(s0, 1).Rect.Center, new DragPlan { HoverMs = 300 });
                var heard = n.WaitSince(mark, IsPaneMoved, 3000);
                var s1 = s.Snap();
                if (!c.Expect("to tab 2's header: B moved into tab 2", s1.Tabs.Count == 2 && s1.SelectedIndex == 1 && s1.TermIds == "B,C", "tab 2 shown with B and C", s1.Describe())) return;
                Func<UiaEv, bool> existing = e => e.Display != null && e.Display.StartsWith("Active pane moved to \"") && e.Display.EndsWith("\" tab");
                ExpectHeard(c, n, "to tab 2's header: Narrator is told", heard, existing, "Active pane moved to \"<tab>\" tab");
                var hit = heard.FirstOrDefault(existing);
                if (hit != null) c.Note("the announcement says " + Text.Json(hit.Display) + "; tab 2 was named \"C\" before the move and is \"" + TabAt(s1, 1).Name + "\" after it");

                s0 = s.Snap();
                mark = n.Mark();
                Input.Drag(HandleOf(Need(s0, "B")), TabAt(s0, s0.Tabs.Count - 1).Rect.At(0.92, 0.5), new DragPlan { HoverMs = 400 });
                heard = n.WaitSince(mark, e => e.Display == MovedToNewTab, 3000);
                s1 = s.Snap();
                if (!c.Expect("to the strip: B became a third tab", s1.Tabs.Count == 3, "3 tabs", s1.Describe())) return;
                ExpectHeard(c, n, "to the strip: Narrator is told", heard, e => e.Display == MovedToNewTab, Text.Json(MovedToNewTab));
            }
        }

        static void M26EdgeAndCommand(Ctx c)
        {
            var s = Session.Start(c, AnnounceCfg(), ThreeSplits, Ids("A", "B", "C"), 1, Ids("A", "B", "C"));
            using (var n = UiaNotify.Start(s.Hwnd))
            {
                var s0 = s.Snap();
                var mark = n.Mark();
                Input.Drag(HandleOf(Need(s0, "C")), s0.Content.At(0.08, 0.5), new DragPlan { HoverMs = 600 });
                var edge = n.WaitSince(mark, IsPaneMoved, 3000);
                var s1 = s.Snap();
                var pc = s1.T("C");
                var pa = s1.T("A");
                var moved = c.Expect("to the left edge: C moved there", s1.Tabs.Count == 1 && pc != null && pa != null && pc.Rect.Right <= pa.Rect.X + 2, "C left of A", s1.Describe());

                // The keyboard command, which announces, for comparison.
                Focus(s, "B");
                mark = n.Mark();
                Input.Combo("ctrl+alt+m");
                var command = n.WaitSince(mark, e => e.Display == MovedToNewTab, 3000);
                var s2 = s.Snap();
                if (c.Expect("command: B moved to a new tab", s2.Tabs.Count == 2, "2 tabs", s2.Describe()))
                {
                    ExpectHeard(c, n, "command: Narrator is told", command, e => e.Display == MovedToNewTab, Text.Json(MovedToNewTab));
                }
                if (moved)
                {
                    var name = "to the left edge: Narrator is told";
                    var expected = "an \"Active pane moved ...\" announcement, as for the other moves";
                    if (edge.Any(IsPaneMoved)) c.Add(name, "PASS", expected, UiaNotify.Describe(edge));
                    else if (n.Mark() == 0) c.Blocked(name, expected, "no UIA notification came from this Terminal at all, so the harness may not get them");
                    else c.Expect(name, false, expected, UiaNotify.Describe(edge) + " (the keyboard command right after it: " + UiaNotify.Describe(command) + ")");
                }
            }
        }

        static void M26FromWindow(Ctx c)
        {
            foreach (var part in new[] { "header", "content" })
            {
                try
                {
                    Rc p1, p2;
                    TwoWindowPlaces(out p1, out p2);
                    var s = Session.Start(c, AnnounceCfg(), "new-tab -p A", Ids("A"), 1, Ids("A"), p1);
                    var w1 = s.Hwnd;
                    using (var n = UiaNotify.Start(w1))
                    {
                        var label = "from window 2, " + part;
                        var w2 = OpenSecondWindow(c, s, label, p2);
                        var a0 = s.Snap(w1);
                        var b0 = s.Snap(w2);
                        var to = part == "header" ? TabAt(a0, 0).Rect.Center : a0.Content.At(0.92, 0.5);
                        var want = string.Format(MergedText, "B", "A");
                        var mark = n.Mark();
                        Input.Drag(TabAt(b0, 0).Rect.Center, to, new DragPlan { HoverMs = part == "header" ? 300 : 700 });
                        var heard = n.WaitSince(mark, e => e.Display == want, 4000);
                        H.WaitUntil(() => Windows() == 1, 4000);
                        var a1 = s.Snap(w1);
                        if (!c.Expect(label + ": B merged into window 1", Windows() == 1 && a1.Tabs.Count == 1 && a1.TermIds == "A,B", "1 window, 1 tab with A,B", Windows() + " windows, " + a1.Describe())) continue;
                        ExpectHeard(c, n, label + ": Narrator is told", heard, e => e.Display == want, Text.Json(want));
                    }
                }
                catch (BlockedException e)
                {
                    c.Blocked("from window 2, " + part + ": harness", "the drag can be set up and observed", e.Message);
                }
            }
        }

        // ---- F16: no tab stops on the splitter and the handles ----------

        sealed class UiaNode
        {
            public string Type, Class, Name, Id;
            public bool Focusable;
            public Rc Rect;
            public override string ToString()
            {
                return Type + " class=" + Text.Json(Class) + " name=" + Text.Json(Name) + " id=" + Text.Json(Id) + " focusable=" + Focusable + " rect=" + Rect;
            }
        }

        static string Describe(AutomationElement e)
        {
            try
            {
                var k = e.Current;
                return k.ControlType.ProgrammaticName.Replace("ControlType.", "") + " class=" + Text.Json(k.ClassName) + " name=" + Text.Json(k.Name) +
                       " id=" + Text.Json(k.AutomationId) + " focusable=" + k.IsKeyboardFocusable + " rect=" + Rc.From(k.BoundingRectangle);
            }
            catch (Exception ex)
            {
                return "(" + ex.GetType().Name + ")";
            }
        }

        // What UIA finds at the point, with the pointer there, and its parents.
        static string WhatIsAt(Pt p)
        {
            Input.Glide(p);
            H.Sleep(400);
            AutomationElement e;
            try
            {
                e = AutomationElement.FromPoint(new System.Windows.Point(p.X, p.Y));
            }
            catch (Exception ex)
            {
                return "FromPoint failed: " + ex.Message;
            }
            var parts = new List<string>();
            for (var i = 0; e != null && i < 3; i++)
            {
                parts.Add(Describe(e));
                try { e = TreeWalker.RawViewWalker.GetParent(e); } catch (Exception) { break; }
            }
            return string.Join(" < ", parts);
        }

        // Every element of the window in the raw view.
        static List<UiaNode> RawTree(IntPtr hwnd)
        {
            var request = new CacheRequest { TreeFilter = Automation.RawViewCondition, TreeScope = TreeScope.Element };
            foreach (var p in new AutomationProperty[]
            {
                AutomationElement.ControlTypeProperty, AutomationElement.ClassNameProperty, AutomationElement.NameProperty,
                AutomationElement.AutomationIdProperty, AutomationElement.IsKeyboardFocusableProperty, AutomationElement.BoundingRectangleProperty,
            })
            {
                request.Add(p);
            }
            var list = new List<UiaNode>();
            using (request.Activate())
            {
                foreach (AutomationElement e in AutomationElement.FromHandle(hwnd).FindAll(TreeScope.Descendants, Condition.TrueCondition))
                {
                    try
                    {
                        var k = e.Cached;
                        list.Add(new UiaNode
                        {
                            Type = k.ControlType.ProgrammaticName.Replace("ControlType.", ""),
                            Class = k.ClassName,
                            Name = k.Name,
                            Id = k.AutomationId,
                            Focusable = k.IsKeyboardFocusable,
                            Rect = Rc.From(k.BoundingRectangle),
                        });
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            return list;
        }

        static string Focused()
        {
            try
            {
                var e = AutomationElement.FocusedElement;
                var k = e.Current;
                if (k.ClassName == "TermControl") return "TermControl " + Uia.Ident(string.IsNullOrEmpty(k.HelpText) ? k.Name : k.HelpText);
                return Describe(e);
            }
            catch (Exception ex)
            {
                return "unknown (" + ex.GetType().Name + ")";
            }
        }

        static Rc FocusedRect()
        {
            try { return Rc.From(AutomationElement.FocusedElement.Current.BoundingRectangle); }
            catch (Exception) { return new Rc(); }
        }

        static void M27(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), TwoPanes, Ids("A", "B"), 1, Ids("A", "B"));
            var snap = s.Snap();
            var a = Need(snap, "A");
            var b = Need(snap, "B");
            var vb = VSplit(a, b);
            var handles = new[] { HandleOf(a), HandleOf(b) };
            c.Note("UIA at the splitter " + vb + ": " + WhatIsAt(vb));
            c.Note("UIA at A's handle " + handles[0] + ": " + WhatIsAt(handles[0]));
            c.Note("UIA at B's handle " + handles[1] + ": " + WhatIsAt(handles[1]));
            Input.Glide(b.Rect.Center);

            Func<Rc, bool> splitterShaped = r => !r.IsEmpty && Math.Abs(r.CX - vb.X) <= H.Dip(10) && r.W <= H.Dip(16) && r.H >= H.Dip(100);
            Func<Rc, bool> handleShaped = r => !r.IsEmpty && r.W <= H.Dip(80) && r.H <= H.Dip(24) &&
                                               handles.Any(h => Math.Abs(r.CX - h.X) <= H.Dip(30) && Math.Abs(r.CY - h.Y) <= H.Dip(12));
            var tree = RawTree(s.Hwnd);
            if (tree.Count == 0)
            {
                c.Blocked("the raw UIA tree", "the elements of the window", "none");
            }
            else
            {
                var sp = tree.Where(n => splitterShaped(n.Rect)).ToList();
                var hd = tree.Where(n => handleShaped(n.Rect)).ToList();
                var fo = tree.Where(n => n.Focusable).ToList();
                c.Note("raw UIA tree: " + tree.Count + " elements, " + fo.Count + " keyboard-focusable: " + string.Join(" / ", fo.Take(30)));
                c.Note("elements of the splitter's shape: " + (sp.Count == 0 ? "none" : string.Join(" / ", sp.Take(10))));
                c.Note("elements of a handle's shape: " + (hd.Count == 0 ? "none" : string.Join(" / ", hd.Take(10))));
                c.Expect("no focusable element where the splitter is", !sp.Any(n => n.Focusable), "no keyboard-focusable element of the splitter's shape at " + vb,
                         sp.Count(n => n.Focusable) + " focusable of " + sp.Count + " of that shape");
                c.Expect("no focusable element where the handles are", !hd.Any(n => n.Focusable), "no keyboard-focusable element of a handle's shape at " + handles[0] + " or " + handles[1],
                         hd.Count(n => n.Focusable) + " focusable of " + hd.Count + " of that shape");
            }

            // In a pane, Tab and shift+Tab go to the app, so the focus stays.
            Focus(s, "B");
            var fromB = s.P.Len("B");
            var seen = new List<string>();
            foreach (var k in new[] { "tab", "shift+tab", "tab", "tab", "shift+tab" })
            {
                Input.Combo(k);
                H.Sleep(300);
                seen.Add(k + ": " + Focused());
            }
            c.Expect("Tab and shift+Tab in pane B leave the focus there", seen.All(x => x.EndsWith(": TermControl B")), "TermControl B after every key", string.Join(", ", seen));
            c.Note("B received " + Text.Vis(s.P.WaitDelta("B", fromB, "\t\x1b[Z\t\t\x1b[Z", 2000)));

            // From the tab header, Tab walks the focusable elements of the
            // window until a terminal takes it.
            Func<Rc, bool> bad = r => splitterShaped(r) || handleShaped(r);
            TabWalk(c, s, "tab", bad);
            TabWalk(c, s, "shift+tab", bad);
        }

        static void TabWalk(Ctx c, Session s, string key, Func<Rc, bool> bad)
        {
            var tab = TabAt(s.Snap(), 0).El;
            try
            {
                tab.SetFocus();
            }
            catch (Exception e)
            {
                c.Blocked(key + " from the tab header", "the tab header takes the focus", e.GetType().Name + ": " + e.Message);
                return;
            }
            H.Sleep(400);
            var start = Focused();
            var steps = new List<string>();
            var hits = new List<string>();
            for (var i = 0; i < 10; i++)
            {
                Input.Combo(key);
                H.Sleep(300);
                var d = Focused();
                steps.Add(d);
                if (bad(FocusedRect())) hits.Add(d);
                if (d.StartsWith("TermControl")) break;
            }
            c.Note(key + " from the first tab header (" + start + "): " + string.Join(" -> ", steps));
            c.Expect(key + " from the tab header never stops on the splitter or a handle", hits.Count == 0, "no stop of the splitter's or a handle's shape",
                     hits.Count == 0 ? steps.Count + " stops, none of that shape" : string.Join(" / ", hits));
        }

        // ---- The startup race of ThreeSplits ----------------------------

        // ThreeSplits now and then splits A last instead of B (see M2 and
        // M21). This launches it RaceLaunches times in each of two batches,
        // each launch a fresh Terminal that the next one closes, and counts
        // which pane the third action split: first with the pointer where the
        // window appears, then with it parked outside any window, in case
        // hovering matters. M28 runs it on the mouse build, P8 on the paste
        // build, whose pane, tab and startup code are upstream's. It records
        // INFO only.
        const int RaceLaunches = 30;
        static readonly string[] RaceShapes = { "C split B", "C split A", "other", "launch failed" };

        static void M28(Ctx c)
        {
            SplitRace(c);
        }

        static void SplitRace(Ctx c)
        {
            // enableTabDragDrop: true is the default of both builds, so both
            // read the same settings as M2, and the mouse build shows its
            // grab handles.
            var cfg = MouseCfg();
            var clock = Stopwatch.StartNew();
            var outside = new Pt(H.Work.Right - 8, H.Work.Bottom - 8);
            // Where the last window appeared. The first guess is where Start
            // puts every window.
            var appeared = Session.DefaultPlace();
            foreach (var parked in new[] { false, true })
            {
                var batch = parked ? "pointer outside any window" : "pointer over the window";
                var counts = RaceShapes.ToDictionary(k => k, k => 0);
                var under = new SortedSet<string>(StringComparer.Ordinal);
                int launches = 0, overIt = 0, foreground = 0, failedInRow = 0;
                for (var i = 1; i <= RaceLaunches; i++)
                {
                    if (clock.Elapsed.TotalSeconds > 780)
                    {
                        c.Note(batch + ": stopped after " + (i - 1) + " launches, to finish within the time limit");
                        break;
                    }

                    // Over the left pane of where the last window appeared,
                    // or in the corner of the work area, away from any window.
                    var at = parked ? outside : appeared.At(0.3, 0.6);
                    Input.MoveTo(at);
                    H.Sleep(200);
                    var pos = Input.Pos();
                    var root = Native.RootAt(pos);
                    under.Add(root == IntPtr.Zero ? "no window" : Native.ClassOf(root));

                    Session s;
                    try
                    {
                        s = Session.Start(c, cfg, ThreeSplits, Ids("A", "B", "C"), 1, Ids("A", "B", "C"), null, true);
                    }
                    catch (BlockedException e)
                    {
                        counts["launch failed"]++;
                        c.Note(batch + ", launch " + i + " failed: " + e.Message);
                        if (++failedInRow >= 3) break;
                        continue;
                    }
                    failedInRow = 0;
                    launches++;
                    appeared = s.FirstRect;

                    var snap = s.Snap();
                    var p = StackOf(snap);
                    var shape = p == null || p.Bottom != "C" ? "other" : "C split " + p.Top;
                    counts[shape]++;
                    var inside = pos.X >= s.FirstRect.X && pos.X < s.FirstRect.Right && pos.Y >= s.FirstRect.Y && pos.Y < s.FirstRect.Bottom;
                    if (inside) overIt++;
                    if (s.FirstForeground) foreground++;
                    var detail = batch + ", launch " + i + ": " + shape + "; pointer " + pos + (inside ? " over" : " outside") +
                                 " the window, which appeared at " + s.FirstRect + " after " + s.FirstMs + " ms" +
                                 (s.FirstForeground ? " in the foreground" : " not in the foreground") + "; " + snap.Describe();
                    Log.W("  " + detail);
                    if (shape != "C split B") c.Note(detail);
                }

                var tally = string.Join(", ", RaceShapes.Select(k => k + ": " + counts[k]));
                var conditions = "the pointer was over the window when it appeared in " + overIt + " of " + launches +
                                 " launches, and Terminal was in the foreground then in " + foreground + "; before each launch the pointer was over " +
                                 string.Join("/", under);
                c.Note(batch + ": " + tally + "; " + conditions);
                c.Add(batch + ": which pane the third action split", "INFO", "B, in each of " + RaceLaunches + " launches", tally + " (" + conditions + ")");
            }
        }
    }
}
