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
            /// <summary>0 普通行，1 上一行的子字段（缩进显示，组体时嵌一层）。</summary>
            public int Depth { get; set; }
            /// <summary>宿主塞的行附注（HTTP 页放值的 JSON 类型），网格本身不看内容。</summary>
            public object? Tag { get; set; }
            /// <summary>仅 allowFile 模式有意义：该行值是本地文件路径，按文件段发送。</summary>
            public bool IsFile { get; set; }
        }

        /// <summary>网格行数据：给 SetRows/GetRows 用，带层级与附注。</summary>
        public readonly struct RowData
        {
            public RowData(string key, string value, int depth = 0, object? tag = null, bool isFile = false)
            {
                Key = key;
                Value = value;
                Depth = depth;
                Tag = tag;
                IsFile = isFile;
            }

            public string Key { get; }
            public string Value { get; }
            public int Depth { get; }
            public object? Tag { get; }
            public bool IsFile { get; }
        }

        private sealed class RowUi
        {
            public required PairRow Row;
            public required Border Root;
            public required Border HeadCell;
            public required TextBlock HeadText;
            public required Border KeyCellHost;
            public required FrameworkElement KeyCell;
            public required FrameworkElement ValueCell;
            public required TextBox KeyEdit;
            public required TextBox ValueEdit;
            public ComboBox? TypeBox;
            public Button? BrowseBtn;
            public Border? TypeCell;
        }

        private readonly bool _editable;
        private readonly bool _suggestKeys;
        private readonly bool _suggestValues;
        private readonly bool _allowFile;
        private readonly string _automationPrefix;
        private readonly List<PairRow> _rows = new();
        private readonly List<RowUi> _rowUis = new();
        private readonly StackPanel _rowsPanel = new() { Orientation = Orientation.Vertical };
        private readonly Border _headerBorder;
        private readonly Grid _headerGrid;
        private Border? _headerTypeCell;
        private bool _typeColumnVisible;
        private int _selectedRow = -1;
        private bool _hooked;
        private bool _loading;

        public Func<string, string[]>? ValueSuggestions { get; set; }

        /// <summary>行内容变化（改键值、增删行、切段类型）后通知宿主，程序回填期间不触发。</summary>
        public event Action? RowsChanged;

        public KeyValueGrid(bool editable, bool suggestHeaders = false, string automationPrefix = "", bool allowFile = false)
        {
            _editable = editable;
            _suggestKeys = suggestHeaders;
            _suggestValues = suggestHeaders;
            _automationPrefix = automationPrefix;
            _allowFile = allowFile;
            _typeColumnVisible = allowFile;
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
            _headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(_allowFile ? 30 : 35, GridUnitType.Star) });
            _headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(_allowFile ? 45 : 65, GridUnitType.Star) });
            if (_allowFile) _headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TypeColumnWidth) });
            AddHeaderCell("键", 1);
            AddHeaderCell("值", 2);
            if (_allowFile) _headerTypeCell = AddHeaderCell("段类型", 3);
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

        private Border AddHeaderCell(string text, int col)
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
            return border;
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

        /// <summary>
        /// 段类型列里的下拉/按钮按样式最小高度是 ButtonHeight，行高若还用表格行高，
        /// 控件会顶出行框、和行间线叠在一起，所以带文件列的网格行要按控件高度让位。
        /// </summary>
        private double RowHeightPx()
            => _typeColumnVisible ? Math.Max(Theme.P.RowHeight, Theme.P.ButtonHeight + 4) : Theme.P.RowHeight;

        private void ApplyThemeMetrics()
        {
            double h = RowHeightPx();
            double ctl = Theme.P.ButtonHeight;
            _headerBorder.Height = h + 4;
            foreach (var ui in _rowUis)
            {
                ui.Root.Height = h;
                ui.KeyEdit.Height = h;
                ui.ValueEdit.Height = h;
                if (ui.TypeBox != null) ui.TypeBox.Height = ctl;
                if (ui.BrowseBtn != null) ui.BrowseBtn.Height = ctl;
            }
        }

        public void SetPairs(IEnumerable<string[]> rows)
            => SetRows(rows.Where(r => r != null)
                .Select(r => new RowData(r.Length > 0 ? r[0] ?? "" : "", r.Length > 1 ? r[1] ?? "" : ""))
                .ToList());

        /// <summary>带层级地重填网格；可编辑模式照例补一个空尾行。</summary>
        public void SetRows(IReadOnlyList<RowData> rows)
        {
            _rows.Clear();
            _rowsPanel.Children.Clear();
            _rowUis.Clear();
            _selectedRow = -1;
            // 赋值单元格会走 TextChanged，不挡住就会每行后头插一个空尾行，层级也跟着错
            _loading = true;
            try
            {
                foreach (var r in rows)
                {
                    var pair = new PairRow
                    {
                        Key = r.Key ?? "",
                        Value = r.Value ?? "",
                        Depth = Math.Max(0, r.Depth),
                        Tag = r.Tag,
                        IsFile = r.IsFile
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
            }
            finally { _loading = false; }
            RefreshRowVisuals();
            ApplyThemeMetrics();
        }

        public List<KeyValuePair<string, string>> GetPairs()
        {
            var pairs = new List<KeyValuePair<string, string>>();
            foreach (var row in GetRows()) pairs.Add(new KeyValuePair<string, string>(row.Key, row.Value));
            return pairs;
        }

        /// <summary>当前行（含层级与附注），空键行跳过，可编辑模式丢掉尾行。</summary>
        public List<RowData> GetRows()
        {
            var rows = new List<RowData>();
            int count = _editable ? Math.Max(0, _rows.Count - 1) : _rows.Count;
            for (int i = 0; i < count; i++)
            {
                string key = (_rows[i].Key ?? "").Trim();
                if (key.Length == 0) continue;
                rows.Add(new RowData(key, _rows[i].Value ?? "", _rows[i].Depth, _rows[i].Tag, _rows[i].IsFile));
            }
            return rows;
        }

        private void AddRowUi(PairRow pair)
        {
            var rootBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1) };
            rootBorder.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(_allowFile ? 30 : 35, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(_allowFile ? 45 : 65, GridUnitType.Star) });
            if (_allowFile) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TypeColWidth()) });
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

            var keyHost = WrapCell(keyCell, keyEdit, 1, grid, pair, isKey: true);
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
            var rowUi = new RowUi
            {
                Row = pair,
                Root = rootBorder,
                HeadCell = headCell,
                HeadText = headText,
                KeyCellHost = keyHost,
                KeyCell = keyCell,
                ValueCell = valueCell,
                KeyEdit = keyEdit,
                ValueEdit = valueEdit
            };
            if (_allowFile) AddTypeCell(grid, pair, _rows.Count - 1, rowUi);
            _rowUis.Add(rowUi);
        }

        /// <summary>段类型列宽：下拉「文本/文件」+ 浏览按钮。</summary>
        private const double TypeColumnWidth = 124;

        private double TypeColWidth() => _typeColumnVisible ? TypeColumnWidth : 0;

        /// <summary>
        /// 只有 multipart 用得上段类型列，其他形态显示出来是干扰，所以按形态收起整列。
        /// 列收起时数据不动：文件段标记留着，切回 multipart 还能接着用。
        /// </summary>
        internal void SetTypeColumnVisible(bool visible)
        {
            if (!_allowFile || _typeColumnVisible == visible) return;
            _typeColumnVisible = visible;
            if (_headerTypeCell != null) _headerTypeCell.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (_headerGrid.ColumnDefinitions.Count > 3)
                _headerGrid.ColumnDefinitions[3].Width = new GridLength(visible ? TypeColumnWidth : 0);
            foreach (var ui in _rowUis)
            {
                if (ui.TypeCell != null) ui.TypeCell.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                if (ui.Root.Child is Grid g && g.ColumnDefinitions.Count > 3)
                    g.ColumnDefinitions[3].Width = new GridLength(visible ? TypeColumnWidth : 0);
            }
            ApplyThemeMetrics();
        }

        /// <summary>多段式提交用的行类型：文本段直接取值，文件段取路径并按文件上传。</summary>
        private void AddTypeCell(Grid rowGrid, PairRow pair, int rowIndex, RowUi ui)
        {
            double ctl = Theme.P.ButtonHeight;
            var host = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(3, 0, 7, 0)
            };
            var type = new ComboBox
            {
                Width = 66,
                Height = ctl,
                ItemsSource = new[] { "文本", "文件" }
            };
            type.SetResourceReference(FrameworkElement.StyleProperty, "TkCombo");
            System.Windows.Automation.AutomationProperties.SetAutomationId(type, _automationPrefix + "Type" + rowIndex);
            type.SelectedIndex = pair.IsFile ? 1 : 0;
            type.SelectionChanged += (_, _) =>
            {
                if (_loading) return;
                pair.IsFile = type.SelectedIndex == 1;
                if (pair.IsFile && pair.Value.Length == 0) BrowseFile(pair);
                else { RefreshRowVisuals(); RowsChanged?.Invoke(); }
            };

            var browse = new Button
            {
                Content = "浏览",
                Width = 40,
                Height = ctl,
                Margin = new Thickness(4, 0, 0, 0),
                Padding = new Thickness(0),
                ToolTip = "选择文件（值填路径也可以）"
            };
            browse.SetResourceReference(FrameworkElement.StyleProperty, "TkGhostButton");
            System.Windows.Automation.AutomationProperties.SetAutomationId(browse, _automationPrefix + "Browse" + rowIndex);
            browse.Click += (_, _) =>
            {
                if (type.SelectedIndex != 1) type.SelectedIndex = 1;
                else BrowseFile(pair);
            };

            host.Children.Add(type);
            host.Children.Add(browse);
            var cell = new Border { BorderThickness = new Thickness(0, 0, 0, 0), Child = host };
            Grid.SetColumn(cell, 3);
            rowGrid.Children.Add(cell);
            ui.TypeBox = type;
            ui.BrowseBtn = browse;
            ui.TypeCell = cell;
            if (!_typeColumnVisible) cell.Visibility = Visibility.Collapsed;
        }

        private void BrowseFile(PairRow pair)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择要上传的文件",
                CheckFileExists = true,
                Multiselect = false
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            {
                pair.Value = dialog.FileName;
                var ui = _rowUis.FirstOrDefault(u => ReferenceEquals(u.Row, pair));
                // 赋值走 TextChanged，OnCellEdited 里已经通知过宿主，这里不再重复触发
                if (ui != null) ui.ValueEdit.Text = dialog.FileName;
            }
            RefreshRowVisuals();
        }

        private static TextBox? FindEdit(FrameworkElement element)
        {
            if (element is SuggestBox sb) return sb.Edit;
            if (element is TextBox tb) return tb;
            if (element is Border b && b.Child is Grid g)
                return g.Children.OfType<TextBox>().FirstOrDefault();
            return null;
        }

        private Border WrapCell(FrameworkElement cell, TextBox edit, int col, Grid rowGrid, PairRow pair, bool isKey)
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
            return border;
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
            if (!_editable || _loading) return;
            RowsChanged?.Invoke();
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

        /// <summary>子行键列缩进，和父行一眼分开。</summary>
        private const double ChildIndent = 16;

        private void RefreshRowVisuals()
        {
            var pSurface = TryBrush("Tk.Surface");
            var pZebra = TryBrush("Tk.Zebra");
            var pSelection = TryBrush("Tk.Selection");
            var pHeader = TryBrush("Tk.Header");
            var pText = TryBrush("Tk.Text");
            var pSelText = TryBrush("Tk.SelectionText");
            var pMuted = TryBrush("Tk.Muted");
            var pLine = TryBrush("Tk.GridLine");

            int band = -1;
            for (int i = 0; i < _rowUis.Count; i++)
            {
                var ui = _rowUis[i];
                int depth = _rows[i].Depth;
                bool group = depth == 0 && i + 1 < _rows.Count && _rows[i + 1].Depth > 0;
                if (depth == 0) band++;
                bool selected = i == _selectedRow;
                // 隔行按分组走，父行和它的子行同色，否则一组被拆成两截
                Brush? bg = selected ? pSelection : (band % 2 == 1 ? pZebra : pSurface);
                if (bg != null) ui.Root.Background = bg;
                ui.HeadCell.Background = selected ? pSelection : pHeader;
                ui.HeadCell.BorderBrush = pLine ?? ui.HeadCell.BorderBrush;
                ui.HeadText.Foreground = selected ? pSelText : pMuted;
                ui.HeadText.Text = _editable && i == _rows.Count - 1 ? "*"
                    : depth > 0 ? "└" : (band + 1).ToString();
                ui.KeyCellHost.Padding = depth > 0 ? new Thickness(ChildIndent, 0, 0, 0) : new Thickness(0);
                ui.KeyCellHost.BorderThickness = depth > 0
                    ? new Thickness(1, 0, 1, 0)
                    : new Thickness(0, 0, 1, 0);
                ui.KeyCellHost.BorderBrush = pLine ?? ui.KeyCellHost.BorderBrush;
                ui.KeyEdit.FontWeight = group ? FontWeights.SemiBold : FontWeights.Normal;
                var fg = selected ? pSelText : pText;
                if (fg != null && _editable)
                {
                    ui.KeyEdit.Foreground = fg;
                    ui.ValueEdit.Foreground = fg;
                }
                if (_allowFile && _rows[i].IsFile)
                {
                    // 路径长到列宽装不下，悬停看全文
                    ui.ValueEdit.ToolTip = (_rows[i].Value ?? "").Trim();
                    if (!selected)
                    {
                        // 文件段路径不存在就标红，发出去之前看得见
                        string path = (_rows[i].Value ?? "").Trim();
                        bool missing = path.Length == 0 || !System.IO.File.Exists(path);
                        var danger = missing ? TryBrush("Tk.DangerFg") : null;
                        if (danger != null) ui.ValueEdit.Foreground = danger;
                    }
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
            int last = index;
            while (last + 1 < _rows.Count && _rows[last + 1].Depth > 0) last++;
            int count = last - index + 1;
            _rows.RemoveRange(index, count);
            for (int i = 0; i < count; i++)
            {
                _rowsPanel.Children.RemoveAt(index);
                _rowUis.RemoveAt(index);
            }
            _selectedRow = -1;
            RefreshRowVisuals();
            RowsChanged?.Invoke();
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
