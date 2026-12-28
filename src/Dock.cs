using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;

namespace BetterNotifications
{
    /// <summary>When the dock is on screen. Over a game or video that fills the screen it never is.</summary>
    enum DockMode { Auto, Always }

    /// <summary>An app the user keeps on the dock: what to start, and how to tell its windows.</summary>
    sealed class DockPin
    {
        public string AppId = "", Path = "", Args = "", Name = "";
        /// <summary>Where it is started, if that is not the program's own folder.</summary>
        public string Dir = "";

        public string Key { get { return DockRules.Key(AppId, Path); } }
        public bool Same(DockPin o) { return o != null && Id == o.Id; }
        /// <summary>Two pins of one program with different arguments, or started in different folders, are two icons.</summary>
        public string Id { get { return Key + "\n" + Args + (Dir.Length > 0 ? "\n" + Dir.ToLowerInvariant() : ""); } }

        /// <summary>One line of the settings file. A path cannot hold a "|", the other parts are freed of it.</summary>
        public string Line() { return Part(AppId) + "|" + Part(Path) + "|" + Part(Args) + "|" + Part(Name) + (Dir.Length > 0 ? "|" + Part(Dir) : ""); }

        static string Part(string s) { return (s ?? "").Replace("%", "%25").Replace("|", "%7C").Replace("\r", " ").Replace("\n", " "); }
        static string Whole(string s) { return s.Replace("%7C", "|").Replace("%25", "%").Trim(); }

        /// <summary>null if the line names nothing that could be started.</summary>
        public static DockPin Parse(string line)
        {
            var p = (line ?? "").Split('|');
            if (p.Length != 4 && p.Length != 5) return null;
            var pin = new DockPin { AppId = Whole(p[0]), Path = Whole(p[1]), Args = Whole(p[2]), Name = Whole(p[3]), Dir = p.Length > 4 ? Whole(p[4]) : "" };
            return pin.Key.Length == 0 ? null : pin;
        }
    }

    /// <summary>One icon on the dock.</summary>
    sealed class DockApp
    {
        public DockPin Pin;                 // null: it only runs
        public string Key = "", AppId = "", Path = "";
        public readonly List<TopWindow> Windows = new List<TopWindow>();
        /// <summary>Some of them are the pin's only by the look of it: the program ran before we could know who started it.</summary>
        public bool Guess;

        /// <summary>What to start, or to pin.</summary>
        public DockPin Target { get { return Pin ?? new DockPin { AppId = AppId, Path = Path }; } }
        public string Id { get { return Pin == null ? Key + "\n" : Pin.Id; } }
    }

    /// <summary>What is known about an app after a look at the disk.</summary>
    sealed class DockInfo { public Bitmap Icon; public string Name = ""; public bool Gone; }

