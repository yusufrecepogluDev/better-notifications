using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>
    /// The page "search": a box, and below it what was found. Rows come and change while the user types, so a row takes a click
    /// only once it has been in its place for a moment, and Enter opens only what was drawn as marked long enough to be seen.
    /// </summary>
    sealed class SearchPanel : IslandPanel
    {
        public const int Box = 1, RowId = 2, ShowId = 3, Status = 4, HiddenId = 5;
        const float High = 38, Top = 36;
        const int NoticeMs = 4000;
        internal static readonly TimeSpan SeenTime = TimeSpan.FromMilliseconds(300);

        public readonly IslandTextField Field = new IslandTextField { MaxLength = 120, EscClears = true };
        SearchService service;
        readonly ClipOut clip;
        readonly Func<TimeSpan> uptime;
        Found sum, marked, seen;          // seen: what was drawn as marked, and since when
        TimeSpan seenAt, noticeAt;
        bool chosen;                      // the mark was moved by hand: it stays on its row
        int rowsFor, room = SearchService.Most;
        string notice;
        int opening;                      // a late answer for an earlier opening is dropped
        bool hide, made;                  // made: the pictures' own rows
        List<Found> rows = new List<Found>();
        readonly List<KeyValuePair<Found, TimeSpan>> since = new List<KeyValuePair<Found, TimeSpan>>();      // what is in each place, and since when

        public SearchPanel() : this(null, null, null) { }

        public SearchPanel(SearchService service, ClipOut clip, Func<TimeSpan> uptime)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            this.uptime = uptime ?? (() => clock.Elapsed);
            this.clip = clip ?? new ClipOut(a => Post(a));
            Field.Hint = Lang.T("search.hint");
            Field.Changed += Typed;
            Field.Submitted += Enter;
            Field.Lines = Move;
            Use(service);
        }

        void Use(SearchService s)
        {
            if (service != null) { service.Changed -= OnChanged; service.PictureCame -= Redraw; }
            service = s;
            if (service != null) { service.Changed += OnChanged; service.PictureCame += Redraw; }
        }

        /// <summary>What was typed and the names of files say a lot: nobody who must not see them may.</summary>
        bool Visible { get { return !hide || Host.CaptureProtected; } }
        public override bool NothingToShow { get { return true; } }
        internal Found Marked { get { return marked; } }

        /// <summary>A magnifying glass.</summary>
        public override void DrawIcon(Graphics g, RectangleF r, Color c)
        {
            var mode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(c, Math.Max(1.4f, r.Width * .1f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawEllipse(pen, r.X + r.Width * .1f, r.Y + r.Height * .1f, r.Width * .56f, r.Height * .56f);
                g.DrawLine(pen, r.X + r.Width * .6f, r.Y + r.Height * .6f, r.X + r.Width * .9f, r.Y + r.Height * .9f);
            }
            g.SmoothingMode = mode;
        }

        public override void Start() { if (service == null) Use(new SearchService(Post)); }
        public override void SettingsChanged(Settings s) { hide = s.HideFromCapture; Field.Hint = Lang.T("search.hint"); }
        public override void Opened() { opening++; if (service != null) service.Open(); }

        public override void Closed()
        {
            opening++;
            Field.Text = "";
            sum = marked = seen = null;
            chosen = false;
            notice = null;
            rows = new List<Found>();
            since.Clear();
            if (service != null) service.Close();
            TextRun.Forget();       // the names that were drawn
        }

        public override void Dispose() { opening++; if (service != null) service.Close(); Use(null); }

        public override int TickMs { get { return notice != null ? 500 : 0; } }
        public override void Tick() { if (notice != null && (uptime() - noticeAt).TotalMilliseconds >= NoticeMs) { notice = null; OnChanged(); } }

        void Say(string key) { notice = Lang.T(key); noticeAt = uptime(); OnChanged(); }

        void Typed()
        {
            var v = SumText.Of(Field.Text);
            sum = v == null ? null : new Found { Kind = FoundKind.Sum, Name = SumText.Say(v.Value), Target = SumText.Say(v.Value) };
            chosen = false;
            notice = null;
            if (service != null) service.Type(Field.Text);
            OnChanged();
        }

        bool Move(int by)
        {
            if (rows.Count == 0) return false;
            marked = rows[Math.Max(0, Math.Min(rows.Count - 1, rows.IndexOf(marked) + by))];
            chosen = true;
            OnChanged();
            return true;
        }

        // ------------------------------------------------------------------ layout

        public override float Build(PanelLayout l)
        {
            float w = PanelLayout.Width;
            if (!Visible) { l.Text(HiddenId, 0, 0, 0, w, High); return High; }
            l.Field(Box, Field, 0, 0, w, 30);
            if (Field.Text.Trim().Length == 0) { rows = new List<Found>(); marked = null; since.Clear(); return 30; }

            string say = notice;
            bool nofiles = !made && service != null && service.NoFiles && !service.Busy;
            if (say == null && nofiles) say = Lang.T("search.nofiles");
            room = Math.Max(1, Math.Min(SearchService.Most, (int)((l.MostHeight - Top - 22) / High)));
            if (!made)
            {
                rows = (sum == null ? new List<Found>() : new List<Found> { sum }).Concat(service == null ? new List<Found>() : service.Rows).Take(room).ToList();
                if (service != null && service.For != rowsFor) { rowsFor = service.For; chosen = false; }
            }
            if (!chosen || !rows.Contains(marked)) { marked = rows.FirstOrDefault(); chosen = false; }

            var now = uptime();
            while (since.Count > rows.Count) since.RemoveAt(since.Count - 1);
            float y = Top;
            for (int i = 0; i < rows.Count; i++, y += High)
            {
                var f = rows[i];
                if (i == since.Count) since.Add(new KeyValuePair<Found, TimeSpan>(f, now));
                else if (!f.Equals(since[i].Key)) since[i] = new KeyValuePair<Found, TimeSpan>(f, now);
                l.Add(RowId, i, 0, y, w, High).Tag = f;
                if (f.Kind == FoundKind.File) l.Add(ShowId, i, w - 30, y + 7, 24, 24).Tag = f;       // after the row: found first
            }
            if (rows.Count == 0 && say == null) say = Lang.T(service != null && service.Busy ? "search.busy" : "search.none");
            else if (rows.Count == 0 && nofiles && notice == null) { l.Text(Status, 1, 0, y, w, 24).Tag = Lang.T("search.none"); y += 24; }
            if (say != null) { l.Text(Status, 0, 0, y, w, 24).Tag = say; y += 24; }
            return y;
        }

        // ------------------------------------------------------------------ drawing

        public override void Draw(IslandCanvas c, PanelLayout l)
        {
            foreach (var it in l.Items)
                switch (it.Id)
                {
                    case Box: c.Field(it); break;
                    case HiddenId: c.Label(Lang.T("island.clipboard.hidden"), it.Rect, IslandCanvas.Body, false, 170, true); break;
                    case Status: c.Label((string)it.Tag, it.Rect, IslandCanvas.Small, false, 170, true); break;
                    case RowId: Row(c, it, (Found)it.Tag); break;
                    case ShowId:
                        if (c.Lit(it)) c.Plate(it.Rect, 40, 8);
                        ShelfPanel.Folder(c, it.Rect, 13, c.Lit(it) ? 240 : 120);
                        break;
                }
            if (marked == null) seen = null;
            else if (!marked.Equals(seen)) { seen = marked; seenAt = uptime(); }
        }

        void Row(IslandCanvas c, Item it, Found f)
        {
            if (f.Equals(marked)) c.Plate(it.Rect, c.Lit(it) ? 44 : 32, 8); else c.Row(it);
            Rectangle text;
            var box = c.Lead(it.Rect, 24, f.Kind == FoundKind.File ? 28 : 0, out text);
            var icon = service == null ? null : service.Picture(f);
            if (icon != null)
            {
                var mode = c.G.InterpolationMode;
                c.G.InterpolationMode = InterpolationMode.HighQualityBicubic;
                c.G.DrawImage(icon, box);
                c.G.InterpolationMode = mode;
            }
            else
            {
                c.Fill(box, IslandCanvas.White(18), 7);
                if (f.Kind == FoundKind.Folder) ShelfPanel.Folder(c, box, 13, 190);
                else if (f.Kind == FoundKind.File) ShelfPanel.Sheet(c, box, 13, 190);
                else if (f.Kind == FoundKind.App) c.Icon(Glyph.Open, box, 12, IslandCanvas.White(190));
                else if (f.Kind == FoundKind.Sum) c.Label("=", box, IslandCanvas.Title, true, 220, true);
                else Sliders(c, box);
            }
            string name = FileNames.Clean(f.Name);
            string second = f.Kind == FoundKind.Sum ? Lang.T("search.sum") : f.Kind == FoundKind.App ? Lang.T("search.app") : f.Kind == FoundKind.Setting ? Lang.T("search.setting") : FileNames.Clean(f.Detail);
            if (f.Kind == FoundKind.File || f.Kind == FoundKind.Folder) name = FileNames.Fit(name, s => IslandCanvas.TextWidth(s, IslandCanvas.Body, false, c.K) <= text.Width - 1);
            c.Label(name, new Rectangle(text.X, it.Rect.Y + c.S(2), text.Width, c.S(18)), f.Kind == FoundKind.Sum ? 14 : IslandCanvas.Body, f.Kind == FoundKind.Sum, 240);
            c.Label(second, new Rectangle(text.X, it.Rect.Y + c.S(19), text.Width, c.S(16)), IslandCanvas.Small, false, 135);
        }

        /// <summary>Two sliders: a page of the settings.</summary>
        static void Sliders(IslandCanvas c, Rectangle box)
        {
            var m = c.Middle(box, 13);
            using (var pen = new Pen(IslandCanvas.White(190), Math.Max(1.2f, 1.3f * c.K)))
            using (var br = new SolidBrush(IslandCanvas.White(230)))
                for (int i = 0; i < 2; i++)
                {
                    float y = m.Y + m.Height * (.28f + .44f * i), d = m.Width * .3f;
                    c.G.DrawLine(pen, m.X, y, m.Right, y);
                    c.G.FillEllipse(br, m.X + m.Width * (i == 0 ? .55f : .15f), y - d / 2, d, d);
                }
        }

        // ------------------------------------------------------------------ input

        void Enter()
        {
            if (!Visible || Field.Text.Trim().Length == 0) return;
            if (marked != null && marked.Kind == FoundKind.Sum) { Take(marked, false); return; }       // it follows from the text itself
            // The rows are for a text of a moment ago: search at once, and open nothing that was not meant
            if (service != null && service.Stale) { service.Now(); return; }
            if (marked == null || !marked.Equals(seen) || uptime() - seenAt < SeenTime) return;
            Take(marked, false);
        }

        public override void Click(Item it)
        {
            var f = it.Tag as Found;
            if (f == null || it.Id != RowId && it.Id != ShowId || it.Index >= since.Count || !f.Equals(since[it.Index].Key)) return;
            if (f.Kind != FoundKind.Sum && uptime() - since[it.Index].Value < SettleTime) return;       // it has only just come under the mouse
            Take(f, it.Id == ShowId);
        }

        void Take(Found f, bool inFolder)
        {
            int now = opening;
            if (f.Kind == FoundKind.Sum) { clip.Copy(f.Target, false, ok => { if (now == opening) Say(ok ? "tools.copied" : "island.clipboard.busy"); }); return; }
            if (service == null) return;
            service.Open(f, inFolder, ok =>
            {
                if (now != opening) return;       // the user has left meanwhile
                if (ok) CloseIsland(); else Say("island.shelf.missing");
            });
        }

        // ------------------------------------------------------------------ pictures

        public override string[] Scenes { get { return new[] { "", "results", "sum", "none", "hidden" }; } }

        public override void Fake(string scene)
        {
            bool tr = Lang.Code == "tr", ar = Lang.Code == "ar";
            made = true;
            hide = scene == "hidden";
            Field.Hint = Lang.T("search.hint");
            notice = null;
            sum = marked = null;
            rows = new List<Found>();
            Field.Text = scene == "results" ? tr ? "tak" : ar ? "تق" : "cal" : scene == "sum" ? "(12+8)*3,5" : scene == "none" ? "qqq" : "";
            if (scene == "sum") rows.Add(new Found { Kind = FoundKind.Sum, Name = SumText.Say(70), Target = "70" });
            if (scene != "results") return;
            string at = @"C:\made-up\" + (tr ? "Belgeler" : ar ? "المستندات" : "Documents");
            rows.Add(new Found { Kind = FoundKind.App, Name = tr ? "Takvim" : ar ? "تقويم" : "Calendar", Target = "made.up!App" });
            rows.Add(new Found { Kind = FoundKind.Setting, Name = Lang.T("set.time"), Target = "ms-settings:dateandtime" });
            rows.Add(new Found { Kind = FoundKind.Folder, Name = tr ? "Takım" : ar ? "تقارير" : "Calls", Target = at + "\\1", Detail = at });
            rows.Add(new Found { Kind = FoundKind.File, Name = tr ? "Takip listesi ve çok uzun bir dosya adı, sığmayacak kadar uzun.xlsx" : ar ? "تقرير باسم طويل جدًا لا يتسع له السطر الواحد في القائمة.xlsx" : "Calculations with a file name that is far too long to fit.xlsx", Target = at + "\\2", Detail = at });
        }
    }
}
