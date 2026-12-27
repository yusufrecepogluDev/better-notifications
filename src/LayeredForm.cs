using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>
    /// A window drawn from one picture on top of the game. It lets clicks through unless told
    /// otherwise, never takes focus, and can be
    /// left out of screen capture (WDA_EXCLUDEFROMCAPTURE), so streams and recordings do not see it.
    /// </summary>
    class LayeredForm : Form
    {
        readonly Timer topmost = new Timer { Interval = 1500 };
        static readonly System.Collections.Generic.List<LayeredForm> shown = new System.Collections.Generic.List<LayeredForm>();      // UI thread only
        bool captureProtected, clickable;

        public bool CaptureProtected { get { return captureProtected; } protected set { captureProtected = value; } }

        public LayeredForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Text = "Better Notifications overlay";
            topmost.Tick += delegate { BringTop(); StillShown(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW
                              | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x84, HTTRANSPARENT = -1, WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
            if (m.Msg == WM_NCHITTEST && !clickable) { m.Result = (IntPtr)HTTRANSPARENT; return; }
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
            base.WndProc(ref m);
        }

        protected override void OnHandleCreated(EventArgs e) { clickable = false; base.OnHandleCreated(e); }      // new windows let clicks through

        protected override void Dispose(bool disposing)
        {
            if (disposing) { topmost.Dispose(); shown.Remove(this); }
            base.Dispose(disposing);
        }

        protected void Protect(bool hide)
        {
            if (!IsHandleCreated) return;
            bool ok = Native.SetWindowDisplayAffinity(Handle, hide ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE);
            uint cur;
            captureProtected = hide && ok && Native.GetWindowDisplayAffinity(Handle, out cur) && cur == Native.WDA_EXCLUDEFROMCAPTURE;
        }

        /// <summary>Whether the mouse can reach this window. If not, clicks go to whatever is behind it.</summary>
        protected bool Clickable
        {
            get { return clickable; }
            set
            {
                if (clickable == value || !IsHandleCreated) return;
                clickable = value;
                const int GWL_EXSTYLE = -20;
                long ex = (long)Native.GetWindowLongPtr(Handle, GWL_EXSTYLE);
                Native.SetWindowLongPtr(Handle, GWL_EXSTYLE, (IntPtr)(value ? ex & ~(long)Native.WS_EX_TRANSPARENT : ex | (long)Native.WS_EX_TRANSPARENT));
            }
        }

        protected void ShowNoActivate()
        {
            Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
            BringTop();
            if (!shown.Contains(this)) shown.Add(this);
            topmost.Start();
        }

        protected void HideWindow()
        {
            topmost.Stop();
            shown.Remove(this);
            if (IsHandleCreated) Native.ShowWindow(Handle, Native.SW_HIDE);
        }

        /// <summary>Runs now and then while the window is on screen.</summary>
        protected virtual void StillShown() { }

        /// <summary>
        /// Puts every window of ours that is on screen on top, in the order it has now, and returns the lowest of them,
        /// so that an effect can go right below it. Zero if there is none.
        /// </summary>
        public static IntPtr RaiseShown()
        {
            foreach (var f in shown) f.BringTop();
            return shown.Count > 0 ? shown[0].Handle : IntPtr.Zero;
        }

        void BringTop()
        {
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        }

        protected void Present(Bitmap bmp, int x, int y, byte alpha)
        {
            IntPtr screenDc = Native.GetDC(IntPtr.Zero), memDc = Native.CreateCompatibleDC(screenDc);
            IntPtr hBmp = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                old = Native.SelectObject(memDc, hBmp);
                Present(screenDc, memDc, bmp.Width, bmp.Height, x, y, alpha);
            }
            finally
            {
                if (old != IntPtr.Zero) Native.SelectObject(memDc, old);
                if (hBmp != IntPtr.Zero) Native.DeleteObject(hBmp);
                Native.DeleteDC(memDc);
                Native.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        /// <param name="fromX">where the part that is shown starts in the picture</param>
        protected void Present(IntPtr screenDc, IntPtr from, int w, int h, int x, int y, byte alpha, int fromX = 0, int fromY = 0)
        {
            var size = new Native.SIZE(w, h);
            var src = new Native.POINT(fromX, fromY);
            var dst = new Native.POINT(x, y);
            var blend = new Native.BLENDFUNCTION { BlendOp = Native.AC_SRC_OVER, SourceConstantAlpha = alpha, AlphaFormat = Native.AC_SRC_ALPHA };
            Native.UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, from, ref src, 0, ref blend, Native.ULW_ALPHA);
        }

        protected static void Swap(ref Bitmap field, Bitmap value) { if (field != null) field.Dispose(); field = value; }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
