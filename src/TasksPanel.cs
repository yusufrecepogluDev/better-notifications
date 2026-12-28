using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>
    /// A button that must be clicked twice, and meant both times. The first click asks. The second counts only after a full
    /// quiet SettleTime: every click that comes sooner starts that wait anew, so clicking on and on never gets through.
    /// </summary>
    sealed class SureClick
    {
        public const int AskMs = 5000;
        readonly Func<long> now;
        long askedAt, clickedAt = -1000000, lasts = AskMs;

        public SureClick(Func<long> now) { this.now = now; }

        /// <summary>What is asked about, or null.</summary>
        public object About { get; private set; }

        /// <returns>true if this click is the answer yes</returns>
        public bool Click(object about)
        {
            long before = clickedAt;
            clickedAt = now();
            Lapse();
            if (!Equals(About, about)) { About = about; askedAt = clickedAt; lasts = AskMs; return false; }
            if (clickedAt - before < IslandPanel.SettleTime.TotalMilliseconds) return false;
            About = null;
            return true;
        }

        /// <summary>The question comes up by itself, where a click may be on its way: as if it had been clicked just now.</summary>
        public void Arm(object about, int ms) { About = about; askedAt = clickedAt = now(); lasts = ms; }

        /// <returns>true if nobody answered in time: the question is gone</returns>
        public bool Lapse()
        {
            if (About == null || now() - askedAt < lasts) return false;
            About = null;
            return true;
        }

        /// <summary>A click that did nothing still counts as one: the next is not a quiet one.</summary>
        public void Missed() { clickedAt = now(); }

        public void Drop() { About = null; }
    }

    /// <summary>The island's page "tasks": the load of the computer and the apps behind it. See TaskService.</summary>
    sealed class TasksPanel : IslandPanel
    {
        public const int CpuId = 1, MemoryId = 2, NameId = 3, CpuOf = 4, MemoryOf = 5, EndId = 6, ForceId = 7, StateId = 8, LoadingId = 9, HiddenId = 10, IconId = 11;
        const int High = 32, Top = 52, CpuWide = 40, MemoryWide = 58, Gap = 6;
        /// <summary>How long a program gets to close by itself, and how long after that ending it by force is offered.</summary>
        public const int CloseMs = 5000, ForceMs = 10000, SaidMs = 4000;

        enum Step { None, Closing, Still, Forcing, Failed }

        TaskService service;
        TaskService made;                  // for pictures and tests: never opened, nothing to end
        readonly SteadyList<TaskApp> rows;
        bool byMemory, hide, listening;
        readonly SureClick sure;
        TaskApp ending;                    // the app that is on its way out
        TaskId[] endingIds = new TaskId[0];
        Step step;
        long stepAt;
        int looks, opening;
        TaskApp[] laid = new TaskApp[0];   // what stood where in the last layout
        long movedAt = -1000000;
        public Func<long> Uptime = Recent.Ticks;

        public TasksPanel() : this(null) { }

        public TasksPanel(TaskService service)
        {
            this.service = service;
            sure = new SureClick(() => Uptime());
            rows = new SteadyList<TaskApp>(Listed, TaskService.Heaviest);
        }

        TaskService Source { get { return made ?? service; } }
        List<TaskApp> Listed() { return Source == null ? new List<TaskApp>() : TaskService.Top(Source.Apps, byMemory); }

        /// <summary>What somebody runs is nobody else's business.</summary>
        bool Visible { get { return !hide || Host.CaptureProtected; } }
        bool Shows { get { var s = Source; return s != null && s.Loaded && (byMemory || s.Ready); } }

        /// <summary>A pulse.</summary>
        public override void DrawIcon(Graphics g, RectangleF r, Color c)
        {
            var mode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(c, Math.Max(1.3f, r.Width * .09f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                Func<float, float, PointF> at = (x, y) => new PointF(r.X + r.Width * x, r.Y + r.Height * y);
                g.DrawLines(pen, new[] { at(.05f, .54f), at(.26f, .54f), at(.4f, .14f), at(.6f, .88f), at(.74f, .54f), at(.95f, .54f) });
            }
            g.SmoothingMode = mode;
        }

        public override void Start() { if (service == null) service = TaskService.Current; }
        public override void SettingsChanged(Settings s) { hide = s.HideFromCapture; }

        public override void Opened()
        {
            opening++;
            rows.ToTop();
            laid = new TaskApp[0];
            if (service == null) return;
            if (!listening) { listening = true; service.Changed += More; }
            service.Open();
        }

        public override void Closed()
        {
            opening++;
            if (service != null)
            {
                if (listening) service.Changed -= More;
                listening = false;
                service.Close();
            }
            rows.Closed();
            sure.Drop();
            Settled();
        }

        public override void Dispose() { Closed(); }

        void Settled() { ending = null; endingIds = new TaskId[0]; step = Step.None; }

        /// <summary>A new look at the computer.</summary>
        void More()
        {
            rows.Changed();
            var asked = sure.About as TaskApp;
            if (asked != null && asked.Gone) sure.Drop();
            Follow();
            OnChanged();
        }

        /// <summary>How far the app has come that was told to close.</summary>
        void Follow()
        {
            if (ending == null) return;
            long since = Uptime() - stepAt;
            // Started again meanwhile it is not the one that was meant
            if (step != Step.Failed && !ending.Ids.Any(id => endingIds.Contains(id))) { sure.Drop(); Settled(); return; }
            if (step == Step.Closing && since >= CloseMs && service.Looks > looks)
            {
                if (!ending.MayEnd) { Settled(); return; }
                step = Step.Still; stepAt = Uptime();
                sure.Arm(ending, ForceMs);
            }
            else if (step == Step.Still && sure.About != ending) Settled();
            else if (step == Step.Forcing && since >= CloseMs) { step = Step.Failed; stepAt = Uptime(); }
            else if (step == Step.Failed && since >= SaidMs) Settled();
            // From now on only a look that is newer than the five seconds counts
            if (step == Step.Closing && since < CloseMs) looks = service.Looks;
        }

        public override void MouseOver(bool over)
        {
            rows.MouseOver(over);
            if (!over) OnChanged();
        }

        public override int TickMs { get { return sure.About != null || ending != null ? 250 : 0; } }

        public override void Tick()
        {
            var was = step;
            bool had = sure.About != null;
            sure.Lapse();
            if (service != null) Follow();
            if (was != step || had != (sure.About != null)) OnChanged();
        }

        // ------------------------------------------------------------------ layout

        public override float Build(PanelLayout l)
        {
            float w = PanelLayout.Width, half = (w - 8) / 2;
            if (!Visible) { l.Text(HiddenId, 0, 0, 0, w, High); return High; }
            l.Add(CpuId, 0, 0, 0, half, Top - 8);
            l.Add(MemoryId, 0, half + 8, 0, half, Top - 8);
            int room = Math.Max(1, Math.Min(TaskService.Heaviest, (int)((l.MostHeight - Top) / High)));
            float height = Top + room * High;
            if (!Shows) { l.Text(LoadingId, 0, 0, Top, w, High); return height; }

            var slots = rows.Take(room);
            if (!slots.SequenceEqual(laid)) { laid = slots; movedAt = Uptime(); }
            float end = ButtonWidth("island.tasks.end", l.K), force = ButtonWidth("island.tasks.force", l.K);
            for (int i = 0; i < slots.Length; i++)
            {
                var a = slots[i];
                if (a.Gone) continue;                  // its place stays empty until the mouse has left
                float y = Top + i * High;
                l.Text(IconId, i, 0, y, 30, High).Tag = a;
                if (a == ending)
                {
                    bool offer = step == Step.Still;
                    l.Text(StateId, i, 32, y, w - 32 - (offer ? force + Gap : 0), High).Tag = a;
                    if (offer) l.Add(ForceId, i, w - force, y + 4, force, High - 8).Tag = a;
                    continue;
                }
                bool asked = sure.About == a;
                float numbers = CpuWide + MemoryWide + Gap;
                if (asked) l.Text(StateId, i, 32, y, w - 32 - end - Gap, High).Tag = a;
                else
                {
                    l.Text(NameId, i, 32, y, w - 32 - end - Gap - numbers, High).Tag = a;
                    l.Text(CpuOf, i, w - end - Gap - numbers, y, CpuWide, High).Tag = a;
                    l.Text(MemoryOf, i, w - end - Gap - MemoryWide, y, MemoryWide, High).Tag = a;
                }
                // One at a time: while an app is on its way out no other can be sent
                if (a.MayEnd && ending == null) l.Add(EndId, i, w - end, y + 4, end, High - 8).Tag = a;
            }
            return height;
        }

        static float ButtonWidth(string key, float k) { return IslandCanvas.TextWidth(Lang.T(key), IslandCanvas.Small, false, k) / k + 14; }

        // ------------------------------------------------------------------ drawing

        static CultureInfo Culture()
        {
            try { return CultureInfo.GetCultureInfo(Lang.Code); }
            catch (CultureNotFoundException) { return CultureInfo.CurrentCulture; }
        }

        static string Percent(double v) { return "\u200E" + ((int)Math.Round(v * 100, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture) + "%"; }

        internal static string Size(long bytes)
        {
            double mb = bytes / 1048576.0;
            return mb < 999.5 ? Lang.T("island.tasks.mb", mb.ToString("0", CultureInfo.InvariantCulture)) : Lang.T("island.tasks.gb", (mb / 1024).ToString("0.0", Culture()));
        }

        public override void Draw(IslandCanvas c, PanelLayout l)
        {
            var s = Source;
            foreach (var it in l.Items)
            {
                var r = it.Rect;
                var a = it.Tag as TaskApp;
                switch (it.Id)
                {
                    case HiddenId: c.Label(Lang.T("island.clipboard.hidden"), r, IslandCanvas.Body, false, 170, true); break;
                    case LoadingId: c.Label(Lang.T("island.d.loading"), r, IslandCanvas.Body, false, 170, true); break;
                    case CpuId: Meter(c, it, Lang.T("island.tasks.cpu"), s != null && s.Ready ? Percent(s.Busy) : "", s != null && s.Ready ? s.Busy : 0, !byMemory); break;
                    case MemoryId:
                    {
                        bool known = s != null && s.Loaded && s.MemoryTotal > 0;
                        string used = known ? (s.MemoryUsed / 1073741824.0).ToString("0.0", Culture()) + " / " + Lang.T("island.tasks.gb", Math.Round(s.MemoryTotal / 1073741824.0).ToString(CultureInfo.InvariantCulture)) : "";
                        Meter(c, it, Lang.T("island.tasks.memory"), used, known ? s.MemoryUsed / (double)s.MemoryTotal : 0, byMemory);
                        break;
                    }
                    case IconId: Icon(c, r, a.AppId, a.Icon, a.Name); break;
                    case NameId: c.Label(a.Name, Line(c, r), 12.5f, false, 235); break;
                    case CpuOf: c.LabelEnd(s.Ready ? Percent(a.Cpu) : "", Line(c, r), 12, false, byMemory ? 130 : 225); break;
                    case MemoryOf: c.LabelEnd(Size(a.Memory), Line(c, r), 12, false, byMemory ? 225 : 130); break;
                    case StateId: State(c, r, a); break;
                    case EndId: End(c, it, Lang.T("island.tasks.end"), sure.About == a); break;
                    case ForceId: End(c, it, Lang.T("island.tasks.force"), true); break;
                }
            }
        }

        static Rectangle Line(IslandCanvas c, Rectangle r) { int h = c.S(18); return new Rectangle(r.X, r.Y + (r.Height - h) / 2, r.Width, h); }

        /// <summary>Also the switch between the two orders.</summary>
        internal static void Meter(IslandCanvas c, Item it, string name, string value, double part, bool chosen)
        {
            var r = it.Rect;
            if (chosen || c.Lit(it)) c.Plate(r, c.Lit(it) ? 34 : 22, 9);
            int pad = c.S(9);
            var line = new Rectangle(r.X + pad, r.Y + c.S(6), r.Width - 2 * pad, c.S(16));
            c.Label(name, line, IslandCanvas.Small, chosen, chosen ? 240 : 170);
            c.LabelEnd(value, line, IslandCanvas.Small, true, 240);
            if (part >= 0) Bar(c, new Rectangle(line.X, r.Bottom - c.S(12), line.Width, Math.Max(3, c.S(4))), part, chosen ? 1 : .6);
        }

        internal static void Bar(IslandCanvas c, Rectangle track, double part, double strength)
        {
            c.Fill(track, IslandCanvas.White(30), 2);
            int fill = (int)Math.Round(track.Width * Math.Max(0, Math.Min(1, part)));
            if (fill > 0) c.Fill(new Rectangle(c.Rtl ? track.Right - fill : track.X, track.Y, fill, track.Height), Color.FromArgb((int)(255 * strength), c.Accent), 2);
        }

        /// <summary>The picture of an app at the start of a row, or the first letter of its name.</summary>
        internal static void Icon(IslandCanvas c, Rectangle row, string appId, Bitmap icon, string name)
        {
            var box = c.Middle(row, 18);
            var pic = (appId.Length > 0 ? AppCatalog.IconOf(appId) : null) ?? icon;
            if (pic != null) { c.G.InterpolationMode = InterpolationMode.HighQualityBicubic; c.G.DrawImage(pic, box); return; }
            c.Fill(box, IslandCanvas.White(28), 5);
            string first = name.Length == 0 ? "" : StringInfo.GetNextTextElement(name).ToUpper(Culture());
            var r = Rectangle.Round(box);
            c.Label(first, new Rectangle(r.X, r.Y + c.S(1), r.Width, r.Height - c.S(2)), 10.5f, true, 200, true);
        }

        void State(IslandCanvas c, Rectangle r, TaskApp a)
        {
            string key = a != ending ? "ask" : step == Step.Still ? "still" : step == Step.Failed ? "failed" : "closing";
            string more = key == "still" ? Lang.T("island.tasks.lose") : null;
            string text = Fitted("island.tasks." + key, a.Name, IslandCanvas.Body, r.Width, c.K);
            if (more == null) { c.Label(text, Line(c, r), IslandCanvas.Body, key == "ask", key == "closing" ? 190 : 245); return; }
            c.Label(text, new Rectangle(r.X, r.Y, r.Width, c.S(17)), 12, true, 245);
            c.Label(more, new Rectangle(r.X, r.Y + c.S(15), r.Width, c.S(15)), 11, false, 180);
        }

        /// <summary>The name gives way, not the words around it: the question must stay one.</summary>
        internal static string Fitted(string key, string name, float size, float width, float k)
        {
            Func<string, bool> fits = s => IslandCanvas.TextWidth(Lang.T(key, s), size, true, k) <= width - 1;
            if (fits(name)) return Lang.T(key, name);
            var cuts = StringInfo.ParseCombiningCharacters(name);
            for (int i = cuts.Length - 1; i > 0; i--)
            {
                string s = name.Substring(0, cuts[i]).TrimEnd() + "\u2026";
                if (fits(s)) return Lang.T(key, s);
            }
            return Lang.T(key, "\u2026");
        }

        internal static void End(IslandCanvas c, Item it, string text, bool warn)
        {
            if (warn) c.Fill(it.Rect, Color.FromArgb(c.Lit(it) ? 215 : 165, 205, 58, 62), 8);
            else if (c.Lit(it)) c.Plate(it.Rect, 40, 8);
            c.Label(text, Line(c, it.Rect), IslandCanvas.Small, false, warn || c.Lit(it) ? 250 : 130, true);
        }

        // ------------------------------------------------------------------ input

        public override void Click(Item it)
        {
            if (it.Id == CpuId || it.Id == MemoryId)
            {
                if (byMemory == (it.Id == MemoryId)) return;
                byMemory = !byMemory;
                sure.Drop();
                rows.ToTop();          // the user's own doing
                OnChanged();
                return;
            }
            var a = it.Tag as TaskApp;
            if (service == null || a == null || a.Gone || !a.MayEnd) return;
            // Rows that have only just come to stand here are not what was aimed at
            if (Uptime() - movedAt < SettleTime.TotalMilliseconds) { sure.Missed(); return; }
            if (it.Id == EndId && ending == null)
            {
                if (sure.Click(a))
                {
                    ending = a; endingIds = a.Ids; step = Step.Closing; stepAt = Uptime(); looks = service.Looks;
                    service.AskToClose(a);
                }
            }
            else if (it.Id == ForceId && ending == a && step == Step.Still)
            {
                // Gone by time, or clicked too soon
                if (sure.Lapse()) Settled();
                else if (sure.Click(a))
                {
                    int now = opening;
                    step = Step.Forcing; stepAt = Uptime();
                    service.Force(a, ok =>
                    {
                        if (now != opening || ending != a) return;
                        if (ok) return;               // the next look shows that it has gone
                        step = Step.Failed; stepAt = Uptime();
                        OnChanged();
                    });
                }
            }
            OnChanged();
        }

        // ------------------------------------------------------------------ pictures

        public override string[] Scenes { get { return new[] { "", "memory", "asking", "closing", "still", "failed", "loading", "hidden" }; } }

        public override void Fake(string scene)
        {
            bool tr = Lang.Code == "tr", ar = Lang.Code == "ar";
            made = new TaskService(null, a => a(), a => { }, true);
            Settled(); sure.Drop(); rows.ToTop();
            hide = scene == "hidden";
            byMemory = scene == "memory";
            if (scene == "loading") return;
            const long MB = 1 << 20;
            Func<string, double, long, bool, TaskApp> app = (name, cpu, mb, may) => new TaskApp { Key = name, Name = name, Cpu = cpu, Memory = mb * MB, MayEnd = may };
            made.Apps.AddRange(new[]
            {
                app(tr ? "Yarış oyunu" : ar ? "لعبة سباق" : "Racing game", .312, 4310, true),
                app(tr ? "Tarayıcı" : ar ? "المتصفح" : "Browser", .087, 2150, true),
                app(tr ? "Çok uzun adı olan bir fotoğraf düzenleyici" : ar ? "محرر صور له اسم طويل جدًا لا يتسع له السطر" : "A photo editor whose name is far too long", .041, 912, true),
                app(tr ? "Masaüstü Pencere Yöneticisi" : ar ? "مدير نوافذ سطح المكتب" : "Desktop Window Manager", .022, 148, false),
                app(tr ? "Müzik" : ar ? "موسيقى" : "Music", .011, 356, true),
                app(tr ? "Notlar" : ar ? "ملاحظات" : "Notes", .002, 64, true),
            });
            made.Loaded = made.Ready = true;
            made.Busy = .48; made.MemoryUsed = 9660 * MB; made.MemoryTotal = 16220 * MB;
            var top = made.Apps[2];
            if (scene == "asking") sure.Arm(top, int.MaxValue);
            else if (scene == "closing" || scene == "still" || scene == "failed")
            {
                ending = top; stepAt = Uptime();
                step = scene == "closing" ? Step.Closing : scene == "still" ? Step.Still : Step.Failed;
            }
        }
    }
}