    /// <summary>The rules of the dock. Pure, so they can be tested.</summary>
    static class DockRules
    {
        static readonly Regex Versioned = new Regex(@"^(.+)\\app-\d[^\\]*\\([^\\]+\.exe)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        const string AnyVersion = @"\app-*\";

        /// <summary>
        /// Discord and others live in a folder named after their version, which is gone after the next update. For those the path
        /// is kept with a star in place of the version.
        /// </summary>
        public static string Steady(string path, Func<string, bool> exists)
        {
            var m = Versioned.Match(path ?? "");
            return m.Success && exists(m.Groups[1].Value + @"\Update.exe") ? m.Groups[1].Value + AnyVersion + m.Groups[2].Value : path ?? "";
        }

        /// <summary>The program a window names for starting its app again, if it is one in the same place as the window's own; else that. Its arguments are for one window, not for the app.</summary>
        public static string Relaunch(string command, string path, Func<string, bool> exists)
        {
            var m = Regex.Match(command ?? "", "^\\s*(?:\"([^\"]+\\.exe)\"|(.+?\\.exe)(?=\\s|$))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            string file = m.Success ? m.Groups[1].Value + m.Groups[2].Value : "", folder = "";
            try { if (file.Length > 0 && Path.IsPathRooted(file)) folder = Path.GetDirectoryName(file) + "\\"; } catch (ArgumentException) { }
            return folder.Length > 1 && (path ?? "").StartsWith(folder, StringComparison.OrdinalIgnoreCase) && exists(file) ? file : path ?? "";
        }

        /// <summary>The folder and program of a path with a star, or false.</summary>
        public static bool SplitSteady(string path, out string folder, out string program)
        {
            int i = (path ?? "").IndexOf(AnyVersion, StringComparison.OrdinalIgnoreCase);
            folder = i <= 0 ? "" : path.Substring(0, i);
            program = i <= 0 ? "" : path.Substring(i + AnyVersion.Length);
            return program.Length > 0 && program.IndexOf('\\') < 0;
        }

        /// <summary>Store apps and web apps are told by their id: their program is in a folder with a version, or is the browser.</summary>
        public static bool ById(string appId, string path) { return !string.IsNullOrEmpty(appId) && (string.IsNullOrEmpty(path) || appId.IndexOf('!') > 0 || AppFocus.IsWebApp(appId)); }

        /// <summary>What makes windows and pins one app.</summary>
        public static string Key(string appId, string path)
        {
            if (ById(appId, path)) return "id:" + appId.ToLowerInvariant();
            return string.IsNullOrEmpty(path) ? "" : path.ToLowerInvariant();
        }

        /// <summary>Pins in the user's order, then what else runs in the order it came. "order" and "seen" are the memory for that, front to back order changes all the time.</summary>
        /// <param name="owner">the pin with arguments that a window belongs to, null for none</param>
        public static List<DockApp> Build(IList<DockPin> pins, IList<TopWindow> windows, List<string> order, List<IntPtr> seen, Func<TopWindow, DockPin> owner = null)
        {
            var list = new List<DockApp>();
            var by = new Dictionary<string, DockApp>(StringComparer.Ordinal);
            var ids = new Dictionary<string, DockApp>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in pins)
            {
                var a = new DockApp { Pin = p, Key = p.Key, AppId = p.AppId, Path = p.Path };
                list.Add(a);
                // With arguments it is one use of a program: only windows that carry its id are its own, the others may be anything
                bool all = p.Args.Length == 0;
                if (all && !by.ContainsKey(a.Key)) by[a.Key] = a;
                if ((!all || p.Path.Length == 0) && p.AppId.Length > 0 && !ids.ContainsKey(p.AppId)) ids[p.AppId] = a;
            }
            var here = new HashSet<IntPtr>();
            foreach (var w in windows) here.Add(w.Handle);
            seen.RemoveAll(h => !here.Contains(h));
            for (int i = windows.Count - 1; i >= 0; i--) if (!seen.Contains(windows[i].Handle)) seen.Add(windows[i].Handle);       // the one furthest back is most likely the oldest
            var sorted = new List<TopWindow>(windows);
            sorted.Sort((x, y) => seen.IndexOf(x.Handle).CompareTo(seen.IndexOf(y.Handle)));

            var running = new Dictionary<string, DockApp>(StringComparer.Ordinal);
            foreach (var w in sorted)
            {
                string key = Key(w.AppId, w.Path);
                if (key.Length == 0) continue;
                DockApp a;
                var mine = owner == null ? null : owner(w);
                if (mine != null) a = list.Find(x => x.Pin == mine);
                else if ((w.AppId.Length == 0 || !ids.TryGetValue(w.AppId, out a)) && !by.TryGetValue(key, out a))
                {
                    by[key] = running[key] = a = new DockApp { Key = key, AppId = w.AppId, Path = w.Path };
                    if (!order.Contains(key)) order.Add(key);
                }
                a.Windows.Add(w);
            }
            order.RemoveAll(k => !running.ContainsKey(k));
            foreach (var k in order) list.Add(running[k]);
            return list;
        }

        /// <summary>The place at the bottom where the dock stands: above whatever keeps room there, and above a taskbar that hides itself while that is out.</summary>
        public static int Floor(Rectangle screen, Rectangle work, Rectangle taskbar)
        {
            int floor = Math.Min(screen.Bottom, work.Bottom);
            bool along = taskbar.Width >= screen.Width / 2 && taskbar.Left < screen.Right && taskbar.Right > screen.Left;
            return along && taskbar.Top > screen.Top + screen.Height / 2 && taskbar.Top < floor - 4 && taskbar.Bottom >= screen.Bottom - 4 ? taskbar.Top : floor;
        }

        /// <summary>A command line without the program in front.</summary>
        public static string ArgsOf(string line) { return Regex.Replace(line ?? "", "^\\s*(?:\"[^\"]*\"|.*?\\.exe(?=\\s|$)|\\S+)", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Trim(); }

        /// <summary>Programs and shortcuts can be dropped on the dock, nothing else.</summary>
        public static bool CanPin(string file)
        {
            return file != null && (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The pin for a shortcut's target, or null if it is not a program.</summary>
        /// <param name="dir">the folder to start it in</param>
        public static DockPin FromTarget(string path, string args, string appId, string name, Func<string, bool> exists, string dir = "")
        {
            path = path ?? ""; args = (args ?? "").Trim(); appId = appId ?? "";
            var start = Regex.Match(args, "^--processStart[ =]+\"?([^\" \\\\/]+\\.exe)\"?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (start.Success && path.EndsWith(@"\Update.exe", StringComparison.OrdinalIgnoreCase))
                return new DockPin { AppId = appId, Path = path.Substring(0, path.Length - 11) + AnyVersion + start.Groups[1].Value, Name = name };
            if (ById(appId, path)) return new DockPin { AppId = appId, Path = "", Name = name };
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !exists(path)) return null;
            string steady = Steady(path, exists);
            dir = (dir ?? "").Trim().Trim('"').TrimEnd('\\');
            if (dir.EndsWith(":", StringComparison.Ordinal)) dir += "\\";
            bool own = steady != path || dir.Equals(path.Substring(0, path.LastIndexOf('\\') + 1).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            return new DockPin { AppId = appId, Path = steady, Args = args, Name = name, Dir = own ? "" : dir };
        }

        /// <summary>
        /// Whether something fills the main screen there, whatever has the keyboard: with two screens a game stays on this one while
        /// the other is used. Front to back; what is small and always on top (a volume bar, a chat over the game) does not decide.
        /// </summary>
        public static bool Covered(IEnumerable<ScreenWindow> windows, Rectangle screen)
        {
            foreach (var w in windows)
            {
                if (!w.Area.IntersectsWith(screen)) continue;
                bool fills = w.Area.Contains(screen);
                if (w.Desktop) { if (fills) return false; continue; }      // "Show desktop": what is behind it is not seen
                if (!w.Counts) continue;
                if (fills) return !w.Plain;
                if (!w.OnTop && Rectangle.Intersect(w.Area, screen).Width * 2 > w.Area.Width) return false;      // more than an edge of a window on the other screen
            }
            return false;
        }
    }

    /// <summary>A visible window, for DockRules.Covered. Plain: maximised with a title bar.</summary>
    struct ScreenWindow { public Rectangle Area; public bool Counts, OnTop, Plain, Desktop; }

    enum DockStart { Failed, Done, WithoutArgs }

    /// <summary>A running process. Its number is used again after it, so the time it was started belongs to it.</summary>
    sealed class DockProc
    {
        public int Pid, Parent;
        public long Since;            // as Windows counts it, 100 ns
        public string Args;           // null: not known
        public bool Same(DockProc o) { return o != null && Pid == o.Pid && Since == o.Since; }
    }

    /// <summary>What the dock needs of Windows. The tests have one of their own.</summary>
    interface IDockWorld
    {
        List<TopWindow> Windows();
        IntPtr Front { get; }
        void Raise(IntPtr h);
        void Minimize(IntPtr h);
        void Close(TopWindow w);
        /// <summary>Not on this thread; the answers come back on it.</summary>
        void Start(DockPin what, Action<DockStart, DockProc> done);
        /// <summary>null if it is gone or may not be asked.</summary>
        DockProc Process(int pid);
        /// <param name="px">size of the icon, 0: only whether the app is still there</param>
        void Look(DockPin what, int px, Action<DockInfo> done);
        /// <summary>One answer for each file, null for what cannot be pinned.</summary>
        void Read(string[] files, Action<List<DockPin>> done);
        long Now { get; }
    }

    enum DockAct { Nothing, Done, Choose }

    /// <summary>The apps on the dock and what clicks do to them. No windows of its own, UI thread only.</summary>
    sealed class DockService : IDisposable
    {
        public const int StartingMs = 5000, DoubleMs = 500, LookAgainMs = 60000, MostPins = 60;
        internal const int MostIcons = 64;

        readonly IDockWorld world;
        readonly Action<List<DockPin>> save;
        List<DockPin> pins = new List<DockPin>();
        readonly List<string> order = new List<string>();
        readonly List<IntPtr> seen = new List<IntPtr>();
        readonly Dictionary<string, DockInfo> infos = new Dictionary<string, DockInfo>(StringComparer.Ordinal);
        readonly HashSet<string> asked = new HashSet<string>(StringComparer.Ordinal);
        readonly Dictionary<string, long> starting = new Dictionary<string, long>(StringComparer.Ordinal);
        readonly Dictionary<string, List<Run>> runs = new Dictionary<string, List<Run>>(StringComparer.Ordinal);
        readonly HashSet<IntPtr> guessed = new HashSet<IntPtr>();
        readonly HashSet<string> launching = new HashSet<string>(StringComparer.Ordinal);
        string lastClick = "", shape = "";
        long lastAt = long.MinValue / 2, looked;
        int px, round;
        bool over;

        public List<DockApp> Apps { get; private set; }
        /// <summary>Icons, order or marks are others now.</summary>
        public event Action Changed;
        /// <summary>Something the user has to know: the key of a text, and the icon it is about, or null.</summary>
        public event Action<string, string> Says;

        public DockService(IDockWorld world, Action<List<DockPin>> save) { this.world = world; this.save = save; Apps = new List<DockApp>(); looked = world.Now; }

        public IList<DockPin> Pins { get { return pins.AsReadOnly(); } }
        internal int Icons { get { return infos.Count; } }

        /// <summary>From the settings.</summary>
        public void Use(IList<DockPin> now)
        {
            bool same = now.Count == pins.Count;
            for (int i = 0; same && i < now.Count; i++) same = now[i].Line() == pins[i].Line();
            if (same) return;
            pins = new List<DockPin>(now);
            Refresh();
        }

        /// <summary>The size icons are drawn at. Others are fetched afresh, so that they are sharp.</summary>
        public void IconSize(int size)
        {
            if (size == px) return;
            px = size;
            round++;
            asked.Clear();
            foreach (var a in Apps) Fetch(a);       // the old ones are shown until then
        }

        /// <summary>After windows came or went.</summary>
        public void Refresh()
        {
            if (over) return;
            guessed.Clear();
            Apps = DockRules.Build(pins, world.Windows(), order, seen, OwnerOf);
            foreach (var a in Apps) a.Guess = a.Windows.Exists(w => guessed.Contains(w.Handle));
            Forget();
            var now = new System.Text.StringBuilder();
            foreach (var a in Apps)
            {
                if (a.Windows.Count > 0) starting.Remove(a.Id);
                now.Append(a.Id).Append(a.Pin == null ? "\t" : "\tp");
                foreach (var w in a.Windows) now.Append(w.Handle).Append(',');
                now.Append('\n');
                Fetch(a);
            }
            if (now.ToString() == shape) return;
            shape = now.ToString();
            Trim();
            Tell();
        }

        void Tell() { if (Changed != null) Changed(); }

        // ------------------------------------------------------------------ whose windows

        /// <summary>A process that a pin with arguments has started, or one that took over from it.</summary>
        sealed class Run { public DockProc Proc; public long At; public bool Shown; }
        const int HandOverMs = 60000;

        /// <summary>
        /// A program that runs may be anything, so a pin with arguments gets the windows of what it has started. What ran before us, or
        /// was started elsewhere, is taken for it if its arguments are the same, or not known, and no other pin could be meant.
        /// </summary>
        DockPin OwnerOf(TopWindow w)
        {
            DockPin only = null;
            int all = 0;
            bool plain = false;
            string key = DockRules.Key(w.AppId, w.Path);
            foreach (var p in pins)
            {
                if (p.Key != key) continue;
                all++;
                if (p.Args.Length == 0) plain = true; else only = p;
            }
            if (only == null) return null;
            var proc = world.Process(w.Pid);
            foreach (var p in pins)
            {
                List<Run> mine;
                if (proc == null || p.Key != key || !Fits(p, w) || !runs.TryGetValue(p.Id, out mine)) continue;
                foreach (var r in mine)
                {
                    if (r.Proc.Same(proc)) { r.Shown = true; return p; }
                    // The number of one that has ended may be another's by now, so a child counts only soon after
                    long after = proc.Since - r.Proc.Since;
                    if (proc.Parent != r.Proc.Pid || after < 0 || after > HandOverMs * 10000L) continue;
                    mine.Add(new Run { Proc = proc, At = world.Now, Shown = true });
                    return p;
                }
            }
            if (all > 1 || plain || !Fits(only, w) || proc != null && proc.Args != null && proc.Args != only.Args) return null;
            guessed.Add(w.Handle);
            return only;
        }

        static bool Fits(DockPin p, TopWindow w) { return p.AppId.Length == 0 || w.AppId.Length == 0 || p.AppId.Equals(w.AppId, StringComparison.OrdinalIgnoreCase); }

        bool Alive(Run r) { return r.Proc.Same(world.Process(r.Proc.Pid)); }

        void Forget()
        {
            foreach (var id in new List<string>(runs.Keys))
            {
                if (!pins.Exists(p => p.Id == id)) { runs.Remove(id); continue; }
                runs[id].RemoveAll(r => world.Now - r.At > HandOverMs && !Alive(r));
                if (runs[id].Count == 0) runs.Remove(id);
            }
        }

        /// <summary>It was started and still runs, but has not had a window. One that had, and has none now, hides: starting it again brings it back.</summary>
        bool Coming(DockApp a) { List<Run> mine; return runs.TryGetValue(a.Id, out mine) && mine.Exists(r => !r.Shown && Alive(r)); }

        // ------------------------------------------------------------------ icons and names

        public DockInfo Info(DockApp a) { DockInfo i; return infos.TryGetValue(a.Id, out i) ? i : null; }

        /// <summary>The name to show; the file's until a better one is known.</summary>
        public string NameOf(DockApp a)
        {
            if (a.Pin != null && a.Pin.Name.Length > 0) return a.Pin.Name;
            var i = Info(a);
            if (i != null && i.Name.Length > 0) return i.Name;
            if (a.Path.Length > 0) try { return System.IO.Path.GetFileNameWithoutExtension(a.Path); } catch (ArgumentException) { }
            return a.Windows.Count > 0 ? a.Windows[0].Title : a.AppId;
        }

        public bool Gone(DockApp a) { var i = Info(a); return i != null && i.Gone && a.Windows.Count == 0; }

        void Fetch(DockApp a)
        {
            if (px <= 0 || !asked.Add(a.Id)) return;
            string id = a.Id;
            int mine = round;
            world.Look(a.Target, px, info =>
            {
                if (over || mine != round) { if (info.Icon != null) info.Icon.Dispose(); return; }      // for another size
                Keep(id, info);
                Tell();
            });
        }

        void Keep(string id, DockInfo info)
        {
            DockInfo old;
            if (infos.TryGetValue(id, out old) && old.Icon != null && old.Icon != info.Icon) old.Icon.Dispose();
            infos[id] = info;
            Trim();
        }

        /// <summary>Icons of apps that have left are kept for their return, but not without end.</summary>
        void Trim()
        {
            if (infos.Count <= MostIcons) return;
            var here = new HashSet<string>();
            foreach (var a in Apps) here.Add(a.Id);
            foreach (var id in new List<string>(infos.Keys))
            {
                if (infos.Count <= MostIcons) break;
                if (here.Contains(id)) continue;
                if (infos[id].Icon != null) infos[id].Icon.Dispose();
                infos.Remove(id); asked.Remove(id);
            }
        }

        /// <summary>When the dock comes out: are the pinned apps still there? At most once a minute.</summary>
        public void LookAgain(bool now = false)
        {
            if (!now && world.Now - looked < LookAgainMs) return;
            looked = world.Now;
            foreach (var a in Apps) if (a.Pin != null) LookAgain(a);
        }

        void LookAgain(DockApp a)
        {
            string id = a.Id;
            world.Look(a.Target, 0, i =>
            {
                DockInfo had;
                if (over || !infos.TryGetValue(id, out had) || had.Gone == i.Gone) return;
                had.Gone = i.Gone;
                if (!i.Gone) { asked.Remove(id); foreach (var x in Apps) if (x.Id == id) Fetch(x); }      // back again, with its icon
                Tell();
            });
        }

        // ------------------------------------------------------------------ clicks

        /// <summary>The second click of a double click, and the third of three, are no clicks of their own.</summary>
        bool Again(string what)
        {
            long now = world.Now;
            bool again = what == lastClick && now - lastAt < DoubleMs;
            lastClick = what; lastAt = now;
            return again;
        }

        public bool Starting(DockApp a) { long until; return launching.Contains(a.Id) || a.Windows.Count == 0 && starting.TryGetValue(a.Id, out until) && world.Now < until; }

        /// <returns>Choose: there are several windows, show them</returns>
        public DockAct Click(DockApp a)
        {
            if (Again("l" + a.Id)) return DockAct.Nothing;
            if (a.Windows.Count == 0) return Coming(a) ? DockAct.Nothing : Start(a);       // the menu starts it all the same
            if (a.Windows.Count > 1) return DockAct.Choose;
            var w = a.Windows[0];
            if (world.Front == w.Handle) world.Minimize(w.Handle); else world.Raise(w.Handle);
            return DockAct.Done;
        }

        public DockAct New(DockApp a) { return Again("n" + a.Id) ? DockAct.Nothing : Start(a); }

        DockAct Start(DockApp a)
        {
            if (Gone(a)) { LookAgain(a); return DockAct.Nothing; }
            if (Starting(a)) return DockAct.Nothing;
            string id = a.Id;
            starting[id] = world.Now + StartingMs;       // it may take a while until its window is there
            launching.Add(id);                           // and longer until Windows has started it, from a drive that does not answer
            world.Start(a.Target, (how, proc) =>
            {
                if (over) return;
                launching.Remove(id);
                if (how == DockStart.WithoutArgs && Says != null) Says("dock.noargs", id);
                if (how != DockStart.Failed)
                {
                    if (starting.ContainsKey(id)) starting[id] = world.Now + StartingMs;
                    if (proc == null || !pins.Exists(p => p.Id == id && p.Args.Length > 0)) return;
                    List<Run> mine;
                    if (!runs.TryGetValue(id, out mine)) runs[id] = mine = new List<Run>();
                    mine.Add(new Run { Proc = proc, At = world.Now });
                    Refresh();       // its window may have been faster
                    return;
                }
                starting.Remove(id);
                foreach (var x in Apps) if (x.Id == id && x.Pin != null) LookAgain(x);
            });
            return DockAct.Done;
        }

        public void Raise(TopWindow w) { world.Raise(w.Handle); }

        /// <summary>Asks them to close, as their own X does. What they do about unsaved work is up to them.</summary>
        public void Close(DockApp a) { foreach (var w in a.Windows.ToArray()) world.Close(w); }

        // ------------------------------------------------------------------ pins

        public void Pin(DockApp a)
        {
            if (a.Pin != null) return;
            var i = Info(a);
            Add(new List<DockPin> { new DockPin { AppId = a.AppId, Path = a.Path, Name = i == null ? "" : i.Name } }, pins.Count);
        }

        public void Unpin(DockApp a)
        {
            int i = pins.IndexOf(a.Pin);
            if (i < 0) return;
            pins.RemoveAt(i);
            Saved();
        }

        /// <param name="to">its place in the new order</param>
        public void Move(DockPin pin, int to)
        {
            int from = pins.IndexOf(pin);
            to = Math.Max(0, Math.Min(pins.Count - 1, to));
            if (from < 0 || from == to) return;
            pins.RemoveAt(from);
            pins.Insert(to, pin);
            Saved();
        }

        public void Drop(string[] files, int at) { world.Read(files, found => { if (!over && !Add(found, at) && Says != null) Says("dock.cannot", null); }); }

        /// <returns>false if something could not be pinned</returns>
        bool Add(List<DockPin> more, int at)
        {
            bool any = false, all = true;
            at = Math.Max(0, Math.Min(pins.Count, at));
            foreach (var p in more)
            {
                if (p == null || p.Key.Length == 0) { all = false; continue; }
                if (pins.Exists(p.Same)) continue;
                if (pins.Count >= MostPins) { all = false; continue; }
                pins.Insert(at++, p);
                any = true;
            }
            if (any) Saved();
            return all;
        }

        void Saved()
        {
            Refresh();
            save(new List<DockPin>(pins));
        }

        public void Dispose()
        {
            over = true;
            foreach (var i in infos.Values) if (i.Icon != null) i.Icon.Dispose();
            infos.Clear();
        }
    }
}
