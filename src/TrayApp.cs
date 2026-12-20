using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>Connects everything: watcher, card, edge effect, sound, tray icon and the settings window.</summary>
    class TrayApp : ApplicationContext, Ui.IApp
    {
        public Settings Settings { get; private set; }      // owned by the UI thread
        public const string Url = "https://github.com/yusufrecepogluDev/better-notifications";

        readonly NotifyIcon tray = new NotifyIcon();
        readonly OverlayForm overlay;
        readonly HazeEffect haze = new HazeEffect();
        readonly NotificationWatcher watcher;
        readonly Timer saveTimer = new Timer { Interval = 400 };
        readonly Timer badgeTimer = new Timer { Interval = 1500 };
        readonly Icon iconIdle, iconPending, iconOff;
        Ui.SettingsWindow window;
        bool paused, warned;
        int pending;
        string lastKey = "";
        DateTime lastTime;

        /// <summary>State text or app list changed (UI thread).</summary>
        public event Action StatusChanged, AppsChanged;

        public TrayApp(bool firstRun)
        {
            Settings = Settings.Load();
            Lang.Use(Settings.Language);
            Settings.MigrateAutostart();
            overlay = new OverlayForm(Settings.Clone());
            GC.KeepAlive(overlay.Handle);       // create the window now; it stays hidden

            iconIdle = Mark.TrayIcon(false, false);
            iconPending = Mark.TrayIcon(true, false);
            iconOff = Mark.TrayIcon(false, true);
            tray.Icon = iconOff;
            tray.ContextMenuStrip = new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new MenuColors()), ShowImageMargin = false, ForeColor = Color.FromArgb(0xE6, 0xEC, 0xEA) };
            tray.ContextMenuStrip.Opening += delegate { BuildMenu(); };
            BuildMenu();
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) OpenSettings(); };
            tray.BalloonTipClicked += delegate { if (watcher.State == WatcherState.NoPermission) OpenPermission(); else OpenSettings(); };

            saveTimer.Tick += delegate { saveTimer.Stop(); Settings.Save(); };
            watcher = new NotificationWatcher(Settings.Clone());
            watcher.Arrived += t => OnUi(() => Show(t));
            overlay.Clicked += t => Opener.Open(t, ok => { if (ok && t.Id != 0) watcher.Remove(t.Id); });
            watcher.PendingChanged += n => OnUi(() => { pending = n; UpdateBadge(); Status(); });
            watcher.StateChanged += s => OnUi(OnState);
            watcher.SourceSeen += (id, name, host) => OnUi(() => Learn(id, name, host));
            // With "only in fullscreen" the badge has to come and go with the game
            badgeTimer.Tick += delegate { if (Settings.OnlyInGame) UpdateBadge(); };
            badgeTimer.Start();
            Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;
            watcher.Start();
            tray.Visible = true;
            Status();
            Log.Write("Started, version " + Version + ". Hidden from capture: " + overlay.CaptureProtected);
            if (firstRun) OpenSettings();
        }

        public static string Version { get { return typeof(TrayApp).Assembly.GetName().Version.ToString(3); } }
        public bool Paused { get { return paused; } }
        public WatcherState State { get { return watcher.State; } }

        public void OpenFromOtherThread() { OnUi(OpenSettings); }

        void OnUi(Action a)
        {
            try { if (!overlay.IsDisposed) overlay.BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        // ------------------------------------------------------------------ notifications

        void Show(Toast t)
        {
            if (paused) return;
            if (Settings.OnlyInGame && !Native.IsFullscreenForeground()) return;
            // Windows sometimes publishes the same notification twice
            string key = t.CountKey + "\u0001" + t.Body;
            if (key == lastKey && (DateTime.Now - lastTime).TotalSeconds < 3) return;
            lastKey = key; lastTime = DateTime.Now;
            Alert(t, null);
        }

        void UpdateBadge()
        {
            bool allowed = !paused && (!Settings.OnlyInGame || Native.IsFullscreenForeground());
            overlay.SetPending(allowed ? pending : 0);
        }

        void OnSessionEnding(object sender, Microsoft.Win32.SessionEndingEventArgs e) { Settings.Save(); }

        void Alert(Toast t, Settings test)
        {
            var s = test ?? Settings;
            bool exclusive = Native.IsExclusiveFullscreen();
            // Effect first, so the card ends up on top of it
            if (s.Edge > 0 && t.Alert == AlertLevel.Full) PlayEdge(s.Edge);
            var pic = t.AppId.Length > 0 ? Avatars.GetNow(t) : null;
            overlay.ShowToast(t, pic, test);
            if (s.Content != CardContent.AppOnly && Avatars.NeedsDownload(t))
                Avatars.Download(t, b => OnUi(() => overlay.PictureArrived(t, b)));
            // In old exclusive fullscreen the sound is the only thing that gets through, so it plays twice
            if (t.Alert != AlertLevel.CardOnly || exclusive) Chime.Play(s, exclusive);
        }

        void PlayEdge(int edge)
        {
            IntPtr fg = Native.GetForegroundWindow();
            var scr = fg != IntPtr.Zero ? Screen.FromHandle(fg) : Screen.PrimaryScreen;
            haze.Play(scr.Bounds, Native.DpiScaleForWindow(fg != IntPtr.Zero ? fg : overlay.Handle), edge - 1);
        }

        public static Toast SampleToast()
        {
            return new Toast { AppId = AppCatalog.WhatsAppId, AppName = "WhatsApp", Kind = ToastKind.Direct, Title = Lang.T("sample.name"), Body = Lang.T("sample.body"), Count = 2 };
        }

        public void Test() { Alert(SampleToast(), Settings.Clone()); }
        public void TestSound() { Chime.Play(Settings, false); }

        // ------------------------------------------------------------------ settings

        /// <summary>Call after changing Settings. Takes effect at once and is saved shortly after.</summary>
        public void Apply()
        {
            var c = Settings.Clone();
            overlay.Update(c);
            UpdateBadge();
            watcher.Update(c);
            saveTimer.Stop(); saveTimer.Start();
        }

        public void ResetSettings()
        {
            Settings = new Settings();
            Lang.Use(Settings.Language);
            AddKnownApps();
            Apply();
        }

        /// <summary>First notification from an app or site: add it to the list so it can be switched on or off.</summary>
        void Learn(string id, string name, string host)
        {
            AppRule r;
            bool changed = false;
            if (!Settings.Apps.TryGetValue(id, out r))
            {
                r = Settings.DefaultRule(id, AppCatalog.NameOf(id) ?? name);
                Settings.Apps[id] = r;
                changed = true;
            }
            if (host.Length > 0 && !r.Sites.ContainsKey(host)) { r.Sites[host] = AppCatalog.IsChatSite(host); changed = true; }
            if (!changed) return;
            Apply();
            if (AppsChanged != null) AppsChanged();
        }

        /// <summary>Adds apps that Windows knows have sent notifications before.</summary>
        public void AddKnownApps()
        {
            foreach (var id in AppCatalog.KnownSenders())
            {
                if (Settings.Apps.ContainsKey(id)) continue;
                string name = AppCatalog.NameOf(id);
                if (name != null) Settings.Apps[id] = Settings.DefaultRule(id, name);
            }
            foreach (var r in Settings.Apps.Values.Where(x => x.Name.Length == 0)) r.Name = AppCatalog.NameOf(r.Id) ?? r.Id;
        }

        public void OpenSettings()
        {
            if (window == null)
            {
                AddKnownApps();
                window = new Ui.SettingsWindow(this);
                System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(window);
                window.Closed += delegate { window = null; };
                window.Show();
            }
            if (window.WindowState == System.Windows.WindowState.Minimized) window.WindowState = System.Windows.WindowState.Normal;
            window.Activate();
        }

        // ------------------------------------------------------------------ status and tray

        void OnState()
        {
            Status();
            if (watcher.State != WatcherState.NoPermission || warned) return;
            warned = true;
            // Only a balloon: opening Settings by ourselves would pull the player out of the game
            tray.ShowBalloonTip(10000, Lang.T("permission.title"), Lang.T("permission.text"), ToolTipIcon.Warning);
        }

        public string StatusText()
        {
            if (paused) return Lang.T("status.paused");
            switch (watcher.State)
            {
                case WatcherState.Listening: return pending > 0 ? Lang.T("status.unread", pending) : Lang.T("status.listening");
                case WatcherState.NoPermission: return Lang.T("status.permission");
                case WatcherState.Error: return Lang.T("status.error");
                default: return Lang.T("status.starting");
            }
        }

        void Status()
        {
            string s = "Better Notifications\n" + StatusText();
            tray.Text = s.Length > 63 ? s.Substring(0, 63) : s;
            tray.Icon = paused || watcher.State != WatcherState.Listening ? iconOff : pending > 0 ? iconPending : iconIdle;
            if (StatusChanged != null) StatusChanged();
        }

        public void TogglePause()
        {
            paused = !paused;
            if (paused) overlay.HideNow(); else UpdateBadge();
            Status();
        }

        void BuildMenu()
        {
            var m = tray.ContextMenuStrip.Items;
            m.Clear();
            if (watcher != null) m.Add(new ToolStripMenuItem(StatusText()) { Enabled = false });
            m.Add(new ToolStripSeparator());
            m.Add(Lang.T("tray.settings"), null, delegate { OpenSettings(); });
            m.Add(Lang.T("tray.test"), null, delegate { Test(); });
            m.Add(Lang.T(paused ? "tray.resume" : "tray.pause"), null, delegate { TogglePause(); });
            if (pending > 0) m.Add(Lang.T("tray.clear"), null, delegate { watcher.DismissAll(); });
            if (watcher != null && watcher.State == WatcherState.NoPermission) m.Add(Lang.T("tray.permission"), null, delegate { OpenPermission(); });
            m.Add(new ToolStripSeparator());
            m.Add(Lang.T("tray.quit"), null, delegate { ExitThread(); });
            foreach (ToolStripItem i in m) i.ForeColor = tray.ContextMenuStrip.ForeColor;
        }

        public static void OpenPermission() { Open("ms-settings:privacy-notifications"); }

        public static void Open(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Write("Could not open a link: " + ex.GetType().Name); }
        }

        protected override void ExitThreadCore()
        {
            if (window != null) window.Close();      // also takes over a name that is still being typed
            if (saveTimer.Enabled) { saveTimer.Stop(); Settings.Save(); }
            Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding;
            badgeTimer.Stop();
            watcher.Stop();
            tray.Visible = false;
            tray.Dispose();
            overlay.HideNow();
            overlay.Dispose();
            haze.Dispose();
            base.ExitThreadCore();
        }

        class MenuColors : ProfessionalColorTable
        {
            static readonly Color Back = Color.FromArgb(0x2A, 0x2A, 0x2D), Line = Color.FromArgb(0x47, 0x47, 0x4C);
            public override Color ToolStripDropDownBackground { get { return Back; } }
            public override Color MenuBorder { get { return Line; } }
            public override Color MenuItemBorder { get { return Line; } }
            public override Color MenuItemSelected { get { return Line; } }
            public override Color SeparatorDark { get { return Line; } }
            public override Color SeparatorLight { get { return Back; } }
        }
    }

    /// <summary>The app's mark: a screen frame with a notification dot sitting on its corner. Drawn in code at any size.</summary>
    static class Mark
    {
        static readonly Color Ink = Color.White, Red = Color.FromArgb(0xFF, 0x3B, 0x30), Blue = Color.FromArgb(0x0A, 0x7A, 0xFF), Grey = Color.FromArgb(0x5C, 0x5C, 0x62);

        public static Bitmap Draw(int size, bool tile, bool dot, bool dim)
        {
            var b = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float u = size / 32f;
                if (tile)
                    using (var p = Rounded(0, 0, size, size, 7 * u)) using (var br = new SolidBrush(dim ? Grey : Blue)) g.FillPath(br, p);
                float k = tile ? 0.78f : 1f;
                g.TranslateTransform(size / 2f, size / 2f); g.ScaleTransform(k, k); g.TranslateTransform(-size / 2f, -size / 2f);
                using (var pen = new Pen(dim ? Color.FromArgb(205, 205, 210) : Ink, 3.4f * u) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    // Frame, left open at the top right where the dot is
                    g.DrawLines(pen, new[] { new PointF(16 * u, 6 * u), new PointF(3 * u, 6 * u), new PointF(3 * u, 26 * u), new PointF(29 * u, 26 * u), new PointF(29 * u, 17 * u) });
                    g.DrawLine(pen, 10 * u, 19 * u, 18 * u, 19 * u);
                }
                using (var br = new SolidBrush(dim ? Color.FromArgb(205, 205, 210) : dot ? Red : Ink)) g.FillEllipse(br, 20 * u, 1.5f * u, 11 * u, 11 * u);
            }
            return b;
        }

        static GraphicsPath Rounded(float x, float y, float w, float h, float r)
        {
            var p = new GraphicsPath(); float d = r * 2;
            p.AddArc(x, y, d, d, 180, 90); p.AddArc(x + w - d, y, d, d, 270, 90); p.AddArc(x + w - d, y + h - d, d, d, 0, 90); p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static Icon TrayIcon(bool dot, bool dim)
        {
            using (var b = Draw(32, true, dot, dim))
            {
                IntPtr h = b.GetHicon();
                try { return (Icon)Icon.FromHandle(h).Clone(); } finally { Native.DestroyIcon(h); }
            }
        }

        /// <summary>Developer tool: writes the .ico used for the exe.</summary>
        public static void SaveIco(string path)
        {
            int[] sizes = { 16, 20, 24, 32, 48, 64, 128, 256 };
            var png = sizes.Select(s => { using (var b = Draw(s, true, true, false)) using (var ms = new System.IO.MemoryStream()) { b.Save(ms, System.Drawing.Imaging.ImageFormat.Png); return ms.ToArray(); } }).ToArray();
            using (var w = new System.IO.BinaryWriter(System.IO.File.Create(path)))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int off = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] & 255)); w.Write((byte)(sizes[i] & 255)); w.Write((short)0); w.Write((short)1); w.Write((short)32);
                    w.Write(png[i].Length); w.Write(off); off += png[i].Length;
                }
                foreach (var p in png) w.Write(p);
            }
        }
    }
}
