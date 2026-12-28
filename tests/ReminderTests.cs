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
            DateTime utc;
            public bool FailSaving;
            public DateTime UtcNow
            {
                get { if (FailSaving && Environment.StackTrace.Contains("Snapshot")) throw new InvalidOperationException(); return utc; }
                set { utc = value; }
            }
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
            JsonFile.Report = m => Reports.Add(m);      // never the real log
            Phrases(); PhraseDays(); PhraseZones(); Table(); Kept(); ReminderList(); TimerList(); Notes(); StoreFiles(); Held(); Trouble(); Last(); RealAlarm();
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

        static readonly List<string> Reports = new List<string>();

        // "what is typed => MM-dd HH:mm", "?" for a guessed time, "-" for none. Now is Sunday 27 December 10:00.
        const string Turkish = @"
yirmi beş dakika sonra ara => 12-27 10:25
on iki dakika sonra => 12-27 10:12
altı saat sonra => 12-27 16:00
iki buçuk saat sonra => 12-27 12:30
bir buçuk saat sonra => 12-27 11:30
yarım saat sonra => 12-27 10:30
çeyrek saat sonra => 12-27 10:15
kırk beş dakika sonra => 12-27 10:45
elli dokuz dakika sonra => 12-27 10:59
otuz dk sonra fırını kapat => 12-27 10:30
on dakika sonra => 12-27 10:10
on bir saat sonra => 12-27 21:00
yedi dakikaya çık => 12-27 10:07
üç gün sonra => 12-30 10:00
iki hafta sonra => 01-10 10:00
1 ay sonra kira => 01-27 10:00
bir ay sonra => 01-27 10:00
2 saat 15 dakika sonra => 12-27 12:15
10 dk sonra çayı al => 12-27 10:10
yüz yirmi dakika sonra => -
bir kaç dakika sonra => -
cumartesi akşamı 9'da parti => 01-02 21:00
cuma akşamı 8'de maç => 01-01 20:00
pazartesi sabahı 9'da => 12-28 09:00
salı öğleden sonra 3'te => 12-29 15:00
yarın akşama 8'de => 12-28 20:00
sabahın 7'sinde uyandır => 12-28 07:00
akşamın 9'unda ara => 12-27 21:00
akşamleyin 8'de => 12-27 20:00
akşam üstü 6'da => 12-27 18:00
akşamüzeri 6'da => 12-27 18:00
öğleden sonra 4'te => 12-27 16:00
öğlen 1'de => 12-27 13:00
gece 1'de => 12-28 01:00
yarın gece 12'de => 12-29 00:00
sabah 8 buçukta => 12-28 08:30
akşam 8 buçuk => 12-27 20:30
akşam 7 gibi ara => 12-27 19:00
yarın akşam yemek => 12-28 19:00?
yarın akşam yemeği => 12-28 19:00?
öğlen ara => 12-27 12:00?
akşama ekmek al => 12-27 19:00?
sabaha süt al => 12-28 09:00?
yarın sabah koşu => 12-28 09:00?
yarın gece maç => 12-28 21:00?
akşam bir film izle => 12-27 19:00?
süt al akşam => 12-27 19:00?
akşam yemeği al => -
öğle yemeği => -
sabah sporu => -
gece lambası al => -
iyi geceler de => -
iyi akşamlar => -
bu sabah ara => -
saat beşte ara => 12-27 17:00
akşam beşte => 12-27 17:00
Yarın saat dokuzda toplantı => 12-28 09:00
saat on ikide => 12-27 12:00
saat on birde => 12-27 11:00
saat beş buçukta => 12-27 17:30
sabah altıda kalk => 12-28 06:00
saat üçte => 12-27 15:00
saat dokuz => 12-27 21:00
bir film izle => -
iki elma al => -
saat iki tane al => -
beşte bir indirim => -
saat 3'e 10 kala => 12-27 14:50
saat 3'ü 10 geçe => 12-27 15:10
3'e çeyrek kala çık => 12-27 14:45
saat beşi çeyrek geçe => 12-27 17:15
iPhone 15'te sorun var => -
iPhone 15'te sorun => -
Windows 10'da hata => -
sorun Windows 10'da => -
yarın Windows 10'da hata ara => -
Ahmet Galaxy 8'de => -
sınıfın 5'te 4'ü => -
5'te 4'ü geldi => -
Ali 10'da kaldı sanırım => -
bölüm 3:16 => -
skor 14:10 => -
8'de ara => 12-27 20:00
toplantı 5'te => 12-27 17:00
Toplantı 5'te => 12-27 17:00
5'te buluş => 12-27 17:00
yarın toplantıda 5'te buluş => 12-28 17:00
7/24 açık => -
24/7 destek => -
2024'te ne oldu => -
3 elma al => -
su 1,5 litre => -
oda 1205 => -
şifre 14.99 tl => -
dün 5'te ne oldu => -
geçen cuma 10:00 toplantısı => -
cuma namazı => -
pazar kahvaltısı için alışveriş => -
9:00'a kadar rapor => 12-28 09:00
saat 5'e kadar bitir => 12-27 17:00
ayın 5'inde 10:00 fatura => 01-05 10:00
ayın 5'inde fatura => -
hafta sonu temizlik => -
saat 15:30 doktor => 12-27 15:30
15:45te çık => 12-27 15:45
yarın 14.00 sunum => 12-28 14:00
haftaya salı 14:00 => 12-29 14:00
bugün 18:00 antrenman => 12-27 18:00
5 ocak saat 10'da => 01-05 10:00
31 aralık saat 23:00 => 12-31 23:00
gece yarısı yedekle => 12-28 00:00
";

        const string English = @"
