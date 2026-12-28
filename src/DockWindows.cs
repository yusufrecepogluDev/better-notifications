using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace BetterNotifications
{
    /// <summary>The real windows, programs and icons. What may be slow is done on one worker thread that ends when there is nothing left to do.</summary>
    sealed class DockWorld : IDockWorld
    {
        readonly Action<Action> post;
        readonly Dictionary<IntPtr, TopWindow> known = new Dictionary<IntPtr, TopWindow>();
        readonly Dictionary<string, string> steady = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <param name="post">runs something on the UI thread</param>
        public DockWorld(Action<Action> post) { this.post = post; }

        public long Now { get { return Recent.Ticks(); } }

        public List<TopWindow> Windows()
        {
            var list = WindowList.ForDock(known);
            foreach (var w in list)
            {
                string s;
                if (!steady.TryGetValue(w.Path, out s))
                {
                    if (steady.Count > 200) steady.Clear();
                    steady[w.Path] = s = DockRules.Steady(Long(w.Path), File.Exists);
                }
                w.Path = s;
            }
            return list;
        }

        public IntPtr Front { get { return AppFocus.Front; } }
        public void Raise(IntPtr h) { AppFocus.RaiseWithDialog(h); }
        public void Minimize(IntPtr h) { AppFocus.Minimize(h); }

        [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

        public void Close(TopWindow w)
        {
            uint pid;
            GetWindowThreadProcessId(w.Handle, out pid);
            if (pid != (uint)w.Pid) return;       // gone, and its number belongs to another window now
            Native.AllowSetForegroundWindow(w.Pid);       // for its question about unsaved work
            if (!PostMessage(w.Handle, 0x10 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero)) Log.Write("Dock: a window could not be asked to close: " + Marshal.GetLastWin32Error());
        }

        // ------------------------------------------------------------------ the worker

        readonly Queue<Action> jobs = new Queue<Action>();
        bool working;

        void Later(Action job)
        {
            lock (jobs)
            {
                jobs.Enqueue(job);
                if (working) return;
                working = true;
            }
            var t = new Thread(Work) { IsBackground = true, Name = "Dock" };
            t.SetApartmentState(ApartmentState.STA);       // the shell wants it
            t.Start();
        }

        void Work()
        {
            for (;;)
            {
                Action job;
                lock (jobs)
                {
                    if (jobs.Count == 0) { working = false; return; }
                    job = jobs.Dequeue();
                }
                job();       // each one catches its own errors
            }
        }

        /// <summary>On a thread of its own: what the user has just asked for does not wait for icons, or for a drive that does not answer.</summary>
        static void Now_(Action job)
        {
            var t = new Thread(() => job()) { IsBackground = true, Name = "Dock start" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        // For the tests, which start nothing
        internal Func<DockPin, int, DockInfo> Finder = Find;
        internal DockRunner Runner = Run;
        internal delegate DockStart DockRunner(DockPin what, out DockProc proc);

        // ------------------------------------------------------------------ icon and name

        public void Look(DockPin what, int px, Action<DockInfo> done)
        {
            Later(() =>
            {
                var info = new DockInfo();
                try { info = Finder(what, px); } catch (Exception ex) { Log.Write("Dock: an app could not be looked up: " + ex.GetType().Name); }
                post(() => done(info));
            });
        }

        internal static DockInfo Find(DockPin what, int px)
        {
            var info = new DockInfo();
            string known = Installed(what);
            bool byId = known != null || DockRules.ById(what.AppId, what.Path);
            string file = byId ? "" : RealPath(what.Path);
            info.Gone = byId ? known == null : !File.Exists(file);
            if (px <= 0) return info;
            if (byId) { info.Name = known ?? ""; info.Icon = known == null ? null : AppCatalog.Picture("shell:AppsFolder\\" + what.AppId, px); }
            if (info.Icon == null && file.Length == 0 && what.Path.Length > 0) file = RealPath(what.Path);
            if (info.Icon == null && File.Exists(file)) info.Icon = AppCatalog.Picture(file, px);
            if (info.Name.Length == 0 && file.Length > 0 && File.Exists(file)) info.Name = Title(file);
            return info;
        }

        /// <summary>
        /// The name of the installed app the id belongs to, else null. Preferred to the program of the window, which may be only a part
        /// of the app (Steam's windows belong to a helper). A shortcut with arguments or a folder of its own is started as it is.
        /// </summary>
        static string Installed(DockPin what) { return what.AppId.Length > 0 && what.Args.Length == 0 && what.Dir.Length == 0 ? AppCatalog.NameOf(what.AppId) : null; }

        /// <summary>What the program calls itself, if that is a name and not a sentence.</summary>
        static string Title(string file)
        {
            string d = null;
            try { d = FileVersionInfo.GetVersionInfo(file).FileDescription; } catch (Exception) { }
            d = (d ?? "").Trim();
            return d.Length > 0 && d.Length <= 60 ? d : Path.GetFileNameWithoutExtension(file);
        }

        /// <summary>The program of the newest version, for a path with a star in place of the version. "" if there is none.</summary>
        internal static string RealPath(string path)
        {
            string folder, program;
            if (!DockRules.SplitSteady(path, out folder, out program)) return path;
            string best = "";
            Version newest = null;
            try
            {
                foreach (var d in Directory.GetDirectories(folder, "app-*"))
                {
                    Version v;
                    string f = Path.Combine(d, program);
                    if (!Version.TryParse(Path.GetFileName(d).Substring(4), out v)) v = new Version(0, 0);
                    if ((newest == null || v > newest) && File.Exists(f)) { best = f; newest = v; }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return best;
        }

        // ------------------------------------------------------------------ start

        public void Start(DockPin what, Action<DockStart, DockProc> done)
        {
            Native.AllowSetForegroundWindow(-1);       // the click was ours, so we may pass the right on
            Now_(() =>
            {
                var how = DockStart.Failed;
                DockProc proc = null;
                try { how = Runner(what, out proc); } catch (Exception ex) { Log.Write("Dock: an app could not be started: " + ex.GetType().Name); }
                post(() => done(how, proc));
            });
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO { public int cb; public string a, desktop, title; public int x, y, w, h, cx, cy, fill, flags; public short show, b; public IntPtr c, i, o, e; }
        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_INFORMATION { public IntPtr Process, Thread; public int Pid, Tid; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateProcessW")]
        static extern bool CreateProcess(string app, StringBuilder line, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        static bool Elevated
        {
            get { using (var me = System.Security.Principal.WindowsIdentity.GetCurrent()) return new System.Security.Principal.WindowsPrincipal(me).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator); }
        }

        /// <summary>With the rights the user has: if we run as administrator, the desktop starts it, and it takes no arguments from us.</summary>
        static DockStart Run(DockPin what, out DockProc proc)
        {
            proc = null;
            DockProc other;       // Explorer or an updater, not the app
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            bool installed = Installed(what) != null;
            if (installed || DockRules.ById(what.AppId, what.Path))
            {
                if (!installed) return DockStart.Failed;       // asking for an app that Windows does not know would open a folder window instead
                if (what.AppId.IndexOf('!') > 0) { Opener.StartApp(what.AppId, null); return DockStart.Done; }
                return Did(Launch(explorer, "\"shell:AppsFolder\\" + what.AppId + "\"", "", out other));
            }
            string file = RealPath(what.Path), folder, program;
            if (!File.Exists(file)) return DockStart.Failed;
            if (Elevated) return !Launch(explorer, "\"" + file + "\"", "", out other) ? DockStart.Failed : what.Args.Length > 0 || what.Dir.Length > 0 ? DockStart.WithoutArgs : DockStart.Done;
            return DockRules.SplitSteady(what.Path, out folder, out program) ? Did(Launch(folder + @"\Update.exe", "--processStart \"" + program + "\"", "", out other)) : Did(Launch(file, what.Args, what.Dir, out proc));
        }

        static DockStart Did(bool ok) { return ok ? DockStart.Done : DockStart.Failed; }

        /// <summary>The folder to start a program in; its own if the one of the shortcut is not there any more.</summary>
        internal static string Folder(string file, string dir)
        {
            dir = Environment.ExpandEnvironmentVariables(dir ?? "");
            return dir.Length > 0 && Directory.Exists(dir) ? dir : Path.GetDirectoryName(file);
        }

        [StructLayout(LayoutKind.Sequential)] struct PROCESS_BASIC_INFORMATION { public IntPtr Exit, Peb, Affinity, Priority, Pid, Parent; }
        [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int what, ref PROCESS_BASIC_INFORMATION info, int size, out int need);
        [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int what, IntPtr info, int size, out int need);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out int code);
        [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h, out long start, out long end, out long kernel, out long user);

        public DockProc Process(int pid)
        {
            const uint AskLittle = 0x1000;
            const int Running = 259;
            IntPtr h = OpenProcess(AskLittle, false, pid);
            if (h == IntPtr.Zero) return null;
            int code;
            try { return GetExitCodeProcess(h, out code) && code == Running ? About(h, pid) : null; }
            finally { CloseHandle(h); }
        }

        static DockProc About(IntPtr h, int pid)
        {
            long start, end, kernel, user;
            if (!GetProcessTimes(h, out start, out end, out kernel, out user)) return null;
            var p = new DockProc { Pid = pid, Since = start };
            int need;
            var basic = new PROCESS_BASIC_INFORMATION();
            if (NtQueryInformationProcess(h, 0, ref basic, Marshal.SizeOf(basic), out need) == 0) p.Parent = (int)(long)basic.Parent;
            const int CommandLine = 60;       // a UNICODE_STRING and its text behind it
            NtQueryInformationProcess(h, CommandLine, IntPtr.Zero, 0, out need);
            if (need <= 0 || need > 1 << 17) return p;
            IntPtr at = Marshal.AllocHGlobal(need);
            try
            {
                if (NtQueryInformationProcess(h, CommandLine, at, need, out need) == 0)
                    p.Args = DockRules.ArgsOf(Marshal.PtrToStringUni(Marshal.ReadIntPtr(at, IntPtr.Size), (ushort)Marshal.ReadInt16(at) / 2));
            }
            finally { Marshal.FreeHGlobal(at); }
            return p;
        }

        /// <param name="proc">what was started, null if Windows does not say</param>
        internal static bool Launch(string file, string args, string start, out DockProc proc)
        {
            proc = null;
            // We run below normal, see Program.GameFirst. A program started the easy way would inherit that, a game too.
            const uint Normal = 0x20;
            const int NeedsElevation = 740;
            string dir = Folder(file, start);
            var si = new STARTUPINFO();
            si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            PROCESS_INFORMATION pi;
            if (CreateProcess(file, new StringBuilder("\"" + file + "\"" + (args.Length > 0 ? " " + args : "")), IntPtr.Zero, IntPtr.Zero, false, Normal, IntPtr.Zero, dir, ref si, out pi))
            {
                proc = About(pi.Process, pi.Pid);       // before the handle goes: until then the number is its own
                CloseHandle(pi.Thread); CloseHandle(pi.Process);
                return true;
            }
            int error = Marshal.GetLastWin32Error();
            if (error != NeedsElevation) { Log.Write("Dock: an app could not be started: " + error); return false; }
            using (var p = System.Diagnostics.Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true, WorkingDirectory = dir }))      // Windows asks the user first
                try { if (p != null) proc = About(p.Handle, p.Id); } catch (Exception) { }       // it runs, only its windows are not known as the pin's
            return true;
        }

        // ------------------------------------------------------------------ shortcuts

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLink
        {
            [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr find, int flags);
            [PreserveSig] int GetIDList(out IntPtr list);
            void SetIDList(); void GetDescription(); void SetDescription();
            [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
            void SetWorkingDirectory();
            [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
        }

        /// <summary>What a shortcut leads to that has no file: the apps of the Start menu, from the Store or not.</summary>
        [ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem2
        {
            void BindToHandler(); void GetParent();
            [PreserveSig] int GetDisplayName(uint how, out IntPtr name);
            void GetAttributes(); void Compare();
            void GetPropertyStore(); void GetPropertyStoreWithCreateObject(); void GetPropertyStoreForKeys(); void GetPropertyDescriptionList(); void Update(); void GetProperty(); void GetCLSID(); void GetFileTime(); void GetInt32();
            [PreserveSig] int GetString([In] ref PropertyKey key, out IntPtr text);
        }
        [StructLayout(LayoutKind.Sequential, Pack = 4)] struct PropertyKey { public Guid Format; public int Id; }
        [DllImport("shell32.dll")] static extern int SHCreateItemFromIDList(IntPtr list, [In] ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object item);

        static string Taken(int result, IntPtr text)
        {
            if (result != 0 || text == IntPtr.Zero) return "";
            string s = Marshal.PtrToStringUni(text);
            Marshal.FreeCoTaskMem(text);
            return s ?? "";
        }

        static DockPin FromApps(IShellLink link, string name)
        {
            IntPtr list;
            if (link.GetIDList(out list) != 0 || list == IntPtr.Zero) return null;
            object o = null;
            try
            {
                var iid = typeof(IShellItem2).GUID;
                if (SHCreateItemFromIDList(list, ref iid, out o) != 0) return null;
                var item = (IShellItem2)o;
                IntPtr text;
                string id = Taken(item.GetDisplayName(0x80028000, out text), text);       // for these it is the app's id, for others a path or an address
                if (id.Length == 0 || id.StartsWith("::", StringComparison.Ordinal) || AppCatalog.NameOf(id) == null) return null;
                // An ordinary program behind it: its windows are told by its path
                var key = new PropertyKey { Format = new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), Id = 2 };
                string target = Taken(item.GetString(ref key, out text), text);
                key = new PropertyKey { Format = new Guid("436F2667-14E2-4FEB-B30A-146C53B5B674"), Id = 100 };
                string args = Taken(item.GetString(ref key, out text), text);
                return DockRules.FromTarget(Long(target), args, id, name, File.Exists) ?? new DockPin { AppId = id, Name = name };
            }
            finally { if (o != null) Marshal.ReleaseComObject(o); Marshal.FreeCoTaskMem(list); }
        }

        public void Read(string[] files, Action<List<DockPin>> done)
        {
            Now_(() =>
            {
                var found = new List<DockPin>();
                foreach (var f in files)
                    try { found.Add(ReadOne(f)); }
                    catch (Exception ex) { found.Add(null); Log.Write("Dock: a shortcut could not be read: " + ex.GetType().Name); }
                post(() => done(found));
            });
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetLongPathName(string path, StringBuilder to, int size);

        /// <summary>Without the short names of old (RUNNER~1), or one program would be two.</summary>
        internal static string Long(string path)
        {
            if ((path ?? "").IndexOf('~') < 0) return path;
            var to = new StringBuilder(1024);
            int n = GetLongPathName(path, to, to.Capacity);
            return n > 0 && n < to.Capacity ? to.ToString() : path;
        }

        /// <summary>What is pinned is what the shortcut leads to, so the shortcut itself may go.</summary>
        internal static DockPin ReadOne(string file)
        {
            if (!DockRules.CanPin(file) || !File.Exists(file)) return null;
            if (!file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return DockRules.FromTarget(Long(file), "", "", Title(file), File.Exists);
            object o = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046")));
            try
            {
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)o).Load(file, 0);
                var link = (IShellLink)o;
                StringBuilder path = new StringBuilder(1024), args = new StringBuilder(4096), dir = new StringBuilder(1024);
                link.GetPath(path, path.Capacity, IntPtr.Zero, 0);
                link.GetArguments(args, args.Capacity);
                link.GetWorkingDirectory(dir, dir.Capacity);
                string name = Path.GetFileNameWithoutExtension(file);
                return DockRules.FromTarget(Long(path.ToString()), args.ToString(), WindowList.AppIdIn(o), name, File.Exists, Long(dir.ToString())) ?? (path.Length == 0 ? FromApps(link, name) : null);
            }
            finally { Marshal.ReleaseComObject(o); }
        }
    }

    /// <summary>
    /// Tells when windows come, go or change places, gathered for a moment, so that a burst counts once. No polling. Without the dock
    /// there is none of this.
    /// </summary>
    sealed class DockWatch : IDisposable
    {
        delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint what);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Native.RECT r);

        public const int GatherMs = 100, AgainMs = 1000;
        const uint Foreground = 3, Destroy = 0x8001, Show = 0x8002, Hide = 0x8003, Location = 0x800B, Cloaked = 0x8017, Uncloaked = 0x8018;

        internal static int Hooks;       // in all, for the tests

        readonly System.Windows.Forms.Timer gather = new System.Windows.Forms.Timer { Interval = GatherMs }, again = new System.Windows.Forms.Timer { Interval = AgainMs };
        readonly List<IntPtr> hooks = new List<IntPtr>();
        readonly WinEventProc proc;       // held, or it is collected while Windows still calls it
        readonly Func<IntPtr, bool> ours;
        IntPtr front, bar, taskbar;

        /// <summary>Another window came to the front. At once: a game must not wait.</summary>
        public event Action Fronted;
        /// <summary>Something else changed.</summary>
        public event Action Moved;

        /// <param name="ours">whether a window is one that the dock shows; one that is gone cannot be asked any more</param>
        public DockWatch(Func<IntPtr, bool> ours)
        {
            this.ours = ours;
            proc = On;
            Hook(Foreground, Foreground, 0, 0);
            Hook(Destroy, Hide, 0, 0);
            Hook(Cloaked, Uncloaked, 0, 0);
            FollowFront();
            gather.Tick += delegate { gather.Stop(); if (Moved != null) Moved(); };
            again.Tick += delegate { again.Stop(); if (Moved != null) Moved(); };       // a window that got its title late, a game that took its time
        }

        IntPtr Hook(uint from, uint to, uint pid, uint thread)
        {
            const uint SkipOwnProcess = 2;
            IntPtr h = SetWinEventHook(from, to, IntPtr.Zero, proc, pid, thread, SkipOwnProcess);
            if (h != IntPtr.Zero) { hooks.Add(h); Hooks++; }
            return h;
        }

        void Unhook(ref IntPtr h)
        {
            if (h != IntPtr.Zero && hooks.Remove(h)) { UnhookWinEvent(h); Hooks--; }
            h = IntPtr.Zero;
        }

        /// <summary>Moves are listened to only from the window in front, which may fill the screen (F11), and from a taskbar that comes and goes.</summary>
        void FollowFront()
        {
            Unhook(ref front);
            uint pid;
            IntPtr h = Native.GetForegroundWindow();
            uint thread = h == IntPtr.Zero ? 0 : GetWindowThreadProcessId(h, out pid);
            if (thread == 0) return;
            GetWindowThreadProcessId(h, out pid);
            front = Hook(Location, Location, pid, thread);
        }

        /// <param name="on">the taskbar keeps no room of its own, so it may slide out where the dock is</param>
        public void FollowTaskbar(bool on)
        {
            Unhook(ref bar);
            taskbar = on ? FindWindow("Shell_TrayWnd", null) : IntPtr.Zero;
            if (taskbar == IntPtr.Zero) return;
            uint pid, thread = GetWindowThreadProcessId(taskbar, out pid);
            if (thread != 0) bar = Hook(Location, Location, pid, thread);
        }

        /// <summary>Where the taskbar that is followed is now. It is only looked at, never touched.</summary>
        public Rectangle Taskbar
        {
            get
            {
                Native.RECT r;
                return taskbar != IntPtr.Zero && GetWindowRect(taskbar, out r) ? Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom) : Rectangle.Empty;
            }
        }

        void On(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (hooks.Count == 0 || hwnd == IntPtr.Zero || idObject != 0 || idChild != 0) return;
            if (evt == Foreground)
            {
                FollowFront();
                if (Fronted != null) Fronted();
                again.Stop(); again.Start();
            }
            else if (evt == Location) { if (hwnd != taskbar && hwnd != Native.GetForegroundWindow()) return; }
            else if (evt == Show || evt == Uncloaked)
            {
                if (GetAncestor(hwnd, 2) != hwnd || (GetWindowLong(hwnd, -20) & 0x80) != 0) return;       // a part of a window; a tool window: tooltips and menus come all the time
                again.Stop(); again.Start();
            }
            else if (!ours(hwnd)) return;
            if (!gather.Enabled) gather.Start();       // not started afresh by each one: in a steady stream it would never end
        }

        public void Dispose()
        {
            foreach (var h in hooks) { UnhookWinEvent(h); Hooks--; }
            hooks.Clear();
            gather.Dispose(); again.Dispose();
        }
    }
}
