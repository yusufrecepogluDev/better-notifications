using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BetterNotifications.Ui
{
    /// <summary>What the settings window needs from the app.</summary>
    interface IApp
    {
        Settings Settings { get; }
        bool Paused { get; }
        WatcherState State { get; }
        string StatusText();
        void Apply();
        void Test();
        void TestSound();
        void TogglePause();
        void ResetSettings();
        event Action StatusChanged;
        event Action AppsChanged;
    }

    /// <summary>
    /// Settings, laid out like the options screen of a game: categories on the left, one setting per line,
    /// what the selected setting does on the right. Everything works with the arrow keys. Changes apply at once.
    /// </summary>
    class SettingsWindow : Window
    {
        static readonly string[] Pages = { "apps", "card", "alert", "game", "general", "about" };

        readonly IApp app;
        Settings S { get { return app.Settings; } }
        string page = "apps", openApp, selectedKey;
        readonly List<Row> rows = new List<Row>();
        StackPanel list, rail;
        ScrollViewer scroll;
        TextBlock helpTitle, helpText, status;
        Border statusDot;
        Preview preview;
        bool building;

        public SettingsWindow(IApp app)
        {
            this.app = app;
            Title = "Better Notifications";
            Width = 1080; Height = 690; MinWidth = 960; MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Look.Back;
            FontFamily = Look.Font;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            Resources = Look.Styles();
            using (var b = Mark.Draw(64, true, true, false)) Icon = ToSource(b);
            SourceInitialized += delegate
            {
                var h = new WindowInteropHelper(this).Handle;
                Native.DarkTitleBar(h);
                int caption = 0x2F2818;                       // rail colour as 0x00BBGGRR; Windows 11 only
                Native.DwmSetWindowAttribute(h, 35, ref caption, 4);
            };
            PreviewKeyDown += OnKey;
            app.StatusChanged += UpdateStatus;
            app.AppsChanged += OnAppsChanged;
            Closing += delegate { CommitText(); };
            Closed += delegate { app.StatusChanged -= UpdateStatus; app.AppsChanged -= OnAppsChanged; };
            BuildFrame();
            Loaded += delegate { if (rows.Count > 0) rows[0].Focus(); };
        }

        static BitmapSource ToSource(System.Drawing.Bitmap b)
        {
            if (b == null) return null;
            using (var ms = new System.IO.MemoryStream())
            {
                b.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                ms.Position = 0;
                return BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            }
        }

        // ------------------------------------------------------------------ frame

        void BuildFrame()
        {
            var root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(216) });
            root.ColumnDefinitions.Add(new ColumnDefinition());
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(364) });
            root.RowDefinitions.Add(new RowDefinition());
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });

            rail = new StackPanel { Margin = new Thickness(0, 22, 0, 0) };
            var railBack = new Border { Background = Look.Rail, Child = rail };
            Grid.SetRowSpan(railBack, 2);
            root.Children.Add(railBack);

            list = new StackPanel { Margin = new Thickness(0, 22, 6, 22) };
            scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Margin = new Thickness(18, 0, 0, 0) };
            Grid.SetColumn(scroll, 1);
            root.Children.Add(scroll);

            var side = new StackPanel { Margin = new Thickness(22, 22, 22, 0) };
            preview = new Preview();
            side.Children.Add(preview);
            helpTitle = new TextBlock { FontSize = 21, FontWeight = FontWeights.SemiBold, Foreground = Look.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 20, 0, 6) };
            helpText = new TextBlock { FontSize = 15, LineHeight = 22, Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap };
            side.Children.Add(helpTitle);
            side.Children.Add(helpText);
            var test = new Button { Content = Lang.T("test"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 22, 0, 0) };
            test.Click += delegate { app.Test(); };
            side.Children.Add(test);
            Grid.SetColumn(side, 2);
            root.Children.Add(side);

            var foot = new DockPanel { Margin = new Thickness(34, 0, 22, 0) };
            statusDot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 1, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            status = Look.Label("", 14.5, Look.Soft);
            status.MouseLeftButtonUp += delegate { if (app.State == WatcherState.NoPermission) TrayApp.OpenPermission(); };
            var keys = Look.Label(Lang.T("keys"), 14.5, Look.Soft);
            DockPanel.SetDock(keys, Dock.Right);
            foot.Children.Add(keys); foot.Children.Add(statusDot); foot.Children.Add(status);
            var footBack = new Border { Child = foot, BorderBrush = Look.Line, BorderThickness = new Thickness(0, 1, 0, 0) };
            Grid.SetRow(footBack, 1); Grid.SetColumn(footBack, 1); Grid.SetColumnSpan(footBack, 2);
            root.Children.Add(footBack);

            Content = root;
            UpdateStatus();
            ShowPage(page);
        }

        void UpdateStatus()
        {
            status.Text = app.StatusText();
            bool bad = app.State == WatcherState.NoPermission || app.State == WatcherState.Error;
            statusDot.Background = bad ? Look.B(0xF0, 0x7A, 0x5E) : app.Paused ? Look.Soft : Look.B(0x7F, 0xC8, 0x9A);
            status.Foreground = bad ? Look.Text : Look.Soft;
            status.Cursor = app.State == WatcherState.NoPermission ? Cursors.Hand : null;
            status.TextDecorations = app.State == WatcherState.NoPermission ? TextDecorations.Underline : null;
        }

        void BuildRail()
        {
            rail.Children.Clear();
            foreach (var p in Pages)
            {
                string name = p;
                bool on = p == page;
                var t = Look.Label(Lang.T("page." + p), 19, on ? Look.Text : Look.Soft);
                t.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                var item = new Border { Child = t, Height = 44, Padding = new Thickness(22, 0, 10, 0), Background = on ? Look.Back : Brushes.Transparent, Cursor = Cursors.Hand };
                item.MouseLeftButtonUp += delegate { ShowPage(name); FocusFirst(); };
                rail.Children.Add(item);
            }
        }

        public void ShowPage(string p)
        {
            CommitText();
            page = p;
            selectedKey = null;
            BuildRail();
            BuildList();
            scroll.ScrollToTop();
        }

        public void OpenForScreenshot(string appId) { openApp = appId; selectedKey = "app.groups"; BuildList(); }

        void FocusFirst() { if (rows.Count > 0) rows[0].Focus(); }

        void OnAppsChanged()
        {
            // Do not rebuild the list under someone who is typing a name
            if (page == "apps" && !(Keyboard.FocusedElement is TextBox)) BuildList();
        }

        /// <summary>Saves a name list that is still being typed.</summary>
        void CommitText() { foreach (var r in rows.OfType<TextRow>()) r.Commit(); }

        // ------------------------------------------------------------------ list

        void BuildList()
        {
            building = true;
            string keep = selectedKey;
            bool hadFocus = rows.Any(r => r.IsKeyboardFocusWithin);
            rows.Clear();
            list.Children.Clear();
            switch (page)
            {
                case "apps": AppsPage(); break;
                case "card": CardPage(); break;
                case "alert": AlertPage(); break;
                case "game": GamePage(); break;
                case "general": GeneralPage(); break;
                default: AboutPage(); break;
            }
            building = false;
            var sel = rows.FirstOrDefault(r => r.Key == keep) ?? rows.FirstOrDefault();
            if (sel != null) { Select(sel); if (hadFocus) sel.Focus(); }
            preview.Update(S);
        }

        void Add(Row r) { r.Picked += Select; rows.Add(r); list.Children.Add(r); }

        void Heading(string text)
        {
            var t = Look.Label(text, 14.5, Look.Soft);
            t.Margin = new Thickness(16, list.Children.Count == 0 ? 0 : 20, 0, 6);
            list.Children.Add(t);
        }

        void Select(Row r)
        {
            if (building) return;
            foreach (var x in rows) if (x.Selected && x != r) x.Selected = false;
            r.Selected = true;
            selectedKey = r.Key;
            helpTitle.Text = r.Title;
            helpText.Text = r.Help;
        }

        void Changed()
        {
            app.Apply();
            foreach (var r in rows) r.Refresh();
            preview.Update(S);
        }

        void Choice(string key, int indent, string[] options, Func<int> get, Action<int> set)
        {
            Add(new ChoiceRow(key, Lang.T(key), Lang.T(key + ".help"), indent, options, get, n => { set(n); Changed(); }));
        }

        void Switch(string key, int indent, Func<bool> get, Action<bool> set)
        {
            Choice(key, indent, new[] { Lang.T("off"), Lang.T("on") }, () => get() ? 1 : 0, n => set(n == 1));
        }

        static string[] Names(string prefix, params string[] values) { return values.Select(v => Lang.T(prefix + "." + v)).ToArray(); }

        void Names(string key, int indent, List<string> current, Action<List<string>> set)
        {
            Add(new TextRow(key, Lang.T(key), Lang.T(key + ".help"), indent, Lang.T(key + ".empty"), string.Join(", ", current),
                v => { set(Settings.SplitNames(v)); Changed(); }));
        }

        // ------------------------------------------------------------------ pages

        void AppsPage()
        {
            foreach (var kind in new[] { AppKind.Chat, AppKind.Browser, AppKind.Other })
            {
                var apps = S.Apps.Values.Where(a => AppCatalog.KindOf(a.Id) == kind)
                    .OrderBy(a => AppCatalog.IsWhatsApp(a.Id) ? 0 : AppCatalog.IsDiscord(a.Id) ? 1 : 2).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                if (apps.Count == 0) continue;
                Heading(Lang.T("apps." + kind.ToString().ToLowerInvariant()));
                foreach (var a in apps) AppRows(a, kind);
            }
            if (rows.Count == 0) Heading(Lang.T("apps.none"));
        }

        void AppRows(AppRule a, AppKind kind)
        {
            bool open = openApp == a.Id;
            Add(new AppRow("app:" + a.Id, a.Name, Lang.T(kind == AppKind.Browser ? "app.browser.help" : "app.help"), ToSource(AppCatalog.IconOf(a.Id)), open,
                () => a.On ? 1 : 0, n => { a.On = n == 1; Changed(); },
                () => { CommitText(); openApp = open ? null : a.Id; selectedKey = "app:" + a.Id; BuildList(); FocusSelected(); }));
            if (!open) return;

            if (kind == AppKind.Browser)
            {
                foreach (var site in a.Sites.Keys.OrderBy(h => AppCatalog.IsChatSite(h) ? 0 : 1).ThenBy(h => h).ToList())
                {
                    string h = site;
                    Add(new ChoiceRow("site:" + h, AppCatalog.SiteName(h) ?? h, Lang.T("site.help", h), 1, new[] { Lang.T("off"), Lang.T("on") },
                        () => a.Sites[h] ? 1 : 0, n => { a.Sites[h] = n == 1; Changed(); }));
                }
                if (a.Sites.Count == 0)
                    Add(new ActionRow("nosites", Lang.T("site.none"), Lang.T("site.none.help"), 1, "", null));
            }
            bool wa = AppCatalog.IsWhatsApp(a.Id) || a.Sites.ContainsKey("web.whatsapp.com");
            bool dc = AppCatalog.IsDiscord(a.Id) || a.Sites.Keys.Any(h => AppCatalog.SiteName(h) == "Discord");
            if (wa || dc)
            {
                Switch(wa ? "app.people" : "app.dm", 1, () => a.Direct, v => a.Direct = v);
                Switch(wa ? "app.groups" : "app.servers", 1, () => a.Group, v => a.Group = v);
            }
            if (AppCatalog.IsWhatsApp(a.Id)) Switch("app.calls", 1, () => a.Calls, v => a.Calls = v);
            Choice("app.alert", 1, Names("app.alert", "full", "sound", "card"), () => (int)a.Alert, n => a.Alert = (AlertLevel)n);
            Names("app.only", 1, a.Only, v => a.Only = v);
            Names("app.hide", 1, a.Hide, v => a.Hide = v);
        }

        void FocusSelected()
        {
            var r = rows.FirstOrDefault(x => x.Key == selectedKey);
            if (r != null) r.Focus();
        }

        static readonly int[] Seconds = { 3, 4, 5, 6, 8, 10, 15, 20, 30 };

        static int Nearest(int[] values, int v)
        {
            int best = 0;
            for (int i = 1; i < values.Length; i++) if (Math.Abs(values[i] - v) < Math.Abs(values[best] - v)) best = i;
            return best;
        }

        void CardPage()
        {
            Choice("card.position", 0, Names("card.position", "topleft", "top", "topright", "bottomleft", "bottom", "bottomright"), () => (int)S.Position, n => S.Position = (CardPosition)n);
            Choice("card.content", 0, Names("card.content", "app", "sender", "message"), () => (int)S.Content, n => S.Content = (CardContent)n);
            Choice("card.style", 0, Names("card.style", "glass", "solid"), () => (int)S.Style, n => S.Style = (CardStyle)n);
            Choice("card.size", 0, Names("card.size", "small", "normal", "large"), () => S.Size, n => S.Size = n);
            Choice("card.seconds", 0, Seconds.Select(x => Lang.T("seconds", x)).ToArray(), () => Nearest(Seconds, S.Seconds), n => S.Seconds = Seconds[n]);
            Switch("card.badge", 0, () => S.Badge, v => S.Badge = v);
        }

        void AlertPage()
        {
            Choice("alert.edge", 0, Names("alert.edge", "off", "light", "medium", "strong"), () => S.Edge, n => S.Edge = n);
            Choice("alert.sound", 0, Names("alert.sound", "off", "bell", "drop", "knock", "custom"), () => (int)S.Sound, n =>
            {
                bool wasCustom = S.Sound == SoundKind.Custom;
                S.Sound = (SoundKind)n;
                if (wasCustom || S.Sound == SoundKind.Custom) Dispatcher.BeginInvoke(new Action(() => { BuildList(); FocusSelected(); }));
                app.TestSound();
            });
            if (S.Sound == SoundKind.Custom)
                Add(new ActionRow("alert.file", Lang.T("alert.file"), Lang.T("alert.file.help"), 1,
                    S.SoundFile.Length > 0 ? System.IO.Path.GetFileName(S.SoundFile) : Lang.T("choose"), r =>
                {
                    var d = new Microsoft.Win32.OpenFileDialog { Filter = "WAV|*.wav" };
                    if (d.ShowDialog(this) != true) return null;
                    S.SoundFile = d.FileName;
                    Changed();
                    app.TestSound();
                    return System.IO.Path.GetFileName(d.FileName);
                }));
            Choice("alert.volume", 0, Enumerable.Range(1, 10).Select(i => i * 10 + "%").ToArray(), () => Math.Max(0, (S.Volume + 5) / 10 - 1), n => { S.Volume = (n + 1) * 10; app.TestSound(); });
            Names("alert.vip", 0, S.Vip, v => S.Vip = v);
        }

        void GamePage()
        {
            Choice("game.when", 0, Names("game.when", "always", "fullscreen"), () => S.OnlyInGame ? 1 : 0, n => S.OnlyInGame = n == 1);
            Switch("game.hide", 0, () => S.HideFromCapture, v => S.HideFromCapture = v);
            Add(new ActionRow("game.windows", Lang.T("game.windows"), Lang.T("game.windows.help"), 0, Lang.T("open"), r => { TrayApp.Open("ms-settings:notifications"); return null; }));
        }

        void GeneralPage()
        {
            var langs = Lang.Available;
            var codes = new[] { "auto" }.Concat(langs.Select(l => l.Key)).ToList();
            Choice("general.language", 0, new[] { Lang.T("general.language.auto") }.Concat(langs.Select(l => l.Value)).ToArray(),
                () => Math.Max(0, codes.IndexOf(S.Language)), n =>
                {
                    S.Language = codes[n];
                    Lang.Use(S.Language);
                    Dispatcher.BeginInvoke(new Action(() => { string k = selectedKey; BuildFrame(); selectedKey = k; FocusSelected(); }));
                });
            Switch("general.autostart", 0, () => Settings.Autostart, v => Settings.Autostart = v);
            Switch("general.pause", 0, () => app.Paused, v => { if (v != app.Paused) app.TogglePause(); });
            Add(new ActionRow("general.permission", Lang.T("general.permission"), Lang.T("general.permission.help"), 0,
                Lang.T(app.State == WatcherState.NoPermission ? "permission.missing" : "open"), r => { TrayApp.OpenPermission(); return null; }));
            Add(new ActionRow("general.log", Lang.T("general.log"), Lang.T("general.log.help"), 0, Lang.T("open"), r => { TrayApp.Open(Log.FilePath); return null; }));
            bool asked = false;
            Add(new ActionRow("general.reset", Lang.T("general.reset"), Lang.T("general.reset.help"), 0, Lang.T("general.reset.do"), r =>
            {
                if (!asked) { asked = true; return Lang.T("general.reset.sure"); }
                app.ResetSettings();
                Dispatcher.BeginInvoke(new Action(() => { openApp = null; BuildFrame(); FocusFirst(); }));
                return null;
            }));
        }

        void AboutPage()
        {
            Add(new ActionRow("about.version", Lang.T("about.version"), Lang.T("about.version.help"), 0, TrayApp.Version, null));
            Add(new ActionRow("about.source", Lang.T("about.source"), Lang.T("about.source.help"), 0, "GitHub", r => { TrayApp.Open(TrayApp.Url); return null; }));
            Add(new ActionRow("about.translate", Lang.T("about.translate"), Lang.T("about.translate.help"), 0, Lang.T("open"), r => { TrayApp.Open(TrayApp.Url + "/blob/main/CONTRIBUTING.md"); return null; }));
            Add(new ActionRow("about.license", Lang.T("about.license"), Lang.T("about.license.help"), 0, "MIT", r => { TrayApp.Open(TrayApp.Url + "/blob/main/LICENSE"); return null; }));
        }

        // ------------------------------------------------------------------ keyboard

        void OnKey(object sender, KeyEventArgs e)
        {
            bool typing = Keyboard.FocusedElement is TextBox;
            var row = rows.FirstOrDefault(r => r.IsKeyboardFocusWithin);
            switch (e.Key)
            {
                case Key.Escape:
                    if (typing && row != null) { row.Focus(); break; }
                    Close(); break;
                case Key.PageDown: ShowPage(Pages[(Array.IndexOf(Pages, page) + 1) % Pages.Length]); FocusFirst(); break;
                case Key.PageUp: ShowPage(Pages[(Array.IndexOf(Pages, page) + Pages.Length - 1) % Pages.Length]); FocusFirst(); break;
                case Key.Up:
                case Key.Down:
                    if (rows.Count == 0) return;
                    int i = row != null ? rows.IndexOf(row) + (e.Key == Key.Down ? 1 : -1) : rows.FindIndex(r => r.Selected);
                    rows[Math.Max(0, Math.Min(rows.Count - 1, i))].Focus();
                    break;
                case Key.Left: if (typing || row == null) return; row.Step(-1); break;
                case Key.Right: if (typing || row == null) return; row.Step(1); break;
                case Key.Space: if (typing || row == null) return; row.Enter(); break;
                case Key.Enter: if (row == null) return; row.Enter(); break;
                default: return;
            }
            e.Handled = true;
        }
    }
}