in 5 min => 12-27 10:05
tea in 10 min and cake => 12-27 10:10
stretch in 1 hour and drink water => 12-27 11:00
in an hour and a half => 12-27 11:30
in twenty five minutes => 12-27 10:25
in twenty-five minutes => 12-27 10:25
in two and a half hours => 12-27 12:30
in fifteen minutes => 12-27 10:15
in a minute => 12-27 10:01
remind me in half an hour => 12-27 10:30
in 2 weeks => 01-10 10:00
in 1 month pay rent => 01-27 10:00
in a hundred and five minutes => -
half past 5 => 12-27 17:30
half past five => 12-27 17:30
quarter to 6 => 12-27 17:45
quarter past 5 pm => 12-27 17:15
call at 5pm => 12-27 17:00
tonight call mum => 12-27 21:00?
call mum this evening => 12-27 19:00?
tomorrow morning run => 12-28 09:00?
lunch tomorrow noon => 12-28 12:00
friday night movie => 01-01 21:00?
in the evening call mum => 12-27 19:00?
this morning => -
good morning => -
morning run => -
5th of january 10am => 01-05 10:00
the 1st of march 9am => 03-01 09:00
january 5 at 10:00 => 01-05 10:00
chapter 3:16 => -
john 3:16 => -
Windows 10 update => -
room 5 at 3pm => 12-27 15:00
Black Friday deals => -
on friday at 9 => 01-01 09:00
next monday 8:30 => 12-28 08:30
day after tomorrow 10:00 => 12-29 10:00
buy 3 apples => -
call 911 => -
version 2.5 => -
24/7 support => -
may 2 people come => -
march 5 km => -
1/2 cup => -
yesterday 5pm => -
last friday 10:00 => -
meet 6:30 in the evening => 12-27 18:30
call mum 6pm => 12-27 18:00
14:30 meeting => 12-27 14:30
dentist tomorrow 9:30 => 12-28 09:30
12am backup => 12-28 00:00
eat at noon => 12-27 12:00
report friday 10am => 01-01 10:00
";

        static void Table()
        {
            int turkish = 0, english = 0;
            foreach (var table in new[] { Turkish, English })
                foreach (var row in table.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int at = row.IndexOf(" => ");
                    var w = WhenText.Parse(row.Substring(0, at), Sunday, "tr", TimeZoneInfo.Utc);
                    Eq(row.Substring(at + 4), w == null ? "-" : w.Local.ToString("MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + (w.Guess ? "?" : ""), row.Substring(0, at));
                    if (table == Turkish) turkish++; else english++;
                }
            Eq(true, turkish >= 80 && english >= 40, "enough phrases: " + turkish + " and " + english);
        }

        /// <summary>What stays as the text, and the day of a to-do.</summary>
        static void Kept()
        {
            Func<string, string> todo = s => { var w = WhenText.ParseDay(s, Sunday, "tr", TimeZoneInfo.Utc); return w == null ? "-" : w.Text + " | " + w.Local.ToString("MM-dd", System.Globalization.CultureInfo.InvariantCulture); };
            Eq("cuma namazı | 01-01", todo("cuma namazı"), "a day that is part of a name stays");
            Eq("pazar kahvaltısı için alışveriş | 12-27", todo("pazar kahvaltısı için alışveriş"), "and counts at the start");
            Eq("-", todo("Black Friday deals"), "not in the middle");
            Eq("-", todo("7/24 açık"), "round the clock is no date");
            Eq("-", todo("the friday report is late"), "doubt: a bare weekday in the middle");
            Eq("fatura | 01-05", todo("ayın 5'inde fatura"), "day of the month");
            Eq("temizlik | 12-27", todo("hafta sonu temizlik"), "the weekend, on a Sunday");
            Eq("trip | 01-02", todo("trip next weekend"), "next weekend");
            Eq("ödev | 12-31", todo("perşembeye kadar ödev"), "until goes with the day");
            Eq("tea and cake | 2026-12-27 10:10", Say("tea in 10 min and cake"), "and stays");
            Eq("rapor | 2026-12-28 09:00", Say("9:00'a kadar rapor", "tr"), "until goes with the time");
            Eq("bitir | 2026-12-27 11:00", Say("1 saate kadar bitir", "tr"), "until, after a length of time");
            Eq("bitir | 2026-12-28 19:00", Say("yarın akşama kadar bitir", "tr"), "until, after a part of day");
            Eq("gel | 2026-12-27 21:00", Say("saat 9 gibi gel", "tr"), "round about");
            Eq("yemek | 2026-12-28 19:00", Say("yarın akşam yemek", "tr"), "part of day cut");
            Eq("akşam yemeği | 2026-12-28 19:00", Say("yarın akşam yemeği", "tr"), "but not out of dinner");
        }

        /// <summary>A file that somebody else holds for a moment when the app starts.</summary>
        static void Held()
        {
            var dir = TempFolder();
            var alarm = new FakeAlarm { UtcNow = Sunday };
            using (var rs = new Reminders(dir, alarm)) { rs.Add("old", Sunday.AddMinutes(1)); rs.Add("later", Sunday.AddDays(1)); }
            using (var n = new NoteStore(dir)) { n.Note = "kept"; n.Add("first", (DateTime?)null); }
            alarm.UtcNow = Sunday.AddMinutes(5);
            var rang = new List<string>();
            var hold = new[] { "reminders.json", "notes.json" }.Select(f => new FileStream(Path.Combine(dir, f), FileMode.Open, FileAccess.Read, FileShare.None)).ToList();
            using (var rs = new Reminders(dir, alarm))
            using (var n = new NoteStore(dir))
            {
                rs.Due += r => { lock (rang) rang.Add(Names(r)); };
                rs.Start();
                Eq("True True", rs.Loading + " " + n.Loading, "flagged while held");
                rs.Add("new", Sunday.AddDays(2));
                n.Note = "typed meanwhile";
                n.Add("second", (DateTime?)null);
                Eq(false, rs.Flush(), "nothing written over a file not yet read");
                foreach (var h in hold) h.Dispose();
                for (int i = 0; i < 200 && (rs.Loading || n.Loading); i++) Thread.Sleep(30);
                for (int i = 0; i < 100; i++) { lock (rang) if (rang.Count > 0) break; Thread.Sleep(30); }      // told on another thread
                Thread.Sleep(50);
                Eq("False False", rs.Loading + " " + n.Loading, "loaded once let go");
                Eq("old,later,new", string.Join(",", rs.All.Select(r => r.Text)), "merged");
                Eq("old(missed)", string.Join(";", rang), "and what was missed rings");
                Eq("first,second", string.Join(",", n.Todos.Select(t => t.Text)), "to-dos merged");
                Eq("kept\ntyped meanwhile", n.Note, "both notes");
            }
            using (var rs = new Reminders(dir, alarm)) Eq(3, rs.All.Count, "all saved");

            // held for a moment just when the app closes
            var last = new NoteStore(dir);
            last.Note = "last words";
            var held = new FileStream(Path.Combine(dir, "notes.json"), FileMode.Open, FileAccess.Read, FileShare.None);
            var letGo = new Thread(() => { Thread.Sleep(150); held.Dispose(); });
            letGo.Start();
            last.Dispose();
            letGo.Join();
            using (var n = new NoteStore(dir)) Eq("last words", n.Note, "tried again on the way out");
            Directory.Delete(dir, true);
        }

        static void Trouble()
        {
            var dir = TempFolder();
            var alarm = new FakeAlarm { UtcNow = Sunday, Uptime = TimeSpan.FromHours(1) };
            Reports.Clear();
            var rang = new List<string>();
            using (var rs = new Reminders(dir, alarm))
            {
                rs.Due += r => { throw new InvalidOperationException("secret text"); };
                rs.Due += r => rang.Add(Names(r));
                rs.Changed += () => { throw new ArgumentException("secret text"); };
                rs.Start();
                rs.Add("a", Sunday.AddMinutes(1));
                alarm.Pass(TimeSpan.FromMinutes(1));
                Eq("a", string.Join(";", rang), "a faulty listener does not stop the others");
                Eq(true, File.ReadAllText(Path.Combine(dir, "reminders.json")).Contains("\"rang\":true"), "rang is on disk at once");
                Eq(true, Reports.Count > 0 && Reports.All(m => !m.Contains("secret")), "only the kind of error is logged");

                // the clock is set: a running countdown's end is written anew
                rs.StartTimer(TimeSpan.FromMinutes(20), "egg");
                rs.Flush();
                alarm.UtcNow = alarm.UtcNow.AddHours(3);
                alarm.Jump();
                rs.Flush();
                Eq(true, File.ReadAllText(Path.Combine(dir, "reminders.json")).Contains("T13:21:00"), "countdown end follows the clock");
            }

            int longest = JsonFile.LongestDelay;
            JsonFile.LongestDelay = 700;
            using (var n = new NoteStore(dir))
            {
                string path = Path.Combine(dir, "notes.json");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (!File.Exists(path) && watch.ElapsedMilliseconds < 3000) { n.Note += "x"; Thread.Sleep(50); }
                Eq(true, File.Exists(path), "typing without a pause still saves");
            }
            JsonFile.LongestDelay = longest;

            Reports.Clear();
            var broken = new JsonFile(dir, "x.json", () => { throw new InvalidOperationException("secret text"); }, 20);
            broken.Changed();
            for (int i = 0; i < 100 && Reports.Count == 0; i++) Thread.Sleep(20);
            Eq(true, Reports.Count > 0 && !Reports[0].Contains("secret"), "an error on the timer thread is caught");
            broken.Dispose();
            Directory.Delete(dir, true);
        }

        static void Last()
        {
            Func<string, string> at = s => { var w = WhenText.Parse(s, Sunday, "tr", TimeZoneInfo.Utc); return w == null ? "-" : w.Text + " | " + w.Local.ToString("dd HH:mm", System.Globalization.CultureInfo.InvariantCulture); };
            // HH.mm at an end of the line
            Eq("maç | 27 21:00", at("21.00 maç"), "dotted first");
            Eq("maç | 27 21:00", at("maç 21.00"), "dotted last");
            Eq("yayın | 28 09:00", at("yayın 09.00"), "dotted, passed");
            foreach (var no in new[] { "9.00 maç", "maç 21.00 tl", "21.00 TL", "21.00 % indirim", "21.10 maç", "fiyat 21.00", "Toplam 15.30", "price 20.00", "version 17.30", "v 17.30",
                "sürüm 17.30", "ücret 18.00", "iOS 17.30", "maç 21.00 odada" })
                Eq("-", at(no), no);
            Eq("-", at("05.01 x").EndsWith("05 00:00") ? "x" : "-", "05.01 is no clock");
            foreach (var no in new[] { "version 17.04", "fiyat 12.05" }) Eq(null, WhenText.ParseDay(no, Sunday, "tr", TimeZoneInfo.Utc), "to-do " + no);
            Eq(new DateTime(2027, 1, 5), WhenText.ParseDay("05.01 x", Sunday, "tr", TimeZoneInfo.Utc).Local, "05.01 stays a date");

            // repeats are not supported: never a one-off instead
            foreach (var no in new[] { "her akşam 8'de ilaç", "her gün 9'da", "hergün 9'da", "every day at 9", "every monday 10:00", "daily 9:00 standup", "her pazartesi 10:00", "her 2 saatte bir su iç", "haftada bir 10:00" })
            {
                Eq("-", at(no), no);
                Eq(null, WhenText.ParseDay(no, Sunday, "tr", TimeZoneInfo.Utc), "to-do " + no);
            }

            // ranges: the start, or nothing
            Eq("x | 27 14:30", at("14:30-15:00 x"), "range of clocks");
            Eq("x | 27 14:30", at("x 14:30 - 15:00"), "range with spaces");
            foreach (var no in new[] { "saat 2 ile 3 arası ara", "iki ile üç arası", "2-3 arası", "saat 2-3 gibi", "3-4pm call", "between 2 and 3", "from 2 to 3 pm", "saat 2'den 5'e kadar", "saat 6'dan sonra ara" })
                Eq("-", at(no), no);

            // nothing left over
            Eq("ara | 27 10:30", at("saat on buçuk ta ara"), "buçuk ta");
            Eq("ara | 27 19:00", at("akşama doğru ara"), "towards evening");
            Eq("yarın en geç", "yarın en geç", "");
            Eq("ara | 28 17:00", at("yarın en geç 5'te ara"), "at the latest");
            Eq("pizza | 27 10:20", at("yaklaşık 20 dk sonra pizza"), "roughly");
            Eq("ara | 27 11:00", at("bir saat kadar sonra ara"), "an hour or so");
            Eq("işten sonra spor | 27 18:00", at("işten sonra 6'da spor"), "after work");
            Eq("x | 27 11:30", at("x in 1 and a half hours"), "1 and a half");

            // breakfast is in the morning
            Eq("kahvaltı | 28 09:00", at("kahvaltı 9'da"), "breakfast");
            Eq("breakfast | 28 09:00", at("breakfast at 9"), "breakfast in English");
            Eq("sabah koşusu | 28 08:00", at("sabah koşusu saat 8'de"), "morning run");

            // a copy that cannot be made: nothing is taken in until it can
            var dir = TempFolder();
            string main = Path.Combine(dir, "notes.json");
            File.WriteAllText(main, "{\"note\":\"old\",\"todos\":[{\"id\":\"1\",\"text\":\"a\"},7]}");
            var stamp = JsonFile.Stamp;
            JsonFile.Stamp = () => "x";
            Directory.CreateDirectory(main + ".broken-x");
            using (var n = new NoteStore(dir))
            {
                Eq("True 0 ", n.Loading + " " + n.Todos.Count + " " + n.Note, "nothing merged before the copy is made");
                Directory.Delete(main + ".broken-x");
                Eq(true, n.Flush(), "flush loads and saves");
                Eq("1 old", n.Todos.Count + " " + n.Note, "once");
            }
            JsonFile.Stamp = stamp;
            Directory.Delete(dir, true);

            // saving that fails in an unforeseen way does not swallow the ring
            dir = TempFolder();
            var alarm = new FakeAlarm { UtcNow = Sunday };
            var rang = new List<string>();
            using (var rs = new Reminders(dir, alarm))
            {
                rs.Due += r => rang.Add(Names(r));
                rs.Start();
                rs.StartTimer(TimeSpan.FromHours(2), "long");
                rs.Add("a", Sunday.AddMinutes(1));
                alarm.FailSaving = true;
                Exception escaped = null;
                try { alarm.Pass(TimeSpan.FromMinutes(1)); } catch (Exception e) { escaped = e; }
                alarm.FailSaving = false;
                Eq("a", string.Join(";", rang), "announced all the same");
                Eq(null, escaped, "nothing escapes");
            }
            Directory.Delete(dir, true);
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
            Is("saat 8 buçukta kahvaltı", "kahvaltı | 2026-12-28 08:30");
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
                rs.MarkShown(rs.All.Select(r => r.Id));      // what rang was seen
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
                rs.MarkShown(rs.All.Select(r => r.Id));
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
                rs.MarkShown(rs.Rung.Select(r => r.Id));      // what rang was seen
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
            // while Windows swaps the files there is none for a moment; the store itself then takes the one before
            Func<bool> saved = () => { try { return File.ReadAllText(main).Contains("debounced"); } catch (IOException) { return false; } };
            bool there = false;
            for (int i = 0; i < 100 && !(there = saved()); i++) Thread.Sleep(30);
            Eq(true, there, "saved by itself");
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
