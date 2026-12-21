using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>The small unread badge. The card decides where it goes, see OverlayForm.MoveBadge.</summary>
    class BadgeForm : LayeredForm
    {
        const float FadeSec = 0.22f;
        Bitmap picture, image;
        string drawn = "", name;
        int count;
        float alpha;
        int lastX, lastY;
        bool dirty;
        bool? asked;
        DateTime last;

        public bool OnScreen { get; private set; }

        /// <summary>The badge was clicked.</summary>
        public event Action Clicked;

        /// <summary>Whether clicks may open anything at all, as the user chose for the card.</summary>
        public bool MayClick;

        public BadgeForm() { Cursor = Cursors.Hand; }

        /// <summary>A click meant for a game must reach it: over a fullscreen window the badge takes clicks only while the cursor is visible.</summary>
        public static bool TakesClicks(bool allowed, bool fullscreen, bool cursorVisible) { return allowed && (!fullscreen || cursorVisible); }

        protected override void StillShown()
        {
            Point at;
            Clickable = TakesClicks(MayClick, Native.IsFullscreenForeground(), Native.VisibleCursor(out at));
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            var h = Clicked;
            if (e.Button == MouseButtons.Left && OnScreen && h != null) h();
        }

        /// <summary>Sets whether screen capture leaves the badge out.</summary>
        /// <returns>true if it is hidden from capture</returns>
        public bool Prepare(bool hide)
        {
            if (!IsHandleCreated) CreateHandle();
            if (asked != hide) { asked = hide; Protect(hide); }
            return CaptureProtected;
        }

        public void SetPicture(Bitmap b) { Swap(ref picture, b); drawn = ""; }

        public void HideNow()
        {
            alpha = 0;
            if (OnScreen) { Clickable = false; HideWindow(); }
            OnScreen = false;
        }

        /// <summary>One animation step.</summary>
        /// <param name="n">unread count; 0 fades the badge out</param>
        /// <param name="who">name to show, or null</param>
        /// <param name="right">right edge, in screen pixels</param>
        /// <returns>true while it is fading</returns>
        public bool Step(int n, string who, float scale, int right, int top)
        {
            var now = DateTime.Now;
            float dt = OnScreen ? Math.Min(0.05f, (float)(now - last).TotalSeconds) : 0.016f;
            last = now;
            float before = alpha;
            alpha = Math.Max(0, Math.Min(1, alpha + (n > 0 ? dt : -dt) / FadeSec));
            if (alpha <= 0) { HideNow(); return false; }
            if (n > 0) { count = n; name = who; }       // keeps its last text while fading out
            string key = count + "\u0001" + name + "\u0001" + scale;
            if (key != drawn) { Swap(ref image, Draw(scale)); drawn = key; dirty = true; }
            int x = right - image.Width, y = top;
            if (dirty || before != alpha || x != lastX || y != lastY)
            {
                Present(image, x, y, (byte)(235 * alpha));
                lastX = x; lastY = y; dirty = false;
            }
            if (!OnScreen) { OnScreen = true; ShowNoActivate(); StillShown(); }
            return n <= 0 || alpha < 1;
        }

        Bitmap Draw(float scale)
        {
            Func<float, int> S = v => (int)Math.Round(v * scale);
            TextRun.Trim();
            string label = name ?? Lang.T("badge.unread");
            using (var f = new Font("Segoe UI Semibold", 13.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                var nameRun = TextRun.Make(label, f, 600, Color.White, S(180), 0);
                string num = count > 99 ? "99+" : count.ToString(CultureInfo.InvariantCulture);
                int H = S(36), numW = Math.Max(S(20), (int)TextRun.Measure(num, f) + S(12));
                int W = (int)(H + S(6) + nameRun.Width + S(10) + numW + S(8));
                var bmp = new Bitmap(W, H, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    using (var p = Round(new RectangleF(0, 0, W, H), H / 2f))
                    using (var br = new SolidBrush(OverlayForm.SolidFill)) g.FillPath(br, p);
                    Avatars.Draw(g, new RectangleF(S(4), S(4), H - S(8), H - S(8)), name != null ? picture : null, label);
                    nameRun.Draw(g, H + S(6), (H - f.Height) / 2f);
                    var nr = new RectangleF(W - numW - S(8), S(8), numW, H - S(16));
                    using (var p = Round(nr, nr.Height / 2))
                    using (var br = new SolidBrush(Color.FromArgb(0xFF, 0xC4, 0x4D))) g.FillPath(br, p);
                    using (var br = new SolidBrush(Color.FromArgb(0x1B, 0x2A, 0x31)))
                    using (var sf = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(num, f, br, nr, sf);
                }
                return bmp;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Swap(ref picture, null); Swap(ref image, null); }
            base.Dispose(disposing);
        }
    }
}
