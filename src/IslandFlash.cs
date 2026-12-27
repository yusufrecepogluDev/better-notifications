using System;
using System.Drawing;

namespace BetterNotifications
{
    /// <summary>A short message on the closed island: the volume, Caps Lock, a reminder. See IslandForm.Flash.</summary>
    sealed class FlashInfo
    {
        /// <summary>Messages of the same kind update the one on screen in place ("volume"); another kind takes its place.</summary>
        public string Kind = "";
        public Glyph Glyph;
        /// <summary>The picture is crossed out (muted), or filled in.</summary>
        public bool Off, On;
        /// <summary>One line: line breaks and tabs become spaces.</summary>
        public string Text { get { return text; } set { text = OneLine(value ?? ""); } }
        string text = "";
        /// <summary>0..1 for a bar beside the text, or null.</summary>
        public float? Level;
        public int Ms = 1500;

        static string OneLine(string s)
        {
            var c = s.Replace("\r\n", " ").ToCharArray();
            for (int i = 0; i < c.Length; i++) if (char.IsControl(c[i]) || c[i] == '\u2028' || c[i] == '\u2029') c[i] = ' ';
            return new string(c);
        }
    }

    /// <summary>Sizes and places of a short message, in pixels. No drawing here, so it can be tested.</summary>
    static class FlashLayout
    {
        public const float Height = 32, IconSize = 17, TextSize = 12.5f;
        const float Pad = 13, Gap = 9, Bar = 96, MostText = 270, MostBeside = 130;

        /// <param name="text">width of the text in pixels</param>
        /// <param name="least">not narrower than this, so that a level that goes from 9 to 10 does not shake the island</param>
        public static Size Size(float text, bool level, float k, int least)
        {
            int t = (int)Math.Ceiling(Math.Min(text, (level ? MostBeside : MostText) * k)), gap = IslandLayout.S(Gap, k);
            int w = 2 * IslandLayout.S(Pad, k) + IslandLayout.S(IconSize, k) + (t > 0 ? gap + t + 1 : 0) + (level ? gap + IslandLayout.S(Bar, k) : 0);
            return new Size(Math.Max(least, w), IslandLayout.S(Height, k));
        }

        public static void Place(Size s, bool level, float k, bool rtl, out Rectangle icon, out Rectangle text, out Rectangle bar)
        {
            int d = IslandLayout.S(IconSize, k), pad = IslandLayout.S(Pad, k), gap = IslandLayout.S(Gap, k), b = level ? IslandLayout.S(Bar, k) : 0;
            icon = new Rectangle(pad, (s.Height - d) / 2, d, d);
            bar = new Rectangle(s.Width - pad - b, 0, b, s.Height);
            int from = icon.Right + gap, to = level ? bar.X - gap : s.Width - pad;
            text = new Rectangle(from, 0, Math.Max(0, to - from), s.Height);
            if (!rtl) return;
            icon.X = s.Width - icon.Right; text.X = s.Width - text.Right; bar.X = s.Width - bar.Right;
        }
    }
}
