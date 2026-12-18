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
    /// 列头点击排序、状态栏上下文与导出。只读展示（编辑能力在后续批次）。
    /// </summary>
    internal sealed class DbTableDataView : UserControl, IDbWorkspaceTab
    {
        private static readonly string[] RowRangeLabels = { "全部行", "前 100 行", "前 500 行", "前 1000 行" };
        private static readonly int[] RowRangeCaps = { 0, 100, 500, 1000 };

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
        private readonly Button _btnRefresh;
        private readonly TextBlock _lblFieldCount = new();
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

            ToolUi.ApplyPanelBackdrop(this);

            var root = new Grid();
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
            _rowRange = ToolUi.MakeCombo(110, new Thickness(0, 0, 6, 0), RowRangeLabels);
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

            _where = ToolUi.MakeField("WHERE 条件，例如 id > 100", 260, new Thickness(0, 0, 6, 0));
            AutomationProperties.SetAutomationId(_where.Edit, "dbTableWhere");
            _where.Edit.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                ApplyFilters();
            };
            filters.Children.Add(_where);

            _orderBy = ToolUi.MakeField("ORDER BY，例如 id DESC", 220, new Thickness(0, 0, 6, 0));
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

            var gridHost = new Border
            {
                Margin = new Thickness(8),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Child = _grid
            };
            gridHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            gridHost.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            Grid.SetRow(gridHost, 2);
            root.Children.Add(gridHost);

            Content = root;
            AutomationProperties.SetAutomationId(_grid, "dbTableGrid");
            _grid.HeaderClicked += OnGridHeaderClicked;
            _grid.SortRequested += OnGridSortRequested;
            _grid.ShowMessage("正在加载…");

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

        private string? WhereOrNull() => _whereText.Length == 0 ? null : _whereText;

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
                _host.SetStatus($"已加载 {_database}.{_table} 第 {page} 页 · {_rowCount} 行", false);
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
                string content = DbExport.Build(format, result, _database + "." + _table);
                string baseName = _table + (all ? "_全部" : $"_第{_page}页");
                if (!DbExport.TrySave(_host.Owner, baseName, format, content, out string path, out string error))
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
