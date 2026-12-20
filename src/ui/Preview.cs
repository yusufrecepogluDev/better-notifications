using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace BetterNotifications.Ui
{
    /// <summary>A small monitor with a game on it, showing where and how the card will appear.</summary>
    class Preview : Border
    {
        const double W = 308, H = 173;
        readonly Canvas c = new Canvas { Width = W, Height = H, ClipToBounds = true };

        public Preview()
        {
            Child = c;
            BorderBrush = Look.Ink;
            BorderThickness = new Thickness(4);
            Width = W + 8;
            HorizontalAlignment = HorizontalAlignment.Left;
            System.Windows.Automation.AutomationProperties.SetName(this, Lang.T("preview"));
        }

        public void Update(Settings s)
        {
            c.Children.Clear();
            Scene();
            if (s.Edge > 0) Edges(s.Edge);
            if (s.Badge) Badge(s);
            Card(s);
        }

        void Poly(string path, byte r, byte g, byte b)
        {
            c.Children.Add(new Path { Data = Geometry.Parse(path), Fill = Look.B(r, g, b) });
        }

        void Box(double x, double y, double w, double h, Brush b, double radius)
        {
            var r = new Rectangle { Width = w, Height = h, Fill = b, RadiusX = radius, RadiusY = radius };
            Canvas.SetLeft(r, x); Canvas.SetTop(r, y);
            c.Children.Add(r);
        }

        void Scene()
        {
            Box(0, 0, W, H, Look.B(0x8F, 0xA7, 0xA6), 0);
            Poly("M0,74 L40,52 72,70 118,34 160,66 206,44 252,72 308,48 V173 H0 Z", 0x6E, 0x8B, 0x8C);
            Poly("M0,98 L54,78 110,96 170,80 238,98 308,82 V173 H0 Z", 0x4E, 0x6C, 0x6D);
            Poly("M0,128 C60,112 120,118 170,124 S270,116 308,122 V173 H0 Z", 0x35, 0x50, 0x50);
            Poly("M214,122 V92 h8 v-8 h14 v8 h8 V122 Z", 0x2B, 0x42, 0x44);
            Poly("M62,126 l7,-34 7,34 Z M78,127 l5,-24 5,24 Z", 0x2B, 0x42, 0x44);
            // crosshair, health, map
            var white = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255));
            Box(W / 2 - 7, H / 2 - .5, 5, 1, white, 0); Box(W / 2 + 2, H / 2 - .5, 5, 1, white, 0);
            Box(W / 2 - .5, H / 2 - 7, 1, 5, white, 0); Box(W / 2 - .5, H / 2 + 2, 1, 5, white, 0);
            Box(10, H - 13, 52, 4, new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), 0); Box(10, H - 13, 37, 4, white, 0);
        }

        void Edges(int strength)
        {
            byte a = (byte)(70 + strength * 45);
            double w = 30 + strength * 5;
            for (int i = 0; i < 2; i++)
            {
                var b = new LinearGradientBrush(Color.FromArgb(i == 0 ? a : (byte)0, 0x5C, 0xE0, 0xD2), Color.FromArgb(i == 0 ? (byte)0 : a, 0x5C, 0xE0, 0xD2), 0);
                Box(i == 0 ? 0 : W - w, 0, w, H, b, 0);
            }
        }

        static TextBlock Text(string s, double size, Brush b, FontWeight w, double max)
        {
            return new TextBlock { Text = s, FontFamily = new FontFamily("Segoe UI"), FontSize = size, Foreground = b, FontWeight = w, MaxWidth = max, TextTrimming = TextTrimming.CharacterEllipsis };
        }

        static UIElement Face(double d)
        {
            var g = new Grid { Width = d, Height = d };
            g.Children.Add(new Ellipse { Fill = Look.B(0x3F, 0x7C, 0x85) });
            var t = Text(Avatars.Initials(Lang.T("sample.name")), d * .42, Brushes.White, FontWeights.SemiBold, d);
            t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(t);
            return g;
        }

        void Card(Settings s)
        {
            string head, line;
            OverlayForm.CardText(TrayApp.SampleToast(), s.Content, true, out head, out line);
            double k = s.Size <= 0 ? .85 : s.Size == 1 ? 1 : 1.25;
            var texts = new StackPanel { Margin = new Thickness(7, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(Text(head, 9.5, Brushes.White, FontWeights.SemiBold, 120));
            texts.Children.Add(Text(line, 8, new SolidColorBrush(Color.FromArgb(225, 255, 255, 255)), FontWeights.Normal, 120));
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Face(22)); row.Children.Add(texts);
            var card = new Border
            {
                Child = row, Padding = new Thickness(6), CornerRadius = new CornerRadius(7), MinWidth = 118,
                Background = s.Style == CardStyle.Glass ? new SolidColorBrush(Color.FromArgb(170, 0x1B, 0x2A, 0x31)) : Look.B(0x1B, 0x2A, 0x31),
                BorderBrush = new SolidColorBrush(Color.FromArgb(s.Style == CardStyle.Glass ? (byte)90 : (byte)40, 255, 255, 255)), BorderThickness = new Thickness(.6),
                LayoutTransform = new ScaleTransform(k, k),
            };
            card.Measure(new Size(W, H));
            double w = card.DesiredSize.Width, h = card.DesiredSize.Height;
            int side = (int)s.Position % 3;
            Canvas.SetLeft(card, side == 0 ? 9 : side == 1 ? (W - w) / 2 : W - w - 9);
            Canvas.SetTop(card, s.Position <= CardPosition.TopRight ? 9 : H - h - 19);
            c.Children.Add(card);
        }

        void Badge(Settings s)
        {
            if (s.Position == CardPosition.TopRight) return;   // the badge replaces the card there
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            p.Children.Add(Face(11));
            p.Children.Add(new Border { Background = Look.Amber, CornerRadius = new CornerRadius(5), Margin = new Thickness(4, 0, 1, 0), Padding = new Thickness(4, 0, 4, 1), Child = Text("2", 7.5, Look.Ink, FontWeights.SemiBold, 20) });
            var b = new Border { Child = p, Background = Look.B(0x1B, 0x2A, 0x31), CornerRadius = new CornerRadius(8), Padding = new Thickness(2) };
            Canvas.SetRight(b, 8); Canvas.SetTop(b, 8);
            c.Children.Add(b);
        }
    }
}
