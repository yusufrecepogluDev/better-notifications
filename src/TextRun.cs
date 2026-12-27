using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.Text;

namespace BetterNotifications
{
    /// <summary>One line of text, cut to a width. Uses DirectWrite when it has emoji, because GDI+ cannot draw them.</summary>
    class TextRun
    {
        static readonly Dictionary<string, TextRun> cache = new Dictionary<string, TextRun>();
        string text; float size; string family; Color color; Bitmap img; float shadow;
        public float Width;
        internal static int Cached { get { return cache.Count; } }

        public static TextRun Make(string s, Font f, int weight, Color c, float max, float shadowPx)
        {
            string key = s + "\u0001" + f.Name + f.Size + "|" + c.ToArgb() + "|" + (int)max + "|" + shadowPx;
            TextRun r;
            if (cache.TryGetValue(key, out r)) return r;
            r = new TextRun { size = f.Size, family = f.Name, color = c, shadow = shadowPx };
            if (s.Length > 300) s = s.Substring(0, 300);
            if (EmojiText.NeedsColor(s)) r.MakeImage(s, weight, max);
            if (r.img == null)
            {
                s = Plain(s);
                r.text = Fit(s, x => Measure(x, f), max);
                r.Width = Measure(r.text, f);
                r.text = Directed(r.text);
            }
            cache[key] = r;
            return r;
        }

        /// <summary>Drops every line kept, for text that is not to stay around. A picture still in use is left to the collector.</summary>
        public static void Forget() { cache.Clear(); }

        /// <summary>Call before building a card, never in between: runs in use must keep their pictures.</summary>
        public static void Trim(int keep = 24)
        {
            if (cache.Count <= keep) return;
            foreach (var o in cache.Values) if (o.img != null) o.img.Dispose();
            cache.Clear();
        }

        void MakeImage(string s, int weight, float max)
        {
            Bitmap best = null;
            Fit(s, x =>
            {
                int w;
                var b = EmojiText.Render(Directed(x), size, weight, color, shadow, out w);
                if (b == null) return 0;
                if (w <= max || best == null) { if (best != null) best.Dispose(); best = b; } else b.Dispose();
                return w;
            }, max);
            img = best;
            if (img != null) Width = img.Width - 2;
        }

        /// <summary>Longest prefix that fits, found by halving; never cuts an emoji in two.</summary>
        static string Fit(string s, Func<string, float> measure, float max)
        {
            if (measure(s) <= max) return s;
            var cuts = StringInfo.ParseCombiningCharacters(s);
            int lo = 0, hi = cuts.Length - 1;
            string res = "…";
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                string t = s.Substring(0, cuts[mid]).TrimEnd() + "…";
                if (measure(t) <= max) { res = t; lo = mid + 1; } else hi = mid - 1;
            }
            return res;
        }

        /// <summary>Keeps punctuation and "…" on the correct side of right-to-left text.</summary>
        static string Directed(string s) { return Lang.StartsRightToLeft(s) ? "\u202B" + s + "\u202C" : s; }

        public void Draw(Graphics g, float x, float y)
        {
            if (img != null) { g.DrawImageUnscaled(img, (int)Math.Round(x - 2), (int)Math.Round(y - 2)); return; }
            using (var f = new Font(family, size, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                if (shadow > 0) using (var br = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) g.DrawString(text, f, br, x, y + shadow, StringFormat.GenericTypographic);
                using (var br = new SolidBrush(color)) g.DrawString(text, f, br, x, y, StringFormat.GenericTypographic);
            }
        }

        /// <summary>Drops characters GDI+ would draw as empty boxes.</summary>
        static string Plain(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s)
            {
                if (char.IsSurrogate(ch) || ch == '\u200D' || (ch >= '\uFE00' && ch <= '\uFE0F')) continue;
                var cat = char.GetUnicodeCategory(ch);
                if (cat == UnicodeCategory.OtherSymbol || cat == UnicodeCategory.PrivateUse) continue;
                if (cat == UnicodeCategory.Format && ch != '\u200E' && ch != '\u200F') continue;      // the direction marks draw nothing and keep "14 km/h" in order
                sb.Append(ch);
            }
            string r = sb.ToString().Trim();
            return r.Trim('\u200E', '\u200F', ' ').Length == 0 ? "…" : r;
        }

        static readonly Graphics MeasureG = Graphics.FromImage(new Bitmap(1, 1));
        public static float Measure(string s, Font f)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            MeasureG.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var sf = new StringFormat(StringFormat.GenericTypographic))
            {
                sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                return MeasureG.MeasureString(s, f, 100000, sf).Width;
            }
        }
    }
}
