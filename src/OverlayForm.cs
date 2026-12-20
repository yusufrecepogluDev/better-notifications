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
    /// The notification card shown over the game, and the small unread badge left behind.
    /// The window lets clicks through, never takes focus, and is excluded from screen capture
    /// (WDA_EXCLUDEFROMCAPTURE), so streams and recordings do not see it.
    /// </summary>
    class OverlayForm : Form
    {
        enum Mode { Hidden, In, Hold, Out, Badge }
        const float InSec = 0.5f, OutSec = 0.35f;

        Settings cfg, baseCfg;        // cfg differs from baseCfg only while a test card is up
        Mode mode = Mode.Hidden;
        readonly Timer anim = new Timer { Interval = 16 };
        readonly Timer topmost = new Timer { Interval = 1500 };
        Toast toast = new Toast();
        Bitmap avatar, badgeAvatar, backdrop;
        string badgeName = "";
        int pending;
        DateTime phaseStart, lastRender;
        Rectangle screen;
        float scale = 1f;
        bool captureProtected;

        public bool CaptureProtected { get { return captureProtected; } }

        /// <summary>Hiding from capture needs Windows 10 version 2004 (build 19041).</summary>
        public static bool CaptureSupported
        {
            get { return Environment.OSVersion.Version.Major >= 10 && Environment.OSVersion.Version.Build >= 19041; }
        }

        public OverlayForm(Settings s)
        {
            cfg = baseCfg = s;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Text = "Better Notifications overlay";
            anim.Tick += delegate { Frame(); };
            topmost.Tick += delegate { if (mode != Mode.Hidden) BringTop(); };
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

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ApplyCaptureProtection(); }

        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x84, HTTRANSPARENT = -1, WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
            if (m.Msg == WM_NCHITTEST) { m.Result = (IntPtr)HTTRANSPARENT; return; }
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
            base.WndProc(ref m);
        }

        // ------------------------------------------------------------------ settings and capture protection

        public void Update(Settings s)
        {
            bool testing = !ReferenceEquals(cfg, baseCfg);
            baseCfg = s;
            if (testing && mode != Mode.Hidden && mode != Mode.Badge) return;   // applied when the test card ends
            cfg = s;
            ApplyCaptureProtection();
            if (mode == Mode.Badge) { if (!cfg.Badge) HideNow(); else { PickScreen(); RenderBadge(); } }
            else if (mode == Mode.Hidden) SetPending(pending);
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
            bool ok = Native.SetWindowDisplayAffinity(Handle, cfg.HideFromCapture ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE);
            uint cur;
            captureProtected = cfg.HideFromCapture && ok && Native.GetWindowDisplayAffinity(Handle, out cur) && cur == Native.WDA_EXCLUDEFROMCAPTURE;
            if (cfg.HideFromCapture && !captureProtected) Log.Write("Hiding from capture is not available; names will not be shown.");
        }

        /// <summary>If the user asked to be hidden from streams but Windows cannot do it, never show names.</summary>
        bool NameAllowed
        {
            get { return cfg.Content != CardContent.AppOnly && (!cfg.HideFromCapture || captureProtected); }
        }

        // ------------------------------------------------------------------ public

        /// <param name="test">settings to use for this card only, or null</param>
        public void ShowToast(Toast t, Bitmap picture, Settings test)
        {
            if (!IsHandleCreated) CreateHandle();
            if (test != null) { cfg = test; ApplyCaptureProtection(); } else RestoreBase();

            bool visible = mode == Mode.In || mode == Mode.Hold;
            toast = t;
            SetAvatar(picture);
            if (test == null && (t.Kind == ToastKind.Direct || t.Kind == ToastKind.Group))
            {
                badgeName = t.Title;
                Swap(ref badgeAvatar, picture == null ? null : (Bitmap)picture.Clone());
            }
            if (visible)
            {
                if (mode == Mode.Hold) { phaseStart = DateTime.Now; RenderCard(1, 1); }
            }
            else
            {
                PickScreen();
                // Without capture protection the card would blur itself, so grab the background once, up front
                Swap(ref backdrop, !captureProtected && cfg.Style == CardStyle.Glass ? GrabScreen(screen) : null);
                mode = Mode.In;
                phaseStart = DateTime.Now;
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
                Swap(ref badgeAvatar, (Bitmap)picture.Clone());
                if (mode == Mode.Badge) RenderBadge();
            }
            if (toast.CountKey != t.CountKey) { picture.Dispose(); return; }
            SetAvatar(picture);
            if (mode == Mode.Hold) RenderCard(1, 1);
        }

        public void SetPending(int n)
        {
            pending = n;
            if (mode == Mode.Badge)
            {
                if (pending <= 0 || !cfg.Badge) HideNow(); else RenderBadge();
            }
            else if (mode == Mode.Hidden && pending > 0 && cfg.Badge)
            {
                PickScreen();
                mode = Mode.Badge;
                RenderBadge();
                ShowNoActivate();
            }
        }

        public void HideNow()
        {
            anim.Stop();
            topmost.Stop();
            mode = Mode.Hidden;
            Swap(ref backdrop, null);
            if (IsHandleCreated) Native.ShowWindow(Handle, Native.SW_HIDE);
            RestoreBase();
        }

        // ------------------------------------------------------------------ window helpers

        void SetAvatar(Bitmap b) { if (!ReferenceEquals(avatar, b)) Swap(ref avatar, b); }
        static void Swap(ref Bitmap field, Bitmap value) { if (field != null) field.Dispose(); field = value; }

        void PickScreen()
        {
            // The monitor the game is on
            IntPtr fg = Native.GetForegroundWindow();
            screen = (fg != IntPtr.Zero ? Screen.FromHandle(fg) : Screen.PrimaryScreen).Bounds;
            scale = Math.Max(1f, Native.DpiScaleForWindow(fg != IntPtr.Zero ? fg : Handle)) * SizeFactor(cfg.Size);
        }

        static float SizeFactor(int size) { return size <= 0 ? 0.85f : size == 1 ? 1f : 1.25f; }

        void ShowNoActivate()
        {
            Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
            BringTop();
            topmost.Start();
        }

        void BringTop()
        {
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        }

        int S(float v) { return (int)Math.Round(v * scale); }
        static float EaseOut(float x) { x = Math.Max(0, Math.Min(1, x)); return 1 - (1 - x) * (1 - x) * (1 - x); }
        static float EaseIn(float x) { x = Math.Max(0, Math.Min(1, x)); return x * x * x; }

        void Frame()
        {
            try { NextFrame(); }
            catch (Exception ex)
            {
                // Never get stuck half way: the next notification must be able to show
                Log.Write("Card could not be drawn: " + ex.GetType().Name);
                HideNow();
            }
        }

        void NextFrame()
        {
            float t = (float)(DateTime.Now - phaseStart).TotalSeconds;
            switch (mode)
            {
                case Mode.In:
                    if (t >= InSec) { mode = Mode.Hold; phaseStart = DateTime.Now; RenderCard(1, 1); }
                    else RenderCard(EaseOut(t / InSec), EaseOut(t / 0.25f));
                    return;
                case Mode.Hold:
                    if (t >= cfg.Seconds) { mode = Mode.Out; phaseStart = DateTime.Now; return; }
                    // Glass follows the game behind it at about 12 fps; a solid card is drawn once
                    if (cfg.Style == CardStyle.Glass && backdrop == null && (DateTime.Now - lastRender).TotalMilliseconds >= 80) RenderCard(1, 1);
                    return;
                case Mode.Out:
                    if (t < OutSec) { float k = EaseIn(t / OutSec); RenderCard(1 - k, 1 - k); return; }
                    anim.Stop();
                    RestoreBase();
                    Swap(ref backdrop, null);
                    if (cfg.Badge && pending > 0) { mode = Mode.Badge; PickScreen(); RenderBadge(); }
                    else HideNow();
                    return;
            }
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

        static readonly Color SolidFill = Color.FromArgb(250, 0x1B, 0x2A, 0x31);

        /// <param name="slide">0 = off screen, 1 = in place</param>
        void RenderCard(float slide, float alpha)
        {
            if (screen.Width == 0) PickScreen();
            TextRun.Trim();
            string head, line;
            bool names = NameAllowed;
            CardText(toast, cfg.Content, names, out head, out line);
            bool showSource = head != toast.Source;

            using (var fHead = new Font("Segoe UI Semibold", 18f * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fLine = new Font("Segoe UI", 15f * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fSource = new Font("Segoe UI", 12.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                int pad = S(14), pic = S(50), gap = S(14), maxText = S(350);
                float srcW = showSource ? Measure(toast.Source, fSource) + S(18) : 0;
                var headRun = TextRun.Make(head, fHead, 600, Color.White, maxText - srcW, scale);
                var lineRun = TextRun.Make(line, fLine, 400, Color.FromArgb(225, 255, 255, 255), maxText, scale);
                int W = Math.Max(S(290), (int)(pad + pic + gap + Math.Max(headRun.Width + srcW, lineRun.Width) + S(20)));
                int H = pic + pad * 2, sh = S(22);
                float radius = S(16);

                bool top = cfg.Position <= CardPosition.TopRight;
                int side = (int)cfg.Position % 3, margin = S(24);
                int x = side == 0 ? screen.Left + margin : side == 1 ? screen.Left + (screen.Width - W) / 2 : screen.Right - W - margin;
                int yEnd = top ? screen.Top + margin : screen.Bottom - H - S(56);
                int yStart = top ? screen.Top - H - sh : screen.Bottom + sh;
                int y = (int)Math.Round(yStart + (yEnd - yStart) * slide);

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
                                using (var glass = Glass(new Rectangle(x, y, W, H)))
                                using (var tb = new TextureBrush(glass)) { tb.TranslateTransform(card.X, card.Y); g.FillPath(tb, path); }
                            else using (var br = new SolidBrush(SolidFill)) g.FillPath(br, path);
                            using (var pen = new Pen(Color.FromArgb(cfg.Style == CardStyle.Glass ? 90 : 45, 255, 255, 255), Math.Max(1f, scale))) g.DrawPath(pen, path);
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
                            using (var br = new SolidBrush(Color.FromArgb(185, 255, 255, 255)))
                                g.DrawString(toast.Source, fSource, br, card.Right - srcW - S(2) + S(6), card.Y + S(19), StringFormat.GenericTypographic);
                    }
                    Present(bmp, x - sh, y - sh, (byte)(255 * Math.Max(0, Math.Min(1, alpha))));
                }
            }
            lastRender = DateTime.Now;
        }

        /// <summary>The screen behind the card, blurred and darkened enough for white text on any scene.</summary>
        Bitmap Glass(Rectangle r)
        {
            int w = r.Width, h = r.Height, dw = Math.Max(2, w / 12), dh = Math.Max(2, h / 12);
            var res = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            var vis = Rectangle.Intersect(r, screen);
            using (var cap = new Bitmap(w, h, PixelFormat.Format32bppRgb))
            using (var small = new Bitmap(dw, dh, PixelFormat.Format32bppRgb))
            {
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
                using (var g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.DrawImage(cap, new Rectangle(0, 0, dw, dh));
                }
                using (var g = Graphics.FromImage(res))
                using (var ia = new ImageAttributes())
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    ia.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(small, new Rectangle(-2, -2, w + 4, h + 4), 0, 0, dw, dh, GraphicsUnit.Pixel, ia);
                    using (var br = new SolidBrush(Color.FromArgb(135, 0x14, 0x20, 0x26))) g.FillRectangle(br, 0, 0, w, h);
                }
            }
            return res;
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

        // ------------------------------------------------------------------ badge

        void RenderBadge()
        {
            if (screen.Width == 0) PickScreen();
            TextRun.Trim();
            bool names = NameAllowed && badgeName.Length > 0;
            string name = names ? badgeName : Lang.T("badge.unread");
            using (var f = new Font("Segoe UI Semibold", 13.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                var nameRun = TextRun.Make(name, f, 600, Color.White, S(180), 0);
                string num = pending > 99 ? "99+" : pending.ToString(CultureInfo.InvariantCulture);
                int H = S(36), pad = S(4), numW = Math.Max(S(20), (int)Measure(num, f) + S(12));
                int W = (int)(H + S(6) + nameRun.Width + S(10) + numW + S(8));
                using (var bmp = new Bitmap(W + pad * 2, H + pad * 2, PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        var r = new RectangleF(pad, pad, W, H);
                        using (var p = Round(r, H / 2f))
                        using (var br = new SolidBrush(SolidFill)) g.FillPath(br, p);
                        Avatars.Draw(g, new RectangleF(r.X + S(4), r.Y + S(4), H - S(8), H - S(8)), names ? badgeAvatar : null, name);
                        float ty = r.Y + (H - f.Height) / 2f;
                        nameRun.Draw(g, r.X + H + S(6), ty);
                        var nr = new RectangleF(r.Right - numW - S(8), r.Y + S(8), numW, H - S(16));
                        using (var p = Round(nr, nr.Height / 2))
                        using (var br = new SolidBrush(Color.FromArgb(0xFF, 0xC4, 0x4D))) g.FillPath(br, p);
                        using (var br = new SolidBrush(Color.FromArgb(0x1B, 0x2A, 0x31)))
                        using (var sf = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                            g.DrawString(num, f, br, nr, sf);
                    }
                    // Keep clear of a card that is set to the top right
                    Present(bmp, screen.Right - bmp.Width - S(20), screen.Top + S(20), 235);
                }
            }
        }

        // ------------------------------------------------------------------ text

        /// <summary>One line of text, cut to a width. Uses DirectWrite when it has emoji, because GDI+ cannot draw them.</summary>
        class TextRun
        {
            static readonly Dictionary<string, TextRun> cache = new Dictionary<string, TextRun>();
            string text; float size; string family; Color color; Bitmap img; float shadow;
            public float Width;

            public static TextRun Make(string s, Font f, int weight, Color c, float max, float shadowPx)
            {
                string key = s + "\u0001" + f.Name + f.Size + "|" + c.ToArgb() + "|" + (int)max + "|" + shadowPx;
                TextRun r;
                if (cache.TryGetValue(key, out r)) return r;
                r = new TextRun { size = f.Size, family = f.Name, color = c, shadow = shadowPx };
                if (s.Length > 300) s = s.Substring(0, 300);
                if (EmojiText.NeedsColor(s)) r.MakeImage(s, weight, max);
                if (r.img == null)
                {
                    s = Plain(s);
                    r.text = Fit(s, x => Measure(x, f), max);
                    r.Width = Measure(r.text, f);
                }
                cache[key] = r;
                return r;
            }

            /// <summary>Call before building a card, never in between: runs in use must keep their pictures.</summary>
            public static void Trim()
            {
                if (cache.Count <= 24) return;
                foreach (var o in cache.Values) if (o.img != null) o.img.Dispose();
                cache.Clear();
            }

            void MakeImage(string s, int weight, float max)
            {
                Bitmap best = null;
                Fit(s, x =>
                {
                    int w;
                    var b = EmojiText.Render(x, size, weight, color, shadow, out w);
                    if (b == null) return 0;
                    if (w <= max || best == null) { if (best != null) best.Dispose(); best = b; } else b.Dispose();
                    return w;
                }, max);
                img = best;
                if (img != null) Width = img.Width - 2;
            }

            /// <summary>Longest prefix that fits, found by halving; never cuts an emoji in two.</summary>
            static string Fit(string s, Func<string, float> measure, float max)
            {
                if (measure(s) <= max) return s;
                var cuts = StringInfo.ParseCombiningCharacters(s);
                int lo = 0, hi = cuts.Length - 1;
                string res = "…";
                while (lo <= hi)
                {
                    int mid = (lo + hi) / 2;
                    string t = s.Substring(0, cuts[mid]).TrimEnd() + "…";
                    if (measure(t) <= max) { res = t; lo = mid + 1; } else hi = mid - 1;
                }
                return res;
            }

            public void Draw(Graphics g, float x, float y)
            {
                if (img != null) { g.DrawImageUnscaled(img, (int)Math.Round(x - 2), (int)Math.Round(y - 2)); return; }
                using (var f = new Font(family, size, FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    if (shadow > 0) using (var br = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) g.DrawString(text, f, br, x, y + shadow, StringFormat.GenericTypographic);
                    using (var br = new SolidBrush(color)) g.DrawString(text, f, br, x, y, StringFormat.GenericTypographic);
                }
            }
        }

        /// <summary>Drops characters GDI+ would draw as empty boxes.</summary>
        static string Plain(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s)
            {
                if (char.IsSurrogate(ch) || ch == '\u200D' || (ch >= '\uFE00' && ch <= '\uFE0F')) continue;
                var cat = char.GetUnicodeCategory(ch);
                if (cat == UnicodeCategory.OtherSymbol || cat == UnicodeCategory.Format || cat == UnicodeCategory.PrivateUse) continue;
                sb.Append(ch);
            }
            string r = sb.ToString().Trim();
            return r.Length == 0 ? "…" : r;
        }

        static readonly Graphics MeasureG = Graphics.FromImage(new Bitmap(1, 1));
        static float Measure(string s, Font f)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            MeasureG.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var sf = new StringFormat(StringFormat.GenericTypographic))
            {
                sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                return MeasureG.MeasureString(s, f, 100000, sf).Width;
            }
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
            captureProtected = true;
            screen = area;
            scale = SizeFactor(s.Size) * 1.25f;
            Swap(ref backdrop, scene == null ? null : (Bitmap)scene.Clone());
            debugG = g; debugOrigin = area.Location;
            RenderCard(1, 1);
            debugG = null;
        }

        void Present(Bitmap bmp, int x, int y, byte alpha)
        {
            if (debugG != null) { debugG.DrawImageUnscaled(bmp, x - debugOrigin.X, y - debugOrigin.Y); return; }
            IntPtr screenDc = Native.GetDC(IntPtr.Zero), memDc = Native.CreateCompatibleDC(screenDc);
            IntPtr hBmp = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                old = Native.SelectObject(memDc, hBmp);
                var size = new Native.SIZE(bmp.Width, bmp.Height);
                var src = new Native.POINT(0, 0);
                var dst = new Native.POINT(x, y);
                var blend = new Native.BLENDFUNCTION { BlendOp = Native.AC_SRC_OVER, SourceConstantAlpha = alpha, AlphaFormat = Native.AC_SRC_ALPHA };
                Native.UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, Native.ULW_ALPHA);
            }
            finally
            {
                if (old != IntPtr.Zero) Native.SelectObject(memDc, old);
                if (hBmp != IntPtr.Zero) Native.DeleteObject(hBmp);
                Native.DeleteDC(memDc);
                Native.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        static GraphicsPath Round(RectangleF r, float rad)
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
