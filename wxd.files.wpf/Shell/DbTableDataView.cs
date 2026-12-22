using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 表/视图数据页签：两行工具栏（对象芯片 + 过滤行）、服务端 WHERE/ORDER BY 与分页、
    /// 列头点击排序、状态栏上下文与导出。表（非视图）额外支持行内编辑：新增/克隆/标记删除/还原，
    /// 提交前在 SQL 预览里确认，按主键生成 UPDATE/INSERT/DELETE 并在单个事务里执行。
    /// </summary>
    internal sealed class DbTableDataView : UserControl, IDbWorkspaceTab
    {
        private static readonly string[] RowRangeLabels = { "全部行", "前 100 行", "前 500 行", "前 1000 行" };
        private static readonly int[] RowRangeCaps = { 0, 100, 500, 1000 };

        /// <summary>每页行数超过这个值就在状态栏提示渲染成本（结果网格按页全量渲染）。</summary>
        private const int LargePageThreshold = 1000;

        /// <summary>这些类型按文本编辑没有可靠往返（十六进制被截断、几何/向量非文本），直接锁定。</summary>
        private static readonly string[] NonEditableTypes =
        {
            "blob", "tinyblob", "mediumblob", "longblob",
            "binary", "varbinary", "geometry", "point", "linestring", "polygon",
            "multipoint", "multilinestring", "multipolygon", "geometrycollection"
        };

        private readonly IDbWorkspaceHost _host;
        private readonly DbMysqlSession _session;
        private readonly string _database;
        private readonly string _table;
        private readonly bool _isView;
        private readonly Action? _openStructure;
        private readonly Action? _showDdl;
        private readonly DbResultGrid _grid = new();
        private readonly ToolField _where;
        private readonly ToolField _orderBy;
        private readonly ComboBox _rowRange;
        private readonly Button _btnFilter;
        private readonly Popup _filterPopup = new()
        {
            Placement = PlacementMode.Bottom,
            VerticalOffset = 4,
            StaysOpen = false,
            AllowsTransparency = true,
            Focusable = false
        };
        private readonly DbFilterStore _filterStore = new();
        private DbTableFilters _filters;
        private readonly Button _btnRefresh;
        private readonly TextBlock _lblFieldCount = new();
        private readonly bool _editAllowed;
        private Button _btnAddRow = null!;
        private Button _btnCommit = null!;
        private Button _btnRevert = null!;
        private TextBlock _lblEditState = null!;
        private CancellationTokenSource? _cts;
        private bool _started;
        private bool _disposed;
        private bool _busy;
        private bool _columnsLoaded;
        private int _page = 1;
        private int _pageSizeValue = 200;
        private int _rowCount;
        private long _totalRows = -1;
        private bool _countAttempted;
        private int _loadVersion;
        private int _rowCap;
        private string _whereText = "";
        private string _orderByText = "";
        private int _sortColumn = -1;
        private bool _sortAscending = true;
        private List<DbGridColumn>? _columnMetas;
        private DbQueryResult? _lastResult;
        private double _elapsedMs;
        private string _lastSql = "";

        public string TableKey => _database + "." + _table;

        public string Database => _database;
        public string Table => _table;
        public bool IsView => _isView;

        public string TabKey => "table:" + TableKey;
        public string TabIcon => _isView ? "视图" : "表";
        public string TabTitle => _table;

        public string? PendingWorkWarning => _grid.HasChanges
            ? $"有 {_grid.ChangeCount} 行未提交的修改，关闭页签会丢弃这些修改。是否继续？"
            : null;

        public event Action? StatusChanged;

        public DbTableDataView(IDbWorkspaceHost host, DbMysqlSession session, string database, string table,
            bool isView = false, Action? openStructure = null, Action? showDdl = null)
        {
            _host = host;
            _session = session;
            _database = database;
            _table = table;
            _isView = isView;
            _openStructure = openStructure;
            _showDdl = showDdl;
            _filters = _filterStore.Load(host.ActiveProfile?.Id ?? "", database, table);
            _editAllowed = !isView && !session.ReadOnly;

            ToolUi.ApplyPanelBackdrop(this);

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // 第一行：对象芯片 + 字段数
            var chipBar = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 6, 8, 6)
            };
            chipBar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            chipBar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var chipGrid = new Grid();
            chipGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            chipGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var chips = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            chips.Children.Add(MakeChip(_table, bold: true));
            chips.Children.Add(MakeChip(_database + "@" + (_host.ActiveProfile?.Name ?? "未连接"), bold: false));
            Grid.SetColumn(chips, 0);
            chipGrid.Children.Add(chips);

            var rightChips = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _lblFieldCount.Text = "字段…";
            _lblFieldCount.VerticalAlignment = VerticalAlignment.Center;
            _lblFieldCount.Margin = new Thickness(8, 0, 4, 0);
            _lblFieldCount.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblFieldCount.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblFieldCount.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            rightChips.Children.Add(_lblFieldCount);
            if (!isView && openStructure != null)
            {
                var btnStructure = MakeToolbarButton("设计表");
                AutomationProperties.SetAutomationId(btnStructure, "dbTableStructure");
                btnStructure.Margin = new Thickness(6, 0, 0, 0);
                btnStructure.Click += (_, _) => openStructure();
                rightChips.Children.Add(btnStructure);
            }
            if (showDdl != null)
            {
                var btnDdl = MakeToolbarButton("DDL");
                AutomationProperties.SetAutomationId(btnDdl, "dbTableDdl");
                btnDdl.Margin = new Thickness(6, 0, 0, 0);
                btnDdl.Click += (_, _) => showDdl();
                rightChips.Children.Add(btnDdl);
            }
            Grid.SetColumn(rightChips, 1);
            chipGrid.Children.Add(rightChips);
            chipBar.Child = chipGrid;
            Grid.SetRow(chipBar, 0);
            root.Children.Add(chipBar);

            // 第二行：过滤行
            var filterBar = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 5, 8, 5)
            };
            filterBar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            filterBar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var filterScroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false
            };
            var filters = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _rowRange = ToolUi.MakeCombo(100, new Thickness(0, 0, 6, 0), RowRangeLabels);
            _rowRange.SelectedIndex = 0;
            AutomationProperties.SetAutomationId(_rowRange, "dbTableRowRange");
            _rowRange.SelectionChanged += (_, _) =>
            {
                if (_disposed || _busy) return;
                int index = Math.Clamp(_rowRange.SelectedIndex, 0, RowRangeCaps.Length - 1);
                if (RowRangeCaps[index] == _rowCap) return;
                _rowCap = RowRangeCaps[index];
                _ = LoadPageAsync(1);
            };
            filters.Children.Add(_rowRange);

            _btnFilter = MakeToolbarButton("筛选");
            _btnFilter.Margin = new Thickness(0, 0, 6, 0);
            AutomationProperties.SetAutomationId(_btnFilter, "dbTableFilter");
            _btnFilter.Click += (_, _) => OpenFilterPopup();
            filters.Children.Add(_btnFilter);
            UpdateFilterButton();

            _where = ToolUi.MakeField("WHERE 条件，例如 id > 100", 220, new Thickness(0, 0, 6, 0));
            AutomationProperties.SetAutomationId(_where.Edit, "dbTableWhere");
            _where.Edit.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                ApplyFilters();
            };
            filters.Children.Add(_where);

            _orderBy = ToolUi.MakeField("ORDER BY，例如 id DESC", 170, new Thickness(0, 0, 6, 0));
            AutomationProperties.SetAutomationId(_orderBy.Edit, "dbTableOrderBy");
            _orderBy.Edit.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                ApplyFilters();
            };
            filters.Children.Add(_orderBy);

            _btnRefresh = MakeToolbarButton("刷新");
            AutomationProperties.SetAutomationId(_btnRefresh, "dbTableRefresh");
            _btnRefresh.Click += (_, _) => { if (!_busy) _ = LoadPageAsync(_page); };
            filters.Children.Add(_btnRefresh);

            filterScroll.Content = filters;
            filterBar.Child = filterScroll;
            Grid.SetRow(filterBar, 1);
            root.Children.Add(filterBar);

            if (_editAllowed) root.Children.Add(BuildEditBar());

            var gridHost = new Border
            {
                Margin = new Thickness(8),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Child = _grid
            };
            gridHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            gridHost.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            Grid.SetRow(gridHost, 3);
            root.Children.Add(gridHost);

            _filterPopup.PlacementTarget = _btnFilter;
            root.Children.Add(_filterPopup);

            Content = root;
            AutomationProperties.SetAutomationId(_grid, "dbTableGrid");
            // 「复制为 INSERT」直接带上真实库表名，粘出去就能执行。
            _grid.InsertTableName = _database + "." + _table;
            _grid.HeaderClicked += OnGridHeaderClicked;
            _grid.SortRequested += OnGridSortRequested;
            _grid.CopyFinished += (text, error) => _host.SetStatus(text, error, !error);
            _grid.ShowMessage("正在加载…");
            if (_editAllowed)
            {
                _grid.Editable = true;
                _grid.CellEditable = IsCellEditable;
                _grid.CellParse = ParseCellText;
                _grid.EditStateChanged += UpdateEditButtons;
                _grid.EditError += text => _host.SetStatus(text, true);
            }

            PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.F5 || _busy) return;
                e.Handled = true;
                _ = LoadPageAsync(_page);
            };

            Loaded += (_, _) =>
            {
                if (_started || _disposed) return;
                _started = true;
                _ = LoadPageAsync(1);
            };
        }

        private static Border MakeChip(string text, bool bold)
        {
            var border = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            border.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            border.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            var tb = new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 260
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, bold ? "Tk.Text" : "Tk.Muted");
            tb.SetResourceReference(TextBlock.FontFamilyProperty, bold ? "Tk.FontHead" : "Tk.Font");
            tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            border.Child = tb;
            return border;
        }

        private static Button MakeToolbarButton(string text)
        {
            var b = new Button { Content = text };
            b.SetResourceReference(FrameworkElement.StyleProperty, "TkGhostButton");
            b.MinHeight = ToolUi.RowH;
            b.Height = ToolUi.RowH;
            b.Padding = new Thickness(10, 0, 10, 0);
            return b;
        }

        // ==================== 数据编辑 ====================

        private Border BuildEditBar()
        {
            var bar = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 5, 8, 5)
            };
            bar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            bar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");

            var scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false
            };
            var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            _btnAddRow = MakeToolbarButton("新增行");
            AutomationProperties.SetAutomationId(_btnAddRow, "dbTableAddRow");
            _btnAddRow.Margin = new Thickness(0, 0, 6, 0);
            _btnAddRow.ToolTip = "在末尾追加一行空白行（提交时执行 INSERT）";
            _btnAddRow.Click += (_, _) => { if (!_busy) _grid.AddRow(); };
            panel.Children.Add(_btnAddRow);

            _btnCommit = MakeToolbarButton("提交修改");
            AutomationProperties.SetAutomationId(_btnCommit, "dbTableCommit");
            _btnCommit.Margin = new Thickness(0, 0, 6, 0);
            _btnCommit.ToolTip = "预览并按主键提交 UPDATE/INSERT/DELETE（单事务，失败整体回滚）";
            _btnCommit.Click += (_, _) => _ = CommitEditsAsync();
            panel.Children.Add(_btnCommit);

            _btnRevert = MakeToolbarButton("放弃修改");
            AutomationProperties.SetAutomationId(_btnRevert, "dbTableRevert");
            _btnRevert.Margin = new Thickness(0, 0, 10, 0);
            _btnRevert.ToolTip = "丢弃所有未提交的修改，恢复为数据库当前值";
            _btnRevert.Click += (_, _) => { if (!_busy) _grid.RevertAll(); };
            panel.Children.Add(_btnRevert);

            _lblEditState = new TextBlock
            {
                Text = EditHintText,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _lblEditState.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblEditState.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblEditState.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            panel.Children.Add(_lblEditState);

            scroll.Content = panel;
            bar.Child = scroll;
            Grid.SetRow(bar, 2);
            return bar;
        }

        private const string EditHintText =
            "双击或 F2 编辑 · Tab 换列 · Delete 置 NULL · 空文本=NULL，'' 为空串 · 右键行可克隆/删除/还原";

        private void UpdateEditButtons()
        {
            if (!_editAllowed || _btnCommit == null) return;
            int n = _grid.ChangeCount;
            _btnCommit.Content = n > 0 ? $"提交修改（{n}）" : "提交修改";
            _btnCommit.SetResourceReference(FrameworkElement.StyleProperty, n > 0 ? "TkButton" : "TkGhostButton");
            _btnCommit.IsEnabled = !_busy && n > 0;
            _btnRevert.IsEnabled = !_busy && n > 0;
            _btnAddRow.IsEnabled = !_busy && _lastResult != null && _lastResult.HasResultSet;
            _lblEditState.Text = n > 0
                ? $"待提交 {n} 行修改 · 新增 {_grid.InsertedRows.Count} · 删除 {_grid.DeletedRows.Count}"
                : EditHintText;
            RaiseStatus();
        }

        /// <summary>视图不改（上游可能不可写），二进制/几何类列也不改。</summary>
        private bool IsCellEditable(int row, int col)
        {
            if (!_editAllowed) return false;
            return !IsNonEditableType(ColumnTypeName(col));
        }

        private string ColumnTypeName(int col)
        {
            var metas = _grid.ColumnMetas;
            return col >= 0 && col < metas.Count ? metas[col].Type ?? "" : "";
        }

        private static string BaseTypeOf(string type)
        {
            string t = (type ?? "").Trim().ToLowerInvariant();
            int p = t.IndexOf('(');
            if (p > 0) t = t[..p].Trim();
            int sp = t.IndexOf(' ');
            if (sp > 0) t = t[..sp].Trim();
            return t;
        }

        private static bool IsNonEditableType(string type)
        {
            string t = BaseTypeOf(type);
            return t.Length > 0 && Array.IndexOf(NonEditableTypes, t) >= 0;
        }

        /// <summary>把编辑框文本按列类型转成值；转不了就返回提示，网格保持原值。</summary>
        private GridEditValue ParseCellText(int col, string text)
        {
            string raw = text ?? "";
            if (raw.Length == 0) return GridEditValue.Good(DBNull.Value);
            string s = raw.Trim();
            if (string.Equals(s, "NULL", StringComparison.OrdinalIgnoreCase)) return GridEditValue.Good(DBNull.Value);
            string baseType = BaseTypeOf(ColumnTypeName(col));
            switch (baseType)
            {
                case "char":
                case "varchar":
                case "text":
                case "tinytext":
                case "mediumtext":
                case "longtext":
                case "enum":
                case "set":
                case "json":
                case "":
                    return GridEditValue.Good(string.Equals(s, "''", StringComparison.Ordinal) ? "" : (object)raw);
                case "int":
                case "integer":
                case "bigint":
                case "smallint":
                case "mediumint":
                case "tinyint":
                    return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long i)
                        ? GridEditValue.Good(i)
                        : GridEditValue.Bad($"“{Trim(s)}”不是整数（列类型 {baseType}）");
                case "year":
                    if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) || y < 1901 || y > 2155)
                        return GridEditValue.Bad("year 需要 1901–2155 之间的四位年份");
                    return GridEditValue.Good((long)y);
                case "decimal":
                case "numeric":
                case "fixed":
                    return decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal m)
                        ? GridEditValue.Good(m)
                        : GridEditValue.Bad($"“{Trim(s)}”不是数值（列类型 {baseType}）");
                case "float":
                case "double":
                case "real":
                    return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
                        ? GridEditValue.Good(d)
                        : GridEditValue.Bad($"“{Trim(s)}”不是数值（列类型 {baseType}）");
                case "bool":
                case "boolean":
                case "bit":
                    switch (s.ToLowerInvariant())
                    {
                        case "1":
                        case "true":
                        case "yes":
                        case "on":
                            return GridEditValue.Good(true);
                        case "0":
                        case "false":
                        case "no":
                        case "off":
                            return GridEditValue.Good(false);
                        default:
                            return GridEditValue.Bad($"{baseType} 只接受 1/0 或 true/false");
                    }
                case "date":
                    if (TryParseDate(s, out DateTime day) && day.TimeOfDay == TimeSpan.Zero)
                        return GridEditValue.Good(day);
                    return TryParseDate(s, out day)
                        ? GridEditValue.Good(day.Date)
                        : GridEditValue.Bad("date 需要形如 2026-01-02 的日期");
                case "datetime":
                case "timestamp":
                    if (string.Equals(s, "CURRENT_TIMESTAMP", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(s, "NOW()", StringComparison.OrdinalIgnoreCase))
                        return GridEditValue.Good(new DbRawSqlLiteral("CURRENT_TIMESTAMP"));
                    return TryParseDate(s, out DateTime when)
                        ? GridEditValue.Good(when)
                        : GridEditValue.Bad("datetime 需要形如 2026-01-02 03:04:05，或 CURRENT_TIMESTAMP");
                case "time":
                    return TimeSpan.TryParse(s, CultureInfo.InvariantCulture, out TimeSpan ts)
                        ? GridEditValue.Good(ts)
                        : GridEditValue.Bad("time 需要形如 08:30:00");
                default:
                    return GridEditValue.Good((object)raw);
            }
        }

        private static string Trim(string s) => s.Length <= 24 ? s : s[..24] + "…";

        private static bool TryParseDate(string s, out DateTime value)
        {
            string[] formats =
            {
                "yyyy-MM-dd", "yyyy/M/d", "yyyyMMdd",
                "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy/M/d HH:mm:ss", "yyyy/M/d HH:mm",
                "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm:ss.fff", "yyyyMMddHHmmss"
            };
            return DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out value);
        }

        /// <summary>按主键（无主键时用整行原值 + LIMIT 1）拼出 WHERE 片段。</summary>
        private string RowPredicate(int row, bool usePrimaryKey)
        {
            var parts = new List<string>();
            var metas = _grid.ColumnMetas;
            for (int c = 0; c < metas.Count; c++)
            {
                if (usePrimaryKey && !metas[c].IsPrimaryKey) continue;
                object? original = _grid.OriginalValue(row, c);
                string col = DbValueFormatter.QuoteIdentifier(metas[c].Name);
                parts.Add(DbValueFormatter.IsNull(original)
                    ? col + " IS NULL"
                    : col + " = " + DbValueFormatter.ToSqlLiteral(original));
            }
            return parts.Count == 0 ? "1=0" : string.Join(" AND ", parts);
        }

        private bool TryBuildEditSql(out List<string> statements, out string error, out string note)
        {
            statements = new List<string>();
            note = "";
            var result = _grid.Result;
            if (!_editAllowed || result == null || !ReferenceEquals(result, _lastResult))
            {
                error = "结果已变化，请刷新后重试";
                return false;
            }
            if (_columnMetas == null || _columnMetas.Count == 0)
            {
                error = "缺少列信息，无法生成修改语句";
                return false;
            }
            var metas = _grid.ColumnMetas;
            bool usePk = metas.Any(m => m.IsPrimaryKey);
            string target = DbValueFormatter.QuoteIdentifier(_database) + "." + DbValueFormatter.QuoteIdentifier(_table);

            foreach (int row in _grid.DeletedRows.OrderBy(r => r))
            {
                if (row < 0 || row >= result.Rows.Count) continue;
                statements.Add($"DELETE FROM {target} WHERE {RowPredicate(row, usePk)}" + (usePk ? ";" : " LIMIT 1;"));
            }

            foreach (int row in _grid.InsertedRows.OrderBy(r => r))
            {
                if (row < 0 || row >= result.Rows.Count) continue;
                var cols = new List<string>();
                var vals = new List<string>();
                for (int c = 0; c < metas.Count && c < result.Rows[row].Length; c++)
                {
                    object? value = _grid.CurrentValue(row, c);
                    if (DbValueFormatter.IsNull(value)) continue;
                    if (IsNonEditableType(metas[c].Type)) continue;
                    cols.Add(DbValueFormatter.QuoteIdentifier(metas[c].Name));
                    vals.Add(DbValueFormatter.ToSqlLiteral(value));
                }
                if (cols.Count == 0)
                {
                    error = $"第 {row + 1} 行是新增行但没有任何值，请填写后再提交";
                    return false;
                }
                statements.Add($"INSERT INTO {target} ({string.Join(", ", cols)}) VALUES ({string.Join(", ", vals)});");
            }

            foreach (int row in _grid.ModifiedRows().OrderBy(r => r))
            {
                var changes = _grid.CellChanges(row);
                var setParts = new List<string>();
                foreach (var ch in changes)
                {
                    if (ch.Column >= metas.Count) continue;
                    setParts.Add(DbValueFormatter.QuoteIdentifier(metas[ch.Column].Name) + " = " +
                                 DbValueFormatter.ToSqlLiteral(ch.Current));
                }
                if (setParts.Count == 0) continue;
                statements.Add($"UPDATE {target} SET {string.Join(", ", setParts)} WHERE {RowPredicate(row, usePk)}" +
                               (usePk ? ";" : " LIMIT 1;"));
            }

            if (statements.Count == 0)
            {
                error = "";
                note = "";
                return true;
            }
            int inserts = statements.Count(s => s.StartsWith("INSERT", StringComparison.Ordinal));
            int updates = statements.Count(s => s.StartsWith("UPDATE", StringComparison.Ordinal));
            int deletes = statements.Count(s => s.StartsWith("DELETE", StringComparison.Ordinal));
            var hint = new List<string>
            {
                $"共 {statements.Count} 条：INSERT {inserts} · UPDATE {updates} · DELETE {deletes}。"
            };
            hint.Add(usePk
                ? "按主键定位行。"
                : "该表没有主键，按整行原值定位并加 LIMIT 1；若有完全相同的行只会改动其中一行。");
            hint.Add("在同一个事务里顺序执行，任一条失败整体回滚。");
            note = string.Join(" ", hint);
            error = "";
            return true;
        }

        private async Task CommitEditsAsync()
        {
            if (_disposed || _busy || !_editAllowed) return;
            if (!_grid.HasChanges)
            {
                _host.SetStatus("没有待提交的修改", false);
                return;
            }
            if (!_session.IsOpen)
            {
                _host.SetStatus("连接已断开，无法提交修改", true);
                return;
            }
            if (!TryBuildEditSql(out var statements, out string error, out string note))
            {
                _host.SetStatus(error, true);
                Alert.ShowError(_host.Owner, error, "无法提交修改");
                return;
            }
            if (statements.Count == 0)
            {
                _host.SetStatus("修改与数据库当前值一致，无需提交", false);
                _grid.RevertAll();
                return;
            }
            string preview = string.Join("\n", statements);
            if (!DbDdlDialog.Confirm(_host.Owner, $"确认提交数据修改 - {_database}.{_table}", preview, "提交修改", note))
                return;

            _busy = true;
            RaiseStatus();
            UpdateEditButtons();
            try
            {
                var affected = await _host.Gate.RunAsync(
                    c => _session.ExecuteTransactionAsync(statements, c), CancellationToken.None);
                long changed = affected.Sum();
                _grid.RevertAll();
                _host.SetStatus($"已提交 {statements.Count} 条修改，影响 {changed:N0} 行", false, true);
                await LoadPageAsync(_page);
            }
            catch (OperationCanceledException)
            {
                _host.SetStatus("提交已取消（未确认的修改仍保留）", false);
            }
            catch (Exception ex)
            {
                _host.SetStatus("提交失败，已整体回滚：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(_host.Owner,
                    "提交失败，本次事务已回滚，网格里的修改仍保留：\n" + ex.Message, "提交数据修改", ex);
            }
            finally
            {
                _busy = false;
                RaiseStatus();
                UpdateEditButtons();
            }
        }

        /// <summary>重新加载前确认丢弃未提交修改。</summary>
        private bool ConfirmDiscardEdits()
        {
            if (!_editAllowed || !_grid.HasChanges) return true;
            int n = _grid.ChangeCount;
            if (Alert.ShowConfirm(_host.Owner,
                    $"有 {n} 行未提交的修改，重新加载会丢弃这些修改。是否继续？", "丢弃未提交的修改") != MessageBoxResult.Yes)
                return false;
            _grid.RevertAll();
            return true;
        }

        private void ApplyFilters()
        {
            if (_disposed || _busy) return;
            string where = (_where.Edit.Text ?? "").Trim();
            string orderBy = (_orderBy.Edit.Text ?? "").Trim();
            bool same = string.Equals(where, _whereText, StringComparison.Ordinal) &&
                        string.Equals(orderBy, _orderByText, StringComparison.Ordinal);
            _whereText = where;
            _orderByText = orderBy;
            if (orderBy.Length > 0)
            {
                _sortColumn = -1;
                _grid.ClearSortIndicator();
            }
            if (same) return;
            _ = LoadPageAsync(1);
        }

        private void OnGridHeaderClicked(int column)
        {
            if (_disposed || _busy) return;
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
            ApplySortToGrid();
            _ = LoadPageAsync(1);
        }

        private void OnGridSortRequested(int column, bool ascending)
        {
            if (_disposed || _busy) return;
            _sortColumn = column;
            _sortAscending = ascending;
            ApplySortToGrid();
            _ = LoadPageAsync(1);
        }

        private void ApplySortToGrid()
        {
            if (_sortColumn >= 0) _grid.SetSortIndicator(_sortColumn, _sortAscending);
            else _grid.ClearSortIndicator();
        }

        private string? WhereOrNull()
        {
            var parts = new List<string>();
            string saved = DbFilterSql.Combine(_filters.Filters.Where(f => f.Enabled), _filters.Combine);
            if (saved.Length > 0) parts.Add(saved);
            if (_whereText.Length > 0) parts.Add("(" + _whereText + ")");
            return parts.Count == 0 ? null : string.Join(" AND ", parts);
        }

        // ==================== 已保存的筛选 ====================

        private void UpdateFilterButton()
        {
            int enabled = _filters.Filters.Count(f => f.Enabled);
            _btnFilter.Content = enabled > 0 ? $"筛选（{enabled}）" : "筛选";
            _btnFilter.SetResourceReference(FrameworkElement.StyleProperty, enabled > 0 ? "TkButton" : "TkGhostButton");
            _btnFilter.ToolTip = enabled > 0
                ? $"已启用 {enabled} 个筛选，点击勾选/取消或新建"
                : "筛选：新建，或勾选已保存的筛选";
        }

        private void SaveFilters()
        {
            if (_filterStore.Save(_filters, out string error))
                return;
            _host.SetStatus("筛选保存失败：" + error, true);
        }

        private void OpenFilterPopup()
        {
            if (_disposed) return;
            _filterPopup.Child = BuildFilterPanel();
            _filterPopup.IsOpen = true;
        }

        private UIElement BuildFilterPanel()
        {
            var border = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Padding = new Thickness(10, 8, 10, 8),
                MinWidth = 340
            };
            border.SetResourceReference(Border.BackgroundProperty, "Tk.PopupSurface");
            border.SetResourceReference(Border.BorderBrushProperty, "Tk.PopupBorder");

            var stack = new StackPanel { Orientation = Orientation.Vertical };

            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = ToolUi.MakeLabel("已保存的筛选", bold: true);
            title.Margin = new Thickness(0, 0, 12, 0);
            Grid.SetColumn(title, 0);
            head.Children.Add(title);

            var combinePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            combinePanel.Children.Add(ToolUi.MakeLabel("同时生效时", muted: true, margin: new Thickness(0, 0, 6, 0)));
            var btnAnd = MakeSmallButton("AND");
            var btnOr = MakeSmallButton("OR");
            btnAnd.ToolTip = "勾选的多个筛选之间用 AND 合并";
            btnOr.ToolTip = "勾选的多个筛选之间用 OR 合并";
            void ApplyCombineStyle()
            {
                bool or = string.Equals(_filters.Combine, "OR", StringComparison.OrdinalIgnoreCase);
                btnAnd.SetResourceReference(FrameworkElement.StyleProperty, or ? "TkGhostButton" : "TkButton");
                btnOr.SetResourceReference(FrameworkElement.StyleProperty, or ? "TkButton" : "TkGhostButton");
            }
            btnAnd.Click += (_, _) =>
            {
                if (!string.Equals(_filters.Combine, "AND", StringComparison.Ordinal)) return;
                _filters.Combine = "AND";
                ApplyCombineStyle();
                SaveFilters();
                ReloadAfterFilterChange();
            };
            btnOr.Click += (_, _) =>
            {
                if (string.Equals(_filters.Combine, "OR", StringComparison.Ordinal)) return;
                _filters.Combine = "OR";
                ApplyCombineStyle();
                SaveFilters();
                ReloadAfterFilterChange();
            };
            ApplyCombineStyle();
            combinePanel.Children.Add(btnAnd);
            combinePanel.Children.Add(btnOr);
            Grid.SetColumn(combinePanel, 1);
            head.Children.Add(combinePanel);
            stack.Children.Add(head);

            if (_filters.Filters.Count == 0)
            {
                var empty = ToolUi.MakeHint("还没有保存的筛选，点下面的按钮新建一个", new Thickness(0, 8, 0, 8));
                stack.Children.Add(empty);
            }

            foreach (var filter in _filters.Filters)
            {
                var row = new Grid { Margin = new Thickness(0, 6, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var check = ToolUi.MakeCheckBox(filter.Name);
                check.IsChecked = filter.Enabled;
                check.ToolTip = DbFilterSql.Build(filter);
                check.Checked += (_, _) => SetFilterEnabled(filter, true);
                check.Unchecked += (_, _) => SetFilterEnabled(filter, false);
                Grid.SetColumn(check, 0);
                row.Children.Add(check);

                var btnEdit = MakeSmallButton("编辑");
                btnEdit.Margin = new Thickness(6, 0, 4, 0);
                btnEdit.Click += (_, _) =>
                {
                    _filterPopup.IsOpen = false;
                    _ = EditFilterAsync(filter);
                };
                Grid.SetColumn(btnEdit, 1);
                row.Children.Add(btnEdit);

                var btnDelete = MakeSmallButton("删除");
                btnDelete.Click += (_, _) =>
                {
                    _filterPopup.IsOpen = false;
                    DeleteFilter(filter);
                };
                Grid.SetColumn(btnDelete, 2);
                row.Children.Add(btnDelete);
                stack.Children.Add(row);
            }

            var btnNew = ToolUi.MakeFlatButton("新建筛选…", new Thickness(0, 8, 0, 0));
            btnNew.HorizontalAlignment = HorizontalAlignment.Left;
            btnNew.Click += (_, _) =>
            {
                _filterPopup.IsOpen = false;
                _ = EditFilterAsync(null);
            };
            stack.Children.Add(btnNew);

            border.Child = stack;
            return border;
        }

        private static Button MakeSmallButton(string text)
        {
            var b = new Button
            {
                Content = text,
                Height = ToolUi.RowH,
                MinHeight = ToolUi.RowH,
                Padding = new Thickness(8, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            b.SetResourceReference(FrameworkElement.StyleProperty, "TkGhostButton");
            return b;
        }

        private void SetFilterEnabled(DbSavedFilter filter, bool enabled)
        {
            if (filter.Enabled == enabled) return;
            filter.Enabled = enabled;
            SaveFilters();
            UpdateFilterButton();
            ReloadAfterFilterChange();
        }

        private void DeleteFilter(DbSavedFilter filter)
        {
            if (Alert.ShowConfirm(_host.Owner, $"删除筛选「{filter.Name}」？", "删除筛选") != MessageBoxResult.Yes) return;
            bool wasEnabled = filter.Enabled;
            _filters.Filters.Remove(filter);
            SaveFilters();
            UpdateFilterButton();
            if (wasEnabled) ReloadAfterFilterChange();
        }

        private async Task EditFilterAsync(DbSavedFilter? existing)
        {
            if (_disposed) return;
            try
            {
                await EnsureColumnsAsync(CancellationToken.None);
            }
            catch
            {
                // 拿不到列元数据就只让用户手写字段名
            }
            if (_disposed) return;
            var columns = _columnMetas?.Select(c => c.Name).ToList() ?? new List<string>();
            string suggested = $"筛选 {_filters.Filters.Count + 1}";
            var dialog = new DbFilterDialog(_database, _table, columns, existing, suggested)
            {
                Owner = _host.Owner
            };
            if (dialog.ShowDialog() != true || dialog.Result == null) return;
            if (existing == null)
            {
                dialog.Result.Enabled = true;
                _filters.Filters.Add(dialog.Result);
            }
            else
            {
                existing.Name = dialog.Result.Name;
                existing.Conditions = dialog.Result.Conditions;
            }
            SaveFilters();
            UpdateFilterButton();
            ReloadAfterFilterChange();
        }

        private void ReloadAfterFilterChange()
        {
            if (_disposed || _busy) return;
            _ = LoadPageAsync(1);
        }

        private string? EffectiveOrderBy()
        {
            if (_sortColumn >= 0 && _lastResult != null && _sortColumn < _lastResult.Columns.Count)
                return DbValueFormatter.QuoteIdentifier(_lastResult.Columns[_sortColumn].Name) +
                       (_sortAscending ? " ASC" : " DESC");
            return _orderByText.Length == 0 ? null : _orderByText;
        }

        private async Task LoadPageAsync(int page)
        {
            if (_disposed) return;
            if (!ConfirmDiscardEdits()) return;
            if (!_session.IsOpen)
            {
                _grid.ShowMessage("连接已断开");
                RaiseStatus();
                return;
            }
            page = Math.Max(1, page);
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            int version = ++_loadVersion;
            _busy = true;
            _totalRows = -1;
            _countAttempted = false;
            _grid.ShowMessage("正在加载…");
            RaiseStatus();
            try
            {
                await EnsureColumnsAsync(ct);
                if (_disposed || ct.IsCancellationRequested || version != _loadVersion) return;

                long offset = (long)(page - 1) * _pageSizeValue;
                int take = _pageSizeValue;
                if (_rowCap > 0) take = (int)Math.Clamp(_rowCap - offset, 0, _pageSizeValue);
                if (take <= 0)
                {
                    _page = page;
                    _rowCount = 0;
                    _lastResult = null;
                    _grid.ShowMessage("已超出限制行数");
                    return;
                }

                string? where = WhereOrNull();
                string? orderBy = EffectiveOrderBy();
                var watch = Stopwatch.StartNew();
                var result = await _host.Gate.RunAsync(
                    c => _session.QueryTableAsync(_database, _table, null, where, orderBy, page, take, c), ct);
                watch.Stop();
                if (_disposed || ct.IsCancellationRequested || version != _loadVersion) return;

                _page = page;
                _rowCount = result.Rows.Count;
                _lastResult = result;
                _elapsedMs = watch.Elapsed.TotalMilliseconds;
                _lastSql = DbMysqlSession.BuildTableSql(_database, _table, null, where, orderBy);
                _grid.RowNumberBase = (int)Math.Min(int.MaxValue, offset + 1);
                _grid.SetResult(result, _columnMetas);
                ApplySortToGrid();
                _host.SetStatus($"已加载 {_database}.{_table} 第 {page} 页 · {_rowCount} 行{PageSizeHint()}", false);
                _ = LoadCountAsync(version, ct);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!_disposed && version == _loadVersion)
                {
                    _lastResult = null;
                    _grid.ShowMessage("加载失败\n" + ex.Message);
                    _host.SetStatus("加载表数据失败：" + FirstLine(ex.Message), true, full: ex.Message);
                }
            }
            finally
            {
                if (!_disposed && version == _loadVersion)
                {
                    _busy = false;
                    RaiseStatus();
                }
            }
        }

        private async Task EnsureColumnsAsync(CancellationToken ct)
        {
            if (_columnsLoaded) return;
            try
            {
                var columns = await _host.Gate.RunAsync(
                    c => _session.GetColumnsAsync(_database, _table, c), ct);
                if (_disposed || ct.IsCancellationRequested) return;
                _columnMetas = columns.ConvertAll(c => new DbGridColumn
                {
                    Name = c.Name,
                    Type = c.ColumnType,
                    IsPrimaryKey = c.IsPrimaryKey
                });
                _lblFieldCount.Text = $"{columns.Count} 字段";
                _columnsLoaded = true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // 列元数据只是列头类型展示，拿不到就退回结果集自带类型
            }
        }

        private async Task LoadCountAsync(int version, CancellationToken ct)
        {
            try
            {
                long total = await _host.Gate.RunAsync(
                    c => _session.CountRowsAsync(_database, _table, WhereOrNull(), c), ct);
                if (_disposed || ct.IsCancellationRequested || version != _loadVersion) return;
                if (_rowCap > 0) total = Math.Min(total, _rowCap);
                _totalRows = total;
                _countAttempted = true;
                RaiseStatus();
            }
            catch (OperationCanceledException) { }
            catch
            {
                if (!_disposed && version == _loadVersion)
                {
                    _countAttempted = true;
                    RaiseStatus();
                }
            }
        }

        private int PageCount()
        {
            if (_totalRows >= 0)
                return (int)Math.Max(1, (_totalRows + _pageSizeValue - 1) / _pageSizeValue);
            return _rowCount >= _pageSizeValue ? _page + 1 : _page;
        }

        private void RaiseStatus() => StatusChanged?.Invoke();

        public DbStatusInfo GetStatus()
        {
            string rows;
            if (_totalRows >= 0) rows = $"共 {_totalRows:N0} 行（统计总行数）";
            else if (_busy) rows = "加载中…";
            else if (_countAttempted) rows = $"本页 {_rowCount:N0} 行";
            else rows = $"本页 {_rowCount:N0} 行 · 统计总行数…";
            if (_editAllowed && _grid.HasChanges) rows += $" · 待提交 {_grid.ChangeCount} 行修改";
            return new DbStatusInfo
            {
                RowsText = rows,
                ElapsedText = _elapsedMs > 0 ? $"{_elapsedMs:0}ms" : "",
                SqlText = _lastSql,
                HasPaging = true,
                Page = _page,
                PageCount = PageCount(),
                PageSize = _pageSizeValue,
                CanExport = _lastResult != null && _lastResult.HasResultSet
            };
        }

        public void RefreshHostState()
        {
            string profileId = _host.ActiveProfile?.Id ?? "";
            if (string.Equals(profileId, _filters.ProfileId, StringComparison.Ordinal)) return;
            _filters = _filterStore.Load(profileId, _database, _table);
            UpdateFilterButton();
        }

        public void RefreshData()
        {
            if (_disposed || _busy) return;
            _ = LoadPageAsync(_page);
        }

        public void GoToPage(int page)
        {
            if (_disposed || _busy) return;
            int target = Math.Clamp(page, 1, Math.Max(1, PageCount()));
            if (target == _page) return;
            _ = LoadPageAsync(target);
        }

        public void SetPageSize(int pageSize)
        {
            if (_disposed || _busy) return;
            if (pageSize < 1 || pageSize > 5000 || pageSize == _pageSizeValue) return;
            _pageSizeValue = pageSize;
            _ = LoadPageAsync(1);
        }

        /// <summary>每页行数很大时追加的提示；不设限（0）或未超阈值时返回空串。</summary>
        private string PageSizeHint()
            => _pageSizeValue > LargePageThreshold
                ? $"（每页 {_pageSizeValue:N0} 行，渲染偏慢，可在状态栏调小每页行数）"
                : "";

        public void ShowExportMenu(UIElement anchor)
        {
            if (_disposed) return;
            var menu = new ContextMenu
            {
                PlacementTarget = anchor,
                Placement = PlacementMode.Bottom
            };
            var page = new MenuItem { Header = "导出当前页" };
            DbExport.AddFormatItems(page, format => _ = ExportAsync(format, all: false));
            var all = new MenuItem { Header = "导出全部数据" };
            DbExport.AddFormatItems(all, format => _ = ExportAsync(format, all: true));
            menu.Items.Add(page);
            menu.Items.Add(all);
            menu.IsOpen = true;
        }

        private async Task ExportAsync(DbExportFormat format, bool all)
        {
            if (_disposed || _busy) return;
            bool truncated = false;
            try
            {
                DbQueryResult? result = _lastResult;
                if (all)
                {
                    if (!_session.IsOpen)
                    {
                        _host.SetStatus("连接已断开，无法导出", true);
                        return;
                    }
                    _busy = true;
                    RaiseStatus();
                    using var cts = new CancellationTokenSource();
                    string sql = DbMysqlSession.BuildTableSql(_database, _table, null, WhereOrNull(), EffectiveOrderBy());
                    var exec = await _host.Gate.RunAsync(
                        c => _session.ExecuteSqlAsync(sql, DbExport.MaxExportRows, c), cts.Token);
                    result = exec.Statements.Count > 0 ? exec.Statements[0].Result : null;
                    truncated = result?.Truncated ?? false;
                }
                if (result == null || !result.HasResultSet)
                {
                    _host.SetStatus("没有可导出的数据", true);
                    return;
                }
                string baseName = _table + (all ? "_全部" : $"_第{_page}页");
                if (!DbExport.TrySave(_host.Owner, baseName, format, result, _database + "." + _table,
                        out string path, out string error))
                {
                    if (!string.IsNullOrEmpty(error)) _host.SetStatus("导出失败：" + error, true);
                    return;
                }
                string suffix = truncated ? $"（超过 {DbExport.MaxExportRows:N0} 行上限，已截断）" : "";
                _host.SetStatus($"已导出 {result.Rows.Count:N0} 行到 {path}{suffix}", false, true);
            }
            catch (OperationCanceledException)
            {
                _host.SetStatus("导出已取消", false);
            }
            catch (Exception ex)
            {
                _host.SetStatus("导出失败：" + FirstLine(ex.Message), true, full: ex.Message);
            }
            finally
            {
                _busy = false;
                RaiseStatus();
            }
        }

        private static string FirstLine(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int idx = text.IndexOfAny(new[] { '\r', '\n' });
            return idx >= 0 ? text[..idx] : text;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts?.Cancel(); } catch { }
            try { _cts?.Dispose(); } catch { }
            _cts = null;
        }
    }
}
