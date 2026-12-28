using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.Devices.Radios;
using Windows.Foundation;

namespace BetterNotifications
{
    // The quick page's parts as Windows has them: documented calls only, none of which needs administrator rights.

    /// <summary>Wi-Fi and Bluetooth, through Windows.Devices.Radios.</summary>
    sealed class WindowsRadios : IQuickRadios
    {
        static T Wait<T>(IAsyncOperation<T> op)
        {
            for (int waited = 0; op.Status == AsyncStatus.Started; waited += 10)
            {
                if (waited >= 10000) { op.Cancel(); throw new TimeoutException(); }
                System.Threading.Thread.Sleep(10);
            }
            if (op.Status != AsyncStatus.Completed) throw op.ErrorCode ?? new Exception("WinRT error");
            return op.GetResults();
        }

        // Windows is only asked for the right when something is to be changed: looking needs none
        readonly RadioRight right = new RadioRight(() => Wait(Radio.RequestAccessAsync()) == RadioAccessStatus.Allowed);

        static List<Radio> Of(IEnumerable<Radio> all, RadioKind kind)
        {
            var list = new List<Radio>();
            foreach (var r in all) if (r.Kind == kind) list.Add(r);
            return list;
        }

        static RadioNow Now(List<Radio> list, bool denied)
        {
            var now = new RadioNow { Present = list.Count > 0, Denied = denied, Disabled = list.Count > 0 };
            foreach (var r in list)
            {
                var state = r.State;
                if (state == RadioState.On) now.On = true;
                if (state != RadioState.Disabled) now.Disabled = false;
            }
            return now;
        }

        public void Read(out RadioNow wifi, out RadioNow bluetooth)
        {
            var all = Wait(Radio.GetRadiosAsync());
            wifi = Now(Of(all, RadioKind.WiFi), right.Refused);
            bluetooth = Now(Of(all, RadioKind.Bluetooth), right.Refused);
        }

        public bool Set(bool wifi, bool on)
        {
            if (!right.Ask()) return false;
            var list = Of(Wait(Radio.GetRadiosAsync()), wifi ? RadioKind.WiFi : RadioKind.Bluetooth);
            bool ok = list.Count > 0;
            foreach (var r in list)
            {
                var answer = Wait(r.SetStateAsync(on ? RadioState.On : RadioState.Off));
                if (answer == RadioAccessStatus.DeniedByUser) right.TakenBack();
                ok &= answer == RadioAccessStatus.Allowed;
            }
            return ok;
        }

        public IDisposable Watch(Action changed)
        {
            right.Opened();
            var all = Wait(Radio.GetRadiosAsync());
            var list = Of(all, RadioKind.WiFi);
            list.AddRange(Of(all, RadioKind.Bluetooth));
            TypedEventHandler<Radio, object> heard = (r, o) => changed();
            foreach (var r in list) r.StateChanged += heard;
            return new Unwatch(() => { foreach (var r in list) r.StateChanged -= heard; });
        }
    }

    /// <summary>
    /// The right to switch radios: asked for at the first change and then remembered. A desktop program gets no prompt, only
    /// the answer of the privacy settings. A refusal is forgotten at the next opening, for the user may have been there since.
    /// </summary>
    sealed class RadioRight
    {
        readonly Func<bool> ask;
        bool? answer;
        public RadioRight(Func<bool> ask) { this.ask = ask; }
        public bool Refused { get { return answer == false; } }
        public bool Ask() { if (answer == null) answer = ask(); return answer.Value; }
        public void TakenBack() { answer = false; }
        public void Opened() { if (Refused) answer = null; }
    }

    sealed class Unwatch : IDisposable
    {
        Action undo;
        public Unwatch(Action undo) { this.undo = undo; }
        public void Dispose() { var u = undo; undo = null; if (u != null) u(); }
    }

    /// <summary>Dark or light for apps and for Windows itself: the values the Settings app writes, and its broadcast.</summary>
    sealed class WindowsTheme : IQuickTheme
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SendMessageTimeout(IntPtr window, int message, IntPtr w, string l, int flags, int ms, out IntPtr result);

