using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>
    /// The notification card shown over the game. It also moves the unread badge, which lives in a window of its
    /// own: a card in the same corner pushes it down on the way in and lets it back up on the way out.
    /// </summary>
    class OverlayForm : LayeredForm
    {
        enum Mode { Hidden, In, Hold, Out }
        const float InSec = 0.5f, OutSec = 0.65f;

        Settings cfg, baseCfg;        // cfg differs from baseCfg only while a test card is up
        Mode mode = Mode.Hidden;
        readonly Timer anim = new Timer { Interval = 15 };
        Toast toast = new Toast();
        Bitmap avatar, backdrop;
        float tint = -1;       // of the glass, see Glass.Make
        DateTime phaseStart, lastRender;
        Rectangle screen;
        float dpi = 1f, scale = 1f;
        float slide, alpha, slideFrom, alphaFrom;   // where the card is now, and where this phase began
        int cardBottom;
        Rectangle cardRect;
        bool armed;            // the cursor has been off the card since it came up, see CanClick
        DateTime shownAt, hoverStart;

        /// <summary>The card was clicked. It is already on its way out.</summary>
        public event Action<Toast> Clicked;

        readonly BadgeForm badge = new BadgeForm();
        string badgeName = "";
        int pending;
        DateTime sampleUntil;         // a test card brings a sample badge when nothing is unread

        /// <summary>Hiding from capture needs Windows 10 version 2004 (build 19041).</summary>
        public static bool CaptureSupported
        {
            get { return Environment.OSVersion.Version.Major >= 10 && Environment.OSVersion.Version.Build >= 19041; }
        }

        public OverlayForm(Settings s)
        {
            cfg = baseCfg = s;
            anim.Tick += delegate { Frame(); };
            Cursor = Cursors.Hand;
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ApplyCaptureProtection(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { anim.Dispose(); badge.Dispose(); }
            base.Dispose(disposing);
        }

        // ------------------------------------------------------------------ settings and capture protection

        public void Update(Settings s)
        {
            bool testing = !ReferenceEquals(cfg, baseCfg);
            baseCfg = s;
            if (testing && mode != Mode.Hidden) return;   // applied when the test card ends
            cfg = s;
            ApplyCaptureProtection();
            if (mode == Mode.Hidden) scale = dpi * SizeFactor(cfg.Size);    // same screen: the one in front now is our own settings window
            anim.Start();
        }

        void RestoreBase()
        {
            if (ReferenceEquals(cfg, baseCfg)) return;
            cfg = baseCfg;
            ApplyCaptureProtection();
        }

        void ApplyCaptureProtection()
        {
            if (!IsHandleCreated) return;
            Protect(cfg.HideFromCapture);
            if (cfg.HideFromCapture && !CaptureProtected) Log.Write("Hiding from capture is not available; names will not be shown.");
        }

        /// <summary>If the user asked to be hidden from streams but Windows cannot do it, never show names.</summary>
        static bool NameAllowed(Settings s, bool isProtected) { return s.Content != CardContent.AppOnly && (!s.HideFromCapture || isProtected); }

        // ------------------------------------------------------------------ public

        /// <param name="test">settings to use for this card only, or null</param>
        public void ShowToast(Toast t, Bitmap picture, Settings test)
        {
            if (!IsHandleCreated) CreateHandle();
            if (test != null) { cfg = test; ApplyCaptureProtection(); } else RestoreBase();

            bool visible = mode == Mode.In || mode == Mode.Hold;
            toast = t;
            armed = false;
            shownAt = DateTime.Now;
            SetHover(false);
            SetAvatar(picture);
            bool sample = test != null && pending <= 0;
            if (sample) sampleUntil = DateTime.Now.AddSeconds(InSec + test.Seconds + OutSec + 2);
            if (sample || (test == null && (t.Kind == ToastKind.Direct || t.Kind == ToastKind.Group)))
            {
                badgeName = t.Title;
                badge.SetPicture(picture == null ? null : (Bitmap)picture.Clone());
            }
            if (visible)
            {
                if (mode == Mode.Hold) { phaseStart = DateTime.Now; RenderCard(1, 1); }
            }
            else
            {
                if (mode == Mode.Hidden) { PickScreen(); slide = alpha = 0; }
                // Without capture protection the card would blur itself, so grab the background once, up front
                if (backdrop == null && !CaptureProtected && cfg.Style == CardStyle.Glass) backdrop = GrabScreen(screen);
                Begin(Mode.In);       // a card on its way out turns around where it is
                Frame();
                if (mode == Mode.Hidden) return;
                ShowNoActivate();
            }
            anim.Start();
        }

        /// <summary>The picture finished downloading after the card was already up.</summary>
        public void PictureArrived(Toast t, Bitmap picture)
        {
            if (badgeName == t.Title)
            {
                badge.SetPicture((Bitmap)picture.Clone());
                anim.Start();
            }
            if (toast.CountKey != t.CountKey) { picture.Dispose(); return; }
            SetAvatar(picture);
            if (mode == Mode.Hold) RenderCard(1, 1);
        }

        public void SetPending(int n)
        {
            if (!IsHandleCreated) CreateHandle();
            pending = n;
            if (mode == Mode.Hidden && !badge.OnScreen && BadgeCount > 0) PickScreen();
            anim.Start();
        }

        /// <summary>Takes everything off the screen at once.</summary>
        public void HideNow()
        {
            anim.Stop();
            pending = 0;
            sampleUntil = DateTime.MinValue;
            badge.HideNow();
            HideCard();
        }

        void HideCard()
        {
            mode = Mode.Hidden;
            Clickable = false;
            slide = alpha = 0;
            Swap(ref backdrop, null);
            tint = -1;
            HideWindow();
            RestoreBase();
        }

        // ------------------------------------------------------------------ window helpers

        void SetAvatar(Bitmap b) { if (!ReferenceEquals(avatar, b)) Swap(ref avatar, b); }

        void PickScreen()
        {
            // The monitor the game is on
            IntPtr fg = Native.GetForegroundWindow();
            screen = (fg != IntPtr.Zero ? Screen.FromHandle(fg) : Screen.PrimaryScreen).Bounds;
            dpi = Math.Max(1f, Native.DpiScaleForWindow(fg != IntPtr.Zero ? fg : Handle));
            scale = dpi * SizeFactor(cfg.Size);
        }

        static float SizeFactor(int size) { return size <= 0 ? 0.85f : size == 1 ? 1f : 1.25f; }

        int S(float v) { return (int)Math.Round(v * scale); }
        static float EaseOut(float x) { x = Math.Max(0, Math.Min(1, x)); return 1 - (1 - x) * (1 - x) * (1 - x); }
        static float EaseInOut(float x) { x = Math.Max(0, Math.Min(1, x)); return x * x * (3 - 2 * x); }

        void Frame()
        {
            try
            {
                NextFrame();
                if (MoveBadge() || mode != Mode.Hidden) return;
                anim.Stop();
                // Nothing left on screen: the next badge may be about someone else
                if (BadgeCount <= 0) { badgeName = ""; badge.SetPicture(null); }
            }
            catch (Exception ex)
            {
                // Never get stuck half way: the next notification must be able to show
                Log.Write("Card could not be drawn: " + ex.GetType().Name);
                HideNow();
            }
        }

        void Begin(Mode m) { mode = m; phaseStart = DateTime.Now; slideFrom = slide; alphaFrom = alpha; }

        void NextFrame()
        {
            float t = (float)(DateTime.Now - phaseStart).TotalSeconds;
            switch (mode)
            {
                case Mode.In:
                    if (t >= InSec) { Begin(Mode.Hold); RenderCard(1, 1); }
                    else RenderCard(slideFrom + (1 - slideFrom) * EaseOut(t / InSec), alphaFrom + (1 - alphaFrom) * EaseOut(t / 0.25f));
                    return;
                case Mode.Hold:
                    Hover();
                    // Stays while the cursor is on it, but not for ever: it may just be parked there
                    if (Clickable && (DateTime.Now - hoverStart).TotalSeconds < 10 && t > cfg.Seconds - 1.5) { phaseStart = DateTime.Now.AddSeconds(1.5 - cfg.Seconds); t = 0; }
                    if (t >= cfg.Seconds) { Clickable = false; Begin(Mode.Out); return; }
                    // Glass follows the game behind it at about 20 fps; a solid card is drawn once
                    if (cfg.Style == CardStyle.Glass && backdrop == null && (DateTime.Now - lastRender).TotalMilliseconds >= 50) RenderCard(1, 1);
                    return;
                case Mode.Out:
                    // Back towards the edge it came from, fading all the way
                    if (t < OutSec) RenderCard(slideFrom * (1 - EaseInOut(t / OutSec)), alphaFrom * (1 - EaseInOut(t / (OutSec * 0.9f))));
                    else HideCard();
                    return;
            }
        }

        // ------------------------------------------------------------------ click

        /// <summary>
        /// A click meant for the game must not open anything. So the card takes clicks only while the cursor is visible and on
        /// it, no button is held, and the cursor came there after the card did (or has had time to notice it).
        /// </summary>
        public static bool CanClick(bool cursorVisible, bool inside, bool buttonDown, bool cameFromOutside, double secondsShown)
        {
            return cursorVisible && inside && !buttonDown && (cameFromOutside || secondsShown >= 1.5);
        }

        void Hover()
        {
            Point p;
            bool visible = Native.VisibleCursor(out p), inside = cardRect.Contains(p);
            if (visible && !inside) armed = true;
            if (Clickable && visible && inside) return;         // a press that began on the card has to end there
            SetHover(cfg.ClickOpens && toast.AppId.Length > 0 && CanClick(visible, inside, Native.MouseDown, armed, (DateTime.Now - shownAt).TotalSeconds));
        }

        void SetHover(bool on)
        {
            if (Clickable == on) return;
            Clickable = on;
            if (on) hoverStart = DateTime.Now;
            if (mode == Mode.Hold) RenderCard(1, 1);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left || mode != Mode.Hold || !Clickable || !cardRect.Contains(PointToScreen(e.Location))) return;
            var t = toast;
            Clickable = false;
            Begin(Mode.Out);
            var h = Clicked; if (h != null) h(t);
        }

        // ------------------------------------------------------------------ badge

        int BadgeCount
        {
            get
            {
                if (!baseCfg.Badge) return 0;
                return pending > 0 ? pending : DateTime.Now < sampleUntil ? Math.Max(1, toast.Count) : 0;
            }
        }

        /// <summary>The badge sits in the top right corner, or right under a card that is in its place.</summary>
        public static int BadgeTop(int corner, bool cardInCorner, int cardBottom, int gap)
        {
            return cardInCorner ? Math.Max(corner, cardBottom + gap) : corner;
        }

        /// <returns>true while the badge still has something to do</returns>
        bool MoveBadge()
        {
            int n = BadgeCount;
            if (n <= 0 && !badge.OnScreen) return false;
            if (screen.Width == 0) PickScreen();
            int y = BadgeTop(screen.Top + S(24), mode != Mode.Hidden && cfg.Position == CardPosition.TopRight, cardBottom, S(10));
            bool names = NameAllowed(baseCfg, badge.Prepare(baseCfg.HideFromCapture)) && badgeName.Length > 0;
            return badge.Step(n, names ? badgeName : null, scale, screen.Right - S(24), y) || (pending <= 0 && n > 0);
        }

        // ------------------------------------------------------------------ card

        /// <summary>The two lines of a card. Shared with the preview in the settings window.</summary>
        public static void CardText(Toast t, CardContent content, bool nameAllowed, out string head, out string line)
        {
            bool call = t.Kind == ToastKind.Call;
            if (!nameAllowed || content == CardContent.AppOnly || t.Title.Length == 0)
            {
                head = t.Source;
                line = Lang.T(call ? "card.call" : "card.new");
                return;
            }
            head = t.Title;
            if (call) line = Lang.T("card.call");
            else if (content == CardContent.Message && t.Body.Length > 0)
                line = (t.Sender.Length > 0 ? t.Sender + ": " : "") + t.Body.Replace('\n', ' ');
            else if (t.Kind == ToastKind.Other) line = Lang.T("card.new");
            else if (t.Sender.Length > 0 && t.Count == 1) line = Lang.T("card.wrote", t.Sender);
            else line = t.Count == 1 ? Lang.T("card.message1") : Lang.T("card.messages", t.Count);
        }

        public static readonly Color SolidFill = Color.FromArgb(250, 0x1B, 0x2A, 0x31);

        /// <param name="slide">0 = off screen, 1 = in place</param>
        void RenderCard(float slide, float alpha)
        {
            this.slide = slide; this.alpha = alpha;
            if (screen.Width == 0) PickScreen();
            TextRun.Trim();
            string head, line;
            bool names = NameAllowed(cfg, CaptureProtected);
            CardText(toast, cfg.Content, names, out head, out line);
            bool showSource = head != toast.Source;

            using (var fHead = new Font("Segoe UI Semibold", 18f * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fLine = new Font("Segoe UI", 15f * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fSource = new Font("Segoe UI", 12.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                int pad = S(14), pic = S(50), gap = S(14), maxText = S(350);
                float srcW = showSource ? TextRun.Measure(toast.Source, fSource) + S(18) : 0;
                var headRun = TextRun.Make(head, fHead, 600, Color.White, maxText - srcW, scale);
                var lineRun = TextRun.Make(line, fLine, 400, Color.FromArgb(240, 255, 255, 255), maxText, scale);
                int W = Math.Max(S(290), (int)(pad + pic + gap + Math.Max(headRun.Width + srcW, lineRun.Width) + S(20)));
                int H = pic + pad * 2, sh = S(22);
                float radius = S(16);

                bool top = cfg.Position <= CardPosition.TopRight;
                int side = (int)cfg.Position % 3, margin = S(24);
                int x = side == 0 ? screen.Left + margin : side == 1 ? screen.Left + (screen.Width - W) / 2 : screen.Right - W - margin;
                int yEnd = top ? screen.Top + margin : screen.Bottom - H - S(56);
                int yStart = top ? screen.Top - H - sh : screen.Bottom + sh;
                int y = (int)Math.Round(yStart + (yEnd - yStart) * slide);
                cardBottom = y + H;
                cardRect = new Rectangle(x, y, W, H);

                using (var bmp = new Bitmap(W + sh * 2, H + sh * 2, PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        var card = new RectangleF(sh, sh, W, H);

                        for (int i = 9; i >= 1; i--)
                        {
                            float gr = i * 2f * scale;
                            using (var p = Round(new RectangleF(card.X - gr, card.Y - gr + S(4), card.Width + gr * 2, card.Height + gr * 2), radius + gr))
                            using (var br = new SolidBrush(Color.FromArgb((10 - i) * 2, 0, 0, 0))) g.FillPath(br, p);
                        }
                        using (var path = Round(card, radius))
                        {
                            if (cfg.Style == CardStyle.Glass)
                                using (var behind = Behind(new Rectangle(x, y, W, H)))
                                using (var glass = Glass.Make(behind, radius, scale, ref tint))
                                using (var tb = new TextureBrush(glass)) { tb.TranslateTransform(card.X, card.Y); g.FillPath(tb, path); }
                            else using (var br = new SolidBrush(SolidFill)) g.FillPath(br, path);
                            if (Clickable) using (var br = new SolidBrush(Color.FromArgb(cfg.Style == CardStyle.Glass ? 16 : 24, 255, 255, 255))) g.FillPath(br, path);
                            if (cfg.Style == CardStyle.Glass) Glass.Rim(g, path, card, Math.Max(1f, scale));
                            else using (var pen = new Pen(Color.FromArgb(45, 255, 255, 255), Math.Max(1f, scale))) g.DrawPath(pen, path);
                        }

                        var av = new RectangleF(card.X + pad, card.Y + pad, pic, pic);
                        var icon = toast.AppId.Length > 0 ? AppCatalog.IconOf(toast.AppId) : null;
                        if (!names && icon != null) g.DrawImage(icon, av);
                        else
                        {
                            Avatars.Draw(g, av, names ? avatar : null, names ? head : toast.Source);
                            if (icon != null) g.DrawImage(icon, av.Right - S(18), av.Bottom - S(18), S(22), S(22));
                        }

                        float tx = av.Right + gap;
                        headRun.Draw(g, tx, card.Y + S(15));
                        lineRun.Draw(g, tx, card.Y + S(40));
                        if (showSource)
                            using (var br = new SolidBrush(Color.FromArgb(215, 255, 255, 255)))
                                g.DrawString(toast.Source, fSource, br, card.Right - srcW - S(2) + S(6), card.Y + S(19), StringFormat.GenericTypographic);
                    }
                    Present(bmp, x - sh, y - sh, (byte)(255 * Math.Max(0, Math.Min(1, alpha))));
                }
            }
            lastRender = DateTime.Now;
        }

        /// <summary>The part of the screen that is behind the card.</summary>
        Bitmap Behind(Rectangle r)
        {
            var vis = Rectangle.Intersect(r, screen);
            var cap = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(cap))
            {
                g.Clear(Color.FromArgb(40, 50, 56));
                if (vis.Width > 0 && vis.Height > 0)
                    try
                    {
                        if (backdrop != null)
                            g.DrawImage(backdrop, new Rectangle(vis.X - r.X, vis.Y - r.Y, vis.Width, vis.Height),
                                new Rectangle(vis.X - screen.X, vis.Y - screen.Y, vis.Width, vis.Height), GraphicsUnit.Pixel);
                        else g.CopyFromScreen(vis.X, vis.Y, vis.X - r.X, vis.Y - r.Y, vis.Size);
                    }
                    catch { }
            }
            return cap;
        }

        static Bitmap GrabScreen(Rectangle r)
        {
            try
            {
                var bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb);
                using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.X, r.Y, 0, 0, r.Size);
                return bmp;
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ output

        Graphics debugG;
        Point debugOrigin;

        /// <summary>Developer tool: draw the finished card onto g (the real one is invisible to screenshots).</summary>
        public void DrawForScreenshot(Graphics g, Rectangle area, Toast t, Bitmap picture, Settings s, Bitmap scene)
        {
            cfg = baseCfg = s;
            toast = t;
            SetAvatar(picture);
            CaptureProtected = true;
            screen = area;
            scale = SizeFactor(s.Size) * 1.25f;
            tint = -1;
            Swap(ref backdrop, scene == null ? null : (Bitmap)scene.Clone());
            debugG = g; debugOrigin = area.Location;
            RenderCard(1, 1);
            debugG = null;
        }

        protected override void Present(Bitmap bmp, int x, int y, byte alpha)
        {
            if (debugG != null) debugG.DrawImageUnscaled(bmp, x - debugOrigin.X, y - debugOrigin.Y);
            else base.Present(bmp, x, y, alpha);
        }
    }
}
