using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;

namespace BetterNotifications.Ui
{
    /// <summary>The process of the settings window. The one in the tray starts it, applies and saves the changes, and shows the cards.</summary>
    class SettingsProcess : IApp
    {
        const string Argument = "--settings-window";

        readonly IntPtr tray;
        readonly Link link;
        SettingsWindow window;
        bool paused;
        int pending;
        DateTime pauseEnd = DateTime.MaxValue;

        public Settings Settings { get; private set; }
        public WatcherState State { get; private set; }
        public bool Paused { get { return paused; } }
        public DiscordStatus Discord { get; private set; }
        public bool DiscordSecret { get; private set; }
        public UpdateView Updates { get; private set; }
        public event Action StatusChanged, AppsChanged, SettingsReplaced, SoundFailed, DiscordChanged, UpdatesChanged;

        // ------------------------------------------------------------------ start

        public static string ArgumentsFor(Link tray, string page = null) { return Argument + " " + tray.Handle + " " + Process.GetCurrentProcess().Id + (page != null ? " " + page : ""); }
        public static bool IsFor(string[] args) { return (args.Length == 3 || args.Length == 4) && args[0] == Argument; }

        public static void Run(string[] args)
        {
            using (var me = Process.GetCurrentProcess()) me.PriorityClass = ProcessPriorityClass.Normal;      // the tray's is lower, and inherited
            var app = new SettingsProcess((IntPtr)long.Parse(args[1]));
            // The answer to Hello comes before Send returns
            if (!Link.Send(app.tray, Note.Hello, app.link.Handle.ToString()) || app.Settings == null) return;
            var wpf = new Application();
            wpf.DispatcherUnhandledException += (s, e) => { Log.Write("UI error: " + Log.Describe(e.Exception)); e.Handled = true; };
            using (var parent = Process.GetProcessById(int.Parse(args[2])))
            {
                parent.EnableRaisingEvents = true;
                parent.Exited += delegate { wpf.Dispatcher.BeginInvoke(new Action(wpf.Shutdown)); };
                app.AddKnownApps();
                app.window = new SettingsWindow(app);
                if (args.Length == 4) app.window.ShowPage(args[3]);
                wpf.Run(app.window);
            }
            app.link.Dispose();
        }

        SettingsProcess(IntPtr tray) { this.tray = tray; link = new Link(Got); Updates = new UpdateView(); }

        // ------------------------------------------------------------------ from the tray

        void Got(Note m, string text)
        {
            switch (m)
            {
                case Note.Settings:
                    bool merged;
                    var now = Receive(Settings, Settings.Parse(text), out merged);
                    if (now != Settings)
                    {
                        bool replaced = Settings != null;
                        Settings = now;
                        Lang.Use(now.Language);
                        if (replaced) { AddKnownApps(); Later(() => SettingsReplaced); }
                    }
                    else if (merged) Later(() => AppsChanged);
                    break;
                case Note.Status:
                    var p = text.Split(' ');
                    paused = p[0] == "1"; State = (WatcherState)int.Parse(p[1]); pending = int.Parse(p[2]); pauseEnd = new DateTime(long.Parse(p[3]));
                    Later(() => StatusChanged);
                    break;
                case Note.SoundFailed: Later(() => SoundFailed); break;
                case Note.DiscordState:
                    var d = text.Split(' ');
                    Discord = (DiscordStatus)int.Parse(d[0]); DiscordSecret = d[1] == "1";
                    Later(() => DiscordChanged);
                    break;
                case Note.Updates: Updates = UpdateView.Parse(text); Later(() => UpdatesChanged); break;
                case Note.Show:
                    if (window == null) break;
                    if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    if (text.Length > 0) window.ShowPage(text);
                    window.Activate();
                    break;
                case Note.Close: if (window != null) window.Close(); break;      // sends a name that is still being typed
            }
        }

        static void Later(Func<Action> e)
        {
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() => { var h = e(); if (h != null) h(); }));
        }

        /// <summary>What the window holds after the tray has sent its settings. Real ones replace stand-ins altogether.</summary>
        public static Settings Receive(Settings mine, Settings seen, out bool merged)
        {
            merged = false;
            if (mine == null || mine.Unread && !seen.Unread) return seen;
            merged = Merge(mine, seen);
            return mine;
        }

        /// <summary>Adds apps and sites the tray has just seen for the first time. What is here already stays: it may be newer.</summary>
        public static bool Merge(Settings mine, Settings seen)
        {
            bool changed = false;
            mine.Weather = seen.Weather;       // chosen on the island: the tray knows best
            mine.KeepStored &= seen.KeepStored;      // the tray has taken up the old clipboard list
            foreach (var a in seen.Apps.Values)
            {
                AppRule r;
                if (!mine.Apps.TryGetValue(a.Id, out r)) { mine.Apps[a.Id] = a; changed = true; continue; }
                foreach (var site in a.Sites) if (!r.Sites.ContainsKey(site.Key)) { r.Sites[site.Key] = site.Value; changed = true; }
            }
            return changed;
        }

        // ------------------------------------------------------------------ to the tray

        void Tell(Note m, string text) { Link.Send(tray, m, text); }

        public string StatusText() { return TrayApp.StatusText(Settings, paused, pauseEnd, State, pending, DateTime.Now); }
        public void Apply() { Tell(Note.Change, Settings.ForWindow()); }
        public void Test() { Tell(Note.Test, ""); }
        public void TestSound(string appId) { Tell(Note.TestSound, appId); }
        public void TogglePause() { paused = !paused; pauseEnd = DateTime.MaxValue; Tell(Note.Pause, paused ? "1" : "0"); }
        public void DiscordConnect(string secret) { Tell(Note.DiscordConnect, secret ?? ""); }
        public void DiscordDisconnect() { Tell(Note.DiscordDisconnect, ""); }

        public void DoUpdate(string what) { Tell(Note.Updates, what); }

        public void ResetSettings()
        {
            if (Settings.Unread) return;
            Settings = Reset(Settings);
            Lang.Use(Settings.Language);
            AddKnownApps();
            Apply();
        }

        /// <summary>The defaults. The internet switch, the updates and the weather place are not undone by this: nothing would say so.</summary>
        internal static Settings Reset(Settings old) { return new Settings { Internet = old.Internet, InternetDamaged = old.InternetDamaged, Updates = old.Updates, Weather = old.Weather }; }

        /// <summary>Adds apps that Windows knows have sent notifications before.</summary>
        void AddKnownApps()
        {
            foreach (var id in AppCatalog.KnownSenders())
            {
                if (Settings.Apps.ContainsKey(id)) continue;
                string name = AppCatalog.NameOf(id);
                if (name != null) Settings.Apps[id] = Settings.DefaultRule(id, name);
            }
            foreach (var r in Settings.Apps.Values.Where(x => x.Name.Length == 0)) r.Name = AppCatalog.NameOf(r.Id) ?? r.Id;
        }
    }
}
