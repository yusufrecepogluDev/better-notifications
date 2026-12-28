using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>
    /// The page "wallpaper": six pictures of a folder at a time, and a click puts one on the desktop. See WallpaperService.
    /// Its height only depends on the number of screens, and what has only just come under the mouse takes no click for a moment.
    /// </summary>
    sealed class WallpaperPanel : IslandPanel
    {
        public const int FolderId = 1, BackId = 2, PrevId = 3, NextId = 4, PageId = 5, CellId = 6, FitId = 7, EveryId = 8, ScreenId = 9, SayId = 10, HiddenId = 11;
        const int Columns = 3, PerPage = 6, MostScreens = 5, NoticeMs = 4000;
        const float Head = 24, Grid = 30, CellHeight = 60, Gap = 6, Chip = 22, High = 40;
        static readonly int[] Fits = { WallpaperService.Fill, WallpaperService.Fit, WallpaperService.Span };
        static readonly string[] FitKeys = { "wall.fill", "wall.fit", "wall.span" }, EveryKeys = { "wall.off", "wall.hour", "wall.day" };

        WallpaperService service;
        bool listening, hide;
        int page;
        bool sought;                      // the page with the present picture was turned to
        long since;                       // when the pictures under the mouse came
        string notice;                    // key of a text
        long noticeAt;
        public Func<long> Uptime = Recent.Ticks;

        public WallpaperPanel() : this(null) { }
        public WallpaperPanel(WallpaperService service) { this.service = service; }

        /// <summary>A picture frame with a hill and a sun.</summary>
        public override void DrawIcon(Graphics g, RectangleF r, Color c)
        {
            var mode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Func<float, float, PointF> at = (x, y) => new PointF(r.X + r.Width * x, r.Y + r.Height * y);
            using (var pen = new Pen(c, Math.Max(1.3f, r.Width * .09f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var frame = LayeredForm.Round(new RectangleF(r.X + r.Width * .04f, r.Y + r.Height * .12f, r.Width * .92f, r.Height * .76f), r.Width * .14f))
            {
                g.DrawPath(pen, frame);
                g.DrawLines(pen, new[] { at(.1f, .78f), at(.36f, .48f), at(.54f, .68f), at(.68f, .55f), at(.9f, .78f) });
                using (var br = new SolidBrush(c)) g.FillEllipse(br, r.X + r.Width * .62f, r.Y + r.Height * .24f, r.Width * .16f, r.Width * .16f);
            }
            g.SmoothingMode = mode;
        }

        /// <summary>Family pictures are nobody's business either: not shown where screen capture would see them against the user's wish.</summary>
        bool Visible { get { return !hide || Host.CaptureProtected; } }

        public override void Start() { if (service == null) service = WallpaperService.Current; }
        public override void SettingsChanged(Settings s) { hide = s.HideFromCapture; }

        public override void Opened()
        {
            page = 0; sought = false; since = Uptime(); notice = null;
            if (service == null) return;
            Listen(true);
            if (Visible) service.Opened();
        }

        public override void Closed()
        {
            notice = null;
            Listen(false);
            if (service != null) service.Closed();
        }

        public override void Dispose() { Listen(false); }

        void Listen(bool on)
        {
            if (service == null || on == listening) return;
            listening = on;
            if (on) { service.Changed += OnChanged; service.Said += Say; }
            else { service.Changed -= OnChanged; service.Said -= Say; }
        }

        void Say(string key) { notice = key; noticeAt = Uptime(); OnChanged(); }

        public override int TickMs { get { return notice != null || listening && service.Waiting ? 500 : 0; } }

        public override void Tick()
        {
            if (listening) service.Watch();
            if (notice != null && Uptime() - noticeAt >= NoticeMs) { notice = null; OnChanged(); }
        }

        // ------------------------------------------------------------------ layout

        int Pages { get { var f = service == null ? null : service.Files; return f == null ? 1 : Math.Max(1, (f.Length + PerPage - 1) / PerPage); } }

        public override float Build(PanelLayout l)
        {
            float w = PanelLayout.Width;
            if (!Visible) { l.Text(HiddenId, 0, 0, 0, w, High); return High; }
            if (service == null) return High;
            var files = service.Files;
            if (files != null && !sought)
            {
                sought = true;
                page = Math.Max(0, Array.FindIndex(files, service.IsPresent)) / PerPage;
                since = Uptime();
            }
            page = Math.Max(0, Math.Min(page, Pages - 1));

            l.Add(FolderId, 0, 0, 0, 116, Head);
            l.Add(BackId, 0, 122, 0, 112, Head).Enabled = service.CanGoBack;
            l.Add(PrevId, 0, w - 88, 0, 24, Head).Enabled = page > 0;
            l.Text(PageId, 0, w - 64, 0, 40, Head);
            l.Add(NextId, 0, w - 24, 0, 24, Head).Enabled = page < Pages - 1;

            float cw = (w - (Columns - 1) * Gap) / Columns;
            if (files != null)
            {
                var seen = files.Skip(page * PerPage).Take(PerPage).ToArray();
                service.Want(seen, (int)Math.Ceiling(cw * l.K) + 1, (int)Math.Ceiling(CellHeight * l.K) + 1);
                for (int i = 0; i < seen.Length; i++)
                {
                    var it = l.Add(CellId, i, i % Columns * (cw + Gap), Grid + i / Columns * (CellHeight + Gap), cw, CellHeight);
                    it.Tag = seen[i];
                    it.Enabled = service.Preview(seen[i]) != null;      // what cannot be shown here would not do on the desktop either
                }
            }
            float y = Grid + 2 * CellHeight + Gap;
            string say = notice ?? service.Trouble ?? (service.Loading ? "wall.loading" : null);
            if (say != null) l.Text(SayId, 0, 0, Grid + CellHeight + Gap / 2 - 13, w, 26).Tag = say;

            y += 8;
            for (int i = 0; i < Fits.Length; i++) l.Add(FitId, i, i * (cw + Gap), y, cw, Chip);
            y += Chip + 4;
            for (int i = 0; i < EveryKeys.Length; i++) l.Add(EveryId, i, i * (cw + Gap), y, cw, Chip);
            y += Chip;
            int screens = service.Now == null ? 0 : Math.Min(MostScreens, service.Now.Screens.Length);
            if (screens < 2) return y;
            y += 4;
            l.Add(ScreenId, 0, 0, y, cw, Chip);
            float sw = (w - cw - screens * Gap) / screens;
            for (int i = 0; i < screens; i++) l.Add(ScreenId, i + 1, cw + Gap + i * (sw + Gap), y, sw, Chip).Tag = service.Now.Screens[i];
            return y + Chip;
        }

        // ------------------------------------------------------------------ drawing

        public override void Draw(IslandCanvas c, PanelLayout l)
        {
            if (service == null) return;
            foreach (var it in l.Items)
            {
                var r = it.Rect;
                switch (it.Id)
                {
                    case HiddenId: c.Label(Lang.T("island.clipboard.hidden"), r, IslandCanvas.Body, false, 170, true); break;
                    case FolderId:
                        c.Plate(r, c.Lit(it) ? 40 : 20, 8);
                        Rectangle text;
                        ShelfPanel.Folder(c, c.Lead(r, 13, out text), 13, 200);
                        string name = FileNames.Clean(ClipItem.NameOf(service.Folder));
                        c.Label(FileNames.Fit(name, s => IslandCanvas.TextWidth(s, IslandCanvas.Small, false, c.K) <= text.Width - 1), text, IslandCanvas.Small, false, 235);
                        break;
                    case BackId:
                        c.Plate(r, c.Lit(it) ? 40 : it.Enabled ? 20 : 8, 8);
                        c.Label(Lang.T("wall.back"), r, IslandCanvas.Small, false, it.Enabled ? 235 : 80, true);
                        break;
                    case PrevId: Arrow(c, it, false); break;
                    case NextId: Arrow(c, it, true); break;
                    case PageId: if (Pages > 1) c.Label("\u200E" + (page + 1) + "/" + Pages, r, IslandCanvas.Small, false, 170, true); break;
                    case CellId: Cell(c, it); break;
                    case FitId: DrawChip(c, it, Lang.T(FitKeys[it.Index]), service.Now != null && service.Now.Fit == Fits[it.Index]); break;
                    case EveryId: DrawChip(c, it, Lang.T(EveryKeys[it.Index]), (int)service.Every == it.Index); break;
                    case ScreenId: DrawChip(c, it, it.Index == 0 ? Lang.T("wall.all") : it.Index.ToString(System.Globalization.CultureInfo.InvariantCulture), (string)it.Tag == service.Screen); break;
                }
            }
            // over the pictures, whatever the order of the items
            var said = l.Find(SayId);
            if (said == null) return;
            string words = Lang.T((string)said.Tag);
            if (service.Files != null && service.Files.Length > 0)
            {
                int wide = Math.Min(said.Rect.Width, (int)IslandCanvas.TextWidth(words, IslandCanvas.Small, true, c.K) + c.S(24));
                c.Fill(new Rectangle(said.Rect.X + (said.Rect.Width - wide) / 2, said.Rect.Y, wide, said.Rect.Height), Color.FromArgb(225, 22, 22, 26), 10);
                c.Label(words, said.Rect, IslandCanvas.Small, true, 245, true);
            }
            else c.Label(words, said.Rect, IslandCanvas.Body, false, 170, true);
        }

        static void DrawChip(IslandCanvas c, Item it, string text, bool on)
        {
            c.Plate(it.Rect, on ? 58 : c.Lit(it) ? 36 : 14, 8);
            c.Label(text, it.Rect, IslandCanvas.Small, on, on ? 250 : c.Lit(it) ? 230 : 175, true);
        }

        internal static void Arrow(IslandCanvas c, Item it, bool forward)
        {
            if (c.Lit(it)) c.Plate(it.Rect, 32, 8);
            var m = c.Middle(it.Rect, 10);
            bool right = forward != c.Rtl;
            float back = m.X + m.Width * (right ? .3f : .7f), tip = m.X + m.Width * (right ? .72f : .28f);
            var mode = c.G.SmoothingMode;
            c.G.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(IslandCanvas.White(!it.Enabled ? 50 : c.Lit(it) ? 240 : 170), Math.Max(1.3f, 1.5f * c.K)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                c.G.DrawLines(pen, new[] { new PointF(back, m.Y), new PointF(tip, m.Y + m.Height / 2), new PointF(back, m.Bottom) });
            c.G.SmoothingMode = mode;
        }

        void Cell(IslandCanvas c, Item it)
        {
            string path = (string)it.Tag;
            var picture = service.Preview(path);
            if (picture == null)
            {
                c.Plate(it.Rect, 12, 8);
                if (!service.Bad(path)) return;
                var m = c.Middle(it.Rect, 11);
                using (var pen = new Pen(IslandCanvas.White(70), Math.Max(1.3f, 1.4f * c.K)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    c.G.DrawLine(pen, m.X, m.Y, m.Right, m.Bottom);
                    c.G.DrawLine(pen, m.X, m.Bottom, m.Right, m.Y);
                }
                return;
            }
            var mode = c.G.SmoothingMode;
            c.G.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new TextureBrush(picture, WrapMode.TileFlipXY))
            using (var shape = LayeredForm.Round(it.Rect, 8 * c.K))
            {
                brush.TranslateTransform(it.Rect.X, it.Rect.Y);
                c.G.FillPath(brush, shape);
                if (c.Lit(it)) using (var br = new SolidBrush(IslandCanvas.White(40))) c.G.FillPath(br, shape);
            }
            if (service.IsPresent(path))
            {
                float line = 2 * c.K;
                using (var pen = new Pen(Color.White, line)) using (var ring = LayeredForm.Round(RectangleF.Inflate(it.Rect, -line / 2, -line / 2), 7 * c.K)) c.G.DrawPath(pen, ring);
                int d = c.S(18), gap = c.S(5);
                var dot = new Rectangle(c.Rtl ? it.Rect.X + gap : it.Rect.Right - gap - d, it.Rect.Y + gap, d, d);
                using (var br = new SolidBrush(Color.White)) c.G.FillEllipse(br, dot);
                c.Icon(Glyph.Check, dot, 11, Color.FromArgb(255, 24, 24, 28));
            }
            c.G.SmoothingMode = mode;
        }

        // ------------------------------------------------------------------ input

        bool TurnBy(int pages)
        {
            int next = Math.Max(0, Math.Min(Pages - 1, page + pages));
            if (next == page) return false;
            page = next; since = Uptime();
            return true;
        }

        public override void Click(Item it)
        {
            if (service == null || !listening) return;
            switch (it.Id)
            {
                case FolderId: CloseIsland(); service.ChooseFolder(); break;      // the window for it needs the room and the keyboard
                case BackId: service.GoBack(); break;
                case PrevId: if (TurnBy(-1)) OnChanged(); break;
                case NextId: if (TurnBy(1)) OnChanged(); break;
                case CellId: if (Uptime() - since >= SettleTime.TotalMilliseconds) service.Set((string)it.Tag); break;
                case FitId: service.SetFit(Fits[it.Index]); break;
                case EveryId: service.SetEvery((WallEvery)it.Index); break;
                case ScreenId: service.SetScreen((string)it.Tag); break;
            }
        }

        public override bool Wheel(Item it, int steps) { return listening && Visible && TurnBy(Math.Sign(steps)); }

        // ------------------------------------------------------------------ pictures

        public override string[] Scenes { get { return new[] { "", "screens", "empty", "loading", "failed", "hidden" }; } }

        public override void Fake(string scene)
        {
            hide = scene == "hidden";
            notice = scene == "failed" ? "wall.failed" : null;
            noticeAt = Uptime();
            page = 0; sought = scene != "";
            string folder = @"C:\made-up\" + (Lang.Code == "tr" ? "Manzaralar" : Lang.Code == "ar" ? "مناظر" : "Landscapes");
            var files = scene == "loading" ? null : scene == "empty" ? new string[0] : Enumerable.Range(1, 20).Select(i => folder + "\\" + i + ".jpg").ToArray();
            var state = new WallState { Screens = scene == "screens" ? new[] { "1", "2" } : new[] { "1" }, Fit = WallpaperService.Fill };
            state.Pictures = state.Screens.Select(s => files != null && files.Length > 0 ? files[1] : "").ToArray();
            service = WallpaperService.MadeUp(folder, files, Hills, state, scene == "empty" ? "wall.empty" : null, files != null && files.Length > 0);
        }

        /// <summary>A made-up landscape; the fifth is one that cannot be read.</summary>
        static Bitmap Hills(string path)
        {
            int n = int.Parse(Path.GetFileNameWithoutExtension(path));
            if (n == 5) return null;
            var b = new Bitmap(240, 140);
            using (var g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var sky = new[] { Color.FromArgb(255, 170, 120), Color.FromArgb(120, 180, 240), Color.FromArgb(60, 60, 120), Color.FromArgb(240, 200, 150), Color.Gray, Color.FromArgb(150, 210, 200) }[(n - 1) % 6];
                using (var br = new LinearGradientBrush(new Rectangle(0, 0, 240, 140), sky, Color.FromArgb(sky.R / 2 + 60, sky.G / 2 + 50, sky.B / 2 + 70), 90f)) g.FillRectangle(br, 0, 0, 240, 140);
                using (var br = new SolidBrush(Color.FromArgb(200, 255, 245, 220))) g.FillEllipse(br, 20 + n * 23 % 140, 14, 22, 22);
                for (int i = 0; i < 3; i++)
                    using (var br = new SolidBrush(Color.FromArgb(sky.R / (3 + i), sky.G / (3 + i) + 14, sky.B / (3 + i) + 10)))
                        g.FillClosedCurve(br, new[] { new Point(-60, 150), new Point(-30, 80 + i * 14), new Point(50 + n * 17 % 60, 50 + i * 20), new Point(130, 82 + i * 12), new Point(200, 60 + i * 18), new Point(280, 90 + i * 10), new Point(290, 150) });
            }
            return b;
        }
    }
}
