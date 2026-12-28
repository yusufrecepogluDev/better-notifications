using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>The island's shelf: files and folders dropped onto it, kept at hand. See FileShelf.</summary>
    sealed class ShelfPanel : IslandPanel
    {
        public const int RowId = 1, ShowId = 2, DropId = 3, ClearId = 4, EmptyId = 5, NoticeId = 6, HiddenId = 7, AboveId = 8;
        const int Shown = 5, High = 40, Top = 26, NoticeMs = 4000;

        ShelfService service;
        FileShelf made;                   // for pictures and tests
        readonly SteadyList<ShelfItem> rows;
        bool hide, listening;
        string notice;
        long noticeAt;
        int opening;                      // a late answer for an earlier opening does not close the island
        public Func<long> Uptime = Recent.Ticks;

        public ShelfPanel() : this(null) { }

        public ShelfPanel(ShelfService service)
        {
            this.service = service;
            rows = new SteadyList<ShelfItem>(Listed, Shown);
        }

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

        public override void Closed() { opening++; Listen(false); rows.Closed(); notice = null; }
        public override void Dispose() { Listen(false); }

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

        public override int TickMs { get { return notice != null ? 500 : 0; } }
        public override void Tick() { if (notice != null && Uptime() - noticeAt >= NoticeMs) notice = null; OnChanged(); }

        public override void DropFiles(string[] paths)
        {
            if (service == null) return;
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
                l.Add(ShowId, i, w - 54, y + 8, 24, 24).Tag = e;       // after the row: found first
                l.Add(DropId, i, w - 28, y + 8, 24, 24).Tag = e;
            }
            float height = Top + Math.Max(1, slots.Length) * High;
            if (any || s == null) return height;
            if (s.Items.Count == 0) { if (!s.Loading && !s.Broken) l.Text(EmptyId, 0, 0, Top, w, height - Top); }
            else if (slots.Length == 0) l.Text(AboveId, 0, 0, Top, w, High).Tag = s.Items.Count;
            return height;
        }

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
            var box = c.Lead(it.Rect, 26, 50, out text);
            c.Fill(box, IslandCanvas.White(e.Missing ? 8 : 18), 7);
            if (e.IsFolder) Folder(c, box, 14, e.Missing ? 70 : 190);
            else Sheet(c, box, 14, e.Missing ? 70 : 190);
            string where = e.Missing ? Lang.T("island.shelf.missing") : FileNames.Clean(Path.GetDirectoryName(e.Path) ?? e.Path);
            string name = FileNames.Fit(FileNames.Clean(e.Name), s => IslandCanvas.TextWidth(s, IslandCanvas.Body, false, c.K) <= text.Width - 1);
            c.Label(name, new Rectangle(text.X, it.Rect.Y + c.S(3), text.Width, c.S(18)), IslandCanvas.Body, false, e.Missing ? 110 : 240);
            c.Label(where, new Rectangle(text.X, it.Rect.Y + c.S(20), text.Width, c.S(16)), IslandCanvas.Small, false, e.Missing ? 150 : 130);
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
            if (it.Id == ClearId) { s.Clear(); OnChanged(); return; }
            var e = it.Tag as ShelfItem;
            if (e == null || !s.Items.Contains(e)) return;
            if (it.Id == DropId) { s.Remove(e); OnChanged(); return; }
            if (e.Missing || service == null || it.Id != RowId && it.Id != ShowId) return;
            int now = opening;
            service.Open(e, it.Id == ShowId, ok => { if (ok && now == opening) CloseIsland(); });      // not there: it stays, and the row says so
        }

        public override bool Wheel(Item it, int steps) { return Visible && rows.Wheel(steps); }

        // ------------------------------------------------------------------ pictures

        public override string[] Scenes { get { return new[] { "", "full", "empty", "hidden" }; } }

        public override void Fake(string scene)
        {
            bool tr = Lang.Code == "tr", ar = Lang.Code == "ar";
            made = new FileShelf();
            hide = scene == "hidden";
            notice = null;
            rows.ToTop();
            if (scene == "empty") return;
            made.Add(new[]
            {
                @"C:\made-up\" + (tr ? "Belgeler\\Tatil planı ve çok uzun bir dosya adı, sığmayacak kadar uzun.pdf" : ar ? "المستندات\\خطة العطلة واسم ملف طويل جدًا لا يتسع له السطر.pdf" : "Documents\\A holiday plan with a file name far too long to fit.pdf"),
                @"C:\made-up\" + (tr ? "Resimler\\Yaz 2030" : ar ? "الصور\\صيف 2030" : "Pictures\\Summer 2030"),
                @"C:\made-up\" + (tr ? "İndirilenler\\eski-sunum.pptx" : ar ? "التنزيلات\\عرض-قديم.pptx" : "Downloads\\old-slides.pptx"),
            }, false, false);
            var list = Listed().ToArray();
            made.Mark(list, new[] { false, false, true }, new[] { false, true, false });
            if (scene == "full") { notice = Lang.T("island.shelf.full"); noticeAt = Uptime(); }
        }
    }
}
