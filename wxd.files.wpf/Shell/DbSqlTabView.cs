using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
        private static readonly DbHistoryStore HistoryStore = new();
        private static readonly DbSavedQueryStore SavedQueryStore = new();

        private readonly IDbWorkspaceHost _host;
        private readonly int _index;
        private readonly DbSchemaCatalog _catalog;
        private readonly DbSqlEditor _editor = new();
        /// <summary>当前显示的结果集网格；多结果集时随选中的结果页签切换。</summary>
        private DbResultGrid _grid = null!;
        private readonly List<DbResultGrid> _grids = new();
        private Grid _dataHost = null!;
        private readonly StackPanel _resultTabs = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            Visibility = Visibility.Collapsed
        };
        private readonly DbResultGrid _planGrid = new();
        private readonly ToolField _search;
        private readonly Button _btnExecute;
        private readonly Button _btnStop;
        private readonly Button _btnData;
        private readonly Button _btnExec;
        private readonly Button _btnSummary;
        private readonly Button _btnPlan;
        private readonly Button _btnCollapse;
        private readonly Button _btnTxBegin;
        private readonly Button _btnTxCommit;
        private readonly Button _btnTxRollback;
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
        private List<DbStatementResult> _resultSources = new();
        private int _activeResult = -1;
        private double _elapsedMs;
        private string _lastSql = "";
        private string _lastCatalogConn = "";
        private string _activePanel = "data";
        private string? _filePath;
        private Encoding _fileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        private bool _dirty;
        private bool _suppressDirty;

        public string TabKey => "sql:" + _index.ToString(CultureInfo.InvariantCulture);
        public string TabIcon => "SQL";

        public string TabTitle
        {
            get
            {
                if (!string.IsNullOrEmpty(_filePath))
                    return Path.GetFileName(_filePath) + (_dirty ? " *" : "");
                string conn = _host.ActiveProfile?.Name ?? "未连接";
                string db = _host.CurrentDatabase ?? "未选择数据库";
                return conn + " | " + db;
            }
        }

        public string? PendingWorkWarning
        {
            get
            {
                if (_host.Session?.HasManualTransaction == true)
                    return "当前连接有未提交的手动事务，关闭页签不会自动提交或回滚。是否继续？";
                return _dirty && (_editor.Text ?? "").Length > 0
                    ? "SQL 有未保存的修改，关闭页签会丢弃这些修改。是否继续？"
                    : null;
            }
        }

        public event Action? StatusChanged;

        public DbSqlTabView(IDbWorkspaceHost host)
        {
            _host = host;
            _index = Interlocked.Increment(ref _counter);
            _catalog = new DbSchemaCatalog(host);
            _editor.Schema = _catalog;
            _editor.DatabaseProvider = () => _host.CurrentDatabase;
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
            toolbarGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            toolbarGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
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
            left.Children.Add(MakeGroupSeparator());
            var btnOpen = MakeButton("打开…");
            btnOpen.Margin = new Thickness(6, 0, 0, 0);
            btnOpen.ToolTip = "打开 SQL 文件（Ctrl+O）";
            AutomationProperties.SetAutomationId(btnOpen, "dbSqlOpen");
            btnOpen.Click += (_, _) => OpenFile();
            left.Children.Add(btnOpen);
            var btnSave = MakeButton("保存");
            btnSave.Margin = new Thickness(6, 0, 0, 0);
            btnSave.ToolTip = "保存到 .wxd-work\\db-sql\\连接名\\数据库名\\ 下（Ctrl+S），点一下输入文件名";
            AutomationProperties.SetAutomationId(btnSave, "dbSqlSave");
            btnSave.Click += (_, _) => SaveFile(saveAs: false);
            left.Children.Add(btnSave);
            var btnSaveAs = MakeButton("另存为…");
            btnSaveAs.Margin = new Thickness(6, 0, 0, 0);
            AutomationProperties.SetAutomationId(btnSaveAs, "dbSqlSaveAs");
            btnSaveAs.Click += (_, _) => SaveFile(saveAs: true);
            left.Children.Add(btnSaveAs);
            left.Children.Add(MakeGroupSeparator());
            var btnHistory = MakeButton("历史");
            btnHistory.Margin = new Thickness(6, 0, 0, 0);
            btnHistory.ToolTip = "SQL 执行历史：可搜索、双击回填";
            AutomationProperties.SetAutomationId(btnHistory, "dbSqlHistory");
            btnHistory.Click += (_, _) => ShowHistory();
            left.Children.Add(btnHistory);
            var btnSaveQuery = MakeButton("存为查询");
            btnSaveQuery.Margin = new Thickness(6, 0, 0, 0);
            btnSaveQuery.ToolTip = "把当前 SQL（有选区时只存选区）存进查询库，同名会覆盖";
            AutomationProperties.SetAutomationId(btnSaveQuery, "dbSqlSaveQuery");
            btnSaveQuery.Click += (_, _) => SaveAsQuery();
            left.Children.Add(btnSaveQuery);
            var btnSaved = MakeButton("查询库");
            btnSaved.Margin = new Thickness(6, 0, 0, 0);
            btnSaved.ToolTip = "保存的查询：可搜索、双击回填、改名、删除";
            AutomationProperties.SetAutomationId(btnSaved, "dbSqlSavedQueries");
            btnSaved.Click += (_, _) => ShowSavedQueries();
            left.Children.Add(btnSaved);
            var btnFormat = MakeButton("格式化");
            btnFormat.Margin = new Thickness(6, 0, 0, 0);
            btnFormat.ToolTip = "格式化选区或全文（Ctrl+Shift+F），字符串与注释原样保留";
            AutomationProperties.SetAutomationId(btnFormat, "dbSqlFormat");
            btnFormat.Click += (_, _) => FormatSql();
            left.Children.Add(btnFormat);
            var btnBuilder = MakeButton("构建查询");
            btnBuilder.Margin = new Thickness(6, 0, 0, 0);
            btnBuilder.ToolTip = "选择表与列快速生成 SELECT，可插入当前页签或新建页签（只生成不执行）";
            AutomationProperties.SetAutomationId(btnBuilder, "dbSqlQueryBuilder");
            btnBuilder.Click += (_, _) => OpenQueryBuilder();
            left.Children.Add(btnBuilder);
            var btnDialect = MakeButton("方言翻译");
            btnDialect.Margin = new Thickness(6, 0, 0, 0);
            btnDialect.ToolTip = "把 MySQL / MariaDB SQL 翻译为 PostgreSQL / SQL Server / Oracle / SQLite 等方言（只翻译不执行）";
            AutomationProperties.SetAutomationId(btnDialect, "dbSqlDialect");
            btnDialect.Click += (_, _) => OpenDialectTranslator();
            left.Children.Add(btnDialect);
            left.Children.Add(MakeGroupSeparator());
            _btnTxBegin = MakeButton("开始事务");
            _btnTxBegin.Margin = new Thickness(6, 0, 0, 0);
            _btnTxBegin.ToolTip = "开启手动事务：之后执行的语句在提交前不会生效（同一连接的所有页签共用）";
            AutomationProperties.SetAutomationId(_btnTxBegin, "dbSqlTxBegin");
            _btnTxBegin.Click += (_, _) => _ = BeginTransactionAsync();
            left.Children.Add(_btnTxBegin);
            _btnTxCommit = MakeButton("提交");
            _btnTxCommit.Margin = new Thickness(6, 0, 0, 0);
            _btnTxCommit.ToolTip = "提交当前手动事务";
            AutomationProperties.SetAutomationId(_btnTxCommit, "dbSqlTxCommit");
            _btnTxCommit.Click += (_, _) => _ = CommitTransactionAsync();
            left.Children.Add(_btnTxCommit);
            _btnTxRollback = MakeButton("回滚");
            _btnTxRollback.Margin = new Thickness(6, 0, 0, 0);
            _btnTxRollback.ToolTip = "回滚当前手动事务，撤销事务内的全部修改";
            AutomationProperties.SetAutomationId(_btnTxRollback, "dbSqlTxRollback");
            _btnTxRollback.Click += (_, _) => _ = RollbackTransactionAsync();
            left.Children.Add(_btnTxRollback);
            left.Children.Add(MakeGroupSeparator());
            var btnMore = MakeButton("≡");
            btnMore.Margin = new Thickness(6, 0, 0, 0);
            btnMore.ToolTip = "更多";
            AutomationProperties.SetAutomationId(btnMore, "dbSqlMore");
            btnMore.Click += (_, e) => ShowMoreMenu(btnMore);
            left.Children.Add(btnMore);
            leftScroll.Content = left;
            Grid.SetRow(leftScroll, 0);
            Grid.SetColumn(leftScroll, 0);
            Grid.SetColumnSpan(leftScroll, 2);
            toolbarGrid.Children.Add(leftScroll);

            // 连接/数据库选择器独占第二行，避免与左侧工具按钮互相遮挡
            var right = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 6, 0, 0)
            };
            _cboConnection = ToolUi.MakeCombo(170, new Thickness(0, 0, 6, 0));
            AutomationProperties.SetAutomationId(_cboConnection, "dbSqlConnection");
            _cboConnection.SelectionChanged += OnConnectionChanged;
            right.Children.Add(_cboConnection);
            _cboDatabase = ToolUi.MakeCombo(170, new Thickness(0));
            AutomationProperties.SetAutomationId(_cboDatabase, "dbSqlDatabase");
            _cboDatabase.SelectionChanged += OnDatabaseChanged;
            right.Children.Add(_cboDatabase);
            Grid.SetRow(right, 1);
            Grid.SetColumn(right, 0);
            Grid.SetColumnSpan(right, 2);
            toolbarGrid.Children.Add(right);
            toolbarBorder.Child = toolbarGrid;
            Grid.SetRow(toolbarBorder, 0);
            root.Children.Add(toolbarBorder);

            // 编辑器
            _editor.Placeholder = "输入 SQL，例如 SELECT VERSION();   Ctrl+Enter / F5 执行（选中文本时仅执行选区）   Ctrl+Space 补全";
            AutomationProperties.SetAutomationId(_editor.Editor, "dbSqlEditor");
            _editor.Editor.ContextMenu = BuildEditorMenu();
            _editor.TextChanged += (_, _) =>
            {
                if (_suppressDirty || _dirty) return;
                _dirty = true;
                StatusChanged?.Invoke();
            };
            _editor.EditorPreviewKeyDown += (_, e) =>
            {
                if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S)
                {
                    e.Handled = true;
                    SaveFile(saveAs: false);
                    return;
                }
                if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O)
                {
                    e.Handled = true;
                    OpenFile();
                    return;
                }
                if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.F)
                {
                    e.Handled = true;
                    FormatSql();
                    return;
                }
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
            headerLeft.Children.Add(_resultTabs);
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
            _dataHost = dataGrid;
            _grid = CreateResultGrid(0);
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

        /// <summary>工具栏分组竖线：把「执行 / 文件 / 历史与格式化 / 事务 / 更多」几组按钮隔开。</summary>
        private static Border MakeGroupSeparator()
        {
            var line = new Border
            {
                Width = 1,
                Height = ToolUi.RowH - 8,
                Margin = new Thickness(8, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            line.SetResourceReference(Border.BackgroundProperty, "Tk.Divider");
            return line;
        }

        private DbResultGrid CreateResultGrid(int index)
        {
            var grid = new DbResultGrid { ClientSort = true };
            grid.CopyFinished += (text, error) => _host.SetStatus(text, error, !error);
            AutomationProperties.SetAutomationId(grid, index == 0 ? "dbSqlResultGrid" : "dbSqlResultGrid" + index);
            Grid.SetRow(grid, 1);
            _dataHost.Children.Add(grid);
            _grids.Add(grid);
            return grid;
        }

        /// <summary>多结果集时在结果区顶部给出“结果 N”，每个有结果集的语句一个；只有一个结果集时保持原样不显示。</summary>
        private void RebuildResultTabs()
        {
            _resultTabs.Children.Clear();
            if (_resultSources.Count <= 1)
            {
                _resultTabs.Visibility = Visibility.Collapsed;
                return;
            }
            _resultTabs.Visibility = Visibility.Visible;
            for (int i = 0; i < _resultSources.Count; i++)
            {
                var st = _resultSources[i];
                var btn = MakeButton("结果 " + (i + 1).ToString(CultureInfo.InvariantCulture) +
                                     " · " + st.Result.Rows.Count.ToString(CultureInfo.InvariantCulture) + " 行");
                btn.Margin = new Thickness(6, 0, 0, 0);
                btn.ToolTip = FirstLine(st.Sql);
                AutomationProperties.SetAutomationId(btn, "dbSqlResultTab" + (i + 1).ToString(CultureInfo.InvariantCulture));
                int index = i;
                btn.Click += (_, _) =>
                {
                    _activeResult = index;
                    ApplyActiveGrid();
                    ShowPanel("data");
                    StatusChanged?.Invoke();
                };
                _resultTabs.Children.Add(btn);
            }
            ApplyResultTabStyles();
        }

        private void ApplyResultTabStyles()
        {
            for (int i = 0; i < _resultTabs.Children.Count; i++)
            {
                if (_resultTabs.Children[i] is not Button btn) continue;
                btn.SetResourceReference(FrameworkElement.StyleProperty,
                    i == _activeResult ? "TkButton" : "TkGhostButton");
            }
        }

        private void ApplyActiveGrid()
        {
            if (_activeResult < 0 || _activeResult >= _resultSources.Count)
            {
                for (int i = 0; i < _grids.Count; i++)
                    _grids[i].Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
                _grid = _grids[0];
                return;
            }
            for (int i = 0; i < _grids.Count; i++)
                _grids[i].Visibility = i == _activeResult ? Visibility.Visible : Visibility.Collapsed;
            _grid = _grids[_activeResult];
            _grid.Filter = _search.Edit.Text;
            _lastResult = _resultSources[_activeResult].Result;
            ApplyResultTabStyles();
        }

        /// <summary>清掉所有结果集，只在第一个网格上显示一条消息（执行失败、清空编辑器时用）。</summary>
        private void ResetResults(string message)
        {
            _resultSources = new List<DbStatementResult>();
            _activeResult = -1;
            _lastResult = null;
            _resultTabs.Children.Clear();
            _resultTabs.Visibility = Visibility.Collapsed;
            for (int i = 0; i < _grids.Count; i++)
                _grids[i].Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
            _grid = _grids[0];
            _grid.ShowMessage(message);
        }

        private void ShowMoreMenu(UIElement anchor)
        {
            var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
            var clear = new MenuItem { Header = "清空编辑器" };
            clear.Click += (_, _) =>
            {
                if (_busy) return;
                _editor.Text = "";
                ResetResults("输入 SQL 并选择连接后点击“执行”");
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
            var history = new MenuItem { Header = "执行历史…" };
            history.Click += (_, _) => ShowHistory();
            menu.Items.Add(history);
            var saveQuery = new MenuItem { Header = "存为查询…" };
            saveQuery.Click += (_, _) => SaveAsQuery();
            menu.Items.Add(saveQuery);
            var savedQueries = new MenuItem { Header = "保存的查询…" };
            savedQueries.Click += (_, _) => ShowSavedQueries();
            menu.Items.Add(savedQueries);
            var format = new MenuItem { Header = "格式化 SQL" };
            format.Click += (_, _) => FormatSql();
            menu.Items.Add(format);
            var dialect = new MenuItem { Header = "方言翻译…" };
            dialect.Click += (_, _) => OpenDialectTranslator();
            menu.Items.Add(dialect);
            menu.Items.Add(DbSqlSnippets.BuildMenu(_editor));
            menu.IsOpen = true;
        }

        /// <summary>编辑器右键：默认菜单被顶替，剪贴板三项要自己补上。</summary>
        private ContextMenu BuildEditorMenu()
        {
            var menu = new ContextMenu();
            var cut = new MenuItem { Header = "剪切" };
            cut.Click += (_, _) => _editor.Editor.Cut();
            var copy = new MenuItem { Header = "复制" };
            copy.Click += (_, _) => _editor.Editor.Copy();
            var paste = new MenuItem { Header = "粘贴" };
            paste.Click += (_, _) => _editor.Editor.Paste();
            menu.Items.Add(cut);
            menu.Items.Add(copy);
            menu.Items.Add(paste);
            menu.Items.Add(new Separator());
            var history = new MenuItem { Header = "执行历史…" };
            history.Click += (_, _) => ShowHistory();
            menu.Items.Add(history);
            var saveQuery = new MenuItem { Header = "存为查询…" };
            saveQuery.Click += (_, _) => SaveAsQuery();
            menu.Items.Add(saveQuery);
            var savedQueries = new MenuItem { Header = "保存的查询…" };
            savedQueries.Click += (_, _) => ShowSavedQueries();
            menu.Items.Add(savedQueries);
            var format = new MenuItem { Header = "格式化 SQL" };
            format.Click += (_, _) => FormatSql();
            menu.Items.Add(format);
            var dialect = new MenuItem { Header = "方言翻译…" };
            dialect.Click += (_, _) => OpenDialectTranslator();
            menu.Items.Add(dialect);
            menu.Items.Add(DbSqlSnippets.BuildMenu(_editor));
            return menu;
        }

        /// <summary>填入 SQL 文本（模板或外部脚本），不绑定文件，也不算已修改。</summary>
        internal void SetSql(string sql)
        {
            _suppressDirty = true;
            try { _editor.Text = sql; }
            finally { _suppressDirty = false; }
            _dirty = false;
            StatusChanged?.Invoke();
        }

        internal void FocusEditor() => _editor.Focus();

        /// <summary>查询构建器：选表 / 列生成 SELECT，只填入不执行。</summary>
        private void OpenQueryBuilder()
        {
            var session = _host.Session;
            if (session == null)
            {
                _host.SetStatus("请先连接数据库", true);
                return;
            }
            var result = DbQueryBuilderDialog.Show(_host.Owner, session, _host.Gate, _host.Databases, _host.CurrentDatabase);
            if (result == null) return;
            if (!ReferenceEquals(_host.Session, session)) return;
            var (sql, newTab) = result.Value;
            if (newTab)
            {
                _host.OpenSqlTabWithSql(sql);
                _host.SetStatus("已在新 SQL 页签填入构建的查询（未执行）", false, true);
            }
            else
            {
                InsertSqlAtCaret(sql);
                _host.SetStatus("已把构建的查询插到光标处（未执行）", false, true);
            }
        }

        /// <summary>方言翻译：把 MySQL / MariaDB SQL 翻成其他目标方言，只翻译不执行。</summary>
        private void OpenDialectTranslator()
        {
            if (_busy || _disposed) return;
            string text = _editor.SelectionLength > 0 ? _editor.SelectedText : (_editor.Text ?? "");
            if (text.Trim().Length == 0)
            {
                _host.SetStatus("没有可翻译的 SQL", true);
                return;
            }
            var result = DbDialectDialog.Show(_host.Owner, text);
            if (result == null) return;
            var (sql, newTab) = result.Value;
            if (newTab)
            {
                _host.OpenSqlTabWithSql(sql);
                _host.SetStatus("已在新 SQL 页签填入方言翻译结果（未执行）", false, true);
            }
            else
            {
                InsertSqlAtCaret(sql);
                _host.SetStatus("已把方言翻译结果插到光标处（未执行）", false, true);
            }
        }

        /// <summary>编辑器当前全文（页签恢复时落盘用）。</summary>
        internal string EditorFullText => _editor.EditorText;

        /// <summary>把 SQL 插到光标处（替换选区），用于「从对象树生成语句」。</summary>
        internal void InsertSqlAtCaret(string sql)
        {
            _editor.Editor.SelectedText = sql;
            _editor.Focus();
        }

        internal Task RunAsync() => ExecuteAsync();

        /// <summary>打开执行历史，回填（替换）或插入到光标处。</summary>
        private void ShowHistory()
        {
            if (_busy || _disposed) return;
            var picked = DbHistoryDialog.Show(_host.Owner);
            if (picked == null) return;
            var (sql, insertAtCaret) = picked.Value;
            if (insertAtCaret) _editor.Editor.SelectedText = sql;
            else _editor.Text = sql;
            _editor.Focus();
            _host.SetStatus("已从执行历史回填 SQL", false, true);
        }

        /// <summary>把当前 SQL（有选区时只取选区）存进查询库；同名覆盖。</summary>
        private void SaveAsQuery()
        {
            if (_busy || _disposed) return;
            string sql = _editor.SelectionLength > 0 ? _editor.SelectedText : (_editor.Text ?? "");
            if (sql.Trim().Length == 0)
            {
                _host.SetStatus("编辑器里没有可保存的 SQL", true);
                return;
            }
            string? name = InputDialog.Prompt(_host.Owner, "存为查询",
                "给这条查询起个名字（同名会覆盖已有条目）：", DbSavedQueryStore.SuggestName(sql));
            if (string.IsNullOrWhiteSpace(name)) return;
            var entry = new DbSavedQuery
            {
                Name = name,
                Sql = sql,
                Connection = _host.ActiveProfile?.Name ?? "",
                Database = _host.CurrentDatabase ?? ""
            };
            if (!SavedQueryStore.Add(entry, out string error, out bool overwritten))
            {
                _host.SetStatus("保存查询失败：" + error, true);
                return;
            }
            _host.SetStatus(overwritten ? $"已覆盖同名查询「{name}」" : $"已保存查询「{name}」", false, true);
        }

        /// <summary>打开查询库，回填（替换）或插入到光标处。</summary>
        private void ShowSavedQueries()
        {
            if (_busy || _disposed) return;
            var picked = DbSavedQueryDialog.Show(_host.Owner);
            if (picked == null) return;
            var (sql, insertAtCaret) = picked.Value;
            if (insertAtCaret) _editor.Editor.SelectedText = sql;
            else _editor.Text = sql;
            _editor.Focus();
            _host.SetStatus("已从查询库回填 SQL", false, true);
        }

        /// <summary>格式化选区（没有选区时格式化全文）；字符串、注释与反引号标识符原样保留。</summary>
        private void FormatSql()
        {
            if (_busy || _disposed) return;
            string text = _editor.Text ?? "";
            if (text.Trim().Length == 0) return;
            int start = _editor.SelectionStart;
            int length = _editor.SelectionLength;
            if (length > 0 && start >= 0 && start + length <= text.Length)
            {
                string formatted = DbSqlFormatter.Format(text.Substring(start, length));
                _editor.Text = text[..start] + formatted + text[(start + length)..];
                _editor.Editor.Select(start, formatted.Length);
            }
            else
            {
                string formatted = DbSqlFormatter.Format(text);
                _editor.Text = formatted;
                _editor.Editor.CaretIndex = Math.Min(Math.Max(0, start), formatted.Length);
            }
            _editor.Focus();
            _host.SetStatus("已格式化 SQL", false, true);
        }

        private void RecordHistory(string sql, bool success, double elapsedMs, int statements, long rows, string error)
        {
            try
            {
                var entry = new DbHistoryEntry
                {
                    Connection = _host.ActiveProfile?.Name ?? "",
                    Database = _host.CurrentDatabase ?? "",
                    Sql = sql,
                    ElapsedMs = elapsedMs,
                    Success = success,
                    Error = error ?? "",
                    StatementCount = statements,
                    Rows = rows
                };
                HistoryStore.Append(entry, out _);
            }
            catch
            {
                // 历史只是辅助功能，写失败不影响查询本身
            }
        }

        private static long TotalRows(List<DbStatementResult> statements)
        {
            long rows = 0;
            foreach (var s in statements)
                rows += s.Result.HasResultSet ? s.Result.Rows.Count : Math.Max(0, s.Result.AffectedRows);
            return rows;
        }

        /// <summary>载入 SQL 文件并绑定到当前页签；启动时恢复上次保存的 SQL 也走这里。</summary>
        public bool LoadFile(string path, out string error)
        {
            error = "";
            try
            {
                string text = TextFileReader.ReadAllText(path);
                Encoding encoding = TextFileReader.DetectEncoding(path);
                _suppressDirty = true;
                try { _editor.Text = text; }
                finally { _suppressDirty = false; }
                _filePath = path;
                _fileEncoding = encoding;
                _dirty = false;
                _host.RememberSqlFile(path);
                StatusChanged?.Invoke();
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private void OpenFile()
        {
            if (_busy || _disposed) return;
            if (_dirty && (_editor.Text ?? "").Length > 0 &&
                Alert.ShowConfirm(_host.Owner, "编辑器里的 SQL 还没保存，打开文件会替换它。继续吗？", "打开 SQL 文件")
                != MessageBoxResult.Yes) return;

            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "打开 SQL 文件",
                Filter = "SQL 脚本 (*.sql)|*.sql|所有文件 (*.*)|*.*"
            };
            ApplyStartDirectory(dialog);
            if (dialog.ShowDialog(_host.Owner) != true) return;
            if (LoadFile(dialog.FileName, out string error))
                _host.SetStatus("已打开 " + dialog.FileName, false, true);
            else
                _host.SetStatus("打开失败：" + error, true, full: error);
        }

        private void SaveFile(bool saveAs)
        {
            if (_busy || _disposed) return;
            string path;
            if (saveAs)
            {
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "保存 SQL 文件",
                    Filter = "SQL 脚本 (*.sql)|*.sql|所有文件 (*.*)|*.*",
                    DefaultExt = "sql",
                    AddExtension = true,
                    FileName = string.IsNullOrEmpty(_filePath) ? DefaultSqlFileName : Path.GetFileName(_filePath)
                };
                ApplyStartDirectory(dialog);
                if (dialog.ShowDialog(_host.Owner) != true) return;
                path = dialog.FileName;
            }
            else
            {
                string directory = SqlDirectory();
                string? name = InputDialog.Prompt(_host.Owner, "保存 SQL",
                    "保存到 " + directory + "\n文件名：",
                    string.IsNullOrEmpty(_filePath) ? DefaultSqlFileName : Path.GetFileName(_filePath));
                if (name == null) return;
                path = Path.Combine(directory, NormalizeSqlFileName(name));
                if (File.Exists(path) &&
                    Alert.ShowConfirm(_host.Owner, "文件已存在，覆盖吗？\n" + path, "保存 SQL") != MessageBoxResult.Yes) return;
                try
                {
                    Directory.CreateDirectory(directory);
                }
                catch (Exception ex)
                {
                    _host.SetStatus("保存失败：" + ex.Message, true, full: ex.Message);
                    return;
                }
            }
            if (!AtomicFileWriter.TryWriteAllText(path, _editor.Text ?? "", _fileEncoding, out string error))
            {
                _host.SetStatus("保存失败：" + error, true, full: error);
                return;
            }
            _filePath = path;
            _dirty = false;
            _host.RememberSqlFile(path);
            _host.SetStatus("已保存 " + path, false, true);
            StatusChanged?.Invoke();
        }

        private const string DefaultSqlFileName = "新建查询.sql";

        /// <summary>SQL 落盘目录：{exe}\.wxd-work\db-sql\连接名\数据库名\，和连接档案、筛选同一套工作目录。</summary>
        private string SqlDirectory() => SqlDirectoryOf(_host.ActiveProfile?.Name, _host.CurrentDatabase);

        internal static string SqlDirectoryOf(string? connectionName, string? database)
        {
            string connection = SanitizePathSegment(string.IsNullOrEmpty(connectionName) ? "未连接" : connectionName!);
            string db = SanitizePathSegment(string.IsNullOrEmpty(database) ? "未选择数据库" : database!);
            return Path.Combine(AppContext.BaseDirectory, ".wxd-work", "db-sql", connection, db);
        }

        /// <summary>某连接+库下已保存的 SQL 文件（按名字排序）。</summary>
        internal static List<string> SavedSqlFiles(string? connectionName, string? database)
        {
            try
            {
                string dir = SqlDirectoryOf(connectionName, database);
                return Directory.Exists(dir)
                    ? Directory.GetFiles(dir, "*.sql").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList()
                    : new List<string>();
            }
            catch (Exception)
            {
                return new List<string>();
            }
        }

        internal string? FilePath => _filePath;

        private static string NormalizeSqlFileName(string input)
        {
            string name = input.Trim();
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            if (name.Length == 0) name = DefaultSqlFileName;
            if (!name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)) name += ".sql";
            return name;
        }

        private static string SanitizePathSegment(string value)
        {
            string segment = value.Trim();
            foreach (char c in Path.GetInvalidFileNameChars()) segment = segment.Replace(c, '_');
            if (segment.Length == 0 || segment == "." || segment == "..") segment = "_";
            return segment;
        }

        private void ApplyStartDirectory(Microsoft.Win32.FileDialog dialog)
        {
            if (string.IsNullOrEmpty(_filePath)) return;
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dialog.InitialDirectory = dir;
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
            _editor.CloseCompletion();
            UpdateButtons();
            string conn = _host.ActiveProfile?.Name ?? "";
            if (!string.Equals(conn, _lastCatalogConn, StringComparison.OrdinalIgnoreCase))
            {
                _lastCatalogConn = conn;
                _catalog.Invalidate();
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
            var session = _host.Session;
            bool inTx = session?.HasManualTransaction == true;
            _btnTxBegin.IsEnabled = session != null && !inTx && !_busy;
            _btnTxCommit.IsEnabled = inTx && !_busy;
            _btnTxRollback.IsEnabled = inTx && !_busy;
            // 没有事务时收起提交/回滚，工具栏只留「开始事务」，开启后再露出两个出口
            _btnTxBegin.Visibility = inTx ? Visibility.Collapsed : Visibility.Visible;
            _btnTxCommit.Visibility = inTx ? Visibility.Visible : Visibility.Collapsed;
            _btnTxRollback.Visibility = inTx ? Visibility.Visible : Visibility.Collapsed;
        }

        private async Task BeginTransactionAsync()
        {
            if (_busy || _disposed) return;
            var session = _host.Session;
            if (session == null)
            {
                _host.SetStatus("请先连接数据库", true);
                return;
            }
            try
            {
                await _host.Gate.RunAsync(_ => session.BeginManualTransactionAsync(), CancellationToken.None);
                UpdateButtons();
                StatusChanged?.Invoke();
                _host.SetStatus("已开启事务：后续语句在提交前不会生效（同一连接的所有页签共用）", false, true);
            }
            catch (Exception ex)
            {
                _host.SetStatus("开启事务失败：" + FirstLine(ex.Message), true, full: ex.Message);
            }
        }

        private async Task CommitTransactionAsync()
        {
            if (_busy || _disposed) return;
            var session = _host.Session;
            if (session == null)
            {
                _host.SetStatus("请先连接数据库", true);
                return;
            }
            try
            {
                await _host.Gate.RunAsync(_ => session.CommitManualTransactionAsync(), CancellationToken.None);
                UpdateButtons();
                StatusChanged?.Invoke();
                _host.SetStatus("事务已提交", false, true);
            }
            catch (Exception ex)
            {
                UpdateButtons();
                _host.SetStatus("提交事务失败：" + FirstLine(ex.Message), true, full: ex.Message);
            }
        }

        private async Task RollbackTransactionAsync()
        {
            if (_busy || _disposed) return;
            var session = _host.Session;
            if (session == null)
            {
                _host.SetStatus("请先连接数据库", true);
                return;
            }
            try
            {
                await _host.Gate.RunAsync(_ => session.RollbackManualTransactionAsync(), CancellationToken.None);
                UpdateButtons();
                StatusChanged?.Invoke();
                _host.SetStatus("事务已回滚", false, true);
            }
            catch (Exception ex)
            {
                UpdateButtons();
                _host.SetStatus("回滚事务失败：" + FirstLine(ex.Message), true, full: ex.Message);
            }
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
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var exec = await _host.Gate.RunAsync(c => session.ExecuteScriptAsync(sql, 500, c), ct);
                if (_disposed) return;
                _elapsedMs = exec.Elapsed.TotalMilliseconds;
                ApplyExecution(exec.Statements, null);
                _host.SetStatus(BuildShortSummary(), false, true);
                RecordHistory(sql, true, _elapsedMs, exec.Statements.Count, TotalRows(exec.Statements), "");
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
                RecordHistory(sql, false, sw.Elapsed.TotalMilliseconds, ex.Partial?.Statements.Count ?? 0, 0, ex.Message);
            }
            catch (Exception ex)
            {
                if (_disposed) return;
                _statements = new List<DbStatementResult>();
                ResetResults("执行失败\n" + ex.Message);
                RebuildExecList();
                ShowPanel("data");
                _host.SetStatus("执行失败：" + FirstLine(ex.Message), true, full: ex.Message);
                RecordHistory(sql, false, sw.Elapsed.TotalMilliseconds, 0, 0, ex.Message);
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
            _resultSources = statements.Where(s => s.Result.HasResultSet).ToList();
            while (_grids.Count < _resultSources.Count) CreateResultGrid(_grids.Count);
            for (int i = 0; i < _resultSources.Count; i++)
                _grids[i].SetResult(_resultSources[i].Result);

            if (_resultSources.Count > 0)
            {
                _activeResult = _resultSources.Count - 1;
                _lastResult = _resultSources[_activeResult].Result;
            }
            else
            {
                _activeResult = -1;
                _lastResult = null;
                long affected = statements.Where(s => !s.Result.HasResultSet)
                    .Sum(s => Math.Max(0, s.Result.AffectedRows));
                _grids[0].ShowMessage(affected > 0 ? $"执行成功，影响 {affected} 行" : "执行完成");
            }
            RebuildResultTabs();
            ApplyActiveGrid();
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
            if (_resultSources.Count > 1) sb.Append($" · {_resultSources.Count} 个结果集");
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
                string one = OneLine(st.Sql);
                if (one.Length > 0) sb.Append("\n    ").Append(one);
            }
            return sb.ToString();
        }

        /// <summary>把语句压成一行显示，多行 SQL 在摘要里更好对齐。</summary>
        private static string OneLine(string sql)
        {
            var sb = new StringBuilder();
            bool pendingSpace = false;
            foreach (char ch in sql ?? "")
            {
                if (char.IsWhiteSpace(ch))
                {
                    pendingSpace = sb.Length > 0;
                    continue;
                }
                if (pendingSpace)
                {
                    sb.Append(' ');
                    pendingSpace = false;
                }
                sb.Append(ch);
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
                var stack = new StackPanel { Orientation = Orientation.Vertical };
                stack.Children.Add(grid);
                string one = OneLine(st.Sql);
                if (one.Length > 0)
                {
                    var sqlText = new TextBlock
                    {
                        Text = one,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 3, 8, 0)
                    };
                    sqlText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                    sqlText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontMono");
                    sqlText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeMono");
                    stack.Children.Add(sqlText);
                }
                row.Child = stack;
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
            if (_resultSources.Count > 1)
                rows = rows.Length > 0 ? rows + $" · {_resultSources.Count} 个结果集" : $"{_resultSources.Count} 个结果集";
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
            if (!DbExport.TrySave(_host.Owner, "查询结果", format, _lastResult, table ?? "table",
                    out string path, out string error))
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
            _editor.Schema = null;
            _editor.CloseCompletion();
            _catalog.Dispose();
        }
    }
}
