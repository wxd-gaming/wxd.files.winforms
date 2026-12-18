using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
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
    /// SQL 查询页签：工具栏（执行 / 停止 / 更多 + 连接与数据库选择器）、自绘行号与关键字着色的编辑器、
    /// 结果面板（数据表 | 执行 N，右侧 执行摘要 / 执行计划 / 导出结果 / 收起结果）。
    /// </summary>
    internal sealed class DbSqlTabView : UserControl, IDbWorkspaceTab
    {
        private static int _counter;

        private readonly IDbWorkspaceHost _host;
        private readonly int _index;
        private readonly DbSqlEditor _editor = new();
        private readonly DbResultGrid _grid = new();
        private readonly DbResultGrid _planGrid = new();
        private readonly ToolField _search;
        private readonly Button _btnExecute;
        private readonly Button _btnStop;
        private readonly Button _btnData;
        private readonly Button _btnExec;
        private readonly Button _btnSummary;
        private readonly Button _btnPlan;
        private readonly Button _btnCollapse;
        private readonly ComboBox _cboConnection;
        private readonly ComboBox _cboDatabase;
        private readonly Border _resultArea;
        private readonly Border _collapsedBar;
        private readonly UIElement _panelData;
        private readonly UIElement _panelExec;
        private readonly UIElement _panelSummary;
        private readonly UIElement _panelPlan;
        private readonly TextBlock _txtSummary;
        private readonly StackPanel _execList;
        private readonly RowDefinition _editorRow = new();
        private readonly RowDefinition _splitterRow = new();
        private readonly RowDefinition _resultRow = new();
        private CancellationTokenSource? _cts;
        private bool _busy;
        private bool _disposed;
        private bool _collapsed;
        private bool _suppressSelectors;
        private DbQueryResult? _lastResult;
        private List<DbStatementResult> _statements = new();
        private double _elapsedMs;
        private string _lastSql = "";
        private string _activePanel = "data";

        public string TabKey => "sql:" + _index.ToString(CultureInfo.InvariantCulture);
        public string TabIcon => "SQL";

        public string TabTitle
        {
            get
            {
                string conn = _host.ActiveProfile?.Name ?? "未连接";
                string db = _host.CurrentDatabase ?? "未选择数据库";
                return conn + " | " + db;
            }
        }

        public event Action? StatusChanged;

        public DbSqlTabView(IDbWorkspaceHost host)
        {
            _host = host;
            _index = Interlocked.Increment(ref _counter);
            ToolUi.ApplyPanelBackdrop(this);

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(_editorRow);
            root.RowDefinitions.Add(_splitterRow);
            root.RowDefinitions.Add(_resultRow);
            _editorRow.Height = new GridLength(2, GridUnitType.Star);
            _editorRow.MinHeight = 80;
            _splitterRow.Height = new GridLength(4);
            _resultRow.Height = new GridLength(3, GridUnitType.Star);
            _resultRow.MinHeight = 120;

            // 工具栏
            var toolbarBorder = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 6, 8, 6)
            };
            toolbarBorder.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            toolbarBorder.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var toolbarGrid = new Grid();
            toolbarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            toolbarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var leftScroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false
            };
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _btnExecute = MakeButton("▶ 执行", primary: true);
            AutomationProperties.SetAutomationId(_btnExecute, "dbSqlExecute");
            _btnExecute.Click += (_, _) => _ = ExecuteAsync();
            left.Children.Add(_btnExecute);
            _btnStop = MakeButton("停止");
            _btnStop.Margin = new Thickness(6, 0, 0, 0);
            _btnStop.IsEnabled = false;
            AutomationProperties.SetAutomationId(_btnStop, "dbSqlCancel");
            _btnStop.Click += (_, _) => Cancel();
            left.Children.Add(_btnStop);
            var btnMore = MakeButton("≡");
            btnMore.Margin = new Thickness(6, 0, 0, 0);
            btnMore.ToolTip = "更多";
            AutomationProperties.SetAutomationId(btnMore, "dbSqlMore");
            btnMore.Click += (_, e) => ShowMoreMenu(btnMore);
            left.Children.Add(btnMore);
            leftScroll.Content = left;
            Grid.SetColumn(leftScroll, 0);
            toolbarGrid.Children.Add(leftScroll);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _cboConnection = ToolUi.MakeCombo(170, new Thickness(0, 0, 6, 0));
            AutomationProperties.SetAutomationId(_cboConnection, "dbSqlConnection");
            _cboConnection.SelectionChanged += OnConnectionChanged;
            right.Children.Add(_cboConnection);
            _cboDatabase = ToolUi.MakeCombo(170, new Thickness(0));
            AutomationProperties.SetAutomationId(_cboDatabase, "dbSqlDatabase");
            _cboDatabase.SelectionChanged += OnDatabaseChanged;
            right.Children.Add(_cboDatabase);
            Grid.SetColumn(right, 1);
            toolbarGrid.Children.Add(right);
            toolbarBorder.Child = toolbarGrid;
            Grid.SetRow(toolbarBorder, 0);
            root.Children.Add(toolbarBorder);

            // 编辑器
            _editor.Placeholder = "输入 SQL，例如 SELECT VERSION();   Ctrl+Enter / F5 执行（选中文本时仅执行选区）";
            AutomationProperties.SetAutomationId(_editor.Editor, "dbSqlEditor");
            _editor.EditorPreviewKeyDown += (_, e) =>
            {
                bool ctrlEnter = e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control;
                if (!ctrlEnter && e.Key != Key.F5) return;
                e.Handled = true;
                _ = ExecuteAsync();
            };
            var editorHost = new Border
            {
                Margin = new Thickness(8, 8, 8, 0),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Child = _editor
            };
            editorHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            editorHost.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            Grid.SetRow(editorHost, 1);
            root.Children.Add(editorHost);

            var splitter = new GridSplitter
            {
                Height = 4,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                ResizeDirection = GridResizeDirection.Rows,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                Cursor = Cursors.SizeNS
            };
            splitter.SetResourceReference(BackgroundProperty, "Tk.Window");
            Grid.SetRow(splitter, 2);
            root.Children.Add(splitter);

            // 结果面板
            _resultArea = new Border
            {
                Margin = new Thickness(8, 4, 8, 8),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius)
            };
            _resultArea.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            _resultArea.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            var resultGrid = new Grid();
            resultGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            resultGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var headerBorder = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 5, 8, 5)
            };
            headerBorder.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            headerBorder.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var headerLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _btnData = MakeButton("数据表");
            AutomationProperties.SetAutomationId(_btnData, "dbSqlPanelData");
            _btnData.Click += (_, _) => ShowPanel("data");
            headerLeft.Children.Add(_btnData);
            _btnExec = MakeButton("执行 0");
            _btnExec.Margin = new Thickness(6, 0, 0, 0);
            AutomationProperties.SetAutomationId(_btnExec, "dbSqlPanelExec");
            _btnExec.Click += (_, _) => ShowPanel("exec");
            headerLeft.Children.Add(_btnExec);
            Grid.SetColumn(headerLeft, 0);
            headerGrid.Children.Add(headerLeft);

            var headerRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _btnSummary = MakeButton("执行摘要");
            AutomationProperties.SetAutomationId(_btnSummary, "dbSqlPanelSummary");
            _btnSummary.Click += (_, _) => ShowPanel("summary");
            headerRight.Children.Add(_btnSummary);
            _btnPlan = MakeButton("执行计划");
            _btnPlan.Margin = new Thickness(6, 0, 0, 0);
            AutomationProperties.SetAutomationId(_btnPlan, "dbSqlPanelPlan");
            _btnPlan.Click += (_, _) => _ = ShowPlanAsync();
            headerRight.Children.Add(_btnPlan);
            var btnExport = MakeButton("导出结果");
            btnExport.Margin = new Thickness(6, 0, 0, 0);
            AutomationProperties.SetAutomationId(btnExport, "dbSqlExport");
            btnExport.Click += (_, _) => ShowExportMenu(btnExport);
            headerRight.Children.Add(btnExport);
            _btnCollapse = MakeButton("收起结果");
            _btnCollapse.Margin = new Thickness(6, 0, 0, 0);
            AutomationProperties.SetAutomationId(_btnCollapse, "dbSqlCollapse");
            _btnCollapse.Click += (_, _) => SetCollapsed(!_collapsed);
            headerRight.Children.Add(_btnCollapse);
            Grid.SetColumn(headerRight, 1);
            headerGrid.Children.Add(headerRight);
            headerBorder.Child = headerGrid;
            Grid.SetRow(headerBorder, 0);
            resultGrid.Children.Add(headerBorder);

            var content = new Grid();
            Grid.SetRow(content, 1);
            resultGrid.Children.Add(content);

            // 数据表面板：搜索框 + 网格
            var dataGrid = new Grid();
            dataGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            dataGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var searchRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(8, 6, 8, 4),
                VerticalAlignment = VerticalAlignment.Center
            };
            _search = ToolUi.MakeField("搜索…", 220, new Thickness(0));
            AutomationProperties.SetAutomationId(_search.Edit, "dbSqlSearch");
            _search.Edit.TextChanged += (_, _) => _grid.Filter = _search.Edit.Text;
            searchRow.Children.Add(_search);
            Grid.SetRow(searchRow, 0);
            dataGrid.Children.Add(searchRow);
            AutomationProperties.SetAutomationId(_grid, "dbSqlResultGrid");
            _grid.ClientSort = true;
            Grid.SetRow(_grid, 1);
            dataGrid.Children.Add(_grid);
            _panelData = dataGrid;
            content.Children.Add(dataGrid);

            // 执行列表面板
            var execScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            _execList = new StackPanel { Orientation = Orientation.Vertical };
            execScroll.Content = _execList;
            _panelExec = execScroll;
            content.Children.Add(execScroll);

            // 摘要面板
            var summaryScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(10)
            };
            _txtSummary = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = "尚未执行"
            };
            _txtSummary.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            _txtSummary.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontMono");
            _txtSummary.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeMono");
            summaryScroll.Content = _txtSummary;
            _panelSummary = summaryScroll;
            content.Children.Add(summaryScroll);

            // 执行计划面板
            AutomationProperties.SetAutomationId(_planGrid, "dbSqlPlanGrid");
            _panelPlan = _planGrid;
            content.Children.Add(_planGrid);

            _resultArea.Child = resultGrid;
            Grid.SetRow(_resultArea, 3);
            root.Children.Add(_resultArea);

            // 收起后的展开条
            _collapsedBar = new Border
            {
                Margin = new Thickness(8, 4, 8, 8),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Padding = new Thickness(8, 4, 8, 4),
                Visibility = Visibility.Collapsed
            };
            _collapsedBar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            _collapsedBar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var expandBtn = MakeButton("展开结果");
            AutomationProperties.SetAutomationId(expandBtn, "dbSqlExpand");
            expandBtn.Click += (_, _) => SetCollapsed(false);
            _collapsedBar.Child = expandBtn;
            Grid.SetRow(_collapsedBar, 3);
            root.Children.Add(_collapsedBar);

            Content = root;
            _grid.ShowMessage("输入 SQL 并选择连接后点击“执行”");
            _planGrid.ShowMessage("点击“执行计划”查看 EXPLAIN 结果");
            RebuildExecList();
            ShowPanel("data");
            RefreshHostState();
        }

        private static Button MakeButton(string text, bool primary = false)
        {
            var b = new Button { Content = text };
            b.SetResourceReference(FrameworkElement.StyleProperty, primary ? "TkButton" : "TkGhostButton");
            b.MinHeight = ToolUi.RowH;
            b.Height = ToolUi.RowH;
            b.Padding = new Thickness(10, 0, 10, 0);
            return b;
        }

        private void ShowMoreMenu(UIElement anchor)
        {
            var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
            var clear = new MenuItem { Header = "清空编辑器" };
            clear.Click += (_, _) =>
            {
                if (_busy) return;
                _editor.Text = "";
                _grid.ShowMessage("输入 SQL 并选择连接后点击“执行”");
                _lastResult = null;
                _statements = new List<DbStatementResult>();
                _lastSql = "";
                _elapsedMs = 0;
                RebuildExecList();
                _txtSummary.Text = "尚未执行";
                _btnExec.Content = "执行 0";
                ShowPanel("data");
                StatusChanged?.Invoke();
            };
            var copy = new MenuItem { Header = "复制全部 SQL" };
            copy.Click += (_, _) =>
            {
                try { Clipboard.SetText(_editor.Text ?? ""); } catch { }
            };
            menu.Items.Add(clear);
            menu.Items.Add(copy);
            menu.IsOpen = true;
        }

        public void RefreshHostState()
        {
            _suppressSelectors = true;
            try
            {
                _cboConnection.Items.Clear();
                foreach (var profile in _host.Profiles)
                    _cboConnection.Items.Add(profile.Name);
                _cboConnection.SelectedItem = _host.ActiveProfile?.Name;

                _cboDatabase.Items.Clear();
                foreach (string db in _host.Databases)
                    _cboDatabase.Items.Add(db);
                _cboDatabase.SelectedItem = _host.CurrentDatabase;
                _cboDatabase.IsEnabled = _host.Session != null;
            }
            finally
            {
                _suppressSelectors = false;
            }
            StatusChanged?.Invoke();
        }

        private void OnConnectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelectors || _disposed) return;
            string? name = _cboConnection.SelectedItem as string;
            if (name == null || string.Equals(name, _host.ActiveProfile?.Name, StringComparison.Ordinal)) return;
            var profile = _host.Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal));
            if (profile != null) _ = _host.ConnectAsync(profile);
        }

        private void OnDatabaseChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelectors || _disposed) return;
            string? db = _cboDatabase.SelectedItem as string;
            if (string.IsNullOrEmpty(db) || string.Equals(db, _host.CurrentDatabase, StringComparison.Ordinal)) return;
            _ = _host.SelectDatabaseAsync(db);
        }

        private void ShowPanel(string key)
        {
            _activePanel = key;
            _panelData.Visibility = key == "data" ? Visibility.Visible : Visibility.Collapsed;
            _panelExec.Visibility = key == "exec" ? Visibility.Visible : Visibility.Collapsed;
            _panelSummary.Visibility = key == "summary" ? Visibility.Visible : Visibility.Collapsed;
            _panelPlan.Visibility = key == "plan" ? Visibility.Visible : Visibility.Collapsed;
            ApplyPanelStyle(_btnData, key == "data");
            ApplyPanelStyle(_btnExec, key == "exec");
            ApplyPanelStyle(_btnSummary, key == "summary");
            ApplyPanelStyle(_btnPlan, key == "plan");
        }

        private static void ApplyPanelStyle(Button button, bool active)
            => button.SetResourceReference(FrameworkElement.StyleProperty, active ? "TkButton" : "TkGhostButton");

        private void SetCollapsed(bool collapsed)
        {
            _collapsed = collapsed;
            _resultArea.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            _collapsedBar.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
            _btnCollapse.Content = collapsed ? "展开结果" : "收起结果";
            _resultRow.Height = collapsed ? GridLength.Auto : new GridLength(3, GridUnitType.Star);
            _resultRow.MinHeight = collapsed ? 0 : 120;
            _splitterRow.Height = collapsed ? new GridLength(0) : new GridLength(4);
            _editorRow.Height = collapsed ? new GridLength(1, GridUnitType.Star) : new GridLength(2, GridUnitType.Star);
        }

        private void UpdateButtons()
        {
            _btnExecute.IsEnabled = !_busy;
            _btnStop.IsEnabled = _busy;
        }

        private void Cancel()
        {
            try { _cts?.Cancel(); } catch { }
            if (_busy) _host.SetStatus("正在取消 SQL 执行…");
        }

        private string CurrentSql()
            => _editor.SelectedText.Trim().Length > 0 ? _editor.SelectedText : _editor.Text;

        private async Task ExecuteAsync()
        {
            if (_busy || _disposed) return;
            var session = _host.Session;
            if (session == null)
            {
                _host.SetStatus("请先连接数据库", true);
                return;
            }
            string sql = CurrentSql();
            if (string.IsNullOrWhiteSpace(sql))
            {
                _host.SetStatus("请输入要执行的 SQL", true);
                return;
            }
            if (DbSqlGuard.IsDangerous(sql) &&
                Alert.ShowConfirm(_host.Owner,
                    "检测到危险 SQL（DROP/TRUNCATE/无 WHERE 的 UPDATE/DELETE 等），是否继续执行？", "确认执行")
                != MessageBoxResult.Yes)
            {
                _host.SetStatus("已取消执行");
                return;
            }

            _busy = true;
            UpdateButtons();
            try { _cts?.Dispose(); } catch { }
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _host.SetStatus("正在执行 SQL…");
            try
            {
                var exec = await _host.Gate.RunAsync(c => session.ExecuteSqlAsync(sql, 500, c), ct);
                if (_disposed) return;
                _elapsedMs = exec.Elapsed.TotalMilliseconds;
                ApplyExecution(exec.Statements, null);
                _host.SetStatus(BuildShortSummary(), false, true);
            }
            catch (OperationCanceledException)
            {
                _host.SetStatus("已取消执行");
            }
            catch (DbQueryException ex)
            {
                if (_disposed) return;
                ApplyExecution(ex.Partial?.Statements ?? new List<DbStatementResult>(), ex.Message);
                ShowPanel("exec");
                _host.SetStatus("执行失败：" + FirstLine(ex.Message), true, full: ex.Message);
            }
            catch (Exception ex)
            {
                if (_disposed) return;
                _statements = new List<DbStatementResult>();
                _lastResult = null;
                _grid.ShowMessage("执行失败\n" + ex.Message);
                RebuildExecList();
                ShowPanel("data");
                _host.SetStatus("执行失败：" + FirstLine(ex.Message), true, full: ex.Message);
            }
            finally
            {
                _busy = false;
                UpdateButtons();
                StatusChanged?.Invoke();
            }
        }

        private void ApplyExecution(List<DbStatementResult> statements, string? error)
        {
            _statements = statements;
            _lastSql = CurrentSql();
            var display = statements.LastOrDefault(s => s.Result.HasResultSet) ?? statements.LastOrDefault();
            if (display != null && display.Result.HasResultSet)
            {
                _lastResult = display.Result;
                _grid.SetResult(display.Result);
            }
            else
            {
                _lastResult = null;
                long affected = statements.Where(s => !s.Result.HasResultSet)
                    .Sum(s => Math.Max(0, s.Result.AffectedRows));
                _grid.ShowMessage(affected > 0 ? $"执行成功，影响 {affected} 行" : "执行完成");
            }
            _btnExec.Content = "执行 " + statements.Count.ToString(CultureInfo.InvariantCulture);
            RebuildExecList();
            _txtSummary.Text = BuildSummaryText(error);
            if (_activePanel != "data" && string.IsNullOrEmpty(error)) ShowPanel("data");
        }

        private string BuildShortSummary()
        {
            var sb = new StringBuilder();
            if (_statements.Count > 1) sb.Append($"执行 {_statements.Count} 条语句 · ");
            if (_lastResult != null && _lastResult.HasResultSet)
                sb.Append($"返回 {_lastResult.Rows.Count} 行" + (_lastResult.Truncated ? "（已截断到 500 行）" : ""));
            else
            {
                long affected = _statements.Where(s => !s.Result.HasResultSet)
                    .Sum(s => Math.Max(0, s.Result.AffectedRows));
                sb.Append(affected > 0 ? $"影响 {affected} 行" : "执行成功");
            }
            sb.Append($" · {_elapsedMs:0} ms");
            return sb.ToString();
        }

        private string BuildSummaryText(string? error)
        {
            var sb = new StringBuilder();
            sb.Append($"共 {_statements.Count} 条语句 · 总耗时 {_elapsedMs:0} ms");
            if (!string.IsNullOrEmpty(error)) sb.Append("\n错误：").Append(error);
            for (int i = 0; i < _statements.Count; i++)
            {
                var st = _statements[i];
                string type = string.IsNullOrEmpty(st.StatementType) ? "语句" : st.StatementType;
                string result = st.Result.HasResultSet
                    ? $"返回 {st.Result.Rows.Count} 行"
                    : $"影响 {Math.Max(0, st.Result.AffectedRows)} 行";
                sb.Append($"\n#{i + 1} {type} · {result} · {st.Elapsed.TotalMilliseconds:0} ms");
                if (!string.IsNullOrEmpty(st.Error)) sb.Append(" · 失败：").Append(FirstLine(st.Error));
            }
            return sb.ToString();
        }

        private void RebuildExecList()
        {
            _execList.Children.Clear();
            if (_statements.Count == 0)
            {
                var hint = new TextBlock
                {
                    Text = "尚未执行",
                    Margin = new Thickness(10)
                };
                hint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                hint.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                hint.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
                _execList.Children.Add(hint);
                return;
            }
            for (int i = 0; i < _statements.Count; i++)
            {
                var st = _statements[i];
                bool failed = !string.IsNullOrEmpty(st.Error);
                var row = new Border
                {
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(10, 6, 10, 6)
                };
                row.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.Children.Add(MakeCell("#" + (i + 1).ToString(CultureInfo.InvariantCulture), 0, muted: true));
                grid.Children.Add(MakeCell(string.IsNullOrEmpty(st.StatementType) ? "—" : st.StatementType, 1));
                grid.Children.Add(MakeCell(st.Result.HasResultSet
                    ? $"返回 {st.Result.Rows.Count} 行"
                    : $"影响 {Math.Max(0, st.Result.AffectedRows)} 行", 2));
                grid.Children.Add(MakeCell($"{st.Elapsed.TotalMilliseconds:0}ms", 3, muted: true));
                grid.Children.Add(MakeCell(failed ? st.Error : "成功", 4, danger: failed, wrap: true));
                row.Child = grid;
                _execList.Children.Add(row);
            }
        }

        private static TextBlock MakeCell(string text, int column, bool muted = false, bool danger = false, bool wrap = false)
        {
            var tb = new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
                TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                Margin = new Thickness(0, 0, 8, 0)
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty,
                danger ? "Tk.DangerFg" : (muted ? "Tk.Muted" : "Tk.Text"));
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            Grid.SetColumn(tb, column);
            return tb;
        }

        private async Task ShowPlanAsync()
        {
            if (_busy || _disposed) return;
            var session = _host.Session;
            if (session == null)
            {
                _host.SetStatus("请先连接数据库", true);
                return;
            }
            string sql = CurrentSql();
            var statements = SqlScriptSplitter.Split(sql);
            if (statements.Count == 0)
            {
                _host.SetStatus("请输入要分析的 SQL", true);
                return;
            }
            _busy = true;
            UpdateButtons();
            try { _cts?.Dispose(); } catch { }
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _host.SetStatus("正在获取执行计划…");
            try
            {
                string target = statements[0].Trim().TrimEnd(';');
                var exec = await _host.Gate.RunAsync(c => session.ExecuteSqlAsync("EXPLAIN " + target, 500, c), ct);
                if (_disposed) return;
                var result = exec.Statements.Count > 0 ? exec.Statements[0].Result : null;
                _planGrid.SetResult(result);
                ShowPanel("plan");
                _host.SetStatus("执行计划已加载", false, true);
            }
            catch (OperationCanceledException)
            {
                _host.SetStatus("已取消执行计划", false);
            }
            catch (Exception ex)
            {
                _planGrid.ShowMessage("获取执行计划失败\n" + ex.Message);
                ShowPanel("plan");
                _host.SetStatus("获取执行计划失败：" + FirstLine(ex.Message), true, full: ex.Message);
            }
            finally
            {
                _busy = false;
                UpdateButtons();
                StatusChanged?.Invoke();
            }
        }

        public DbStatusInfo GetStatus()
        {
            string rows = "";
            if (_lastResult != null && _lastResult.HasResultSet)
                rows = $"返回 {_lastResult.Rows.Count} 行" + (_lastResult.Truncated ? "（已截断到 500 行）" : "");
            else if (_statements.Count > 0)
            {
                long affected = _statements.Where(s => !s.Result.HasResultSet)
                    .Sum(s => Math.Max(0, s.Result.AffectedRows));
                rows = affected > 0 ? $"影响 {affected} 行" : "执行成功";
            }
            return new DbStatusInfo
            {
                RowsText = rows,
                ElapsedText = _elapsedMs > 0 ? $"{_elapsedMs:0}ms" : "",
                SqlText = _lastSql,
                HasPaging = false,
                CanExport = _lastResult != null && _lastResult.HasResultSet
            };
        }

        public void RefreshData()
        {
            if (_busy || _disposed) return;
            _ = ExecuteAsync();
        }

        public void GoToPage(int page)
        {
        }

        public void SetPageSize(int pageSize)
        {
        }

        public void ShowExportMenu(UIElement anchor)
        {
            if (_disposed) return;
            if (_lastResult == null || !_lastResult.HasResultSet)
            {
                _host.SetStatus("没有可导出的结果集", true);
                return;
            }
            var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
            var item = new MenuItem { Header = "导出结果集" };
            DbExport.AddFormatItems(item, ExportResult);
            menu.Items.Add(item);
            menu.IsOpen = true;
        }

        private void ExportResult(DbExportFormat format)
        {
            if (_lastResult == null || !_lastResult.HasResultSet) return;
            string? table = GuessTable(_lastSql);
            if (format == DbExportFormat.Insert && string.IsNullOrEmpty(table))
            {
                string? input = InputDialog.Prompt(_host.Owner, "导出 SQL INSERT", "请输入目标表名：", "table");
                if (string.IsNullOrWhiteSpace(input)) return;
                table = input.Trim();
            }
            string content = DbExport.Build(format, _lastResult, table ?? "table");
            if (!DbExport.TrySave(_host.Owner, "查询结果", format, content, out string path, out string error))
            {
                if (!string.IsNullOrEmpty(error)) _host.SetStatus("导出失败：" + error, true);
                return;
            }
            _host.SetStatus($"已导出 {_lastResult.Rows.Count:N0} 行到 {path}", false, true);
        }

        private static string? GuessTable(string sql)
        {
            if (string.IsNullOrEmpty(sql)) return null;
            var match = Regex.Match(sql,
                @"\bFROM\s+`?([A-Za-z0-9_$]+)`?(?:\.`?([A-Za-z0-9_$]+)`?)?",
                RegexOptions.IgnoreCase);
            if (!match.Success) return null;
            return match.Groups[2].Success
                ? match.Groups[1].Value + "." + match.Groups[2].Value
                : match.Groups[1].Value;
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
