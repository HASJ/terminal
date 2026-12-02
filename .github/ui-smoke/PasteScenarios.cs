// The scenarios of the paste build (dev/paste-in-line): shift+insert pastes
// the clipboard as a single line, without the multi-line paste warning. P6, P7
// and P8 run checks of the mouse build on this one, which has none of its
// changes, so a failure there can be told from what Terminal did before.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Automation;

namespace UiSmoke
{
    public static partial class Scenarios
    {
        public static List<Scenario> Paste()
        {
            return new List<Scenario>
            {
                new Scenario("P0", "Harness self-check: launch, focus, typing, clipboard, UIA", P0) { SelfCheck = true },
                new Scenario("P1", "shift+insert pastes a multi-line clipboard as one line, without a warning", P1),
                new Scenario("P2", "ctrl+shift+v without bracketed paste warns; Cancel pastes nothing", P2),
                new Scenario("P3", "Bracketed paste: shift+insert and ctrl+shift+v", P3),
                new Scenario("P4", "Right-click paste stays multi-line and warns like a plain paste", P4),
                new Scenario("P5", "The command palette lists Paste as single line and Paste", P5),
                new Scenario("P6", "Control for the mouse build's M18: text and file drags onto a pane", P6) { NeedsDragDrop = true, TimeoutSec = 240 },
                new Scenario("P7", "Control for the mouse build's M17: Esc during a tab drag along the strip", P7) { NeedsDragDrop = true },
                new Scenario("P8", "Control for the mouse build's M28: the startup race of the third split (INFO)", P8) { TimeoutSec = 900 },
            };
        }

        static void P8(Ctx c)
        {
            c.AsControl("mouse", () => SplitRace(c));
        }

        static void P6(Ctx c)
        {
            Parts(c, P6Text, P6File);
        }

        static void P6Text(Ctx c) { c.AsControl("mouse", () => TextDrop(c, PasteCfg())); }

        static void P6File(Ctx c) { c.AsControl("mouse", () => FileDrop(c, PasteCfg())); }

        static void P7(Ctx c)
        {
            c.AsControl("mouse", () => EscOnStrip(c, PasteCfg()));
        }

        static Session StartR(Ctx c, string commandline = "new-tab -p R", params string[] terms)
        {
            terms = terms.Length == 0 ? Ids("R") : terms;
            return Session.Start(c, PasteCfg(), commandline, terms, 1, terms);
        }

        static void P0(Ctx c)
        {
            var s = StartR(c);
            var snap = s.Snap();
            c.Expect("one tab with the R pane", snap.Tabs.Count == 1 && snap.TermIds == "R", "1 tab, panes [R]", snap.Describe());
            c.Expect("Terminal is the foreground window", Native.GetForegroundWindow() == s.Hwnd, "0x" + s.Hwnd.ToInt64().ToString("X"), "0x" + Native.GetForegroundWindow().ToInt64().ToString("X"));

            var ready = s.P.ReadyText("R") ?? "";
            var parts = ready.Split(' ');
            var mode = 0;
            var parsed = parts.Length > 1 && parts[1].StartsWith("0x") && int.TryParse(parts[1].Substring(2), System.Globalization.NumberStyles.HexNumber, null, out mode);
            c.Expect("the probe reads raw VT input", parsed && (mode & 0x200) != 0, "input mode with ENABLE_VIRTUAL_TERMINAL_INPUT (0x200)", ready);

            Focus(s, "R");
            c.Eq("typed keys reach the app", "hello123\r", TypeInto(s, "R", "hello123\r"));

            const string clip = "smoke-clip-\x00e9";
            Clip.Set(clip);
            c.Eq("the clipboard round-trips", clip, Clip.Get());

            Uia.Dump(s.Pid, Path.Combine(H.OutDir, "uia-dump-P0.txt"));
            Input.Glide(Need(s.Snap(), "R").Rect.Center);
            H.Sleep(300);
            c.Note("cursor over the terminal: " + Cur.Name());
        }

        static void P1(Ctx c)
        {
            var s = StartR(c);
            Focus(s, "R");
            Clip.Set(MultiLine);
            var from = s.P.Len("R");
            Input.Combo("shift+insert");
            var w = WatchPaste(c, s, "R", from, "a b c", 2500);
            c.Expect("no multi-line paste warning", !w.Dialog, "no warning", w.Dialog ? "the warning dialog appeared" : "no warning");
            if (w.Dialog)
            {
                AnswerDialog(s, "Paste anyway");
                w.Delta = s.P.WaitDelta("R", from, "a b c", 2000);
            }
            c.Eq("the app receives the clipboard as one line", "a b c", w.Delta);
        }

