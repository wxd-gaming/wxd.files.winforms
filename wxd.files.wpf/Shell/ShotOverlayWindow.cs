using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace wxd.files.wpf
{
    /// <summary>
    /// 全屏框选遮罩：内容不是实时桌面，而是按下截屏键那一刻冻结的一帧，
    /// 所以遮罩本身不会被截进去，也不依赖 AllowsTransparency（暗化只是四层半透明矩形）。
    /// 拖拽自由框选 / 单击选窗口 / Ctrl+单击累加后回车确认 / Esc 或右键取消。
    /// </summary>
    internal sealed class ShotOverlayWindow : Window
    {
        private readonly ShotFrame _frame;
        private readonly IReadOnlyList<ShotWindowInfo> _windows;
        private readonly Canvas _root = new();
        private readonly Image _shot = new();
        private readonly Rectangle _dimTop = new(), _dimBottom = new(), _dimLeft = new(), _dimRight = new();
        private readonly Border _selBox = new();
        private readonly Border _hoverBox = new();
        private readonly TextBlock _sizeText = new();
        private readonly TextBlock _hint = new();

        private double _sx = 1, _sy = 1;
        private bool _dragging;
        private Point _start, _cur;
        private readonly List<ShotRect> _picked = new();
        private ShotRect? _selection;
        private DateTime _readyAt = DateTime.MinValue;
        private const int GraceMs = 600;

        /// <summary>确认后的选区（物理像素）；null = 取消。</summary>
        public ShotRect? Result { get; private set; }

        public ShotOverlayWindow(ShotFrame frame, IReadOnlyList<ShotWindowInfo> windows)
        {
            _frame = frame;
            _windows = windows;

            Title = "截屏框选";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            AllowsTransparency = false;
            Background = Brushes.Black;
            Cursor = Cursors.Cross;
            Focusable = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = 0; Top = 0; Width = 1280; Height = 720;

            BuildUi();
            SourceInitialized += OnSourceInitialized;
            ContentRendered += (_, _) => { UpdateScale(); _readyAt = DateTime.UtcNow; };
            SizeChanged += (_, _) => UpdateScale();
            PreviewKeyDown += OnKeyDown;
            MouseLeftButtonDown += OnMouseDown;
            MouseMove += OnMouseMove;
            MouseLeftButtonUp += OnMouseUp;
            MouseRightButtonDown += (_, _) => { Close(); };
        }

        private void BuildUi()
        {
            _shot.Source = _frame.Bits.ToSource();
            RenderOptions.SetBitmapScalingMode(_shot, BitmapScalingMode.Fant);
            _root.Children.Add(_shot);

            var dim = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0));
            dim.Freeze();
            foreach (var r in new[] { _dimTop, _dimBottom, _dimLeft, _dimRight })
            {
                r.Fill = dim;
                _root.Children.Add(r);
            }

            _hoverBox.BorderBrush = Frozen(Color.FromRgb(0x4D, 0x9D, 0xFF));
            _hoverBox.BorderThickness = new Thickness(2);
            _hoverBox.Background = Brushes.Transparent;
            _hoverBox.IsHitTestVisible = false;
            _hoverBox.Visibility = Visibility.Collapsed;
            _root.Children.Add(_hoverBox);

            _selBox.BorderBrush = Frozen(Color.FromRgb(0xFF, 0x6B, 0x35));
            _selBox.BorderThickness = new Thickness(2);
            _selBox.Background = Brushes.Transparent;
            _selBox.IsHitTestVisible = false;
            _selBox.Visibility = Visibility.Collapsed;
            _root.Children.Add(_selBox);

            _sizeText.Foreground = Brushes.White;
            _sizeText.FontFamily = Theme.Mono;
            _sizeText.FontSize = 12;
            _sizeText.Background = Frozen(Color.FromArgb(0xCC, 0, 0, 0));
            _sizeText.Padding = new Thickness(4, 1, 4, 1);
            _sizeText.IsHitTestVisible = false;
            _sizeText.Visibility = Visibility.Collapsed;
            _root.Children.Add(_sizeText);

            _hint.Text = "拖拽自由框选　·　单击选窗口　·　Ctrl+单击累加后按 Enter 确认　·　Esc 取消";
            _hint.Foreground = Brushes.White;
            _hint.FontFamily = Theme.Ui;
            _hint.FontSize = 12;
            _hint.Background = Frozen(Color.FromArgb(0xCC, 0, 0, 0));
            _hint.Padding = new Thickness(8, 4, 8, 4);
            _hint.IsHitTestVisible = false;
            _root.Children.Add(_hint);

            Content = _root;
        }

        private static SolidColorBrush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            ShotService.RegisterOwnHwnd(hwnd);
            Closed += (_, _) => ShotService.UnregisterOwnHwnd(hwnd);
            ShotNative.SetPhysicalBounds(hwnd, _frame.Bounds.X, _frame.Bounds.Y, _frame.Bounds.W, _frame.Bounds.H);
            UpdateScale();
            Activate();
            Focus();
        }

        /// <summary>物理像素 / WPF DIP 的比例，从"我摆进去的物理尺寸 ÷ 实际布局宽度"反推，兼容任意 DPI 口径。</summary>
        private void UpdateScale()
        {
            if (ActualWidth > 1 && ActualHeight > 1)
            {
                _sx = _frame.Bounds.W / ActualWidth;
                _sy = _frame.Bounds.H / ActualHeight;
            }
            Layout();
        }

        private ShotRect ToPhysical(Point p) => ToPhysical(new Rect(p.X, p.Y, 0, 0));

        private ShotRect ToPhysical(Rect r)
        {
            int x = _frame.Bounds.X + (int)Math.Round(r.X * _sx);
            int y = _frame.Bounds.Y + (int)Math.Round(r.Y * _sy);
            int w = Math.Max(1, (int)Math.Round(r.Width * _sx));
            int h = Math.Max(1, (int)Math.Round(r.Height * _sy));
            return new ShotRect(x, y, w, h);
        }

        private void Layout()
        {
            double vw = ActualWidth, vh = ActualHeight;
            _shot.Width = vw;
            _shot.Height = vh;
            Canvas.SetLeft(_hint, Math.Max(8, vw / 2 - 250));
            Canvas.SetTop(_hint, 12);

            if (_selection == null)
            {
                foreach (var r in new[] { _dimTop, _dimBottom, _dimLeft, _dimRight }) r.Width = 0;
                _selBox.Visibility = Visibility.Collapsed;
                _sizeText.Visibility = Visibility.Collapsed;
                SetDim(vw, vh, new Rect());
                return;
            }

            var s = _selection.Value;
            var box = new Rect(
                (s.X - _frame.Bounds.X) / _sx,
                (s.Y - _frame.Bounds.Y) / _sy,
                Math.Max(1, s.W / _sx),
                Math.Max(1, s.H / _sy));
            SetDim(vw, vh, box);

            _selBox.Width = box.Width;
            _selBox.Height = box.Height;
            Canvas.SetLeft(_selBox, box.X);
            Canvas.SetTop(_selBox, box.Y);
            _selBox.Visibility = Visibility.Visible;

            _sizeText.Text = $"{s.W} × {s.H}";
            _sizeText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double tw = _sizeText.DesiredSize.Width, th = _sizeText.DesiredSize.Height;
            double lx = box.X < 8 ? box.Right + 6 : box.X - tw - 6;
            double ly = box.Y - th - 6 < 0 ? box.Y + 6 : box.Y - th - 6;
            Canvas.SetLeft(_sizeText, Math.Max(0, lx));
            Canvas.SetTop(_sizeText, Math.Max(0, ly));
            _sizeText.Visibility = Visibility.Visible;
        }

        /// <summary>验收用：绕过鼠标直接置入选区，并交出内容树供离屏渲染。</summary>
        internal UIElement PreviewVisual => _root;

        internal void PreviewSelect(ShotRect r)
        {
            _selection = r;
            Layout();
        }

        private void SetDim(double vw, double vh, Rect hole)
        {
            _dimTop.Width = vw; _dimTop.Height = Math.Max(0, hole.Top);
            Canvas.SetLeft(_dimTop, 0); Canvas.SetTop(_dimTop, 0);

            _dimBottom.Width = vw; _dimBottom.Height = Math.Max(0, vh - hole.Bottom);
            Canvas.SetLeft(_dimBottom, 0); Canvas.SetTop(_dimBottom, Math.Max(0, hole.Bottom));

            _dimLeft.Width = Math.Max(0, hole.Left); _dimLeft.Height = hole.Height;
            Canvas.SetLeft(_dimLeft, 0); Canvas.SetTop(_dimLeft, hole.Top);

            _dimRight.Width = Math.Max(0, vw - hole.Right); _dimRight.Height = hole.Height;
            Canvas.SetLeft(_dimRight, Math.Max(0, hole.Right)); Canvas.SetTop(_dimRight, hole.Top);
        }

        private ShotWindowInfo? WindowAt(ShotRect point)
        {
            // _windows 自上而下，第一个命中即为最上层
            foreach (var w in _windows)
                if (point.X >= w.X && point.X < w.X + w.W && point.Y >= w.Y && point.Y < w.Y + w.H) return w;
            return null;
        }

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            UpdateScale();
            var p = ToPhysical(e.GetPosition(this));
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                var win = WindowAt(p);
                if (win != null)
                {
                    _picked.Add(new ShotRect(win.X, win.Y, win.W, win.H));
                    _selection = Union(_picked);
                    Layout();
                }
                return;
            }
            _dragging = true;
            _start = e.GetPosition(this);
            _cur = _start;
            CaptureMouse();
            UpdateDragSelection();
        }

        private static ShotRect Union(List<ShotRect> rects)
        {
            int l = int.MaxValue, t = int.MaxValue, r = int.MinValue, b = int.MinValue;
            foreach (var q in rects)
            {
                l = Math.Min(l, q.X); t = Math.Min(t, q.Y);
                r = Math.Max(r, q.Right); b = Math.Max(b, q.Bottom);
            }
            return new ShotRect(l, t, Math.Max(1, r - l), Math.Max(1, b - t));
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (_dragging)
            {
                _cur = e.GetPosition(this);
                UpdateDragSelection();
                return;
            }
            var hit = WindowAt(ToPhysical(e.GetPosition(this)));
            if (hit == null) { _hoverBox.Visibility = Visibility.Collapsed; return; }
            var box = new Rect(
                (hit.X - _frame.Bounds.X) / _sx,
                (hit.Y - _frame.Bounds.Y) / _sy,
                hit.W / _sx, hit.H / _sy);
            _hoverBox.Width = box.Width;
            _hoverBox.Height = box.Height;
            Canvas.SetLeft(_hoverBox, box.X);
            Canvas.SetTop(_hoverBox, box.Y);
            _hoverBox.Visibility = _selection == null ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateDragSelection()
        {
            var r = new Rect(_start, _cur);
            if (r.Width < 3 && r.Height < 3) { _selection = null; }
            else _selection = ToPhysical(r);
            Layout();
        }

        private void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();
            var r = new Rect(_start, e.GetPosition(this));
            if (r.Width < 3 && r.Height < 3)
            {
                // 没有拖出区域 = 单击取窗口
                var win = WindowAt(ToPhysical(e.GetPosition(this)));
                if (win != null) Commit(new ShotRect(win.X, win.Y, win.W, win.H));
                else Close();
                return;
            }
            Commit(ToPhysical(r));
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.Enter || e.Key == Key.Return)
            {
                if (_picked.Count > 0) Commit(Union(_picked));
                else if (_selection != null) Commit(_selection.Value);
                e.Handled = true;
            }
        }

        private void Commit(ShotRect rect)
        {
            // 夹到冻结帧范围内，越界部分底图本来就是空的
            var clamped = rect.Intersect(_frame.Bounds);
            Result = clamped ?? rect;
            Close();
        }

        protected override void OnDeactivated(EventArgs e)
        {
            base.OnDeactivated(e);
            if (!IsVisible || Result != null) return;
            if (_selection != null || (DateTime.UtcNow - _readyAt).TotalMilliseconds < GraceMs)
            {
                // 已框好，或刚弹出就被启动方/系统通知抢走焦点：抢回来，别让用户白按一次
                Topmost = false;
                Topmost = true;
                Activate();
                return;
            }
            Close();
        }
    }
}
