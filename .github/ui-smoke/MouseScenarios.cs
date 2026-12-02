// The scenarios of the mouse build (dev/tab-split-mouse): the splitter between
// panes, the grab handle of a pane, and dragging tabs and panes onto tab
// headers, the tab strip and the content of a tab.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Automation;

namespace UiSmoke
{
    public static partial class Scenarios
    {
        public static List<Scenario> Mouse()
        {
            return new List<Scenario>
            {
                new Scenario("M0", "Harness self-check: two panes, focus, typing, UIA", M0) { SelfCheck = true },
                new Scenario("M1", "The splitter shows a resize cursor, and the cursor comes back off it", M1),
                new Scenario("M2", "Dragging the splitter resizes the panes", M2),
                new Scenario("M3", "Dragging a tab to the end of the strip reorders the tabs", M3) { NeedsDragDrop = true },
                new Scenario("M4", "Dropping a tab on the middle of another tab's header merges them", M4) { NeedsDragDrop = true },
                new Scenario("M5", "Spring-loaded tab switch, then the content drop zones and their preview", M5) { NeedsDragDrop = true, TimeoutSec = 420 },
                new Scenario("M6", "Dropping a tab onto its own content changes nothing", M6) { NeedsDragDrop = true },
                new Scenario("M7", "Pane handle: a click focuses the pane, a drag to the strip makes a tab", M7) { NeedsDragDrop = true },
                new Scenario("M8", "Dragging a pane to an edge of its own tab", M8) { NeedsDragDrop = true, TimeoutSec = 240 },
                new Scenario("M9", "Dragging a pane to another tab", M9) { NeedsDragDrop = true, TimeoutSec = 240 },
                new Scenario("M10", "Move pane to new tab, from the palette and the context menu", M10) { TimeoutSec = 300 },
                new Scenario("M11", "enableTabDragDrop: false turns the drags off, but not the splitter", M11),
                new Scenario("M12", "Dragging a tab to another window", M12) { NeedsDragDrop = true, TimeoutSec = 360 },
                new Scenario("M13", "Zoomed target, read-only pane, and the settings tab", M13) { NeedsDragDrop = true, TimeoutSec = 360 },
                new Scenario("M14", "Esc, or a release outside the window, ends a splitter drag", M14) { TimeoutSec = 240 },
                new Scenario("M15", "The split ratio survives a window resize", M15),
                new Scenario("M16", "The resize cursor goes when the splitter under it goes", M16) { TimeoutSec = 240 },
                new Scenario("M17", "Esc after a spring-loaded tab switch goes back and moves nothing", M17) { NeedsDragDrop = true, TimeoutSec = 240 },
                new Scenario("M18", "A text or file drag onto a pane still pastes, with no drop preview", M18) { NeedsDragDrop = true, TimeoutSec = 240 },
                new Scenario("M19", "A pane dropped outside its window, or on another window, stays", M19) { NeedsDragDrop = true, TimeoutSec = 240 },
                new Scenario("M20", "A pane dropped on the strip makes one tab at the drop position", M20) { NeedsDragDrop = true, TimeoutSec = 300 },
                new Scenario("M21", "Move pane to new tab with the focus on a parent pane", M21) { TimeoutSec = 240 },
                new Scenario("M22", "enableTabDragDrop toggled while Terminal runs", M22) { NeedsDragDrop = true, TimeoutSec = 300 },
                new Scenario("M23", "Zoomed source: a tab dragged away, a pane moved out by the command", M23) { NeedsDragDrop = true, TimeoutSec = 240 },
                new Scenario("M24", "Scratchpad, snippets and markdown panes: resize, move, merge", M24) { NeedsDragDrop = true, TimeoutSec = 420 },
                new Scenario("M25", "Not elevated: M3, M4 and M7 with Terminal started as a basic user", M25) { NeedsDragDrop = true, TimeoutSec = 360 },
                new Scenario("M26", "What Narrator is told after a merge or a pane move", M26) { NeedsDragDrop = true, TimeoutSec = 480 },
                new Scenario("M27", "The splitter and the grab handle are no tab stops", M27) { TimeoutSec = 240 },
                new Scenario("M28", "How often the startup race makes the third split split A (INFO)", M28) { TimeoutSec = 900 },
            };
        }

        const string TwoPanes = "new-tab -p A ; split-pane -V -p B";
        const string TwoTabs = "new-tab -p A ; split-pane -V -p B ; new-tab -p C ; focus-tab -t 0";
        // The third action splits whichever pane is active by then. That is B,
        // but now and then a startup race has made A active again (see M28),
        // so read which panes are stacked from the layout (StackOf).
        const string ThreeSplits = "new-tab -p A ; split-pane -V -p B ; split-pane -H -p C";

        // The panes of ThreeSplits: the one with the whole height, and the two
        // stacked beside it, the upper one first.
        sealed class StackedPair
        {
            public string Whole, Top, Bottom;
            public override string ToString() { return Top + " above " + Bottom + ", whole: " + Whole; }
        }

        // Null when A, B and C aren't two stacked panes beside a third.
        static StackedPair StackOf(Snap s)
        {
            var t = Ids("A", "B", "C").Select(s.T).ToArray();
            if (t.Any(x => x == null)) return null;
            var whole = t.OrderByDescending(x => x.Rect.H).First();
            var pair = t.Where(x => x != whole).OrderBy(x => x.Rect.Y).ToArray();
            var stacked = Math.Abs(pair[0].Rect.X - pair[1].Rect.X) <= 6 && pair[0].Rect.Bottom <= pair[1].Rect.Y + 6;
            var beside = pair.All(x => x.Rect.Right <= whole.Rect.X + 6 || x.Rect.X >= whole.Rect.Right - 6);
            var taller = pair.All(x => whole.Rect.H > x.Rect.H * 3 / 2);
            return stacked && beside && taller ? new StackedPair { Whole = whole.Id, Top = pair[0].Id, Bottom = pair[1].Id } : null;
        }

        static TabInfo TabAt(Snap s, int i)
        {
            if (i < 0 || i >= s.Tabs.Count) throw new BlockedException("there is no tab " + (i + 1) + ": " + s.Describe());
            return s.Tabs[i];
        }

        static int WindowsAfter(int ms)
        {
            H.WaitUntil(() => Windows() > 1, ms);
            return Windows();
        }

        // The panes of every tab, as "A | B,C", by showing one tab after the other.
        static string Layout(Session s)
        {
            var snap = s.Snap();
            var selected = snap.SelectedIndex;
            var parts = new List<string>();
            for (var i = 0; i < snap.Tabs.Count && i < 8; i++)
            {
                parts.Add(ShowTab(s, i).TermIds);
            }
            if (selected >= 0 && snap.Tabs.Count > 1) ShowTab(s, selected);
            return string.Join(" | ", parts);
        }

