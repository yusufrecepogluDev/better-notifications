using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>The page "tasks". The processes are made up; the only real ones looked at are read, never asked to close.</summary>
    static partial class Tests
    {
        static void TasksTests()
        {
            Step("task rules", TaskRulesHold); Step("task numbers", TaskNumbers); Step("task ending", TaskEnding); Step("task clicks", TaskClicks); Step("task table", TaskTable); Step("task review", TaskReview);
            Step("task page", TaskPageHolds); Step("task late", TaskLate); Step("task real", TaskReal);
            Step("task fits", () => PageFits(() => new TasksPanel(), "far too long", "uzun ad", "طويل", "Desktop Window", "Masaüstü"));
        }

        sealed class FakeTasks : ITaskWorld
        {
            public TaskReading Now = new TaskReading { MemoryTotal = 16L << 30, MemoryUsed = 8L << 30 };
            public readonly HashSet<string> Locked = new HashSet<string>();
            public readonly List<string> Did = new List<string>();
            public bool Stubborn, Refuses, Dead;

            public TaskRaw Add(string image, int pid, long start, long cpu = 0, long mb = 10, int parent = 0)
            {
                var p = new TaskRaw { Id = new TaskId(pid, start), Image = image + ".exe", Cpu = cpu, Memory = mb << 20, Parent = parent, Session = 1 };
                Now.All.Add(p);
                return p;
            }
            public TaskReading Read() { if (Dead) throw new InvalidOperationException(); return new TaskReading { Busy = Now.Busy, Total = Now.Total, MemoryTotal = Now.MemoryTotal, MemoryUsed = Now.MemoryUsed, All = Now.All.Select(p => new TaskRaw { Id = p.Id, Image = p.Image, Cpu = p.Cpu, Memory = p.Memory, Parent = p.Parent, Session = 1 }).ToList() }; }
            public TaskFacts Facts(TaskRaw p) { return new TaskFacts { Path = @"C:\made-up\" + p.Image, MayEnd = !Locked.Contains(p.Image) }; }
            public string NameOf(TaskFacts f, string image) { return Path.GetFileNameWithoutExtension(image); }
            public Bitmap IconOf(TaskFacts f) { return null; }
            static string Ids(IEnumerable<TaskId> ids) { return string.Join(",", ids.Select(i => i.Pid + "/" + i.Start).OrderBy(x => x, StringComparer.Ordinal).ToArray()); }
            public void AskToClose(TaskId[] ids) { Did.Add("close " + Ids(ids)); if (!Stubborn) Now.All.RemoveAll(p => ids.Contains(p.Id)); }
            public bool End(TaskId id) { Did.Add("end " + Ids(new[] { id })); if (Refuses) return false; Now.All.RemoveAll(p => p.Id.Equals(id)); return true; }
            public string Done { get { var s = string.Join("|", Did.ToArray()); Did.Clear(); return s; } }
        }

        /// <summary>The page over made-up processes, with a clock of its own.</summary>
        sealed class TaskStage : IDisposable
        {
            public readonly FakeTasks World = new FakeTasks();
            public readonly TaskService Service;
            public readonly TasksPanel Page;
            public long Ms = 100000;
            public PanelLayout L;

            public TaskStage()
            {
                Service = new TaskService(World, a => a(), a => a(), true);
                Page = new TasksPanel(Service) { Host = new Island1 { Settings = new Settings(), CaptureProtected = true }, Uptime = () => Ms };
                Page.Start(); Page.SettingsChanged(new Settings());
            }
            public void Open() { Page.IsOpen = true; Page.Opened(); Look(); Look(); Ms += 1000; Lay(); }
            /// <summary>Two seconds pass and the computer is looked at again.</summary>
            public void Look() { Ms += TaskService.Every; World.Now.Total += 1000; Service.Look(); Lay(); }
            public void Wait(long ms) { for (long end = Ms + ms; Ms < end; ) { Ms = Math.Min(end, Ms + 250); if (Page.TickMs > 0) Page.Tick(); } Lay(); }
            public void Lay() { L = new PanelLayout(1f, false); Page.Build(L); }
            public string Rows { get { return string.Join(" ", L.Items.Where(i => i.Id == TasksPanel.IconId).Select(i => i.Index + ":" + ((TaskApp)i.Tag).Name).ToArray()); } }
            public Item Of(int id, string name) { return L.Items.Find(i => i.Id == id && ((TaskApp)i.Tag).Name == name); }
            public void Press(int id, string name) { Hit(Of(id, name)); }
            /// <summary>The mouse goes down on it and up again.</summary>
            public void Hit(Item it) { Page.Press(it); if (it != null) Page.Click(it); Lay(); }
            /// <summary>Up to the offer of force.</summary>
            public void Offer(string name)
            {
                World.Stubborn = true;
                Press(TasksPanel.EndId, name); Wait(1000); Press(TasksPanel.EndId, name);
                Look(); Look(); Look(); Wait(1000);
                World.Did.Clear();
            }
            public void Dispose() { Page.IsOpen = false; Page.Dispose(); }
        }

        static void TaskRulesHold()
        {
            const string W = @"C:\Windows", Own = @"C:\apps\BetterNotifications.exe";
            Func<string, int, int, bool, bool, bool, bool> may = (path, pid, session, critical, opened, full) => TaskRules.MayEnd(path, pid, session, critical, opened, full, 100, 1, Own, W);
            Eq(true, may(@"C:\apps\game.exe", 50, 1, false, true, false), "an ordinary program");
            Eq(false, may(@"C:\apps\game.exe", 50, 0, false, true, false), "session 0");
            Eq(false, may(@"C:\apps\game.exe", 50, 2, false, true, false), "somebody else's session");
            Eq(false, may(@"C:\apps\game.exe", 50, 1, true, true, false), "critical for Windows");
            Eq(false, may(@"C:\apps\game.exe", 50, 1, false, false, false), "Windows does not let us");
            Eq(false, may(@"C:\apps\game.exe", 50, 1, false, true, true), "runs as administrator");
            Eq(false, may("", 50, 1, false, true, false), "nobody knows what it is");
            Eq(false, may(@"c:\APPS\betternotifications.exe", 51, 1, false, true, false), "this app's other processes");
            Eq(false, may(@"C:\apps\game.exe", 100, 1, false, true, false), "this process");
            foreach (var n in new[] { @"C:\Windows\explorer.exe", @"c:\windows\System32\dwm.exe", @"C:\Windows\System32\csrss.exe", @"C:\WINDOWS\system32\winlogon.exe", @"C:\Windows\SystemApps\x\SearchHost.exe", @"D:\odd\Explorer.EXE", @"D:\odd\WINLOGON.exe" })
                Eq(false, may(n, 50, 1, false, true, false), "Windows' own: " + n);
            Eq(true, may(@"C:\Windows Tools\game.exe", 50, 1, false, true, false), "a folder that only begins alike");
        }

        static void TaskNumbers()
        {
            using (var s = new TaskStage())
            {
                var w = s.World;
                var a1 = w.Add("browser", 10, 1, 500, 100); var a2 = w.Add("browser", 11, 2, 500, 200);
                var g = w.Add("game", 12, 1, 9000, 1000); w.Add("notes", 13, 1, 0, 5);
                s.Page.IsOpen = true; s.Page.Opened(); s.Lay();
                Eq(true, s.L.Find(TasksPanel.LoadingId) != null, "nothing known yet: says so");
                s.Look();
                Eq(true, s.L.Find(TasksPanel.LoadingId) != null && s.Service.Loaded && !s.Service.Ready, "one look does not tell a load");
                w.Now.Busy += 400; a1.Cpu += 100; a2.Cpu += 150; g.Cpu += 50;
                s.Look();
                Eq("0:browser 1:game 2:notes", s.Rows, "by processor, the processes of one app together");
                var b = s.Service.Apps.First(x => x.Name == "browser");
                Eq("0.25 300 2", b.Cpu.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + (b.Memory >> 20) + " " + b.Ids.Length, "added up");
                Eq(0.4, s.Service.Busy, "the whole load");
                s.Hit(s.L.Find(TasksPanel.MemoryId));
                Eq("0:game 1:browser 2:notes", s.Rows, "by memory");
                // The same number again, another program: its past is not this one's load
                w.Now.All.Remove(a1); w.Add("browser", 10, 99, 70, 100); g.Cpu += 0;
                s.Look();
                Eq(0.07, s.Service.Apps.First(x => x.Name == "browser").Cpu, "a number used again starts from nothing");

                w.Now.All.Clear();
                w.Add("host", 20, 5); w.Add("msedgewebview2", 21, 6, 0, 50, 20); w.Add("msedgewebview2", 22, 7, 0, 50, 21); w.Add("msedgewebview2", 23, 3, 0, 1, 20);
                s.Look();
                Eq("host 3, msedgewebview2 1", string.Join(", ", s.Service.Apps.Select(x => x.Name + " " + x.Ids.Length).OrderBy(x => x).ToArray()), "a web view belongs to the app that started it, not to one that is younger than it");
                w.Locked.Add("msedgewebview2.exe");
                s.Page.IsOpen = false; s.Page.Closed();
                s.Page.IsOpen = true; s.Page.Opened(); s.Look();
                Eq(false, s.Service.Apps.First(x => x.Name == "host").MayEnd, "one process that must stay keeps the whole app");
                for (int i = 0; i < 9; i++) w.Add("p" + i, 30 + i, 1, 0, 100 + i);
                s.Look();
                Eq(6, s.L.Items.Count(i => i.Id == TasksPanel.IconId), "the six heaviest");
                Draws(s.Page, s.L);
            }
        }

        static void TaskEnding()
        {
            using (var s = new TaskStage())
            {
                var w = s.World;
                w.Add("game", 10, 1, 0, 500); w.Add("game", 11, 2, 0, 500); w.Add("shell", 12, 1, 0, 100); w.Add("notes", 13, 1, 0, 50);
                w.Locked.Add("shell.exe");
                s.Open();
                Eq(true, s.Of(TasksPanel.EndId, "shell") == null && s.Of(TasksPanel.EndId, "game") != null, "no button on what must stay");
                Eq(0, s.Page.TickMs, "no ticking while nothing is asked");
                var button = s.Of(TasksPanel.EndId, "game").Rect;
                s.Press(TasksPanel.EndId, "game");
                Eq("", w.Done, "the first click only asks");
                Eq(true, s.Of(TasksPanel.StateId, "game") != null && s.Of(TasksPanel.EndId, "game").Rect == button && s.Page.TickMs > 0, "names the app, the button stays where it is");
                s.Wait(5000);
                Eq(true, s.Of(TasksPanel.StateId, "game") == null && s.Page.TickMs == 0, "falls back after five seconds");
                s.Press(TasksPanel.EndId, "game");
                Eq("", w.Done, "and then asks again");
                s.Wait(1000);
                s.Press(TasksPanel.EndId, "game");
                Eq("close 10/1,11/2", w.Done, "the second asks the windows to close");
                Eq(true, s.Of(TasksPanel.EndId, "notes") == null, "one at a time");
                s.Look();
                Eq(true, s.Rows.IndexOf("game", StringComparison.Ordinal) < 0 && s.Of(TasksPanel.EndId, "notes") != null, "gone");
                Eq("", w.Done, "and nothing was forced");
                Eq(0, s.Page.TickMs, "nothing goes on");

                // It asks about unsaved work, or hangs
                w.Stubborn = true;
                s.Ms += 5000;
                s.Press(TasksPanel.EndId, "notes"); s.Wait(1000); s.Press(TasksPanel.EndId, "notes");
                w.Done.ToString();
                s.Look(); s.Look();
                Eq(true, s.Of(TasksPanel.ForceId, "notes") == null, "not offered before five seconds");
                s.Wait(1100);
                Eq(true, s.Of(TasksPanel.ForceId, "notes") == null, "nor on what was seen before they were over");
                s.Look();
                Eq(true, s.Of(TasksPanel.ForceId, "notes") != null, "still there: force is offered");
                Draws(s.Page, s.L);
                s.Press(TasksPanel.ForceId, "notes");
                Eq("", w.Done, "not to a click that was on its way");
                s.Wait(1000); s.Press(TasksPanel.ForceId, "notes");
                Eq("", w.Done, "the first click on it only asks");
                Draws(s.Page, s.L);
                s.Wait(16000);
                Eq(true, s.Of(TasksPanel.ForceId, "notes") == null && s.Of(TasksPanel.EndId, "notes") != null, "the offer ends too");

                s.Press(TasksPanel.EndId, "notes"); s.Wait(1000); s.Press(TasksPanel.EndId, "notes");
                Eq("close 13/1", w.Done, "asked anew");
                s.Look(); s.Look(); s.Look(); s.Wait(1000);
                w.Refuses = true;
                s.Press(TasksPanel.ForceId, "notes"); s.Wait(1000); s.Press(TasksPanel.ForceId, "notes");
                Eq("end 13/1", w.Done, "forced");
                Eq(true, s.Of(TasksPanel.StateId, "notes") != null && s.Page.TickMs > 0, "could not: said");
                s.Wait(5000);
                Eq(true, s.Of(TasksPanel.EndId, "notes") != null, "and over");

                // It ends and the same app is started again: that one was never meant
                w.Refuses = false;
                s.Press(TasksPanel.EndId, "notes"); s.Wait(1000); s.Press(TasksPanel.EndId, "notes"); Eq("close 13/1", w.Done, "asked");
                w.Now.All.RemoveAll(p => p.Id.Pid == 13); w.Add("notes", 13, 77, 0, 50);
                s.Look(); s.Look(); s.Look();
                Eq(true, s.Of(TasksPanel.ForceId, "notes") == null && s.Of(TasksPanel.EndId, "notes") != null, "started again under the same number: left alone");

                // Leaving the page drops the question and the offer
                s.Press(TasksPanel.EndId, "notes");
                s.Page.IsOpen = false; s.Page.Closed();
                Eq(true, !s.Service.IsOpen && s.Service.Apps.Count == 0 && s.Page.TickMs == 0, "closed: nothing is read or kept");
                s.Open();
                s.Press(TasksPanel.EndId, "notes");
                Eq("", w.Done, "opened again: asks from the start");
            }
        }

        static void TaskClicks()
        {
            var was = IslandPanel.DoubleClickTime;
            IslandPanel.DoubleClickTime = () => 500;
            try
            {
                foreach (int gap in new[] { 0, 60, 250, 499 })
                    using (var s = new TaskStage())
                    {
                        s.World.Add("game", 10, 1, 0, 500); s.World.Stubborn = true;
                        s.Open();
                        // For longer than any question lasts
                        for (int i = 0; i < 60; i++) { var b = s.Of(TasksPanel.EndId, "game"); if (b != null) s.Hit(b); s.Ms += gap; if (s.Page.TickMs > 0) s.Page.Tick(); s.Lay(); }
                        Eq("", s.World.Done, "clicking on and on, every " + gap + " ms, ends nothing");
                    }
                long now = 0;
                var sure = new SureClick(() => now);
                object a = "a", b2 = "b";
                Func<object, bool> hit = x => { sure.Press(x); return sure.Click(x); };
                Eq(false, hit(a), "asks"); now = 400;
                Eq(false, hit(a), "too soon"); now = 899;
                Eq(false, hit(a), "the wait began anew"); now = 1399;
                Eq(true, hit(a), "a full quiet time later: yes"); now = 3000;
                hit(a); now = 4000;
                Eq(false, hit(b2), "yes to one is not yes to another"); Eq(b2, sure.About, "it asks about the other"); now = 8999;
                Eq(false, sure.Lapse(), "still asked"); now = 9000;
                Eq(false, hit(b2), "too late: asks again"); now = 10000;
                sure.Press(b2); now = 11000;
                Eq(false, hit(b2), "the press before was dragged off: asks from the start"); now = 12000;
                sure.Press(null); now = 12600;
                Eq(false, hit(b2), "pressed beside it: the same"); now = 13200;
                sure.Press(b2); now = 13900;
                Eq(true, sure.Click(b2), "what counts is when it was pressed"); now = 20000;
                Eq(false, sure.Click(b2), "a click nobody pressed is none"); Eq(null, sure.About, "it does not even ask");
            }
            finally { IslandPanel.DoubleClickTime = was; }

            // Rows that have just changed places take no click
            using (var s = new TaskStage())
            {
                s.World.Add("game", 10, 1, 0, 500); var n = s.World.Add("notes", 11, 1, 0, 5);
                s.Open();
                s.Hit(s.L.Find(TasksPanel.MemoryId)); s.Ms += 1000;
                n.Memory = 900L << 20;
                s.Look();
                Eq("0:notes 1:game", s.Rows, "sorted anew while the mouse is away");
                s.Press(TasksPanel.EndId, "notes");
                Eq(true, s.Of(TasksPanel.StateId, "notes") == null, "a click on what has just come there asks nothing");
                s.Ms += 1000;
                s.Press(TasksPanel.EndId, "notes");
                Eq(true, s.Of(TasksPanel.StateId, "notes") != null, "later it does");
            }
        }

        static readonly int[] Gaps = { 50, 100, 250, 400, 499, 500, 600, 700, 800, 1000, 1200 };

        /// <summary>Two clicks on a key with something in between: only two clean ones with a full pause get through.</summary>
        static void TaskTable()
        {
            var was = IslandPanel.DoubleClickTime;
            IslandPanel.DoubleClickTime = () => 500;
            try
            {
                foreach (string kind in new[] { "end", "force" })
                    foreach (string between in new[] { "nothing", "beside", "another key", "meter", "dragged off" })
                        foreach (int gap in Gaps)
                            using (var s = new TaskStage())
                            {
                                s.World.Add("game", 10, 1, 0, 500); s.World.Add("notes", 11, 1, 0, 50);
                                s.Open();
                                int id = TasksPanel.EndId;
                                if (kind == "force") { s.Offer("game"); id = TasksPanel.ForceId; }
                                var spot = s.Of(id, "game").Rect;
                                s.Press(id, "game");
                                Eq(true, s.World.Done == "" && s.Of(id, "game").Rect == spot, "one click only asks, " + kind);
                                s.Ms += gap - 10;
                                if (between == "beside") s.Page.Press(null);
                                else if (between == "another key") { var o = s.Of(TasksPanel.EndId, "notes"); if (o != null) s.Hit(o); else s.Page.Press(null); }
                                else if (between == "meter") s.Hit(s.L.Find(TasksPanel.CpuId));
                                else if (between == "dragged off") s.Page.Press(s.Of(id, "game"));
                                s.Ms += 10; s.Lay();
                                s.Press(id, "game");
                                Eq(between == "nothing" && gap >= 500 ? (kind == "end" ? "close 10/1" : "end 10/1") : "", s.World.Done, kind + ", " + between + " in between, " + gap + " ms");
                            }

                // One spot, clicked evenly for half a minute, whatever comes to stand there
                foreach (int gap in Gaps)
                    using (var s = new TaskStage())
                    {
                        s.World.Stubborn = true; s.World.Add("game", 10, 1, 0, 500);
                        s.Open(); s.Page.MouseOver(true); s.Lay();
                        var r = s.Of(TasksPanel.EndId, "game").Rect;
                        var at = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
                        bool offered = false;
                        for (long t = 0, next = 0; t < 30000; t += 10, s.Ms += 10)
                        {
                            if (t % 2000 == 1990) { s.World.Now.Total += 1000; s.Service.Look(); s.Lay(); }
                            if (t % 250 == 0 && s.Page.TickMs > 0) { s.Page.Tick(); s.Lay(); }
                            var f = s.Of(TasksPanel.ForceId, "game");
                            if (f != null) { offered = true; if (f.Rect.IntersectsWith(r)) { Eq(false, true, "force stands where the other key was"); break; } }
                            if (t < next) continue;
                            next += gap;
                            s.Hit(s.L.Items.LastOrDefault(i => !i.Quiet && i.Rect.Contains(at)));
                        }
                        Eq(false, s.World.Done.Contains("end"), "clicking one spot every " + gap + " ms kills nothing");
                        if (gap != 499) Eq(gap >= 500, offered, "force was offered, " + gap);
                    }
            }
            finally { IslandPanel.DoubleClickTime = was; }
        }

        static void TaskReview()
        {
            // Opened after the others were asked to close: never meant
            using (var s = new TaskStage())
            {
                s.World.Add("editor", 10, 1, 0, 500); s.World.Add("editor", 11, 1, 0, 5);
                s.Open(); s.Offer("editor");
                s.World.Now.All.RemoveAll(p => p.Id.Pid == 11); s.World.Add("editor", 77, 9, 0, 5);
                s.Look();
                s.Press(TasksPanel.ForceId, "editor"); s.Wait(1000); s.Press(TasksPanel.ForceId, "editor");
                Eq("end 10/1", s.World.Done, "force hits only what was asked to close");
            }
            using (var s = new TaskStage())
            {
                s.World.Add("msedgewebview2", 20, 5, 0, 900, 900); s.World.Add("host", 21, 5, 0, 100); s.World.Add("msedgewebview2", 22, 6, 0, 5, 21);
                s.Open();
                Eq("False True", s.Service.Apps.First(a => a.Name == "msedgewebview2").MayEnd + " " + s.Service.Apps.First(a => a.Name == "host").MayEnd, "nobody knows whose web view it is: not to be ended");
            }
            Eq("True False False False False", string.Join(" ", new[] { WindowsTasks.Takes(true, true, false, false), WindowsTasks.Takes(true, false, false, false), WindowsTasks.Takes(false, true, false, false), WindowsTasks.Takes(true, true, true, false), WindowsTasks.Takes(true, true, false, true) }.Select(b => b.ToString()).ToArray()), "a window that waits for its own question is not asked again");
            using (var s = new TaskStage())
            {
                s.World.Dead = true;
                s.Page.IsOpen = true; s.Page.Opened(); s.Service.Look();
                Eq(false, s.Service.Failed, "once is nothing");
                for (int i = 0; i < 4; i++) s.Service.Look();
                s.Lay();
                Eq(true, s.Service.Failed && s.L.Find(TasksPanel.LoadingId) != null, "cannot be read: known");
                s.World.Dead = false; s.World.Add("game", 10, 1);
                s.Service.Look(); s.World.Now.Total += 1000; s.Service.Look(); s.Lay();
                Eq(true, !s.Service.Failed && s.Rows == "0:game", "and works again");
            }
            // With its own timer, opened and closed as fast as can be: nothing is thrown on another thread
            var quick = new TaskService(new FakeTasks(), a => a(), a => a(), false);
            for (int i = 0; i < 500; i++) { quick.Open(); if (i % 5 == 0) System.Threading.Thread.Sleep(1); quick.Close(); }
            using (var looked = new System.Threading.ManualResetEvent(false))
            {
                quick.Changed += () => { try { looked.Set(); } catch (ObjectDisposedException) { } };
                quick.Open();
                Eq(true, looked.WaitOne(5000), "it looks by itself");
                quick.Close();
            }
        }

        static void TaskPageHolds()
        {
            Eq("hub quick tasks time", string.Join(" ", IslandPanels.All.SkipWhile(p => p.Key != "hub").Take(4).Select(p => p.Key).ToArray()), "their place");
            Eq("True False", new Settings().PageOn(IslandPanels.Find("tasks")) + " " + new Settings().PageOn(IslandPanels.Find("time")), "tasks on, screen time off until asked for");
            using (var s = new TaskStage())
            {
                var g = s.World.Add("game", 10, 1, 0, 500); var n = s.World.Add("notes", 11, 1, 0, 50); s.World.Add("music", 12, 1, 0, 20);
                g.Cpu = n.Cpu = 0;
                s.Open(); s.Hit(s.L.Find(TasksPanel.MemoryId));
                Eq("0:game 1:notes 2:music", s.Rows, "at first");
                s.Page.MouseOver(true);
                float before = s.Page.Build(new PanelLayout(1f, false));
                n.Memory = 900L << 20;
                s.World.Now.All.Remove(g);
                s.Look();
                Eq("1:notes 2:music", s.Rows, "under the mouse no row moves, a place that is free stays free");
                Eq(before, s.Page.Build(new PanelLayout(1f, false)), "and the height stays");
                s.Page.MouseOver(false); s.Lay();
                Eq("0:notes 1:music", s.Rows, "sorted once it has left");

                s.Page.SettingsChanged(new Settings { HideFromCapture = true });
                ((Island1)s.Page.Host).CaptureProtected = false;
                s.Lay();
                Eq(true, s.L.Items.Count == 1 && s.L.Items[0].Id == TasksPanel.HiddenId, "seen by a capture against the user's wish: no names");
            }
        }

        /// <summary>What a slow look brings after the page has been left, or opened again, is dropped.</summary>
        static void TaskLate()
        {
            var world = new FakeTasks();
            world.Add("game", 10, 1);
            var posted = new List<Action>();
            var service = new TaskService(world, posted.Add, a => a(), true);
            int told = 0; service.Changed += () => told++;
            service.Open(); service.Look(); service.Close(); service.Open();
            posted.ForEach(a => a());
            Eq(true, told == 0 && !service.Loaded, "of an earlier opening");
            service.Close(); posted.Clear();
            service.Look();
            Eq(0, posted.Count, "closed: no look at all");
        }

        /// <summary>The real list, read only.</summary>
        static void TaskReal()
        {
            var world = new WindowsTasks();
            var r = world.Read();
            int pid; long start;
            using (var me = Process.GetCurrentProcess()) { pid = me.Id; start = me.StartTime.ToFileTime(); }
            var mine = r.All.Single(p => p.Id.Pid == pid);
            Eq(true, r.All.Count > 10 && r.Total > r.Busy && r.Busy > 0 && r.MemoryTotal > r.MemoryUsed && r.MemoryUsed > 0, "it can be read");
            Eq(true, mine.Id.Start == start && mine.Image == "Tests.exe" && mine.Memory > 0, "this process is in it, with its start");
            Eq("True False", world.Same(mine.Id) + " " + world.Same(new TaskId(pid, start + 1)), "the same number with another start is another process");
            var f = world.Facts(mine);
            Eq("Tests.exe False", Path.GetFileName(f.Path) + " " + f.MayEnd, "it never offers itself");
            Eq(true, world.Facts(new TaskRaw { Id = new TaskId(pid, start + 1) }).Path == "", "nothing is said about one that has gone");
            var bad = r.All.Where(p => new[] { "csrss.exe", "winlogon.exe", "explorer.exe", "dwm.exe", "svchost.exe", "services.exe", "lsass.exe", "System" }.Contains(p.Image) && world.Facts(p).MayEnd).Select(p => p.Image);
            Eq("", string.Join(" ", bad.Distinct().ToArray()), "Windows' own on this very computer");
            Eq(true, r.All.Where(p => p.Session == 0).All(p => !world.Facts(p).MayEnd), "nothing of session 0");

            // What a look costs, against the two seconds between two of them
            var service = new TaskService(world, a => a(), a => a(), true);
            service.Open(); service.Look(); service.Look();
            using (var me = Process.GetCurrentProcess())
            {
                var before = me.TotalProcessorTime;
                for (int i = 0; i < 20; i++) service.Look();
                me.Refresh();
                double share = (me.TotalProcessorTime - before).TotalMilliseconds / 20 / TaskService.Every;
                Console.WriteLine("  a look: " + (share * TaskService.Every).ToString("0.0") + " ms, " + (share * 100).ToString("0.00") + " % of one processor, " + r.All.Count + " processes");
                Eq(true, share < .01, "own load below 1 %");
            }
            service.Close();
        }

        /// <summary>Every text of a page fits where it is drawn, in every language and scene.</summary>
        static void PageFits(Func<IslandPanel> make, params string[] longOnes)
        {
            string lang = Lang.Code;
            var cut = new List<string>();
            foreach (float k in new[] { 1f, 1.5f, 2f })
                foreach (var code in Lang.Available.Select(x => x.Key))
                {
                    Lang.Use(code);
                    using (var page = make())
                    {
                        page.Host = new Island1 { Settings = new Settings() };
                        foreach (var scene in page.Scenes)
                        {
                            page.Fake(scene);
                            var l = new PanelLayout(k, Lang.RightToLeft);
                            page.Build(l);
                            using (var bmp = new Bitmap(800, 700))
                            using (var g = Graphics.FromImage(bmp))
                                page.Draw(new IslandCanvas { G = g, K = k, Cut = t => { if (!longOnes.Any(t.Contains)) cut.Add(code + ": " + t); } }, l);
                        }
                    }
                }
            Lang.Use(lang);
            foreach (var t in cut.Distinct()) Console.WriteLine("  cut " + t);
            Eq(0, cut.Distinct().Count(), "no text of the page is cut");
        }
    }
}
