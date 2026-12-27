using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>The page "calendar": a month of this computer's own reminders and to-dos. A made-up clock and folder.</summary>
    static partial class Tests
    {
        static void CalendarPageTests()
        {
            JsonFile.Report = m => Reports.Add(m);
            string lang = Lang.Code;
            try
            {
                foreach (var test in new Action[] { CalendarMonth, CalendarDots, CalendarMidnight, CalendarLanguages, CalendarSources })
                {
                    Lang.Use("en");
                    try { test(); }
                    catch (Exception e) { Eq("", e.GetType().Name, test.Method.Name); }
                }
            }
            finally { Lang.Use(lang); }
        }

        sealed class Wall : IDisposable
        {
            public readonly string Dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
            public readonly FakeAlarm Clock = new FakeAlarm { UtcNow = Sunday, Uptime = TimeSpan.FromHours(5) };
            public readonly ReminderService Reminders;
            public readonly NoteService Notes;
            public readonly CalendarPanel Page;
            public TimeZoneInfo Zone = TimeZoneInfo.Utc;
            public DayOfWeek Week = DayOfWeek.Monday;
            public Wall()
            {
                Reminders = new ReminderService(Dir, () => Clock, a => a());
                Reminders.Switch(true);
                Notes = new NoteService(Dir, a => a());
                Notes.Switch(true);
                Page = new CalendarPanel(Reminders, Notes, () => Zone, () => Clock.UtcNow, () => Week);
            }
            public PanelLayout Lay(float most = 2000) { var l = new PanelLayout(1f, Lang.RightToLeft) { MostHeight = most }; Page.Build(l); return l; }
            public void Press(int id, int index = 0) { Page.Click(Lay().Find(id, index)); }
            public int At(int year, int month, int day) { Lay(); return Array.FindIndex(Page.Cells, c => c.Date == new DateTime(year, month, day)); }
            public CalendarPanel.Cell Cell(int year, int month, int day) { int i = At(year, month, day); return Page.Cells[i]; }
            public string Month() { Lay(); return Page.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture); }
            public string Listed() { Lay(); return string.Join(",", Page.Listed.Select(e => e.Text)); }
            public void Dispose()
            {
                Page.Dispose(); Reminders.Dispose(); Notes.Dispose();
                try { Directory.Delete(Dir, true); } catch (IOException) { }
            }
        }

        static void CalendarSources()
        {
            using (var w = new Wall())
            {
                w.Lay();
                Eq(Lang.T("cal.empty") + "|", w.Page.EmptyText + "|" + w.Page.Status, "both sources there");
                w.Notes.Switch(false); w.Lay();
                Eq(true, w.Page.EmptyText != Lang.T("cal.empty") && w.Page.EmptyText.Contains(Lang.T("island.notes")), "says which page is off: " + w.Page.EmptyText);
                w.Reminders.Switch(false); w.Lay();
                foreach (var code in Lang.Available.Select(x => x.Key))
                {
                    Lang.Use(code);
                    w.Lay();
                    Eq(Lang.T("cal.off2", Lang.T("island.reminders"), Lang.T("island.notes")), w.Page.EmptyText, "both, said of two, " + code);
                    Eq(true, w.Page.EmptyText.Contains(Lang.T("island.reminders")) && w.Page.EmptyText.Contains(Lang.T("island.notes")), "and named, " + code);
                }
                Lang.Use("en");
            }
            using (var w = new Wall())
            {
                w.Notes.Store.Add("x", Sunday.Date); w.Notes.Flush(); w.Notes.Dispose();
                using (new FileStream(Path.Combine(w.Dir, "notes.json"), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    w.Notes.Switch(true); w.Lay();
                    Eq(Lang.T("cal.loading"), w.Page.EmptyText, "a source still loading is not an empty day");
                }
            }
        }

        static void CalendarMonth()
        {
            using (var w = new Wall())
            {
                var l = w.Lay();
                Eq("2026-12", w.Month(), "opens on this month");
                Eq(42, w.Page.Cells.Length, "six weeks, so that the height never changes");
                Eq("2026-11-30", w.Page.Cells[0].Date.ToString("yyyy-MM-dd"), "a week that starts on Monday");
                Eq(true, w.Cell(2026, 12, 27).Today && w.Cell(2026, 12, 27).Selected, "today is marked and listed");
                Eq(false, w.Cell(2026, 11, 30).InMonth, "the neighbours are dim");
                Eq(false, l.Find(CalendarPanel.Today).Enabled, "already there");
                w.Week = DayOfWeek.Sunday; w.Lay();
                Eq("2026-11-29", w.Page.Cells[0].Date.ToString("yyyy-MM-dd"), "or on Sunday");
                w.Week = DayOfWeek.Saturday; w.Lay();
                Eq("2026-11-28", w.Page.Cells[0].Date.ToString("yyyy-MM-dd"), "or on Saturday");
                w.Week = DayOfWeek.Monday;

                float high = w.Page.Build(new PanelLayout(1f, false));
                w.Press(CalendarPanel.Next);
                Eq("2027-01", w.Month(), "forward over the year");
                Eq(high, w.Page.Build(new PanelLayout(1f, false)), "the same height");
                Eq(0, w.Page.Listed.Count, "no day of this month chosen: no list");
                Eq(true, w.Page.Wheel(null, 1) && w.Month() == "2027-02", "the wheel goes on");
                Eq(28, w.Page.Cells.Count(c => c.InMonth), "February");
                for (int i = 0; i < 12; i++) w.Press(CalendarPanel.Next);
                Eq("2028-02 29", w.Month() + " " + w.Page.Cells.Count(c => c.InMonth), "a leap year");
                w.Page.Wheel(null, -1);
                Eq("2028-01", w.Month(), "and back");
                w.Press(CalendarPanel.Today);
                Eq("2026-12", w.Month(), "a way back to today");
                w.Press(CalendarPanel.Prev);
                Eq("2026-11", w.Month(), "back");
                w.Page.Closed();
                Eq("2026-12", w.Month(), "left: opens on today again");
                for (int i = 0; i < 4000; i++) w.Page.Wheel(null, -1);
                Eq(true, w.Page.Month.Year >= 1900, "the wheel stops somewhere");
            }
        }

        static void CalendarDots()
        {
            using (var w = new Wall())
            {
                w.Reminders.Engine.Add("dentist", new DateTime(2026, 12, 29, 23, 30, 0, DateTimeKind.Utc));
                w.Notes.Store.Add("milk", new DateTime(2026, 12, 30));
                w.Notes.Store.Add("no day", (DateTime?)null);
                w.Reminders.Engine.StartTimer(TimeSpan.FromMinutes(5), "egg");
                Eq("False True True False", string.Join(" ", new[] { 27, 29, 30, 31 }.Select(d => w.Cell(2026, 12, d).Dot.ToString())), "a dot where there is something");
                w.Press(CalendarPanel.Day, w.At(2026, 12, 29));
                Eq("dentist", w.Listed(), "a click lists the day");
                w.Zone = TimeZoneInfo.CreateCustomTimeZone("plus3", TimeSpan.FromHours(3), "plus3", "plus3");
                Eq("False True", w.Cell(2026, 12, 29).Dot + " " + w.Cell(2026, 12, 30).Dot, "in another time zone it is the next day");
                w.Press(CalendarPanel.Day, w.At(2026, 12, 30));
                Eq("dentist,milk", w.Listed(), "reminders, then to-dos");
                for (int i = 0; i < 8; i++) w.Notes.Store.Add("n" + i, new DateTime(2026, 12, 30));
                var l = w.Lay();
                Eq(4, l.Items.Count(i => i.Id == CalendarPanel.Line), "four rows at a time");
                Eq(true, w.Page.Wheel(l.Find(CalendarPanel.Line, 0), 1) && w.Month() == "2026-12", "the wheel over the list scrolls it");
                Eq("milk", w.Page.Listed[w.Lay().Items.First(i => i.Id == CalendarPanel.Line).Index].Text, "by one");
                int told = 0; w.Page.Changed += () => told++;
                w.Page.Start();
                w.Notes.Store.Add("new", new DateTime(2026, 12, 31));
                w.Reminders.Engine.Add("r", new DateTime(2027, 1, 1, 9, 0, 0, DateTimeKind.Utc));
                Eq(true, told >= 2, "hears of changes: " + told);
                w.Notes.Switch(false); w.Reminders.Switch(false);
                Eq(false, w.Cell(2026, 12, 30).Dot, "pages switched off show nothing here");
            }
        }

        static void CalendarMidnight()
        {
            using (var w = new Wall())
            {
                w.Clock.UtcNow = new DateTime(2026, 12, 31, 23, 59, 0, DateTimeKind.Utc);
                w.Lay();
                int told = 0; w.Page.Changed += () => told++;
                w.Page.Tick();
                Eq(0, told, "nothing new");
                Eq(true, w.Page.TickMs > 0, "looks while open");
                w.Clock.UtcNow = w.Clock.UtcNow.AddMinutes(2);
                w.Page.Tick();
                Eq("1 2027-01", told + " " + w.Month(), "over midnight into the new year");
                Eq(true, w.Cell(2027, 1, 1).Today && w.Cell(2027, 1, 1).Selected, "today has moved");
                w.Zone = TimeZoneInfo.CreateCustomTimeZone("minus3", TimeSpan.FromHours(-3), "minus3", "minus3");
                w.Page.Tick();
                Eq("2026-12 2", w.Month() + " " + told, "and back in another time zone");
            }
        }

        static void CalendarLanguages()
        {
            var info = IslandPanels.Find("calendar");
            Eq(true, info != null && info.OnByDefault && Array.IndexOf(IslandPanels.All, info) > Array.IndexOf(IslandPanels.All, IslandPanels.Find("reminders")), "a page after reminders, on by default");
            foreach (var code in Lang.Available.Select(x => x.Key))
            {
                Lang.Use(code);
                foreach (var scene in new CalendarPanel().Scenes)
                {
                    var p = new CalendarPanel();
                    p.Fake(scene);
                    var l = new PanelLayout(1f, Lang.RightToLeft);
                    Eq(true, p.Build(l) > 0 && p.Cells.Length == 42 && p.Title.Contains("20") && p.WeekNames.All(n => n.Length > 0), "scene " + scene + " in " + code + ": " + p.Title);
                }
            }
            Lang.Use("ar");
            using (var w = new Wall())
            {
                var l = w.Lay();
                Eq(true, w.Page.Title.Contains("2026"), "Gregorian also in Arabic: " + w.Page.Title);
                Eq(true, l.Find(CalendarPanel.Day, 0).Rect.X > l.Find(CalendarPanel.Day, 6).Rect.X && l.Find(CalendarPanel.Prev).Rect.X > l.Find(CalendarPanel.Next).Rect.X, "right to left");
            }
        }
    }
}
