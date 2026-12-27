using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>The page "clipboard" and the engine as the app holds it. The clipboard is a fake, the folder a temporary one.</summary>
    static partial class Tests
    {
        static void ClipPageTests()
        {
            Step("clip settings", ClipSettings); Step("clip service", ClipHolding); Step("clip copy back", ClipCopyBack); Step("clip page", ClipPage); Step("clip hidden", ClipHidden);
            Step("clip thumbs", ClipThumbs); Step("clip mouse", ClipStill);
            Step("clip late", ClipLate); Step("clip truth", ClipTruth); Step("clip clear unread", ClipClearUnread); Step("page scenes", PageScenes);
            ClipReview();
        }

        static void WithFolder(Action<string> test)
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try { test(dir); }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        static ClipService Clipper(string dir, FakeClipboard fake)
        {
            return new ClipService(dir, x => x(), fake, x => x(), (ms, a) => a());
        }

        static void ClipSettings()
        {
            var info = IslandPanels.Find("clipboard");
            Eq(true, info != null && !info.OnByDefault && !new Settings().PageOn(info), "the clipboard page is off until asked for");
            var s = new Settings();
            Eq(false, s.ClipboardKeep, "and so is keeping it");
            s.ClipboardKeep = true; s.SetPage("clipboard", true);
            var b = Settings.Parse(s.Serialize());
            Eq(true, b.ClipboardKeep && b.PageOn(info), "both survive save and load");
        }

        static void ClipHolding()
        {
            WithFolder(dir =>
            {
                string file = Path.Combine(dir, ClipStore.FileName);
                File.WriteAllText(file, "left over");
                var fake = new FakeClipboard();
                using (var s = Clipper(dir, fake))
                {
                    int told = 0; s.Changed += () => told++;
                    s.Apply(false, true, true);
                    Eq(true, s.History == null && !File.Exists(file), "started with the page off: nothing is kept, and what was stored goes");
                    s.Apply(true, false, true);
                    Settle(s.Watcher);
                    Eq("1 True", fake.Listeners + " " + (s.History != null), "on: the clipboard is watched");
                    s.History.Add(ClipData.OfText("one"));
                    s.Flush();
                    Eq(true, told > 0 && !File.Exists(file), "not stored unless asked");
                    s.Apply(true, true, true);
                    s.History.Add(ClipData.OfText("two"));
                    s.Flush();
                    Eq(true, File.Exists(file), "stored when asked");
                    s.Apply(true, true, false);
                    var w = s.Watcher;
                    Eq(true, !w.On && s.History.Items.Count == 2 && File.Exists(file), "the island off: not watched, nothing forgotten");
                    s.Apply(true, true, true);
                }
                Eq(true, File.Exists(file), "closing the app keeps it");
                File.WriteAllText(Path.Combine(dir, "settings.ini"), "x");
                using (var s = Clipper(dir, fake))
                {
                    s.Apply(true, true, true);
                    Eq("two|one", Texts(s.History.Items), "loaded at the next start");
                    s.Apply(true, false, true);
                    Eq(true, !File.Exists(file) && s.History.Items.Count == 2, "keeping switched off: the file goes, the list stays");
                    s.Apply(true, true, true); s.Flush();
                    var had = s.History; had.Pin(had.Items[0], true);
                    s.Apply(false, true, true);
                    Eq(true, s.History == null && !File.Exists(file) && File.Exists(Path.Combine(dir, "settings.ini")), "off: forgotten, on disk too, and only its own files");
                    s.Apply(true, true, true);
                    Eq(0, s.History.Items.Count, "switched on again it is empty, pinned ones too");
                }
                using (var s = Clipper(dir, fake)) { File.WriteAllText(file, "x"); s.Apply(true, false, true); Eq(false, File.Exists(file), "a start with storing off removes what is there"); }
            });
        }

        static void ClipCopyBack()
        {
            WithFolder(dir =>
            {
                var fake = new FakeClipboard();
                using (var s = Clipper(dir, fake))
                {
                    s.Apply(true, false, true);
                    s.History.Add(ClipData.OfText("old"), DateTime.UtcNow.AddHours(-1));
                    s.History.Add(ClipData.OfText("new"));
                    var old = s.History.Items[1];
                    bool? got = null;
                    s.Copy(old, ok => got = ok);
                    Eq(true, Pump(() => got != null) && got.Value, "written");
                    Eq("old|old|new", fake.Written.Text + "|" + Texts(s.History.Items), "our own write moves the entry up and adds none");
                    Eq(true, s.History.Items[0] == old && old.Time > DateTime.UtcNow.AddMinutes(-1), "the same entry, young again");
                    got = null; fake.Busy = 100;
                    s.Copy(s.History.Items[1], ok => got = ok);
                    Eq(true, Pump(() => got != null) && !got.Value, "held by another program: says so");
                    Eq("old|new", Texts(s.History.Items), "and nothing moves");
                }
            });
        }

        static void ClipPage()
        {
            string lang = Lang.Code;
            Lang.Use("en");
            try
            {
                WithFolder(dir =>
                {
                    var fake = new FakeClipboard();
                    using (var s = Clipper(dir, fake))
                    {
                        s.Apply(true, false, true);
                        var host = new Island1 { Settings = new Settings(), CaptureProtected = true };
                        var page = new ClipPanel(s) { Host = host };
                        long ms = 100000;
                        page.Uptime = () => ms;
                        page.Start(); page.SettingsChanged(host.Settings); page.IsOpen = true; page.Opened();
                        PanelLayout lay = null;
                        Func<PanelLayout> build = () => { lay = new PanelLayout(1f, false); page.Build(lay); return lay; };
                        Func<string> rows = () => string.Join("|", build().Items.Where(i => i.Id == ClipPanel.RowId).Select(i => ((ClipItem)i.Tag).Preview).ToArray());
                        Func<int, string, Item> of = (id, text) => build().Items.First(i => i.Id == id && ((ClipItem)i.Tag).Preview == text);

                        build();
                        Eq(true, lay.Find(ClipPanel.EmptyId) != null && lay.Find(ClipPanel.ClearId) == null && page.NothingToShow, "empty: a text, nothing to clear");
                        foreach (var t in new[] { "alpha", "beta", "gamma" }) s.History.Add(ClipData.OfText(t));
                        Eq("gamma|beta|alpha", rows(), "newest first");
                        page.Click(of(ClipPanel.PinId, "alpha"));
                        Eq("alpha|gamma|beta", rows(), "pinned first");
                        Eq(3, build().Items.Count(i => i.Id == ClipPanel.DropId), "each row can be removed");

                        page.Field.Insert("ta");
                        Eq("beta", rows(), "searched");
                        page.Field.Insert("zz");
                        Eq(true, rows() == "" && lay.Find(ClipPanel.EmptyId) != null, "no match");
                        page.Field.SelectAll(); page.Field.Key(Keys.Back, false, false);
                        Eq("alpha|gamma|beta", rows(), "search emptied");

                        page.Click(of(ClipPanel.DropId, "gamma"));
                        Eq("alpha|beta", rows(), "removed");

                        fake.Busy = 100;
                        page.Click(of(ClipPanel.RowId, "beta"));
                        Eq(true, Pump(() => { build(); return lay.Find(ClipPanel.NoticeId) != null; }), "clipboard held: it says so");
                        Eq("0 True", host.Closed + " " + (page.TickMs <= 1000), "stays open, and the line is soon gone");
                        ms += 10000; page.Tick();
                        Eq(null, build().Find(ClipPanel.NoticeId), "gone");
                        fake.Busy = 0;
                        page.Click(of(ClipPanel.RowId, "beta"));
                        Eq(true, Pump(() => host.Closed == 1), "a click puts it back and closes the island");
                        Eq("beta", fake.Written.Text, "that one");

                        s.History.Add(ClipData.OfText("delta"));
                        page.Click(build().Find(ClipPanel.ClearId));
                        Eq("alpha", rows(), "clear all leaves the pinned ones");
                        page.Click(build().Find(ClipPanel.ClearId));
                        Eq("alpha", rows(), "a double click does not take them");
                        ms += 1000;
                        page.Click(build().Find(ClipPanel.ClearId));
                        Eq("", rows(), "asked a second time they go too");

                        s.History.Add(ClipData.OfText("pinned")); s.History.Pin(s.History.Items[0], true);
                        page.Click(build().Find(ClipPanel.ClearId));
                        page.Closed(); page.Opened(); ms += 1000;
                        page.Click(build().Find(ClipPanel.ClearId));
                        Eq("pinned", rows(), "closing the island takes the question back");

                        page.Field.Insert("x");
                        page.Closed(); page.IsOpen = false;
                        Eq("", page.Field.Text, "the search is not kept");

                        s.History.Add(ClipData.OfFiles(@"C:\made-up\a.txt", @"C:\made-up\b.txt"));
                        s.History.Add(ClipData.OfPicture(TestPng(40, 30, Color.Red)));
                        page.IsOpen = true; page.Opened();
                        Eq(3, build().Items.Count(i => i.Id == ClipPanel.RowId), "files and pictures are rows too");
                        var low = new PanelLayout(1f, false) { MostHeight = 160 }; page.Build(low);
                        Eq(2, low.Items.Count(i => i.Id == ClipPanel.RowId), "a low screen takes fewer");
                        Draws(page, build());

                        s.Apply(false, false, true);
                        Eq(true, build().Items.All(i => i.Id != ClipPanel.RowId), "switched off under the page: no rows");
                        page.Closed(); page.Dispose();
                    }
                });
                // The store that cannot write says so on the page
                WithFolder(dir =>
                {
                    Directory.CreateDirectory(Path.Combine(dir, ClipStore.FileName));
                    using (var s = Clipper(dir, new FakeClipboard()))
                    {
                        s.Apply(true, true, true);
                        s.Store.Patience = 1;
                        var host = new Island1 { Settings = new Settings(), CaptureProtected = true };
                        var page = new ClipPanel(s) { Host = host };
                        int changed = 0; page.Changed += () => changed++;
                        page.Start(); page.IsOpen = true; page.Opened();
                        s.History.Add(ClipData.OfText("x"));
                        s.Flush();
                        Application.DoEvents();
                        var lay = new PanelLayout(1f, false); page.Build(lay);
                        Eq(true, s.Broken && changed > 0 && lay.Find(ClipPanel.NoticeId) != null, "a list that cannot be saved is said");
                        page.Dispose();
                        s.Apply(false, false, false);
                    }
                });
            }
            finally { Lang.Use(lang); }
        }

        static void Draws(IslandPanel page, PanelLayout l)
        {
            using (var bmp = new Bitmap(600, 500)) using (var g = Graphics.FromImage(bmp)) page.Draw(new IslandCanvas { G = g }, l);
        }

        static void ClipHidden()
        {
            WithFolder(dir =>
            {
                using (var s = Clipper(dir, new FakeClipboard()))
                {
                    s.Apply(true, false, true);
                    s.History.Add(ClipData.OfText("secret words"));
                    var host = new Island1 { Settings = new Settings { HideFromCapture = true } };
                    var page = new ClipPanel(s) { Host = host };
                    page.Start(); page.SettingsChanged(host.Settings); page.IsOpen = true; page.Opened();
                    var lay = new PanelLayout(1f, false); page.Build(lay);
                    Eq(true, lay.Items.Count == 1 && lay.Items[0].Quiet && lay.Items[0].Tag == null, "seen by capture against the user's wish: no contents, no search box");
                    host.CaptureProtected = true;
                    lay = new PanelLayout(1f, false); page.Build(lay);
                    Eq(true, lay.Find(ClipPanel.RowId) != null, "protected: shown");
                    host.CaptureProtected = false; page.SettingsChanged(new Settings { HideFromCapture = false });
                    lay = new PanelLayout(1f, false); page.Build(lay);
                    Eq(true, lay.Find(ClipPanel.RowId) != null, "nothing to hide from: shown");
                    page.Dispose();
                }
            });
        }

        static void ClipThumbs()
        {
            WithFolder(dir =>
            {
                var waiting = new List<Action>();
                using (var s = new ClipService(dir, x => x(), new FakeClipboard(), waiting.Add, (ms, a) => a()))
                {
                    s.Apply(true, false, true);
                    s.History.Add(ClipData.OfPicture(TestPng(400, 100, Color.Red)));
                    s.History.Add(ClipData.OfPicture(new byte[] { 1, 2, 3 }));      // not a picture after all
                    var host = new Island1 { Settings = new Settings(), CaptureProtected = true };
                    var page = new ClipPanel(s) { Host = host };
                    page.Start(); page.IsOpen = true; page.Opened();
                    var lay = new PanelLayout(1f, false); page.Build(lay);
                    Draws(page, lay); Draws(page, lay);
                    Eq(2, waiting.Count, "each picture is decoded once, away from the UI thread");
                    int drawn = host.Redrawn;
                    foreach (var a in waiting.ToArray()) a();
                    Eq(true, host.Redrawn > drawn && page.Thumbs == 1, "then drawn again; a broken one does no harm");
                    Draws(page, lay);
                    Eq(2, waiting.Count, "not tried again");
                    page.Closed(); page.IsOpen = false;
                    Eq(0, page.Thumbs, "closed: the small pictures are dropped");
                    page.IsOpen = true; page.Opened(); page.Build(lay = new PanelLayout(1f, false)); Draws(page, lay);
                    var late = waiting.Skip(2).ToArray();
                    page.Closed(); page.IsOpen = false;
                    foreach (var a in late) a();
                    Eq(0, page.Thumbs, "one that comes after closing is not kept");
                    page.Dispose();
                }
            });
        }

        /// <summary>An answer of the clipboard that comes after the user has gone, a pin that does not fit, a second click on a row's cross.</summary>
        static void ClipLate()
        {
            WithFolder(dir =>
            {
                var fake = new FakeClipboard();
                using (var s = Clipper(dir, fake))
                {
                    s.Apply(true, false, true);
                    s.History.Add(ClipData.OfText("b")); s.History.Add(ClipData.OfText("a"));
                    var host = new Island1 { Settings = new Settings(), CaptureProtected = true };
                    var page = new ClipPanel(s) { Host = host };
                    page.Start(); page.IsOpen = true; page.Opened();
                    PanelLayout lay = null;
                    Func<PanelLayout> build = () => { lay = new PanelLayout(1f, false); page.Build(lay); return lay; };
                    page.Click(build().Find(ClipPanel.RowId, 1));
                    page.Closed(); page.Opened();
                    Settle(s.Watcher);
                    Eq("0 b|a", host.Closed + " " + Texts(s.History.Items), "copied, but what was opened since is not closed");

                    page.MouseOver(true); build();
                    var cross = lay.Find(ClipPanel.DropId, 0);
                    page.Click(cross); build(); page.Click(cross);
                    Eq(true, s.History.Items.Count == 1 && lay.Find(ClipPanel.RowId, 0) == null && lay.Find(ClipPanel.RowId, 1) != null, "its place stays empty under the mouse; a second click takes nothing");

                    s.History.Clear(true);
                    for (int i = 0; i < s.History.MaxCount; i++) s.History.Add(ClipData.OfText("p" + i));
                    foreach (var item in s.History.Items.ToList()) s.History.Pin(item, true);
                    page.MouseOver(false); page.Wheel(null, 1000); build();
                    var last = lay.Items.First(i => i.Id == ClipPanel.PinId && !((ClipItem)i.Tag).Pinned);
                    page.Click(last);
                    Eq(true, build().Find(ClipPanel.NoticeId) != null && !((ClipItem)last.Tag).Pinned, "no room to pin: said, not shown as pinned");
                    page.Dispose();
                }
            });
        }

        /// <summary>"Empty" only when it is so.</summary>
        static void ClipTruth()
        {
            WithFolder(dir =>
            {
                string file = Path.Combine(dir, ClipStore.FileName);
                using (var s = Clipper(dir, new FakeClipboard())) { s.Apply(true, true, true); s.History.Add(ClipData.OfText("kept")); }
                var host = new Island1 { Settings = new Settings(), CaptureProtected = true };
                using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
                using (var s = Clipper(dir, new FakeClipboard()))
                {
                    s.Apply(true, true, true);
                    var page = new ClipPanel(s) { Host = host };
                    page.Start(); page.IsOpen = true; page.Opened();
                    var lay = new PanelLayout(1f, false); page.Build(lay);
                    Eq(true, s.Loading && lay.Find(ClipPanel.EmptyId) == null, "being read: not called empty");
                    page.Dispose();
                }
                using (var s = new ClipService(dir, x => x(), new DeafClipboard(), x => x(), (ms, a) => a()))
                {
                    s.Apply(true, false, true);
                    Eq(true, Pump(() => s.Blind), "Windows refuses");
                    var page = new ClipPanel(s) { Host = host };
                    page.Start(); page.IsOpen = true; page.Opened();
                    var lay = new PanelLayout(1f, false); page.Build(lay);
                    Eq(true, lay.Find(ClipPanel.EmptyId) == null && lay.Find(ClipPanel.NoticeId) != null, "not watched: said, not called empty");
                    page.Dispose();
                }
            });
        }

        sealed class DeafClipboard : IClipboard
        {
            public bool Listen(IntPtr window) { return false; }
            public void Unlisten(IntPtr window) { }
            public IntPtr Owner { get { return IntPtr.Zero; } }
            public bool TryOpen(IntPtr window) { return false; }
            public void Close() { }
            public bool Has(string format) { return false; }
            public int? Number(string format) { return null; }
            public ClipData Read(long maxBytes, long maxBitmapBytes) { return null; }
            public bool Write(ClipData data) { return false; }
        }

        /// <summary>"Clear pinned too" while the stored list cannot be read yet: its pinned entries must not come back.</summary>
        static void ClipClearUnread()
        {
            WithFolder(dir =>
            {
                string file = Path.Combine(dir, ClipStore.FileName);
                using (var s = Clipper(dir, new FakeClipboard())) { s.Apply(true, true, true); s.History.Add(ClipData.OfText("old")); s.History.Pin(s.History.Items[0], true); }
                var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
                var h = new ClipHistory();
                var retry = new List<Action>();
                using (var store = new ClipStore(h, dir, 100000, x => { }, (ms, a) => retry.Add(a)))
                {
                    h.Add(ClipData.OfText("new")); h.Pin(h.Items[0], true);
                    h.Clear(true);
                    held.Dispose();
                    retry[0]();
                    Eq(0, h.Items.Count, "nothing comes back");
                }
            });
        }

        /// <summary>Every made-up state of the two pages draws inside the island, also from right to left.</summary>
        static void PageScenes()
        {
            string lang = Lang.Code;
            try
            {
                WithFolder(dir =>
                {
                    var ready = new DiscordState { Status = DiscordStatus.Ready };
                    var cfg = new Settings { Island = IslandMode.Compact };
                    cfg.SetPage("clipboard", true);
                    foreach (string code in new[] { "en", "ar" })
                        foreach (var info in new[] { IslandPanels.Find("clipboard"), IslandPanels.Find("shelf") })
                            using (var made = info.Make())
                                foreach (string scene in made.Scenes)
                                    using (var f = new IslandForm(cfg, x => x(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
                                    {
                                        Lang.Use(code);
                                        var complaints = new List<string>(); f.Complain = complaints.Add;
                                        using (f.Preview(true, info.Key, scene, IslandMenu.None, ready, null, null, 1.5f, 0, 0, false))
                                        {
                                            var l = f.CurrentLayout;
                                            Eq(true, complaints.Count == 0 && l.Items.Any(i => i.Kind == Kind.Panel) && l.Items.All(i => i.Kind == Kind.Page || new Rectangle(Point.Empty, l.Size).Contains(i.Rect)), info.Key + " scene '" + scene + "' draws inside the island, " + code);
                                        }
                                    }
                });
            }
            finally { Lang.Use(lang); }
        }

        /// <summary>The rule of the island, tried at random: under the mouse no row moves and no height changes, and a click does what was drawn there.</summary>
        static void ClipStill()
        {
            WithFolder(dir =>
            {
                var rnd = new Random(20261227);
                var fake = new FakeClipboard();
                var cfg = new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false, HideFromCapture = false };
                cfg.SetPage("clipboard", true);
                using (var s = Clipper(dir, fake))
                using (var f = new IslandForm(cfg, x => x(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
                {
                    s.Apply(true, false, true);
                    f.Registry = new[] { new PanelInfo("clipboard", false, () => new ClipPanel(s)), new PanelInfo("outputs", true, () => new DemoPanel(Glyph.Star)) };
                    f.RunHeadless(false);
                    bool over = false;
                    Dictionary<int, ClipItem> slots = null;
                    string frame = null;
                    Func<IEnumerable<Item>> rows = () => f.CurrentLayout.Items.Where(i => i.Kind == Kind.Panel && i.Id == ClipPanel.RowId);
                    Func<string> still = () => f.CurrentLayout.Size.Height + " " + string.Join(" ", f.CurrentLayout.Picker.Select(r => r.ToString()).ToArray());
                    Action hold = () => { slots = rows().ToDictionary(i => i.Rect.Y, i => (ClipItem)i.Tag); frame = still(); };
                    Action<Item> move = at => { bool first = !over; f.Move_(at); over = true; if (first) hold(); };
                    Action open = () => { f.Open_(); f.Turn_("clipboard"); over = false; slots = null; };
                    open();
                    int made = 0, clicks = 0, buttons = 0;
                    for (int step = 0; step < 2000; step++)
                    {
                        if (!f.Expanded) open();
                        var h = s.History;
                        var lay = f.CurrentLayout;
                        int what = rnd.Next(20);
                        var some = h.Items.Count > 0 ? h.Items[rnd.Next(Math.Min(8, h.Items.Count))] : null;
                        var shown = rows().ToList();
                        if (what < 5) h.Add(ClipData.OfText("t" + made++));
                        else if (what == 5 && some != null) h.Delete(some);
                        else if (what == 6 && some != null) h.Pin(some, !some.Pinned);
                        else if (what == 7 && some != null) h.Add(some.Data);        // copied again
                        else if (what == 8 && rnd.Next(10) == 0) h.Clear();
                        else if (what == 9) f.Kick_();
                        else if (what == 10 && shown.Count > 0) { move(shown[0]); f.Wheel_(shown[0], rnd.Next(2) == 0 ? 1 : -1); hold(); }
                        else if (what == 11 || what == 12) move(rnd.Next(2) == 0 && shown.Count > 0 ? shown[rnd.Next(shown.Count)] : lay.Items.First(i => i.Kind == Kind.Page));
                        else if (what == 13 && rnd.Next(2) == 0) { f.Leave_(); over = false; slots = null; }
                        else if (what >= 14 && what < 18 && over && slots.Count > 0)
                        {
                            // Aim at a place where a row was when the mouse came: the row itself, its star or its cross
                            int y = slots.Keys.ElementAt(rnd.Next(slots.Count));
                            var row = rows().FirstOrDefault(i => i.Rect.Y == y);
                            var aim = row;
                            int which = rnd.Next(4);
                            if (row != null && which > 1) aim = f.CurrentLayout.Items.First(i => i.Id == (which == 2 ? ClipPanel.PinId : ClipPanel.DropId) && i.Index == row.Index);
                            var meant = row == null ? null : (ClipItem)row.Tag;
                            if (aim == null) aim = new Item { Rect = new Rectangle(f.CurrentLayout.Size.Width / 3, y, 40, 40) };
                            var before = h.Items.ToList();
                            var pins = before.Where(i => i.Pinned).ToList();
                            fake.Written = null;
                            f.Press_(aim);
                            if (rnd.Next(3) == 0) h.Add(ClipData.OfText("t" + made++));
                            var mid = h.Items.ToList();
                            f.Release_(aim);
                            Settle(s.Watcher);
                            string step_ = "step " + step + " (" + which + ")";
                            if (aim.Id == ClipPanel.PinId)
                            {
                                buttons++;
                                var changed = h.Items.Where(i => i.Pinned != pins.Contains(i)).ToList();
                                if (changed.Any(i => i != meant)) { Eq(true, false, step_ + ": the star pins only its own row"); return; }
                            }
                            else if (aim.Id == ClipPanel.DropId)
                            {
                                buttons++;
                                if (mid.Except(h.Items).Any(i => i != meant)) { Eq(true, false, step_ + ": the cross removes only its own row"); return; }
                            }
                            else
                            {
                                string want = meant == null || !mid.Contains(meant) ? "nothing" : meant.Data.Text, got = fake.Written == null ? "nothing" : fake.Written.Text;
                                if (got != want) { Eq(want, got, step_ + ": a click copies what was drawn there"); return; }
                                if (meant != null) clicks++;
                            }
                            if (!f.Expanded) continue;
                        }
                        if (!over) continue;
                        foreach (var i in rows())
                        {
                            ClipItem was;
                            if (slots.TryGetValue(i.Rect.Y, out was) && was == i.Tag) continue;
                            Eq("as it was", was == null ? "a row where none was" : ((ClipItem)i.Tag).Preview + " for " + was.Preview, "step " + step + " (" + what + "): under the mouse a slot keeps its row"); return;
                        }
                        if (still() != frame) { Eq(frame, still(), "step " + step + " (" + what + "): height and picker stay"); return; }
                    }
                    Eq(true, made > 300 && clicks > 20 && buttons > 20, "the random walk did something: " + made + " " + clicks + " " + buttons);
                }
            });
        }
    }
}
