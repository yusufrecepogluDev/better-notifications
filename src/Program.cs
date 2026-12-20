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
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
// Without this the compiler targets .NET 4.0 and WPF turns off per-monitor scaling
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace BetterNotifications
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("Crash: " + e.ExceptionObject);
            if (args.Length >= 2 && args[0].StartsWith("--make-", StringComparison.Ordinal)) { DevTools.Run(args); return; }

            bool created;
            using (var mutex = new Mutex(true, @"Local\BetterNotifications", out created))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\BetterNotifications.Show"))
            {
                if (!created) { show.Set(); return; }      // already running: ask that one to open its settings
                System.Windows.Forms.Application.EnableVisualStyles();
                System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
                System.Windows.Forms.Application.ThreadException += (s, e) => Log.Write("UI error: " + e.Exception);
                bool first = !File.Exists(Settings.FilePath) || Array.IndexOf(args, "--settings") >= 0;
                var app = new TrayApp(first);
                if (first) app.Apply();
                var reg = ThreadPool.RegisterWaitForSingleObject(show, delegate { app.OpenFromOtherThread(); }, null, -1, false);
                System.Windows.Forms.Application.Run(app);
                reg.Unregister(null);
                GC.KeepAlive(mutex);
            }
        }
    }

    /// <summary>Used by build.ps1 to make the icon and the README pictures, with made-up people only.</summary>
    static class DevTools
    {
        public static void Run(string[] a)
        {
            if (a[0] == "--make-icon") { Mark.SaveIco(a[1]); return; }
            string lang = a.Length > 2 ? a[2] : "en";
            Lang.Use(lang);
            if (a[0] == "--make-card") Card(a[1]);
            if (a[0] == "--make-window") Window(a[1], a.Length > 3 ? a[3] : "apps", a.Length > 4 ? a[4] : null);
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
                // A quiet landscape, so the picture does not use any real game's art
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(System.Drawing.Color.FromArgb(0x8F, 0xA7, 0xA6));
                Hill(g, 0x6E8B8C, 0, 190, 170, 120, 330, 185, 520, 80, 700, 175, 900, 110, 1090, 190, 1280, 125);
                Hill(g, 0x4E6C6D, 0, 260, 230, 205, 470, 255, 720, 210, 1000, 262, 1280, 215);
                Hill(g, 0x355050, 0, 330, 300, 295, 640, 325, 980, 300, 1280, 322);
                var s = Demo();
                var items = new[]
                {
                    new Toast { AppId = AppCatalog.WhatsAppId, AppName = "WhatsApp", Kind = ToastKind.Direct, Title = Lang.T("sample.name"), Body = Lang.T("sample.body"), Count = 2 },
                    new Toast { AppId = "com.squirrel.Discord.Discord", AppName = "Discord", Kind = ToastKind.Group, Title = "#squad", Sender = "Mert", Body = Lang.T("sample.group") },
                    new Toast { AppId = AppCatalog.WhatsAppId, AppName = "WhatsApp", Kind = ToastKind.Call, Title = Lang.T("sample.name") },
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

        static void Hill(Graphics g, int rgb, params int[] xy)
        {
            var p = new System.Collections.Generic.List<System.Drawing.Point>();
            for (int i = 0; i < xy.Length; i += 2) p.Add(new System.Drawing.Point(xy[i], xy[i + 1]));
            p.Add(new System.Drawing.Point(1280, 420)); p.Add(new System.Drawing.Point(0, 420));
            using (var b = new SolidBrush(System.Drawing.Color.FromArgb(255, rgb >> 16, rgb >> 8 & 255, rgb & 255))) g.FillPolygon(b, p.ToArray());
        }

        class DemoApp : Ui.IApp
        {
            readonly Settings s = Demo();
            public Settings Settings { get { return s; } }
            public bool Paused { get { return false; } }
            public WatcherState State { get { return WatcherState.Listening; } }
            public string StatusText() { return Lang.T("status.listening"); }
            public void Apply() { } public void Test() { } public void TestSound() { } public void TogglePause() { } public void ResetSettings() { }
            public event Action StatusChanged { add { } remove { } }
            public event Action AppsChanged { add { } remove { } }
        }

        static void Window(string path, string page, string open)
        {
            var w = new Ui.SettingsWindow(new DemoApp()) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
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
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(r));
            using (var f = File.Create(path)) enc.Save(f);
            w.Close();
        }
    }
}
