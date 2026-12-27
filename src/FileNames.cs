using System;
using System.Globalization;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>
    /// File names as they are shown, so that one cannot pass for another kind of file: no marks that turn the writing around,
    /// and what is too long loses its middle, never its ending. The file itself is always addressed by its real path.
    /// </summary>
    static class FileNames
    {
        public static string Clean(string name) { return ToastParser.CleanText(name); }

        public static string Fit(string name, Func<string, bool> fits)
        {
            if (fits(name)) return name;
            // The ending and a few letters before it
            int dot = name.LastIndexOf('.');
            int keep = dot > 0 && name.Length - dot <= 12 ? name.Length - dot + Math.Min(4, dot) : 10;
            var cuts = StringInfo.ParseCombiningCharacters(name);
            int from = 0;
            while (from < cuts.Length - 1 && cuts[from] < name.Length - keep) from++;
            string end = "\u2026" + name.Substring(cuts[from]);
            while (!fits(end) && from < cuts.Length - 1) end = "\u2026" + name.Substring(cuts[++from]);
            int lo = 1, hi = from;
            string best = end;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                string t = name.Substring(0, cuts[mid]) + end;
                if (fits(t)) { best = t; lo = mid + 1; } else hi = mid - 1;
            }
            return best;
        }

        /// <summary>Several files on one line: the first three share the room, more are only hinted at.</summary>
        public static string List(string[] paths, Func<string, float> width, float room)
        {
            var names = paths.Take(4).Select(p => Clean(ClipItem.NameOf(p))).ToArray();
            string all = string.Join(", ", names);
            if (paths.Length <= 4 && width(all) <= room) return all;
            int n = Math.Min(3, paths.Length);
            string more = paths.Length > n ? ", \u2026" : "";
            float share = (room - width(", ") * (n - 1) - width(more)) / n;
            return string.Join(", ", names.Take(n).Select(s => Fit(s, t => width(t) <= share)).ToArray()) + more;
        }
    }
}
