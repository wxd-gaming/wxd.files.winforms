using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace wxd.files.wpf
{
    /// <summary>
    /// 右栏当前横向可视列窗口（格子序号闭区间）。由 TablePane 随横滚动更新，
    /// 通过继承附加属性下发给每个单元格，避免为每格保留 TablePane 引用（FrameworkElementFactory 不允许塞 Visual）。
    /// </summary>
    internal sealed class ColumnWindow
    {
        private int _first;
        private int _last = int.MaxValue;

        /// <summary>所属表格：单元格按行的匹配/编辑/关联/宿主着色状态自行取色，不再挂逐格绑定。</summary>
        public TablePane? Owner { get; set; }

        public event Action? Changed;

        public bool IsVisible(int slot) => slot < 0 || (slot >= _first && slot <= _last);

        public void SetRange(int first, int last, bool force)
        {
            if (!force && first == _first && last == _last) return;
            _first = first;
            _last = last;
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// 单元格：浏览/高亮/编辑/关联/宿主着色全部共用这一套轻量文本，
    /// 直接按行对象取 Cells[列] 赋给 Text、按行状态直接设置前景/字重/底色，不挂 WPF 绑定。
    /// 只给横向视口内的列填文本与套状态（ColumnWindow.IsVisible），视口外的列留空不参与文本排版；
    /// 47 列宽表滚动时每帧真正排版的格子从 47 列降到约 10 列。
    /// </summary>
    internal sealed class TableCellText : TextBlock
    {
        /// <summary>继承自 ListView/ItemsControl 的横向列窗口状态。</summary>
        public static readonly DependencyProperty WindowProperty = DependencyProperty.RegisterAttached(
            "Window", typeof(ColumnWindow), typeof(TableCellText),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits, OnWindowPropertyChanged));

        public static ColumnWindow? GetWindow(DependencyObject d) => (ColumnWindow?)d.GetValue(WindowProperty);
        public static void SetWindow(DependencyObject d, ColumnWindow? value) => d.SetValue(WindowProperty, value);

        public static readonly DependencyProperty SlotProperty = DependencyProperty.Register(
            nameof(Slot), typeof(int), typeof(TableCellText), new PropertyMetadata(-1, OnSlotChanged));

        /// <summary>右栏可见列序号；-1 表示左栏冻结列，始终显示。</summary>
        public int Slot
        {
            get => (int)GetValue(SlotProperty);
            set => SetValue(SlotProperty, value);
        }

        private TablePane.RowVm? _row;
        private ColumnWindow? _window;
        private Border? _host;
        private bool _loaded;
        private bool _rowHooked;
        private bool _textLoaded;
        private Brush? _appliedBg;
        private Brush? _appliedFg;
        private bool _bold;

        public TableCellText()
        {
            DataContextChanged += (_, _) => AttachRow();
            Loaded += (_, _) =>
            {
                _loaded = true;
                _host = VisualTreeHelper.GetParent(this) as Border;
                AttachWindow(GetWindow(this));
                HookRow(true);
                Sync(force: true);
                SyncStyle(force: true);
            };
            Unloaded += (_, _) =>
            {
                _loaded = false;
                HookRow(false);
                AttachWindow(null);
                _host = null;
            };
        }

        private static void OnSlotChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
            => ((TableCellText)d).Sync();

        private static void OnWindowPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is TableCellText cell && cell._loaded) cell.AttachWindow(e.NewValue as ColumnWindow);
        }

        private int Col => Tag is int col ? col : -1;

        private void AttachWindow(ColumnWindow? window)
        {
            if (ReferenceEquals(_window, window)) return;
            if (_window != null) _window.Changed -= OnWindowChanged;
            _window = window;
            if (_window != null) _window.Changed += OnWindowChanged;
        }

        private void HookRow(bool subscribe)
        {
            if (subscribe == _rowHooked) return;
            if (_row == null) { _rowHooked = false; return; }
            _rowHooked = subscribe;
            if (subscribe) _row.PropertyChanged += OnRowPropertyChanged;
            else _row.PropertyChanged -= OnRowPropertyChanged;
        }

        private void AttachRow()
        {
            HookRow(false);
            _row = DataContext as TablePane.RowVm;
            if (_loaded) HookRow(true);
            // 不清空旧 Text：回收行若刚好同文本（枚举/类型/空值列很常见）可直接复用现有文本布局，
            // 免掉一次重新排版
            Sync();
            SyncStyle();
        }

        private void OnWindowChanged()
        {
            Sync();
            SyncStyle();
        }

        private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            // 行内编辑/粘贴就地改写 Cells 后会通知 Cells 变更；其余匹配/高亮/选中/编辑态走 CellStyleSource
            var name = e.PropertyName;
            if (string.IsNullOrEmpty(name))
            {
                Sync(force: true);
                SyncStyle();
            }
            else if (name == nameof(TablePane.RowVm.Cells))
                Sync(force: true);
            else if (name == nameof(TablePane.RowVm.CellStyleSource))
                SyncStyle();
        }

        /// <summary>表格级状态（主题/差异着色/关联判定）变化后强制重取一次颜色。</summary>
        internal void ForceSyncStyle() => SyncStyle(force: true);

        private void Sync(bool force = false)
        {
            if (_row == null)
            {
                if (_textLoaded || Text.Length > 0) { Text = ""; _textLoaded = false; }
                return;
            }
            var window = _window ?? GetWindow(this);
            if (window != null && !window.IsVisible(Slot))
            {
                if (_textLoaded || Text.Length > 0)
                {
                    Text = "";
                    _textLoaded = false;
                }
                return;
            }
            var cells = _row.Cells;
            int col = Col;
            string text = col >= 0 && col < cells.Count ? cells[col] ?? "" : "";
            if (!force && _textLoaded && string.Equals(Text, text, StringComparison.Ordinal)) return;
            if (!string.Equals(Text, text, StringComparison.Ordinal)) Text = text;
            _textLoaded = true;
        }

        private void SyncStyle(bool force = false)
        {
            if (!_loaded) return;
            var row = _row;
            if (row == null) return;
            var window = _window ?? GetWindow(this);
            if (window?.Owner == null) return;
            // 视口外的列不可见，状态等横向滚入视口时由 OnWindowChanged 再同步，省掉每行 ~35 列的取色
            if (window != null && !window.IsVisible(Slot)) return;

            int col = Col;
            var owner = window.Owner;
            if (_host == null) _host = VisualTreeHelper.GetParent(this) as Border;
            if (_host != null)
            {
                var bg = owner.CellBackground(row, col);
                if ((force || !ReferenceEquals(_appliedBg, bg)) && !ReferenceEquals(_host.Background, bg))
                    _host.Background = bg;
                _appliedBg = bg;
            }
            var fg = owner.CellForeground(row, col);
            if ((force || !ReferenceEquals(_appliedFg, fg)) && !ReferenceEquals(Foreground, fg))
                Foreground = fg;
            _appliedFg = fg;
            bool bold = row.MatchCols != null && row.MatchCols.Contains(col);
            if (bold != _bold)
            {
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal;
                _bold = bold;
            }
        }
    }
}