        static string CursorAt(Pt p)
        {
            Input.Glide(p);
            Input.MoveTo(p.Offset(1, 0));
            Input.MoveTo(p);
            H.Sleep(350);
            var name = Cur.Name();
            // For a few seconds after a process starts (Terminal, a probe),
            // Windows shows the arrow with a busy circle in place of the
            // arrow. Terminal never asks for that cursor itself, so wait it out.
            if (name == "APPSTARTING")
            {
                H.WaitUntil(() =>
                {
                    Input.MoveTo(p.Offset(1, 0));
                    Input.MoveTo(p);
                    H.Sleep(100);
                    name = Cur.Name();
                    return name != "APPSTARTING";
                }, 7000, 250);
                Log.W("cursor at " + p + ": APPSTARTING (the feedback of a process start), then " + name);
            }
            return name;
        }

        static string Rects(Snap s, params string[] ids)
        {
            return string.Join(" ", ids.Select(i => i + (s.T(i) == null ? "(missing)" : s.T(i).Rect.ToString())));
        }

        // Types `text` into whatever has the keyboard focus, without a click,
        // and says which of the apps got it.
        static string WhoGets(Session s, IntPtr hwnd, string text, params string[] ids)
        {
            var front = Native.GetForegroundWindow() == hwnd;
            if (!front) s.Front(hwnd);
            var from = ids.ToDictionary(i => i, i => s.P.Len(i));
            Input.Type(text);
            H.WaitUntil(() => ids.Any(i => s.P.Delta(i, from[i]).Length >= text.Length), 3000, 100);
            H.Sleep(400);
            var got = ids.Where(i => s.P.Delta(i, from[i]).Length > 0).Select(i => i + " got " + Text.Vis(s.P.Delta(i, from[i]))).ToList();
            return (got.Count == 0 ? "nobody" : string.Join(", ", got)) + (front ? "" : " (the window was brought to the front first, without a click)");
        }

        // After a merge or a move, typed keys (no click) reach the moved pane
        // `target` and none of `others`.
        static void ExpectKeys(Ctx c, Session s, IntPtr hwnd, string label, string target, string[] others, string text)
        {
            var front = Native.GetForegroundWindow() == hwnd;
            if (!front) s.Front(hwnd);
            var ids = new[] { target }.Concat(others).ToArray();
            var from = ids.ToDictionary(i => i, i => s.P.Len(i));
            Input.Type(text);
            H.WaitUntil(() => ids.Any(i => s.P.Delta(i, from[i]).Length >= text.Length), 3000, 100);
            H.Sleep(400);
            var got = s.P.Delta(target, from[target]);
            var stray = others.Where(o => s.P.Delta(o, from[o]).Length > 0).Select(o => o + " got " + Text.Vis(s.P.Delta(o, from[o]))).ToList();
            c.Expect(label + ": the keyboard focus is in the moved pane " + target, got == text && stray.Count == 0,
                     "typed keys (no click) reach " + target + " only",
                     target + " got " + Text.Vis(got) + (stray.Count > 0 ? "; " + string.Join("; ", stray) : "") +
                     (front ? "" : "; the window was not in the foreground and was brought there without a click"));
        }

        static void M0(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), TwoPanes, Ids("A", "B"), 1, Ids("A", "B"));
            var snap = s.Snap();
            var a = Need(snap, "A");
            var b = Need(snap, "B");
            c.Expect("one tab with panes A and B", snap.Tabs.Count == 1 && snap.TermIds == "A,B", "1 tab, panes [A,B]", snap.Describe());
            c.Expect("A is left of B", a.Rect.Right <= b.Rect.X + 2 && Near(a.Rect.Y, b.Rect.Y, 3), "A left of B, same top", Rects(snap, "A", "B"));
            c.Expect("Terminal is the foreground window", Native.GetForegroundWindow() == s.Hwnd, "0x" + s.Hwnd.ToInt64().ToString("X"), "0x" + Native.GetForegroundWindow().ToInt64().ToString("X"));
            ExpectAlive(c, s, Pids(s, "A", "B"));

            Focus(s, "B");
            var fromA = s.P.Len("A");
            c.Eq("keys reach the pane clicked last (B)", "q1", TypeInto(s, "B", "q1"));
            c.Eq("the other pane (A) gets nothing", "", s.P.Delta("A", fromA));
            Focus(s, "A");
            var fromB = s.P.Len("B");
            c.Eq("a click moves the focus to A", "q2", TypeInto(s, "A", "q2"));
            c.Eq("then B gets nothing", "", s.P.Delta("B", fromB));

