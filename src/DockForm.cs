using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>Where the dock may be: the main screen, the line it stands on, and the scale there.</summary>
    struct DockPlace { public Rectangle Screen; public int Left, Right, Floor; public float K; }

    /// <summary>The places of the icons, in pixels of the dock. Pure.</summary>
    sealed class DockLayout
    {
        public const float Radius = 16;
        static readonly int[] Icons = { 32, 40, 52 };

        public Size Size;
        public int Icon;                    // pixels
        public Rectangle[] Cells = new Rectangle[0];
        public Rectangle Line;              // between the pins and the rest, or empty
        public float K;

        /// <param name="room">widest it may be; with too many apps the icons get smaller, and what still does not fit is left out at the end</param>
        public static DockLayout Make(int pins, int others, int size, float k, int room, bool rtl)
        {
            int all = pins + others, pad = IslandLayout.S(8, k), line = pins > 0 && others > 0 ? IslandLayout.S(13, k) : 0, gap = IslandLayout.S(10, k);
            int icon = IslandLayout.S(Icons[Math.Max(0, Math.Min(2, size))], k), least = IslandLayout.S(20, k);
            int free = room - 2 * pad - line;
            if (all > 0 && all * (icon + gap) > free) { gap = IslandLayout.S(6, k); icon = Math.Max(least, Math.Min(icon, free / all - gap)); }
            int cell = icon + gap, fit = Math.Max(0, Math.Min(all, free / cell)), h = icon + IslandLayout.S(18, k);
            if (fit <= pins) line = 0;
            var l = new DockLayout { K = k, Icon = icon, Cells = new Rectangle[fit], Size = new Size(2 * pad + line + Math.Max(1, fit) * cell, h) };
            for (int i = 0; i < fit; i++)
            {
                int x = pad + i * cell + (i >= pins ? line : 0);
                l.Cells[i] = new Rectangle(rtl ? l.Size.Width - x - cell : x, 0, cell, h);
            }
            if (line > 0)
            {
                int x = pad + pins * cell + line / 2, w = Math.Max(1, (int)k);
                l.Line = new Rectangle(rtl ? l.Size.Width - x - w : x, IslandLayout.S(12, k), w, h - IslandLayout.S(24, k));
            }
            return l;
        }

        /// <returns>-1 beside the icons</returns>
        public int At(Point p) { for (int i = 0; i < Cells.Length; i++) if (Cells[i].Contains(p)) return i; return -1; }

        /// <summary>Between which pins something is dropped: how many of them come before it.</summary>
        public int Before(int x, int pins, bool rtl)
        {
            int n = 0;
            for (int i = 0; i < pins && i < Cells.Length; i++) { int c = Cells[i].X + Cells[i].Width / 2; if (rtl ? x < c : x > c) n++; }
            return n;
        }

        public Rectangle Picture(int i) { var c = Cells[i]; return new Rectangle(c.X + (c.Width - Icon) / 2, IslandLayout.S(7, K), Icon, Icon); }
    }

    /// <summary>A window of the dock: on top, never active, not in Alt+Tab, and without a timer of its own.</summary>
    abstract class DockLayer : LayeredForm
    {
        bool secret;
        /// <summary>Left out of screen capture, as the rest of the app. Also before the window exists.</summary>
        public bool Secret { set { secret = value; Protect(value); } }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Protect(secret); }

        /// <summary>It needs the UI's kind of thread. Without it everything else still works.</summary>
        protected void TakeDrops()
        {
            if (System.Threading.Thread.CurrentThread.GetApartmentState() != System.Threading.ApartmentState.STA) return;
            try { AllowDrop = true; } catch (InvalidOperationException ex) { Log.Write("Files cannot be dropped onto the dock: " + ex.GetType().Name); }
        }

        public bool Up { get; private set; }

        public void OnTop() { if (Up) Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE); }

        protected void Put(Surface pic, Rectangle at, bool clicks)
        {
            if (!IsHandleCreated) CreateHandle();
            pic.G.Flush(FlushIntention.Sync);
            IntPtr dc = Native.GetDC(IntPtr.Zero);
            try { Present(dc, pic.Dc, at.Width, at.Height, at.X, at.Y, 255); } finally { Native.ReleaseDC(IntPtr.Zero, dc); }
            Clickable = clicks;
            if (Up) return;
            Up = true;
            Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
            OnTop();
        }

        public virtual void Off()
        {
            if (!Up) return;
            Up = false;
            Native.ShowWindow(Handle, Native.SW_HIDE);
        }

        public static void Back(Graphics g, float w, float h, float radius, float k, bool standing)
        {
            float line = Math.Max(1f, k), more = standing ? radius + 2 * line : 0;       // the lower corners are past the end of the picture
            using (var p = Round(new RectangleF(0, 0, w, h + more), radius)) using (var b = new SolidBrush(Color.FromArgb(243, 13, 13, 16))) g.FillPath(b, p);
            using (var p = Round(new RectangleF(line / 2, line / 2, w - line, h + more - line), radius - line / 2))
            using (var light = new LinearGradientBrush(new RectangleF(0, -1, w, h + 2), Color.FromArgb(74, 255, 255, 255), Color.FromArgb(24, 255, 255, 255), 90f) { WrapMode = WrapMode.TileFlipXY })
            using (var pen = new Pen(light, line)) g.DrawPath(pen, p);
        }
    }

    /// <summary>
    /// A strip at the edge, all but invisible, that notices the mouse. From then on it lets everything through, so that no click is
    /// lost on it, and it is told again when the mouse has left.
    /// </summary>
    sealed class DockStrip : DockLayer
    {
        Surface pic;
        public Rectangle Zone { get; private set; }
        public event Action Touched;
        public DockStrip() { TakeDrops(); }

        public void Arm(Rectangle zone)
        {
            if (pic == null || zone.Size != Zone.Size)
            {
                Surface.Drop(ref pic);
                Surface.Ready(ref pic, zone.Width, zone.Height);
                pic.G.CompositingMode = CompositingMode.SourceCopy;
                using (var b = new SolidBrush(Color.FromArgb(1, 0, 0, 0))) pic.G.FillRectangle(b, -1, -1, zone.Width + 2, zone.Height + 2);
            }
            Zone = zone;
            Put(pic, zone, true);
        }

        void Touch() { if (!Clickable) return; Clickable = false; if (Touched != null) Touched(); }
        protected override void OnMouseMove(MouseEventArgs e) { Touch(); }
        protected override void OnMouseDown(MouseEventArgs e) { Touch(); }
        protected override void OnDragEnter(DragEventArgs e) { e.Effect = DragDropEffects.None; Dragged = true; Touch(); }
        public bool Dragged;       // a file is being dragged, so the button that is down is no reason to stay away
        protected override void Dispose(bool disposing) { if (disposing) Surface.Drop(ref pic); base.Dispose(disposing); }
    }

    /// <summary>The name above an icon. Clicks go through it.</summary>
    sealed class DockLabel : DockLayer
    {
        Surface pic;
        string shown = "";

        public static Size Measure(string text, float k, int room) { return new Size(Math.Min(room, (int)Math.Ceiling(IslandCanvas.TextWidth(text, IslandCanvas.Body, false, k)) + IslandLayout.S(22, k)), IslandLayout.S(28, k)); }

        public static void Draw(Graphics g, string text, Size s, float k)
        {
            Back(g, s.Width, s.Height, 9 * k, k, false);
            new IslandCanvas { G = g, K = k }.Label(text, new Rectangle(IslandLayout.S(10, k), 0, s.Width - 2 * IslandLayout.S(10, k), s.Height), IslandCanvas.Body, false, 240, true);
        }

        public static Rectangle Place(Size s, int middle, int bottom, DockPlace p) { return new Rectangle(Math.Max(p.Left, Math.Min(p.Right - s.Width, middle - s.Width / 2)), bottom - s.Height, s.Width, s.Height); }

        public void Say(string text, int middle, int bottom, DockPlace p)
        {
            var s = Measure(text, p.K, Math.Min(p.Right - p.Left, IslandLayout.S(420, p.K)));
            Surface.Ready(ref pic, s.Width, s.Height);
            Draw(pic.G, text, s, p.K);
            shown = text;
            Put(pic, Place(s, middle, bottom, p), false);
        }

        public string Text_ { get { return Up ? shown : ""; } }
        public override void Off() { base.Off(); Surface.Drop(ref pic); }
        protected override void Dispose(bool disposing) { if (disposing) Surface.Drop(ref pic); base.Dispose(disposing); }
    }

    sealed class DockRow { public string Text; public Action Do; public bool Line; }

    /// <summary>The menu of an icon, and the list of its windows. An ordinary menu would need the keyboard to know when to close; this one closes when the mouse leaves.</summary>
    sealed class DockMenu : DockLayer
    {
        const float RowH = 32, LineH = 9;
        public const int SettleMs = 200;
        Surface pic;
        DockPlace place;
        Rectangle at;
        int hot = -1, down = -1;
        long since;

        public List<DockRow> Rows { get; private set; }
        public string Id { get; private set; }
        public Rectangle Area { get { return Up ? at : Rectangle.Empty; } }
        public event Action MouseGone, MouseHere;

        public static Size Measure(List<DockRow> rows, float k, int room)
        {
            float w = 150 * k, h = 12 * k;
            foreach (var r in rows) { h += (r.Line ? LineH : RowH) * k; if (!r.Line) w = Math.Max(w, IslandCanvas.TextWidth(r.Text, IslandCanvas.Body, false, k) + 34 * k); }
            return new Size((int)Math.Ceiling(Math.Min(w, Math.Min(room, 380 * k))), (int)Math.Ceiling(h));
        }

        static Rectangle RowAt(List<DockRow> rows, int n, int w, float k)
        {
            float y = 6 * k;
            for (int i = 0; i < n; i++) y += (rows[i].Line ? LineH : RowH) * k;
            int m = IslandLayout.S(6, k);
            return new Rectangle(m, (int)y, w - 2 * m, (int)((rows[n].Line ? LineH : RowH) * k));
        }

        public static void Draw(Graphics g, List<DockRow> rows, Size s, float k, int hot, Action<string> cut = null)
        {
            Back(g, s.Width, s.Height, 12 * k, k, false);
            var c = new IslandCanvas { G = g, K = k, Cut = cut };
            for (int i = 0; i < rows.Count; i++)
            {
                var r = RowAt(rows, i, s.Width, k);
                if (rows[i].Line) { c.Fill(new RectangleF(r.X + 8 * k, r.Y + r.Height / 2, r.Width - 16 * k, Math.Max(1, (int)k)), IslandCanvas.White(34), .5f); continue; }
                if (i == hot && rows[i].Do != null) c.Plate(r, 30, 7);
                c.Label(rows[i].Text, Rectangle.Inflate(r, -IslandLayout.S(10, k), 0), IslandCanvas.Body, false, rows[i].Do == null ? 120 : 236);
            }
        }

        /// <summary>How many rows fit above the dock.</summary>
        public static int Fit(DockPlace p, int bottom) { return Math.Max(3, (int)((bottom - p.Screen.Top) / p.K / RowH) - 1); }

        public void Open(string id, List<DockRow> rows, int middle, int bottom, DockPlace p)
        {
            Id = id; Rows = rows; place = p; hot = down = -1; since = Recent.Ticks();
            at = DockLabel.Place(Measure(rows, p.K, p.Right - p.Left), middle, bottom, p);
            Render();
        }

        void Render()
        {
            Surface.Ready(ref pic, at.Width, at.Height);
            Draw(pic.G, Rows, at.Size, place.K, hot);
            Put(pic, at, true);
        }

        internal Rectangle Row(int n) { return RowAt(Rows, n, at.Width, place.K); }
        int Hit(Point p) { for (int i = 0; i < Rows.Count; i++) if (Rows[i].Do != null && Row(i).Contains(p)) return i; return -1; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!Up) return;
            if (MouseHere != null) MouseHere();
            int n = Hit(e.Location);
            if (n != hot) { hot = n; Render(); }
        }
        protected override void OnMouseLeave(EventArgs e) { if (!Up) return; if (hot >= 0) { hot = -1; Render(); } if (MouseGone != null) MouseGone(); }
        protected override void OnMouseDown(MouseEventArgs e) { down = Up && e.Button == MouseButtons.Left && Recent.Ticks() - since >= SettleMs ? Hit(e.Location) : -1; }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            int n = down;
            down = -1;
            if (!Up || n < 0 || e.Button != MouseButtons.Left || Hit(e.Location) != n) return;
            var act = Rows[n].Do;
            Off();
            act();
        }

        public override void Off() { base.Off(); Id = null; Surface.Drop(ref pic); }
        protected override void Dispose(bool disposing) { if (disposing) Surface.Drop(ref pic); base.Dispose(disposing); }
    }

    /// <summary>
    /// The dock: a strip of app icons at the bottom edge of the main screen. It never takes the keyboard. While the mouse is
    /// elsewhere nothing of it runs but the events of DockWatch.
    /// </summary>
    sealed class DockForm : DockLayer
    {
        public const int RestMs = 200, LeaveMs = 600, SlideMs = 180, SettleMs = 300, SayMs = 4000;

        readonly DockService apps;
        readonly DockWatch watch;
        readonly DockStrip strip = new DockStrip();
        readonly DockLabel label = new DockLabel();
        readonly DockMenu menu = new DockMenu();
        readonly IslandShadow shadow = new IslandShadow();
        readonly Timer slide = new Timer { Interval = 15 }, leave = new Timer { Interval = LeaveMs }, rest = new Timer { Interval = 40 }, away = new Timer { Interval = 250 }, said = new Timer { Interval = SayMs };
        readonly Func<Rectangle, DockPlace> where;
        readonly Func<bool> game;
        readonly Func<Point> mouse;
        internal Func<bool> Pressed = () => Native.MouseDown;
        internal Func<long> Clock = Recent.Ticks;
        internal bool Wanted { get { return wanted; } }

        DockMode mode;
        int size;
        DockPlace place;
        DockLayout layout = new DockLayout();
        List<DockApp> shown = new List<DockApp>();       // as laid out
        Surface pic;
        bool wanted, inFront, inside, stale = true, dropping, left;       // left: it went while the mouse may still be at the edge
        int press;
        string saidOn;       // the icon that the message is about
        float now, from;                                  // how much of it is out, 0 to 1
        long slideStart, restStart, quiet;
        int hot = -1;
        DockApp down; Point downAt; MouseButtons downWith; bool dragging; int dragX;

        /// <param name="where">the place on the main screen, given where a taskbar that hides itself is now</param>
        /// <param name="game">whether something fills the main screen</param>
        public DockForm(DockService apps, Func<Rectangle, DockPlace> where = null, Func<bool> game = null, Func<Point> mouse = null)
        {
            this.apps = apps; this.where = where ?? Real; this.game = game ?? Covered; this.mouse = mouse ?? (() => Cursor.Position);
            Text = "Better Notifications dock";
            place = this.where(Rectangle.Empty);
            inFront = true;       // nothing is shown before Use
            CreateHandle();
            TakeDrops();
            watch = new DockWatch(h => { foreach (var a in this.apps.Apps) foreach (var w in a.Windows) if (w.Handle == h) return true; return false; });
            watch.Fronted += OnFront;
            watch.Moved += OnMoved;
            apps.Changed += OnApps;
            apps.Says += Say;
            away.Tick += delegate { if (!StripAt().Contains(this.mouse())) Arm(); };
            said.Tick += delegate { said.Stop(); if (Up && hot >= 0 && !menu.Up && !dragging && !slide.Enabled) Name_(); else label.Off(); };
            strip.Touched += delegate { restStart = Clock(); rest.Start(); };
            menu.MouseHere += delegate { leave.Stop(); };
            menu.MouseGone += Leaving;
            slide.Tick += delegate { Step(); };
            leave.Tick += delegate { Left_(); };
            rest.Tick += delegate { Resting(); };
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnScreen;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnPreference;       // the taskbar moved, or hides itself
        }

        /// <summary>Also a game on the main screen while the keyboard is on another one. The island asks only about the window in front.</summary>
        static bool Covered() { return IslandForm.GameInFront() || WindowList.Covered(Screen.PrimaryScreen.Bounds); }

        public static DockPlace Real(Rectangle taskbar)
        {
            var s = Screen.PrimaryScreen;
            float k;
            Native.CardScreen(CardScreen.Main, out k);
            return new DockPlace { Screen = s.Bounds, Left = s.WorkingArea.Left, Right = s.WorkingArea.Right, Floor = DockRules.Floor(s.Bounds, s.WorkingArea, taskbar), K = k };
        }

        // For the tests
        internal DockLayout Layout_ { get { return layout; } }
        internal DockMenu Menu_ { get { return menu; } }
        internal DockStrip Strip { get { return strip; } }
        internal string Label_ { get { return label.Text_; } }
        internal float Out { get { return Up ? now : 0; } }
        internal bool Ticking { get { return slide.Enabled || leave.Enabled || rest.Enabled || away.Enabled; } }
        internal Rectangle Area { get { int h = Seen; return new Rectangle(place.Left + (place.Right - place.Left - layout.Size.Width) / 2, place.Floor - h, layout.Size.Width, h); } }
        int Seen { get { return (int)Math.Round(layout.Size.Height * now); } }

        public void Use(DockMode mode, int size, bool secret)
        {
            bool sent = mode != this.mode && mode == DockMode.Auto && wanted;
            this.mode = mode; this.size = size;
            Secret = secret; strip.Secret = secret; label.Secret = secret; menu.Secret = secret; shadow.Secret = secret;
            inFront = game();
            apps.Refresh();
            Settle();
            if (sent) Leaving();
        }

        /// <summary>Screen, taskbar or scale may be others: measures afresh.</summary>
        void Settle()
        {
            var p = where(Rectangle.Empty);
            watch.FollowTaskbar(p.Floor >= p.Screen.Bottom);
            place = where(watch.Taskbar);
            stale = true;
            Lay();
            Decide();
            if (Up) Show_(); else if (strip.Up) Arm();
        }

        void OnScreen(object sender, EventArgs e) { try { if (!IsDisposed) BeginInvoke(new Action(Settle)); } catch (InvalidOperationException) { } }
        void OnPreference(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            if (e.Category == Microsoft.Win32.UserPreferenceCategory.Desktop || e.Category == Microsoft.Win32.UserPreferenceCategory.General || e.Category == Microsoft.Win32.UserPreferenceCategory.Window) OnScreen(sender, e);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
        internal static readonly int TaskbarCreated = RegisterWindowMessage("TaskbarCreated");

        int keys;       // the buttons that are down, as the message about the mouse has them
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x200) keys = (int)(long)m.WParam;
            if (m.Msg == TaskbarCreated || m.Msg == 0x2E0 /* WM_DPICHANGED */) OnScreen(this, EventArgs.Empty);      // Explorer started again, and its taskbar is another window
            base.WndProc(ref m);
        }

        // ------------------------------------------------------------------ when it is out

        void OnFront()
        {
            Game();
            if (inFront) return;
            strip.OnTop(); OnTop(); shadow.Below(Handle); menu.OnTop(); label.OnTop();
        }

        void Game()
        {
            bool g = game();
            if (g == inFront) return;
            inFront = g;
            Decide();
        }

        void OnMoved()
        {
            Game();
            if (!inFront && where(watch.Taskbar).Floor != place.Floor)       // a taskbar that hides itself slides
            {
                place = where(watch.Taskbar);
                if (Up) { Hush(); menu.Off(); Show_(); } else Arm();
            }
            apps.Refresh();
        }

        void Decide()
        {
            if (inFront)
            {
                // At once, nothing slides over a game
                slide.Stop(); leave.Stop(); rest.Stop(); away.Stop(); said.Stop();
                now = 0; wanted = false;
                Hide_(); strip.Off();
                return;
            }
            if (mode == DockMode.Always) Come(); else if (!wanted) { if (Up) Go(); else Arm(); }
        }

        void Arm()
        {
            away.Stop();
            if (inFront || mode == DockMode.Always || wanted || rest.Enabled) return;
            // A mouse left at the edge, beside the dock, would call it back at once and for ever. Looked at now and then instead of
            // with the strip, which would take the clicks there.
            if (left && StripAt().Contains(mouse())) { strip.Off(); away.Start(); return; }
            left = false;
            strip.Dragged = false;
            strip.Arm(StripAt());
        }

        /// <summary>At the end of the screen the mouse stops by itself; above a taskbar it needs a little height.</summary>
        Rectangle StripAt()
        {
            int h = place.Floor >= place.Screen.Bottom ? Math.Max(1, IslandLayout.S(2, place.K)) : IslandLayout.S(6, place.K);
            int room = place.Right - place.Left, w = Math.Min(room, Math.Max(layout.Size.Width, room / 3));
            return new Rectangle(place.Left + (room - w) / 2, place.Floor - h, w, h);
        }

        void Resting()
        {
            if (!strip.Zone.Contains(mouse()) || inFront) { rest.Stop(); Arm(); return; }
            // A click at the edge, or a window or scroll bar dragged there, is no wish for the dock
            if (Pressed() && !strip.Dragged) { restStart = Clock(); return; }
            if (Clock() - restStart < RestMs) return;
            rest.Stop();
            Come();
        }

        void Come()
        {
            strip.Off(); away.Stop();
            if (wanted && Up) return;
            wanted = true;
            apps.LookAgain();
            if (stale) Lay();
            Slide();
            if (mode == DockMode.Auto) { leave.Stop(); leave.Start(); }       // in case the mouse never gets onto it
        }

        void Go() { wanted = false; left = true; menu.Off(); Hush(); SetHot(-1); Slide(); }

        /// <summary>Does it slide, or just come and go? As Windows is set; tests say it themselves.</summary>
        internal Func<bool> Moves = () => IslandMotion.Wanted;

        void Slide()
        {
            from = now;
            slideStart = Clock();
            quiet = slideStart + SlideMs + SettleMs / 2;
            if (!Moves()) { now = wanted ? 1 : 0; Landed(); return; }
            slide.Start();
            Step();
        }

        void Step()
        {
            float t = Math.Min(1, (Clock() - slideStart) / (float)SlideMs);
            now = from + ((wanted ? 1 : 0) - from) * IslandMotion.Ease(t);
            if (t >= 1) { slide.Stop(); Landed(); } else if (Seen > 0) Show_();
        }

        void Landed() { if (wanted) { Show_(); if (hot >= 0 && !menu.Up && !dragging && !said.Enabled) Name_(); } else { Hide_(); Arm(); } }

        void Hide_()
        {
            Off(); shadow.Off(); label.Off(); menu.Off();
            Surface.Drop(ref pic); stale = true;
            hot = -1; down = null; dragging = false; inside = false; shown = apps.Apps;
        }

        void Leaving() { leave.Stop(); leave.Start(); }

        void Left_()
        {
            leave.Stop();
            if (said.Enabled) { leave.Start(); return; }       // there is something to read
            var p = mouse();
            var bar = Area;
            bool under = place.Floor < place.Screen.Bottom && watch.Taskbar.Contains(p) && p.X >= bar.Left && p.X < bar.Right;       // on a taskbar that came along with it
            if (dragging || dropping || (menu.Up && Rectangle.Inflate(Rectangle.Union(menu.Area, bar), 0, 2).Contains(p) && (menu.Area.Contains(p) || bar.Contains(p) || p.Y >= menu.Area.Bottom && p.X >= menu.Area.Left && p.X < menu.Area.Right)))
            {
                if (!inside || dropping) leave.Start();
                return;
            }
            if (bar.Contains(p) || under) { if (!inside) leave.Start(); return; }
            menu.Off(); label.Off(); SetHot(-1);
            if (mode == DockMode.Auto) Go();
        }

        // ------------------------------------------------------------------ what is on it

        void OnApps()
        {
            if (dragging) { stale = true; return; }       // afterwards
            string open = menu.Up ? menu.Id : null;
            int had = 0, has = 0;
            if (open != null) { foreach (var a in shown) if (a.Id == open) had = a.Windows.Count; foreach (var a in apps.Apps) if (a.Id == open) has = a.Windows.Count; }
            if (had != has) menu.Off();                   // its rows would be about windows that are gone
            stale = true;
            if (!Up) { Lay(); if (strip.Up) Arm(); return; }
            Lay();
            Show_();
        }

        void Lay()
        {
            int pins = 0;
            foreach (var a in apps.Apps) if (a.Pin != null) pins++;
            var l = DockLayout.Make(pins, apps.Apps.Count - pins, size, place.K, place.Right - place.Left - IslandLayout.S(24, place.K), Lang.RightToLeft);
            bool moved = l.Size != layout.Size || l.Cells.Length != layout.Cells.Length;
            for (int i = 0; !moved && i < l.Cells.Length; i++) moved = i >= shown.Count || shown[i].Id != apps.Apps[i].Id;
            layout = l;
            shown = apps.Apps;
            stale = true;
            if (moved)
            {
                quiet = Math.Max(quiet, Clock() + SettleMs);      // a click that was meant for what was there before
                down = null;
                if (!said.Enabled) label.Off();
                hot = -1;
                if (inside && Up) SetHot(layout.At(PointToDock(mouse())));
            }
            apps.IconSize(l.Icon);
        }

        Point PointToDock(Point p) { var a = Area; return new Point(p.X - a.X, p.Y - a.Y); }

        void Show_()
        {
            if (Seen <= 0) return;
            if (stale || pic == null)
            {
                Surface.Ready(ref pic, layout.Size.Width, layout.Size.Height);
                DockArt.Draw(pic.G, layout, shown, apps, hot, dragging ? down : null, dragX);
                stale = false;
            }
            var a = Area;
            Put(pic, a, true);
            shadow.Follow(new Rectangle(a.X, a.Y, a.Width, layout.Size.Height + IslandLayout.S(DockLayout.Radius * 2, place.K)), DockLayout.Radius * place.K, place.K, Rectangle.FromLTRB(place.Screen.Left, place.Screen.Top, place.Screen.Right, place.Floor), Handle);
        }

        void Again() { stale = true; if (Up) Show_(); }

        void SetHot(int n)
        {
            if (n == hot) return;
            hot = n;
            if (n >= 0 && shown[n].Id != saidOn) said.Stop();
            if (said.Enabled) { }       // still to be read
            else if (n < 0 || menu.Up || dragging) label.Off();
            else if (!slide.Enabled) Name_();
            Again();
        }

        void Name_()
        {
            var a = shown[hot];
            var c = layout.Cells[hot];
            var bar = Area;
            label.Say(apps.NameOf(a) + (apps.Gone(a) ? " \u00B7 " + Lang.T("dock.gone") : ""), bar.X + c.X + c.Width / 2, bar.Y - IslandLayout.S(6, place.K), place);
        }

        /// <summary>A line above the dock, for a few seconds or until the mouse is on another icon.</summary>
        void Say(string key, string about)
        {
            if (inFront) return;
            menu.Off();
            int n = layout.At(PointToDock(mouse()));
            saidOn = about ?? (n >= 0 ? shown[n].Id : null);
            label.Say(Lang.T(key), (place.Left + place.Right) / 2, place.Floor - layout.Size.Height - IslandLayout.S(6, place.K), place);
            said.Stop(); said.Start();
            Again();
        }

        void Hush() { said.Stop(); label.Off(); }

        // ------------------------------------------------------------------ mouse

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!Up) return;
            inside = true;
            leave.Stop();
            if (!wanted && !inFront) { wanted = true; Slide(); }       // back on it while it slides away
            if (down != null && downWith == MouseButtons.Left && (keys & 1) == 0) { if (dragging) EndDrag(false); down = null; }       // let go where we did not hear of it
            if (down != null && downWith == MouseButtons.Left && down.Pin != null && !dragging && Math.Abs(e.X - downAt.X) > IslandLayout.S(6, place.K)) { dragging = true; menu.Off(); Hush(); }
            if (dragging) { dragX = e.X; Order(); Again(); return; }
            SetHot(layout.At(e.Location));
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            inside = false;
            if (!Up || dragging) return;
            if (!Area.Contains(mouse())) SetHot(-1);       // else another window came between, or this one moved: looked at again in a moment
            Leaving();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int n = layout.At(e.Location);
            down = !Up || n < 0 || Clock() < quiet ? null : shown[n];
            downAt = e.Location; downWith = e.Button; press++;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            var a = down;
            if (dragging) { EndDrag(true); return; }
            down = null;
            if (!Up || a == null || e.Button != downWith) return;
            string id = a.Id;
            apps.Refresh();       // titles change without a word to us, and the menu shows them
            int n = layout.At(e.Location);
            if (n < 0 || shown[n].Id != id) return;
            a = apps.Apps.Find(x => x.Id == id);
            if (a == null) return;
            if (e.Button == MouseButtons.Left)
            {
                bool open = menu.Up && menu.Id == a.Id;
                var did = apps.Click(a);
                if (did == DockAct.Nothing) return;
                menu.Off();
                if (did == DockAct.Choose && !open) Open(n, WindowRows(a)); else Again();
            }
            else if (e.Button == MouseButtons.Middle) { menu.Off(); apps.New(a); Again(); }
            else if (e.Button == MouseButtons.Right) Open(n, MenuRows(a));
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (down == null) return;
            int which = press;
            BeginInvoke(new Action(() => { if (which != press) return; if (dragging) EndDrag(false); down = null; }));       // letting go comes first, if that is what it was
        }

        /// <summary>While a pin is dragged the others make room; only letting go changes the pins.</summary>
        void Order()
        {
            int pins = 0, at = shown.IndexOf(down);
            foreach (var a in shown) if (a.Pin != null) pins++;
            pins = Math.Min(pins, layout.Cells.Length);
            int to = 0;
            for (int i = 0; i < pins; i++) { if (i == at) continue; int c = layout.Cells[i].X + layout.Cells[i].Width / 2; if (Lang.RightToLeft ? dragX < c : dragX > c) to++; }
            if (at < 0 || to == at) return;
            shown = new List<DockApp>(shown);
            shown.RemoveAt(at);
            shown.Insert(to, down);
        }

        void EndDrag(bool keep)
        {
            var a = down;
            int to = shown.IndexOf(a);
            dragging = false; down = null;
            if (keep && a != null) apps.Move(a.Pin, to);
            apps.Refresh();       // what came meanwhile
            Lay(); Again();
            quiet = Clock() + SettleMs;
            Leaving();
        }

        void Open(int n, List<DockRow> rows)
        {
            var c = layout.Cells[n];
            var bar = Area;
            Hush();
            menu.Off();
            menu.Open(shown[n].Id, rows, bar.X + c.X + c.Width / 2, bar.Y - IslandLayout.S(6, place.K), place);
            Leaving();
        }

        /// <param name="others">rows that the menu has besides</param>
        List<DockRow> WindowRows(DockApp a, int others = 0)
        {
            var rows = new List<DockRow>();
            int fit = Math.Max(2, DockMenu.Fit(place, Area.Y) - others);
            foreach (var x in a.Windows)
            {
                if (rows.Count == fit - 1 && a.Windows.Count > fit) { rows.Add(new DockRow { Text = Lang.T("dock.more", a.Windows.Count - rows.Count) }); break; }
                var w = x;
                rows.Add(new DockRow { Text = w.Title, Do = () => apps.Raise(w) });
            }
            return rows;
        }

        internal List<DockRow> MenuRows(DockApp a)
        {
            var rows = new List<DockRow>();
            string id = a.Id;
            Action<Action<DockApp>> with = act => { foreach (var x in apps.Apps) if (x.Id == id) { act(x); return; } };      // as it is by then
            if (apps.Gone(a)) rows.Add(new DockRow { Text = Lang.T("dock.gone") });
            else rows.Add(new DockRow { Text = Lang.T(a.Windows.Count > 0 ? "dock.new" : "dock.open"), Do = () => with(x => apps.New(x)) });
            rows.Add(a.Pin != null ? new DockRow { Text = Lang.T("dock.unpin"), Do = () => with(apps.Unpin) } : new DockRow { Text = Lang.T("dock.pin"), Do = () => with(apps.Pin) });
            if (a.Windows.Count > 0)
            {
                rows.Add(new DockRow { Line = true });
                if (a.Guess) rows.AddRange(WindowRows(a, rows.Count + 1));       // they may not be the pin's, so it is said which would be closed
                rows.Add(new DockRow { Text = a.Windows.Count == 1 ? Lang.T("dock.close") : Lang.T("dock.closeall", a.Windows.Count), Do = () => with(apps.Close) });
            }
            return rows;
        }

        // ------------------------------------------------------------------ files dropped on it

        static string[] Files(DragEventArgs e)
        {
            try
            {
                var f = e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;
                return f ?? new string[0];
            }
            catch (Exception) { return new string[0]; }       // the data comes from another program
        }

        bool takes;
        /// <summary>Never "move": that would delete the file where it was.</summary>
        DragDropEffects Effect(DragEventArgs e) { return !takes ? DragDropEffects.None : (e.AllowedEffect & DragDropEffects.Link) != 0 ? DragDropEffects.Link : e.AllowedEffect & DragDropEffects.Copy; }
        protected override void OnDragEnter(DragEventArgs e) { takes = Array.Exists(Files(e), DockRules.CanPin); dropping = true; leave.Stop(); e.Effect = Effect(e); }
        protected override void OnDragOver(DragEventArgs e) { e.Effect = Effect(e); }
        protected override void OnDragLeave(EventArgs e) { dropping = false; Leaving(); }
        protected override void OnDragDrop(DragEventArgs e)
        {
            dropping = false;
            Leaving();
            Take(Files(e), new Point(e.X, e.Y));
        }

        internal void Take(string[] files, Point at)
        {
            if (files.Length == 0) return;
            apps.Drop(files, layout.Before(PointToDock(at).X, apps.Pins.Count, Lang.RightToLeft));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnScreen;
                Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnPreference;
                apps.Changed -= OnApps; apps.Says -= Say;
                watch.Dispose();
                slide.Dispose(); leave.Dispose(); rest.Dispose(); away.Dispose(); said.Dispose();
                strip.Dispose(); label.Dispose(); menu.Dispose(); shadow.Dispose();
                Surface.Drop(ref pic);
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Draws the dock.</summary>
    static class DockArt
    {
        public static void Draw(Graphics g, DockLayout l, List<DockApp> list, DockService apps, int hot, DockApp dragged, int dragX)
        {
            DockLayer.Back(g, l.Size.Width, l.Size.Height, DockLayout.Radius * l.K, l.K, true);
            var c = new IslandCanvas { G = g, K = l.K };
            if (!l.Line.IsEmpty) c.Fill(l.Line, IslandCanvas.White(48), .5f);
            int held = -1;
            for (int i = 0; i < l.Cells.Length && i < list.Count; i++)
                if (ReferenceEquals(list[i], dragged)) held = i; else One(c, l, list[i], apps, i, i == hot && dragged == null, 0);
            if (held >= 0) One(c, l, dragged, apps, held, true, dragX - l.Cells[held].X - l.Cells[held].Width / 2);       // on top of the others
        }

        static void One(IslandCanvas c, DockLayout l, DockApp a, DockService apps, int i, bool lit, int shift)
        {
            var cell = l.Cells[i];
            var r = l.Picture(i);
            cell.X += shift; r.X += shift;
            int m = c.S(4);
            if (lit) c.Plate(Rectangle.FromLTRB(cell.X + 1, r.Y - m, cell.Right - 1, r.Bottom + m), 34, 10);
            var info = apps.Info(a);
            if (info != null && info.Icon != null) Icon(c.G, info.Icon, r, apps.Gone(a));
            else
            {
                // Not there yet, or none: its first letter
                string name = apps.NameOf(a);
                c.Plate(r, 26, 9);
                c.Label(name.Length == 0 ? "" : name.Substring(0, char.IsHighSurrogate(name[0]) && name.Length > 1 ? 2 : 1).ToUpper(System.Globalization.CultureInfo.CurrentCulture), r, r.Width / l.K * .46f, true, apps.Gone(a) ? 90 : 220, true);
            }
            // Below: a line for a running app, two for several windows, a faint one while it starts
            int w = c.S(12), h = Math.Max(2, c.S(3)), y = l.Size.Height - c.S(3) - h, gap = c.S(3), mid = cell.X + cell.Width / 2;
            var on = IslandTint.Neutral;
            if (a.Windows.Count > 1) { c.Fill(new RectangleF(mid - gap / 2f - w * .7f, y, w * .7f, h), on, 2); c.Fill(new RectangleF(mid + gap / 2f, y, w * .7f, h), on, 2); }
            else if (a.Windows.Count == 1) c.Fill(new RectangleF(mid - w / 2f, y, w, h), on, 2);
            else if (apps.Starting(a)) c.Fill(new RectangleF(mid - w / 2f, y, w, h), IslandCanvas.White(70), 2);
        }

        static void Icon(Graphics g, Bitmap b, Rectangle r, bool gone)
        {
            if (!gone && b.Width == r.Width && b.Height == r.Height) { g.DrawImage(b, r, 0, 0, b.Width, b.Height, GraphicsUnit.Pixel); return; }
            using (var how = new ImageAttributes())
            {
                how.SetWrapMode(WrapMode.TileFlipXY);
                if (gone) how.SetColorMatrix(new ColorMatrix(new[] { new[] { .3f, .3f, .3f, 0, 0 }, new[] { .45f, .45f, .45f, 0, 0 }, new[] { .12f, .12f, .12f, 0, 0 }, new[] { 0f, 0, 0, .4f, 0 }, new[] { 0f, 0, 0, 0, 1 } }));
                g.DrawImage(b, r, 0, 0, b.Width, b.Height, GraphicsUnit.Pixel, how);
            }
        }
    }

    /// <summary>Made-up windows, for pictures and tests. Nothing is started or closed, it is only written down.</summary>
    sealed class DockFake : IDockWorld
    {
        public readonly List<TopWindow> Open = new List<TopWindow>();
        public readonly List<string> Did = new List<string>();
        public readonly HashSet<string> Missing = new HashSet<string>();      // paths
        public Func<DockPin, int, Bitmap> Icon = (p, px) => null;
        public Func<string[], List<DockPin>> Shortcuts = f => new List<DockPin>();
        public Action<Action> Post = a => a();
        public bool Starts = true, Plain = false;
        public long Time = 100000;
        int next = 100;

        public TopWindow Add(string path, string title, string appId = "") { var w = new TopWindow { Handle = (IntPtr)(++next), Pid = next, Path = path, Title = title, AppId = appId }; Open.Insert(0, w); return w; }
        public List<TopWindow> Windows() { return new List<TopWindow>(Open); }
        public IntPtr Front { get; set; }
        public void Raise(IntPtr h) { Did.Add("raise " + h); Front = h; }
        public void Minimize(IntPtr h) { Did.Add("minimize " + h); Front = IntPtr.Zero; }
        public void Close(TopWindow w) { Did.Add("close " + w.Handle); }
        public Func<DockPin, DockProc> Runs = p => null;
        public readonly Dictionary<int, DockProc> Procs = new Dictionary<int, DockProc>();
        public DockProc Process(int pid) { DockProc p; return Procs.TryGetValue(pid, out p) ? p : Open.Exists(w => w.Pid == pid) ? new DockProc { Pid = pid, Since = 1, Args = "" } : null; }
        public void Start(DockPin what, Action<DockStart, DockProc> done) { Did.Add("start " + (what.AppId.Length > 0 ? what.AppId : what.Path)); var run = Runs(what); Post(() => done(!Starts ? DockStart.Failed : Plain ? DockStart.WithoutArgs : DockStart.Done, run)); }
        public void Look(DockPin what, int px, Action<DockInfo> done) { Post(() => done(new DockInfo { Gone = Missing.Contains(what.Path), Name = what.Name, Icon = px > 0 ? Icon(what, px) : null })); }
        public void Read(string[] files, Action<List<DockPin>> done) { Post(() => done(Shortcuts(files))); }
        public long Now { get { return Time; } }
    }

    /// <summary>Developer tool: pictures of the dock, with programs that every Windows has and made-up titles.</summary>
    static class DockShots
    {
        static string Sys(string name) { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), name); }

        internal static DockService Sample(out DockFake world)
        {
            var w = world = new DockFake { Icon = (p, px) => DockWorld.Find(p, px).Icon };
            var s = new DockService(w, p => { });
            string gone = @"C:\Games\Old game\game.exe";
            w.Missing.Add(gone);
            w.Add(Sys("explorer.exe"), "Holiday");
            w.Add(Sys(@"System32\cmd.exe"), "Command Prompt");
            w.Add(Sys("notepad.exe"), "Shopping list - Notepad"); w.Add(Sys("notepad.exe"), "A letter to the neighbours about the garden party in summer - Notepad"); w.Add(Sys("notepad.exe"), "Notes - Notepad");
            w.Add(Sys("regedit.exe"), "Registry Editor");
            s.Use(new[]
            {
                new DockPin { Path = Sys("explorer.exe"), Name = "File Explorer" }, new DockPin { Path = Sys("notepad.exe"), Name = "Notepad" },
                new DockPin { Path = gone, Name = "Old game" }, new DockPin { Path = Sys(@"System32\magnify.exe"), Name = "Magnifier" }, new DockPin { Path = Sys(@"System32\charmap.exe"), Name = "Character Map" },
            });
            return s;
        }

        public static void Make(string dir)
        {
            System.IO.Directory.CreateDirectory(dir);
            DockFake world;
            using (var s = Sample(out world))
            using (var form = new DockForm(s, r => new DockPlace { Screen = new Rectangle(0, 0, 1600, 900), Right = 1600, Floor = 900, K = 1.5f }, () => true))      // "a game is in front": it never shows
            {
                One(dir, "dock-name", s, form, 1, 1, 0);
                One(dir, "dock-menu", s, form, 1, 1, 1);
                One(dir, "dock-windows", s, form, 2, 1, 2);
                One(dir, "dock-gone", s, form, 0, 2, 0);
            }
        }

        static void One(string dir, string name, DockService s, DockForm form, int size, int hot, int what)
        {
            const float K = 1.5f;
            const int W = 1200, H = 420;
            var l = DockLayout.Make(5, s.Apps.Count - 5, size, K, W, Lang.RightToLeft);
            form.Use(DockMode.Auto, size, false);       // fetches the icons in this size
            using (var b = new Bitmap(W, H, PixelFormat.Format32bppPArgb))
            using (var g = Surface.Smooth(b))
            {
                using (var br = new LinearGradientBrush(new Rectangle(0, 0, W, H), Color.FromArgb(120, 170, 215), Color.FromArgb(236, 214, 190), 60f)) g.FillRectangle(br, 0, 0, W, H);
                var at = new Rectangle((W - l.Size.Width) / 2, H - l.Size.Height, l.Size.Width, l.Size.Height);
                Point off;
                using (var sh = IslandShadow.Picture(new Size(at.Width, at.Height + (int)(32 * K)), DockLayout.Radius * K, K, out off)) g.DrawImage(sh, at.X - off.X, at.Y - off.Y, sh.Width, sh.Height);
                Action<Point, Action> on = (p, draw) => { var st = g.Save(); g.TranslateTransform(p.X, p.Y); draw(); g.Restore(st); };
                on(at.Location, () => DockArt.Draw(g, l, s.Apps, s, hot, null, 0));
                var a = s.Apps[hot];
                var place = new DockPlace { Screen = new Rectangle(0, 0, W, H), Right = W, Floor = H, K = K };
                int middle = at.X + l.Cells[hot].X + l.Cells[hot].Width / 2, bottom = at.Y - (int)(6 * K);
                if (what == 0)
                {
                    string text = s.NameOf(a) + (s.Gone(a) ? " \u00B7 " + Lang.T("dock.gone") : "");
                    var m = DockLabel.Measure(text, K, W);
                    on(DockLabel.Place(m, middle, bottom, place).Location, () => DockLabel.Draw(g, text, m, K));
                }
                else
                {
                    var rows = what == 1 ? form.MenuRows(a) : new List<DockRow>();
                    if (what == 2) foreach (var w in a.Windows) rows.Add(new DockRow { Text = w.Title, Do = () => { } });
                    var m = DockMenu.Measure(rows, K, W);
                    on(DockLabel.Place(m, middle, bottom, place).Location, () => DockMenu.Draw(g, rows, m, K, 1));
                }
                b.Save(System.IO.Path.Combine(dir, name + "-" + Lang.Code + ".png"), ImageFormat.Png);
            }
        }
    }
}
