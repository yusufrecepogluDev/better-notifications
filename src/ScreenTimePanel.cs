using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>The island's page "time": how long each app was in front, today and in seven days. See ScreenTime.</summary>
    sealed class ScreenTimePanel : IslandPanel
    {
        public const int TodayId = 1, WeekId = 2, BarId = 3, RowId = 4, DeleteId = 5, SayId = 6, EmptyId = 7, HiddenId = 8, IconId = 9, TimeId = 10;
        const int Tiles = 34, Bars = 76, Top = Tiles + 8 + Bars + 6, High = 28, Shown = 5, Foot = 26, TimeWide = 92;

        /// <summary>A row keeps its object while the page is open, whatever its time, so that the list can tell it again.</summary>
        sealed class Line { public string Id, Name; public Bitmap Icon; public long Ms; public bool Gone; }

        ScreenTime service;
        ScreenView view;
        readonly SteadyList<Line> rows;
        readonly Dictionary<string, Line> lines = new Dictionary<string, Line>(StringComparer.Ordinal);
        readonly HashSet<string> asked = new HashSet<string>(StringComparer.Ordinal);       // pictures being read, or read
        readonly SureClick sure;
        List<Line> listed = new List<Line>();
        bool week, hide, listening, loading;
        string fakeSay;
        bool undeleted;           // in a picture
        int opening;
        public Func<long> Uptime = Recent.Ticks;

        public ScreenTimePanel() : this(null) { }

        public ScreenTimePanel(ScreenTime service)
        {
            this.service = service;
            sure = new SureClick(() => Uptime());
            rows = new SteadyList<Line>(() => listed, Shown);
        }

        bool Visible { get { return !hide || Host.CaptureProtected; } }

        /// <summary>An hourglass.</summary>
        public override void DrawIcon(Graphics g, RectangleF r, Color c)
        {
            var mode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(c, Math.Max(1.3f, r.Width * .09f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                Func<float, float, PointF> at = (x, y) => new PointF(r.X + r.Width * x, r.Y + r.Height * y);
                g.DrawLine(pen, at(.16f, .08f), at(.84f, .08f));
                g.DrawLine(pen, at(.16f, .92f), at(.84f, .92f));
                g.DrawLines(pen, new[] { at(.26f, .08f), at(.26f, .28f), at(.74f, .72f), at(.74f, .92f) });
                g.DrawLines(pen, new[] { at(.74f, .08f), at(.74f, .28f), at(.26f, .72f), at(.26f, .92f) });
            }
            g.SmoothingMode = mode;
        }

        public override void Start() { if (service == null) service = ScreenTime.Current; }
        public override void SettingsChanged(Settings s) { hide = s.HideFromCapture; }

        public override void Opened()
        {
            opening++;
            rows.ToTop();
            if (service == null) return;
            if (!listening) { listening = true; service.Changed += More; }
            Look();
        }

        public override void Closed()
        {
            opening++;
            if (service != null && listening) service.Changed -= More;
            listening = false;
            rows.Closed();
            sure.Drop();
            if (service == null) return;
            view = null; listed = new List<Line>();
            lines.Clear(); asked.Clear();
        }

        public override void Dispose() { Closed(); }

        void More() { Look(); OnChanged(); }

        void Look()
        {
            loading = service.Loading;
            view = service.Read();
            Sort();
        }

        void Sort()
        {
            listed = (week ? view.WeekApps : view.TodayApps).Where(r => r.Ms >= 1000).Select(r =>
            {
                Line line;
                if (!lines.TryGetValue(r.App.Id, out line)) lines[r.App.Id] = line = new Line { Id = r.App.Id };
                line.Name = r.App.Name; line.Ms = r.Ms;
                return line;
            }).ToList();
            foreach (var line in lines.Values) line.Gone = !listed.Contains(line);
            rows.Changed();
            if (service == null) return;
            // The pictures of the first ones; read on another thread, once
            foreach (var r in (week ? view.WeekApps : view.TodayApps).Take(Shown * 4))
            {
                string id = r.App.Id, path = r.App.Path;
                if (path.Length == 0 || !asked.Add(id)) continue;
                int now = opening;
                service.Run(() =>
                {
                    var icon = WindowsTasks.PictureOf(path);
                    if (icon != null) Post(() => { Line line; if (now != opening || !lines.TryGetValue(id, out line)) { icon.Dispose(); return; } line.Icon = icon; OnChanged(); });
                });
            }
        }

        public override void MouseOver(bool over)
        {
            rows.MouseOver(over);
            if (!over) OnChanged();
        }

        public override int TickMs { get { return service == null ? 0 : sure.About != null ? 250 : 10000; } }

        public override void Tick()
        {
            bool had = sure.About != null;
            if (had && !sure.Lapse()) return;
            Look();
            OnChanged();
        }

        // ------------------------------------------------------------------ layout

        string Say()
        {
            if (sure.About != null) return Lang.T("island.time.sure");
            if (fakeSay != null) return fakeSay;
            if (service == null) return null;
            return service.NotDeleted ? Lang.T("island.clipboard.notdeleted") : service.Broken ? Lang.T("island.shelf.unsaved") : null;
        }

        public override float Build(PanelLayout l)
        {
            float w = PanelLayout.Width, half = (w - 8) / 2;
            if (!Visible) { l.Text(HiddenId, 0, 0, 0, w, High); return High; }
            l.Add(TodayId, 0, 0, 0, half, Tiles);
            l.Add(WeekId, 0, half + 8, 0, half, Tiles);
            for (int i = 0; i < 7; i++) l.Text(BarId, i, i * w / 7, Tiles + 8, w / 7, Bars);
            int room = Math.Max(1, Math.Min(Shown, (int)((l.MostHeight - Top - Foot) / High)));
            float foot = Top + room * High;                   // always as high, so that a longer list moves nothing
            var slots = view == null ? new Line[0] : rows.Take(room);
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i].Gone) continue;
                float y = Top + i * High;
                l.Text(IconId, i, 0, y, 30, High).Tag = slots[i];
                l.Text(RowId, i, 32, y, w - 32 - TimeWide, High).Tag = slots[i];
                l.Text(TimeId, i, w - TimeWide, y, TimeWide, High).Tag = slots[i];
            }
            if (slots.Length == 0) l.Text(EmptyId, 0, 0, Top, w, High);
            float wide = IslandCanvas.TextWidth(Lang.T("island.time.delete"), IslandCanvas.Small, false, l.K) / l.K + 16;
            // Not while a deletion is still being tried: the line that says so needs the room
            bool any = (view != null && view.Days.Any(d => d > 0) || listed.Count > 0 || sure.About != null) && !(service != null ? service.NotDeleted : undeleted);
            if (any) l.Add(DeleteId, 0, w - wide, foot + 3, wide, Foot - 4);
            string say = Say();
            if (say != null) l.Text(SayId, 0, 0, foot + 3, w - (any ? wide + 6 : 0), Foot - 4).Tag = say;
            return foot + Foot;
        }

        // ------------------------------------------------------------------ drawing

        internal static string Span(long ms)
        {
            long min = ms / 60000;
            if (min < 1) return ms <= 0 ? Lang.T("island.notifications.min", "0") : "\u200E< " + Lang.T("island.notifications.min", "1");
            string m = Lang.T("island.notifications.min", (min % 60).ToString(CultureInfo.InvariantCulture)), h = Lang.T("island.notifications.hour", (min / 60).ToString(CultureInfo.InvariantCulture));
            return min < 60 ? m : min % 60 == 0 ? h : h + " " + m;
        }

        static string Short(long ms) { long min = ms / 60000; return "\u200E" + (min / 60).ToString(CultureInfo.InvariantCulture) + ":" + (min % 60).ToString("00", CultureInfo.InvariantCulture); }

        static string DayName(DateTime day)
        {
            CultureInfo c;
            try { c = CultureInfo.GetCultureInfo(Lang.Code); } catch (CultureNotFoundException) { c = CultureInfo.CurrentCulture; }
            return c.DateTimeFormat.GetAbbreviatedDayName(day.DayOfWeek);
        }

        static Rectangle Middle(IslandCanvas c, Rectangle r) { int h = c.S(18); return new Rectangle(r.X, r.Y + (r.Height - h) / 2, r.Width, h); }

        public override void Draw(IslandCanvas c, PanelLayout l)
        {
            long most = view == null ? 0 : view.Days.Max(), first = listed.Count == 0 ? 0 : listed.Max(x => x.Ms);
            foreach (var it in l.Items)
            {
                var r = it.Rect;
                var line = it.Tag as Line;
                switch (it.Id)
                {
                    case HiddenId: c.Label(Lang.T("island.clipboard.hidden"), r, IslandCanvas.Body, false, 170, true); break;
                    case TodayId: Tile(c, it, Lang.T("island.time.today"), view == null ? "" : Span(view.Days[6]), !week); break;
                    case WeekId: Tile(c, it, Lang.T("island.time.week"), view == null ? "" : Span(view.Days.Sum()), week); break;
                    case BarId: if (view != null) Bar(c, r, it.Index, most); break;
                    case IconId: TasksPanel.Icon(c, r, line.Id.IndexOf('|') < 0 ? line.Id : "", line.Icon, line.Name); break;
                    case RowId:
                        c.Label(line.Name, new Rectangle(r.X, r.Y + c.S(2), r.Width, c.S(17)), 12.5f, false, 235);
                        TasksPanel.Bar(c, new Rectangle(r.X, r.Bottom - c.S(6), r.Width, Math.Max(2, c.S(3))), first == 0 ? 0 : line.Ms / (double)first, .75);
                        break;
                    case TimeId: c.LabelEnd(Span(line.Ms), Middle(c, r), 12, false, 225); break;
                    case EmptyId: c.Label(Lang.T(loading ? "island.d.loading" : "island.time.empty"), r, IslandCanvas.Body, false, 170, true); break;
                    case SayId: c.Label((string)it.Tag, Middle(c, r), IslandCanvas.Small, sure.About != null, 235); break;
                    case DeleteId: TasksPanel.End(c, it, Lang.T("island.time.delete"), sure.About != null); break;
                }
            }
        }

        /// <summary>Also the switch between today and the week.</summary>
        static void Tile(IslandCanvas c, Item it, string name, string value, bool chosen)
        {
            var r = it.Rect;
            if (chosen || c.Lit(it)) c.Plate(r, c.Lit(it) ? 34 : 22, 9);
            int pad = c.S(9);
            var text = Middle(c, new Rectangle(r.X + pad, r.Y, r.Width - 2 * pad, r.Height));
            c.Label(name, text, IslandCanvas.Small, chosen, chosen ? 240 : 170);
            c.LabelEnd(value, text, 12, true, 240);
        }

        void Bar(IslandCanvas c, Rectangle r, int day, long most)
        {
            bool today = day == 6, lit = today || week;
            long ms = view.Days[day];
            int line = c.S(15), wide = c.S(22);
            var track = new Rectangle(r.X + (r.Width - wide) / 2, r.Y + line, wide, r.Height - 2 * line - c.S(2));
            int high = most == 0 ? 0 : (int)Math.Round(track.Height * (ms / (double)most));
            if (ms > 0) high = Math.Max(high, c.S(2));
            c.Fill(new Rectangle(track.X, track.Bottom - Math.Max(2, c.S(2)), wide, Math.Max(2, c.S(2))), IslandCanvas.White(30), 1);
            if (high > 0) c.Fill(new Rectangle(track.X, track.Bottom - high, wide, high), Color.FromArgb(lit ? 235 : 110, c.Accent), 3);
            if (ms >= 60000) c.Label(Short(ms), new Rectangle(r.X, track.Bottom - high - line, r.Width, line), 10.5f, false, lit ? 220 : 140, true);
            c.Label(DayName(view.Today.AddDays(day - 6)), new Rectangle(r.X, r.Bottom - line, r.Width, line), 11, today, today ? 240 : 150, true);
        }

        // ------------------------------------------------------------------ input

        public override void Press(Item it) { if (sure.Press(service != null && it != null && it.Id == DeleteId ? "all" : null)) OnChanged(); }

        public override void Click(Item it)
        {
            if (it.Id == TodayId || it.Id == WeekId)
            {
                if (view == null || week == (it.Id == WeekId)) return;
                week = !week;
                sure.Drop();
                rows.ToTop();
                Sort();
            }
            else if (it.Id == DeleteId && service != null)
            {
                if (sure.Click("all")) { service.Forget(); rows.ToTop(); Look(); }
            }
            OnChanged();
        }

        public override bool Wheel(Item it, int steps) { return Visible && view != null && rows.Wheel(steps); }

        // ------------------------------------------------------------------ pictures

        public override string[] Scenes { get { return new[] { "", "week", "asking", "notdeleted", "unsaved", "empty", "loading", "hidden" }; } }

        public override void Fake(string scene)
        {
            bool tr = Lang.Code == "tr", ar = Lang.Code == "ar";
            hide = scene == "hidden"; week = scene == "week"; loading = scene == "loading";
            undeleted = scene == "notdeleted";
            fakeSay = undeleted ? Lang.T("island.clipboard.notdeleted") : scene == "unsaved" ? Lang.T("island.shelf.unsaved") : null;
            sure.Drop(); rows.ToTop(); lines.Clear();
            view = new ScreenView { Today = new DateTime(2030, 3, 14) };
            const long M = 60000;
            if (scene != "empty" && scene != "loading")
            {
                view.Days = new[] { 212 * M, 95 * M, 0L, 431 * M, 388 * M, 507 * M, 263 * M };
                Func<string, long, ScreenRow> row = (name, min) => new ScreenRow { App = new ScreenApp { Id = name + "|", Name = name }, Ms = min * M };
                var names = tr ? new[] { "Tarayıcı", "Yarış oyunu", "Çok uzun adı olan bir fotoğraf düzenleyici", "Müzik", "Notlar", "Takvim" }
                    : ar ? new[] { "المتصفح", "لعبة سباق", "محرر صور له اسم طويل جدًا لا يتسع له السطر", "موسيقى", "ملاحظات", "التقويم" }
                    : new[] { "Browser", "Racing game", "A photo editor whose name is far too long", "Music", "Notes", "Calendar" };
                view.TodayApps = names.Select((n, i) => row(n, new[] { 121, 78, 40, 18, 6, 0 }[i])).ToList();
                view.TodayApps[5].Ms = 20000;
                view.WeekApps = names.Select((n, i) => row(n, new[] { 760, 655, 283, 120, 58, 20 }[i])).ToList();
            }
            Sort();
            if (scene == "asking") sure.Ask("all");
        }
    }
}
