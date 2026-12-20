using System;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BetterNotifications.Ui
{
    static class Look
    {
        public static readonly Brush Back = B(0x1F, 0x32, 0x3A), Rail = B(0x18, 0x28, 0x2F), Line = B(0x34, 0x4B, 0x55), Hover = B(0x29, 0x3F, 0x48),
            Text = B(0xE6, 0xEC, 0xEA), Soft = B(0xA3, 0xB6, 0xBA), Arrow = B(0x6C, 0x84, 0x8C), Amber = B(0xFF, 0xC4, 0x4D), Ink = B(0x16, 0x24, 0x2A), InkSoft = B(0x4A, 0x46, 0x2E);
        public static readonly FontFamily Font = new FontFamily("Bahnschrift, Segoe UI");

        public static SolidColorBrush B(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        public static TextBlock Label(string s, double size, Brush c)
        {
            return new TextBlock { Text = s, FontSize = size, Foreground = c, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        }

        const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";

        /// <summary>The few standard controls we use, restyled to match.</summary>
        public static ResourceDictionary Styles()
        {
            return (ResourceDictionary)XamlReader.Parse("<ResourceDictionary " + Ns + @">
<Style TargetType='ScrollBar'>
  <Setter Property='Width' Value='10'/><Setter Property='MinWidth' Value='10'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>
    <Track x:Name='PART_Track' IsDirectionReversed='True'>
      <Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'>
        <Border Background='#4A636D' CornerRadius='2' Margin='3,0'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
    </Track></ControlTemplate></Setter.Value></Setter>
</Style>
<Style TargetType='Button'>
  <Setter Property='Foreground' Value='#E6ECEA'/><Setter Property='FontSize' Value='15'/><Setter Property='Cursor' Value='Hand'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
    <Border x:Name='b' Background='#344B55' CornerRadius='3' Padding='16,9'>
      <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='#41606C'/></Trigger>
      <Trigger Property='IsPressed' Value='True'><Setter TargetName='b' Property='Background' Value='#2C4049'/></Trigger>
      <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='b' Property='Background' Value='#FFC44D'/><Setter Property='Foreground' Value='#16242A'/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>
<Style TargetType='TextBox'>
  <Setter Property='Foreground' Value='#E6ECEA'/><Setter Property='CaretBrush' Value='#E6ECEA'/><Setter Property='SelectionBrush' Value='#FFC44D'/><Setter Property='FontSize' Value='15'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='TextBox'>
    <Border x:Name='b' Background='#18282F' BorderBrush='#344B55' BorderThickness='1' CornerRadius='2' Padding='8,4'>
      <ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='Center'/></Border>
  </ControlTemplate></Setter.Value></Setter>
</Style></ResourceDictionary>");
        }
    }

    /// <summary>One line of the menu. The selected line is filled with amber, like an options screen in a game.</summary>
    abstract class Row : Border
    {
        public readonly string Key, Title, Help;
        protected readonly TextBlock TitleText;
        protected readonly Grid Body = new Grid();
        protected readonly StackPanel LeftSide = new StackPanel { Orientation = Orientation.Horizontal };
        public event Action<Row> Picked;
        bool selected;

        protected Row(string key, string title, string help, int indent)
        {
            Key = key; Title = title; Help = help;
            Focusable = true;
            FocusVisualStyle = null;
            MinHeight = 42;
            Background = Brushes.Transparent;
            CornerRadius = new CornerRadius(2);
            Padding = new Thickness(16 + indent * 38, 0, 10, 0);
            TitleText = Look.Label(title, 16.5, Look.Text);
            LeftSide.Children.Add(TitleText);
            Body.ColumnDefinitions.Add(new ColumnDefinition());
            Body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Body.Children.Add(LeftSide);
            Child = Body;
            MouseEnter += delegate { if (!selected) Background = Look.Hover; };
            MouseLeave += delegate { if (!selected) Background = Brushes.Transparent; };
            MouseLeftButtonDown += (s, e) => { Focus(); };
            GotKeyboardFocus += delegate { if (Picked != null) Picked(this); };
        }

        public bool Selected
        {
            get { return selected; }
            set
            {
                selected = value;
                Background = value ? Look.Amber : Brushes.Transparent;
                TitleText.Foreground = value ? Look.Ink : Look.Text;
                Paint(value);
            }
        }

        protected virtual void Paint(bool sel) { }
        public virtual void Step(int dir) { }
        public virtual void Enter() { }
        public virtual void Refresh() { }
        public virtual string ValueText { get { return ""; } }

        protected override AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }

        /// <summary>Screen readers hear "name, value" and can activate the row.</summary>
        class Peer : FrameworkElementAutomationPeer, IInvokeProvider
        {
            public Peer(Row r) : base(r) { }
            protected override string GetNameCore() { var r = (Row)Owner; return r.ValueText.Length > 0 ? r.Title + ", " + r.ValueText : r.Title; }
            protected override string GetHelpTextCore() { return ((Row)Owner).Help; }
            protected override AutomationControlType GetAutomationControlTypeCore() { return AutomationControlType.ListItem; }
            protected override string GetClassNameCore() { return "Row"; }
            public override object GetPattern(PatternInterface p) { return p == PatternInterface.Invoke ? this : base.GetPattern(p); }
            public void Invoke() { var r = (Row)Owner; r.Dispatcher.BeginInvoke(new Action(r.Enter)); }
        }

        protected void Announce()
        {
            var p = UIElementAutomationPeer.FromElement(this);
            if (p != null) p.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    /// <summary>A setting with a fixed list of values: ‹ value ›. Arrow keys or a click change it.</summary>
    class ChoiceRow : Row
    {
        readonly string[] options;
        readonly Func<int> get;
        readonly Action<int> set;
        readonly TextBlock value = Look.Label("", 16.5, Look.Text), prev = Arrow("‹"), next = Arrow("›");
        readonly bool isSwitch;

        public ChoiceRow(string key, string title, string help, int indent, string[] options, Func<int> get, Action<int> set) : base(key, title, help, indent)
        {
            this.options = options; this.get = get; this.set = set;
            isSwitch = options.Length == 2 && options[0] == Lang.T("off");
            value.TextAlignment = TextAlignment.Center;
            value.Width = 168;
            var p = new StackPanel { Orientation = Orientation.Horizontal, Cursor = Cursors.Hand, Background = Brushes.Transparent };
            p.Children.Add(prev); p.Children.Add(value); p.Children.Add(next);
            prev.MouseLeftButtonUp += (s, e) => { Step(-1); e.Handled = true; };
            p.MouseLeftButtonUp += delegate { Step(1); };
            Grid.SetColumn(p, 1);
            Body.Children.Add(p);
            Refresh();
            Paint(false);
        }

        static TextBlock Arrow(string s)
        {
            return new TextBlock { Text = s, FontSize = 24, Width = 30, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -5, 0, 0), Background = Brushes.Transparent };
        }

        public override string ValueText { get { return value.Text; } }

        public override void Step(int dir)
        {
            int n = (get() + dir + options.Length) % options.Length;
            set(n);
            Refresh();
            Announce();
        }
        public override void Enter() { Step(1); }

        public override void Refresh()
        {
            int i = Math.Max(0, Math.Min(options.Length - 1, get()));
            value.Text = options[i];
            Paint(Selected);
        }

        protected override void Paint(bool sel)
        {
            bool off = isSwitch && get() == 0;
            value.Foreground = sel ? Look.Ink : off ? Look.Soft : Look.Text;
            prev.Foreground = next.Foreground = sel ? Look.Ink : Look.Arrow;
        }
    }

    /// <summary>An app: on/off like any other row, and it opens to show the details below it.</summary>
    class AppRow : ChoiceRow
    {
        readonly TextBlock chevron = Look.Label("", 13, Look.Soft);
        readonly Action toggle;
        public AppRow(string key, string title, string help, BitmapSource icon, bool open, Func<int> get, Action<int> set, Action toggle)
            : base(key, title, help, 0, new[] { Lang.T("off"), Lang.T("on") }, get, set)
        {
            this.toggle = toggle;
            var img = new Image { Source = icon, Width = 24, Height = 24, Margin = new Thickness(0, 0, 12, 0) };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            LeftSide.Children.Insert(0, img);
            chevron.Text = open ? "▾" : "▸";
            chevron.FontFamily = new FontFamily("Segoe UI Symbol");
            chevron.Width = 22;
            LeftSide.Children.Insert(0, chevron);
            LeftSide.Background = Brushes.Transparent;
            LeftSide.Cursor = Cursors.Hand;
            LeftSide.MouseLeftButtonUp += delegate { toggle(); };
        }
        public override void Enter() { toggle(); }
        protected override void Paint(bool sel) { base.Paint(sel); if (chevron != null) chevron.Foreground = sel ? Look.Ink : Look.Soft; }
    }

    /// <summary>A free text setting, such as a list of names.</summary>
    class TextRow : Row
    {
        readonly TextBox box;
        readonly Action<string> set;
        string last;
        public TextRow(string key, string title, string help, int indent, string placeholder, string text, Action<string> set) : base(key, title, help, indent)
        {
            this.set = set;
            last = text;
            box = new TextBox { Text = text, Width = 228, Height = 32, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(box, title);
            var hint = Look.Label(placeholder, 15, Look.Soft);
            hint.Margin = new Thickness(12, 0, 8, 0);
            hint.IsHitTestVisible = false;
            hint.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var g = new Grid { Width = 228 };
            g.Children.Add(box); g.Children.Add(hint);
            Grid.SetColumn(g, 1);
            Body.Children.Add(g);
            box.TextChanged += delegate { hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; };
            box.LostKeyboardFocus += delegate { Commit(); };
        }
        public override string ValueText { get { return box.Text; } }
        public override void Enter() { if (box.IsKeyboardFocused) { Commit(); Focus(); } else { box.Focus(); box.SelectAll(); } }
        public void Commit() { if (box.Text == last) return; last = box.Text; set(last); }
    }

    /// <summary>A row that does something: open a page, pick a file.</summary>
    class ActionRow : Row
    {
        readonly TextBlock value;
        readonly Func<ActionRow, string> run;
        /// <param name="run">returns the new text for the right side, or null to leave it</param>
        public ActionRow(string key, string title, string help, int indent, string text, Func<ActionRow, string> run) : base(key, title, help, indent)
        {
            this.run = run;
            value = Look.Label(text, 15.5, Look.Soft);
            value.MaxWidth = 260;
            value.Margin = new Thickness(0, 0, 12, 0);
            Grid.SetColumn(value, 1);
            Body.Children.Add(value);
            if (run != null) { Cursor = Cursors.Hand; MouseLeftButtonUp += delegate { Enter(); }; }
        }
        public override string ValueText { get { return value.Text; } }
        public override void Enter() { if (run == null) return; string s = run(this); if (s != null) value.Text = s; }
        protected override void Paint(bool sel) { if (value != null) value.Foreground = sel ? Look.InkSoft : Look.Soft; }
    }
}
