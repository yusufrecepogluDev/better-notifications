using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>The dock: its rules, its clicks, and its real windows on a desktop that nobody sees. The real taskbar is never looked for there.</summary>
    static partial class Tests
    {
        static void DockTests()
        {
            string lang = Lang.Code;
            try
            {
                Lang.Use("en");
                DockKeys(); DockCounting(); DockOrder(); DockPlaces(); DockCovered(); DockStartsAlone(); DockFolders(); DockSettingsKept(); DockClicks(); DockRuns(); DockProcesses(); DockLongNames(); DockPinning(); DockIcons(); DockEdges(); DockShortcuts(); DockStoreShortcut(); DockTexts(); DockPage();
                Unseen(DockWindowSteps);
                Unseen(DockWindowMore);
                Eq(0, DockWatch.Hooks, "no hook is left");
                Eq(false, DockForms().Any(), "and no window");
            }
            finally { Lang.Use(lang); }
        }

        static IEnumerable<Form> DockForms() { return Application.OpenForms.Cast<Form>().Where(f => f is DockLayer); }
        static string Ids(DockService s) { return string.Join(" ", s.Apps.Select(a => (a.Pin != null ? "*" : "") + Path.GetFileNameWithoutExtension(a.Path) + a.Windows.Count)); }
        static DockPin PinOf(string path, string args = "") { return new DockPin { Path = path, Args = args, Name = Path.GetFileNameWithoutExtension(path) }; }

        static void DockKeys()
        {
            Func<string, bool> yes = p => true, no = p => false;
            Eq(@"C:\D\app-*\Chat.exe", DockRules.Steady(@"C:\D\app-1.0.9\Chat.exe", yes), "a folder with a version is not kept");
            Eq(@"C:\D\app-1.0.9\Chat.exe", DockRules.Steady(@"C:\D\app-1.0.9\Chat.exe", no), "unless nothing updates it");
            Eq(@"C:\D\app-x\Chat.exe", DockRules.Steady(@"C:\D\app-x\Chat.exe", yes), "that is no version");
            string f, p2;
            Eq(@"True C:\D Chat.exe", DockRules.SplitSteady(@"C:\D\app-*\Chat.exe", out f, out p2) + " " + f + " " + p2, "taken apart");
            Eq(false, DockRules.SplitSteady(@"C:\D\Chat.exe", out f, out p2), "nothing to take apart");
            Eq(DockRules.Key("Chrome", @"C:\B\chrome.exe"), DockRules.Key("", @"C:\B\CHROME.exe"), "one program, one icon");
            Eq(false, DockRules.Key("Chrome._crx_abc", @"C:\B\chrome.exe") == DockRules.Key("Chrome", @"C:\B\chrome.exe"), "a web app is an app of its own");
            Eq("id:pub.app_1!app", DockRules.Key("Pub.App_1!App", @"C:\Windows\System32\ApplicationFrameHost.exe"), "a Store app is told by its id");
            Eq("", DockRules.Key("", ""), "nothing known");
            Eq(@"C:\D\app-*\Chat.exe||a.b", Show(DockRules.FromTarget(@"C:\D\Update.exe", "--processStart Chat.exe", "a.b", "Chat", yes)), "a shortcut to an updater is one to the app");
            Eq(@"C:\B\b.exe|--profile 2|", Show(DockRules.FromTarget(@"C:\B\b.exe", " --profile 2 ", "", "B", yes)), "arguments stay");
            Eq("||X_crx_y", Show(DockRules.FromTarget(@"C:\B\b.exe", "--app", "X_crx_y", "W", yes)), "a web app is started by its id");
            Eq(null, DockRules.FromTarget(@"C:\a.txt", "", "", "", yes), "a document is no app");
            Eq(null, DockRules.FromTarget(@"C:\a.exe", "", "", "", no), "a program that is not there");
            Eq(@"C:\S\s.exe", DockRules.Relaunch("\"C:\\S\\s.exe\" -x", @"C:\S\bin\helper.exe", yes), "a helper's window names its app");
            Eq(@"C:\S p\s.exe", DockRules.Relaunch(@"C:\S p\s.exe", @"C:\S p\bin\helper.exe", yes), "also without quotes");
            Eq(@"C:\S\h.exe", DockRules.Relaunch(@"C:\Other\s.exe", @"C:\S\h.exe", yes), "not one from elsewhere");
            Eq(@"C:\S\h.exe", DockRules.Relaunch("", @"C:\S\h.exe", yes), "most name none");
            Eq("True True False False", DockRules.CanPin("a.EXE") + " " + DockRules.CanPin("a.lnk") + " " + DockRules.CanPin("a.bat") + " " + DockRules.CanPin(null), "what can be dropped");
        }
        static string Show(DockPin p) { return p.Path + "|" + p.Args + "|" + p.AppId; }

        static void DockCounting()
        {
            const int Tool = 0x80, App = 0x40000, NoActivate = 0x08000000;
            Eq(true, WindowList.Counts(true, false, 0, false, true), "an ordinary window");
            Eq(false, WindowList.Counts(false, false, 0, false, true), "hidden");
            Eq(false, WindowList.Counts(true, true, 0, false, true), "owned by another");
            Eq(true, WindowList.Counts(true, true, App, false, true), "owned, but it asks for a place");
            Eq(false, WindowList.Counts(true, false, Tool, false, true), "tool window");
            Eq(false, WindowList.Counts(true, false, 0, true, true), "cloaked");
            Eq(false, WindowList.Counts(true, false, 0, false, false), "without a title");
            Eq(false, WindowList.Counts(true, false, NoActivate, false, true), "never active");
        }

        static void DockOrder()
        {
            var w = new DockFake();
            var s = new DockService(w, p => { });
            var a = w.Add(@"C:\a.exe", "a"); w.Add(@"C:\b.exe", "b");
            s.Refresh();
            Eq("a1 b1", Ids(s), "the oldest first");
            w.Open.Reverse(); s.Refresh();
            Eq("a1 b1", Ids(s), "another window in front changes nothing");
            w.Add(@"C:\c.exe", "c"); w.Add(@"C:\a.exe", "a2"); s.Refresh();
            Eq("a2 b1 c1", Ids(s), "new ones come last, a second window goes to its app");
            Eq("a,a2", string.Join(",", s.Apps[0].Windows.Select(x => x.Title)), "windows in the order they came");
            s.Use(new[] { PinOf(@"C:\c.exe"), PinOf(@"C:\z.exe") });
            Eq("*c1 *z0 a2 b1", Ids(s), "pins first");
            w.Open.Remove(a); w.Open.RemoveAll(x => x.Title == "b"); s.Refresh();
            Eq("*c1 *z0 a1", Ids(s), "closed ones go");
            s.Use(new[] { PinOf(@"C:\c.exe"), PinOf(@"C:\c.exe", "-x") });
            Eq("*c1 *c0 a1", Ids(s), "two pins of a program: the plain one has the windows");
            s.Use(new[] { PinOf(@"C:\c.exe", "-x") });
            Eq("*c0 a1 c1", string.Join(" ", Ids(s).Split(' ').OrderBy(x => x[0] == '*' ? "" : x)), "a pin with arguments: the program's other windows are not its own");
            var mine = w.Add(@"C:\c.exe", "profile", "C.Two");
            s.Use(new[] { new DockPin { Path = @"C:\c.exe", Args = "-x", AppId = "c.two" }, new DockPin { Path = @"C:\c.exe", Args = "-y", AppId = "C.Three" }, PinOf(@"C:\c.exe") });
            Eq("*c1 *c0 *c1 a1", Ids(s), "unless the id says so");
            Eq("profile", s.Apps[0].Windows[0].Title, "that one");
            s.Use(new[] { new DockPin { AppId = "C.Two", Name = "from the app list" } });
            Eq("profile", s.Apps[0].Windows.Count == 0 ? "" : s.Apps[0].Windows[0].Title, "a pin that is only an id has the windows with it");
            s.Dispose();
        }

        static void DockPlaces()
        {
            var scr = new Rectangle(0, 0, 1920, 1080);
            Eq(1032, DockRules.Floor(scr, new Rectangle(0, 0, 1920, 1032), Rectangle.Empty), "above the taskbar");
            Eq(1080, DockRules.Floor(scr, scr, new Rectangle(0, 1078, 1920, 48)), "one that hides itself, hidden");
            Eq(1032, DockRules.Floor(scr, scr, new Rectangle(0, 1032, 1920, 48)), "the same one, out");
            Eq(1080, DockRules.Floor(scr, new Rectangle(0, 48, 1920, 1032), new Rectangle(0, 0, 1920, 48)), "at the top");
            Eq(1080, DockRules.Floor(scr, new Rectangle(60, 0, 1860, 1080), new Rectangle(0, 0, 60, 1080)), "at the left");
            foreach (float k in new[] { 1f, 1.25f, 1.5f, 2f })
                foreach (bool rtl in new[] { false, true })
                    for (int size = 0; size < 3; size++)
                        foreach (var n in new[] { new[] { 0, 0 }, new[] { 3, 0 }, new[] { 0, 4 }, new[] { 5, 6 }, new[] { 40, 30 }, new[] { 60, 200 } })
                        {
                            int room = (int)(1280 * k);
                            var l = DockLayout.Make(n[0], n[1], size, k, room, rtl);
                            string what = k + " " + rtl + " " + size + " " + n[0] + "+" + n[1];
                            Eq(true, l.Size.Width <= room && l.Cells.All(c => c.X >= 0 && c.Right <= l.Size.Width), "fits: " + what);
                            Eq(true, l.Cells.Length == n[0] + n[1] || l.Icon <= (int)(20 * k + 1), "left out only when they are small already: " + what);
                            Eq(true, Enumerable.Range(1, Math.Max(0, l.Cells.Length - 1)).All(i => rtl ? l.Cells[i].Right <= l.Cells[i - 1].X : l.Cells[i].X >= l.Cells[i - 1].Right), "in order: " + what);
                            Eq(n[0] > 0 && n[1] > 0 && l.Cells.Length > n[0], !l.Line.IsEmpty, "the line: " + what);
                            if (l.Cells.Length > 0) Eq(l.Cells.Length - 1, l.At(new Point(l.Cells[l.Cells.Length - 1].X + 2, 3)), "hit: " + what);
                        }
            var d = DockLayout.Make(3, 2, 1, 1, 1000, false);
            Eq("0 1 3 3", d.Before(0, 3, false) + " " + d.Before(d.Cells[1].X, 3, false) + " " + d.Before(d.Cells[2].Right, 3, false) + " " + d.Before(900, 3, false), "where something is dropped");
            var r = DockLayout.Make(3, 2, 1, 1, 1000, true);
            Eq("3 0", r.Before(0, 3, true) + " " + r.Before(900, 3, true), "the same from the right");
        }

        static void DockCovered()
        {
            var main = new Rectangle(0, 0, 1920, 1080);
            Func<Rectangle, bool, bool, ScreenWindow> win = (a, top, plain) => new ScreenWindow { Area = a, Counts = true, OnTop = top, Plain = plain };
            var game = win(main, false, false);
            var small = win(new Rectangle(100, 100, 600, 400), false, false);
            var second = win(new Rectangle(1920, 0, 1920, 1080), false, true);
            var desktop = new ScreenWindow { Area = new Rectangle(0, 0, 3840, 1080), Desktop = true };
            Func<ScreenWindow[], bool> covered = w => DockRules.Covered(w, main);
            Eq(true, covered(new[] { second, game, desktop }), "the other screen is used, the game is still there");
            Eq(false, covered(new[] { second, small, game, desktop }), "a window lies over it");
            Eq(true, covered(new[] { win(new Rectangle(1700, 20, 200, 90), true, false), game, desktop }), "a small one that is always on top does not count");
            Eq(false, covered(new[] { second, desktop, game }), "the desktop is shown");
            Eq(false, covered(new[] { second, desktop }), "nothing but the desktop");
            Eq(false, covered(new[] { second, win(Rectangle.FromLTRB(-8, -8, 1928, 1088), false, true), game }), "an ordinary maximised window");
            Eq(true, covered(new[] { win(new Rectangle(1900, 50, 800, 600), false, false), game }), "a window on the other screen that reaches over a little");
            Eq(true, covered(new[] { new ScreenWindow { Area = new Rectangle(0, 1032, 1920, 48), OnTop = true }, game }), "nor the taskbar");
            Eq(false, covered(new[] { new ScreenWindow { Area = main, OnTop = true }, small }), "an overlay that lets clicks pass is no game");
        }

        /// <summary>Icons are looked up on a drive that does not answer: starting does not wait for it, and happens once.</summary>
        static void DockStartsAlone()
        {
            var posted = new System.Collections.Concurrent.BlockingCollection<Action>();
            using (var stuck = new System.Threading.ManualResetEvent(false))
            using (var slow = new System.Threading.ManualResetEvent(false))
            {
                int ran = 0;
                var w = new DockWorld(posted.Add) { Finder = (p, px) => { stuck.WaitOne(8000); return new DockInfo(); }, Runner = (DockPin p, out DockProc proc) => { proc = null; System.Threading.Interlocked.Increment(ref ran); return DockStart.Done; } };
                w.Look(PinOf(@"C:\a.exe"), 32, i => { });
                bool done = false;
                w.Start(PinOf(@"C:\b.exe"), (how, proc) => done = how == DockStart.Done);
                Action a;
                if (posted.TryTake(out a, 3000)) a();
                Eq("True 1", done + " " + ran, "started while the lookup hangs");
                stuck.Set();
                posted.TryTake(out a, 3000);
            }
            var late = new List<Action>();
            var f = new DockFake { Post = late.Add };
            using (var s = new DockService(f, p => { }))
            {
                s.Use(new[] { PinOf(@"C:\a.exe") });
                s.Click(s.Apps[0]); f.Time += 20000; s.Click(s.Apps[0]); f.Time += 1000; s.New(s.Apps[0]);
                Eq(1, f.Did.Count, "Windows is still at it after 20 seconds: not once more");
                foreach (var a in late.ToArray()) a();
                f.Time += 1000; s.Click(s.Apps[0]);
                Eq(1, f.Did.Count, "its window needs a moment too");
                f.Time += 6000; s.Click(s.Apps[0]);
                Eq(2, f.Did.Count, "then again");
            }
        }

        static void DockFolders()
        {
            Func<string, bool> yes = p => true;
            Eq(@"D:\work", DockRules.FromTarget(@"C:\B\b.exe", "", "", "B", yes, @"D:\work\").Dir, "the folder to start in is kept");
            Eq("", DockRules.FromTarget(@"C:\B\b.exe", "", "", "B", yes, @"c:\b\").Dir, "not when it is the program's own");
            Eq(@"D:\", DockRules.FromTarget(@"C:\B\b.exe", "", "", "B", yes, @"D:\").Dir, "a drive");
            Eq("", DockRules.FromTarget(@"C:\D\app-1.2\b.exe", "", "", "B", yes, @"C:\D\app-1.2").Dir, "nor one with a version");
            var p2 = new DockPin { Path = @"C:\B\b.exe", Args = "x", Name = "B", Dir = @"%TEMP%\a|b" };
            Eq(p2.Dir + "|x|B", DockPin.Parse(p2.Line()).Dir + "|" + DockPin.Parse(p2.Line()).Args + "|" + DockPin.Parse(p2.Line()).Name, "through the settings");
            Eq(@"C:\B\b.exe|x|", Show(DockPin.Parse(@"|C:\B\b.exe|x|B")), "lines from before still count");
            string temp = Path.GetTempPath().TrimEnd('\\');
            Eq(temp, Path.GetFullPath(DockWorld.Folder(@"C:\B\b.exe", "%TEMP%")).TrimEnd('\\'), "with the names Windows has for folders");
            Eq(@"C:\B", DockWorld.Folder(@"C:\B\b.exe", @"C:\none " + Guid.NewGuid()), "a folder that is gone: the program's own");
        }

        static void DockSettingsKept()
        {
            var s = new Settings();
            Eq("False Auto 1 0", s.Dock + " " + s.DockMode + " " + s.DockSize + " " + s.DockPins.Count, "off unless it is wanted");
            s.Dock = true; s.DockMode = DockMode.Always; s.DockSize = 2;
            var odd = new DockPin { AppId = "a|b%7C", Path = @"C:\Ünlü (x86)\p=1.exe", Args = "--a=\"b|c\" 100%", Name = "Ada | Deniz" };
            s.DockPins.Add(odd); s.DockPins.Add(PinOf(@"C:\b.exe")); s.DockPins.Add(new DockPin { AppId = "P.A_1!App", Name = "Store" });
            var t = Settings.Parse(s.Serialize());
            Eq("True Always 2", t.Dock + " " + t.DockMode + " " + t.DockSize, "kept");
            Eq(string.Join("\n", s.DockPins.Select(p => p.Line())), string.Join("\n", t.DockPins.Select(p => p.Line())), "pins kept, in order");
            Eq(odd.Args + odd.Name + odd.AppId, t.DockPins[0].Args + t.DockPins[0].Name + t.DockPins[0].AppId, "odd characters too");
            t = Settings.Parse("DockPin=|||\nDockPin=rubbish\nDockPin=|C:\\a.exe||A\nDockPin=|C:\\A.exe||again\nDockSize=9\nDockMode=never\n");
            Eq("1 2 Auto", t.DockPins.Count + " " + t.DockSize + " " + t.DockMode, "rubbish and doubles are left out");
            var c = s.Clone(); c.DockPins.Clear();
            Eq(3, s.DockPins.Count, "a copy has its own list");
        }

        static void DockClicks()
        {
            var w = new DockFake();
            using (var s = new DockService(w, p => { }))
            {
                Func<string> did = () => { string x = string.Join(",", w.Did); w.Did.Clear(); return x; };
                s.IconSize(32);
                s.Use(new[] { PinOf(@"C:\a.exe") });
                s.Click(s.Apps[0]); s.Click(s.Apps[0]); w.Time += 300; s.Click(s.Apps[0]);
                Eq(@"start C:\a.exe", did(), "a double or triple click starts once");
                w.Time += 2000; s.Click(s.Apps[0]);
                Eq("True ", s.Starting(s.Apps[0]) + " " + did(), "still starting");
                w.Time += 4000; s.Click(s.Apps[0]);
                Eq(@"start C:\a.exe", did(), "nothing came: again");
                var one = w.Add(@"C:\a.exe", "one"); w.Front = one.Handle; s.Refresh();
                s.Click(s.Apps[0]);
                Eq("False ", s.Starting(s.Apps[0]) + " " + did(), "its window came between two clicks: it stays");
                w.Time += 600; s.Click(s.Apps[0]);
                Eq("minimize " + one.Handle, did(), "in front: away");
                w.Time += 600; s.Click(s.Apps[0]);
                Eq("raise " + one.Handle, did(), "not in front: to the front");
                w.Add(@"C:\a.exe", "two"); s.Refresh(); w.Time += 600;
                Eq("Choose ", s.Click(s.Apps[0]) + " " + did(), "several: choose");
                s.New(s.Apps[0]); s.New(s.Apps[0]);
                Eq(@"start C:\a.exe", did(), "a new window, once");
                s.Close(s.Apps[0]);
                Eq(2, did().Split(',').Count(x => x.StartsWith("close")), "all are asked to close");
                w.Open.Clear(); w.Missing.Add(@"C:\a.exe"); s.Refresh(); s.LookAgain(true);
                Eq(true, s.Gone(s.Apps[0]), "the app is gone");
                w.Time += 9000; s.Click(s.Apps[0]);
                Eq("", did(), "and is not started");
                w.Missing.Clear(); w.Time += 9000; s.Click(s.Apps[0]);
                Eq(false, s.Gone(s.Apps[0]), "it is back: a click looks");
                w.Starts = false; w.Time += 600; s.Click(s.Apps[0]);
                Eq(false, s.Starting(s.Apps[0]), "a start that failed can be tried again");
            }
        }

        /// <summary>What a pin with arguments has started is its own, whatever else of the program runs.</summary>
        static void DockRuns()
        {
            Func<string, string, DockPin> pin = (args, dir) => new DockPin { Path = @"C:\g.exe", Args = args, Dir = dir, Name = "g" };
            var w = new DockFake();
            var game = new DockProc { Pid = 7, Since = 5000 };
            w.Runs = p => w.Procs[game.Pid] = game;
            Func<int, string, TopWindow> open = (pid, title) => { var x = w.Add(@"C:\g.exe", title); x.Pid = pid; return x; };
            Func<DockPin[], DockService> use = pins => { var x = new DockService(w, p => { }); x.Use(pins); return x; };
            using (var s = use(new[] { pin("-windowed", ""), PinOf(@"C:\g.exe") }))
            {
                s.Click(s.Apps[0]); w.Time += 60000; s.Click(s.Apps[0]);
                Eq(1, w.Did.Count, "it runs but has no window yet: a click does not start another");
                var runs = w.Runs; w.Runs = p => null;
                s.New(s.Apps[0]);
                Eq(2, w.Did.Count, "the menu does");
                w.Runs = runs;
                w.Did.Clear();
                var mine = open(7, "game"); s.Refresh();
                Eq("*g1 *g0", Ids(s), "its window is the pin's, not the plain one's");
                w.Time += 9000; s.Click(s.Apps[0]);
                Eq("raise " + mine.Handle, string.Join(",", w.Did), "and a click raises it");
                w.Did.Clear();
                open(8, "another"); s.Refresh();
                Eq("*g1 *g1", Ids(s), "one started elsewhere is not");
                w.Open.Clear(); s.Refresh(); w.Time += 9000; s.Click(s.Apps[0]);
                Eq(1, w.Did.Count, "it had a window and went to the tray: a click starts, that brings it back");
            }
            w.Open.Clear(); w.Procs.Clear(); w.Did.Clear();
            using (var s = use(new[] { pin("-a", ""), pin("-b", "") }))
            {
                s.Click(s.Apps[0]); w.Procs.Clear();
                open(9, "child"); w.Procs[9] = new DockProc { Pid = 9, Parent = 7, Since = 5000 + 10000000, Args = "" }; s.Refresh();
                Eq("*g1 *g0", Ids(s), "it handed over to a second process of the same program and left");
                w.Procs[10] = new DockProc { Pid = 10, Parent = 9, Since = 5000 + 20000000, Args = "" }; open(10, "grandchild"); s.Refresh();
                Eq("*g2 *g0", Ids(s), "and that to a third");
                w.Open.Clear(); s.Refresh();
                open(7, "reused"); w.Procs[7] = new DockProc { Pid = 7, Since = 9000, Args = "" }; s.Refresh();
                Eq("*g0 *g0 g1", Ids(s), "the same number, but another process");
                w.Open.Clear(); open(11, "late"); w.Procs[11] = new DockProc { Pid = 11, Parent = 7, Since = 5000 + 9000000000, Args = "" }; s.Refresh();
                Eq("*g0 *g0 g1", Ids(s), "a child much later: of another process with that number");
            }
            w.Open.Clear(); w.Procs.Clear();
            var late = new List<Action>(); w.Post = late.Add;
            using (var s = use(new[] { pin("-a", ""), pin("-b", "") }))
            {
                s.Click(s.Apps[1]); open(7, "quick"); s.Refresh();
                Eq("*g0 *g0 g1", Ids(s), "its window was faster than the word from Windows");
                foreach (var a in late.ToArray()) a();
                Eq("*g0 *g1", Ids(s), "then it is the pin's");
            }
            w.Post = a => a();

            // After a restart of ours nobody knows who started it
            w.Open.Clear(); w.Procs.Clear();
            open(20, "One"); open(20, "Two"); w.Procs[20] = new DockProc { Pid = 20, Since = 5, Args = "-windowed" };
            using (var s = use(new[] { pin("-windowed", "") }))
            {
                Eq("*g2 True", Ids(s) + " " + s.Apps[0].Guess, "running with just these arguments: the pin's");
                w.Procs[20].Args = "-other"; s.Refresh();
                Eq("*g0 g2", Ids(s), "with others it is not");
                w.Procs[20].Args = null; s.Refresh();
                Eq("*g2", Ids(s), "not known, and no other pin could be meant");
                s.Use(new[] { pin("-windowed", ""), pin("-b", "") });
                Eq("*g0 *g0 g2", Ids(s), "two could be");
                s.Use(new[] { pin("-windowed", ""), PinOf(@"C:\g.exe") });
                Eq("*g0 *g2", Ids(s), "the plain one has them");
                w.Open.Clear(); s.Use(new[] { pin("-a", @"C:\1"), pin("-a", @"C:\2") }); w.Time += 9000; s.Click(s.Apps[1]);
                open(7, "x"); s.Refresh();
                Eq("*g0 *g1", Ids(s), "the folder tells two pins apart");
                Eq(2, s.Apps.Select(a => a.Id).Distinct().Count(), "in everything");
            }
            Eq("False True", pin("-a", @"C:\1").Same(pin("-a", @"C:\2")) + " " + pin("-a", @"C:\1").Same(pin("-a", @"c:\1")), "the same only with the same folder");
        }

        static void DockProcesses()
        {
            Eq("-a \"b c\"", DockRules.ArgsOf("\"C:\\Program Files\\g.exe\"  -a \"b c\" "), "arguments");
            Eq("-a", DockRules.ArgsOf(@"C:\Program Files\g.exe -a"), "without quotes");
            Eq("x", DockRules.ArgsOf("g x"), "only a name");
            Eq("", DockRules.ArgsOf(null), "nothing");
            var w = new DockWorld(a => a());
            using (var me = System.Diagnostics.Process.GetCurrentProcess())
            {
                var p = w.Process(me.Id);
                Eq(me.StartTime.ToFileTimeUtc() + " True", p.Since + " " + (p.Parent > 0), "this process");
                Eq(DockRules.ArgsOf(Environment.CommandLine), p.Args, "and what it was started with");
                // Without arguments it ends at once and shows nothing
                DockProc run;
                Eq(true, DockWorld.Launch(Path.Combine(Environment.SystemDirectory, "rundll32.exe"), "", "", out run), "started");
                Eq(me.Id + " True ", run.Parent + " " + (run.Since > p.Since) + " " + run.Args, "known from the start");
                Eq(true, WeatherWindow.WaitFor(() => w.Process(run.Pid) == null || !w.Process(run.Pid).Same(run), 10000), "and that it is gone");
            }
        }

        static void DockLongNames()
        {
            OnSta(() => WithFolder(dir =>
            {
                string file = Path.Combine(dir, "A long program name.exe");
                File.WriteAllText(file, "");
                var b = new StringBuilder(1024);
                GetShortPathName(file, b, 1024);
                if (b.ToString().IndexOf('~') < 0) { Console.WriteLine("(no short names on this drive)"); return; }
                Eq(file, DockWorld.ReadOne(b.ToString()).Path, "a short name is the same program");
                Eq(@"C:\no~1\x.exe", DockWorld.Long(@"C:\no~1\x.exe"), "one that is not there stays");
            }));
        }

        static void DockPinning()
        {
            var w = new DockFake { Shortcuts = f => f.Select(x => PinOf(x)).ToList() };
            string saved = "-";
            using (var s = new DockService(w, p => saved = string.Join(",", p.Select(x => x.Name))))
            {
                w.Add(@"C:\a.exe", "a"); w.Add(@"C:\b.exe", "b");
                s.Use(new[] { PinOf(@"C:\x.exe"), PinOf(@"C:\y.exe") });
                Eq("-", saved, "what comes from the settings is not saved again");
                s.Pin(s.Apps[3]);
                Eq("*x0 *y0 *b1 a1", Ids(s), "pinned");
                s.Pin(s.Apps[2]);
                Eq(3, s.Pins.Count, "not twice");
                s.Move(s.Pins[2], 0);
                Eq("*b1 *x0 *y0 a1", Ids(s), "moved");
                s.Drop(new[] { @"C:\n.exe", @"C:\X.exe" }, 1);
                Eq(",n,x,y", saved, "dropped where it was let go, not twice");
                s.Unpin(s.Apps[0]);
                Eq("*n0 *x0 *y0 a1 b1", Ids(s), "removed, but it still runs");
                Eq("n,x,y", saved, "saved");
                s.Drop(Enumerable.Range(0, 99).Select(i => @"C:\n" + i + ".exe").ToArray(), 0);
                Eq(DockService.MostPins, s.Pins.Count, "not without end");
            }
        }

        static void DockIcons()
        {
            var late = new List<Action>();
            var made = new List<Bitmap>();
            var w = new DockFake { Post = late.Add, Icon = (p, px) => { var b = new Bitmap(px, px); made.Add(b); return b; } };
            Func<Bitmap, bool> dead = b => { try { return b.Width < 0; } catch (ArgumentException) { return true; } };
            var s = new DockService(w, p => { });
            w.Add(@"C:\a.exe", "a"); s.Refresh(); s.IconSize(32); s.IconSize(48);
            foreach (var a in late.ToArray()) a();
            late.Clear();
            Eq("48 1", s.Info(s.Apps[0]).Icon.Width + " " + made.Count(dead), "the late answer for the old size is dropped");
            for (int i = 0; i < 200; i++) { w.Open.Clear(); w.Add(@"C:\p" + i + ".exe", "p"); s.Refresh(); foreach (var a in late.ToArray()) a(); late.Clear(); }
            Eq(true, s.Icons <= DockService.MostIcons && made.Count(b => !dead(b)) == s.Icons, "icons are not kept without end");
            Eq(true, s.Info(s.Apps[0]) != null, "the one on show is");
            w.Add(@"C:\q.exe", "q"); s.Refresh(); s.Dispose();
            foreach (var a in late.ToArray()) a();
            Eq(0, made.Count(b => !dead(b)), "none is left");
        }

        static void DockEdges()
        {
            Func<uint, uint, string> mend = (a, b) =>
            {
                using (var bmp = new Bitmap(2, 1, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                {
                    var d = bmp.LockBits(new Rectangle(0, 0, 2, 1), System.Drawing.Imaging.ImageLockMode.ReadWrite, bmp.PixelFormat);
                    Marshal.WriteInt32(d.Scan0, 0, unchecked((int)a)); Marshal.WriteInt32(d.Scan0, 4, unchecked((int)b));
                    AppCatalog.Premultiply(d);
                    string s = Marshal.ReadInt32(d.Scan0, 0).ToString("X8") + " " + Marshal.ReadInt32(d.Scan0, 4).ToString("X8");
                    bmp.UnlockBits(d);
                    return s;
                }
            };
            Eq("80800000 FF102030", mend(0x80FF0000, 0xFF102030), "transparency is worked in");
            Eq("80800000 FF102030", mend(0x80800000, 0xFF102030), "not twice");
            Eq("FF800000 00000000", mend(0x00800000, 0), "an icon without any");
        }

        /// <summary>A real shortcut file in a folder of our own, read as if it was dropped. Nothing is started.</summary>
        static void DockShortcuts()
        {
            OnSta(() => WithFolder(dir =>
            {
                string notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe"), file = Path.Combine(dir, "My notes.lnk");
                object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                Func<object, string, System.Reflection.BindingFlags, object, object> call = (o, n, how, v) => o.GetType().InvokeMember(n, how, null, o, new[] { v });
                object link = call(shell, "CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, file);
                call(link, "TargetPath", System.Reflection.BindingFlags.SetProperty, notepad);
                call(link, "Arguments", System.Reflection.BindingFlags.SetProperty, "list.txt");
                call(link, "WorkingDirectory", System.Reflection.BindingFlags.SetProperty, dir);
                link.GetType().InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, link, null);
                Marshal.ReleaseComObject(link); Marshal.ReleaseComObject(shell);
                var p = DockWorld.ReadOne(file);
                Eq(notepad.ToLowerInvariant() + "|list.txt|My notes|" + dir, p.Path.ToLowerInvariant() + "|" + p.Args + "|" + p.Name + "|" + p.Dir, "a shortcut is read");
                Eq(null, DockWorld.ReadOne(Path.Combine(dir, "none.lnk")), "none there");
                var info = DockWorld.Find(p, 40);
                Eq("False 40 True", info.Gone + " " + (info.Icon == null ? 0 : info.Icon.Width) + " " + (info.Name.Length > 0), "icon and name of a program");
                Eq(true, DockWorld.Find(PinOf(Path.Combine(dir, "x.exe")), 0).Gone, "a program that is not there");
                foreach (var v in new[] { "app-1.0.9", "app-1.0.10" }) { Directory.CreateDirectory(Path.Combine(dir, v)); File.WriteAllText(Path.Combine(dir, v, "Chat.exe"), ""); }
                Eq(Path.Combine(dir, "app-1.0.10", "Chat.exe"), DockWorld.RealPath(dir + @"\app-*\Chat.exe"), "the newest version");
                Eq("", DockWorld.RealPath(dir + @"\app-*\Other.exe"), "none of them has it");
            }));
        }

        static void DockTexts()
        {
            foreach (var code in Lang.Available.Select(l => l.Key))
            {
                Lang.Use(code);
                DockFake w;
                using (var s = DockShots.Sample(out w))
                using (var f = new DockForm(s, r => new DockPlace { Screen = new Rectangle(0, 0, 1280, 720), Right = 1280, Floor = 720, K = 1 }, () => true, () => Point.Empty))
                    foreach (var a in s.Apps)
                    {
                        var rows = f.MenuRows(a);
                        var size = DockMenu.Measure(rows, 1, 1280);
                        using (var b = new Bitmap(size.Width, size.Height)) using (var g = Surface.Smooth(b)) DockMenu.Draw(g, rows, size, 1, 0, t => Eq("", t, "cut in " + code));
                    }
            }
            Lang.Use("en");
        }

        static void DockPage()
        {
            OnSta(() =>
            {
                Lang.Use("en");
                var app = new WindowApp { Settings = new Settings() };
                var w = new Ui.SettingsWindow(app);
                w.ShowPage("dock");
                Eq(true, w.Says(Lang.T("dock.taskbar.help")), "the settings say what is not done");
                var box = w.Box(Lang.T("dock.on")); box.ApplyTemplate(); box.IsChecked = true;
                Eq("True 1", app.Settings.Dock + " " + app.Applied, "switched on there");
            });
        }

        // ------------------------------------------------------------------ the real windows, unseen

        /// <summary>Windows knows that the real mouse is not on our window and says so after each move. Only our own word counts here.</summary>
        sealed class NoRealMouse : IMessageFilter { public bool PreFilterMessage(ref Message m) { return m.Msg == 0x2A3 && m.WParam == IntPtr.Zero; } }

        sealed class DockWindow : IDisposable
        {
            public readonly DockFake World = new DockFake();
            public readonly DockService Apps;
            public readonly DockForm Form;
            public DockPlace Place = new DockPlace { Screen = new Rectangle(0, 0, 1280, 720), Right = 1280, Floor = 720, K = 1 };
            public bool Game, Pressed;
            public Point Mouse = new Point(5, 5);
            public string Saved = "";

            public DockWindow(DockMode mode, bool moves = true)
            {
                Application.AddMessageFilter(quietMouse);      // this thread's only
                World.Add(@"C:\a.exe", "a"); World.Add(@"C:\b.exe", "b1"); World.Add(@"C:\b.exe", "b2");
                Apps = new DockService(World, p => Saved = string.Join(",", p.Select(x => x.Name)));
                Form = new DockForm(Apps, r => Place, () => Game, () => Mouse) { Pressed = () => Pressed, Clock = Clock, Moves = () => moves };
                Apps.Use(new[] { PinOf(@"C:\x.exe"), PinOf(@"C:\y.exe"), PinOf(@"C:\z.exe") });
                Eq(false, Form.Up || Form.Strip.Up, "nothing is shown before it is told how");
                Form.Use(mode, 1, true);
            }

            public Point Icon(int i) { var c = Form.Layout_.Cells[i]; return new Point(c.X + c.Width / 2, c.Height / 2); }
            static void Post(Control c, int msg, int wp, Point p) { PostInput(c.Handle, msg, (IntPtr)wp, (IntPtr)((long)p.Y << 16 | (uint)(ushort)p.X)); Application.DoEvents(); }
            public void MoveTo(Point p, int keys = 0) { Mouse = new Point(Form.Area.X + p.X, Form.Area.Y + p.Y); Post(Form, 0x200, keys, p); }
            public void Click(Point p, int down = 0x201) { MoveTo(p); Post(Form, down, 1, p); Post(Form, down + 1, 0, p); }
            public void ClickRow(int n) { var r = Form.Menu_.Row(n); var p = new Point(r.X + 20, r.Y + 5); Post(Form.Menu_, 0x200, 0, p); Post(Form.Menu_, 0x201, 1, p); Post(Form.Menu_, 0x202, 0, p); }
            public void Leave() { Mouse = new Point(5, 5); PostInput(Form.Handle, 0x2A3, (IntPtr)1, IntPtr.Zero); PostInput(Form.Menu_.Handle, 0x2A3, (IntPtr)1, IntPtr.Zero); Application.DoEvents(); }
            /// <summary>The mouse on the strip at the edge.</summary>
            public void Edge() { var z = Form.Strip.Zone; Mouse = new Point(z.X + z.Width / 2, z.Bottom - 1); Post(Form.Strip, 0x200, 0, new Point(z.Width / 2, z.Height - 1)); }
            long held = -1, ahead;
            /// <summary>From now on the dock's clock moves only by Skip, so that a slow PC sees the same as a fast one.</summary>
            public void Hold() { held = Recent.Ticks() + ahead; }
            public void Skip(int ms) { held += ms; }
            public void Release() { ahead = held - Recent.Ticks(); held = -1; }
            long Clock() { return held >= 0 ? held : Recent.Ticks() + ahead; }
            public bool Is(float to, int ms = 10000) { return WeatherWindow.WaitFor(() => Form.Out == to, ms); }
            public string Did() { string s = string.Join(",", World.Did); World.Did.Clear(); return s; }
            readonly NoRealMouse quietMouse = new NoRealMouse();
            public void Dispose() { Form.Dispose(); Apps.Dispose(); Application.RemoveMessageFilter(quietMouse); }
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int WindowLong(IntPtr h, int index);

        /// <summary>Found by the critic.</summary>
        static void DockWindowMore()
        {
            using (var d = new DockWindow(DockMode.Auto, false))       // Windows set to show no animations
            {
                d.Edge();
                Eq(true, d.Is(1), "without animations it is there at once");
                d.MoveTo(d.Icon(0)); d.Hold(); d.Leave();
                Eq(true, d.Is(0, 5000), "and gone at once: the clock stands still");
                d.Release();
            }
            using (var d = new DockWindow(DockMode.Auto))
            {
                // Beside the dock but on the strip, and it stays there
                var z = d.Form.Strip.Zone;
                d.Mouse = new Point(z.X + 2, z.Bottom - 1);
                Eq(false, d.Mouse.X >= d.Form.Area.X, "the strip is wider than the dock");
                int came = 0; bool was = false;
                var t = System.Diagnostics.Stopwatch.StartNew();
                while (t.ElapsedMilliseconds < 3500)
                {
                    if (d.Form.Strip.Up) PostInput(d.Form.Strip.Handle, 0x200, IntPtr.Zero, (IntPtr)(1 << 16 | 2));      // Windows says so by itself when a window comes under the mouse
                    WeatherWindow.Wait(20);
                    bool now = d.Form.Out > 0;
                    if (now && !was) came++;
                    was = now;
                }
                Eq(1, came, "a mouse that is left at the edge calls the dock once");
                d.Mouse = new Point(5, 5);
                Eq(true, WeatherWindow.WaitFor(() => d.Form.Strip.Up && !d.Form.Ticking, 10000), "once it has been away the strip waits again");
                d.Edge();
                Eq(true, d.Is(1), "and works");
                d.MoveTo(d.Icon(0)); WeatherWindow.Wait(300);
                foreach (int at in new[] { 20, 90, DockForm.SlideMs - 1 })       // the last is its last frame
                {
                    d.Hold();
                    d.Leave();
                    Eq(true, WeatherWindow.WaitFor(() => !d.Form.Wanted, 5000), "it leaves");
                    d.Skip(at);
                    Eq(true, WeatherWindow.WaitFor(() => d.Form.Out < 1, 5000) && d.Form.Out > 0, "on its way, " + at);
                    d.MoveTo(new Point(d.Icon(0).X, 2));
                    d.Skip(DockForm.SlideMs);
                    Eq(true, d.Is(1, 5000), "back on it while it slides away: it stays, " + at);
                    d.Release();
                    WeatherWindow.Wait(700);
                    Eq("1 False", d.Form.Out + " " + d.Form.Ticking, "for good, " + at);
                }
            }
            using (var d = new DockWindow(DockMode.Always))
            {
                d.Is(1); WeatherWindow.Wait(400);
                foreach (var w in d.World.Open.Where(x => x.Title[0] == 'b').ToArray()) { d.World.Open[d.World.Open.IndexOf(w)] = new TopWindow { Handle = w.Handle, Pid = w.Pid, Path = w.Path, Title = "new " + w.Title }; }
                d.Click(d.Icon(4));
                Eq("new b1,new b2", d.Form.Menu_.Up ? string.Join(",", d.Form.Menu_.Rows.Select(r => r.Text)) : "", "the list has today's titles");
                d.Leave(); WeatherWindow.Wait(700);

                var p = d.Icon(0);
                d.MoveTo(p); PostInput(d.Form.Handle, 0x201, (IntPtr)1, (IntPtr)((long)p.Y << 16 | (uint)p.X)); Application.DoEvents();
                d.Form.Capture = false; WeatherWindow.Wait(50);
                PostInput(d.Form.Handle, 0x202, IntPtr.Zero, (IntPtr)((long)p.Y << 16 | (uint)p.X)); Application.DoEvents();
                Eq("", d.Did(), "a press that was taken away is no click");
                d.MoveTo(p); PostInput(d.Form.Handle, 0x201, (IntPtr)1, (IntPtr)((long)p.Y << 16 | (uint)p.X)); Application.DoEvents();
                d.MoveTo(new Point(d.Icon(2).X + 8, p.Y));       // the button is up, and nobody told us
                PostInput(d.Form.Handle, 0x202, IntPtr.Zero, (IntPtr)((long)p.Y << 16 | (uint)(d.Icon(2).X + 8))); Application.DoEvents();
                Eq("", d.Saved, "no drag without the button");

                d.World.Shortcuts = f => new List<DockPin> { null };
                d.Form.Take(new[] { @"C:\folder.lnk" }, new Point(d.Form.Area.X + 9, d.Form.Area.Y + 9));
                Eq(Lang.T("dock.cannot"), d.Form.Label_, "what cannot be pinned is said");
                d.World.Plain = true; WeatherWindow.Wait(400); d.Apps.New(d.Apps.Apps[0]);
                Eq(Lang.T("dock.noargs"), d.Form.Label_, "arguments that were left out are said");
                d.MoveTo(d.Icon(0)); d.MoveTo(new Point(d.Icon(0).X + 3, d.Icon(0).Y)); d.Leave(); d.MoveTo(d.Icon(0));
                Eq(Lang.T("dock.noargs"), d.Form.Label_, "and stay while the mouse is on the same icon");
                d.MoveTo(d.Icon(1));
                Eq("y", d.Form.Label_, "another one: its name");
                WeatherWindow.Wait(400); d.World.Time += 9000; d.Click(d.Icon(1), 0x207);
                Eq(Lang.T("dock.noargs"), d.Form.Label_, "said while the mouse is on it");
                Eq(true, WeatherWindow.WaitFor(() => d.Form.Label_ == "y", 8000), "after its time the name is back");

                // Windows that may only be the pin's: closing says which
                d.World.Open.Clear();
                var g = d.World.Add(@"C:\g.exe", "Level 3"); d.World.Procs[g.Pid] = new DockProc { Pid = g.Pid, Since = 1, Args = "-w" };
                d.Apps.Use(new[] { PinOf(@"C:\g.exe", "-w") });
                Eq(Lang.T("dock.new") + "," + Lang.T("dock.unpin") + ",,Level 3," + Lang.T("dock.close"), string.Join(",", d.Form.MenuRows(d.Apps.Apps[0]).Select(r => r.Text)), "the menu names what it closes");
            }
        }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ILinkTo { void a(); void b(); void SetIDList(IntPtr list); }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHParseDisplayName(string name, IntPtr bind, out IntPtr list, uint a, out uint b);

        /// <summary>A shortcut as Windows makes it for an app from the Store: no path in it.</summary>
        static void DockStoreShortcut()
        {
            const string id = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";
            OnSta(() => WithFolder(dir =>
            {
                IntPtr list; uint o;
                if (AppCatalog.NameOf(id) == null || SHParseDisplayName("shell:AppsFolder\\" + id, IntPtr.Zero, out list, 0, out o) != 0) { Console.WriteLine("(no Settings app here)"); return; }
                object link = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046")));
                string file = Path.Combine(dir, "Store app.lnk");
                ((ILinkTo)link).SetIDList(list); Marshal.FreeCoTaskMem(list);
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(file, true);
                Marshal.ReleaseComObject(link);
                var p = DockWorld.ReadOne(file);
                Eq(id, p == null ? "none" : p.AppId.ToLowerInvariant(), "a Store app's shortcut leads to its id");
                foreach (var no in new[] { dir, "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}" })      // a folder; "This PC"
                {
                    if (SHParseDisplayName(no, IntPtr.Zero, out list, 0, out o) != 0) continue;
                    link = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046")));
                    ((ILinkTo)link).SetIDList(list); Marshal.FreeCoTaskMem(list);
                    ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(file, true);
                    Marshal.ReleaseComObject(link);
                    Eq(null, DockWorld.ReadOne(file), "that is no app");
                }
            }));
        }

        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Native.RECT r);
        static Rectangle RealArea(Form f) { Native.RECT r; GetWindowRect(f.Handle, out r); return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom); }

        static void DockWindowSteps()
        {
            using (var d = new DockWindow(DockMode.Auto))
            {
                Eq("0 True", d.Form.Out + " " + d.Form.Strip.Up, "it hides by itself");
                Eq(true, d.Form.Strip.Zone.Bottom == 720 && d.Form.Strip.Zone.Height <= 2, "all that is there is a strip at the edge");
                foreach (var f in new Form[] { d.Form, d.Form.Strip }) Eq(true, (WindowLong(f.Handle, -20) & 0x08000080) == 0x08000080, "never active, not in Alt+Tab");
                d.Edge(); d.Mouse = new Point(5, 5); WeatherWindow.Wait(400); WeatherWindow.WaitFor(() => !d.Form.Ticking, 5000);
                Eq("0 False", d.Form.Out + " " + d.Form.Ticking, "the mouse only passed by");
                d.Pressed = true; d.Edge(); WeatherWindow.Wait(400);
                Eq(0f, d.Form.Out, "nor while a button is down there");
                d.Hold(); d.Pressed = false; d.Skip(DockForm.RestMs);
                WeatherWindow.WaitFor(() => d.Form.Wanted, 5000); d.Skip(DockForm.SlideMs);
                Eq(true, d.Is(1, 5000), "it rests: the dock comes");
                Eq(false, d.Form.Strip.Up, "the strip is gone meanwhile");
                Eq(720, d.Form.Area.Bottom, "it stands on the edge");
                d.Click(d.Icon(0));
                Eq("", d.Did(), "a click right when it came is not taken");
                d.Skip(DockForm.SettleMs); d.Release();
                d.MoveTo(d.Icon(1));
                Eq("y", d.Form.Label_, "the name of the one under the mouse");
                WeatherWindow.Wait(800); WeatherWindow.WaitFor(() => !d.Form.Ticking, 5000);
                Eq("1 False", d.Form.Out + " " + d.Form.Ticking, "it stays while the mouse is on it, with no timer");
                d.Click(d.Icon(0)); d.Click(d.Icon(0));
                Eq(@"start C:\x.exe", d.Did(), "a double click starts once");
                d.Leave();
                Eq("", d.Form.Label_, "the name goes with the mouse");
                Eq(1f, d.Form.Out, "it waits a little");
                Eq(true, d.Is(0), "and goes");
                Eq("True False", d.Form.Strip.Up + " " + d.Form.Ticking, "the strip is back, nothing runs");

                d.Edge(); d.Is(1); d.Game = true; d.Form.Use(DockMode.Auto, 1, true);
                Eq("0 False False", d.Form.Out + " " + d.Form.Strip.Up + " " + d.Form.Ticking, "a game: gone at once, the strip too");
                d.Game = false; d.Form.Use(DockMode.Auto, 1, true);
                Eq("0 True", d.Form.Out + " " + d.Form.Strip.Up, "afterwards it waits at the edge again");
            }
            using (var d = new DockWindow(DockMode.Always))
            {
                Eq(true, d.Is(1), "always there");
                WeatherWindow.Wait(400);
                d.Click(d.Icon(4));
                Eq("2 ", d.Form.Menu_.Rows.Count + " " + d.Did(), "several windows: a list");
                WeatherWindow.Wait(DockMenu.SettleMs + 50);
                d.ClickRow(1);
                Eq("raise 103 False", d.Did() + " " + d.Form.Menu_.Up, "one is chosen");
                d.Click(d.Icon(3), 0x204);
                Eq("Open a new window|Pin to the dock||Close window", string.Join("|", d.Form.Menu_.Rows.Select(r => r.Text)), "the menu");
                WeatherWindow.Wait(DockMenu.SettleMs + 50);
                d.ClickRow(3);
                Eq("close 101", d.Did(), "asked to close");
                d.Click(d.Icon(3), 0x204);
                d.World.Open.RemoveAll(x => x.Title == "a"); d.Apps.Refresh();
                Eq(false, d.Form.Menu_.Up, "the window it is about is gone: so is the menu");
                d.Click(d.Icon(3));
                Eq("", d.Did(), "a click on what has just moved there is not taken");
                WeatherWindow.Wait(400);
                d.Click(d.Icon(2), 0x207);
                Eq(@"start C:\z.exe", d.Did(), "middle click");

                var p = d.Icon(0);
                d.MoveTo(p); PostInput(d.Form.Handle, 0x201, (IntPtr)1, (IntPtr)((long)p.Y << 16 | (uint)p.X)); Application.DoEvents();
                for (int x = p.X; x <= d.Icon(2).X + 10; x += 9) d.MoveTo(new Point(x, p.Y), 1);
                PostInput(d.Form.Handle, 0x202, IntPtr.Zero, (IntPtr)((long)p.Y << 16 | (uint)(d.Icon(2).X + 10))); Application.DoEvents();
                Eq("y,z,x", d.Saved, "dragged to another place");
                Eq("", d.Did(), "and not started");

                d.World.Shortcuts = f => f.Select(x => PinOf(x)).ToList();
                d.Form.Take(new[] { @"C:\new.exe" }, new Point(d.Form.Area.X + d.Icon(1).X - 4, d.Form.Area.Y + 5));
                Eq("y,new,z,x", d.Saved, "dropped between two");

                d.Place.Floor = 672; d.Place.K = 1.5f; PostInput(d.Form.Handle, DockForm.TaskbarCreated, IntPtr.Zero, IntPtr.Zero);
                WeatherWindow.WaitFor(() => d.Form.Area.Bottom == 672);
                Eq("672 60", d.Form.Area.Bottom + " " + d.Form.Layout_.Icon, "Explorer started again: another place and scale");
                Eq(d.Form.Area, RealArea(d.Form), "the window ends with the dock");
                d.Leave(); WeatherWindow.WaitFor(() => !d.Form.Ticking, 5000);
                Eq("1 False", d.Form.Out + " " + d.Form.Ticking, "it stays, and nothing runs");
                d.Form.Use(DockMode.Auto, 1, true);
                Eq(true, d.Is(0), "switched to the other way it goes");
            }
            // The real hooks, on this desktop's own window
            int hooks = DockWatch.Hooks, told = 0;
            using (var w = new DockWatch(h => false))
            {
                w.Moved += () => told++;
                Eq(true, DockWatch.Hooks >= hooks + 3, "hooked");
                WeatherWindow.Wait(100);
            }
            Eq(hooks, DockWatch.Hooks, "and let go of");
        }
    }
}
