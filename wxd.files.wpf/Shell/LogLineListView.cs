using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// WPF 版虚拟化行列表（对齐 WinForms LineListView）：
    /// 仅绘制可见行、long 行号、选中高亮、双击、Ctrl+C、水平/垂直滚动。
    /// </summary>
    public sealed class LogLineListView : Grid
    {
        private sealed class LineCanvas : FrameworkElement
        {
            private readonly LogLineListView _owner;
            public LineCanvas(LogLineListView owner) => _owner = owner;
            protected override void OnRender(DrawingContext dc) => _owner.RenderLines(dc, ActualWidth, ActualHeight);
        }

        private long _totalLines;
        private int _maxLineWidth;
        private int _vPos;
        private int _hPos;
        private readonly HashSet<long> _selected = new();
        private long _anchorIndex = -1;

        private int _rowPad = 6;
        private const int LeftMargin = 4;
        private const int MaxScrollRange = 10 * 1024 * 1024;

        private readonly LineCanvas _canvas;
        private readonly ScrollBar _vScroll;
        private readonly ScrollBar _hScroll;
        private bool _updatingScroll;

        private Typeface _codeTypeface = new(Theme.Code, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private Brush _brushNormal = Brushes.White;
        private Brush _brushSelected = Brushes.Blue;
        private Brush _brushText = Brushes.Black;
        private Brush _brushSelectionText = Brushes.White;
        private int _fontHeight;
        private bool _themeHooked;
        private bool _themeDirty = true;

        public Func<long, string>? GetLineText { get; set; }
        public event EventHandler? SelectedIndexChanged;
        public event Action<long>? ItemDoubleClick;
        public event EventHandler? VScrollChanged;

        public LogLineListView()
        {
            Focusable = true;
            FocusVisualStyle = null;
            ClipToBounds = true;

            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _canvas = new LineCanvas(this);
            _canvas.SizeChanged += (_, _) =>
            {
                ClampVPos();
                ClampHPos();
                UpdateVScroll();
                UpdateHScroll();
                InvalidateLineList();
            };
            Children.Add(_canvas);

            _vScroll = new ScrollBar { Orientation = Orientation.Vertical, Visibility = Visibility.Collapsed, Focusable = false };
            SetRow(_vScroll, 0);
            SetColumn(_vScroll, 1);
            _vScroll.ValueChanged += (_, e) =>
            {
                if (_updatingScroll) return;
                int newVal = (int)Math.Round(e.NewValue);
                if (newVal < 0) newVal = 0;
                if (newVal == _vPos) return;
                _vPos = newVal;
                InvalidateLineList();
                VScrollChanged?.Invoke(this, EventArgs.Empty);
            };
            Children.Add(_vScroll);

            _hScroll = new ScrollBar { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, Focusable = false };
            SetRow(_hScroll, 1);
            SetColumn(_hScroll, 0);
            _hScroll.ValueChanged += (_, e) =>
            {
                if (_updatingScroll) return;
                int newVal = (int)Math.Round(e.NewValue);
                if (newVal < 0) newVal = 0;
                if (newVal == _hPos) return;
                _hPos = newVal;
                InvalidateLineList();
            };
            Children.Add(_hScroll);

            Loaded += (_, _) =>
            {
                HookTheme();
                ApplyTheme();
            };
            Unloaded += (_, _) => UnhookTheme();
        }

        private void HookTheme()
        {
            if (_themeHooked) return;
            _themeHooked = true;
            Theme.Changed += OnThemeOrWallpaperChanged;
            AppBackground.Changed += OnThemeOrWallpaperChanged;
        }

        private void UnhookTheme()
        {
            if (!_themeHooked) return;
            _themeHooked = false;
            Theme.Changed -= OnThemeOrWallpaperChanged;
            AppBackground.Changed -= OnThemeOrWallpaperChanged;
        }

        private void OnThemeOrWallpaperChanged()
        {
            if (!Dispatcher.CheckAccess())
            {
                try { Dispatcher.BeginInvoke(new Action(ApplyTheme)); } catch { }
                return;
            }
            ApplyTheme();
        }

        public long TotalLines => _totalLines;
        public int MaxLineWidth => _maxLineWidth;
        public int VPos => _vPos;
        public int HPos => _hPos;
        public int TopIndex => _vPos;
        public int RowHeight => _fontHeight + _rowPad;
        public int VisibleRowCount => Math.Max(1, (int)(_canvas.ActualHeight / Math.Max(1, RowHeight)));
        public int ViewportWidth => Math.Max(0, (int)_canvas.ActualWidth);
        public int ViewportHeight => Math.Max(0, (int)_canvas.ActualHeight);
        public IReadOnlyCollection<long> SelectedIndices => _selected;

        public void ApplyTheme()
        {
            _rowPad = Theme.Skin == UiSkin.Dense ? 3 : 6;
            _codeTypeface = new Typeface(Theme.Code, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            _fontHeight = MeasureCodeFontHeight();
            _brushNormal = ResolveBrush("Tk.DataSurface", Theme.P.Surface);
            _brushSelected = ResolveBrush("Tk.Selection", Theme.P.Selection);
            _brushText = ResolveBrush("Tk.Text", Theme.P.Text);
            _brushSelectionText = ResolveBrush("Tk.SelectionText", Theme.P.SelectionText);
            ClampVPos();
            ClampHPos();
            UpdateVScroll();
            UpdateHScroll();
            InvalidateLineList();
        }

        private static Brush ResolveBrush(string key, Color fallback)
        {
            Brush? b = null;
            try { b = System.Windows.Application.Current?.TryFindResource(key) as Brush; } catch { }
            if (b != null) return b;
            var sb = new SolidColorBrush(fallback);
            sb.Freeze();
            return sb;
        }

        private double DpiScale()
        {
            try { return VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { return 1.0; }
        }

        private int MeasureCodeFontHeight()
        {
            try
            {
                var ft = new FormattedText("Mg", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    _codeTypeface, Theme.CodeSize, Brushes.Black, DpiScale());
                return Math.Max(1, (int)Math.Ceiling(ft.Height));
            }
            catch { return Math.Max(1, (int)Math.Ceiling(Theme.CodeSize * 1.3)); }
        }

        public double MeasureContentWidth(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            try
            {
                var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    _codeTypeface, Theme.CodeSize, Brushes.Black, DpiScale());
                return Math.Ceiling(ft.WidthIncludingTrailingWhitespace);
            }
            catch { return 0; }
        }

        public void InvalidateLineList() => _canvas.InvalidateVisual();

        public void SetTotalLines(long count)
        {
            _totalLines = Math.Max(0, count);
            ClampVPos();
            UpdateVScroll();
            InvalidateLineList();
        }

        public void SetMaxLineWidth(int width)
        {
            _maxLineWidth = Math.Max(0, Math.Min(width, MaxScrollRange));
            ClampHPos();
            UpdateHScroll();
            InvalidateLineList();
        }

        public void SelectRow(long index)
        {
            if (index < 0 || index >= _totalLines) return;
            _selected.Clear();
            _selected.Add(index);
            _anchorIndex = index;
            EnsureVisible(index);
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            InvalidateLineList();
        }

        public void ClearSelection()
        {
            if (_selected.Count == 0) return;
            _selected.Clear();
            _anchorIndex = -1;
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            InvalidateLineList();
        }

        public string? GetSelectedLineText()
        {
            foreach (var idx in _selected)
                return GetLineText?.Invoke(idx) ?? "";
            return null;
        }

        public string GetSelectedText()
        {
            if (_selected.Count == 0) return "";
            var sb = new StringBuilder();
            var list = new List<long>(_selected);
            list.Sort();
            foreach (var idx in list)
                sb.AppendLine(GetLineText?.Invoke(idx) ?? "");
            return sb.ToString().TrimEnd('\r', '\n');
        }

        public void EnsureVisible(long index)
        {
            if (index < 0 || index >= _totalLines) return;
            int visible = Math.Max(1, VisibleRowCount - 1);
            int idx = (int)Math.Min(index, int.MaxValue);
            if (idx < _vPos) _vPos = idx;
            else if (idx >= _vPos + visible) _vPos = Math.Max(0, idx - visible + 1);
            ClampVPos();
            UpdateVScroll();
            InvalidateLineList();
        }

        // ==================== 滚动条 ====================

        private void ClampVPos()
        {
            int max = Math.Max(0, (int)Math.Min(_totalLines - VisibleRowCount, int.MaxValue));
            if (_vPos > max) _vPos = max;
            if (_vPos < 0) _vPos = 0;
        }

        private void ClampHPos()
        {
            int max = Math.Max(0, _maxLineWidth - ViewportWidth);
            if (_hPos > max) _hPos = max;
            if (_hPos < 0) _hPos = 0;
        }

        private void UpdateVScroll()
        {
            if (_vScroll == null) return;
            int visible = VisibleRowCount;
            bool need = _totalLines > visible;
            _vScroll.Visibility = need ? Visibility.Visible : Visibility.Collapsed;
            if (!need) return;
            int maxPos = (int)Math.Max(0, Math.Min(_totalLines, int.MaxValue) - visible);
            _updatingScroll = true;
            try
            {
                if (_vPos > maxPos) _vPos = maxPos;
                if (_vPos < 0) _vPos = 0;
                _vScroll.Minimum = 0;
                _vScroll.Maximum = maxPos;
                _vScroll.ViewportSize = visible;
                _vScroll.LargeChange = Math.Max(1, visible);
                _vScroll.SmallChange = 1;
                _vScroll.Value = _vPos;
            }
            finally { _updatingScroll = false; }
        }

        private void UpdateHScroll()
        {
            if (_hScroll == null) return;
            int clientW = ViewportWidth;
            bool need = _maxLineWidth > clientW;
            _hScroll.Visibility = need ? Visibility.Visible : Visibility.Collapsed;
            if (!need) return;
            int maxPos = Math.Max(0, _maxLineWidth - clientW);
            _updatingScroll = true;
            try
            {
                if (_hPos > maxPos) _hPos = maxPos;
                if (_hPos < 0) _hPos = 0;
                _hScroll.Minimum = 0;
                _hScroll.Maximum = maxPos;
                _hScroll.ViewportSize = Math.Max(1, clientW);
                _hScroll.LargeChange = Math.Max(1, clientW);
                _hScroll.SmallChange = 40;
                _hScroll.Value = _hPos;
            }
            finally { _updatingScroll = false; }
        }

        // ==================== 绘制 ====================

        private void RenderLines(DrawingContext dc, double width, double height)
        {
            if (width <= 0 || height <= 0) return;
            var full = new Rect(0, 0, width, height);
            dc.DrawRectangle(_brushNormal, null, full);
            if (_totalLines <= 0) return;

            int rowH = Math.Max(1, RowHeight);
            int visible = VisibleRowCount;
            long start = _vPos;
            long end = Math.Min(_totalLines, start + visible);
            double dpi = DpiScale();
            double bgWidth = Math.Max(_maxLineWidth, width);

            for (long i = start; i < end; i++)
            {
                int y = (int)(i - start) * rowH;
                if (y >= height) break;
                bool selected = _selected.Contains(i);
                dc.DrawRectangle(selected ? _brushSelected : _brushNormal, null, new Rect(0, y, bgWidth, rowH));

                string text = GetLineText?.Invoke(i) ?? "";
                if (string.IsNullOrEmpty(text)) continue;
                if (text.Length > 8 * 1024) text = text.Substring(0, 8 * 1024) + "...更多";
                try
                {
                    var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        _codeTypeface, Theme.CodeSize, selected ? _brushSelectionText : _brushText, dpi);
                    double drawY = y + (rowH - ft.Height) / 2.0;
                    dc.DrawText(ft, new Point(LeftMargin - _hPos, drawY));
                }
                catch { }
            }
        }

        // ==================== 鼠标 / 键盘 ====================

        private long HitTest(double y)
        {
            int rowH = Math.Max(1, RowHeight);
            return _vPos + (long)(y / rowH);
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.ChangedButton != MouseButton.Left) return;
            Focus();
            var pt = e.GetPosition(_canvas);
            long idx = HitTest(pt.Y);
            if (idx < 0 || idx >= _totalLines) return;

            var mods = Keyboard.Modifiers;
            if ((mods & ModifierKeys.Shift) != 0 && _anchorIndex >= 0)
            {
                _selected.Clear();
                long lo = Math.Min(_anchorIndex, idx);
                long hi = Math.Max(_anchorIndex, idx);
                for (long i = lo; i <= hi; i++) _selected.Add(i);
            }
            else if ((mods & ModifierKeys.Control) != 0)
            {
                if (_selected.Contains(idx)) _selected.Remove(idx);
                else _selected.Add(idx);
                _anchorIndex = idx;
            }
            else
            {
                _selected.Clear();
                _selected.Add(idx);
                _anchorIndex = idx;
            }
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            InvalidateLineList();
            if (e.ClickCount >= 2) ItemDoubleClick?.Invoke(idx);
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            int delta = e.Delta / 120;
            int step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? VisibleRowCount : 3;
            int newPos = _vPos - delta * step;
            if (newPos < 0) newPos = 0;
            int max = Math.Max(0, (int)Math.Min(_totalLines - VisibleRowCount, int.MaxValue));
            if (newPos > max) newPos = max;
            if (newPos != _vPos)
            {
                _vPos = newPos;
                UpdateVScroll();
                InvalidateLineList();
                VScrollChanged?.Invoke(this, EventArgs.Empty);
            }
            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key == Key.C)
            {
                string text = GetSelectedText();
                if (!string.IsNullOrEmpty(text))
                {
                    try { Clipboard.SetText(text); }
                    catch
                    {
                        try { Thread.Sleep(100); Clipboard.SetText(text); } catch { }
                    }
                }
                e.Handled = true;
                return;
            }

            if (_totalLines <= 0) return;

            long cur = _anchorIndex >= 0 && _anchorIndex < _totalLines ? _anchorIndex : 0;
            long newIdx = cur;
            switch (e.Key)
            {
                case Key.Up: newIdx = cur - 1; break;
                case Key.Down: newIdx = cur + 1; break;
                case Key.PageUp: newIdx = cur - Math.Max(1, VisibleRowCount - 1); break;
                case Key.PageDown: newIdx = cur + Math.Max(1, VisibleRowCount - 1); break;
                case Key.Home: newIdx = 0; break;
                case Key.End: newIdx = _totalLines - 1; break;
                case Key.Left:
                    {
                        int step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? ViewportWidth : 40;
                        int newPos = _hPos - step;
                        if (newPos < 0) newPos = 0;
                        if (newPos != _hPos) { _hPos = newPos; UpdateHScroll(); InvalidateLineList(); }
                        e.Handled = true;
                        return;
                    }
                case Key.Right:
                    {
                        int step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? ViewportWidth : 40;
                        int max = Math.Max(0, _maxLineWidth - ViewportWidth);
                        int newPos = _hPos + step;
                        if (newPos > max) newPos = max;
                        if (newPos != _hPos) { _hPos = newPos; UpdateHScroll(); InvalidateLineList(); }
                        e.Handled = true;
                        return;
                    }
                default:
                    return;
            }

            if (newIdx < 0) newIdx = 0;
            if (newIdx >= _totalLines) newIdx = _totalLines - 1;
            if (newIdx == cur) { e.Handled = true; return; }

            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && _anchorIndex >= 0)
            {
                _selected.Clear();
                long lo = Math.Min(_anchorIndex, newIdx);
                long hi = Math.Max(_anchorIndex, newIdx);
                for (long i = lo; i <= hi; i++) _selected.Add(i);
            }
            else
            {
                _selected.Clear();
                _selected.Add(newIdx);
                _anchorIndex = newIdx;
            }
            EnsureVisible(newIdx);
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            InvalidateLineList();
            e.Handled = true;
        }
    }
}
