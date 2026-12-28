using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>The page "wallpaper". The desktop is always a made-up one: no test touches the real picture.</summary>
    static partial class Tests
    {
        static void WallpaperTests()
        {
            WallpaperService.Settle = 0;
            Step("wall page", WallPage); Step("wall screens", WallScreens); Step("wall alone", WallAlone); Step("wall memory", WallMemory);
            Step("wall slow", WallSlow); Step("wall picker", WallPicker); Step("wall fits", WallFits);
        }

        sealed class FakeDesktop : IWallDesktop
        {
            public string[] Screens = { "A" };
            public readonly Dictionary<string, string> On = new Dictionary<string, string>();
            public int Fit = 4, Sets;
            public bool Deaf, Broken;
            public WallState Read() { return new WallState { Screens = Screens.ToArray(), Pictures = Screens.Select(s => On.ContainsKey(s) ? On[s] : "").ToArray(), Fit = Fit }; }
            public void Set(string screen, string path)
            {
                if (Broken) throw new UnauthorizedAccessException();
                Sets++;
                if (!Deaf) foreach (var s in screen == null ? Screens : new[] { screen }) On[s] = path;
            }
            public void SetFit(int fit) { if (!Deaf) Fit = fit; }
        }

        /// <summary>The service and its page with a desktop, a clock and a disk that can be made to wait.</summary>
        sealed class WallTest : IDisposable
        {
            public readonly FakeDesktop Desk = new FakeDesktop();
            public readonly WallpaperService Service;
            public readonly WallpaperPanel Page;
            public readonly Island1 Host = new Island1 { Settings = new Settings(), CaptureProtected = true };
            public readonly List<Action> Waiting = new List<Action>();
            public readonly List<string> Said = new List<string>();
            public readonly HashSet<string> Broken = new HashSet<string>();
            public int Decoded;
            public bool Hold, Game;
            public DateTime Now = new DateTime(2030, 3, 14, 10, 0, 0, DateTimeKind.Local);
            public long Ms = 100000;
            public string Picked;

            public WallTest(string dir, string store = null)
            {
                Service = new WallpaperService(store, a => a(), () => Desk, (from, answer) => answer(Picked), a => { if (Hold) Waiting.Add(a); else a(); });
                Service.UtcNow = () => Now.ToUniversalTime();
                Service.Game = () => Game;
                Service.Reader = (p, w, h) => { Decoded++; return Broken.Contains(Path.GetFileName(p)) ? null : new Bitmap(w, h); };
                Service.Said += Said.Add;
                Page = new WallpaperPanel(Service) { Host = Host, Uptime = () => Ms };
                if (dir != null) { Picked = dir; Service.ChooseFolder(); }
            }

            public PanelLayout Lay() { var l = new PanelLayout(1f, false); Page.Build(l); return l; }
            public void Open() { Page.Start(); Page.SettingsChanged(Host.Settings); Page.IsOpen = true; Page.Opened(); Lay(); Ms += 1000; }
            public void Close() { Page.IsOpen = false; Page.Closed(); }
            public void Press(int id, int index = 0) { var it = Lay().Find(id, index); if (it != null && it.Enabled) Page.Click(it); }
            public string Shown { get { return string.Join(" ", Lay().Items.Where(i => i.Id == WallpaperPanel.CellId).Select(i => Path.GetFileNameWithoutExtension((string)i.Tag) + (i.Enabled ? "" : "-")).ToArray()); } }
            public string On(string screen = "A") { return Desk.On.ContainsKey(screen) ? Path.GetFileNameWithoutExtension(Desk.On[screen]) : ""; }
            public void Drain() { while (Waiting.Count > 0) { var a = Waiting[0]; Waiting.RemoveAt(0); a(); } }
            public void Dispose() { Close(); Page.Dispose(); Service.Dispose(); }
        }

        static void WallFiles(string dir, int n) { for (int i = 1; i <= n; i++) File.WriteAllText(Path.Combine(dir, i + ".jpg"), "made up"); }

        static void WallPage()
        {
            Eq(true, !IslandPanels.Find("wallpaper").OnByDefault && Array.FindIndex(IslandPanels.All, p => p.Key == "wallpaper") == Array.FindIndex(IslandPanels.All, p => p.Key == "weather") + 1, "off by default, after the weather");
            WithFolder(dir =>
            {
                WallFiles(dir, 14);
                File.WriteAllText(Path.Combine(dir, "notes.txt"), "x");
                string away = Path.Combine(dir, "away.png"), hidden = Path.Combine(dir, "hidden.png");
                File.WriteAllText(away, "x"); File.SetAttributes(away, FileAttributes.Offline);
                File.WriteAllText(hidden, "x"); File.SetAttributes(hidden, FileAttributes.Hidden);
                using (var w = new WallTest(dir))
                {
                    w.Desk.On["A"] = Path.Combine(dir, "8.JPG");
                    w.Broken.Add("9.jpg");
                    w.Page.Start(); w.Page.SettingsChanged(w.Host.Settings); w.Page.IsOpen = true; w.Page.Opened();
                    w.Lay();
                    Eq("7 8 9- 10 11 12", w.Shown, "opens where the present picture is, in the order of the Explorer; a broken one keeps its place and cannot be clicked");
                    Eq(true, w.Decoded == 6 && w.Service.IsPresent(Path.Combine(dir, "8.jpg")), "only what is seen is decoded; the present one is known");
                    w.Press(WallpaperPanel.CellId, 0);
                    Eq(0, w.Desk.Sets, "what has only just come takes no click");
                    w.Ms += 1000;
                    w.Press(WallpaperPanel.CellId, 0);
                    Eq("7 1", w.On() + " " + w.Desk.Sets, "a click puts it on the desktop");
                    w.Press(WallpaperPanel.CellId, 0); w.Press(WallpaperPanel.CellId, 2);
                    Eq(1, w.Desk.Sets, "neither the present one again nor a broken one");
                    Eq(true, w.Service.IsPresent(Path.Combine(dir, "7.jpg")), "marked by what Windows says");
                    File.WriteAllText(Path.Combine(dir, "8.jpg"), "made up");
                    w.Press(WallpaperPanel.BackId);
                    Eq("8", w.On(), "the one before");
                    w.Press(WallpaperPanel.BackId);
                    Eq("7", w.On(), "and back again");
                    File.Delete(Path.Combine(dir, "8.jpg"));
                    w.Press(WallpaperPanel.BackId);
                    Eq("7 wall.nobefore", w.On() + " " + string.Join(" ", w.Said.ToArray()), "gone meanwhile: said, nothing changed");
                    Draws(w.Page, w.Lay());

                    w.Page.Wheel(null, 1);
                    Eq("13 14", w.Shown, "the wheel turns pages, without what is no picture, hidden or only in the cloud");
                    w.Page.Wheel(null, 1);
                    Eq("13 14", w.Shown, "not past the end");
                    w.Press(WallpaperPanel.CellId, 0);
                    Eq("7", w.On(), "just turned: no click");
                    w.Press(WallpaperPanel.PrevId); w.Press(WallpaperPanel.PrevId);
                    Eq("1 2 3 4 5 6", w.Shown, "the arrows too");
                    int before = w.Decoded;
                    w.Press(WallpaperPanel.NextId); w.Lay();
                    Eq(before, w.Decoded, "a page seen just now is not decoded again");

                    w.Press(WallpaperPanel.FitId, 1);
                    Eq(WallpaperService.Fit, w.Desk.Fit, "the fit");
                    w.Said.Clear(); w.Ms += 1000;
                    w.Desk.Deaf = true;
                    w.Press(WallpaperPanel.CellId, 3); w.Press(WallpaperPanel.FitId, 2);
                    Eq("wall.failed wall.failed", string.Join(" ", w.Said.ToArray()), "Windows did not do it: read back, and said");
                    Eq(true, w.Lay().Find(WallpaperPanel.SayId) != null && w.Page.TickMs > 0, "on the page, for a moment");
                    w.Ms += 5000; w.Page.Tick();
                    Eq(true, w.Lay().Find(WallpaperPanel.SayId) == null && w.Page.TickMs == 0, "then nothing runs");
                    w.Desk.Deaf = false; w.Desk.Broken = true;
                    w.Press(WallpaperPanel.CellId, 3);
                    Eq("7 3", w.On() + " " + w.Said.Count, "refused with an error: the same");

                    string first = Path.Combine(dir, "7.jpg");
                    Eq(true, w.Service.Preview(first) != null, "held while open");
                    w.Close();
                    Eq(true, w.Service.Preview(first) == null && w.Service.Files == null && w.Page.TickMs == 0, "closed: nothing is held");
                }
                Eq(16, Directory.GetFiles(dir).Length, "no file was touched");
                File.SetAttributes(hidden, FileAttributes.Normal);

                using (var w = new WallTest(dir))
                {
                    w.Host.CaptureProtected = false;
                    w.Open();
                    Eq(true, w.Decoded == 0 && w.Lay().Items.Count == 1, "seen by capture against the user's wish: nothing is shown or read");
                }
                string none = Path.Combine(dir, "none");
                using (var w = new WallTest(none))
                {
                    w.Open();
                    Eq("wall.gone", w.Service.Trouble, "no such folder");
                    Directory.CreateDirectory(none);
                    w.Close(); w.Open();
                    Eq("wall.empty", (string)w.Lay().Find(WallpaperPanel.SayId).Tag, "an empty one");
                    w.Hold = true;
                    w.Close(); w.Open();
                    Eq("wall.loading", (string)w.Lay().Find(WallpaperPanel.SayId).Tag, "not called empty while it is read");
                    w.Drain();
                }
                using (var w = new WallTest(dir))
                {
                    w.Open();
                    w.Picked = none; w.Press(WallpaperPanel.FolderId);
                    Eq("1 wall.empty", w.Host.Closed + " " + w.Service.Trouble, "another folder: the island gives way to the window");
                    w.Picked = null; w.Press(WallpaperPanel.FolderId);
                    Eq(none, w.Service.Folder, "no choice changes nothing");
                }
            });
        }

        static void WallScreens()
        {
            WithFolder(dir =>
            {
                WallFiles(dir, 5);
                using (var w = new WallTest(dir))
                {
                    w.Desk.Screens = new[] { "A", "B" };
                    w.Desk.On["A"] = Path.Combine(dir, "1.jpg"); w.Desk.On["B"] = Path.Combine(dir, "2.jpg");
                    w.Open();
                    w.Press(WallpaperPanel.ScreenId, 2);
                    w.Press(WallpaperPanel.CellId, 2);
                    Eq("1 3", w.On() + " " + w.On("B"), "one screen only");
                    w.Press(WallpaperPanel.ScreenId, 0);
                    w.Press(WallpaperPanel.CellId, 3);
                    Eq("4 4", w.On() + " " + w.On("B"), "all");
                    w.Press(WallpaperPanel.BackId);
                    Eq("1 3", w.On() + " " + w.On("B"), "back: each its own");
                    w.Press(WallpaperPanel.ScreenId, 2);
                    w.Desk.Screens = new[] { "A" };
                    w.Close(); w.Open();
                    Eq(null, w.Service.Screen, "the chosen one is away: counts as all");
                    w.Service.Apply(true, true); w.Service.SetEvery(WallEvery.Hour);
                    w.Now = w.Now.AddHours(2); w.Service.Beat();
                    Eq("1", w.On(), "but nothing changes there on its own");
                }
            });
        }

        static void WallAlone()
        {
            WithFolder(dir =>
            {
                WallFiles(dir, 5);
                using (var w = new WallTest(dir))
                {
                    w.Broken.Add("5.jpg");
                    w.Service.Apply(true, true);
                    Eq(false, w.Service.Ticking, "off by default: no timer");
                    w.Service.SetEvery(WallEvery.Hour);
                    w.Service.Beat();
                    Eq(true, w.Service.Ticking && w.Desk.Sets == 0, "the present picture gets its hour");
                    var seen = new List<string>();
                    for (int i = 0; i < 8; i++) { w.Now = w.Now.AddMinutes(61); w.Service.Beat(); seen.Add(w.On()); }
                    Eq("4 4", seen.Take(4).Distinct().Count() + " " + seen.Skip(4).Distinct().Count(), "every one once in each round, the broken one passed over");
                    Eq(false, seen.Contains("5") || Enumerable.Range(1, 7).Any(i => seen[i] == seen[i - 1]), "never the same twice in a row");
                    int sets = w.Desk.Sets;
                    w.Now = w.Now.AddMinutes(61); w.Game = true; w.Service.Beat();
                    Eq(true, w.Desk.Sets == sets && w.Service.Next <= 60000, "a game is in front: later");
                    w.Game = false; w.Service.Beat(); w.Service.Beat();
                    Eq(sets + 1, w.Desk.Sets, "once, when it is over");
                    w.Now = w.Now.AddDays(-3); w.Service.Beat();
                    Eq(sets + 1, w.Desk.Sets, "the clock set back changes nothing");

                    w.Service.SetEvery(WallEvery.Day);
                    w.Now = w.Now.Date.AddHours(23); w.Service.Beat();
                    int day = w.Desk.Sets;
                    w.Now = w.Now.AddMinutes(50); w.Service.Beat();
                    Eq(day, w.Desk.Sets, "the same day");
                    w.Now = w.Now.AddMinutes(20); w.Service.Beat();
                    Eq(day + 1, w.Desk.Sets, "the next one");

                    w.Hold = true;
                    w.Now = w.Now.AddDays(1); w.Service.Beat();
                    w.Service.SetEvery(WallEvery.Off);
                    w.Drain();
                    Eq(day + 1, w.Desk.Sets, "switched off while it was choosing: not done");
                    w.Hold = false;
                    Eq(false, w.Service.Ticking, "off: no timer");

                    w.Service.SetEvery(WallEvery.Hour);
                    w.Service.Apply(false, false);
                    Eq("False Hour", w.Service.Ticking + " " + w.Service.Every, "settings that could not be read: it only rests");
                    w.Service.Apply(false, true);
                    Eq(WallEvery.Off, w.Service.Every, "page off: it does not begin again by itself");
                }
                using (var w = new WallTest(Path.Combine(dir, "gone")))
                {
                    w.Service.Apply(true, true); w.Service.SetEvery(WallEvery.Hour);
                    w.Now = w.Now.AddHours(2); w.Service.Beat();
                    Eq(true, w.Desk.Sets == 0 && w.Service.Next > 500000 && w.Said.Count == 0, "no folder: nothing happens, and it is not asked for all the time");
                }
            });
        }

        static void WallMemory()
        {
            WithFolder(dir =>
            {
                string store = Path.Combine(dir, "store");
                WallFiles(dir, 3);
                using (var w = new WallTest(dir, store))
                {
                    w.Desk.On["A"] = Path.Combine(dir, "1.jpg");
                    w.Service.Apply(true, true);
                    w.Open(); w.Press(WallpaperPanel.CellId, 1); w.Press(WallpaperPanel.EveryId, 2);
                }
                using (var w = new WallTest(null, store))
                {
                    w.Desk.On["A"] = Path.Combine(dir, "2.jpg");
                    Eq(dir + " Day", w.Service.Folder + " " + w.Service.Every, "remembered");
                    w.Open(); w.Press(WallpaperPanel.BackId);
                    Eq("1", w.On(), "the one before as well");
                }
                File.WriteAllText(Path.Combine(store, "wallpaper.json"), "{\"folder\":5,\"every\":\"Sometimes\",\"shown\":7,\"before\":[1]}");
                using (var w = new WallTest(null, store)) Eq(WallEvery.Off, w.Service.Every, "nonsense in the file: nothing runs");
            });
        }

        static void WallSlow()
        {
            WithFolder(dir =>
            {
                WallFiles(dir, 3);
                long ms = 0;
                Lane.Uptime = () => ms;
                try
                {
                    using (var w = new WallTest(dir))
                    {
                        w.Hold = true;
                        w.Open();
                        Eq(true, w.Page.TickMs > 0, "it looks after the time");
                        ms += 20000; w.Page.Tick();
                        Eq("wall.slow", w.Service.Trouble, "a silent folder is said, not waited for");
                        w.Drain();
                        Eq(true, w.Shown == "" && w.Page.TickMs == 0, "its late answer counts no more");
                        w.Hold = false; w.Close(); w.Open();
                        Eq("1 2 3", w.Shown, "opened again: asked again");

                        w.Hold = true;
                        w.Press(WallpaperPanel.CellId, 0); w.Press(WallpaperPanel.CellId, 1);
                        w.Drain();
                        Eq("1 1", w.On() + " " + w.Desk.Sets, "one at a time");
                        w.Press(WallpaperPanel.CellId, 2);
                        w.Close();
                        w.Drain();
                        Eq("3", w.On(), "chosen, then closed: still done");
                    }
                    var lane = new Lane(a => { });
                    var order = new List<int>();
                    var hung = new List<Lane>();
                    int free = 0;
                    for (int i = 0; i < 10; i++) { var l = new Lane(a => { }); if (l.Run(x => { })) { free++; l.Abandon(); } }
                    Eq(4, free, "threads that hang do not pile up");
                }
                finally { Lane.Uptime = Recent.Ticks; }
            });
        }

        /// <summary>The window for the folder is made and asked, but never shown.</summary>
        static void WallPicker()
        {
            WithFolder(dir =>
            {
                uint options = 0;
                string at = null;
                var t = new System.Threading.Thread(() => FolderPicker.With(dir, d =>
                {
                    FolderPicker.IShellItem item;
                    d.GetOptions(out options);
                    if (d.GetFolder(out item) >= 0) item.GetDisplayName(0x80058000, out at);
                    return false;
                }));
                t.SetApartmentState(System.Threading.ApartmentState.STA);
                t.Start(); t.Join();
                Eq(true, (options & 0x60) == 0x60 && Path.GetFileName(at) == Path.GetFileName(dir), "it is for folders, and begins at the present one");
            });
        }

        static void WallFits() { PageFits("wallpaper", () => new WallpaperPanel()); }

        /// <summary>No text of a page is cut, in any language, state or size.</summary>
        static void PageFits(string name, Func<IslandPanel> make)
        {
            var cut = new List<string>();
            string lang = Lang.Code;
            try
            {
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
                                using (var bmp = new Bitmap(800, 700)) using (var g = Graphics.FromImage(bmp))
                                    page.Draw(new IslandCanvas { G = g, K = k, Cut = t => { if (!t.Contains(@"\")) cut.Add(code + ": " + t); } }, l);
                            }
                        }
                    }
            }
            finally { Lang.Use(lang); }
            foreach (var t in cut.Distinct()) Console.WriteLine("  cut " + t);
            Eq(0, cut.Distinct().Count(), "no text of the page is cut: " + name);
        }
    }
}
