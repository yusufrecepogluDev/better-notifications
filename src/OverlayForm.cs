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
        public const double MaxRing = 60;      // seconds, in case an app leaves its notification behind after a call

        Settings cfg, baseCfg;        // cfg differs from baseCfg only while a test card is up
        Mode mode = Mode.Hidden;
        readonly Timer anim = new Timer { Interval = 15 };
        Toast toast = new Toast();
        Bitmap avatar, backdrop;
        float tint = -1;       // of the glass, see Glass.Make
        DateTime phaseStart, lastGlass;
        Rectangle screen;
        float dpi = 1f, scale = 1f;
        float slide, alpha, slideFrom, alphaFrom;   // where the card is now, and where this phase began
        int cardBottom;
        Rectangle cardRect;
        Face face;
        bool armed;            // the cursor has been off the card since it came up, see CanClick
        int hot;               // the button under the cursor: 0 none, 1 decline, 2 answer
        DateTime shownAt, hoverStart;

        /// <summary>The card of a call has left: it ended, was clicked, or rang for too long.</summary>
        public event Action CallOver;

        /// <summary>A button of a call card was pressed (true = answer). The card is about to go away.</summary>
        public event Action<Toast, bool> Acted;

        /// <summary>The card of a call is gone, however that came about: it ended, was clicked, timed out, was hidden, or another card took its place.</summary>
        public event Action<Toast> CardGone;
        Toast goneSent;

        void Gone(Toast t)
        {
            if (!t.Ringing || ReferenceEquals(goneSent, t)) return;
            goneSent = t;
            var h = CardGone; if (h != null) h(t);
        }

        /// <summary>The newest card, shown or not.</summary>
        public Toast Current { get { return toast; } }

        /// <summary>A card is on the screen.</summary>
        public bool Up { get { return mode != Mode.Hidden; } }

        /// <summary>A call is ringing and its card is up.</summary>
        public bool Ringing { get { return toast.Ringing && (mode == Mode.In || mode == Mode.Hold); } }

        /// <summary>The call with this number stopped ringing.</summary>
        public void EndCall(uint id)
        {
            if (!Ringing || toast.Id != id) return;
            GoAway();
            anim.Start();
        }

        void GoAway()
        {
            bool call = Ringing;
            Clickable = false;
            Begin(Mode.Out);
            var h = CallOver; if (call && h != null) h();
            if (call) Gone(toast);
        }

        /// <summary>The card was clicked. It is already on its way out.</summary>
        public event Action<Toast> Clicked;

        /// <summary>The unread badge was clicked.</summary>
        public event Action BadgeClicked { add { badge.Clicked += value; } remove { badge.Clicked -= value; } }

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
            if (disposing) { anim.Dispose(); badge.Dispose(); DropFace(); }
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
            if (visible && !ReferenceEquals(toast, t)) Gone(toast);       // a ringing card that is replaced is gone too
            toast = t;
            armed = false;
            hot = 0;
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
            bool call = mode != Mode.Hidden;
            mode = Mode.Hidden;
            Clickable = false;
            slide = alpha = 0;
            Swap(ref backdrop, null);
            DropFace();
            tint = -1;
            HideWindow();
            RestoreBase();
            if (call) Gone(toast);
        }

        // ------------------------------------------------------------------ window helpers

        void SetAvatar(Bitmap b) { if (!ReferenceEquals(avatar, b)) Swap(ref avatar, b); }

        void PickScreen()
        {
            screen = Native.CardScreen(cfg.Screen, out dpi);       // normally the monitor the game is on
            dpi = Math.Max(1f, dpi);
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
                bool moving = MoveBadge();
                anim.Interval = mode == Mode.Hold && !moving ? 62 : 15;      // a card that stands still needs only its glass and the cursor
                if (moving || mode != Mode.Hidden) return;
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

        void Begin(Mode m) { mode = m; phaseStart = DateTime.Now; slideFrom = slide; alphaFrom = alpha; anim.Interval = 15; }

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
                    if (toast.Ringing) { if (t >= MaxRing) { GoAway(); return; } }
                    else if (Clickable && (DateTime.Now - hoverStart).TotalSeconds < 10 && t > cfg.Seconds - 1.5) { phaseStart = DateTime.Now.AddSeconds(1.5 - cfg.Seconds); t = 0; }
                    if (!toast.Ringing && t >= cfg.Seconds) { GoAway(); return; }
                    if (cfg.Style == CardStyle.Glass && backdrop == null && GlassIsOld) RenderCard(1, 1);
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
            // A press that began on the card has to end there
            if (!(Clickable && visible && inside))
                SetHover((cfg.ClickOpens || toast.Buttons) && (toast.AppId.Length > 0 || toast.Page != null) && CanClick(visible, inside, Native.MouseDown, armed, (DateTime.Now - shownAt).TotalSeconds));
            int over = Clickable && toast.Buttons && visible && inside ? ButtonAt(p) : 0;
            if (over != hot) { hot = over; RenderCard(1, 1); }
        }

        /// <summary>The decline and answer buttons of a ringing card, inside its rectangle. Right-to-left languages mirror the order.</summary>
        /// <returns>[0] decline, [1] answer</returns>
        public static Rectangle[] ActionRects(Rectangle card, float scale, bool rtl)
        {
            int d = (int)Math.Round(40 * scale), gap = (int)Math.Round(22 * scale), y = card.Bottom - (int)Math.Round(20 * scale) - d;
            int x = card.X + (card.Width - (d * 2 + gap)) / 2;
            var first = new Rectangle(x, y, d, d);
            var second = new Rectangle(x + d + gap, y, d, d);
            return rtl ? new[] { second, first } : new[] { first, second };
        }

        /// <returns>1 = decline, 2 = answer, 0 = neither</returns>
        int ButtonAt(Point p)
        {
            var r = ActionRects(cardRect, scale, Lang.RightToLeft);
            for (int i = 0; i < r.Length; i++)
            {
                var hit = r[i];
                hit.Inflate(S(5), S(5));
                if (hit.Contains(p)) return i + 1;
            }
            return 0;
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
            int button = t.Buttons ? ButtonAt(PointToScreen(e.Location)) : 0;
            if (button != 0)
            {
                var act = Acted; if (act != null) act(t, button == 2);
                GoAway();
                return;
            }
            if (!cfg.ClickOpens) return;
            GoAway();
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
            badge.MayClick = baseCfg.ClickOpens;
            bool names = NameAllowed(baseCfg, badge.Prepare(baseCfg.HideFromCapture)) && badgeName.Length > 0;
            return badge.Step(n, names ? badgeName : null, scale, screen.Right - S(24), y) || (pending <= 0 && n > 0);
        }

        // ------------------------------------------------------------------ card

        /// <summary>The two lines of a card. Shared with the preview in the settings window.</summary>
        public static void CardText(Toast t, CardContent content, bool nameAllowed, out string head, out string line)
        {
            bool call = t.Kind == ToastKind.Call;
            if (t.Own != null)
            {
                bool named = nameAllowed && content != CardContent.AppOnly && t.Title.Length > 0;
                head = named ? t.Title : t.Source;
                line = named ? t.Own : t.OwnAlone;
                return;
            }
            if (!nameAllowed || content == CardContent.AppOnly || t.Title.Length == 0)
            {
                head = t.Source;
                line = Lang.T(call ? "card.call" : "card.new");
                return;
            }
            head = t.Title;
            if (t.Ringing || (call && t.Body.Length == 0)) line = Lang.T("card.call");
            else if (call) line = t.Body.Replace('\n', ' ');         // a missed call says so itself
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
            bool names = NameAllowed(cfg, CaptureProtected);
            if (face == null || !face.Fits(toast, cfg, avatar, names, Clickable, scale, hot)) { DropFace(); face = Draw(names); lastGlass = DateTime.MinValue; }
            var f = face;

            bool top = cfg.Position <= CardPosition.TopRight;
            int side = (int)cfg.Position % 3, margin = S(24), W = f.Card.Width, H = f.Card.Height, sh = f.Card.X;
            int x = side == 0 ? screen.Left + margin : side == 1 ? screen.Left + (screen.Width - W) / 2 : screen.Right - W - margin;
            int yEnd = top ? Math.Max(screen.Top + margin, side == 1 ? IslandForm.Reserved(screen) + S(10) : 0) : screen.Bottom - H - S(56);      // the island sits at the top centre
            int yStart = top ? screen.Top - H - sh : screen.Bottom + sh;
            int y = (int)Math.Round(yStart + (yEnd - yStart) * slide);
            cardBottom = y + H;
            cardRect = new Rectangle(x, y, W, H);

            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            try
            {
                if (cfg.Style == CardStyle.Glass && GlassIsOld) AddGlass(f, screenDc);
                if (debugG != null) debugG.DrawImageUnscaled(f.Picture, x - sh - debugOrigin.X, y - sh - debugOrigin.Y);
                else Present(screenDc, f.Frame.Dc, f.Frame.W, f.Frame.H, x - sh, y - sh, (byte)(255 * Math.Max(0, Math.Min(1, alpha))));
            }
            finally { Native.ReleaseDC(IntPtr.Zero, screenDc); }
        }

        /// <summary>Reading the screen makes the graphics card wait, so the glass follows the game at about 15 fps, or 30 while the card moves.</summary>
        bool GlassIsOld { get { return (DateTime.Now - lastGlass).TotalMilliseconds >= (mode == Mode.Hold ? 50 : 30); } }

        /// <summary>Everything of a card that stays the same from frame to frame. It is drawn once; after that a frame only moves it or renews the glass.</summary>
        sealed class Face : IDisposable
        {
            public Toast Toast; public Settings Cfg; public Bitmap Avatar; public bool Names, Hover; public float Scale; public int Hot;
            public float Radius;
            public Rectangle Card;              // inside the picture, which also has room for the shadow
            public Dib Frame, Back;             // what is shown; what is behind the card
            public Bitmap Picture, Behind;      // the same memory, for GDI+
            public Bitmap Under, Over;          // below and above the glass

            public bool Fits(Toast t, Settings s, Bitmap avatar, bool names, bool hover, float scale, int hot)
            {
                return Toast == t && Cfg == s && Avatar == avatar && Names == names && Hover == hover && Scale == scale && Hot == hot;
            }

            public static Bitmap On(Dib d, PixelFormat f) { return new Bitmap(d.W, d.H, d.W * 4, f, d.Bits); }

            public void Dispose()
            {
                foreach (var b in new IDisposable[] { Picture, Behind, Under, Over, Frame, Back }) if (b != null) b.Dispose();
            }
        }

        void DropFace() { if (face != null) face.Dispose(); face = null; }

        static Graphics Smooth(Image b)
        {
            var g = Graphics.FromImage(b);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            return g;
        }

        Face Draw(bool names)
        {
            var f = new Face { Toast = toast, Cfg = cfg, Avatar = avatar, Names = names, Hover = Clickable, Scale = scale, Hot = hot };
            TextRun.Trim();
            string head, line;
            CardText(toast, cfg.Content, names, out head, out line);
            bool showSource = head != toast.Source;

            using (var fHead = new Font("Segoe UI Semibold", 18f * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fLine = new Font("Segoe UI", 15f * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fSource = new Font("Segoe UI", 12.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                // A ringing call gets a card of its own shape: slim and tall, with everything on one middle line
                bool tall = toast.Ringing;
                int pad = S(tall ? 18 : 14), pic = S(tall ? 84 : 50), gap = S(14), maxText = S(tall ? 190 : 350);
                float srcW = showSource && !tall ? TextRun.Measure(toast.Source, fSource) + S(18) : 0;
                var headRun = TextRun.Make(head, fHead, 600, Color.White, maxText - srcW, scale);
                var lineRun = TextRun.Make(line, fLine, 400, Color.FromArgb(240, 255, 255, 255), maxText, scale);
                int W = Math.Max(S(290), (int)(pad + pic + gap + Math.Max(headRun.Width + srcW, lineRun.Width) + S(20)));
                int H = pic + pad * 2, sh = S(22);
                float radius = f.Radius = S(tall ? 28 : 16);
                if (tall)
                {
                    W = Math.Max(S(176), (int)Math.Max(headRun.Width, lineRun.Width) + pad * 2);
                    H = S(showSource ? 226 : 202) + (toast.Buttons ? S(62) : 0);
                }

                f.Card = new Rectangle(sh, sh, W, H);
                f.Frame = new Dib(W + sh * 2, H + sh * 2);
                f.Picture = Face.On(f.Frame, PixelFormat.Format32bppPArgb);
                bool isGlass = cfg.Style == CardStyle.Glass;
                if (isGlass)
                {
                    f.Back = new Dib(W, H);
                    f.Behind = Face.On(f.Back, PixelFormat.Format32bppRgb);
                    f.Under = new Bitmap(f.Frame.W, f.Frame.H, PixelFormat.Format32bppPArgb);
                    f.Over = new Bitmap(f.Frame.W, f.Frame.H, PixelFormat.Format32bppPArgb);
                }
                var card = (RectangleF)f.Card;
                using (var g = Smooth(isGlass ? f.Under : f.Picture))
                    for (int i = 9; i >= 1; i--)
                    {
                        float gr = i * 2f * scale;
                        using (var p = Round(new RectangleF(card.X - gr, card.Y - gr + S(4), card.Width + gr * 2, card.Height + gr * 2), radius + gr))
                        using (var br = new SolidBrush(Color.FromArgb((10 - i) * 2, 0, 0, 0))) g.FillPath(br, p);
                    }
                using (var g = Smooth(isGlass ? f.Over : f.Picture))
                {
                    using (var path = Round(card, radius))
                    {
                        if (!isGlass) using (var br = new SolidBrush(SolidFill)) g.FillPath(br, path);
                        if (Clickable) using (var br = new SolidBrush(Color.FromArgb(isGlass ? 16 : 24, 255, 255, 255))) g.FillPath(br, path);
                        if (isGlass) Glass.Rim(g, path, card, Math.Max(1f, scale));
                        else using (var pen = new Pen(Color.FromArgb(45, 255, 255, 255), Math.Max(1f, scale))) g.DrawPath(pen, path);
                    }

                    var av = new RectangleF(tall ? card.X + (W - pic) / 2f : card.X + pad, card.Y + (tall ? S(24) : pad), pic, pic);
                    int mark = S(tall ? 30 : 22), over = S(tall ? 25 : 18);
                    var icon = toast.AppId.Length > 0 ? AppCatalog.IconOf(toast.AppId) : null;
                    if (!names && icon != null) g.DrawImage(icon, av);
                    else
                    {
                        Avatars.Draw(g, av, names ? avatar : null, names ? head : toast.Source);
                        if (icon != null) g.DrawImage(icon, av.Right - over, av.Bottom - over, mark, mark);
                    }

                    if (tall)
                    {
                        float mid = card.X + W / 2f;
                        headRun.Draw(g, mid - headRun.Width / 2, card.Y + S(124));
                        lineRun.Draw(g, mid - lineRun.Width / 2, card.Y + S(152));
                        if (showSource)
                        {
                            var src = TextRun.Make(toast.Source, fSource, 400, Color.FromArgb(215, 255, 255, 255), maxText, 0);
                            src.Draw(g, mid - src.Width / 2, card.Y + S(186));
                        }
                        if (toast.Buttons) DrawActions(g, f.Card);
                        return f;
                    }
                    float tx = av.Right + gap;
                    headRun.Draw(g, tx, card.Y + S(15));
                    lineRun.Draw(g, tx, card.Y + S(40));
                    if (showSource)
                        using (var br = new SolidBrush(Color.FromArgb(215, 255, 255, 255)))
                            g.DrawString(toast.Source, fSource, br, card.Right - srcW - S(2) + S(6), card.Y + S(19), StringFormat.GenericTypographic);
                }
            }
            return f;
        }

        /// <summary>Decline (red) and answer (green). Plain marks, so no words are needed and nothing depends on the language.</summary>
        void DrawActions(Graphics g, Rectangle card)
        {
            var r = ActionRects(card, scale, Lang.RightToLeft);
            Color[] fill = { Color.FromArgb(0xE5, 0x48, 0x4D), Color.FromArgb(0x2F, 0xB3, 0x6B) };
            for (int i = 0; i < 2; i++)
            {
                var c = hot == i + 1 ? ControlPaint.Light(fill[i], .35f) : fill[i];
                using (var br = new SolidBrush(c)) g.FillEllipse(br, r[i]);
                float cx = r[i].X + r[i].Width / 2f, cy = r[i].Y + r[i].Height / 2f, u = r[i].Width / 40f;
                using (var pen = new Pen(Color.White, Math.Max(2f, 2.8f * u)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    if (i == 1) g.DrawLines(pen, new[] { new PointF(cx - 8 * u, cy + 0.5f * u), new PointF(cx - 2.5f * u, cy + 6 * u), new PointF(cx + 8 * u, cy - 6 * u) });
                    else
                    {
                        g.DrawLine(pen, cx - 6 * u, cy - 6 * u, cx + 6 * u, cy + 6 * u);
                        g.DrawLine(pen, cx + 6 * u, cy - 6 * u, cx - 6 * u, cy + 6 * u);
                    }
                }
            }
        }

        void AddGlass(Face f, IntPtr screenDc)
        {
            lastGlass = DateTime.Now;
            GrabBehind(f, screenDc);
            float radius = f.Radius;
            using (var g = Smooth(f.Picture))
            using (var path = Round(f.Card, radius))
            using (var glass = Glass.Make(f.Behind, radius, scale, ref tint))
            using (var tb = new TextureBrush(glass))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImageUnscaled(f.Under, 0, 0);
                g.CompositingMode = CompositingMode.SourceOver;
                tb.TranslateTransform(f.Card.X, f.Card.Y);
                g.FillPath(tb, path);
                g.DrawImageUnscaled(f.Over, 0, 0);
            }
        }

        /// <summary>Copies the part of the screen that is behind the card.</summary>
        void GrabBehind(Face f, IntPtr screenDc)
        {
            var r = cardRect;
            var vis = Rectangle.Intersect(r, screen);
            if (vis != r || backdrop != null)
                using (var g = Graphics.FromImage(f.Behind))
                {
                    g.Clear(Color.FromArgb(40, 50, 56));
                    if (backdrop != null && vis.Width > 0 && vis.Height > 0)
                        g.DrawImage(backdrop, new Rectangle(vis.X - r.X, vis.Y - r.Y, vis.Width, vis.Height),
                            new Rectangle(vis.X - screen.X, vis.Y - screen.Y, vis.Width, vis.Height), GraphicsUnit.Pixel);
                }
            if (backdrop != null || vis.Width <= 0 || vis.Height <= 0) return;
            Native.BitBlt(f.Back.Dc, vis.X - r.X, vis.Y - r.Y, vis.Width, vis.Height, screenDc, vis.X, vis.Y, Native.SRCCOPY);
            Native.GdiFlush();
        }

        static Bitmap GrabScreen(Rectangle r)
        {
            Bitmap bmp = null;
            try
            {
                bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb);
                using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.X, r.Y, 0, 0, r.Size);
                return bmp;
            }
            catch { if (bmp != null) bmp.Dispose(); return null; }       // locked screen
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
    }
}
