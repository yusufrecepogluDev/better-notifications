using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace BetterNotifications
{
    static partial class Tests
    {
        sealed class FakeAlarm : IAlarm
        {
            public DateTime UtcNow { get; set; }
            public TimeSpan Uptime { get; set; }
            public TimeSpan? Wait;
            public Action Ring;
            public event Action Jumped;
            public void Set(TimeSpan wait, Action ring) { Wait = wait; Ring = ring; }
            public void Stop() { Wait = null; Ring = null; }
            public void Jump() { if (Jumped != null) Jumped(); }
            public void Dispose() { }
            /// <summary>Time passes and the timer rings each time it was asked to.</summary>
            public void Pass(TimeSpan t)
            {
                while (Wait != null && Wait <= t)
                {
                    var w = Wait.Value; var r = Ring;
                    t -= w; UtcNow += w; Uptime += w; Wait = null;
                    r();
                }
                UtcNow += t; Uptime += t;
                if (Wait != null) Wait -= t;
            }
        }

        static void ReminderTests()
        {
            Phrases(); PhraseDays(); PhraseZones(); ReminderList(); TimerList(); Notes(); StoreFiles(); RealAlarm();
        }

        // Sunday 27 December 2026, 10:00
        static readonly DateTime Sunday = new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc);

        static string Say(string input, string lang = "en", DateTime? now = null, TimeZoneInfo zone = null)
        {
            var w = WhenText.Parse(input, now ?? Sunday, lang, zone ?? TimeZoneInfo.Utc);
            return w == null ? "-" : w.Text + " | " + w.Local.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        }

        static void Is(string input, string expected, string lang = "en", int hour = 10)
        {
            Eq(expected, Say(input, lang, Sunday.Date.AddHours(hour)), "\"" + input + "\" at " + hour + " (" + lang + ")");
        }

        static void Phrases()
        {
            foreach (var lang in new[] { "en", "tr", "de", "ja" })
            {
                Is("çay 10 dk sonra", "çay | 2026-12-27 10:10", lang);
                Is("tea in 5 min", "tea | 2026-12-27 10:05", lang);
            }
            Is("10 dakika sonra çay", "çay | 2026-12-27 10:10");
            Is("10 DAKİKA SONRA ÇAY", "ÇAY | 2026-12-27 10:10");
            Is("5dk sonra ara", "ara | 2026-12-27 10:05");
            Is("yarım saat sonra fırın", "fırın | 2026-12-27 10:30");
            Is("bir buçuk saat sonra", " | 2026-12-27 11:30");
            Is("1 saat 30 dakika sonra mola", "mola | 2026-12-27 11:30");
            Is("2 saat sonra ara", "ara | 2026-12-27 12:00");
            Is("5 dk'ya ara", "ara | 2026-12-27 10:05");
            Is("bir saate çık", "çık | 2026-12-27 11:00");
            Is("30 sn sonra x", "x | 2026-12-27 10:00");
            Is("3 gün sonra fatura", "fatura | 2026-12-30 10:00");
            Is("2 hafta sonra 9:00 kontrol", "kontrol | 2027-01-10 09:00");
            Is("call in 1h30m", "call | 2026-12-27 11:30");
            Is("in half an hour stretch", "stretch | 2026-12-27 10:30");
            Is("stretch 20 minutes from now", "stretch | 2026-12-27 10:20");
            Is("in an hour", " | 2026-12-27 11:00");
            Is("10 min", " | 2026-12-27 10:10");
            Is("in 2 days at 9am pay", "pay | 2026-12-29 09:00");

            Is("yarın 9:30 dişçi", "dişçi | 2026-12-28 09:30");
            Is("yarin 9.30 dişçi", "dişçi | 2026-12-28 09:30");
            Is("YARIN 9:30'da dişçi", "dişçi | 2026-12-28 09:30");
            Is("yarına 14:00 teslim", "teslim | 2026-12-28 14:00");
            Is("cuma 10:00 rapor", "rapor | 2027-01-01 10:00");
            Is("cumaya 10:00 rapor", "rapor | 2027-01-01 10:00");
            Is("cumartesi 10:00 maç", "maç | 2027-01-02 10:00");
            Is("pazartesi günü saat 9 toplantı", "toplantı | 2026-12-28 09:00");
            Is("Salı 11:00 x", "x | 2026-12-29 11:00");
            Is("SALI 11:00 x", "x | 2026-12-29 11:00");
            Is("akşam 8'de ara", "ara | 2026-12-27 20:00");
            Is("akşam 8de ara", "ara | 2026-12-27 20:00");
            Is("akşam 8’de ara", "ara | 2026-12-27 20:00");
            Is("bu akşam 8 maç", "maç | 2026-12-27 20:00");
            Is("yarın sabah 7'de koşu", "koşu | 2026-12-28 07:00");
            Is("12'de öğle yemeği", "öğle yemeği | 2026-12-27 12:00");
            Is("sabah 7 de kalk", "kalk | 2026-12-28 07:00");
            Is("march 5 9am dentist", "dentist | 2027-03-05 09:00");
            Is("may 2 people come at 5pm", "may 2 people come | 2026-12-27 17:00");
            Is("gece 12'de yat", "yat | 2026-12-28 00:00");
            Is("öğleden sonra 3'te çay", "çay | 2026-12-27 15:00");
            Is("saat 8 buçukta kahvaltı", "kahvaltı | 2026-12-27 20:30");
            Is("8'de ara", "ara | 2026-12-27 20:00");
            Is("8'de ara", "ara | 2026-12-27 08:00", "tr", 7);
            Is("8'de ara", "ara | 2026-12-28 08:00", "tr", 21);
            Is("yarın 3'te ara", "ara | 2026-12-28 15:00");
            Is("yarın 11'de ara", "ara | 2026-12-28 11:00");

            Is("call mum 6pm", "call mum | 2026-12-27 18:00");
            Is("call mum 6 p.m.", "call mum | 2026-12-27 18:00");
            Is("12am backup", "backup | 2026-12-28 00:00");
            Is("lunch 12:30pm", "lunch | 2026-12-27 12:30");
            Is("dentist tomorrow 9:30", "dentist | 2026-12-28 09:30");
            Is("report friday 10am", "report | 2027-01-01 10:00");
            Is("report fri 10am", "report | 2027-01-01 10:00");
            Is("gym on monday at 6", "gym | 2026-12-28 18:00");
            Is("gym on monday at 7", "gym | 2026-12-28 07:00");
            Is("14:30 meeting", "meeting | 2026-12-27 14:30");
            Is("meeting at 14:30", "meeting | 2026-12-27 14:30");
            Is("9:00 standup", "standup | 2026-12-28 09:00");
            Is("tonight at 8 film", "film | 2026-12-27 20:00");
            Is("film 8 tonight", "film | 2026-12-27 20:00");
            Is("tomorrow evening at 7 dinner", "dinner | 2026-12-28 19:00");
            Is("eat at noon", "eat | 2026-12-27 12:00");
            Is("14.30 toplantı", "toplantı | 2026-12-27 14:30");
            Is("25.12 09:00 x", "x | 2027-12-25 09:00");
            Is("31.12 23:59 kutla", "kutla | 2026-12-31 23:59");
            Is("5 ocak 10:00 vergi", "vergi | 2027-01-05 10:00");
            Is("january 5th 10am tax", "tax | 2027-01-05 10:00");
            Is("12/31 8pm party", "party | 2026-12-31 20:00");
            Is("05.03.2028 12:00 x", "x | 2028-03-05 12:00");
            Is("29.02 10:00 x", "x | 2028-02-29 10:00");
            Is("call mum, 6pm!", "call mum! | 2026-12-27 18:00");
            Is("line one\nline two 6pm", "line one\nline two | 2026-12-27 18:00");
            Is("🎮 maç 21:00 🏆", "🎮 maç 🏆 | 2026-12-27 21:00");

            // numbers that are not times
            foreach (var no in new[] { "buy 3 apples", "3 elma al", "call 911", "version 2.5", "pay 19.99 tl", "9.50 lira", "1/2 kg un", "24/7 support", "room 1205",
                "30 min walk", "8 de ben", "2024'te ne oldu", "at 25 things", "99:99 x", "31.02 x", "I am 5", "sat down", "the sun", "yarın süt al", "cuma", "tomorrow", "", "   ", "akşam yemeği al" })
                Is(no, "-");

            Is("Treffen um 14 Uhr", "Treffen | 2026-12-27 14:00", "de");
            Is("in 10 Minuten Tee", "Tee | 2026-12-27 10:10", "de");
            Is("um 14:30 Uhr Arzt", "Arzt | 2026-12-27 14:30", "de");
            Is("thé dans 2 h", "thé | 2026-12-27 12:00", "fr");
            Is("thé dans 1h30", "thé | 2026-12-27 11:30", "fr");
            Is("thé dans 2 heures", "thé | 2026-12-27 12:00", "fr");
            Is("réunion à 14h30", "réunion | 2026-12-27 14:30", "fr");
            Is("té en 5 min", "té | 2026-12-27 10:05", "es");
            Is("cena a las 21:00", "cena | 2026-12-27 21:00", "es");
            Is("tè tra 10 minuti", "tè | 2026-12-27 10:10", "it");
            Is("cena alle 20", "cena | 2026-12-27 20:00", "it");
            Is("chá daqui a 10 min", "chá | 2026-12-27 10:10", "pt");
            Is("чай через 10 мин", "чай | 2026-12-27 10:10", "ru");
            Is("встреча в 15:00", "встреча | 2026-12-27 15:00", "ru");
            Is("teh 10 menit lagi", "teh | 2026-12-27 10:10", "id");
            Is("rapat jam 14", "rapat | 2026-12-27 14:00", "id");
            Is("trà 10 phút nữa", "trà | 2026-12-27 10:10", "vi");
            Is("10分後にお茶", "お茶 | 2026-12-27 10:10", "ja");
            Is("14時30分に会議", "会議 | 2026-12-27 14:30", "ja");
            Is("１４：３０ 会議", "会議 | 2026-12-27 14:30", "ja");
            Is("10分钟后喝茶", "喝茶 | 2026-12-27 10:10", "zh");
            Is("15点开会", "开会 | 2026-12-27 15:00", "zh");
            Is("10분 후 차", "차 | 2026-12-27 10:10", "ko");
            Is("3시 회의", "회의 | 2026-12-28 03:00", "ko");
            Is("10 मिनट बाद चाय", "चाय | 2026-12-27 10:10", "hi");
            Is("شاي بعد 10 دقائق", "شاي | 2026-12-27 10:10", "ar");
            foreach (var lang in new[] { "ar", "de", "es", "fr", "hi", "id", "it", "ja", "ko", "pt", "ru", "vi", "zh" }) Is("x 18:45", "x | 2026-12-27 18:45", lang);

            // whatever is typed, nothing throws
            var rnd = new Random(1);
            var bits = new[] { "10", "dk", "sonra", "in", " ", ":", ".", "'de", "pm", "yarın", "cuma", "/", "99999", "İ", "\ud800", "時", "h", "\n", "0", "at", "saat", "i\u0307", "ocak" };
            var langs = new[] { "en", "tr", "de", "es", "fr", "ja", "ko", "zh", "vi", "ru" };
            int broken = 0;
            for (int i = 0; i < 3000; i++)
            {
                var s = string.Concat(Enumerable.Range(0, rnd.Next(1, 9)).Select(_ => bits[rnd.Next(bits.Length)]));
                try { WhenText.ParseDay(s, Sunday, langs[i % langs.Length], TimeZoneInfo.Utc); }
                catch (Exception e) { if (broken++ == 0) Console.WriteLine(e.GetType().Name + " for " + s); }
            }
            Eq(0, broken, "random input");
        }

        static void PhraseDays()
        {
            Func<string, string> day = s => { var w = WhenText.ParseDay(s, Sunday, "tr", TimeZoneInfo.Utc); return w == null ? "-" : w.Text + " | " + w.Local.ToString("MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture); };
            Eq("süt al | 12-28 00:00", day("yarın süt al"), "to-do day");
            Eq("süt al | 12-29 00:00", day("öbür gün süt al"), "day after tomorrow");
            Eq("report | 01-01 00:00", day("report friday"), "weekday alone");
            Eq("-", day("pazar alışverişi"), "the market, not Sunday");
            Eq("-", day("pazara git"), "to the market");
            Eq("temizlik | 12-27 00:00", day("temizlik pazar"), "today's weekday without a time is today");
            Eq("rapor | 01-01 00:00", day("haftaya cuma rapor"), "Friday of next week, from a Sunday");
            Eq("x | 01-03 00:00", day("haftaya x"), "a week on");
            Eq("x | 12-27 00:00", day("x bugün"), "today");
            Eq("-", day("süt al"), "no day");
            // on a Friday: today only while the time is ahead
            var friday = new DateTime(2027, 1, 1, 10, 0, 0, DateTimeKind.Utc);
            Eq("x | 2027-01-01 11:00", Say("cuma 11:00 x", "tr", friday), "weekday, still ahead");
            Eq("x | 2027-01-08 09:00", Say("cuma 9:00 x", "tr", friday), "weekday, passed");
            Eq("x | 2027-01-08 09:00", Say("haftaya cuma 9:00 x", "tr", friday), "next week's Friday");
            Eq("x | 2027-01-02 09:00", Say("bugün 9:00 x", "tr", friday), "today but passed");
        }

        static void PhraseZones()
        {
            // a zone of our own, so the machine's does not matter: +1, +2 from the last Sunday of March to that of October
            var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2000, 1, 1), new DateTime(2100, 12, 31), TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday));
            var zone = TimeZoneInfo.CreateCustomTimeZone("t", TimeSpan.FromHours(1), "t", "t", "s", new[] { rule });
            Func<string, DateTime, DateTime> utc = (s, now) => WhenText.Parse(s, now, "en", zone).Utc;
            var spring = new DateTime(2027, 3, 27, 12, 0, 0, DateTimeKind.Utc);       // the night of 28 March skips 02:00
            Eq(new DateTime(2027, 3, 28, 7, 0, 0), utc("tomorrow 9:00", spring), "across spring the clock time holds");
            Eq(new DateTime(2027, 3, 28, 1, 30, 0), utc("tomorrow 2:30", spring), "a skipped hour moves on");
            Eq(spring.AddHours(24), utc("in 24 hours", spring), "hours are real hours");
            Eq("x | 2027-03-28 13:00", Say("in 1 day x", "en", spring, zone), "days are calendar days");
            var autumn = new DateTime(2027, 10, 30, 23, 0, 0, DateTimeKind.Utc);      // 31 October 01:00 local, 02:00-03:00 runs twice
            Eq(new DateTime(2027, 10, 31, 0, 30, 0), utc("2:30", autumn), "first of the two");
            Eq(new DateTime(2027, 10, 31, 1, 30, 0), utc("2:30", new DateTime(2027, 10, 31, 0, 45, 0, DateTimeKind.Utc)), "second is still ahead");
        }

        static string TempFolder() { var d = Path.Combine(Path.GetTempPath(), "bn-reminders-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }
        static string Names(IEnumerable<Ring> r) { return string.Join(",", r.Select(x => x.Text + (x.Missed ? "(missed)" : "") + (x.IsTimer ? "(timer)" : ""))); }

        static void ReminderList()
        {
            var dir = TempFolder();
            var alarm = new FakeAlarm { UtcNow = Sunday, Uptime = TimeSpan.FromHours(5) };
            var rang = new List<string>();
            using (var rs = new Reminders(dir, alarm))
            {
                rs.Due += r => rang.Add(Names(r));
                rs.Start();
                Eq(null, alarm.Wait, "no timer with nothing to wait for");
                var late = rs.Add("late", Sunday.AddDays(40));
                Eq(Reminders.LongestWait, alarm.Wait, "long waits are cut up");
                var tea = rs.Add("tea\nand \"cake\" /Date(1)/ \u0001 ü 🎮", Sunday.AddMinutes(3));
                Eq(TimeSpan.FromMinutes(3), alarm.Wait, "timer set to the nearest");
                Eq(2, rs.All.Count, "listed");
                Eq(tea.Id, rs.All[0].Id, "soonest first");
                alarm.Pass(TimeSpan.FromMinutes(3));
                Eq(1, rang.Count, "rang once");
                Eq(tea.Text, rang[0], "with its text");
                alarm.Pass(TimeSpan.FromHours(1));
                Eq(1, rang.Count, "and not again");
                Eq(true, rs.Snooze(tea.Id, 5), "snooze");
                Eq(false, rs.Snooze("nothing", 5), "snooze unknown");
                Eq(false, rs.Snooze(tea.Id, 0), "snooze by nothing");
                alarm.Pass(TimeSpan.FromMinutes(5));
                Eq(2, rang.Count, "rang after the snooze");
                rs.SetDone(tea.Id, true);
                rs.ClearDone();
                Eq(1, rs.All.Count, "done ones cleared");

                // the clock jumps forward: seen at once, not at the next ring
                var soon = rs.Add("soon", alarm.UtcNow.AddHours(2));
                alarm.UtcNow = alarm.UtcNow.AddHours(3);
                alarm.Jump();
                Eq("soon", rang.Last(), "clock set forward");
                rs.Add("back", alarm.UtcNow.AddMinutes(5));
                alarm.UtcNow = alarm.UtcNow.AddHours(-1);
                alarm.Jump();
                Eq(3, rang.Count, "clock set back rings nothing");
                Eq(true, rs.Remove(soon.Id), "removed");
                var off = rs.Add("ticked", alarm.UtcNow.AddMinutes(1));
                rs.SetDone(off.Id, true);
                rs.Edit(late.Id, "later", Sunday.AddDays(41));
            }
            Eq(null, alarm.Wait, "no timer after dispose");

            alarm.UtcNow = Sunday.AddDays(3);
            alarm.Uptime = TimeSpan.FromMinutes(1);
            rang.Clear();
            using (var rs = new Reminders(dir, alarm))
            {
                rs.Due += r => rang.Add(Names(r));
                Eq(3, rs.All.Count, "loaded");
                Eq(0, rang.Count, "quiet before start");
                rs.Start();
                Eq("back(missed)", string.Join(";", rang), "missed while off, ticked ones left out");
                Eq("later", rs.All.Last().Text, "edit kept");
            }
            rang.Clear();
            using (var rs = new Reminders(dir, alarm)) { rs.Due += r => rang.Add(Names(r)); rs.Start(); }
            Eq(0, rang.Count, "missed is reported once");
            Directory.Delete(dir, true);
        }

        static void TimerList()
        {
            var dir = TempFolder();
            var alarm = new FakeAlarm { UtcNow = Sunday, Uptime = TimeSpan.FromHours(5) };
            var rang = new List<string>();
            using (var rs = new Reminders(dir, alarm))
            {
                rs.Due += r => rang.Add(Names(r));
                rs.Start();
                Eq(null, rs.StartTimer(TimeSpan.Zero), "no empty timer");
                var a = rs.StartTimer(TimeSpan.FromMinutes(5), "egg");
                alarm.Pass(TimeSpan.FromMinutes(2));
                Eq(true, rs.Pause(a.Id), "pause");
                Eq(false, rs.Pause(a.Id), "pause twice");
                Eq(null, alarm.Wait, "a paused timer needs none");
                alarm.Pass(TimeSpan.FromHours(1));
                Eq(TimeSpan.FromMinutes(3), rs.Left(rs.Timers[0]), "held while paused");
                Eq(true, rs.Resume(a.Id), "resume");
                alarm.UtcNow = alarm.UtcNow.AddHours(-2);      // setting the clock does not touch a countdown
                alarm.Jump();
                Eq(TimeSpan.FromMinutes(3), rs.Left(rs.Timers[0]), "clock change");
                alarm.Pass(TimeSpan.FromMinutes(3));
                Eq("egg(timer)", string.Join(";", rang), "timer rang");
                Eq(0, rs.Timers.Count, "and is gone");
                Eq(true, rs.Snooze(a.Id, 1), "snooze a timer");
                alarm.Pass(TimeSpan.FromMinutes(1));
                Eq(2, rang.Count, "rang again");
                var b = rs.StartTimer(TimeSpan.FromMinutes(1), "gone");
                Eq(true, rs.Cancel(b.Id), "cancel");
                Eq(null, alarm.Wait, "cancelled");
                rs.StartTimer(TimeSpan.FromMinutes(30), "long");
                var p = rs.StartTimer(TimeSpan.FromMinutes(10), "held");
                rs.Pause(p.Id);
                rs.StartTimer(TimeSpan.FromMinutes(1), "short");
            }
            rang.Clear();
            alarm.UtcNow = alarm.UtcNow.AddMinutes(10);
            alarm.Uptime = TimeSpan.Zero;                       // the PC was restarted
            using (var rs = new Reminders(dir, alarm))
            {
                rs.Due += r => rang.Add(Names(r));
                rs.Start();
                Eq("short(missed)(timer)", string.Join(";", rang), "ran out while off");
                Eq("long:20,held:10", string.Join(",", rs.Timers.Select(t => t.Text + ":" + Math.Round(rs.Left(t).TotalMinutes))), "the others carry on");
            }
            Directory.Delete(dir, true);
        }

        static void Notes()
        {
            var dir = TempFolder();
            using (var n = new NoteStore(dir))
            {
                Eq("", n.Note, "empty at first");
                n.Note = "a\r\nb\t\"c\" \\ \u0000 ş 🎮 </x> {\"note\":1}";
                var a = n.Add("yarın süt al", Sunday, "tr", TimeZoneInfo.Utc);
                Eq("süt al", a.Text, "day cut from the text");
                Eq(new DateTime(2026, 12, 28), a.Day, "day kept");
                var b = n.Add("two\nlines", Sunday, "en", TimeZoneInfo.Utc);
                Eq(null, b.Day, "no day");
                var c = n.Add("tomorrow", Sunday, "en", TimeZoneInfo.Utc);
                Eq("tomorrow", c.Text, "a line that is only a day stays");
                Eq(null, n.Add("  ", Sunday, "en", TimeZoneInfo.Utc), "nothing from nothing");
                Eq(true, n.Move(c.Id, 0), "move");
                Eq("tomorrow,süt al,two\nlines", string.Join(",", n.Todos.Select(t => t.Text)), "order");
                n.SetDone(c.Id, true);
                n.SetDone(b.Id, true);
                Eq(false, n.CanUndo, "nothing to undo");
                Eq(true, n.ClearDone(), "clear done");
                Eq(1, n.Todos.Count, "two gone");
                Eq(true, n.Undo(), "undo");
                Eq("tomorrow,süt al,two\nlines", string.Join(",", n.Todos.Select(t => t.Text)), "back in their places");
                Eq(false, n.Undo(), "only once");
                n.Remove(a.Id);
                n.Undo();
                Eq(a.Id, n.Todos[1].Id, "single delete undone");
                n.Edit(a.Id, "bread");
                n.SetDay(a.Id, new DateTime(2027, 1, 2, 13, 0, 0));
            }
            using (var n = new NoteStore(dir))
            {
                Eq("a\r\nb\t\"c\" \\ \u0000 ş 🎮 </x> {\"note\":1}", n.Note, "note survives");
                Eq("tomorrow:True:,bread:False:2027-01-02,two\nlines:True:", string.Join(",", n.Todos.Select(t => t.Text + ":" + t.Done + ":" + (t.Day.HasValue ? t.Day.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : ""))), "to-dos survive");
                n.Note = new string('x', 3000000);
            }
            using (var n = new NoteStore(dir)) Eq(3000000, n.Note.Length, "a long note");
            Directory.Delete(dir, true);
        }

        static void StoreFiles()
        {
            var dir = TempFolder();
            string main = Path.Combine(dir, "notes.json");
            Func<int> aside = () => Directory.GetFiles(dir, "*.broken-*").Length;
            Func<string> read = () => { using (var n = new NoteStore(dir)) return n.Note; };
            using (var n = new NoteStore(dir)) n.Note = "one";
            using (var n = new NoteStore(dir)) n.Note = "two";
            Eq(true, File.Exists(main + ".bak"), "the one before is kept");
            Eq(false, File.Exists(main + ".tmp"), "no leftovers");

            var good = File.ReadAllBytes(main);
            File.WriteAllBytes(main, good.Take(good.Length / 2).ToArray());
            Eq("one", read(), "half a file: the one before");
            Eq(1, aside(), "the broken one is kept");
            Eq("one", read(), "and the good one is written again");

            foreach (var junk in new[] { "", "null", "[1]", "\0\0\0\0", "{\"note\":" })
            {
                File.WriteAllText(main, junk);
                File.WriteAllText(main + ".bak", "{\"note\":\"saved\",\"todos\":[]}");
                Eq("saved", read(), "junk <" + junk.Replace("\0", "0") + ">");
            }
            Eq(6, aside(), "each kept");

            File.WriteAllText(main, "junk");
            File.WriteAllText(main + ".bak", "junk");
            Eq("", read(), "both broken: empty, no crash");
            Eq(8, aside(), "both kept");

            File.Delete(main);
            File.WriteAllText(main + ".bak", "{\"note\":\"saved\",\"todos\":[]}");
            File.WriteAllText(main + ".tmp", "{\"note\":\"ha");
            Eq("saved", read(), "stopped between writing and renaming");

            File.WriteAllText(main, "{\"note\":\"n\",\"todos\":[{\"id\":\"1\",\"text\":\"ok\"},{\"id\":\"2\"},7,{\"id\":\"3\",\"text\":\"d\",\"day\":\"soon\"}]}");
            int before = aside();
            using (var n = new NoteStore(dir)) Eq("ok,d", string.Join(",", n.Todos.Select(t => t.Text)), "bad entries are skipped");
            Eq(before + 1, aside(), "and the file as it was is kept");

            // a file that cannot be read is never written over
            using (var n = new NoteStore(dir)) n.Note = "precious";
            using (new FileStream(main, FileMode.Open, FileAccess.Read, FileShare.None))
                using (var n = new NoteStore(dir)) n.Note = "other";
            Eq("precious", read(), "locked at start");

            // locked while saving: nothing throws, the old content stays
            using (var n = new NoteStore(dir))
            {
                using (new FileStream(main, FileMode.Open, FileAccess.Read, FileShare.None)) { n.Note = "while locked"; Thread.Sleep(600); }
            }
            Eq("while locked", read(), "saved on the way out");

            // saved without Dispose, shortly after the change
            var live = new NoteStore(dir);
            live.Note = "debounced";
            for (int i = 0; i < 100 && !File.ReadAllText(main).Contains("debounced"); i++) Thread.Sleep(30);
            Eq(true, File.ReadAllText(main).Contains("debounced"), "saved by itself");
            live.Dispose();

            var rem = Path.Combine(dir, "reminders.json");
            File.WriteAllText(rem, "{\"reminders\":[{\"id\":\"1\",\"text\":\"a\",\"due\":\"never\"},{\"id\":\"2\",\"text\":\"b\",\"due\":\"2027-01-01T00:00:00.0000000Z\"}],\"timers\":[{\"id\":\"3\",\"text\":\"c\",\"length\":-5},{\"id\":\"4\",\"text\":\"d\",\"length\":99999999999999999,\"paused\":true}]}");
            using (var rs = new Reminders(dir, new FakeAlarm { UtcNow = Sunday }))
                Eq("1 0", rs.All.Count + " " + rs.Timers.Count, "bad reminders and timers skipped");
            File.WriteAllText(rem, "{");
            File.Delete(rem + ".bak");
            using (var rs = new Reminders(dir, new FakeAlarm { UtcNow = Sunday })) Eq(0, rs.All.Count, "broken reminders file");
            Directory.Delete(dir, true);
        }

        static void RealAlarm()
        {
            var dir = TempFolder();
            using (var alarm = new SystemAlarm())
            using (var rs = new Reminders(dir, alarm))
            using (var done = new ManualResetEvent(false))
            {
                rs.Due += r => done.Set();
                rs.Start();
                rs.StartTimer(TimeSpan.FromMilliseconds(40));
                Eq(true, done.WaitOne(5000), "the real timer rings");
            }
            Directory.Delete(dir, true);
        }
    }
}
