using System;
using System.Collections.Generic;
using System.Data.OleDb;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace BetterNotifications
{
    enum FoundKind { Sum, App, Setting, Folder, File }

    /// <summary>One line of the search page.</summary>
    sealed class Found
    {
        public FoundKind Kind;
        public string Name, Detail = "";
        /// <summary>An app's id in Windows or its shortcut, an ms-settings address, a path, or the result of a sum.</summary>
        public string Target;
        internal string Folded;          // of the name, for comparing

        public override bool Equals(object o) { var f = o as Found; return f != null && f.Kind == Kind && string.Equals(f.Target, Target, StringComparison.OrdinalIgnoreCase); }
        public override int GetHashCode() { return StringComparer.OrdinalIgnoreCase.GetHashCode(Target ?? ""); }
    }

    /// <summary>Compares names the way people type them: without case, without accents, and with one i for the Turkish four.</summary>
    static class SearchMatch
    {
        public static string Fold(string s)
        {
            var sb = new StringBuilder();
            foreach (char ch in (s ?? "").Normalize(NormalizationForm.FormD))
            {
                if (ch >= '\u0300' && ch <= '\u036F') continue;      // the accents; the signs of other scripts are letters
                char c = char.ToLowerInvariant(ch);
                switch (c)
                {
                    case '\u0131': c = 'i'; break;
                    case '\u00F8': c = 'o'; break;
                    case '\u0142': c = 'l'; break;
                    case '\u0111': c = 'd'; break;
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <param name="name">folded</param>
        /// <param name="text">folded and trimmed</param>
        /// <returns>0 the name begins with it, 1 a word does, 2 it is inside, -1 it is not there. Several words may be anywhere, each counts</returns>
        public static int Rank(string name, string text)
        {
            if (text.Length == 0) return -1;
            int whole = One(name, text);
            if (whole >= 0 || text.IndexOf(' ') < 0) return whole;
            int worst = 1;
            foreach (var word in text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int r = One(name, word);
                if (r < 0) return -1;
                worst = Math.Max(worst, r);
            }
            return worst;
        }

        static int One(string name, string text)
        {
            int at = name.IndexOf(text, StringComparison.Ordinal);
            if (at <= 0) return at;
            for (; at > 0; at = name.IndexOf(text, at + 1, StringComparison.Ordinal)) if (!char.IsLetterOrDigit(name[at - 1])) return 1;
            return 2;
        }

        /// <summary>The best first; of equally good ones apps, settings, folders, files, then the shorter name.</summary>
        public static List<Found> Best(IEnumerable<Found> all, string text, int most)
        {
            string t = Fold(text.Trim());
            return all.Distinct().Select(f => new { f, name = f.Folded ?? (f.Folded = Fold(f.Name)) }).Select(x => new { x.f, x.name, rank = Rank(x.name, t) }).Where(x => x.rank >= 0)
                .OrderBy(x => x.rank).ThenBy(x => x.f.Kind).ThenBy(x => x.name.Length).ThenBy(x => x.name, StringComparer.Ordinal).ThenBy(x => x.f.Target, StringComparer.OrdinalIgnoreCase).Take(most).Select(x => x.f).ToList();
        }
    }

    /// <summary>A small calculator of its own: + - * / ^ brackets and %. No script engine, so a text can do nothing but be a number.</summary>
    static class SumText
    {
        const int Deepest = 40;

        sealed class Reader
        {
            public string S; public int At, Depth; public bool Worked;
            public char Now { get { while (At < S.Length && char.IsWhiteSpace(S[At])) At++; return At < S.Length ? S[At] : '\0'; } }
        }

        /// <summary>The value of a sum, or null if the text is none; a number alone is not a sum.</summary>
        public static decimal? Of(string text) { bool worked; var v = Value(text, out worked); return worked ? v : null; }

        /// <summary>The value of a sum or of a number alone.</summary>
        public static decimal? Value(string text) { bool worked; return Value(text, out worked); }

        static decimal? Value(string text, out bool worked)
        {
            var r = new Reader { S = (text ?? "").Trim() };
            if (r.S.EndsWith("=")) r.S = r.S.Substring(0, r.S.Length - 1);
            worked = false;
            if (r.S.Length == 0 || r.S.Length > 200) return null;
            try
            {
                var v = Add(r);
                if (v == null || r.Now != '\0') return null;
                worked = r.Worked;
                return v;
            }
            catch (OverflowException) { return null; }
        }

        static decimal? Add(Reader r)
        {
            if (++r.Depth > Deepest) return null;
            bool share;
            var v = Times(r, out share);
            while (v != null)
            {
                char c = r.Now;
                if (c != '+' && c != '-' && c != '\u2212') break;
                r.At++;
                var w = Times(r, out share);
                if (w == null) return null;
                r.Worked = true;
                if (share) w = v * w;          // 200 + 10 % is 220, as on any calculator
                v = c == '+' ? v + w : v - w;
            }
            r.Depth--;
            return v;
        }

        /// <param name="share">it is a percentage and nothing else</param>
        static decimal? Times(Reader r, out bool share)
        {
            var v = Signed(r, out share);
            while (v != null)
            {
                char c = r.Now;
                bool by = c == '/' || c == '\u00F7' || c == ':';
                if (!by && c != '*' && c != '\u00D7' && c != '\u00B7' && c != 'x' && c != 'X') break;
                r.At++;
                bool ignored;
                var w = Signed(r, out ignored);
                if (w == null || by && w == 0) return null;
                r.Worked = true;
                share = false;
                v = by ? v / w : v * w;
            }
            return v;
        }

        static decimal? Signed(Reader r, out bool share)
        {
            bool minus = false;
            for (; r.Now == '-' || r.Now == '\u2212' || r.Now == '+'; r.At++) if (r.Now != '+') minus = !minus;
            var v = Power(r, out share);
            return minus ? -v : v;
        }

        static decimal? Power(Reader r, out bool share)
        {
            var v = Atom(r, out share);
            if (v == null || r.Now != '^') return v;
            r.At++;
            share = false;
            if (++r.Depth > Deepest) return null;
            bool ignored;
            var by = Signed(r, out ignored);
            r.Depth--;
            if (by == null) return null;
            r.Worked = true;
            if (by == Math.Floor(by.Value) && Math.Abs(by.Value) <= 400)
            {
                if (v == 0 && by < 0) return null;
                decimal all = 1;
                for (int i = (int)Math.Abs(by.Value); i > 0; i--) all *= v.Value;
                if (by < 0 && all == 0) return null;
                return by < 0 ? 1 / all : all;
            }
            double d = Math.Pow((double)v.Value, (double)by.Value);
            if (double.IsNaN(d) || double.IsInfinity(d)) return null;
            return (decimal)d;
        }

        static decimal? Atom(Reader r, out bool share)
        {
            share = false;
            decimal? v;
            if (r.Now == '(')
            {
                r.At++;
                v = Add(r);
                if (v == null || r.Now != ')') return null;
                r.At++;
            }
            else v = Number(r);
            for (; v != null && r.Now == '%'; r.At++) { v = v / 100; share = true; r.Worked = true; }
            return v;
        }

        /// <summary>Digits with a decimal comma or point. With both, the last one is the decimal mark; one that comes several times parts thousands.</summary>
        static decimal? Number(Reader r)
        {
            int from = r.At, to;
            char c = r.Now;
            from = r.At;
            var sb = new StringBuilder();
            for (; r.At < r.S.Length; r.At++)
            {
                c = r.S[r.At];
                int digit = char.IsDigit(c) ? CharUnicodeInfo.GetDecimalDigitValue(c) : -1;
                if (digit >= 0) sb.Append((char)('0' + digit));
                else if (c == ',' || c == '\u066B') sb.Append(',');
                else if (c == '.') sb.Append('.');
                else break;
            }
            string s = sb.ToString();
            to = s.LastIndexOfAny(new[] { ',', '.' });
            if (r.At == from || s.Trim(',', '.').Length == 0) return null;
            string whole = s, rest = "";
            if (to >= 0 && s.IndexOf(s[to]) == to) { whole = s.Substring(0, to); rest = s.Substring(to + 1); }
            if (whole.IndexOfAny(new[] { ',', '.' }) >= 0)
            {
                char mark = whole[whole.IndexOfAny(new[] { ',', '.' })];
                var parts = whole.Split(mark);
                if (parts[0].Length == 0 || parts[0].Length > 3 || parts.Skip(1).Any(p => p.Length != 3) || whole.Any(x => x != mark && (x < '0' || x > '9'))) return null;
                whole = string.Concat(parts);
            }
            decimal v;
            return decimal.TryParse((whole.Length == 0 ? "0" : whole) + "." + (rest.Length == 0 ? "0" : rest), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out v) ? v : (decimal?)null;
        }

        /// <summary>A number as the language writes it, without marks between thousands, so that it can be pasted anywhere.</summary>
        /// <param name="digits">how many count</param>
        public static string Say(double v, int digits)
        {
            var c = (CultureInfo)CultureInfo.GetCultureInfo(Lang.Code).Clone();
            c.NumberFormat.NegativeSign = "-";
            double a = Math.Abs(v);
            if (a == 0) return "0";
            if (a >= 1e15 || a < 1e-6) return v.ToString("G" + digits, c);
            // Rounded to that many digits as a decimal, which writes no exponent
            decimal d = decimal.Parse(v.ToString("E" + (digits - 1), CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
            return d.ToString("0.######################", c);
        }

        public static string Say(decimal v)
        {
            if (Math.Abs(v) >= 1000000000000000m || v != 0 && Math.Abs(v) < 0.000001m) return Say((double)v, 12);
            var c = (CultureInfo)CultureInfo.GetCultureInfo(Lang.Code).Clone();
            c.NumberFormat.NegativeSign = "-";
            return Math.Round(v, 12).ToString("0.############", c);
        }
    }

    /// <summary>The Windows Search index, read only. It knows the places the user lets Windows index.</summary>
    static class FileIndex
    {
        const int Most = 60;
        // The index minds accents, so the letters that have some are asked for with them
        static readonly string[] Families = { "a\u00E2\u00E4\u00E1\u00E0\u00E3\u00E5", "c\u00E7", "e\u00E9\u00E8\u00EA\u00EB", "g\u011F", "i\u0131\u0130\u00EE\u00ED", "l\u0142", "n\u00F1", "o\u00F6\u00F4\u00F3\u00F5\u00F8", "s\u015F\u0161", "u\u00FC\u00FB\u00FA" };

        /// <summary>A text as a pattern of LIKE between quotes: it can end neither, and its signs stand for themselves.</summary>
        internal static string Pattern(string text)
        {
            var sb = new StringBuilder();
            foreach (char typed in text.Normalize(NormalizationForm.FormC))
            {
                string plain = SearchMatch.Fold(typed.ToString());
                char c = plain.Length == 1 && plain[0] <= '\u007F' ? plain[0] : typed;       // other scripts as they are: the index sees to their case
                string family = Array.Find(Families, f => f[0] == c);
                if (c < ' ') continue;
                else if (c == '\'') sb.Append("''");
                else if (c == '%' || c == '_' || c == '[') sb.Append('[').Append(c).Append(']');
                else if (family != null) sb.Append('[').Append(family).Append(']');
                else sb.Append(c);
            }
            return sb.ToString();
        }

        internal static string[] Queries(string text)
        {
            const string head = "SELECT TOP {0} System.ItemUrl, System.FileAttributes FROM SystemIndex WHERE SCOPE='file:' AND ", tail = " ORDER BY System.DateModified DESC";
            var words = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Take(6).ToArray();
            // Names that begin with it on their own: among many newer ones that only contain it they would be cut off
            return new[]
            {
                string.Format(head, Most) + "System.FileName LIKE '" + Pattern(text) + "%'" + tail,
                string.Format(head, Most) + string.Join(" AND ", words.Select(w => "System.FileName LIKE '%" + Pattern(w) + "%'").ToArray()) + tail,
            };
        }

        /// <returns>null: there is no index to ask</returns>
        public static List<Found> Find(string text)
        {
            try
            {
                var list = new List<Found>();
                using (var c = new OleDbConnection("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';OLE DB Services=-4"))       // -4: no pool, which would stay
                {
                    c.Open();
                    foreach (var q in Queries(text))
                        using (var cmd = new OleDbCommand(q, c) { CommandTimeout = 5 })
                        using (var r = cmd.ExecuteReader())
                            while (r.Read())
                            {
                                var f = Of(r.GetValue(0) as string, r.IsDBNull(1) ? 0 : Convert.ToInt64(r.GetValue(1)));
                                if (f != null) list.Add(f);
                            }
                }
                return list;
            }
            catch (Exception ex) { Log.Write("The Windows index gave no answer: " + ex.GetType().Name); return null; }      // the type only: a message may hold the text
        }

        /// <summary>From the address the index keeps, which has the real path; the "display path" is translated.</summary>
        internal static Found Of(string url, long attributes)
        {
            if (url == null || !url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || (attributes & 6) != 0) return null;      // hidden or a system file
            string path = url.Substring(5).Replace('/', '\\');
            if (path.StartsWith("\\\\\\")) path = path.Substring(3);
            string name = ClipItem.NameOf(path);
            if (name.Length == 0 || !(path.Length > 3 && path[1] == ':' || path.StartsWith("\\\\"))) return null;
            return new Found { Kind = (attributes & 16) != 0 ? FoundKind.Folder : FoundKind.File, Name = name, Target = path, Detail = path.Substring(0, path.Length - name.Length).TrimEnd('\\') };
        }
    }

    /// <summary>The apps of the Start menu. Slow, for a worker thread.</summary>
    static class AppList
    {
        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr ctx, [In] ref Guid handler, [In] ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object o);
            void GetParent();
            [PreserveSig] int GetDisplayName(int kind, out IntPtr name);
        }

        [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IEnumShellItems { [PreserveSig] int Next(uint count, [MarshalAs(UnmanagedType.Interface)] out IShellItem item, out uint got); }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr ctx, [In] ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object item);

        static readonly string[] Roots = { Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms) };

        /// <summary>Changes when something in the Start menu folders does.</summary>
        public static string Stamp()
        {
            var sb = new StringBuilder();
            foreach (var root in Roots)
                try
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (var d in new[] { root }.Concat(Directory.GetDirectories(root, "*", SearchOption.AllDirectories))) sb.Append(Directory.GetLastWriteTimeUtc(d).Ticks).Append(' ');
                }
                catch (Exception) { sb.Append("? "); }
            return sb.ToString();
        }

        public static List<Found> Read()
        {
            var list = new List<Found>();
            // Windows' own list has the packaged apps and nearly all shortcuts, each app once, with the names of the user's language
            object folder = null, all = null;
            try
            {
                Guid item = typeof(IShellItem).GUID, items = new Guid("94f60519-2850-4924-aa5a-d15e84868039"), many = typeof(IEnumShellItems).GUID;
                if (SHCreateItemFromParsingName("shell:AppsFolder", IntPtr.Zero, ref item, out folder) == 0 && ((IShellItem)folder).BindToHandler(IntPtr.Zero, ref items, ref many, out all) == 0)
                {
                    IShellItem i;
                    uint got;
                    while (((IEnumShellItems)all).Next(1, out i, out got) == 0 && got == 1)
                    {
                        string name = Say(i, 0), id = Say(i, unchecked((int)0x80018001));      // relative to the folder: the app's id
                        Marshal.ReleaseComObject(i);
                        if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(id)) list.Add(new Found { Kind = FoundKind.App, Name = name, Target = id });
                    }
                }
            }
            catch (Exception ex) { Log.Write("The list of apps could not be read: " + ex.GetType().Name); }
            finally { if (all != null) Marshal.ReleaseComObject(all); if (folder != null) Marshal.ReleaseComObject(folder); }

            var names = new HashSet<string>(list.Select(f => SearchMatch.Fold(f.Name)));
            foreach (var root in Roots)
            {
                string[] files;
                try { files = Directory.GetFiles(root, "*.lnk", SearchOption.AllDirectories); } catch (Exception) { continue; }
                foreach (var file in files)
                {
                    string name = Shown(file) ?? Path.GetFileNameWithoutExtension(file);
                    if (names.Add(SearchMatch.Fold(name))) list.Add(new Found { Kind = FoundKind.App, Name = name, Target = file });
                }
            }
            foreach (var f in list) f.Folded = SearchMatch.Fold(f.Name);
            return list;
        }

        /// <summary>The name the Explorer shows, which Windows translates for its own shortcuts.</summary>
        static string Shown(string file)
        {
            object o = null;
            try
            {
                var iid = typeof(IShellItem).GUID;
                string s = SHCreateItemFromParsingName(file, IntPtr.Zero, ref iid, out o) == 0 ? Say((IShellItem)o, 0) : null;
                if (s != null && s.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
                return string.IsNullOrEmpty(s) ? null : s;
            }
            catch (Exception) { return null; }
            finally { if (o != null) Marshal.ReleaseComObject(o); }
        }

        static string Say(IShellItem i, int kind)
        {
            IntPtr p;
            if (i.GetDisplayName(kind, out p) != 0) return null;
            string s = Marshal.PtrToStringUni(p);
            Marshal.FreeCoTaskMem(p);
            return s;
        }
    }

    /// <summary>What the search asks of Windows, so that tests give their own.</summary>
    sealed class SearchWorld
    {
        public Func<string> Stamp = AppList.Stamp;
        public Func<List<Found>> Apps = AppList.Read;
        /// <summary>null: the index is off or not there.</summary>
        public Func<string, List<Found>> Files = FileIndex.Find;
        public Func<Found, Bitmap> Picture = f => AppCatalog.Picture(f.Kind == FoundKind.App && !Path.IsPathRooted(f.Target) ? "shell:AppsFolder\\" + f.Target : f.Target, 48);
        public Func<string, bool> IsFile = File.Exists, IsFolder = Directory.Exists;
        public Action<string, bool> OpenPath = ShelfService.OpenPath;
        public Action<string, Action<bool>> StartApp = Opener.StartApp;
        public Action<string> OpenSetting = s =>
        {
            Native.AllowSetForegroundWindow(-1);
            using (Process.Start(new ProcessStartInfo(s) { UseShellExecute = true })) { }
        };
        /// <summary>Runs a job away from the UI thread. The shell wants an apartment of its own.</summary>
        public Action<Action> Work = a => { var t = new Thread(() => a()) { IsBackground = true, Name = "Search" }; t.SetApartmentState(ApartmentState.STA); t.Start(); };
        public Action<int, Action> Later = ClipWatcher.Later;
        public Func<TimeSpan> Uptime;
        public SearchWorld() { var since = Stopwatch.StartNew(); Uptime = () => since.Elapsed; }
    }

    /// <summary>
    /// Finds apps, settings pages and files by name while the page is open. Everything slow is done away from the UI thread, an
    /// answer for an older text is dropped, and closed nothing runs and nothing is kept but the list of apps. What was typed
    /// goes nowhere but to the index of this computer. UI thread only.
    /// </summary>
    sealed class SearchService
    {
        public const int Most = 7, WaitMs = 150;
        static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);      // packaged apps are in no folder that could be watched

        /// <summary>Windows' own settings pages: the address after "ms-settings:" and the key of the name.</summary>
        internal static readonly string[] Settings =
        {
            "display:display", "sound:sound", "notifications:notifications", "powersleep:power", "storagesense:storage", "bluetooth:bluetooth", "printers:printers", "mousetouchpad:mouse",
            "network-status:network", "network-wifi:wifi", "personalization-background:background", "colors:colors", "taskbar:taskbar", "appsfeatures:apps", "defaultapps:defaults", "startupapps:startup",
            "dateandtime:time", "regionlanguage:language", "easeofaccess:access", "privacy:privacy", "windowsupdate:update", "about:about",
        };

        readonly Action<Action> post;
        readonly SearchWorld world;
        List<Found> apps, quick = new List<Found>(), files = new List<Found>();
        string stamp, text = "";
        TimeSpan readAt;
        bool open, reading, asking, opening, quickDone, filesDone;
        int version, ran;                 // of the text; the one last searched for

        public event Action Changed;
        public List<Found> Rows { get; private set; }
        /// <summary>Which text the rows are for; it goes up with every one.</summary>
        public int For { get; private set; }
        /// <summary>The rows are still those of an earlier text.</summary>
        public bool Stale { get { return text.Length > 0 && For != version; } }
        /// <summary>More may come.</summary>
        public bool Busy { get { return text.Length > 0 && (!quickDone || !filesDone || apps == null); } }
        /// <summary>Windows has no index of files to ask.</summary>
        public bool NoFiles { get; private set; }

        public SearchService(Action<Action> post, SearchWorld world = null)
        {
            this.post = post;
            this.world = world ?? new SearchWorld();
            Rows = new List<Found>();
        }

        public void Open()
        {
            open = true;
            if (reading) return;
            reading = true;
            string had = apps == null || world.Uptime() - readAt > Fresh ? null : stamp;
            world.Work(() =>
            {
                string now = null;
                List<Found> list = null;
                try { now = world.Stamp(); if (now != had) list = world.Apps(); }
                catch (Exception ex) { Log.Write("The list of apps could not be read: " + ex.GetType().Name); if (had == null) list = new List<Found>(); }
                post(() =>
                {
                    reading = false;
                    if (list == null) return;
                    apps = list; stamp = now; readAt = world.Uptime();
                    if (open && text.Length > 0 && ran == version) Quick(version);
                });
            });
        }

        public void Close()
        {
            open = false;
            Type("");
            foreach (var b in pictures.Values) if (b != null) b.Dispose();
            pictures.Clear();
            wanted.Clear();
        }

        /// <summary>The text in the box changed.</summary>
        public void Type(string s)
        {
            s = s.Trim();
            if (s == text) return;
            text = s;
            int v = ++version;
            quickDone = filesDone = false;
            if (s.Length == 0) { quick = new List<Found>(); files = new List<Found>(); Rows = new List<Found>(); For = v; return; }
            world.Later(WaitMs, () => { if (v == version && ran != v) Run(); });
        }

        /// <summary>Without waiting for more letters.</summary>
        public void Now() { if (open && text.Length > 0 && ran != version) Run(); }

        void Run()
        {
            if (!open) return;
            ran = version;
            Quick(version);
            if (SearchMatch.Fold(text).Length < 2) { files = new List<Found>(); filesDone = true; }       // one letter is in nearly every name
            else if (!asking) Files();
        }

        void Quick(int v)
        {
            var list = apps ?? new List<Found>();
            string t = text;
            var pages = Settings.Select(s => new Found { Kind = FoundKind.Setting, Name = Lang.T("set." + s.Substring(s.IndexOf(':') + 1)), Target = "ms-settings:" + s.Substring(0, s.IndexOf(':')) }).ToList();
            world.Work(() =>
            {
                var best = SearchMatch.Best(list.Concat(pages), t, Most);
                post(() =>
                {
                    if (!open || v != version) return;
                    quick = best; quickDone = true;
                    Merge();
                });
            });
        }

        /// <summary>One question at a time: while a slow one is out, only the newest text waits for its turn.</summary>
        void Files()
        {
            asking = true;
            int v = version;
            string t = text;
            world.Work(() =>
            {
                List<Found> all = null, best = null;
                try { all = world.Files(t); if (all != null) best = SearchMatch.Best(all, t, Most); }
                catch (Exception ex) { Log.Write("Files could not be searched: " + ex.GetType().Name); }
                post(() =>
                {
                    asking = false;
                    if (!open) return;
                    if (v == version) { files = best ?? new List<Found>(); NoFiles = best == null; filesDone = true; Merge(); }
                    else if (ran == version && !filesDone && text.Length > 0) Files();
                });
            });
        }

        void Merge()
        {
            if (!quickDone) return;       // the files' turn comes with the apps, so that the rows are of one text
            Rows = SearchMatch.Best(quick.Concat(files), text, Most);      // of the files of the text before, those that still fit stay until the new ones are here
            For = version;
            if (Changed != null) Changed();
        }

        // ------------------------------------------------------------------ opening

        /// <summary>Opens what the user chose, with the user's own rights.</summary>
        /// <param name="result">on the UI thread; false: it is not there any more</param>
        public void Open(Found f, bool inFolder, Action<bool> result)
        {
            if (opening) return;
            opening = true;
            Action<bool> done = ok => post(() => { opening = false; result(ok); });
            if (f.Kind == FoundKind.App && !Path.IsPathRooted(f.Target)) { world.StartApp(f.Target, done); return; }
            world.Work(() =>
            {
                bool there = true;
                try
                {
                    if (f.Kind == FoundKind.Setting) world.OpenSetting(f.Target);
                    else
                    {
                        bool folder = world.IsFolder(f.Target);
                        there = folder || world.IsFile(f.Target);
                        // A program found among the files may be anything, a download too: it is only shown. The Start menu's are the user's apps
                        if (there) world.OpenPath(f.Target, inFolder || !folder && f.Kind != FoundKind.App && FileNames.IsProgram(f.Target));
                    }
                }
                catch (Exception ex) { there = false; Log.Write("A search result could not be opened: " + ex.GetType().Name); }
                done(there);
            });
        }

        // ------------------------------------------------------------------ pictures

        readonly Dictionary<Found, Bitmap> pictures = new Dictionary<Found, Bitmap>();
        readonly Queue<Found> wanted = new Queue<Found>();
        bool fetching;
        /// <summary>A picture came.</summary>
        public event Action PictureCame;

        /// <summary>The icon, or null while it is not there; it is fetched then. Belongs to the service.</summary>
        public Bitmap Picture(Found f)
        {
            Bitmap b;
            if (!open || f.Kind == FoundKind.Sum || f.Kind == FoundKind.Setting) return null;
            if (pictures.TryGetValue(f, out b)) return b;
            if (pictures.Count >= 60)
                foreach (var old in pictures.Keys.Where(k => !Rows.Contains(k)).ToList()) { if (pictures[old] != null) pictures[old].Dispose(); pictures.Remove(old); }
            pictures[f] = null;
            wanted.Enqueue(f);
            if (!fetching) Fetch();
            return null;
        }

        void Fetch()
        {
            // Only for rows that are still there: letters typed quickly leave many behind
            Found f = null;
            while (wanted.Count > 0 && f == null) { f = wanted.Dequeue(); if (!Rows.Contains(f)) { pictures.Remove(f); f = null; } }
            if (f == null) return;
            fetching = true;
            world.Work(() =>
            {
                Bitmap b = null;
                try { b = world.Picture(f); } catch (Exception) { }
                post(() =>
                {
                    fetching = false;
                    if (!open || !pictures.ContainsKey(f) || pictures[f] != null) { if (b != null) b.Dispose(); }
                    else { pictures[f] = b; if (b != null && PictureCame != null) PictureCame(); }
                    if (open) Fetch();
                });
            });
        }
    }
}
