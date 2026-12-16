using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>表/视图数据页签：分页浏览、刷新、页大小切换；只读展示。</summary>
    internal sealed class DbTableDataView : UserControl, IDisposable
    {
        private readonly DbMysqlSession _session;
        private readonly string _database;
        private readonly string _table;
        private readonly Action<string, bool> _setStatus;
        private readonly DbResultGrid _grid = new();
        private readonly Button _btnRefresh;
        private readonly Button _btnPrev;
        private readonly Button _btnNext;
        private readonly Button? _btnStructure;
        private readonly Button? _btnDdl;
        private readonly ComboBox _pageSize;
        private readonly TextBlock _lblPage = new();
        private CancellationTokenSource? _cts;
        private bool _started;
        private bool _disposed;
        private bool _busy;
        private int _page = 1;
        private int _pageSizeValue = 200;
        private int _rowCount;
        private long _totalRows = -1;
        private bool _countAttempted;
        private int _loadVersion;

        public string TableKey => _database + "." + _table;

        /// <summary>表结构变更后重新加载当前页。</summary>
        internal void Reload()
        {
            if (_disposed) return;
            _started = true;
            _ = LoadPageAsync(Math.Max(1, _page));
        }

        public DbTableDataView(DbMysqlSession session, string database, string table, Action<string, bool> setStatus,
            bool isView = false, Action? openStructure = null, Action? showDdl = null)
        {
            _session = session;
            _database = database;
            _table = table;
            _setStatus = setStatus;

            ToolUi.ApplyPanelBackdrop(this);

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var topBar = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 6, 8, 6)
            };
            topBar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            topBar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var topGrid = new Grid();
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var leftScroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false
            };
            var toolbar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock
            {
                Text = _database + "." + _table,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 12, 0)
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            title.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            title.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            toolbar.Children.Add(title);

            _btnRefresh = MakeToolbarButton("刷新");
            _btnPrev = MakeToolbarButton("上一页");
            _btnNext = MakeToolbarButton("下一页");
            _btnPrev.Margin = new Thickness(6, 0, 0, 0);
            _btnNext.Margin = new Thickness(6, 0, 0, 0);
            System.Windows.Automation.AutomationProperties.SetAutomationId(_btnRefresh, "dbTableRefresh");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_btnPrev, "dbTablePrev");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_btnNext, "dbTableNext");
            _btnRefresh.Click += (_, _) => { if (!_busy) _ = LoadPageAsync(_page); };
            _btnPrev.Click += (_, _) => { if (!_busy && _page > 1) _ = LoadPageAsync(_page - 1); };
            _btnNext.Click += (_, _) => { if (!_busy) _ = LoadPageAsync(_page + 1); };
            toolbar.Children.Add(_btnRefresh);
            toolbar.Children.Add(_btnPrev);
            toolbar.Children.Add(_btnNext);

            if (!isView && openStructure != null)
            {
                _btnStructure = MakeToolbarButton("设计表");
                _btnStructure.Margin = new Thickness(10, 0, 0, 0);
                System.Windows.Automation.AutomationProperties.SetAutomationId(_btnStructure, "dbTableStructure");
                _btnStructure.Click += (_, _) => openStructure();
                toolbar.Children.Add(_btnStructure);
            }
            if (showDdl != null)
            {
                _btnDdl = MakeToolbarButton("DDL");
                _btnDdl.Margin = new Thickness(_btnStructure != null ? 6 : 10, 0, 0, 0);
                System.Windows.Automation.AutomationProperties.SetAutomationId(_btnDdl, "dbTableDdl");
                _btnDdl.Click += (_, _) => showDdl();
                toolbar.Children.Add(_btnDdl);
            }

            var sizeLabel = new TextBlock
            {
                Text = "每页",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 4, 0)
            };
            sizeLabel.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            sizeLabel.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            sizeLabel.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            toolbar.Children.Add(sizeLabel);
            _pageSize = ToolUi.MakeCombo(76, new Thickness(0), new object[] { "100", "200", "500", "1000" });
            _pageSize.SelectedItem = "200";
            _pageSize.Width = 76;
            _pageSize.Margin = new Thickness(0);
            System.Windows.Automation.AutomationProperties.SetAutomationId(_pageSize, "dbTablePageSize");
            _pageSize.SelectionChanged += (_, _) =>
            {
                if (_disposed || _busy) return;
                if (_pageSize.SelectedItem is string s && int.TryParse(s, out int size) && size != _pageSizeValue)
                {
                    _pageSizeValue = size;
                    _ = LoadPageAsync(1);
                }
            };
            toolbar.Children.Add(_pageSize);
            leftScroll.Content = toolbar;
            Grid.SetColumn(leftScroll, 0);
            topGrid.Children.Add(leftScroll);

            _lblPage.VerticalAlignment = VerticalAlignment.Center;
            _lblPage.Margin = new Thickness(12, 0, 2, 0);
            _lblPage.TextTrimming = TextTrimming.CharacterEllipsis;
            _lblPage.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblPage.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblPage.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_lblPage, "dbTablePage");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_grid, "dbTableGrid");
            Grid.SetColumn(_lblPage, 1);
            topGrid.Children.Add(_lblPage);
            topBar.Child = topGrid;
            Grid.SetRow(topBar, 0);
            root.Children.Add(topBar);

            var gridHost = new Border
            {
                Margin = new Thickness(8),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Child = _grid
            };
            gridHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            gridHost.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            Grid.SetRow(gridHost, 1);
            root.Children.Add(gridHost);

            Content = root;
            _grid.ShowMessage("展开左侧表并双击打开数据…");
            UpdatePaging();

            Loaded += (_, _) =>
            {
                if (_started || _disposed) return;
                _started = true;
                _ = LoadPageAsync(1);
            };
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

        private async Task LoadPageAsync(int page)
        {
            if (_disposed) return;
            if (!_session.IsOpen)
            {
                _grid.ShowMessage("连接已断开");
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
            UpdatePaging();
            try
            {
                var result = await _session.GetTablePageAsync(_database, _table, page, _pageSizeValue, ct);
                if (_disposed || ct.IsCancellationRequested || version != _loadVersion) return;
                _page = page;
                _rowCount = result.Rows.Count;
                _grid.SetResult(result);
                _busy = false;
                UpdatePaging();
                _setStatus?.Invoke(
                    $"已加载 {_database}.{_table} 第 {page} 页 · {_rowCount} 行" +
                    (result.Truncated ? "（还有更多）" : ""), false);
                _ = LoadCountAsync(version, ct);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!_disposed && version == _loadVersion)
                {
                    _grid.ShowMessage("加载失败\n" + ex.Message);
                    _setStatus?.Invoke("加载表数据失败：" + FirstLine(ex.Message), true);
                }
            }
            finally
            {
                if (!_disposed && version == _loadVersion)
                {
                    _busy = false;
                    UpdatePaging();
                }
            }
        }

        private async Task LoadCountAsync(int version, CancellationToken ct)
        {
            try
            {
                long total = await _session.CountRowsAsync(_database, _table, ct);
                if (_disposed || ct.IsCancellationRequested || version != _loadVersion) return;
                _totalRows = total;
                _countAttempted = true;
                UpdatePaging();
            }
            catch (OperationCanceledException) { }
            catch
            {
                if (!_disposed && version == _loadVersion)
                {
                    _countAttempted = true;
                    UpdatePaging();
                }
            }
        }

        private void UpdatePaging()
        {
            _btnRefresh.IsEnabled = !_busy;
            _btnPrev.IsEnabled = !_busy && _page > 1;
            bool hasNext = _totalRows >= 0
                ? (long)_page * _pageSizeValue < _totalRows
                : _rowCount >= _pageSizeValue;
            _btnNext.IsEnabled = !_busy && hasNext;
            _pageSize.IsEnabled = !_busy;

            long start = _rowCount == 0 ? 0 : (long)(_page - 1) * _pageSizeValue + 1;
            long end = _rowCount == 0 ? 0 : start + _rowCount - 1;
            string range = _rowCount == 0 ? "0 条" : $"{start:N0}-{end:N0}";
            if (_totalRows >= 0)
            {
                long pages = Math.Max(1, (_totalRows + _pageSizeValue - 1) / _pageSizeValue);
                _lblPage.Text = $"第 {_page} / {pages} 页 · {range} · 共 {_totalRows:N0} 行";
            }
            else if (_busy)
            {
                _lblPage.Text = $"第 {_page} 页 · 加载中…";
            }
            else if (_countAttempted)
            {
                _lblPage.Text = $"第 {_page} 页 · {range}";
            }
            else
            {
                _lblPage.Text = $"第 {_page} 页 · {range} · 统计总行数…";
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
