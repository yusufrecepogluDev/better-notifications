using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

[assembly: AssemblyTitle("Better Notifications")]
[assembly: AssemblyProduct("Better Notifications")]
[assembly: AssemblyDescription("See your notifications while you are in a game")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]
// Without this the compiler targets .NET 4.0 and WPF turns off per-monitor scaling
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace BetterNotifications
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) => { CallWindow.RestoreHeld(); Log.Write("Crash: " + Log.Describe(e.ExceptionObject as Exception)); };
            if (args.Length >= 2 && args[0].StartsWith("--make-", StringComparison.Ordinal)) { DevTools.Run(args); return; }
            if (args.Length > 0 && args[0] == UpdateFiles.GuardArgument)
            {
                UpdateFiles.Report = Log.Write;
                Environment.ExitCode = UpdateFiles.Guard(UpdateFiles.Self, Settings.Dir, args, Running);
                return;
            }
            if (Ui.SettingsProcess.IsFor(args)) { Ui.SettingsProcess.Run(args); return; }

            bool created;
            using (var mutex = new Mutex(true, @"Local\BetterNotifications", out created))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\BetterNotifications.Show"))
            {
                if (!created) { show.Set(); return; }      // already running: ask that one to open its settings
                GameFirst();
                System.Windows.Forms.Application.EnableVisualStyles();
                System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
                System.Windows.Forms.Application.ThreadException += (s, e) => { CallWindow.RestoreHeld(); Log.Write("UI error: " + Log.Describe(e.Exception)); };
                bool first = !File.Exists(Settings.FilePath) || Array.IndexOf(args, "--settings") >= 0;
                var app = new TrayApp(first);
                if (first) app.Apply();
                var reg = ThreadPool.RegisterWaitForSingleObject(show, delegate { app.OpenFromOtherThread(); }, null, -1, false);
                System.Windows.Forms.Application.Run(app);
                reg.Unregister(null);
                GC.KeepAlive(mutex);
            }
        }

        /// <summary>Whether a copy of the app runs in this Windows session.</summary>
        static bool Running()
        {
            Mutex m;
            if (!Mutex.TryOpenExisting(@"Local\BetterNotifications", out m)) return false;
            m.Dispose();
            return true;
        }

        /// <summary>When the processor is full, the game goes first. Only the thread that draws the cards keeps its normal turn, so they stay smooth.</summary>
        public static void GameFirst()
        {
            using (var me = System.Diagnostics.Process.GetCurrentProcess()) me.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal;
            Thread.CurrentThread.Priority = ThreadPriority.Highest;       // of a low process: the same as normal elsewhere
        }
    }

    /// <summary>Used by build.ps1 to make the icon and the README pictures, with made-up people only.</summary>
    static class DevTools
    {
        public static void Run(string[] a)
        {
            if (a[0] == "--make-icon") { Mark.SaveIco(a[1]); return; }
            if (a[0] == "--make-island") { if (a.Length > 2) Lang.Use(a[2]); IslandShots.Make(a[1], null); return; }       // optional language, for the README pictures
            if (a[0] == "--make-dock") { if (a.Length > 2) Lang.Use(a[2]); DockShots.Make(a[1]); return; }
            string lang = a.Length > 2 ? a[2] : "en";
            Lang.Use(lang);
            if (a[0] == "--make-card") Card(a[1]);
            if (a[0] == "--make-shot") { Shot(a[1], a[3], a[4] == "call", (CardPosition)int.Parse(a[5])); return; }
            if (a[0] == "--make-demo") { new System.Windows.Application().Run(new Ui.SettingsWindow(new DemoApp(a.Length > 3 ? a[3] : "auto"))); return; }   // to try the window without touching real settings
            if (a[0] == "--make-window") Window(a[1], a.Length > 3 ? a[3] : "apps", a.Length > 4 && a[4] != "-" ? a[4] : null, a.Length > 5 ? a[5] : "light", a.Length > 6 ? a[6] : "");
        }

        static Settings Demo()
        {
            var s = new Settings();
            foreach (var x in new[] { new[] { AppCatalog.WhatsAppId, "WhatsApp" }, new[] { "com.squirrel.Discord.Discord", "Discord" }, new[] { "Chrome", "Google Chrome" }, new[] { "com.nvidia.nvapp", "NVIDIA App" } })
                s.Apps[x[0]] = Settings.DefaultRule(x[0], x[1]);
            s.Apps["Chrome"].Sites["youtube.com"] = false;
            s.Apps["Chrome"].Sites["web.telegram.org"] = true;
            return s;
        }

        static void Card(string path)
        {
            const int W = 1280, H = 420;
            using (var bmp = new Bitmap(W, H))
            using (var g = Graphics.FromImage(bmp))
            {
                // Our own scene, so the picture does not use any real game's art
                using (var scene0 = Image.FromStream(typeof(DevTools).Assembly.GetManifestResourceStream("scene.jpg")))
                {
                    float k = Math.Max((float)W / scene0.Width, (float)H / scene0.Height);
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(scene0, (W - scene0.Width * k) / 2, (H - scene0.Height * k) / 2, scene0.Width * k, scene0.Height * k);
                }
                var s = Demo();
                var items = new[]
                {
                    new Toast { AppId = AppCatalog.WhatsAppId, AppName = "WhatsApp", Kind = ToastKind.Direct, Title = Lang.T("sample.name"), Body = Lang.T("sample.body"), Count = 2 },
                    new Toast { AppId = "com.squirrel.Discord.Discord", AppName = "Discord", Kind = ToastKind.Group, Title = "#squad", Sender = "Mert", Body = Lang.T("sample.group") },
                    new Toast { AppId = AppCatalog.WhatsAppId, AppName = "WhatsApp", Kind = ToastKind.Call, Ringing = true, Title = Lang.T("sample.name") },
                };
                var pos = new[] { CardPosition.Bottom, CardPosition.TopLeft, CardPosition.TopRight };
                for (int i = 0; i < items.Length; i++)
                    using (var o = new OverlayForm(s))
                    using (var scene = (Bitmap)bmp.Clone())
                    {
                        var c = s.Clone(); c.Position = pos[i]; c.Content = i == 1 ? CardContent.Message : CardContent.Sender;
                        o.DrawForScreenshot(g, new Rectangle(0, 0, W, H), items[i], null, c, scene);
                    }
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        /// <summary>Puts the card and the edge effect on a real game screenshot: both are invisible to screen capture.</summary>
        static void Shot(string path, string source, bool call, CardPosition where)
        {
            using (var file = Image.FromFile(source))
            using (var bmp = new Bitmap(file))
            using (var haze = new HazeEffect())
            {
                var s = Demo();
                s.Position = where;
                s.Content = CardContent.Message;
                haze.Compose(bmp, 1.25f, s.Edge - 1, 0.65);
                var t = call ? new Toast { AppId = AppCatalog.WhatsAppId, AppName = "WhatsApp", Kind = ToastKind.Call, Ringing = true, Title = Lang.T("sample.name") }
                    : new Toast { AppId = "com.squirrel.Discord.Discord", AppName = "Discord", Kind = ToastKind.Group, Title = "#squad", Sender = "Mert", Body = Lang.T("sample.group") };
                using (var scene = (Bitmap)bmp.Clone())
                using (var g = Graphics.FromImage(bmp))
                using (var o = new OverlayForm(s)) o.DrawForScreenshot(g, new Rectangle(0, 0, bmp.Width, bmp.Height), t, null, s, scene);
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        class DemoApp : Ui.IApp
        {
            readonly Settings s = Demo();
            public DemoApp(string theme) { s.Theme = theme; }
            public Settings Settings { get { return s; } }
            public bool Paused { get { return false; } }
            public WatcherState State { get { return WatcherState.Listening; } }
            public string StatusText() { return Lang.T("status.listening"); }
            public void Apply() { } public void Test() { } public void TestSound(string appId) { } public void TogglePause() { } public void ResetSettings() { }
            public event Action StatusChanged { add { } remove { } }
            public event Action AppsChanged { add { } remove { } }
            public event Action SettingsReplaced { add { } remove { } }
            public event Action SoundFailed { add { } remove { } }
            public DiscordStatus Discord { get { return DiscordStatus.Ready; } }
            public bool DiscordSecret { get { return false; } }
            public void DiscordConnect(string secret) { } public void DiscordDisconnect() { }
            public event Action DiscordChanged { add { } remove { } }
            public UpdateView Updates { get { return new UpdateView { Step = UpdateStep.Found, Version = "9.9.9", Offer = true, CanInstall = true }; } }
            public void DoUpdate(string what) { }
            public event Action UpdatesChanged { add { } remove { } }
        }

        static void Window(string path, string page, string open, string theme, string size)
        {
            var w = new Ui.SettingsWindow(new DemoApp(theme)) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
            if (size.Length > 0) { var wh = size.Split('x'); w.Width = int.Parse(wh[0]); w.Height = int.Parse(wh[1]); }
            w.Show();
            w.ShowPage(page);
            if (open != null) w.OpenForScreenshot(open);
            w.UpdateLayout();
            w.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var c = (FrameworkElement)w.Content;
            var r = new RenderTargetBitmap((int)(c.ActualWidth * 1.5), (int)(c.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (var d = back.RenderOpen()) d.DrawRectangle(w.Background, null, new Rect(0, 0, c.ActualWidth, c.ActualHeight));
            r.Render(back); r.Render(c);
            // Round corners and a thin outline, as Windows 11 draws them
            var shape = new Rect(.5, .5, c.ActualWidth - 1, c.ActualHeight - 1);
            var frame = new DrawingVisual();
            using (var d = frame.RenderOpen())
            {
                d.PushClip(new RectangleGeometry(shape, 8, 8));
                d.DrawImage(r, new Rect(0, 0, c.ActualWidth, c.ActualHeight));
                d.Pop();
                d.DrawRoundedRectangle(null, new System.Windows.Media.Pen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x60, 0x80, 0x80, 0x80)), 1), shape, 8, 8);
            }
            var done = new RenderTargetBitmap(r.PixelWidth, r.PixelHeight, 144, 144, PixelFormats.Pbgra32);
            done.Render(frame);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(done));
            using (var f = File.Create(path)) enc.Save(f);
            w.Close();
        }
    }
}
