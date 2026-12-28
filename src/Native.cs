using System;
using System.Runtime.InteropServices;

namespace BetterNotifications
{
    static class Native
    {
        public const uint WDA_NONE = 0x0;
        public const uint WDA_EXCLUDEFROMCAPTURE = 0x11; // Windows 10 2004+

        public const int WS_EX_TOPMOST = 0x00000008;
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_LAYERED = 0x00080000;
        public const int WS_EX_NOACTIVATE = 0x08000000;

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;

        public const int SW_HIDE = 0;
        public const int SW_SHOWNOACTIVATE = 4;

        public const int ULW_ALPHA = 2;
        public const byte AC_SRC_OVER = 0;
        public const byte AC_SRC_ALPHA = 1;

        public const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; public POINT(int x, int y) { X = x; Y = y; } }

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int CX; public int CY; public SIZE(int cx, int cy) { CX = cx; CY = cy; } }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetWindowDisplayAffinity(IntPtr hWnd, out uint pdwAffinity);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool AllowSetForegroundWindow(int processId);

        [DllImport("gdi32.dll")]
        public static extern bool GdiFlush();

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);

        [StructLayout(LayoutKind.Sequential)]
        struct CURSORINFO { public int Size, Flags; public IntPtr Cursor; public POINT Position; }

        [DllImport("user32.dll")]
        static extern bool GetCursorInfo(ref CURSORINFO info);

        /// <returns>false while a game hides the cursor</returns>
        public static bool VisibleCursor(out System.Drawing.Point at)
        {
            var c = new CURSORINFO { Size = Marshal.SizeOf(typeof(CURSORINFO)) };
            bool ok = GetCursorInfo(ref c);
            at = new System.Drawing.Point(c.Position.X, c.Position.Y);
            return ok && c.Flags == 1 && c.Cursor != IntPtr.Zero;
        }

        public static bool MouseDown { get { return GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0; } }

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

        [DllImport("gdi32.dll")]
        public static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, IntPtr bits, ref BITMAPINFOHEADER bmi, uint usage);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("shell32.dll")]
        public static extern int SHQueryUserNotificationState(out int state);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("shcore.dll")]
        public static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr hSection, uint offset);

        [DllImport("gdi32.dll")]
        public static extern bool BitBlt(IntPtr hdc, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, uint rop);

        public const uint SRCCOPY = 0x00CC0020;

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>Dark title bar (Windows 10 20H1 and later).</summary>
        public static void DarkTitleBar(IntPtr hwnd)
        {
            try
            {
                int on = 1;
                if (DwmSetWindowAttribute(hwnd, 20, ref on, 4) != 0) DwmSetWindowAttribute(hwnd, 19, ref on, 4);
                int corner = 2; // rounded corners (Windows 11)
                DwmSetWindowAttribute(hwnd, 33, ref corner, 4);
            }
            catch { }
        }

        public const uint MONITOR_DEFAULTTOPRIMARY = 1;
        public const uint MONITOR_DEFAULTTONEAREST = 2;

        /// <summary>Is a game running in old exclusive fullscreen? Nothing can be drawn over those.</summary>
        public static bool IsExclusiveFullscreen()
        {
            try
            {
                int state;
                if (SHQueryUserNotificationState(out state) == 0)
                    return state == QUNS_RUNNING_D3D_FULL_SCREEN;
            }
            catch { }
            return false;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hWnd, out RECT r);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder s, int max);

        /// <summary>Does the active window cover its whole monitor (fullscreen or borderless)? The desktop does not count.</summary>
        public static bool IsFullscreenForeground()
        {
            if (IsExclusiveFullscreen()) return true;
            IntPtr h = GetForegroundWindow();
            RECT r;
            if (h == IntPtr.Zero || !GetWindowRect(h, out r)) return false;
            var cls = new System.Text.StringBuilder(64);
            GetClassName(h, cls, 64);
            string c = cls.ToString();
            if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "XamlExplorerHostIslandWindow") return false;
            var b = System.Windows.Forms.Screen.FromHandle(h).Bounds;
            return r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct LASTINPUTINFO { public int Size; public int Time; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO i);

        /// <summary>How long nobody has touched the mouse or the keyboard.</summary>
        public static TimeSpan IdleFor()
        {
            var i = new LASTINPUTINFO { Size = 8 };
            return GetLastInputInfo(ref i) ? TimeSpan.FromMilliseconds(unchecked((uint)(Environment.TickCount - i.Time))) : TimeSpan.Zero;
        }

        /// <summary>The screen for the card and the edge effect: the one with the window in use, or the main one.</summary>
        public static System.Drawing.Rectangle CardScreen(CardScreen choice, out float dpi)
        {
            IntPtr fg = GetForegroundWindow();
            if (choice == BetterNotifications.CardScreen.Main || fg == IntPtr.Zero)
            {
                var main = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                dpi = DpiScale(MonitorFromPoint(new POINT(main.Left + 1, main.Top + 1), MONITOR_DEFAULTTONEAREST));
                return main;
            }
            dpi = DpiScaleForWindow(fg);
            return System.Windows.Forms.Screen.FromHandle(fg).Bounds;
        }

        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

        public static float DpiScaleForWindow(IntPtr hwnd) { return DpiScale(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)); }

        static float DpiScale(IntPtr mon)
        {
            try
            {
                uint dx, dy;
                if (GetDpiForMonitor(mon, 0, out dx, out dy) == 0 && dx > 0)
                    return dx / 96f;
            }
            catch { }
            return 1f;
        }
    }
}
