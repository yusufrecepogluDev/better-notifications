using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace BetterNotifications
{
    /// <summary>A picture that is drawn into again and again and handed to Windows without a copy.</summary>
    sealed class Surface : IDisposable
    {
        readonly Dib dib;
        public readonly Bitmap Image;
        public readonly Graphics G;
        public int W { get { return dib.W; } }
        public int H { get { return dib.H; } }
        public IntPtr Dc { get { return dib.Dc; } }
        public IntPtr Bits { get { return dib.Bits; } }

        [DllImport("msimg32.dll")] static extern bool AlphaBlend(IntPtr to, int x, int y, int w, int h, IntPtr from, int x1, int y1, int w1, int h1, Native.BLENDFUNCTION f);

        Surface(int w, int h)
        {
            dib = new Dib(w, h);
            Image = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, dib.Bits);
            G = Smooth(Image);
        }

        public static Graphics Smooth(Image b)
        {
            var g = Graphics.FromImage(b);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            return g;
        }

        /// <summary>Makes sure there is an empty surface of at least this size.</summary>
        public static void Ready(ref Surface s, int w, int h)
        {
            if (s == null || s.W < w || s.H < h) { Drop(ref s); s = new Surface(w, h); return; }
            Native.GdiFlush();
            s.G.Clear(Color.Transparent);
        }

        public static void Drop(ref Surface s) { if (s != null) s.Dispose(); s = null; }

        /// <summary>Puts the top left part of another surface on this one.</summary>
        public void Blend(Surface from, int x, int y, int w, int h, float alpha)
        {
            int sx = Math.Max(0, -x), sy = Math.Max(0, -y);
            w = Math.Min(Math.Min(w, from.W) - sx, W - x - sx); h = Math.Min(Math.Min(h, from.H) - sy, H - y - sy);
            if (w <= 0 || h <= 0 || alpha <= 0) return;
            from.G.Flush(FlushIntention.Sync); G.Flush(FlushIntention.Sync);
            AlphaBlend(Dc, x + sx, y + sy, w, h, from.Dc, sx, sy, w, h, new Native.BLENDFUNCTION { BlendOp = Native.AC_SRC_OVER, SourceConstantAlpha = (byte)Math.Round(255 * Math.Min(1, alpha)), AlphaFormat = Native.AC_SRC_ALPHA });
            Native.GdiFlush();
        }

        public Bitmap Copy(int w, int h)
        {
            G.Flush(FlushIntention.Sync);
            var b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(b)) { g.CompositingMode = CompositingMode.SourceCopy; g.DrawImage(Image, new Rectangle(0, 0, w, h), 0, 0, w, h, GraphicsUnit.Pixel); }
            return b;
        }

        public void Dispose() { G.Dispose(); Image.Dispose(); dib.Dispose(); }
    }

    /// <summary>The colour the island takes from the cover of a song.</summary>
    static class IslandTint
    {
        public static readonly Color Neutral = Color.FromArgb(255, 226, 229, 236);
        const double Bright = .34;            // least luminance: more than 6 : 1 against the dark back

        /// <summary>The most vivid colour that covers a fair part of the picture, made light enough for a dark back. Neutral for grey pictures and none.</summary>
        public static Color Of(Bitmap cover)
        {
            if (cover == null) return Neutral;
            const int N = 24, Hues = 24;
            var weight = new double[Hues]; var r = new double[Hues]; var g = new double[Hues]; var b = new double[Hues];
            double total = 0;
            using (var small = new Bitmap(N, N, PixelFormat.Format32bppArgb))
            {
                using (var gr = Graphics.FromImage(small)) { gr.InterpolationMode = InterpolationMode.HighQualityBilinear; gr.PixelOffsetMode = PixelOffsetMode.HighQuality; gr.DrawImage(cover, new Rectangle(0, 0, N, N)); }
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        var c = small.GetPixel(x, y);
                        double max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0, min = Math.Min(c.R, Math.Min(c.G, c.B)) / 255.0, sat = max <= 0 ? 0 : (max - min) / max;
                        if (c.A < 128 || sat < .2 || max < .16) continue;
                        double w = sat * sat * max;
                        int i = (int)(c.GetHue() / 360 * Hues) % Hues;
                        weight[i] += w; r[i] += c.R * w; g[i] += c.G * w; b[i] += c.B * w; total += w;
                    }
            }
            if (total < N * N * .012) return Neutral;
            int best = 0; double most = -1;
            for (int i = 0; i < Hues; i++)
            {
                double w = weight[i] + .6 * (weight[(i + 1) % Hues] + weight[(i + Hues - 1) % Hues]);       // a hue on the border of two is not lost
                if (weight[i] > 0 && w > most) { most = w; best = i; }
            }
            return Readable(Color.FromArgb((int)(r[best] / weight[best]), (int)(g[best] / weight[best]), (int)(b[best] / weight[best])));
        }

        public static double Luminance(Color c)
        {
            Func<int, double> f = v => { double x = v / 255.0; return x <= .03928 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4); };
            return .2126 * f(c.R) + .7152 * f(c.G) + .0722 * f(c.B);
        }

        /// <summary>Keeps the hue, lifts the lightness until it can be read on the dark back, and tames colours that would glare.</summary>
        public static Color Readable(Color c)
        {
            double h = c.GetHue(), s = Math.Max(.62, Math.Min(.9, c.GetSaturation())), l = Math.Max(.45, Math.Min(.72, c.GetBrightness()));
            var res = FromHsl(h, s, l);
            while (Luminance(res) < Bright && l < .92) { l += .02; res = FromHsl(h, s, l); }
            return res;
        }

        static Color FromHsl(double h, double s, double l)
        {
            double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2, r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; } else if (h < 120) { r = x; g = c; } else if (h < 180) { g = c; b = x; } else if (h < 240) { g = x; b = c; } else if (h < 300) { r = x; b = c; } else { r = c; b = x; }
            return Color.FromArgb((int)Math.Round((r + m) * 255), (int)Math.Round((g + m) * 255), (int)Math.Round((b + m) * 255));
        }
    }

    /// <summary>The dark glass behind the content, with the glow of the cover. Drawn once and used until the colour or size changes.</summary>
    sealed class IslandBack : IDisposable
    {
        static readonly Color Base = Color.FromArgb(243, 13, 13, 16);
        Surface image;
        TextureBrush brush;
        Color tint; float k; bool rtl;

        void Make(int w, int h, Color accent, float scale, bool mirrored)
        {
            if (image != null && image.W >= w && image.H >= h && tint == accent && k == scale && rtl == mirrored) return;
            if (image != null && k == scale) { w = Math.Max(w, image.W); h = Math.Max(h, image.H); }
            Dispose();
            tint = accent; k = scale; rtl = mirrored;
            w += w & 1;
            Surface.Ready(ref image, w, h);
            var g = image.G;
            {
                using (var br = new SolidBrush(Base)) { g.CompositingMode = CompositingMode.SourceCopy; g.FillRectangle(br, 0, 0, w, h); g.CompositingMode = CompositingMode.SourceOver; }
                float full = IslandLayout.Width * k, x = (w - full) / 2 + (rtl ? full - 54 * k : 54 * k);
                bool plain = accent == IslandTint.Neutral;
                Glow(g, x, 40 * k, 290 * k, 230 * k, Color.FromArgb(plain ? 16 : 66, accent));
                Glow(g, w - x, 20 * k, 220 * k, 150 * k, Color.FromArgb(plain ? 8 : 24, accent));
            }
            brush = new TextureBrush(image.Image, WrapMode.TileFlipXY);
        }

        static void Glow(Graphics g, float x, float y, float rx, float ry, Color c)
        {
            using (var p = new GraphicsPath())
            {
                p.AddEllipse(x - rx, y - ry, rx * 2, ry * 2);
                using (var br = new PathGradientBrush(p))
                {
                    const int N = 9;
                    var blend = new ColorBlend(N);
                    for (int i = 0; i < N; i++) { float t = i / (N - 1f), a = t * t * (3 - 2 * t); blend.Positions[i] = t; blend.Colors[i] = Color.FromArgb((int)(c.A * a), c); }
                    br.InterpolationColors = blend;
                    g.FillPath(br, p);
                }
            }
        }

        /// <param name="room">largest size that comes up soon, so that an animation makes it only once</param>
        public void Fill(Surface to, GraphicsPath shape, int w, int h, float radius, Size room, Color accent, float scale, bool mirrored)
        {
            Make(room.Width, room.Height, accent, scale, mirrored);
            int x = (image.W - w) / 2, c = (int)Math.Ceiling(radius) + 1;
            image.G.Flush(FlushIntention.Sync); to.G.Flush(FlushIntention.Sync);
            if (w <= 2 * c || h <= 2 * c) { Corners(to.G, shape, x, Rectangle.Empty); return; }
            // All but the corners is a plain copy, many times faster than filling a path of this size
            BitBlt(to.Dc, c, 0, w - 2 * c, h, image.Dc, x + c, 0, SRCCOPY);
            BitBlt(to.Dc, 0, c, c, h - 2 * c, image.Dc, x, c, SRCCOPY);
            BitBlt(to.Dc, w - c, c, c, h - 2 * c, image.Dc, x + w - c, c, SRCCOPY);
            Native.GdiFlush();
            foreach (var r in new[] { new Rectangle(0, 0, c, c), new Rectangle(w - c, 0, c, c), new Rectangle(0, h - c, c, c), new Rectangle(w - c, h - c, c, c) }) Corners(to.G, shape, x, r);
        }

        void Corners(Graphics g, GraphicsPath shape, int x, Rectangle only)
        {
            var st = g.Save();
            if (!only.IsEmpty) g.SetClip(only);
            brush.ResetTransform(); brush.TranslateTransform(-x, 0);
            g.FillPath(brush, shape);
            g.Restore(st);
        }

        const int SRCCOPY = 0xCC0020;
        [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int fx, int fy, int how);

        public void Dispose() { if (brush != null) brush.Dispose(); brush = null; Surface.Drop(ref image); }
    }

    /// <summary>
    /// The soft shadow, in a window of its own right below the island. Windows sends a click to a layered window wherever its
    /// picture is not fully see-through; this one lets all of them pass, and the island's own window ends at its edge.
    /// </summary>
    sealed class IslandShadow : LayeredForm
    {
        Surface pic;
        Rectangle last, lastRoom; float lastRadius; bool up;

        /// <summary>How far the shadow reaches past the island.</summary>
        static int Reach(int h, float k) { return (int)Math.Ceiling(k * Math.Min(24, 9 + h / k * .16f)); }

        bool secret;
        /// <summary>Left out of screen capture. Also before the window exists, so that no recording ever sees a frame of it.</summary>
        public bool Secret { set { secret = value; Protect(value); } }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Protect(secret); }

        /// <summary>The whole shadow of a shape, without regard to edges.</summary>
        public static Rectangle Whole(Rectangle shape, float k) { int m = Reach(shape.Height, k); return new Rectangle(shape.X - m, shape.Y - m, shape.Width + 2 * m, shape.Height + 2 * m + (int)(6 * k)); }

        /// <param name="room">nothing is drawn outside of it: not above the edge, not on the screen next to this one</param>
        public void Follow(Rectangle shape, float radius, float k, Rectangle room, IntPtr island)
        {
            if (!IsHandleCreated) CreateHandle();
            if (up && shape == last && radius == lastRadius && room == lastRoom) return;
            var all = Whole(shape, k);
            var seen = Rectangle.Intersect(all, room);
            if (seen.Width <= 0 || seen.Height <= 0) return;
            int m = shape.X - all.X, w = all.Width, h = all.Height;
            if (!up || pic == null || shape.Size != last.Size || radius != lastRadius)
            {
                if (pic == null || pic.W < w || pic.H < h) Surface.Ready(ref pic, w, h);
                Shade(pic.Bits, pic.W, w, h, new Rectangle(m, m, shape.Width, shape.Height), radius, k);
            }
            last = shape; lastRadius = radius; lastRoom = room;
            IntPtr dc = Native.GetDC(IntPtr.Zero);
            try { Present(dc, pic.Dc, seen.Width, seen.Height, seen.X, seen.Y, 255, seen.X - all.X, seen.Y - all.Y); } finally { Native.ReleaseDC(IntPtr.Zero, dc); }
            if (up) return;
            up = true;
            Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
            Below(island);
        }

        /// <summary>Right under the island, and so above everything the island is above.</summary>
        public void Below(IntPtr island) { if (up) Native.SetWindowPos(Handle, island, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE); }

        /// <summary>Windows keeps its own copy, so ours is only needed while something moves.</summary>
        public void DropPicture() { Surface.Drop(ref pic); }

        public void Off() { if (!up) return; up = false; HideWindow(); Surface.Drop(ref pic); }

        protected override void Dispose(bool disposing) { if (disposing) Surface.Drop(ref pic); base.Dispose(disposing); }

        /// <summary>The distance to the rounded shape gives the darkness, so any size and radius is right without blurring a picture.</summary>
        static unsafe void Shade(IntPtr bits, int stride, int w, int h, Rectangle shape, float radius, float k)
        {
            float cx = shape.X + shape.Width / 2f, cy = shape.Y + shape.Height / 2f + 5 * k * Math.Min(1, shape.Height / (60 * k)), hw = shape.Width / 2f - radius, hh = shape.Height / 2f - radius;
            float far = Reach(shape.Height, k), near = far * .5f, dark = 255 * (.26f + .16f * Math.Min(1, shape.Height / (100 * k)));
            uint* p = (uint*)bits;
            for (int y = 0; y < h; y++)
            {
                uint* row = p + (long)y * stride;
                float qy = Math.Abs(y + .5f - cy) - hh, py = Math.Max(qy, 0);
                for (int x = 0; x <= (w - 1) / 2; x++)
                {
                    float qx = Math.Abs(x + .5f - cx) - hw, px = Math.Max(qx, 0);
                    float d = (px > 0 && py > 0 ? (float)Math.Sqrt(px * px + py * py) : px + py) + Math.Min(Math.Max(qx, qy), 0) - radius;
                    float t = (far - d) / (far + near);
                    t = t <= 0 ? 0 : t >= 1 ? 1 : t * t * (3 - 2 * t);
                    row[x] = row[w - 1 - x] = (uint)(dark * t * t + .5f) << 24;
                }
            }
        }

        /// <summary>Developer tool: the shadow of a shape as a picture; the shape starts at the given point of it.</summary>
        public static Bitmap Picture(Size shape, float radius, float k, out Point at)
        {
            int m = Reach(shape.Height, k), w = shape.Width + 2 * m, h = shape.Height + 2 * m + (int)(6 * k);
            at = new Point(m, m);
            Surface s = null;
            Surface.Ready(ref s, w, h);
            try { Shade(s.Bits, s.W, w, h, new Rectangle(at, shape), radius, k); return s.Copy(w, h); } finally { s.Dispose(); }
        }
    }

    /// <summary>How the island changes its size. Pure, so it can be tested.</summary>
    static class IslandMotion
    {
        public enum Move { Open, Close, Glide }
        public static int Ms(Move m) { return m == Move.Open ? 320 : m == Move.Close ? 260 : 200; }

        public static float Ease(float x) { x = Math.Max(0, Math.Min(1, x)); return 1 - (1 - x) * (1 - x) * (1 - x); }

        /// <summary>Goes a little past the end (3 %) and settles.</summary>
        public static float Spring(float x) { x = Math.Max(0, Math.Min(1, x)) - 1; return 1 + 1.9f * x * x * x + .9f * x * x; }

        public static float At(float from, float to, float t, Move move)
        {
            if (t >= 1) return to;
            if (move == Move.Glide) return from + (to - from) * Ease(t);
            float way = to - from, v = from + way * Spring(t), over = way >= 0 ? v - to : to - v;
            if (over <= 0) return v;
            float peak = Math.Abs(way) * .031f, most = to * .08f;       // a big island closing to a tiny notch must not shrink away
            if (peak > most) over *= most / peak;
            return way >= 0 ? to + over : to - over;
        }

        [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint a, out int value, uint b);

        /// <summary>"Show animations in Windows". Without it everything changes at once and nothing slides.</summary>
        public static bool Wanted { get { int on; return !SystemParametersInfo(0x1042, 0, out on, 0) || on != 0; } }
    }
}
