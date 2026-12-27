using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>
    /// The page of the island with a month. Its dots and lists are what this computer has itself: reminders and to-dos with a
    /// day, each only while its page is switched on. No calendar service, nothing online.
    /// </summary>
    sealed class CalendarPanel : IslandPanel
    {
        public const int Prev = 1, Next = 2, Today = 3, Head = 4, WeekName = 5, Day = 6, Line = 7, Picked = 8, Nothing = 9;
        const int Rows = 4;
        const float RowHeight = 26, GridTop = 50, CellHeight = 26;
        static readonly DateTime FirstMonth = new DateTime(1900, 1, 1), LastMonth = new DateTime(2200, 12, 1);

        public struct Cell
        {
            public DateTime Date;
            public bool InMonth, Today, Selected, Dot, AllDone;
        }

        public sealed class Entry
        {
            public DateTime Date;
            public string Text, Time = "";
            public bool Reminder, Done;
        }

        ReminderService reminders;
        NoteService notes;
        Func<TimeZoneInfo> zone;        // asked every time: it changes when the user travels
        Func<DateTime> now;
        Func<DayOfWeek> week;
        // null: whatever today is, so that both follow over midnight
        DateTime? month, selected;
        DateTime laidDay;
        int first, listed;
        public DateTime Month;
        /// <summary>Why the month may not show all there is: a page that is off, or notes still being read. Or nothing.</summary>
        public string Status = "", EmptyText = "";
        public string Title = "";
        public string[] WeekNames = new string[0];
        public Cell[] Cells = new Cell[0];
        /// <summary>What the chosen day holds, all of it.</summary>
        public List<Entry> Listed = new List<Entry>();
        List<Entry> fake;

        public CalendarPanel() : this(null, null, () => TimeZoneInfo.Local, () => DateTime.UtcNow, () => CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek) { }

        public CalendarPanel(ReminderService reminders, NoteService notes, Func<TimeZoneInfo> zone, Func<DateTime> now, Func<DayOfWeek> week)
        {
            this.zone = zone;
            this.now = now;
            this.week = week;
            this.reminders = reminders;
            this.notes = notes;
        }

        /// <summary>Hears of changes from here on.</summary>
        public override void Start()
        {
            Dispose();
            if (reminders == null) reminders = ReminderService.Current;
            if (notes == null) notes = NoteService.Current;
            if (reminders != null) reminders.Changed += OnChanged;
            if (notes != null) notes.Changed += OnChanged;
        }

        public override void Dispose()
        {
            if (reminders != null) reminders.Changed -= OnChanged;
            if (notes != null) notes.Changed -= OnChanged;
        }

        public override void Closed() { month = selected = null; first = 0; }

        DateTime Local(DateTime utc) { return TimeZoneInfo.ConvertTimeFromUtc(utc, zone()); }

        public override int TickMs { get { return 20000; } }
        public override void Tick() { if (Local(now()).Date != laidDay) OnChanged(); }

        /// <summary>A leaf of a calendar.</summary>
        public override void DrawIcon(Graphics g, RectangleF r, Color c)
        {
            float w = Math.Max(1.4f, r.Width * .09f);
            using (var pen = new Pen(c, w) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var p = LayeredForm.Round(new RectangleF(r.X + r.Width * .1f, r.Y + r.Height * .16f, r.Width * .8f, r.Height * .76f), r.Width * .14f))
            {
                g.DrawPath(pen, p);
                g.DrawLine(pen, r.X + r.Width * .1f, r.Y + r.Height * .42f, r.Right - r.Width * .1f, r.Y + r.Height * .42f);
                g.DrawLine(pen, r.X + r.Width * .32f, r.Y + r.Height * .07f, r.X + r.Width * .32f, r.Y + r.Height * .24f);
                g.DrawLine(pen, r.Right - r.Width * .32f, r.Y + r.Height * .07f, r.Right - r.Width * .32f, r.Y + r.Height * .24f);
                using (var br = new SolidBrush(c)) g.FillEllipse(br, r.X + r.Width * .54f, r.Y + r.Height * .6f, r.Width * .18f, r.Height * .18f);
            }
        }

        // ------------------------------------------------------------------ what there is

        List<Entry> All()
        {
            if (fake != null) return fake;
            var list = new List<Entry>();
            var engine = reminders == null ? null : reminders.Engine;
            if (engine != null)
                foreach (var r in engine.All)
                {
                    var at = Local(r.Due);
                    list.Add(new Entry { Date = at.Date, Reminder = true, Done = r.Done, Time = IslandTime.Time(at, CultureInfo.CurrentCulture), Text = r.Text.Length > 0 ? r.Text : Lang.T("rem.reminder") });
                }
            var store = notes == null ? null : notes.Store;
            if (store != null)
                foreach (var t in store.Todos)
                    if (t.Day.HasValue) list.Add(new Entry { Date = t.Day.Value, Done = t.Done, Text = t.Text.Replace('\n', ' ') });
            return list;
        }

        string Missing()
        {
            if (fake != null) return fakeOff ? Lang.T("cal.off", Lang.T("island.reminders")) : "";
            var engine = reminders == null ? null : reminders.Engine;
            var store = notes == null ? null : notes.Store;
            var off = new List<string>();
            if (engine == null) off.Add(Lang.T("island.reminders"));
            if (store == null) off.Add(Lang.T("island.notes"));
            string text = off.Count == 0 ? "" : off.Count == 1 ? Lang.T("cal.off", off[0]) : Lang.T("cal.off2", off[0], off[1]);
            if (engine != null && engine.Loading || store != null && store.Loading) text += (text.Length > 0 ? " \u00B7 " : "") + Lang.T("cal.loading");
            return text;
        }

        bool fakeOff;

        static string[] DayNames()
        {
            try { return CultureInfo.GetCultureInfo(Lang.Code).DateTimeFormat.AbbreviatedDayNames; }
            catch (CultureNotFoundException) { return CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames; }
        }

        // ------------------------------------------------------------------ layout

        public override float Build(PanelLayout l)
        {
            float w = PanelLayout.Width;
            DateTime today = laidDay = Local(now()).Date, now1 = new DateTime(today.Year, today.Month, 1);
            Month = month ?? now1;
            DateTime chosen = selected ?? today;
            Title = IslandTime.Date(Month, "cal.month");

            l.Add(Prev, 0, 0, 0, 28, 28);
            float tw = Math.Min(92, IslandCanvas.TextWidth(Lang.T("rem.today"), IslandCanvas.Small, false, l.K) / l.K + 20);
            l.Text(Head, 0, 30, 0, w - 62 - tw - 2, 28);
            l.Add(Next, 0, w - tw - 32, 0, 28, 28);
            l.Add(Today, 0, w - tw, 1, tw, 26).Enabled = month != null || selected != null;

            var from = week();
            var names = DayNames();
            WeekNames = new string[7];
            float cell = w / 7;
            for (int i = 0; i < 7; i++)
            {
                WeekNames[i] = names[((int)from + i) % 7];
                l.Text(WeekName, i, i * cell, 32, cell, 16);
            }

            var all = All();
            var days = all.ToLookup(e => e.Date);
            var start = Month.AddDays(-(((int)Month.DayOfWeek - (int)from + 7) % 7));
            Cells = new Cell[42];
            for (int i = 0; i < 42; i++)
            {
                var d = start.AddDays(i);
                var c = new Cell { Date = d, InMonth = d.Month == Month.Month, Today = d == today, Selected = d == chosen };
                c.Dot = c.InMonth && days.Contains(d);
                c.AllDone = c.Dot && days[d].All(e => e.Done);
                Cells[i] = c;
                var it = l.Add(Day, i, i % 7 * cell + 1, GridTop + i / 7 * CellHeight, cell - 2, CellHeight - 2);
                it.Quiet = !c.InMonth;
                it.Tag = d;
            }

            // the room for the list is always the same, so that nothing moves
            float y = GridTop + 6 * CellHeight + 4;
            bool here = chosen.Month == Month.Month && chosen.Year == Month.Year;
            Listed = here ? days[chosen].OrderBy(e => e.Reminder ? 0 : 1).ToList() : new List<Entry>();      // reminders come in their order of time
            Status = Missing();
            EmptyText = Status.Length > 0 ? Status : Lang.T("cal.empty");      // "nothing" only when everything was asked
            l.Text(Picked, here ? 1 : 0, 0, y, w, 18).Tag = here ? (object)chosen : null;
            y += 20;
            int rows = Math.Max(1, Math.Min(Rows, (int)((l.MostHeight - y) / RowHeight)));
            first = Math.Max(0, Math.Min(first, Listed.Count - rows));
            listed = rows;
            if (here && Listed.Count == 0) l.Text(Nothing, 0, 0, y, w, RowHeight);
            for (int i = first; i < Math.Min(Listed.Count, first + rows); i++)
                l.Add(Line, i, 0, y + (i - first) * RowHeight, w, RowHeight - 2).Enabled = false;       // only for the wheel
            return y + rows * RowHeight;
        }

        // ------------------------------------------------------------------ drawing

        public override void Draw(IslandCanvas c, PanelLayout l)
        {
            foreach (var it in l.Items)
            {
                var r = it.Rect;
                switch (it.Id)
                {
                    case Prev: Arrow(c, it, false); break;
                    case Next: Arrow(c, it, true); break;
                    case Today:
                        if (it.Enabled) c.Plate(r, c.Lit(it) ? 44 : 20, 8);
                        c.Label(Lang.T("rem.today"), new Rectangle(r.X + c.S(4), r.Y, r.Width - c.S(8), r.Height), IslandCanvas.Small, false, it.Enabled ? 235 : 80, true);
                        break;
                    case Head: c.Label(Title, r, 14, true, 240, true); break;
                    case WeekName: c.Label(WeekNames[it.Index], r, IslandCanvas.Small, false, 130, true); break;
                    case Day: DrawDay(c, it, Cells[it.Index]); break;
                    case Picked:
                        string day = it.Tag == null ? Lang.T("cal.pick") : IslandTime.Date((DateTime)it.Tag, "island.clock.pattern");
                        c.Label(day, r, IslandCanvas.Small, it.Tag != null, 160);
                        // at the far side, unless the line for an empty day says it
                        if (Status.Length == 0 || l.Find(Nothing) != null) break;
                        int used = (int)Math.Ceiling(IslandCanvas.TextWidth(day, IslandCanvas.Small, it.Tag != null, c.K)) + c.S(12);
                        c.LabelEnd(Status, new Rectangle(c.Rtl ? r.X : r.X + used, r.Y, r.Width - used, r.Height), IslandCanvas.Small, false, 190);
                        break;
                    case Nothing: c.Label(EmptyText, r, IslandCanvas.Body, false, 140); break;
                    case Line: DrawLine(c, it, Listed[it.Index]); break;
                }
            }
        }

        static void DrawDay(IslandCanvas c, Item it, Cell day)
        {
            var r = it.Rect;
            if (day.Selected && day.InMonth) c.Plate(r, 56, 8);
            else if (c.Lit(it)) c.Plate(r, 28, 8);
            if (day.Today && day.InMonth)
                using (var p = LayeredForm.Round(new RectangleF(r.X + .5f, r.Y + .5f, r.Width - 1, r.Height - 1), 8 * c.K))
                using (var pen = new Pen(c.Accent, Math.Max(1.2f, 1.4f * c.K))) c.G.DrawPath(pen, p);
            c.Label(day.Date.Day.ToString(CultureInfo.InvariantCulture), new Rectangle(r.X, r.Y - c.S(2), r.Width, r.Height), 12.5f, day.Today, !day.InMonth ? 55 : 235, true);
            if (day.Dot)
            {
                int d = Math.Max(3, c.S(4));
                using (var br = new SolidBrush(day.AllDone ? IslandCanvas.White(90) : c.Accent)) c.G.FillEllipse(br, r.X + (r.Width - d) / 2f, r.Bottom - d - c.S(2), d, d);
            }
        }

        void DrawLine(IslandCanvas c, Item it, Entry e)
        {
            var r = it.Rect;
            c.Plate(r, 14, 8);
            var mark = new Rectangle(c.Rtl ? r.Right - c.S(26) : r.X + c.S(4), r.Y, c.S(22), r.Height);
            var ink = IslandCanvas.White(e.Done ? 90 : 180);
            if (e.Reminder) c.Icon(Glyph.Bell, mark, 13, ink);
            else
            {
                var m = c.Middle(mark, 12);
                using (var p = LayeredForm.Round(m, 3 * c.K)) using (var pen = new Pen(ink, Math.Max(1.1f, 1.2f * c.K))) c.G.DrawPath(pen, p);
                if (e.Done) c.Icon(Glyph.Check, mark, 10, IslandCanvas.White(235));
            }
            int time = e.Time.Length == 0 ? 0 : (int)Math.Ceiling(IslandCanvas.TextWidth(e.Time, IslandCanvas.Small, false, c.K)) + c.S(8);
            var text = new Rectangle(c.Rtl ? r.X + c.S(8) : r.X + c.S(30), r.Y, r.Width - c.S(38), r.Height);
            c.LabelEnd(e.Time, text, IslandCanvas.Small, false, 140);
            c.Label(e.Text, new Rectangle(c.Rtl ? text.X + time : text.X, text.Y, text.Width - time, text.Height), IslandCanvas.Body, false, e.Done ? 110 : 235);
        }

        /// <summary>Back points to where reading starts.</summary>
        static void Arrow(IslandCanvas c, Item it, bool forward)
        {
            if (c.Lit(it)) c.Plate(it.Rect, 32, 8);
            var m = c.Middle(it.Rect, 12);
            bool right = forward != c.Rtl;
            using (var pen = new Pen(IslandCanvas.White(c.Lit(it) ? 240 : 180), Math.Max(1.4f, 1.6f * c.K)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                float near = m.X + m.Width * (right ? .34f : .66f), tip = m.X + m.Width * (right ? .68f : .32f);
                c.G.DrawLines(pen, new[] { new PointF(near, m.Y + m.Height * .12f), new PointF(tip, m.Y + m.Height / 2), new PointF(near, m.Y + m.Height * .88f) });
            }
        }

        // ------------------------------------------------------------------ input

        /// <returns>true if another month is shown now</returns>
        bool Turn(int by)
        {
            var today = Local(now()).Date;
            var here = new DateTime(today.Year, today.Month, 1);
            var next = (month ?? here).AddMonths(by);
            if (next < FirstMonth || next > LastMonth) return false;
            month = next == here ? (DateTime?)null : next;
            first = 0;
            return true;
        }

        public override void Click(Item it)
        {
            if (it == null) return;
            switch (it.Id)
            {
                case Prev: if (!Turn(-1)) return; break;
                case Next: if (!Turn(1)) return; break;
                case Today: month = selected = null; first = 0; break;
                case Day:
                    var d = (DateTime)it.Tag;
                    selected = d == Local(now()).Date ? (DateTime?)null : d;
                    first = 0;
                    break;
                default: return;
            }
            OnChanged();
        }

        /// <summary>Over the list it scrolls the list, anywhere else it turns the months.</summary>
        public override bool Wheel(Item it, int steps)
        {
            if (it != null && it.Id == Line) return Scroll(ref first, Listed.Count, listed, steps);
            return Turn(Math.Sign(steps));
        }

        // ------------------------------------------------------------------ pictures

        public override string[] Scenes { get { return new[] { "month", "day", "other", "off" }; } }

        public override void Fake(string scene)
        {
            var at = new DateTime(2030, 3, 14, 21, 7, 0, DateTimeKind.Utc);
            now = () => at;
            zone = () => TimeZoneInfo.Utc;
            // the pictures show each language's own week, not this computer's
            string code = Lang.Code;
            week = () => { try { return CultureInfo.CreateSpecificCulture(code).DateTimeFormat.FirstDayOfWeek; } catch (ArgumentException) { return DayOfWeek.Monday; } };
            bool tr = code == "tr", ar = code == "ar";
            var day = at.Date;
            month = scene == "other" ? new DateTime(2030, 4, 1) : (DateTime?)null;
            selected = null;
            fakeOff = scene == "off";
            fake = new List<Entry>
            {
                new Entry { Date = day.AddDays(-6), Text = tr ? "Faturayı öde" : ar ? "ادفع الفاتورة" : "Pay the bill", Done = true },
                new Entry { Date = day.AddDays(4), Text = tr ? "Kargo" : ar ? "الطرد" : "Parcel" },
                new Entry { Date = day.AddDays(20), Text = tr ? "Kira" : ar ? "الإيجار" : "Rent" },
            };
            if (scene != "day") return;
            fake.Add(new Entry { Date = day, Reminder = true, Time = IslandTime.Time(day.AddHours(9), CultureInfo.CurrentCulture), Text = tr ? "Dişçi" : ar ? "طبيب الأسنان" : "Dentist", Done = true });
            fake.Add(new Entry { Date = day, Reminder = true, Time = IslandTime.Time(day.AddHours(22), CultureInfo.CurrentCulture), Text = tr ? "Annemi ara, doğum günü planını konuşalım" : ar ? "اتصل بأمي لنتحدث عن خطة عيد الميلاد" : "Call mum about the plans for the birthday party" });
            fake.Add(new Entry { Date = day, Text = tr ? "Süt ve ekmek al" : ar ? "اشتر الحليب والخبز" : "Buy milk and bread" });
        }
    }
}
