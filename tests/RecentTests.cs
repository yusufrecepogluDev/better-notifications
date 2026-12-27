using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>Tests of the recent notifications and their page. Made-up people, no window, nothing read from disk.</summary>
    static partial class Tests
    {
        static void RecentTests() { Step("recent store", RecentStore); Step("recent ages", RecentAges); Step("recent page", RecentPage); Step("recent mouse", RecentMouse); Step("recent review", RecentReview); Step("recent still", RecentStill); }

        static Toast Msg(string who, string body, ToastKind kind = ToastKind.Direct)
        {
            return new Toast { Id = 7, AppId = AppCatalog.WhatsAppId, AppName = "WhatsApp", Title = who, Body = body, Kind = kind };
        }

        static Recent Store(long[] now)
        {
            return new Recent { On = true, Clock = () => now[0], Pictures = t => t.Title == "NoFace" ? null : new Bitmap(160, 160) };
        }

        static bool Disposed(Bitmap b) { try { return b.Width < 0; } catch (ArgumentException) { return true; } }

        static void RecentStore()
        {
            var now = new long[] { 1000000 };
            var s = new Recent { Clock = () => now[0], Pictures = t => null };
            s.Add(Msg("Deniz", "a"));
            Eq(0, s.Rows.Count, "nothing is kept while the page is off");

            s = Store(now);
            int told = 0; s.Changed += () => told++;
            s.Add(Msg("Deniz", "a")); now[0] += 5000; s.Add(Msg("Mert", "b"));
            Eq("Mert Deniz 2", s.Rows[0].Toast.Title + " " + s.Rows[1].Toast.Title + " " + told, "newest first, and the page is told");
            foreach (var e in s.Rows) s.Load(e);
            Eq("64 64", s.Rows[0].Picture.Width + " " + s.Rows[0].Picture.Height, "pictures are kept small");

            var ring = Msg("Ece", "", ToastKind.Call); ring.Ringing = true;
            var window = Msg("Ece", "", ToastKind.Call); window.FromWindow = true;
            var skip = Msg("Ece", "x"); skip.Skip = true;
            s.Add(ring); s.Add(window); s.Add(skip);
            Eq(2, s.Rows.Count, "ringing calls are not rows");
            s.Add(Msg("Ece", "Missed voice call", ToastKind.Call));
            Eq("Ece", s.Rows[0].Toast.Title, "a missed call is");

            var first = s.Rows[2].Picture;
            now[0] += 5000; s.Add(Msg("Deniz", "again")); s.Load(s.Rows[0]);
            Eq(true, ReferenceEquals(first, s.Rows[0].Picture), "one person, one picture");
            now[0] += 1000; s.Add(Msg("Deniz", "again"));
            Eq(4, s.Rows.Count, "the same notification published twice is one row");
            now[0] += 4000; s.Add(Msg("Deniz", "again"));
            Eq(5, s.Rows.Count, "said again later it is another");

            s.Remove(s.Rows[0]); Eq(false, Disposed(first), "a picture stays while a row uses it");
            foreach (var e in s.Rows.Where(e => e.Toast.Title == "Deniz").ToArray()) s.Remove(e);
            Eq(true, Disposed(first), "and goes with its last row");

            var up = new Bitmap(160, 160);
            s.Add(Msg("NoFace", "one")); var row = s.Rows[0];
            s.Picture(row.Toast, up);
            Eq(true, row.Picture != null && row.Picture.Width == 64 && !Disposed(up), "a downloaded picture is copied, the card keeps its own");
            var had = row.Picture; s.Picture(row.Toast, up);
            Eq(true, Disposed(had) && !Disposed(row.Picture), "the older one is let go");
            up.Dispose();

            s.Clear();
            Eq(0, s.Rows.Count, "cleared");
            for (int i = 0; i < 50; i++) { now[0] += 4000; s.Add(Msg("P" + i, "m")); s.Load(s.Rows[0]); }
            var oldest = s.Rows[49].Picture;
            now[0] += 4000; s.Add(Msg("P50", "m"));
            Eq("50 P50 P1 True", s.Rows.Count + " " + s.Rows[0].Toast.Title + " " + s.Rows[49].Toast.Title + " " + Disposed(oldest), "the last fifty");
            s.Load(s.Rows[0]); var kept = s.Rows[0].Picture;
            s.On = false;
            Eq(true, s.Rows.Count == 0 && Disposed(kept), "switching the page off forgets everything");

            s = Store(now);
            Eq(false, s.Unread, "nothing to see");
            s.Add(Msg("Deniz", "a")); Eq(true, s.Unread, "new since the last look");
            s.Look(); Eq(false, s.Unread, "looked");
            now[0] += 5000; s.Add(Msg("Deniz", "b")); Eq(true, s.Unread, "a newer one");
            s.Remove(s.Rows[0]); Eq(false, s.Unread, "gone again");
            s.Pictures = t => { throw new IOException(); };
            s.Add(Msg("Ada", "a")); s.Load(s.Rows[0]);
            Eq(true, s.Rows[0].Toast.Title == "Ada" && s.Rows[0].Picture == null, "a picture that cannot be read does no harm");
            s.Clear();
        }

        /// <summary>On the real island, without a window: a row never changes under the mouse.</summary>
        static void RecentMouse()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var now = new long[] { 1000000 };
                var s = Store(now);
                var opened = new List<string>();
                s.Launch = (t, done) => { opened.Add(t.Title); done(true); };
                Action<string> arrive = who => { now[0] += 4000; s.Add(Msg(who, "hi")); };
                var cfg = new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false };
                using (var f = new IslandForm(cfg, HereOnly(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
                {
                    f.Registry = new[] { new PanelInfo("notifications", true, () => new RecentPanel(s)), new PanelInfo("outputs", true, () => new DemoPanel(Glyph.Star)) };
                    f.RunHeadless(false);
                    arrive("A"); arrive("B"); arrive("C");
                    f.Open_(); f.Turn_("notifications");
                    Func<IEnumerable<Item>> rows = () => f.CurrentLayout.Items.Where(i => i.Kind == Kind.Panel && i.Id == RecentPanel.RowId);
                    Func<string> seen = () => string.Join(" ", rows().Select(i => ((Recent.Entry)i.Tag).Toast.Title + "@" + i.Rect.Y));
                    Func<string> names = () => string.Join(" ", rows().Select(i => ((Recent.Entry)i.Tag).Toast.Title));

                    var first = rows().First();
                    f.Press_(first); arrive("D"); f.Release_(first);
                    Eq(0, opened.Count, "the row under the mouse became another one between press and release: nothing opens");
                    Eq("D C B A", names(), "the mouse was not over it, so the list moved on");

                    f.Move_(rows().First());
                    string before = seen();
                    var at = rows().First();
                    f.Press_(at); arrive("E"); arrive("F");
                    Eq(before, seen(), "under the mouse the rows stay where they are, also in a list that is not full");
                    Eq(true, f.CurrentLayout.Items.Any(i => i.Kind == Kind.Panel && i.Id == RecentPanel.AboveId), "and it says that there is more above");
                    Eq(true, s.Unread, "which was not looked at");
                    f.Release_(rows().First());
                    Eq("D", string.Join(" ", opened), "the click opens what it was aimed at");

                    f.Open_(); f.Turn_("notifications");
                    Eq("F E C B A", names(), "opened again it starts at the top");
                    Eq(false, s.Unread, "and the newest was seen");
                    f.Move_(rows().First()); arrive("G");
                    Eq("F E C B A", names(), "held");
                    f.Leave_();
                    Eq("G F E C B", names(), "the mouse leaves: back to the top");
                    Eq(false, s.Unread || f.CurrentLayout.Items.Any(i => i.Kind == Kind.Panel && i.Id == RecentPanel.AboveId), "where the new one is in sight");

                    f.Wheel_(rows().First(), 1); f.Move_(rows().First()); arrive("H"); f.Leave_();
                    Eq("F E C B A", names(), "who had scrolled away stays there");

                    f.Wheel_(rows().First(), -9);
                    var picker = f.CurrentLayout.Items.First(i => i.Kind == Kind.Page);
                    f.Move_(picker); arrive("I");
                    Eq("H", names().Substring(0, 1), "over the picker nothing moves either: it would move the picker");
                    f.Leave_();
                    Eq("I H", names().Substring(0, 3), "only leaving the island lets the list go");
                }
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        /// <summary>
        /// The one rule, tried at random: while the mouse is anywhere over the island, nothing on the page moves and its height
        /// stays, except by the user's own wheel or page change; and a click opens what was drawn there.
        /// </summary>
        static void RecentStill()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var rnd = new Random(20261227);
                var now = new long[] { 1000000 };
                var s = Store(now);
                s.Pictures = t => null;
                var opened = new List<Toast>();
                var answers = new List<Action>();
                s.Launch = (t, done) => { opened.Add(t); bool ok = rnd.Next(3) > 0; answers.Add(() => done(ok)); };
                var cfg = new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false };
                var block = new Settings();
                var rule = Settings.DefaultRule(AppCatalog.WhatsAppId, "WhatsApp"); block.Apps[AppCatalog.WhatsAppId] = rule;
                int made = 0;
                using (var f = new IslandForm(cfg, HereOnly(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
                {
                    f.Registry = new[] { new PanelInfo("notifications", true, () => new RecentPanel(s)), new PanelInfo("outputs", true, () => new DemoPanel(Glyph.Star)) };
                    f.RunHeadless(false);
                    bool over = false;
                    Dictionary<int, Recent.Entry> slots = null;     // what was where when the mouse came
                    string frame = null;
                    Func<IEnumerable<Item>> rows = () => f.CurrentLayout.Items.Where(i => i.Kind == Kind.Panel && i.Id == RecentPanel.RowId);
                    Func<string> still = () => f.CurrentLayout.Size.Height + " " + string.Join(" ", f.CurrentLayout.Picker.Select(r => r.ToString()));
                    Action hold = () => { slots = rows().ToDictionary(i => i.Rect.Y, i => (Recent.Entry)i.Tag); frame = still(); };
                    Action<Item> move = at => { bool first = !over; f.Move_(at); over = true; if (first) hold(); };
                    Action open = () => { f.Open_(); f.Turn_("notifications"); over = false; slots = null; };
                    open();
                    var done_ = new Dictionary<string, int>();
                    for (int step = 0; step < 3000; step++)
                    {
                        if (!f.Expanded) open();
                        var lay = f.CurrentLayout;
                        int what = rnd.Next(20);
                        var some = s.Rows.Count > 0 ? s.Rows[rnd.Next(Math.Min(8, s.Rows.Count))] : null;
                        var shown = rows().ToList();
                        if (what < 5) { now[0] += 4000; s.Add(Msg("P" + made++, "m")); }
                        else if (what == 5 && some != null) s.Remove(some);
                        else if (what == 6 && some != null) s.Open(some.Toast);          // a click on its card
                        else if (what == 7 && answers.Count > 0) { var a = answers[0]; answers.RemoveAt(0); a(); }
                        else if (what == 8 && some != null && rnd.Next(4) == 0) { rule.Hide.Clear(); rule.Hide.Add(some.Toast.Title); s.Sift(block); }
                        else if (what == 9 && rnd.Next(20) == 0) s.Clear();
                        else if (what == 10 && shown.Count > 0) { move(shown[0]); f.Wheel_(shown[0], rnd.Next(2) == 0 ? 1 : -1); hold(); }
                        else if (what == 11 || what == 12) move(rnd.Next(2) == 0 && shown.Count > 0 ? shown[rnd.Next(shown.Count)] : lay.Items.First(i => i.Kind == Kind.Page));
                        else if (what == 13 && rnd.Next(2) == 0) { f.Leave_(); over = false; slots = null; }
                        else if (what >= 14 && what < 17 && over && slots.Count > 0)
                        {
                            // Aim at a place where a row was when the mouse came
                            int y = slots.Keys.ElementAt(rnd.Next(slots.Count));
                            var drawn = rows().FirstOrDefault(i => i.Rect.Y == y);
                            var aim = drawn ?? new Item { Rect = new Rectangle(f.CurrentLayout.Items.First(i => i.Kind == Kind.Page).Rect.X, y, 40, 40) };
                            var meant = drawn == null ? null : ((Recent.Entry)drawn.Tag).Toast;
                            if (drawn == null) aim.Rect = new Rectangle(f.CurrentLayout.Size.Width / 3, y, 40, 40);
                            int before = opened.Count;
                            f.Press_(aim);
                            if (rnd.Next(3) == 0) { now[0] += 4000; s.Add(Msg("P" + made++, "m")); }
                            if (rnd.Next(3) == 0 && answers.Count > 0) { var a = answers[0]; answers.RemoveAt(0); a(); }
                            f.Release_(aim);
                            var got = opened.Count > before ? opened[before] : null;
                            if (got != meant) { Eq(meant == null ? "nothing" : meant.Title, got == null ? "nothing" : got.Title, "step " + step + ": a click opens what was drawn there"); return; }
                            done_["click"] = 1;
                            if (!f.Expanded) continue;
                        }
                        if (!over) continue;
                        foreach (var i in rows())
                        {
                            Recent.Entry was;
                            if (slots.TryGetValue(i.Rect.Y, out was) && was == i.Tag) continue;
                            Eq("as it was", was == null ? "a row where none was" : ((Recent.Entry)i.Tag).Toast.Title + " for " + was.Toast.Title, "step " + step + " (" + what + "): under the mouse a slot keeps its row"); return;
                        }
                        if (still() != frame) { Eq(frame, still(), "step " + step + " (" + what + "): height and picker stay"); return; }
                    }
                    Eq(true, made > 500 && opened.Count > 100 && done_.ContainsKey("click"), "the random walk did something: " + made + " " + opened.Count);
                }
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        static void RecentReview()
        {
            var now = new long[] { 1000000 };
            var asked = new List<string>();
            var s = Store(now);
            s.Pictures = t => { asked.Add(t.Title); return new Bitmap(160, 160); };
            var host = new Island1 { Settings = new Settings(), CaptureProtected = true };
            var page = new RecentPanel(s) { Host = host };
            page.Start();
            string head, line;
            Action<Settings> set = x => { host.Settings = x; page.SettingsChanged(x); };
            Action draw = () =>
            {
                var l = new PanelLayout(1f, false); page.Build(l);
                using (var bmp = new Bitmap(600, 400)) using (var g = Graphics.FromImage(bmp)) page.Draw(new IslandCanvas { G = g }, l);
            };
            Action<string, string> arrive = (who, body) => { now[0] += 4000; s.Add(Msg(who, body)); };

            // Names are hidden when they are drawn, as the card would hide them then
            set(new Settings { Content = CardContent.Message, HideFromCapture = true });
            arrive("Deniz", "one");
            host.CaptureProtected = false;
            page.Words(s.Rows[0], out head, out line); Eq("WhatsApp", head, "protection that is not there now hides the names of rows stored before");
            draw(); Eq(0, asked.Count, "no picture is read for a row that shows none");
            set(new Settings { Content = CardContent.Message, HideFromCapture = false });
            page.Words(s.Rows[0], out head, out line); Eq("Deniz", head, "nothing to hide from");
            set(new Settings { Content = CardContent.AppOnly }); draw(); Eq(0, asked.Count, "app only: no picture either");
            host.CaptureProtected = true;
            set(new Settings { Content = CardContent.Message });
            arrive("Deniz", "two"); Eq(0, asked.Count, "nothing is read when a notification arrives");
            draw(); draw(); Eq("Deniz", string.Join(" ", asked), "read once, when first shown, for both rows");
            using (var card = new Bitmap(160, 160)) { arrive("Mert", "x"); s.Picture(s.Rows[0].Toast, card); }
            draw(); Eq(1, asked.Count, "the card's own picture is not read a second time");

            // One row is one message
            set(new Settings { Content = CardContent.Sender });
            var three = Msg("Ada", "c"); three.Count = 3; now[0] += 4000; s.Add(three);
            page.Words(s.Rows[0], out head, out line); Eq(Lang.T("card.message1") + " 3", line + " " + three.Count, "a row is one message, and the card's own count stays");

            // What is blocked now leaves the list
            var block = new Settings { Content = CardContent.Sender };
            var rule = Settings.DefaultRule(AppCatalog.WhatsAppId, "WhatsApp"); rule.Hide.Add("Deniz"); block.Apps[AppCatalog.WhatsAppId] = rule;
            set(block);
            Eq("Ada Mert", string.Join(" ", s.Rows.Select(e => e.Toast.Title)), "a person who is blocked now");
            rule.On = false; set(block);
            Eq(0, s.Rows.Count, "an app that is switched off");

            // Opening: from the card or from a row, and only what really opened goes
            set(new Settings());
            bool works = false; var later = new List<Action>();
            s.Launch = (t, done) => done(works);
            s.Post = later.Add;
            arrive("Deniz", "one"); arrive("Mert", "two");
            var lay = new PanelLayout(1f, false); page.Build(lay);
            page.Click(lay.Items.First(i => i.Id == RecentPanel.RowId));
            Eq("2 1 1", s.Rows.Count + " " + later.Count + " " + host.Closed, "nothing to open: the row stays");
            Func<int> drawn = () => { var l = new PanelLayout(1f, false); page.Build(l); return l.Items.Count(i => i.Id == RecentPanel.RowId); };
            Eq(1, drawn(), "while it is being opened its place is empty");
            later.ForEach(a => a()); later.Clear();
            Eq(2, drawn(), "nothing opened: it is back");
            works = true;
            s.Open(s.Rows[1].Toast);
            Eq("2 1", s.Rows.Count + " " + later.Count, "removed on the UI thread");
            later.ForEach(a => a());
            Eq("Mert", string.Join(" ", s.Rows.Select(e => e.Toast.Title)), "a click on the card takes its row");
            var twice = Msg("Ece", "hi"); var again = Msg("Ece", "hi"); again.Id = 8;
            now[0] += 4000; s.Add(twice); s.Add(again); later.Clear(); s.Open(twice); later.ForEach(a => a());
            Eq("Mert", string.Join(" ", s.Rows.Select(e => e.Toast.Title)), "also when Windows published it twice");

            // A launch that never answers: a hung app must not leave a blank row for ever
            s.Clear(); later.Clear();
            arrive("Deniz", "one"); arrive("Mert", "two");
            var silent = new List<Action<bool>>(); s.Launch = (t, done) => silent.Add(done);
            Func<string> fresh = () =>
            {
                page.Closed(); page.IsOpen = true; page.Opened();
                var l = new PanelLayout(1f, false); float high = page.Build(l);
                return high + " " + string.Join(" ", l.Items.Where(i => i.Id == RecentPanel.RowId).Select(i => ((Recent.Entry)i.Tag).Toast.Title + "@" + i.Rect.Y));
            };
            string both = fresh();
            s.Open(s.Rows[0].Toast);
            string one = fresh();
            Eq(true, one.StartsWith("72 Deniz@") && !one.Contains("Mert") && !page.NothingToShow, "a new layout leaves it out: " + one);
            s.Open(s.Rows[1].Toast);
            Eq("44 ", fresh(), "all of them on the way: the empty list");
            Eq(true, page.NothingToShow, "and nothing to show");
            silent.ForEach(d => d(false)); later.ForEach(a => a()); later.Clear();
            Eq(both, fresh(), "a launch that failed brings its row back");
            page.Closed(); page.IsOpen = false;

            // Read means seen: not while the newest is scrolled out of sight
            s.Clear(); for (int i = 0; i < 8; i++) arrive("P" + i, "m");
            page.IsOpen = true; page.Opened();
            Eq(true, s.Unread, "opened but not laid out yet");
            draw(); Eq(false, s.Unread, "on screen");
            page.Wheel(null, 2); draw(); arrive("New", "n"); draw();
            Eq(true, s.Unread, "scrolled down, a new one is not read");
            page.Wheel(null, -9); draw(); Eq(false, s.Unread, "until it is scrolled to");
            page.Closed(); s.Clear();
            Eq(true, page.NothingToShow, "an empty list has nothing to show");

            // Nothing plays and the media page was open last: an empty list is not the page to go to
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var empty = Store(now);
                var cfg = new Settings { Island = IslandMode.Compact, IslandDiscord = false, IslandHub = false };
                Func<string> opensOn = () =>
                {
                    using (var f = new IslandForm(cfg, HereOnly(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
                    {
                        f.Registry = new[] { IslandPanels.Find("media"), new PanelInfo("notifications", true, () => new RecentPanel(empty)), new PanelInfo("outputs", true, () => new DemoPanel(Glyph.Star)) };
                        f.RunHeadless(false); f.Open_();
                        return f.PageNow;
                    }
                };
                Eq("outputs", opensOn(), "the empty page is passed over");
                using (var f = new IslandForm(cfg, HereOnly(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
                {
                    f.Registry = new[] { IslandPanels.Find("media"), new PanelInfo("notifications", true, () => new RecentPanel(empty)) };
                    f.RunHeadless(false); f.Open_();
                    Eq("media", f.PageNow, "with nothing else to go to it stays on media");
                }
                using (var f = new IslandForm(cfg, HereOnly(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
                {
                    f.Registry = new[] { IslandPanels.Find("media"), new PanelInfo("notifications", true, () => new RecentPanel(empty)) };
                    f.RunHeadless(false); empty.Add(Msg("Deniz", "a")); f.Open_();
                    Eq("notifications", f.PageNow, "with something in it, it is");
                }
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        static void RecentAges()
        {
            string lang = Lang.Code;
            try
            {
                Lang.Use("tr");
                var now = new long[] { 10L * 86400000 };
                var s = Store(now);
                s.Add(Msg("Deniz", "a"));
                var e = s.Rows[0];
                Func<long, string> after = ms => { now[0] = 10L * 86400000 + ms; return s.Age(e); };
                Eq("\u015Fimdi|\u015Fimdi|1 dk|5 dk|59 dk|1 sa|23 sa|1 g|3 g", string.Join("|", new long[] { 0, 59999, 60000, 330000, 3599999, 3600000, 86399999, 86400000, 3L * 86400000 }.Select(after)), "short ages");
                var late = Msg("Mert", "b"); late.AgeSeconds = 600;
                now[0] = 10L * 86400000; s.Add(late);
                Eq("10 dk", s.Age(s.Rows[0]), "a notification that waited is as old as it is");
                long a = Recent.Ticks(); Eq(true, a > 0 && Recent.Ticks() >= a, "the clock goes on");
                s.Clear();
            }
            finally { Lang.Use(lang); }
        }

        sealed class Island1 : IIslandHost
        {
            public int Closed, Redrawn;
            public Settings Settings { get; set; }
            public void Rebuild(IslandPanel p) { }
            public void Redraw(IslandPanel p) { Redrawn++; }
            public void CloseIsland() { Closed++; }
            public void OpenSettings(string page) { }
            public void EndTyping() { }
            public void Post(Action a) { a(); }
            public bool CaptureProtected { get; set; }
        }

        static void RecentPage()
        {
            var info = IslandPanels.Find("notifications");
            Eq("media lyrics notifications discord", string.Join(" ", IslandPanels.All.Take(4).Select(p => p.Key)), "the page comes after media and its lyrics");
            Eq(true, info.OnByDefault && new Settings().PageOn(info), "and is on");

            string lang = Lang.Code;
            try
            {
                Lang.Use("en");
                var now = new long[] { 1000000 };
                var s = Store(now);
                var page = new RecentPanel(s);
                var host = new Island1 { Settings = new Settings(), CaptureProtected = true };
                page.Host = host;
                int changed = 0; page.Changed += () => changed++;
                Func<PanelLayout> build = () => { var l = new PanelLayout(1f, false); page.Build(l); return l; };

                page.Start();
                var empty = build();
                Eq(true, empty.Items.Count == 1 && empty.Items[0].Quiet, "empty: only a text");

                for (int i = 0; i < 8; i++) { now[0] += 4000; s.Add(Msg("P" + i, "m" + i)); }
                page.IsOpen = true; page.Opened();
                build();
                Eq(false, s.Unread, "the page on screen is a look");
                now[0] += 4000; s.Add(Msg("P8", "m8"));
                build();
                Eq("1 False", changed + " " + s.Unread, "one that arrives while it is open is shown and seen");
                Eq(true, page.TickMs >= 5000, "ages move while it is open");

                var lay = build();
                Eq(5, lay.Items.Count(i => i.Id == RecentPanel.RowId), "five rows at a time");
                Eq(5, lay.Items.Count(i => i.Id == RecentPanel.DropId), "each can be removed");
                Eq(true, lay.Find(RecentPanel.ClearId) != null, "and all of them");
                var short_ = new PanelLayout(1f, false) { MostHeight = 130 }; page.Build(short_);
                Eq(2, short_.Items.Count(i => i.Id == RecentPanel.RowId), "a low screen takes fewer");
                Eq("True P4", page.Wheel(null, 9) + " " + ((Recent.Entry)build().Items.First(i => i.Id == RecentPanel.RowId).Tag).Toast.Title, "the wheel scrolls to the end");
                Eq(false, page.Wheel(null, 1), "not further");
                page.Wheel(null, -9);

                var opened = new List<Toast>(); s.Launch = (t, done) => { opened.Add(t); done(true); };
                lay = build();
                var row = lay.Items.First(i => i.Id == RecentPanel.RowId && i.Index == 1);
                var hit = lay.Items.Last(i => i.Rect.Contains(row.Rect.X + 5, row.Rect.Y + 5));
                Eq(true, hit == row, "a row is hit");
                var drop = lay.Items.First(i => i.Id == RecentPanel.DropId && i.Index == 1);
                Eq(true, row.Rect.Contains(drop.Rect) && lay.Items.IndexOf(drop) > lay.Items.IndexOf(row), "its cross lies on it and is found first");
                page.Click(row);
                Eq("P7 8 1", opened[0].Title + " " + s.Rows.Count + " " + host.Closed, "a click opens that chat, takes the row away and closes the island");
                page.Click(build().Items.First(i => i.Id == RecentPanel.DropId && i.Index == 0));
                Eq("P6 7 1 1", s.Rows[0].Toast.Title + " " + s.Rows.Count + " " + opened.Count + " " + host.Closed, "the cross only removes");
                var stale = build().Items.First(i => i.Id == RecentPanel.RowId);
                s.Remove(s.Rows[0]); page.Click(stale);
                Eq(1, opened.Count, "a row that is gone opens nothing");
                page.Click(build().Find(RecentPanel.ClearId));
                Eq(0, s.Rows.Count, "clear all");

                // What a row says is what the card would say
                now[0] += 4000; s.Add(Msg("Deniz", "see you\nat eight"));
                string head, line;
                page.SettingsChanged(new Settings { Content = CardContent.Message });
                page.Words(s.Rows[0], out head, out line); Eq("Deniz|see you at eight", head + "|" + line, "who and the message, on one line");
                page.SettingsChanged(new Settings { Content = CardContent.Sender });
                page.Words(s.Rows[0], out head, out line); Eq("Deniz|" + Lang.T("card.message1"), head + "|" + line, "who only");
                page.SettingsChanged(new Settings { Content = CardContent.AppOnly });
                page.Words(s.Rows[0], out head, out line); Eq("WhatsApp|" + Lang.T("card.new"), head + "|" + line, "app only");
                page.SettingsChanged(new Settings { Content = CardContent.Message, HideFromCapture = true });
                host.CaptureProtected = false;
                s.Add(Msg("Secret", "text"));
                page.Words(s.Rows[0], out head, out line); Eq("WhatsApp|" + Lang.T("card.new"), head + "|" + line, "no names where capture cannot be blocked");
                page.SettingsChanged(new Settings { Content = CardContent.Message, HideFromCapture = false });
                now[0] += 4000; s.Add(Msg("Long", string.Concat(Enumerable.Repeat("\U0001F600", 400))));
                page.Words(s.Rows[0], out head, out line);
                Eq(true, line.Length <= 401 && !char.IsHighSurrogate(line[line.Length - 2]) && line.EndsWith("\u2026"), "a very long text is cut between emoji");

                page.IsOpen = false; page.Closed();
                int was = changed; now[0] += 4000; s.Add(Msg("Deniz", "later"));
                Eq(was, changed, "closed, the page does not listen");
                Eq(true, s.Unread, "and the new one waits to be seen");
                page.Dispose();
                Eq(false, s.On, "switched off, nothing is kept");
                s.On = true; new RecentPanel(s).Dispose();
                Eq(true, s.On, "a page that never started does not switch it off");
                s.On = false;

                // In the island: every scene, also from right to left
                string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
                try
                {
                    var ready = new DiscordState { Status = DiscordStatus.Ready };
                    foreach (string code in new[] { "en", "ar" })
                        foreach (string scene in new RecentPanel(new Recent()).Scenes)
                            using (var f = new IslandForm(new Settings { Island = IslandMode.Compact }, HereOnly(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
                            {
                                Lang.Use(code);
                                var complaints = new List<string>(); f.Complain = complaints.Add;
                                using (f.Preview(true, "notifications", scene, IslandMenu.None, ready, null, null, 1.5f, 0, 0, false))
                                {
                                    var l = f.CurrentLayout;
                                    Eq(true, complaints.Count == 0 && l.Items.Any(i => i.Kind == Kind.Panel) && l.Items.All(i => i.Kind == Kind.Page || new Rectangle(Point.Empty, l.Size).Contains(i.Rect)), "scene '" + scene + "' draws inside the island, " + code);
                                }
                            }
                }
                finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
            }
            finally { Lang.Use(lang); }
        }
    }
}
