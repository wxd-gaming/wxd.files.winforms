using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 库对象页签：把一个库里的表和视图按表数据同一套网格列出（名称 / 类型 / 字符集 / 行数 / 大小 / 更新时间），
    /// 列头可排序、支持本地搜索，双击行打开数据页签。
    /// </summary>
    internal sealed class DbTableListView : UserControl, IDbWorkspaceTab
    {
        private readonly IDbWorkspaceHost _host;
        private readonly DbMysqlSession _session;
        private readonly string _database;
        private readonly Action<string, bool> _openTable;
        private readonly Action<string> _copyTable;
        private readonly DbResultGrid _grid = new();
        private readonly ToolField _search;
        private readonly TextBlock _connectionText;
        private readonly TextBlock _lblCounts = new();
        private List<DbTableInfo> _source = new();
        private List<DbTableInfo> _items = new();
        private CancellationTokenSource? _cts;
        private bool _started;
        private bool _disposed;
        private bool _busy;
        private int _loadVersion;
        private int _sortColumn = -1;
        private bool _sortAscending = true;
        private double _elapsedMs;

        public string Database => _database;
        public string TabKey => "db:" + _database;
        public string TabIcon => "库";
        public string TabTitle => _database;

        public string? PendingWorkWarning => null;

        public event Action? StatusChanged;

        public DbTableListView(IDbWorkspaceHost host, DbMysqlSession session, string database,
            Action<string, bool> openTable, Action<string> copyTable)
        {
            _host = host;
            _session = session;
            _database = database;
            _openTable = openTable;
            _copyTable = copyTable;

            ToolUi.ApplyPanelBackdrop(this);

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // 第一行：对象芯片 + 表/视图计数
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
            chips.Children.Add(MakeChip(MakeChipText(database, bold: true)));
            _connectionText = MakeChipText(ConnectionText(), bold: false);
            chips.Children.Add(MakeChip(_connectionText));
            Grid.SetColumn(chips, 0);
            chipGrid.Children.Add(chips);

            _lblCounts.Text = "读取中…";
            _lblCounts.VerticalAlignment = VerticalAlignment.Center;
            _lblCounts.Margin = new Thickness(8, 0, 4, 0);
            _lblCounts.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblCounts.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblCounts.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            Grid.SetColumn(_lblCounts, 1);
            chipGrid.Children.Add(_lblCounts);
            chipBar.Child = chipGrid;
            Grid.SetRow(chipBar, 0);
            root.Children.Add(chipBar);

            // 第二行：搜索 + 刷新
            var toolBar = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 5, 8, 5)
            };
            toolBar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            toolBar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _search = ToolUi.MakeField("搜索表或视图名…", 220, new Thickness(0, 0, 6, 0));
            AutomationProperties.SetAutomationId(_search.Edit, "dbTableListSearch");
            _search.Edit.TextChanged += (_, _) =>
            {
                if (!_disposed) _grid.Filter = _search.Edit.Text;
            };
            tools.Children.Add(_search);

            var btnRefresh = MakeToolbarButton("刷新");
            AutomationProperties.SetAutomationId(btnRefresh, "dbTableListRefresh");
            btnRefresh.Click += (_, _) =>
            {
                if (!_busy && !_disposed) _ = LoadAsync();
            };
            tools.Children.Add(btnRefresh);
            toolBar.Child = tools;
            Grid.SetRow(toolBar, 1);
            root.Children.Add(toolBar);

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

            AutomationProperties.SetAutomationId(_grid, "dbTableListGrid");
            _grid.HeaderClicked += OnGridHeaderClicked;
            _grid.SortRequested += OnGridSortRequested;
            _grid.RowDoubleClicked += OnRowDoubleClicked;
            _grid.RowMenuItems = BuildRowMenu;
            _grid.RowToolTip = DescribeTip;
            _grid.ShowMessage("正在加载…");

            PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.F5 || _busy || _disposed) return;
                e.Handled = true;
                _ = LoadAsync();
            };

            Loaded += (_, _) =>
            {
                if (_started || _disposed) return;
                _started = true;
                _ = LoadAsync();
            };
        }

        private static TextBlock MakeChipText(string text, bool bold)
        {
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
            return tb;
        }

        private static Border MakeChip(TextBlock text)
        {
            var border = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = text
            };
            border.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            border.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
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

        private string ConnectionText()
        {
            var profile = _host.ActiveProfile;
            return profile == null ? "未连接" : $"{profile.Name}（{profile.Host}:{profile.Port}）";
        }

        private async Task LoadAsync()
        {
            if (_disposed) return;
            if (!_session.IsOpen)
            {
                _grid.ShowMessage("连接已断开");
                RaiseStatus();
                return;
            }
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            int version = ++_loadVersion;
            _busy = true;
            _grid.ShowMessage("正在加载…");
            RaiseStatus();
            try
            {
                var watch = Stopwatch.StartNew();
                var tables = await _host.Gate.RunAsync(c => _session.GetTablesAsync(_database, c), ct);
                watch.Stop();
                if (_disposed || ct.IsCancellationRequested || version != _loadVersion) return;

                _source = tables;
                _elapsedMs = watch.Elapsed.TotalMilliseconds;
                Render();
                _host.SetStatus($"已加载 {_database} 的 {tables.Count} 个对象", false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!_disposed && version == _loadVersion)
                {
                    _source = new List<DbTableInfo>();
                    _items = new List<DbTableInfo>();
                    _grid.ShowMessage("加载失败\n" + ex.Message);
                    _host.SetStatus("加载表清单失败：" + FirstLine(ex.Message), true, full: ex.Message);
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

        private void Render()
        {
            _items = new List<DbTableInfo>(_source);
            if (_sortColumn >= 0)
            {
                int column = _sortColumn;
                bool ascending = _sortAscending;
                _items.Sort((a, b) =>
                {
                    int cmp = CompareBy(a, b, column);
                    if (cmp == 0) cmp = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    return ascending ? cmp : -cmp;
                });
            }
            _grid.SetResult(BuildResult(_items));
            if (_sortColumn >= 0) _grid.SetSortIndicator(_sortColumn, _sortAscending);

            int views = _source.Count(t => t.IsView);
            _lblCounts.Text = $"{_source.Count - views} 表 · {views} 视图";
            RaiseStatus();
        }

        private static DbQueryResult BuildResult(List<DbTableInfo> tables)
        {
            var result = new DbQueryResult();
            result.Columns.Add(new DbResultColumn { Name = "名称" });
            result.Columns.Add(new DbResultColumn { Name = "类型" });
            result.Columns.Add(new DbResultColumn { Name = "字符集" });
            result.Columns.Add(new DbResultColumn { Name = "行数" });
            result.Columns.Add(new DbResultColumn { Name = "大小" });
            result.Columns.Add(new DbResultColumn { Name = "更新时间" });
            foreach (var table in tables)
            {
                DateTime? time = table.UpdateTime ?? table.CreateTime;
                result.Rows.Add(new object?[]
                {
                    table.Name,
                    table.IsView ? "视图" : "表",
                    string.IsNullOrEmpty(table.Charset) ? "—" : table.Charset,
                    table.IsView ? (object)"—" : table.RowsEstimate,
                    table.IsView ? (object)"—" : DbWindow.FormatBytes(table.TotalBytes),
                    time.HasValue ? (object)time.Value : "—"
                });
            }
            return result;
        }

        private static int CompareBy(DbTableInfo a, DbTableInfo b, int column)
            => column switch
            {
                0 => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
                1 => a.IsView.CompareTo(b.IsView),
                2 => string.Compare(a.Charset, b.Charset, StringComparison.OrdinalIgnoreCase),
                3 => a.RowsEstimate.CompareTo(b.RowsEstimate),
                4 => a.TotalBytes.CompareTo(b.TotalBytes),
                5 => Nullable.Compare(a.UpdateTime ?? a.CreateTime, b.UpdateTime ?? b.CreateTime),
                _ => 0
            };

        private string? DescribeTip(int index)
        {
            if (index < 0 || index >= _items.Count) return null;
            var table = _items[index];
            var tip = new List<string> { table.Name + (table.IsView ? "（视图）" : "（表）") };
            if (!string.IsNullOrEmpty(table.Comment)) tip.Add("注释：" + table.Comment);
            if (!string.IsNullOrEmpty(table.Engine)) tip.Add("引擎：" + table.Engine);
            if (!string.IsNullOrEmpty(table.Collation)) tip.Add("排序规则：" + table.Collation);
            if (!table.IsView)
            {
                tip.Add($"数据 {DbWindow.FormatBytes(table.DataBytes)} · 索引 {DbWindow.FormatBytes(table.IndexBytes)}");
                if (table.FreeBytes > 0) tip.Add("碎片 " + DbWindow.FormatBytes(table.FreeBytes));
            }
            if (table.UpdateTime.HasValue) tip.Add("更新：" + FormatTime(table.UpdateTime.Value));
            if (table.CreateTime.HasValue) tip.Add("创建：" + FormatTime(table.CreateTime.Value));
            tip.Add("双击打开数据");
            return string.Join("\n", tip);
        }

        private static string FormatTime(DateTime time)
            => time.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

        private static string FirstLine(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int idx = text.IndexOfAny(new[] { '\r', '\n' });
            return idx >= 0 ? text[..idx] : text;
        }

        private void OnGridHeaderClicked(int column)
        {
            if (_disposed || _busy) return;
            if (column == _sortColumn)
            {
                if (_sortAscending) _sortAscending = false;
                else _sortColumn = -1;
            }
            else
            {
                _sortColumn = column;
                _sortAscending = true;
            }
            Render();
        }

        private void OnGridSortRequested(int column, bool ascending)
        {
            if (_disposed || _busy) return;
            _sortColumn = column;
            _sortAscending = ascending;
            Render();
        }

        private void OnRowDoubleClicked(int index)
        {
            if (_disposed || index < 0 || index >= _items.Count) return;
            var table = _items[index];
            _openTable(table.Name, table.IsView);
        }

        private IEnumerable<MenuItem> BuildRowMenu(int index)
        {
            if (_disposed || index < 0 || index >= _items.Count) yield break;
            var table = _items[index];
            if (table.IsView) yield break;
            var copy = new MenuItem { Header = "复制表…" };
            copy.Click += (_, _) => _copyTable(table.Name);
            yield return copy;
        }

        private void RaiseStatus() => StatusChanged?.Invoke();

        public DbStatusInfo GetStatus()
        {
            string rows = _busy ? "加载中…" : $"{_items.Count} 个对象";
            return new DbStatusInfo
            {
                RowsText = rows,
                ElapsedText = _elapsedMs > 0 ? $"{_elapsedMs:0}ms" : "",
                SqlText = "",
                HasPaging = false,
                CanExport = false
            };
        }

        public void RefreshHostState()
        {
            _connectionText.Text = ConnectionText();
        }

        public void RefreshData()
        {
            if (_disposed || _busy) return;
            _ = LoadAsync();
        }

        /// <summary>结构变化后由宿主等待刷新完成，再写最终状态栏。</summary>
        internal Task ReloadAsync() => LoadAsync();

        public void GoToPage(int page)
        {
        }

        public void SetPageSize(int pageSize)
        {
        }

        public void ShowExportMenu(UIElement anchor)
        {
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
