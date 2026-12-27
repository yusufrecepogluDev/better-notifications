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
        static void RecentTests() { Step("recent store", RecentStore); Step("recent ages", RecentAges); Step("recent page", RecentPage); }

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
            s.Add(Msg("Deniz", "a"), false);
            Eq(0, s.Rows.Count, "nothing is kept while the page is off");

            s = Store(now);
            int told = 0; s.Changed += () => told++;
            s.Add(Msg("Deniz", "a"), false); now[0] += 5000; s.Add(Msg("Mert", "b"), false);
            Eq("Mert Deniz 2", s.Rows[0].Toast.Title + " " + s.Rows[1].Toast.Title + " " + told, "newest first, and the page is told");
            Eq("64 64", s.Rows[0].Picture.Width + " " + s.Rows[0].Picture.Height, "pictures are kept small");

            var ring = Msg("Ece", "", ToastKind.Call); ring.Ringing = true;
            var window = Msg("Ece", "", ToastKind.Call); window.FromWindow = true;
            var skip = Msg("Ece", "x"); skip.Skip = true;
            s.Add(ring, false); s.Add(window, false); s.Add(skip, false);
            Eq(2, s.Rows.Count, "ringing calls are not rows");
            s.Add(Msg("Ece", "Missed voice call", ToastKind.Call), false);
            Eq("Ece", s.Rows[0].Toast.Title, "a missed call is");

            var first = s.Rows[2].Picture;
            now[0] += 5000; s.Add(Msg("Deniz", "again"), false);
            Eq(true, ReferenceEquals(first, s.Rows[0].Picture), "one person, one picture");
            now[0] += 1000; s.Add(Msg("Deniz", "again"), false);
            Eq(4, s.Rows.Count, "the same notification published twice is one row");
            now[0] += 4000; s.Add(Msg("Deniz", "again"), false);
            Eq(5, s.Rows.Count, "said again later it is another");

            s.Remove(s.Rows[0]); Eq(false, Disposed(first), "a picture stays while a row uses it");
            foreach (var e in s.Rows.Where(e => e.Toast.Title == "Deniz").ToArray()) s.Remove(e);
            Eq(true, Disposed(first), "and goes with its last row");

            var hidden = Msg("Zed", "secret");
            s.Add(hidden, true);
            Eq(true, s.Rows[0].Picture == null && s.Rows[0].NameHidden, "where the island cannot be hidden from capture, no face is kept");

            var up = new Bitmap(160, 160);
            s.Add(Msg("NoFace", "one"), false); var row = s.Rows[0];
            s.Picture(row.Toast, up);
            Eq(true, row.Picture != null && row.Picture.Width == 64 && !Disposed(up), "a downloaded picture is copied, the card keeps its own");
            var had = row.Picture; s.Picture(row.Toast, up);
            Eq(true, Disposed(had) && !Disposed(row.Picture), "the older one is let go");
            up.Dispose();

            s.Clear();
            Eq(0, s.Rows.Count, "cleared");
            for (int i = 0; i < 50; i++) { now[0] += 4000; s.Add(Msg("P" + i, "m"), false); }
            var oldest = s.Rows[49].Picture;
            now[0] += 4000; s.Add(Msg("P50", "m"), false);
            Eq("50 P50 P1 True", s.Rows.Count + " " + s.Rows[0].Toast.Title + " " + s.Rows[49].Toast.Title + " " + Disposed(oldest), "the last fifty");
            var kept = s.Rows[0].Picture;
            s.On = false;
            Eq(true, s.Rows.Count == 0 && Disposed(kept), "switching the page off forgets everything");

            s = Store(now);
            Eq(false, s.Unread, "nothing to see");
            s.Add(Msg("Deniz", "a"), false); Eq(true, s.Unread, "new since the last look");
            s.Look(); Eq(false, s.Unread, "looked");
            now[0] += 5000; s.Add(Msg("Deniz", "b"), false); Eq(true, s.Unread, "a newer one");
            s.Remove(s.Rows[0]); Eq(false, s.Unread, "gone again");
            s.Pictures = t => { throw new IOException(); };
            s.Add(Msg("Ada", "a"), false);
            Eq(true, s.Rows[0].Toast.Title == "Ada" && s.Rows[0].Picture == null, "a picture that cannot be read does no harm");
            s.Clear();
        }

        static void RecentAges()
        {
            string lang = Lang.Code;
            try
            {
                Lang.Use("tr");
                var now = new long[] { 10L * 86400000 };
                var s = Store(now);
                s.Add(Msg("Deniz", "a"), false);
                var e = s.Rows[0];
                Func<long, string> after = ms => { now[0] = 10L * 86400000 + ms; return s.Age(e); };
                Eq("\u015Fimdi|\u015Fimdi|1 dk|5 dk|59 dk|1 sa|23 sa|1 g|3 g", string.Join("|", new long[] { 0, 59999, 60000, 330000, 3599999, 3600000, 86399999, 86400000, 3L * 86400000 }.Select(after)), "short ages");
                var late = Msg("Mert", "b"); late.AgeSeconds = 600;
                now[0] = 10L * 86400000; s.Add(late, false);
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
        }

        static void RecentPage()
        {
            var info = IslandPanels.Find("notifications");
            Eq("media notifications discord", string.Join(" ", IslandPanels.All.Take(3).Select(p => p.Key)), "the page comes after media");
            Eq(true, info.OnByDefault && new Settings().PageOn(info), "and is on");

            string lang = Lang.Code;
            try
            {
                Lang.Use("en");
                var now = new long[] { 1000000 };
                var s = Store(now);
                var page = new RecentPanel(s);
                var host = new Island1 { Settings = new Settings() };
                page.Host = host;
                int changed = 0; page.Changed += () => changed++;
                Func<PanelLayout> build = () => { var l = new PanelLayout(1f, false); page.Build(l); return l; };

                page.Start();
                var empty = build();
                Eq(true, empty.Items.Count == 1 && empty.Items[0].Quiet, "empty: only a text");

                for (int i = 0; i < 8; i++) { now[0] += 4000; s.Add(Msg("P" + i, "m" + i), false); }
                page.IsOpen = true; page.Opened();
                Eq(false, s.Unread, "opening the page is a look");
                now[0] += 4000; s.Add(Msg("P8", "m8"), false);
                Eq("1 False", changed + " " + s.Unread, "one that arrives while it is open is shown and seen");
                Eq(true, page.TickMs >= 5000, "ages move while it is open");

                var lay = build();
                Eq(5, lay.Items.Count(i => i.Id == RecentPanel.RowId), "five rows at a time");
                Eq(5, lay.Items.Count(i => i.Id == RecentPanel.DropId), "each can be removed");
                Eq(true, lay.Find(RecentPanel.ClearId) != null, "and all of them");
                var short_ = new PanelLayout(1f, false) { MostHeight = 130 }; page.Build(short_);
                Eq(2, short_.Items.Count(i => i.Id == RecentPanel.RowId), "a low screen takes fewer");
                Eq("True 4", page.Wheel(null, 9) + " " + build().Items.First(i => i.Id == RecentPanel.RowId).Index, "the wheel scrolls to the end");
                Eq(false, page.Wheel(null, 1), "not further");
                page.Wheel(null, -9);

                var opened = new List<Toast>(); s.Open = opened.Add;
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
                now[0] += 4000; s.Add(Msg("Deniz", "see you\nat eight"), false);
                string head, line;
                page.SettingsChanged(new Settings { Content = CardContent.Message });
                page.Words(s.Rows[0], out head, out line); Eq("Deniz|see you at eight", head + "|" + line, "who and the message, on one line");
                page.SettingsChanged(new Settings { Content = CardContent.Sender });
                page.Words(s.Rows[0], out head, out line); Eq("Deniz|" + Lang.T("card.message1"), head + "|" + line, "who only");
                page.SettingsChanged(new Settings { Content = CardContent.AppOnly });
                page.Words(s.Rows[0], out head, out line); Eq("WhatsApp|" + Lang.T("card.new"), head + "|" + line, "app only");
                page.SettingsChanged(new Settings { Content = CardContent.Message });
                s.Add(Msg("Secret", "text"), true);
                page.Words(s.Rows[0], out head, out line); Eq("WhatsApp|" + Lang.T("card.new"), head + "|" + line, "no names where capture cannot be blocked");
                now[0] += 4000; s.Add(Msg("Long", string.Concat(Enumerable.Repeat("\U0001F600", 400))), false);
                page.Words(s.Rows[0], out head, out line);
                Eq(true, line.Length <= 401 && !char.IsHighSurrogate(line[line.Length - 2]) && line.EndsWith("\u2026"), "a very long text is cut between emoji");

                page.IsOpen = false; page.Closed();
                int was = changed; now[0] += 4000; s.Add(Msg("Deniz", "later"), false);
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
                            using (var f = new IslandForm(new Settings { Island = IslandMode.Compact }, x => x(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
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
