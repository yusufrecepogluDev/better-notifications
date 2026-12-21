using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>
    /// Edge effect: one to two seconds of heat shimmer moving in from all four screen edges. During a call it comes back
    /// in pulses until the call is over.
    ///
    /// It is real refraction: the edge strips are captured (BitBlt), bent by a wave function and
    /// drawn again. The windows are excluded from capture (WDA_EXCLUDEFROMCAPTURE), so
    ///   1) our own output never ends up in the next capture (no feedback),
    ///   2) streams and recordings never see the effect.
    /// Only the strips are processed, on a few cores at low priority, and memory is freed when it ends.
    /// </summary>
    class HazeEffect : IDisposable
    {
        const float DurationSec = 1.6f;
        const int FrameMs = 30;       // about 30 fps: smooth without taking CPU/GPU from the game
        const int RestMs = 450;       // between two pulses; nothing is read or drawn then

        readonly EdgeWindow[] edges = new EdgeWindow[4];
        readonly Timer timer = new Timer();
        readonly Stopwatch clock = new Stopwatch();
        Rectangle mon;
        Dib screen;        // only the edges of it are ever filled in
        int turn, margin;  // which strips are read next; how far the bending reaches past a strip
        float scale = 1f, amp, glow;
        int depthX, depthY;
        float[] rowA, rowB, colA, colB, curtain, hue, ray, vprof;
        bool running, again;
        double before;     // length of the pulses so far, so the waves do not start the same way each time

        public bool Supported { get; private set; }

        public HazeEffect()
        {
            timer.Interval = FrameMs;
            timer.Tick += delegate { Tick(); };
            for (int i = 0; i < 4; i++) { edges[i] = new EdgeWindow(); var h = edges[i].Handle; }
            Supported = OverlayForm.CaptureSupported && edges[0].Excluded;
            if (!Supported) Log.Write("Edge effect off: this Windows version cannot exclude windows from capture.");
        }

        /// <summary>No more pulses. The one on the screen fades out by itself.</summary>
        public void Finish() { again = false; }

        /// <param name="strength">0 light, 1 medium, 2 strong</param>
        /// <param name="repeat">keep pulsing until Finish or Stop</param>
        public void Play(Rectangle monitor, float dpiScale, int strength, bool repeat = false)
        {
            if (!Supported) return;
            SetUp(monitor, dpiScale, strength);
            running = true;
            again = repeat;
            before = 0;
            clock.Restart();
            Tick();
            ShowEdges();
            timer.Start();
        }

        void ShowEdges()
        {
            IntPtr below = LayeredForm.RaiseShown();
            foreach (var e in edges) e.ShowNoActivate(below);
        }

        void SetUp(Rectangle monitor, float dpiScale, int strength)
        {
            Stop();
            mon = monitor;
            scale = Math.Max(1f, dpiScale);
            int minSide = Math.Min(mon.Width, mon.Height);
            depthY = (int)(minSide * 0.10f);   // top/bottom: heat
            depthX = (int)(minSide * 0.18f);   // left/right: deeper, northern lights
            amp = (strength <= 0 ? 4.5f : strength == 1 ? 7.5f : 11.5f) * scale;
            glow = strength <= 0 ? 0.6f : strength == 1 ? 0.8f : 1f;

            rowA = new float[mon.Height]; rowB = new float[mon.Height];
            colA = new float[mon.Width]; colB = new float[mon.Width];
            curtain = new float[mon.Height]; hue = new float[mon.Height]; vprof = new float[mon.Height]; ray = new float[mon.Width];

            var top = new Rectangle(mon.X, mon.Y, mon.Width, depthY);
            var bottom = new Rectangle(mon.X, mon.Bottom - depthY, mon.Width, depthY);
            var left = new Rectangle(mon.X, mon.Y + depthY, depthX, mon.Height - 2 * depthY);
            var right = new Rectangle(mon.Right - depthX, mon.Y + depthY, depthX, mon.Height - 2 * depthY);
            Rectangle[] rects = { top, bottom, left, right };
            screen = new Dib(mon.Width, mon.Height);
            margin = (int)Math.Ceiling(amp * 2.4f) + 2;
            turn = 0;
            for (int i = 0; i < 4; i++) edges[i].Prepare(rects[i], mon);
        }

        public void Stop()
        {
            timer.Stop();
            timer.Interval = FrameMs;
            again = false;
            if (!running) return;
            running = false;
            Release();
        }

        void Release()
        {
            foreach (var e in edges) e.Release();
            if (screen != null) { screen.Dispose(); screen = null; }
        }

        void Tick()
        {
            if (!running) return;
            double el = clock.Elapsed.TotalSeconds;
            if (timer.Interval == RestMs)       // the rest is over
            {
                if (!again) { Stop(); return; }
                timer.Interval = FrameMs;
                before += el;
                clock.Restart();
                ShowEdges();      // on top again, whatever came up meanwhile
                el = 0;
            }
            else if (el >= DurationSec)
            {
                if (!again) { Stop(); return; }
                RenderAt(DurationSec, true);        // fully clear
                timer.Interval = RestMs;
                return;
            }
            RenderAt(el, true);
        }

        void RenderAt(double el, bool present)
        {
            float t = (float)(el / DurationSec);
            float tau = (float)(before + el);
            float k = 1f / scale;

            var f = new HazeFrame();
            // Envelope: arrives fast, fades slowly
            f.A = Smooth(0f, 0.18f, t) * (1f - Smooth(0.5f, 1f, t));
            // The northern lights arrive a little softer and stay a little longer
            f.Aurora = glow * Smooth(0f, 0.25f, t) * (1f - Smooth(0.62f, 1f, t));
            // The wave moves inward from the edge (0..1 of the strip depth)
            f.ReachN = 0.3f + 0.7f * EaseOut(Math.Min(1f, t / 0.5f));
            f.Amp = amp;
            f.InvDX = 1f / Math.Max(1, depthX);
            f.InvDY = 1f / Math.Max(1, depthY);
            f.RowA = rowA; f.RowB = rowB; f.ColA = colA; f.ColB = colB;
            f.Curtain = curtain; f.Hue = hue; f.Ray = ray; f.VProf = vprof;

            // Separable wave tables, so there is no sin() per pixel.
            // Phase = k*y + w*time: the waves drift UP, like rising hot air.
            for (int y = 0; y < rowA.Length; y++)
            {
                rowA[y] = 0.7f * (float)Math.Sin(y * 0.052f * k + tau * 11f) + 0.3f * (float)Math.Sin(y * 0.021f * k - tau * 6.3f);
                rowB[y] = (float)Math.Sin(y * 0.033f * k + tau * 8.1f);
                // Curtain of light: wavy reach, colour shifting along it, thin rays
                curtain[y] = 0.70f + 0.20f * (float)Math.Sin(y * 0.0085f * k + tau * 1.7f) + 0.10f * (float)Math.Sin(y * 0.023f * k - tau * 2.9f);
                hue[y] = 0.5f + 0.5f * (float)Math.Sin(y * 0.0055f * k + tau * 1.3f);
                // Vertical intensity: areas that slowly brighten and fade along the curtain
                vprof[y] = 0.55f + 0.30f * (float)Math.Sin(y * 0.0042f * k + tau * 0.9f) + 0.15f * (float)Math.Sin(y * 0.011f * k - tau * 1.6f);
            }
            for (int x = 0; x < colA.Length; x++)
            {
                colA[x] = (float)Math.Sin(x * 0.047f * k + tau * 7.3f);
                colB[x] = (float)Math.Sin(x * 0.029f * k - tau * 5.1f);
                // VERTICAL rays: bright lines of varying width that drift slowly
                float r1 = (float)Math.Sin(x * 0.085f * k + tau * 1.4f + 2.4f * (float)Math.Sin(x * 0.019f * k + tau * 0.5f));
                float r2 = (float)Math.Sin(x * 0.031f * k - tau * 0.8f);
                float r3 = (float)Math.Sin(x * 0.21f * k + tau * 2.2f + 1.3f * (float)Math.Sin(x * 0.043f * k - tau * 0.7f));
                float rv = 0.5f + 0.5f * r1, rf = 0.5f + 0.5f * r3;
                // wide beams + thin rays
                ray[x] = 0.22f + 0.45f * rv * rv + 0.23f * rf * rf + 0.10f * (0.5f + 0.5f * r2);
            }

            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            try
            {
                // Reading the screen makes the graphics card wait, which the game feels. So after the first frame only two
                // of the four strips are read at a time; the waves still move in every frame.
                for (int i = 0; i < 4 && present; i++)
                {
                    if (turn > 0 && i / 2 != turn % 2) continue;
                    var c = Rectangle.Inflate(edges[i].Rect, margin, margin);
                    c.Intersect(mon);
                    Native.BitBlt(screen.Dc, c.X - mon.X, c.Y - mon.Y, c.Width, c.Height, screenDc, c.X, c.Y, Native.SRCCOPY);
                }
                turn++;
                Native.GdiFlush();
                foreach (var e in edges) e.Process(f, screen);
                if (present) foreach (var e in edges) e.Present(screenDc);
            }
            finally { Native.ReleaseDC(IntPtr.Zero, screenDc); }

        }

        /// <summary>Developer tool: draws one moment of the effect onto a picture. Nothing appears on the screen.
        /// (The real effect is excluded from capture, so a normal screenshot does not show it.)</summary>
        public void Compose(Bitmap scene, float dpiScale, int strength, double atSec)
        {
            SetUp(new Rectangle(0, 0, scene.Width, scene.Height), dpiScale, strength);
            using (var b = new Bitmap(screen.W, screen.H, screen.W * 4, System.Drawing.Imaging.PixelFormat.Format32bppRgb, screen.Bits))
            using (var g = Graphics.FromImage(b)) g.DrawImage(scene, 0, 0, scene.Width, scene.Height);
            RenderAt(atSec, false);
            using (var g = Graphics.FromImage(scene)) foreach (var e in edges) e.DrawTo(g, Point.Empty);
            Release();
        }

        static float Smooth(float e0, float e1, float x)
        {
            float t = Math.Max(0f, Math.Min(1f, (x - e0) / (e1 - e0)));
            return t * t * (3 - 2 * t);
        }

        static float EaseOut(float x) { return 1 - (1 - x) * (1 - x) * (1 - x); }

        public void Dispose()
        {
            Stop();
            foreach (var e in edges) e.Dispose();
            timer.Dispose();
        }
    }

    /// <summary>Effect parameters of one frame, shared by all edge windows.</summary>
    class HazeFrame
    {
        public float A, Aurora, ReachN, Amp, InvDX, InvDY;
        public float[] RowA, RowB, ColA, ColB, Curtain, Hue, Ray, VProf;
    }

    /// <summary>32-bit top-down GDI bitmap with direct memory access.</summary>
    sealed class Dib : IDisposable
    {
        public readonly IntPtr Dc, HBmp, Bits;
        readonly IntPtr old;
        public readonly int W, H;

        public Dib(int w, int h)
        {
            W = w; H = h;
            Dc = Native.CreateCompatibleDC(IntPtr.Zero);
            var bih = new Native.BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            IntPtr bits;
            HBmp = Native.CreateDIBSection(Dc, ref bih, 0, out bits, IntPtr.Zero, 0);
            Bits = bits;
            old = Native.SelectObject(Dc, HBmp);
        }

        public void Dispose()
        {
            Native.SelectObject(Dc, old);
            Native.DeleteObject(HBmp);
            Native.DeleteDC(Dc);
        }
    }

    /// <summary>Shows one edge strip. Click-through, never focused, excluded from capture.</summary>
    class EdgeWindow : Form
    {
        Rectangle rect, mon;
        Dib dst;
        static readonly ParallelOptions Few = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 4) };     // the rest stays with the game

        public bool Excluded { get; private set; }
        public Rectangle Rect { get { return rect; } }

        public void DrawTo(Graphics g, Point origin)
        {
            if (dst == null) return;
            using (var b = new Bitmap(dst.W, dst.H, dst.W * 4, System.Drawing.Imaging.PixelFormat.Format32bppPArgb, dst.Bits))
                g.DrawImage(b, rect.X - origin.X, rect.Y - origin.Y);
        }

        public EdgeWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Text = "Better Notifications effect";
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

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // This window must ALWAYS be excluded from capture, or it would capture and bend its own output forever.
            uint cur;
            Excluded = Native.SetWindowDisplayAffinity(Handle, Native.WDA_EXCLUDEFROMCAPTURE)
                       && Native.GetWindowDisplayAffinity(Handle, out cur) && cur == Native.WDA_EXCLUDEFROMCAPTURE;
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x84, HTTRANSPARENT = -1, WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
            if (m.Msg == WM_NCHITTEST) { m.Result = (IntPtr)HTTRANSPARENT; return; }
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
            base.WndProc(ref m);
        }

        public void Prepare(Rectangle r, Rectangle monitor)
        {
            Release();
            rect = r; mon = monitor;
            if (rect.Width <= 0 || rect.Height <= 0) return;
            dst = new Dib(rect.Width, rect.Height);
        }

        public unsafe void Process(HazeFrame f, Dib src)
        {
            if (dst == null) return;
            IntPtr sBits = src.Bits, dBits = dst.Bits;
            int sw = src.W, sh = src.H, rw = rect.Width;
            int baseX = rect.X - mon.X, baseY = rect.Y - mon.Y;
            int monW = mon.Width, monH = mon.Height;
            float maxX = sw - 1.001f, maxY = sh - 1.001f;
            float reachN = f.ReachN, invReach = 1f / Math.Max(0.001f, f.ReachN);
            float A = f.A, aur = f.Aurora, amp = f.Amp, invDX = f.InvDX, invDY = f.InvDY;
            float[] rowA = f.RowA, rowB = f.RowB, colA = f.ColA, colB = f.ColB, curtain = f.Curtain, hue = f.Hue, ray = f.Ray, vprof = f.VProf;
            float foldAmp = 0.22f / invDX;  // the curtain's own slow sway: about 22% of the strip depth
            float sideAmp = amp * 1.5f;     // the heat bends a little more at the sides

            // Layers, bottom to top:
            //   1) the screen
            //   2) northern lights: left and right only, full height
            //   3) heat: all four edges; at the sides exactly as deep as the lights
            // The heat is the TOP layer, so it bends everything below it (screen and lights) in the SAME way:
            // for each pixel find the bent point P' first, then read both lower layers at P'.
            // The bending and the lights change slowly from pixel to pixel, so they are worked out once per 2 x 2 block.
            Parallel.For(0, (rect.Height + 1) / 2, Few, half =>
            {
                int row = half * 2, rows = Math.Min(2, rect.Height - row);
                uint* S = (uint*)sBits;
                uint* O = (uint*)dBits + row * rw;
                int sy = baseY + row;
                float ra = rowA[sy], rb = rowB[sy];
                float ny = Math.Min(sy, monH - 1 - sy) * invDY;           // normalised distance to top/bottom edge
                float Itb = 0f;
                if (ny < reachN) { float q = 1f - ny * invReach; Itb = A * q * q * (3f - 2f * q); }
                fixed (float* pColA = colA, pColB = colB, pCurtain = curtain, pHue = hue, pRay = ray, pProf = vprof)
                for (int col = 0; col < rw; col += 2)
                {
                    int cols = Math.Min(2, rw - col);
                    int sx = baseX + col;
                    float nx = Math.Min(sx, monW - 1 - sx) * invDX;        // normalised distance to left/right edge

                    // ---------- layer 3: heat (how much to bend)
                    float Isd = 0f;
                    if (nx < reachN) { float q = 1f - nx * invReach; Isd = A * q * (2f - q); }   // fuller toward the inside at the sides
                    float I = Itb > Isd ? Itb : Isd;
                    float tb = Itb + Isd > 0.0001f ? Itb / (Itb + Isd) : 0f;  // share of top/bottom (for the orange tint)

                    float wvx = ra + 0.5f * pColB[sx];
                    float wvy = pColA[sx] + 0.5f * rb;
                    float k2 = amp + (sideAmp - amp) * (1f - tb);
                    float dx = I * k2 * wvx, dy = I * k2 * 0.6f * wvy;

                    // ---------- layer 2: northern lights, read at the bent point P'
                    float gl = 0f, cR = 0f, cG = 0f, cB = 0f;
                    if (aur > 0.001f && nx < reachN + 0.5f)      // the sway and the bending move them by less than half a strip
                    {
                        float px = sx + dx, py = sy + dy;
                        int ay = (int)py; if (ay < 0) ay = 0; else if (ay >= monH) ay = monH - 1;
                        // the curtain's own slow sideways sway, independent of the heat
                        float axf = px + (pHue[ay] - 0.5f) * foldAmp;
                        int ax = (int)axf; if (ax < 0) ax = 0; else if (ax >= monW) ax = monW - 1;
                        float nxa = Math.Min(axf, monW - 1 - axf) * invDX;
                        if (nxa < 0f) nxa = 0f;
                        float cr = reachN * pCurtain[ay];
                        if (nxa < cr)
                        {
                            float pr = 1f - nxa / cr;
                            float pp = 1f - (1f - pr) * (1f - pr);
                            gl = aur * pp * pRay[ax] * pProf[ay];
                            if (gl > 1f) gl = 1f;
                            float hz = pHue[ay];
                            cR = 30f + 60f * hz * hz; cG = 235f - 120f * hz; cB = 205f + 50f * hz;
                        }
                    }

                    if (I < 0.004f && gl < 0.004f)
                    {
                        for (int j = 0; j < rows; j++) for (int i = 0; i < cols; i++) O[j * rw + col + i] = 0;
                        continue;
                    }

                    // The lights as fixed-point factors: 255 - (255 - c) * keep
                    int keepR = 256 - (int)(cR * gl * 256f / 255f), keepG = 256 - (int)(cG * gl * 256f / 255f), keepB = 256 - (int)(cB * gl * 256f / 255f);
                    int warm = (int)(I * 26f * tb);             // the heat's own faint orange glow: top/bottom only
                    // Opacity: full where the effect is, blending into the real screen at the inner end
                    float af = I * 2.4f, ag = gl * 2.2f;
                    if (ag > af) af = ag;
                    int al = (int)(af * 255f);
                    if (al > 255) al = 255;
                    int mul = al + (al >> 7);       // 0..256

                    // ---------- layer 1: the screen, at the bent point P'
                    for (int j = 0; j < rows; j++)
                        for (int i = 0; i < cols; i++)
                        {
                            float fx = sx + i + dx;
                            float fy = sy + j + dy;
                            if (fx < 0) fx = 0; else if (fx > maxX) fx = maxX;
                            if (fy < 0) fy = 0; else if (fy > maxY) fy = maxY;
                            int x0 = (int)fx, y0 = (int)fy;
                            uint wx = (uint)((fx - x0) * 256), wy = (uint)((fy - y0) * 256);
                            uint* p0 = S + y0 * sw + x0;
                            // Red and blue in one go, green in the other
                            uint c00 = p0[0], c10 = p0[1], c01 = p0[sw], c11 = p0[sw + 1], ux = 256 - wx, uy = 256 - wy;
                            uint rbT = (((c00 & 0xFF00FF) * ux + (c10 & 0xFF00FF) * wx) >> 8) & 0xFF00FF;
                            uint rbB = (((c01 & 0xFF00FF) * ux + (c11 & 0xFF00FF) * wx) >> 8) & 0xFF00FF;
                            uint gT = ((c00 >> 8 & 0xFF) * ux + (c10 >> 8 & 0xFF) * wx) >> 8, gB = ((c01 >> 8 & 0xFF) * ux + (c11 >> 8 & 0xFF) * wx) >> 8;
                            uint mix = ((rbT * uy + rbB * wy) >> 8) & 0xFF00FF;
                            int r = (int)(mix >> 16), g = (int)((gT * uy + gB * wy) >> 8), b = (int)(mix & 0xFF);

                            // screen + lights ("screen" blend: brightens like light, never covers)
                            if (gl > 0f)
                            {
                                r = 255 - ((255 - r) * keepR >> 8);
                                g = 255 - ((255 - g) * keepG >> 8);
                                b = 255 - ((255 - b) * keepB >> 8);
                            }
                            if (warm > 0)
                            {
                                r += ((255 - r) * warm) >> 8;
                                g += ((170 - g) * warm) >> 8;
                                b += ((90 - b) * warm) >> 8;
                            }
                            O[j * rw + col + i] = ((uint)al << 24) | ((uint)(r * mul >> 8) << 16) | ((uint)(g * mul >> 8) << 8) | (uint)(b * mul >> 8);
                        }
                }
            });
        }

        public void Present(IntPtr screenDc)
        {
            if (dst == null) return;
            var size = new Native.SIZE(rect.Width, rect.Height);
            var srcPt = new Native.POINT(0, 0);
            var pos = new Native.POINT(rect.X, rect.Y);
            var blend = new Native.BLENDFUNCTION { BlendOp = Native.AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = Native.AC_SRC_ALPHA };
            Native.UpdateLayeredWindow(Handle, screenDc, ref pos, ref size, dst.Dc, ref srcPt, 0, ref blend, Native.ULW_ALPHA);
        }

        /// <param name="below">the window to go right under, or zero for the very top</param>
        public void ShowNoActivate(IntPtr below)
        {
            if (dst == null) return;
            const uint stay = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;
            // On top of everything but our own windows: a card that is still up must not be bent or covered.
            // The place is taken before the window shows, so not even one frame is drawn over the card.
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, stay);
            if (below != IntPtr.Zero) Native.SetWindowPos(Handle, below, 0, 0, 0, 0, stay);
            Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
        }

        public void Release()
        {
            if (IsHandleCreated) Native.ShowWindow(Handle, Native.SW_HIDE);
            if (dst != null) { dst.Dispose(); dst = null; }
        }
    }
}
