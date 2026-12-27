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
            Step("unread settings", UnreadSettings); Step("clear twice", ClearSlowly); Step("search cost", SearchCost); Step("still stored", StillStored);
            Step("drawn texts", DrawnTexts); Step("clear while searching", ClearSearching); Step("thumbs of the gone", ThumbsGone);
        }

        static void ShelfReview()
        {
            Step("shown names", ShownNames); Step("shelf looks", ShelfLooks); Step("short names", ShortNames); Step("dragged past", DraggedPast);
            Step("press after close", PressAfterClose); Step("vanished file", Vanished);
        }

        /// <summary>A settings file another program holds: nothing is erased or written over because of the stand-ins.</summary>
        static void UnreadSettings()
        {
            WithFolder(dir =>
            {
                string ini = Path.Combine(dir, "settings.ini"), stored = Path.Combine(dir, ClipStore.FileName);
                var good = new Settings { ClipboardKeep = true };
                good.SetPage("clipboard", true);
                good.Save(ini);
                var fake = new FakeClipboard();
                using (var s = Clipper(dir, fake))
                {
                    s.Apply(true, true, true);
                    s.History.Add(ClipData.OfText("pinned")); s.History.Pin(s.History.Items[0], true);
                }
                Settings unread;
                using (new FileStream(ini, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    unread = Settings.Load(ini);
                    Eq(true, unread.Unread, "held: said to be unread");
                }
                Eq(false, Settings.Load(ini).Unread, "read: not so");
                string before = File.ReadAllText(ini);
                unread.Save(ini);
                Eq(before, File.ReadAllText(ini), "stand-ins are never written over the file");
                using (var s = Clipper(dir, fake))
                {
                    s.Apply(false, false, true, false);
                    Eq(true, File.Exists(stored), "and nothing stored is erased for them");
                    s.Apply(true, false, true, false);
                    Eq(true, File.Exists(stored), "nor when the page is switched on without keeping");
                    s.Apply(true, true, true, false);
                    Eq("pinned", Texts(s.History.Items), "switched on by hand, what was kept is there");
                    s.Apply(false, false, true, false);
                    Eq(false, File.Exists(stored), "and switched off by hand it goes");
                }
                var window = Settings.Parse(unread.Serialize());
                window.ClipboardKeep = true;
                using (new FileStream(ini, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var t = Settings.Take(unread, window.Serialize(), ini);
                    Eq(true, t.Unread && t.ClipboardKeep, "a change of the settings window applies, and stays stand-ins");
                }
                var now = Settings.Take(unread, window.Serialize(), ini);
                Eq(true, !now.Unread && now.PageOn(IslandPanels.Find("clipboard")), "the file readable again: it wins over a change made to stand-ins");
                Eq(false, Settings.Take(now, window.Serialize(), ini).PageOn(IslandPanels.Find("clipboard")), "after that the window's changes count as ever");
            });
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
