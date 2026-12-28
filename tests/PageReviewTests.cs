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
            Step("unread settings", UnreadSettings); Step("damaged settings", DamagedSettings); Step("quiet rereads", QuietRereads); Step("locked window", LockedWindow); Step("long texts", LongTexts); Step("keep off after damage", KeepOffAfterDamage); Step("half damaged", HalfDamaged); Step("lost header", LostHeader); Step("internet note", InternetNote); Step("earlier list", EarlierList); Step("stored table", StoredTable); Step("clear twice", ClearSlowly); Step("search cost", SearchCost); Step("still stored", StillStored);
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

        static void ApplyAsTray(ClipService clips, Settings s)
        {
            clips.Apply(s.PageOn(ClipInfo), s.ClipboardKeep, s.Island != IslandMode.Off, !s.Unread && !s.KeepStored);
            clips.Settle(s);
        }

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
                    Eq(false, s.Internet, "and not online: that may have been switched off");
                    Eq(true, File.Exists(ini + ".bad") && File.ReadAllBytes(ini + ".bad").SequenceEqual(bytes), "a copy is kept");
                    using (var clips = Clipper(dir, new FakeClipboard()))
                    {
                        ApplyAsTray(clips, s);
                        s.Save(ini);
                        var next = Settings.Load(ini);
                        Eq(true, next.KeepStored && File.Exists(stored), "saved normally, and the next start erases nothing either");
                        ApplyAsTray(clips, next);
                        Eq("island.clipboard.earlier", ClipService.Line(next, dir), "and it is said");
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

        /// <summary>One change made in the settings window, sent to the tray and applied there.</summary>
        static Settings Flip(ClipService clips, Settings tray, Action<Settings> change)
        {
            var window = Window(null, tray);
            change(window);
            var taken = Settings.Take(tray, window.ForWindow());
            ApplyAsTray(clips, taken);
            return taken;
        }

        static void KeepOffAfterDamage()
        {
            WithFolder(dir =>
            {
                GoodFiles(dir);
                var s = new Settings { KeepStored = true, ClipboardKeep = true };
                s.SetPage("clipboard", true);
                using (var clips = Clipper(dir, new FakeClipboard()))
                using (new FileStream(Path.Combine(dir, ClipStore.FileName), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    ApplyAsTray(clips, s);
                    var window = Window(null, s);
                    window.ClipboardKeep = false;
                    var off = Settings.Take(s, window.ForWindow());
                    Eq(false, off.KeepStored, "keeping switched off by hand: nothing may stay");
                    ApplyAsTray(clips, off);
                    Eq("island.clipboard.notdeleted", ClipService.Line(off, dir), "a held file is said");
                }
                using (var clips = Clipper(dir, new FakeClipboard()))
                {
                    var next = new Settings();
                    next.SetPage("clipboard", true);
                    ApplyAsTray(clips, next);
                    Eq(true, ClipStore.Gone(dir), "and goes at the next start");
                }
            });
        }

        static void HalfDamaged()
        {
            WithFolder(dir =>
            {
                string ini = GoodFiles(dir);
                File.WriteAllText(ini, "Internet=1\r\nTheme=dark\r\n\0\0\0");
                Eq(true, Settings.Load(ini).Internet, "a switch that could be read holds");
                File.WriteAllText(ini, "Theme=dark\r\n");
                Eq(true, Settings.Load(ini).Internet, "a sound file from before the switch: on, as always");
                using (new FileStream(ini, FileMode.Open, FileAccess.Read, FileShare.None)) Eq("True False", Settings.Load(ini).Unread + " " + Settings.Load(ini).Internet, "a held file: not online until it is read");
            });
            foreach (int part in new[] { 4, 2 })
                WithFolder(dir =>
                {
                    string ini = GoodFiles(dir);
                    var full = Settings.Load(ini);
                    full.Theme = "dark"; full.Internet = false;
                    full.Save(ini);
                    var bytes = File.ReadAllBytes(ini);
                    for (int i = bytes.Length - bytes.Length / part; i < bytes.Length; i++) bytes[i] = 0;
                    File.WriteAllBytes(ini, bytes);
                    var s = Settings.Load(ini);
                    Eq(true, s.KeepStored && !s.Unread && s.Theme == "dark", "zeros at the end: damaged, what could be read holds, 1/" + part);
                    Eq(false, s.Internet, "not online, whether that line was lost or not");
                    Eq(true, File.Exists(ini + ".bad"), "a copy is kept");
                    using (var clips = Clipper(dir, new FakeClipboard()))
                    {
                        ApplyAsTray(clips, s);
                        Eq(true, File.Exists(Path.Combine(dir, ClipStore.FileName)), "and nothing stored is erased");
                    }
                });
        }

        /// <summary>A header lost with its line: its rows must not land on the app above.</summary>
        static void LostHeader()
        {
            var text = "Theme=dark\r\n\0\0\r\nSeconds=9\r\n[app a]\r\nName=A\r\nOn=1\r\n\0app b]\r\nName=B\r\nOn=0\r\n\r\n[app c]\r\nName=C\r\nOn=0\r\n";
            WithFolder(dir =>
            {
                string ini = Path.Combine(dir, "settings.ini");
                File.WriteAllText(ini, text);
                var s = Settings.Load(ini);
                Eq("dark 9", s.Theme + " " + s.Seconds, "the general settings are read on past a lost line");
                Eq("a c", string.Join(" ", s.Apps.Keys.OrderBy(k => k)), "the apps with a header");
                Eq("A True", s.Apps["a"].Name + " " + s.Apps["a"].On, "nothing of the lost one landed on the one above");
                Eq("C False", s.Apps["c"].Name + " " + s.Apps["c"].On, "read on from the next header");
            });
        }

        /// <summary>The internet switched off by damage is remembered and said, until the switch is touched.</summary>
        static void InternetNote()
        {
            WithFolder(dir =>
            {
                string ini = Path.Combine(dir, "settings.ini");
                File.WriteAllText(ini, "Theme=dark\r\n\0\0\0");
                var s = Settings.Load(ini);
                Eq("False True", s.Internet + " " + s.InternetDamaged, "line lost: off, and why is kept");
                s.Save(ini);
                Eq("False True", Settings.Load(ini).Internet + " " + Settings.Load(ini).InternetDamaged, "also after the next start");
                Eq(true, Ui.SettingsProcess.Reset(s).InternetDamaged, "a reset leaves the switch, so the reason too");
                Eq(true, Settings.Parse(s.ForWindow()).InternetDamaged, "the window is told");
                File.WriteAllText(ini, "\0\0\0");
                Eq(true, Settings.Load(ini).InternetDamaged, "nothing left to read");
                File.WriteAllText(ini, "Internet=0\r\n\0\0\0");
                Eq(false, Settings.Load(ini).InternetDamaged, "the user's own off is not put down to damage");
                File.WriteAllText(ini, "Internet=0\r\n");
                Eq(false, Settings.Load(ini).InternetDamaged, "a sound file");
                Eq(false, new Settings().Serialize().Contains("InternetDamaged"), "written only when so");
            });
            foreach (var code in Lang.Available.Select(l => l.Key))
            {
                string lang = Lang.Code;
                Lang.Use(code);
                Eq(true, Lang.T("general.internet.damaged") != "general.internet.damaged" && (code == "en" || !Lang.T("general.internet.damaged").StartsWith("The settings file")), "said in " + code);
                Lang.Use(lang);
            }
            OnSta(() =>
            {
                Lang.Use("en");
                var app = new WindowApp { Settings = new Settings { Internet = false, InternetDamaged = true } };
                var w = new Ui.SettingsWindow(app);
                w.ShowPage("general");
                Eq(true, w.Says(Lang.T("general.internet.damaged")), "one line below the switch");
                var box = w.Box(Lang.T("general.internet")); box.ApplyTemplate(); box.IsChecked = true;       // never shown: the switch is not put together yet
                Eq("True False 1", app.Settings.Internet + " " + app.Settings.InternetDamaged + " " + app.Applied, "touching the switch ends it");
                w.ShowPage("general");
                Eq(false, w.Says(Lang.T("general.internet.damaged")), "and the line goes");
            });
        }

        /// <summary>A list left from before the damage is said, can be deleted, or taken up again.</summary>
        static void EarlierList()
        {
            WithFolder(dir =>
            {
                GoodFiles(dir);
                var s = new Settings { KeepStored = true };
                using (var clips = Clipper(dir, new FakeClipboard()))
                {
                    ApplyAsTray(clips, s);
                    Eq("island.clipboard.earlier", ClipService.Line(s, dir), "said with the page off");
                    s = Flip(clips, s, w => w.TurnClipboardPage(true));
                    var page = new ClipPanel(clips) { Host = new Island1 { Settings = new Settings(), CaptureProtected = true } };
                    page.Start(); page.IsOpen = true; page.Opened();
                    var l = new PanelLayout(1f, false); page.Build(l);
                    var line = l.Find(ClipPanel.NoticeId);
                    Eq(Lang.T("island.clipboard.earlier.short"), line == null ? null : (string)line.Tag, "said on the page too");
                    s = Flip(clips, s, w => w.TurnClipboardKeep(true));
                    Eq("pinned", Texts(clips.History.Items), "kept again: the old list is back");
                    Eq(true, !s.KeepStored && ClipService.Line(s, dir) == null, "and nothing left to say or to remember");
                    page.Dispose();
                }
                var was = new Settings { KeepStored = true };
                using (var clips = Clipper(dir, new FakeClipboard()))
                {
                    ApplyAsTray(clips, was);
                    var reset = Settings.Take(was, Ui.SettingsProcess.Reset(Window(null, was)).ForWindow());
                    ApplyAsTray(clips, reset);
                    Eq(true, !reset.KeepStored && ClipStore.Gone(dir), "Reset erases it");
                }
                foreach (var code in Lang.Available.Select(x => x.Key))
                {
                    string lang = Lang.Code;
                    Lang.Use(code);
                    float clear = IslandCanvas.TextWidth(Lang.T("island.notifications.clear"), IslandCanvas.Small, false, 1f) + 20;
                    Eq(true, IslandCanvas.TextWidth(Lang.T("island.clipboard.earlier.short"), IslandCanvas.Small, false, 1f) <= PanelLayout.Width - clear - 6, "the page's line fits: " + code);
                    Lang.Use(lang);
                }
            });
            WithFolder(dir => OnSta(() =>
            {
                GoodFiles(dir);
                Lang.Use("en");
                var app = new WindowApp { Settings = new Settings { KeepStored = true } };
                var w = new Ui.SettingsWindow(app) { StoredIn = dir };
                w.ShowPage("island");
                var button = w.Offers(Lang.T("island.clipboard.delete"));
                Eq(true, w.Says(Lang.T("island.clipboard.earlier")) && button != null, "the settings say it beside the switches, with a button");
                if (button == null) return;
                button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Eq("1 False", app.Applied + " " + app.Settings.KeepStored, "the button sends the choice");
            }));
        }

        static void OnSta(Action test)
        {
            Exception error = null;
            var t = new Thread(() => { try { test(); } catch (Exception ex) { error = ex; } });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            Eq(null, error == null ? null : error.ToString(), "the window is made");
        }

        /// <summary>
        /// Every state and every action on it: afterwards, and after the next start, what is stored is wanted, or gone, or said to be
        /// there. Where it was taken off by hand it is gone, or said to be held.
        /// </summary>
        static void StoredTable()
        {
            var actions = new[] { "nothing", "page", "keep", "delete", "reset" };
            for (int state = 0; state < 32; state++)
                foreach (var action in actions)
                {
                    bool page = (state & 1) != 0, keep = (state & 2) != 0, kept = (state & 4) != 0, held = (state & 8) != 0, unread = (state & 16) != 0;
                    string name = action + " with page " + page + ", keep " + keep + ", kept " + kept + ", held " + held + ", unread " + unread;
                    if (action == "delete" && !(kept && !(page && keep))) continue;      // the button is not there
                    WithFolder(dir =>
                    {
                        GoodFiles(dir);
                        string file = Path.Combine(dir, ClipStore.FileName);
                        var s = new Settings { ClipboardKeep = keep, KeepStored = kept, Unread = unread };
                        s.SetPage("clipboard", page);
                        var hold = held ? new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
                        bool byHand = !unread && (action == "page" && page || action == "keep" && keep || action == "delete" || action == "reset");
                        using (var clips = Clipper(dir, new FakeClipboard()))
                        {
                            ApplyAsTray(clips, s);
                            if (action != "nothing")
                            {
                                var window = Window(null, s);
                                if (action == "page") window.TurnClipboardPage(!page);
                                else if (action == "keep") window.TurnClipboardKeep(!keep);
                                else if (action == "delete") window.KeepStored = false;
                                else if (!window.Unread) window = Ui.SettingsProcess.Reset(window);
                                var taken = Settings.Take(s, window.ForWindow());
                                Eq(unread, taken == null, "refused while unread only: " + name);
                                if (taken != null) { s = taken; ApplyAsTray(clips, s); }
                            }
                            clips.Flush();
                            Told(dir, s, byHand, held, unread, name);
                        }
                        using (var clips = Clipper(dir, new FakeClipboard()))
                        {
                            ApplyAsTray(clips, s);
                            Told(dir, s, byHand, held, unread, "next start after " + name);
                        }
                        if (hold != null) hold.Dispose();
                    });
                }
        }

        static void Told(string dir, Settings s, bool byHand, bool held, bool unread, string name)
        {
            bool there = !ClipStore.Gone(dir), wanted = s.PageOn(ClipInfo) && s.ClipboardKeep;
            // Unread: nothing was chosen, so it must be there, and the window says why nothing can be done
            if (unread) { Eq(true, there, "untouched: " + name); return; }
            if (byHand && !wanted) Eq(held, there, "taken off by hand: gone unless held: " + name);
            Eq(true, !there || wanted || ClipService.Line(s, dir) != null, "wanted, gone or said: " + name);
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
            public int Applied;
            public void Apply() { Applied++; } public void Test() { } public void TestSound(string appId) { } public void TogglePause() { } public void ResetSettings() { }
            public event Action StatusChanged { add { } remove { } }
            public event Action AppsChanged { add { } remove { } }
            public event Action SettingsReplaced { add { } remove { } }
            public event Action SoundFailed { add { } remove { } }
            public DiscordStatus Discord { get { return DiscordStatus.Ready; } }
            public bool DiscordSecret { get { return false; } }
            public void DiscordConnect(string secret) { } public void DiscordDisconnect() { }
            public event Action DiscordChanged { add { } remove { } }
            public UpdateView News = new UpdateView();
            public UpdateView Updates { get { return News; } }
            public string Asked = "";
            public void DoUpdate(string what) { Asked += what + " "; }
            public event Action UpdatesChanged;
            public void Say(UpdateView v) { News = v; UpdatesChanged(); }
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
                Eq(null, ClipService.Line(s, dir), "nothing stored, nothing to say");
                File.WriteAllText(Path.Combine(dir, ClipStore.FileName), "x");
                Eq("island.clipboard.notdeleted", ClipService.Line(s, dir), "stored though it should not be");
                s.ClipboardKeep = true; s.SetPage("clipboard", true);
                Eq(null, ClipService.Line(s, dir), "stored as asked");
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
            foreach (int t in new[] { 0, 1, 1000, -2, int.MinValue, int.MaxValue }) Eq(true, IslandForm.Mark(t) != 0 && unchecked((uint)(t - IslandForm.Mark(t))) <= 1, "the moment it closed is never in the future: " + t);
            WithFolder(dir =>
            {
                string a = Path.Combine(dir, "a.txt");
                File.WriteAllText(a, "a");
                var service = new ShelfService(new FileShelf(), x => x(), x => x(), (p, show) => { });
                var cfg = new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false, HideFromCapture = false };
                var world = new FakeWorld();
                var was = IslandPanel.DoubleClickTime;
                IslandPanel.DoubleClickTime = () => 2000;      // a busy PC must not take longer than this to close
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
                        Thread.Sleep(2100);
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