        public ThemeNow Read()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(Key))
                return new ThemeNow { Present = true, AppsDark = IsDark(k, "AppsUseLightTheme"), WindowsDark = IsDark(k, "SystemUsesLightTheme") };
        }

        static bool IsDark(RegistryKey k, string name) { var v = k == null ? null : k.GetValue(name); return v is int && (int)v == 0; }

        public bool Set(bool dark)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(Key))
            {
                k.SetValue("AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
                k.SetValue("SystemUsesLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
            }
            IntPtr result;
            // To every window; one that hangs is passed over
            SendMessageTimeout(new IntPtr(0xFFFF), 0x1A, IntPtr.Zero, "ImmersiveColorSet", 2, 200, out result);
            return true;
        }

        public IDisposable Watch(Action changed)
        {
            UserPreferenceChangedEventHandler heard = (s, e) => { if (e.Category == UserPreferenceCategory.General) changed(); };
            SystemEvents.UserPreferenceChanged += heard;
            return new Unwatch(() => SystemEvents.UserPreferenceChanged -= heard);
        }
    }

    /// <summary>Screens built into the computer, through WMI. A class of its own, so System.Management is only loaded when used.</summary>
    sealed class BuiltInScreens : IQuickScreens
    {
        public ScreenNow[] Read()
        {
            var list = new List<ScreenNow>();
            using (var q = new System.Management.ManagementObjectSearcher("root\\wmi", "SELECT InstanceName, CurrentBrightness, Level, Levels FROM WmiMonitorBrightness WHERE Active=TRUE"))
                try
                {
                    using (var all = q.Get())
                        foreach (System.Management.ManagementObject o in all)
                            using (o) list.Add(new ScreenNow { Id = Convert.ToString(o["InstanceName"]), Level = Convert.ToInt32(o["CurrentBrightness"]), Step = StepOf(o["Level"] as byte[], Convert.ToInt32(o["Levels"])) });
                }
                catch (System.Management.ManagementException ex) { if (ex.ErrorCode != System.Management.ManagementStatus.NotSupported) throw; }       // no such screen
            return list.ToArray();
        }

        /// <summary>The widest gap between two levels the screen knows; the list may be longer than what is used of it.</summary>
        internal static int StepOf(byte[] levels, int used)
        {
            if (levels == null) return 0;
            var known = new List<byte>(levels);
            if (used > 0 && used < known.Count) known.RemoveRange(used, known.Count - used);
            known.Sort();
            int step = 0;
            for (int i = 1; i < known.Count; i++) step = Math.Max(step, known[i] - known[i - 1]);
            return step;
        }

        public bool Set(string id, int percent)
        {
            using (var q = new System.Management.ManagementObjectSearcher("root\\wmi", "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE"))
            using (var all = q.Get())
                foreach (System.Management.ManagementObject o in all)
                    using (o)
                        if (Convert.ToString(o["InstanceName"]) == id) { o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)percent }); return true; }
            return false;
        }

        public IDisposable Watch(Action<string, int> heard) { return StatusWatch.BrightnessEvents.Open(heard); }
    }

    /// <summary>Screens on a cable that answer DDC/CI, through dxva2. Each call may take long or fail.</summary>
    sealed class OuterScreens : IQuickScreens
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Physical
        {
            public IntPtr Handle;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MonitorInfo
        {
            public int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        }

        delegate bool MonitorProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc each, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
        [DllImport("dxva2.dll", CharSet = CharSet.Unicode)] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] Physical[] monitors);
        [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint count, Physical[] monitors);
        [DllImport("dxva2.dll")] static extern bool GetMonitorBrightness(IntPtr monitor, out uint min, out uint now, out uint max);
        [DllImport("dxva2.dll")] static extern bool SetMonitorBrightness(IntPtr monitor, uint value);

        /// <summary>
        /// Every screen on a cable, by Windows' name of its connection and its place there, not by its number among those that
        /// answer: one that stays silent once would hand its number to the next. each returns false to stop.
        /// </summary>
        static void ForEach(Func<string, IntPtr, bool> each)
        {
            var monitors = new List<IntPtr>();
            MonitorProc add = (m, dc, r, d) => { monitors.Add(m); return true; };
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, add, IntPtr.Zero);
            foreach (var m in monitors)
            {
                var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
                uint count;
                if (!GetMonitorInfo(m, ref info) || !GetNumberOfPhysicalMonitorsFromHMONITOR(m, out count) || count == 0) continue;
                var list = new Physical[count];
                if (!GetPhysicalMonitorsFromHMONITOR(m, count, list)) continue;
                try
                {
                    for (int i = 0; i < list.Length; i++) if (!each(info.Device + "|" + i + "|" + list[i].Description, list[i].Handle)) return;
                }
                finally { DestroyPhysicalMonitors(count, list); }
            }
        }

        public ScreenNow[] Read()
        {
            var found = new List<ScreenNow>();
            ForEach((id, handle) =>
            {
                uint min, now, max;
                if (GetMonitorBrightness(handle, out min, out now, out max) && max > min)
                    found.Add(new ScreenNow { Id = id, Level = (int)Math.Round((Math.Max(min, now) - min) * 100.0 / (max - min)), Step = (int)Math.Ceiling(100.0 / (max - min)) });
                return true;
            });
            return found.ToArray();
        }

        public bool Set(string id, int percent)
        {
            bool ok = false;
            ForEach((which, handle) =>
            {
                if (which != id) return true;
                uint min, now, max;
                ok = GetMonitorBrightness(handle, out min, out now, out max) && max > min && SetMonitorBrightness(handle, min + (uint)Math.Round((max - min) * percent / 100.0));
                return false;
            });
            return ok;
        }

        public IDisposable Watch(Action<string, int> heard) { return null; }       // DDC/CI has no events
    }

    /// <summary>Lock, sleep, restart and the like. Nothing is forced: programs may object, as from the Start menu.</summary>
    sealed class WindowsSystem : IQuickSystem
    {
        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint state);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("user32.dll")] static extern bool LockWorkStation();
        [DllImport("user32.dll", SetLastError = true)] static extern bool ExitWindowsEx(uint flags, uint reason);
        [DllImport("powrprof.dll")] [return: MarshalAs(UnmanagedType.U1)] static extern bool GetPwrCapabilities([Out] byte[] capabilities);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool LookupPrivilegeValue(string system, string name, out long luid);
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct Privilege { public uint Count; public long Luid; public uint Attributes; }
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool none, ref Privilege state, int size, IntPtr was, IntPtr length);

        bool? sleeps;
        /// <summary>
        /// Only where there is a classic sleep state. On "modern standby" computers Windows offers programs no documented way
        /// to sleep, so there is no button.
        /// </summary>
        public bool CanSleep
        {
            get
            {
                if (sleeps == null)
                {
                    var c = new byte[128];
                    // SYSTEM_POWER_CAPABILITIES: SystemS1..S3 at 3..5, AoAc at 20
                    sleeps = GetPwrCapabilities(c) && c[20] == 0 && (c[3] | c[4] | c[5]) != 0;
                }
                return sleeps.Value;
            }
        }

        public bool Awake(bool on)
        {
            const uint Continuous = 0x80000000, System = 1, Display = 2;
            return SetThreadExecutionState(on ? Continuous | System | Display : Continuous) != 0;
        }

        public bool Run(QuickAct act)
        {
            switch (act)
            {
                case QuickAct.Lock: return LockWorkStation();
                case QuickAct.Screenshot: return Open("ms-screenclip:");
                case QuickAct.Tasks: return Open("taskmgr.exe");
                case QuickAct.Sleep: return MayEnd() && System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, false, false);
                case QuickAct.Restart: return MayEnd() && ExitWindowsEx(2, Planned);                 // EWX_REBOOT
                case QuickAct.ShutDown: return MayEnd() && ExitWindowsEx(1 | 8, Planned);            // EWX_SHUTDOWN | EWX_POWEROFF
                default: return false;
            }
        }

        const uint Planned = 0x80000000;       // SHTDN_REASON_FLAG_PLANNED

        /// <summary>Every user may shut down their own computer or put it to sleep, but the right has to be switched on first.</summary>
        static bool MayEnd()
        {
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), 0x28, out token)) return false;
            try
            {
                var p = new Privilege { Count = 1, Attributes = 2 };
                // It also "succeeds" when the right is not there to be switched on; only the error code tells
                return LookupPrivilegeValue(null, "SeShutdownPrivilege", out p.Luid) && AdjustTokenPrivileges(token, false, ref p, 0, IntPtr.Zero, IntPtr.Zero)
                    && Marshal.GetLastWin32Error() == 0;
            }
            finally { CloseHandle(token); }
        }

        public bool Open(string uri)
        {
            try { using (Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })) { } return true; }
            catch (Exception ex) { Log.Write("Could not open a Windows page: " + ex.GetType().Name); return false; }
        }
    }
}
