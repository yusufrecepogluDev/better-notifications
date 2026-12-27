using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Text.RegularExpressions;

namespace BetterNotifications
{
    /// <summary>The page of the island for timers and reminders: one box to type into, the preset timers and what is waiting.</summary>
    sealed class ReminderPanel : IslandPanel
    {
        public const int Box = 1, Preview = 2, Preset = 3, Line = 4, Pause = 5, Cancel = 6, Snooze = 7, Done = 8, Remove = 9, Empty = 10, Head = 11;
        const float RowHeight = 38;
        const int Most = 5;

        public sealed class Entry
        {
            public string Id, Title, Sub;
            public bool Timer, Due, Done, Paused;
        }

        ReminderService source;
        Func<TimeZoneInfo> zone;        // asked every time: it changes when the user travels
        Func<DateTime> now;
        public readonly IslandTextField Field = new IslandTextField { MaxLength = 200 };
        /// <summary>The line under the box, as it was laid out last.</summary>
        public string PreviewText = "";
        /// <summary>All rows, in the order of the page, as laid out last. The items of a row have its place here as their index.</summary>
        public List<Entry> Shown = new List<Entry>();
        List<Entry> fake;
        int first, visible = Most;
        When offered;                   // what the line under the box says, and for which text
        string offeredAt;               // its moment, in words
        string offeredFor;
        string order;                   // of the rows, and since when
        TimeSpan moved = TimeSpan.FromDays(-1);     // long ago
        TimeSpan clickSaved = TimeSpan.FromDays(-1);

        public ReminderPanel() : this(null, () => TimeZoneInfo.Local) { }

        public ReminderPanel(ReminderService source, Func<TimeZoneInfo> zone)
        {
            this.zone = zone;
            now = () => this.source == null ? DateTime.UtcNow : this.source.Now;
            Field.Hint = Lang.T("rem.hint");
            Field.Changed += OnChanged;
            Field.Submitted += Save;
            Use(source);
        }

        void Use(ReminderService s)
        {
            if (source != null) source.Changed -= OnChanged;
            source = s;
            if (source != null) source.Changed += OnChanged;
        }

        public override Glyph Glyph { get { return Glyph.Bell; } }
        public override void Start() { if (source == null) Use(ReminderService.Current); }
        public override void SettingsChanged(Settings s) { Field.Hint = Lang.T("rem.hint"); }
        public override void Dispose() { Use(null); }

        public override void Closed()
        {
            first = 0;
            order = null;
            if (Engine != null && Engine.All.Any(r => r.Done)) Engine.ClearDone();       // ticked off: kept only while it can still be undone
        }

        Reminders Engine { get { return source == null ? null : source.Engine; } }

        /// <summary>Only a running timer changes by the second.</summary>
        public override int TickMs { get { return Engine != null && Engine.Timers.Any(t => !t.Paused) ? 500 : 0; } }
        public override void Tick() { OnChanged(); }       // the time left is worked out when the page is laid out

        /// <summary>A clock, with a red dot while something is due and not dealt with: a card may have been missed.</summary>
        public override void DrawIcon(Graphics g, RectangleF r, Color c)
        {
            DrawClock(g, r, c, Math.Max(1.4f, r.Width * .09f));
            if (Engine == null || !Engine.AnyDue) return;
            float d = r.Width * .42f;
            using (var br = new SolidBrush(IslandIcons.Alert)) g.FillEllipse(br, r.Right - d * .8f, r.Y - d * .2f, d, d);
        }

        static void DrawClock(Graphics g, RectangleF r, Color c, float width)
        {
            using (var pen = new Pen(c, width) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                float mx = r.X + r.Width / 2, my = r.Y + r.Height / 2;
                g.DrawEllipse(pen, r.X + r.Width * .06f, r.Y + r.Height * .06f, r.Width * .88f, r.Height * .88f);
                g.DrawLine(pen, mx, my, mx, my - r.Height * .26f);
                g.DrawLine(pen, mx, my, mx + r.Width * .2f, my);
            }
        }

