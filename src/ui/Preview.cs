using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace BetterNotifications.Ui
{
    /// <summary>A game scene with the card on it, showing where and how it will appear.</summary>
    class Preview : Border
    {
        public const double W = 640, MinH = 232;
        double H = MinH;
        public double SceneHeight { get { return H; } }
        readonly Canvas c = new Canvas { Width = W };
        Settings settings;
        Toast toast;
        readonly bool viewer;
        static BitmapImage scene;

        /// <param name="viewer">show what people watching the stream see</param>
        public Preview(bool viewer)
        {
            this.viewer = viewer;
            Width = W;
            FlowDirection = FlowDirection.LeftToRight;      // a picture of the screen, never mirrored
            CornerRadius = new CornerRadius(12);
            Child = c;
            System.Windows.Automation.AutomationProperties.SetName(this, Lang.T("preview"));
        }

        public static BitmapImage Scene
        {
            get
            {
                if (scene == null)
                {
                    scene = new BitmapImage();
                    scene.BeginInit();
                    scene.CacheOption = BitmapCacheOption.OnLoad;
                    scene.StreamSource = typeof(Preview).Assembly.GetManifestResourceStream("scene.jpg");
                    scene.EndInit();
                    scene.Freeze();
                }
                return scene;
            }
        }

        /// <summary>Taller on big windows; the width is always W and gets scaled.</summary>
        public void Resize(double height)
        {
            if (height == H) return;
            H = height;
            if (settings != null) Update(settings, toast);
        }

        public void Update(Settings s, Toast t)
        {
            settings = s; toast = t;
            Height = c.Height = H;
            Clip = new RectangleGeometry(new Rect(0, 0, W, H), 12, 12);
            c.Children.Clear();
            c.Children.Add(Picture());
            if (viewer && s.HideFromCapture) return;
            if (s.Edge > 0 && !viewer) Edges(s.Edge);     // the effect is never captured
            double bottom = Card(s, t);
            if (s.Badge) Badge(s.Position == CardPosition.TopRight ? bottom + 10 : 18);
        }

        Image Picture()
        {
            var i = new Image { Source = Scene, Width = W, Height = H, Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality);
            return i;
        }


        string glassKey;
        ImageSource glassPicture;
        /// <summary>The same glass as the real card, made from the part of the scene behind it.</summary>
        ImageSource GlassPicture(Rect r, double radius, double scale)
        {
            string key = r + "|" + H + "|" + radius;
            if (key == glassKey) return glassPicture;
            glassKey = key;
            const double fine = 2;       // the preview gets scaled up on big windows
            int w = (int)Math.Ceiling(r.Width * fine), h = (int)Math.Ceiling(r.Height * fine);
            double f = Math.Max(W / Scene.Width, H / Scene.Height);
            var v = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.HighQuality);
            using (var dc = v.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(fine, fine));
                dc.DrawImage(Scene, new Rect((W - Scene.Width * f) / 2 - r.X, (H - Scene.Height * f) / 2 - r.Y, Scene.Width * f, Scene.Height * f));
            }
            var shot = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            shot.Render(v);
            float tint = -1;
            using (var behind = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            {
                var d = behind.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, behind.PixelFormat);
                shot.CopyPixels(Int32Rect.Empty, d.Scan0, d.Stride * h, d.Stride);
                behind.UnlockBits(d);
                using (var glass = Glass.Make(behind, (float)(radius * fine), (float)(scale * fine), ref tint))
                {
                    using (var g = System.Drawing.Graphics.FromImage(glass))
                    {
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        var card = new System.Drawing.RectangleF(.8f, .8f, w - 1.6f, h - 1.6f);
                        using (var path = LayeredForm.Round(card, (float)(radius * fine))) Glass.Rim(g, path, card, 1.6f);
                    }
                    return glassPicture = SettingsWindow.ToSource(glass);
                }
            }
        }

        void Edges(int strength)
        {
            byte a = (byte)(60 + strength * 45);
            double w = 46 + strength * 12;
            for (int i = 0; i < 2; i++)
            {
                var light = Color.FromArgb(a, 0x7C, 0xF0, 0xD8); var none = Color.FromArgb(0, 0x7C, 0xF0, 0xD8);
                var r = new Rectangle { Width = w, Height = H, Fill = new LinearGradientBrush(i == 0 ? light : none, i == 0 ? none : light, 0) };
                Canvas.SetLeft(r, i == 0 ? 0 : W - w);
                c.Children.Add(r);
            }
        }

        static TextBlock Text(string s, double size, byte alpha, FontWeight w, double max)
        {
            return new TextBlock { Text = s, FontSize = size, Foreground = new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255)), FontWeight = w, MaxWidth = max, TextTrimming = TextTrimming.CharacterEllipsis };
        }

        static Grid Face(double d)
        {
            var g = new Grid { Width = d, Height = d };
            g.Children.Add(new Ellipse { Fill = new SolidColorBrush(Color.FromRgb(0x4A, 0x5F, 0x8C)) });
            var t = Text(Avatars.Initials(Lang.T("sample.name")), d * .42, 255, FontWeights.SemiBold, d);
            t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(t);
            return g;
        }

        /// <returns>the bottom edge of the card</returns>
        double Card(Settings s, Toast t)
        {
            string head, line;
            OverlayForm.CardText(t, s.Content, true, out head, out line);
            double k = (s.Size <= 0 ? .85 : s.Size == 1 ? 1 : 1.25) * .82;
            var icon = SettingsWindow.IconSource(t.AppId);

            var face = new Grid { Width = 50, Height = 50 };
            if (s.Content == CardContent.AppOnly && icon != null) face.Children.Add(new Image { Source = icon });
            else
            {
                face.Children.Add(Face(50));
                if (icon != null) face.Children.Add(new Image { Source = icon, Width = 22, Height = 22, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -4, -4) });
            }
            var texts = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(Text(head, 18, 255, FontWeights.SemiBold, 180));
            texts.Children.Add(Text(line, 15, 240, FontWeights.Normal, 230));
            var row = new DockPanel { Margin = new Thickness(14), LastChildFill = false };
            row.Children.Add(face); row.Children.Add(texts);
            if (head != t.Source)
            {
                var src = Text(t.Source, 12.5, 215, FontWeights.Normal, 110);
                src.Margin = new Thickness(18, 6, 0, 0);
                DockPanel.SetDock(src, Dock.Right);
                row.Children.Add(src);
            }
            row.MinWidth = 262;
            row.Measure(new Size(1000, 1000));
            double w = row.DesiredSize.Width, h = row.DesiredSize.Height, pw = w * k, ph = h * k;
            int side = (int)s.Position % 3;
            double x = Math.Round(side == 0 ? 18 : side == 1 ? (W - pw) / 2 : W - pw - 18), y = Math.Round(s.Position <= CardPosition.TopRight ? 18 : H - ph - 22);

            var shape = new RectangleGeometry(new Rect(x, y, pw, ph), 16 * k, 16 * k);
            if (s.Style == CardStyle.Glass)
            {
                var glass = new Image { Source = GlassPicture(new Rect(x, y, pw, ph), 16 * k, k), Width = pw, Height = ph, Stretch = Stretch.Fill, Clip = new RectangleGeometry(new Rect(0, 0, pw, ph), 16 * k, 16 * k) };
                Canvas.SetLeft(glass, x); Canvas.SetTop(glass, y);
                c.Children.Add(glass);
            }
            else c.Children.Add(new Path { Data = shape, Fill = new SolidColorBrush(Color.FromRgb(0x1B, 0x2A, 0x31)) });
            if (s.Style != CardStyle.Glass) c.Children.Add(new Path { Data = shape, Stroke = new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)), StrokeThickness = .8 });
            row.RenderTransform = new ScaleTransform(k, k);
            Canvas.SetLeft(row, x); Canvas.SetTop(row, y);
            c.Children.Add(row);
            return y + ph;
        }

        void Badge(double top)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            p.Children.Add(Face(20));
            var n = Text(Lang.T("sample.name"), 10.5, 255, FontWeights.SemiBold, 80);
            n.Margin = new Thickness(6, 0, 7, 1); n.VerticalAlignment = VerticalAlignment.Center;
            p.Children.Add(n);
            p.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xC4, 0x4D)), CornerRadius = new CornerRadius(8), Padding = new Thickness(5, 0, 5, 1), Height = 16, Margin = new Thickness(0, 0, 4, 0),
                Child = new TextBlock { Text = "2", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0x1B, 0x2A, 0x31)) } });
            var b = new Border { Child = p, Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x2A, 0x31)), CornerRadius = new CornerRadius(13), Padding = new Thickness(3) };
            Canvas.SetRight(b, 18); Canvas.SetTop(b, top);
            c.Children.Add(b);
        }
    }
}
