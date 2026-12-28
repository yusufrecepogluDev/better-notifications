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
        public string Page = "media";                          // PanelInfo.Key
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
                    if (k == "page") { string p = v.ToLowerInvariant(); if (IslandPanels.Find(p) != null) m.Page = p; }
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
    /// The island: a small dark bar at the top centre of the main screen. At rest it is a notch, the time, or shows what plays; a
    /// click opens it to its pages (IslandPanels). It takes the keyboard only after a click into a text box, and gives it back.
    /// Nothing runs while it is at rest, except what Windows tells it (events), a timer once a minute for the time and, while a
    /// bar is playing or a long title slides, a light timer.
    /// </summary>
    sealed class IslandForm : LayeredForm, IIslandHost, IMediaSource
    {
        const int Gap = 8, OpenFadeMs = 300, CloseFadeMs = 170, PageFadeMs = 200, CloseDelayMs = 650;
        /// <summary>How long the island stays open without the mouse after it changed its shape under it.</summary>
        internal int StayMs = 5000;
        const float Corner = 22;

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
        /// <summary>A page that is switched on.</summary>
        sealed class LivePage { public PanelInfo Info; public IslandPanel Panel; }
        List<LivePage> pages = new List<LivePage>();
        string pageKey = "media";
        IslandPage page;                    // Panel: the page is the panel below
        IslandPanel panel;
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
        Item dragItem;                      // the same for a page of its own
        IslandTextField typing;             // has the keyboard
        // The island can be pushed sideways when it is in the way. Only for this run: it starts in the middle again.
        int shift;                          // pixels from the centre of the screen
        bool moving, moved;                 // the left button is down on the island itself; it has gone far enough to be a move
        int moveFromX, moveFromShift;
        TimeSpan seekDrag, seekTarget, seekBasePos;
        DateTime seekBaseAt;
        double seekSentAt;
        MediaInfo laidFor;                  // what played when the island was last laid out
        string seekBaseKey = "", seekDragKey = "";
        bool seekPending;
        SizeF cur, from;
        Size to;
        IslandMotion.Move move;
        bool motion = true;                 // Windows shows animations
        // Milliseconds of a clock that nobody can set; Never: long over
        static readonly System.Diagnostics.Stopwatch Watch = System.Diagnostics.Stopwatch.StartNew();
        static double Ticks { get { return Watch.Elapsed.TotalMilliseconds; } }
        const double Never = double.NegativeInfinity;
        double sizeStart = Never, fadeStart = Never, pageStart = Never, flashStart = Never, marqueeStart = Ticks;
        float fadeFrom, expA, pageA = 1;       // how far it is open; how far the new page has replaced the one before
        int wantTick, recheckLeft;
        string lastKey = "";

        readonly Timer anim = new Timer(), closeTimer = new Timer { Interval = CloseDelayMs }, moveTimer = new Timer { Interval = 250 }, volTimer = new Timer { Interval = 1000 }, recheck = new Timer { Interval = 1200 }, hoverTimer = new Timer { Interval = HoverMs }, tipTimer = new Timer(), clockTimer = new Timer(), tickTimer = new Timer();
        IntPtr hookForeground, hookMoved, hookLocation, hookMouse;
        bool idle;                          // the session is locked or the computer sleeps: nothing is shown, nothing runs
        string guildView = "", lastChannel = "";          // the server whose channels are listed ("": the top of the list); the channel we were last in
        List<ChanRow> rows = new List<ChanRow>();
        int confirm = -1;                   // the program in the share list that was clicked once, and has several windows
        WinEventProc foregroundProc;
        MouseProc mouseProc;

        // A short message on the closed island, see Flash
        FlashInfo flash;
        bool flashOn;                       // false: it is on its way out
        float flashA, flashFrom;
        int flashWidth;                     // of messages of this kind so far
        const int FlashFadeMs = 170;
        readonly Timer flashTimer = new Timer();

        // Calls into a page, see Ask
        bool inPanel, changed, puttingOff, settling, faking;
        readonly HashSet<string> complained = new HashSet<string>();

        readonly IFocusWorld world;
        readonly IslandFocus focus;
        Point dragAt;                       // the last point of a drag on a page
        Point pressedAt;                    // where the button went down on the island
        bool pulling;                       // one of our rows is being dragged out as a file
        int closedByPage;                   // when a page last closed the island, or 0
        internal int ClosedByPage_ { set { closedByPage = value; } }
        /// <summary>A moment to remember where 0 means none. Never later than it was: a click in the same tick would lie before it.</summary>
        internal static int Mark(int tick) { return tick == 0 ? -1 : tick; }
        bool spent;                         // the press under way is the second click of a double click that closed it
        /// <summary>Starts the Windows drag of files; returns when it is over. A copy only: the target may not move them. Tests give their own.</summary>
        internal Action<string[]> StartDrag;
        /// <summary>Tests: everything runs, but no window is made and nothing real is read.</summary>
        internal bool Headless;

        // Pictures that are kept between frames; those of the opened island go when it closes
        Surface main, content, before;
        bool contentOld = true;             // the content has to be drawn again
        Rectangle[] pickerFrom;             // where the icons of the picker were on the page before
        readonly IslandBack back = new IslandBack();
        readonly IslandShadow shadow = new IslandShadow();
        readonly IslandCanvas canvas = new IslandCanvas();
        Bitmap tintOf;                      // the cover the accent was taken from
        Color accent = IslandTint.Neutral;
        readonly Dictionary<int, Bitmap> covers = new Dictionary<int, Bitmap>();      // the cover in the sizes it is drawn in

        /// <summary>The pages there are. Pictures and tests put made-up ones here.</summary>
        internal PanelInfo[] Registry = IslandPanels.All;

        /// <summary>One line of the list of voice channels: F favourite, R recent, G server, C channel, B back to the servers, I status line.</summary>
        sealed class ChanRow { public char Kind; public string Text = "", Guild = "", Id = ""; public bool Star; }

        /// <summary>The island was shown, hidden or closed; see HiddenByGame.</summary>
        public event Action SightChanged;
        public bool HiddenByGame { get { return hiddenByGame && !ShowOverGame(cfg.IslandGame, Playing); } }
        int sight;          // what was last told
        void TellSight() { post(delegate { if (SightChanged != null) SightChanged(); }); }
        internal void Game_(bool over) { hiddenByGame = over; Decide(); }

        /// <summary>The island wants the settings window, on the page of this name.</summary>
        public event Action<string> OpenSettings;

        public IslandForm(Settings s, Action<Action> post) : this(s, post, IslandMemory.DefaultPath, DiscordVault.DefaultPath) { }

        /// <param name="memoryPath">where the open page and favourite sounds are kept</param>
        public IslandForm(Settings s, Action<Action> post, string memoryPath, string vaultPath, IFocusWorld world = null)
        {
            this.world = world ?? new FocusWorld(this);
            focus = new IslandFocus(this.world);
            StartDrag = files => { if (!Headless) DoDragDrop(new DataObject(DataFormats.FileDrop, files), DragDropEffects.Copy); };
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
            shadow.Secret = s.HideFromCapture;
            anim.Tick += delegate { Frame(); };
            flashTimer.Tick += delegate { EndFlash(); };
            clockTimer.Tick += delegate { ClockTick(); };
            tickTimer.Tick += delegate { if (panel != null && expanded) Ask(panel, "Tick", panel.Tick); };
            hoverTimer.Tick += delegate { hoverTimer.Stop(); HoverOpen(); };
            tipTimer.Tick += delegate { TipTick(Ticks); };
            closeTimer.Tick += delegate { CloseDue(); };
            volTimer.Tick += delegate
            {
                if (dragging != Kind.Empty) return;
                if (seekPending && Ticks - seekSentAt > 3000) seekPending = false;     // the player ignored it: show where it really is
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
                anim.Dispose(); clockTimer.Dispose(); tickTimer.Dispose(); flashTimer.Dispose(); closeTimer.Dispose(); hoverTimer.Dispose(); tipTimer.Dispose(); moveTimer.Dispose(); volTimer.Dispose(); recheck.Dispose();
                media.Dispose(); Discord.Dispose();
                hub.Clear();
                DropVolumes();
                CloseIcons();
                focus.EndNow();
                foreach (var p in pages) DropPage(p);
                pages.Clear();
                DropPictures(); back.Dispose(); shadow.Dispose();
            }
            base.Dispose(disposing);
        }

        // ------------------------------------------------------------------ settings

        bool AnyPage { get { return pages.Count > 0; } }

        bool PageOn(string key) { return pages.Exists(p => p.Info.Key == key); }

        /// <summary>Makes the pages that were switched on and drops those that were switched off.</summary>
        void SyncPages(bool on, bool real)
        {
            var next = new List<LivePage>();
            foreach (var info in Registry)
            {
                if (!on || !cfg.PageOn(info)) continue;
                var had = pages.Find(p => p.Info == info);
                if (had == null)
                {
                    had = new LivePage { Info = info };
                    if (info.Make != null)
                    {
                        IslandPanel made = null;
                        if (!Ask(null, info.Key + " constructor", () => made = info.Make()) || made == null) continue;      // the others stay
                        had.Panel = made;
                        made.Host = this; made.Key = info.Key;
                        made.Changed += delegate { Rebuild(made); };
                        if (real) { Ask(made, "Start", made.Start); Ask(made, "SettingsChanged", () => made.SettingsChanged(cfg)); }
                    }
                }
                else if (had.Panel != null) { var p = had.Panel; Ask(p, "SettingsChanged", () => p.SettingsChanged(cfg)); }
                next.Add(had);
            }
            var gone = pages.FindAll(p => !next.Contains(p));
            if (pressed != null && pressed.Kind == Kind.Page && !next.SequenceEqual(pages)) pressed = null;      // its number is another page's now
            pages = next;
            TipOver(-1);       // the places may stand for other pages now
            foreach (var p in gone) DropPage(p);
        }

        void DropPage(LivePage page)
        {
            var p = page.Panel;
            if (p == null) return;
            if (p == panel) mouseOver = false;
            if (p.IsOpen) { if (p == panel) EndDrag(); p.IsOpen = false; Ask(p, "Closed", p.Closed); }
            Ask(p, "Dispose", p.Dispose);
        }

        /// <summary>
        /// Every call into a page goes through here. A page that fails must not take the island with it, and the text of an
        /// exception may hold what the user wrote, so only its type is logged, once.
        /// </summary>
        /// <returns>false if it failed</returns>
        bool Ask(IslandPanel p, string what, Action call)
        {
            try { call(); return true; }
            catch (Exception ex)
            {
                string line = "Island page " + (p == null ? "" : p.Key + " ") + what + ": " + ex.GetType().Name;
                if (complained.Add(line)) Complain(line);
                return false;
            }
        }

        /// <summary>Tests listen here instead of the log.</summary>
        internal Action<string> Complain = Log.Write;

        /// <summary>The same for Build and Draw, in which the page may not change the island under itself.</summary>
        bool AskInside(IslandPanel p, string what, Action call)
        {
            bool was = inPanel;
            inPanel = true;
            try { return Ask(p, what, call); } finally { inPanel = was; }
        }

        public void Update(Settings s)
        {
            cfg = s;
            bool on = cfg.Island != IslandMode.Off;
            if (on && (cfg.IslandMedia || cfg.PageOn(IslandPanels.Find("lyrics")))) media.Start(); else media.Stop();
            Discord.Configure(on && cfg.IslandDiscord, cfg.DiscordId);
            SyncPages(on, true);
            if (on) Enable(); else Disable();
            // Registering only marks the window as a target: nothing runs until something is dragged over it. It needs the UI's kind of thread.
            if (System.Threading.Thread.CurrentThread.GetApartmentState() == System.Threading.ApartmentState.STA)
                try { AllowDrop = FilePage != null; }
                catch (InvalidOperationException ex) { Log.Write("Files cannot be dropped onto the island: " + ex.GetType().Name); }
            if (IsHandleCreated) { Protect(cfg.HideFromCapture); shadow.Secret = cfg.HideFromCapture; }
            else shadow.Secret = cfg.HideFromCapture;
            if (!enabled) return;
            if (expanded && !AnyPage) Collapse();
            if (expanded && !PageOn(pageKey)) SetPage(pages[0].Info.Key);
            Decide();
            if (shown) { if (expanded) Rebuild(); else Retarget(IslandMotion.Move.Glide); Kick(); }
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
            Microsoft.Win32.SystemEvents.TimeChanged += OnTime;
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
            Microsoft.Win32.SystemEvents.TimeChanged -= OnTime;
            recheck.Stop(); moveTimer.Stop();
            Decide();
        }

        // ------------------------------------------------------------------ showing and hiding

        void Decide()
        {
            bool want = enabled && cfg.Island != IslandMode.Off && (!hiddenByGame || ShowOverGame(cfg.IslandGame, Playing)) && !idle;
            if (want && !shown) ShowIsland();
            else if (!want && shown) HideIsland();
            int now = (shown ? 1 : 0) + (HiddenByGame ? 2 : 0);
            if (now != sight) { sight = now; TellSight(); }
        }

        void ShowIsland()
        {
            if (!IsHandleCreated) CreateHandle();
            UpdateScreen();
            shown = true;
            to = TargetSize();
            cur = from = to;
            sizeStart = fadeStart = pageStart = flashStart = Never;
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
            focus.EndNow();
            moving = moved = false;
            shown = false;
            flashTimer.Stop(); flash = null; flashOn = false; flashA = 0; flashWidth = 0;
            anim.Stop(); closeTimer.Stop(); hoverTimer.Stop(); volTimer.Stop(); clockTimer.Stop();
            reservedBottom = 0;
            shadow.Off();
            if (!Headless) HideWindow();
            DropPictures();
        }

        void BringTop()
        {
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            shadow.Below(Handle);
        }

        void UpdateScreen()
        {
            if (Headless) return;
            motion = IslandMotion.Wanted;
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
            if (e.Category == Microsoft.Win32.UserPreferenceCategory.Locale) { System.Globalization.CultureInfo.CurrentCulture.ClearCachedData(); ClockNow(); return; }      // 24 hours or AM/PM
            if (e.Category == Microsoft.Win32.UserPreferenceCategory.Desktop || e.Category == Microsoft.Win32.UserPreferenceCategory.General || e.Category == Microsoft.Win32.UserPreferenceCategory.Window) OnDisplay(sender, e);
        }

        void OnTime(object sender, EventArgs e) { TimeZoneInfo.ClearCachedData(); ClockNow(); }

        /// <summary>The clock was set, or shows the time another way.</summary>
        void ClockNow() { post(ClockTick); }

        internal void ClockTick() { clockTimer.Stop(); if (shown && !expanded) { Retarget(IslandMotion.Move.Glide); Kick(); } }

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
                if (shown) { if (expanded) Rebuild(); else Retarget(IslandMotion.Move.Glide); Kick(); }
            });
        }

        // ------------------------------------------------------------------ a game in front

        /// <summary>A window that fills the main screen is in front. Another screen does not count, except for old exclusive fullscreen.</summary>
        internal static bool GameInFront()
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
            if (shown) BringTop(); else Decide();
            recheckLeft = 2;       // a game that goes fullscreen a moment after it came to the front
            recheck.Start();
        }

        void CheckGame()
        {
            bool g = GameInFront();
            if (g == hiddenByGame) return;
            hiddenByGame = g;
            Decide();
            if (shown) { marqueeStart = Ticks; Kick(); }      // over a game the island stops moving; back on the desktop it moves again
        }

        // ------------------------------------------------------------------ what is shown

        bool Playing { get { var m = media.Current; return cfg.IslandMedia && m != null && m.Playing; } }

        const float TimeSize = 13, DateSize = 12;

        /// <summary>The time shows while nothing plays; with a song, the bar belongs to the song.</summary>
        bool ClockShown { get { return cfg.IslandClock != IslandClock.Off && !Playing; } }

        internal DateTime? FakeNow;                      // pictures and tests
        DateTime Clock { get { return FakeNow ?? DateTime.Now; } }

        void ClockText(out string time, out string date)
        {
            time = IslandTime.Time(Clock, System.Globalization.CultureInfo.CurrentCulture);
            date = cfg.IslandClock == IslandClock.Date ? IslandTime.Date(Clock) : "";
        }

        Size RestSize(bool hovered)
        {
            float w = 0;
            if (ClockShown)
            {
                string time, date;
                ClockText(out time, out date);
                w = IslandCanvas.TextWidth(time, TimeSize, true, k) + (date.Length > 0 ? S(9) + IslandCanvas.TextWidth(date, DateSize, false, k) : 0);
            }
            return IslandLayout.RestSize(cfg.Island, Playing, k, hovered, w);
        }

        Size TargetSize() { return expanded ? layout.Size : flashOn ? FlashSize() : RestSize(hover); }

        void Retarget(IslandMotion.Move how)
        {
            var t = TargetSize();
            if (t == to) return;
            from = cur;
            to = t;
            move = how;
            sizeStart = motion ? Ticks : Never;
        }

        /// <summary>Draws a frame now, and keeps the timer going while something moves.</summary>
        void Kick() { if (shown) Frame(); }

        static float Ease(float x) { return IslandMotion.Ease(x); }

        void Frame()
        {
            if (!shown) { anim.Stop(); return; }
            try
            {
                bool busy = Step(Ticks);
                if (!busy) contentOld = true;       // a caret or a bar moves in it
                PaintNow();
                int next = busy ? 15 : wantTick;
                if (next > 0) { anim.Interval = next; anim.Start(); } else anim.Stop();
                if (!busy && !expanded) { DropPictures(); shadow.DropPicture(); TextRun.Trim(); }       // closed: the large pictures are not needed any more
                if (ClockShown && !expanded) { if (!clockTimer.Enabled) { clockTimer.Interval = IslandTime.UntilNext(DateTime.Now); clockTimer.Start(); } }
                else clockTimer.Stop();
            }
            catch (Exception ex)
            {
                // Never stay half open: straight to where it was going, and if even that cannot be drawn, away until Windows next has news
                anim.Stop();
                string line = "Island could not be drawn: " + Log.Describe(ex);
                if (complained.Add(line)) Complain(line);
                sizeStart = fadeStart = pageStart = flashStart = Never;
                try { Step(Ticks); contentOld = true; PaintNow(); anim.Interval = 1000; anim.Start(); }       // a usual frame a little later: the clock and what moves go on
                catch (Exception) { shown = false; HideIsland(); }
            }
            PutOff();
        }

        /// <summary>Works out how far everything that moves has come.</summary>
        /// <returns>true while something still moves</returns>
        bool Step(double now)
        {
            bool busy = false;
            double t = (now - sizeStart) / IslandMotion.Ms(move);
            if (t >= 1) cur = from = to;
            else { cur = new SizeF(IslandMotion.At(from.Width, to.Width, (float)t, move), IslandMotion.At(from.Height, to.Height, (float)t, move)); busy = true; }
            float goal = expanded ? 1 : 0;
            t = (now - fadeStart) / (expanded ? OpenFadeMs : CloseFadeMs);
            if (t >= 1) expA = goal;
            else { expA = fadeFrom + (goal - fadeFrom) * (float)t; busy = true; }
            t = (now - pageStart) / PageFadeMs;
            if (t >= 1) { pageA = 1; Surface.Drop(ref before); pickerFrom = null; }
            else { pageA = (float)t; busy = true; }
            t = (now - flashStart) / FlashFadeMs;
            if (expanded) { if (expA >= 1) { flash = null; flashA = 0; flashWidth = 0; } }
            else if (t >= 1) { flashA = flashOn ? 1 : 0; if (!flashOn) { flash = null; flashWidth = 0; } }
            else { flashA = flashFrom + ((flashOn ? 1 : 0) - flashFrom) * (float)t; busy = true; }
            return busy;
        }

        void DropPictures()
        {
            Surface.Drop(ref content); Surface.Drop(ref before);
            contentOld = true; pickerFrom = null;
            if (main != null && (!shown || main.H > S(60))) { Surface.Drop(ref main); back.Dispose(); }
        }

        internal Action FailPaint = null;          // tests

        int S(float v) { return IslandLayout.S(v, k); }

        /// <summary>Draws the island again after something on it changed.</summary>
        void Draw() { contentOld = true; Kick(); }

        void PaintNow()
        {
            int w, h;
            if (FailPaint != null) FailPaint();
            Compose(out w, out h);
            int x = PlaceX(screen.Left, screen.Width, w, shift), top = Math.Max(work.Top, screen.Top), y = top + S(Gap);
            bounds = new Rectangle(x, y, w, h);
            if (Headless) return;
            main.G.Flush(FlushIntention.Sync);
            IntPtr dc = Native.GetDC(IntPtr.Zero);
            try { Present(dc, main.Dc, w, h, x, y, 255); } finally { Native.ReleaseDC(IntPtr.Zero, dc); }
            shadow.Follow(bounds, Math.Min(h / 2f, Corner * k), k, Rectangle.FromLTRB(screen.Left, top, screen.Right, screen.Bottom), Handle);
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

        /// <summary>Draws the whole island into <see cref="main"/>, from its top left corner.</summary>
        void Compose(out int w, out int h)
        {
            var m = media.Current;
            var cover = cfg.IslandMedia && m != null ? m.Cover : null;
            if (!ReferenceEquals(cover, tintOf))
            {
                tintOf = cover; accent = IslandTint.Of(cover);
                foreach (var b in covers.Values) b.Dispose();
                covers.Clear();
            }
            TextRun.Trim(160);
            canvas.K = k; canvas.Accent = accent; canvas.NextMs = 0;
            wantTick = 0;

            float rest = 1 - Ease(expA * 3), open = layout.Size.Width > 0 ? Ease((expA - .3f) / .7f) : 0;
            var restSize = RestSize(hover && !expanded);
            // In steps of two around the size of the content, so that the content does not jump half a pixel while the edges move
            int still = expA > 0 && layout.Size.Width > 0 ? layout.Size.Width : to.Width;
            w = Math.Max(2, still + 2 * (int)Math.Round((cur.Width - still) / 2)); h = Math.Max(2, (int)Math.Round(cur.Height));
            Surface.Ready(ref main, Math.Max(w, Math.Max(to.Width, (int)from.Width) + (expanded ? S(12) : 0)), Math.Max(h, Math.Max(to.Height, (int)from.Height) + (expanded ? S(12) : 0)));
            var g = main.G;
            float radius = Math.Min(h / 2f, Corner * k), line = Math.Max(1f, k);
            using (var shape = Round(new RectangleF(0, 0, w, h), radius)) back.Fill(main, shape, w, h, radius, new Size(main.W, main.H), accent, k, Lang.RightToLeft);
            // The edge catches a little light at the top
            using (var edge = Round(new RectangleF(line / 2, line / 2, w - line, h - line), radius - line / 2))
            using (var light = new LinearGradientBrush(new RectangleF(0, -1, w, h + 2), Color.FromArgb(74, 255, 255, 255), Color.FromArgb(24, 255, 255, 255), 90f))
            using (var pen = new Pen(light, line)) g.DrawPath(pen, edge);

            float said = flash == null ? 0 : Ease(flashA);
            if (rest * (1 - said) > .01f) Layer(g, w, restSize, rest * (1 - said), lg => DrawRest(lg, restSize));
            if (flash != null && rest * said > .01f)
            {
                var size = FlashSize();
                var st = g.Save();
                using (var inside = Round(new RectangleF(0, 0, w, h), radius)) g.SetClip(inside);       // it is wider than the island at first
                Layer(g, w, size, rest * said, lg => DrawFlash(lg, size), (h - size.Height) / 2);
                g.Restore(st);
            }
            if (open > .01f) ComposeOpen(w, h, open);
        }

        void ComposeOpen(int w, int h, float open)
        {
            int cw = layout.Size.Width, ch = layout.Size.Height, dx = (w - cw) / 2;
            // A page is drawn only while it is open. On the way to closed, its last picture fades
            bool live = expanded && (page != IslandPage.Panel || panel != null && (panel.IsOpen || faking));
            if (live && (contentOld || content == null || content.W < cw || content.H < ch))
            {
                Surface.Ready(ref content, cw, ch);
                canvas.G = content.G; canvas.Hot = hot; canvas.Held = dragging == Kind.Empty ? null : dragItem;
                if (page == IslandPage.Panel) { DrawPanel(); }
                else DrawExpanded(canvas);
                contentOld = false;
                if (canvas.NextMs > 0) wantTick = wantTick > 0 ? Math.Min(wantTick, canvas.NextMs) : canvas.NextMs;
            }
            // Everything stands still and the lower edge glides over it, so the row of pages is always where the mouse left it
            bool moving = w != cw || h != ch;
            IntPtr clip = IntPtr.Zero;
            if (moving)
            {
                int d = (int)(2 * Math.Min(h / 2f, Corner * k));
                clip = CreateRoundRectRgn(0, 0, w + 1, h + 1, d, d);
                SelectClipRgn(main.Dc, clip);
            }
            float now = Ease(pageA);
            if (before != null && now < 1) main.Blend(before, dx, 0, cw, Math.Min(h, before.H), open * (1 - now));
            if (content != null) main.Blend(content, dx, 0, cw, Math.Min(h, ch), before == null ? open : open * now);
            if (moving) { SelectClipRgn(main.Dc, IntPtr.Zero); DeleteObject(clip); }
            if (layout.Picker == null) return;
            if (!moving) { DrawPicker(main.G, dx, open, now); return; }
            // While it opens the island is narrower than the row, and its corners are where the row is
            var st = main.G.Save();
            using (var inside = Round(new RectangleF(0, 0, w, h), Math.Min(h / 2f, Corner * k))) main.G.SetClip(inside);
            DrawPicker(main.G, dx, open, now);
            main.G.Restore(st);
        }

        void DrawPanel()
        {
            if (layout.Panel == null) return;
            var st = content.G.Save();
            content.G.SetClip(Rectangle.FromLTRB(0, layout.Top, content.W, layout.Bottom));
            bool ok = AskInside(panel, "Draw", () => panel.Draw(canvas, layout.Panel));
            content.G.Restore(st);
            if (!ok) canvas.NextMs = 0;       // what it managed to draw stays; no timer for a page that fails
        }

        /// <summary>The pages: the open one as a pill with its name, the others as icons.</summary>
        void DrawPicker(Graphics g, int dx, float alpha, float now)
        {
            var st = g.Save();
            g.TranslateTransform(dx, 0);
            canvas.G = g;
            // How wide a button that is not the open one is
            int open_ = pages.FindIndex(p => p.Info.Key == pageKey), n = Math.Min(layout.Picker.Length, pages.Count);
            float cell = layout.Picker[open_ == 0 ? 1 : 0].Width;
            for (int i = 0; i < n; i++)
            {
                RectangleF r = PickerPlace(i, now);
                if (!IslandPicker.Whole(r, layout.PickerRow)) continue;
                bool open = i == open_;
                bool lit = hot != null && hot.Kind == Kind.Page && hot.Index == i;
                float grown = Math.Max(0, Math.Min(1, (r.Width - cell) / (24 * k)));       // the pill grows out of the icon
                if (open) canvas.Fill(r, IslandCanvas.White((int)(36 * alpha)), 14);
                else if (lit) canvas.Fill(new RectangleF(r.X + k, r.Y, r.Width - 2 * k, r.Height), IslandCanvas.White((int)(22 * alpha)), 14);
                float d = S(IslandPicker.Icon), pad = (r.Width - d) / 2;
                if (open) { pad = (Math.Min(r.Width, cell) - d) / 2; pad += (12 * k - pad) * grown; }
                float ix = Lang.RightToLeft && open ? r.Right - pad - d : r.X + pad;
                DrawPageIcon(g, pages[i], new RectangleF(ix, r.Y + (r.Height - d) / 2, d, d), IslandCanvas.White((int)((open ? 245 : lit ? 225 : 150) * alpha)));
                if (!open) continue;
                float nameW = layout.Picker[i].Width - IslandPicker.Chrome * k + 2;       // while the pill grows, it uncovers the name
                if (nameW <= 8 * k) continue;       // left out: the row is full
                int shade = (int)Math.Round(245 * alpha * (pickerFrom == null ? 1 : now) / 15) * 15;       // few steps, so few lines of text are kept
                var name = new Rectangle((int)Math.Round(Lang.RightToLeft ? ix - 7 * k - nameW : ix + d + 7 * k), (int)r.Y, (int)Math.Ceiling(nameW), (int)r.Height);
                var clip = g.Save();
                g.SetClip(new RectangleF(r.X + 6 * k, r.Y, r.Width - 12 * k, r.Height), CombineMode.Intersect);
                canvas.Label(Lang.T(pages[i].Info.NameKey), name, NameSize, true, shade);
                g.Restore(clip);
            }
            if (layout.PickerScrolls) DrawMarks(g, alpha);
            int said = tip.Shown;
            if (said >= 0 && said < n)
            {
                string text = Lang.T(pages[said].Info.NameKey);
                var at = TipPlace(said);
                canvas.Fill(at, Color.FromArgb((int)(245 * alpha), 62, 62, 68), 7);
                canvas.Label(text, at, IslandCanvas.Small, false, (int)(240 * alpha), true);
            }
            g.Restore(st);
        }

        /// <summary>A button of the picker as it is drawn in this frame.</summary>
        RectangleF PickerPlace(int i, float now)
        {
            return pickerFrom != null && pickerFrom.Length == layout.Picker.Length ? IslandPicker.Between(pickerFrom[i], layout.Picker[i], now) : (RectangleF)layout.Picker[i];
        }

        /// <summary>A small arrow head at each side of a scrolled row that has more pages behind it.</summary>
        void DrawMarks(Graphics g, float alpha)
        {
            var row = layout.PickerRow;
            using (var pen = new Pen(IslandCanvas.White((int)(150 * alpha)), 1.4f * k))
            {
                pen.StartCap = pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                foreach (int way in new[] { -1, 1 })
                {
                    if (!Array.Exists(layout.Picker, p => way < 0 ? p.Left < row.Left - 1 : p.Right > row.Right + 1)) continue;
                    float x = (way < 0 ? row.Left : row.Right) + way * IslandPicker.Mark / 2 * k, y = row.Top + row.Height / 2f, a = 1.75f * k * way, b = 3.5f * k;
                    g.DrawLines(pen, new[] { new PointF(x - a, y - b), new PointF(x + a, y), new PointF(x - a, y + b) });
                }
            }
        }

        /// <summary>
        /// The item under a point of the layout. The pages are where they are drawn now, so that a click while the row moves
        /// hits the icon that is seen.
        /// </summary>
        Item At(Point p)
        {
            var it = layout.At(p);
            if (layout.Picker == null || pickerFrom == null) return it;
            if (it != null && it.Kind == Kind.Page) it = null;
            float now = Ease(pageA);
            for (int i = 0; i < layout.Picker.Length; i++)
            {
                var r = PickerPlace(i, now);
                if (IslandPicker.Whole(r, layout.PickerRow) && p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom) return new Item { Kind = Kind.Page, Index = i, Rect = Rectangle.Round(r) };
            }
            return it;
        }

        // ------------------------------------------------------------------ the name of a page under a resting mouse

        readonly PickerTip tip = new PickerTip();

        /// <summary>The mouse is on the button of this page, or on none (-1).</summary>
        void TipOver(int i)
        {
            // The open page needs none while its pill says the name in full
            if (i >= 0 && i < pages.Count && pages[i].Info.Key == pageKey && layout.Picker[i].Width >= IslandCanvas.TextWidth(Lang.T(pages[i].Info.NameKey), NameSize, true, k) + IslandPicker.Chrome * k - 1) i = -1;
            bool gone = tip.Over(i, Ticks);
            ArmTip();
            if (gone && expanded) Kick();
        }

        void DismissTip() { bool gone = tip.Dismiss(); ArmTip(); if (gone && expanded) Kick(); }

        /// <summary>The timer runs only while a name is waiting to appear.</summary>
        void ArmTip()
        {
            tipTimer.Stop();
            double wait = tip.Wait(Ticks);
            if (wait < 0) return;
            tipTimer.Interval = Math.Max(1, (int)Math.Ceiling(wait)); tipTimer.Start();
        }

        void TipTick(double now)
        {
            bool came = tip.Due(now);
            ArmTip();
            if (came && expanded) Kick();
        }

        Rectangle TipPlace(int i) { return IslandPicker.Label(layout.Picker[i], IslandCanvas.TextWidth(Lang.T(pages[i].Info.NameKey), IslandCanvas.Small, false, k), layout.Size.Width, k); }

        const float NameSize = 12;

        void DrawPageIcon(Graphics g, LivePage p, RectangleF r, Color c)
        {
            if (p.Panel != null) { var st = g.Save(); if (!AskInside(p.Panel, "DrawIcon", () => p.Panel.DrawIcon(g, r, c))) { g.Restore(st); IslandIcons.Draw(g, Glyph.Hub, r, c, false, false); } else g.Restore(st); } else IslandIcons.Draw(g, p.Info.Glyph, r, c, false, false);
        }

        /// <summary>The closed content is drawn at its full size, centred, and fades.</summary>
        void Layer(Graphics g, int width, Size size, float alpha, Action<Graphics> draw, int dy = 0)
        {
            int dx = (width - size.Width) / 2;
            if (alpha >= .99f)
            {
                var st = g.Save();
                g.TranslateTransform(dx, dy);
                draw(g);
                g.Restore(st);
                return;
            }
            using (var layer = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb))
            {
                using (var lg = Surface.Smooth(layer)) draw(lg);
                using (var ia = new ImageAttributes())
                {
                    ia.SetColorMatrix(new ColorMatrix { Matrix33 = alpha });
                    g.DrawImage(layer, new Rectangle(dx, dy, size.Width, size.Height), 0, 0, size.Width, size.Height, GraphicsUnit.Pixel, ia);
                }
            }
        }

        // ------------------------------------------------------------------ at rest

        Rectangle Flip(Rectangle r, int width) { return Lang.RightToLeft ? new Rectangle(width - r.Right, r.Y, r.Width, r.Height) : r; }

        void DrawRest(Graphics g, Size size)
        {
            var m = media.Current;
            bool still = hiddenByGame || !motion;        // over a game, or without animations in Windows, nothing moves
            if (!Playing || m == null)
            {
                if (!ClockShown) return;
                string time, date;
                ClockText(out time, out date);
                canvas.G = g;
                float tw = IslandCanvas.TextWidth(time, TimeSize, true, k), dw = date.Length > 0 ? IslandCanvas.TextWidth(date, DateSize, false, k) : 0, all = tw + (dw > 0 ? S(9) + dw : 0), x = (size.Width - all) / 2;
                bool rtl = Lang.RightToLeft;
                canvas.Label(time, new Rectangle((int)Math.Round(rtl ? x + all - tw : x), 0, (int)Math.Ceiling(tw) + 1, size.Height), TimeSize, true, 240);
                if (dw > 0) canvas.Label(date, new Rectangle((int)Math.Round(rtl ? x : x + all - dw), 0, (int)Math.Ceiling(dw) + 1, size.Height), DateSize, false, 165);
                return;
            }
            if (cfg.Island == IslandMode.Notch)
            {
                // At most a hint: one small light dot, not moving
                int d = S(4);
                using (var br = new SolidBrush(accent)) g.FillEllipse(br, size.Width - S(9) - d, (size.Height - d) / 2f, d, d);
                return;
            }
            var cover = Flip(IslandLayout.RestCover(size, k), size.Width);
            DrawCover(g, cover, S(6));
            if (cfg.Island == IslandMode.Compact)
            {
                var r = Flip(IslandLayout.RestBars(size, k), size.Width);
                double t = still ? 0 : Environment.TickCount / 1000.0;
                float[] speed = { 6.1f, 8.3f, 5.2f, 7.4f };
                using (var br = new SolidBrush(accent))
                    for (int i = 0; i < 4; i++)
                    {
                        float v = .3f + .7f * (float)Math.Abs(Math.Sin(t * speed[i] + i * 1.7));
                        float bw = r.Width / 4f - S(1), bh = r.Height * v, bx = r.X + i * r.Width / 4f;
                        using (var p = Round(new RectangleF(bx, r.Bottom - bh, bw, bh), bw / 2)) g.FillPath(br, p);
                    }
                wantTick = still ? 0 : 150;
                return;
            }
            var area = Flip(IslandLayout.RestText(size, k), size.Width);
            using (var f = new Font("Segoe UI Semibold", 12.5f * k, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                var run = TextRun.Make(m.Title.Length > 0 ? m.Title : m.Artist, f, 600, Color.FromArgb(240, 255, 255, 255), 4000, 0);
                float y = area.Y + (area.Height - 12.5f * k * 1.34f) / 2;
                if (run.Width <= area.Width) { run.Draw(g, Lang.RightToLeft ? area.Right - run.Width : area.X, y); return; }
                bool moving = false; double wait = 0;
                float off = still ? 0 : Marquee.Offset(Ticks - marqueeStart, run.Width, area.Width, k, out moving, out wait);
                var st = g.Save();
                g.SetClip(area, CombineMode.Intersect);
                run.Draw(g, area.X + off, y);
                if (moving) run.Draw(g, area.X + off + Marquee.Period(run.Width, k), y);
                g.Restore(st);
                wantTick = still ? 0 : moving ? 33 : (int)Math.Max(60, Math.Min(2600, wait));
            }
        }

        // ------------------------------------------------------------------ a short message

        /// <summary>
        /// Shows a short message on the closed island: it grows softly out of the resting shape and goes back after
        /// FlashInfo.Ms. The newest one wins; one of the same kind changes the one on screen in place. Nothing happens
        /// while the island is open or not on screen (off, hidden over a game as the settings say, locked).
        /// UI thread only.
        /// </summary>
        /// <returns>true if it is shown</returns>
        public bool Flash(FlashInfo f)
        {
            if (f == null || !shown || expanded || IsDisposed) return false;
            if (flash == null || flash.Kind != f.Kind) flashWidth = 0;
            flash = f;
            if (!flashOn) { flashOn = true; flashFrom = flashA; flashStart = motion ? Ticks : Never; }
            flashWidth = FlashSize().Width;
            flashTimer.Stop(); flashTimer.Interval = Math.Max(300, f.Ms); flashTimer.Start();
            Retarget(IslandMotion.Move.Open);
            Kick();
            return true;
        }

        void EndFlash()
        {
            flashTimer.Stop();
            if (!flashOn) return;
            flashOn = false; flashFrom = flashA; flashStart = motion ? Ticks : Never;
            if (expanded) return;
            Retarget(IslandMotion.Move.Close);
            Kick();
        }

        Size FlashSize() { return FlashLayout.Size(IslandCanvas.TextWidth(flash.Text, FlashLayout.TextSize, true, k), flash.Level.HasValue, k, flashWidth); }

        void DrawFlash(Graphics g, Size size)
        {
            Rectangle icon, text, bar;
            FlashLayout.Place(size, flash.Level.HasValue, k, Lang.RightToLeft, out icon, out text, out bar);
            canvas.G = g;
            IslandIcons.Draw(g, flash.Glyph, icon, IslandCanvas.White(240), flash.Off, flash.On);
            canvas.Label(flash.Text, text, FlashLayout.TextSize, true, 240);
            if (flash.Level.HasValue)
            {
                int pad = S(IslandLayout.SliderPad);
                bar.Inflate(pad, 0);       // the bar itself ends where the rectangle does
                canvas.Slider(bar, flash.Level.Value, !flash.Off, false);
            }
        }

        void DrawCover(Graphics g, Rectangle r, int radius)
        {
            var m = media.Current;
            using (var path = Round(r, radius))
            {
                if (m != null && m.Cover != null)
                {
                    // Scaled once for each size; as a brush its corners are smooth, which a clip would not give
                    Bitmap b;
                    if (!covers.TryGetValue(r.Width, out b))
                    {
                        covers[r.Width] = b = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppPArgb);
                        using (var bg = Surface.Smooth(b)) using (var ia = new ImageAttributes()) { ia.SetWrapMode(WrapMode.TileFlipXY); bg.DrawImage(m.Cover, new Rectangle(0, 0, r.Width, r.Height), 0, 0, m.Cover.Width, m.Cover.Height, GraphicsUnit.Pixel, ia); }
                    }
                    using (var br = new TextureBrush(b, WrapMode.TileFlipXY)) { br.TranslateTransform(r.X, r.Y); g.FillPath(br, path); }
                    return;
                }
                using (var br = new SolidBrush(Color.FromArgb(30, 255, 255, 255))) g.FillPath(br, path);
                var icon = m != null && m.AppId.Length > 0 ? AppCatalog.IconOf(m.AppId) : null;
                if (icon != null) g.DrawImage(icon, new RectangleF(r.X + r.Width * .2f, r.Y + r.Height * .2f, r.Width * .6f, r.Height * .6f));
                else IslandIcons.Draw(g, Glyph.Note, new RectangleF(r.X + r.Width * .27f, r.Y + r.Height * .27f, r.Width * .46f, r.Height * .46f), Color.FromArgb(190, 255, 255, 255), false, false);
            }
        }

        // ------------------------------------------------------------------ opened

        static readonly Color Gold = Color.FromArgb(255, 0xFF, 0xC5, 0x3D);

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
            contentOld = true;
            hot = Again(hot); dragItem = Again(dragItem) ?? dragItem;
            // Its text box is gone. What the page shows instead is the answer to the last key: with the mouse elsewhere the island
            // stays for it as after a click
            if (typing != null && !layout.Items.Exists(i => i.Field == typing)) { LeaveField(); focus.End(); Stay(); CloseSoon(); }
            if (menu == IslandMenu.Channels)
                foreach (var it in layout.Items)
                    if ((it.Kind == Kind.ChannelRow || it.Kind == Kind.ChannelStar) && it.Index < rows.Count && rows[it.Index].Kind == 'I')
                        it.Enabled = false;
        }

        /// <summary>The same item in the new layout, if it is still there: what is under the mouse stays lit when a page is laid out again.</summary>
        Item Again(Item was) { return was == null || was.Kind != Kind.Panel ? null : layout.Items.Find(i => i.Kind == was.Kind && i.Id == was.Id && i.Index == was.Index); }

        IslandView View()
        {
            var m = laidFor = media.Current;
            return new IslandView
            {
                Page = page, Build = BuildPanel, Room = Room, Pages = pages.Count, Current = pages.FindIndex(p => p.Info.Key == pageKey), Rtl = Lang.RightToLeft,
                NameWidth = pages.Count < 2 ? 0 : IslandCanvas.TextWidth(Lang.T("island." + pageKey), NameSize, true, k),
                HasMedia = m != null, CanPrev = m != null && m.CanPrev, CanNext = m != null && m.CanNext, CanToggle = m != null && m.CanToggle,
                HasSeek = m != null && m.HasTimeline, CanSeek = m != null && m.HasTimeline && m.CanSeek,
                AppVolume = appOk,
                Discord = ds.Status, InVoice = ds.InVoice, Streaming = ds.Streaming, ShareOk = ds.ShareKnown, StopKnown = ds.StreamPid > 0,
                Menu = menu, FavCount = Favourites().Count, SoundCount = ds.Sounds.Length, WindowCount = windows.Count, ChannelCount = rows.Count, OutputCount = outputs.Devices.Length, HubCount = hub.Rows.Length, Scroll = scroll,
                CanOpenApp = m != null && AppFocus.Known(m.AppId),
            };
        }

        /// <summary>From the island to the bottom of the screen, with as much free there as above. Without a screen (pictures): a common one.</summary>
        float Room { get { return FakeRoom > 0 ? FakeRoom : work.Height <= 0 || faking ? 1000 : work.Height / k - 2 * Gap; } }
        internal float FakeRoom = 0;

        float BuildPanel(PanelLayout l)
        {
            float h = 0;
            if (panel != null && AskInside(panel, "Build", () => h = panel.Build(l))) return h;
            l.Items.Clear();                // an empty page, from which the others can still be reached
            return PanelLayout.Row;
        }

        /// <summary>What a page asked for while it was being laid out or drawn is done now, once: a page that always asks would never end.</summary>
        void PutOff()
        {
            if (!changed || inPanel) return;
            changed = false;
            if (puttingOff || panel == null) return;
            var p = panel;
            post(delegate { puttingOff = true; try { Rebuild(p); } finally { puttingOff = false; changed = false; } });
        }

        /// <summary>Works out the opened island again and moves to its size.</summary>
        void Rebuild()
        {
            int was = layout.Size.Height;
            bool under = expanded && !opening && bounds.Contains(world.Mouse);
            BuildLayout();
            // The user's own change, or one that takes the island away from under the mouse
            if (expanded && !opening && (byHand ? layout.Size.Height != was : under && layout.Size.Height < was)) Stay();
            if (FollowingPage) Pace(panel);       // what it waits for is known once it has seen what plays
            if (expanded) { Retarget(opening ? IslandMotion.Move.Open : IslandMotion.Move.Glide); Kick(); }
        }

        bool opening;                       // the size it is going to now is the first one after it was opened

        void Rebuild(IslandPanel p)
        {
            if (IsDisposed || !shown || !expanded || p != panel || !p.IsOpen || settling) return;
            Pace(p);
            if (inPanel) changed = true; else Rebuild();
        }

        /// <summary>What a slider that may be dragged looks like: with its knob while the mouse is on it.</summary>
        bool Lit(Item it) { return it.Enabled && (ReferenceEquals(it, hot) || dragging == it.Kind); }

        static string Clock_(TimeSpan t) { return t.TotalHours >= 1 ? (int)t.TotalHours + t.ToString(@"\:mm\:ss") : (int)t.TotalMinutes + t.ToString(@"\:ss"); }

        /// <summary>The three pages that live here.</summary>
        void DrawExpanded(IslandCanvas c)
        {
            var g = c.G;
            var m = media.Current;
            foreach (var it in layout.Items)
            {
                var r = it.Rect;
                bool lit = Lit(it);
                var ink = IslandCanvas.White(it.Enabled ? 235 : 80);
                Rectangle text, box;
                switch (it.Kind)
                {
                    case Kind.Cover: DrawCover(g, r, S(13)); if (lit) c.Plate(r, 36, 13); break;
                    case Kind.Title: c.Label(m == null ? "" : (m.Title.Length > 0 ? m.Title : m.Artist), r, IslandCanvas.Title, true, lit ? 255 : 245); break;
                    case Kind.Artist: c.Label(m == null || m.Title.Length == 0 ? "" : m.Artist, r, IslandCanvas.Body, false, lit ? 230 : 165); break;
                    case Kind.Join:
                        c.Plate(r, lit ? 30 : 14, 9);
                        c.Label(DiscordLine(), new Rectangle(r.X + (c.Rtl ? S(28) : S(10)), r.Y, r.Width - S(38), r.Height), 12.5f, false, 210);
                        c.Icon(Glyph.Chevron, c.Trail(r, 10), 10, IslandCanvas.White(130));
                        break;
                    case Kind.Leave:
                        if (it.Index == 0) { c.Plate(r, lit ? 44 : 20, 10); c.Icon(Glyph.Exit, r, 20, IslandIcons.Alert); break; }
                        c.Plate(r, lit ? 52 : 28, 9);
                        c.Label(Lang.T("island.d.leave"), r, 12, true, 235, true);
                        break;
                    case Kind.Channels: c.Button(it, Glyph.Enter, 20, menu == IslandMenu.Channels); break;
                    case Kind.OpenDiscord: c.Quiet(it, Glyph.Open); break;
                    case Kind.ChannelStar:
                    {
                        if (it.Index >= rows.Count) break;
                        var cr = rows[it.Index];
                        if (cr.Kind == 'F' || cr.Kind == 'R' || cr.Kind == 'C') c.Icon(Glyph.Star, r, 15, cr.Star ? Gold : IslandCanvas.White(lit ? 240 : 95), false, cr.Star);
                        else if (cr.Kind == 'B') DrawBack(g, c.Middle(r, 11));
                        break;
                    }
                    case Kind.ChannelRow:
                    {
                        if (it.Index >= rows.Count) break;
                        var cr = rows[it.Index];
                        text = new Rectangle(r.X + S(8), r.Y, r.Width - S(16), r.Height);
                        if (cr.Kind == 'I') { c.Label(cr.Text, text, 12.5f, false, 150); break; }
                        c.Row(it, cr.Id.Length > 0 && cr.Id == ds.ChannelId);
                        if (cr.Kind == 'G') text = new Rectangle(text.X + (c.Rtl ? S(20) : 0), text.Y, text.Width - S(20), text.Height);
                        c.Label(cr.Text, text, 12.5f, cr.Kind == 'B', cr.Id.Length > 0 && cr.Id == ds.Joining ? 120 : 230);
                        if (cr.Kind == 'G') c.Icon(Glyph.Chevron, c.Trail(r, 10), 10, IslandCanvas.White(120));
                        break;
                    }
                    case Kind.Line: c.Label(page == IslandPage.Media ? MediaLine() : page == IslandPage.Hub ? Lang.T("island.hub.open") : DiscordLine(), r, IslandCanvas.Body, page == IslandPage.Hub || menu != IslandMenu.None, page == IslandPage.Hub || menu != IslandMenu.None ? 235 : 190); break;
                    case Kind.Outputs: c.Quiet(it, Glyph.Outputs, 16, menu == IslandMenu.Outputs); break;
                    case Kind.OutputRow:
                    {
                        var list = outputs.Devices;
                        if (it.Index >= list.Length) break;
                        var d = list[it.Index];
                        c.Row(it, d.Default);
                        box = c.Lead(r, 14, out text);
                        if (d.Default) c.Icon(Glyph.Check, box, 14, accent);
                        c.Label(AudioOutputs.DisplayName(d.Name), text, 12.5f, d.Default, d.Default ? 245 : 220);
                        break;
                    }
                    case Kind.Prev: case Kind.Next:
                        if (lit) c.Plate(r, 32, 17);
                        c.Icon(it.Kind == Kind.Prev ? Glyph.Prev : Glyph.Next, r, 17, ink);
                        break;
                    case Kind.Play:
                        // The one thing the eye should find first: a light disc with a dark sign
                        c.Plate(r, !it.Enabled ? 40 : lit ? 255 : 236, 22);
                        c.Icon(m != null && m.Playing ? Glyph.Pause : Glyph.Play, r, 18, it.Enabled ? Color.FromArgb(255, 16, 16, 20) : IslandCanvas.White(90));
                        break;
                    case Kind.Seek: c.Slider(r, m != null && m.HasTimeline ? (float)(DisplayedPosition(m).Ticks / (double)m.Length.Ticks) : 0f, true, lit); break;       // a player that cannot seek still shows where it is
                    case Kind.Elapsed: if (m != null && m.HasTimeline) c.Label(Clock_(DisplayedPosition(m)), r, IslandCanvas.Small, false, 150); break;
                    case Kind.Length: if (m != null && m.HasTimeline) c.LabelEnd(Clock_(m.Length), r, IslandCanvas.Small, false, 150); break;
                    case Kind.MuteApp:
                    {
                        if (lit) c.Plate(r, 32, 8);
                        var appIcon = m != null && m.AppId.Length > 0 && it.Enabled ? AppCatalog.IconOf(m.AppId) : null;
                        if (appIcon != null && !appMuted) g.DrawImage(appIcon, c.Middle(r, 17));
                        else c.Icon(Glyph.Speaker, r, 17, ink, appMuted && it.Enabled);
                        break;
                    }
                    case Kind.MutePc:
                        if (lit) c.Plate(r, 32, 8);
                        c.Icon(Glyph.Monitor, r, 17, ink, pcMuted);
                        break;
                    case Kind.VolApp: c.Slider(r, appLevel, it.Enabled && !appMuted, lit); break;
                    case Kind.VolPc: c.Slider(r, pcLevel, pcKnown && !pcMuted, lit); break;
                    case Kind.Mic: case Kind.Deaf:
                    {
                        bool deaf = it.Kind == Kind.Deaf, off = deaf ? ds.Deafened : ds.Muted || ds.Deafened;
                        c.Plate(r, off ? 44 : lit ? 40 : 20, 10);
                        c.Icon(deaf ? Glyph.Headphones : Glyph.Mic, r, 20, off ? IslandIcons.Alert : ink, off);
                        break;
                    }
                    case Kind.Sounds: c.Button(it, Glyph.Speaker, 20, menu == IslandMenu.Sounds || menu == IslandMenu.Edit); break;
                    case Kind.Share:
                        if (!ds.Streaming) { c.Button(it, Glyph.Share, 20, menu == IslandMenu.Windows); break; }
                        c.Plate(r, 44, 10);
                        c.Icon(Glyph.Share, r, 20, IslandIcons.Alert, false, true);
                        break;
                    case Kind.Setup:
                        c.Plate(r, lit ? 66 : 42, 17);
                        c.Label(Lang.T("island.d.open"), r, IslandCanvas.Body, true, 240, true);
                        break;
                    case Kind.EditToggle: c.Quiet(it, menu == IslandMenu.Edit ? Glyph.Check : Glyph.Pencil); break;
                    case Kind.Sound:
                    {
                        var favs = Favourites();
                        c.Plate(r, lit ? 48 : 24, 9);
                        if (it.Index < favs.Count) c.Label(favs[it.Index].Name, new Rectangle(r.X + S(6), r.Y, r.Width - S(12), r.Height), 12, false, ds.CanPlay(favs[it.Index]) ? 235 : 110, true);
                        break;
                    }
                    case Kind.SoundRow:
                    {
                        c.Row(it);
                        if (it.Index >= sounds.Length) break;
                        var s = sounds[it.Index];
                        bool fav = memory.Sounds.Contains(s.Key);
                        box = c.Lead(r, 15, out text);
                        c.Icon(Glyph.Star, box, 15, fav ? Gold : IslandCanvas.White(95), false, fav);
                        c.Label(s.Name, text, 12.5f, false, ds.CanPlay(s) ? 230 : 110);
                        break;
                    }
                    case Kind.WindowRow:
                    {
                        c.Row(it, confirm == it.Index);
                        if (it.Index >= windows.Count) break;
                        var w = windows[it.Index];
                        Bitmap ic;
                        if (!windowIcons.TryGetValue(w.Path, out ic)) windowIcons[w.Path] = ic = WindowList.IconOf(w.Path);
                        box = c.Lead(r, 16, out text);
                        if (ic != null) g.DrawImage(ic, box);
                        c.Label(w.Program.Length > 0 ? w.Program + (w.Count > 1 ? " (" + w.Count + ")" : "") + "  -  " + w.Title : w.Title, text, 12.5f, false, 230);
                        break;
                    }
                    case Kind.HubRow:
                    {
                        c.Row(it);
                        var list = hub.Rows;
                        if (it.Index >= list.Length) break;
                        var h = list[it.Index];
                        Bitmap ic = null;
                        if (h.OwnApp) ic = AppCatalog.IconOf(h.AppId);       // kept there
                        if (ic == null && h.Path.Length > 0 && !windowIcons.TryGetValue(h.Path, out ic)) windowIcons[h.Path] = ic = WindowList.IconOf(h.Path);
                        box = c.Lead(r, 16, out text);
                        if (ic != null) g.DrawImage(ic, box);
                        c.Label(h.Title, text, 12.5f, false, 230);
                        break;
                    }
                    case Kind.Empty: c.Label(EmptyLine(), r, 12.5f, false, 150); break;
                }
            }
        }

        /// <summary>The arrow back to the list of servers: the chevron the other way round.</summary>
        static void DrawBack(Graphics g, RectangleF r)
        {
            var st = g.Save();
            g.TranslateTransform(r.X + r.Width / 2, r.Y + r.Height / 2);
            g.ScaleTransform(-1, 1);
            IslandIcons.Draw(g, Glyph.Chevron, new RectangleF(-r.Width / 2, -r.Height / 2, r.Width, r.Height), IslandCanvas.White(190), false, false);
            g.Restore(st);
        }

        bool Reversed { get { return Lang.RightToLeft; } }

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
            return m.PositionNow();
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
            seekSentAt = Ticks;
            seekBaseKey = m.Key;
            seekBasePos = m.Position;
            seekBaseAt = m.PositionAt;
            media.Seek((m.StartTime + target).Ticks);
        }

        // ------------------------------------------------------------------ opening and closing

        public bool CanOpen { get { return shown && AnyPage; } }

        /// <param name="want">the page to open on; null: the one that was open last</param>
        void Expand(string want = null)
        {
            if (expanded || !CanOpen) return;
            string first = want ?? (PageOn(memory.Page) ? memory.Page : pages[0].Info.Key);
            if (want == null && first == "media" && media.Current == null)       // nothing to show there
            {
                var next = pages.Find(p => p.Info.Key != "media" && !Bare(p));
                if (next != null) first = next.Info.Key;
            }
            Use(first);
            menu = IslandMenu.None; scroll = 0; confirm = -1; guildView = "";
            UpdateScreen();
            ds = Discord.State;
            expanded = true; hover = false;
            flashTimer.Stop(); flashOn = false;       // a message fades out with the rest of the closed island, see Step
            Fade();
            ReadVolumes();
            outputs.ClearError();
            if (cfg.IslandMedia) outputs.Refresh();
            if (page == IslandPage.Hub) hub.Refresh();
            OpenPanel();
            if (!expanded) return;          // it closed the island again
            opening = true;
            try { Rebuild(); } finally { opening = false; }
            if (!expanded) return;
            LookForMouse();
            if (hookMouse == IntPtr.Zero && !Headless) hookMouse = SetWindowsHookEx(14, mouseProc, GetModuleHandle(null), 0);
            if (page == IslandPage.Media) volTimer.Start();
        }

        bool Bare(LivePage p)
        {
            bool none = false;
            if (p.Panel != null) Ask(p.Panel, "NothingToShow", () => none = p.Panel.NothingToShow);
            return none;
        }

        /// <summary>Makes a page the open one; nothing is drawn yet.</summary>
        void Use(string key)
        {
            var p = pages.Find(x => x.Info.Key == key);
            pageKey = key; page = p.Info.Page; panel = p.Panel;
        }

        void OpenPanel()
        {
            if (panel == null) return;
            var p = panel;
            p.IsOpen = true;
            settling = true;        // the page is laid out right after this anyway
            try { Ask(p, "Opened", p.Opened); Pace(p); } finally { settling = false; }
        }

        /// <summary>Ticks as often as the page asks now.</summary>
        void Pace(IslandPanel p)
        {
            int every = 0;
            Ask(p, "TickMs", () => every = p.TickMs);
            if (every <= 0 || !p.IsOpen) tickTimer.Stop();
            else if (!tickTimer.Enabled || tickTimer.Interval != every) { tickTimer.Interval = every; tickTimer.Start(); }
        }

        void ClosePanel()
        {
            tickTimer.Stop();
            EndDrag();
            mouseOver = false;
            if (panel == null || !panel.IsOpen) return;
            panel.IsOpen = false;
            Ask(panel, "Closed", panel.Closed);
        }

        /// <summary>The page was left, or another window took the mouse: a drag that was going on ends where it was last.</summary>
        void EndDrag()
        {
            if (dragging != Kind.Panel) return;
            var it = dragItem;
            dragging = Kind.Empty; dragItem = null; pressed = null;
            if (Capture) Capture = false;
            if (panel != null) Ask(panel, "Drag", () => panel.Drag(it, dragAt, DragStep.End));
        }

        void Fade() { fadeFrom = expA; fadeStart = motion ? Ticks : Never; }

        // After it changed its shape the island waits for a mouse that it left outside
        double stayUntil = Never;
        bool byHand;                        // a click or the wheel is being acted on

        void ByHand(Action what) { bool was = byHand; byHand = true; try { what(); } finally { byHand = was; } }

        void Stay() { stayUntil = Ticks + StayMs; if (closeTimer.Enabled) CloseLater(); }

        /// <summary>The mouse is not on the island: it closes in a moment, unless the mouse comes back.</summary>
        void CloseLater()
        {
            closeTimer.Stop();
            closeTimer.Interval = Math.Max(CloseDelayMs, (int)Math.Ceiling(Math.Max(0, stayUntil - Ticks)));
            closeTimer.Start();
        }

        void CloseDue() { closeTimer.Stop(); if (expanded && dragging == Kind.Empty && !moving) Collapse(); }

        internal void Collapse()
        {
            if (!expanded) return;
            expanded = false; hover = false; hoverOpened = 0;
            TellSight();
            StopTyping();
            ClosePanel();
            menu = IslandMenu.None;
            outputs.ClearError();
            hub.Clear();
            Discord.ClearJoin();
            ds.Join = JoinResult.None;
            closeTimer.Stop(); volTimer.Stop(); stayUntil = Never;
            TipOver(-1);
            Fade();
            if (flash != null) { flashFrom = flashA; flashStart = motion ? Ticks : Never; }       // closed again before it was gone
            dragging = Kind.Empty; dragItem = null; moving = moved = false; Capture = false;
            if (hookMouse != IntPtr.Zero) { UnhookWindowsHookEx(hookMouse); hookMouse = IntPtr.Zero; }
            DropVolumes();
            CloseIcons();
            windows = new List<ShareWindow>();
            hot = pressed = null;
            turnedAt = 0;
            Cursor = Cursors.Default;
            if (shown) { Retarget(IslandMotion.Move.Close); Kick(); }
        }

        /// <param name="keep">the user's own choice, so the page to open next time</param>
        void SetPage(string key, bool keep = true)
        {
            if (pageKey == key || !PageOn(key)) return;
            bool open = expanded;
            StopTyping();
            DismissTip();
            ClosePanel();
            if (open && !expanded) return;       // the page that was left closed the island: nothing may be opened on it
            if (motion && expanded && content != null)
            {
                // The page before fades out as the picture it is now
                Surface.Drop(ref before);
                before = content; content = null;
                // From where the icons are drawn now, also in the middle of a turn
                if (layout.Picker != null)
                {
                    float now = Ease(pageA);
                    pickerFrom = layout.Picker.Select((r, i) => Rectangle.Round(PickerPlace(i, now))).ToArray();
                }
                pageStart = Ticks; pageA = 0;
            }
            Use(key);
            menu = IslandMenu.None; scroll = 0;
            outputs.ClearError();
            if (keep) { memory.Page = key; SaveMemory(); }
            if (page == IslandPage.Media) { ReadVolumes(); volTimer.Start(); } else volTimer.Stop();
            if (page == IslandPage.Hub) hub.Refresh(); else hub.Clear();
            OpenPanel();
            if (expanded) { if (byHand) Stay(); Rebuild(); LookForMouse(); }
        }

        /// <summary>One page on or back, as far as there are any.</summary>
        void NextPage(int by)
        {
            int i = pages.FindIndex(p => p.Info.Key == pageKey) + by;
            if (expanded && dragging == Kind.Empty && !moving && i >= 0 && i < pages.Count) SetPage(pages[i].Info.Key);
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
                if (lastKey.Length == 0 || m == null || !lastKey.StartsWith(m.Key)) { TextRun.Trim(); marqueeStart = Ticks; }
                lastKey = key;
            }
            if (enabled && hiddenByGame) Decide();       // over a game it may depend on whether something plays
            if (!shown) return;
            if (expanded) { if (page == IslandPage.Media) ReadVolumes(); Rebuild(); }
            else { Retarget(IslandMotion.Move.Glide); Kick(); }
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
            bool waited = seekPending;
            ClearSeekIfUpdated(media.Current);
            if (!shown || !expanded || waited == seekPending && LooksAs(laidFor, media.Current)) return;
            if (page == IslandPage.Media || FollowingPage) Rebuild();
        }

        /// <summary>Some players report their place all the time: a report that changes nothing to see paints nothing.</summary>
        static bool LooksAs(MediaInfo a, MediaInfo b)
        {
            return a != null && b != null && a.Key == b.Key && a.Length == b.Length && a.CanSeek == b.CanSeek && a.Playing == b.Playing && a.PlaybackRate == b.PlaybackRate
                && Math.Abs((a.PositionNow() - b.PositionNow()).TotalSeconds) < .2;
        }

        bool FollowingPage { get { bool yes = false; if (page == IslandPage.Panel && panel != null) Ask(panel, "FollowsMedia", () => yes = panel.FollowsMedia); return yes; } }

        MediaInfo IMediaSource.Media { get { return media.Current; } }
        TimeSpan IMediaSource.MediaPosition
        {
            get
            {
                var m = media.Current;
                if (seekPending && Ticks - seekSentAt > 3000) seekPending = false;     // the player ignored it
                return m == null ? TimeSpan.Zero : DisplayedPosition(m);
            }
        }
        void IMediaSource.SeekTo(TimeSpan t) { var m = media.Current; if (m != null && m.HasTimeline && m.CanSeek) CommitSeek(m, t); }
        bool IMediaSource.MediaMotion { get { return motion; } }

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
            if (!expanded && shown && !hover) { hover = true; Retarget(IslandMotion.Move.Glide); Kick(); }
            if (!expanded && cfg.IslandHover) { hoverTimer.Stop(); hoverTimer.Start(); }
        }

        const int HoverMs = 300, HoverGuardMs = 400;
        int hoverOpened;      // when the mouse alone opened it, or 0

        void HoverOpen()
        {
            Point at;
            if (expanded || moving || !cfg.IslandHover || !Native.VisibleCursor(out at) || !bounds.Contains(at)) return;      // in a game the hidden cursor may be anywhere
            Expand();
            if (expanded) hoverOpened = Mark(Environment.TickCount);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hoverTimer.Stop();
            TipOver(-1);
            TellMouse(false);
            if (dragging != Kind.Empty || moving) return;
            SetHot(null);
            if (expanded) { if (typing == null) CloseLater(); }       // while writing it stays
            else if (hover) { hover = false; Retarget(IslandMotion.Move.Glide); Kick(); }
        }

        bool mouseOver;       // anywhere over the opened island, see IslandPanel.MouseOver

        bool OverIsland(Point p) { return p.X >= 0 && p.X < layout.Size.Width && p.Y >= 0 && p.Y < layout.Size.Height; }

        void TellMouse(bool over)
        {
            if (over == mouseOver || !expanded || panel == null || !panel.IsOpen) return;
            mouseOver = over;
            var p = panel;
            Ask(p, "MouseOver", () => p.MouseOver(over));
        }

        /// <summary>A page may come up under a mouse that rests, which sends no move. The island may still be growing, so the screen counts.</summary>
        void LookForMouse()
        {
            if (Headless) return;
            var at = Cursor.Position;
            if (bounds.Contains(at)) TellMouse(OverIsland(new Point(at.X - bounds.X - (bounds.Width - layout.Size.Width) / 2, at.Y - bounds.Y)));
        }

        Point ToLayout(Point p) { return new Point(p.X - (bounds.Width - layout.Size.Width) / 2, p.Y); }

        void SetHot(Item it)
        {
            if (ReferenceEquals(hot, it)) return;
            hot = it;
            Cursor = it != null && it.Field != null ? Cursors.IBeam : it != null || !expanded ? Cursors.Hand : Cursors.Default;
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
            TellMouse(OverIsland(ToLayout(e.Location)));
            if (dragging == Kind.Panel) { dragAt = ToLayout(e.Location); Ask(panel, "Drag", () => panel.Drag(dragItem, dragAt, DragStep.Move)); return; }
            if (dragging != Kind.Empty) { Drag(e.X); return; }
            if (pressed != null && pressed.DragsOut && (e.Button & MouseButtons.Left) != 0 && Pulled(ToLayout(e.Location))) { PullOut(pressed); return; }
            var it = At(ToLayout(e.Location));
            SetHot(it != null && it.Enabled ? it : null);
            TipOver(it != null && it.Kind == Kind.Page ? it.Index : -1);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            // A row's click closes the island; the second click of a double click must not bring it back
            // Unsigned, and forgotten once old: the tick counter goes round
            spent = !expanded && closedByPage != 0 && unchecked((uint)(Environment.TickCount - closedByPage)) < IslandPanel.SettleTime.TotalMilliseconds;
            if (spent) return;
            closedByPage = 0;
            hoverTimer.Stop();
            DismissTip();
            // Right after the mouse alone opened it, a click was meant to open it: it must not press what has just appeared there. It can still become a move.
            bool early = hoverOpened != 0 && unchecked(Environment.TickCount - hoverOpened) < HoverGuardMs;
            hoverOpened = 0;
            var it = expanded && !early ? At(ToLayout(e.Location)) : null;
            if (expanded && panel != null && (it == null || !it.Enabled || it.Kind != Kind.Panel)) Ask(panel, "Press", () => panel.Press(null));
            // The row has moved since the click that turned the page: a double click must not open what came under the mouse
            if (it != null && it.Kind == Kind.Page && TurnedHere(e.Location)) { spent = true; return; }
            pressedAt = ToLayout(e.Location);
            if (!expanded || it == null)
            {
                // On the island itself rather than a button: this may become a move
                // Start from where it is drawn: a wide island near an edge sits less far out than the shift asks for
                moving = true; moved = false; moveFromX = Cursor.Position.X; moveFromShift = bounds.X - (screen.Left + (screen.Width - bounds.Width) / 2);
                Capture = true;
                if (!expanded) return;
            }
            pressed = it;
            if (typing != null && (it == null || !it.Enabled || it.Field == null && !it.KeepsTyping)) StopTyping();
            if (it != null && it.Enabled && it.Field != null) { pressed = null; if (moving) EndMove(); StartTyping(it, ToLayout(e.Location).X); return; }
            if (it != null && it.Enabled && it.CanDrag && panel != null)
            {
                dragging = Kind.Panel; dragItem = it; dragAt = ToLayout(e.Location);
                Capture = true;
                Ask(panel, "Drag", () => panel.Drag(it, dragAt, DragStep.Start));
                Draw();
                return;
            }
            if (it != null && it.Enabled && it.Kind == Kind.Panel && panel != null) Ask(panel, "Press", () => panel.Press(it));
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
            if (spent) { spent = false; return; }
            if (moving)
            {
                bool wasMove = moved;
                EndMove();
                if (wasMove) { pressed = null; return; }      // a move is not a click
            }
            if (dragging != Kind.Empty)
            {
                Kind done = dragging;
                dragAt = ToLayout(e.Location);
                ByHand(EndDrag);
                dragging = Kind.Empty;
                pressed = null;
                Capture = false;
                if (!expanded) return;          // the page closed the island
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
                if (!ClientRectangle.Contains(e.Location)) CloseLater();
                return;
            }
            if (!expanded)
            {
                if (!bounds.Contains(world.Mouse)) return;
                var from = OnScreenAt(e.Location);
                Expand();
                if (expanded) { turnedAt = Mark(Environment.TickCount); turnedSpot = from; }       // the row of pages has come under the mouse: a double click only opens
                return;
            }
            var it = At(ToLayout(e.Location));
            var was = pressed;
            pressed = null;
            // The row may have moved on under a mouse that rests: the place where a page was pressed still counts for it
            if (was != null && was.Kind == Kind.Page && was.Rect.Contains(ToLayout(e.Location))) it = was;
            if (it != null && it.Enabled && was != null && it.Kind == was.Kind && it.Id == was.Id && it.Index == was.Index && Equals(it.Tag, was.Tag))
            {
                string before = pageKey;
                var spot = OnScreenAt(e.Location);       // before the island changes under it
                ByHand(() => Activate(it));
                if (it.Kind == Kind.Page && pageKey != before) { turnedAt = Mark(Environment.TickCount); turnedSpot = spot; }
            }
        }

        int turnedAt;           // when a click last turned the page or opened the island, or 0
        Point turnedSpot;       // and where, on the screen: the island may change its size under it

        Point OnScreenAt(Point p) { return new Point(bounds.X + p.X, bounds.Y + p.Y); }

        bool TurnedHere(Point p)
        {
            if (turnedAt == 0 || unchecked((uint)(Environment.TickCount - turnedAt)) >= IslandPanel.SettleTime.TotalMilliseconds) return false;
            var at = OnScreenAt(p);
            var d = SystemInformation.DragSize;
            return Math.Abs(at.X - turnedSpot.X) <= Math.Max(4, d.Width) && Math.Abs(at.Y - turnedSpot.Y) <= Math.Max(4, d.Height);
        }

        bool Pulled(Point p) { var d = SystemInformation.DragSize; return Math.Abs(p.X - pressedAt.X) > Math.Max(4, d.Width) || Math.Abs(p.Y - pressedAt.Y) > Math.Max(4, d.Height); }

        /// <summary>A row is dragged off the island: Windows takes the mouse until it is dropped somewhere.</summary>
        void PullOut(Item it)
        {
            pressed = null;       // not a click any more
            string[] files = null;
            var p = panel;
            if (p != null) Ask(p, "DragOut", () => files = p.DragOut(it));
            if (files == null || files.Length == 0) return;
            SetHot(null); DismissTip();
            pulling = true;
            try
            {
                StartDrag(files);
            }
            catch (Exception ex) { Log.Write("A file could not be dragged: " + ex.GetType().Name); }
            finally { pulling = false; }
            if (!Headless && expanded && !bounds.Contains(Cursor.Position)) CloseLater();
        }

        // ------------------------------------------------------------------ files dragged onto the island

        LivePage FilePage { get { return pages.Find(x => x.Panel != null && x.Panel.TakesFiles); } }

        /// <summary>A copy or a link, never a move: the source would then delete the file.</summary>
        internal static DragDropEffects TakeEffect(DragDropEffects allowed)
        {
            return (allowed & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : (allowed & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.None;
        }

        /// <summary>Files are over the island: it opens on the page that takes them.</summary>
        /// <returns>false if they are not taken</returns>
        internal bool FilesOver()
        {
            var target = FilePage;
            if (pulling || !shown || target == null) return false;
            closeTimer.Stop(); hoverTimer.Stop();
            if (!expanded) Expand(target.Info.Key);
            else if (pageKey != target.Info.Key) ByHand(() => SetPage(target.Info.Key, false));      // only passing by, so far. The page may be shorter, so it stays as after a click
            return expanded && pageKey == target.Info.Key;
        }

        internal void FilesGone()
        {
            TellMouse(false);       // no leave of the mouse comes for a drag
            if (expanded && typing == null) CloseLater();
        }

        internal void FilesDropped(string[] paths)
        {
            if (paths == null || paths.Length == 0 || !FilesOver()) return;
            memory.Page = pageKey;
            SaveMemory();
            var p = panel;
            Ask(p, "DropFiles", () => p.DropFiles(paths));
        }

        static bool HasFiles(DragEventArgs e) { try { return e.Data.GetDataPresent(DataFormats.FileDrop); } catch (ExternalException) { return false; } }

        // These are calls from the program that drags, which waits for them: nothing slow here
        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            e.Effect = HasFiles(e) && TakeEffect(e.AllowedEffect) != DragDropEffects.None && FilesOver() ? TakeEffect(e.AllowedEffect) : DragDropEffects.None;
        }

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            e.Effect = !pulling && FilePage != null && HasFiles(e) ? TakeEffect(e.AllowedEffect) : DragDropEffects.None;
        }

        protected override void OnDragLeave(EventArgs e) { base.OnDragLeave(e); if (!pulling) FilesGone(); }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            string[] paths = null;
            try { paths = e.Data.GetData(DataFormats.FileDrop) as string[]; }
            catch (Exception ex) { Log.Write("Dropped files could not be read: " + ex.GetType().Name); }
            e.Effect = paths == null ? DragDropEffects.None : TakeEffect(e.AllowedEffect);
            if (e.Effect != DragDropEffects.None) FilesDropped(paths);
        }

        /// <summary>Ends a press on the island. While it lasted, leaving the island was not acted on, so that is done now.</summary>
        void EndMove()
        {
            if (!moving) return;
            moving = moved = false;
            if (Capture) Capture = false;
            Cursor = expanded ? Cursors.Default : Cursors.Hand;
            if (!bounds.Contains(Cursor.Position)) { SetHot(null); if (expanded) CloseLater(); else if (hover) { hover = false; Retarget(IslandMotion.Move.Glide); Kick(); } }
        }

        /// <summary>Another window took the mouse (Alt+Tab, a dialog): a move must not go on with no button held.</summary>
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (moving && !Capture) EndMove();
            if (dragging == Kind.Panel && !Capture) { EndDrag(); if (expanded) Draw(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (expanded) ByHand(() => TurnedWheel(e));
        }

        void TurnedWheel(MouseEventArgs e)
        {
            var p = ToLayout(e.Location);
            var it = At(p);
            // Also beside the buttons: the row gets narrower and wider as the pages turn, and the mouse stays where it is
            if (layout.Picker != null && p.Y < layout.Top) { int by = Notches(ref wheelRow, -e.Delta); if (by != 0) NextPage(Math.Sign(by)); return; }
            if (page == IslandPage.Panel) { int by = Notches(ref wheelPanel, -e.Delta); if (by != 0 && panel != null) TurnWheel(it, by); return; }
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

        void TurnWheel(Item it, int by) { bool did = false; var p = panel; Ask(p, "Wheel", () => did = p.Wheel(it, by)); if (did) Rebuild(p); }

        int wheelRow, wheelPanel, swipe, swiped;

        /// <summary>A touchpad sends many small steps; a notch is 120 of them.</summary>
        internal static int Notches(ref int sum, int delta)
        {
            if (Math.Sign(sum) != Math.Sign(delta)) sum = 0;
            sum += delta;
            int n = sum / 120;
            sum -= n * 120;
            return n;
        }

        /// <summary>Two fingers sideways on a touchpad: one page for each swipe.</summary>
        void OnSwipe(int delta)
        {
            if (!expanded || unchecked(Environment.TickCount - swiped) < 350) { swipe = 0; return; }
            int by = Notches(ref swipe, delta);
            if (by == 0) return;
            swiped = Environment.TickCount; swipe = 0;
            ByHand(() => NextPage(Lang.RightToLeft ? -Math.Sign(by) : Math.Sign(by)));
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
                case Kind.Page:
                    if (it.Index >= pages.Count) break;
                    if (pages[it.Index].Info.Key == pageKey && menu == IslandMenu.Outputs) { menu = IslandMenu.None; scroll = 0; outputs.ClearError(); Rebuild(); }
                    else SetPage(pages[it.Index].Info.Key);
                    break;
                case Kind.Panel: if (panel != null) Ask(panel, "Click", () => panel.Click(it)); break;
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

        // ------------------------------------------------------------------ for the pages with a file of their own

        Settings IIslandHost.Settings { get { return cfg; } }
        void IIslandHost.Rebuild(IslandPanel p) { Rebuild(p); }
        void IIslandHost.Redraw(IslandPanel p) { if (!IsDisposed && shown && expanded && p == panel && p.IsOpen && !inPanel && !settling) Draw(); }
        void IIslandHost.CloseIsland() { closedByPage = Mark(Environment.TickCount); if (inPanel) post(Collapse); else Collapse(); }
        void IIslandHost.OpenSettings(string name) { if (inPanel) { post(delegate { ((IIslandHost)this).OpenSettings(name); }); return; } if (OpenSettings != null) OpenSettings(name); Collapse(); }
        void IIslandHost.EndTyping() { StopTyping(); if (!inPanel) Kick(); }
        void IIslandHost.Post(Action a) { post(delegate { if (!IsDisposed) Ask(null, "Post", a); }); }

        // ------------------------------------------------------------------ the keyboard

        /// <summary>Only a click into a text box comes here. Clicks alone never bring this window to the front (WS_EX_NOACTIVATE), so it is asked for.</summary>
        void StartTyping(Item it, int x)
        {
            bool same = typing == it.Field;
            if (!focus.Begin()) { LeaveField(); Kick(); return; }      // Windows refused: no caret where no key arrives
            if (!same)
            {
                LeaveField();
                typing = it.Field;
                typing.Focused = true;
                typing.Paste = () => { try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; } catch (ExternalException) { return null; } };      // another program may hold it
                typing.Copy = t => { try { Clipboard.SetText(t); } catch (ExternalException) { } };
                typing.Leave = CancelTyping;
            }
            typing.PointAt(x, it.Rect, k, same && (ModifierKeys & Keys.Shift) != 0);
            closeTimer.Stop();
            Kick();
        }

        void CancelTyping() { stayUntil = Never; StopTyping(); Kick(); }

        void LeaveField()
        {
            if (typing == null) return;
            typing.Focused = false;
            typing.Leave = null;
            typing.Paste = null; typing.Copy = null;
            typing = null;
            contentOld = true;
        }

        /// <summary>The window that had the keyboard before gets it again, unless the user has already gone elsewhere.</summary>
        void StopTyping()
        {
            if (typing == null) return;
            LeaveField();
            focus.End();
            CloseSoon();
        }

        /// <summary>The user went to another window: also the way a click outside closes the island while something is written on it.</summary>
        internal void LostKeyboard()
        {
            focus.Lost();
            LeaveField();
            stayUntil = Never;
            CloseSoon();
            Kick();
        }

        void CloseSoon() { if (expanded && shown && !bounds.Contains(world.Mouse)) CloseLater(); }

        /// <summary>While a text box has the keyboard, all keys go to it: no Tab between controls, no menu keys.</summary>
        public override bool PreProcessMessage(ref Message m) { return typing == null && base.PreProcessMessage(ref m); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!focus.Down(e.KeyCode) || typing == null) { e.Handled = true; return; }
            if (e.KeyCode == Keys.Tab)
            {
                var all = layout.Items.FindAll(i => i.Field != null && i.Enabled);
                int at = all.FindIndex(i => i.Field == typing);
                if (all.Count > 1) { var next = all[(at + (e.Shift ? all.Count - 1 : 1)) % all.Count]; StartTyping(next, Lang.RightToLeft ? next.Rect.Left : next.Rect.Right); }
                return;
            }
            // Ctrl+Alt is AltGr: it types a letter. What the page does with Enter or a change is its own code, so it is asked like the rest of it
            bool mine = false; var field = typing;
            Ask(panel, "text", () => mine = field.Key(e.KeyCode, e.Control && !e.Alt, e.Shift));
            if (mine) e.Handled = true;
            Kick();
        }

        protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); focus.Up(e.KeyCode); }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (typing == null) return;
            var field = typing;
            Ask(panel, "text", () => field.Char(e.KeyChar));
            e.Handled = true;
            Kick();
        }

        /// <summary>Alt+F4 while writing closes the opened island, not its window: that one is needed as long as the app runs.</summary>
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Collapse(); }
            base.OnFormClosing(e);
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_ACTIVATE = 6, WM_IME_STARTCOMPOSITION = 0x10D, WM_IME_COMPOSITION = 0x10F, WM_MOUSEHWHEEL = 0x20E;
            const long GCS_RESULTSTR = 0x800;
            if (m.Msg == WM_MOUSEHWHEEL) { OnSwipe((short)((long)m.WParam >> 16)); m.Result = (IntPtr)1; return; }
            if (m.Msg == WM_ACTIVATE && ((long)m.WParam & 0xFFFF) == 0 && (focus.Typing || focus.Waiting)) { base.WndProc(ref m); LostKeyboard(); return; }
            if (m.Msg == WM_IME_STARTCOMPOSITION && typing != null) PlaceIme();
            if (m.Msg == WM_IME_COMPOSITION && typing != null && ((long)m.LParam & GCS_RESULTSTR) != 0)
            {
                // The finished text is taken whole; Windows would send it once more letter by letter otherwise
                string done = ImeResult();
                if (done.Length > 0) { var field = typing; Ask(panel, "text", () => field.Insert(done)); Kick(); }
                if (typing != null) PlaceIme();
                long rest = (long)m.LParam & ~GCS_RESULTSTR;
                if (rest == 0) { m.Result = IntPtr.Zero; return; }
                m.LParam = (IntPtr)rest;
            }
            base.WndProc(ref m);
        }

        string ImeResult()
        {
            IntPtr c = ImmGetContext(Handle);
            if (c == IntPtr.Zero) return "";
            try
            {
                int n = ImmGetCompositionString(c, 0x800, null, 0);
                if (n <= 0) return "";
                var b = new byte[n];
                n = ImmGetCompositionString(c, 0x800, b, n);
                return n <= 0 ? "" : System.Text.Encoding.Unicode.GetString(b, 0, n);
            }
            finally { ImmReleaseContext(Handle, c); }
        }

        /// <summary>The window in which an input method shows unfinished text belongs at the caret.</summary>
        void PlaceIme()
        {
            IntPtr c = ImmGetContext(Handle);
            if (c == IntPtr.Zero) return;
            var f = new COMPOSITIONFORM { Style = 2, Point = new Native.POINT(typing.CaretAt.X + (bounds.Width - layout.Size.Width) / 2, typing.CaretAt.Y) };
            ImmSetCompositionWindow(c, ref f);
            ImmReleaseContext(Handle, c);
        }

        [StructLayout(LayoutKind.Sequential)] struct COMPOSITIONFORM { public int Style; public Native.POINT Point; public Native.RECT Area; }
        [DllImport("imm32.dll")] static extern IntPtr ImmGetContext(IntPtr hwnd);
        [DllImport("imm32.dll")] static extern bool ImmReleaseContext(IntPtr hwnd, IntPtr c);
        [DllImport("imm32.dll", EntryPoint = "ImmGetCompositionStringW")] static extern int ImmGetCompositionString(IntPtr c, int what, byte[] buffer, int bytes);
        [DllImport("imm32.dll")] static extern bool ImmSetCompositionWindow(IntPtr c, ref COMPOSITIONFORM f);
        [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
        [DllImport("gdi32.dll")] static extern int SelectClipRgn(IntPtr dc, IntPtr region);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);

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
            if (code >= 0 && expanded && focus.OutsideCloses)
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
            return Preview(open, p == IslandPage.Media ? "media" : p == IslandPage.Discord ? "discord" : "hub", "", m, state, info, fake, scale, app, pc, hovered);
        }

        /// <param name="scene">for a page with a file of its own: one of its Scenes</param>
        public Bitmap Preview(bool open, string key, string scene, IslandMenu m, DiscordState state, MediaInfo info, List<ShareWindow> fake, float scale, float app, float pc, bool hovered)
        {
            Prepare(open, key, scene, m, state, info, fake, scale, app, pc, hovered);
            return Snapshot();
        }

        /// <summary>The same without the picture: tests that only look at the places.</summary>
        internal void Prepare(bool open, string key, string scene, IslandMenu m, DiscordState state, MediaInfo info, List<ShareWindow> fake, float scale, float app, float pc, bool hovered)
        {
            faking = true;
            SyncPages(true, false);
            k = scale; menu = m; expanded = open; ds = state; hover = hovered; motion = true;
            Use(PageOn(key) ? key : pages[0].Info.Key);
            if (panel != null) Ask(panel, "Fake", () => panel.Fake(scene));
            pcKnown = appOk = true; appLevel = app; pcLevel = pc;
            seekPending = false; dragging = Kind.Empty;
            media.Fake(info);
            windows = fake ?? new List<ShareWindow>();
            BuildLayout();
            hot = null;
            to = open ? layout.Size : RestSize(hovered);
            cur = from = to;
            sizeStart = fadeStart = pageStart = flashStart = Never;
            Step(Ticks);
        }

        /// <summary>Developer tool: after Preview, one frame of the way from closed to open or back.</summary>
        internal Bitmap PreviewMoving(bool open, double ms) { SetMoving(open, ms); return Snapshot(); }

        internal void SetMoving(bool open, double ms)
        {
            double now = Ticks;
            expanded = open;
            Size small = RestSize(false);
            from = open ? small : layout.Size; to = open ? layout.Size : small;
            move = open ? IslandMotion.Move.Open : IslandMotion.Move.Close;
            fadeFrom = open ? 0 : 1;
            sizeStart = fadeStart = now - ms;
            Step(now);
        }

        /// <summary>Developer tool: after Preview, one frame of the way to another page.</summary>
        internal Bitmap PreviewTurning(string key, double ms) { if (pageKey != key) { from = layout.Size; SetPageForPreview(key); } SetTurn(ms); return Snapshot(); }
        internal void SetTurn(double ms) { double now = Ticks; pageStart = sizeStart = now - ms; Step(now); }

        void SetPageForPreview(string key)
        {
            Surface.Drop(ref before); before = content; content = null; pickerFrom = layout.Picker;
            Use(key); menu = IslandMenu.None;
            if (panel != null) Ask(panel, "Fake", () => panel.Fake(""));
            BuildLayout();
            to = layout.Size; move = IslandMotion.Move.Glide;
        }

        /// <summary>Developer tool: after a Preview of the closed island, a short message, this long after it came.</summary>
        internal Bitmap PreviewFlash(FlashInfo f, double ms)
        {
            shown = Headless = true; motion = true;
            Flash(f);
            sizeStart = flashStart = Ticks - ms;
            Step(Ticks);
            return Snapshot();
        }

        /// <summary>Tests: runs without a window, on a made-up screen, as if it had been shown.</summary>
        internal void RunHeadless(bool animations)
        {
            Headless = true;
            SyncPages(true, true);
            motion = animations; screen = work = new Rectangle(0, 0, 1920, 1080);
            shown = true;
            cur = from = to = TargetSize();
            Frame();
        }

        internal void Open_() { Expand(); }
        internal void Turn_(string key) { SetPage(key); }
        internal void Hide_() { HideIsland(); }
        internal void EndFlash_() { EndFlash(); }
        internal void Type_(Item it) { StartTyping(it, it.Rect.X); }
        internal void Press_(Item it) { OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, it.Rect.X + 3 + (bounds.Width - layout.Size.Width) / 2, it.Rect.Y + 3, 0)); }
        internal void Wheel_(Item it, int notches) { OnMouseWheel(new MouseEventArgs(MouseButtons.None, 0, it.Rect.X + 3 + (bounds.Width - layout.Size.Width) / 2, it.Rect.Y + 3, -120 * notches)); }
        internal void Key_(Keys k, bool down) { if (down) OnKeyDown(new KeyEventArgs(k)); else OnKeyUp(new KeyEventArgs(k)); }
        internal void Move_(Item it) { OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, it.Rect.X + 3 + (bounds.Width - layout.Size.Width) / 2, it.Rect.Y + 3, 0)); }
        internal void Leave_() { OnMouseLeave(EventArgs.Empty); }
        /// <summary>Tests and pictures: a mouse move at a point of the layout, what is there, and the passing of time for the label.</summary>
        internal void MoveAt_(Point p) { OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, p.X + (bounds.Width - layout.Size.Width) / 2, p.Y, 0)); }
        internal Item At_(Point p) { return At(p); }
        internal RectangleF PickerDrawn_(int i) { return PickerPlace(i, Ease(pageA)); }
        internal void Sync_() { SyncPages(true, false); PreviewAgain(); }
        internal void TipLater_(double ms) { TipTick(Ticks + ms); }
        internal int TipShown { get { return tip.Shown; } }
        internal bool TipWaiting { get { return tipTimer.Enabled; } }
        internal void Hint_(int i) { TipOver(i); TipTick(Ticks + PickerTip.Ms); contentOld = true; }
        /// <summary>Tests: the mouse moves with the button held, this many pixels from where Press_ put it.</summary>
        internal void Pull_(Item it, int by) { OnMouseMove(new MouseEventArgs(MouseButtons.Left, 0, it.Rect.X + 3 + by + (bounds.Width - layout.Size.Width) / 2, it.Rect.Y + 3, 0)); }
        internal void Release_(Item it) { OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, it.Rect.X + 3 + (bounds.Width - layout.Size.Width) / 2, it.Rect.Y + 3, 0)); }
        internal string PageNow { get { return pageKey; } }
        internal IslandFocus Keyboard { get { return focus; } }
        internal void Kick_() { Kick(); }
        internal Size RestNow { get { return RestSize(false); } }
        internal bool OnScreen { get { return shown; } }
        internal bool Expanded { get { return expanded; } }
        internal bool ClosingSoon { get { return closeTimer.Enabled; } }
        /// <summary>Tests: how long after the mouse left it closes; 0: it does not. And the end of that time.</summary>
        internal int ClosingIn { get { return closeTimer.Enabled ? closeTimer.Interval : 0; } }
        internal void CloseNow_() { if (closeTimer.Enabled) CloseDue(); }
        internal Rectangle Bounds_ { get { return bounds; } }
        internal void Enter_() { OnMouseEnter(EventArgs.Empty); }
        /// <summary>Tests: a whole click at a point of the screen.</summary>
        internal void ClickAt_(Point at)
        {
            OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, at.X - bounds.X, at.Y - bounds.Y, 0));
            OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, at.X - bounds.X, at.Y - bounds.Y, 0));
        }
        internal int NextFrame { get { return anim.Enabled ? anim.Interval : 0; } }
        internal Size Now { get { return bounds.Size; } }
        internal void Music_(MediaInfo m) { media.Fake(m); OnMedia(); }
        internal void Timeline_(MediaInfo m) { media.Fake(m); OnTimeline(); }
        internal bool Ticking { get { return volTimer.Enabled || tickTimer.Enabled; } }
        internal float FlashSeen { get { return flash == null ? 0 : flashA; } }
        internal string FlashText { get { return flash == null ? "" : flash.Text; } }

        /// <summary>Developer tool: lays the page out again, as its Changed would.</summary>
        internal void PreviewAgain() { BuildLayout(); cur = from = to = layout.Size; }
        internal Bitmap Snapshot() { int w, h; Compose(out w, out h); return main.Copy(w, h); }
        /// <summary>Tests: draws a frame without making a picture of it.</summary>
        internal void ComposeOnly(bool again) { int w, h; contentOld |= again; Compose(out w, out h); main.G.Flush(FlushIntention.Sync); }
        /// <summary>Tests and pictures: puts the mouse on an item, or gives a text box the keyboard, without a window.</summary>
        internal void Point_(Item it) { hot = it; contentOld = true; }
        internal void Focus_(IslandTextField f) { typing = f; if (f != null) { f.Focused = true; f.Touch(); } contentOld = true; }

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