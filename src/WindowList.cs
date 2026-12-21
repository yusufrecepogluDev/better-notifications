using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace BetterNotifications
{
    sealed class ShareWindow
    {
        public int Pid;
        public string Title = "", Path = "";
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

        static readonly string[] Skip = { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "ApplicationFrameWindow", "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "NotifyIconOverflowWindow" };

        /// <summary>One window per program, front to back.</summary>
        public static List<ShareWindow> Open(int max)
        {
            var list = new List<ShareWindow>();
            var seen = new HashSet<uint>();
            uint mine = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            EnumWindows(delegate(IntPtr h, IntPtr p)
            {
                if (list.Count >= max) return false;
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
                if (pid == mine || !seen.Add(pid)) return true;
                list.Add(new ShareWindow { Pid = (int)pid, Title = title.ToString().Trim(), Path = PathOf(pid) });
                return true;
            }, IntPtr.Zero);
            return list;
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
                using (var i = Icon.ExtractAssociatedIcon(path)) return i == null ? null : new Bitmap(i.ToBitmap(), 16, 16);
            }
            catch (Exception) { return null; }
        }
    }
}
