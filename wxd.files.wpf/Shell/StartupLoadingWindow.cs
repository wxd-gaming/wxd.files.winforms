using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace wxd.files.wpf
{
    /// <summary>
    /// 启动首屏加载窗（对齐 WinForms StartupLoadingForm）：
    /// 圆角卡片 + 旋转圆弧 + 三点跳动动画 + 进度条，初始化窗格期间保持动画流畅。
    /// </summary>
    internal sealed class StartupLoadingWindow : Window
    {
        private const double CardWidth = 420;
        private const double CardHeight = 200;
        private const double BarWidth = 380;

        private readonly Border _barFill;
        private readonly Brush _accentDotBrush;
        private readonly Brush _borderDotBrush;
        private readonly TextBlock _lblDetail;
        private readonly TextBlock _lblTitle;
        private readonly Ellipse[] _dots = new Ellipse[3];
        private readonly StartupSpinner _spinner;
        private readonly DispatcherTimer _timer;
        private int _angle;

        public StartupLoadingWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Width = CardWidth;
            Height = CardHeight;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            var p = Theme.P;
            _accentDotBrush = Solid(p.AccentFg);
            _borderDotBrush = Solid(p.Border);
            var root = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = Solid(p.Surface),
                BorderBrush = Solid(p.Border),
                BorderThickness = new Thickness(1)
            };
            var canvas = new Canvas { Width = CardWidth, Height = CardHeight };

            _lblTitle = new TextBlock
            {
                Text = "正在初始化文件管理器...",
                Width = 380,
                Height = 28,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = Theme.Head,
                FontSize = Theme.TitleSize,
                FontWeight = FontWeights.Bold,
                Foreground = Solid(p.AccentFg)
            };
            Canvas.SetLeft(_lblTitle, 20);
            Canvas.SetTop(_lblTitle, 14);
            canvas.Children.Add(_lblTitle);

            var barTrack = new Border
            {
                Width = BarWidth,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Background = Solid(p.Border)
            };
            Canvas.SetLeft(barTrack, 20);
            Canvas.SetTop(barTrack, 55);
            // 轨道里放填充，用 Grid ClipToBounds 防止宽于圆角
            var barHost = new Grid { Width = BarWidth, Height = 8, ClipToBounds = true };
            _barFill = new Border
            {
                Width = 0,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Background = Solid(p.AccentFg),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            barHost.Children.Add(_barFill);
            barTrack.Child = barHost;
            canvas.Children.Add(barTrack);

            _lblDetail = new TextBlock
            {
                Text = "",
                Width = 380,
                Height = 20,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = Theme.Ui,
                FontSize = Theme.BodySize,
                Foreground = Solid(p.Muted)
            };
            Canvas.SetLeft(_lblDetail, 20);
            Canvas.SetTop(_lblDetail, 72);
            canvas.Children.Add(_lblDetail);

            var dotsPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Width = 380,
                Height = 20,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            for (int d = 0; d < 3; d++)
            {
                _dots[d] = new Ellipse
                {
                    Width = 9,
                    Height = 9,
                    Margin = new Thickness(6, 0, 6, 0),
                    Fill = Solid(p.Border)
                };
                dotsPanel.Children.Add(_dots[d]);
            }
            Canvas.SetLeft(dotsPanel, 20);
            Canvas.SetTop(dotsPanel, 100);
            canvas.Children.Add(dotsPanel);

            _spinner = new StartupSpinner
            {
                Width = 48,
                Height = 48,
                RingBrush = Solid(p.Divider),
                ArcBrush = Solid(p.AccentFg)
            };
            Canvas.SetLeft(_spinner, 32);
            Canvas.SetTop(_spinner, 131);
            canvas.Children.Add(_spinner);

            root.Child = canvas;
            Content = root;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _timer.Tick += (_, _) =>
            {
                _angle = (_angle + 6) % 360;
                _spinner.Angle = _angle;
                _spinner.InvalidateVisual();
                int step = (_angle / 10) % 4;
                for (int d = 0; d < 3; d++)
                    _dots[d].Fill = d == step % 3 ? _accentDotBrush : _borderDotBrush;
            };
            Loaded += (_, _) => _timer.Start();
            Closed += (_, _) => _timer.Stop();
        }

        private static SolidColorBrush Solid(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public void UpdateProgress(int value, string detail)
        {
            _barFill.Width = BarWidth * Math.Clamp(value, 0, 100) / 100.0;
            _lblDetail.Text = detail ?? "";
        }

        public void SetTitle(string title) => _lblTitle.Text = title;

        public Task FadeOutAsync()
        {
            var tcs = new TaskCompletionSource<bool>();
            if (!IsLoaded)
            {
                try { Close(); } catch { }
                tcs.TrySetResult(true);
                return tcs.Task;
            }
            var fade = new DoubleAnimation(Opacity, 0d, TimeSpan.FromMilliseconds(150));
            fade.Completed += (_, _) =>
            {
                try { Close(); } catch { }
                tcs.TrySetResult(true);
            };
            BeginAnimation(OpacityProperty, fade);
            return tcs.Task;
        }

        private sealed class StartupSpinner : FrameworkElement
        {
            public Brush RingBrush { get; set; } = Brushes.Gray;
            public Brush ArcBrush { get; set; } = Brushes.DodgerBlue;
            public int Angle { get; set; }

            protected override void OnRender(DrawingContext dc)
            {
                double cx = ActualWidth / 2, cy = ActualHeight / 2, r = 18, w = 3;
                var bgPen = new Pen(RingBrush, w);
                dc.DrawEllipse(null, bgPen, new Point(cx, cy), r, r);
                var arcPen = new Pen(ArcBrush, w)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                double a0 = Angle * Math.PI / 180.0;
                double a1 = (Angle + 270) * Math.PI / 180.0;
                var p0 = new Point(cx + r * Math.Cos(a0), cy + r * Math.Sin(a0));
                var p1 = new Point(cx + r * Math.Cos(a1), cy + r * Math.Sin(a1));
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(p0, false, false);
                    ctx.ArcTo(p1, new Size(r, r), 0, true, SweepDirection.Clockwise, true, false);
                }
                geo.Freeze();
                dc.DrawGeometry(null, arcPen, geo);
            }
        }
    }
}
