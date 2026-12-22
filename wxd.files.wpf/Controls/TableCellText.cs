using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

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
    /// 浏览态单元格文本：直接按行对象取 Cells[列] 赋给 Text，不挂 WPF 绑定。
    /// GridView 每行有全部可见列，47 列滚动时逐格绑定求值 + 文本排版占了大头；
    /// 这里只给横向视口内的列填文本（ColumnWindow.IsVisible），视口外的列保持空串不参与排版。
    /// </summary>
    internal sealed class TableCellText : TextBlock
    {
        /// <summary>继承自 ListView 的横向列窗口状态。</summary>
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
        private bool _loaded;
        private bool _rowHooked;
        private bool _textLoaded;

        public TableCellText()
        {
            DataContextChanged += (_, _) => AttachRow();
            Loaded += (_, _) =>
            {
                _loaded = true;
                AttachWindow(GetWindow(this));
                HookRow(true);
                Sync(force: true);
            };
            Unloaded += (_, _) =>
            {
                _loaded = false;
                HookRow(false);
                AttachWindow(null);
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
            Sync(force: true);
        }

        private void OnWindowChanged() => Sync();

        private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            // 行内编辑/粘贴就地改写 Cells 后会通知 Cells 变更
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(TablePane.RowVm.Cells))
                Sync(force: true);
        }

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
    }
}