            c.Note("Terminal drag and drop possible here: " + H.CanDragDrop + "; cursor over A: " + CursorAt(a.Rect.Center));
            Uia.Dump(s.Pid, Path.Combine(H.OutDir, "uia-dump-M0.txt"));
        }

        static void M1(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), TwoPanes, Ids("A", "B"), 1, Ids("A", "B"));
            var snap = s.Snap();
            var a = Need(snap, "A");
            var b = Need(snap, "B");
            var baseA = CursorAt(a.Rect.Center);
            var baseB = CursorAt(b.Rect.Center);
            c.Note("cursor over A " + baseA + ", over B " + baseB);
            if (baseA.StartsWith("none") || baseA.StartsWith("error"))
            {
                c.Blocked("cursor", "GetCursorInfo reports the cursor", baseA);
                return;
            }

            var vb = VSplit(a, b);
            var seen = new List<string>();
            foreach (var d in new[] { 0, -3, 3 })
            {
                seen.Add(d + "px:" + CursorAt(vb.Offset(d, 0)));
                if (d == 0) c.Shot("on-vertical-splitter");
            }
            c.Expect("SIZEWE on the splitter between panes side by side", seen.All(x => x.EndsWith(":SIZEWE")), "SIZEWE at the boundary " + vb + " and 3 px either side", string.Join(", ", seen));
            var back = CursorAt(b.Rect.Center);
            c.Expect("the cursor comes back over B", back == baseB, baseB, back);
            back = CursorAt(a.Rect.Center);
            c.Expect("the cursor comes back over A", back == baseA, baseA, back);

            s = Session.Start(c, MouseCfg(), "new-tab -p A ; split-pane -H -p C", Ids("A", "C"), 1, Ids("A", "C"));
            snap = s.Snap();
            a = Need(snap, "A");
            var cc = Need(snap, "C");
            baseA = CursorAt(a.Rect.Center);
            var baseC = CursorAt(cc.Rect.Center);
            var hb = HSplit(a, cc);
            seen.Clear();
            foreach (var d in new[] { 0, -3, 3 })
            {
                seen.Add(d + "px:" + CursorAt(hb.Offset(0, d)));
                if (d == 0) c.Shot("on-horizontal-splitter");
            }
            c.Expect("SIZENS on the splitter between panes on top of each other", seen.All(x => x.EndsWith(":SIZENS")), "SIZENS at the boundary " + hb + " and 3 px either side", string.Join(", ", seen));
            back = CursorAt(cc.Rect.Center);
            c.Expect("the cursor comes back over C", back == baseC, baseC, back);
            back = CursorAt(a.Rect.Center);
            c.Expect("the cursor comes back over A (top)", back == baseA, baseA, back);
        }

        static void M2(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), TwoPanes, Ids("A", "B"), 1, Ids("A", "B"));
            var s0 = s.Snap();
            var a0 = Need(s0, "A").Rect;
            var b0 = Need(s0, "B").Rect;
            var vb = VSplit(Need(s0, "A"), Need(s0, "B"));
            Snap mid = null;
            Input.Drag(vb, vb.Offset(-100, 0), new DragPlan
            {
                HoverMs = 300,
                AtTarget = () => { mid = s.Snap(); c.Shot("splitter-mid-drag"); },
            });
            var s1 = s.Snap();
            var a1 = Need(s1, "A").Rect;
            var b1 = Need(s1, "B").Rect;
            var live = mid != null && mid.T("A") != null ? mid.T("A").Rect.W - a0.W : (int?)null;
            c.Expect("the panes resize while the splitter is dragged", live.HasValue && live.Value < -50, "A more than 50 px narrower before the release", live.HasValue ? "A " + live.Value + " px" : "no snapshot of A");
            c.Expect("A follows the splitter", Near(a1.W - a0.W, -100, 20), "A 100 px narrower (+-20)", "A " + (a1.W - a0.W) + " px: " + a0 + " -> " + a1);
            c.Expect("B's left edge follows the splitter", Near(b1.X - b0.X, -100, 20), "B's left edge 100 px further left (+-20)", b0 + " -> " + b1);
            c.Expect("B's right edge stays", Near(b1.Right, b0.Right, 3), b0.Right.ToString(), b1.Right.ToString());

            vb = VSplit(Need(s1, "A"), Need(s1, "B"));
            Input.Drag(vb, vb.Offset(-80, 0), new DragPlan { Button = Btn.Right, HoverMs = 200 });
            Input.Tap(Input.VK_ESCAPE);
            var s2 = s.Snap();
            c.Expect("a right-button drag of the splitter does nothing", s2.SameLayout(s1, 2), Rects(s1, "A", "B"), Rects(s2, "A", "B"));

            Focus(s, "A");
            var before = Need(s.Snap(), "A").Rect;
            Input.Combo("alt+shift+right");
            H.Sleep(600);
            var after = Need(s.Snap(), "A").Rect;
            c.Expect("alt+shift+right still resizes the panes", after.W - before.W > 5, "A more than 5 px wider", before + " -> " + after);

            var s3 = s.Snap();
            vb = VSplit(Need(s3, "A"), Need(s3, "B"));
            var win = Native.WindowRect(s.Hwnd);
            Input.Drag(vb, new Pt(Math.Max(H.Work.X + 2, win.X - 60), vb.Y), new DragPlan { HoverMs = 300, AtTarget = () => c.Shot("splitter-past-left-edge") });
            var s4 = s.Snap();
            var a4 = s4.T("A");
            c.Expect("past the left edge, A shrinks but stays", a4 != null && a4.Rect.W > 0 && a4.Rect.W <= H.Dip(200), "0 < A's width <= " + H.Dip(200) + " px", a4 == null ? "A is not in the UIA tree: " + s4.Describe() : a4.Rect.ToString());
            if (a4 != null && s4.T("B") != null)
            {
                vb = VSplit(a4, s4.T("B"));
                Input.Drag(vb, new Pt(Math.Min(H.Work.Right - 2, win.Right + 60), vb.Y), new DragPlan { HoverMs = 300, AtTarget = () => c.Shot("splitter-past-right-edge") });
                var s5 = s.Snap();
                var b5 = s5.T("B");
                c.Expect("past the right edge, B shrinks but stays", b5 != null && b5.Rect.W > 0 && b5.Rect.W <= H.Dip(200), "0 < B's width <= " + H.Dip(200) + " px", b5 == null ? "B is not in the UIA tree: " + s5.Describe() : b5.Rect.ToString());
            }
            else
            {
                c.Blocked("past the right edge, B shrinks but stays", "a splitter to drag", "the previous step lost a pane");
            }

            s = Session.Start(c, MouseCfg(), ThreeSplits, Ids("A", "B", "C"), 1, Ids("A", "B", "C"));
            var n0 = s.Snap();
            var p = StackOf(n0);
            if (p == null)
            {
                c.Blocked("the nested splitter", "two panes stacked beside a third", n0.Describe());
                return;
            }
            c.Note("stacked: " + p);
            var hb = HSplit(Need(n0, p.Top), Need(n0, p.Bottom));
            Input.Drag(hb, hb.Offset(0, -60), new DragPlan { HoverMs = 300, AtTarget = () => c.Shot("nested-splitter") });
            var n1 = s.Snap();
            var dTop = Need(n1, p.Top).Rect.H - Need(n0, p.Top).Rect.H;
            var dBottom = Need(n1, p.Bottom).Rect.H - Need(n0, p.Bottom).Rect.H;
            c.Expect("the nested splitter shrinks the upper pane", Near(dTop, -60, 24), p.Top + " 60 px shorter (+-24)", p.Top + " " + dTop + " px: " + Rects(n0, p.Top) + " -> " + Rects(n1, p.Top));
            c.Expect("the nested splitter grows the lower pane", Near(dBottom, 60, 24), p.Bottom + " 60 px taller (+-24)", p.Bottom + " " + dBottom + " px: " + Rects(n0, p.Bottom) + " -> " + Rects(n1, p.Bottom));
            c.Expect("the pane beside them is unchanged", Need(n1, p.Whole).Rect.Same(Need(n0, p.Whole).Rect, 3), Rects(n0, p.Whole), Rects(n1, p.Whole));
        }

        static void M3(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), "new-tab -p A ; new-tab -p B ; new-tab -p C ; focus-tab -t 0", Ids("A", "B", "C"), 3, Ids("A"));
            var s0 = s.Snap();
            c.Expect("the tabs start as A, B, C", s0.TabNames == "A,B,C", "A,B,C", s0.TabNames);
            var pids = Pids(s, "A", "B", "C");
            Input.Drag(NeedTab(s0, "A").Rect.Center, NeedTab(s0, "C").Rect.At(0.92, 0.5), new DragPlan
            {
                HoverMs = 500,
                AtTarget = () => { c.Note("cursor while over the end of C: " + Cur.Name()); c.Shot("over-end-of-C"); },
            });
            var s1 = s.Snap();
            c.Expect("A moved to the end", s1.TabNames == "B,C,A", "B,C,A", s1.TabNames);
            c.Expect("no tabs merged", s1.Tabs.Count == 3, "3 tabs", s1.Describe());
            var n = WindowsAfter(1500);
            c.Expect("no window torn out", n == 1, "1 window", n + " windows");
            ExpectAlive(c, s, pids);
        }

        static void M4(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), "new-tab -p A ; new-tab -p B", Ids("A", "B"), 2, Ids("B"));
            var s0 = s.Snap();
            var pids = Pids(s, "A", "B");
            Input.Drag(NeedTab(s0, "B").Rect.Center, NeedTab(s0, "A").Rect.Center, new DragPlan
            {
                HoverMs = 300,
                AtTarget = () => { c.Note("cursor over the middle of A's header: " + Cur.Name()); c.Shot("over-A-header"); },
            });
            var s1 = s.Snap();
            c.Expect("the tabs merged into one", s1.Tabs.Count == 1, "1 tab", s1.Describe());
            c.Expect("the tab has panes A and B", s1.TermIds == "A,B", "A,B", s1.TermIds);
            var a = s1.T("A");
            var b = s1.T("B");
            c.Expect("B is split to the right of A", a != null && b != null && b.Rect.X >= a.Rect.Right - 2 && Near(a.Rect.Y, b.Rect.Y, 3), "B right of A", Rects(s1, "A", "B"));
            ExpectKeys(c, s, s.Hwnd, "after the merge", "B", Ids("A"), "k4");
            var n = WindowsAfter(1500);
            c.Expect("one window", n == 1, "1 window", n + " windows");
            ExpectAlive(c, s, pids);
        }

        static readonly string[] Zones = { "left", "right", "top", "bottom", "centre" };

        static void M5(Ctx c)
        {
            var first = true;
            foreach (var zone in Zones)
            {
                try
                {
                    M5Zone(c, zone, first);
                }
                catch (BlockedException e)
                {
                    c.Blocked(zone + ": harness", "the drop can be set up and observed", e.Message);
                }
                first = false;
            }

            // The same zones for a tab of another window, which is dropped
            // onto the content of the tab that window shows, without a
            // spring-load: the zones get tested even when the spring-load
            // doesn't work.
            foreach (var zone in Zones)
            {
                try
                {
                    M5ZoneFromWindow(c, zone);
                }
                catch (BlockedException e)
                {
                    c.Blocked("from window 2, " + zone + ": harness", "the drop can be set up and observed", e.Message);
                }
            }
        }

        static Pt ZonePoint(Rc content, string zone)
        {
            switch (zone)
            {
                case "left": return content.At(0.08, 0.5);
                case "right": return content.At(0.92, 0.5);
                case "top": return content.At(0.5, 0.08);
                case "bottom": return content.At(0.5, 0.92);
                default: return content.At(0.42, 0.55);
            }
        }

        // Judges a drop of B onto a tab with A and C (C active) in `zone`:
        // the preview from the screenshots before and while over the zone
        // (`mid` is the tab as it was shown then), and where B ended up (`f`).
        static void JudgeZone(Ctx c, string label, string zone, Snap mid, Bitmap baseline, Bitmap preview, Snap f)
        {
            var mA = mid.T("A").Rect;
            var mC = mid.T("C").Rect;
            var area = mid.Content;
            Rc where, elsewhere;
            switch (zone)
            {
                case "left": where = area.LeftHalf; elsewhere = area.RightHalf; break;
                case "right": where = area.RightHalf; elsewhere = area.LeftHalf; break;
                case "top": where = area.TopHalf; elsewhere = area.BottomHalf; break;
                case "bottom": where = area.BottomHalf; elsewhere = area.TopHalf; break;
                default: where = mC.W >= mC.H ? mC.RightHalf : mC.BottomHalf; elsewhere = mA; break;
            }
            if (baseline != null && preview != null)
            {
                ExpectPreview(c, label + ": the preview shows where the tab goes",
                              Shots.ChangedFraction(baseline, preview, where.Inset(0.12)),
                              Shots.ChangedFraction(baseline, preview, elsewhere.Inset(0.12)), where, elsewhere);
            }
            else
            {
                c.Blocked(label + ": the preview shows where the tab goes", "two screenshots", "a screenshot is missing");
            }

            c.Expect(label + ": one tab is left", f.Tabs.Count == 1, "1 tab", f.Describe());
            c.Expect(label + ": it has A, B and C", f.TermIds == "A,B,C", "A,B,C", f.TermIds);
            var b = f.T("B");
            if (b == null) return;
            var r = b.Rect;
            var tx = Math.Max(16, area.W / 25);
            var ty = Math.Max(16, area.H / 25);
            bool ok;
            string expected;
            switch (zone)
            {
                case "left":
                    ok = Near(r.X, area.X, tx) && Near(r.W, area.W / 2, area.W / 10) && Near(r.H, area.H, ty);
                    expected = "B in the left half of " + area + ", full height";
                    break;
                case "right":
                    ok = Near(r.Right, area.Right, tx) && Near(r.W, area.W / 2, area.W / 10) && Near(r.H, area.H, ty);
                    expected = "B in the right half of " + area + ", full height";
                    break;
                case "top":
                    ok = Near(r.Y, area.Y, ty) && Near(r.H, area.H / 2, area.H / 10) && Near(r.W, area.W, tx);
                    expected = "B in the top half of " + area + ", full width";
                    break;
                case "bottom":
                    ok = Near(r.Bottom, area.Bottom, ty) && Near(r.H, area.H / 2, area.H / 10) && Near(r.W, area.W, tx);
                    expected = "B in the bottom half of " + area + ", full width";
                    break;
                default:
                    var half = mC.W >= mC.H ? mC.RightHalf : mC.BottomHalf;
                    ok = Near(r.X, half.X, tx) && Near(r.Y, half.Y, ty) && Near(r.Right, half.Right, tx) && Near(r.Bottom, half.Bottom, ty);
                    expected = "B in " + half + ", the half of the active pane C " + mC;
                    break;
            }
            c.Expect(label + ": B is where the zone says", ok, expected, Rects(f, "A", "B", "C"));
            if (zone == "centre")
            {
                var a = f.T("A");
                c.Expect(label + ": A is unchanged", a != null && a.Rect.Same(mA, 3), mA.ToString(), Rects(f, "A"));
            }
        }

        static void M5ZoneFromWindow(Ctx c, string zone)
        {
            var label = "from window 2, " + zone;
            Rc p1, p2;
            TwoWindowPlaces(out p1, out p2);
            var s = Session.Start(c, MouseCfg(), "new-tab -p A ; split-pane -V -p C", Ids("A", "C"), 1, Ids("A", "C"), p1);
            var w1 = s.Hwnd;
            var w2 = OpenSecondWindow(c, s, label, p2);
            var pids = Pids(s, "A", "B", "C");
            var a0 = s.Snap(w1);
            var b0 = s.Snap(w2);
            if (a0.TermIds != "A,C") throw new BlockedException("window 1 does not show A and C: " + a0.Describe());
            H.Sleep(300);
            Bitmap baseline = Shots.Grab(), preview = null;
            try
            {
                c.Save(baseline, "window-" + zone + "-before");
                Input.Drag(TabAt(b0, 0).Rect.Center, ZonePoint(a0.Content, zone), new DragPlan
                {
                    HoverMs = 700,
                    AtTarget = () =>
                    {
                        preview = Shots.Grab();
                        c.Save(preview, "window-" + zone + "-preview");
                    },
                });
                H.WaitUntil(() => Windows() == 1, 4000);
                var n = Windows();
                c.Expect(label + ": window 2 closes", n == 1, "1 window", n + " windows");
                JudgeZone(c, label, zone, a0, baseline, preview, s.Snap(w1));
                ExpectKeys(c, s, w1, label, "B", Ids("A", "C"), "w" + zone.Substring(0, 2));
                ExpectAlive(c, s, pids);
            }
            finally
            {
                baseline.Dispose();
                if (preview != null) preview.Dispose();
            }
        }

        // Judges the preview overlay from the share of changed pixels where it
        // should be and where it should not be. Unclear numbers are BLOCKED.
        static void ExpectPreview(Ctx c, string name, double inside, double outside, Rc where, Rc elsewhere)
        {
            var expected = ">= 50% of the pixels change in " + where + ", <= 20% in " + elsewhere;
            var observed = string.Format("{0:P0} changed in {1}, {2:P0} in {3}", inside, where, outside, elsewhere);
            if (double.IsNaN(inside) || double.IsNaN(outside)) c.Blocked(name, expected, observed);
            else if (inside >= 0.5 && outside <= 0.2) c.Add(name, "PASS", expected, observed);
            else if ((inside < 0.05 && outside < 0.05) || (inside < 0.2 && outside >= 0.5)) c.Expect(name, false, expected, observed);
            else c.Blocked(name, expected, observed + " (unclear)");
        }

        static void M5Zone(Ctx c, string zone, bool first)
        {
            var s = Session.Start(c, MouseCfg(), "new-tab -p A ; split-pane -V -p C ; new-tab -p B", Ids("A", "C", "B"), 2, Ids("B"));
            var s0 = s.Snap();
            var t1 = TabAt(s0, 0);
            var t2 = TabAt(s0, 1);
            var cr = s0.Content;
            var pids = Pids(s, "A", "B", "C");
            Snap mid = null;
            Bitmap baseline = null, preview = null;
            string early = null;
            long earlyMs = -1;

            var plan = new DragPlan { HoverMs = 600 };
            if (first)
            {
                plan.Via.Add(new Via(t1.Rect.Center, 250, ms =>
                {
                    var t = Stopwatch.StartNew();
                    early = Uia.SelectedTabName(s.Hwnd);
                    earlyMs = ms + t.ElapsedMilliseconds;
                }));
            }
            plan.Via.Add(new Via(t1.Rect.Center.Offset(1, 0), first ? 900 : 1100, ms =>
            {
                mid = s.Snap();
                baseline = Shots.Grab();
                c.Save(baseline, zone + "-spring-loaded");
            }));

            var target = ZonePoint(cr, zone);
            plan.AtTarget = () =>
            {
                preview = Shots.Grab();
                c.Save(preview, zone + "-preview");
            };
            Input.Drag(t2.Rect.Center, target, plan);

            try
            {
                if (first)
                {
                    if (early == "B") c.Add("spring-load waits", "PASS", "tab B still selected 250 ms into the hover", "still B after " + earlyMs + " ms");
                    else if (early != null && earlyMs < 450) c.Expect("spring-load waits", false, "tab B still selected 250 ms into the hover", "already " + early + " after " + earlyMs + " ms");
                    else c.Blocked("spring-load waits", "tab B still selected 250 ms into the hover", "inconclusive: " + (early ?? "no tab") + " after " + earlyMs + " ms");
                }

                var switched = mid != null && mid.SelectedIndex == 0 && mid.TermIds == "A,C";
                c.Expect(zone + ": hovering over tab 1 shows it", switched, "tab 1 selected, panes A and C shown", mid == null ? "no snapshot" : mid.Describe());
                if (!switched)
                {
                    var after = s.Snap();
                    c.Blocked(zone + ": the drop", "a drop onto tab 1's content", "tab 1 was not shown, so the drop went onto B's own content; afterwards " + after.Describe());
                    return;
                }

                JudgeZone(c, zone, zone, mid, baseline, preview, s.Snap());
                ExpectKeys(c, s, s.Hwnd, zone, "B", Ids("A", "C"), "s" + zone.Substring(0, 2));
                ExpectAlive(c, s, pids);
            }
            finally
            {
                if (baseline != null) baseline.Dispose();
                if (preview != null) preview.Dispose();
            }
        }

        static void M6(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), "new-tab -p A ; new-tab -p B", Ids("A", "B"), 2, Ids("B"));
            var s0 = s.Snap();
            var pids = Pids(s, "A", "B");
            Input.Drag(NeedTab(s0, "B").Rect.Center, s0.Content.Center, new DragPlan { HoverMs = 700, AtTarget = () => c.Shot("over-own-content") });
            var s1 = s.Snap();
            var n = WindowsAfter(1500);
            c.Expect("the tabs stay A, B", s1.TabNames == "A,B", "A,B", s1.Describe());
            c.Expect("B is still shown, alone", s1.SelectedIndex == 1 && s1.TermIds == "B", "tab B selected with pane B", s1.Describe());
            c.Expect("no window torn out", n == 1, "1 window", n + " windows");
            ExpectAlive(c, s, pids);

            s = Session.Start(c, MouseCfg(), "new-tab -p A", Ids("A"), 1, Ids("A"));
            s0 = s.Snap();
            Input.Drag(NeedTab(s0, "A").Rect.Center, s0.Content.Center, new DragPlan { HoverMs = 700, AtTarget = () => c.Shot("single-over-own-content") });
            s1 = s.Snap();
            n = WindowsAfter(1500);
            c.Expect("a single tab dropped onto its content stays", n == 1 && s1.Tabs.Count == 1 && s1.TermIds == "A", "1 window, 1 tab with A", n + " windows, " + s1.Describe());
            ExpectAlive(c, s, Pids(s, "A"));
        }

        static void M7(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), TwoPanes, Ids("A", "B"), 1, Ids("A", "B"));
            var s0 = s.Snap();
            var pids = Pids(s, "A", "B");
            var ha = HandleOf(Need(s0, "A"));
            c.Note("cursor over A's handle: " + CursorAt(ha));
            c.Shot("over-handle-A");
            Input.Click(ha);
            H.Sleep(300);
            var s1 = s.Snap();
            c.Expect("a click on the handle changes no layout", s1.SameLayout(s0, 3), s0.Describe(), s1.Describe());
            var fromB = s.P.Len("B");
            c.Eq("a click on A's handle focuses A", "h7", TypeInto(s, "A", "h7"));
            c.Eq("B gets nothing", "", s.P.Delta("B", fromB));

            var hb = HandleOf(Need(s1, "B"));
            Input.Drag(hb, TabAt(s1, 0).Rect.At(0.9, 0.5), new DragPlan
            {
                HoverMs = 500,
                AtTarget = () => { c.Note("cursor over the strip: " + Cur.Name()); c.Shot("over-strip"); },
            });
            var s2 = s.Snap();
            c.Expect("the pane became a second tab", s2.Tabs.Count == 2, "2 tabs", s2.Describe());
            if (s2.Tabs.Count == 2) c.Eq("tab 1 has A, tab 2 has B", "A | B", Layout(s));
            var n = WindowsAfter(1500);
            c.Expect("one window", n == 1, "1 window", n + " windows");
            ExpectAlive(c, s, pids);
        }

        static void M8(Ctx c)
        {
            // C is the lower pane of the stacked pair whichever pane the third
            // action split (see ThreeSplits), and moving it to the left edge
            // leaves A and B side by side either way, so every check holds for
            // both layouts.
            const string cmd = ThreeSplits;
            Func<Session> start = () => Session.Start(c, MouseCfg(), cmd, Ids("A", "B", "C"), 1, Ids("A", "B", "C"));
            var s = start();
            var s0 = s.Snap();
            var cr = s0.Content;

            Input.Drag(HandleOf(Need(s0, "C")), cr.At(0.08, 0.5), new DragPlan { HoverMs = 500, Escape = true, AtTarget = () => c.Shot("before-esc") });
            var s1 = s.Snap();
            if (!c.Expect("Esc cancels the drag", s1.SameLayout(s0, 3), s0.Describe(), s1.Describe()))
            {
                s = start();
                s0 = s.Snap();
                cr = s0.Content;
            }

            Input.Drag(HandleOf(Need(s0, "C")), cr.At(0.42, 0.55), new DragPlan { HoverMs = 600, AtTarget = () => c.Shot("over-middle") });
            var s2 = s.Snap();
            if (!c.Expect("dropping a pane in the middle of its own tab changes nothing", s2.SameLayout(s0, 3), s0.Describe(), s2.Describe()))
            {
                s = start();
                s0 = s.Snap();
                cr = s0.Content;
            }

            var pids = Pids(s, "A", "B", "C");
            Input.Drag(HandleOf(Need(s0, "C")), cr.At(0.08, 0.5), new DragPlan { HoverMs = 600, AtTarget = () => c.Shot("over-left-band") });
            var s3 = s.Snap();
            c.Expect("still one tab with A, B and C", s3.Tabs.Count == 1 && s3.TermIds == "A,B,C", "1 tab, A,B,C", s3.Describe());
            var pc = s3.T("C");
            var pa = s3.T("A");
            var pb = s3.T("B");
            var tx = Math.Max(16, cr.W / 25);
            var ty = Math.Max(16, cr.H / 25);
            c.Expect("C takes the left half, full height", pc != null && Near(pc.Rect.X, cr.X, tx) && Near(pc.Rect.W, cr.W / 2, cr.W / 10) && Near(pc.Rect.H, cr.H, ty), "C in the left half of " + cr, Rects(s3, "A", "B", "C"));
            c.Expect("A and B are to the right of C", pc != null && pa != null && pb != null && pa.Rect.X >= pc.Rect.Right - 2 && pb.Rect.X >= pc.Rect.Right - 2, "A and B right of C", Rects(s3, "A", "B", "C"));
            ExpectAlive(c, s, pids);
        }

        static void M9(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), TwoTabs, Ids("A", "B", "C"), 2, Ids("A", "B"));
            var s0 = s.Snap();
            var pids = Pids(s, "A", "B", "C");
            Input.Drag(HandleOf(Need(s0, "B")), TabAt(s0, 1).Rect.Center, new DragPlan { HoverMs = 300, AtTarget = () => c.Shot("over-tab-2-header") });
            var s1 = s.Snap();
            c.Expect("still two tabs", s1.Tabs.Count == 2, "2 tabs", s1.Describe());
            c.Eq("B moved into tab 2", "A | B,C", Layout(s));
            ExpectAlive(c, s, pids);

            s = Session.Start(c, MouseCfg(), TwoTabs, Ids("A", "B", "C"), 2, Ids("A", "B"));
            s0 = s.Snap();
            pids = Pids(s, "A", "B", "C");
            var cr = s0.Content;
            Snap mid = null;
            // A long hover (2 s, more than three times the 600 ms of the
            // spring-load), so that a slow tick can't be the reason.
            var plan = new DragPlan { HoverMs = 600, AtTarget = () => c.Shot("over-right-band") };
            plan.Via.Add(new Via(TabAt(s0, 1).Rect.Center, 2000, ms => { mid = s.Snap(); c.Shot("spring-loaded"); }));
            Input.Drag(HandleOf(Need(s0, "B")), cr.At(0.92, 0.5), plan);
            var switched = mid != null && mid.SelectedIndex == 1 && mid.TermIds == "C";
            c.Expect("hovering over tab 2 shows it", switched, "tab 2 selected with pane C after a 2 s hover over its header", mid == null ? "no snapshot" : mid.Describe());
            var s2 = s.Snap();
            if (!switched)
            {
                c.Blocked("B lands in the right half of tab 2", "a drop onto tab 2's content", "tab 2 was not shown, so the drop went onto tab 1's content; afterwards " + s2.Describe() + ", layout " + Layout(s));
                ExpectAlive(c, s, pids);
                return;
            }
            var pc = s2.T("C");
            var pb = s2.T("B");
            var area = mid.Content;
            var tx = Math.Max(16, area.W / 25);
            c.Expect("B lands in the right half of tab 2", s2.SelectedIndex == 1 && pb != null && pc != null && Near(pb.Rect.Right, area.Right, tx) && Near(pb.Rect.W, area.W / 2, area.W / 10) && pc.Rect.Right <= pb.Rect.X + 2,
                     "tab 2 shown: C left, B in the right half of " + area, s2.Describe());
            c.Eq("tab 1 keeps A, tab 2 has B and C", "A | B,C", Layout(s));
            ExpectAlive(c, s, pids);
        }

        static AutomationElement FindItem(Session s, List<string> names, string name)
        {
            var match = names.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
            return match == null ? null : Uia.Find(s.Pid, match, ControlType.ListItem);
        }

        static void M10(Ctx c)
        {
            const string command = "Move pane to new tab";
            var s = Session.Start(c, MouseCfg(), TwoPanes, Ids("A", "B"), 1, Ids("A", "B"));
            var pids = Pids(s, "A", "B");
            Focus(s, "B");
            var names = Palette(s, command);
            c.Shot("palette");
            var item = FindItem(s, names, command);
            if (c.Expect("the palette lists Move pane to new tab", item != null, "an item named \"" + command + "\"", string.Join(" | ", names)))
            {
                Uia.Click(item);
                H.WaitUntil(() => s.Snap().Tabs.Count == 2, 3000);
                c.Eq("the palette command moves B to a new tab", "A | B", Layout(s));
                ExpectAlive(c, s, pids);
            }
            else
            {
                Input.Tap(Input.VK_ESCAPE);
            }

            s = Session.Start(c, MouseCfg(), "new-tab -p A", Ids("A"), 1, Ids("A"));
            Focus(s, "A");
            names = Palette(s, command);
            item = FindItem(s, names, command);
            if (item != null)
            {
                Uia.Click(item);
                H.Sleep(1000);
            }
            else
            {
                c.Note("for a single pane the palette does not list the command: " + string.Join(" | ", names));
                Input.Tap(Input.VK_ESCAPE);
            }
            var s1 = s.Snap();
            var n = WindowsAfter(1500);
            c.Expect("a single pane stays where it is", n == 1 && s1.Tabs.Count == 1 && s1.TermIds == "A", "1 window, 1 tab with A", n + " windows, " + s1.Describe());

            s = Session.Start(c, MouseCfg(menu: true), TwoPanes, Ids("A", "B"), 1, Ids("A", "B"));
            pids = Pids(s, "A", "B");
            Focus(s, "B");
            Input.Click(Need(s.Snap(), "B").Rect.Center, Btn.Right);
            var menuItem = WaitFor(s, command, null, 4000);
            c.Shot("context-menu");
            if (c.Expect("the context menu offers Move pane to new tab", menuItem != null, "a menu item named \"" + command + "\"", menuItem == null ? "no such element within 4 s" : "shown"))
            {
                Uia.Click(menuItem);
                H.WaitUntil(() => s.Snap().Tabs.Count == 2, 3000);
                c.Eq("the menu command moves B to a new tab", "A | B", Layout(s));
                ExpectAlive(c, s, pids);
            }
            else
            {
                Input.Tap(Input.VK_ESCAPE);
            }

            s = Session.Start(c, MouseCfg(menu: true), "new-tab -p A", Ids("A"), 1, Ids("A"));
            Focus(s, "A");
            Input.Click(Need(s.Snap(), "A").Rect.Center, Btn.Right);
            var open = WaitFor(s, "Split pane", null, 4000);
            c.Shot("context-menu-single-pane");
            if (open == null)
            {
                c.Blocked("the menu of a single pane has no Move pane to new tab", "the context menu opens (it has Split pane)", "no Split pane element within 4 s");
            }
            else
            {
                var present = Uia.Find(s.Pid, command) != null;
                c.Expect("the menu of a single pane has no Move pane to new tab", !present, "no such item", present ? "the item is there" : "no such item");
            }
            Input.Tap(Input.VK_ESCAPE);
        }

        static void M11(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(drag: false), TwoTabs, Ids("A", "B", "C"), 2, Ids("A", "B"));
            var s0 = s.Snap();
            var pids = Pids(s, "A", "B", "C");
            var hb = HandleOf(Need(s0, "B"));
            c.Note("cursor where B's handle would be: " + CursorAt(hb));
            c.Shot("no-handle");
            Input.Drag(hb, TabAt(s0, 0).Rect.At(0.9, 0.5), new DragPlan { HoverMs = 400 });
            var s1 = s.Snap();
            c.Expect("there is no pane drag", s1.SameLayout(s0, 3), s0.Describe(), s1.Describe());

            s0 = s.Snap();
            Input.Drag(TabAt(s0, 1).Rect.Center, TabAt(s0, 0).Rect.Center, new DragPlan { HoverMs = 400, AtTarget = () => c.Shot("tab-over-tab") });
            s1 = s.Snap();
            c.Expect("a tab dropped on another tab's header does not merge", s1.Tabs.Count == 2, "2 tabs", s1.Describe());

            s0 = s.Snap();
            var order = s0.TabNames;
            Input.Drag(TabAt(s0, 0).Rect.Center, TabAt(s0, 1).Rect.At(0.92, 0.5), new DragPlan { HoverMs = 400 });
            s1 = s.Snap();
            c.Expect("the tabs cannot be reordered", s1.TabNames == order, order, s1.TabNames);
            var n = WindowsAfter(1500);
            c.Expect("no window torn out", n == 1, "1 window", n + " windows");

            var t = ShowTab(s, 0);
            var a = Need(t, "A");
            var vb = VSplit(a, Need(t, "B"));
            Input.Drag(vb, vb.Offset(-80, 0), new DragPlan { HoverMs = 300 });
            var t2 = s.Snap();
            var dA = Need(t2, "A").Rect.W - a.Rect.W;
            c.Expect("the splitter still works", Near(dA, -80, 20), "A 80 px narrower (+-20)", "A " + dA + " px");
            ExpectAlive(c, s, pids);
        }

        static void M12(Ctx c)
        {
            foreach (var part in new[] { "header", "content", "strip" })
            {
                try
                {
                    M12Part(c, part);
                }
                catch (BlockedException e)
                {
                    c.Blocked(part + ": harness", "the drag can be set up and observed", e.Message);
                }
            }
        }

        // Where two windows go so that neither covers the other.
        static void TwoWindowPlaces(out Rc p1, out Rc p2)
        {
            if (H.Work.H >= 900)
            {
                p1 = new Rc(H.Work.X + 20, H.Work.Y + 20, Math.Min(1100, H.Work.W - 40), 440);
                p2 = new Rc(H.Work.X + 20, H.Work.Y + 500, Math.Min(1000, H.Work.W - 40), 440);
            }
            else
            {
                var hh = H.Work.H / 2 - 10;
                p1 = new Rc(H.Work.X, H.Work.Y, H.Work.W, hh);
                p2 = new Rc(H.Work.X, H.Work.Y + H.Work.H / 2 + 10, H.Work.W * 4 / 5, hh);
            }
        }

        // Opens a second window of the session's Terminal with a tab of
        // `profile`, at `place`, and brings it to the front.
        static IntPtr OpenSecondWindow(Ctx c, Session s, string label, Rc place, string profile = "B")
        {
            var before = H.TermWindows();
            s.Launch("-w", "new", "new-tab", "-p", profile);
            var w2 = s.WaitWindow(before, 20000);
            s.Place(w2, place);
            s.Front(w2);
            if (!H.WaitUntil(() => s.P.Ready(profile), 20000)) throw new BlockedException("probe " + profile + " did not start");
            Snap b0 = null;
            if (!H.WaitUntil(() => { b0 = s.Snap(w2); return b0.Tabs.Count == 1 && b0.TermIds == profile; }, 15000))
            {
                throw new BlockedException("window 2 did not show " + profile + ": " + (b0 == null ? "no snapshot" : b0.Describe()));
            }
            c.Expect(label + ": both windows belong to one process", Native.PidOf(w2) == s.Pid, "pid " + s.Pid, "pid " + Native.PidOf(w2));
            return w2;
        }

        static void M12Part(Ctx c, string part)
        {
            Rc p1, p2;
            TwoWindowPlaces(out p1, out p2);
            var s = Session.Start(c, MouseCfg(), "new-tab -p A", Ids("A"), 1, Ids("A"), p1);
            var w1 = s.Hwnd;
            var w2 = OpenSecondWindow(c, s, part, p2);
            var b0 = s.Snap(w2);
            c.Shot(part + "-two-windows");
            var pids = Pids(s, "A", "B");
            var a0 = s.Snap(w1);
            var w2Before = Native.WindowRect(w2);
            Pt target;
            switch (part)
            {
                case "header": target = TabAt(a0, 0).Rect.Center; break;
                case "content": target = a0.Content.At(0.08, 0.5); break;
                default: target = TabAt(a0, 0).Rect.At(0.9, 0.5); break;
            }
            Input.Drag(TabAt(b0, 0).Rect.Center, target, new DragPlan
            {
                HoverMs = part == "header" ? 300 : 600,
                AtTarget = () => c.Shot(part + "-over-window-1"),
            });
            H.WaitUntil(() => Windows() == 1, 4000);
            var n = Windows();
            c.Expect(part + ": window 2 closes", n == 1, "1 window", n + " windows");
            // A tab that no window takes is dropped outside, which moves it to
            // a window where it was dropped: say where each other window is.
            foreach (var w in H.TermWindows())
            {
                if (w == w1) continue;
                c.Note(part + ": " + (w == w2 ? "window 2 is still open" : "a window other than 1 and 2 is open") + ", at " + Native.WindowRect(w) + " (window 2 was at " + w2Before + " before the drag), with " + s.Snap(w).Describe());
            }
            var a1 = s.Snap(w1);
            switch (part)
            {
                case "header":
                    c.Expect("header: B merged into A's tab", a1.Tabs.Count == 1 && a1.TermIds == "A,B", "1 tab with A,B", a1.Describe());
                    ExpectKeys(c, s, w1, "header", "B", Ids("A"), "xh");
                    break;
                case "content":
                    var a = a1.T("A");
                    var b = a1.T("B");
                    c.Expect("content: B split off on the left of A", a1.Tabs.Count == 1 && a != null && b != null && b.Rect.Right <= a.Rect.X + 2, "1 tab, B left of A", a1.Describe());
                    ExpectKeys(c, s, w1, "content", "B", Ids("A"), "xc");
                    break;
                default:
                    c.Expect("strip: B became a second tab of window 1", a1.TabNames == "A,B", "tabs A,B", a1.Describe());
                    // Not a merge: B is a tab of its own, so only say where the keys go.
                    c.Note("strip: typed keys (no click) reach " + WhoGets(s, w1, "xs", "A", "B"));
                    break;
            }
            ExpectAlive(c, s, pids);
        }

        static void M13(Ctx c)
        {
            foreach (var part in new Action<Ctx>[] { M13Zoomed, M13ReadOnly, M13Settings })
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

        static void M13Zoomed(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), TwoTabs, Ids("A", "B", "C"), 2, Ids("A", "B"));
            Focus(s, "B");
            Input.Combo("ctrl+alt+z");
            var zoomed = H.WaitUntil(() => s.Snap().Terms.Count == 1, 3000);
            if (!zoomed)
            {
                c.Blocked("zoomed: the target tab is zoomed", "1 pane shown after ctrl+alt+z", s.Snap().Describe());
                return;
            }
            c.Shot("zoomed");
            var s0 = s.Snap();
            var pids = Pids(s, "A", "B", "C");
            Input.Drag(TabAt(s0, 1).Rect.Center, TabAt(s0, 0).Rect.Center, new DragPlan { HoverMs = 300, AtTarget = () => c.Shot("over-zoomed-tab") });
            var s1 = s.Snap();
            c.Expect("zoomed: C merged into the zoomed tab", s1.Tabs.Count == 1, "1 tab", s1.Describe());
            c.Expect("zoomed: the tab is unzoomed and shows A, B and C", s1.TermIds == "A,B,C", "A,B,C", s1.TermIds);
            ExpectAlive(c, s, pids);
        }

        static void M13ReadOnly(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), TwoPanes, Ids("A", "B"), 1, Ids("A", "B"));
            var pids = Pids(s, "A", "B");
            Focus(s, "B");
            Input.Combo("ctrl+alt+r");
            H.Sleep(400);
            var fromB = s.P.Len("B");
            Input.Type("zz");
            H.Sleep(1000);
            c.Shot("read-only");
            c.Eq("read-only: B ignores keys", "", s.P.Delta("B", fromB));
            // Typing into a read-only pane brings up a dialog that says so,
            // which would swallow the drag.
            c.Note("after typing into read-only B: " + DismissReadOnlyDialog(s));
            var s0 = s.Snap();
            Input.Drag(HandleOf(Need(s0, "B")), TabAt(s0, 0).Rect.At(0.9, 0.5), new DragPlan { HoverMs = 400 });
            var s1 = s.Snap();
            if (!c.Expect("read-only: the pane can be dragged to a new tab", s1.Tabs.Count == 2, "2 tabs", s1.Describe())) return;
            var t = ShowTab(s, 1);
            c.Expect("read-only: tab 2 has B", t.TermIds == "B", "B", t.TermIds);
            Focus(s, "B");
            fromB = s.P.Len("B");
            Input.Type("yy");
            H.Sleep(1000);
            c.Eq("read-only: B still ignores keys after the move", "", s.P.Delta("B", fromB));
            c.Note("after typing into read-only B in tab 2: " + DismissReadOnlyDialog(s));
            ShowTab(s, 0);
            Focus(s, "A");
            c.Eq("read-only: A still takes keys", "xx", TypeInto(s, "A", "xx"));
            ExpectAlive(c, s, pids);
        }

        // Closes the dialog that typing into a read-only pane brings up, and
        // says what there was.
        static string DismissReadOnlyDialog(Session s)
        {
            var ok = Uia.Find(s.Pid, "OK", ControlType.Button);
            if (ok == null) return "no dialog";
            Uia.Click(ok);
            var closed = H.WaitUntil(() => Uia.Find(s.Pid, "OK", ControlType.Button) == null, 3000);
            H.Sleep(300);
            return closed ? "a dialog with an OK button, closed" : "a dialog with an OK button that did not close";
        }

        static void M13Settings(Ctx c)
        {
            var s = Session.Start(c, MouseCfg(), "new-tab -p A", Ids("A"), 1, Ids("A"));
            Focus(s, "A");
            Input.Combo("ctrl+,");
            Snap st = null;
            if (!H.WaitUntil(() => { st = s.Snap(); return st.Tab("Settings") != null; }, 10000))
            {
                c.Blocked("settings: the settings tab opens", "a tab named Settings after ctrl+,", st == null ? "no snapshot" : st.Describe());
                return;
            }
            H.Sleep(1500);
            st = s.Snap();
            c.Shot("settings-open");
            Input.Drag(NeedTab(st, "A").Rect.Center, NeedTab(st, "Settings").Rect.Center, new DragPlan { HoverMs = 300, AtTarget = () => c.Shot("A-over-settings") });
            SettingsIntact(c, s, "settings: A onto Settings");
            st = s.Snap();
            Input.Drag(NeedTab(st, "Settings").Rect.Center, NeedTab(st, "A").Rect.Center, new DragPlan { HoverMs = 300, AtTarget = () => c.Shot("settings-over-A") });
            SettingsIntact(c, s, "settings: Settings onto A");
            ExpectAlive(c, s, Pids(s, "A"));
        }

        static void SettingsIntact(Ctx c, Session s, string what)
        {
            var n = WindowsAfter(1500);
            var snap = s.Snap();
            c.Expect(what + ": both tabs stay", snap.Tabs.Count == 2 && snap.Tab("A") != null && snap.Tab("Settings") != null, "tabs A and Settings", snap.Describe());
            c.Expect(what + ": one window", n == 1, "1 window", n + " windows");
            var a = snap.Tab("A");
            if (a == null) return;
            Input.Click(a.Rect.Center);
            H.WaitUntil(() => s.Snap().SelectedIndex == s.Snap().Tabs.FindIndex(x => x.Name == "A"), 3000);
            H.Sleep(300);
            var t = s.Snap();
            c.Expect(what + ": tab A still has only A", t.TermIds == "A", "A", t.TermIds);
        }
    }
}
