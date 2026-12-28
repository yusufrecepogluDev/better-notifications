using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>A unit, by its international sign. In the first unit of its group a value is value * Factor + Offset.</summary>
    sealed class Unit
    {
        public readonly string Sign; public readonly double Factor, Offset;
        public Unit(string sign, double factor, double offset = 0) { Sign = sign; Factor = factor; Offset = offset; }
    }

    static class Units
    {
        /// <summary>The groups; the name of one is "tools.unit.KEY".</summary>
        public static readonly KeyValuePair<string, Unit[]>[] All =
        {
            Group("length", U("m", 1), U("km", 1000), U("cm", .01), U("mm", .001), U("mi", 1609.344), U("yd", .9144), U("ft", .3048), U("in", .0254)),
            Group("weight", U("kg", 1), U("g", .001), U("mg", 1e-6), U("t", 1000), U("lb", .45359237), U("oz", .028349523125), U("st", 6.35029318)),
            Group("temperature", U("\u00B0C", 1), new Unit("\u00B0F", 5 / 9d, -160 / 9d), new Unit("K", 1, -273.15)),
            Group("volume", U("l", 1), U("ml", .001), U("m\u00B3", 1000), U("gal (US)", 3.785411784), U("gal (UK)", 4.54609), U("pt (US)", .473176473), U("cup (US)", .2365882365), U("fl oz (US)", .0295735295625)),
            Group("area", U("m\u00B2", 1), U("km\u00B2", 1e6), U("cm\u00B2", 1e-4), U("ha", 1e4), U("ac", 4046.8564224), U("mi\u00B2", 2589988.110336), U("ft\u00B2", .09290304), U("in\u00B2", .00064516)),
            Group("speed", U("km/h", 1 / 3.6), U("m/s", 1), U("mph", .44704), U("kn", 1852 / 3600d), U("ft/s", .3048)),
            Group("data", U("MB", 1e6), U("GB", 1e9), U("TB", 1e12), U("KB", 1e3), U("MiB", 1048576), U("GiB", 1073741824), U("TiB", 1099511627776), U("KiB", 1024), U("B", 1), U("Mbit", 125000)),
            Group("time", U("min", 60), U("h", 3600), U("d", 86400), U("s", 1), U("ms", .001), U("\u00B5s", 1e-6)),
        };

        static Unit U(string sign, double factor) { return new Unit(sign, factor); }
        static KeyValuePair<string, Unit[]> Group(string key, params Unit[] units) { return new KeyValuePair<string, Unit[]>(key, units); }
        public static double Convert(double v, Unit from, Unit to) { return ReferenceEquals(from, to) ? v : (v * from.Factor + from.Offset - to.Offset) / to.Factor; }
    }

    static class Bases
    {
        /// <summary>A whole number written in a base, with or without 0x, 0b, 0o; spaces and _ may part its digits. Null if it is none, or above 64 bits.</summary>
        public static bool Read(string text, int radix, out bool minus, out ulong value)
        {
            minus = false; value = 0;
            string s = new string((text ?? "").Where(c => !char.IsWhiteSpace(c) && c != '_').ToArray()).ToLowerInvariant();
            if (s.StartsWith("-") || s.StartsWith("\u2212")) { minus = true; s = s.Substring(1); }
            string sign = radix == 16 ? "0x" : radix == 2 ? "0b" : radix == 8 ? "0o" : null;
            if (sign != null && s.StartsWith(sign, StringComparison.Ordinal)) s = s.Substring(2);
            if (s.Length == 0) return false;
            foreach (char c in s)
            {
                int d = c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : 99;
                if (d >= radix || value > (ulong.MaxValue - (ulong)d) / (ulong)radix) return false;
                value = value * (ulong)radix + (ulong)d;
            }
            if (value == 0) minus = false;
            return true;
        }

        public static string Write(bool minus, ulong v, int radix)
        {
            var sb = new StringBuilder();
            do { sb.Insert(0, "0123456789ABCDEF"[(int)(v % (ulong)radix)]); v /= (ulong)radix; } while (v > 0);
            return (minus ? "-" : "") + sb;
        }
    }

    static class Colours
    {
        const string Num = @"\s*(\d{1,3}(?:\.\d+)?)\s*";
        static readonly Regex Hex = new Regex("^#?([0-9a-f]{3}|[0-9a-f]{6})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Rgb = new Regex(@"^(?:rgb\s*)?\(?" + @"\s*(\d{1,3})\s*[, ]\s*(\d{1,3})\s*[, ]\s*(\d{1,3})\s*" + @"\)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Hsl = new Regex(@"^hsl\s*\(?" + Num + "(?:\u00B0|deg)?\\s*[, ]" + Num + "%?\\s*[, ]" + Num + @"%?\s*\)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>#rgb, #rrggbb, rgb(r, g, b), three numbers, or hsl(h, s%, l%).</summary>
        public static Color? Read(string s)
        {
            s = (s ?? "").Trim();
            var m = Hex.Match(s);
            if (m.Success)
            {
                string h = m.Groups[1].Value;
                if (h.Length == 3) h = "" + h[0] + h[0] + h[1] + h[1] + h[2] + h[2];
                return Color.FromArgb(255, Color.FromArgb(int.Parse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
            }
            m = Rgb.Match(s);
            if (m.Success)
            {
                var v = Enumerable.Range(1, 3).Select(i => int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture)).ToArray();
                return v.All(x => x <= 255) ? Color.FromArgb(v[0], v[1], v[2]) : (Color?)null;
            }
            m = Hsl.Match(s);
            if (!m.Success) return null;
            var n = Enumerable.Range(1, 3).Select(i => double.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture)).ToArray();
            return n[0] > 360 || n[1] > 100 || n[2] > 100 ? (Color?)null : OfHsl(n[0], n[1] / 100, n[2] / 100);
        }

        static Color OfHsl(double h, double s, double l)
        {
            Func<double, int> f = n => { double k = (n + h / 30) % 12, a = s * Math.Min(l, 1 - l); return (int)Math.Round(255 * (l - a * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1))), MidpointRounding.AwayFromZero); };
            return Color.FromArgb(f(0), f(8), f(4));
        }

        // As they are written in style sheets, in every language
        public static string AsHex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
        public static string AsRgb(Color c) { return string.Format(CultureInfo.InvariantCulture, "rgb({0}, {1}, {2})", c.R, c.G, c.B); }
        public static string AsHsl(Color c)
        {
            double r = c.R / 255d, g = c.G / 255d, b = c.B / 255d, max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min, l = (max + min) / 2;
            double s = d == 0 ? 0 : d / (1 - Math.Abs(2 * l - 1)), h = d == 0 ? 0 : max == r ? (g - b) / d : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            Func<double, int> n = x => (int)Math.Round(x, MidpointRounding.AwayFromZero);
            return string.Format(CultureInfo.InvariantCulture, "hsl({0}, {1}%, {2}%)", (n(h * 60) + 360) % 360, n(s * 100), n(l * 100));
        }
    }

    static class TextTools
    {
        /// <summary>As a reader counts: an emoji or a letter with its accent is one. Line breaks are none.</summary>
        public static int Characters(string s) { return StringInfo.ParseCombiningCharacters(s.Replace("\r", "").Replace("\n", "")).Length; }

        /// <summary>Runs of anything between spaces that have a letter or a digit in them.</summary>
        public static int Words(string s) { return s.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetterOrDigit)); }

        public static int Lines(string s) { return s.Length == 0 ? 0 : s.Replace("\r\n", "\n").Count(c => c == '\n' || c == '\r') + 1; }

        static TextInfo Info { get { return CultureInfo.GetCultureInfo(Lang.Code).TextInfo; } }
        public static string Upper(string s) { return Info.ToUpper(s); }
        public static string Lower(string s) { return Info.ToLower(s); }
        public static string Title(string s) { return Info.ToTitleCase(Info.ToLower(s)); }       // words in capitals only would stay as they are
    }

    /// <summary>Makes passwords from Windows' cryptographic random numbers. They are never logged or stored.</summary>
    static class Passwords
    {
        public static readonly string[] Sets = { "abcdefghijklmnopqrstuvwxyz", "ABCDEFGHIJKLMNOPQRSTUVWXYZ", "0123456789", "!#$%&()*+-./:;=?@[]_{}~" };
        public const int Least = 8, Most = 64;

        /// <param name="use">which of the sets; every one of them is in the password at least once</param>
        /// <param name="bytes">fills an array with random bytes; for tests</param>
        public static string Make(int length, bool[] use, Action<byte[]> bytes = null)
        {
            var sets = Sets.Where((s, i) => use[i]).ToArray();
            if (sets.Length == 0) throw new ArgumentException("no characters");
            length = Math.Max(Least, Math.Min(Most, length));
            string all = string.Concat(sets);
            using (var random = new RNGCryptoServiceProvider())
            {
                var fill = bytes ?? random.GetBytes;
                // Drawn anew as a whole until all sets are in: putting one in by hand would make some passwords likelier than others
                while (true)
                {
                    var c = new char[length];
                    for (int i = 0; i < length; i++) c[i] = all[Below(all.Length, fill)];
                    if (sets.All(s => c.Any(x => s.IndexOf(x) >= 0))) return new string(c);
                }
            }
        }

        /// <summary>0 to n - 1, all equally likely: a byte beyond the last whole multiple of n is thrown away, not folded back.</summary>
        internal static int Below(int n, Action<byte[]> fill)
        {
            int fair = 256 - 256 % n;
            var b = new byte[1];
            do fill(b); while (b[0] >= fair);
            return b[0] % n;
        }
    }

    /// <summary>Puts a text on the clipboard for a page, on a thread of its own: another program may be holding the clipboard.</summary>
    sealed class ClipOut
    {
        static readonly int[] Waits = { 20, 50, 100, 200, 400 };
        readonly Action<Action> post, work;
        readonly IClipboard clip;
        readonly Action<int> wait;

        public ClipOut(Action<Action> post, IClipboard clip = null, Action<Action> work = null, Action<int> wait = null)
        {
            this.post = post; this.clip = clip ?? new WinClipboard(); this.wait = wait ?? Thread.Sleep;
            this.work = work ?? (a => { var t = new Thread(() => a()) { IsBackground = true, Name = "Copy" }; t.SetApartmentState(ApartmentState.STA); t.Start(); });
        }

        /// <param name="secret">no clipboard history is to keep it</param>
        /// <param name="result">once, by post</param>
        public void Copy(string text, bool secret, Action<bool> result)
        {
            work(() =>
            {
                bool ok = false;
                var owner = new NativeWindow();       // Windows gives nothing to a clipboard opened without a window
                try
                {
                    owner.CreateHandle(new CreateParams { Caption = "Better Notifications copy", Parent = new IntPtr(-3) });
                    bool mine = clip.TryOpen(owner.Handle);
                    for (int i = 0; !mine && i < Waits.Length; i++) { wait(Waits[i]); mine = clip.TryOpen(owner.Handle); }
                    if (mine)
                        try { ok = clip.Write(new ClipData { Kind = ClipKind.Text, Text = text, Secret = secret }); }
                        finally { clip.Close(); }
                }
                catch (Exception ex) { ok = false; Log.Write("The clipboard could not be written: " + ex.GetType().Name); }
                finally { owner.DestroyHandle(); }
                post(() => result(ok));
            });
        }
    }
}
