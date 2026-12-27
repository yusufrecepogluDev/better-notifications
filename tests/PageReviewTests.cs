using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>What a review of the clipboard and shelf pages found. Run by the parts of those two.</summary>
    static partial class Tests
    {
        static void ClipReview()
        {
            Step("unread settings", UnreadSettings); Step("damaged settings", DamagedSettings); Step("quiet rereads", QuietRereads); Step("locked window", LockedWindow); Step("long texts", LongTexts); Step("clear twice", ClearSlowly); Step("search cost", SearchCost); Step("still stored", StillStored);
            Step("drawn texts", DrawnTexts); Step("clear while searching", ClearSearching); Step("thumbs of the gone", ThumbsGone);
        }

        static void ShelfReview()
        {
            Step("shown names", ShownNames); Step("shelf looks", ShelfLooks); Step("short names", ShortNames); Step("dragged past", DraggedPast);
            Step("press after close", PressAfterClose); Step("vanished file", Vanished); Step("one open", OneOpen); Step("old close", OldClose);
        }

        static void Held(string file, Action test) { using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) test(); }

        static readonly PanelInfo ClipInfo = IslandPanels.Find("clipboard");

        /// <summary>A file with the clipboard page on and kept, and one pinned entry stored beside it.</summary>
        static string GoodFiles(string dir)
        {
            string ini = Path.Combine(dir, "settings.ini");
            var good = new Settings { ClipboardKeep = true, IslandHover = true };
            good.SetPage("clipboard", true);
            good.Save(ini);
            using (var s = Clipper(dir, new FakeClipboard()))
            {
                s.Apply(true, true, true);
                s.History.Add(ClipData.OfText("pinned")); s.History.Pin(s.History.Items[0], true);
            }
            return ini;
        }

        static void ApplyAsTray(ClipService clips, Settings s) { clips.Apply(s.PageOn(ClipInfo), s.ClipboardKeep, s.Island != IslandMode.Off, !s.Unread && !s.KeepStored); }

        static Settings Window(Settings mine, Settings tray)
        {
            bool merged;
            return Ui.SettingsProcess.Receive(mine, Settings.Parse(tray.ForWindow()) , out merged);
        }

        /// <summary>A settings file another program holds: nothing is changed, erased or written over until it is read.</summary>
        static void UnreadSettings()
        {
            WithFolder(dir =>
            {
                string ini = GoodFiles(dir), stored = Path.Combine(dir, ClipStore.FileName), before = File.ReadAllText(ini);
                using (var clips = Clipper(dir, new FakeClipboard()))
                {
                    Settings tray = null, window = null;
                    Held(ini, () =>
                    {
                        tray = Settings.Load(ini);
                        Eq(true, tray.Unread, "held: said to be unread");
                        ApplyAsTray(clips, tray);
                        window = Window(null, tray);
                        Eq(true, window.Unread, "the window knows it holds stand-ins");
                        Eq(null, Settings.Reread(tray, ini), "still held");
                        window.IslandHover = false; window.Theme = "dark";
                        Eq(null, Settings.Take(tray, window.ForWindow()), "while unread nothing is changed");
                        tray.Save(ini);
                    });
                    Eq(true, File.Exists(stored) && File.ReadAllText(ini) == before, "nothing erased, nothing written");
                    string onItsWay = window.ForWindow();
                    var reset = new Settings { Unread = window.Unread }.ForWindow();
                    tray = Settings.Reread(tray, ini);
                    Eq(true, tray != null && !tray.Unread && tray.ClipboardKeep, "readable again: the file holds");
                    ApplyAsTray(clips, tray);
                    Eq("pinned", Texts(clips.History.Items), "the kept list is there");
                    Eq(true, Settings.Take(tray, onItsWay) == null && Settings.Take(tray, reset) == null, "a change made to stand-ins and still on its way is refused, a reset too");
                    window = Window(window, tray);
                    Eq(true, !window.Unread && window.ClipboardKeep && window.Theme == "auto", "the real settings replace all the window held");
                    window.Theme = "light";
                    tray = Settings.Take(tray, window.ForWindow());
                    ApplyAsTray(clips, tray);
                    tray.Save(ini);
                    var after = Settings.Load(ini);
                    Eq(true, after.Theme == "light" && after.PageOn(ClipInfo) && after.ClipboardKeep && after.IslandHover, "the next flip changes that and nothing else");
                    clips.Flush();
                    Eq(true, File.Exists(stored), "and the stored list stays");
                }
            });
        }

        /// <summary>A file of zeros, an empty one or rubbish: defaults, a copy of it kept, and no stored data erased for it.</summary>
        static void DamagedSettings()
        {
            foreach (var bytes in new[] { new byte[200], new byte[0], Encoding.UTF8.GetBytes("\u0001garbage = x\r\n<<<>>>") })
                WithFolder(dir =>
                {
                    string ini = GoodFiles(dir), stored = Path.Combine(dir, ClipStore.FileName);
                    File.WriteAllBytes(ini, bytes);
                    var s = Settings.Load(ini);
                    Eq(true, !s.Unread && s.KeepStored, "damaged: read as defaults that erase nothing");
                    Eq(true, File.Exists(ini + ".bad") && File.ReadAllBytes(ini + ".bad").SequenceEqual(bytes), "a copy is kept");
                    using (var clips = Clipper(dir, new FakeClipboard()))
                    {
                        ApplyAsTray(clips, s);
                        s.Save(ini);
                        var next = Settings.Load(ini);
                        Eq(true, next.KeepStored && File.Exists(stored), "saved normally, and the next start erases nothing either");
                        ApplyAsTray(clips, next);
                        Eq(false, ClipService.StillStored(next, dir), "nothing to complain of");
                        var window = Window(null, next);
                        window.SetPage("clipboard", true);
                        var on = Settings.Take(next, window.ForWindow());
                        ApplyAsTray(clips, on);
                        window = Window(null, on);
                        window.SetPage("clipboard", false);
                        var off = Settings.Take(on, window.ForWindow());
                        ApplyAsTray(clips, off);
                        Eq(true, !off.KeepStored && !File.Exists(stored), "switched off by hand: then it goes");
                    }
                });
        }

        static void QuietRereads()
        {
            WithFolder(dir =>
            {
                string ini = GoodFiles(dir);
                Func<int> lines = () => File.Exists(Log.FilePath) ? File.ReadAllLines(Log.FilePath).Count(l => l.Contains("Settings could not be read")) : 0;
                Held(ini, () =>
                {
                    int before = lines();
                    var s = Settings.Load(ini);
                    for (int i = 0; i < 3; i++) Settings.Reread(s, ini);
                    Eq(before + 1, lines(), "a file that stays held is logged once");
                });
            });
        }

        /// <summary>The window itself, made and never shown.</summary>
        static void LockedWindow()
        {
            Exception error = null;
            var t = new Thread(() =>
            {
                try
                {
                    Lang.Use("en");
                    var app = new WindowApp { Settings = new Settings { Unread = true } };
                    var w = new Ui.SettingsWindow(app);
                    w.ShowPage("game");
                    Eq(true, !w.Editable && w.Says(Lang.T("settings.locked")), "stand-ins: one line says so, and nothing can be flipped");
                    w.ShowPage("general");
                    Eq(false, w.Editable, "Reset neither");
                    app.Settings = new Settings();
                    w.ShowPage("game");
                    Eq(true, w.Editable && !w.Says(Lang.T("settings.locked")), "the real ones: as ever");
                }
                catch (Exception ex) { error = ex; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            Eq(null, error == null ? null : error.ToString(), "the window is made");
        }

        sealed class WindowApp : Ui.IApp
        {
            public Settings Settings { get; set; }
            public bool Paused { get { return false; } }
            public WatcherState State { get { return WatcherState.Listening; } }
            public string StatusText() { return ""; }
            public void Apply() { } public void Test() { } public void TestSound(string appId) { } public void TogglePause() { } public void ResetSettings() { }
            public event Action StatusChanged { add { } remove { } }
            public event Action AppsChanged { add { } remove { } }
            public event Action SettingsReplaced { add { } remove { } }
            public event Action SoundFailed { add { } remove { } }
            public DiscordStatus Discord { get { return DiscordStatus.Ready; } }
            public bool DiscordSecret { get { return false; } }
            public void DiscordConnect(string secret) { } public void DiscordDisconnect() { }
            public event Action DiscordChanged { add { } remove { } }
        }

        static void ClearSlowly()
        {
            var was = IslandPanel.DoubleClickTime;
            IslandPanel.DoubleClickTime = () => 1500;
            try
            {
                WithFolder(dir =>
                {
                    using (var s = Clipper(dir, new FakeClipboard()))
                    {
                        s.Apply(true, false, true);
                        var page = new ClipPanel(s) { Host = new Island1 { Settings = new Settings(), CaptureProtected = true } };
                        long ms = 100000;
                        page.Uptime = () => ms;
                        page.Start(); page.IsOpen = true; page.Opened();
                        Action clear = () => { var l = new PanelLayout(1f, false); page.Build(l); page.Click(l.Find(ClipPanel.ClearId)); };
                        s.History.Add(ClipData.OfText("p")); s.History.Pin(s.History.Items[0], true);
                        clear();
                        ms += 1200; clear();
                        Eq(1, s.History.Items.Count, "a slow double click takes no pinned entry");
                        for (int i = 0; i < 8; i++) { ms += 600; clear(); }
                        Eq(1, s.History.Items.Count, "nor does clicking on and on");
                        ms += 7000; page.Tick(); clear();
                        ms += 2000; clear();
                        Eq(0, s.History.Items.Count, "asked once more, after a pause, they go");
                        page.Dispose();
                    }
                });
            }
            finally { IslandPanel.DoubleClickTime = was; }
        }

        static void SearchCost()
        {
            var h = new ClipHistory();
            h.Add(ClipData.OfText(new string('a', ClipHistory.SearchLength + 100) + " needle"));
            h.Add(ClipData.OfText("needle first"));
            Eq(1, h.Find("needle").Count, "only the start of a very long text is searched");
            WithFolder(dir =>
            {
                using (var s = Clipper(dir, new FakeClipboard()))
                {
                    s.Apply(true, false, true);
                    s.History.Add(ClipData.OfText("one"));
                    var page = new ClipPanel(s) { Host = new Island1 { Settings = new Settings(), CaptureProtected = true } };
                    page.Start(); page.IsOpen = true; page.Opened();
                    page.Field.Insert("o");
                    int before = s.History.Finds;
                    page.Build(new PanelLayout(1f, false));
                    Eq(1, s.History.Finds - before, "one search a layout");
                    page.Dispose();
                }
            });
        }

        static void StillStored()
        {
            WithFolder(dir =>
            {
                var s = new Settings();
                Eq(false, ClipService.StillStored(s, dir), "nothing stored, nothing to say");
                File.WriteAllText(Path.Combine(dir, ClipStore.FileName), "x");
                Eq(true, ClipService.StillStored(s, dir), "stored though it should not be");
                s.ClipboardKeep = true; s.SetPage("clipboard", true);
                Eq(false, ClipService.StillStored(s, dir), "stored as asked");
                using (var service = Clipper(dir, new FakeClipboard()))
                using (new FileStream(Path.Combine(dir, ClipStore.FileName), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    service.Apply(true, false, true);
                    var page = new ClipPanel(service) { Host = new Island1 { Settings = new Settings(), CaptureProtected = true } };
                    page.Start(); page.IsOpen = true; page.Opened();
                    var l = new PanelLayout(1f, false); page.Build(l);
                    var line = l.Find(ClipPanel.NoticeId);
                    Eq(Lang.T("island.clipboard.notdeleted"), line == null ? null : (string)line.Tag, "a file that cannot be removed is said on the page");
                    page.Dispose();
                }
                ClipStore.Delete(dir);
            });
        }

        static void DrawnTexts()
        {
            WithFolder(dir =>
            {
                using (var s = Clipper(dir, new FakeClipboard()))
                {
                    s.Apply(true, false, true);
                    using (var f = new Font("Segoe UI", 12, GraphicsUnit.Pixel)) TextRun.Make("made-up copied words", f, 400, Color.White, 200, 0);
                    s.Apply(false, false, true);
                    Eq(0, TextRun.Cached, "the page off: copied text leaves the drawing cache too");
                }
            });
        }

        static void ClearSearching()
        {
            WithFolder(dir =>
            {
                using (var s = Clipper(dir, new FakeClipboard()))
                {
                    s.Apply(true, false, true);
                    s.History.Add(ClipData.OfText("one"));
                    var page = new ClipPanel(s) { Host = new Island1 { Settings = new Settings(), CaptureProtected = true } };
                    page.Start(); page.IsOpen = true; page.Opened();
                    page.Field.Insert("o");
                    var l = new PanelLayout(1f, false); page.Build(l);
                    Eq(null, l.Find(ClipPanel.ClearId), "no clear all while only a part is listed");
                    page.Dispose();
                }
            });
        }

        static void ThumbsGone()
        {
            WithFolder(dir =>
            {
                var waiting = new List<Action>();
                using (var s = new ClipService(dir, x => x(), new FakeClipboard(), waiting.Add, (ms, a) => a()))
                {
                    s.Apply(true, false, true);
                    s.History.Add(ClipData.OfPicture(TestPng(40, 40, Color.Red)));
                    var page = new ClipPanel(s) { Host = new Island1 { Settings = new Settings(), CaptureProtected = true } };
                    page.Start(); page.IsOpen = true; page.Opened();
                    var l = new PanelLayout(1f, false); page.Build(l); Draws(page, l);
                    foreach (var a in waiting.ToArray()) a();
                    Eq(1, page.Thumbs, "made");
                    s.History.Delete(s.History.Items[0]);
                    page.Build(new PanelLayout(1f, false));
                    Eq(0, page.Thumbs, "removed: its small picture too");
                    page.Dispose();
                }
            });
        }

        static void OneOpen()
        {
            WithFolder(dir =>
            {
                string a = Path.Combine(dir, "a.txt");
                File.WriteAllText(a, "a");
                var waiting = new List<Action>();
                var opened = new List<string>();
                var service = new ShelfService(new FileShelf(), x => x(), waiting.Add, (p, show) => opened.Add(p));
                service.Shelf.Add(new[] { a }, false, false);
                var page = new ShelfPanel(service) { Host = new Island1 { Settings = new Settings(), CaptureProtected = true } };
                page.Start(); page.IsOpen = true;
                var l = new PanelLayout(1f, false); page.Build(l);
                var row = l.Find(ShelfPanel.RowId, 0);
                for (int i = 0; i < 6; i++) page.Click(row);
                Eq(1, waiting.Count, "one open under way, however often it is clicked");
                waiting[0]();
                page.Click(row);
                Eq("1 2", opened.Count + " " + waiting.Count, "answered: it can be opened again");
                page.Dispose();
            });
        }

        /// <summary>The tick counter goes round: a close from weeks ago must not look like a moment ago.</summary>
        static void OldClose()
        {
            WithFolder(dir =>
            {
                var service = new ShelfService(new FileShelf(), x => x(), x => x(), (p, show) => { });
                var cfg = new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false, HideFromCapture = false };
                var world = new FakeWorld { At = new Point(960, 20) };
                using (var f = new IslandForm(cfg, x => x(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat"), world))
                {
                    f.Registry = new[] { new PanelInfo("shelf", true, () => new ShelfPanel(service)) };
                    f.RunHeadless(false);
                    f.ClosedByPage_ = unchecked(Environment.TickCount + 1000000000);
                    var bar = new Item { Rect = new Rectangle(90, 2, 1, 1) };
                    f.Press_(bar); f.Release_(bar);
                    Eq(true, f.Expanded, "it opens");
                }
            });
        }

        static void LongTexts()
        {
            WithFolder(dir =>
            {
                using (var s = Clipper(dir, new FakeClipboard()))
                {
                    s.Apply(true, false, true);
                    s.History.Add(ClipData.OfText("short"));
                    var page = new ClipPanel(s) { Host = new Island1 { Settings = new Settings(), CaptureProtected = true } };
                    page.Start(); page.IsOpen = true; page.Opened();
                    page.Field.Insert("zzz");
                    Func<object> said = () => { var l = new PanelLayout(1f, false); page.Build(l); return l.Find(ClipPanel.EmptyId).Tag; };
                    Eq("island.clipboard.nomatch", (string)said(), "no match");
                    s.History.Add(ClipData.OfText(new string('a', ClipHistory.SearchLength + 1)));
                    Eq("island.clipboard.onlystart", (string)said(), "a longer text is there: said how far the search looks");
                    string lang = Lang.Code;
                    foreach (var code in Lang.Available.Select(x => x.Key))
                    {
                        Lang.Use(code);
                        Eq(true, IslandCanvas.TextWidth(Lang.T("island.clipboard.onlystart"), IslandCanvas.Body, false, 1f) <= PanelLayout.Width, "and it fits: " + code);
                    }
                    Lang.Use(lang);
                    page.Dispose();
                }
            });
        }

        static void ShownNames()
        {
            Eq("photogpj.exe \U0001F600", FileNames.Clean("photo\u202Egpj.exe \U0001F600"), "no direction marks, also beside emoji");
            Func<string, bool> fits = s => s.Length <= 20;
            string cut = FileNames.Fit("a very long holiday photo name.jpg          .exe", fits);
            Eq(true, cut.Length <= 20 && cut.StartsWith("a very") && cut.EndsWith(".exe") && cut.Contains("\u2026"), "cut in the middle, the ending stays: " + cut);
            Eq("short.txt", FileNames.Fit("short.txt", fits), "what fits is left alone");
            string emoji = FileNames.Fit("\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600.exe", fits);
            Eq(true, emoji.EndsWith(".exe") && Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(emoji)) == emoji, "never half an emoji");
            string list = FileNames.List(new[] { @"C:\made-up\the first of two long names.pdf", @"C:\made-up\the second\u202E one is long too.scr" }, s => s.Length, 30);
            Eq(true, list.Length <= 30 && list.Contains(".pdf, ") && list.EndsWith(".scr") && !list.Contains("\u202E"), "each name of a list keeps its ending: " + list);
        }

        static void ShelfLooks()
        {
            WithFolder(dir =>
            {
                string a = Path.Combine(dir, "a"), b = Path.Combine(dir, "b");
                var waiting = new List<Action>();
                var posted = new List<Action>();
                var service = new ShelfService(new FileShelf(), posted.Add, waiting.Add, (p, show) => { });
                service.Shelf.Add(new[] { a, b }, false, false);
                service.Look(); service.Look(); service.Look();
                Eq(1, waiting.Count, "one look at a time");
                waiting[0]();
                Eq(true, posted.Count >= 3, "each entry is told as soon as it is known");
                Action run = () => { while (posted.Count > 0) { var p = posted[0]; posted.RemoveAt(0); p(); } };
                run();
                Eq(true, waiting.Count == 2 && service.Shelf.Items[0].Missing, "asked meanwhile: once more, not twice");
                waiting[1](); run();
                Eq(2, waiting.Count, "and then it rests");

                File.WriteAllText(a, "a");
                service.Look(); waiting[2]();
                var old = posted.ToArray(); posted.Clear();
                File.Delete(a);
                service.Open(service.Shelf.Items[0], false, ok => { });
                waiting[3](); run();
                foreach (var p in old) p();
                Eq(true, service.Shelf.Items[0].Missing, "an older answer does not undo a newer one");

                bool? pooled = null;
                var real = new ShelfService(new FileShelf(), x => { pooled = Thread.CurrentThread.IsThreadPoolThread; });
                real.Shelf.Add(new[] { a }, false, false);
                real.Look();
                Eq(true, Pump(() => pooled != null) && !pooled.Value, "not on the thread pool, which the savers need");
            });
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetShortPathName(string path, StringBuilder result, int room);

        static void ShortNames()
        {
            WithFolder(dir =>
            {
                string full = Path.Combine(dir, "a long file name here.txt");
                File.WriteAllText(full, "x");
                var sb = new StringBuilder(600);
                GetShortPathName(full, sb, 600);
                string shortened = sb.ToString();
                if (!shortened.Contains("~")) return;       // this disk keeps no short names
                var shelf = new FileShelf();
                shelf.Add(new[] { shortened }, false, false);
                Eq(shortened, shelf.Items[0].Path, "a short name is not looked up on the disk");
            });
        }

        static void DraggedPast()
        {
            WithFolder(dir =>
            {
                var service = new ShelfService(new FileShelf(), x => x(), x => x(), (p, show) => { });
                var cfg = new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false, HideFromCapture = false };
                using (var f = new IslandForm(cfg, x => x(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
                {
                    f.Registry = new[] { new PanelInfo("outputs", true, () => new DemoPanel(Glyph.Star)), new PanelInfo("shelf", true, () => new ShelfPanel(service)) };
                    f.RunHeadless(false);
                    f.Open_(); f.Turn_("outputs");
                    f.FilesOver(); f.FilesGone(); f.Collapse(); f.Open_();
                    Eq("outputs", f.PageNow, "dragged past an open island: the page is remembered as before");
                    f.Collapse(); f.FilesOver(); f.Collapse(); f.Open_();
                    Eq("outputs", f.PageNow, "and past a closed one");
                    f.Collapse(); f.FilesDropped(new[] { Path.Combine(dir, "x") }); f.Collapse(); f.Open_();
                    Eq("shelf", f.PageNow, "a drop is the user's choice of page");
                }
            });
        }

        static void PressAfterClose()
        {
            WithFolder(dir =>
            {
                string a = Path.Combine(dir, "a.txt");
                File.WriteAllText(a, "a");
                var service = new ShelfService(new FileShelf(), x => x(), x => x(), (p, show) => { });
                var cfg = new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false, HideFromCapture = false };
                var world = new FakeWorld();
                var was = IslandPanel.DoubleClickTime;
                IslandPanel.DoubleClickTime = () => 500;
                try
                {
                    using (var f = new IslandForm(cfg, x => x(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat"), world))
                    {
                        f.Registry = new[] { new PanelInfo("shelf", true, () => new ShelfPanel(service)) };
                        f.RunHeadless(false);
                        service.Drop(new[] { a });
                        f.Open_();
                        Func<Item> row = () => f.CurrentLayout.Items.First(i => i.Kind == Kind.Panel && i.Id == ShelfPanel.RowId);
                        var at = row();
                        f.Press_(at); f.Release_(at);
                        Eq(false, f.Expanded, "a click on a row closes");
                        world.At = new Point(960, 20);       // on the made-up screen, over the closed island
                        var bar = new Item { Rect = new Rectangle(f.CurrentLayout.Size.Width / 2, 2, 1, 1) };
                        f.Press_(bar); f.Release_(bar);
                        Eq(false, f.Expanded, "the second click of a double click does not bring it back");
                        Thread.Sleep(600);
                        f.Press_(bar); f.Release_(bar);
                        Eq(true, f.Expanded, "a later click does");
                    }
                }
                finally { IslandPanel.DoubleClickTime = was; }
            });
        }

        static void Vanished()
        {
            WithFolder(dir =>
            {
                string a = Path.Combine(dir, "a.txt");
                File.WriteAllText(a, "a");
                var opened = new List<string>();
                var service = new ShelfService(new FileShelf(), x => x(), x => x(), (p, show) => opened.Add(p));
                var host = new Island1 { Settings = new Settings(), CaptureProtected = true };
                var page = new ShelfPanel(service) { Host = host };
                page.Start(); page.IsOpen = true; page.Opened();
                page.DropFiles(new[] { a });
                File.Delete(a);
                var l = new PanelLayout(1f, false); page.Build(l);
                page.Click(l.Find(ShelfPanel.RowId, 0));
                Eq("0 0 True", host.Closed + " " + opened.Count + " " + service.Shelf.Items[0].Missing, "gone since the last look: stays open and says so");
                page.Dispose();
            });
        }
    }
}
