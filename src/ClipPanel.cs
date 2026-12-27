using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>The island's page of what was copied, to copy it again. See ClipService.</summary>
    sealed class ClipPanel : IslandPanel
    {
        public const int RowId = 1, PinId = 2, DropId = 3, ClearId = 4, EmptyId = 5, NoticeId = 6, SearchId = 7, AboveId = 8, HiddenId = 9;
        const int Shown = 5, High = 46, Top = 62, Side = 30, LongestText = 200, NoticeMs = 4000, AskMs = 6000;

        ClipService service;
        ClipHistory made;                 // for pictures and tests, instead of the service's
        readonly IslandTextField field = new IslandTextField { MaxLength = 100 };
        readonly SteadyList<ClipItem> rows;
        bool hide, listening;
        string notice;                    // a passing one, and since when
        long noticeAt, askedAt, clickedAt;
        bool asking;                      // "clear all" was clicked and pinned ones are left: once more takes them
        int opening;                      // a late answer for an earlier opening is dropped
        readonly Dictionary<ClipItem, Bitmap> thumbs = new Dictionary<ClipItem, Bitmap>();
        readonly HashSet<ClipItem> tried = new HashSet<ClipItem>();
        readonly Dictionary<ClipItem, string[]> lines = new Dictionary<ClipItem, string[]>();
        float linesWidth;

        List<ClipItem> found;             // what the layout under way lists, searched once

        public IslandTextField Field { get { return field; } }
        public Func<long> Uptime = Recent.Ticks;
        /// <summary>Small pictures held at the moment.</summary>
        internal int Thumbs { get { return thumbs.Count; } }

        public ClipPanel() : this(null) { }

        public ClipPanel(ClipService service)
        {
            this.service = service;
            rows = new SteadyList<ClipItem>(() => found ?? Listed(), Shown);
            field.Hint = Lang.T("island.clipboard.search");
            field.Changed += delegate { asking = false; rows.ToTop(); OnChanged(); };
        }

        ClipHistory History { get { return made ?? (service == null ? null : service.History); } }

        /// <summary>Pinned first, then by age; only what matches the search.</summary>
        List<ClipItem> Listed()
        {
            var h = History;
            return h == null ? new List<ClipItem>() : h.Find(field.Text).OrderBy(i => i.Pinned ? 0 : 1).ToList();
        }

        /// <summary>What was copied may be shown: nobody who must not see it can.</summary>
        bool Visible { get { return !hide || Host.CaptureProtected; } }

        /// <summary>A clipboard.</summary>
        public override void DrawIcon(Graphics g, RectangleF r, Color c)
        {
            var mode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float w = Math.Max(1.3f, r.Width * .09f);
            using (var pen = new Pen(c, w))
            using (var br = new SolidBrush(c))
            {
                using (var p = LayeredForm.Round(new RectangleF(r.X + r.Width * .16f, r.Y + r.Height * .14f, r.Width * .68f, r.Height * .8f), r.Width * .12f)) g.DrawPath(pen, p);
                using (var p = LayeredForm.Round(new RectangleF(r.X + r.Width * .34f, r.Y + r.Height * .04f, r.Width * .32f, r.Height * .2f), r.Width * .06f)) g.FillPath(br, p);
                g.DrawLine(pen, r.X + r.Width * .33f, r.Y + r.Height * .48f, r.X + r.Width * .67f, r.Y + r.Height * .48f);
                g.DrawLine(pen, r.X + r.Width * .33f, r.Y + r.Height * .68f, r.X + r.Width * .57f, r.Y + r.Height * .68f);
            }
            g.SmoothingMode = mode;
        }

        public override void Start() { if (service == null) service = ClipService.Current; }
        public override void SettingsChanged(Settings s) { hide = s.HideFromCapture; field.Hint = Lang.T("island.clipboard.search"); lines.Clear(); }
        public override void Opened()
        {
            opening++;
            Listen(true);
            rows.ToTop();
            if (service != null) service.LookAgain();
        }

        public override void Closed()
        {
            opening++;
            Listen(false);
            rows.Closed();
            field.Text = "";
            notice = null;
            asking = false;
            Drop();
        }

        public override void Dispose() { opening++; Listen(false); Drop(); }

        void Drop()
        {
            foreach (var b in thumbs.Values) b.Dispose();
            thumbs.Clear(); tried.Clear(); lines.Clear();
        }

        /// <summary>What was kept for drawing entries that are gone.</summary>
        void Prune(ClipHistory h)
        {
            if (h == null) { Drop(); return; }
            if (tried.Count == 0 && lines.Count == 0) return;
            var have = new HashSet<ClipItem>(h.Items);
            foreach (var gone in thumbs.Keys.Where(e => !have.Contains(e)).ToList()) { thumbs[gone].Dispose(); thumbs.Remove(gone); }
            tried.RemoveWhere(e => !have.Contains(e));
            foreach (var gone in lines.Keys.Where(e => !have.Contains(e)).ToList()) lines.Remove(gone);
        }

        void Listen(bool on)
        {
            if (service == null || on == listening) return;
            listening = on;
            if (on) service.Changed += More; else service.Changed -= More;
        }

        void More() { rows.Changed(); OnChanged(); }

        public override bool NothingToShow { get { var h = History; return h == null || h.Items.Count == 0; } }

        public override void MouseOver(bool over)
        {
            rows.MouseOver(over);
            if (over) return;
            asking = false;
            OnChanged();
        }

        /// <summary>The ages move on; a passing line or question goes away sooner.</summary>
        public override int TickMs { get { return notice != null || asking ? 500 : 15000; } }

        public override void Tick()
        {
            if (notice != null && Uptime() - noticeAt >= NoticeMs) notice = null;
            if (asking && Uptime() - askedAt >= AskMs) asking = false;
            OnChanged();
        }

        void Say(string key)
        {
            notice = Lang.T(key);
            noticeAt = Uptime();
            OnChanged();
        }

        // ------------------------------------------------------------------ layout

        string ClearText { get { return Lang.T(asking ? "island.clipboard.clearpinned" : "island.notifications.clear"); } }

        public override float Build(PanelLayout l)
        {
            float w = PanelLayout.Width;
            if (!Visible) { l.Text(HiddenId, 0, 0, 0, w, High); return High; }
            var h = History;
            l.Field(SearchId, field, 0, 0, w, 30);
            Prune(h);
            var list = found = Listed();
            var slots = rows.Take(Math.Max(1, Math.Min(Shown, (int)((l.MostHeight - Top) / High))));
            found = null;

            // The line between the box and the rows is always there, so that nothing below it ever moves for it
            float clear = 0;
            if (h != null && h.Items.Count > 0 && field.Text.Length == 0)      // not while a part is hidden by the search
            {
                clear = Math.Min(w, IslandCanvas.TextWidth(ClearText, IslandCanvas.Small, false, l.K) / l.K + 20);
                l.Add(ClearId, 0, w - clear, 36, clear, 22);
            }
            string say = notice;
            if (say == null && service != null && made == null) say = service.Broken ? Lang.T("island.clipboard.unsaved") : service.Blind ? Lang.T("island.clipboard.blind") : service.NotDeleted ? Lang.T("island.clipboard.notdeleted") : service.Earlier ? Lang.T("island.clipboard.earlier.short") : null;
            if (say != null) l.Text(NoticeId, 0, 0, 36, w - clear - 6, 22).Tag = say;

            bool any = false;
            for (int i = 0; i < slots.Length; i++)
            {
                var e = slots[i];
                if (!list.Contains(e)) continue;      // gone: its place stays empty
                any = true;
                float y = Top + i * High;
                l.Add(RowId, i, 0, y, w, High).Tag = e;
                l.Add(PinId, i, w - 52, y + 3, 24, 22).Tag = e;       // after the row: found first
                l.Add(DropId, i, w - 26, y + 3, 24, 22).Tag = e;
            }
            float height = Top + Math.Max(1, slots.Length) * High;
            if (any || h == null) return height;
            // "Empty" only when that is known: not while the stored list is being read, nor while nothing is watched
            if (list.Count == 0)
            {
                if (made != null || service == null || !service.Loading && !service.Blind && !service.Broken) l.Text(EmptyId, 0, 0, Top, w, height - Top).Tag = field.Text.Length == 0 ? "island.clipboard.empty" : h.HasLongText ? "island.clipboard.onlystart" : "island.clipboard.nomatch";
            }
            else if (slots.Length == 0) l.Text(AboveId, 0, 0, Top, w, High).Tag = list.Count;       // they came while the empty list was under the mouse
            return height;
        }

        // ------------------------------------------------------------------ drawing

        public override void Draw(IslandCanvas c, PanelLayout l)
        {
            foreach (var it in l.Items)
            {
                var r = it.Rect;
                var e = it.Tag as ClipItem;
                switch (it.Id)
                {
                    case SearchId: c.Field(it); break;
                    case HiddenId: c.Label(Lang.T("island.clipboard.hidden"), r, IslandCanvas.Body, false, 170, true); break;
                    case EmptyId: c.Label(Lang.T((string)it.Tag), r, IslandCanvas.Body, false, 170, true); break;
                    case NoticeId: c.Label((string)it.Tag, r, IslandCanvas.Small, false, 225); break;
                    case AboveId: c.Label("\u2191 " + it.Tag, r, IslandCanvas.Small, true, 235, true); break;
                    case ClearId:
                        if (asking || c.Lit(it)) c.Plate(r, asking ? 48 : 32, 8);
                        c.Label(ClearText, r, IslandCanvas.Small, false, asking || c.Lit(it) ? 240 : 170, true);
                        break;
                    case RowId: Row(c, it, e); break;
                    case PinId:
                        if (c.Lit(it)) c.Plate(r, 40, 8);
                        c.Icon(Glyph.Star, r, 13, e.Pinned ? c.Accent : IslandCanvas.White(c.Lit(it) ? 240 : 110), false, e.Pinned);      // filled: pinned
                        break;
                    case DropId: RecentPanel.Cross(c, it); break;
                }
            }
        }

        void Row(IslandCanvas c, Item it, ClipItem e)
        {
            c.Row(it);
            Rectangle text;
            var box = c.Lead(it.Rect, Side, 48, out text);
            if (e.Kind == ClipKind.Picture) Thumb(c, box, e);
            else
            {
                c.Fill(box, IslandCanvas.White(18), 7);
                Mark(c, box, e.Kind == ClipKind.Files);
            }

            string first, second;
            int alpha = 240;
            if (e.Kind == ClipKind.Text)
            {
                var two = Lines(c, e, text.Width);
                first = two[0]; second = two[1];
            }
            else if (e.Kind == ClipKind.Files)
            {
                first = Names(c, e, text.Width);
                second = e.Data.Files.Length == 1 ? Lang.T("island.clipboard.file") : Lang.T("island.clipboard.files", e.Data.Files.Length);
                alpha = 160;
            }
            else
            {
                first = Lang.T("island.clipboard.picture");
                second = "\u200E" + e.Width + " \u00D7 " + e.Height;
                alpha = 160;
            }
            c.Label(first, new Rectangle(text.X, it.Rect.Y + c.S(second.Length == 0 ? 13 : 5), text.Width, c.S(18)), IslandCanvas.Body, false, 240);
            c.Label(second, new Rectangle(text.X, it.Rect.Y + c.S(23), text.Width, c.S(18)), e.Kind == ClipKind.Text ? IslandCanvas.Body : IslandCanvas.Small, false, alpha);

            var end = new Rectangle(c.Rtl ? it.Rect.X + c.S(2) : it.Rect.Right - c.S(52), it.Rect.Y + c.S(27), c.S(50), c.S(15));
            c.Label(Age(e), end, IslandCanvas.Small, false, 140, true);
        }

        static string Age(ClipItem e)
        {
            long min = Math.Max(0, (long)(DateTime.UtcNow - e.Time).TotalMinutes);
            if (min < 1) return Lang.T("island.notifications.now");
            if (min < 60) return Lang.T("island.notifications.min", min);
            if (min < 1440) return Lang.T("island.notifications.hour", min / 60);
            return Lang.T("island.notifications.day", min / 1440);
        }

        /// <summary>The files' names, each cut where it must be so that its ending still shows.</summary>
        string Names(IslandCanvas c, ClipItem e, int width)
        {
            Fitted(width);
            string[] two;
            if (lines.TryGetValue(e, out two)) return two[0];
            string s = FileNames.List(e.Data.Files, t => IslandCanvas.TextWidth(t, IslandCanvas.Body, false, c.K), width - 1);
            lines[e] = new[] { s, "" };
            return s;
        }

        void Fitted(int width) { if (linesWidth != width) { lines.Clear(); linesWidth = width; } }

        /// <summary>A text on two lines, broken between words where that loses little.</summary>
        string[] Lines(IslandCanvas c, ClipItem e, int width)
        {
            Fitted(width);
            string[] two;
            if (lines.TryGetValue(e, out two)) return two;
            string s = ClipItem.OneLine(e.Data.Text, LongestText);
            Func<int, bool> fits = n => IslandCanvas.TextWidth(s.Substring(0, n), IslandCanvas.Body, false, c.K) <= width;
            if (fits(s.Length)) two = new[] { s, "" };
            else
            {
                int lo = 1, hi = s.Length;
                while (hi - lo > 1) { int mid = (lo + hi) / 2; if (fits(mid)) lo = mid; else hi = mid; }
                int space = s.LastIndexOf(' ', lo);
                if (space > lo / 2) lo = space;
                else if (lo > 1 && char.IsHighSurrogate(s[lo - 1])) lo--;      // never half an emoji
                two = new[] { s.Substring(0, lo), s.Substring(lo).TrimStart() };
            }
            return lines[e] = two;
        }

        /// <summary>A sheet with lines of text, or one behind another for files.</summary>
        static void Mark(IslandCanvas c, Rectangle box, bool files)
        {
            var r = c.Middle(box, 14);
            var mode = c.G.SmoothingMode;
            c.G.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(IslandCanvas.White(170), Math.Max(1.2f, 1.3f * c.K)))
            {
                float x = r.X + r.Width * .14f, w = r.Width * .6f;
                if (files)
                {
                    c.G.DrawRectangle(pen, x + r.Width * .16f, r.Y, w, r.Height * .76f);
                    c.G.DrawRectangle(pen, x - r.Width * .06f, r.Y + r.Height * .22f, w, r.Height * .76f);
                }
                else for (int i = 0; i < 3; i++) c.G.DrawLine(pen, r.X, r.Y + r.Height * (.22f + .28f * i), r.X + r.Width * (i == 2 ? .6f : 1f), r.Y + r.Height * (.22f + .28f * i));
            }
            c.G.SmoothingMode = mode;
        }

        void Thumb(IslandCanvas c, Rectangle box, ClipItem e)
        {
            Bitmap b;
            if (!thumbs.TryGetValue(e, out b) && tried.Add(e) && service != null)
            {
                // Decoding a screen-sized picture takes a while: not on this thread
                int now = opening;
                var png = e.Data.Png;
                service.Work(() =>
                {
                    var small = Small(png);
                    if (small != null) Post(() =>
                    {
                        if (now != opening || History == null || !History.Items.Contains(e)) { small.Dispose(); return; }
                        thumbs[e] = small;
                        Redraw();
                    });
                });
                thumbs.TryGetValue(e, out b);
            }
            if (b == null) c.Fill(box, IslandCanvas.White(18), 7);
            else c.G.DrawImage(b, box);
        }

        /// <summary>The middle of a picture as a small square, or null if it is none.</summary>
        static Bitmap Small(byte[] png)
        {
            try
            {
                using (var source = new MemoryStream(png))
                using (var image = Image.FromStream(source))
                {
                    const int size = 64;
                    var b = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(b))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        float side = Math.Min(image.Width, image.Height);
                        g.DrawImage(image, new RectangleF(0, 0, size, size), new RectangleF((image.Width - side) / 2, (image.Height - side) / 2, side, side), GraphicsUnit.Pixel);
                    }
                    return b;
                }
            }
            catch (Exception) { return null; }
        }

        // ------------------------------------------------------------------ input

        public override void Click(Item it)
        {
            var h = History;
            if (h == null) return;
            if (it.Id == ClearId) { Clear(h); return; }
            var e = it.Tag as ClipItem;
            if (e == null || !h.Items.Contains(e)) return;
            asking = false;
            if (it.Id == PinId)
            {
                if (!h.Pin(e, !e.Pinned)) Say("island.clipboard.nopin");
                OnChanged();
            }
            else if (it.Id == DropId) { h.Delete(e); OnChanged(); }
            else if (it.Id == RowId && service != null)
            {
                notice = null;
                int now = opening;
                service.Copy(e, ok =>
                {
                    if (now != opening) return;      // the user has left meanwhile
                    if (ok) CloseIsland(); else Say("island.clipboard.busy");
                });
            }
        }

        /// <summary>
        /// Pinned ones stay; asked a second time they go too. Not by a double click, however slow, nor by clicking on and on:
        /// every click that comes too soon starts the wait anew.
        /// </summary>
        void Clear(ClipHistory h)
        {
            long now = Uptime(), before = clickedAt;
            clickedAt = now;
            if (asking && now - askedAt < AskMs)
            {
                if (now - before < SettleTime.TotalMilliseconds) return;
                asking = false;
                h.Clear(true);
            }
            else
            {
                h.Clear();
                asking = h.Items.Count > 0;
                askedAt = now;
            }
            OnChanged();
        }

        public override bool Wheel(Item it, int steps) { return Visible && rows.Wheel(steps); }

        // ------------------------------------------------------------------ pictures

        public override string[] Scenes { get { return new[] { "", "asking", "search", "empty", "hidden" }; } }

        public override void Fake(string scene)
        {
            bool tr = Lang.Code == "tr", ar = Lang.Code == "ar";
            made = new ClipHistory();
            Drop();
            rows.ToTop();
            hide = scene == "hidden";
            field.Hint = Lang.T("island.clipboard.search");
            field.Text = "";
            notice = null;
            asking = false;
            if (scene == "empty") return;
            var now = DateTime.UtcNow;
            made.Add(ClipData.OfText(tr ? "Toplantı yarın saat 14:00'te, üçüncü kattaki küçük odada. Sunum dosyasını da getirmeyi unutma lütfen."
                : ar ? "الاجتماع غدًا في الساعة الثانية ظهرًا في الغرفة الصغيرة بالطابق الثالث. لا تنس ملف العرض من فضلك."
                : "The meeting is tomorrow at 2 pm in the small room on the third floor. Please do not forget the slides."), now.AddDays(-2));
            made.Pin(made.Items[0], true);
            made.Add(ClipData.OfFiles(@"C:\made-up\" + (tr ? "rapor.docx" : ar ? "تقرير.docx" : "report.docx"), @"C:\made-up\" + (tr ? "bütçe.xlsx" : ar ? "الميزانية.xlsx" : "budget.xlsx")), now.AddHours(-3));
            var png = Sample();
            made.Add(ClipData.OfPicture(png), now.AddMinutes(-25));
            thumbs[made.Items[0]] = Small(png);
            tried.Add(made.Items[0]);
            made.Add(ClipData.OfText("https://example.com/a/very/long/address/that/does/not/fit/on/one/line?with=parameters&and=more"), now.AddMinutes(-4));
            made.Add(ClipData.OfText(tr ? "Merhaba \U0001F44B" : ar ? "مرحبا \U0001F44B" : "Hello there \U0001F44B"), now);
            if (scene == "search") field.Text = tr ? "rapor" : ar ? "تقرير" : "report";
            if (scene == "asking") { asking = true; askedAt = Uptime(); notice = Lang.T("island.clipboard.busy"); noticeAt = Uptime(); }
        }

        static byte[] Sample()
        {
            using (var b = new Bitmap(160, 90))
            using (var m = new MemoryStream())
            {
                using (var g = Graphics.FromImage(b))
                {
                    using (var br = new LinearGradientBrush(new Rectangle(0, 0, 160, 90), Color.FromArgb(80, 160, 230), Color.FromArgb(250, 180, 110), 90f)) g.FillRectangle(br, 0, 0, 160, 90);
                    using (var br = new SolidBrush(Color.FromArgb(50, 90, 60))) g.FillPolygon(br, new[] { new Point(0, 90), new Point(60, 40), new Point(110, 75), new Point(130, 60), new Point(160, 90) });
                }
                b.Save(m, ImageFormat.Png);
                return m.ToArray();
            }
        }
    }
}
