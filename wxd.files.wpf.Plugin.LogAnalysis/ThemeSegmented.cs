using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace wxd.files.wpf.Plugin.LogAnalysis
{
    /// <summary>
    /// 分段胶囊控件。
    ///
    /// 这是宿主 Controls/ThemeSegmented 的插件内副本：契约程序集要求零实现依赖，
    /// 而该控件在日志分析里被当作 UIElement 深度使用（Measure / DesiredSize / 手动排布），
    /// 用接口包装会改动十几处调用点。颜色与字体全部经宿主主题服务取，
    /// 因此仍会自动跟随皮肤与明暗切换。
    ///
    /// 已知重复项：宿主与本插件各有一份，后续应抽到共享的 UI 基元程序集里收敛。
    /// </summary>
    internal sealed class ThemeSegmented : FrameworkElement
    {
        private const double PadX = 13;

        private string[] _items = Array.Empty<string>();
        private double[] _widths = Array.Empty<double>();
        private int _activeIndex = -1;
        private int _hoverIndex = -1;
        private int _downIndex = -1;
        private bool _widthsDirty = true;
        private bool _hooked;

        public event Action<int>? SegmentClicked;

        public string[] Items
        {
            get => _items;
            set
            {
                _items = value ?? Array.Empty<string>();
                _widthsDirty = true;
                InvalidateMeasure();
                InvalidateVisual();
            }
        }

        public int ActiveIndex
        {
            get => _activeIndex;
            set
            {
                if (_activeIndex == value) return;
                _activeIndex = value;
                InvalidateVisual();
            }
        }

        public ThemeSegmented()
        {
            Cursor = Cursors.Hand;
            SnapsToDevicePixels = true;
            Focusable = false;
            Loaded += (_, _) => Hook();
            Unloaded += (_, _) => Unhook();
        }

        private void Hook()
        {
            if (_hooked) return;
            _hooked = true;
            Theme.Changed += OnThemeChanged;
        }

        private void Unhook()
        {
            if (!_hooked) return;
            _hooked = false;
            Theme.Changed -= OnThemeChanged;
        }

        private void OnThemeChanged()
        {
            _widthsDirty = true;
            InvalidateMeasure();
            InvalidateVisual();
        }

        private void EnsureWidths()
        {
            if (!_widthsDirty && _widths.Length == _items.Length) return;
            _widths = new double[_items.Length];
            var typeface = new Typeface(Theme.Ui, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            for (int i = 0; i < _items.Length; i++)
            {
                var ft = new FormattedText(_items[i] ?? "", CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, typeface, Theme.BodySize, Brushes.Black, 1.0);
                _widths[i] = Math.Ceiling(ft.WidthIncludingTrailingWhitespace) + PadX * 2;
            }
            _widthsDirty = false;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            EnsureWidths();
            double w = 2;
            for (int i = 0; i < _widths.Length; i++) w += _widths[i];
            return new Size(w, Theme.P.ButtonHeight + 4);
        }

        private static Rect BodyRect(double w, double h)
            => new(1, 1, Math.Max(0, w - 2), Math.Max(0, h - 2));

        private Rect SegmentBounds(int index, Rect body)
        {
            double x = body.Left;
            for (int i = 0; i < index && i < _widths.Length; i++) x += _widths[i];
            double width = index >= 0 && index < _widths.Length ? _widths[index] : 0;
            return new Rect(x, body.Top, width, body.Height);
        }

        public Rect SegmentRect(int index)
        {
            EnsureWidths();
            return SegmentBounds(index, BodyRect(ActualWidth, ActualHeight));
        }

        private int HitIndex(Point pt)
        {
            EnsureWidths();
            var body = BodyRect(ActualWidth, ActualHeight);
            if (pt.X < body.Left || pt.X > body.Right || pt.Y < body.Top || pt.Y > body.Bottom) return -1;
            for (int i = 0; i < _items.Length; i++)
                if (SegmentBounds(i, body).Contains(pt)) return i;
            return -1;
        }

        private static SolidColorBrush BrushOf(Color c, double opacity = 1.0)
        {
            var b = new SolidColorBrush(Color.FromArgb((byte)Math.Round(opacity * 255), c.R, c.G, c.B));
            b.Freeze();
            return b;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;
            EnsureWidths();
            var p = Theme.P;
            double radius = Math.Min(p.Radius + 1, h / 2.0);
            var outer = new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1));
            var clip = new RectangleGeometry(outer, radius, radius);

            dc.DrawRoundedRectangle(BrushOf(p.Surface), null, outer, radius, radius);
            var body = BodyRect(w, h);
            dc.PushClip(clip);
            for (int i = 0; i < _items.Length; i++)
            {
                var seg = SegmentBounds(i, body);
                Brush? fill = null;
                if (i == _downIndex || i == _activeIndex) fill = BrushOf(p.Selection);
                else if (i == _hoverIndex) fill = BrushOf(p.Hover);
                if (fill != null) dc.DrawRectangle(fill, null, seg);
                if (i > 0)
                    dc.DrawLine(new Pen(BrushOf(p.Divider), 1), new Point(seg.Left, 3.5), new Point(seg.Left, h - 3.5));
            }
            dc.Pop();

            var typeface = new Typeface(Theme.Ui, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            for (int i = 0; i < _items.Length; i++)
            {
                var seg = SegmentBounds(i, body);
                var fore = (i == _activeIndex || i == _downIndex) ? p.SelectionText : i == _hoverIndex ? p.Text : p.Muted;
                var ft = new FormattedText(_items[i] ?? "", CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, typeface, Theme.BodySize, BrushOf(fore), 1.0);
                dc.DrawText(ft, new Point(seg.Left + Math.Max(0, (seg.Width - ft.WidthIncludingTrailingWhitespace) / 2),
                    seg.Top + Math.Max(0, (seg.Height - ft.Height) / 2)));
            }

            dc.DrawRoundedRectangle(null, new Pen(BrushOf(p.Border), 1), outer, radius, radius);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hit = HitIndex(e.GetPosition(this));
            if (hit == _hoverIndex) return;
            _hoverIndex = hit;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            int hit = HitIndex(e.GetPosition(this));
            _downIndex = hit;
            if (hit >= 0)
            {
                CaptureMouse();
                e.Handled = true;
            }
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (IsMouseCaptured) ReleaseMouseCapture();
            int hit = HitIndex(e.GetPosition(this));
            bool hadDown = _downIndex >= 0;
            _downIndex = -1;
            InvalidateVisual();
            if (hadDown && hit >= 0)
            {
                e.Handled = true;
                SegmentClicked?.Invoke(hit);
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIndex == -1 && _downIndex == -1) return;
            _hoverIndex = -1;
            _downIndex = -1;
            InvalidateVisual();
        }
    }
}
