using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace BetterNotifications
{
    /// <summary>What the pages of the island draw with, so that they all look alike. Rectangles are pixels (Item.Rect), sizes and radii are units (pixels at 100 %).</summary>
    sealed class IslandCanvas
    {
        public Graphics G;
        public float K = 1;
        /// <summary>Taken from the cover of the song, or a neutral light grey. For bars and small marks; text stays white.</summary>
        public Color Accent = IslandTint.Neutral;
        public Item Hot, Held;                      // under the mouse; being dragged
        /// <summary>A panel or field that wants to be drawn again after this many milliseconds sets it with Again.</summary>
        public int NextMs;

        // Sizes of text used everywhere
        public const float Title = 16, Body = 13, Small = 11.5f;

        public bool Rtl { get { return Lang.RightToLeft; } }
        public static Color White(int alpha) { return Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), 255, 255, 255); }
        public int S(float units) { return IslandLayout.S(units, K); }
        public bool Lit(Item it) { return it.Enabled && (ReferenceEquals(it, Hot) || ReferenceEquals(it, Held)); }
        public void Again(int ms) { if (ms > 0 && (NextMs == 0 || ms < NextMs)) NextMs = ms; }

        static Font Face(float px, bool strong) { return new Font(strong ? "Segoe UI Semibold" : "Segoe UI", px, FontStyle.Regular, GraphicsUnit.Pixel); }

        /// <summary>One line, cut with "…" if it is too long, from the side where reading starts.</summary>
        public void Label(string s, Rectangle r, float size, bool strong, int alpha, bool center = false) { Line(s, r, size, strong, alpha, center ? 1 : 0); }

        /// <summary>The same at the far side.</summary>
        public void LabelEnd(string s, Rectangle r, float size, bool strong, int alpha) { Line(s, r, size, strong, alpha, 2); }

        internal Action<string> Cut;     // tests: told of a text that did not fit

        void Line(string s, Rectangle r, float size, bool strong, int alpha, int place)
        {
            if (string.IsNullOrEmpty(s) || r.Width <= 0) return;
            using (var f = Face(size * K, strong))
            {
                var run = TextRun.Make(s, f, strong ? 600 : 400, White(alpha), r.Width, 0);
                if (Cut != null && TextRun.Make(s, f, strong ? 600 : 400, White(alpha), 4000, 0).Width > r.Width) Cut(s);
                float x = place == 1 ? r.X + (r.Width - run.Width) / 2 : (place == 2) != Rtl ? r.Right - run.Width : r.X;
                run.Draw(G, x, r.Y + (r.Height - size * K * 1.34f) / 2);
            }
        }

        /// <returns>pixels</returns>
        public static float TextWidth(string s, float size, bool strong, float k)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            using (var f = Face(size * k, strong)) return TextRun.Make(s, f, strong ? 600 : 400, Color.White, 4000, 0).Width;
        }

        public void Fill(RectangleF r, Color c, float radius)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (var p = LayeredForm.Round(r, radius * K)) using (var br = new SolidBrush(c)) G.FillPath(br, p);
        }

        /// <summary>The light, see-through plate behind buttons and marked rows.</summary>
        public void Plate(Rectangle r, int alpha, float radius) { Fill(r, White(alpha), radius); }

        /// <summary>A small picture in the middle of a rectangle.</summary>
        /// <param name="off">crossed out</param>
        /// <param name="on">filled in, or lit</param>
        public void Icon(Glyph glyph, Rectangle r, float size, Color c, bool off = false, bool on = false) { IslandIcons.Draw(G, glyph, Middle(r, size), c, off, on); }

        public RectangleF Middle(Rectangle r, float size) { int d = S(size); return new RectangleF(r.X + (r.Width - d) / 2f, r.Y + (r.Height - d) / 2f, d, d); }

        /// <summary>A large button: always a plate, brighter under the mouse or while its menu is open.</summary>
        public void Button(Item it, Glyph glyph, float size = 20, bool open = false)
        {
            Plate(it.Rect, open ? 54 : Lit(it) ? 40 : 20, 10);
            Icon(glyph, it.Rect, size, White(it.Enabled ? 235 : 80));
        }

        /// <summary>A small quiet button: a plate only under the mouse or while its menu is open.</summary>
        public void Quiet(Item it, Glyph glyph, float size = 15, bool open = false)
        {
            if (open || Lit(it)) Plate(it.Rect, open ? 48 : 32, 8);
            Icon(glyph, it.Rect, size, White(!it.Enabled ? 80 : open || Lit(it) ? 240 : 170));
        }

        /// <summary>The plate of a row in a list.</summary>
        public void Row(Item it, bool marked = false) { if (Lit(it)) Plate(it.Rect, 26, 8); else if (marked) Plate(it.Rect, 16, 8); }

        /// <summary>A square for a picture at the start of a row, and the rest of the row for text.</summary>
        public Rectangle Lead(Rectangle row, float size, out Rectangle rest) { return Lead(row, size, 0, out rest); }

        /// <param name="end">units kept free at the far side, for something else there</param>
        public Rectangle Lead(Rectangle row, float size, float end, out Rectangle rest)
        {
            int d = S(size), pad = S(8), gap = S(10), e = S(end) + pad;
            var box = new Rectangle(Rtl ? row.Right - pad - d : row.X + pad, row.Y + (row.Height - d) / 2, d, d);
            rest = Rtl ? new Rectangle(row.X + e, row.Y, box.X - gap - row.X - e, row.Height) : new Rectangle(box.Right + gap, row.Y, row.Right - e - box.Right - gap, row.Height);
            return box;
        }

        /// <summary>A square at the far side of a row.</summary>
        public Rectangle Trail(Rectangle row, float size) { int d = S(size), pad = S(10); return new Rectangle(Rtl ? row.X + pad : row.Right - pad - d, row.Y + (row.Height - d) / 2, d, d); }

        /// <summary>A straight bar with rounded ends. The knob is there while the mouse is on it.</summary>
        public void Slider(Rectangle r, float v, bool enabled, bool lit)
        {
            int th = Math.Max(3, S(4)), pad = S(IslandLayout.SliderPad);
            var track = new Rectangle(r.X + pad, r.Y + (r.Height - th) / 2, r.Width - pad * 2, th);
            int fill = (int)Math.Round(track.Width * Math.Max(0, Math.Min(1, v)));
            Fill(track, White(enabled ? 46 : 26), 2);
            var on = new Rectangle(Rtl ? track.Right - fill : track.X, track.Y, fill, th);
            if (fill > 0) Fill(on, enabled ? Accent : White(60), 2);
            if (!enabled || !lit) return;
            int d = S(12);
            float kx = Rtl ? on.X : on.Right;
            using (var br = new SolidBrush(Color.White)) G.FillEllipse(br, kx - d / 2f, r.Y + (r.Height - d) / 2f, d, d);
        }

        /// <summary>A text box with its hint, selection and caret.</summary>
        public void Field(Item it) { if (it.Field != null) it.Field.Draw(this, it.Rect, Lit(it)); }
    }
}
