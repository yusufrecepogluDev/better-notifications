using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace BetterNotifications
{
    /// <summary>One process for good: Windows gives the number of one that has ended to another, but never with the same start.</summary>
    struct TaskId : IEquatable<TaskId>
    {
        public readonly int Pid;
        public readonly long Start;          // as Windows counts file times
        public TaskId(int pid, long start) { Pid = pid; Start = start; }
        public bool Equals(TaskId o) { return Pid == o.Pid && Start == o.Start; }
        public override bool Equals(object o) { return o is TaskId && Equals((TaskId)o); }
        public override int GetHashCode() { return Pid ^ Start.GetHashCode(); }
    }

    /// <summary>A process as Windows lists it. Cpu is the time it has used so far, in 100 ns.</summary>
    sealed class TaskRaw { public TaskId Id; public int Parent, Session; public string Image = ""; public long Cpu, Memory; }

    /// <summary>One look at the computer. Busy and Total are the times of all processors together since the start, in 100 ns.</summary>
    sealed class TaskReading { public long Busy, Total, MemoryUsed, MemoryTotal; public List<TaskRaw> All = new List<TaskRaw>(); }

    /// <summary>What does not change while a process runs. Path is empty if Windows does not tell.</summary>
    sealed class TaskFacts { public string Path = "", AppId = ""; public bool MayEnd; }

    /// <summary>The processes of this computer. Replaced by a fake in tests, where nothing is ever ended.</summary>
    interface ITaskWorld
    {
        TaskReading Read();
        TaskFacts Facts(TaskRaw p);
        string NameOf(TaskFacts facts, string image);
        Bitmap IconOf(TaskFacts facts);
        /// <summary>Asks the windows of these processes to close, as their own cross does.</summary>
        void AskToClose(TaskId[] ids);
        /// <summary>Ends it at once, after looking again whether it is still the same one and may be ended.</summary>
        /// <returns>false if it was there and could not be ended</returns>
        bool End(TaskId id);
    }

    /// <summary>One app: all of its processes. The same object for as long as the page is open, with new numbers.</summary>
    sealed class TaskApp
    {
        public string Key = "", Name = "", AppId = "";
        public Bitmap Icon;
        /// <summary>Share of all processors, 0..1.</summary>
        public double Cpu;
        public long Memory;
        public TaskId[] Ids = new TaskId[0];
        public bool MayEnd;
        /// <summary>None of its processes runs any more.</summary>
        public bool Gone;
    }

    /// <summary>
    /// What the computer is doing, for the island's page. Looks only while the page is open, on another thread, and never at
    /// two things at once. The page talks to it on the UI thread.
    /// </summary>
    sealed class TaskService
    {
        public static TaskService Current;
        public const int Every = 2000, First = 500, Heaviest = 6;

        /// <summary>One opening of the page. What comes late for an earlier one is dropped.</summary>
        sealed class Session
        {
            public Timer Timer;
            public Dictionary<TaskId, long> Before;                                   // processor time at the last look
            public long Busy, Total;
            public int Failures;
            public Dictionary<TaskId, TaskFacts> Facts = new Dictionary<TaskId, TaskFacts>();
            public readonly Dictionary<string, string> Names = new Dictionary<string, string>();
            public readonly Dictionary<string, Bitmap> Icons = new Dictionary<string, Bitmap>();
        }

        readonly ITaskWorld world;
        readonly Action<Action> post, run;
        readonly bool byHand;                 // tests call Look themselves
        volatile Session session;
        bool troubled;
        const int Patience = 3;               // so many failures in a row are no passing hiccup

        /// <summary>Everything that runs, in no order. Only the heaviest have a name.</summary>
        public List<TaskApp> Apps = new List<TaskApp>();
        /// <summary>Memory is known from the first look on, processor load needs two.</summary>
        public bool Loaded, Ready;
        /// <summary>Windows has not answered several times in a row.</summary>
        public bool Failed;
        public double Busy;
        public long MemoryUsed, MemoryTotal;
        /// <summary>How many looks there have been since the page was opened.</summary>
        public int Looks;
        public event Action Changed;

        public TaskService(Action<Action> post) : this(new WindowsTasks(), post, a => ThreadPool.QueueUserWorkItem(_ => a()), false) { }

        public TaskService(ITaskWorld world, Action<Action> post, Action<Action> run, bool byHand)
        {
            this.world = world; this.post = post; this.run = run; this.byHand = byHand;
        }

        public bool IsOpen { get { return session != null; } }

        public void Open()
        {
            if (session != null) return;
            var s = session = new Session();
            Forget();
            if (byHand) return;
            s.Timer = new Timer(_ => Round(s), null, Timeout.Infinite, Timeout.Infinite);
            s.Timer.Change(0, Timeout.Infinite);          // only now: its first round needs the timer itself
        }

        public void Close()
        {
            var s = session;
            if (s == null) return;
            session = null;
            if (s.Timer != null) s.Timer.Dispose();
            Forget();
        }

        void Forget() { Apps = new List<TaskApp>(); Loaded = Ready = Failed = false; Busy = 0; Looks = 0; }

        /// <summary>The next look is only planned once this one is done.</summary>
        void Round(Session s)
        {
            bool first = s.Before == null;
            Look(s);
            if (session == s) try { s.Timer.Change(first ? First : Every, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }

        internal void Look() { var s = session; if (s != null) Look(s); }

        void Look(Session s)
        {
            if (session != s) return;
            try
            {
                var r = world.Read();
                bool ready = s.Before != null && r.Total > s.Total;
                double busy = ready ? Math.Max(0, Math.Min(1, (r.Busy - s.Busy) / (double)(r.Total - s.Total))) : 0;
                var apps = Group(s, r, ready);
                s.Before = new Dictionary<TaskId, long>();
                foreach (var p in r.All) s.Before[p.Id] = p.Cpu;
                s.Busy = r.Busy; s.Total = r.Total;
                s.Failures = 0;
                post(() => { if (session == s) Take(apps, ready, busy, r); });
            }
            catch (Exception ex)
            {
                if (!troubled) Log.Write("Tasks could not be read: " + ex.GetType().Name);
                troubled = true;
                if (++s.Failures != Patience) return;
                post(() => { if (session != s) return; Loaded = Ready = false; Failed = true; if (Changed != null) Changed(); });
            }
        }

        List<TaskApp> Group(Session s, TaskReading r, bool ready)
        {
            var facts = new Dictionary<TaskId, TaskFacts>();
            var byPid = new Dictionary<int, TaskRaw>();
            foreach (var p in r.All)
            {
                TaskFacts f;
                if (!s.Facts.TryGetValue(p.Id, out f)) f = world.Facts(p) ?? new TaskFacts();
                facts[p.Id] = f;
                byPid[p.Id.Pid] = p;
            }
            s.Facts = facts;
            var groups = new Dictionary<string, TaskApp>();
            var from = new Dictionary<string, TaskRaw>();
            var ids = new Dictionary<string, List<TaskId>>();
            foreach (var p in r.All)
            {
                var owner = Owner(p, byPid);
                string key = KeyOf(facts[owner.Id], owner);
                TaskApp a;
                if (!groups.TryGetValue(key, out a)) { groups[key] = a = new TaskApp { Key = key, MayEnd = true }; from[key] = owner; ids[key] = new List<TaskId>(); }
                long before = 0;
                if (ready) { if (!s.Before.TryGetValue(p.Id, out before)) before = 0; a.Cpu += Math.Max(0, p.Cpu - before) / (double)(r.Total - s.Total); }
                a.Memory += p.Memory;
                a.MayEnd &= facts[p.Id].MayEnd && !IsWebView(owner);          // one that may not go keeps the whole app; a web view on its own may be anybody's
                ids[key].Add(p.Id);
            }
            var all = groups.Values.ToList();
            foreach (var a in all) a.Ids = ids[a.Key].ToArray();
            foreach (var a in Top(all, false).Concat(Top(all, true)).Distinct())
            {
                var f = facts[from[a.Key].Id];
                string name;
                if (!s.Names.TryGetValue(a.Key, out name)) s.Names[a.Key] = name = world.NameOf(f, from[a.Key].Image) ?? "";
                Bitmap icon;
                if (!s.Icons.TryGetValue(a.Key, out icon)) s.Icons[a.Key] = icon = world.IconOf(f);
                a.Name = name; a.Icon = icon; a.AppId = f.AppId;
            }
            return all;
        }

        /// <summary>The heaviest apps, first by what is asked for, then by the other, then by name so that equal ones do not swap.</summary>
        public static List<TaskApp> Top(IEnumerable<TaskApp> apps, bool byMemory)
        {
            var sorted = byMemory ? apps.OrderByDescending(a => a.Memory).ThenByDescending(a => a.Cpu) : apps.OrderByDescending(a => a.Cpu).ThenByDescending(a => a.Memory);
            return sorted.ThenBy(a => a.Key, StringComparer.Ordinal).Take(Heaviest).ToList();
        }

        static string KeyOf(TaskFacts f, TaskRaw p) { return f.Path.Length > 0 ? f.Path.ToLowerInvariant() : "?" + p.Image.ToLowerInvariant(); }

        static bool IsWebView(TaskRaw p) { return p.Image.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase); }

        /// <summary>The web view of Windows runs for the app that started it: its load belongs to that app, and ending "the web view" would hit several.</summary>
        static TaskRaw Owner(TaskRaw p, Dictionary<int, TaskRaw> byPid)
        {
            for (int i = 0; i < 8 && IsWebView(p); i++)
            {
                TaskRaw up;
                if (!byPid.TryGetValue(p.Parent, out up) || up.Id.Start > p.Id.Start || up == p) break;      // its parent has gone, the number is another's now
                p = up;
            }
            return p;
        }

        /// <summary>UI thread.</summary>
        void Take(List<TaskApp> now, bool ready, double busy, TaskReading r)
        {
            var known = Apps.ToDictionary(a => a.Key);
            var next = new List<TaskApp>();
            foreach (var a in now)
            {
                TaskApp old;
                if (!known.TryGetValue(a.Key, out old)) { next.Add(a); continue; }
                old.Cpu = a.Cpu; old.Memory = a.Memory; old.Ids = a.Ids; old.MayEnd = a.MayEnd;
                if (a.Name.Length > 0) { old.Name = a.Name; old.Icon = a.Icon; old.AppId = a.AppId; }
                next.Add(old);
                known.Remove(a.Key);
            }
            foreach (var gone in known.Values) { gone.Gone = true; gone.Ids = new TaskId[0]; gone.Cpu = 0; gone.Memory = 0; }
            Apps = next;
            Loaded = true; Failed = false; Ready = ready; Busy = busy; MemoryUsed = r.MemoryUsed; MemoryTotal = r.MemoryTotal;
            Looks++;
            if (Changed != null) Changed();
        }

        /// <summary>Asks the app's windows to close; it may ask back, about unsaved work for example.</summary>
        public void AskToClose(TaskApp app)
        {
            if (!app.MayEnd || app.Gone) return;
            var ids = app.Ids;
            run(() => Try(() => { world.AskToClose(ids); return true; }));
        }

        /// <summary>Ends those of its processes that were asked to close. What was started since has never been asked about.</summary>
        /// <param name="done">UI thread; false if one of them could not be ended</param>
        public void Force(TaskApp app, TaskId[] asked, Action<bool> done)
        {
            if (!app.MayEnd || app.Gone) return;
            var ids = app.Ids.Intersect(asked).ToArray();
            run(() =>
            {
                bool ok = true;
                foreach (var id in ids) { var one = id; ok &= Try(() => world.End(one)); }
                post(() => done(ok));
            });
        }

        static bool Try(Func<bool> what)
        {
            try { return what(); }
            catch (Exception ex) { Log.Write("An app could not be ended: " + ex.GetType().Name); return false; }
        }
    }

    /// <summary>Which processes the page may offer to end at all. Pure.</summary>
    static class TaskRules
    {
        static readonly string[] Never = { "system", "registry", "idle", "memory compression", "secure system", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost", "fontdrvhost",
            "dwm", "explorer", "sihost", "taskhostw", "ctfmon", "conhost", "dllhost", "runtimebroker", "applicationframehost", "shellhost", "shellexperiencehost", "startmenuexperiencehost", "searchhost",
            "textinputhost", "lockapp", "logonui", "userinit", "audiodg", "spoolsv", "securityhealthservice", "securityhealthsystray", "msmpeng", "nissrv" };

        /// <param name="opened">Windows lets us end it, as it does not for programs that run as administrator</param>
        /// <param name="full">it runs with administrator rights of its own</param>
        public static bool MayEnd(string path, int pid, int session, bool critical, bool opened, bool full, int ownPid, int ownSession, string ownPath, string windows)
        {
            if (!opened || full || critical || path.Length == 0 || pid <= 4 || pid == ownPid || session == 0 || session != ownSession) return false;
            if (path.Equals(ownPath, StringComparison.OrdinalIgnoreCase)) return false;                 // the settings window is this app too
            if (path.StartsWith(windows.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return false;       // all that is part of Windows
            string name = System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            return Array.IndexOf(Never, name) < 0;
        }
    }

    /// <summary>The real computer.</summary>
    sealed class WindowsTasks : ITaskWorld
    {
        const uint Terminate = 1, QueryLimited = 0x1000;
        readonly int ownPid, ownSession;
        readonly string ownPath, windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        int size = 1 << 20;

        public WindowsTasks()
        {
            using (var me = Process.GetCurrentProcess()) { ownPid = me.Id; ownSession = me.SessionId; }
            ownPath = System.Windows.Forms.Application.ExecutablePath;
        }

        public TaskReading Read()
        {
            var r = new TaskReading();
            long idle, kernel, user;
            if (!GetSystemTimes(out idle, out kernel, out user)) throw new System.ComponentModel.Win32Exception();
            r.Total = kernel + user;             // the kernel's time has the idle time in it
            r.Busy = r.Total - idle;
            var m = new MEMORYSTATUSEX { Length = 64 };
            if (GlobalMemoryStatusEx(ref m)) { r.MemoryTotal = (long)m.TotalPhys; r.MemoryUsed = (long)(m.TotalPhys - m.AvailPhys); }
            IntPtr buffer = IntPtr.Zero;
            try
            {
                for (int tries = 0; ; tries++)
                {
                    buffer = Marshal.AllocHGlobal(size);
                    int need, status = NtQuerySystemInformation(5, buffer, size, out need);
                    if (status == 0) break;
                    if (status != unchecked((int)0xC0000004) || tries > 5) throw new InvalidOperationException();
                    Marshal.FreeHGlobal(buffer); buffer = IntPtr.Zero;
                    size = Math.Max(size, need) + (1 << 18);          // more may start meanwhile
                }
                Parse(buffer, r.All);
            }
            finally { if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer); }
            return r;
        }

        /// <summary>The list that Task Manager reads too: one call for all processes, instead of opening hundreds.</summary>
        static unsafe void Parse(IntPtr buffer, List<TaskRaw> list)
        {
            for (byte* p = (byte*)buffer; ; )
            {
                int pid = (int)*(long*)(p + 80);
                if (pid != 0)            // 0 is the time nobody wants
                {
                    int length = *(ushort*)(p + 56);
                    char* name = *(char**)(p + 64);
                    long own = *(long*)(p + 8);
                    list.Add(new TaskRaw
                    {
                        Id = new TaskId(pid, *(long*)(p + 32)), Cpu = *(long*)(p + 40) + *(long*)(p + 48), Parent = (int)*(long*)(p + 88), Session = *(int*)(p + 100),
                        Memory = own > 0 ? own : *(long*)(p + 144), Image = name == null ? "" : new string(name, 0, length / 2)
                    });
                }
                uint next = *(uint*)p;
                if (next == 0) return;
                p += next;
            }
        }

        public TaskFacts Facts(TaskRaw p)
        {
            var f = new TaskFacts();
            using (var h = new Handle(OpenProcess(QueryLimited, false, p.Id.Pid)))
                if (h.Ok && StartOf(h.H) == p.Id.Start)
                {
                    f.Path = PathOf(h.H);
                    f.AppId = PackageOf(h.H);
                    f.MayEnd = Allowed(h.H, f.Path, p.Id.Pid);
                }
            if (f.Path.Length == 0 && p.Session == 0 && p.Image.Length > 0)       // a service: only its picture and name are looked up there
            {
                string guess = System.IO.Path.Combine(windows, "System32", p.Image);
                if (System.IO.File.Exists(guess)) f.Path = guess;
            }
            return f;
        }

        bool Allowed(IntPtr h, string path, int pid)
        {
            bool critical, opened;
            int session;
            if (!IsProcessCritical(h, out critical) || !ProcessIdToSessionId(pid, out session)) return false;
            using (var t = new Handle(OpenProcess(Terminate, false, pid))) opened = t.Ok;
            return TaskRules.MayEnd(path, pid, session, critical, opened, Full(h), ownPid, ownSession, ownPath, windows);
        }

        /// <summary>Started "as administrator". Without User Account Control nothing is, although everything has the rights.</summary>
        static bool Full(IntPtr process)
        {
            IntPtr t;
            if (!OpenProcessToken(process, 8, out t)) return true;
            using (new Handle(t))
            {
                int type, got;
                return !GetTokenInformation(t, 18, out type, 4, out got) || type == 2;
            }
        }

        public string NameOf(TaskFacts f, string image)
        {
            string name = f.AppId.Length > 0 ? AppCatalog.NameOf(f.AppId) : null;
            return FileNames.Clean(string.IsNullOrEmpty(name) ? Described(f.Path, image) : name);
        }

        static readonly char[] Blank = { ' ', '\0', '\t' };

        /// <summary>What a program calls itself, else the name of its file.</summary>
        internal static string Described(string path, string image)
        {
            string s = null;
            try { if (path.Length > 0) s = FileVersionInfo.GetVersionInfo(path).FileDescription; } catch (Exception) { }
            s = (s ?? "").Trim(Blank);
            if (s.Length > 0) return s;
            s = System.IO.Path.GetFileNameWithoutExtension(path.Length > 0 ? path : image);
            return s.Length > 0 ? s : image;
        }

        public Bitmap IconOf(TaskFacts f) { return PictureOf(f.Path); }

        /// <summary>The program's own icon at 32 pixels, or null.</summary>
        internal static Bitmap PictureOf(string path)
        {
            try { if (path.Length > 0) using (var i = Icon.ExtractAssociatedIcon(path)) return i == null ? null : i.ToBitmap(); }
            catch (Exception) { }
            return null;
        }

        /// <summary>Holds on to the process while it is looked at, so that its number cannot pass to another in between.</summary>
        internal bool Same(TaskId id) { using (var h = new Handle(OpenProcess(QueryLimited, false, id.Pid))) return h.Ok && StartOf(h.H) == id.Start && !Over(h.H); }

        public void AskToClose(TaskId[] ids)
        {
            var held = new List<Handle>();
            try
            {
                var pids = new HashSet<int>();
                foreach (var id in ids)
                {
                    var h = new Handle(OpenProcess(QueryLimited, false, id.Pid));
                    held.Add(h);
                    if (h.Ok && StartOf(h.H) == id.Start && Allowed(h.H, PathOf(h.H), id.Pid)) pids.Add(id.Pid);
                }
                var windows = new List<IntPtr>();
                EnumWindows((w, p) => { if (Closable(w, pids)) windows.Add(w); return true; }, IntPtr.Zero);
                foreach (var w in windows) PostMessage(w, 0x10, IntPtr.Zero, IntPtr.Zero);         // WM_CLOSE; posted, so nobody waits for a program that hangs
            }
            finally { foreach (var h in held) h.Dispose(); }
        }

        /// <summary>A window that is not enabled waits for one of its own, such as the question about unsaved work: asked again, some programs close without an answer.</summary>
        internal static bool Takes(bool visible, bool enabled, bool owned, bool tool) { return visible && enabled && !owned && !tool; }

        static bool Closable(IntPtr w, HashSet<int> pids)
        {
            const int GW_OWNER = 4, GWL_EXSTYLE = -20;
            if (!Takes(IsWindowVisible(w), IsWindowEnabled(w), GetWindow(w, GW_OWNER) != IntPtr.Zero, ((long)Native.GetWindowLongPtr(w, GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) != 0)) return false;
            int pid;
            GetWindowThreadProcessId(w, out pid);
            if (pids.Contains(pid)) return true;
            IntPtr inside = InnerWindow(w);         // a Store app: its window sits in a frame of Windows
            if (inside == IntPtr.Zero) return false;
            GetWindowThreadProcessId(inside, out pid);
            return pids.Contains(pid);
        }

        /// <summary>The window of a Store app inside the frame that Windows draws around it, or zero.</summary>
        internal static IntPtr InnerWindow(IntPtr w)
        {
            var cls = new StringBuilder(64);
            GetClassName(w, cls, 64);
            return cls.ToString() == "ApplicationFrameWindow" ? FindWindowEx(w, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null) : IntPtr.Zero;
        }

        public bool End(TaskId id)
        {
            using (var h = new Handle(OpenProcess(QueryLimited | Terminate, false, id.Pid)))
            {
                if (!h.Ok) return !Same(id);
                if (StartOf(h.H) != id.Start || Over(h.H)) return true;       // it has ended by itself; this is another, or what is left of it
                return Allowed(h.H, PathOf(h.H), id.Pid) && (TerminateProcess(h.H, 1) || Over(h.H));
            }
        }

        static bool Over(IntPtr h) { int code; return GetExitCodeProcess(h, out code) && code != 259; }

        static long StartOf(IntPtr h) { long start, end, kernel, user; return GetProcessTimes(h, out start, out end, out kernel, out user) ? start : -1; }

        internal static string PathOf(IntPtr h)
        {
            int n = 1024;
            var sb = new StringBuilder(n);
            return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : "";
        }

        /// <summary>The AppUserModelID of an app from the Store, else "".</summary>
        internal static string PackageOf(IntPtr h)
        {
            int n = 260;
            var sb = new StringBuilder(n);
            return GetApplicationUserModelId(h, ref n, sb) == 0 ? sb.ToString() : "";
        }

        /// <summary>The program behind a window.</summary>
        internal static void ProgramOf(IntPtr window, out string path, out string appId)
        {
            path = appId = "";
            int pid;
            GetWindowThreadProcessId(window, out pid);
            if (pid == 0) return;
            using (var h = new Handle(OpenProcess(QueryLimited, false, pid)))
                if (h.Ok) { path = PathOf(h.H); appId = PackageOf(h.H); }
        }

        sealed class Handle : IDisposable
        {
            public readonly IntPtr H;
            public Handle(IntPtr h) { H = h; }
            public bool Ok { get { return H != IntPtr.Zero; } }
            public void Dispose() { if (Ok) CloseHandle(H); }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended; }

        delegate bool EnumProc(IntPtr h, IntPtr p);
        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int what, IntPtr buffer, int size, out int need);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h, out long start, out long end, out long kernel, out long user);
        [DllImport("kernel32.dll")] static extern bool IsProcessCritical(IntPtr h, out bool critical);
        [DllImport("kernel32.dll")] static extern bool ProcessIdToSessionId(int pid, out int session);
        [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h, int code);
        [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out int code);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetApplicationUserModelId(IntPtr h, ref int size, StringBuilder id);
        [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr h, int access, out IntPtr token);
        [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int what, out int value, int size, out int got);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr p);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    }
}
