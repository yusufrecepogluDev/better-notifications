using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace BetterNotifications
{
    /// <summary>
    /// Interface texts. Every language is one file: src/lang/xx.ini (built into the exe).
    /// A "lang" folder next to the exe is read too, so a translation can be tried without building.
    /// Anything a language does not translate falls back to English.
    /// </summary>
    static class Lang
    {
        static readonly SortedDictionary<string, Dictionary<string, string>> all = LoadAll();
        static Dictionary<string, string> cur = all["en"];

        /// <summary>Two-letter code of the language in use.</summary>
        public static string Code = "en";
        /// <summary>Written from right to left, like Arabic.</summary>
        public static bool RightToLeft;

        /// <summary>Language codes with the name each language gives itself.</summary>
        public static List<KeyValuePair<string, string>> Available
        {
            get { return all.Select(l => new KeyValuePair<string, string>(l.Key, l.Value.ContainsKey("language") ? l.Value["language"] : l.Key)).OrderBy(l => l.Value, StringComparer.OrdinalIgnoreCase).ToList(); }
        }

        /// <param name="code">"tr", "en"… or "auto" for the Windows language</param>
        public static void Use(string code)
        {
            if (string.IsNullOrEmpty(code) || code == "auto") code = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            if (!all.TryGetValue(code, out cur)) { cur = all["en"]; code = "en"; }
            Code = code;
            try { RightToLeft = CultureInfo.GetCultureInfo(code).TextInfo.IsRightToLeft; } catch (CultureNotFoundException) { RightToLeft = false; }
        }

        /// <summary>Font list for the window: the given one, then the font Windows itself uses for this language.</summary>
        public static string Fonts(string first)
        {
            switch (Code)
            {
                case "zh": return first + ", Microsoft YaHei UI";
                case "ja": return first + ", Yu Gothic UI";
                case "ko": return first + ", Malgun Gothic";
                case "hi": return first + ", Nirmala UI";
                default: return first;
            }
        }

        /// <summary>Whether the first letter belongs to a right-to-left script (Hebrew, Arabic and their relatives).</summary>
        public static bool StartsRightToLeft(string s)
        {
            foreach (char c in s ?? "")
                if (char.IsLetter(c)) return c >= '\u0590' && c <= '\u08FF' || c >= '\uFB1D' && c <= '\uFDFF' || c >= '\uFE70' && c <= '\uFEFC';
            return false;
        }

        public static string T(string key)
        {
            string v;
            return cur.TryGetValue(key, out v) || all["en"].TryGetValue(key, out v) ? v : key;
        }

        public static string T(string key, params object[] args)
        {
            try { return string.Format(CultureInfo.CurrentCulture, T(key), args); }
            catch (FormatException) { return T(key); }
        }

        static SortedDictionary<string, Dictionary<string, string>> LoadAll()
        {
            var res = new SortedDictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            res["en"] = new Dictionary<string, string>();
            var asm = Assembly.GetExecutingAssembly();
            foreach (var n in asm.GetManifestResourceNames())
                if (n.StartsWith("lang.") && n.EndsWith(".ini"))
                    using (var r = new StreamReader(asm.GetManifestResourceStream(n), Encoding.UTF8))
                        res[n.Substring(5, n.Length - 9)] = Parse(r.ReadToEnd());
            try
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lang");
                if (Directory.Exists(dir))
                    foreach (var f in Directory.GetFiles(dir, "*.ini"))
                        res[Path.GetFileNameWithoutExtension(f)] = Parse(File.ReadAllText(f, Encoding.UTF8));
            }
            catch { }
            return res;
        }

        public static Dictionary<string, string> Parse(string text)
        {
            var d = new Dictionary<string, string>();
            foreach (var raw in text.Split('\n'))
            {
                var l = raw.Trim().TrimStart('\uFEFF');
                int eq = l.IndexOf('=');
                if (eq > 0 && l[0] != '#') d[l.Substring(0, eq).Trim()] = l.Substring(eq + 1).Trim().Replace("\\n", "\n");
            }
            return d;
        }
    }
}
