using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;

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
        void TestSound(string appId);      // "": the sound for everything
        void TogglePause();
        void ResetSettings();
        event Action StatusChanged;
        event Action AppsChanged;
        event Action SettingsReplaced;      // all of Settings is another object now
        event Action SoundFailed;      // the user's sound file could not be played
        DiscordStatus Discord { get; }
        bool DiscordSecret { get; }
        void DiscordConnect(string secret);
        void DiscordDisconnect();
        event Action DiscordChanged;
        UpdateView Updates { get; }
        void DoUpdate(string what);        // look, install, page, skip
        event Action UpdatesChanged;
    }

    /// <summary>
    /// Settings window: sidebar on the left, grouped rows on the right, in a light or dark look.
    /// Standard controls with their own styles (see Look), so keyboard and screen readers work. Changes apply at once.
    /// </summary>
    class SettingsWindow : Window
    {
        static readonly string[] Pages = { "apps", "card", "alert", "game", "island", "dock", "general", "about" };
        static readonly string[] Glyphs = { "\uE80A", "\uE8BD", "\uE767", "\uE7FC", "\uE7F6", "\uE90E", "\uE713", "\uE946" };
        static readonly uint[] Tints = { 0xFF3B30, 0x34C759, 0xFF2D55, 0xFF9500, 0x30B0C7, 0x007AFF, 0x8E8E93, 0x5856D6 };

        readonly IApp app;
        Settings S { get { return app.Settings; } }
        string page = "apps", openApp;
        readonly List<Action> commits = new List<Action>();
        StackPanel column, group;
        Border header;
        Grid page0;
        Button maximize;
        readonly List<Preview> previews = new List<Preview>();
        ScrollViewer scroll;
        TextBlock status;
        Ellipse statusDot;
        Button statusButton;
        CheckBox pauseBox;
        bool dark;

        public SettingsWindow(IApp app)
        {
            this.app = app;
            Title = "Better Notifications";
            var screen = SystemParameters.WorkArea;     // small or strongly scaled screens
            Width = Math.Min(936, screen.Width); Height = Math.Min(720, screen.Height);
            MinWidth = Math.Min(760, screen.Width); MinHeight = Math.Min(420, screen.Height);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontSize = 13.5;
            UseLayoutRounding = true;
            using (var b = Mark.Draw(64, true, false)) Icon = ToSource(b);
            // Our own title bar: the sidebar runs to the top edge of the window
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 44, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
            SourceInitialized += delegate { FrameColors(); };
            StateChanged += delegate { MaximizedLook(); };
            SizeChanged += delegate { Fit(); };
            PreviewKeyDown += OnKey;
            app.StatusChanged += UpdateStatus;
            app.AppsChanged += OnAppsChanged;
            app.SettingsReplaced += Rebuild;
            app.SoundFailed += OnFileFailed;
            app.DiscordChanged += OnDiscordChanged;
            app.UpdatesChanged += OnUpdates;
            Closing += delegate { Commit(); };
            Closed += delegate { app.StatusChanged -= UpdateStatus; app.AppsChanged -= OnAppsChanged; app.SettingsReplaced -= Rebuild; app.SoundFailed -= OnFileFailed; app.DiscordChanged -= OnDiscordChanged; app.UpdatesChanged -= OnUpdates; };
            Build();
        }

        void FrameColors()
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            int on = dark ? 1 : 0, round = 2;
            Native.DwmSetWindowAttribute(h, 20, ref on, 4);
            Native.DwmSetWindowAttribute(h, 33, ref round, 4);       // Windows 11 only
        }

        public static BitmapSource ToSource(System.Drawing.Bitmap b)
        {
            if (b == null) return null;
            using (var ms = new System.IO.MemoryStream())
            {
                b.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                ms.Position = 0;
                return BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            }
        }

        static readonly Dictionary<string, BitmapSource> icons = new Dictionary<string, BitmapSource>();
        public static BitmapSource IconSource(string appId)
        {
            BitmapSource s;
            if (!icons.TryGetValue(appId, out s)) icons[appId] = s = ToSource(AppCatalog.IconOf(appId));
            return s;
        }

        // ------------------------------------------------------------------ frame

        void Build()
        {
            dark = Look.IsDark(S.Theme);
            Resources = Look.Resources(dark);
            SetResourceReference(BackgroundProperty, "Window");
            SetResourceReference(ForegroundProperty, "Text");
            FrameColors();

            FontFamily = new FontFamily(Lang.Fonts("Segoe UI Variable Text, Segoe UI"));
            var root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(224) });
            root.ColumnDefinitions.Add(new ColumnDefinition());

            var side = new DockPanel { Margin = new Thickness(12, 0, 12, 12) };
            var brand = new StackPanel { Orientation = Orientation.Horizontal, Height = 60, Margin = new Thickness(7, 0, 0, 0) };
            brand.Children.Add(new Image { Source = Icon, Width = 24, Height = 24 });
            brand.Children.Add(new TextBlock { Text = "Better Notifications", FontWeight = FontWeights.SemiBold, Margin = new Thickness(9, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center });
            DockPanel.SetDock(brand, Dock.Top);
            side.Children.Add(brand);

            var state = new StackPanel { Orientation = Orientation.Horizontal };
            statusDot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 5, 8, 0), VerticalAlignment = VerticalAlignment.Top };
            status = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 168 };
            state.Children.Add(statusDot); state.Children.Add(status);
            statusButton = new Button { Content = state, Style = (Style)Resources["Bare"], Margin = new Thickness(8, 0, 0, 2) };
            statusButton.Click += delegate { TrayApp.OpenPermission(); };
            DockPanel.SetDock(statusButton, Dock.Bottom);
            side.Children.Add(statusButton);

            var nav = new StackPanel();
            for (int i = 0; i < Pages.Length; i++)
            {
                string p = Pages[i];
                var label = new StackPanel { Orientation = Orientation.Horizontal };
                label.Children.Add(Tile(Glyphs[i], Tints[i], 22));
                label.Children.Add(new TextBlock { Text = Lang.T("page." + p), Margin = new Thickness(9, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center });
                var item = new RadioButton { Content = label, GroupName = "nav", IsChecked = p == page, Style = (Style)Resources["Side"] };
                AutomationProperties.SetName(item, Lang.T("page." + p));
                item.Checked += delegate { openApp = null; Open(p); };
                item.PreviewMouseLeftButtonUp += delegate { if (page == p && openApp != null) { openApp = null; Open(p); } };
                nav.Children.Add(item);
            }
            side.Children.Add(nav);
            var sideBack = new Border { Child = side, BorderThickness = new Thickness(0, 0, 1, 0) };
            sideBack.SetResourceReference(Border.BackgroundProperty, "SideBack");
            sideBack.SetResourceReference(Border.BorderBrushProperty, "SideLine");
            root.Children.Add(sideBack);

            // The heading stays in the title bar area, the page scrolls below it
            var right = new DockPanel();
            header = new Border { MaxWidth = 640, Margin = new Thickness(24, 0, 24, 0) };
            DockPanel.SetDock(header, Dock.Top);
            right.Children.Add(header);
            column = new StackPanel { MaxWidth = 640, Margin = new Thickness(24, 4, 24, 28) };
            scroll = new ScrollViewer { Style = (Style)Resources["Page"], Content = column, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
            right.Children.Add(scroll);
            Grid.SetColumn(right, 1);
            root.Children.Add(right);

            page0 = root;
            var frame = new Grid { FlowDirection = Lang.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, Language = System.Windows.Markup.XmlLanguage.GetLanguage(Lang.Code) };
            frame.Children.Add(root);
            frame.Children.Add(CaptionButtons());
            Content = frame;
            MaximizedLook();
            UpdateStatus();
            Open(page);
        }

        TextBlock fileHelp;
        internal bool Editable { get { return column.IsEnabled; } }
        internal string StoredIn = Settings.Dir;      // the tests look elsewhere
        internal bool Says(string text) { return Under(column).OfType<TextBlock>().Any(t => t.Text == text); }
        internal Button Press(string text) { return Under(column).OfType<Button>().FirstOrDefault(b => text.Equals(b.Content) && b.Visibility == Visibility.Visible && ((FrameworkElement)b.Parent).Visibility == Visibility.Visible); }
        internal CheckBox Box(string title) { return Under(column).OfType<CheckBox>().First(b => AutomationProperties.GetName(b) == title); }
        internal Button Offers(string text) { return Under(column).OfType<Button>().FirstOrDefault(b => text.Equals(b.Content)); }
        static IEnumerable<DependencyObject> Under(DependencyObject o)
        {
            foreach (var c in LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>())
            {
                yield return c;
                foreach (var d in Under(c)) yield return d;
            }
        }
        void OnFileFailed() { Dispatcher.BeginInvoke(new Action(() => { if (fileHelp != null) fileHelp.Text = Lang.T("alert.file.failed"); })); }

        StackPanel CaptionButtons()
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
            WindowChrome.SetIsHitTestVisibleInChrome(p, true);
            Func<string, string, Action, Button> add = (name, glyph, click) =>
            {
                var b = new Button { Content = glyph, Tag = name, Style = (Style)Resources["Caption"], ToolTip = Lang.T("window." + name) };
                AutomationProperties.SetName(b, Lang.T("window." + name));
                b.Click += delegate { click(); };
                p.Children.Add(b);
                return b;
            };
            add("minimize", "\uE921", () => WindowState = WindowState.Minimized);
            maximize = add("maximize", "\uE922", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
            add("close", "\uE8BB", Close);
            return p;
        }

        void MaximizedLook()
        {
            bool max = WindowState == WindowState.Maximized;
            ((FrameworkElement)Content).Margin = new Thickness(max ? 8 : 0);
            string name = Lang.T(max ? "window.restore" : "window.maximize");
            maximize.Content = max ? "\uE923" : "\uE922";
            maximize.ToolTip = name;
            AutomationProperties.SetName(maximize, name);
        }

        /// <summary>On a bigger window everything grows by up to 15 %, and the preview takes up free height.</summary>
        void Fit()
        {
            if (page0 == null || ActualWidth == 0) return;
            double edge = WindowState == WindowState.Maximized ? 16 : 0, w = ActualWidth - edge, h = ActualHeight - edge;
            double k = Math.Max(1, Math.Min(1.15, Math.Min(w / 1400, h / 900))), big = (k - 1) / .15;
            page0.LayoutTransform = new ScaleTransform(k, k);
            w /= k; h /= k;
            header.Height = 34 / k + 50; header.Padding = new Thickness(0, 34 / k, 0, 0);      // clear of the window buttons
            double room = w - 224, width = Math.Min(room - 48, 640 + 100 * big);
            header.MaxWidth = column.MaxWidth = width;

            bool single = previews.Count == 1;
            column.Measure(new Size(room, double.PositiveInfinity));
            double free = h - header.Height - column.DesiredSize.Height;
            if (single) free += (previews[0].SceneHeight - Preview.MinH) * width / Preview.W;      // as if it were at its lowest
            if (free <= 0 || big <= 0) { if (single) previews[0].Resize(Preview.MinH); return; }
            if (single)
            {
                double add = Math.Min(free, (360 - Preview.MinH) * big * width / Preview.W);
                previews[0].Resize(Math.Floor(Preview.MinH + add * Preview.W / width));
            }
        }

        static Brush Solid(uint rgb) { return new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)); }

        static Border Tile(string glyph, uint color, double size)
        {
            return new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size * .24), Background = Solid(color),
                Child = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size * .6, Foreground = Brushes.White, Margin = new Thickness(0, size * .09, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
        }

        void UpdateStatus()
        {
            bool blocked = app.State == WatcherState.NoPermission, bad = blocked || app.State == WatcherState.Error;
            status.Text = app.StatusText();
            status.SetResourceReference(TextBlock.ForegroundProperty, bad ? "Text" : "Soft");
            statusDot.Fill = Solid(bad ? 0xFF3B30u : app.Paused ? 0x8E8E93u : 0x34C759u);
            statusButton.IsHitTestVisible = statusButton.Focusable = blocked;
            if (pauseBox != null && pauseBox.IsChecked != app.Paused) pauseBox.IsChecked = app.Paused;
        }

        void OnAppsChanged()
        {
            // Do not rebuild the page under someone who is typing a name or has a menu open
            if (page == "apps" && !(Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is ComboBoxItem)) Refresh();
        }

        /// <summary>Saves a name list that is still being typed.</summary>
        void Commit() { foreach (var c in commits.ToArray()) c(); }

        // ------------------------------------------------------------------ building blocks

        /// <param name="p">a page, or "updates": their rows at the end of the general one</param>
        public void ShowPage(string p)
        {
            page = p == "updates" ? "general" : p;
            Build();
            if (p == "updates") Dispatcher.BeginInvoke(new Action(scroll.ScrollToEnd), System.Windows.Threading.DispatcherPriority.Loaded);
        }
        public void OpenForScreenshot(string appId) { openApp = appId; Open(page); }

        void Open(string p, double offset = 0)
        {
            Commit();
            commits.Clear();
            page = p;
            previews.Clear();
            pauseBox = null; group = null; fileHelp = null; linkHelp = secretHelp = updateHelp = null;
            column.Children.Clear();
            header.Child = null;
            switch (p)
            {
                case "apps": if (openApp != null && S.Apps.ContainsKey(openApp)) AppPage(S.Apps[openApp]); else AppsPage(); break;
                case "card": CardPage(); break;
                case "alert": AlertPage(); break;
                case "game": GamePage(); break;
                case "island": IslandSettingsPage(); break;
                case "dock": DockSettingsPage(); break;
                case "general": GeneralPage(); break;
                default: AboutPage(); break;
            }
            // Stand-ins for a file that could not be read: shown, not to be changed
            column.IsEnabled = !S.Unread;
            if (S.Unread)
            {
                var locked = Soft(Lang.T("settings.locked"), 13.5);
                locked.Margin = new Thickness(0, 0, 0, 12);
                column.Children.Insert(0, locked);
            }
            Fit();
            scroll.ScrollToVerticalOffset(offset);
        }

        void Reopen() { Dispatcher.BeginInvoke(new Action(Refresh)); }

        void Refresh() { KeepFocus(() => Open(page, scroll.VerticalOffset)); }

        // Keyboard users stay on the same control when a page is built again

        List<Control> Controls()
        {
            UpdateLayout();
            var found = new List<Control>();
            Collect(header, found); Collect(column, found);
            return found;
        }

        static void Collect(DependencyObject o, List<Control> found)
        {
            var c = o as Control;
            if (c != null && c.Focusable && c.IsTabStop) { if (c.IsEnabled) found.Add(c); return; }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Collect(VisualTreeHelper.GetChild(o, i), found);
        }

        void KeepFocus(Action build)
        {
            var before = Controls();
            int at = before.FindIndex(c => c.IsKeyboardFocusWithin);
            string name = at < 0 ? null : AutomationProperties.GetName(before[at]);
            build();
            if (at >= 0) FocusOn(name, at);
        }

        void FocusOn(string name, int index)
        {
            var all = Controls();
            if (all.Count == 0) return;
            var same = string.IsNullOrEmpty(name) ? null : all.FirstOrDefault(c => AutomationProperties.GetName(c) == name);
            (same ?? all[Math.Min(index, all.Count - 1)]).Focus();
        }

        void GoBack()
        {
            string name = S.Apps.ContainsKey(openApp) ? S.Apps[openApp].Name : null;
            openApp = null;
            Open("apps");
            FocusOn(name, 0);
        }

        void Heading(string text, BitmapSource icon, bool back, bool test)
        {
            var d = new DockPanel { Height = 34, VerticalAlignment = VerticalAlignment.Top, LastChildFill = false };
            if (back)
            {
                var b = new Button { Style = (Style)Resources["Bare"], Margin = new Thickness(0, 0, 6, 0) };
                WindowChrome.SetIsHitTestVisibleInChrome(b, true);
                var arrow = new Path { Data = Geometry.Parse("M8,1 L1.5,8 8,15"), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
                arrow.SetResourceReference(Shape.StrokeProperty, "Accent");
                b.Content = new Border { Child = arrow, Background = Brushes.Transparent, Padding = new Thickness(2, 8, 12, 8) };
                AutomationProperties.SetName(b, Lang.T("back"));
                b.Click += delegate { GoBack(); };
                d.Children.Add(b);
            }
            if (icon != null) d.Children.Add(new Image { Source = icon, Width = 28, Height = 28, Margin = new Thickness(0, 0, 10, 0) });
            d.Children.Add(new TextBlock { Text = text, FontSize = 24, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily(Lang.Fonts("Segoe UI Variable Display, Segoe UI")), VerticalAlignment = VerticalAlignment.Center, MaxWidth = 430, TextTrimming = TextTrimming.CharacterEllipsis });
            if (test)
            {
                var b = new Button { Content = Lang.T("test") };
                WindowChrome.SetIsHitTestVisibleInChrome(b, true);
                b.Click += delegate { app.Test(); };
                DockPanel.SetDock(b, Dock.Right);
                d.Children.Add(b);
            }
            header.Child = d;
        }

        Toast sample;
        void AddPreview(Toast t)
        {
            sample = t;
            var p = new Preview(false);
            p.Update(S, t);
            previews.Add(p);
            column.Children.Add(new Viewbox { Child = p, Margin = new Thickness(0, 0, 0, 20) });
        }

        /// <summary>What the player sees next to what viewers see.</summary>
        void SidePreviews()
        {
            sample = TrayApp.SampleToast();
            var both = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(-7, 0, -7, 20) };
            foreach (bool viewer in new[] { false, true })
            {
                var p = new Preview(viewer);
                p.Resize(360);
                p.Update(S, sample);
                previews.Add(p);
                var label = Soft(Lang.T(viewer ? "game.viewers" : "game.you"), 12);
                label.HorizontalAlignment = HorizontalAlignment.Center;
                label.Margin = new Thickness(0, 7, 0, 0);
                var one = new StackPanel { Margin = new Thickness(7, 0, 7, 0) };
                one.Children.Add(new Viewbox { Child = p });
                one.Children.Add(label);
                both.Children.Add(one);
            }
            column.Children.Add(both);
        }

        /// <summary>Starts a new group of rows, with an optional label above it.</summary>
        void Group(string label)
        {
            if (group != null) column.Children.Add(new Border { Height = label == null ? 18 : 22 });
            if (label != null)
                column.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 0, 0, 8) });
            group = new StackPanel();
            var b = new Border { Child = group, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
            b.SetResourceReference(Border.BackgroundProperty, "Group");
            b.SetResourceReference(Border.BorderBrushProperty, "GroupLine");
            column.Children.Add(b);
        }

        void AddRow(UIElement row, double inset)
        {
            if (group.Children.Count > 0)
            {
                var line = new Border { Height = 1, Margin = new Thickness(inset, 0, 14, 0) };
                line.SetResourceReference(Border.BackgroundProperty, "GroupLine");
                group.Children.Add(line);
            }
            group.Children.Add(row);
        }

        TextBlock Soft(string text, double size)
        {
            var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.36 };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Soft");
            return t;
        }

        TextBlock Row(string title, string help, FrameworkElement control)
        {
            var g = new Grid { MinHeight = 44, Margin = new Thickness(14, 0, 14, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 10, 24, 11) };
            left.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis });
            TextBlock h = null;
            if (!string.IsNullOrEmpty(help))
            {
                h = Soft(help, 12);
                h.Margin = new Thickness(0, 2, 0, 0);
                left.Children.Add(h);
            }
            g.Children.Add(left);
            if (control != null)
            {
                AutomationProperties.SetName(control, title);
                if (!string.IsNullOrEmpty(help)) AutomationProperties.SetHelpText(control, help);
                Grid.SetColumn(control, 1);
                g.Children.Add(control);
            }
            AddRow(g, 14);
            return h;
        }

        void Changed()
        {
            if (S.Unread) return;
            app.Apply();
            foreach (var p in previews) p.Update(S, sample);
        }

        CheckBox Toggle(Func<bool> get, Action<bool> set)
        {
            var b = new CheckBox { IsChecked = get() };
            RoutedEventHandler h = delegate { bool v = b.IsChecked == true; if (v != get()) { set(v); Changed(); } };
            b.Checked += h; b.Unchecked += h;
            return b;
        }

        CheckBox Switch(string key, Func<bool> get, Action<bool> set)
        {
            var b = Toggle(get, set);
            Row(Lang.T(key), Lang.T(key + ".help"), b);
            return b;
        }

        void Choice(string key, string[] options, Func<int> get, Action<int> set)
        {
            var c = new ComboBox { ItemsSource = options, SelectedIndex = get() };
            c.SelectionChanged += delegate { if (c.SelectedIndex >= 0 && c.SelectedIndex != get()) { set(c.SelectedIndex); Changed(); } };
            Row(Lang.T(key), Lang.T(key + ".help"), c);
        }

        static string[] Options(string prefix, params string[] values) { return values.Select(v => Lang.T(prefix + "." + v)).ToArray(); }

        void Names(string key, List<string> current, Action<List<string>> set)
        {
            string last = string.Join(", ", current);
            var box = new TextBox { Text = last, Tag = last, Width = 240 };
            var hint = Soft(Lang.T(key + ".empty"), 13.5);
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
            hint.Margin = new Thickness(10, 0, 0, 1); hint.VerticalAlignment = VerticalAlignment.Center; hint.IsHitTestVisible = false;
            var g = new Grid { VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(box); g.Children.Add(hint);
            Action show = () => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            show();
            Action commit = () => { if (box.Text == last) return; box.Tag = last = box.Text; set(Settings.SplitNames(last)); Changed(); };
            box.TextChanged += delegate { show(); };
            box.LostKeyboardFocus += delegate { commit(); };
            box.KeyDown += (s, e) => { if (e.Key == Key.Enter) commit(); else if (e.Key == Key.Escape) { box.Text = last; e.Handled = true; } };
            commits.Add(commit);
            AutomationProperties.SetName(box, Lang.T(key));
            Row(Lang.T(key), Lang.T(key + ".help"), g);
        }

        /// <param name="run">returns a new button text, or null to keep it</param>
        TextBlock Act(string key, string button, Func<string> run)
        {
            var b = new Button { Content = button };
            b.Click += delegate { string t = run(); if (t != null) b.Content = t; };
            return Row(Lang.T(key), Lang.T(key + ".help"), b);
        }

        // ------------------------------------------------------------------ pages

        void AppsPage()
        {
            Heading(Lang.T("page.apps"), null, false, false);
            foreach (var kind in new[] { AppKind.Chat, AppKind.Browser, AppKind.Other })
            {
                var apps = Sorted(S.Apps.Values.Where(a => AppCatalog.KindOf(a.Id) == kind), a => a).ToList();
                if (apps.Count == 0) continue;
                Group(Lang.T("apps." + kind.ToString().ToLowerInvariant()));
                foreach (var a in apps) AppRow(a);
            }
            if (group == null) column.Children.Add(Soft(Lang.T("apps.none"), 13.5));
        }

        /// <summary>Apps that are on come first, then WhatsApp and Discord, then by name.</summary>
        static IEnumerable<T> Sorted<T>(IEnumerable<T> items, Func<T, AppRule> app)
        {
            return items.OrderBy(i => app(i).On ? 0 : 1).ThenBy(i => AppCatalog.IsWhatsApp(app(i).Id) ? 0 : AppCatalog.IsDiscord(app(i).Id) ? 1 : 2)
                .ThenBy(i => app(i).Name, StringComparer.CurrentCultureIgnoreCase);
        }

        /// <summary>Slides the rows to their new places after a switch was flipped.</summary>
        void SortRows(StackPanel panel)
        {
            var old = panel.Children.OfType<Grid>().ToList();
            var now = Sorted(old, r => (AppRule)r.Tag).ToList();
            if (!panel.IsLoaded || now.SequenceEqual(old)) return;
            var from = old.ToDictionary(r => r, r => r.TranslatePoint(new Point(), panel).Y);
            var lines = panel.Children.OfType<Border>().ToList();
            var focus = Keyboard.FocusedElement as UIElement;
            bool mine = focus != null && panel.IsKeyboardFocusWithin;
            double offset = scroll.VerticalOffset;
            panel.Children.Clear();
            for (int i = 0; i < now.Count; i++)
            {
                if (i > 0) panel.Children.Add(lines[i - 1]);
                panel.Children.Add(now[i]);
            }
            if (mine) focus.Focus();
            foreach (var r in now) r.RenderTransform = null;
            panel.UpdateLayout();
            scroll.ScrollToVerticalOffset(offset);       // stay where the mouse is
            if (!SystemParameters.ClientAreaAnimation) return;
            foreach (var r in now)
            {
                double move = from[r] - r.TranslatePoint(new Point(), panel).Y;
                if (Math.Abs(move) < 1) continue;
                var t = new TranslateTransform();
                r.RenderTransform = t;
                t.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(move, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = new System.Windows.Media.Animation.CubicEase() });
            }
        }

        void AppRow(AppRule a)
        {
            var d = new DockPanel { Height = 48, Margin = new Thickness(14, 0, 14, 0), LastChildFill = false };
            var img = new Image { Source = IconSource(a.Id), Width = 28, Height = 28, Margin = new Thickness(0, 0, 12, 0) };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            if (img.Source != null) d.Children.Add(img);
            else
            {
                var letter = new TextBlock { Text = Avatars.Initials(a.Name), FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var tile = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(7), Margin = img.Margin, Child = letter };
                tile.SetResourceReference(Border.BackgroundProperty, "Button");
                d.Children.Add(tile);
            }
            d.Children.Add(new TextBlock { Text = a.Name, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420, TextTrimming = TextTrimming.CharacterEllipsis });
            var chevron = new Path { Data = Geometry.Parse("M1,1 L6,6 1,11"), StrokeThickness = 1.8, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center };
            chevron.SetResourceReference(Shape.StrokeProperty, "Faint");
            DockPanel.SetDock(chevron, Dock.Right);
            d.Children.Add(chevron);
            var open = new Button { Content = d, Style = (Style)Resources["RowButton"] };
            AutomationProperties.SetName(open, a.Name);
            open.Click += delegate { openApp = a.Id; Open("apps"); FocusOn(null, 0); };

            var panel = group;
            var sw = Toggle(() => a.On, v => { a.On = v; Dispatcher.BeginInvoke(new Action(() => SortRows(panel)), System.Windows.Threading.DispatcherPriority.Background); });
            AutomationProperties.SetName(sw, Lang.T("app.on") + ", " + a.Name);
            sw.HorizontalAlignment = HorizontalAlignment.Right;
            sw.Margin = new Thickness(0, 0, 36, 0);
            var g = new Grid { Tag = a };
            g.Children.Add(open); g.Children.Add(sw);
            AddRow(g, 54);
        }

        void AppPage(AppRule a)
        {
            var kind = AppCatalog.KindOf(a.Id);
            var t = TrayApp.SampleToast();
            t.AppId = a.Id; t.AppName = a.Name;
            if (kind == AppKind.Other) { t.Kind = ToastKind.Other; t.Title = a.Name; }
            Heading(a.Name, IconSource(a.Id), true, false);
            AddPreview(t);

            int from = 0;
            Group(null);
            var on = Toggle(() => a.On, v => { a.On = v; for (int i = from; i < column.Children.Count; i++) Dim(column.Children[i], v); });
            Row(Lang.T("app.on"), kind == AppKind.Browser ? Lang.T("app.browser.help") : "", on);
            from = column.Children.Count;

            if (kind == AppKind.Browser)
            {
                Group(Lang.T("sites"));
                foreach (var site in a.Sites.Keys.OrderBy(h => AppCatalog.IsChatSite(h) ? 0 : 1).ThenBy(h => h).ToList())
                {
                    string h = site;
                    Row(AppCatalog.SiteName(h) ?? h, AppCatalog.SiteName(h) != null ? h : "", Toggle(() => a.Sites[h], v => a.Sites[h] = v));
                }
                if (a.Sites.Count == 0) Row(Lang.T("site.none"), Lang.T("site.none.help"), null);
            }
            bool wa = AppCatalog.IsWhatsApp(a.Id) || a.Sites.ContainsKey("web.whatsapp.com");
            bool dc = AppCatalog.IsDiscord(a.Id) || a.Sites.Keys.Any(h => AppCatalog.SiteName(h) == "Discord");
            if (wa || dc)
            {
                Group(null);
                Switch(wa ? "app.people" : "app.dm", () => a.Direct, v => a.Direct = v);
                Switch(wa ? "app.groups" : "app.servers", () => a.Group, v => a.Group = v);
                if (AppCatalog.IsWhatsApp(a.Id))
                {
                    Switch("app.calls", () => a.Calls, v => a.Calls = v);
                    Switch("app.ring", () => S.HideCallWindow, v => S.HideCallWindow = v);
                }
            }
            Group(null);
            Choice("app.alert", Options("app.alert", "full", "sound", "card"), () => (int)a.Alert, n => a.Alert = (AlertLevel)n);
            // Without the user's own file: only one is kept decoded, and apps taking turns would decode them again every time
            var own = new SoundKind?[] { null, SoundKind.Bell, SoundKind.Drop, SoundKind.Knock };
            Choice("app.sound", new[] { Lang.T("app.sound.default") }.Concat(Options("alert.sound", "bell", "drop", "knock")).ToArray(),
                () => Math.Max(0, Array.IndexOf(own, a.Sound)), n => { a.Sound = own[n]; Dispatcher.BeginInvoke(new Action(() => app.TestSound(a.Id))); });
            Names("app.only", a.Only, v => a.Only = v);
            Names("app.hide", a.Hide, v => a.Hide = v);
            for (int i = from; i < column.Children.Count; i++) Dim(column.Children[i], a.On);
        }

        static void Dim(UIElement e, bool on) { e.IsEnabled = on; e.Opacity = on ? 1 : .45; }

        static readonly int[] Seconds = { 3, 4, 5, 6, 8, 10, 15, 20, 30 };

        static int Nearest(int[] values, int v)
        {
            int best = 0;
            for (int i = 1; i < values.Length; i++) if (Math.Abs(values[i] - v) < Math.Abs(values[best] - v)) best = i;
            return best;
        }

        void CardPage()
        {
            Heading(Lang.T("page.card"), null, false, true);
            AddPreview(TrayApp.SampleToast());
            Group(null);
            var spots = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 8, -3, 8) };
            var names = new[] { "topleft", "top", "topright", "bottomleft", "bottom", "bottomright" };
            for (int i = 0; i < 6; i++)
            {
                int n = i;
                var r = new RadioButton
                {
                    Style = (Style)Resources["Spot"], GroupName = "spot", IsChecked = (int)S.Position == i, ToolTip = Lang.T("card.position." + names[i]),
                    HorizontalContentAlignment = i % 3 == 0 ? HorizontalAlignment.Left : i % 3 == 1 ? HorizontalAlignment.Center : HorizontalAlignment.Right,
                    VerticalContentAlignment = i < 3 ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                };
                AutomationProperties.SetName(r, Lang.T("card.position." + names[i]));
                r.Checked += delegate { S.Position = (CardPosition)n; Changed(); };
                spots.Children.Add(r);
            }
            Row(Lang.T("card.position"), Lang.T("card.position.help"), spots);
            if (System.Windows.Forms.SystemInformation.MonitorCount > 1 || S.Screen != CardScreen.Active)
                Choice("card.screen", Options("card.screen", "active", "main"), () => (int)S.Screen, n => S.Screen = (CardScreen)n);
            Choice("card.size", Options("card.size", "small", "normal", "large"), () => S.Size, n => S.Size = n);
            Choice("card.style", Options("card.style", "glass", "solid"), () => (int)S.Style, n => S.Style = (CardStyle)n);
            Group(null);
            Choice("card.content", Options("card.content", "app", "sender", "message"), () => (int)S.Content, n => S.Content = (CardContent)n);
            Choice("card.seconds", Seconds.Select(x => Lang.T("seconds", x)).ToArray(), () => Nearest(Seconds, S.Seconds), n => S.Seconds = Seconds[n]);
            Switch("card.click", () => S.ClickOpens, v => S.ClickOpens = v);
            Switch("card.badge", () => S.Badge, v => S.Badge = v);
        }

        void AlertPage()
        {
            Heading(Lang.T("page.alert"), null, false, true);
            AddPreview(TrayApp.SampleToast());
            Group(null);
            Choice("alert.edge", Options("alert.edge", "off", "light", "medium", "strong"), () => S.Edge, n => S.Edge = n);
            Group(null);
            Choice("alert.sound", Options("alert.sound", "off", "bell", "drop", "knock", "custom"), () => (int)S.Sound, n =>
            {
                S.Sound = (SoundKind)n;
                app.TestSound("");
                Reopen();       // rows below depend on it
            });
            if (S.Sound == SoundKind.Custom)
                fileHelp = Act("alert.file", S.SoundFile.Length > 0 ? System.IO.Path.GetFileName(S.SoundFile) : Lang.T("choose"), () =>
                {
                    var d = new Microsoft.Win32.OpenFileDialog { Filter = Lang.T("alert.file.types") + "|" + string.Join(";", Chime.FileTypes.Select(x => "*." + x)) + "|" + Lang.T("alert.file.all") + "|*.*" };
                    if (d.ShowDialog(this) != true) return null;
                    S.SoundFile = d.FileName;
                    fileHelp.Text = Lang.T("alert.file.help");
                    Changed();
                    app.TestSound("");
                    return System.IO.Path.GetFileName(d.FileName);
                });
            if (S.Sound != SoundKind.Off || S.Apps.Values.Any(a => a.Sound.HasValue))       // an app's own sound uses this volume too
            {
                var v = new Slider { Minimum = 0, Maximum = 100, SmallChange = 5, LargeChange = 10, IsMoveToPointEnabled = true, TickFrequency = 5, IsSnapToTickEnabled = true, Width = 200, Value = S.Volume };
                v.ValueChanged += delegate { S.Volume = (int)v.Value; Changed(); };
                v.PreviewMouseLeftButtonUp += delegate { Dispatcher.BeginInvoke(new Action(() => app.TestSound(""))); };
                v.KeyUp += (s, e) => { if (e.Key >= Key.PageUp && e.Key <= Key.Down) app.TestSound(""); };     // page, home, end and arrow keys
                Row(Lang.T("alert.volume"), "", v);
            }
            Group(null);
            Names("alert.vip", S.Vip, v => S.Vip = v);
        }

        void GamePage()
        {
            Heading(Lang.T("page.game"), null, false, false);
            SidePreviews();
            Group(null);
            Choice("game.when", Options("game.when", "always", "fullscreen"), () => S.OnlyInGame ? 1 : 0, n => S.OnlyInGame = n == 1);
            Switch("game.hide", () => S.HideFromCapture, v => S.HideFromCapture = v);
            Group(null);
            Act("game.windows", Lang.T("open"), () => { TrayApp.Open("ms-settings:notifications"); return null; });
        }

        void IslandSettingsPage()
        {
            Heading(Lang.T("page.island"), null, false, false);
            Group(null);
            Choice("island.mode", Options("island.mode", "off", "notch", "compact", "title"), () => (int)S.Island, n => S.Island = (IslandMode)n);
            Choice("island.clock", Options("island.clock", "off", "time", "date"), () => (int)S.IslandClock, n => S.IslandClock = (IslandClock)n);
            Choice("island.game", Options("island.game", "hide", "show", "playing"), () => (int)S.IslandGame, n => S.IslandGame = (IslandInGame)n);
            Switch("island.hover", () => S.IslandHover, v => S.IslandHover = v);
            Group(Lang.T("popup.group"));
            Switch("popup.sound", () => S.IslandSound, v => S.IslandSound = v);
            Switch("popup.mic", () => S.IslandMic, v => S.IslandMic = v);
            Switch("popup.locks", () => S.IslandLocks, v => S.IslandLocks = v);
            if (StatusWatch.HasBattery())       // a desktop PC has neither
            {
                Switch("popup.battery", () => S.IslandBattery, v => S.IslandBattery = v);
                Switch("popup.brightness", () => S.IslandBrightness, v => S.IslandBrightness = v);
            }
            Group(Lang.T("island.pages"));
            foreach (var info in IslandPanels.All)
            {
                var p = info;
                if (p.Key != "clipboard") { Switch(p.NameKey, () => S.PageOn(p), v => S.SetPage(p.Key, v)); continue; }
                Switch(p.NameKey, () => S.PageOn(p), v => { S.TurnClipboardPage(v); LookLater(); });
                Switch("island.clipboard.keep", () => S.ClipboardKeep, v => { S.TurnClipboardKeep(v); LookLater(); });
                StoredLine();
            }

            Group(Lang.T("island.setup"));
            var steps = new StackPanel { Margin = new Thickness(14, 12, 14, 6) };
            for (int i = 1; i <= 4; i++)
            {
                var t = Soft(i + ". " + Lang.T("island.step" + i), 12.5);
                t.Margin = new Thickness(0, 0, 0, 6);
                steps.Children.Add(t);
            }
            AddRow(steps, 14);
            Act("island.portal", Lang.T("open"), () => { TrayApp.Open("https://discord.com/developers/applications"); return null; });

            string last = S.DiscordId;
            var box = new TextBox { Text = last, Tag = last, Width = 240, MaxLength = 22, VerticalAlignment = VerticalAlignment.Center };
            Action commit = () => { string v = box.Text.Trim(); if (v == last) return; box.Tag = last = v; S.DiscordId = v; Changed(); };
            box.LostKeyboardFocus += delegate { commit(); };
            box.KeyDown += (s, e) => { if (e.Key == Key.Enter) commit(); else if (e.Key == Key.Escape) { box.Text = last; e.Handled = true; } };
            commits.Add(commit);
            AutomationProperties.SetName(box, Lang.T("island.id"));
            Row(Lang.T("island.id"), Lang.T("island.id.help"), box);

            var secret = new PasswordBox { Width = 240, MaxLength = 200, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(secret, Lang.T("island.secret"));
            secretHelp = Row(Lang.T("island.secret"), Lang.T(app.DiscordSecret ? "island.secret.saved" : "island.secret.help"), secret);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            var connect = new Button { Content = Lang.T("island.connect"), Margin = new Thickness(0, 0, 8, 0), IsEnabled = S.Internet };
            var disconnect = new Button { Content = Lang.T("island.disconnect") };
            connect.Click += delegate { Commit(); app.DiscordConnect(secret.Password); secret.Clear(); };
            disconnect.Click += delegate { app.DiscordDisconnect(); };
            buttons.Children.Add(connect); buttons.Children.Add(disconnect);
            linkHelp = Row(Lang.T("island.link"), DiscordText(), buttons);
        }

        void DockSettingsPage()
        {
            Heading(Lang.T("page.dock"), null, false, false);
            Group(null);
            Switch("dock.on", () => S.Dock, v => S.Dock = v);
            Choice("dock.mode", Options("dock.mode", "auto", "always"), () => (int)S.DockMode, n => S.DockMode = (DockMode)n);
            Choice("dock.size", Options("dock.size", "small", "medium", "large"), () => S.DockSize, n => S.DockSize = n);
            Group(null);
            Row(Lang.T("dock.pins"), Lang.T("dock.pins.help"), null);
            Row(Lang.T("dock.taskbar"), Lang.T("dock.taskbar.help"), null);
        }

        TextBlock linkHelp, secretHelp;

        string DiscordText() { return Lang.T("island.state." + (!S.Internet && app.Discord == DiscordStatus.SignIn ? "offline" : app.Discord.ToString().ToLowerInvariant())); }

        void OnDiscordChanged()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (linkHelp != null) linkHelp.Text = DiscordText();
                if (secretHelp != null) secretHelp.Text = Lang.T(app.DiscordSecret ? "island.secret.saved" : "island.secret.help");
            }));
        }

        void GeneralPage()
        {
            Heading(Lang.T("page.general"), null, false, false);
            Group(null);
            var langs = Lang.Available;
            var codes = new[] { "auto" }.Concat(langs.Select(l => l.Key)).ToList();
            Choice("general.language", new[] { Lang.T("general.language.auto") }.Concat(langs.Select(l => l.Value)).ToArray(),
                () => Math.Max(0, codes.IndexOf(S.Language)), n => { S.Language = codes[n]; Lang.Use(S.Language); Rebuild(); });
            var themes = new[] { "auto", "light", "dark" };
            Choice("general.theme", Options("general.theme", themes), () => Math.Max(0, Array.IndexOf(themes, S.Theme)), n => { S.Theme = themes[n]; Rebuild(); });
            Group(null);
            Switch("general.internet", () => S.Internet, v => { S.Internet = v; S.InternetDamaged = false; });
            if (!S.Internet && S.InternetDamaged)
            {
                var why = Soft(Lang.T("general.internet.damaged"), 12);
                why.Margin = new Thickness(14, 0, 14, 11);
                group.Children.Add(why);
            }
            Group(null);
            Switch("general.autostart", () => Settings.Autostart, v => Settings.Autostart = v);
            pauseBox = Switch("general.pause", () => app.Paused, v => { if (v != app.Paused) app.TogglePause(); });
            Switch("general.quiet", () => S.Quiet, v => { S.Quiet = v; Reopen(); });
            if (S.Quiet)
            {
                var hours = new StackPanel { Orientation = Orientation.Horizontal };
                hours.Children.Add(Clock(() => S.QuietFrom, v => S.QuietFrom = v));
                hours.Children.Add(new TextBlock { Text = "–", Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
                hours.Children.Add(Clock(() => S.QuietTo, v => S.QuietTo = v));
                Row(Lang.T("general.quiet.hours"), "", hours);
            }
            Group(null);
            Act("general.permission", Lang.T(app.State == WatcherState.NoPermission ? "permission.missing" : "open"), () => { TrayApp.OpenPermission(); return null; });
            Act("general.log", Lang.T("open"), () => { TrayApp.Open(Log.FilePath); return null; });
            bool asked = false;
            Act("general.reset", Lang.T("general.reset.do"), () =>
            {
                if (!asked) { asked = true; return Lang.T("general.reset.sure"); }
                app.ResetSettings();
                Rebuild();
                return null;
            });
            UpdateRows();
        }

        TextBlock updateHelp;
        Button lookButton, installButton, skipButton;
        StackPanel offer;

        /// <summary>Last on the page: a row that comes with an answer from the internet then moves nothing under the mouse.</summary>
        void UpdateRows()
        {
            Group(null);
            Choice("general.updates", Options("general.updates", "tell", "install", "off"), () => (int)S.Updates, n => S.Updates = (UpdateMode)n);
            lookButton = UpdateButton("look");
            updateHelp = Row(Lang.T("about.version", TrayApp.Version), app.Updates.Say(), lookButton);
            AutomationProperties.SetName(lookButton, Lang.T("upd.look"));
            offer = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 14, 12) };
            installButton = UpdateButton("install");
            skipButton = UpdateButton("skip");
            foreach (var b in new[] { installButton, UpdateButton("page"), skipButton }) { b.Margin = new Thickness(0, 0, 8, 0); offer.Children.Add(b); }
            group.Children.Add(offer);
            ShowUpdates();
        }

        Button UpdateButton(string what)
        {
            var b = new Button { Content = Lang.T("upd." + what) };
            b.Click += delegate { app.DoUpdate(what); };
            return b;
        }

        void ShowUpdates()
        {
            if (updateHelp == null) return;
            var v = app.Updates;
            updateHelp.Text = v.Say();
            AutomationProperties.SetHelpText(lookButton, updateHelp.Text);
            lookButton.IsEnabled = !v.Working && v.Step != UpdateStep.Ready;
            skipButton.IsEnabled = !v.Working;
            offer.Visibility = v.Offer ? Visibility.Visible : Visibility.Collapsed;
            installButton.Visibility = v.CanInstall ? Visibility.Visible : Visibility.Collapsed;
            installButton.IsEnabled = !v.Working;
        }

        void OnUpdates() { Dispatcher.BeginInvoke(new Action(ShowUpdates)); }

        /// <summary>Beside the clipboard switches: something is stored that they do not ask for.</summary>
        void StoredLine()
        {
            var key = ClipService.Line(S, StoredIn);
            if (key == null || Settings.Load(System.IO.Path.Combine(StoredIn, "settings.ini"), true).Unread) return;
            var box = new StackPanel { Margin = new Thickness(14, 10, 14, 10) };
            box.Children.Add(Soft(Lang.T(key), 12.5));
            if (S.KeepStored)
            {
                var delete = new Button { Content = Lang.T("island.clipboard.delete"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
                delete.Click += delegate { S.KeepStored = false; Changed(); LookLater(); };
                box.Children.Add(delete);
            }
            AddRow(box, 14);
        }

        /// <summary>The tray erases or reads in its own time: once it has had it, the line is looked at again.</summary>
        void LookLater()
        {
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            t.Tick += delegate { t.Stop(); Rebuild(); };
            t.Start();
        }

        void Rebuild() { Dispatcher.BeginInvoke(new Action(() => KeepFocus(Build))); }

        /// <summary>A list of times, every half hour.</summary>
        ComboBox Clock(Func<int> get, Action<int> set)
        {
            var times = Enumerable.Range(0, 48).Select(i => i * 30).ToArray();
            var c = new ComboBox { ItemsSource = times.Select(m => DateTime.Today.AddMinutes(m).ToShortTimeString()).ToArray(), SelectedIndex = Nearest(times, get()), MaxDropDownHeight = 300 };
            c.SelectionChanged += delegate { if (c.SelectedIndex >= 0 && times[c.SelectedIndex] != get()) { set(times[c.SelectedIndex]); Changed(); } };
            AutomationProperties.SetName(c, Lang.T("general.quiet.hours"));
            return c;
        }

        void AboutPage()
        {
            var head = new StackPanel { Margin = new Thickness(0, 14, 0, 24) };
            BitmapSource icon;
            using (var b = Mark.Draw(192, true, false)) icon = ToSource(b);
            head.Children.Add(new Image { Source = icon, Width = 84, Height = 84 });
            head.Children.Add(new TextBlock { Text = "Better Notifications", FontSize = 24, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 2) });
            var v = Soft(Lang.T("about.version", TrayApp.Version), 13.5);
            v.HorizontalAlignment = HorizontalAlignment.Center;
            head.Children.Add(v);
            column.Children.Add(head);
            Group(null);
            Act("about.source", "GitHub", () => { TrayApp.Open(TrayApp.Url); return null; });
            Act("about.translate", Lang.T("open"), () => { TrayApp.Open(TrayApp.Url + "/blob/main/CONTRIBUTING.md"); return null; });
            Act("about.license", "MIT", () => { TrayApp.Open(TrayApp.Url + "/blob/main/LICENSE"); return null; });
            var p = Soft(Lang.T("about.privacy"), 12);
            p.Margin = new Thickness(12, 12, 12, 0);
            column.Children.Add(p);
        }

        // ------------------------------------------------------------------ keyboard

        void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            var focus = Keyboard.FocusedElement;
            if (focus is ComboBoxItem || (focus is ComboBox && ((ComboBox)focus).IsDropDownOpen)) return;   // closes its own menu
            var box = focus as TextBox;
            if (box != null && box.Text != (string)box.Tag) return;     // first takes back what was typed
            if (openApp != null) GoBack(); else Close();
            e.Handled = true;
        }
    }
}
