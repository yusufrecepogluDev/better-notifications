using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>
    /// The page of the island for a to-do list and short notes, one box and one list each. The box is a single line, so the
    /// quick note is kept as short notes: one line of NoteStore.Note each.
    /// </summary>
    sealed class NotesPanel : IslandPanel
    {
        public const int Tab = 1, Undo = 2, Clear = 3, Box = 4, Preview = 5, Line = 6, Check = 7, Remove = 8, Empty = 9, Loading = 10, DropDay = 11, Full = 12;
        const float Least = 34, Cross = 28, LineHeight = 17, ListMost = 228, TextLeft = 36, TextWidth_ = PanelLayout.Width - 2 * TextLeft;
        const int LinesMost = 6;

        public sealed class Row
        {
            /// <summary>What the buttons of the row stand for: the id of a to-do, or a note's place and words.</summary>
            public object Key;
            public string Text, Sub = "";
            public bool Done, Overdue;
            /// <summary>The text as it is drawn: wrapped, so that all of it can be read.</summary>
            public string[] Lines;
            internal float Height;
        }

        NoteService source;
        Func<TimeZoneInfo> zone;                // asked every time: it changes when the user travels
        Func<DateTime> now;
        readonly Func<TimeSpan> uptime;
        readonly IslandTextField todo = new IslandTextField { MaxLength = 200 }, note = new IslandTextField { MaxLength = 180 };
        int tab;                                // 0 to-dos, 1 notes
        public IslandTextField Field { get { return tab == 0 ? todo : note; } }
        public string PreviewText = "";
        Func<string> preview;                   // makes it anew: it says "press Enter" only while the box has the keyboard
        public List<Row> Shown = new List<Row>();
        readonly int[] first = { int.MaxValue, int.MaxValue };      // too far means the end: the newest
        int lastFirst;                          // how far the list scrolls, as laid out last
        When offered;                           // what the line under the box says, and for which text
        string offeredFor;
        string removed;                         // the last note that was removed, and where it was
        int removedAt;
        string order;                           // of the rows, and since when
        TimeSpan moved = TimeSpan.FromDays(-1);     // long ago
        string dropped;                         // the to-do line whose day the user did not want
        TimeSpan crossed = TimeSpan.FromDays(-1);
        readonly bool[] restored = new bool[2];
        DateTime laidDay;
        List<Todo> fakeTodos;
        string fakeNote;
        bool fakeLoading;

        static readonly Stopwatch Since = Stopwatch.StartNew();

        public NotesPanel() : this(null, () => TimeZoneInfo.Local, () => DateTime.UtcNow, () => Since.Elapsed) { }

        public NotesPanel(NoteService source, Func<TimeZoneInfo> zone, Func<DateTime> now, Func<TimeSpan> uptime)
        {
            this.zone = zone;
            this.now = now;
            this.uptime = uptime;
            Hints();
            todo.Changed += () => Typed(0);
            note.Changed += () => Typed(1);
            todo.Submitted += () => SaveTodo();
            note.Submitted += SaveNote;
            Use(source);
        }

        void Hints() { todo.Hint = Lang.T("notes.hint.todo"); note.Hint = Lang.T("notes.hint.note"); }

        void Use(NoteService s)
        {
            if (source != null) source.Changed -= OnChanged;
            source = s;
            if (source != null) source.Changed += OnChanged;
        }

        IslandTextField Box_(int which) { return which == 0 ? todo : note; }

        void Typed(int which)
        {
            if (Store != null) Store.SetDraft(which, Box_(which).Text);
            OnChanged();
        }

        /// <summary>Once, when the saved file is in: the boxes get what was left in them, unless something new is there.</summary>
        void Restore()
        {
            if (Store == null || Store.Loading) return;
            for (int i = 0; i < 2; i++)
            {
                if (restored[i]) continue;
                restored[i] = true;
                if (Box_(i).Text.Length == 0) Box_(i).Text = Store.Draft(i);
                else Store.SetDraft(i, Box_(i).Text);
            }
        }

        NoteStore Store { get { return source == null ? null : source.Store; } }
        DateTime Today { get { return TimeZoneInfo.ConvertTimeFromUtc(now(), zone()).Date; } }

        public override void Start() { if (source == null) Use(NoteService.Current); }
        public override void SettingsChanged(Settings s) { Hints(); }
        public override void Dispose() { Use(null); }
        public override void Closed() { first[0] = first[1] = int.MaxValue; order = null; }

        /// <summary>Only while the page is open: at midnight "tomorrow" becomes today, and a day passes.</summary>
        public override int TickMs { get { return 20000; } }
        public override void Tick() { if (Today != laidDay) OnChanged(); }

        /// <summary>A list with ticks.</summary>
        public override void DrawIcon(Graphics g, RectangleF r, Color c)
        {
            using (var pen = new Pen(c, Math.Max(1.4f, r.Width * .09f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                for (int i = 0; i < 3; i++)
                {
                    float y = r.Y + r.Height * (.2f + .3f * i), x = r.X + r.Width * .08f;
                    bool rtl = Lang.RightToLeft;
                    Func<float, float> at = v => rtl ? r.Right - (v - r.X) : v;
                    g.DrawLines(pen, new[] { new PointF(at(x), y), new PointF(at(x + r.Width * .08f), y + r.Height * .07f), new PointF(at(x + r.Width * .22f), y - r.Height * .08f) });
                    g.DrawLine(pen, at(r.X + r.Width * .46f), y, at(r.X + r.Width * .92f), y);
                }
        }

        // ------------------------------------------------------------------ saving

        /// <returns>the day in the line and the rest of its words, or null if there is no day or nothing else</returns>
        When Understood()
        {
            if (todo.Text.Trim().Length == 0) return null;
            var w = WhenText.ParseDay(todo.Text, now(), Lang.Code, zone());
            if (w == null || w.Text.Length == 0) return null;
            // a to-do has no time of day: one that was typed stays in the words, so it is not lost
            if (WhenText.Parse(todo.Text, now(), Lang.Code, zone()) != null) w.Text = todo.Text.Trim();
            return w;
        }

        /// <summary>The user wants this line as it is. That holds while it only gets longer.</summary>
        bool Dropped()
        {
            if (dropped != null && !todo.Text.StartsWith(dropped, StringComparison.Ordinal)) dropped = null;
            return dropped != null;
        }

        /// <summary>Enter, or a click on the line under the box: a day is saved only as that line showed it.</summary>
        bool SaveTodo()
        {
            string text = todo.Text.Trim();
            if (Store == null || text.Length == 0) return false;
            var found = Dropped() ? null : Understood();
            if (found != null)
            {
                if (offered == null || offeredFor != todo.Text || offered.Local != found.Local || offered.Text != found.Text) { OnChanged(); return false; }
                order = null;       // the new row is the user's own doing: nothing has to settle
                Store.Add(offered.Text, offered.Local);
            }
            else { order = null; Store.Add(text, (DateTime?)null); }
            todo.Text = "";
            dropped = null;
            Added(0);
            return true;
        }

        /// <summary>The note's lines, blank ones too: they stay in the file as they are, they are just not rows.</summary>
        static List<string> Split(string all) { return all.Length == 0 ? new List<string>() : all.Split('\n').ToList(); }

        void SaveNote()
        {
            string text = note.Text.Trim();
            if (Store == null || text.Length == 0) return;
            order = null;       // as in SaveTodo
            Store.ChangeNote(all => all.Length == 0 ? text : all + "\n" + text);
            note.Text = "";
            Added(1);
        }

        void Added(int which)
        {
            first[which] = int.MaxValue;        // to where the new one is
            Store.SetDraft(which, "");
            offered = null;
            OnChanged();
        }

        // ------------------------------------------------------------------ the list

        string DayName(DateTime day, DateTime today)
        {
            return day == today ? Lang.T("rem.today") : day == today.AddDays(1) ? Lang.T("rem.tomorrow")
                : IslandTime.Date(day, day.Year == today.Year ? "island.clock.pattern" : "rem.dateyear");
        }

        List<Row> Rows(float k)
        {
            var list = new List<Row>();
            DateTime today = Today;
            using (var f = new Font("Segoe UI", IslandCanvas.Body * k, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                if (tab == 0)
                {
                    var all = fakeTodos ?? (Store == null ? (IList<Todo>)new List<Todo>() : Store.Todos);
                    foreach (var t in all)
                    {
                        var r = new Row { Key = t.Id, Text = t.Text, Done = t.Done, Lines = Wrap(OneLine(t.Text), f, TextWidth_ * k) };
                        if (t.Day.HasValue)
                        {
                            r.Overdue = !t.Done && t.Day.Value < today;
                            r.Sub = DayName(t.Day.Value, today);
                            if (r.Overdue) r.Sub = Lang.T("notes.overdue", r.Sub);
                        }
                        r.Height = Math.Max(38, r.Lines.Length * LineHeight + (r.Sub.Length > 0 ? 16 : 0) + 8);
                        list.Add(r);
                    }
                    return list;
                }
                var lines = Split(fakeNote ?? (Store == null ? "" : Store.Note));
                for (int i = 0; i < lines.Count; i++)
                {
                    if (lines[i].Trim().Length == 0) continue;
                    var r = new Row { Key = Tuple.Create(i, lines[i]), Text = lines[i], Lines = Wrap(OneLine(lines[i]), f, TextWidth_ * k) };
                    r.Height = Math.Max(Least, r.Lines.Length * LineHeight + 12);
                    list.Add(r);
                }
            }
            return list;
        }

        static string OneLine(string s) { return s.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').TrimEnd(); }

        const int Longest = 600;        // more letters than any line holds: not worth measuring

        static bool Fits(string s, Font f, float width) { return s.Length <= Longest && TextRun.Measure(s, f) <= width; }

        /// <summary>The first letters of a text that is too wide, as many as fit with "\u2026" after them.</summary>
        static string Shorten(string text, Func<string, bool> fits)
        {
            var cuts = StringInfo.ParseCombiningCharacters(text.Length > Longest ? text.Substring(0, Longest) : text);
            int lo = 0, hi = cuts.Length;
            while (hi - lo > 1) { int mid = (lo + hi) / 2; if (fits(text.Substring(0, cuts[mid]) + "\u2026")) lo = mid; else hi = mid; }
            return (lo < cuts.Length ? text.Substring(0, cuts[lo]).TrimEnd() : "") + "\u2026";
        }

        /// <summary>Words to lines; a word wider than a line is cut between its letters. What the last line cannot hold is marked with "…".</summary>
        static string[] Wrap(string text, Font f, float width)
        {
            var lines = new List<string>();
            int from = 0;
            while (from < text.Length && lines.Count < LinesMost - 1 && (text.Length - from > Longest || !Fits(text.Substring(from), f, width)))
            {
                var cuts = StringInfo.ParseCombiningCharacters(text.Substring(from, Math.Min(Longest, text.Length - from)));
                int lo = 1, hi = cuts.Length;       // how many letters fit
                while (hi - lo > 1) { int mid = (lo + hi) / 2; if (TextRun.Measure(text.Substring(from, cuts[mid]), f) <= width) lo = mid; else hi = mid; }
                int end = from + (lo < cuts.Length ? cuts[lo] : Math.Min(Longest, text.Length - from)), space = text.LastIndexOf(' ', Math.Min(end, text.Length - 1), Math.Min(end, text.Length - 1) - from + 1);
                if (space > from) end = space;
                lines.Add(text.Substring(from, end - from).TrimEnd());
                from = end;
                while (from < text.Length && text[from] == ' ') from++;
            }
            string rest = text.Substring(from);
            if (rest.Length > 0 || lines.Count == 0) lines.Add(Fits(rest, f, width) ? rest : Shorten(rest, s => Fits(s, f, width)));
            return lines.ToArray();
        }

        // ------------------------------------------------------------------ layout

        public override float Build(PanelLayout l)
        {
            float w = PanelLayout.Width, y = 0;
            laidDay = Today;
            Restore();
            Shown = Rows(l.K);

            // the tabs and, at the far side, undo and clear: they stay where they are while the list changes
            float cell = 92;
            l.Add(Tab, 0, 0, y, cell, 26);
            l.Add(Tab, 1, cell + 4, y, cell, 26);
            var undo = l.Add(Undo, 0, w - 28, y, 28, 26);
            undo.Enabled = fake ? tab == 0 : Store != null && (tab == 0 ? Store.CanUndo : removed != null);
            if (tab == 0)
            {
                float cw = Math.Min(w - 2 * cell - 40, IslandCanvas.TextWidth(Lang.T("notes.clear"), IslandCanvas.Small, false, l.K) / l.K + 16);
                l.Add(Clear, 0, w - 32 - cw, y, cw, 26).Enabled = Shown.Any(r => r.Done);
            }
            y += 30;
            l.Field(Box, Field, 0, y, w, 32);
            y += 36;

            PreviewText = "";
            offered = null;
            if (Field.WasCut) { l.Text(Full, 0, 0, y, w, 20); y += 22; }
            var found = tab == 0 ? Understood() : null;
            if (found != null)
            {
                if (Dropped())
                {
                    // the line stays where it is, so nothing moves under the mouse
                    string typed = todo.Text.Trim();
                    preview = () => PreviewLine("", typed, w, l.K);
                    l.Add(Preview, 0, 0, y, w, 24).KeepsTyping = true;
                }
                else
                {
                    offered = found; offeredFor = todo.Text;
                    string day = DayName(found.Local, laidDay) + " \u00B7 ";
                    preview = () => PreviewLine(day, found.Text, w - Cross - 2, l.K);
                    l.Add(Preview, 0, 0, y, w - Cross - 2, 24).KeepsTyping = true;
                    l.Add(DropDay, 0, w - Cross, y, Cross, 24).KeepsTyping = true;
                }
                PreviewText = preview();
                y += 28;
            }
            bool loading = fakeLoading || Store != null && Store.Loading;
            if (loading) { l.Text(Loading, 0, 0, y, w, 20); y += 22; }

            string ids = tab + " " + string.Join(" ", Shown.Select(r => r.Key.ToString()));
            if (order != null && order != ids && order[0] == ids[0]) moved = uptime();
            order = ids;
            if (Shown.Count == 0 && loading) return y;
            if (Shown.Count == 0) { l.Text(Empty, 0, 0, y, w, PanelLayout.Row); return y + PanelLayout.Row; }

            float room = Math.Max(Least, Math.Min(ListMost, l.MostHeight - y));
            lastFirst = Shown.Count - 1;
            for (float sum = Shown[lastFirst].Height; lastFirst > 0 && sum + Shown[lastFirst - 1].Height <= room; ) sum += Shown[--lastFirst].Height;
            int from = first[tab] = Math.Max(0, Math.Min(first[tab], lastFirst));
            float used = 0;
            for (int i = from; i < Shown.Count && (i == from || used + Shown[i].Height <= room); i++)
            {
                var r = Shown[i];
                float h = r.Height;
                l.Text(Line, i, 0, y, w, h - 2).Tag = r.Key;
                float top = tab == 0 ? y + (h - 2 - 28) / 2 : y + 3;
                if (tab == 0) l.Add(Check, i, 2, top, 28, 28).Tag = r.Key;
                l.Add(Remove, i, w - 30, top, 28, 28).Tag = r.Key;
                y += h;
                used += h;
            }
            return y;
        }

        /// <summary>The line under the box. The day comes first and the hint stays: only the words are cut.</summary>
        string PreviewLine(string day, string text, float width, float k)
        {
            using (var f = new Font("Segoe UI", 12.5f * k, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                string key = todo.Focused ? "rem.set" : "rem.click";
                Func<string, string> line = t => Lang.T(key, day + t);
                float room = (width - 20) * k;
                text = OneLine(text);
                if (!Fits(line(text), f, room)) text = Shorten(text, t => Fits(line(t), f, room));
                return line(text);
            }
        }

        // ------------------------------------------------------------------ drawing

        public override void Draw(IslandCanvas c, PanelLayout l)
        {
            foreach (var it in l.Items)
            {
                var r = it.Rect;
                switch (it.Id)
                {
                    case Tab:
                        if (it.Index == tab || c.Lit(it)) c.Plate(r, it.Index == tab ? 48 : 24, 8);
                        c.Label(Lang.T(it.Index == 0 ? "notes.todos" : "notes.notes"), Pad(c, r, 6), 12.5f, it.Index == tab, it.Index == tab ? 240 : 160, true);
                        break;
                    case Undo: DrawUndo(c, it); break;
                    case Clear:
                        if (c.Lit(it)) c.Plate(r, 32, 8);
                        c.Label(Lang.T("notes.clear"), Pad(c, r, 4), IslandCanvas.Small, false, !it.Enabled ? 70 : c.Lit(it) ? 240 : 170, true);
                        break;
                    case Box: c.Field(it); break;
                    case Preview:
                        c.Plate(r, c.Lit(it) ? 44 : 22, 8);
                        PreviewText = preview();
                        c.Label(PreviewText, Pad(c, r, 10), 12.5f, false, 240);
                        break;
                    case DropDay: DrawCross(c, it); break;
                    case Full: c.Label(Lang.T("notes.full", Field.MaxLength), r, IslandCanvas.Small, false, 220, true); break;
                    case Loading: c.Label(Lang.T("notes.loading"), r, IslandCanvas.Small, false, 140, true); break;
                    case Empty: c.Label(Lang.T(tab == 0 ? "notes.empty.todo" : "notes.empty.note"), r, IslandCanvas.Body, false, 150, true); break;
                    case Line: DrawRow(c, it, Shown[it.Index]); break;
                    case Check: DrawCheck(c, it, Shown[it.Index].Done); break;
                    case Remove: DrawCross(c, it); break;
                }
            }
        }

        static Rectangle Pad(IslandCanvas c, Rectangle r, float by) { return new Rectangle(r.X + c.S(by), r.Y, r.Width - 2 * c.S(by), r.Height); }

        void DrawRow(IslandCanvas c, Item it, Row row)
        {
            var r = it.Rect;
            if (row.Overdue) c.Fill(r, Color.FromArgb(34, IslandIcons.Alert), 8);
            int side = c.S(TextLeft), x = r.X + (tab == 0 || c.Rtl ? side : c.S(8)), right = r.Right - (tab == 0 || !c.Rtl ? side : c.S(8));
            bool sub = row.Sub.Length > 0;
            if (tab == 1) c.Plate(r, 14, 8);
            int high = row.Lines.Length * c.S(LineHeight) + (sub ? c.S(16) : 0), y = tab == 1 ? r.Y + c.S(5) : r.Y + (r.Height - high) / 2;
            foreach (var line in row.Lines) { c.Label(line, new Rectangle(x, y, right - x, c.S(LineHeight)), IslandCanvas.Body, false, row.Done ? 100 : 235); y += c.S(LineHeight); }
            if (!sub) return;
            var at = new Rectangle(x, y, right - x, c.S(16));
            if (row.Overdue)
            {
                using (var br = new SolidBrush(IslandIcons.Alert)) c.G.FillEllipse(br, c.Rtl ? at.Right - c.S(6) : at.X, at.Y + c.S(5), c.S(6), c.S(6));
                at = new Rectangle(c.Rtl ? at.X : at.X + c.S(10), at.Y, at.Width - c.S(10), at.Height);
            }
            c.Label(row.Sub, at, IslandCanvas.Small, row.Overdue, row.Done ? 80 : row.Overdue ? 240 : 150);
        }

        static void DrawCheck(IslandCanvas c, Item it, bool done)
        {
            if (c.Lit(it)) c.Plate(it.Rect, 30, 8);
            var m = c.Middle(it.Rect, 15);
            if (done) c.Fill(m, Color.FromArgb(70, c.Accent), 4);
            using (var p = LayeredForm.Round(m, 4 * c.K)) using (var pen = new Pen(IslandCanvas.White(done ? 90 : 170), Math.Max(1.2f, 1.3f * c.K))) c.G.DrawPath(pen, p);
            if (done) c.Icon(Glyph.Check, it.Rect, 12, IslandCanvas.White(235));
        }

        static void DrawCross(IslandCanvas c, Item it)
        {
            if (c.Lit(it)) c.Plate(it.Rect, 32, 8);
            var m = c.Middle(it.Rect, 9);
            using (var pen = new Pen(IslandCanvas.White(c.Lit(it) ? 240 : 130), Math.Max(1.3f, 1.4f * c.K)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                c.G.DrawLine(pen, m.X, m.Y, m.Right, m.Bottom);
                c.G.DrawLine(pen, m.Right, m.Y, m.X, m.Bottom);
            }
        }

        /// <summary>An arrow that turns back.</summary>
        static void DrawUndo(IslandCanvas c, Item it)
        {
            if (c.Lit(it)) c.Plate(it.Rect, 32, 8);
            var m = c.Middle(it.Rect, 14);
            bool rtl = c.Rtl;
            Func<float, float, PointF> p = (x, y) => new PointF(m.X + m.Width * (rtl ? 1 - x : x), m.Y + m.Height * y);
            using (var pen = new Pen(IslandCanvas.White(!it.Enabled ? 60 : c.Lit(it) ? 240 : 180), Math.Max(1.3f, 1.5f * c.K)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                c.G.DrawLines(pen, new[] { p(.34f, .1f), p(.08f, .36f), p(.34f, .62f) });
                c.G.DrawBezier(pen, p(.1f, .36f), p(1.14f, .16f), p(1.14f, .96f), p(.42f, .9f));
            }
        }

        // ------------------------------------------------------------------ input

        public override void Click(Item it)
        {
            if (it == null) return;
            if (it.Id == Tab) { if (tab == it.Index) return; tab = it.Index; order = null; OnChanged(); return; }
            if (Store == null) return;
            if (it.Id == DropDay) { dropped = todo.Text; crossed = uptime(); OnChanged(); return; }
            if (it.Id == Preview)
            {
                if (uptime() - crossed < SettleTime) return;        // the cross was there a moment ago
                if (SaveTodo()) moved = uptime();                   // the line is gone and the rows have moved up
                return;
            }
            // not while rows have just moved under the mouse: the second click of a double click would take the next one
            if (it.Id != Check && it.Id != Remove && it.Id != Undo && it.Id != Clear || uptime() - moved < SettleTime) return;
            if (it.Id == Undo) UndoLast();
            else if (it.Id == Clear) { if (!Store.ClearDone()) return; }
            else if (tab == 0)
            {
                // by what it was made for, not by its place
                var t = Store.Todos.FirstOrDefault(x => x.Id == it.Tag as string);
                if (t == null) return;
                if (it.Id == Check) Store.SetDone(t.Id, !t.Done); else Store.Remove(t.Id);
            }
            else
            {
                var key = it.Tag as Tuple<int, string>;
                if (key == null || it.Id != Remove) return;
                if (!Store.ChangeNote(all =>
                {
                    var lines = Split(all);
                    int at = key.Item1 < lines.Count && lines[key.Item1] == key.Item2 ? key.Item1 : lines.IndexOf(key.Item2);
                    if (at < 0) return null;
                    removed = key.Item2; removedAt = at;
                    lines.RemoveAt(at);
                    return string.Join("\n", lines);
                })) return;
            }
            if (it.Id != Check) { moved = uptime(); order = null; }
            OnChanged();
        }

        void UndoLast()
        {
            if (tab == 0) { Store.Undo(); return; }
            if (removed == null) return;
            Store.ChangeNote(all =>
            {
                var lines = Split(all);
                lines.Insert(Math.Min(removedAt, lines.Count), removed);
                removed = null;
                return string.Join("\n", lines);
            });
        }

        public override bool Wheel(Item it, int steps) { return Scroll(ref first[tab], lastFirst + 1, 1, steps); }

        // ------------------------------------------------------------------ pictures

        bool fake;
        public override string[] Scenes { get { return new[] { "empty", "typing", "list", "notes", "loading", "full" }; } }

        public override void Fake(string scene)
        {
            var at = new DateTime(2030, 3, 14, 21, 7, 0, DateTimeKind.Utc);
            now = () => at;
            zone = () => TimeZoneInfo.Utc;
            fake = true;
            Hints();
            bool tr = Lang.Code == "tr", ar = Lang.Code == "ar";
            tab = scene == "notes" ? 1 : 0;
            todo.Text = scene == "typing" ? tr ? "yarın süt al" : ar ? "اشتر الخبز" : "buy milk tomorrow" : "";
            if (scene == "full") todo.Insert(string.Join(" ", Enumerable.Repeat(tr ? "uzun" : ar ? "طويل" : "long", 60)));
            fakeTodos = new List<Todo>();
            fakeNote = "";
            fakeLoading = scene == "loading";
            var day = at.Date;
            if (scene == "list" || scene == "typing")
            {
                fakeTodos.Add(new Todo { Id = "1", Text = tr ? "Faturayı öde" : ar ? "ادفع الفاتورة" : "Pay the bill", Day = day.AddDays(-2) });
                fakeTodos.Add(new Todo { Id = "2", Text = tr ? "Süt ve ekmek al" : ar ? "اشتر الحليب والخبز" : "Buy milk and bread", Day = day });
                fakeTodos.Add(new Todo { Id = "3", Text = tr ? "Kargoyu teslim et" : ar ? "سلّم الطرد 📦" : "Drop off the parcel 📦", Done = true });
                fakeTodos.Add(new Todo { Id = "4", Text = tr ? "Balkondaki çiçekleri sula, toprağı kuruysa gübre de ver" : ar ? "اسق النباتات على الشرفة وأضف السماد إذا كانت التربة جافة" : "Water the plants on the balcony and feed them if the soil is dry", Day = day.AddDays(9) });
            }
            if (scene == "notes")
                fakeNote = (tr ? "Wifi şifresi buzdolabının üstünde" : ar ? "كلمة سر الشبكة على الثلاجة" : "The wifi password is on the fridge")
                    + "\n" + (tr ? "Hediye fikirleri: termos, atkı, yapboz, mutfak önlüğü, bir de geçen hafta vitrinde gördüğümüz küçük masa lambası 🎁" : ar ? "أفكار للهدايا: ترمس، وشاح، أحجية، مئزر للمطبخ، والمصباح الصغير الذي رأيناه في الواجهة الأسبوع الماضي 🎁" : "Gift ideas: flask, scarf, puzzle, apron, and the small desk lamp we saw in the shop window last week 🎁")
                    + "\n" + (tr ? "Otopark B2, 41 numara" : ar ? "موقف السيارة B2 رقم 41" : "Parked on B2, space 41");
        }
    }
}
