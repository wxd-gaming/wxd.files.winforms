using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 数据库结果网格：表头与数据行分离，横向滚动同步；整行纯色平铺选中（无斑马纹/渐变），
    /// NULL 以斜体 Muted 显示，长文本截断并用 ToolTip 展示全文；首列固定为 # 行号列，
    /// 列头显示列名与类型；支持本地搜索过滤、排序（本地或交给宿主走服务端）与复制。
    /// </summary>
    public sealed class DbResultGrid : UserControl
    {
        private const double MinColWidth = 72;
        private const double MaxColWidth = 380;
        private const double RowNumberColWidth = 46;

        private readonly Border _headerHost;
        private readonly ScrollViewer _headerScroll;
        private readonly StackPanel _headerPanel;
        private readonly ScrollViewer _bodyScroll;
        private readonly StackPanel _rowsPanel;
        private readonly Border _messageHost;
        private readonly TextBlock _messageText;
        private readonly List<Border> _rowBorders = new();
        private readonly List<List<TextBlock>> _rowCells = new();
        private readonly List<TextBlock> _headerNames = new();
        private readonly List<int> _view = new();
        private DbQueryResult? _result;
        private List<DbGridColumn> _columns = new();
        private double[] _columnWidths = Array.Empty<double>();
        private int _selectedRow = -1;
        private int _contextColumn = -1;
        private int _sortColumn = -1;
        private bool _sortAscending = true;
        private string _filter = "";
        private bool _themeHooked;

        public DbResultGrid()
        {
            SetResourceReference(BackgroundProperty, "Tk.Surface");
            Focusable = true;
            SnapsToDevicePixels = true;

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _headerHost = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                ClipToBounds = true,
                Visibility = Visibility.Collapsed
            };
            _headerHost.SetResourceReference(Border.BackgroundProperty, "Tk.Header");
            _headerHost.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            _headerScroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false,
                Focusable = false
            };
            _headerPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            _headerScroll.Content = _headerPanel;
            _headerHost.Child = _headerScroll;
            Grid.SetRow(_headerHost, 0);
            root.Children.Add(_headerHost);

            var bodyArea = new Grid();
            Grid.SetRow(bodyArea, 1);
            root.Children.Add(bodyArea);

            _bodyScroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                CanContentScroll = false,
                Focusable = false
            };
            _bodyScroll.SetResourceReference(BackgroundProperty, "Tk.Surface");
            _rowsPanel = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            _bodyScroll.Content = _rowsPanel;
            _bodyScroll.ScrollChanged += OnBodyScrollChanged;
            bodyArea.Children.Add(_bodyScroll);

            _messageHost = new Border
            {
                Background = Brushes.Transparent,
                IsHitTestVisible = false,
                Visibility = Visibility.Visible
            };
            _messageText = new TextBlock
            {
                Text = "暂无结果",
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(24)
            };
            _messageText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _messageText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _messageText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            _messageHost.Child = _messageText;
            bodyArea.Children.Add(_messageHost);

            Content = root;

            ContextMenu = BuildContextMenu();
            ContextMenuOpening += OnContextMenuOpening;
            PreviewKeyDown += OnPreviewKeyDown;
            Loaded += (_, _) => HookTheme();
            Unloaded += (_, _) => UnhookTheme();
        }

        /// <summary>当前结果集（即使没有数据行也保留，供导出使用）。</summary>
        internal DbQueryResult? Result => _result;

        /// <summary># 行号列的起始值（表数据分页时传当前页首行序号）。</summary>
        internal int RowNumberBase { get; set; } = 1;

        /// <summary>true：列头点击在本地排序；false：列头点击只抛 HeaderClicked，由宿主走服务端排序。</summary>
        internal bool ClientSort { get; set; }

        internal int SelectedRowIndex => _selectedRow;

        internal object?[]? SelectedRow
        {
            get
            {
                if (_result == null || _selectedRow < 0 || _selectedRow >= _view.Count) return null;
                int index = _view[_selectedRow];
                return index >= 0 && index < _result.Rows.Count ? _result.Rows[index] : null;
            }
        }

        /// <summary>列头被点击（仅在 ClientSort=false 时抛给宿主）。</summary>
        internal event Action<int>? HeaderClicked;

        /// <summary>右键菜单请求按列排序（仅在 ClientSort=false 时抛给宿主）。</summary>
        internal event Action<int, bool>? SortRequested;

        /// <summary>本地搜索：按格式化后的单元格文本做不区分大小写的子串匹配。</summary>
        internal string Filter
        {
            get => _filter;
            set
            {
                string text = value ?? "";
                if (string.Equals(_filter, text, StringComparison.Ordinal)) return;
                _filter = text;
                if (_result != null && _result.HasResultSet && _result.Rows.Count > 0)
                    RenderResult();
            }
        }

        private ContextMenu BuildContextMenu()
        {
            var menu = new ContextMenu();
            menu.Items.Add(MakeMenuItem("升序排序", () => RequestSort(ascending: true)));
            menu.Items.Add(MakeMenuItem("降序排序", () => RequestSort(ascending: false)));
            menu.Items.Add(new Separator());
            menu.Items.Add(MakeMenuItem("复制选中行", CopySelectedRow));
            menu.Items.Add(MakeMenuItem("复制当前全部", CopyAllRows));
            return menu;
        }

        private static MenuItem MakeMenuItem(string text, Action run)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => run();
            return item;
        }

        private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (ContextMenu == null) return;
            foreach (object? item in ContextMenu.Items)
            {
                if (item is MenuItem mi && (Equals(mi.Header, "升序排序") || Equals(mi.Header, "降序排序")))
                    mi.IsEnabled = _contextColumn >= 0;
            }
        }

        private void RequestSort(bool ascending)
        {
            if (_contextColumn < 0) return;
            if (ClientSort)
            {
                _sortColumn = _contextColumn;
                _sortAscending = ascending;
                RenderResult();
                return;
            }
            SortRequested?.Invoke(_contextColumn, ascending);
        }

        private void HookTheme()
        {
            if (_themeHooked) return;
            _themeHooked = true;
            Theme.Changed += OnThemeChanged;
        }

        private void UnhookTheme()
        {
            if (!_themeHooked) return;
            _themeHooked = false;
            Theme.Changed -= OnThemeChanged;
        }

        private void OnThemeChanged()
        {
            if (_result != null && _result.HasResultSet && _result.Rows.Count > 0)
                RenderResult();
            else
                UpdateMessageMetrics();
        }

        private void UpdateMessageMetrics()
        {
            if (_messageText != null)
                _messageText.FontSize = Theme.BodySize;
        }

        private void OnBodyScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (Math.Abs(_headerScroll.HorizontalOffset - _bodyScroll.HorizontalOffset) > 0.1)
                _headerScroll.ScrollToHorizontalOffset(_bodyScroll.HorizontalOffset);
        }

        internal void ShowMessage(string text) => ShowMessageCore(text, keepResult: false);

        private void ShowMessageCore(string text, bool keepResult)
        {
            if (!keepResult)
            {
                _result = null;
                _columns = new List<DbGridColumn>();
            }
            _selectedRow = -1;
            _contextColumn = -1;
            _headerHost.Visibility = Visibility.Collapsed;
            _bodyScroll.Visibility = Visibility.Collapsed;
            _rowsPanel.Children.Clear();
            _headerPanel.Children.Clear();
            _headerNames.Clear();
            _rowBorders.Clear();
            _rowCells.Clear();
            _view.Clear();
            _columnWidths = Array.Empty<double>();
            _messageText.Text = text ?? "";
            UpdateMessageMetrics();
            _messageHost.Visibility = Visibility.Visible;
        }

        internal void SetResult(DbQueryResult? result, IReadOnlyList<DbGridColumn>? columns = null)
        {
            _result = result;
            _sortColumn = -1;
            _sortAscending = true;
            if (result == null || !result.HasResultSet)
            {
                ShowMessageCore(result != null && result.AffectedRows >= 0
                    ? "执行成功，未返回结果集"
                    : "暂无结果", keepResult: true);
                return;
            }
            _columns = BuildColumns(result, columns);
            if (result.Rows.Count == 0)
            {
                ShowMessageCore("查询成功，无数据", keepResult: true);
                return;
            }
            RenderResult();
        }

        private static List<DbGridColumn> BuildColumns(DbQueryResult result, IReadOnlyList<DbGridColumn>? columns)
        {
            var list = new List<DbGridColumn>(result.Columns.Count);
            for (int c = 0; c < result.Columns.Count; c++)
            {
                string name = result.Columns[c].Name;
                string type = result.Columns[c].DataType ?? "";
                bool pk = false;
                if (columns != null)
                {
                    foreach (var meta in columns)
                    {
                        if (!string.Equals(meta.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!string.IsNullOrEmpty(meta.Type)) type = meta.Type;
                        pk = meta.IsPrimaryKey;
                        break;
                    }
                }
                list.Add(new DbGridColumn { Name = name, Type = type, IsPrimaryKey = pk });
            }
            return list;
        }

        internal void SetSortIndicator(int column, bool ascending)
        {
            _sortColumn = column;
            _sortAscending = ascending;
            UpdateHeaderIndicators();
        }

        internal void ClearSortIndicator()
        {
            _sortColumn = -1;
            UpdateHeaderIndicators();
        }

        private void UpdateHeaderIndicators()
        {
            for (int c = 0; c < _headerNames.Count && c < _columns.Count; c++)
            {
                string indicator = c == _sortColumn ? (_sortAscending ? "  ▲" : "  ▼") : "";
                _headerNames[c].Text = _columns[c].Name + indicator;
            }
        }

        private void BuildView()
        {
            _view.Clear();
            if (_result == null) return;
            string filter = _filter.Trim();
            for (int r = 0; r < _result.Rows.Count; r++)
            {
                if (filter.Length == 0 || RowMatches(_result.Rows[r], filter))
                    _view.Add(r);
            }
            if (ClientSort && _sortColumn >= 0 && _sortColumn < _columns.Count)
            {
                int column = _sortColumn;
                bool ascending = _sortAscending;
                _view.Sort((a, b) =>
                {
                    int cmp = CompareValues(ValueAt(_result.Rows[a], column), ValueAt(_result.Rows[b], column));
                    return ascending ? cmp : -cmp;
                });
            }
        }

        private bool RowMatches(object?[] row, string filter)
        {
            if (_result == null) return false;
            for (int c = 0; c < _result.Columns.Count; c++)
            {
                object? value = ValueAt(row, c);
                string text = DbValueFormatter.IsNull(value) ? "NULL" : DbValueFormatter.Format(value);
                if (text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static object? ValueAt(object?[] row, int column)
            => column >= 0 && column < row.Length ? row[column] : null;

        private static int CompareValues(object? a, object? b)
        {
            bool aNull = DbValueFormatter.IsNull(a);
            bool bNull = DbValueFormatter.IsNull(b);
            if (aNull || bNull) return aNull && bNull ? 0 : (aNull ? -1 : 1);
            if (a is byte[] ba && b is byte[] bb)
            {
                int len = Math.Min(ba.Length, bb.Length);
                for (int i = 0; i < len; i++)
                {
                    int cmp = ba[i].CompareTo(bb[i]);
                    if (cmp != 0) return cmp;
                }
                return ba.Length.CompareTo(bb.Length);
            }
            if (IsNumeric(a) && IsNumeric(b))
            {
                try
                {
                    return Convert.ToDecimal(a, CultureInfo.InvariantCulture)
                        .CompareTo(Convert.ToDecimal(b, CultureInfo.InvariantCulture));
                }
                catch { }
            }
            if (a is DateTime da && b is DateTime db) return da.CompareTo(db);
            if (a is bool boola && b is bool boolb) return boola.CompareTo(boolb);
            return string.Compare(DbValueFormatter.Format(a), DbValueFormatter.Format(b),
                StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsNumeric(object? value)
            => value is byte or sbyte or short or ushort or int or uint or long or ulong
                or float or double or decimal;

        private void RenderResult()
        {
            if (_result == null || !_result.HasResultSet) return;
            BuildView();
            if (_view.Count == 0)
            {
                ShowMessageCore(_filter.Trim().Length > 0 ? "没有匹配搜索条件的行" : "查询成功，无数据", keepResult: true);
                return;
            }
            _headerHost.Visibility = Visibility.Visible;
            _bodyScroll.Visibility = Visibility.Visible;
            _messageHost.Visibility = Visibility.Collapsed;
            _headerPanel.Children.Clear();
            _rowsPanel.Children.Clear();
            _headerNames.Clear();
            _rowBorders.Clear();
            _rowCells.Clear();
            _selectedRow = -1;
            _contextColumn = -1;

            double rowHeight = Theme.P.RowHeight + 4;
            bool hasTypes = false;
            foreach (var col in _columns)
                if (!string.IsNullOrEmpty(col.Type)) { hasTypes = true; break; }
            double headerHeight = hasTypes ? Theme.P.RowHeight + 16 : Theme.P.RowHeight + 6;
            _headerHost.Height = headerHeight;
            _columnWidths = ComputeColumnWidths(_result);

            double totalWidth = RowNumberColWidth;
            foreach (double w in _columnWidths) totalWidth += w;
            _headerPanel.Width = totalWidth;
            _rowsPanel.Width = totalWidth;

            _headerPanel.Children.Add(MakeHeaderCell("#", null, false, RowNumberColWidth, headerHeight, -1));
            for (int c = 0; c < _columns.Count; c++)
                _headerPanel.Children.Add(MakeHeaderCell(_columns[c].Name,
                    _columns[c].IsPrimaryKey && !string.IsNullOrEmpty(_columns[c].Type)
                        ? _columns[c].Type + " · PK"
                        : _columns[c].Type,
                    _columns[c].IsPrimaryKey, _columnWidths[c], headerHeight, c));

            for (int v = 0; v < _view.Count; v++)
            {
                int viewIndex = v;
                int rowIndex = _view[v];
                object?[] row = _result.Rows[rowIndex];
                var rowBorder = new Border
                {
                    Height = rowHeight,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Cursor = Cursors.Arrow
                };
                rowBorder.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
                rowBorder.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
                rowBorder.MouseLeftButtonDown += (_, _) => SelectRow(viewIndex);
                var cellsPanel = new StackPanel { Orientation = Orientation.Horizontal };
                var texts = new List<TextBlock>(_columns.Count);

                var numberCell = new Border
                {
                    Width = RowNumberColWidth,
                    BorderThickness = new Thickness(0, 0, 1, 0)
                };
                numberCell.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
                var numberText = new TextBlock
                {
                    Text = (RowNumberBase + rowIndex).ToString(CultureInfo.InvariantCulture),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(4, 0, 8, 0)
                };
                numberText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                numberText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
                numberText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                numberCell.Child = numberText;
                cellsPanel.Children.Add(numberCell);

                for (int c = 0; c < _columns.Count; c++)
                {
                    int column = c;
                    object? value = ValueAt(row, c);
                    bool isNull = DbValueFormatter.IsNull(value);
                    string formatted = isNull ? "NULL" : DbValueFormatter.Format(value);
                    var cell = new Border
                    {
                        Width = _columnWidths[c],
                        BorderThickness = new Thickness(0, 0, 1, 0)
                    };
                    cell.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
                    cell.MouseRightButtonDown += (_, e) =>
                    {
                        _contextColumn = column;
                        SelectRow(viewIndex);
                        e.Handled = false;
                    };
                    var tb = new TextBlock
                    {
                        Text = formatted,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        TextWrapping = TextWrapping.NoWrap,
                        FontStyle = isNull ? FontStyles.Italic : FontStyles.Normal,
                        Margin = new Thickness(6, 0, 6, 0),
                        Tag = isNull
                    };
                    tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontMono");
                    tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeMono");
                    tb.SetResourceReference(TextBlock.ForegroundProperty, isNull ? "Tk.Muted" : "Tk.Text");
                    if (formatted.Length > 60) tb.ToolTip = formatted;
                    cell.Child = tb;
                    cellsPanel.Children.Add(cell);
                    texts.Add(tb);
                }
                rowBorder.Child = cellsPanel;
                _rowsPanel.Children.Add(rowBorder);
                _rowBorders.Add(rowBorder);
                _rowCells.Add(texts);
            }

            _bodyScroll.ScrollToHome();
            _headerScroll.ScrollToHorizontalOffset(0);
        }

        private Border MakeHeaderCell(string name, string? type, bool isPrimaryKey, double width, double height, int column)
        {
            var cell = new Border
            {
                Width = width,
                Height = height,
                BorderThickness = new Thickness(0, 0, 1, 0),
                Background = Brushes.Transparent
            };
            cell.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            var stack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0)
            };
            var nameText = new TextBlock
            {
                Text = name,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            nameText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            nameText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            nameText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            stack.Children.Add(nameText);
            if (!string.IsNullOrEmpty(type))
            {
                var typeText = new TextBlock
                {
                    Text = type,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                typeText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                typeText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                typeText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
                stack.Children.Add(typeText);
            }
            cell.Child = stack;
            if (column >= 0)
            {
                _headerNames.Add(nameText);
                bool clickable = ClientSort || HeaderClicked != null;
                if (clickable)
                {
                    cell.Cursor = Cursors.Hand;
                    cell.MouseLeftButtonUp += (_, e) =>
                    {
                        e.Handled = true;
                        OnHeaderClick(column);
                    };
                }
                cell.MouseRightButtonDown += (_, _) => { _contextColumn = column; };
                cell.ToolTip = string.IsNullOrEmpty(type)
                    ? name
                    : $"{name} ({type})" + (isPrimaryKey ? " · 主键" : "");
            }
            else
            {
                nameText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            }
            return cell;
        }

        private void OnHeaderClick(int column)
        {
            if (ClientSort)
            {
                if (_sortColumn == column)
                {
                    if (_sortAscending) _sortAscending = false;
                    else _sortColumn = -1;
                }
                else
                {
                    _sortColumn = column;
                    _sortAscending = true;
                }
                RenderResult();
                return;
            }
            HeaderClicked?.Invoke(column);
        }

        private double[] ComputeColumnWidths(DbQueryResult result)
        {
            int cols = result.Columns.Count;
            var widths = new double[cols];
            int sampleRows = Math.Min(result.Rows.Count, 60);
            for (int c = 0; c < cols; c++)
            {
                double max = Math.Max(MinColWidth,
                    MeasureUi(_columns[c].Name, bold: true) + 26 + IndicatorReserve());
                if (!string.IsNullOrEmpty(_columns[c].Type))
                    max = Math.Max(max, MeasureUi(_columns[c].Type, bold: false) + 26);
                for (int r = 0; r < sampleRows; r++)
                {
                    object? value = ValueAt(result.Rows[r], c);
                    if (DbValueFormatter.IsNull(value)) continue;
                    string text = DbValueFormatter.Format(value);
                    if (text.Length > 80) text = text[..80];
                    int nl = text.IndexOfAny(new[] { '\r', '\n' });
                    if (nl >= 0) text = text[..nl];
                    double w = MeasureMono(text) + 22;
                    if (w > max) max = w;
                    if (max >= MaxColWidth) { max = MaxColWidth; break; }
                }
                widths[c] = Math.Clamp(Math.Ceiling(max), MinColWidth, MaxColWidth);
            }
            return widths;
        }

        private double IndicatorReserve() => ClientSort || HeaderClicked != null ? 16 : 0;

        private static double MeasureMono(string? text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            try
            {
                var tf = new Typeface(Theme.Mono, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    tf, Theme.MonoSize, Brushes.Black, 1.0);
                return ft.WidthIncludingTrailingWhitespace;
            }
            catch
            {
                return text.Length * 7.5;
            }
        }

        private static double MeasureUi(string? text, bool bold)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            try
            {
                var tf = new Typeface(Theme.Ui, FontStyles.Normal,
                    bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal);
                var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    tf, Theme.BodySize, Brushes.Black, 1.0);
                return ft.WidthIncludingTrailingWhitespace;
            }
            catch
            {
                return text.Length * 8.0;
            }
        }

        private void SelectRow(int index)
        {
            if (index < 0 || index >= _rowBorders.Count) return;
            if (_selectedRow == index) return;
            if (_selectedRow >= 0 && _selectedRow < _rowBorders.Count)
                ApplyRowSelected(_selectedRow, false);
            _selectedRow = index;
            ApplyRowSelected(index, true);
        }

        private void ApplyRowSelected(int index, bool selected)
        {
            if (index < 0 || index >= _rowBorders.Count) return;
            _rowBorders[index].SetResourceReference(Border.BackgroundProperty,
                selected ? "Tk.Selection" : "Tk.Surface");
            var texts = _rowCells[index];
            foreach (var tb in texts)
            {
                if (selected)
                {
                    tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.SelectionText");
                }
                else
                {
                    bool isNull = tb.Tag is bool b && b;
                    tb.SetResourceReference(TextBlock.ForegroundProperty, isNull ? "Tk.Muted" : "Tk.Text");
                }
            }
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                if (_selectedRow >= 0) CopySelectedRow();
                else CopyAllRows();
            }
        }

        private void CopySelectedRow()
        {
            if (_result == null || _selectedRow < 0 || _selectedRow >= _view.Count) return;
            CopyText(RowToTsv(_result.Rows[_view[_selectedRow]]));
        }

        private void CopyAllRows()
        {
            if (_result == null || !_result.HasResultSet) return;
            var sb = new StringBuilder();
            sb.AppendLine(string.Join("\t", _result.Columns.ConvertAll(c => SanitizeTsv(c.Name))));
            foreach (int index in _view)
                sb.AppendLine(RowToTsv(_result.Rows[index]));
            CopyText(sb.ToString().TrimEnd());
        }

        private string RowToTsv(object?[] row)
        {
            var cells = new string[_result?.Columns.Count ?? 0];
            for (int c = 0; c < cells.Length; c++)
            {
                object? value = ValueAt(row, c);
                cells[c] = SanitizeTsv(DbValueFormatter.IsNull(value) ? "" : DbValueFormatter.Format(value));
            }
            return string.Join("\t", cells);
        }

        private static string SanitizeTsv(string? s)
            => (s ?? "").Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");

        private void CopyText(string text)
        {
            try { Clipboard.SetText(text ?? ""); } catch { }
        }
    }
}
