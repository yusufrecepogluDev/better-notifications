using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace BetterNotifications
{
    /// <summary>
    /// The glass look of the card: what is behind it stays visible, softly blurred and a little richer in color, bends at
    /// the rim like a thick pane, and gets only as dark as white text needs.
    /// </summary>
    static unsafe class Glass
    {
        const int TintR = 0x14, TintG = 0x20, TintB = 0x26;
        const float MinTint = .14f, MaxLight = 106;      // plus the sheen this is 118, which keeps white text at 4.5 : 1

        /// <summary>How much dark tint a background of this brightness (0 to 255) needs.</summary>
        public static float TintFor(float light)
        {
            const float dark = .2126f * TintR + .7152f * TintG + .0722f * TintB;
            return light <= MaxLight ? MinTint : Math.Max(MinTint, (light - MaxLight) / (light - dark));
        }

        /// <param name="behind">what is behind the card, at the size of the card</param>
        /// <param name="tint">tint of the last frame, or below 0 for the first; changes slowly so the card does not flicker</param>
        public static Bitmap Make(Bitmap behind, float radius, float scale, ref float tint)
        {
            int w = behind.Width, h = behind.Height;
            float step = Math.Max(2f, 5f * scale);
            int dw = Math.Max(2, (int)(w / step)), dh = Math.Max(2, (int)(h / step));
            var all = new Rectangle(0, 0, w, h);
            var res = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (var small = new Bitmap(dw, dh, PixelFormat.Format32bppRgb))
            using (var soft = new Bitmap(w, h, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetWrapMode(WrapMode.TileFlipXY);
                        g.DrawImage(behind, new Rectangle(0, 0, dw, dh), 0, 0, w, h, GraphicsUnit.Pixel, ia);
                    }
                }
                float want = TintFor(Light(small));
                tint = tint < 0 ? want : tint + (want - tint) * .35f;

                using (var g = Graphics.FromImage(soft))
                using (var ia = new ImageAttributes())
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    ia.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(small, all, 0, 0, dw, dh, GraphicsUnit.Pixel, ia);
                }

                var s = soft.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                var d = res.LockBits(all, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try { Shade((byte*)s.Scan0, s.Stride, (byte*)d.Scan0, d.Stride, w, h, radius, tint); }
                finally { soft.UnlockBits(s); res.UnlockBits(d); }
            }
            return res;
        }

        static void Shade(byte* src, int ss, byte* dst, int ds, int w, int h, float radius, float tint)
        {
            float cx = w / 2f, cy = h / 2f, keep = 1 - tint;
            for (int y = 0; y < h; y++)
            {
                byte* o = dst + y * ds;
                float up = 1 - y / (float)h, sheen = 20 * up * up;
                for (int x = 0; x < w; x++, o += 4)
                {
                    // Distance to the edge of the rounded card, and the direction that points out of it
                    float px = x + .5f - cx, py = y + .5f - cy;
                    float qx = Math.Abs(px) - (cx - radius), qy = Math.Abs(py) - (cy - radius), dist, nx = 0, ny = 0;
                    if (qx > 0 && qy > 0) { float l = (float)Math.Sqrt(qx * qx + qy * qy); dist = radius - l; nx = qx / l; ny = qy / l; }
                    else if (qx > qy) { dist = radius - qx; nx = 1; }
                    else { dist = radius - qy; ny = 1; }
                    if (px < 0) nx = -nx;
                    if (py < 0) ny = -ny;

                    int sx = x, sy = y;
                    float light = sheen;
                    if (dist < radius)
                    {
                        float t = 1 - Math.Max(0, dist) / radius, bend = t * t * radius * 1.5f;
                        sx = Math.Max(0, Math.Min(w - 1, (int)(x - nx * bend)));
                        sy = Math.Max(0, Math.Min(h - 1, (int)(y - ny * bend)));
                        float facing = -(nx * .45f + ny * .89f);       // light from the top left
                        light += t * t * t * (facing > 0 ? 70 * facing : -38 * facing);
                    }
                    byte* p = src + sy * ss + sx * 4;
                    float b = p[0], gr = p[1], r = p[2], gray = .0722f * b + .7152f * gr + .2126f * r;
                    o[0] = Clamp((gray + (b - gray) * 1.4f) * keep + TintB * tint + light);
                    o[1] = Clamp((gray + (gr - gray) * 1.4f) * keep + TintG * tint + light);
                    o[2] = Clamp((gray + (r - gray) * 1.4f) * keep + TintR * tint + light);
                    o[3] = 255;
                }
            }
        }

        static byte Clamp(float v) { return v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)v; }

        /// <summary>Brightness that 85 % of the picture stays below, so one bright corner is enough to count.</summary>
        static float Light(Bitmap b)
        {
            var count = new int[256];
            var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            for (int y = 0; y < b.Height; y++)
            {
                byte* p = (byte*)d.Scan0 + y * d.Stride;
                for (int x = 0; x < b.Width; x++, p += 4) count[(int)(.0722f * p[0] + .7152f * p[1] + .2126f * p[2])]++;
            }
            b.UnlockBits(d);
            int left = (int)(b.Width * b.Height * .15f), i = 255;
            while (i > 0 && (left -= count[i]) >= 0) i--;
            return i;
        }

        /// <summary>Bright at the top left, almost gone in the middle, and a faint glint at the bottom right.</summary>
        public static void Rim(Graphics g, GraphicsPath path, RectangleF card, float width)
        {
            using (var br = new LinearGradientBrush(RectangleF.Inflate(card, 2, 2), Color.White, Color.White, 35f))
            {
                br.InterpolationColors = new ColorBlend
                {
                    Positions = new[] { 0f, .35f, .7f, 1f },
                    Colors = new[] { Color.FromArgb(190, 255, 255, 255), Color.FromArgb(75, 255, 255, 255), Color.FromArgb(45, 255, 255, 255), Color.FromArgb(130, 255, 255, 255) }
                };
                using (var pen = new Pen(br, width)) g.DrawPath(pen, path);
            }
        }
    }
}