        // ------------------------------------------------------------------ what is typed

        When Understood()
        {
            if (Field.Text.Trim().Length == 0) return null;
            return WhenText.Parse(Field.Text, now(), Lang.Code, zone()) ?? LengthFirst();
        }

        // What comes again and again, or before something, is not "in so many minutes". The Turkish words are English ones
        // too ("call her back", "once more"), so they count only where the length is not said in English
        static readonly Regex NotAhead = Words(@"ago|before|every|each|daily|weekly|hourly|vorher|avant|antes|prima|назад|قبل", "|前|전");
        static readonly Regex NotAheadTurkish = Words(@"her|hergün|hergun|önce|once|evvel", "");
        static readonly Regex EnglishUnit = new Regex(@"\d ?(?:seconds?|secs?|minutes?|mins?|hours?|hrs?|days?|weeks?|wk|months?)(?![\p{L}\p{M}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static Regex Words(string words, string anywhere)
        {
            return new Regex(@"(?<![\p{L}\p{M}])(?:" + words + @")(?![\p{L}\p{M}])" + anywhere, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        /// <summary>"20 dk \u00E7ay": to the engine a length without "later" may be how long something takes, so here it is only offered.</summary>
        When LengthFirst()
        {
            if (NotAhead.IsMatch(Field.Text) || !EnglishUnit.IsMatch(Field.Text) && NotAheadTurkish.IsMatch(Field.Text)) return null;
            var words = Field.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 2 || !char.IsDigit(words[0][0])) return null;
            for (int n = Math.Min(4, words.Length - 1); n > 0; n--)
            {
                var w = WhenText.Parse(string.Join(" ", words, 0, n), now(), Lang.Code, zone());
                if (w == null || w.Text.Length > 0) continue;
                w.Text = string.Join(" ", words, n, words.Length - n);
                if (WhenText.ParseDay(w.Text, now(), Lang.Code, zone()) != null) return null;      // "20 min tomorrow": which of the two?
                w.Guess = true;
                return w;
            }
            return null;
        }

        /// <summary>
        /// Enter, or a click on the line under the box: saves what that line says. If it says something about another text, or its
        /// time has passed, the line is made again and the next Enter counts.
        /// </summary>
        void Save() { TrySave(); }

        /// <summary>"Press Enter" only while Enter would arrive here.</summary>
        string Offer()
        {
            return Lang.T(Field.Focused ? offered.Guess ? "rem.guess" : "rem.set" : offered.Guess ? "rem.guessclick" : "rem.click", offeredAt);
        }

        bool TrySave()
        {
            if (Engine == null) return false;
            if (offered == null || offeredFor != Field.Text || offered.Utc <= now()) { OnChanged(); return false; }
            order = null;       // the new row is the user's own doing: nothing has to settle
            Engine.Add(offered.Text, offered.Utc);
            Field.Text = "";
            offered = null;
            first = 0;
            OnChanged();
            return true;
        }

        // ------------------------------------------------------------------ the list

        static string Left(TimeSpan t)
        {
            var s = TimeSpan.FromSeconds(Math.Ceiling(t.TotalSeconds));
            return s.TotalHours >= 1 ? (int)s.TotalHours + s.ToString(@"\:mm\:ss") : (int)s.TotalMinutes + s.ToString(@"\:ss");
        }

        static string Name(string text, TimeSpan length) { return text.Length > 0 ? text : Lang.T("rem.timer", (int)Math.Round(length.TotalMinutes)); }
        static string Name(string text) { return text.Length > 0 ? text : Lang.T("rem.reminder"); }

        /// <summary>Due first, then timers, then reminders to come, then what was just ticked off.</summary>
        List<Entry> Entries()
        {
            if (fake != null) return fake;
            var list = new List<Entry>();
            if (Engine == null) return list;
            DateTime at = now();
            var all = Engine.All;
            foreach (var r in source.Rung)
                list.Add(new Entry { Id = r.Id, Timer = true, Due = true, Title = r.Text.Length > 0 ? r.Text : Lang.T("rem.timeronly"), Sub = at - r.Due > TimeSpan.FromMinutes(1) ? Lang.T("rem.due", ReminderService.Moment(r.Due, at, zone())) : Lang.T("rem.timeup") });
            foreach (var r in all.Where(x => !x.Done && x.Due <= at))
                list.Add(new Entry { Id = r.Id, Due = true, Title = Name(r.Text), Sub = Lang.T("rem.due", ReminderService.Moment(r.Due, at, zone())) });
            foreach (var t in Engine.Timers)
                list.Add(new Entry { Id = t.Id, Timer = true, Paused = t.Paused, Title = Name(t.Text, t.Length), Sub = Left(Engine.Left(t)) + (t.Paused ? "  ·  " + Lang.T("rem.paused") : "") });
            foreach (var r in all.Where(x => !x.Done && x.Due > at).Concat(all.Where(x => x.Done)))
                list.Add(new Entry { Id = r.Id, Done = r.Done, Title = Name(r.Text), Sub = ReminderService.Moment(r.Due, at, zone()) });
            return list;
        }

        // ------------------------------------------------------------------ layout

        public override float Build(PanelLayout l)
        {
            float w = PanelLayout.Width, y = 0;
            l.Field(Box, Field, 0, y, w, 32);
            y += 36;

            PreviewText = "";
            offered = null;
            if (Field.Text.Trim().Length > 0)
            {
                var found = Understood();
                bool ok = found != null && found.Utc > now();
                if (ok) { offered = found; offeredFor = Field.Text; offeredAt = ReminderService.Moment(found.Utc, now(), zone()); PreviewText = Offer(); }
                else PreviewText = Lang.T(found == null ? "rem.notime" : "rem.past");
                var line = l.Add(Preview, 0, 0, y, w, 24);
                line.Quiet = !ok;
                line.KeepsTyping = ok;
                y += 28;
            }

            l.Text(Head, 0, 0, y, w, 18);
            y += 20;
            int n = Reminders.Presets.Length;
            float cell = w / n;
            for (int i = 0; i < n; i++) l.Add(Preset, i, i * cell + 1, y, cell - 2, 26);
            y += 32;

            Shown = Entries();
            string ids = string.Join(" ", Shown.Select(e => e.Id));
            if (order != null && order != ids) moved = source.Uptime;
            order = fake == null ? ids : null;
            if (Shown.Count == 0) { l.Text(Empty, 0, 0, y, w, PanelLayout.Row); return y + PanelLayout.Row; }
            visible = Math.Max(1, Math.Min(Most, (int)((l.MostHeight - y) / RowHeight)));
            first = Math.Max(0, Math.Min(first, Shown.Count - visible));
            for (int i = first; i < Math.Min(Shown.Count, first + visible); i++, y += RowHeight)
            {
                var e = Shown[i];
                l.Text(Line, i, 0, y, w, RowHeight - 2);
                // from the far end: remove, done, snooze; a running timer: cancel, pause. A timer that rang needs no remove
                float x = w - 2, top = y + 4;
                if (!(e.Timer && e.Due)) l.Add(e.Timer ? Cancel : Remove, i, x -= 28, top, 28, 28);
                if (e.Timer && !e.Due) l.Add(Pause, i, x -= 30, top, 28, 28);
                else l.Add(Done, i, x -= 30, top, 28, 28);
                if (e.Due) l.Add(Snooze, i, x -= 36, top, 34, 28);
                foreach (var b in l.Items) if (b.Index == i && b.Id >= Pause && b.Id <= Remove) b.Tag = e.Id;
            }
            return y;
        }

        // ------------------------------------------------------------------ drawing

        public override void Draw(IslandCanvas c, PanelLayout l)
        {
            foreach (var it in l.Items)
            {
                var r = it.Rect;
                switch (it.Id)
                {
                    case Box: c.Field(it); break;
                    case Preview:
                        if (!it.Quiet && offered != null) PreviewText = Offer();      // the keyboard may have come or gone since
                        if (!it.Quiet) c.Plate(r, c.Lit(it) ? 44 : 22, 8);
                        c.Label(PreviewText, new Rectangle(r.X + c.S(10), r.Y, r.Width - c.S(20), r.Height), 12.5f, false, it.Quiet ? 140 : 240);
                        break;
                    case Head: c.Label(Lang.T("rem.minutes"), r, IslandCanvas.Small, false, 140); break;
                    case Preset:
                        c.Plate(r, c.Lit(it) ? 44 : 20, 8);
                        c.Label(Reminders.Presets[it.Index].ToString(), r, 12.5f, true, 235, true);
                        break;
                    case Empty: c.Label(Lang.T("rem.empty"), r, IslandCanvas.Body, false, 150, true); break;
                    case Line: DrawLine(c, l, it); break;
                    case Pause: c.Quiet(it, Shown[it.Index].Paused ? Glyph.Play : Glyph.Pause, 13); break;
                    case Done: c.Quiet(it, Glyph.Check, 14, Shown[it.Index].Done); break;
                    case Cancel: case Remove: DrawCross(c, it); break;
                    case Snooze:
                        c.Plate(r, c.Lit(it) ? 52 : 28, 8);
                        c.Label("+" + ReminderService.SnoozeMinutes, r, 12, true, 235, true);
                        break;
                }
            }
        }

        void DrawLine(IslandCanvas c, PanelLayout l, Item it)
        {
            var e = Shown[it.Index];
            var r = it.Rect;
            if (e.Due) c.Fill(r, Color.FromArgb(46, IslandIcons.Alert), 8);
            // the text ends where the buttons of this row begin
            var buttons = l.Items.Where(b => b.Index == it.Index && b.Id >= Pause && b.Id <= Remove).ToList();
            int left = c.Rtl ? buttons.Max(b => b.Rect.Right) + c.S(6) : r.X + c.S(30), right = c.Rtl ? r.Right - c.S(30) : buttons.Min(b => b.Rect.X) - c.S(6);
            var mark = c.Middle(new Rectangle(c.Rtl ? r.Right - c.S(28) : r.X + c.S(4), r.Y, c.S(22), r.Height), 14);
            var ink = e.Due ? IslandIcons.Alert : IslandCanvas.White(e.Done || e.Paused ? 90 : 170);
            if (e.Timer) DrawClock(c.G, mark, ink, Math.Max(1.2f, 1.3f * c.K));
            else IslandIcons.Draw(c.G, Glyph.Bell, mark, ink, false, e.Due);
            c.Label(e.Title, new Rectangle(left, r.Y + c.S(2), right - left, c.S(18)), IslandCanvas.Body, false, e.Done ? 110 : 240);
            c.Label(e.Sub, new Rectangle(left, r.Y + c.S(19), right - left, c.S(16)), IslandCanvas.Small, false, e.Done ? 80 : e.Due ? 220 : 150);
        }

        static void DrawCross(IslandCanvas c, Item it)
        {
            if (c.Lit(it)) c.Plate(it.Rect, 32, 8);
            var m = c.Middle(it.Rect, 9);
            using (var pen = new Pen(IslandCanvas.White(c.Lit(it) ? 240 : 150), Math.Max(1.3f, 1.4f * c.K)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                c.G.DrawLine(pen, m.X, m.Y, m.Right, m.Bottom);
                c.G.DrawLine(pen, m.Right, m.Y, m.X, m.Bottom);
            }
        }

        // ------------------------------------------------------------------ input

        public override void Click(Item it)
        {
            if (it == null || Engine == null) return;
            // the line under the box is gone after a click saved it, and all below has moved up
            if (source.Uptime - clickSaved < SettleTime) return;
            if (it.Id == Preview) { if (TrySave()) clickSaved = source.Uptime; return; }
            if (it.Id == Preset)
            {
                // Words in the box without a time are the timer's name
                string name = Understood() == null ? Field.Text.Trim() : "";
                order = null;       // as in Save: pause right after must work
                Engine.StartTimer(TimeSpan.FromMinutes(Reminders.Presets[it.Index]), name);
                if (name.Length > 0) Field.Text = "";
                first = 0;
            }
            else
            {
                // by what it was made for, not by its place; and not while rows have just jumped under the mouse
                string id = it.Tag as string;
                var e = Shown.Find(x => x.Id == id);
                if (e == null || it.Id < Pause || source.Uptime - moved < SettleTime) return;
                switch (it.Id)
                {
                    case Pause: if (e.Paused) Engine.Resume(e.Id); else Engine.Pause(e.Id); break;
                    case Cancel: Engine.Cancel(e.Id); break;
                    case Snooze: source.Snooze(e.Id); break;
                    case Done: if (e.Done) Engine.SetDone(e.Id, false); else source.Done(e.Id, e.Timer); break;
                    case Remove: source.Forget(e.Id); Engine.Remove(e.Id); break;
                }
            }
            OnChanged();
        }

        public override bool Wheel(Item it, int steps) { return Scroll(ref first, Shown.Count, visible, steps); }

        // ------------------------------------------------------------------ pictures

        public override string[] Scenes { get { return new[] { "empty", "typing", "guess", "notime", "list", "due" }; } }

        public override void Fake(string scene)
        {
            var at = new DateTime(2030, 3, 14, 21, 7, 0, DateTimeKind.Utc);
            now = () => at;
            zone = () => TimeZoneInfo.Utc;
            Field.Hint = Lang.T("rem.hint");
            bool tr = Lang.Code == "tr", ar = Lang.Code == "ar";
            Field.Text = scene == "typing" ? tr ? "yarın 9'da dişçi" : ar ? "بعد 20 دقيقة شاي" : "tea in 20 min"
                : scene == "guess" ? tr ? "yarın akşam yemek" : "dinner tomorrow evening"
                : scene == "notime" ? tr ? "annemi ara" : ar ? "اتصل بأمي" : "call mum" : "";
            fake = new List<Entry>();
            if (scene != "list" && scene != "due") return;
            string tea = tr ? "Çay" : ar ? "شاي" : "Tea", wash = tr ? "Çamaşırları makineden al, maç başlamadan" : ar ? "أخرج الغسيل من الغسالة قبل بدء المباراة" : "Take the washing out of the machine before the match begins",
                dentist = tr ? "Dişçi" : ar ? "طبيب الأسنان" : "Dentist";
            if (scene == "due")
            {
                fake.Add(new Entry { Id = "1", Timer = true, Due = true, Title = tea, Sub = Lang.T("rem.timeup") });
                fake.Add(new Entry { Id = "2", Due = true, Title = wash, Sub = Lang.T("rem.due", ReminderService.Moment(at.AddMinutes(-7), at, zone())) });
            }
            fake.Add(new Entry { Id = "3", Timer = true, Title = tea, Sub = "4:12" });
            fake.Add(new Entry { Id = "4", Timer = true, Paused = true, Title = Lang.T("rem.timer", 15), Sub = "11:40  ·  " + Lang.T("rem.paused") });
            fake.Add(new Entry { Id = "5", Title = dentist, Sub = ReminderService.Moment(at.AddHours(12), at, zone()) });
            fake.Add(new Entry { Id = "6", Done = true, Title = wash, Sub = ReminderService.Moment(at.AddDays(8), at, zone()) });
        }
    }
}
