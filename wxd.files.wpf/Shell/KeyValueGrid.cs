using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// HTTP 页签的键值网格（对齐 WinForms DataGridView 两列键值网格）：
    /// 可编辑模式默认带空尾行（输入即自动追加新行），行头点击选中整行后 Del 删整行，
    /// 只选单元格按 Del 清空该格；只读模式用于请求头/响应头展示。
    /// </summary>
    internal sealed class KeyValueGrid : UserControl
    {
        internal sealed class PairRow
        {
            public string Key { get; set; } = "";
            public string Value { get; set; } = "";
        }

        private sealed class RowUi
        {
            public required PairRow Row;
            public required Border Root;
            public required Border HeadCell;
            public required TextBlock HeadText;
            public required FrameworkElement KeyCell;
            public required FrameworkElement ValueCell;
            public required TextBox KeyEdit;
            public required TextBox ValueEdit;
        }

        private readonly bool _editable;
        private readonly bool _suggestKeys;
        private readonly bool _suggestValues;
        private readonly string _automationPrefix;
        private readonly List<PairRow> _rows = new();
        private readonly List<RowUi> _rowUis = new();
        private readonly StackPanel _rowsPanel = new() { Orientation = Orientation.Vertical };
        private readonly Border _headerBorder;
        private readonly Grid _headerGrid;
        private int _selectedRow = -1;
        private bool _hooked;

        public Func<string, string[]>? ValueSuggestions { get; set; }

        public KeyValueGrid(bool editable, bool suggestHeaders = false, string automationPrefix = "")
        {
            _editable = editable;
            _suggestKeys = suggestHeaders;
            _suggestValues = suggestHeaders;
            _automationPrefix = automationPrefix;
            Focusable = true;
            IsTabStop = false;
            SetResourceReference(BackgroundProperty, "Tk.Surface");

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _headerBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1) };
            _headerBorder.SetResourceReference(Border.BackgroundProperty, "Tk.Header");
            _headerBorder.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            _headerGrid = new Grid();
            _headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            _headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(35, GridUnitType.Star) });
            _headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(65, GridUnitType.Star) });
            AddHeaderCell("键", 1);
            AddHeaderCell("值", 2);
            _headerBorder.Child = _headerGrid;
            Grid.SetRow(_headerBorder, 0);
            root.Children.Add(_headerBorder);

            var scroll = new ScrollViewer
            {
                Content = _rowsPanel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false,
                Focusable = false
            };
            Grid.SetRow(scroll, 1);
            root.Children.Add(scroll);
            Content = root;

            PreviewKeyDown += OnPreviewKeyDown;
            if (_editable)
            {
                var sentinel = new PairRow();
                _rows.Add(sentinel);
                AddRowUi(sentinel);
                RefreshRowVisuals();
            }
            Loaded += (_, _) => { Theme.Changed -= OnThemeChanged; Theme.Changed += OnThemeChanged; ApplyThemeMetrics(); };
            Unloaded += (_, _) => Theme.Changed -= OnThemeChanged;
            ApplyThemeMetrics();
        }

        private void AddHeaderCell(string text, int col)
        {
            var border = new Border { BorderThickness = new Thickness(0, 0, 1, 1) };
            border.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            var tb = new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 4, 0)
            };
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            border.Child = tb;
            Grid.SetColumn(border, col);
            _headerGrid.Children.Add(border);
        }

        private void HookTheme()
        {
            if (_hooked) return;
            _hooked = true;
        }

        private void OnThemeChanged()
        {
            ApplyThemeMetrics();
            RefreshRowVisuals();
        }

        private void ApplyThemeMetrics()
        {
            double h = Theme.P.RowHeight;
            _headerBorder.Height = h + 4;
            foreach (var ui in _rowUis)
            {
                ui.Root.Height = h;
                ui.KeyEdit.Height = h;
                ui.ValueEdit.Height = h;
            }
        }

        public void SetPairs(IEnumerable<string[]> rows)
        {
            _rows.Clear();
            _rowsPanel.Children.Clear();
            _rowUis.Clear();
            _selectedRow = -1;
            foreach (var r in rows)
            {
                if (r == null) continue;
                var pair = new PairRow
                {
                    Key = r.Length > 0 ? r[0] ?? "" : "",
                    Value = r.Length > 1 ? r[1] ?? "" : ""
                };
                _rows.Add(pair);
                AddRowUi(pair);
            }
            if (_editable)
            {
                var sentinel = new PairRow();
                _rows.Add(sentinel);
                AddRowUi(sentinel);
            }
            RefreshRowVisuals();
            ApplyThemeMetrics();
        }

        public List<KeyValuePair<string, string>> GetPairs()
        {
            var pairs = new List<KeyValuePair<string, string>>();
            int count = _editable ? Math.Max(0, _rows.Count - 1) : _rows.Count;
            for (int i = 0; i < count; i++)
            {
                string key = (_rows[i].Key ?? "").Trim();
                if (key.Length == 0) continue;
                pairs.Add(new KeyValuePair<string, string>(key, _rows[i].Value ?? ""));
            }
            return pairs;
        }

        private void AddRowUi(PairRow pair)
        {
            var rootBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1) };
            rootBorder.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(35, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(65, GridUnitType.Star) });
            rootBorder.Child = grid;

            var headCell = new Border { BorderThickness = new Thickness(0, 0, 1, 0), Cursor = Cursors.Arrow };
            headCell.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            var headText = new TextBlock
            {
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                FontSize = Theme.CaptionSize
            };
            headText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            headText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            headText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            headCell.Child = headText;
            Grid.SetColumn(headCell, 0);
            grid.Children.Add(headCell);

            var keyEdit = MakeCellTextBox();
            var valueEdit = MakeCellTextBox();
            FrameworkElement keyCell;
            FrameworkElement valueCell;
            if (_editable && _suggestKeys)
            {
                var box = new SuggestBox(keyEdit, () => HttpToolPanel.CommonHeaderKeys);
                box.SetRowKeyProvider(() => pair.Key);
                keyCell = box;
            }
            else
            {
                keyCell = keyEdit;
            }
            if (_editable && _suggestValues)
            {
                var box = new SuggestBox(valueEdit, () => ValueSuggestions?.Invoke(pair.Key ?? "") ?? Array.Empty<string>());
                valueCell = box;
            }
            else
            {
                valueCell = valueEdit;
            }
            if (!_editable)
            {
                keyEdit.IsReadOnly = true;
                valueEdit.IsReadOnly = true;
                keyEdit.IsTabStop = false;
                valueEdit.IsTabStop = false;
            }

            WrapCell(keyCell, keyEdit, 1, grid, pair, isKey: true);
            WrapCell(valueCell, valueEdit, 2, grid, pair, isKey: false);

            // 实际取到单元格内真正的 TextBox（SuggestBox 包装后是内部 Edit）
            keyEdit = FindEdit(keyCell) ?? keyEdit;
            valueEdit = FindEdit(valueCell) ?? valueEdit;
            int rowIndex = _rows.Count - 1;
            if (!string.IsNullOrEmpty(_automationPrefix))
            {
                System.Windows.Automation.AutomationProperties.SetAutomationId(keyEdit, _automationPrefix + "Key" + rowIndex);
                System.Windows.Automation.AutomationProperties.SetAutomationId(valueEdit, _automationPrefix + "Value" + rowIndex);
            }
            keyEdit.Text = pair.Key;
            valueEdit.Text = pair.Value;
            keyEdit.GotKeyboardFocus += (_, _) => ClearRowSelection();
            valueEdit.GotKeyboardFocus += (_, _) => ClearRowSelection();
            int idx = _rows.IndexOf(pair);
            headCell.MouseLeftButtonDown += (_, e) =>
            {
                SelectRow(_rows.IndexOf(pair));
                e.Handled = true;
            };

            _rowsPanel.Children.Add(rootBorder);
            _rowUis.Add(new RowUi
            {
                Row = pair,
                Root = rootBorder,
                HeadCell = headCell,
                HeadText = headText,
                KeyCell = keyCell,
                ValueCell = valueCell,
                KeyEdit = keyEdit,
                ValueEdit = valueEdit
            });
        }

        private static TextBox? FindEdit(FrameworkElement element)
        {
            if (element is SuggestBox sb) return sb.Edit;
            if (element is TextBox tb) return tb;
            if (element is Border b && b.Child is Grid g)
                return g.Children.OfType<TextBox>().FirstOrDefault();
            return null;
        }

        private void WrapCell(FrameworkElement cell, TextBox edit, int col, Grid rowGrid, PairRow pair, bool isKey)
        {
            if (cell is SuggestBox sb)
            {
                sb.TextChanged = text =>
                {
                    if (isKey) pair.Key = text; else pair.Value = text;
                    OnCellEdited(pair);
                };
                sb.BindEdit(edit);
            }

            var border = new Border { BorderThickness = new Thickness(0, 0, 1, 0) };
            border.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            border.Child = cell;
            if (cell is TextBox tb)
            {
                tb.TextChanged += (_, _) =>
                {
                    if (isKey) pair.Key = tb.Text; else pair.Value = tb.Text;
                    OnCellEdited(pair);
                };
            }
            Grid.SetColumn(border, col);
            rowGrid.Children.Add(border);
        }

        private static TextBox MakeCellTextBox()
        {
            var tb = new TextBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(4, 0, 4, 0),
                MinHeight = 0,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            tb.SetResourceReference(FrameworkElement.StyleProperty, "TkInput");
            tb.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            tb.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            tb.SetResourceReference(TextBoxBase.CaretBrushProperty, "Tk.Text");
            tb.SetResourceReference(TextBoxBase.SelectionBrushProperty, "Tk.Selection");
            tb.SetResourceReference(TextBoxBase.SelectionTextBrushProperty, "Tk.SelectionText");
            tb.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            tb.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            // 输入框自身透出行的底色，不要铺 Surface
            tb.Background = Brushes.Transparent;
            return tb;
        }

        private void OnCellEdited(PairRow pair)
        {
            if (!_editable) return;
            if (_rows.Count == 0) return;
            if (ReferenceEquals(pair, _rows[_rows.Count - 1])
                && ((pair.Key ?? "").Length > 0 || (pair.Value ?? "").Length > 0))
            {
                var sentinel = new PairRow();
                _rows.Add(sentinel);
                AddRowUi(sentinel);
                ApplyThemeMetrics();
                RefreshRowVisuals();
            }
        }

        private void ClearRowSelection()
        {
            if (_selectedRow == -1) return;
            _selectedRow = -1;
            RefreshRowVisuals();
        }

        private void SelectRow(int index)
        {
            if (index < 0 || index >= _rows.Count) return;
            _selectedRow = index;
            Focus();
            RefreshRowVisuals();
        }

        private void RefreshRowVisuals()
        {
            var pSurface = TryBrush("Tk.Surface");
            var pZebra = TryBrush("Tk.Zebra");
            var pSelection = TryBrush("Tk.Selection");
            var pHeader = TryBrush("Tk.Header");
            var pText = TryBrush("Tk.Text");
            var pSelText = TryBrush("Tk.SelectionText");
            var pMuted = TryBrush("Tk.Muted");

            for (int i = 0; i < _rowUis.Count; i++)
            {
                var ui = _rowUis[i];
                bool selected = i == _selectedRow;
                Brush? bg = selected ? pSelection : (i % 2 == 1 ? pZebra : pSurface);
                if (bg != null) ui.Root.Background = bg;
                ui.HeadCell.Background = selected ? pSelection : pHeader;
                ui.HeadText.Foreground = selected ? pSelText : pMuted;
                ui.HeadText.Text = _editable && i == _rows.Count - 1 ? "*" : (i + 1).ToString();
                var fg = selected ? pSelText : pText;
                if (fg != null && _editable)
                {
                    ui.KeyEdit.Foreground = fg;
                    ui.ValueEdit.Foreground = fg;
                }
            }
        }

        private static Brush? TryBrush(string key)
            => Application.Current?.TryFindResource(key) as Brush;

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Delete || !_editable) return;
            if (_selectedRow >= 0 && _selectedRow < _rows.Count)
            {
                if (_selectedRow == _rows.Count - 1) { e.Handled = true; return; }
                RemoveRow(_selectedRow);
                e.Handled = true;
                return;
            }
            if (Keyboard.FocusedElement is TextBox tb)
            {
                tb.Text = "";
                e.Handled = true;
            }
        }

        private void RemoveRow(int index)
        {
            if (index < 0 || index >= _rows.Count) return;
            _rows.RemoveAt(index);
            _rowsPanel.Children.RemoveAt(index);
            _rowUis.RemoveAt(index);
            _selectedRow = -1;
            RefreshRowVisuals();
        }

        /// <summary>可下拉的单元格输入框：聚焦 200ms 后自动展开候选，输入按前缀过滤，可自由输入。</summary>
        private sealed class SuggestBox : Grid
        {
            private readonly TextBox _edit;
            private readonly Func<string[]> _itemsProvider;
            private readonly Popup _popup;
            private readonly ListBox _list;
            private readonly Border _popupBorder;
            private bool _settingText;
            private DispatcherTimer? _openTimer;

            public TextBox Edit => _edit;
            public Action<string>? TextChanged { get; set; }
            public Func<string>? RowKeyProvider { get; set; }

            public SuggestBox(TextBox edit, Func<string[]> itemsProvider)
            {
                _edit = edit;
                _itemsProvider = itemsProvider;
                Children.Add(_edit);

                _list = new ListBox
                {
                    Focusable = false,
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    MaxHeight = 200
                };
                _list.SetResourceReference(FrameworkElement.StyleProperty, "TkList");
                _popupBorder = new Border
                {
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(2),
                    Child = _list
                };
                _popupBorder.SetResourceReference(Border.BackgroundProperty, "Tk.PopupSurface");
                _popupBorder.SetResourceReference(Border.BorderBrushProperty, "Tk.PopupBorder");
                _popup = new Popup
                {
                    Child = _popupBorder,
                    Placement = PlacementMode.Bottom,
                    PlacementTarget = _edit,
                    StaysOpen = false,
                    AllowsTransparency = true,
                    Focusable = false,
                    IsOpen = false
                };
                Children.Add(_popup);

                _edit.GotKeyboardFocus += (_, _) => ScheduleAutoOpen();
                _edit.TextChanged += (_, _) =>
                {
                    if (!_settingText) TextChanged?.Invoke(_edit.Text);
                    if (_edit.IsKeyboardFocused && !_settingText)
                        RefreshAndShow(prefixFilter: true);
                };
                _edit.PreviewKeyDown += OnEditKeyDown;
                _list.MouseLeftButtonUp += (_, _) => CommitSelection();
            }

            public void SetRowKeyProvider(Func<string> provider) => RowKeyProvider = provider;
            public void BindEdit(TextBox edit) { }

            public void SetText(string text, bool fireChanged)
            {
                _settingText = !fireChanged;
                try { _edit.Text = text; }
                finally { _settingText = false; }
            }

            private void ScheduleAutoOpen()
            {
                _openTimer?.Stop();
                _openTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                _openTimer.Tick += (_, _) =>
                {
                    _openTimer?.Stop();
                    if (_edit.IsKeyboardFocused && !_popup.IsOpen)
                        RefreshAndShow(prefixFilter: false);
                };
                _openTimer.Start();
            }

            private void RefreshAndShow(bool prefixFilter)
            {
                var all = _itemsProvider() ?? Array.Empty<string>();
                if (all.Length == 0)
                {
                    _popup.IsOpen = false;
                    return;
                }
                string prefix = prefixFilter ? (_edit.Text ?? "") : "";
                var filtered = prefix.Length == 0
                    ? all
                    : all.Where(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (filtered.Length == 0)
                {
                    _popup.IsOpen = false;
                    return;
                }
                _list.Items.Clear();
                foreach (var item in filtered) _list.Items.Add(item);
                _list.SelectedIndex = -1;
                _popupBorder.Width = Math.Max(_edit.ActualWidth, 160);
                _popup.IsOpen = true;
            }

            private void OnEditKeyDown(object sender, KeyEventArgs e)
            {
                if (!_popup.IsOpen)
                {
                    if (e.Key == Key.Down && _edit.IsKeyboardFocused)
                    {
                        RefreshAndShow(prefixFilter: false);
                        e.Handled = true;
                    }
                    return;
                }
                if (e.Key == Key.Down)
                {
                    if (_list.Items.Count > 0)
                        _list.SelectedIndex = Math.Min(_list.Items.Count - 1, _list.SelectedIndex + 1);
                    e.Handled = true;
                }
                else if (e.Key == Key.Up)
                {
                    if (_list.Items.Count > 0)
                        _list.SelectedIndex = Math.Max(0, _list.SelectedIndex - 1);
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter)
                {
                    CommitSelection();
                    e.Handled = true;
                }
                else if (e.Key == Key.Escape)
                {
                    _popup.IsOpen = false;
                    e.Handled = true;
                }
            }

            private void CommitSelection()
            {
                if (_list.SelectedItem is string item)
                {
                    _settingText = true;
                    try
                    {
                        _edit.Text = item;
                        _edit.CaretIndex = item.Length;
                    }
                    finally { _settingText = false; }
                    TextChanged?.Invoke(item);
                }
                _popup.IsOpen = false;
                _edit.Focus();
            }
        }
    }
}
