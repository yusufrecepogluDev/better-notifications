using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace BetterNotifications
{
    /// <summary>The page "time" and its counting. The world is made up, the files are in a temporary folder.</summary>
    static partial class Tests
    {
        static void ScreenTimeTests()
        {
            Step("time counting", TimeCounting); Step("time idle", TimeIdle); Step("time days", TimeDays); Step("time clock", TimeClock);
            Step("time file", TimeFile); Step("time damaged", TimeDamaged); Step("time held", TimeHeld); Step("time off", TimeOff);
            Step("time page", TimePage); Step("time table", TimeTable); Step("time wrong clock", TimeWrongClock); Step("time restarts", TimeRestarts); Step("time world", TimeWorld);
            Step("time fits", () => PageFits(() => new ScreenTimePanel(), "far too long", "uzun ad", "طويل"));
        }

        sealed class FakeScreen : IScreenWorld
        {
            public long Ms = 5000000, Slept, LastInput = 5000000;
            public DateTime Clock = new DateTime(2030, 3, 14, 12, 0, 0);
            public bool Busy = true, Film, Listening;       // Busy: somebody moves the mouse all the time
            public ScreenApp App;
            Action front, due;
            Action<bool> locked, asleep;
            public long DueAt = -1;
            public int Wakes, Fronts;

            public long Now { get { return Ms; } }
            public long Up { get { return Ms + Slept; } }
            public DateTime Local { get { return Clock; } }
            public long Quiet { get { return Busy ? 0 : Ms + Slept - LastInput; } }
            public bool Playing { get { return Film; } }
            public ScreenApp Front() { Fronts++; return App; }
            public void Listen(Action f, Action<bool> l, Action<bool> a) { front = f; locked = l; asleep = a; Listening = true; }
            public void Unlisten() { Listening = false; }
            public void Later(long ms, Action what) { DueAt = ms < 0 ? -1 : Ms + ms; due = what; }
            public void Run(Action what) { what(); }

            /// <summary>Time passes, awake, and the timer rings when it is due.</summary>
            public void Pass(double minutes)
            {
                long end = Ms + (long)(minutes * 60000);
                while (DueAt >= 0 && DueAt <= end) { Move(Math.Max(0, DueAt - Ms)); DueAt = -1; Wakes++; due(); }
                Move(end - Ms);
            }
            void Move(long ms) { Ms += ms; Clock = Clock.AddMilliseconds(ms); if (Busy) LastInput = Ms + Slept; }
            public void Sleep(double hours) { Slept += (long)(hours * 3600000); Clock = Clock.AddHours(hours); }
            public void Turn(string app) { App = app == null ? null : new ScreenApp { Id = app + ".exe|" + app, Name = app }; if (Listening) front(); }
            public void Lock(bool v) { locked(v); }
            public void Suspend(bool v) { asleep(v); }
        }

        static string Told(ScreenTime t, bool week = false)
        {
            var v = t.Read();
            return string.Join(" ", (week ? v.WeekApps : v.TodayApps).Select(r => r.App.Name + ":" + Math.Round(r.Ms / 60000.0, 1).ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray());
        }

        static ScreenTime Counter(string dir, FakeScreen w) { return new ScreenTime(dir, w, a => a(), m => { }); }

        static void TimeCounting()
        {
            WithFolder(dir =>
            {
                var w = new FakeScreen();
                using (var t = Counter(dir, w))
                {
                    w.Turn("game");
                    t.Switch(true);
                    w.Pass(10); w.Turn("browser"); w.Pass(4); w.Turn(null); w.Pass(30); w.Turn("game"); w.Pass(1);
                    Eq("game:11 browser:4", Told(t), "each app for as long as it was in front, the desktop for none");
                    int fronts = w.Fronts;
                    w.Pass(60);
                    Eq(true, w.Fronts - fronts <= 21, "looked at every three minutes at most, not polled: " + (w.Fronts - fronts));
                    w.Lock(true);
                    Eq(-1L, w.DueAt, "locked: no timer");
                    w.Pass(45); w.Lock(false); w.Pass(1);
                    Eq("game:72 browser:4", Told(t), "locked time does not count");
                    w.Suspend(true); w.Sleep(3); w.Suspend(false); w.Pass(1);
                    Eq("game:73 browser:4", Told(t), "nor does sleep");
                    w.Sleep(2); w.Pass(1);
                    Eq("game:74 browser:4", Told(t), "even if Windows does not tell");
                    w.Suspend(true); w.Lock(true); w.Suspend(false); w.Pass(10); w.Lock(false); w.Pass(1);
                    Eq("game:75 browser:4", Told(t), "awake but still locked");
                }
            });
        }

        static void TimeIdle()
        {
            WithFolder(dir =>
            {
                var w = new FakeScreen();
                using (var t = Counter(dir, w))
                {
                    w.Turn("notes"); t.Switch(true);
                    w.Pass(10);
                    w.Busy = false;
                    w.Pass(4.9);
                    Eq("notes:14.9", Told(t), "reading without a touch still counts");
                    w.Pass(55);
                    Eq("notes:15", Told(t), "until five minutes are over");
                    w.Turn("mail"); w.Pass(20);
                    Eq("notes:15", Told(t), "a window that comes up by itself is nobody's");
                    w.Busy = true; w.Pass(2);
                    Eq(true, Math.Abs(t.Read().TodayApps.First(r => r.App.Name == "mail").Ms - 120000) <= ScreenTime.AwayLook, "back: counted again, " + Told(t));

                    w.Turn("film"); w.Pass(1); w.Busy = false; w.Film = true;
                    w.Pass(90);
                    Eq(91.0, Math.Round(t.Read().TodayApps.First(r => r.App.Name == "film").Ms / 60000.0), "a film in full screen counts without a touch");
                    w.Film = false; w.Pass(60);
                    double film = t.Read().TodayApps.First(r => r.App.Name == "film").Ms / 60000.0;
                    Eq(true, film >= 90.9 && film <= 92.1, "over: it stops, " + film);
                }
            });
        }

        static void TimeDays()
        {
            WithFolder(dir =>
            {
                var w = new FakeScreen { Clock = new DateTime(2030, 3, 13, 23, 50, 0) };
                using (var t = Counter(dir, w))
                {
                    w.Turn("game"); t.Switch(true);
                    w.Pass(25);
                    var v = t.Read();
                    Eq("10 15", Math.Round(v.Days[5] / 60000.0) + " " + Math.Round(v.Days[6] / 60000.0), "divided at midnight");
                    Eq("game:15|game:25", Told(t) + "|" + Told(t, true), "today and the week");
                    Eq(new DateTime(2030, 3, 14), v.Today, "the day of the view");
                    // Forty nights, each slept through
                    for (int i = 0; i < 40; i++) { w.Pass(60); w.Suspend(true); w.Sleep(23); w.Suspend(false); }
                    w.Pass(1);
                    Eq(6, t.Read().Days.Take(6).Count(d => d == 3600000), "a week of an hour a day");
                    t.Flush();
                }
                var again = new FakeScreen { Clock = w.Clock };
                using (var t = Counter(dir, again))
                {
                    t.Switch(true);
                    Eq(6, t.Read().Days.Take(6).Count(d => d == 3600000), "read back");
                    Eq(true, StoredDays(dir).Length <= ScreenTime.KeepDays, "older than thirty days: gone, " + StoredDays(dir).Length + " left");
                }
            });
        }

        static string Plain(string dir)
        {
            return Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(dir, ScreenTime.FileName)), Encoding.UTF8.GetBytes("BetterNotifications ScreenTime 1"), System.Security.Cryptography.DataProtectionScope.CurrentUser));
        }
        static string[] StoredDays(string dir) { return ((Dictionary<string, object>)Json.At(Json.Parse(Plain(dir)), "days")).Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray(); }

        static void TimeClock()
        {
            WithFolder(dir =>
            {
                var w = new FakeScreen();
                using (var t = Counter(dir, w))
                {
                    w.Turn("game"); t.Switch(true); w.Pass(30);
                    w.Clock = w.Clock.AddHours(5); w.Pass(10);
                    Eq("game:40", Told(t), "the clock set forward: not a minute more");
                    w.Clock = w.Clock.AddHours(-9); w.Pass(10);
                    Eq("game:50", Told(t), "and back: not one less");
                    w.Clock = new DateTime(2095, 1, 1, 8, 0, 0); w.Pass(5);
                    t.Read();
                    w.Clock = new DateTime(2030, 3, 14, 14, 0, 0); w.Pass(5);
                    Eq(true, t.Read().TodayApps.Single().Ms >= 55 * 60000, "a wrong year for a moment deletes nothing: " + Told(t));
                }
            });
        }

        static void TimeFile()
        {
            WithFolder(dir =>
            {
                string file = Path.Combine(dir, ScreenTime.FileName);
                var w = new FakeScreen();
                using (var t = Counter(dir, w))
                {
                    w.App = new ScreenApp { Id = "game.exe|game", Name = "game", Path = @"C:\Users\made-up\game.exe" };
                    t.Switch(true);
                    w.Pass(1); w.Turn("browser"); w.Pass(1);
                    Eq(false, File.Exists(file), "not written at every change");
                    t.Flush();
                    Eq(true, File.Exists(file), "written at the end of the session");
                }
                Eq(false, Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains("game"), "nothing can be read in it");
                string plain = Plain(dir);
                Eq(true, plain.Contains("game.exe|game") && !plain.Contains("made-up") && !plain.Contains("Users"), "names and lengths, no folders");
                var again = new FakeScreen { Clock = w.Clock };
                using (var t = Counter(dir, again))
                {
                    int told = 0; t.Changed += () => told++;
                    again.Turn("game"); t.Switch(true); again.Pass(2);
                    Eq("game:3 browser:1", Told(t), "goes on where it was");
                    File.WriteAllText(file + ".broken-1", "x"); File.WriteAllText(file + ".tmp", "x"); File.WriteAllText(Path.Combine(dir, "other.dat"), "x");
                    t.Forget(); t.Flush();
                    Eq("other.dat", string.Join(" ", Directory.GetFiles(dir).Select(Path.GetFileName).ToArray()), "deleted, with what was set aside, and nothing else");
                    Eq(true, Told(t) == "" && told > 0 && !t.NotDeleted, "and forgotten");
                    again.Pass(1);
                    Eq("game:1", Told(t), "counting goes on from nothing");
                }
            });
        }

        static void TimeDamaged()
        {
            foreach (var bytes in new[] { new byte[0], Encoding.UTF8.GetBytes("not ours"), System.Security.Cryptography.ProtectedData.Protect(Encoding.UTF8.GetBytes("{\"version\":1,\"apps\":{},\"days\":{\"2030-03-14\":{\"x\":5}}}"), Encoding.UTF8.GetBytes("BetterNotifications ScreenTime 1"), System.Security.Cryptography.DataProtectionScope.CurrentUser) })
                WithFolder(dir =>
                {
                    string file = Path.Combine(dir, ScreenTime.FileName);
                    File.WriteAllBytes(file, bytes);
                    var w = new FakeScreen();
                    using (var t = Counter(dir, w)) { w.Turn("game"); t.Switch(true); w.Pass(4); }
                    var aside = Directory.GetFiles(dir, "*.broken-*");
                    Eq(true, aside.Length == 1 && File.ReadAllBytes(aside[0]).SequenceEqual(bytes), "a damaged file is set aside as it is, " + bytes.Length);
                    Eq(true, Plain(dir).Contains("game"), "and a new one begun");
                    File.SetLastWriteTime(aside[0], w.Clock.AddDays(-31));
                    var f = new FakeScreen();
                    using (var t = Counter(dir, f)) { t.Switch(false); f.Pass(2 * 24 * 60); }
                    Eq(0, Directory.GetFiles(dir, "*.broken-*").Length, "it goes after thirty days as well");
                });
        }

        static void TimeHeld()
        {
            WithFolder(dir =>
            {
                string file = Path.Combine(dir, ScreenTime.FileName);
                var w = new FakeScreen();
                using (var t = Counter(dir, w)) { w.Turn("game"); t.Switch(true); w.Pass(10); }
                var again = new FakeScreen { Clock = w.Clock };
                using (var t = Counter(dir, again))
                {
                    using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        again.Turn("game"); t.Switch(true); again.Pass(4);
                        Eq(true, t.Loading, "held by another program: still being read");
                    }
                    again.Pass(1);
                    Eq("False game:15", t.Loading + " " + Told(t), "read later and added up, nothing lost");
                    using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        t.Forget(); t.Flush();
                        Eq(true, t.NotDeleted, "in use: says that it is not deleted yet");
                    }
                    t.Flush();
                    Eq(true, !t.NotDeleted && !File.Exists(file), "deleted once it is free");
                }
            });
        }

        static void TimeOff()
        {
            WithFolder(dir =>
            {
                string file = Path.Combine(dir, ScreenTime.FileName);
                var w = new FakeScreen();
                using (var t = Counter(dir, w))
                {
                    w.Turn("game");
                    t.Switch(false); w.Pass(30); t.Read();
                    Eq(true, !w.Listening && w.DueAt < 0 && w.Fronts == 0 && !File.Exists(file), "off: nothing is listened to, looked at or written");
                    t.Switch(true); w.Pass(5); t.Switch(false);
                    Eq(true, !w.Listening && w.DueAt - w.Ms >= 12 * 3600000, "switched off again: only a look once a day, for the days that get old");
                    w.Pass(60); t.Switch(true); w.Pass(1);
                    Eq("game:6", Told(t), "the time between is nobody's");
                }
                // It stays off for weeks, asleep every night
                var late = new FakeScreen { Clock = w.Clock };
                using (var t = Counter(dir, late))
                {
                    t.Switch(false);
                    for (int i = 0; i < 28; i++) { late.Pass(16 * 60); late.Sleep(8); }
                    t.Flush();
                    Eq(true, File.Exists(file), "kept for its thirty days");
                    int wakes = late.Wakes;
                    for (int i = 0; i < 8; i++) { late.Pass(16 * 60); late.Sleep(8); }
                    t.Flush();
                    Eq(false, File.Exists(file), "old days go even while it is off");
                    Eq(true, late.Wakes - wakes <= 9 && late.Fronts == 0, "looked at once a day, " + (late.Wakes - wakes));
                    late.Pass(3 * 24 * 60);
                    Eq(-1L, late.DueAt, "nothing left: no timer");
                }
            });
        }

        static void TimePage()
        {
            string lang = Lang.Code;
            Lang.Use("en");
            try
            {
                WithFolder(dir =>
                {
                    var w = new FakeScreen();
                    using (var t = Counter(dir, w))
                    {
                        long ms = 100000;
                        var host = new Island1 { Settings = new Settings(), CaptureProtected = true };
                        var page = new ScreenTimePanel(t) { Host = host, Uptime = () => ms };
                        page.Start(); page.SettingsChanged(host.Settings);
                        PanelLayout l = null;
                        Action lay = () => { l = new PanelLayout(1f, false); page.Build(l); };
                        t.Switch(true);
                        Action<int> hit = id => { var it = l.Find(id); page.Press(it); page.Click(it); };
                        page.IsOpen = true; page.Opened(); lay();
                        Eq(true, l.Find(ScreenTimePanel.EmptyId) != null && l.Find(ScreenTimePanel.DeleteId) == null, "nothing yet, nothing to delete");
                        w.Turn("game"); w.Pass(3); w.Turn("mail"); w.Pass(1);
                        page.Tick(); lay();
                        Func<int> count = () => l.Items.Count(i => i.Id == ScreenTimePanel.RowId);
                        Eq(2, count(), "two apps");
                        page.MouseOver(true); lay();
                        var top = l.Find(ScreenTimePanel.RowId, 0).Tag;
                        w.Pass(10); page.Tick(); lay();
                        Eq(true, ReferenceEquals(top, l.Find(ScreenTimePanel.RowId, 0).Tag), "under the mouse the order stays");
                        page.MouseOver(false); lay();
                        Eq(false, ReferenceEquals(top, l.Find(ScreenTimePanel.RowId, 0).Tag), "and is made anew once it has left");
                        hit(ScreenTimePanel.WeekId); lay();
                        Eq(2, count(), "the week");
                        Draws(page, l);

                        for (int i = 0; i < 40; i++) { hit(ScreenTimePanel.DeleteId); ms += 200; page.Tick(); lay(); }
                        Eq(2, count(), "clicking on and on deletes nothing");
                        ms += 6000; page.Tick(); lay();
                        Eq(true, l.Find(ScreenTimePanel.SayId) == null, "the question goes by itself");
                        hit(ScreenTimePanel.DeleteId); lay();
                        Eq(true, l.Find(ScreenTimePanel.SayId) != null, "asked");
                        ms += 1000;
                        hit(ScreenTimePanel.DeleteId); lay();
                        Eq(true, count() == 0 && t.Read().Days.Sum() == 0, "the second click deletes");
                        page.SettingsChanged(new Settings { HideFromCapture = true }); host.CaptureProtected = false; lay();
                        Eq(true, l.Items.Count == 1 && l.Items[0].Id == ScreenTimePanel.HiddenId, "hidden from a capture that could see it");
                        page.IsOpen = false; page.Closed(); page.Dispose();
                    }
                });
                Eq("0 min|\u200E< 1 min|1 min|59 min|1 h|2 h 5 min", string.Join("|", new long[] { 0, 59999, 60000, 3599999, 3600000, 7500000 }.Select(ScreenTimePanel.Span).ToArray()), "lengths");
            }
            finally { Lang.Use(lang); }
        }

        /// <summary>"Delete all" with something between the two clicks.</summary>
        static void TimeTable()
        {
            var was = IslandPanel.DoubleClickTime;
            IslandPanel.DoubleClickTime = () => 500;
            try
            {
                WithFolder(dir =>
                {
                    foreach (string between in new[] { "nothing", "beside", "another key", "dragged off" })
                        foreach (int gap in Gaps)
                        {
                            var w = new FakeScreen();
                            using (var t = new ScreenTime(Path.Combine(dir, between + gap), w, a => { }, m => { }))
                            {
                                long ms = 100000;
                                w.Turn("game"); t.Switch(true); w.Pass(3);
                                var page = new ScreenTimePanel(t) { Host = new Island1 { Settings = new Settings(), CaptureProtected = true }, Uptime = () => ms };
                                page.IsOpen = true; page.Opened();
                                Func<int, Item> of = id => { var l = new PanelLayout(1f, false); page.Build(l); return l.Find(id); };
                                Action<int> hit = id => { var it = of(id); page.Press(it); page.Click(it); };
                                hit(ScreenTimePanel.DeleteId);
                                ms += gap - 10;
                                if (between == "beside") page.Press(null);
                                else if (between == "another key") hit(ScreenTimePanel.TodayId);
                                else if (between == "dragged off") page.Press(of(ScreenTimePanel.DeleteId));
                                ms += 10;
                                hit(ScreenTimePanel.DeleteId);
                                Eq(between == "nothing" && gap >= 500 ? "" : "game:3", Told(t), "delete all, " + between + " in between, " + gap + " ms");
                                page.IsOpen = false; page.Dispose();
                            }
                        }
                });
            }
            finally { IslandPanel.DoubleClickTime = was; }
        }

        static void TimeWrongClock()
        {
            WithFolder(dir =>
            {
                var w = new FakeScreen();
                using (var t = Counter(dir, w)) { w.Turn("game"); t.Switch(true); w.Pass(10); }
                string aside = Path.Combine(dir, ScreenTime.FileName + ".broken-1");
                File.WriteAllText(aside, "x"); File.SetLastWriteTime(aside, w.Clock);
                foreach (bool on in new[] { true, true, false })
                {
                    var ahead = new FakeScreen { Clock = w.Clock.AddYears(1) };
                    ahead.Turn("game");
                    using (var t = Counter(dir, ahead))
                    {
                        t.Switch(on); ahead.Pass(5); t.Read(); t.Flush();
                    }
                    Eq(true, Plain(dir).Contains("2030-03-14") && File.Exists(aside), "started with the clock a year ahead, " + on + ": nothing is lost");
                }
                using (var t = Counter(dir, new FakeScreen { Clock = w.Clock })) { t.Switch(true); Eq("game:10", Told(t), "and it is there once the clock is right"); }
                // The computer really was off for so long: gone at the first midnight that comes by itself
                var later = new FakeScreen { Clock = w.Clock.AddYears(2) };
                using (var t = Counter(dir, later)) { t.Switch(true); later.Pass(25 * 60); }
                Eq(false, File.Exists(Path.Combine(dir, ScreenTime.FileName)) && Plain(dir).Contains("2030-03-14"), "old days still go");
            });
        }

        /// <summary>A PC that is shut down every night: the thirty days are kept without any midnight.</summary>
        static void TimeRestarts()
        {
            var first = new DateTime(2030, 3, 14, 9, 0, 0);
            // One start on that day of the calendar; 14 hours, over before midnight
            Action<string, int, bool> start = (dir, day, on) =>
            {
                var f = new FakeScreen { Clock = first.AddDays(day) };
                f.Turn("day" + day);
                using (var t = Counter(dir, f)) { t.Switch(on); f.Pass(14 * 60); }
            };
            Func<string, bool> kept = dir => File.Exists(Path.Combine(dir, ScreenTime.FileName)) && Plain(dir).Contains("2030-03-14");
            Func<string, int> files = dir => Directory.GetFiles(dir).Length;

            WithFolder(dir =>
            {
                start(dir, 0, true);
                for (int i = 1; i <= 29; i++) start(dir, i, false);
                Eq(true, kept(dir), "off, started every day: kept for its thirty days");
                byte[] before = File.ReadAllBytes(Path.Combine(dir, ScreenTime.FileName));
                start(dir, 29, false);
                Eq(true, before.SequenceEqual(File.ReadAllBytes(Path.Combine(dir, ScreenTime.FileName))), "written once a day at the most");
                start(dir, 31, false);
                Eq(0, files(dir), "not started on the thirtieth: gone on the next, nothing left behind");
                start(dir, 32, false);
                Eq(0, files(dir), "and nothing comes back");
            });
            foreach (bool on in new[] { true, false })
                WithFolder(dir =>
                {
                    File.WriteAllText(Path.Combine(dir, ScreenTime.FileName), "damaged");
                    start(dir, 0, on);
                    Func<int> asides = () => Directory.GetFiles(dir, "*.broken-*").Length;
                    for (int i = 1; i <= 29; i++) if (i % 7 != 0) start(dir, i, on);
                    Eq(1, asides(), "a damaged file stays for thirty days, " + on);
                    start(dir, 31, on);
                    Eq(0, asides(), "and goes without any midnight, " + on);
                    if (!on) Eq(0, files(dir), "nothing else is left");
                });
            foreach (bool on in new[] { true, false })
                WithFolder(dir =>
                {
                    start(dir, 0, true); start(dir, 1, on);
                    start(dir, 366, on); start(dir, 366, on); start(dir, 366, on);
                    Eq(true, kept(dir), "three starts on one day a year ahead delete nothing, " + on);
                    start(dir, 2, on); start(dir, 3, on);
                    Eq(true, kept(dir), "nor do the right days after it");
                    start(dir, 366, on);
                    Eq(true, kept(dir), "nor one more wrong day later on");
                    start(dir, 4, on); start(dir, 33, on);
                    Eq(false, kept(dir), "and the thirty days are kept all the same");
                });
            foreach (bool on in new[] { true, false })
                WithFolder(dir =>
                {
                    start(dir, 0, true);
                    start(dir, 60, on);
                    Eq(true, kept(dir), "sixty days away: one start alone could be a wrong clock, " + on);
                    start(dir, 61, on);
                    Eq(false, kept(dir), "the second day agrees: gone");
                    if (!on) Eq(0, files(dir), "all of it");
                });
            // Without the date, as it was written before
            WithFolder(dir =>
            {
                string file = Path.Combine(dir, ScreenTime.FileName);
                Action write = () => File.WriteAllBytes(file, System.Security.Cryptography.ProtectedData.Protect(Encoding.UTF8.GetBytes("{\"version\":1,\"apps\":{\"a\":\"game\"},\"days\":{\"2030-03-14\":{\"a\":600000}}}"), Encoding.UTF8.GetBytes("BetterNotifications ScreenTime 1"), System.Security.Cryptography.DataProtectionScope.CurrentUser));
                write();
                var f = new FakeScreen { Clock = first };
                using (var t = Counter(dir, f)) { t.Switch(true); Eq("game:10", Told(t), "an older file is read"); }
                Eq(0, Directory.GetFiles(dir, "*.broken-*").Length, "and not taken for a damaged one");
                write();
                start(dir, 40, false);
                Eq(true, kept(dir), "an older file, one start much later: kept");
                start(dir, 41, false);
                Eq(0, files(dir), "and gone on the second");
            });
        }

        /// <summary>The real one, read only: nothing is listened to.</summary>
        static void TimeWorld()
        {
            var w = new WindowsScreen();
            long a = w.Now, up = w.Up;
            System.Threading.Thread.Sleep(60);
            Eq(true, w.Now - a >= 40 && w.Now - a < 5000 && w.Up >= up && w.Up >= w.Now - 1000 && w.Quiet >= 0, "its clocks run");
            bool plays = w.Playing;
            Eq(true, WindowsScreen.Aside(@"C:\Windows\SystemApps\x\SearchHost.exe", "") && WindowsScreen.Aside(@"C:\Windows\explorer.exe", "Progman") && WindowsScreen.Aside(System.Windows.Forms.Application.ExecutablePath, ""), "not screen time");
            Eq(false, WindowsScreen.Aside(@"C:\Windows\explorer.exe", "CabinetWClass"), "a folder window is");
            var order = new List<int>();
            using (var done = new System.Threading.ManualResetEvent(false))
            {
                for (int i = 0; i < 50; i++) { int n = i; w.Run(() => { order.Add(n); if (n == 10) throw new InvalidOperationException(); if (n == 49) done.Set(); }); }
                Eq(true, done.WaitOne(5000) && order.SequenceEqual(Enumerable.Range(0, 50)), "one after the other, and a failure stops nothing");
            }
        }
    }
}
