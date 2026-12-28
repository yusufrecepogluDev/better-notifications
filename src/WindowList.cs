using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace BetterNotifications
{
    sealed class TopWindow { public IntPtr Handle; public int Pid; public string Title = "", Program = "", Path = "", AppId = "", ClassName = ""; }

    sealed class ShareWindow
    {
        public int Pid;
        public string Title = "", Path = "";
        public int Count = 1;               // windows of this program: Discord may pick any of them
        public DateTime Started;            // of the process, so a pid that was reused by another program is noticed
        public string Program { get { return Path.Length == 0 ? "" : System.IO.Path.GetFileNameWithoutExtension(Path); } }
    }

    /// <summary>The program windows that are open, for picking what to share on Discord.</summary>
    static class WindowList
    {
        delegate bool EnumProc(IntPtr h, IntPtr p);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr p);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, int cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int max);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out int value, int size);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
        [DllImport("shell32.dll")] static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, [In] ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct PROPERTYKEY { public Guid Fmtid; public uint Pid; }

        [StructLayout(LayoutKind.Sequential)]
        struct PROPVARIANT { public ushort Vt, R1, R2, R3; public IntPtr Ptr, Ptr2; }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
            [PreserveSig] int GetValue([In] ref PROPERTYKEY key, out PROPVARIANT value);
        }

        static readonly Guid PropertyStoreId = new Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99");
        static readonly PROPERTYKEY AppUserModelId = new PROPERTYKEY { Fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Pid = 5 };

        static readonly string[] Skip = { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "ApplicationFrameWindow", "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "NotifyIconOverflowWindow" };

        /// <summary>One window per program, front to back.</summary>
        public static List<ShareWindow> Open(int max)
        {
            var list = new List<ShareWindow>();
            var seen = new Dictionary<uint, ShareWindow>();
            uint mine = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            EnumWindows(delegate(IntPtr h, IntPtr p)
            {
                const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, GW_OWNER = 4, DWMWA_CLOAKED = 14;
                if (!IsWindowVisible(h) || GetWindow(h, GW_OWNER) != IntPtr.Zero || (GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return true;
                int cloaked;
                if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0) return true;
                var title = new StringBuilder(256);
                if (GetWindowText(h, title, 256) == 0) return true;
                var cls = new StringBuilder(64);
                GetClassName(h, cls, 64);
                if (Array.IndexOf(Skip, cls.ToString()) >= 0) return true;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid == mine) return true;
                ShareWindow known;
                if (seen.TryGetValue(pid, out known)) { known.Count++; return true; }
                var w = new ShareWindow { Pid = (int)pid, Title = title.ToString().Trim(), Path = PathOf(pid), Started = StartOf((int)pid) };
                seen[pid] = w;
                list.Add(w);
                return true;
            }, IntPtr.Zero);
            if (list.Count > max) list.RemoveRange(max, list.Count - max);
            return list;
        }

        /// <summary>Every program window, front to back, including minimized ones.</summary>
        public static List<TopWindow> Every()
        {
            var list = new List<TopWindow>();
            EnumWindows(delegate(IntPtr h, IntPtr p)
            {
                const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, GW_OWNER = 4, DWMWA_CLOAKED = 14;
                if (!IsWindowVisible(h) || GetWindow(h, GW_OWNER) != IntPtr.Zero || (GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return true;
                int cloaked;
                if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0) return true;
                var title = new StringBuilder(256);
                if (GetWindowText(h, title, 256) == 0) return true;
                var cls = new StringBuilder(64);
                GetClassName(h, cls, 64);
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                string path = PathOf(pid);
                list.Add(new TopWindow { Handle = h, Pid = (int)pid, Title = title.ToString(), Program = System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant(), Path = path, AppId = AppIdOf(h), ClassName = cls.ToString() });
                return true;
            }, IntPtr.Zero);
            return list;
        }

        static DateTime StartOf(int pid)
        {
            try { using (var p = System.Diagnostics.Process.GetProcessById(pid)) return p.StartTime; } catch (Exception) { return DateTime.MinValue; }
        }

        /// <summary>Just before sharing: is this still the same program, with a window to show?</summary>
        public static bool StillThere(ShareWindow w)
        {
            if (w.Started == DateTime.MinValue || StartOf(w.Pid) != w.Started) return false;
            foreach (var o in Open(500)) if (o.Pid == w.Pid) return true;
            return false;
        }

        /// <summary>The window's own AppUserModelID, if it set one (as a browser's web app does), else "".</summary>
        internal static string AppIdOf(IntPtr h)
        {
            IPropertyStore store = null;
            try
            {
                var iid = PropertyStoreId;
                if (SHGetPropertyStoreForWindow(h, ref iid, out store) != 0 || store == null) return "";
                var key = AppUserModelId;
                PROPVARIANT pv;
                if (store.GetValue(ref key, out pv) != 0) return "";
                try { return (pv.Vt == 31 || pv.Vt == 8) && pv.Ptr != IntPtr.Zero ? (Marshal.PtrToStringUni(pv.Ptr) ?? "") : ""; }
                finally { PropVariantClear(ref pv); }
            }
            catch (Exception) { return ""; }
            finally { if (store != null) try { Marshal.ReleaseComObject(store); } catch (Exception) { } }
        }

        static string PathOf(uint pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return "";
            try
            {
                int size = 1024;
                var sb = new StringBuilder(size);
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : "";
            }
            finally { CloseHandle(h); }
        }

        /// <summary>The program's icon at 16 pixels, or null.</summary>
        public static Bitmap IconOf(string path)
        {
            try
            {
                if (path.Length == 0) return null;
                using (var i = Icon.ExtractAssociatedIcon(path))
                {
                    if (i == null) return null;
                    using (var big = i.ToBitmap()) return new Bitmap(big, 16, 16);
                }
            }
            catch (Exception) { return null; }
        }
    }
}
