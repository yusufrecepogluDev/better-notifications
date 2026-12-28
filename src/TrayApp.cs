using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>Connects everything: watcher, card, edge effect, sound, tray icon and the settings window.</summary>
    partial class TrayApp : ApplicationContext
    {
        public Settings Settings { get; private set; }      // owned by the UI thread
        public const string Url = "https://github.com/yusufrecepogluDev/better-notifications";

        readonly NotifyIcon tray = new NotifyIcon();
        readonly OverlayForm overlay;
        readonly IslandForm island;
        readonly StatusFlash popups;      // volume, keys, power and the like, on the island
        readonly HazeEffect haze = new HazeEffect();
        readonly NotificationWatcher watcher;
        readonly CallWindow calls = new CallWindow();     // WhatsApp's own ring window
        readonly Timer saveTimer = new Timer { Interval = 400 };
        readonly Timer badgeTimer = new Timer { Interval = 1500 };
        readonly Icon iconIdle, iconPending, iconOff;
        readonly Link link;
        Process ui;            // the settings window, see Link
        IntPtr uiLink;
        bool paused, warned, quiet;
        DateTime pauseEnd = DateTime.MaxValue;      // MaxValue: until the user turns it off
        int pending;
        string lastKey = "";
        DateTime lastTime;
        Toast waiting;         // the newest message that came while a call was ringing
        readonly Timer ringWatch = new Timer { Interval = 500 };      // while WhatsApp's window is hidden: can the user still press our buttons?
        readonly Timer testCall = new Timer { Interval = 8000 }, afterCall = new Timer { Interval = 800 };

        public TrayApp(bool firstRun)
        {
            CallWindow.Recover();       // a window the last run left hidden
            Settings = Settings.Load();
            Lang.Use(Settings.Language);
            Settings.MigrateAutostart();
            Net.Switch(Settings.Internet);      // before anything could go online
            overlay = new OverlayForm(Settings.Clone());
            GC.KeepAlive(overlay.Handle);       // create the window now; it stays hidden
            island = new IslandForm(Settings.Clone(), OnUi);
            popups = new StatusFlash(OnUi, island.Flash);
            island.SightChanged += () => popups.IslandChanged(island.HiddenByGame);
            island.OpenSettings += page => OpenSettings(page);
            island.Discord.Changed += TellDiscord;
            link = new Link(Got);
            Recent.Shared.Launch = OpenToast;
            Recent.Shared.Post = OnUi;
            Chime.FileFailed += () => OnUi(() => Tell(Note.SoundFailed, ""));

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
            if (Settings.Unread) ReadLater();
            watcher = new NotificationWatcher(Settings.Clone());
            watcher.Arrived += t => OnUi(() => Show(t));
            overlay.Clicked += t =>
            {
                if (t.Page != null) OpenSettings(t.Page);
                else if (t.FromWindow) calls.Reveal(t.Id);       // there is nothing to open: the call is in WhatsApp's own window
                else Recent.Shared.Open(t);
            };
            overlay.BadgeClicked += OpenCenter;
            overlay.Acted += (t, answer) => { if (t.FromWindow) calls.Act(t.Id, answer, ok => { }); };
            overlay.CardGone += t => { if (t.FromWindow) calls.Release(t.Id); ringWatch.Stop(); };
            ringWatch.Tick += delegate { RingWatch(); };
            calls.HideRing = Settings.HideCallWindow;
            calls.Rang += r => OnUi(() => RingFromWindow(r));
            calls.Over += id => OnUi(() => overlay.EndCall(id));
            watcher.Gone += id => OnUi(() => overlay.EndCall(id));
            overlay.CallOver += CallOver;
            afterCall.Tick += delegate      // by now the call's card has left
            {
                afterCall.Stop();
                var t = waiting;
                waiting = null;
                if (t != null && !paused && !overlay.Ringing) Alert(t, null);
            };
            testCall.Tick += delegate { testCall.Stop(); overlay.EndCall(0); };
            watcher.PendingChanged += n => OnUi(() => { pending = n; UpdateBadge(); Status(); });
            watcher.StateChanged += s => OnUi(OnState);
            watcher.SourceSeen += (id, name, host) => OnUi(() => Learn(id, name, host));
            // With "only in fullscreen" the badge has to come and go with the game
            badgeTimer.Tick += delegate
            {
                if (Settings.OnlyInGame && pending > 0) UpdateBadge();
                var now = DateTime.Now;
                if (paused && now >= pauseEnd) TogglePause();
                if (Settings.IsQuiet(now) != quiet) Status();       // quiet hours began or ended
            };
            badgeTimer.Start();
            Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;
            watcher.Start();
            calls.Start();
            StartReminders();
            StartNotes();
            StartPages();
            StartWeather();
            ApplyDock();
            StartTasks();
            StartQuick();
            island.Update(Settings.Clone());
            popups.Update(Settings);
            tray.Visible = true;
            StartUpdates();
            Status();
            Log.Write("Started, version " + Version + ". Hidden from capture: " + overlay.CaptureProtected);
            if (firstRun) OpenSettings();
        }

        public static string Version { get { return typeof(TrayApp).Assembly.GetName().Version.ToString(3); } }

        public void OpenFromOtherThread() { OnUi(() => OpenSettings()); }

        void OnUi(Action a)
        {
            try { if (!overlay.IsDisposed) overlay.BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        // ------------------------------------------------------------------ notifications

        /// <returns>false if nothing was shown</returns>
        bool Show(Toast t)
        {
            // Before the quiet states: what they hold back is what the island's list is most useful for
            Recent.Shared.Add(t);
            if (paused) return false;
            if (!t.Important && Settings.IsQuiet(DateTime.Now)) { Log.Write("Not shown: quiet hours."); return false; }
            if (Settings.OnlyInGame && !Native.IsFullscreenForeground()) return false;
            // One call, one card, whether it came as a notification or as WhatsApp's own ring window
            if (overlay.Ringing && SameCall(overlay.Current, t)) return false;
            // Windows sometimes publishes the same notification twice. A ring window is seen once, so a quick redial is a new call.
            if (!t.FromWindow)
            {
                string key = t.CountKey + "\u0001" + t.Body;
                if (key == lastKey && (DateTime.Now - lastTime).TotalSeconds < 3) return false;
                lastKey = key; lastTime = DateTime.Now;
            }
            if (t.Ringing && overlay.Ringing && overlay.Current.Id == 0) testCall.Stop();       // a real call takes the place of "Show a test call"
            // A message does not push a ringing call aside, it follows when the call is over
            if (overlay.Ringing && !t.Ringing) { waiting = t; return false; }
            Alert(t, null);
            return true;
        }

        /// <summary>Both are ringing calls of the same app.</summary>
        public static bool SameCall(Toast up, Toast t)
        {
            return up != null && t != null && up.Id != 0 && up.Kind == ToastKind.Call && t.Kind == ToastKind.Call && up.Ringing && t.Ringing
                && string.Equals(up.AppId, t.AppId, StringComparison.OrdinalIgnoreCase);
        }

        public static Toast RingToast(RingInfo r)
        {
            return new Toast
            {
                Id = r.Id, AppId = AppCatalog.WhatsAppId, AppName = "WhatsApp", Kind = ToastKind.Call, Ringing = true, FromWindow = true, Buttons = r.CanAct,
                Title = r.Caller, Body = r.Caller.Length == 0 ? Lang.T("card.call") : ""      // without a name the card says "WhatsApp, incoming call"
            };
        }

        /// <summary>WhatsApp shows a ring window and sends no notification. It gets the same rules as a notification.</summary>
        void RingFromWindow(RingInfo r)
        {
            var t = RingToast(r);
            string why = Filter.Check(Settings, t);
            Log.Write("Call window: " + (why == null ? "shown" : "hidden, " + why) + (t.Buttons ? ", with buttons" : ", without buttons"));
            if (why != null || !Show(t)) return;
            // Only now, with our card up and its buttons within the user's reach, may WhatsApp's window go
            Point at;
            if (overlay.Ringing && overlay.Current == t && MayHideRing(t.Buttons, Native.VisibleCursor(out at), Native.IsExclusiveFullscreen()) && calls.Hide(t.Id)) { bad = 0; ringWatch.Start(); }
        }

        /// <summary>
        /// WhatsApp's window may be hidden only if the card has both buttons and the user can click them now. With the cursor hidden
        /// (a game) or in old exclusive fullscreen they cannot, and the window is the only way to answer.
        /// </summary>
        public static bool MayHideRing(bool buttons, bool cursorVisible, bool exclusiveFullscreen) { return buttons && cursorVisible && !exclusiveFullscreen; }

        /// <summary>If the user can no longer reach our buttons (a game took the cursor), the window comes back.</summary>
        void RingWatch()
        {
            var t = overlay.Current;
            Point at;
            if (!overlay.Ringing || !t.FromWindow) { ringWatch.Stop(); return; }
            // A cursor that is gone for one moment (a menu, a loading screen) is not a game: three samples in a row
            bad = NextBad(bad, MayHideRing(t.Buttons, Native.VisibleCursor(out at), Native.IsExclusiveFullscreen()));
            if (bad >= BadLimit) { Log.Write("Cursor is out of reach; the call window comes back."); calls.Release(t.Id); ringWatch.Stop(); }
        }

        public const int BadLimit = 3;
        int bad;
        public static int NextBad(int bad, bool ok) { return ok ? 0 : bad + 1; }

        /// <summary>What a click on a card does, also one on a row of the island's list.</summary>
        void OpenToast(Toast t, Action<bool> done) { Opener.Open(t, ok => { if (ok && t.Id != 0) watcher.Remove(t.Id); done(ok); }); }

        void CallOver()
        {
            testCall.Stop();
            haze.Finish();
            if (waiting != null) afterCall.Start();
        }

        void UpdateBadge()
        {
            bool allowed = !paused && (!Settings.OnlyInGame || Native.IsFullscreenForeground());
            overlay.SetPending(allowed ? pending : 0);
        }

        void OnSessionEnding(object sender, Microsoft.Win32.SessionEndingEventArgs e) { Settings.Save(); reminders.Flush(); notes.Flush(); FlushPages(); screenTime.Flush(); }

        void Alert(Toast t, Settings test)
        {
            var s = test ?? Settings;
            bool exclusive = Native.IsExclusiveFullscreen();
            // Effect first, so the card ends up on top of it
            if (s.Edge > 0 && t.Alert == AlertLevel.Full) PlayEdge(s.Edge, t.Ringing);
            else if (t.Ringing) haze.Finish();      // of a call before this one
            var pic = t.AppId.Length > 0 ? Avatars.GetNow(t) : null;
            if (pic != null) Recent.Shared.Picture(t, pic);      // before the card takes it; not read twice
            overlay.ShowToast(t, pic, test);
            if (s.Content != CardContent.AppOnly && Avatars.NeedsDownload(t))
                Avatars.Download(t, b => OnUi(() => { Recent.Shared.Picture(t, b); overlay.PictureArrived(t, b); }));
            // In old exclusive fullscreen the sound is the only thing that gets through, so it plays twice
            if (t.Alert != AlertLevel.CardOnly || exclusive) Chime.Play(s, s.SoundFor(t.AppId), exclusive);
        }

        void PlayEdge(int edge, bool repeat)
        {
            float dpi;
            var screen = Native.CardScreen(Settings.Screen, out dpi);
            haze.Play(screen, dpi, edge - 1, repeat);
        }

        public static Toast SampleToast()
        {
            return new Toast { AppId = AppCatalog.WhatsAppId, AppName = "WhatsApp", Kind = ToastKind.Direct, Title = Lang.T("sample.name"), Body = Lang.T("sample.body"), Count = 2 };
        }

        /// <summary>A pretend call that rings for a few seconds.</summary>
        void TestCall()
        {
            if (overlay.Ringing) return;
            Alert(new Toast { AppId = AppCatalog.WhatsAppId, AppName = "WhatsApp", Kind = ToastKind.Call, Ringing = true, Title = Lang.T("sample.name") }, Settings.Clone());
            testCall.Start();
        }

        public void Test() { if (overlay.Ringing) return; Alert(SampleToast(), Settings.Clone()); }

        // ------------------------------------------------------------------ settings

        /// <summary>Call after changing Settings. Takes effect at once and is saved shortly after.</summary>
        public void Apply()
        {
            var c = Settings.Clone();
            overlay.Update(c);
            calls.HideRing = c.HideCallWindow;
            if (!c.HideCallWindow) calls.Release();       // whatever is hidden
            ApplyReminders();
            ApplyNotes();
            ApplyPages();
            ApplyTasks();
            bool back = c.Internet && !Net.Enabled;
            Net.Switch(c.Internet);
            if (updates != null) updates.Mode = c.Updates;
            weather.Use(c);
            ApplyQuick();
            island.Update(c);
            if (back) island.Discord.Reconnect();       // a sign-in that waited for it
            popups.Update(c);
            ApplyDock();
            UpdateBadge();
            watcher.Update(c);
            saveTimer.Stop(); saveTimer.Start();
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
            Tell(Note.Settings, Settings.ForWindow());
        }

        public void OpenSettings(string page = null)
        {
            if (ui != null && !ui.HasExited)
            {
                Native.AllowSetForegroundWindow(ui.Id);
                Tell(Note.Show, page ?? "");
                return;
            }
            if (ui != null) ui.Dispose();
            uiLink = IntPtr.Zero;
            try { ui = Process.Start(new ProcessStartInfo(UpdateFiles.Self, Ui.SettingsProcess.ArgumentsFor(link, page)) { UseShellExecute = false }); }
            catch (Exception ex) { ui = null; Log.Write("Settings could not be opened: " + ex.GetType().Name); }
        }

        void Tell(Note m, string text) { if (ui != null && !ui.HasExited) Link.Send(uiLink, m, text); }

        /// <summary>From the settings window.</summary>
        void Got(Note m, string text)
        {
            switch (m)
            {
                case Note.Hello:
                    uiLink = (IntPtr)long.Parse(text);
                    Reread();
                    Tell(Note.Settings, Settings.ForWindow());
                    TellStatus();
                    TellDiscord();
                    Tell(Note.Updates, updates.View.Text());
                    break;
                case Note.Updates: OnUi(() => DoUpdate(text)); break;      // the window waits for our answer
                case Note.Change:
                    var taken = Settings.Take(Settings, text);
                    if (taken == null)      // made to stand-ins: the window gets what holds instead
                    {
                        Reread();
                        Tell(Note.Settings, Settings.ForWindow());
                        break;
                    }
                    Settings = taken;
                    Lang.Use(Settings.Language);
                    Apply();
                    Status();
                    break;
                case Note.Test: OnUi(Test); break;
                case Note.TestSound: OnUi(() => Chime.Play(Settings, Settings.SoundFor(text), false)); break;
                case Note.Pause: if (paused != (text == "1")) TogglePause(); break;
                case Note.DiscordConnect:
                    if (text.Length > 0) island.Discord.SetSecret(text);      // kept encrypted in its own file, never in the settings
                    island.Discord.SignIn();
                    TellDiscord();
                    break;
                case Note.DiscordDisconnect: island.Discord.SignOut(); TellDiscord(); break;
            }
        }

        /// <summary>The settings file was held at the start: tried again until it can be read. Until then nothing is saved.</summary>
        void ReadLater()
        {
            var again = new Timer { Interval = 5000 };
            again.Tick += delegate
            {
                Reread();
                if (!Settings.Unread) again.Dispose();
            };
            again.Start();
        }

        void Reread()
        {
            if (!Settings.Unread) return;
            var read = Settings.Reread(Settings);
            if (read == null) return;
            Settings = read;
            Lang.Use(read.Language);
            Apply();
            Status();
            Tell(Note.Settings, read.ForWindow());
        }

        void TellDiscord() { Tell(Note.DiscordState, (int)island.Discord.State.Status + " " + (island.Discord.HasSecret ? "1" : "0")); }

        void TellStatus() { Tell(Note.Status, (paused ? "1 " : "0 ") + (int)watcher.State + " " + pending + " " + pauseEnd.Ticks); }

        // ------------------------------------------------------------------ status and tray

        void OnState()
        {
            Status();
            if (watcher.State != WatcherState.NoPermission || warned) return;
            warned = true;
            // Only a balloon: opening Settings by ourselves would pull the player out of the game
            tray.ShowBalloonTip(10000, Lang.T("permission.title"), Lang.T("permission.text"), ToolTipIcon.Warning);
        }

        public static string StatusText(Settings s, bool paused, DateTime pauseEnd, WatcherState state, int pending, DateTime now)
        {
            if (paused) return pauseEnd == DateTime.MaxValue ? Lang.T("status.paused") : Lang.T("status.pausedto", pauseEnd.ToShortTimeString());
            switch (state)
            {
                case WatcherState.Listening:
                    if (s.IsQuiet(now)) return Lang.T("status.quiet", now.Date.AddMinutes(s.QuietTo).ToShortTimeString());
                    return pending > 0 ? Lang.T("status.unread", pending) : Lang.T("status.listening");
                case WatcherState.NoPermission: return Lang.T("status.permission");
                case WatcherState.Error: return Lang.T("status.error");
                default: return Lang.T("status.starting");
            }
        }

        void Status()
        {
            var now = DateTime.Now;
            quiet = Settings.IsQuiet(now);
            string s = "Better Notifications\n" + StatusText(Settings, paused, pauseEnd, watcher.State, pending, now);
            tray.Text = s.Length > 63 ? s.Substring(0, 63) : s;
            tray.Icon = paused || watcher.State != WatcherState.Listening ? iconOff : pending > 0 ? iconPending : iconIdle;
            TellStatus();
        }

        public void TogglePause() { SetPause(!paused, DateTime.MaxValue); }

        void SetPause(bool on, DateTime end)
        {
            paused = on;
            pauseEnd = end;
            if (paused) { testCall.Stop(); waiting = null; haze.Stop(); overlay.HideNow(); } else UpdateBadge();
            Status();
            if (quickPause != null) quickPause.Tell();
        }

        void BuildMenu()
        {
            tray.ContextMenuStrip.RightToLeft = Lang.RightToLeft ? RightToLeft.Yes : RightToLeft.No;
            var m = tray.ContextMenuStrip.Items;
            var old = new ToolStripItem[m.Count];
            m.CopyTo(old, 0);
            m.Clear();
            foreach (var i in old) i.Dispose();       // Clear alone leaves them to the garbage collector
            if (watcher != null) m.Add(new ToolStripMenuItem(StatusText(Settings, paused, pauseEnd, watcher.State, pending, DateTime.Now)) { Enabled = false });
            AddUpdateMenu(m);
            m.Add(new ToolStripSeparator());
            m.Add(Lang.T("tray.settings"), null, delegate { OpenSettings(); });
            m.Add(Lang.T("tray.test"), null, delegate { Test(); });
            m.Add(Lang.T("tray.testcall"), null, delegate { TestCall(); });
            m.Add(paused ? new ToolStripMenuItem(Lang.T("tray.resume"), null, delegate { TogglePause(); }) : PauseMenu());
            var awake = AwakeItem(quick, DateTime.Now);
            if (awake != null) m.Add(awake);
            if (pending > 0) m.Add(Lang.T("tray.clear"), null, delegate { watcher.DismissAll(); });
            if (watcher != null && watcher.State == WatcherState.NoPermission) m.Add(Lang.T("tray.permission"), null, delegate { OpenPermission(); });
            m.Add(new ToolStripSeparator());
            m.Add(Lang.T("tray.quit"), null, delegate { ExitThread(); });
            foreach (ToolStripItem i in m) i.ForeColor = tray.ContextMenuStrip.ForeColor;
        }

        ToolStripMenuItem PauseMenu()
        {
            var p = new ToolStripMenuItem(Lang.T("tray.pause"));
            var list = (ToolStripDropDownMenu)p.DropDown;
            list.Renderer = tray.ContextMenuStrip.Renderer;
            list.ShowImageMargin = false;
            p.DropDownItems.Add(Lang.T("tray.pause.1h"), null, delegate { SetPause(true, DateTime.Now.AddHours(1)); });
            p.DropDownItems.Add(Lang.T("tray.pause.3h"), null, delegate { SetPause(true, DateTime.Now.AddHours(3)); });
            p.DropDownItems.Add(Lang.T("tray.pause.morning"), null, delegate { SetPause(true, NextMorning(DateTime.Now)); });
            p.DropDownItems.Add(Lang.T("tray.pause.open"), null, delegate { SetPause(true, DateTime.MaxValue); });
            foreach (ToolStripItem i in p.DropDownItems) i.ForeColor = tray.ContextMenuStrip.ForeColor;
            return p;
        }

        /// <summary>The next time it is 8 o'clock.</summary>
        public static DateTime NextMorning(DateTime now)
        {
            var at = now.Date.AddHours(8);
            return now < at ? at : at.AddDays(1);
        }

        /// <summary>Windows' own notification center, the one behind the bell on the taskbar.</summary>
        public static void OpenCenter()
        {
            Native.AllowSetForegroundWindow(-1);       // the click was ours, so the shell may take the focus
            Open("ms-actioncenter:");
        }

        public static void OpenPermission() { Open("ms-settings:privacy-notifications"); }

        public static void Open(string target)
        {
            try { using (Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })) { } }
            catch (Exception ex) { Log.Write("Could not open a link: " + ex.GetType().Name); }
        }

        protected override void ExitThreadCore()
        {
            Tell(Note.Close, "");      // also takes over a name that is still being typed
            if (saveTimer.Enabled) { saveTimer.Stop(); Settings.Save(); }
            Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding;
            badgeTimer.Stop();
            updates.Dispose();
            testCall.Dispose();
            ringWatch.Dispose();
            afterCall.Dispose();
            watcher.Stop();
            calls.Dispose();        // puts WhatsApp's window back if it is hidden
            tray.Visible = false;
            tray.Dispose();
            popups.Dispose();
            StopDock();
            island.Dispose();
            quick.Dispose();
            reminders.Dispose();
            notes.Dispose();
            StopPages();
            screenTime.Dispose();
            overlay.HideNow();
            overlay.Dispose();
            haze.Dispose();
            link.Dispose();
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

    /// <summary>The app's icon. Small sizes use a closer crop, so the bell stays readable.</summary>
    static class Mark
    {
        const float Zoom = 1.3f;       // of icon-small.png

        static Bitmap Picture(bool small, bool unread)
        {
            Bitmap b;
            using (var file = Image.FromStream(typeof(Mark).Assembly.GetManifestResourceStream(small ? "icon-small.png" : "icon.png"))) b = new Bitmap(file);
            if (!unread)        // on the large picture, so no red shines through at the edge after scaling
                using (var g = Graphics.FromImage(b))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    float z = small ? Zoom : 1, x = ((0.6631f - .5f) * z + .5f) * b.Width, y = ((0.2981f - .5f) * z + .5f) * b.Height, r = 0.0879f * z * b.Width;
                    g.FillEllipse(Brushes.White, x - r, y - r, r * 2, r * 2);
                }
            return b;
        }

        /// <param name="unread">red dot; otherwise the dot is white</param>
        /// <param name="off">grey, for when nothing is being watched</param>
        public static Bitmap Draw(int size, bool unread, bool off)
        {
            var b = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b))
            using (var how = new System.Drawing.Imaging.ImageAttributes())
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                how.SetWrapMode(WrapMode.TileFlipXY);       // no faded rim
                if (off)
                    how.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix(new[]
                    {
                        new[] { .30f, .30f, .30f, 0, 0 }, new[] { .45f, .45f, .45f, 0, 0 }, new[] { .12f, .12f, .12f, 0, 0 },
                        new[] { 0f, 0, 0, 1, 0 }, new[] { .08f, .08f, .08f, 0, 1 },
                    }));
                using (var pic = Picture(size <= 64, unread)) g.DrawImage(pic, new Rectangle(0, 0, size, size), 0, 0, pic.Width, pic.Height, GraphicsUnit.Pixel, how);
            }
            return b;
        }

        public static Icon TrayIcon(bool unread, bool off)
        {
            using (var b = Draw(32, unread, off))
            {
                IntPtr h = b.GetHicon();
                try { return (Icon)Icon.FromHandle(h).Clone(); } finally { Native.DestroyIcon(h); }
            }
        }

        /// <summary>Developer tool: writes the .ico used for the exe.</summary>
        public static void SaveIco(string path)
        {
            int[] sizes = { 16, 20, 24, 32, 48, 64, 128, 256 };
            var png = sizes.Select(s => { using (var b = Draw(s, true, false)) using (var ms = new System.IO.MemoryStream()) { b.Save(ms, System.Drawing.Imaging.ImageFormat.Png); return ms.ToArray(); } }).ToArray();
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