        static void P2(Ctx c)
        {
            var s = StartR(c);
            Focus(s, "R");
            Clip.Set(MultiLine);
            var from = s.P.Len("R");
            Input.Combo("ctrl+shift+v");
            var dialog = WaitFor(s, "Paste anyway", ControlType.Button, 4000);
            if (!c.Expect("ctrl+shift+v shows the multi-line paste warning", dialog != null, "a dialog with a Paste anyway button", dialog == null ? "no dialog within 4 s; the app received " + Text.Vis(s.P.Delta("R", from)) : "dialog shown"))
            {
                return;
            }
            c.Shot("warning");
            c.Eq("nothing is pasted while the warning is open", "", s.P.Delta("R", from));
            var cancel = Uia.Find(s.Pid, "Cancel", ControlType.Button);
            if (cancel == null)
            {
                c.Blocked("Cancel closes the warning", "a Cancel button", "no Cancel button in the UIA tree");
                return;
            }
            Uia.Click(cancel);
            H.Sleep(800);
            c.Expect("the warning closes", Uia.Find(s.Pid, "Paste anyway", ControlType.Button) == null, "no dialog", Uia.Find(s.Pid, "Paste anyway", ControlType.Button) == null ? "no dialog" : "the dialog is still open");
            c.Eq("nothing is pasted after Cancel", "", s.P.Delta("R", from));
        }

        static void P3(Ctx c)
        {
            var s = StartR(c, "new-tab -p RB", "RB");
            var ready = s.P.ReadyText("RB") ?? "";
            c.Expect("the app turned bracketed paste on", ready.Contains("bracketed"), "a probe started with --bracketed", ready);
            Focus(s, "RB");
            Clip.Set(MultiLine);

            var from = s.P.Len("RB");
            Input.Combo("shift+insert");
            var expect = ESC + "[200~a b c" + ESC + "[201~";
            var w = WatchPaste(c, s, "RB", from, expect, 2500);
            c.Expect("shift+insert: no warning", !w.Dialog, "no warning", w.Dialog ? "the warning dialog appeared" : "no warning");
            if (w.Dialog) AnswerDialog(s, "Cancel");
            c.Eq("shift+insert: one line, bracketed", expect, w.Delta);

            from = s.P.Len("RB");
            Input.Combo("ctrl+shift+v");
            expect = ESC + "[200~a\rb\rc" + ESC + "[201~";
            w = WatchPaste(c, s, "RB", from, expect, 2500);
            c.Expect("ctrl+shift+v: no warning", !w.Dialog, "no warning", w.Dialog ? "the warning dialog appeared" : "no warning");
            if (w.Dialog) AnswerDialog(s, "Cancel");
            c.Eq("ctrl+shift+v: the lines, bracketed", expect, w.Delta);
        }

        static void P4(Ctx c)
        {
            var s = StartR(c, "new-tab -p R ; split-pane -V -p RB", "R", "RB");
            Clip.Set(MultiLine);

            var r = Need(s.Snap(), "R");
            var from = s.P.Len("R");
            Input.Click(r.Rect.Center, Btn.Right);
            var dialog = WaitFor(s, "Paste anyway", ControlType.Button, 4000);
            if (c.Expect("right-click paste of several lines warns", dialog != null, "the multi-line paste warning", dialog == null ? "no warning within 4 s; the app received " + Text.Vis(s.P.Delta("R", from)) : "warning shown"))
            {
                c.Shot("warning");
                c.Eq("nothing is pasted before the warning is answered", "", s.P.Delta("R", from));
                Uia.Click(dialog);
                H.WaitUntil(() => Uia.Find(s.Pid, "Paste anyway", ControlType.Button) == null, 3000);
                c.Eq("Paste anyway pastes the lines", "a\rb\rc", s.P.WaitDelta("R", from, "a\rb\rc", 3000));
            }

            var rb = Need(s.Snap(), "RB");
            from = s.P.Len("RB");
            Input.Click(rb.Rect.Center, Btn.Right);
            var expect = ESC + "[200~a\rb\rc" + ESC + "[201~";
            var w = WatchPaste(c, s, "RB", from, expect, 2500);
            c.Expect("bracketed right-click paste: no warning", !w.Dialog, "no warning", w.Dialog ? "the warning dialog appeared" : "no warning");
            if (w.Dialog) AnswerDialog(s, "Cancel");
            c.Eq("bracketed right-click paste keeps the lines", expect, w.Delta);
        }

        static void P5(Ctx c)
        {
            var s = StartR(c);
            Focus(s, "R");
            Clip.Set(MultiLine);
            var names = Palette(s, "paste");
            c.Shot("palette");
            var list = string.Join(" | ", names);
            c.Expect("the palette lists Paste as single line", names.Contains("Paste as single line"), "an item named \"Paste as single line\"", list);
            c.Expect("the palette still lists Paste", names.Contains("Paste"), "an item named \"Paste\"", list);

            var item = Uia.Find(s.Pid, "Paste as single line", ControlType.ListItem);
            if (item == null)
            {
                Input.Tap(Input.VK_ESCAPE);
                c.Blocked("Paste as single line from the palette", "\"a b c\" reaches the app", "no such item to click");
                return;
            }
            var from = s.P.Len("R");
            Uia.Click(item);
            var w = WatchPaste(c, s, "R", from, "a b c", 2500);
            c.Expect("the palette command: no warning", !w.Dialog, "no warning", w.Dialog ? "the warning dialog appeared" : "no warning");
            if (w.Dialog) AnswerDialog(s, "Cancel");
            c.Eq("the palette command pastes one line", "a b c", w.Delta);
        }
    }
}
