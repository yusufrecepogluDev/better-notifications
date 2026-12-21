using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>What the island remembers between runs: the page that was open and the favourite sounds. Not in the settings, because the window of the settings would overwrite it.</summary>
    sealed class IslandMemory
    {
        public IslandPage Page = IslandPage.Media;
        public List<string> Sounds = new List<string>();      // "guild:sound", at most IslandLayout.Cells
        public List<ChannelRef> Channels = new List<ChannelRef>(), Recent = new List<ChannelRef>();      // favourite and recently joined voice channels
        public const int MaxChannels = 12, MaxRecent = 5;

        public sealed class ChannelRef { public string Guild = "", Id = "", Name = ""; }

        public bool IsFavourite(string id) { return Channels.Exists(c => c.Id == id); }

        /// <returns>true if it is a favourite now</returns>
        public bool ToggleChannel(ChannelRef c)
        {
            if (Channels.RemoveAll(x => x.Id == c.Id) > 0) return false;
            if (Channels.Count >= MaxChannels) Channels.RemoveAt(Channels.Count - 1);
            Channels.Insert(0, c);
            return true;
        }

        public void AddRecent(ChannelRef c)
        {
            Recent.RemoveAll(x => x.Id == c.Id);
            Recent.Insert(0, c);
            if (Recent.Count > MaxRecent) Recent.RemoveRange(MaxRecent, Recent.Count - MaxRecent);
        }

        // Names are escaped, so that nothing in them can break the line
        static string Pack(List<ChannelRef> l) { return string.Join(" ", l.Select(c => c.Guild + "|" + c.Id + "|" + Uri.EscapeDataString(c.Name))); }

        static List<ChannelRef> Unpack(string v, int max)
        {
            var l = new List<ChannelRef>();
            foreach (var e in v.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var p = e.Split('|');
                if (p.Length == 3 && p[1].Length > 0 && l.Count < max) { string n; try { n = Uri.UnescapeDataString(p[2]); } catch (Exception) { n = ""; } l.Add(new ChannelRef { Guild = p[0], Id = p[1], Name = n }); }
            }
            return l;
        }

        public static string DefaultPath { get { return Path.Combine(Settings.Dir, "island.ini"); } }

        public static IslandMemory Load(string path)
        {
            var m = new IslandMemory();
            try
            {
                if (!File.Exists(path)) return m;
                foreach (var raw in File.ReadAllLines(path))
                {
                    int eq = raw.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = raw.Substring(0, eq).Trim().ToLowerInvariant(), v = raw.Substring(eq + 1).Trim();
                    if (k == "page")
                    {
                        string p = v.ToLowerInvariant();
                        m.Page = p == "discord" ? IslandPage.Discord : p == "hub" ? IslandPage.Hub : IslandPage.Media;
                    }
                    else if (k == "channels") m.Channels = Unpack(v, MaxChannels);
                    else if (k == "recent") m.Recent = Unpack(v, MaxRecent);
                    else if (k == "sounds") m.Sounds = Settings.SplitNames(v.Replace('|', ',')).Take(IslandLayout.Cells).ToList();
                }
            }
            catch (Exception ex) { Log.Write("Island memory could not be read: " + ex.GetType().Name); }
            return m;
        }

        public void Save(string path)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, "Page=" + Page + "\r\nSounds=" + string.Join("|", Sounds) + "\r\nChannels=" + Pack(Channels) + "\r\nRecent=" + Pack(Recent) + "\r\n");
            }
            catch (Exception ex) { Log.Write("Island memory could not be saved: " + ex.GetType().Name); }
        }
    }

    /// <summary>
    /// The island: a small dark bar at the top centre of the main screen. At rest it is a notch, or shows what plays; a click
    /// opens it to media controls or Discord controls. It never takes focus. Nothing runs while it is at rest, except what
    /// Windows tells it (events) and, while a bar is playing or a long title slides, a light timer.
    /// </summary>
    sealed class IslandForm : LayeredForm
    {
        const int Gap = 6, ResizeMs = 220, FadeMs = 160, CloseDelayMs = 650;
        static readonly Color Back = Color.FromArgb(246, 12, 12, 14);

        // The card of a notification at the top centre has to stay below the island
        static int reservedBottom;
        static Rectangle reservedScreen;
        public static int Reserved(Rectangle screen) { return reservedBottom > 0 && reservedScreen == screen ? reservedBottom : 0; }

        readonly Action<Action> post;
        readonly MediaWatcher media;
        readonly AudioOutputs outputs;
        readonly Hub hub;
        public readonly DiscordLink Discord;
        readonly IslandMemory memory;
        readonly string memoryPath;
        Settings cfg;

        bool enabled, hiddenByGame, shown, expanded, hover;
        float k = 1;
        Rectangle screen, work, bounds;
        IslandPage page;
        IslandMenu menu;
        int scroll;
        Layout layout = new Layout();
        DiscordState ds = new DiscordState();
        DiscordSound[] sounds = new DiscordSound[0];      // ds.Sounds in the order of the list
        Volume vol;
        Volume.App appVol;
        float appLevel, pcLevel;
        bool appMuted, pcMuted, pcKnown, appOk;
        List<ShareWindow> windows = new List<ShareWindow>();
        readonly Dictionary<string, Bitmap> windowIcons = new Dictionary<string, Bitmap>();
        Item hot, pressed;
        Kind dragging = Kind.Empty;         // the slider being dragged
        // The island can be pushed sideways when it is in the way. Only for this run: it starts in the middle again.
        int shift;                          // pixels from the centre of the screen
        bool moving, moved;                 // the left button is down on the island itself; it has gone far enough to be a move
        int moveFromX, moveFromShift;
        TimeSpan seekDrag, seekTarget, seekBasePos;
        DateTime seekBaseAt, seekSentAt;
        string seekBaseKey = "", seekDragKey = "";
        bool seekPending;
        SizeF cur;
        Size from, to;
        DateTime sizeStart = DateTime.MinValue, fadeStart = DateTime.MinValue, marqueeStart = DateTime.Now;
        float fadeFrom, expA;
        int wantTick, recheckLeft;
        string lastKey = "";

        readonly Timer anim = new Timer(), closeTimer = new Timer { Interval = CloseDelayMs }, moveTimer = new Timer { Interval = 250 }, volTimer = new Timer { Interval = 1000 }, recheck = new Timer { Interval = 1200 }, hoverTimer = new Timer { Interval = HoverMs };
        IntPtr hookForeground, hookMoved, hookLocation, hookMouse;
        bool idle;                          // the session is locked or the computer sleeps: nothing is shown, nothing runs
        string guildView = "", lastChannel = "";          // the server whose channels are listed ("": the top of the list); the channel we were last in
        List<ChanRow> rows = new List<ChanRow>();
        int confirm = -1;                   // the program in the share list that was clicked once, and has several windows
        WinEventProc foregroundProc;
        MouseProc mouseProc;

        /// <summary>One line of the list of voice channels: F favourite, R recent, G server, C channel, B back to the servers, I status line.</summary>
        sealed class ChanRow { public char Kind; public string Text = "", Guild = "", Id = ""; public bool Star; }

        /// <summary>The island wants the settings window, on the page of this name.</summary>
        public event Action<string> OpenSettings;

        public IslandForm(Settings s, Action<Action> post) : this(s, post, IslandMemory.DefaultPath, DiscordVault.DefaultPath) { }

        /// <param name="memoryPath">where the open page and favourite sounds are kept</param>
        public IslandForm(Settings s, Action<Action> post, string memoryPath, string vaultPath)
        {
            cfg = s; this.post = post;
            Text = "Better Notifications island";
            this.memoryPath = memoryPath;
            memory = IslandMemory.Load(memoryPath);
            media = new MediaWatcher(post);
            media.Changed += OnMedia;
            outputs = new AudioOutputs(post);
            outputs.Changed += OnOutputs;
            hub = new Hub(post);
            hub.Changed += OnHub;
            media.TimelineChanged += OnTimeline;
            Discord = new DiscordLink(post, vaultPath, "discord-ipc-");
            Discord.Changed += OnDiscord;
            anim.Tick += delegate { Frame(); };
            hoverTimer.Tick += delegate { hoverTimer.Stop(); HoverOpen(); };
            closeTimer.Tick += delegate { closeTimer.Stop(); if (expanded && dragging == Kind.Empty && !moving) Collapse(); };
            volTimer.Tick += delegate
            {
                if (dragging != Kind.Empty) return;
                if (seekPending && DateTime.UtcNow - seekSentAt > TimeSpan.FromSeconds(3)) seekPending = false;     // the player ignored it: show where it really is
                bool was = appOk, wasPcM = pcMuted, wasAppM = appMuted, wasPcK = pcKnown;
                float wasPcL = pcLevel, wasAppL = appLevel;
                ReadVolumes();
                if (was != appOk) Rebuild();
                else if (wasPcM != pcMuted || wasAppM != appMuted || wasPcK != pcKnown || Math.Abs(wasPcL - pcLevel) > .001f || Math.Abs(wasAppL - appLevel) > .001f || NeedSeekTick()) Draw();
            };
            moveTimer.Tick += delegate { moveTimer.Stop(); CheckGame(); };
            recheck.Tick += delegate { CheckGame(); if (--recheckLeft <= 0) recheck.Stop(); };
            foregroundProc = OnForeground;
            mouseProc = OnMouseHook;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Protect(cfg.HideFromCapture);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Disable();
                anim.Dispose(); closeTimer.Dispose(); hoverTimer.Dispose(); moveTimer.Dispose(); volTimer.Dispose(); recheck.Dispose();
                media.Dispose(); Discord.Dispose();
                hub.Clear();
                DropVolumes();
                CloseIcons();
            }
            base.Dispose(disposing);
        }

        // ------------------------------------------------------------------ settings

        bool AnyPage { get { return cfg.IslandMedia || cfg.IslandDiscord || cfg.IslandHub; } }

        bool PageOn(IslandPage p)
        {
            return p == IslandPage.Media ? cfg.IslandMedia : p == IslandPage.Discord ? cfg.IslandDiscord : cfg.IslandHub;
        }

        IslandPage FirstPage()
        {
            return cfg.IslandMedia ? IslandPage.Media : cfg.IslandDiscord ? IslandPage.Discord : IslandPage.Hub;
        }

        public void Update(Settings s)
        {
            cfg = s;
            bool on = cfg.Island != IslandMode.Off;
            if (on && cfg.IslandMedia) media.Start(); else media.Stop();
            Discord.Configure(on && cfg.IslandDiscord, cfg.DiscordId);
            if (on) Enable(); else Disable();
            if (IsHandleCreated) Protect(cfg.HideFromCapture);
            if (!enabled) return;
            if (expanded && !AnyPage) Collapse();
            if (expanded && !PageOn(page)) SetPage(FirstPage());
            Decide();
            if (shown) { if (expanded) Rebuild(); else Retarget(); Kick(); }
        }

        void Enable()
        {
            if (enabled) return;
            enabled = true;
            if (!IsHandleCreated) CreateHandle();
            foreach (var h in new[] { 3u, 0xBu })       // another window in front; a window moved or resized (a game going borderless)
            {
                IntPtr id = SetWinEventHook(h, h, IntPtr.Zero, foregroundProc, 0, 0, 0);
                if (h == 3) hookForeground = id; else hookMoved = id;
            }
            HookLocation();
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplay;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnPreference;       // the taskbar moved or hides itself
            Microsoft.Win32.SystemEvents.SessionSwitch += OnSession;
            Microsoft.Win32.SystemEvents.PowerModeChanged += OnPower;
            UpdateScreen();
            hiddenByGame = GameInFront();
            Decide();
        }

        void Disable()
        {
            if (!enabled) return;
            enabled = false;
            if (expanded) Collapse();
            if (hookForeground != IntPtr.Zero) UnhookWinEvent(hookForeground);
            if (hookMoved != IntPtr.Zero) UnhookWinEvent(hookMoved);
            hookForeground = hookMoved = IntPtr.Zero;
            if (hookLocation != IntPtr.Zero) UnhookWinEvent(hookLocation);
            hookLocation = IntPtr.Zero;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplay;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnPreference;
            Microsoft.Win32.SystemEvents.SessionSwitch -= OnSession;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPower;
            recheck.Stop(); moveTimer.Stop();
            Decide();
        }

        // ------------------------------------------------------------------ showing and hiding

        void Decide()
        {
            bool want = enabled && cfg.Island != IslandMode.Off && (!hiddenByGame || ShowOverGame(cfg.IslandGame, Playing)) && !idle;
            if (want && !shown) ShowIsland();
            else if (!want && shown) HideIsland();
        }

        void ShowIsland()
        {
            if (!IsHandleCreated) CreateHandle();
            UpdateScreen();
            shown = true;
            from = to = TargetSize();
            cur = to;
            sizeStart = fadeStart = DateTime.MinValue;
            expA = expanded ? 1 : 0;
            // Clicks on the island itself are ours; everywhere else they go through (the picture is see-through there)
            Clickable = false; Clickable = true;
            Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
            BringTop();
            Frame();
        }

        void HideIsland()
        {
            if (expanded) Collapse();
            moving = moved = false;
            shown = false;
            anim.Stop(); closeTimer.Stop(); hoverTimer.Stop(); volTimer.Stop();
            reservedBottom = 0;
            HideWindow();
        }

        void BringTop()
        {
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        }

        void UpdateScreen()
        {
            var ps = Screen.PrimaryScreen;
            if (ps.Bounds != screen) shift = 0;      // another screen or resolution: back to the middle
            screen = ps.Bounds; work = ps.WorkingArea;
            try
            {
                uint dx, dy;
                IntPtr mon = MonitorFromPoint(new Native.POINT(screen.Left + 1, screen.Top + 1), 1);
                k = Native.GetDpiForMonitor(mon, 0, out dx, out dy) == 0 && dx > 0 ? dx / 96f : 1f;
            }
            catch (Exception) { k = 1f; }
        }

        void OnPreference(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            if (e.Category == Microsoft.Win32.UserPreferenceCategory.Desktop || e.Category == Microsoft.Win32.UserPreferenceCategory.General || e.Category == Microsoft.Win32.UserPreferenceCategory.Window) OnDisplay(sender, e);
        }

        void OnSession(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
        {
            bool away = e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock || e.Reason == Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect || e.Reason == Microsoft.Win32.SessionSwitchReason.RemoteDisconnect;
            bool back = e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock || e.Reason == Microsoft.Win32.SessionSwitchReason.ConsoleConnect || e.Reason == Microsoft.Win32.SessionSwitchReason.RemoteConnect;
            if (away || back) post(delegate { SetIdle(away); });
        }

        void OnPower(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Suspend) post(delegate { SetIdle(true); });
            else if (e.Mode == Microsoft.Win32.PowerModes.Resume) post(delegate { SetIdle(false); });
        }

        void SetIdle(bool v) { if (idle == v) return; idle = v; if (!v) UpdateScreen(); Decide(); }

        void OnDisplay(object sender, EventArgs e)
        {
            post(delegate
            {
                if (!enabled) return;
                UpdateScreen();
                hiddenByGame = GameInFront();
                Decide();
                if (shown) { if (expanded) Rebuild(); else Retarget(); Kick(); }
            });
        }

        // ------------------------------------------------------------------ a game in front

        /// <summary>A window that fills the main screen is in front. Another screen does not count, except for old exclusive fullscreen.</summary>
        static bool GameInFront()
        {
            if (Native.IsExclusiveFullscreen()) return true;
            if (!Native.IsFullscreenForeground()) return false;
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero || !Screen.FromHandle(fg).Primary) return false;
            return !IsPlainMaximized(IsZoomed(fg), (int)GetWindowLong(fg, -16));
        }

        /// <summary>Whether the island stays over a game or video that fills the screen, as the user chose.</summary>
        public static bool ShowOverGame(IslandInGame choice, bool playing) { return choice == IslandInGame.Show || (choice == IslandInGame.Playing && playing); }

        /// <summary>A maximized window with a title bar is an ordinary window, even if the taskbar hides itself and it covers the whole screen.</summary>
        public static bool IsPlainMaximized(bool zoomed, int style) { const int WS_CAPTION = 0xC00000; return zoomed && (style & WS_CAPTION) == WS_CAPTION; }

        /// <summary>Whether a move or resize of this window can change what is fullscreen: only the window in front.</summary>
        public static bool MatterMove(int idObject, IntPtr hwnd, IntPtr foreground) { return idObject == 0 && hwnd != IntPtr.Zero && hwnd == foreground; }

        /// <summary>The window in front may go fullscreen without another one coming forward (F11, Alt+Enter): its moves are listened to, and only its own.</summary>
        void HookLocation()
        {
            if (hookLocation != IntPtr.Zero) { UnhookWinEvent(hookLocation); hookLocation = IntPtr.Zero; }
            IntPtr fg = Native.GetForegroundWindow();
            uint pid;
            uint thread = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out pid);
            if (thread == 0) return;
            GetWindowThreadProcessId(fg, out pid);
            hookLocation = SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, foregroundProc, pid, thread, 0);
        }

        void OnForeground(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (!enabled) return;
            if (evt == 0x800B) { if (MatterMove(idObject, hwnd, Native.GetForegroundWindow())) { moveTimer.Stop(); moveTimer.Start(); } return; }
            if (evt == 0xB && idObject != 0) return;
            if (evt == 3) HookLocation();
            CheckGame();
            if (shown) BringTop();
            recheckLeft = 2;       // a game that goes fullscreen a moment after it came to the front
            recheck.Start();
        }

        void CheckGame()
        {
            bool g = GameInFront();
            if (g == hiddenByGame) return;
            hiddenByGame = g;
            Decide();
            if (shown) { marqueeStart = DateTime.Now; Kick(); }      // over a game the island stops moving; back on the desktop it moves again
        }

        // ------------------------------------------------------------------ what is shown

        bool Playing { get { var m = media.Current; return cfg.IslandMedia && m != null && m.Playing; } }

        Size TargetSize() { return expanded ? layout.Size : IslandLayout.RestSize(cfg.Island, Playing, k, hover); }

        void Retarget()
        {
            var t = TargetSize();
            if (t == to) return;
            from = Size.Round(cur);
            to = t;
            sizeStart = DateTime.Now;
        }

        /// <summary>Draws a frame now, and keeps the timer going while something moves.</summary>
        void Kick() { if (shown) Frame(); }

        static float Ease(float x) { x = Math.Max(0, Math.Min(1, x)); return 1 - (1 - x) * (1 - x) * (1 - x); }

        void Frame()
        {
            if (!shown) { anim.Stop(); return; }
            try
            {
                DateTime now = DateTime.Now;
                bool busy = false;
                double ts = (now - sizeStart).TotalMilliseconds;
                if (ts >= ResizeMs || sizeStart == DateTime.MinValue) cur = to;
                else { float e = Ease((float)(ts / ResizeMs)); cur = new SizeF(from.Width + (to.Width - from.Width) * e, from.Height + (to.Height - from.Height) * e); busy = true; }
                float goal = expanded ? 1 : 0;
                double tf = (now - fadeStart).TotalMilliseconds;
                if (tf >= FadeMs || fadeStart == DateTime.MinValue) expA = goal;
                else { expA = fadeFrom + (goal - fadeFrom) * (float)(tf / FadeMs); busy = true; }
                wantTick = 0;
                Draw();
                int next = busy ? 15 : wantTick;
                if (next > 0) { anim.Interval = next; anim.Start(); } else anim.Stop();
            }
            catch (Exception ex) { Log.Write("Island could not be drawn: " + ex.GetType().Name); anim.Stop(); }
        }

        int S(float v) { return (int)Math.Round(v * k); }

        void Draw()
        {
            int w = Math.Max(2, (int)Math.Round(cur.Width)), h = Math.Max(2, (int)Math.Round(cur.Height));
            int x = PlaceX(screen.Left, screen.Width, w, shift), y = Math.Max(work.Top, screen.Top) + S(Gap);
            bounds = new Rectangle(x, y, w, h);
            using (var bmp = Compose(w, h)) Present(bmp, x, y, 255);
            reservedBottom = y + h; reservedScreen = screen;
        }

        /// <summary>Where the island starts: the middle of the screen moved by <paramref name="shift"/>, never past an edge.</summary>
        public static int PlaceX(int left, int width, int w, int shift)
        {
            int x = left + (width - w) / 2 + shift;
            return Math.Max(left, Math.Min(left + width - w, x));
        }

        /// <summary>A press turns into a move only after the mouse went this far sideways, so a plain click still opens the island.</summary>
        public static bool IsMove(int from, int now, float k) { return Math.Abs(now - from) >= Math.Max(4, (int)Math.Round(5 * k)); }

        static Graphics Smooth(Image b)
        {
            var g = Graphics.FromImage(b);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            return g;
        }

        Bitmap Compose(int w, int h)
        {
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (var g = Smooth(bmp))
            using (var path = Round(new RectangleF(0, 0, w, h), Math.Min(h / 2f, 18f * k)))
            {
                using (var br = new SolidBrush(Back)) g.FillPath(br, path);
                g.SetClip(path);
                float rest = 1 - Ease(expA * 2), open = Ease((expA - .3f) / .7f);
                var restSize = IslandLayout.RestSize(cfg.Island, Playing, k, hover && !expanded);
                if (rest > .01f) Layer(g, new Size(w, h), restSize, rest, lg => DrawRest(lg, restSize));
                if (open > .01f && layout.Size.Width > 0) Layer(g, new Size(w, h), layout.Size, open, DrawExpanded);
                g.ResetClip();
                using (var pen = new Pen(Color.FromArgb(46, 255, 255, 255), Math.Max(1f, k))) g.DrawPath(pen, path);
            }
            return bmp;
        }

        /// <summary>Content is drawn at its full size, centred, and the shape of the island reveals as much of it as is open.</summary>
        void Layer(Graphics g, Size shape, Size content, float alpha, Action<Graphics> draw)
        {
            int dx = (shape.Width - content.Width) / 2;
            if (alpha >= .99f)
            {
                var st = g.Save();
                g.TranslateTransform(dx, 0);
                draw(g);
                g.Restore(st);
                return;
            }
            using (var layer = new Bitmap(content.Width, content.Height, PixelFormat.Format32bppPArgb))
            {
                using (var lg = Smooth(layer)) draw(lg);
                using (var ia = new ImageAttributes())
                {
                    ia.SetColorMatrix(new ColorMatrix { Matrix33 = alpha });
                    g.DrawImage(layer, new Rectangle(dx, 0, content.Width, content.Height), 0, 0, content.Width, content.Height, GraphicsUnit.Pixel, ia);
                }
            }
        }

        // ------------------------------------------------------------------ at rest

        Rectangle Flip(Rectangle r, int width) { return Lang.RightToLeft ? new Rectangle(width - r.Right, r.Y, r.Width, r.Height) : r; }

        void DrawRest(Graphics g, Size size)
        {
            var m = media.Current;
            if (!Playing || m == null) return;
            if (cfg.Island == IslandMode.Notch)
            {
                // At most a hint: one small light dot, not moving
                int d = S(4);
                using (var br = new SolidBrush(Color.FromArgb(150, 255, 255, 255))) g.FillEllipse(br, size.Width - S(9) - d, (size.Height - d) / 2f, d, d);
                return;
            }
            var cover = Flip(IslandLayout.RestCover(size, k), size.Width);
            DrawCover(g, cover, S(4));
            if (cfg.Island == IslandMode.Compact)
            {
                var r = Flip(IslandLayout.RestBars(size, k), size.Width);
                double t = hiddenByGame ? 0 : Environment.TickCount / 1000.0;     // over a game it stands still
                float[] speed = { 6.1f, 8.3f, 5.2f, 7.4f };
                using (var br = new SolidBrush(Color.FromArgb(230, 255, 255, 255)))
                    for (int i = 0; i < 4; i++)
                    {
                        float v = .3f + .7f * (float)Math.Abs(Math.Sin(t * speed[i] + i * 1.7));
                        float bw = r.Width / 4f - S(1), bh = r.Height * v, bx = r.X + i * r.Width / 4f;
                        using (var p = Round(new RectangleF(bx, r.Bottom - bh, bw, bh), bw / 2)) g.FillPath(br, p);
                    }
                wantTick = hiddenByGame ? 0 : 150;
                return;
            }
            var area = Flip(IslandLayout.RestText(size, k), size.Width);
            using (var f = new Font("Segoe UI Semibold", 12.5f * k, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                var run = TextRun.Make(m.Title.Length > 0 ? m.Title : m.Artist, f, 600, Color.FromArgb(240, 255, 255, 255), 4000, 0);
                float y = area.Y + (area.Height - 12.5f * k * 1.34f) / 2;
                if (run.Width <= area.Width) { run.Draw(g, Lang.RightToLeft ? area.Right - run.Width : area.X, y); return; }
                bool moving = false; double wait = 0;
                float off = hiddenByGame ? 0 : Marquee.Offset((DateTime.Now - marqueeStart).TotalMilliseconds, run.Width, area.Width, k, out moving, out wait);
                var st = g.Save();
                g.SetClip(area, CombineMode.Intersect);
                run.Draw(g, area.X + off, y);
                if (moving) run.Draw(g, area.X + off + Marquee.Period(run.Width, k), y);
                g.Restore(st);
                wantTick = hiddenByGame ? 0 : moving ? 33 : (int)Math.Max(60, Math.Min(2600, wait));
            }
        }

        void DrawCover(Graphics g, Rectangle r, int radius)
        {
            var m = media.Current;
            using (var path = Round(r, radius))
            {
                var st = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                if (m != null && m.Cover != null) g.DrawImage(m.Cover, r);
                else
                {
                    using (var br = new SolidBrush(Color.FromArgb(34, 255, 255, 255))) g.FillRectangle(br, r);
                    var icon = m != null && m.AppId.Length > 0 ? AppCatalog.IconOf(m.AppId) : null;
                    if (icon != null) g.DrawImage(icon, r);
                    else IslandIcons.Draw(g, Glyph.Note, new RectangleF(r.X + r.Width * .2f, r.Y + r.Height * .2f, r.Width * .6f, r.Height * .6f), Color.FromArgb(200, 255, 255, 255), false, false);
                }
                g.Restore(st);
            }
        }

        // ------------------------------------------------------------------ opened

        static readonly Color Gold = Color.FromArgb(255, 0xFF, 0xC5, 0x3D);
        static readonly Color Ink = Color.FromArgb(240, 255, 255, 255), Faint = Color.FromArgb(120, 255, 255, 255);

        void Label(Graphics g, string s, Rectangle r, float size, bool strong, int alpha, bool center)
        {
            if (string.IsNullOrEmpty(s)) return;
            using (var f = new Font(strong ? "Segoe UI Semibold" : "Segoe UI", size * k, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                var run = TextRun.Make(s, f, strong ? 600 : 400, Color.FromArgb(alpha, 255, 255, 255), r.Width, 0);
                float x = center ? r.X + (r.Width - run.Width) / 2 : Lang.RightToLeft ? r.Right - run.Width : r.X;
                run.Draw(g, x, r.Y + (r.Height - size * k * 1.34f) / 2);
            }
        }

        void Plate(Graphics g, Rectangle r, int alpha, int radius)
        {
            using (var p = Round(r, radius)) using (var br = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255))) g.FillPath(br, p);
        }

        string MediaLine()
        {
            if (menu == IslandMenu.Outputs) return outputs.Failed ? Lang.T("island.output.fail") : Lang.T("island.outputs");
            return Lang.T("island.nomedia");
        }

        internal string DiscordLine()
        {
            switch (ds.Status)
            {
                case DiscordStatus.NoSetup: return Lang.T("island.d.setup");
                case DiscordStatus.SignIn: return Lang.T("island.d.signin");
                case DiscordStatus.Denied: return Lang.T("island.d.denied");
                case DiscordStatus.Waiting: return Lang.T("island.d.waiting");
                case DiscordStatus.Connecting: return Lang.T("island.d.connecting");
                case DiscordStatus.Ready: break;
                default: return Lang.T("island.d.setup");
            }
            if (menu == IslandMenu.None || menu == IslandMenu.Sounds)
                switch (ds.Notice)
                {
                    case DiscordNotice.Refused: return Lang.T("island.d.refused");
                    case DiscordNotice.SoundElsewhere: return Lang.T("island.d.soundelse");
                    case DiscordNotice.SoundNoRight: return Lang.T("island.d.soundright");
                    case DiscordNotice.ShareRefused: return Lang.T("island.d.sharefail");
                }
            if (menu == IslandMenu.Channels) return Lang.T("island.d.channels");
            if (menu == IslandMenu.None)
            {
                if (ds.Joining.Length > 0) return Lang.T("island.d.joining");
                if (ds.Join == JoinResult.Failed) return Lang.T("island.d.joinfail");
                if (ds.Join == JoinResult.Timeout) return Lang.T("island.d.jointimeout");
                if (ds.Join == JoinResult.NeedScope) return Lang.T("island.d.joinscope");
            }
            if (menu == IslandMenu.Sounds) return Lang.T("island.d.sounds");
            if (menu == IslandMenu.Edit) return Lang.T("island.d.pick", IslandLayout.Cells);
            if (menu == IslandMenu.Windows)
                return confirm >= 0 && confirm < windows.Count ? Lang.T("island.d.many", windows[confirm].Program) : Lang.T("island.d.share");
            if (ds.Streaming) return ds.StreamPid > 0 ? Lang.T("island.d.sharing", ds.StreamName) : Lang.T("island.d.nostop", ds.StreamName);
            if (!ds.ShareKnown && ds.InVoice) return Lang.T("island.d.noscope");
            return ds.InVoice ? Lang.T("island.d.voice", ds.Channel) : Lang.T("island.d.join");
        }

        /// <summary>The favourite sounds that Discord knows about, in the order they were picked.</summary>
        List<DiscordSound> Favourites()
        {
            var list = new List<DiscordSound>();
            foreach (var key in memory.Sounds)
            {
                var s = ds.Sounds.FirstOrDefault(x => x.Key == key);
                if (s != null) list.Add(s);
            }
            return list;
        }

        /// <summary>Where the channels of a server come from; a picture for the README puts made-up ones here.</summary>
        public Func<string, DiscordChannel[]> ChannelSource;
        DiscordChannel[] ChannelsFor(string guild) { return ChannelSource != null ? ChannelSource(guild) : Discord.ChannelsOf(guild); }

        string GuildName(string id) { var g = ds.Guilds.FirstOrDefault(x => x.Id == id); return g == null ? "" : g.Name; }

        /// <summary>Favourites first, then the ones joined lately, then the servers; or the voice channels of one server.</summary>
        List<ChanRow> ChannelRows()
        {
            var r = new List<ChanRow>();
            if (guildView.Length == 0)
            {
                foreach (var c in memory.Channels) r.Add(new ChanRow { Kind = 'F', Text = c.Name, Guild = c.Guild, Id = c.Id, Star = true });
                foreach (var c in memory.Recent) if (!memory.IsFavourite(c.Id)) r.Add(new ChanRow { Kind = 'R', Text = c.Name, Guild = c.Guild, Id = c.Id });
                foreach (var g in ds.Guilds) r.Add(new ChanRow { Kind = 'G', Text = g.Name, Guild = g.Id });
                if (ds.Guilds.Length == 0 && ds.LoadingGuilds && r.Count > 0) r.Add(new ChanRow { Kind = 'I', Text = Lang.T("island.d.loading") });
                return r;
            }
            r.Add(new ChanRow { Kind = 'B', Text = GuildName(guildView) });
            var list = ChannelsFor(guildView);
            if (list == null) r.Add(new ChanRow { Kind = 'I', Text = Lang.T("island.d.loading") });
            else if (list.Length == 0) r.Add(new ChanRow { Kind = 'I', Text = Lang.T("island.d.nochannels") });
            else foreach (var c in list) r.Add(new ChanRow { Kind = 'C', Text = c.Name, Guild = c.Guild, Id = c.Id, Star = memory.IsFavourite(c.Id) });
            return r;
        }

        internal string EmptyLine()
        {
            if (page == IslandPage.Hub) return Lang.T("island.hub.empty");
            return menu == IslandMenu.Outputs ? Lang.T("island.nooutputs") : menu == IslandMenu.Channels ? Lang.T(ds.LoadingGuilds ? "island.d.loading" : "island.d.nochannels")
                : menu == IslandMenu.Windows ? Lang.T("island.d.nowindows")
                : menu == IslandMenu.Sounds && ds.Sounds.Length > 0 ? Lang.T("island.d.nofavs")
                : Lang.T("island.d.nosounds");
        }

        void BuildLayout()
        {
            rows = menu == IslandMenu.Channels ? ChannelRows() : new List<ChanRow>();
            sounds = menu == IslandMenu.Edit ? ds.Sounds.OrderByDescending(ds.CanPlay).ToArray() : ds.Sounds;      // those that work here come first
            layout = IslandLayout.Expanded(View(), k);
            if (menu == IslandMenu.Channels)
                foreach (var it in layout.Items)
                    if ((it.Kind == Kind.ChannelRow || it.Kind == Kind.ChannelStar) && it.Index < rows.Count && rows[it.Index].Kind == 'I')
                        it.Enabled = false;
        }

        IslandView View()
        {
            var m = media.Current;
            return new IslandView
            {
                Page = page, ShowMedia = cfg.IslandMedia, ShowDiscord = cfg.IslandDiscord, ShowHub = cfg.IslandHub, Rtl = Lang.RightToLeft,
                HasMedia = m != null, CanPrev = m != null && m.CanPrev, CanNext = m != null && m.CanNext, CanToggle = m != null && m.CanToggle,
                HasSeek = m != null && m.HasTimeline, CanSeek = m != null && m.HasTimeline && m.CanSeek,
                AppVolume = appOk,
                Discord = ds.Status, InVoice = ds.InVoice, Streaming = ds.Streaming, ShareOk = ds.ShareKnown, StopKnown = ds.StreamPid > 0,
                Menu = menu, FavCount = Favourites().Count, SoundCount = ds.Sounds.Length, WindowCount = windows.Count, ChannelCount = rows.Count, OutputCount = outputs.Devices.Length, HubCount = hub.Rows.Length, Scroll = scroll,
                CanOpenApp = m != null && AppFocus.Known(m.AppId),
            };
        }

        /// <summary>Works out the opened island again and moves to its size.</summary>
        void Rebuild()
        {
            BuildLayout();
            hot = null;
            if (expanded) { Retarget(); Kick(); }
        }

        void DrawExpanded(Graphics g)
        {
            var m = media.Current;
            int round = S(7);
            bool switchDrawn = false;
            foreach (var it in layout.Items)
            {
                var r = it.Rect;
                bool lit = ReferenceEquals(it, hot) && it.Enabled;
                int dim = it.Enabled ? 235 : 90;
                var ink = Color.FromArgb(dim, 255, 255, 255);
                var icon = new RectangleF(r.X + r.Width / 2f - S(8), r.Y + r.Height / 2f - S(8), S(16), S(16));
                switch (it.Kind)
                {
                    case Kind.Cover: DrawCover(g, r, S(9)); if (lit) Plate(g, r, 40, S(9)); break;
                    case Kind.Title: Label(g, m == null ? "" : (m.Title.Length > 0 ? m.Title : m.Artist), r, 14, true, lit ? 255 : 245, false); break;
                    case Kind.Artist: Label(g, m == null || m.Title.Length == 0 ? "" : m.Artist, r, 12, false, lit ? 230 : 165, false); break;
                    case Kind.Join:
                        if (lit) Plate(g, r, 24, round);
                        Label(g, DiscordLine(), new Rectangle(r.X + S(4), r.Y, r.Width - S(26), r.Height), 12.5f, false, 200, false);
                        IslandIcons.Draw(g, Glyph.Chevron, new RectangleF(Lang.RightToLeft ? r.X + S(8) : r.Right - S(18), r.Y + (r.Height - S(10)) / 2f, S(10), S(10)), Faint, false, false);
                        break;
                    case Kind.Leave:
                        if (it.Index == 0)
                        {
                            Plate(g, r, lit ? 44 : 20, S(9));
                            IslandIcons.Draw(g, Glyph.Exit, new RectangleF(r.X + r.Width / 2f - S(10), r.Y + r.Height / 2f - S(10), S(20), S(20)), IslandIcons.Alert, false, false);
                            break;
                        }
                        Plate(g, r, lit ? 60 : 30, round);
                        Label(g, Lang.T("island.d.leave"), r, 12, false, 235, true);
                        break;
                    case Kind.Channels:
                        Plate(g, r, menu == IslandMenu.Channels ? 52 : (lit ? 36 : 20), S(9));
                        IslandIcons.Draw(g, Glyph.Enter, new RectangleF(r.X + r.Width / 2f - S(10), r.Y + r.Height / 2f - S(10), S(20), S(20)), ink, false, false);
                        break;
                    case Kind.OpenDiscord:
                        if (lit) Plate(g, r, 34, round);
                        IslandIcons.Draw(g, Glyph.Open, new RectangleF(r.X + r.Width / 2f - S(7), r.Y + r.Height / 2f - S(7), S(14), S(14)), Color.FromArgb(lit ? 230 : 130, 255, 255, 255), false, false);
                        break;
                    case Kind.ChannelStar:
                    {
                        if (it.Index >= rows.Count) break;
                        var cr = rows[it.Index];
                        if (cr.Kind == 'F' || cr.Kind == 'R' || cr.Kind == 'C')
                            IslandIcons.Draw(g, Glyph.Star, new RectangleF(r.X + S(4), r.Y + (r.Height - S(14)) / 2f, S(14), S(14)), cr.Star ? Gold : (lit ? Ink : Faint), false, cr.Star);
                        else if (cr.Kind == 'B') IslandIcons.Draw(g, Glyph.Prev, new RectangleF(r.X + S(5), r.Y + (r.Height - S(12)) / 2f, S(12), S(12)), Faint, false, false);
                        break;
                    }
                    case Kind.ChannelRow:
                    {
                        if (it.Index >= rows.Count) break;
                        var cr = rows[it.Index];
                        if (cr.Kind == 'I') { Label(g, cr.Text, new Rectangle(r.X + S(2), r.Y, r.Width - S(6), r.Height), 12, false, 150, false); break; }
                        bool here = cr.Id.Length > 0 && cr.Id == ds.ChannelId;
                        if (lit) Plate(g, r, 28, round); else if (here) Plate(g, r, 18, round);
                        Label(g, cr.Text, new Rectangle(r.X + S(2), r.Y, r.Width - (cr.Kind == 'G' ? S(24) : S(6)), r.Height), 12, cr.Kind == 'B', cr.Id.Length > 0 && cr.Id == ds.Joining ? 120 : 230, false);
                        if (cr.Kind == 'G') IslandIcons.Draw(g, Glyph.Chevron, new RectangleF(Lang.RightToLeft ? r.X + S(8) : r.Right - S(18), r.Y + (r.Height - S(10)) / 2f, S(10), S(10)), Faint, false, false);
                        break;
                    }
                    case Kind.Line: Label(g, page == IslandPage.Media ? MediaLine() : page == IslandPage.Hub ? Lang.T("island.hub.open") : DiscordLine(), r, 12.5f, false, 190, false); break;
                    case Kind.Outputs:
                        if (menu == IslandMenu.Outputs) Plate(g, r, 52, round);
                        else if (lit) Plate(g, r, 34, round);
                        IslandIcons.Draw(g, Glyph.Outputs, new RectangleF(r.X + r.Width / 2f - S(7), r.Y + r.Height / 2f - S(7), S(14), S(14)), ink, false, false);
                        break;
                    case Kind.OutputRow:
                    {
                        var list = outputs.Devices;
                        if (it.Index < list.Length)
                        {
                            var d = list[it.Index];
                            if (lit) Plate(g, r, 28, round); else if (d.Default) Plate(g, r, 18, round);
                            int iconSize = S(14);
                            float ix = Lang.RightToLeft ? r.Right - S(4) - iconSize : r.X + S(4);
                            if (d.Default) IslandIcons.Draw(g, Glyph.Check, new RectangleF(ix, r.Y + (r.Height - iconSize) / 2f, iconSize, iconSize), Ink, false, false);
                            var textRect = Lang.RightToLeft ? new Rectangle(r.X + S(4), r.Y, r.Width - S(28), r.Height) : new Rectangle(r.X + S(24), r.Y, r.Width - S(28), r.Height);
                            Label(g, AudioOutputs.DisplayName(d.Name), textRect, 12, d.Default, d.Default ? 245 : 225, false);
                        }
                        break;
                    }
                    case Kind.Prev: case Kind.Next:
                        if (lit) Plate(g, r, 34, round);
                        IslandIcons.Draw(g, it.Kind == Kind.Prev ? Glyph.Prev : Glyph.Next, new RectangleF(r.X + r.Width / 2f - S(7), r.Y + r.Height / 2f - S(7), S(14), S(14)), ink, false, false);
                        break;
                    case Kind.Play:
                        Plate(g, r, it.Enabled ? (lit ? 70 : 46) : 18, r.Height / 2);
                        IslandIcons.Draw(g, m != null && m.Playing ? Glyph.Pause : Glyph.Play, new RectangleF(r.X + r.Width / 2f - S(8), r.Y + r.Height / 2f - S(8), S(16), S(16)), ink, false, false);
                        break;
                    case Kind.Seek:
                    {
                        float v = m != null && m.HasTimeline ? (float)(DisplayedPosition(m).Ticks / (double)m.Length.Ticks) : 0f;
                        SeekBar(g, r, v, it.Enabled, lit || dragging == Kind.Seek);
                        break;
                    }
                    case Kind.MuteApp:
                    {
                        if (lit) Plate(g, r, 34, round);
                        var appIcon = m != null && m.AppId.Length > 0 && it.Enabled ? AppCatalog.IconOf(m.AppId) : null;
                        var box = new RectangleF(r.X + r.Width / 2f - S(8), r.Y + r.Height / 2f - S(8), S(16), S(16));
                        if (appIcon != null && !appMuted) g.DrawImage(appIcon, box);
                        else IslandIcons.Draw(g, Glyph.Speaker, box, ink, appMuted && it.Enabled, false);
                        break;
                    }
                    case Kind.MutePc:
                        if (lit) Plate(g, r, 34, round);
                        IslandIcons.Draw(g, Glyph.Monitor, new RectangleF(r.X + r.Width / 2f - S(8), r.Y + r.Height / 2f - S(8), S(16), S(16)), ink, pcMuted, false);
                        break;
                    case Kind.VolApp: Slider(g, r, appLevel, it.Enabled && !appMuted, lit || dragging == Kind.VolApp); break;
                    case Kind.VolPc: Slider(g, r, pcLevel, pcKnown && !pcMuted, lit || dragging == Kind.VolPc); break;
                    case Kind.PageMedia: case Kind.PageDiscord: case Kind.PageHub:
                    {
                        if (!switchDrawn)
                        {
                            switchDrawn = true;
                            Rectangle pill = r;
                            foreach (var o in layout.Items)
                                if (o.Kind == Kind.PageMedia || o.Kind == Kind.PageDiscord || o.Kind == Kind.PageHub) pill = Rectangle.Union(pill, o.Rect);
                            Plate(g, pill, 22, pill.Height / 2);
                        }
                        bool now = (it.Kind == Kind.PageMedia && page == IslandPage.Media) || (it.Kind == Kind.PageDiscord && page == IslandPage.Discord) || (it.Kind == Kind.PageHub && page == IslandPage.Hub);
                        if (now) Plate(g, r, 56, r.Height / 2);
                        else if (lit) Plate(g, r, 26, r.Height / 2);
                        var glyph = it.Kind == Kind.PageMedia ? Glyph.Note : it.Kind == Kind.PageDiscord ? Glyph.Headset : Glyph.Hub;
                        IslandIcons.Draw(g, glyph, new RectangleF(r.X + r.Width / 2f - S(7), r.Y + r.Height / 2f - S(7), S(14), S(14)), now ? Ink : Color.FromArgb(170, 255, 255, 255), false, false);
                        break;
                    }
                    case Kind.Mic:
                    case Kind.Deaf:
                    {
                        bool deaf = it.Kind == Kind.Deaf, off = deaf ? ds.Deafened : ds.Muted || ds.Deafened;
                        Plate(g, r, off ? 44 : (lit ? 36 : 20), S(9));
                        var c = off ? IslandIcons.Alert : ink;
                        IslandIcons.Draw(g, deaf ? Glyph.Headphones : Glyph.Mic, new RectangleF(r.X + r.Width / 2f - S(10), r.Y + r.Height / 2f - S(10), S(20), S(20)), c, off, false);
                        break;
                    }
                    case Kind.Sounds:
                    case Kind.Share:
                    {
                        bool live = it.Kind == Kind.Share && ds.Streaming, openMenu = (it.Kind == Kind.Sounds && (menu == IslandMenu.Sounds || menu == IslandMenu.Edit)) || (it.Kind == Kind.Share && menu == IslandMenu.Windows);
                        Plate(g, r, live ? 44 : openMenu ? 52 : (lit ? 36 : 20), S(9));
                        IslandIcons.Draw(g, it.Kind == Kind.Sounds ? Glyph.Speaker : Glyph.Share, new RectangleF(r.X + r.Width / 2f - S(10), r.Y + r.Height / 2f - S(10), S(20), S(20)), live ? IslandIcons.Alert : ink, false, live);
                        break;
                    }
                    case Kind.Setup:
                        Plate(g, r, lit ? 70 : 46, r.Height / 2);
                        Label(g, Lang.T("island.d.open"), r, 12.5f, true, 240, true);
                        break;
                    case Kind.EditToggle:
                        if (lit) Plate(g, r, 34, round);
                        IslandIcons.Draw(g, menu == IslandMenu.Edit ? Glyph.Check : Glyph.Pencil, new RectangleF(r.X + r.Width / 2f - S(7), r.Y + r.Height / 2f - S(7), S(14), S(14)), ink, false, false);
                        break;
                    case Kind.Sound:
                    {
                        var favs = Favourites();
                        Plate(g, r, lit ? 52 : 28, round);
                        if (it.Index < favs.Count) Label(g, favs[it.Index].Name, new Rectangle(r.X + S(4), r.Y, r.Width - S(8), r.Height), 11.5f, false, ds.CanPlay(favs[it.Index]) ? 235 : 110, true);
                        break;
                    }
                    case Kind.SoundRow:
                    {
                        if (lit) Plate(g, r, 28, round);
                        if (it.Index < sounds.Length)
                        {
                            var s = sounds[it.Index];
                            bool fav = memory.Sounds.Contains(s.Key);
                            IslandIcons.Draw(g, Glyph.Star, new RectangleF(r.X + S(4), r.Y + (r.Height - S(14)) / 2f, S(14), S(14)), fav ? Gold : Faint, false, fav);
                            Label(g, s.Name, new Rectangle(r.X + S(24), r.Y, r.Width - S(28), r.Height), 12, false, ds.CanPlay(s) ? 230 : 110, false);
                        }
                        break;
                    }
                    case Kind.WindowRow:
                    {
                        if (lit) Plate(g, r, 28, round);
                        if (it.Index < windows.Count)
                        {
                            var w = windows[it.Index];
                            Bitmap ic;
                            if (!windowIcons.TryGetValue(w.Path, out ic)) windowIcons[w.Path] = ic = WindowList.IconOf(w.Path);
                            if (ic != null) g.DrawImage(ic, r.X + S(4), r.Y + (r.Height - S(16)) / 2, S(16), S(16));
                            if (confirm == it.Index) Plate(g, r, 40, round);
                            string name = w.Program.Length > 0 ? w.Program + (w.Count > 1 ? " (" + w.Count + ")" : "") + "  -  " + w.Title : w.Title;
                            Label(g, name, new Rectangle(r.X + S(26), r.Y, r.Width - S(30), r.Height), 12, false, 230, false);
                        }
                        break;
                    }
                    case Kind.HubRow:
                    {
                        if (lit) Plate(g, r, 28, round);
                        var list = hub.Rows;
                        if (it.Index < list.Length)
                        {
                            var h = list[it.Index];
                            Bitmap ic = null;
                            if (h.OwnApp) ic = AppCatalog.IconOf(h.AppId);       // kept there
                            if (ic == null && h.Path.Length > 0 && !windowIcons.TryGetValue(h.Path, out ic)) windowIcons[h.Path] = ic = WindowList.IconOf(h.Path);
                            int iconSize = S(16);
                            if (ic != null) g.DrawImage(ic, Lang.RightToLeft ? r.Right - S(4) - iconSize : r.X + S(4), r.Y + (r.Height - iconSize) / 2, iconSize, iconSize);
                            var textRect = Lang.RightToLeft ? new Rectangle(r.X + S(4), r.Y, r.Width - S(30), r.Height) : new Rectangle(r.X + S(26), r.Y, r.Width - S(30), r.Height);
                            Label(g, h.Title, textRect, 12, false, 230, false);
                        }
                        break;
                    }
                    case Kind.Empty: Label(g, EmptyLine(), r, 12, false, 150, false); break;
                }
            }
        }

        bool Reversed { get { return Lang.RightToLeft; } }

        void Slider(Graphics g, Rectangle r, float v, bool enabled, bool lit)
        {
            int th = Math.Max(3, S(3)), pad = S(6);
            var track = new Rectangle(r.X + pad, r.Y + (r.Height - th) / 2, r.Width - pad * 2, th);
            int fill = (int)Math.Round(track.Width * Math.Max(0, Math.Min(1, v)));
            using (var p = Round(track, th / 2)) using (var br = new SolidBrush(Color.FromArgb(enabled ? 64 : 30, 255, 255, 255))) g.FillPath(br, p);
            if (fill <= 0 && !enabled) return;
            var on = Reversed ? new Rectangle(track.Right - fill, track.Y, fill, th) : new Rectangle(track.X, track.Y, fill, th);
            if (fill > 0) using (var p = Round(on, th / 2)) using (var br = new SolidBrush(Color.FromArgb(enabled ? 230 : 70, 255, 255, 255))) g.FillPath(br, p);
            if (!enabled) return;
            int d = lit ? S(11) : S(9);
            float kx = Reversed ? on.X : on.Right;
            using (var br = new SolidBrush(Color.White)) g.FillEllipse(br, kx - d / 2f, r.Y + (r.Height - d) / 2f, d, d);
        }

        void SeekBar(Graphics g, Rectangle r, float v, bool canSeek, bool active)
        {
            int th = Math.Max(3, S(3)), pad = S(6);
            var track = new Rectangle(r.X + pad, r.Y + (r.Height - th) / 2, r.Width - pad * 2, th);
            int fill = (int)Math.Round(track.Width * Math.Max(0, Math.Min(1, v)));
            using (var p = Round(track, th / 2)) using (var br = new SolidBrush(Color.FromArgb(canSeek ? 58 : 42, 255, 255, 255))) g.FillPath(br, p);
            var on = Reversed ? new Rectangle(track.Right - fill, track.Y, fill, th) : new Rectangle(track.X, track.Y, fill, th);
            if (fill > 0) using (var p = Round(on, th / 2)) using (var br = new SolidBrush(Color.FromArgb(canSeek ? 230 : 165, 255, 255, 255))) g.FillPath(br, p);
            if (!canSeek || !active) return;
            int d = dragging == Kind.Seek ? S(10) : S(8);
            float kx = Reversed ? on.X : on.Right;
            using (var br = new SolidBrush(Color.White)) g.FillEllipse(br, kx - d / 2f, r.Y + (r.Height - d) / 2f, d, d);
        }

        float SliderAt(Rectangle r, int x) { return IslandLayout.SliderValue(r, x, k, Reversed); }

        bool NeedSeekTick()
        {
            var m = media.Current;
            return expanded && page == IslandPage.Media && m != null && m.Playing && m.HasTimeline && !seekPending;
        }

        TimeSpan DisplayedPosition(MediaInfo m)
        {
            if (dragging == Kind.Seek) return seekDrag;
            if (seekPending) return seekTarget;
            return m.PositionNow(DateTime.UtcNow);
        }

        void ClearSeekIfUpdated(MediaInfo m)
        {
            if (seekPending && (m == null || m.Key != seekBaseKey || m.Position != seekBasePos || m.PositionAt != seekBaseAt)) seekPending = false;
            if (dragging == Kind.Seek && (m == null || !m.HasTimeline || !m.CanSeek || m.Key != seekDragKey)) { dragging = Kind.Empty; Capture = false; }
        }

        void CommitSeek(MediaInfo m, TimeSpan target)
        {
            seekPending = true;
            seekTarget = target;
            seekSentAt = DateTime.UtcNow;
            seekBaseKey = m.Key;
            seekBasePos = m.Position;
            seekBaseAt = m.PositionAt;
            media.Seek((m.StartTime + target).Ticks);
        }

        // ------------------------------------------------------------------ opening and closing

        public bool CanOpen { get { return shown && AnyPage; } }

        void Expand()
        {
            if (expanded || !CanOpen) return;
            page = PageOn(memory.Page) ? memory.Page : FirstPage();
            if (page == IslandPage.Media && media.Current == null && (cfg.IslandDiscord || cfg.IslandHub)) page = cfg.IslandDiscord ? IslandPage.Discord : IslandPage.Hub;     // nothing to show there
            menu = IslandMenu.None; scroll = 0; confirm = -1; guildView = "";
            UpdateScreen();
            ds = Discord.State;
            expanded = true; hover = false;
            fadeFrom = expA; fadeStart = DateTime.Now;
            ReadVolumes();
            outputs.ClearError();
            if (cfg.IslandMedia) outputs.Refresh();
            if (page == IslandPage.Hub) hub.Refresh();
            Rebuild();
            if (hookMouse == IntPtr.Zero) hookMouse = SetWindowsHookEx(14, mouseProc, GetModuleHandle(null), 0);
            if (page == IslandPage.Media) volTimer.Start();
        }

        internal void Collapse()
        {
            if (!expanded) return;
            expanded = false; hover = false; hoverOpened = 0;
            menu = IslandMenu.None;
            outputs.ClearError();
            hub.Clear();
            Discord.ClearJoin();
            ds.Join = JoinResult.None;
            closeTimer.Stop(); volTimer.Stop();
            fadeFrom = expA; fadeStart = DateTime.Now;
            dragging = Kind.Empty; moving = moved = false; Capture = false;
            if (hookMouse != IntPtr.Zero) { UnhookWindowsHookEx(hookMouse); hookMouse = IntPtr.Zero; }
            DropVolumes();
            CloseIcons();
            windows = new List<ShareWindow>();
            hot = pressed = null;
            Cursor = Cursors.Default;
            if (shown) { Retarget(); Kick(); }
        }

        void SetPage(IslandPage p)
        {
            if (page == p) return;
            page = p; menu = IslandMenu.None; scroll = 0;
            outputs.ClearError();
            memory.Page = p;
            SaveMemory();
            if (p == IslandPage.Media) { ReadVolumes(); volTimer.Start(); } else volTimer.Stop();
            if (p == IslandPage.Hub) hub.Refresh(); else hub.Clear();
            Rebuild();
        }

        void SaveMemory()
        {
            var copy = new IslandMemory { Page = memory.Page, Sounds = new List<string>(memory.Sounds), Channels = new List<IslandMemory.ChannelRef>(memory.Channels), Recent = new List<IslandMemory.ChannelRef>(memory.Recent) };
            string path = memoryPath;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate { lock (typeof(IslandMemory)) copy.Save(path); });
        }

        void CloseIcons()
        {
            foreach (var b in windowIcons.Values) if (b != null) b.Dispose();
            windowIcons.Clear();
        }

        // ------------------------------------------------------------------ volume

        void DropVolumes()
        {
            if (appVol != null) appVol.Release();
            appVol = null; appOk = false;
            if (vol != null) vol.Dispose();
            vol = null;
        }

        void ReadVolumes()
        {
            if (!cfg.IslandMedia) return;
            if (vol == null) vol = new Volume();
            pcKnown = vol.Read(out pcLevel, out pcMuted);
            if (appVol != null) appVol.Release();
            var m = media.Current;
            appVol = m == null ? null : vol.ForApp(m.AppId);
            appOk = appVol != null && appVol.Count > 0;
            if (appOk) { appLevel = appVol.Level; appMuted = appVol.Muted; }
            else { appLevel = 0; appMuted = false; }
        }

        // ------------------------------------------------------------------ data from the media and Discord

        void OnMedia()
        {
            var m = media.Current;
            ClearSeekIfUpdated(m);
            string key = m == null ? "" : m.Key + m.Playing;
            if (key != lastKey)
            {
                if (lastKey.Length == 0 || m == null || !lastKey.StartsWith(m.Key)) { TextRun.Trim(); marqueeStart = DateTime.Now; }
                lastKey = key;
            }
            if (enabled && hiddenByGame) Decide();       // over a game it may depend on whether something plays
            if (!shown) return;
            if (expanded) { if (page == IslandPage.Media) ReadVolumes(); Rebuild(); }
            else { Retarget(); Kick(); }
        }

        void OnOutputs()
        {
            if (IsDisposed || !shown || !expanded) return;
            if (page == IslandPage.Media) Rebuild();
        }

        void OnHub()
        {
            if (IsDisposed || !shown || !expanded || page != IslandPage.Hub) return;
            Rebuild();
        }

        void OnTimeline()
        {
            ClearSeekIfUpdated(media.Current);
            if (!shown || !expanded || page != IslandPage.Media) return;
            Rebuild();
        }

        void OnDiscord()
        {
            ds = Discord.State;
            // What Discord says about the channel we are in is what is remembered as recent; nothing is ever joined from here by itself
            if (ds.ChannelId.Length > 0 && ds.ChannelId != lastChannel && ds.GuildId.Length > 0)
            {
                memory.AddRecent(new IslandMemory.ChannelRef { Guild = ds.GuildId, Id = ds.ChannelId, Name = ds.Channel });
                SaveMemory();
            }
            lastChannel = ds.ChannelId;
            if (!shown || !expanded) return;
            if (menu != IslandMenu.None && menu != IslandMenu.Channels && !ds.InVoice && !ds.Streaming) menu = IslandMenu.None;
            if (ds.Status != DiscordStatus.Ready) menu = IslandMenu.None;
            if (page == IslandPage.Discord) Rebuild();
        }

        // ------------------------------------------------------------------ mouse

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            closeTimer.Stop();
            if (!expanded && shown && !hover) { hover = true; Retarget(); Kick(); }
            if (!expanded && cfg.IslandHover) { hoverTimer.Stop(); hoverTimer.Start(); }
        }

        const int HoverMs = 300, HoverGuardMs = 400;
        int hoverOpened;      // when the mouse alone opened it, or 0

        void HoverOpen()
        {
            Point at;
            if (expanded || moving || !cfg.IslandHover || !Native.VisibleCursor(out at) || !bounds.Contains(at)) return;      // in a game the hidden cursor may be anywhere
            Expand();
            if (expanded) hoverOpened = Environment.TickCount | 1;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hoverTimer.Stop();
            if (dragging != Kind.Empty || moving) return;
            SetHot(null);
            if (expanded) closeTimer.Start();
            else if (hover) { hover = false; Retarget(); Kick(); }
        }

        Point ToLayout(Point p) { return new Point(p.X - (bounds.Width - layout.Size.Width) / 2, p.Y); }

        void SetHot(Item it)
        {
            if (ReferenceEquals(hot, it)) return;
            hot = it;
            Cursor = it != null || !expanded ? Cursors.Hand : Cursors.Default;
            if (!expanded || expA < 1) return;
            Draw();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (moving)
            {
                int now = Cursor.Position.X;
                if (!moved && IsMove(moveFromX, now, k)) { moved = true; Cursor = Cursors.SizeWE; }
                if (moved)
                {
                    int w = bounds.Width;
                    int max = Math.Max(0, (screen.Width - w) / 2);          // as far as an edge, and no further
                    shift = Math.Max(-max, Math.Min(max, moveFromShift + now - moveFromX));
                    Draw();
                }
                return;
            }
            if (!expanded) { Cursor = Cursors.Hand; return; }
            if (dragging != Kind.Empty) { Drag(e.X); return; }
            var it = layout.At(ToLayout(e.Location));
            SetHot(it != null && it.Enabled ? it : null);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            hoverTimer.Stop();
            // Right after the mouse alone opened it, a click was meant to open it: it must not press what has just appeared there. It can still become a move.
            bool early = hoverOpened != 0 && unchecked(Environment.TickCount - hoverOpened) < HoverGuardMs;
            hoverOpened = 0;
            var it = expanded && !early ? layout.At(ToLayout(e.Location)) : null;
            if (!expanded || it == null)
            {
                // On the island itself rather than a button: this may become a move
                // Start from where it is drawn: a wide island near an edge sits less far out than the shift asks for
                moving = true; moved = false; moveFromX = Cursor.Position.X; moveFromShift = bounds.X - (screen.Left + (screen.Width - bounds.Width) / 2);
                Capture = true;
                if (!expanded) return;
            }
            pressed = it;
            if (it != null && it.Enabled && (it.Kind == Kind.VolApp || it.Kind == Kind.VolPc || it.Kind == Kind.Seek) && !(it.Kind == Kind.VolApp && !appOk))
            {
                dragging = it.Kind;
                if (dragging == Kind.Seek) { var m = media.Current; seekDragKey = m == null ? "" : m.Key; }
                Capture = true;
                Drag(e.X);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (moving)
            {
                bool wasMove = moved;
                EndMove();
                if (wasMove) { pressed = null; return; }      // a move is not a click
            }
            if (dragging != Kind.Empty)
            {
                Kind done = dragging;
                dragging = Kind.Empty;
                pressed = null;
                Capture = false;
                if (done == Kind.Seek)
                {
                    var sit = layout.Find(Kind.Seek);
                    var m = media.Current;
                    if (sit != null && m != null && m.HasTimeline && m.CanSeek)
                        CommitSeek(m, IslandLayout.SeekValue(sit.Rect, e.X - (bounds.Width - layout.Size.Width) / 2, m.Length, k, Reversed));
                }
                var over = layout.At(ToLayout(e.Location));
                hot = over != null && over.Enabled ? over : null;
                Cursor = hot != null ? Cursors.Hand : Cursors.Default;
                Draw();
                if (!ClientRectangle.Contains(e.Location)) closeTimer.Start();
                return;
            }
            if (!expanded) { if (bounds.Contains(Cursor.Position)) Expand(); return; }
            var it = layout.At(ToLayout(e.Location));
            var was = pressed;
            pressed = null;
            if (it != null && it.Enabled && was != null && it.Kind == was.Kind && it.Index == was.Index) Activate(it);
        }

        /// <summary>Ends a press on the island. While it lasted, leaving the island was not acted on, so that is done now.</summary>
        void EndMove()
        {
            if (!moving) return;
            moving = moved = false;
            if (Capture) Capture = false;
            Cursor = expanded ? Cursors.Default : Cursors.Hand;
            if (!bounds.Contains(Cursor.Position)) { SetHot(null); if (expanded) closeTimer.Start(); else if (hover) { hover = false; Retarget(); Kick(); } }
        }

        /// <summary>Another window took the mouse (Alt+Tab, a dialog): a move must not go on with no button held.</summary>
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (moving && !Capture) EndMove();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!expanded) return;
            var it = layout.At(ToLayout(e.Location));
            if (it != null && (it.Kind == Kind.VolPc || it.Kind == Kind.VolApp) && it.Enabled)
            {
                float step = e.Delta > 0 ? .05f : -.05f;
                if (it.Kind == Kind.VolPc && vol != null) { pcLevel = Math.Max(0, Math.Min(1, pcLevel + step)); vol.SetLevel(pcLevel); }
                else if (appVol != null) { appLevel = Math.Max(0, Math.Min(1, appLevel + step)); appVol.Level = appLevel; }
                Draw();
                return;
            }
            int visible = page == IslandPage.Hub ? IslandLayout.HubRows : IslandLayout.Rows;
            int count = page == IslandPage.Hub ? hub.Rows.Length : menu == IslandMenu.Edit ? ds.Sounds.Length : menu == IslandMenu.Windows ? windows.Count : menu == IslandMenu.Channels ? rows.Count : menu == IslandMenu.Outputs ? outputs.Devices.Length : 0;
            if (count <= visible) return;
            scroll = Math.Max(0, Math.Min(count - visible, scroll + (e.Delta > 0 ? -1 : 1)));
            Rebuild();
        }

        void Drag(int x)
        {
            var it = layout.Find(dragging);
            if (it == null) return;
            int lx = x - (bounds.Width - layout.Size.Width) / 2;
            if (dragging == Kind.Seek)
            {
                var m = media.Current;
                if (m != null && m.HasTimeline) seekDrag = IslandLayout.SeekValue(it.Rect, lx, m.Length, k, Reversed);
                Draw();
                return;
            }
            float v = SliderAt(it.Rect, lx);
            try
            {
                if (dragging == Kind.VolPc && vol != null) { pcLevel = v; vol.SetLevel(v); }
                else if (dragging == Kind.VolApp && appVol != null) { appLevel = v; appVol.Level = v; }
            }
            catch (Exception ex) { Log.Write("Volume could not be changed: " + ex.GetType().Name); }
            Draw();
        }

        void Activate(Item it)
        {
            switch (it.Kind)
            {
                case Kind.Prev: media.Previous(); break;
                case Kind.Next: media.Next(); break;
                case Kind.Play: media.Toggle(); break;
                case Kind.PageMedia:
                    if (page == IslandPage.Media && menu == IslandMenu.Outputs) { menu = IslandMenu.None; scroll = 0; outputs.ClearError(); Rebuild(); }
                    else SetPage(IslandPage.Media);
                    break;
                case Kind.PageDiscord: SetPage(IslandPage.Discord); break;
                case Kind.PageHub: SetPage(IslandPage.Hub); break;
                case Kind.HubRow:
                {
                    var list = hub.Rows;
                    if (it.Index >= list.Length) break;
                    hub.Activate(list[it.Index], ok =>
                    {
                        if (IsDisposed || !expanded) return;
                        if (ok) Collapse();
                    });
                    break;
                }
                case Kind.Outputs:
                    if (menu == IslandMenu.Outputs) { menu = IslandMenu.None; scroll = 0; outputs.ClearError(); }
                    else { menu = IslandMenu.Outputs; scroll = 0; outputs.ClearError(); outputs.Refresh(); }
                    Rebuild();
                    break;
                case Kind.OutputRow:
                {
                    var list = outputs.Devices;
                    if (it.Index >= list.Length) break;
                    outputs.Pick(list[it.Index].Id, ok =>
                    {
                        if (IsDisposed || !expanded) return;
                        if (ok)
                        {
                            if (menu == IslandMenu.Outputs) { menu = IslandMenu.None; scroll = 0; }
                            if (page == IslandPage.Media) ReadVolumes();
                        }
                    });
                    break;
                }
                case Kind.MuteApp:
                    if (appOk) { appVol.Muted = !appMuted; appMuted = appVol.Muted; Draw(); }
                    break;
                case Kind.MutePc:
                    if (vol != null && pcKnown) { vol.SetMuted(!pcMuted); vol.Read(out pcLevel, out pcMuted); Draw(); }
                    break;
                case Kind.Mic:
                    Discord.SetMuted(!(ds.Muted || ds.Deafened));       // as in Discord: from deafened, one click brings back both
                    break;
                case Kind.Deaf: Discord.SetDeafened(!ds.Deafened); break;
                case Kind.Sounds:
                    menu = menu == IslandMenu.None || menu == IslandMenu.Windows ? IslandMenu.Sounds : IslandMenu.None;
                    scroll = 0;
                    confirm = -1;
                    if (menu == IslandMenu.Sounds) Discord.LoadSounds();        // the list is read again every time, sounds come and go
                    Rebuild();
                    break;
                case Kind.Share:
                    if (ds.Streaming) { Discord.StopShare(); break; }
                    confirm = -1;
                    if (menu == IslandMenu.Windows) menu = IslandMenu.None;
                    else { windows = WindowList.Open(24); menu = IslandMenu.Windows; scroll = 0; }
                    Rebuild();
                    break;
                case Kind.Cover: case Kind.Title: case Kind.Artist:
                    if (media.Current != null) { AppFocus.Bring(media.Current.AppId, media.Current.Title); Collapse(); }
                    break;
                case Kind.OpenDiscord: AppFocus.BringDiscord(); Collapse(); break;
                case Kind.Leave: Discord.Leave(); break;
                case Kind.Channels: case Kind.Join:
                    if (menu == IslandMenu.None && it.Kind == Kind.Join && ds.Notice == DiscordNotice.ShareRefused) { AppFocus.BringDiscord(); Collapse(); break; }       // what the line offers
                    if (menu == IslandMenu.Channels) menu = IslandMenu.None;
                    else { menu = IslandMenu.Channels; guildView = ""; scroll = 0; Discord.LoadGuilds(); ds = Discord.State; }       // read again every time it is opened
                    confirm = -1;
                    Rebuild();
                    break;
                case Kind.ChannelRow: case Kind.ChannelStar:
                {
                    if (it.Index >= rows.Count) break;
                    var cr = rows[it.Index];
                    if (cr.Kind == 'I') break;
                    if (cr.Kind == 'G') { guildView = cr.Guild; scroll = 0; Discord.LoadChannels(cr.Guild); Rebuild(); }
                    else if (cr.Kind == 'B') { guildView = ""; scroll = 0; Rebuild(); }
                    else if (it.Kind == Kind.ChannelStar) { memory.ToggleChannel(new IslandMemory.ChannelRef { Guild = cr.Guild, Id = cr.Id, Name = cr.Text }); SaveMemory(); Rebuild(); }
                    else { Discord.Join(cr.Id); ds = Discord.State; menu = IslandMenu.None; Rebuild(); }       // only a click joins; if we are elsewhere, the click moves us
                    break;
                }
                case Kind.Setup: if (OpenSettings != null) OpenSettings("island"); Collapse(); break;
                case Kind.EditToggle:
                    menu = menu == IslandMenu.Sounds ? IslandMenu.Edit : IslandMenu.Sounds;
                    scroll = 0;
                    Discord.LoadSounds();
                    Rebuild();
                    break;
                case Kind.Sound:
                    var favs = Favourites();
                    if (it.Index < favs.Count) Discord.Play(favs[it.Index]);
                    break;
                case Kind.SoundRow:
                    if (it.Index < sounds.Length)
                    {
                        string key = sounds[it.Index].Key;
                        if (!memory.Sounds.Remove(key) && memory.Sounds.Count < IslandLayout.Cells) memory.Sounds.Add(key);
                        SaveMemory();
                        Rebuild();
                    }
                    break;
                case Kind.WindowRow:
                    if (it.Index >= windows.Count) break;
                    var pick = windows[it.Index];
                    // Discord may show any window of the program: with several, the first click only asks
                    if (pick.Count > 1 && confirm != it.Index) { confirm = it.Index; Rebuild(); break; }
                    confirm = -1;
                    if (!WindowList.StillThere(pick)) { windows = WindowList.Open(24); Rebuild(); break; }
                    Discord.StartShare(pick.Pid);
                    menu = IslandMenu.None;
                    Rebuild();
                    break;
            }
        }

        // ------------------------------------------------------------------ hooks

        delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        delegate IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hwnd);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, MouseProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Native.POINT p, uint flags);

        /// <summary>A click anywhere else closes the opened island. The click itself still goes where it was aimed.</summary>
        IntPtr OnMouseHook(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0 && expanded)
            {
                int msg = (int)w;
                if (msg == 0x201 || msg == 0x204 || msg == 0x207)
                {
                    var p = new Point(Marshal.ReadInt32(l), Marshal.ReadInt32(l, 4));
                    if (!bounds.Contains(p)) post(delegate { if (expanded && dragging == Kind.Empty && !moving) Collapse(); });
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, w, l);
        }

        // ------------------------------------------------------------------ developer tool

        /// <summary>Developer tool: the island in a state of our choosing, drawn into a picture (nothing is shown, nothing real is touched).</summary>
        public Bitmap Preview(bool open, IslandPage p, IslandMenu m, DiscordState state, MediaInfo info, List<ShareWindow> fake, float scale, float app, float pc, bool hovered)
        {
            k = scale; page = p; menu = m; expanded = open; ds = state; hover = hovered;
            pcKnown = appOk = true; appLevel = app; pcLevel = pc;
            seekPending = false; dragging = Kind.Empty;
            media.Fake(info);
            windows = fake ?? new List<ShareWindow>();
            BuildLayout();
            cur = open ? layout.Size : IslandLayout.RestSize(cfg.Island, Playing, k, hovered);
            expA = open ? 1 : 0;
            return Compose((int)cur.Width, (int)cur.Height);
        }

        /// <summary>Developer tool: lists the channels of this server (or the top of the list).</summary>
        public void ShowServer(string guild) { guildView = guild ?? ""; }

        /// <summary>Developer tool and tests: sets made-up sound outputs without touching Windows.</summary>
        public void SetOutputs(AudioDevice[] list, bool failed) { outputs.SetFake(list, failed); }

        /// <summary>Developer tool and tests: sets made-up hub rows without touching windows or browsers.</summary>
        public void SetHub(HubRow[] list) { hub.SetFake(list); }

        /// <summary>The place of every item on the opened island, for tests.</summary>
        public Layout CurrentLayout { get { return layout; } }

        internal string[] ChannelRowLines { get { return rows.Select(r => r.Kind + ":" + r.Text).ToArray(); } }
    }
}