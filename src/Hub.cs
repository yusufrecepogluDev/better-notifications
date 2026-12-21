using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace BetterNotifications
{
    /// <summary>One row on the Hub page: either an open window or a tab inside a browser window.</summary>
    sealed class HubRow
    {
        public IntPtr Handle;
        public string Title = "", Path = "", AppId = "";
        public bool IsTab;
        /// <summary>The window belongs to an app of its own that runs inside another program: a site installed as an app, or a Store app.
        /// The program's icon would be the browser's, or that of the empty frame.</summary>
        public bool OwnApp
        {
            get { return !IsTab && AppId.Length > 0 && (AppFocus.IsWebApp(AppId) || Path.EndsWith("\\ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)); }
        }
        internal object Element;
    }

    /// <summary>One tab read from a browser window.</summary>
    sealed class HubTab
    {
        public string Title = "";
        public object Element;
    }

    /// <summary>Reads open windows and browser tabs and brings a chosen one to the front. Replaced by a fake in tests.</summary>
    interface IHubSource
    {
        List<TopWindow> Windows();
        List<HubTab> TabsOf(TopWindow window, Func<bool> stop);
        bool WindowExists(IntPtr handle);
        void AllowForeground();
        bool SelectTab(HubRow row);
        void RaiseWindow(IntPtr handle);
    }

    /// <summary>Live windows via User32 and browser tabs via UI Automation.</summary>
    sealed class RealHubSource : IHubSource
    {
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);

        public List<TopWindow> Windows() { return WindowList.Every(); }

        public List<HubTab> TabsOf(TopWindow window, Func<bool> stop)
        {
            var list = new List<HubTab>();
            if (window == null || window.Handle == IntPtr.Zero) return list;
            try
            {
                var root = AutomationElement.FromHandle(window.Handle);
                if (root == null) return list;
                var found = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
                if (found == null || found.Count == 0) return list;
                bool chromium = Hub.IsChromium(window.Program);
                for (int i = 0; i < found.Count; i++)
                {
                    if (stop != null && stop()) break;
                    try
                    {
                        var el = found[i];
                        if (chromium && !Hub.IsTabClass(el.Current.ClassName)) continue;
                        if (UnderDocument(el, root)) continue;
                        string title = Hub.CleanTitle(el.Current.Name);
                        if (title.Length == 0) continue;
                        list.Add(new HubTab { Title = title, Element = el });
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { return new List<HubTab>(); }
            return list;
        }

        static bool UnderDocument(AutomationElement el, AutomationElement window)
        {
            var cur = el;
            for (int depth = 0; depth < 32; depth++)
            {
                cur = TreeWalker.ControlViewWalker.GetParent(cur);
                if (cur == null || Automation.Compare(cur, window) || Automation.Compare(cur, AutomationElement.RootElement)) return false;
                if (cur.Current.ControlType == ControlType.Document) return true;
            }
            return false;
        }

        public bool WindowExists(IntPtr handle) { return handle != IntPtr.Zero && IsWindow(handle) && IsWindowVisible(handle); }

        public void AllowForeground() { Native.AllowSetForegroundWindow(-1); }

        public bool SelectTab(HubRow row)
        {
            var el = row == null ? null : row.Element as AutomationElement;
            if (el == null) return false;
            try
            {
                object pat;
                if (!el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pat)) return false;
                var sel = pat as SelectionItemPattern;
                if (sel == null) return false;
                sel.Select();
                return true;
            }
            catch (Exception) { return false; }
        }

        public void RaiseWindow(IntPtr handle) { AppFocus.Raise(handle); }
    }

    /// <summary>
    /// Reads every open window and browser tab on a single worker thread with a 1.5 s budget, and posts results to the UI thread.
    /// Never polls, never logs titles or names, and drops everything when cleared.
    /// </summary>
    sealed class Hub
    {
        public const int DefaultBudgetMs = 1500;
        internal int GiveUpMs = 3000;          // a reading stuck in a browser that hangs is left alone after this

        static readonly string[] ShellClasses = { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "XamlExplorerHostIslandWindow", "NotifyIconOverflowWindow" };
        static readonly string[] Browsers = { "chrome", "msedge", "brave", "vivaldi", "opera", "firefox" };
        static readonly string[] ChromiumBrowsers = { "chrome", "msedge", "brave", "vivaldi", "opera" };
        static readonly Regex MemorySize = new Regex(@"^\d+(?:[.,]\d+)?\s+(?:KB|MB|GB)$");

        readonly Action<Action> post;
        readonly IHubSource source;
        readonly int ownPid;
        readonly int budgetMs;
        readonly object gate = new object();
        int seq, runningSeq;
        bool reading, wantAgain;
        Stopwatch since;

        public HubRow[] Rows { get; private set; }
        public event Action Changed;
        internal bool Busy { get { lock (gate) return reading; } }

        public Hub(Action<Action> post) : this(post, new RealHubSource(), Process.GetCurrentProcess().Id, DefaultBudgetMs) { }

        public Hub(Action<Action> post, IHubSource source, int ownPid, int budgetMs)
        {
            this.post = post;
            this.source = source;
            this.ownPid = ownPid;
            this.budgetMs = budgetMs;
            Rows = new HubRow[0];
        }

        public static bool IsBrowser(string program)
        {
            return !string.IsNullOrEmpty(program) && Array.IndexOf(Browsers, program.ToLowerInvariant()) >= 0;
        }

        public static bool IsChromium(string program)
        {
            return !string.IsNullOrEmpty(program) && Array.IndexOf(ChromiumBrowsers, program.ToLowerInvariant()) >= 0;
        }

        /// <summary>The browser's own tabs: "Tab" in Chrome, "EdgeTab" in Edge, "TabViewGx" in Opera GX.</summary>
        public static bool IsTabClass(string name) { return name != null && name.IndexOf("Tab", StringComparison.Ordinal) >= 0; }

        /// <summary>Browser windows whose tabs should be read; web apps (_crx_) stay plain window rows.</summary>
        public static bool IsTabBrowser(TopWindow w)
        {
            return w != null && IsBrowser(w.Program) && !AppFocus.IsWebApp(w.AppId);
        }

        /// <summary>Cuts Chrome's trailing " - &lt;words&gt; - &lt;number&gt; &lt;KB|MB|GB&gt;" memory usage suffix in any language.</summary>
        public static string CleanTitle(string name)
        {
            string s = (name ?? "").Trim();
            int last = s.LastIndexOf(" - ", StringComparison.Ordinal);
            if (last <= 0) return s;
            string tail = s.Substring(last + 3).Trim();
            if (!MemorySize.IsMatch(tail)) return s;
            int prev = s.LastIndexOf(" - ", last - 1, StringComparison.Ordinal);
            if (prev <= 0) return s;
            string mid = s.Substring(prev + 3, last - (prev + 3)).Trim();
            if (mid.Length == 0 || !HasLetter(mid) || HasDigit(mid)) return s;
            return s.Substring(0, prev).TrimEnd();
        }

        static bool HasLetter(string s) { foreach (char c in s) if (char.IsLetter(c)) return true; return false; }
        static bool HasDigit(string s) { foreach (char c in s) if (char.IsDigit(c)) return true; return false; }

        /// <summary>Leaves out our own process, the shell desktop and blank titles.</summary>
        public static List<TopWindow> FilterWindows(IList<TopWindow> windows, int ownPid)
        {
            var list = new List<TopWindow>();
            if (windows == null) return list;
            foreach (var w in windows)
            {
                if (w == null || w.Handle == IntPtr.Zero) continue;
                if (ownPid > 0 && w.Pid == ownPid) continue;
                if (!string.IsNullOrEmpty(w.ClassName) && Array.IndexOf(ShellClasses, w.ClassName) >= 0) continue;
                if ((w.Title ?? "").Trim().Length == 0) continue;
                list.Add(w);
            }
            return list;
        }

        /// <summary>Plain windows front to back, then browser tabs below them; a browser with at least one tab is shown by its tabs only.</summary>
        public static HubRow[] BuildRows(IList<TopWindow> windows, IDictionary<IntPtr, List<HubTab>> tabsByWindow)
        {
            var rows = new List<HubRow>();
            var tabRows = new List<HubRow>();
            if (windows != null)
                foreach (var w in windows)
                {
                    List<HubTab> tabs;
                    int before = tabRows.Count;
                    if (tabsByWindow != null && tabsByWindow.TryGetValue(w.Handle, out tabs) && tabs != null)
                        foreach (var t in tabs)
                        {
                            if (t == null) continue;
                            string name = CleanTitle(t.Title);
                            if (name.Length > 0) tabRows.Add(new HubRow { Handle = w.Handle, Title = name, Path = w.Path ?? "", IsTab = true, Element = t.Element });
                        }
                    if (tabRows.Count == before)
                        rows.Add(new HubRow { Handle = w.Handle, Title = (w.Title ?? "").Trim(), Path = w.Path ?? "", AppId = w.AppId ?? "", IsTab = false });
                }
            rows.AddRange(tabRows);
            return rows.ToArray();
        }

        /// <summary>Starts reading windows and browser tabs on one worker thread. Does nothing if a reading is already running for this open view.</summary>
        public void Refresh()
        {
            int mine;
            lock (gate)
            {
                if (reading && since.ElapsedMilliseconds < GiveUpMs)
                {
                    if (runningSeq != seq) wantAgain = true;
                    return;
                }
                reading = true;
                wantAgain = false;
                mine = ++seq;
                runningSeq = mine;
                since = Stopwatch.StartNew();
            }
            var th = new Thread(() => Run(mine)) { IsBackground = true, Name = "Hub" };
            th.Start();
        }

        /// <summary>Drops all stored titles, names and elements and ignores any in-flight reading.</summary>
        public void Clear()
        {
            lock (gate) { seq++; wantAgain = false; }
            Rows = new HubRow[0];
        }

        /// <summary>Developer tool and tests: sets made-up rows without touching windows or browsers.</summary>
        public void SetFake(HubRow[] list)
        {
            lock (gate) { seq++; wantAgain = false; }
            Rows = list ?? new HubRow[0];
        }

        /// <summary>Brings the clicked window or browser tab to the front. On a vanished target, reloads the list and reports false.</summary>
        public void Activate(HubRow row, Action<bool> done)
        {
            if (row == null || row.Handle == IntPtr.Zero) { if (done != null) done(false); return; }
            if (!row.IsTab)
            {
                if (!SafeWindowExists(row.Handle))
                {
                    Refresh();
                    if (done != null) done(false);
                    return;
                }
                SafeRaise(row.Handle);
                if (done != null) done(true);
                return;
            }
            // Only the click itself may pass the right to come to the front on to the browser
            try { source.AllowForeground(); } catch (Exception) { }
            int mine;
            lock (gate) mine = seq;
            var th = new Thread(() =>
            {
                bool ok = false;
                try
                {
                    if (SafeWindowExists(row.Handle) && source.SelectTab(row) && SafeWindowExists(row.Handle))
                    {
                        source.RaiseWindow(row.Handle);
                        ok = true;
                    }
                }
                catch (Exception) { ok = false; }
                post(delegate
                {
                    if (!ok && IsCurrent(mine)) Refresh();
                    if (done != null) done(ok);
                });
            }) { IsBackground = true, Name = "HubClick" };
            th.Start();
        }

        void Run(int mine)
        {
            while (true)
            {
                try { ReadOnce(mine); }
                catch (Exception) { }
                lock (gate)
                {
                    if (runningSeq != mine) return;     // given up on: another reading has taken over
                    if (wantAgain)
                    {
                        wantAgain = false;
                        mine = ++seq;
                        runningSeq = mine;
                        since = Stopwatch.StartNew();
                        continue;
                    }
                    reading = false;
                    runningSeq = 0;
                    return;
                }
            }
        }

        void ReadOnce(int mine)
        {
            var sw = Stopwatch.StartNew();
            var filtered = FilterWindows(SafeWindows(), ownPid);
            if (!IsCurrent(mine)) return;
            Post(mine, BuildRows(filtered, null));

            var tabsByWindow = new Dictionary<IntPtr, List<HubTab>>();
            foreach (var w in filtered)
            {
                if (!IsCurrent(mine) || sw.ElapsedMilliseconds >= budgetMs) break;
                if (!IsTabBrowser(w)) continue;
                var tabs = SafeTabs(w, () => !IsCurrent(mine) || sw.ElapsedMilliseconds >= budgetMs);
                if (!IsCurrent(mine) || sw.ElapsedMilliseconds >= budgetMs) break;
                if (tabs != null && tabs.Count > 0)
                {
                    tabsByWindow[w.Handle] = tabs;
                    Post(mine, BuildRows(filtered, tabsByWindow));
                }
            }
        }

        bool IsCurrent(int mine) { lock (gate) return mine == seq; }

        void Post(int mine, HubRow[] list)
        {
            post(delegate
            {
                if (!IsCurrent(mine)) return;
                Rows = list;
                var h = Changed;
                if (h != null) h();
            });
        }

        List<TopWindow> SafeWindows()
        {
            try { return source.Windows() ?? new List<TopWindow>(); }
            catch (Exception) { return new List<TopWindow>(); }
        }

        List<HubTab> SafeTabs(TopWindow w, Func<bool> stop)
        {
            try { return source.TabsOf(w, stop) ?? new List<HubTab>(); }
            catch (Exception) { return new List<HubTab>(); }
        }

        bool SafeWindowExists(IntPtr h)
        {
            try { return source.WindowExists(h); }
            catch (Exception) { return false; }
        }

        void SafeRaise(IntPtr h)
        {
            try { source.RaiseWindow(h); }
            catch (Exception) { }
        }
    }
}
