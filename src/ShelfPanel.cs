using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>The island's shelf: files and folders dropped onto it, kept at hand. See FileShelf.</summary>
    sealed class ShelfPanel : IslandPanel
    {
        public const int RowId = 1, ShowId = 2, DropId = 3, ClearId = 4, EmptyId = 5, NoticeId = 6, HiddenId = 7, AboveId = 8, EyeId = 9, BackId = 10, NameId = 11, ViewId = 12, InfoId = 13;
        const int Shown = 5, High = 40, Top = 26, NoticeMs = 4000, ViewHeight = 176, InfoHeight = 24;
        const float LetterSize = 11.5f, LineHeight = 15, Pad = 6;        // of a text that is looked at
        /// <summary>Letters in a line of it: all are equally wide.</summary>
        const int Letters = (int)((PanelLayout.Width - 2 * Pad) / (LetterSize * .55f));

        ShelfService service;
        FileShelf made;                   // for pictures and tests
        readonly SteadyList<ShelfItem> rows;
        bool hide, listening;
        string notice;
        long noticeAt;
        int opening;                      // a late answer for an earlier opening does not close the island
        public Func<long> Uptime = Recent.Ticks;
        internal FilePreview Preview;     // a file is looked at in place of the list while its Result is there
        ShelfItem viewed;
        float scale = 1;                  // of the last layout
        int fitting = 1;                  // lines of a text that are seen at once

        public ShelfPanel() : this(null) { }

        public ShelfPanel(ShelfService service)
        {
            this.service = service;
            rows = new SteadyList<ShelfItem>(Listed, Shown);
            Use(new FilePreview(a => Post(a)));
        }

        internal void Use(FilePreview p) { Preview = p; p.Changed += OnChanged; }
        bool Viewing { get { return Preview.Result != null; } }

        FileShelf Shelf { get { return made ?? (service == null ? null : service.Shelf); } }
        List<ShelfItem> Listed() { var s = Shelf; return s == null ? new List<ShelfItem>() : s.Items.ToList(); }

        /// <summary>File names say a lot: nobody who must not see them may.</summary>
        bool Visible { get { return !hide || Host.CaptureProtected; } }

        public override bool TakesFiles { get { return true; } }
        public override bool NothingToShow { get { var s = Shelf; return s == null || s.Items.Count == 0; } }

        /// <summary>A tray with something going into it.</summary>
        public override void DrawIcon(Graphics g, RectangleF r, Color c)
        {
            var mode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(c, Math.Max(1.3f, r.Width * .09f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                Func<float, float, PointF> at = (x, y) => new PointF(r.X + r.Width * x, r.Y + r.Height * y);
                g.DrawLines(pen, new[] { at(.08f, .56f), at(.08f, .9f), at(.92f, .9f), at(.92f, .56f) });
                g.DrawLine(pen, at(.5f, .08f), at(.5f, .62f));
                g.DrawLines(pen, new[] { at(.3f, .44f), at(.5f, .64f), at(.7f, .44f) });
            }
            g.SmoothingMode = mode;
        }

        public override void Start() { if (service == null) service = ShelfService.Current; }
        public override void SettingsChanged(Settings s) { hide = s.HideFromCapture; }

        public override void Opened()
        {
            opening++;
            Listen(true);
            rows.ToTop();
            if (service != null) service.Look();
        }

        public override void Closed() { opening++; Listen(false); rows.Closed(); notice = null; Leave(); }
        public override void Dispose() { Listen(false); Leave(); }
        void Leave() { viewed = null; Preview.Drop(); }

        void Listen(bool on)
        {
            if (service == null || on == listening) return;
            listening = on;
            if (on) service.Changed += More; else service.Changed -= More;
        }

        void More() { rows.Changed(); OnChanged(); }

        public override void MouseOver(bool over)
        {
            rows.MouseOver(over);
            if (!over) OnChanged();
        }

        public override int TickMs { get { return Preview.Loading ? 250 : notice != null ? 500 : 0; } }
        public override void Tick()
        {
            Preview.Watch();
            if (notice != null && Uptime() - noticeAt >= NoticeMs) notice = null;
            OnChanged();
        }

        public override void DropFiles(string[] paths)
        {
            if (service == null) return;
            Leave();
            int added = service.Drop(paths);
            if (added < paths.Length && service.Shelf.Items.Count >= FileShelf.Limit) { notice = Lang.T("island.shelf.full"); noticeAt = Uptime(); }
            rows.ToTop();       // the user's own doing: show what came
            OnChanged();
        }

        public override string[] DragOut(Item it)
        {
            var e = it.Tag as ShelfItem;
            return it.Id == RowId && Usable(e) ? new[] { e.Path } : null;
        }

        bool Usable(ShelfItem e) { return e != null && !e.Missing && Shelf != null && Shelf.Items.Contains(e); }

        // ------------------------------------------------------------------ layout

        public override float Build(PanelLayout l)
        {
            float w = PanelLayout.Width;
            if (!Visible) { l.Text(HiddenId, 0, 0, 0, w, High); return High; }
            scale = l.K;
            if (Viewing) return BuildView(l);
            var s = Shelf;
            var slots = rows.Take(Math.Max(1, Math.Min(Shown, (int)((l.MostHeight - Top) / High))));
            float clear = 0;
            if (s != null && s.Items.Count > 0)
            {
                clear = Math.Min(w, IslandCanvas.TextWidth(Lang.T("island.notifications.clear"), IslandCanvas.Small, false, l.K) / l.K + 20);
                l.Add(ClearId, 0, w - clear, 0, clear, 22);
            }
            string say = notice ?? (made == null && s != null && s.Broken ? Lang.T("island.shelf.unsaved") : null);
            if (say != null) l.Text(NoticeId, 0, 0, 0, w - clear - 6, 22).Tag = say;

            bool any = false;
            for (int i = 0; i < slots.Length; i++)
            {
                var e = slots[i];
                if (!s.Items.Contains(e)) continue;      // gone: its place stays empty
                any = true;
                float y = Top + i * High;
                var row = l.Add(RowId, i, 0, y, w, High);
                row.Tag = e;
                row.DragsOut = !e.Missing;
                if (!e.Missing && !e.IsFolder) l.Add(EyeId, i, w - 80, y + 8, 24, 24).Tag = e;
                l.Add(ShowId, i, w - 54, y + 8, 24, 24).Tag = e;       // after the row: found first
                l.Add(DropId, i, w - 28, y + 8, 24, 24).Tag = e;
            }
            float height = Top + Math.Max(1, slots.Length) * High;
            if (any || s == null) return height;
            if (s.Items.Count == 0) { if (!s.Loading && !s.Broken) l.Text(EmptyId, 0, 0, Top, w, height - Top); }
            else if (slots.Length == 0) l.Text(AboveId, 0, 0, Top, w, High).Tag = s.Items.Count;
            return height;
        }

        /// <summary>As tall as a full list. The only button is far from the eye that was clicked, and what comes back under it is not one.</summary>
        float BuildView(PanelLayout l)
        {
            float w = PanelLayout.Width, h = Math.Max(60, Math.Min(ViewHeight, l.MostHeight - Top - InfoHeight));
            l.Add(BackId, 0, 0, 0, 28, 24);
            l.Text(NameId, 0, 34, 0, w - 34, 24);
            fitting = LinesIn(l.Text(ViewId, 0, 0, Top + 2, w, h - 2).Rect, l.K);
            l.Text(InfoId, 0, 0, Top + h, w, InfoHeight);
            return Top + h + InfoHeight;
        }

        static int LinesIn(Rectangle r, float k) { return Math.Max(1, (int)((r.Height / k - 2 * Pad) / LineHeight)); }

        // ------------------------------------------------------------------ drawing

        public override void Draw(IslandCanvas c, PanelLayout l)
        {
            foreach (var it in l.Items)
            {
                var r = it.Rect;
                var e = it.Tag as ShelfItem;
                switch (it.Id)
                {
                    case HiddenId: c.Label(Lang.T("island.clipboard.hidden"), r, IslandCanvas.Body, false, 170, true); break;
                    case EmptyId: c.Label(Lang.T("island.shelf.empty"), r, IslandCanvas.Body, false, 170, true); break;
                    case NoticeId: c.Label((string)it.Tag, r, IslandCanvas.Small, false, 225); break;
                    case AboveId: c.Label("\u2191 " + it.Tag, r, IslandCanvas.Small, true, 235, true); break;
                    case ClearId:
                        if (c.Lit(it)) c.Plate(r, 32, 8);
                        c.Label(Lang.T("island.notifications.clear"), r, IslandCanvas.Small, false, c.Lit(it) ? 240 : 170, true);
                        break;
                    case RowId: Row(c, it, e); break;
                    case EyeId:
                        if (c.Lit(it)) c.Plate(r, 40, 8);
                        Eye(c, r, c.Lit(it) ? 240 : 120);
                        break;
                    case BackId: WallpaperPanel.Arrow(c, it, false); break;
                    case NameId: if (viewed != null) c.Label(FileNames.Fit(FileNames.Clean(viewed.Name), t => IslandCanvas.TextWidth(t, IslandCanvas.Body, true, c.K) <= r.Width - 1), r, IslandCanvas.Body, true, 240); break;
                    case ViewId: View(c, r, Preview.Result); break;
                    case InfoId: c.Label(Info(Preview.Result), r, IslandCanvas.Small, false, 150); break;
                    case ShowId:
                        if (c.Lit(it)) c.Plate(r, 40, 8);
                        Folder(c, r, 13, c.Lit(it) ? 240 : e.Missing ? 40 : 120);
                        break;
                    case DropId: RecentPanel.Cross(c, it); break;
                }
            }
        }

        void Row(IslandCanvas c, Item it, ShelfItem e)
        {
            if (!e.Missing) c.Row(it);
            Rectangle text;
            var box = c.Lead(it.Rect, 26, e.Missing || e.IsFolder ? 50 : 76, out text);
            c.Fill(box, IslandCanvas.White(e.Missing ? 8 : 18), 7);
            if (e.IsFolder) Folder(c, box, 14, e.Missing ? 70 : 190);
            else Sheet(c, box, 14, e.Missing ? 70 : 190);
            string where = e.Missing ? Lang.T("island.shelf.missing") : FileNames.Clean(Path.GetDirectoryName(e.Path) ?? e.Path);
            string name = FileNames.Fit(FileNames.Clean(e.Name), s => IslandCanvas.TextWidth(s, IslandCanvas.Body, false, c.K) <= text.Width - 1);
            c.Label(name, new Rectangle(text.X, it.Rect.Y + c.S(3), text.Width, c.S(18)), IslandCanvas.Body, false, e.Missing ? 110 : 240);
            c.Label(where, new Rectangle(text.X, it.Rect.Y + c.S(20), text.Width, c.S(16)), IslandCanvas.Small, false, e.Missing ? 150 : 130);
        }

        static void Eye(IslandCanvas c, Rectangle r, int alpha)
        {
            var m = c.Middle(r, 15);
            var mode = c.G.SmoothingMode;
            c.G.SmoothingMode = SmoothingMode.AntiAlias;
            float y = m.Y + m.Height / 2, up = m.Height * .42f, d = m.Width * .3f;
            using (var pen = new Pen(IslandCanvas.White(alpha), Math.Max(1.2f, 1.3f * c.K)) { LineJoin = LineJoin.Round })
            {
                c.G.DrawBezier(pen, m.X, y, m.X + m.Width * .28f, y - up, m.X + m.Width * .72f, y - up, m.Right, y);
                c.G.DrawBezier(pen, m.X, y, m.X + m.Width * .28f, y + up, m.X + m.Width * .72f, y + up, m.Right, y);
                c.G.DrawEllipse(pen, m.X + (m.Width - d) / 2, y - d / 2, d, d);
            }
            c.G.SmoothingMode = mode;
        }

        void View(IslandCanvas c, Rectangle r, PreviewResult p)
        {
            if (p == null) return;
            if (p.Kind == PreviewKind.Picture && p.Picture != null)
            {
                float fit = Math.Min((float)r.Width / p.Picture.Width, (float)r.Height / p.Picture.Height);
                if (fit > .98f) fit = 1;       // drawn dot for dot, sharp; a small one is not blown up
                int w = Math.Max(1, (int)(p.Picture.Width * fit)), h = Math.Max(1, (int)(p.Picture.Height * fit));
                c.G.DrawImage(p.Picture, new Rectangle(r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h));
                return;
            }
            c.Plate(r, 12, 8);
            if (p.Kind != PreviewKind.Text || p.Lines.Length == 0)
            {
                string say = p.Kind == PreviewKind.Loading ? "island.d.loading" : p.Kind == PreviewKind.Cloud ? "preview.cloud" : p.Kind == PreviewKind.Missing ? "island.shelf.missing"
                    : p.Kind == PreviewKind.Slow ? "preview.slow" : p.Kind == PreviewKind.Text ? "preview.empty" : "preview.none";
                c.Label(Lang.T(say), new Rectangle(r.X + c.S(6), r.Y, r.Width - c.S(12), r.Height), IslandCanvas.Body, false, 190, true);
                return;
            }
            // Drawn plainly, not as a TextRun: that would keep the lines, and take off the spaces before them
            int shown = LinesIn(r, c.K), first = Math.Min(Preview.First, Math.Max(0, p.Lines.Length - shown));
            var clip = c.G.Save();
            c.G.SetClip(r, CombineMode.Intersect);
            using (var font = new Font("Consolas", LetterSize * c.K, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var br = new SolidBrush(IslandCanvas.White(225)))
            using (var left = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces })
            using (var right = new StringFormat(left) { FormatFlags = left.FormatFlags | StringFormatFlags.DirectionRightToLeft })
                for (int i = 0; i < shown && first + i < p.Lines.Length; i++)
                {
                    string s = p.Lines[first + i];
                    bool rtl = Lang.StartsRightToLeft(s);
                    c.G.DrawString(s, font, br, rtl ? r.Right - Pad * c.K : r.X + Pad * c.K, r.Y + (Pad + i * LineHeight) * c.K, rtl ? right : left);
                }
            c.G.Restore(clip);
            if (p.Lines.Length <= shown) return;
            float track = r.Height - 2 * Pad * c.K, bar = Math.Max(12 * c.K, track * shown / p.Lines.Length);
            c.Fill(new RectangleF(c.Rtl ? r.X + 2 * c.K : r.Right - 5 * c.K, r.Y + Pad * c.K + (track - bar) * first / (p.Lines.Length - shown), 3 * c.K, bar), IslandCanvas.White(70), 1.5f);
        }

        /// <summary>"1.2 MB · 3 May 2030 · 4000 × 3000", as far as it is known.</summary>
        internal static string Info(PreviewResult p)
        {
            if (p == null || !p.Known) return "";
            CultureInfo culture;
            try { culture = CultureInfo.GetCultureInfo(Lang.Code); } catch (CultureNotFoundException) { culture = CultureInfo.CurrentCulture; }
            // the marks keep numbers and units in their own order between right-to-left words
            Func<string, string> ltr = t => "\u200E" + t + "\u200E";
            string s = ltr(SizeText(p.Bytes, culture)) + "  \u00B7  " + p.Date.ToString("d MMM yyyy", culture);
            if (!p.Full.IsEmpty) s += "  \u00B7  " + ltr(p.Full.Width + " \u00D7 " + p.Full.Height);
            return p.More ? s + "  \u00B7  " + Lang.T("preview.start") : s;
        }

        internal static string SizeText(long bytes, CultureInfo culture)
        {
            var units = new[] { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int u = 0;
            while (v >= 1000 && u < units.Length - 1) { v /= 1024; u++; }
            return v.ToString(u == 0 || v >= 100 ? "0" : "0.#", culture) + " " + units[u];
        }

        /// <summary>A file.</summary>
        internal static void Sheet(IslandCanvas c, Rectangle box, float size, int alpha)
        {
            var m = c.Middle(box, size);
            using (var pen = new Pen(IslandCanvas.White(alpha), Math.Max(1.2f, 1.3f * c.K)) { LineJoin = LineJoin.Round })
            {
                var mode = c.G.SmoothingMode;
                c.G.SmoothingMode = SmoothingMode.AntiAlias;
                float x = m.X + m.Width * .14f, right = m.Right - m.Width * .14f, fold = m.Width * .26f;
                c.G.DrawPolygon(pen, new[] { new PointF(x, m.Y), new PointF(right - fold, m.Y), new PointF(right, m.Y + fold), new PointF(right, m.Bottom), new PointF(x, m.Bottom) });
                c.G.SmoothingMode = mode;
            }
        }

        internal static void Folder(IslandCanvas c, Rectangle box, float size, int alpha)
        {
            var m = c.Middle(box, size);
            var mode = c.G.SmoothingMode;
            c.G.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(IslandCanvas.White(alpha), Math.Max(1.2f, 1.3f * c.K)) { LineJoin = LineJoin.Round })
            {
                float top = m.Y + m.Height * .16f, lip = m.Y + m.Height * .3f, bottom = m.Bottom - m.Height * .12f;
                c.G.DrawPolygon(pen, new[] { new PointF(m.X, top), new PointF(m.X + m.Width * .4f, top), new PointF(m.X + m.Width * .52f, lip), new PointF(m.Right, lip), new PointF(m.Right, bottom), new PointF(m.X, bottom) });
            }
            c.G.SmoothingMode = mode;
        }

        // ------------------------------------------------------------------ input

        public override void Click(Item it)
        {
            var s = Shelf;
            if (s == null) return;
            if (it.Id == BackId) { Leave(); OnChanged(); return; }
            if (it.Id == ClearId) { s.Clear(); OnChanged(); return; }
            var e = it.Tag as ShelfItem;
            if (e == null || !s.Items.Contains(e)) return;
            if (it.Id == DropId) { s.Remove(e); OnChanged(); return; }
            if (it.Id == EyeId && !e.Missing)
            {
                viewed = e;
                Preview.Open(e.Path, (int)(PanelLayout.Width * scale), (int)((ViewHeight - 2) * scale), Letters);
                OnChanged();
                return;
            }
            if (e.Missing || service == null || it.Id != RowId && it.Id != ShowId) return;
            int now = opening;
            service.Open(e, it.Id == ShowId, ok => { if (ok && now == opening) CloseIsland(); });      // not there: it stays, and the row says so
        }

        public override bool Wheel(Item it, int steps) 
        {
            if (!Visible) return false;
            if (!Viewing) return rows.Wheel(steps);
            var p = Preview.Result;
            return p.Kind == PreviewKind.Text && Scroll(ref Preview.First, p.Lines.Length, fitting, steps * 3);
        }

        // ------------------------------------------------------------------ pictures

        public override string[] Scenes { get { return new[] { "", "full", "empty", "hidden", "picture", "text", "nothing" }; } }

        public override void Fake(string scene)
        {
            bool tr = Lang.Code == "tr", ar = Lang.Code == "ar";
            made = new FileShelf();
            hide = scene == "hidden";
            notice = null;
            rows.ToTop();
            Leave();
            if (scene == "empty") return;
            made.Add(new[]
            {
                @"C:\made-up\" + (tr ? "Belgeler\\Tatil planı ve çok uzun bir dosya adı, sığmayacak kadar uzun.pdf" : ar ? "المستندات\\خطة العطلة واسم ملف طويل جدًا لا يتسع له السطر.pdf" : "Documents\\A holiday plan with a file name far too long to fit.pdf"),
                @"C:\made-up\" + (tr ? "Resimler\\Yaz 2030" : ar ? "الصور\\صيف 2030" : "Pictures\\Summer 2030"),
                @"C:\made-up\" + (tr ? "İndirilenler\\eski-sunum.pptx" : ar ? "التنزيلات\\عرض-قديم.pptx" : "Downloads\\old-slides.pptx"),
            }, false, false);
            var list = Listed().ToArray();
            made.Mark(list, new[] { false, false, true }, new[] { false, true, false });
            viewed = list[2];
            var seen = new PreviewResult { Known = true, Bytes = 2411724, Date = new DateTime(2030, 3, 14) };
            if (scene == "picture")
            {
                seen.Kind = PreviewKind.Picture; seen.Full = new Size(4000, 3000);
                seen.Picture = new Bitmap(330, 248);
                using (var g = Graphics.FromImage(seen.Picture))
                using (var br = new LinearGradientBrush(new Rectangle(0, 0, 330, 248), Color.FromArgb(255, 170, 120), Color.FromArgb(70, 70, 150), 90f)) { g.FillRectangle(br, 0, 0, 330, 248); g.FillEllipse(Brushes.MistyRose, 140, 60, 60, 60); }
            }
            else if (scene == "text")
            {
                seen.Kind = PreviewKind.Text; seen.More = true; seen.Bytes = 90112;
                bool more = false;
                seen.Lines = PreviewReader.Lines(string.Concat(Enumerable.Range(1, 12).Select(i => (tr ? "## Gün " : ar ? "اليوم " : "## Day ") + i + "\n    " + (tr ? "Sabah yürüyüş, öğlen balık; akşam için çadırın yanında ateş yakılacak." : ar ? "نزهة في الصباح، وسمك عند الظهر، ونار بجانب الخيمة في المساء." : "A walk in the morning, fish at noon, and a fire next to the tent in the evening.") + "\n\n")), Letters, ref more);
            }
            else if (scene == "nothing") seen.Kind = PreviewKind.Nothing;
            else { viewed = null; seen = null; }
            Preview.Set(seen);
            if (scene == "full") { notice = Lang.T("island.shelf.full"); noticeAt = Uptime(); }
        }
    }
}
