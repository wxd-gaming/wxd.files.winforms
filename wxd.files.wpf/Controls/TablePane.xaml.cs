using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 单个表格页签：把 FileDataCache 解析出的 FileTableData 铺成 ListView/GridView。
    /// 列是运行期按数据生成的，GridView 只认反射属性、不认 ITypedList，
    /// 所以每格用 [i] 索引器绑定、行号用 LineText，避免为每列合成属性。
    /// </summary>
    public partial class TablePane : UserControl
    {
        private const double DataColWidth = 120;
        private const double LineColWidth = 50;
        private Border? _hdrPad;

        /// <summary>一行。只持有源行引用，行号口径与 WinForms 一致（优先物理行号）。</summary>
        internal sealed class RowVm : INotifyPropertyChanged
        {
            public TableRow Data { get; set; } = null!;
            /// <summary>在 _all 里的下标，冻结行带用它区分「字段/类型行」和真正的数据行</summary>
            public int Index { get; set; }
            /// <summary>原始行号 = _dt.Rows / _data.Rows 下标，与 Index 恒等，保存链按此定位（保留字段以贴齐 WinForms 口径）</summary>
            public int Orig { get; set; }
            public bool IsBand { get; set; }
            private HashSet<int>? _matchCols;
            /// <summary>过滤命中的原始列号，非空即这些格子红字加粗（口径同 WinForms）</summary>
            public HashSet<int>? MatchCols
            {
                get => _matchCols;
                set
                {
                    if (ReferenceEquals(_matchCols, value)) return;
                    _matchCols = value;
                    PropertyChanged?.Invoke(this, _cellStyleArgs);
                }
            }

            /// <summary>前景色单绑定的入口：返回自身，让 converter 能同时拿到整行状态与列号。
            /// 状态变化时通知该属性，避免为每格挂多条绑定拖慢大表首屏。</summary>
            public RowVm CellStyleSource => this;

            private bool _marked;
            /// <summary>行标记：整行左侧强调条。底色由 ListView 的选中触发负责，这里只补条。</summary>
            public bool Marked
            {
                get => _marked;
                set
                {
                    if (_marked == value) return;
                    _marked = value;
                    PropertyChanged?.Invoke(this, _markedArgs);
                    PropertyChanged?.Invoke(this, _cellStyleArgs);
                }
            }

            private bool _editRow;
            /// <summary>本行处于行编辑态：单元格模板从只读文本切成可编辑框（C6.3）。</summary>
            public bool EditRow
            {
                get => _editRow;
                set
                {
                    if (_editRow == value) return;
                    _editRow = value;
                    PropertyChanged?.Invoke(this, _editRowArgs);
                    PropertyChanged?.Invoke(this, _cellBgArgs);
                }
            }

            private bool _unsaved;
            /// <summary>本行有已提交但写盘失败的修改：黄色底，改过的格转红（C6.17）。</summary>
            public bool Unsaved
            {
                get => _unsaved;
                set
                {
                    if (_unsaved == value) return;
                    _unsaved = value;
                    PropertyChanged?.Invoke(this, _unsavedArgs);
                    PropertyChanged?.Invoke(this, _cellBgArgs);
                }
            }

            /// <summary>编辑/未保存态下，本行相对快照改过的原始列集合（C6.6 变更记账）。</summary>
            public HashSet<int>? ChangedCols { get; set; }

            private bool _highlight;
            /// <summary>高级过滤「保留所有行」时，匹配到的整行高亮（黄色底，口径同 WinForms）。</summary>
            public bool Highlight
            {
                get => _highlight;
                set
                {
                    if (_highlight == value) return;
                    _highlight = value;
                    PropertyChanged?.Invoke(this, _highlightArgs);
                    PropertyChanged?.Invoke(this, _cellStyleArgs);
                }
            }

            private static readonly PropertyChangedEventArgs _highlightArgs = new(nameof(Highlight));
            /// <summary>是否为「新增行」：Esc 退出时整行删除，复制行不算（C6.9/C6.11）。</summary>
            public bool IsNewRow { get; set; }

            /// <summary>内容区显示行号（0-based，跳过冻结行；版本对比差异着色按此对齐 WinForms 的 DGV RowIndex）。</summary>
            public int DisplayIndex { get; set; } = -1;

            private bool _isRowSelected;
            /// <summary>本行是否被选中：版本对比选中态差异底色靠它切换（WinForms 的 SelectionBackColor）。</summary>
            public bool IsRowSelected
            {
                get => _isRowSelected;
                set
                {
                    if (_isRowSelected == value) return;
                    _isRowSelected = value;
                    PropertyChanged?.Invoke(this, _rowSelectedArgs);
                    PropertyChanged?.Invoke(this, _cellStyleArgs);
                }
            }

            public string LineText => Data.DisplayLineNumber?.ToString() ?? "—";
            public List<string> Cells => Data.Cells;

            /// <summary>单元格列表被就地改写后通知已实例化的格子重新取文本、颜色和字重。</summary>
            public void NotifyCellsChanged()
            {
                PropertyChanged?.Invoke(this, _cellsArgs);
                PropertyChanged?.Invoke(this, _cellStyleArgs);
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            private static readonly PropertyChangedEventArgs _rowSelectedArgs = new(nameof(IsRowSelected));
            private static readonly PropertyChangedEventArgs _markedArgs = new(nameof(Marked));
            private static readonly PropertyChangedEventArgs _editRowArgs = new(nameof(EditRow));
            private static readonly PropertyChangedEventArgs _unsavedArgs = new(nameof(Unsaved));
            private static readonly PropertyChangedEventArgs _cellBgArgs = new(nameof(ChangedCols));
            private static readonly PropertyChangedEventArgs _cellsArgs = new(nameof(Cells));
            private static readonly PropertyChangedEventArgs _cellStyleArgs = new(nameof(CellStyleSource));
        }

        private readonly FileDataCache _cache;
        private readonly string _filePath;
        private readonly string _rootDir;
        private readonly DispatcherTimer _debounce;

        private FileTableData? _data;
        private RowVm[] _all = Array.Empty<RowVm>();
        private int[] _order = Array.Empty<int>();
        private bool[] _visibleCols = Array.Empty<bool>();
        private int _sortColumn = -1;
        private bool _sortAscending = true;
        private int _headerRowIndex = -1;
        private int _frozenRows = 0;
        private int _frozenCols = 0;
        private int _mappingRowIndex = -1;
        private int _uniqueColumnIndex = -1;
        private bool _suppressOptionEvents;
        private bool _filterKeepAllRows;   // 高级过滤「保留所有行」
        // 唯一列重复检测（对齐 WinForms CheckUniqueColumnDuplicates）
        private readonly List<(string Value, int Count, List<int> RowIndices)> _duplicateGroups = new();
        private string? _duplicateWarningText;
        private bool _syncingSelection;
        private bool _syncingScroll;
        private int _followRetries;
        private readonly DispatcherTimer _followTimer;
        private long _scrollInteractionTick;
        private bool _decoratedCellTemplates;
        private double _pushedToLeft = double.NaN;
        private ScrollViewer? _mainScroller;
        private ScrollViewer? _frozenScroller;
        private double _followTargetOffset;

        // 列关联：判定逻辑与 WinForms 共用 ColumnLinkChecker，这里只管取数与染色
        private List<ColumnLinkConfig> _columnLinks = new();
        private ColumnLinkPlan _linkPlan = new();
        private string _linkRel = "";
        private Dictionary<string, string> _fileRemarks = new();
        private readonly List<(string display, string fullPath)> _fileEntries = new();
        private Brush? _badBrush;
        // 过滤命中：红字加粗，色值走 Tk.Danger（= WinForms 的 Signal(Red)）
        private Brush? _matchBrush;
        private readonly List<RowVm> _matchedRows = new();

        // 行标记：按源文件物理行号记账，过滤/排序/重绑都不会丢（口径同 WinForms 的 _markedLineNumbers）
        private readonly HashSet<int> _markedLines = new();
        private readonly List<RowVm> _markedVms = new();
        private HashSet<int> _visibleLines = new();
        private bool _applyingSelection;
        private readonly DispatcherTimer _tipTimer;
        private ToolTip? _tip;
        private TextBlock? _tipCell;
        private int _tipCol = -1;
        private RowVm? _tipRow;
        private bool _tipIsBand;
        private CancellationTokenSource? _loadCts;
        private bool _loadRunning;
        private bool _loadCompleted;
        private int _themeRevision = Theme.Revision;
        private int _lastBandRows;
        private bool _hadMatchCells;
        private bool _hadHighlights;
        private bool _allVisibleLines = true;

        // ===== 编辑与保存链（§C.6）=====
        private System.Data.DataTable? _dt;              // 保存源真相，与 _data.Rows 一一对应
        private char _delimiter = ',';
        private TableFileType _fileType = TableFileType.Csv;
        private bool _isEditLocked;                        // C6.21：Excel 默认锁定
        private bool _isEmbeddedMode;                      // C6.20：宿主注入的只读视图
        private int _editOrigRow = -1;                     // 当前编辑行的原始行号，-1=未在编辑
        private List<string>? _editSnapshot;               // 进入编辑时的整行原值（C6.3）
        private int _editCol = -1;                          // 当前聚焦编辑列（Tab 记账）
        private bool _committing;                           // 防 Enter/失焦重入
        private readonly HashSet<int> _unsavedRows = new(); // 写盘失败待重试的原始行（C6.16/C6.17）
        private bool _hasUnsavedChanges;
        private bool _pendingStructuralSave;
        private DispatcherTimer? _retrySave;               // 3s 防抖重试（C6.16）
        private Brush? _brushEdit;   // 编辑/未保存未改格：CellTint(255,253,210)
        private Brush? _brushChanged; // 改过的格：CellTint(255,180,180)
        private TextBox? _inlineEditBox;
        private bool _syncingInlineEditor;

        // ===== 嵌入模式（版本对比等宿主注入数据，C6.20）=====
        private bool[]? _externalColumnStates;
        private bool _columnManagementDisabled;
        private string? _embeddedInfoText;
        private readonly List<RowVm> _selectedVms = new();
        private Func<int, int, bool, Brush?>? _externalCellBackground;
        /// <summary>宿主逐格着色钩子：(内容显示行号, 原始列号, 是否选中) → 画刷；返回 null 表示不接管该格。</summary>
        internal Func<int, int, bool, Brush?>? ExternalCellBackground
        {
            get => _externalCellBackground;
            set
            {
                if (ReferenceEquals(_externalCellBackground, value)) return;
                _externalCellBackground = value;
                RefreshCellTemplateMode();
            }
        }
        /// <summary>宿主左键点击内容格钩子：(内容显示行号, 原始列号)（对齐 WinForms CellMouseClick 转发）。</summary>
        internal Action<int, int>? ExternalCellClick;
        /// <summary>宿主左键点击行号列钩子：(内容显示行号)（对齐 WinForms RowHeaderMouseClick）。</summary>
        internal Action<int>? ExternalGutterClick;
        /// <summary>宿主右键菜单接管钩子：(menu, 内容显示行号, 原始列号, 单元格文本)（对齐 WinForms ContextMenuMode.Conflict）。</summary>
        internal Action<ContextMenu, int, int, string>? ExternalCellContextMenu;
        /// <summary>外部可编辑时行提交的逐格回调：(原始行号, 原始列号)（对齐 WinForms OnMergedCellEndEdit）。</summary>
        internal Action<int, int>? ExternalCellEdited;
        /// <summary>极简 UI（对齐 WinForms ShowMinimalUI）：隐藏顶部工具栏、底部状态栏与内容过滤行。</summary>
        internal bool MinimalUI { get; private set; }

        public TablePane(FileDataCache cache, string filePath, string rootDir)
            : this(cache, filePath, rootDir, skipAutoLoad: false)
        {
        }

        private TablePane(FileDataCache cache, string filePath, string rootDir, bool skipAutoLoad)
        {
            InitializeComponent();
            InitInlineEditor();
            TableCellText.SetWindow(gridLeft, _columnWindow);
            TableCellText.SetWindow(gridRight, _columnWindow);
            TableCellText.SetWindow(bandLeft, _columnWindow);
            TableCellText.SetWindow(bandRight, _columnWindow);
            _cache = cache;
            _filePath = filePath;
            _rootDir = rootDir;
            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _debounce.Tick += (_, _) => { _debounce.Stop(); Rebuild(); };
            AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnGridScroll));
            gridRight.ContextMenu = BuildContextMenu();
            gridLeft.ContextMenu = BuildContextMenu();
            gridRight.ContextMenuOpening += OnRowContextMenuOpening;
            gridLeft.ContextMenuOpening += OnRowContextMenuOpening;
            gridLeft.SelectionChanged += (_, _) => OnSelectionChanged(gridLeft, gridRight);
            gridRight.SelectionChanged += (_, _) => OnSelectionChanged(gridRight, gridLeft);
            // 冻结行带本身不能标记：点它等于 WinForms 里的「清掉内容区标记」
            bandLeftHost.MouseLeftButtonDown += (_, _) => { HideTip(); ClearMarks(); };
            bandRightHost.MouseLeftButtonDown += (_, _) => { HideTip(); ClearMarks(); };
            // 冻结行双击 → 弹窗编辑（口径同 WinForms OnFrozenCellDoubleClick）
            bandLeft.MouseDoubleClick += OnBandDoubleClick;
            bandRight.MouseDoubleClick += OnBandDoubleClick;
            // 列头栏左半宽跟随冻结栏（行号+冻结列）实际宽度，保证右侧列头与内容列像素对齐
            frozenPane.SizeChanged += (_, _) => { if (frozenPane.ActualWidth > 0) hdrLeftHost.Width = frozenPane.ActualWidth - 6; };
            Loaded += OnPaneLoaded;
            Unloaded += OnPaneUnloaded;
            gridRight.Loaded += (_, _) => _mainScroller = FindScroll(gridRight) ?? _mainScroller;
            gridLeft.Loaded += (_, _) => _frozenScroller = FindScroll(gridLeft) ?? _frozenScroller;
            _followTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };
            _followTimer.Tick += (_, _) => { _followTimer.Stop(); ApplyFrozenFollow(); };
            _tipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _tipTimer.Tick += (_, _) => { _tipTimer.Stop(); ShowTip(); };
            gridRight.PreviewMouseMove += OnCellHover;
            gridLeft.PreviewMouseMove += OnCellHover;
            bandLeft.PreviewMouseMove += OnBandCellHover;
            bandRight.PreviewMouseMove += OnBandCellHover;
            bandLeft.PreviewMouseRightButtonDown += OnBandRightButtonDown;
            bandRight.PreviewMouseRightButtonDown += OnBandRightButtonDown;
            gridRight.PreviewMouseLeftButtonDown += OnCellMouseDown;
            gridLeft.PreviewMouseLeftButtonDown += OnCellMouseDown;
            gridRight.MouseLeave += (_, _) => HideTip();
            gridLeft.MouseLeave += (_, _) => HideTip();
            bandLeft.MouseLeave += (_, _) => HideTip();
            bandRight.MouseLeave += (_, _) => HideTip();
            // 行编辑态键盘：F2 进入当前格编辑；非编辑态 Ctrl+D 复制行、Delete 删行（C6.7/C11.1）
            PreviewKeyDown += OnTablePreviewKeyDown;
            _retrySave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3000) };
            _retrySave.Tick += (_, _) => { _retrySave!.Stop(); TryFlushToDisk(); };
            Unloaded += (_, _) => _retrySave?.Stop();
            ApplyZebra();
            if (!skipAutoLoad) _loadPending = true;
        }

        private void InitInlineEditor()
        {
            _inlineEditBox = new TextBox
            {
                Visibility = Visibility.Collapsed,
                Tag = -1,
                BorderThickness = new Thickness(0),
                Margin = new Thickness(0),
                Padding = new Thickness(1, 0, 1, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            _inlineEditBox.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            _inlineEditBox.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            _inlineEditBox.SetResourceReference(Control.BackgroundProperty, "Tk.DataSurface");
            _inlineEditBox.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _inlineEditBox.SetResourceReference(TextBoxBase.CaretBrushProperty, "Tk.Text");
            _inlineEditBox.SetResourceReference(TextBoxBase.SelectionBrushProperty, "Tk.Selection");
            _inlineEditBox.SetResourceReference(TextBoxBase.SelectionTextBrushProperty, "Tk.SelectionText");
            _inlineEditBox.AddHandler(UIElement.LostFocusEvent, new RoutedEventHandler(OnEditCellLostFocus));
            _inlineEditBox.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnEditCellKeyDown));
            _inlineEditBox.TextChanged += (_, _) =>
            {
                if (_syncingInlineEditor || _editOrigRow < 0 || _editCol < 0 || _editOrigRow >= _all.Length) return;
                var vm = _all[_editOrigRow];
                var cells = vm.Data.Cells;
                while (cells.Count <= _editCol) cells.Add("");
                string txt = _inlineEditBox!.Text ?? "";
                if (cells[_editCol] == txt) return;
                cells[_editCol] = txt;
                _changedCells(vm, _editSnapshot);
            };
            editLayer.Children.Add(_inlineEditBox);
        }

        private bool _loadPending;

        private void OnPaneLoaded(object sender, RoutedEventArgs e)
        {
            _mainScroller ??= FindScroll(gridRight);
            _frozenScroller ??= FindScroll(gridLeft);
            UpdateColumnWindow(force: true);
            Theme.Changed -= OnThemeChanged;
            Theme.Changed += OnThemeChanged;
            if (_themeRevision != Theme.Revision)
            {
                _themeRevision = Theme.Revision;
                OnThemeChanged();
            }
            if (_loadPending && !_loadRunning && !_loadCompleted)
                _ = StartLoadAsync();
        }

        private void OnPaneUnloaded(object sender, RoutedEventArgs e)
        {
            Theme.Changed -= OnThemeChanged;
            _debounce.Stop();
            _tipTimer.Stop();
            _followTimer.Stop();
            HideTip();
            _retrySave?.Stop();
            if (_loadRunning)
            {
                _loadPending = true;
                try { _loadCts?.Cancel(); } catch { }
            }
        }

        /// <summary>关闭页签/阅读器时释放表格数据引用，避免整个表格缓存随页签或事件订阅滞留内存。</summary>
        internal void Cleanup()
        {
            _loadPending = false;
            _loadCompleted = true;
            if (_inlineEditBox != null) { _inlineEditBox.Visibility = Visibility.Collapsed; _inlineEditBox.Tag = -1; }
            try { _loadCts?.Cancel(); } catch { }
            _loadCts = null;
            try { _debounce.Stop(); _tipTimer.Stop(); _followTimer.Stop(); _retrySave?.Stop(); } catch { }
            HideTip();
            Theme.Changed -= OnThemeChanged;
            try
            {
                gridLeft.ItemsSource = null;
                gridRight.ItemsSource = null;
                bandLeft.ItemsSource = null;
                bandRight.ItemsSource = null;
            }
            catch { }
            _mainScroller = null;
            _frozenScroller = null;
            _dt = null;
            _data = null;
            _pendingStructuralSave = false;
            _all = Array.Empty<RowVm>();
            _order = Array.Empty<int>();
            _visibleLines = new HashSet<int>();
            _selectedVms.Clear();
            _markedVms.Clear();
            _matchedRows.Clear();
            _duplicateGroups.Clear();
            _markedLines.Clear();
            _allVisibleLines = true;
            _hadHighlights = false;
            _hadMatchCells = false;
            _fileEntries.Clear();
            _columnLinks = new List<ColumnLinkConfig>();
            _linkPlan = new ColumnLinkPlan();
            _fileRemarks = new Dictionary<string, string>();
            _badBrush = null;
            _brushEdit = null;
            _brushChanged = null;
            _matchBrush = null;
            _dirtyBrush = null;
            _cellTextBrush = null;
            _cellSelectionTextBrush = null;
            _cellHighlightTextBrush = null;
        }

        /// <summary>启动或重启当前页签的加载；页签被快速切走时取消应用阶段，避免后台多个表格同时压 UI 线程。</summary>
        private async Task StartLoadAsync()
        {
            if (_loadRunning) return;
            _loadRunning = true;
            _loadPending = false;
            var cts = new CancellationTokenSource();
            _loadCts = cts;
            try
            {
                await LoadWithOverlayAsync(cts.Token);
                if (!cts.IsCancellationRequested) _loadCompleted = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!cts.IsCancellationRequested)
                {
                    try
                    {
                        txtStatus.Text = "读取失败";
                        Toast.ShowToast("读取表格失败: " + Toast.Shorten(ex.Message), ToastKind.Error);
                    }
                    catch { }
                }
            }
            finally
            {
                if (ReferenceEquals(_loadCts, cts)) _loadCts = null;
                _loadRunning = false;
                try { cts.Dispose(); } catch { }
                if (_loadPending && !_loadCompleted && IsLoaded)
                    _ = StartLoadAsync();
            }
        }

        /// <summary>嵌入模式工厂（对齐 WinForms TableBrowserOptions.SkipAutoLoad）：由宿主注入数据，禁用编辑/列管理/重载/历史。</summary>
        internal static TablePane CreateEmbedded(FileDataCache? cache, string filePath, string rootDir,
            int frozenRows, int headerRowIndex, int uniqueColumnIndex, int mappingRowIndex,
            bool minimalUi = false)
        {
            var pane = new TablePane(cache ?? new FileDataCache(), filePath, rootDir, skipAutoLoad: true);
            pane._isEmbeddedMode = true;
            pane._frozenRows = frozenRows;
            pane._headerRowIndex = headerRowIndex;
            pane._uniqueColumnIndex = uniqueColumnIndex;
            pane._mappingRowIndex = mappingRowIndex;
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            pane._fileType = ext == ".csv" ? TableFileType.Csv : TableFileType.Excel;
            pane._isEditLocked = pane._fileType == TableFileType.Excel;
            pane.btnReload.Visibility = Visibility.Collapsed;
            pane.btnHistory.Visibility = Visibility.Collapsed;
            pane.btnLock.Visibility = Visibility.Collapsed;
            if (minimalUi)
            {
                pane.MinimalUI = true;
                pane.topBar.Visibility = Visibility.Collapsed;
                pane.statusBar.Visibility = Visibility.Collapsed;
                pane.contentFilterRow.Visibility = Visibility.Collapsed;
                pane.DisableColumnManagement();
            }
            return pane;
        }

        /// <summary>切换嵌入模式（对齐 WinForms SetEmbeddedMode；冲突合并视图注入数据后设为 false 允许编辑）。</summary>
        internal void SetEmbeddedMode(bool embedded) => _isEmbeddedMode = embedded;

        /// <summary>嵌入模式：直接注入数据（对齐 WinForms SetDataTable）。</summary>
        public void SetDataTable(System.Data.DataTable dataTable, string infoText = "", FileTableData? fileData = null)
        {
            if (dataTable == null) return;
            _isEmbeddedMode = true;
            ClearMarks();
            ClearMatchCells();
            _editOrigRow = -1;
            _editSnapshot = null;
            _editCol = -1;

            _dt = dataTable;
            _data = fileData != null && fileData.Rows.Count == dataTable.Rows.Count
                ? fileData
                : BuildFileDataFromDataTable(dataTable, _data);
            _delimiter = _data.Delimiter;
            var ext0 = Path.GetExtension(_filePath).ToLowerInvariant();
            _fileType = ext0 == ".csv" ? TableFileType.Csv : TableFileType.Excel;

            var rows = _data.Rows;
            _all = new RowVm[rows.Count];
            for (int i = 0; i < rows.Count; i++) _all[i] = new RowVm { Data = rows[i], Index = i, Orig = rows[i].OriginalRowIndex };

            int cols = dataTable.Columns.Count;
            if (_externalColumnStates != null && _externalColumnStates.Length == cols)
                _visibleCols = (bool[])_externalColumnStates.Clone();
            else
            {
                _visibleCols = new bool[cols];
                for (int i = 0; i < cols; i++) _visibleCols[i] = true;
            }
            _externalColumnStates = null;
            if (cols > 0) _visibleCols[0] = true;

            _embeddedInfoText = string.IsNullOrEmpty(infoText)
                ? $"行数: {dataTable.Rows.Count} | 列数: {dataTable.Columns.Count}"
                : infoText;
            btnReload.Visibility = Visibility.Collapsed;
            btnHistory.Visibility = Visibility.Collapsed;

            BuildColumns(cols);
            BuildFrozenRows();
            Rebuild();
            InitOptionCombos();
            UpdateColumnManagerLabel();
            CheckUniqueColumnDuplicates(false);

            // 关联配置按宿主目录重新加载（口径同 WinForms SetDataTable 尾部）
            if (!string.IsNullOrEmpty(_rootDir))
            {
                _linkRel = RelativePath;
                _columnLinks = CsvSettings.GetColumnLinksByDirectory(_rootDir);
                foreach (var link in _columnLinks) link.RefreshFromTemplate();
                _linkPlan = ColumnLinkChecker.BuildPlan(_columnLinks, _linkRel, Path.GetFileName(_filePath), cols);
                if (_columnLinks.Count > 0) RefreshLinkLookups();
            }
            RefreshCellTemplateMode();
        }

        /// <summary>嵌入模式：设置外部列可见性状态，下一次 SetDataTable 生效（对齐 WinForms SetColumnVisibility）。</summary>
        public void SetColumnVisibility(bool[]? states) => _externalColumnStates = states;

        /// <summary>嵌入模式：禁用顶部配置控件（对齐 WinForms DisableColumnManagement；列管理按钮外观保持正常但点击被拦截）。</summary>
        public void DisableColumnManagement()
        {
            _columnManagementDisabled = true;
            cboFrozenRows.IsEnabled = false;
            cboHeaderRow.IsEnabled = false;
            cboMappingRow.IsEnabled = false;
            cboUniqueColumn.IsEnabled = false;
        }

        /// <summary>当前 FileTableData（供版本对比读取行号/差异标记）。</summary>
        public FileTableData? GetFileData() => _data;

        /// <summary>主表 ScrollViewer（内容区纵/横滚动同步用）。</summary>
        internal ScrollViewer? MainScroll => _mainScroller ??= FindScroll(gridRight);

        private ScrollViewer? FrozenScroller() => _frozenScroller ??= FindScroll(gridLeft);

        private void EnsureScrollers()
        {
            _mainScroller ??= FindScroll(gridRight);
            _frozenScroller ??= FindScroll(gridLeft);
        }

        private double RowHeightPx()
        {
            if (gridRight.TryFindResource("Tk.RowHeight") is double configured && configured > 0) return configured;
            if (gridRight.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement realized && realized.ActualHeight > 0)
                return realized.ActualHeight;
            return 24;
        }

        internal int ContentRowCount => gridRight.Items.Count;

        /// <summary>宿主差异着色变更后重算所有可见格底色。</summary>
        internal void RefreshDiffColors()
        {
            gridLeft.Items.Refresh();
            gridRight.Items.Refresh();
        }

        /// <summary>从 DataTable 反推 FileTableData（对齐 WinForms BuildFileData，保留源行号继承）。</summary>
        internal static FileTableData BuildFileDataFromDataTable(System.Data.DataTable dt, FileTableData? inheritFrom = null)
        {
            var fd = new FileTableData();
            foreach (System.Data.DataColumn col in dt.Columns)
                fd.ColumnNames.Add(col.ColumnName);

            bool inheritByIndex = inheritFrom != null && dt.Rows.Count == inheritFrom!.Rows.Count;
            Dictionary<int, TableRow>? inheritByOrigIndex = null;
            if (inheritFrom != null && !inheritByIndex)
            {
                inheritByOrigIndex = new Dictionary<int, TableRow>(inheritFrom.Rows.Count);
                foreach (var oldRow in inheritFrom.Rows)
                    inheritByOrigIndex.TryAdd(oldRow.OriginalRowIndex, oldRow);
            }

            for (int r = 0; r < dt.Rows.Count; r++)
            {
                int origRowIdx = r;
                bool isDiff = false;
                HashSet<int>? diffCols = null;
                int startLine = -1, endLine = -1;
                bool isBlank = false;
                var diffType = DiffRowType.None;

                if (inheritFrom != null)
                {
                    if (inheritByIndex && r < inheritFrom!.Rows.Count)
                    {
                        var old = inheritFrom.Rows[r];
                        origRowIdx = old.OriginalRowIndex;
                        isDiff = old.IsDiffRow;
                        diffCols = old.DiffColumns;
                        startLine = old.PhysicalStartLine;
                        endLine = old.PhysicalEndLine;
                        isBlank = old.IsBlankRow;
                        diffType = old.DiffType;
                    }
                    else if (inheritByOrigIndex != null && inheritByOrigIndex.TryGetValue(r, out var matched))
                    {
                        origRowIdx = r;
                        isDiff = matched.IsDiffRow;
                        diffCols = matched.DiffColumns;
                        startLine = matched.PhysicalStartLine;
                        endLine = matched.PhysicalEndLine;
                        isBlank = matched.IsBlankRow;
                        diffType = matched.DiffType;
                    }
                }

                var row = new TableRow
                {
                    OriginalRowIndex = origRowIdx,
                    PhysicalStartLine = startLine,
                    PhysicalEndLine = endLine,
                    IsDiffRow = isDiff,
                    DiffColumns = diffCols,
                    IsBlankRow = isBlank,
                    DiffType = diffType
                };
                for (int c = 0; c < dt.Columns.Count; c++)
                    row.Cells.Add(dt.Rows[r][c]?.ToString() ?? "");
                fd.Rows.Add(row);
            }
            return fd;
        }

        public string FilePath => _filePath;
        public string Title => Path.GetFileName(_filePath);

        private string RelativePath =>
            !string.IsNullOrEmpty(_rootDir) && _filePath.StartsWith(_rootDir, StringComparison.OrdinalIgnoreCase)
                ? _filePath.Substring(_rootDir.Length).TrimStart(Path.DirectorySeparatorChar)
                : Path.GetFileName(_filePath);

        private void ShowLoadingOverlay()
        {
            loadingOverlay.Visibility = Visibility.Visible;
            UpdateLoadingProgress(0, "正在加载数据，请稍候...");
        }

        private void UpdateLoadingProgress(int percent, string stageText)
        {
            if (loadingOverlay.Visibility != Visibility.Visible) return;
            loadingLabel.Text = stageText;
            double avail = Math.Max(0, loadingBarTrack.Width - 6);
            loadingBarFill.Width = avail * Math.Clamp(percent, 0, 100) / 100.0;
        }

        private void HideLoadingOverlay()
        {
            loadingOverlay.Visibility = Visibility.Collapsed;
        }

        /// <summary>加载文件（口径同 WinForms LoadCsvAsync/LoadExcelAsync）：遮罩 + 后台解析/建行 + 200ms 最短显示 + 400ms 渲染尾延；可取消。</summary>
        private async Task LoadWithOverlayAsync(CancellationToken ct = default)
        {
            var loadingStart = DateTime.UtcNow;
            ShowLoadingOverlay();
            try
            {
                UpdateLoadingProgress(5, "正在准备数据...");
                await Task.Delay(50, ct);
                FileTableData? data = null;
                System.Data.DataTable? dt = null;
                RowVm[]? built = null;
                string? err = null;
                await Task.Run(() =>
                {
                    try
                    {
                        (dt, data) = _cache.LoadFile(_filePath);
                        if (data != null)
                        {
                            // RowVm 建行放到后台，避免大表在 UI 线程逐批分配对象造成卡顿
                            var rows = data.Rows;
                            var all = new RowVm[rows.Count];
                            for (int i = 0; i < rows.Count; i++)
                                all[i] = new RowVm { Data = rows[i], Index = i, Orig = rows[i].OriginalRowIndex };
                            built = all;
                        }
                    }
                    catch (Exception ex) { err = ex.Message; }
                });
                ct.ThrowIfCancellationRequested();
                if (err != null || data == null || dt == null || built == null)
                {
                    txtStatus.Text = "读取失败";
                    Toast.ShowToast("读取表格失败: " + Toast.Shorten(err ?? ""), ToastKind.Error);
                    return;
                }

                _all = built;
                UpdateLoadingProgress(85, "正在渲染表格（可能需要数秒，请稍候）...");
                ct.ThrowIfCancellationRequested();
                ApplyLoadedData(dt, data);
                UpdateLoadingProgress(100, "完成");

                var elapsed = (DateTime.UtcNow - loadingStart).TotalMilliseconds;
                if (elapsed < 200) await Task.Delay((int)(200 - elapsed), ct);
                // 让布局/首帧渲染先跑一轮再收起遮罩，不再固定空等 400ms
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
            finally
            {
                HideLoadingOverlay();
            }
        }

        private void ApplyLoadedData(System.Data.DataTable dt, FileTableData data)
        {
            _dt = dt;
            _data = data;
            _delimiter = data.Delimiter;
            _fileType = data.Type;
            _editOrigRow = -1;
            _editSnapshot = null;
            _editCol = -1;
            var rows = data.Rows;

            int cols = Math.Max(data.ColumnNames.Count, MaxCellWidth(rows));
            _visibleCols = new bool[cols];
            for (int i = 0; i < cols; i++) _visibleCols[i] = true;
            var saved = CsvSettings.GetColumnVisibility(_rootDir, RelativePath, cols);
            if (saved != null)
                for (int i = 0; i < cols && i < saved.Length; i++) _visibleCols[i] = saved[i];
            if (cols > 0) _visibleCols[0] = true; // 第 0 列恒显示（口径同 WinForms GetVisibleColumnIndices）

            // C6.21：Excel 默认锁定，CSV 默认可编辑；锁定按钮只在需要时可见
            _isEditLocked = _fileType == TableFileType.Excel;
            btnLock.Visibility = Visibility.Visible;
            UpdateLockLabel();

            ResolveDirOptions();
            LoadLinks(cols);
            {
                string fname = Path.GetFileName(_filePath);
                string remark = _fileRemarks.TryGetValue(RelativePath, out var r) ? r : "";
                txtFile.Text = string.IsNullOrEmpty(remark) ? fname : $"{remark} ({fname})";
                txtFile.ToolTip = _filePath;
            }
            // VCS 管理的文件在工具栏末尾追加「Git历史/SVN历史」按钮（口径同 WinForms）
            {
                var vcs = VersionControlHelper.DetectVcs(_filePath);
                if (vcs != VcsType.None)
                {
                    btnHistory.Visibility = Visibility.Visible;
                    btnHistory.Content = vcs == VcsType.Git ? "Git历史" : "SVN历史";
                }
                else btnHistory.Visibility = Visibility.Collapsed;
            }
            BuildColumns(cols);
            BuildFrozenRows();
            Rebuild();
            InitOptionCombos();
            UpdateColumnManagerLabel();
            CheckUniqueColumnDuplicates(false);
            // 正常加载路径 Loaded 事件早于数据加载已经触发过，关联 lookup 要在这里补建
            RefreshLinkLookups();
        }

        // ==================== 列关联（染色 + 悬停提示） ====================

        /// <summary>读目录级关联配置、算当前文件的判定计划，并后台补建 lookup。</summary>
        private void LoadLinks(int columnCount)
        {
            _linkRel = RelativePath;
            _columnLinks = ColumnLinkChecker.LoadLinks(_rootDir);
            _fileRemarks = CsvSettings.GetFileRemarksByDirectory(_rootDir);
            _linkPlan = ColumnLinkChecker.BuildPlan(_columnLinks, _linkRel, Path.GetFileName(_filePath), columnCount);
        }

        /// <summary>lookup 是后台建的，构建完成后重跑一次判定，红底才不会停在旧数据上。</summary>
        private void RefreshLinkLookups()
        {
            // 当前表没有配置关联列时不必后台建 lookup，也不刷新大表（否则 120k 行 Items.Refresh 卡近 1 秒）
            if (!_linkPlan.Any) return;
            _ = Task.Run(async () =>
            {
                try { await _cache.BuildLinkLookupsAsync(_rootDir, _columnLinks, _filePath); }
                catch { /* 关联表读不到就按未染色显示，不影响看表 */ return; }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    gridLeft.Items.Refresh();
                    gridRight.Items.Refresh();
                }));
            });
        }

        /// <summary>
        /// 关联未命中格的底色。WinForms 直接换 BackColor，WPF 的行底色由交替/悬停/选中触发，
        /// 所以这里用半透明红叠上去，行状态色仍能透出来。
        /// </summary>
        private Brush BadBrush()
        {
            if (_badBrush != null) return _badBrush;
            var c = Theme.CellTint(Color.FromRgb(255, 180, 180));
            _badBrush = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
            _badBrush.Freeze();
            return _badBrush;
        }

        /// <summary>
        /// 每列一个模板。普通浏览态用 TableCellText 直接读 Cells[列]，且只给横向视口内的列填文本、
        /// 按列宽裁剪不跑 CharacterEllipsis；编辑、过滤、关联或宿主差异着色才切回逐格 converter。
        /// </summary>
        private DataTemplate CellTemplate(int col, int slot)
        {
            // 每格只剩 1 个 Border（底色 + 网格线）+ 1 个 TextBlock，编辑框用整表唯一浮层；
            // 120k 行大表首屏不再为每个可见格实例化隐藏 TextBox（原先 900ms 卡顿的主因）
            var root = new FrameworkElementFactory(typeof(Border));
            // GridViewRowPresenter 给每个单元格硬加 6px 左右边距，用负边距把根 Border 撑回整列宽
            root.SetValue(FrameworkElement.MarginProperty, new Thickness(-6, 0, -6, 0));
            if (_decoratedCellTemplates)
                root.SetBinding(Border.BackgroundProperty, new Binding(nameof(RowVm.CellStyleSource))
                { Converter = new CellBgConverter(this), ConverterParameter = col });
            else
                root.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            root.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 1, 1));
            root.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");

            var text = new FrameworkElementFactory(_decoratedCellTemplates ? typeof(TextBlock) : typeof(TableCellText));
            if (_decoratedCellTemplates)
            {
                text.SetBinding(TextBlock.TextProperty, new Binding(nameof(RowVm.CellStyleSource))
                { Converter = new CellTextConverter(), ConverterParameter = col });
            }
            text.SetValue(TextBlock.TagProperty, col);
            if (_decoratedCellTemplates)
                text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            else
            {
                // 列窗口：slot 是右栏可见列序号（左栏冻结列固定 -1 常显）。TableCellText 只给
                // 落在横向可视窗口内的列填文本，视口外的列留空不参与文本排版；47 列滚动时
                // 每帧真正排版的格子从 47 列降到约 10 列
                text.SetValue(TableCellText.SlotProperty, slot);
                // 浏览态不做 CharacterEllipsis：长文本走裁剪格式化的测量成本是普通排版的好几倍；
                // 改为按列宽直接裁剪
                text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.None);
                text.SetValue(UIElement.ClipToBoundsProperty, true);
            }
            text.SetValue(TextOptions.TextFormattingModeProperty, TextFormattingMode.Display);
            text.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            // WinForms DataGridView 默认 MiddleLeft：数据文字垂直居中（行号列 likewise）
            text.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            text.SetValue(TextBlock.PaddingProperty, new Thickness(2, 0, 2, 0));
            if (_decoratedCellTemplates)
            {
                // 前景色统一由这一条绑定按「过滤命中红 > 选中/标记 > 高亮行 > 正文」取主题画刷：
                // Binding.DoNothing 不会回落到继承色，深色主题下会退回默认黑字
                text.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(RowVm.CellStyleSource))
                { Converter = new CellForegroundConverter(this), ConverterParameter = col });
                text.SetBinding(TextBlock.FontWeightProperty, new Binding(nameof(RowVm.CellStyleSource))
                { Converter = new MatchCellConverter(this), ConverterParameter = col });
            }
            root.AppendChild(text);

            var template = new DataTemplate { VisualTree = root };
            template.Seal();
            return template;
        }

        private bool CellDecorationsNeeded(int? contentHitsOverride = null)
            => _linkPlan.Any || _externalCellBackground != null || _hasUnsavedChanges
                || _pendingStructuralSave || _editOrigRow >= 0 || _unsavedRows.Count > 0
                || _matchedRows.Count > 0 || contentHitsOverride > 0;

        /// <summary>只替换已有数据列模板，不重建列头，避免改变滚动位置、列宽和排序交互状态。</summary>
        private void RefreshCellTemplateMode()
        {
            bool decorated = CellDecorationsNeeded();
            if (decorated == _decoratedCellTemplates) return;
            _decoratedCellTemplates = decorated;
            foreach (var column in viewLeft.Columns)
                if (column.Header is GridViewColumnHeader header && header.Tag is int leftCol)
                    column.CellTemplate = CellTemplate(leftCol, -1);
            for (int slot = 0; slot < viewRight.Columns.Count; slot++)
                if (viewRight.Columns[slot].Header is GridViewColumnHeader rightHeader && rightHeader.Tag is int rightCol)
                    viewRight.Columns[slot].CellTemplate = CellTemplate(rightCol, slot);
        }

        /// <summary>未保存/编辑态的格底色。改过的格红、未改格黄，无编辑态才回落关联缺色（C5.6 优先级链）。</summary>
        private Brush CellBackground(RowVm row, int col)
        {
            bool active = row.EditRow || row.Unsaved;
            if (active)
            {
                if (row.ChangedCols != null && row.ChangedCols.Contains(col)) return ChangedBrush();
                return EditBrush();
            }
            // 宿主着色（版本对比差异底色）优先于关联缺色红底，口径同 WinForms 外部 Formatting 后挂覆盖
            if (!row.IsBand && ExternalCellBackground != null)
            {
                var ext = ExternalCellBackground(row.DisplayIndex, col, row.IsRowSelected);
                if (ext != null) return ext;
            }
            if (!row.IsBand && _linkPlan.Any
                && ColumnLinkChecker.CheckCell(_cache, _linkPlan, _linkRel, col,
                    col < row.Cells.Count ? row.Cells[col] : "") == LinkCellState.Missing)
                return BadBrush();
            return Brushes.Transparent;
        }

        private Brush EditBrush()
        {
            if (_brushEdit == null)
            {
                var c = Theme.CellTint(Color.FromRgb(255, 253, 210));
                _brushEdit = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
                _brushEdit.Freeze();
            }
            return _brushEdit;
        }

        private Brush ChangedBrush()
        {
            if (_brushChanged == null)
            {
                var c = Theme.CellTint(Color.FromRgb(255, 180, 180));
                _brushChanged = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
                _brushChanged.Freeze();
            }
            return _brushChanged;
        }

        private sealed class CellBgConverter : IValueConverter
        {
            private readonly TablePane _owner;
            public CellBgConverter(TablePane owner) => _owner = owner;
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
                => value is RowVm row && parameter is int col ? _owner.CellBackground(row, col) : Brushes.Transparent;
            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
                => throw new NotSupportedException();
        }

        private sealed class InverseBoolToVisibilityConverter : IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
                => value is true ? Visibility.Collapsed : Visibility.Visible;
            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
                => throw new NotSupportedException();
        }

        /// <summary>单元格文字色：过滤命中红 > 选中/标记 SelectionText > 主题正文色。</summary>
        private sealed class CellTextConverter : IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            {
                if (value is RowVm row && parameter is int col)
                {
                    var cells = row.Data.Cells;
                    return col < cells.Count ? cells[col] ?? "" : "";
                }
                return "";
            }

            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
                => throw new NotSupportedException();
        }

        private sealed class CellForegroundConverter : IValueConverter
        {
            private readonly TablePane _owner;
            public CellForegroundConverter(TablePane owner) => _owner = owner;

            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
                => value is RowVm row && parameter is int col ? _owner.CellForeground(row, col) : _owner.TextBrush();

            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
                => throw new NotSupportedException();
        }

        /// <summary>过滤命中格字重转粗，未命中保持常规。</summary>
        private sealed class MatchCellConverter : IValueConverter
        {
            private readonly TablePane _owner;
            public MatchCellConverter(TablePane owner) => _owner = owner;

            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            {
                if (value is RowVm row && parameter is int col
                    && row.MatchCols != null && row.MatchCols.Contains(col))
                    return FontWeights.Bold;
                return FontWeights.Normal;
            }

            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
                => throw new NotSupportedException();
        }

        private Brush? _cellTextBrush;
        private Brush? _cellSelectionTextBrush;
        private Brush? _cellHighlightTextBrush;

        private Brush TextBrush()
            => _cellTextBrush ??= Application.Current?.TryFindResource("Tk.Text") as Brush ?? Brushes.White;

        private Brush SelectionTextBrush()
            => _cellSelectionTextBrush ??= Application.Current?.TryFindResource("Tk.SelectionText") as Brush ?? Brushes.White;

        private Brush HighlightTextBrush()
            => _cellHighlightTextBrush ??= Application.Current?.TryFindResource("Tk.HighlightText") as Brush ?? TextBrush();

        /// <summary>单元格文字色：过滤命中红 > 选中/标记 SelectionText > 高亮行 > 主题正文色。</summary>
        private Brush CellForeground(RowVm row, int col)
        {
            if (row.MatchCols != null && row.MatchCols.Contains(col)) return MatchBrush();
            if (row.IsRowSelected || row.Marked) return SelectionTextBrush();
            if (row.Highlight) return HighlightTextBrush();
            return TextBrush();
        }

        private Brush MatchBrush()
        {
            if (_matchBrush != null) return _matchBrush;
            var c = Theme.ReadableOnCellBgs(Theme.Signal(Color.FromRgb(255, 0, 0)));
            _matchBrush = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
            _matchBrush.Freeze();
            return _matchBrush;
        }

        /// <summary>内容搜索与高级过滤命中的列取并集，落在同一行的 MatchCols 上。</summary>
        private void MarkMatches(RowVm vm, ContentFilterMatcher? content, TableFilterExpression? plain,
            TableFilterExpression? adv, List<int> searchCols)
        {
            var cells = vm.Data.Cells;
            HashSet<int>? set = null;
            if (content != null)
            {
                for (int i = 0; i < searchCols.Count; i++)
                {
                    int c = searchCols[i];
                    if (c < cells.Count && content.Value.Matches(cells[c])) (set ??= new HashSet<int>()).Add(c);
                }
            }
            if (plain != null)
            {
                set ??= new HashSet<int>();
                plain.CollectMatchCols(cells, ResolveColumn, searchCols, set);
            }
            if (adv != null)
            {
                set ??= new HashSet<int>();
                adv.CollectMatchCols(cells, ResolveColumn, searchCols, set);
            }
            if (set == null || set.Count == 0) return;
            vm.MatchCols = set;
            _matchedRows.Add(vm);
        }

        private void ClearMatchCells()
        {
            if (_matchedRows.Count == 0) return;
            foreach (var vm in _matchedRows) vm.MatchCols = null;
            _matchedRows.Clear();
        }

        /// <summary>从鼠标命中的视觉元素回溯出单元格里的值文本块（Tag=原始列号）。</summary>
        private static TextBlock? FindCellTextBlock(DependencyObject? source)
        {
            var d = source;
            while (d != null)
            {
                if (d is TextBlock tb && tb.Tag is int) return tb;
                if (d is FrameworkElement fe && fe.DataContext is RowVm)
                {
                    var found = FindCellTextIn(fe);
                    if (found != null) return found;
                }
                d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d);
            }
            return null;
        }

        private static TextBlock? FindCellTextIn(DependencyObject root)
        {
            if (root is TextBlock tb && tb.Tag is int) return tb;
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var found = FindCellTextIn(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }

        private void RepositionInlineEditorIfOpen()
        {
            if (_inlineEditBox == null || _inlineEditBox.Visibility != Visibility.Visible) return;
            if (_editOrigRow < 0 || _editOrigRow >= _all.Length) return;
            if (!PositionInlineEditor(_all[_editOrigRow], _editOrigRow >= 0 ? (_inlineEditBox.Tag is int t ? t : _editCol) : _editCol))
                _inlineEditBox.Visibility = Visibility.Collapsed;
        }

        private void OnCellHover(object sender, MouseEventArgs e)
        {
            // 滚动条拖动期间鼠标和网格同在移动，逐点做可视化树命中查找会把帧预算吃光；静一帧后再恢复 Tips
            if (Environment.TickCount64 - _scrollInteractionTick < 120) return;
            var cell = FindCellTextBlock(e.OriginalSource as DependencyObject);
            var row = cell?.DataContext as RowVm;
            int col = cell?.Tag is int i ? i : -1;
            if (cell == null || row == null || col < 0)
            {
                if (_tipRow != null || _tip != null || _tipTimer.IsEnabled) HideTip();
                return;
            }
            if (!_tipIsBand && ReferenceEquals(cell, _tipCell) && ReferenceEquals(row, _tipRow) && col == _tipCol) return;

            CloseTipPopup();
            _tipCell = cell;
            _tipRow = row;
            _tipCol = col;
            _tipIsBand = false;
            _tipTimer.Stop();
            _tipTimer.Start();
        }

        private void OnBandCellHover(object sender, MouseEventArgs e)
        {
            if (Environment.TickCount64 - _scrollInteractionTick < 120) return;
            var cell = FindCellTextBlock(e.OriginalSource as DependencyObject);
            var row = cell?.DataContext as RowVm;
            int col = cell?.Tag is int i ? i : -1;
            if (cell == null || row == null || col < 0)
            {
                if (_tipRow != null || _tip != null || _tipTimer.IsEnabled) HideTip();
                return;
            }
            if (_tipIsBand && ReferenceEquals(cell, _tipCell) && ReferenceEquals(row, _tipRow) && col == _tipCol) return;

            CloseTipPopup();
            _tipCell = cell;
            _tipRow = row;
            _tipCol = col;
            _tipIsBand = true;
            _tipTimer.Stop();
            _tipTimer.Start();
        }

        private void OnBandRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            var cell = FindCellTextBlock(e.OriginalSource as DependencyObject);
            if (cell?.DataContext is not RowVm row || cell.Tag is not int col || col < 0) return;
            e.Handled = true;
            HideTip();
            var cells = row.Data.Cells;
            string cellText = col < cells.Count ? cells[col] ?? "" : "";
            var menu = new ContextMenu();
            if (!string.IsNullOrEmpty(cellText))
                AddItem(menu, "复制", () => { try { Clipboard.SetText(cellText); } catch { } });
            AddItem(menu, "弹窗编辑", () => OpenPopupEdit(row, col), enabled: !_isEmbeddedMode);
            var tip = TipContentForBand(row, col);
            if (tip != null)
            {
                Point? pos = BandCellPinScreenPos((ItemsControl)sender, cell);
                menu.Items.Add(new Separator());
                AddItem(menu, "固定Tips", () => PinTip(tip, pos));
            }
            int display = DisplayIndexOf(col);
            if (display >= 0)
            {
                menu.Items.Add(new Separator());
                int desired = Math.Min(display + 1, Math.Max(0, ColCount() - 1));
                AddItem(menu, $"冻结到此列（前 {desired} 列）", () => SetFrozenColumnCount(desired));
                AddItem(menu, "取消冻结列", () => SetFrozenColumnCount(0), _frozenCols > 0);
            }
            menu.PlacementTarget = (UIElement)sender;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        private void ShowTip()
        {
            var cell = _tipCell;
            var row = _tipRow;
            if (cell == null || row == null || _tipCol < 0 || !cell.IsVisible) return;

            var content = _tipIsBand ? TipContentForBand(row, _tipCol) : TipContentFor(row, _tipCol);
            if (content == null) return;

            var panel = BuildTipPanel(content, hover: true);
            panel.Measure(new Size(520, double.PositiveInfinity));
            double tipW = Math.Clamp(panel.DesiredSize.Width, 160, 520);
            panel.Measure(new Size(tipW, double.PositiveInfinity));
            double tipH = panel.DesiredSize.Height;

            // 悬浮 Tips 跟随鼠标：位置为鼠标右侧 +14 / 下方 +8，贴屏幕右/下边时翻转或内收（口径同 WinForms）
            var localMouse = Mouse.GetPosition(this);
            var screenPx = PointToScreen(localMouse);
            var dpi = VisualTreeHelper.GetDpi(this);
            double scaleX = Math.Max(0.1, dpi.DpiScaleX);
            double scaleY = Math.Max(0.1, dpi.DpiScaleY);
            double mouseX = screenPx.X / scaleX;
            double mouseY = screenPx.Y / scaleY;
            var wa = SystemParameters.WorkArea;
            double x = mouseX + 14;
            double y = mouseY + 8;
            if (x + tipW > wa.Right)
            {
                double leftPos = mouseX - tipW - 14;
                x = leftPos >= wa.Left ? leftPos : wa.Right - tipW - 5;
            }
            if (x < wa.Left) x = wa.Left + 5;
            if (y + tipH > wa.Bottom)
            {
                double topPos = mouseY - tipH - 8;
                y = topPos >= wa.Top ? topPos : Math.Max(wa.Top, wa.Bottom - tipH - 5);
            }
            if (y < wa.Top) y = wa.Top + 5;

            var originPx = PointToScreen(new Point(0, 0));
            double originX = originPx.X / scaleX;
            double originY = originPx.Y / scaleY;

            CloseTipPopup();
            // 弹出层用实色底：ToolTip 的 Window 资源里 Tk.Surface 带壁纸遮罩，半透明会让底下单元格文字透上来
            _tip = new ToolTip
            {
                PlacementTarget = this,
                Placement = PlacementMode.Relative,
                HorizontalOffset = x - originX,
                VerticalOffset = y - originY,
                Content = panel,
                MaxWidth = 520,
                Background = SolidBrush(Theme.P.Surface),
                BorderBrush = SolidBrush(Theme.P.Border),
                Foreground = SolidBrush(Theme.P.Text),
                Padding = new Thickness(0)
            };
            _tip.IsOpen = true;
        }

        private void CloseTipPopup()
        {
            if (_tip == null) return;
            _tip.IsOpen = false;
            _tip = null;
        }

        /// <summary>冻结表头带（字段名/类型/映射行）的悬停提示：对齐 WinForms isHeader 口径，直接显示「表头名 — 第N行 + 原值」。</summary>
        private LinkTipContent? TipContentForBand(RowVm row, int col)
        {
            if (col < 0) return null;
            var cells = row.Cells;
            string text = col < cells.Count ? cells[col] ?? "" : "";
            if (string.IsNullOrWhiteSpace(text)) return null;
            string header = FrozenHeaderLabel(col);
            int lineLabel = row.Data.DisplayLineNumber ?? row.Index + 1;
            return ColumnLinkTips.CellFallback(header, lineLabel, text);
        }

        private string FrozenHeaderLabel(int index)
        {
            string header = "";
            if (_headerRowIndex >= 0 && _headerRowIndex < _all.Length)
            {
                var hc = _all[_headerRowIndex].Data.Cells;
                if (index < hc.Count && !string.IsNullOrWhiteSpace(hc[index])) header = hc[index].Trim();
            }
            if (_mappingRowIndex >= 0 && _mappingRowIndex < _all.Length)
            {
                var mc = _all[_mappingRowIndex].Data.Cells;
                if (index < mc.Count)
                {
                    var m = (mc[index] ?? "").Trim();
                    if (m.Length > 0) header = header.Length > 0 ? $"{m}({header})" : m;
                }
            }
            if (header.Length == 0) header = ExcelColumnName(index);
            return header;
        }

        private static string ExcelColumnName(int index)
        {
            int n = Math.Max(0, index);
            var sb = new StringBuilder();
            do
            {
                sb.Insert(0, (char)('A' + n % 26));
                n = n / 26 - 1;
            } while (n >= 0);
            return sb.ToString();
        }

        private static Point? CellPinScreenPos(ListView list, FrameworkElement cell)
        {
            try
            {
                var right = cell.PointToScreen(new Point(cell.ActualWidth, 0));
                double top = cell.PointToScreen(new Point(0, 0)).Y;
                if (ItemsControl.ContainerFromElement(list, cell) is FrameworkElement item)
                    top = item.PointToScreen(new Point(0, 0)).Y;
                return new Point(right.X + 6, top);
            }
            catch { return null; }
        }

        private static Point? BandCellPinScreenPos(ItemsControl band, FrameworkElement cell)
        {
            try
            {
                var right = cell.PointToScreen(new Point(cell.ActualWidth, 0));
                double top = cell.PointToScreen(new Point(0, 0)).Y;
                if (ItemsControl.ContainerFromElement(band, cell) is FrameworkElement item)
                    top = item.PointToScreen(new Point(0, 0)).Y;
                return new Point(right.X + 6, top);
            }
            catch { return null; }
        }

        /// <summary>按当前关联配置算出这一格的提示内容；空值或没有可显示的内容时返回 null。</summary>
        private LinkTipContent? TipContentFor(RowVm row, int col)
        {
            var cells = row.Cells;
            string text = col < cells.Count ? cells[col] : "";
            if (string.IsNullOrWhiteSpace(text)) return null;
            return ColumnLinkTips.Build(_cache, _columnLinks, _linkRel, Path.GetFileName(_filePath),
                col, text, HeaderName(col), row.Data.DisplayLineNumber ?? row.Index + 1, _fileRemarks);
        }

        private StackPanel BuildTipPanel(LinkTipContent content, bool hover)
        {
            var panel = new StackPanel { Margin = new Thickness(8, 6, 8, 6) };
            if (!string.IsNullOrEmpty(content.Title))
            {
                var title = new TextBlock
                {
                    Text = content.Title,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                };
                title.Foreground = SolidBrush(Theme.P.Text);
                panel.Children.Add(title);
            }
            if (content.Headers != null && content.Headers.Count > 0)
                panel.Children.Add(TipRow(string.Join(" | ", content.Headers), muted: true));
            bool hasLinkMapping = content.Lines.Any(l => string.Join("  ", l.Cells).Contains("→"));
            bool truncated = hover && content.Lines.Count > 10;
            int take = truncated ? 10 : content.Lines.Count;
            for (int i = 0; i < take; i++)
            {
                var line = content.Lines[i];
                panel.Children.Add(TipRow(string.Join("  ", line.Cells), warning: line.IsWarning));
            }
            string hint = hasLinkMapping ? "右键 → 查看关联表" : (truncated ? "更多内容 → 右键固定查看" : "");
            if (hint.Length > 0) panel.Children.Add(TipRow(hint, muted: true));
            return panel;
        }

        /// <summary>固定 Tips：右键菜单里的「固定Tips」把内容钉在右键单元格右侧+6 / 顶边处，空间不足时按屏幕边界翻转。</summary>
        private void PinTip(LinkTipContent content, Point? screenPos = null)
        {
            var win = new Window
            {
                Title = "固定 Tips",
                Content = new ScrollViewer
                {
                    Content = BuildTipPanel(content, hover: false),
                    Padding = new Thickness(4),
                    // 关掉滚动条，让 SizeToContent 按内容整块撑开；长内容靠 MaxWidth 换行
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
                },
                SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.ToolWindow,
                Owner = Window.GetWindow(this),
                MinWidth = 360,
                MaxWidth = 640,
                WindowStartupLocation = WindowStartupLocation.Manual
            };
            win.Background = SolidBrush(Theme.P.Surface);
            if (screenPos.HasValue)
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                win.Left = screenPos.Value.X / Math.Max(0.1, dpi.DpiScaleX);
                win.Top = screenPos.Value.Y / Math.Max(0.1, dpi.DpiScaleY);
                var pos = screenPos.Value;
                win.Loaded += (_, _) => PositionPinnedWindow(win, pos);
            }
            win.Show();
            Theme.ApplyCaption(win);
        }

        private static void PositionPinnedWindow(Window win, Point screenPx)
        {
            try
            {
                var dpi = VisualTreeHelper.GetDpi(win);
                double left = screenPx.X / Math.Max(0.1, dpi.DpiScaleX);
                double top = screenPx.Y / Math.Max(0.1, dpi.DpiScaleY);
                double w = win.ActualWidth;
                double h = win.ActualHeight;
                Rect wa = SystemParameters.WorkArea;
                if (left >= wa.Left && top >= wa.Top && left < wa.Right && top < wa.Bottom)
                {
                    if (left + w > wa.Right)
                    {
                        double lp = left - w - 6;
                        left = lp >= wa.Left ? lp : Math.Max(wa.Left, wa.Right - w - 5);
                    }
                    if (left < wa.Left) left = wa.Left + 5;
                    if (top + h > wa.Bottom) top = Math.Max(wa.Top, wa.Bottom - h - 5);
                    if (top < wa.Top) top = wa.Top + 5;
                }
                win.Left = left;
                win.Top = top;
            }
            catch { }
        }

        private static SolidColorBrush SolidBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private TextBlock TipRow(string text, bool muted = false, bool warning = false)
        {
            var tb = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = (FontFamily)FindResource("Tk.FontMono"),
                Foreground = SolidBrush(warning ? Theme.P.DangerFg : muted ? Theme.P.Muted : Theme.P.Text)
            };
            tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeMono");
            return tb;
        }

        private void HideTip()
        {
            _tipTimer.Stop();
            _tipCell = null;
            _tipRow = null;
            _tipCol = -1;
            CloseTipPopup();
        }

        /// <summary>表头行与冻结行都按“文件所在目录”的设置走，和 WinForms CsvReaderForm 同一口径。</summary>
        private void ResolveDirOptions()
        {
            string dir = Path.GetDirectoryName(_filePath) ?? "";
            bool csv = string.Equals(Path.GetExtension(_filePath), ".csv", StringComparison.OrdinalIgnoreCase);
            _headerRowIndex = csv ? CsvSettings.GetCsvHeaderRowIndexByDirectory(dir)
                                  : CsvSettings.GetExcelHeaderRowIndexByDirectory(dir);
            _frozenRows = csv ? CsvSettings.GetCsvFrozenRowsByDirectory(dir)
                              : CsvSettings.GetExcelFrozenRowsByDirectory(dir);
            _mappingRowIndex = csv ? CsvSettings.GetCsvMappingRowIndexByDirectory(dir)
                                   : CsvSettings.GetExcelMappingRowIndexByDirectory(dir);
            _uniqueColumnIndex = CsvSettings.GetFileUniqueColumn(_rootDir, RelativePath, _fileType);
            if (_headerRowIndex >= _all.Length) _headerRowIndex = -1;
            _frozenRows = Math.Clamp(_frozenRows, 0, _all.Length);
            _frozenCols = CsvSettings.GetFileFrozenColumnCount(_rootDir, RelativePath);
        }

        // ==================== 顶部表控件（冻结行/表头行/映射行/唯一列/列管理/重新加载） ====================

        private string CurrentDir() => Path.GetDirectoryName(_filePath) ?? "";
        private bool IsCsvFile => string.Equals(Path.GetExtension(_filePath), ".csv", StringComparison.OrdinalIgnoreCase);

        /// <summary>列头提示：若设置了映射行则显示「映射名 (表头名) - 第N行」，口径同 WinForms。</summary>
        private string HeaderTooltip(int index)
        {
            string header = HeaderName(index);
            if (_mappingRowIndex >= 0 && _mappingRowIndex < _all.Length)
            {
                var cells = _all[_mappingRowIndex].Data.Cells;
                if (index < cells.Count && !string.IsNullOrWhiteSpace(cells[index]))
                    return $"{cells[index].Trim()} ({header}) - 第{_mappingRowIndex + 1}行";
            }
            return header;
        }

        private void InitOptionCombos()
        {
            _suppressOptionEvents = true;
            try
            {
                cboFrozenRows.Items.Clear();
                for (int i = 0; i <= 10; i++) cboFrozenRows.Items.Add(i.ToString());
                cboFrozenRows.SelectedIndex = Math.Clamp(_frozenRows, 0, 10);

                cboHeaderRow.Items.Clear();
                cboHeaderRow.Items.Add("未设置");
                for (int i = 0; i < 10; i++) cboHeaderRow.Items.Add($"第{i + 1}行");
                cboHeaderRow.SelectedIndex = _headerRowIndex >= 0 && _headerRowIndex < 10 ? _headerRowIndex + 1 : 0;

                FillMappingCombo();
                FillUniqueCombo();
            }
            finally { _suppressOptionEvents = false; }
        }

        private void FillMappingCombo()
        {
            cboMappingRow.Items.Clear();
            cboMappingRow.Items.Add("未设置");
            int maxMapping = Math.Min(_frozenRows, 10);
            for (int i = 0; i < maxMapping; i++) cboMappingRow.Items.Add($"第{i + 1}行");
            cboMappingRow.SelectedIndex = _mappingRowIndex >= 0 && _mappingRowIndex < maxMapping ? _mappingRowIndex + 1 : 0;
        }

        private void FillUniqueCombo()
        {
            cboUniqueColumn.Items.Clear();
            cboUniqueColumn.Items.Add("未设置");
            int cols = _visibleCols.Length;
            for (int col = 0; col < cols; col++)
            {
                string display;
                if (_headerRowIndex >= 0 && _headerRowIndex < _all.Length && _headerRowIndex < _frozenRows)
                {
                    var cells = _all[_headerRowIndex].Data.Cells;
                    display = col < cells.Count && !string.IsNullOrWhiteSpace(cells[col]) ? cells[col] : $"Col{col}";
                }
                else display = $"Col{col}";
                cboUniqueColumn.Items.Add($"{display} (Col{col})");
            }
            cboUniqueColumn.SelectedIndex = _uniqueColumnIndex >= 0 && _uniqueColumnIndex < cols
                ? _uniqueColumnIndex + 1 : (cols > 0 ? 1 : 0);
        }

        private void UpdateColumnManagerLabel()
        {
            int total = _visibleCols.Length;
            int vis = 0;
            for (int i = 0; i < total; i++) if (_visibleCols[i]) vis++;
            // 口径同 WinForms：列管理(x/y) 不含恒显的第 0 列
            int dataTotal = Math.Max(0, total - 1);
            int dataVis = Math.Max(0, vis - 1);
            btnColumns.Content = $"列管理({dataVis}/{dataTotal})";
            if (dataVis < dataTotal) btnColumns.SetResourceReference(Control.ForegroundProperty, "Tk.DangerFg");
            else btnColumns.ClearValue(Control.ForegroundProperty);
        }

        private void OnFrozenRowsChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressOptionEvents || cboFrozenRows.SelectedIndex < 0) return;
            _frozenRows = cboFrozenRows.SelectedIndex;
            string dir = CurrentDir();
            if (!string.IsNullOrEmpty(dir))
            {
                if (IsCsvFile) CsvSettings.SetCsvFrozenRowsByDirectory(dir, _frozenRows);
                else CsvSettings.SetExcelFrozenRowsByDirectory(dir, _frozenRows);
            }
            CsvSettings.Save();
            _suppressOptionEvents = true;
            try { FillMappingCombo(); } finally { _suppressOptionEvents = false; }
            BuildFrozenRows();
            Rebuild();
        }

        private void OnHeaderRowChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressOptionEvents) return;
            _headerRowIndex = cboHeaderRow.SelectedIndex > 0 ? cboHeaderRow.SelectedIndex - 1 : -1;
            string dir = CurrentDir();
            if (!string.IsNullOrEmpty(dir))
            {
                if (IsCsvFile) CsvSettings.SetCsvHeaderRowIndexByDirectory(dir, _headerRowIndex);
                else CsvSettings.SetExcelHeaderRowIndexByDirectory(dir, _headerRowIndex);
            }
            CsvSettings.Save();
            BuildColumns(_visibleCols.Length);
            UpdateSortGlyphs();
            _suppressOptionEvents = true;
            try { FillUniqueCombo(); } finally { _suppressOptionEvents = false; }
            Rebuild();
        }

        private void OnMappingRowChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressOptionEvents) return;
            _mappingRowIndex = cboMappingRow.SelectedIndex > 0 ? cboMappingRow.SelectedIndex - 1 : -1;
            string dir = CurrentDir();
            if (!string.IsNullOrEmpty(dir))
            {
                if (IsCsvFile) CsvSettings.SetCsvMappingRowIndexByDirectory(dir, _mappingRowIndex);
                else CsvSettings.SetExcelMappingRowIndexByDirectory(dir, _mappingRowIndex);
            }
            CsvSettings.Save();
            BuildColumns(_visibleCols.Length);
            UpdateSortGlyphs();
            _suppressOptionEvents = true;
            try { FillUniqueCombo(); } finally { _suppressOptionEvents = false; }
            Rebuild();
        }

        private void OnUniqueColumnChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressOptionEvents) return;
            _uniqueColumnIndex = cboUniqueColumn.SelectedIndex > 0 ? cboUniqueColumn.SelectedIndex - 1 : -1;
            CsvSettings.SetFileUniqueColumn(_rootDir, RelativePath, _uniqueColumnIndex);
            CsvSettings.Save();
            CheckUniqueColumnDuplicates(showMessageBox: true);
            Rebuild();
        }

        private void OnReload(object sender, RoutedEventArgs e)
        {
            if (_editOrigRow >= 0) ExitRowEditMode(commit: true);
            if (_hasUnsavedChanges) TryFlushToDisk();
            _cache.InvalidateFile(_filePath);
            _loadCompleted = false;
            _loadPending = true;
            try { _loadCts?.Cancel(); } catch { }
            if (!_loadRunning) _ = StartLoadAsync();
        }

        private void OnHistoryClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_filePath)) return;
            var vcs = VersionControlHelper.DetectVcs(_filePath);
            if (vcs == VcsType.None) return;
            var form = new VersionCompareForm(_filePath, vcs, _frozenRows, _headerRowIndex,
                rootDir: _rootDir,
                columnVisibility: _visibleCols,
                uniqueColumnIndex: _uniqueColumnIndex,
                mappingRowIndex: _mappingRowIndex,
                cache: _cache)
            { Owner = Window.GetWindow(this) };
            form.Show();
        }

        // ==================== 唯一列重复检测 ====================

        private string UniqueDisplayName(int col)
        {
            var rows = _data?.Rows;
            if (rows == null) return $"Col{col}";
            if (_mappingRowIndex >= 0 && _mappingRowIndex < rows.Count)
            {
                var mc = rows[_mappingRowIndex].Cells;
                string mv = col < mc.Count ? (mc[col] ?? "").Trim() : "";
                if (mv.Length > 0)
                {
                    if (_headerRowIndex >= 0 && _headerRowIndex < rows.Count)
                    {
                        var hc = rows[_headerRowIndex].Cells;
                        string hv = col < hc.Count ? (hc[col] ?? "").Trim() : "";
                        return $"{mv}({hv})";
                    }
                    return mv;
                }
            }
            if (_headerRowIndex >= 0 && _headerRowIndex < rows.Count)
            {
                var hc = rows[_headerRowIndex].Cells;
                return col < hc.Count ? (hc[col] ?? "").Trim() : $"Col{col}";
            }
            return $"Col{col}";
        }

        private void CheckUniqueColumnDuplicates(bool showMessageBox)
        {
            _duplicateWarningText = null;
            _duplicateGroups.Clear();
            var data = _data;
            if (data == null || _uniqueColumnIndex < 0 || _uniqueColumnIndex >= _visibleCols.Length) return;
            if (data.Rows.Count <= _frozenRows) return;

            string colDisplay = UniqueDisplayName(_uniqueColumnIndex);
            // 只为真正重复的值分配 List，避免 120k 行唯一值时堆出 120k 个空 List
            var groups = new Dictionary<string, List<int>>();
            var firstSeen = new Dictionary<string, int>();
            for (int i = _frozenRows; i < data.Rows.Count; i++)
            {
                var cells = data.Rows[i].Cells;
                string key = _uniqueColumnIndex < cells.Count ? (cells[_uniqueColumnIndex] ?? "").Trim() : "";
                if (key.Length == 0) continue;
                if (groups.TryGetValue(key, out var list)) { list.Add(i); continue; }
                if (firstSeen.Remove(key, out int first)) groups[key] = new List<int> { first, i };
                else firstSeen[key] = i;
            }
            var dups = groups.OrderByDescending(kv => kv.Value.Count).ToList();
            if (dups.Count == 0) return;

            foreach (var kv in dups) _duplicateGroups.Add((kv.Key, kv.Value.Count, kv.Value));
            int totalDup = dups.Count;
            int totalRedundant = dups.Sum(kv => kv.Value.Count - 1);

            if (showMessageBox)
            {
                var sb = new StringBuilder();
                sb.AppendLine($"列 \"{colDisplay}\" 存在重复值：");
                sb.AppendLine($"共 {totalDup} 个重复值，{totalRedundant} 处冗余");
                sb.AppendLine();
                int showGroups = Math.Min(3, dups.Count);
                for (int gi = 0; gi < showGroups; gi++)
                {
                    var kv = dups[gi];
                    sb.AppendLine($"值 \"{kv.Key}\" 重复 {kv.Value.Count} 次：");
                    foreach (var idx in kv.Value.Take(5))
                    {
                        int line = idx < data.Rows.Count ? (data.Rows[idx].DisplayLineNumber ?? idx + 1) : idx + 1;
                        sb.AppendLine($"    行 {line}");
                    }
                    if (kv.Value.Count > 5) sb.AppendLine($"    ... 还有 {kv.Value.Count - 5} 行");
                }
                if (dups.Count > 3) sb.AppendLine($"... 还有 {dups.Count - 3} 个重复值组未显示");
                sb.AppendLine();
                sb.AppendLine("点击状态栏可查看完整详情");
                Alert.Show(Window.GetWindow(this), sb.ToString(), "唯一列重复警告");
            }

            _duplicateWarningText = totalDup <= 3
                ? $"⚠ 唯一列\"{colDisplay}\"有{totalDup}个重复值({totalRedundant}处冗余)"
                : $"⚠ 唯一列\"{colDisplay}\"有{totalDup}个重复值({totalRedundant}处冗余)…点击查看详情";
        }

        private void OnStatusClick(object sender, MouseButtonEventArgs e)
        {
            if (_duplicateGroups.Count == 0) return;
            var data = _data;
            if (data == null) return;
            var dlg = new DuplicateDetailForm(_duplicateGroups, data, NavigateToRow)
            { Owner = Window.GetWindow(this) };
            dlg.ShowDialog();
        }

        /// <summary>导航到指定原始行索引（供重复值详情窗体双击跳行，口径同 WinForms NavigateToRow）。</summary>
        private void NavigateToRow(int originalRowIndex)
        {
            if (_order.Length == 0) return;
            int i = -1;
            for (int k = 0; k < _order.Length; k++)
                if (_all[_order[k]].Orig == originalRowIndex) { i = k; break; }
            if (i < 0) return;
            _applyingSelection = true;
            try
            {
                gridRight.SelectedIndex = i;
                gridLeft.SelectedIndex = i;
                gridRight.UpdateLayout();
                MainScroll?.ScrollToVerticalOffset(Math.Max(0, (i - 5) * RowHeightPx()));
            }
            finally { _applyingSelection = false; }
        }

        // ==================== 过滤按钮 / 回车 / Esc ====================

        private void OnHighlightFilterClick(object sender, RoutedEventArgs e) => Rebuild();
        private void OnAdvFilterClick(object sender, RoutedEventArgs e) => Rebuild();

        private void OnFilterKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { e.Handled = true; Rebuild(); }
            else if (e.Key == Key.Escape) { e.Handled = true; txtFilter.Clear(); Rebuild(); }
        }

        private void OnAdvFilterKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { e.Handled = true; Rebuild(); }
            else if (e.Key == Key.Escape) { e.Handled = true; txtAdv.Clear(); Rebuild(); }
        }

        /// <summary>两栏绑同一批行对象，选中互相镜像；加锁防止来回触发。</summary>
        private void SyncSelection(ListView from, ListView to)
        {
            if (_syncingSelection) return;
            _syncingSelection = true;
            try
            {
                to.SelectedItems.Clear();
                foreach (var item in from.SelectedItems) to.SelectedItems.Add(item);
                to.SelectedItem = from.SelectedItem;
            }
            finally { _syncingSelection = false; }
        }

        // ==================== 行标记 ====================

        /// <summary>点选即标记：单选替换、Ctrl 追加由 ListView 自己算，这里只把结果记成源文件行号。</summary>
        private void OnSelectionChanged(ListView from, ListView to)
        {
            if (!_applyingSelection) CaptureMarks(from);
            SyncSelection(from, to);
            UpdateSelectedFlags(from);
        }

        /// <summary>把选中态同步到行对象上，宿主着色（版本对比）据此切换选中底色。</summary>
        private void UpdateSelectedFlags(ListView from)
        {
            foreach (var vm in _selectedVms) vm.IsRowSelected = false;
            _selectedVms.Clear();
            foreach (var obj in from.SelectedItems)
                if (obj is RowVm vm) { vm.IsRowSelected = true; _selectedVms.Add(vm); }
        }

        private void CaptureMarks(ListView from)
        {
            var chosen = new HashSet<int>();
            foreach (var obj in from.SelectedItems)
                if (obj is RowVm row && row.Data.DisplayLineNumber is int line) chosen.Add(line);

            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                // Ctrl 追加/取消：只动这次选中的，其余标记（含被过滤藏起来的）原样保留
                foreach (var vm in _markedVms)
                    if (vm.Data.DisplayLineNumber is int line && !chosen.Contains(line)) _markedLines.Remove(line);
                _markedLines.UnionWith(chosen);
            }
            else
            {
                // 普通点选是整行替换：可见的旧标记让位，隐藏的仍留在账上
                if (_allVisibleLines) _markedLines.Clear();
                else _markedLines.RemoveWhere(_visibleLines.Contains);
                _markedLines.UnionWith(chosen);
            }
            ApplyMarks();
            UpdateMarkLabel();
        }

        /// <summary>按 _markedLines 重算可见行的 Marked（只碰上一次和这一次的差集，大表点击不卡）。</summary>
        private void ApplyMarks()
        {
            foreach (var vm in _markedVms) vm.Marked = false;
            _markedVms.Clear();
            if (_markedLines.Count == 0) return;
            for (int i = 0; i < _order.Length; i++)
            {
                var vm = _all[_order[i]];
                if (vm.Data.DisplayLineNumber is int line && _markedLines.Contains(line))
                {
                    vm.Marked = true;
                    _markedVms.Add(vm);
                }
            }
        }

        private void ClearMarks()
        {
            if (_markedLines.Count == 0 && gridRight.SelectedItems.Count == 0) return;
            _markedLines.Clear();
            _applyingSelection = true;
            try
            {
                gridLeft.SelectedItems.Clear();
                gridRight.SelectedItems.Clear();
                gridLeft.SelectedItem = null;
                gridRight.SelectedItem = null;
            }
            finally { _applyingSelection = false; }
            ApplyMarks();
            UpdateMarkLabel();
        }

        private void UpdateMarkLabel()
        {
            if (_markedLines.Count == 0)
            {
                txtMarks.Text = "";
                return;
            }
            int min = int.MaxValue, max = int.MinValue;
            foreach (var line in _markedLines)
            {
                if (line < min) min = line;
                if (line > max) max = line;
            }
            txtMarks.Text = $"已标记 {_markedLines.Count} 行（源文件 L{min}–L{max}）";
        }

        /// <summary>冻结行带：前 N 行（字段名/类型）不参与过滤和排序，右带横向跟随主表。</summary>
        private void BuildFrozenRows()
        {
            // 冻结行带复用同一批列模板，靠 IsBand 跳过关联判定（字段名/类型行不该染红）
            // 只碰前后两次冻结区（≤10 行），不在大表上整表扫一遍
            int clearEnd = Math.Min(Math.Max(_lastBandRows, _frozenRows), _all.Length);
            for (int i = 0; i < clearEnd; i++) _all[i].IsBand = i < _frozenRows;
            _lastBandRows = Math.Min(_frozenRows, _all.Length);

            if (_frozenRows <= 0)
            {
                bandLeftHost.Visibility = Visibility.Collapsed;
                bandRightHost.Visibility = Visibility.Collapsed;
                bandLeft.ItemsSource = null;
                bandRight.ItemsSource = null;
                return;
            }
            var shown = new RowVm[_frozenRows];
            Array.Copy(_all, shown, _frozenRows);
            bandLeft.ItemsSource = shown;
            bandRight.ItemsSource = shown;
            bandLeftHost.Visibility = Visibility.Visible;
            bandRightHost.Visibility = Visibility.Visible;
        }

        /// <summary>列名：优先设置指定的表头行，退回解析器给的第一行列名，再退回“列N”。</summary>
        private string HeaderName(int index)
        {
            if (_headerRowIndex >= 0 && _headerRowIndex < _all.Length)
            {
                var cells = _all[_headerRowIndex].Data.Cells;
                if (index < cells.Count && !string.IsNullOrWhiteSpace(cells[index]))
                    return cells[index].Trim();
            }
            var names = _data?.ColumnNames;
            if (names != null && index < names.Count && !string.IsNullOrWhiteSpace(names[index])) return names[index];
            return "列" + (index + 1);
        }

        private static int MaxCellWidth(List<TableRow> rows)
        {
            int max = 0;
            int scan = Math.Min(rows.Count, 200);
            for (int i = 0; i < scan; i++) max = Math.Max(max, rows[i].Cells.Count);
            return max;
        }

        private void BuildColumns(int columnCount)
        {
            _decoratedCellTemplates = CellDecorationsNeeded();
            var visible = new List<int>(columnCount);
            for (int i = 0; i < columnCount; i++)
                if (i < _visibleCols.Length && _visibleCols[i]) visible.Add(i);

            // 行号列常驻左栏（和 WinForms 一样），冻结的是其后最左侧 N 个可见数据列，至少留一列可滚动
            int frozen = Math.Clamp(_frozenCols, 0, Math.Max(0, visible.Count - 1));
            _frozenCols = frozen;

            var dataCols = new List<GridViewColumn>(visible.Count);
            for (int k = 0; k < visible.Count; k++)
            {
                int i = visible[k];
                var header = new GridViewColumnHeader { Content = HeaderName(i), Tag = i, ToolTip = HeaderTooltip(i) };
                var colMenu = new ContextMenu();
                header.ContextMenuOpening += (_, _) => PopulateColumnMenu(colMenu, header);
                header.ContextMenu = colMenu;
                dataCols.Add(new GridViewColumn
                {
                    Header = header,
                    Width = DataColWidth,
                    // 左栏冻结列常显（slot=-1），右栏按滚动列序号给横向可视窗口判断用
                    CellTemplate = CellTemplate(i, k < frozen ? -1 : k - frozen)
                });
            }

            viewLeft.Columns.Clear();
            viewRight.Columns.Clear();
            viewLeft.Columns.Add(LineColumn());
            for (int i = 0; i < dataCols.Count; i++)
            {
                if (i < frozen) viewLeft.Columns.Add(dataCols[i]);
                else viewRight.Columns.Add(dataCols[i]);
            }

            frozenPane.Visibility = Visibility.Visible;
            bandLeftHost.Visibility = _frozenRows > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateColumnManagerLabel();
            UpdateColumnWindow(force: true);
        }

        // ===== 横向列窗口：浏览态只给当前横向视口内的格子填文本，视口外的列保持空串不参与文本排版 =====
        private readonly ColumnWindow _columnWindow = new();

        private void UpdateColumnWindow(bool force)
        {
            var sv = _mainScroller ?? FindScroll(gridRight);
            int first = 0, last = int.MaxValue;
            if (sv != null)
            {
                double vp = sv.ViewportWidth;
                if (vp <= 0) vp = gridRight.ActualWidth;
                if (vp > 0)
                {
                    double off = Math.Max(0, sv.HorizontalOffset);
                    // 横滚动在同一轮事件里同步更新窗口（SyncHorizontalStrips），本轮布局前文本已就位，
                    // 不需要额外缓冲列；与视口相交的列才排版
                    first = Math.Max(0, (int)Math.Floor((off + 0.01) / DataColWidth));
                    last = Math.Max(first, (int)Math.Floor((off + vp - 0.01) / DataColWidth));
                }
            }
            _columnWindow.SetRange(first, last, force);
        }

        private static GridViewColumn LineColumn()
        {
            var root = new FrameworkElementFactory(typeof(Grid));
            root.SetValue(FrameworkElement.MarginProperty, new Thickness(-6, 0, -6, 0));

            // 行号区：整格 RowHead 底 + 右/下网格线（对齐 WinForms RowHeadersDefaultCellStyle）
            var bg = new FrameworkElementFactory(typeof(Border));
            bg.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 1, 1));
            bg.SetResourceReference(Border.BackgroundProperty, "Tk.DataRowHead");
            bg.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            bg.SetValue(UIElement.IsHitTestVisibleProperty, false);
            root.AppendChild(bg);

            // 标记行的整行底色由 IsSelected 触发负责，这里补 WinForms 那条 3px 左侧强调条
            var bar = new FrameworkElementFactory(typeof(Border));
            bar.SetValue(Border.WidthProperty, 3.0);
            bar.SetValue(Border.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            bar.SetValue(Border.VerticalAlignmentProperty, VerticalAlignment.Stretch);
            bar.SetResourceReference(Border.BackgroundProperty, "Tk.Accent");
            bar.SetBinding(UIElement.VisibilityProperty, new Binding("Marked")
            { Converter = new BooleanToVisibilityConverter() });
            root.AppendChild(bar);

            // 当前行指示（对齐 WinForms DataGridView 行号头的 ▶）：选中行时行号左侧显示小三角
            var arrow = new FrameworkElementFactory(typeof(TextBlock));
            arrow.SetValue(TextBlock.TextProperty, "▶");
            arrow.SetValue(TextBlock.FontSizeProperty, 8.0);
            arrow.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            arrow.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            arrow.SetValue(TextBlock.PaddingProperty, new Thickness(2, 0, 0, 0));
            arrow.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            arrow.SetBinding(UIElement.VisibilityProperty, new Binding("IsRowSelected")
            { Converter = new BooleanToVisibilityConverter() });
            root.AppendChild(arrow);

            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding("LineText"));
            text.SetValue(TextBlock.TagProperty, -2); // 行号列哨兵：右键走独立的行号列菜单
            text.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontMono");
            text.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeMono");
            // 行号：行头默认 Muted，选中行改正文色（WinForms SelectionForeColor = p.Text）
            var textStyle = new Style(typeof(TextBlock));
            textStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty,
                new DynamicResourceExtension("Tk.Muted")));
            var selectedTrigger = new DataTrigger { Binding = new Binding("IsRowSelected"), Value = true };
            selectedTrigger.Setters.Add(new Setter(TextBlock.ForegroundProperty,
                new DynamicResourceExtension("Tk.Text")));
            textStyle.Triggers.Add(selectedTrigger);
            text.SetValue(FrameworkElement.StyleProperty, textStyle);
            text.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            text.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
            text.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            root.AppendChild(text);

            var template = new DataTemplate { VisualTree = root };
            template.Seal();
            return new GridViewColumn { Header = "#", Width = LineColWidth, CellTemplate = template };
        }

        /// <summary>过滤 + 排序：只重建索引数组，不动行对象，120k 行也在毫秒级。</summary>
        private void Rebuild()
        {
            var data = _data;
            if (data == null) return;
            EnsureScrollers();

            string plain = txtFilter.Text.Trim();
            string advText = txtAdv.Text.Trim();
            // 行 1「内容」过滤：只高亮匹配格，从不隐藏行（口径同 WinForms 的 FilterItems 高亮）
            var matcher = plain.Length > 0 ? ContentFilterMatcher.Parse(plain) : default;
            bool contentHighlight = plain.Length > 0;
            // 行 2「高级」过滤：默认隐藏不匹配行；勾「保留所有行」则全留并高亮命中行
            var advExpr = TableFilterExpression.Parse(advText);
            bool advActive = advExpr != null;

            if (advActive)
            {
                var missing = advExpr!.CollectUnknownColumns(HasColumn);
                if (missing.Count > 0)
                {
                    // 列名写错就整条不生效，免得半套条件把表刷空让人以为数据没了
                    FailStatus("高级过滤里的列名不存在：" + string.Join("、", missing) + "（可用偏左的\"列管理\"查看实际列名）");
                    return;
                }
            }

            var searchCols = VisibleColumnIndices();
            int body = data.Rows.Count - _frozenRows;
            var kept = new List<int>(Math.Max(0, body));
            // 没有高级过滤时所有行都可见，不必为 120k 行建行号 HashSet；用标志位覆盖清除逻辑
            bool allVisible = !advActive || _filterKeepAllRows;
            var visibleLines = allVisible ? new HashSet<int>() : new HashSet<int>(Math.Max(0, body));
            ClearMatchCells();
            if (_hadHighlights)
            {
                for (int i = 0; i < _all.Length; i++) _all[i].Highlight = false;
                _hadHighlights = false;
            }

            int contentHits = 0, advHits = 0;
            bool highlightedAny = false;
            for (int i = _frozenRows; i < data.Rows.Count; i++)
            {
                var row = data.Rows[i];
                bool advMatch = advActive && advExpr!.Matches(row.Cells, row.DisplayLineNumber, ResolveColumn, searchCols);
                // 内容过滤永不隐藏；高级过滤默认隐藏不匹配行，「保留所有行」时全留
                bool keep = !advActive || advMatch || _filterKeepAllRows;
                if (!keep) continue;

                if (contentHighlight && MatchContent(matcher, row.Cells))
                {
                    contentHits++;
                    MarkMatches(_all[i], matcher, null, null, searchCols);
                }
                if (advMatch)
                {
                    advHits++;
                    if (_filterKeepAllRows) { _all[i].Highlight = true; highlightedAny = true; }
                }

                if (!allVisible && row.DisplayLineNumber is int line) visibleLines.Add(line);
                kept.Add(i);
            }
            _hadHighlights = highlightedAny;

            // 内容高亮也覆盖冻结行（仅高亮，不参与隐藏）
            if (contentHighlight)
                for (int i = 0; i < _frozenRows && i < _all.Length; i++)
                    if (MatchContent(matcher, _all[i].Data.Cells)) MarkMatches(_all[i], matcher, null, null, searchCols);

            _visibleLines = visibleLines;
            _allVisibleLines = allVisible;
            RefreshCellTemplateMode();
            bool needRefresh = contentHighlight || advActive || _sortColumn >= 0 || _markedLines.Count > 0 || _hadMatchCells || contentHits > 0;
            _hadMatchCells = contentHits > 0;
            if (_sortColumn >= 0) SortIndices(kept, _sortColumn, _sortAscending);
            _order = kept.ToArray();

            var shown = new RowVm[_order.Length];
            for (int i = 0; i < _order.Length; i++)
            {
                shown[i] = _all[_order[i]];
                shown[i].DisplayIndex = i;
            }
            // 重绑会清空选中，但标记按源行号留着，绑完重画一次
            _applyingSelection = true;
            try
            {
                foreach (var vm in _selectedVms) vm.IsRowSelected = false;
                _selectedVms.Clear();
                gridLeft.ItemsSource = shown;
                gridRight.ItemsSource = shown;
                // MatchCols 是普通属性，过滤/排序/标记/改主题重绑时显式刷新重取颜色；首次空表加载免刷新
                if (needRefresh)
                {
                    gridLeft.Items.Refresh();
                    gridRight.Items.Refresh();
                }
                ApplyMarks();
            }
            finally { _applyingSelection = false; }
            UpdateMarkLabel();

            if (advActive && !_filterKeepAllRows && _order.Length == 0)
            {
                FailStatus($"高级过滤 \"{advText}\" 未匹配到任何行");
                return;
            }

            UpdateColumnWindow(force: false);

            int visCols = 0;
            for (int i = 0; i < _visibleCols.Length; i++) if (_visibleCols[i]) visCols++;
            txtStatus.ClearValue(TextBlock.ForegroundProperty);
            // 口径同 WinForms：状态栏固定「显示 N 列, M 行」（M 为当前显示行数）；嵌入模式显示宿主传入的信息文本
            txtStatus.Text = _isEmbeddedMode && _embeddedInfoText != null
                ? _embeddedInfoText
                : $"显示 {visCols} 列, {_order.Length} 行";

            if (contentHighlight && contentHits > 0) CenterFirstContentMatch();
            if (_duplicateWarningText != null)
            {
                txtStatus.Text = _duplicateWarningText;
                txtStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
            }
            ResetColumnWidths();
            BuildHeaderStrip();
            AlignStrips();
        }

        /// <summary>
        /// 列头栏/冻结带/内容行分别由 StackPanel、ItemsControl、ListView 承载，
        /// 三者模板内边距不同会让同一列的文字起点差几个像素。布局完成后实测内容行首格 x，
        /// 把列头栏与冻结带平移同一差值，保证三层列起点逐像素对齐。
        /// </summary>
        private void AlignStrips()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                double lx = FirstCellX(gridLeft);
                double rx = FirstCellX(gridRight);
                if (lx > 0 && hdrLeft.Children.Count > 0)
                {
                    double hx = hdrLeft.Children[0].TransformToAncestor(this).Transform(new Point(0, 0)).X;
                    hdrLeft.Margin = new Thickness(lx - hx + hdrLeft.Margin.Left, 0, 0, 0);
                }
                if (rx > 0 && hdrRight.Children.Count > 0)
                {
                    // 横偏移非 0 时首格是“当前可见列”，与列头第 0 格不同列，差值不可比；只在未横滚时校正
                    var mainSv = MainScroll;
                    if (mainSv == null || mainSv.HorizontalOffset < 0.5)
                    {
                        double hx = hdrRight.Children[0].TransformToAncestor(this).Transform(new Point(0, 0)).X;
                        hdrRight.Margin = new Thickness(rx - hx + hdrRight.Margin.Left, 0, 0, 0);
                    }
                }
                if (lx > 0 && bandLeftHost.Visibility == Visibility.Visible)
                {
                    double bx = FirstCellX(bandLeft);
                    if (bx > 0) bandLeft.Margin = new Thickness(lx - bx + bandLeft.Margin.Left, 0, 0, 0);
                }
                if (rx > 0 && bandRightHost.Visibility == Visibility.Visible)
                {
                    var mainSv2 = MainScroll;
                    if (mainSv2 == null || mainSv2.HorizontalOffset < 0.5)
                    {
                        double bx = FirstCellX(bandRight);
                        if (bx > 0) bandRight.Margin = new Thickness(rx - bx + bandRight.Margin.Left, 0, 0, 0);
                    }
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private double FirstCellX(FrameworkElement host)
        {
            var presenter = FindDescendant<GridViewRowPresenter>(host);
            if (presenter == null || VisualTreeHelper.GetChildrenCount(presenter) == 0) return 0;
            var cell = VisualTreeHelper.GetChild(presenter, 0) as FrameworkElement;
            if (cell == null) return 0;
            if (VisualTreeHelper.GetChildrenCount(cell) > 0 && VisualTreeHelper.GetChild(cell, 0) is FrameworkElement root)
                cell = root;
            return cell.TransformToAncestor(this).Transform(new Point(0, 0)).X;
        }

        private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T hit) return hit;
                var deep = FindDescendant<T>(child);
                if (deep != null) return deep;
            }
            return null;
        }

        /// <summary>每次重建把数据列宽复位为 120（口径同 WinForms 每次 RefreshGridLayout 重置列宽）。</summary>
        private void ResetColumnWidths()
        {
            foreach (var c in viewLeft.Columns)
                if (c.Header is GridViewColumnHeader && c.Width != DataColWidth) c.Width = DataColWidth;
            foreach (var c in viewRight.Columns)
                if (c.Header is GridViewColumnHeader && c.Width != DataColWidth) c.Width = DataColWidth;
        }

        private void OnKeepAllChanged(object sender, RoutedEventArgs e)
        {
            _filterKeepAllRows = chkKeepAll.IsChecked == true;
            Rebuild();
        }

        /// <summary>内容过滤命中后，把第一条命中行滚到视口垂直中央（口径同 WinForms ComputeCenteredTopRow）。</summary>
        private void CenterFirstContentMatch()
        {
            RowVm? target = null;
            for (int k = 0; k < _order.Length; k++)
            {
                var vm = _all[_order[k]];
                if (vm.MatchCols is { Count: > 0 }) { target = vm; break; }
            }
            if (target == null) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    var list = gridRight;
                    list.ScrollIntoView(target);
                    list.UpdateLayout();
                    var sv = FindScrollViewer(list);
                    var container = list.ItemContainerGenerator.ContainerFromItem(target) as ListViewItem;
                    if (sv == null || container == null) return;
                    double top = container.TranslatePoint(new Point(0, 0), sv).Y;
                    double h = container.ActualHeight;
                    sv.ScrollToVerticalOffset(sv.VerticalOffset + top - Math.Max(0, (sv.ViewportHeight - h) / 2));
                }
                catch { /* 虚拟化未就绪时忽略，命中格已红字标出 */ }
            }), DispatcherPriority.Loaded);
        }

        private static ScrollViewer? FindScrollViewer(DependencyObject d)
        {
            int n = VisualTreeHelper.GetChildrenCount(d);
            for (int i = 0; i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is ScrollViewer s) return s;
                var hit = FindScrollViewer(c);
                if (hit != null) return hit;
            }
            return null;
        }

        private bool MatchContent(ContentFilterMatcher matcher, List<string> cells)
        {
            for (int c = 0; c < cells.Count && c < _visibleCols.Length; c++)
                if (_visibleCols[c] && matcher.Matches(cells[c])) return true;
            return false;
        }

        private List<int> VisibleColumnIndices()
        {
            var list = new List<int>(_visibleCols.Length);
            for (int i = 0; i < _visibleCols.Length; i++) if (_visibleCols[i]) list.Add(i);
            return list;
        }

        private bool HasColumn(string name) => ResolveColumn(name) >= 0;

        /// <summary>列名 → 原始列索引：先认列头显示名，再认解析器列名，最后认冻结行里的字面量（类型行也能当列名）。</summary>
        private int ResolveColumn(string name)
        {
            for (int i = 0; i < _visibleCols.Length; i++)
                if (_visibleCols[i] && string.Equals(HeaderName(i), name, StringComparison.OrdinalIgnoreCase)) return i;

            var names = _data?.ColumnNames;
            if (names != null)
                for (int i = 0; i < names.Count && i < _visibleCols.Length; i++)
                    if (_visibleCols[i] && string.Equals(names[i], name, StringComparison.OrdinalIgnoreCase)) return i;

            int scan = Math.Max(_frozenRows, _headerRowIndex + 1);
            for (int r = 0; r < scan && r < _all.Length; r++)
            {
                var cells = _all[r].Data.Cells;
                for (int i = 0; i < cells.Count && i < _visibleCols.Length; i++)
                    if (_visibleCols[i] && string.Equals(cells[i], name, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        /// <summary>主表滚动时：冻结列栏跟纵向，冻结行带跟横向，列才能一直对齐。</summary>
        private void OnGridScroll(object sender, ScrollChangedEventArgs e)
        {
            if (_inlineEditBox?.Visibility == Visibility.Visible) RepositionInlineEditorIfOpen();
            if (_syncingScroll || e.OriginalSource is not ScrollViewer sv) return;

            if (ReferenceEquals(sv, _mainScroller))
            {
                // 只有横向 extent/viewport 或横偏移真正变化时才重排列头和冻结带；纯纵向滚动不再制造两轮布局。
                if (e.HorizontalChange != 0 || e.ExtentWidthChange != 0 || e.ViewportWidthChange != 0)
                    SyncHorizontalStrips(sv);
                if (e.VerticalChange != 0) RequestFrozenFollow(sv.VerticalOffset);
                return;
            }

            if (!ReferenceEquals(sv, _frozenScroller)) return;
            if (e.VerticalChange == 0) return;
            _scrollInteractionTick = Environment.TickCount64;
            // 左栏只是跟随方：延后回报的“回声”不能再推回主表，否则刚设的偏移会被旧值抹掉
            if (Math.Abs(_pushedToLeft - sv.VerticalOffset) < 1.5) { _pushedToLeft = double.NaN; return; }
            if (!gridLeft.IsKeyboardFocusWithin) return;
            var main = MainScroll;
            if (main == null) return;
            _syncingScroll = true;
            try { main.ScrollToVerticalOffset(sv.VerticalOffset); }
            finally { _syncingScroll = false; }
        }

        private void SyncHorizontalStrips(ScrollViewer sv)
        {
            // 列头/冻结带的 extent、viewport 与主表不同（6px 补偿 + 纵滚动条宽），最大横偏移会偏小；
            // 用尾部占位把两者最大偏移补到与主表相同，任意偏移下都逐像素同位
            double cellsW = Math.Max(0, hdrRight.Children.Count - 1) * DataColWidth;
            double pad = Math.Max(0, sv.ExtentWidth - cellsW + (hdrRightHost.ActualWidth - sv.ViewportWidth));
            if (_hdrPad != null && Math.Abs(_hdrPad.Width - pad) > 0.05) _hdrPad.Width = pad;
            var bandMargin = bandRight.Margin;
            if (Math.Abs(bandMargin.Right - pad) > 0.05)
                bandRight.Margin = new Thickness(bandMargin.Left, 0, pad, 0);

            if (Math.Abs(hdrRightScroll.HorizontalOffset - sv.HorizontalOffset) > 0.05)
                hdrRightScroll.ScrollToHorizontalOffset(sv.HorizontalOffset);
            if (Math.Abs(bandRightScroll.HorizontalOffset - sv.HorizontalOffset) > 0.05)
                bandRightScroll.ScrollToHorizontalOffset(sv.HorizontalOffset);
            UpdateColumnWindow(force: false);
        }

        /// <summary>
        /// 冻结列栏的纵向跟随按帧合并：拖动一次会连发几十个 ScrollChanged，逐个改左栏偏移会把布局
        /// 挤成两遍；16ms 只保留最新目标，既跟得上拖动，又避免每事件重排。
        /// </summary>
        private void RequestFrozenFollow(double targetOffset)
        {
            _scrollInteractionTick = Environment.TickCount64;
            if (!frozenPane.IsVisible) return;
            _followTargetOffset = targetOffset;
            _followRetries = 0;
            if (!_followTimer.IsEnabled) _followTimer.Start();
        }

        private void ApplyFrozenFollow()
        {
            EnsureScrollers();
            var other = _frozenScroller;
            if (other == null)
            {
                // 冻结栏刚显示时内部 ScrollViewer 还没实体化，下一帧再补；连续补不到就放弃本次跟随
                if (_followRetries++ < 8) _followTimer.Start();
                return;
            }
            _followRetries = 0;
            double want = _followTargetOffset;
            if (Math.Abs(other.VerticalOffset - want) < 0.5) return;
            _syncingScroll = true;
            try
            {
                other.ScrollToVerticalOffset(want);
                _pushedToLeft = want;
            }
            finally { _syncingScroll = false; }
        }

        /// <summary>冻结栏上的滚轮也归主表，避免两栏各自滚出半行错位。</summary>
        private void OnFrozenMouseWheel(object sender, MouseWheelEventArgs e)
        {
            var main = MainScroll;
            if (main == null) return;
            main.ScrollToVerticalOffset(main.VerticalOffset - Math.Sign(e.Delta) * 3 * RowHeightPx());
            e.Handled = true;
        }

        /// <summary>列头栏上的滚轮转给主表纵向滚动（列头自身只跟横偏移，不接受纵向滚轮）。</summary>
        private void OnHeaderMouseWheel(object sender, MouseWheelEventArgs e)
        {
            var main = MainScroll;
            if (main == null) return;
            main.ScrollToVerticalOffset(main.VerticalOffset - Math.Sign(e.Delta) * 3 * RowHeightPx());
            e.Handled = true;
        }

        private static ScrollViewer? FindScroll(DependencyObject node)
        {
            int n = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is ScrollViewer sv) return sv;
                var hit = FindScroll(child);
                if (hit != null) return hit;
            }
            return null;
        }

        private int ColCount()
        {
            int n = 0;
            for (int i = 0; i < _visibleCols.Length; i++) if (_visibleCols[i]) n++;
            return n;
        }

        /// <summary>排序键先算一次再排，和 WinForms 的 SortRowIndices 同一套口径：数值优先、同键稳定。</summary>
        private void SortIndices(List<int> indices, int column, bool ascending)
        {
            var rows = _data!.Rows;
            int count = indices.Count;
            var keys = new SortKey[count];
            for (int i = 0; i < count; i++)
            {
                var cells = rows[indices[i]].Cells;
                string text = column < cells.Count ? cells[column] : "";
                keys[i] = new SortKey(text, i);
            }
            Array.Sort(keys, (x, y) =>
            {
                int cmp = x.IsNumber && y.IsNumber
                    ? x.Number.CompareTo(y.Number)
                    : string.Compare(x.Text, y.Text, StringComparison.OrdinalIgnoreCase);
                if (cmp == 0) return x.Order.CompareTo(y.Order);
                return ascending ? cmp : -cmp;
            });
            // 原位写回会覆盖还没取用的原始项，必须先留一份排序前的快照
            var src = indices.ToArray();
            for (int i = 0; i < count; i++) indices[i] = src[keys[i].Order];
        }

        private readonly struct SortKey
        {
            public SortKey(string text, int order)
            {
                Text = text;
                Order = order;
                IsNumber = double.TryParse(text,
                    NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out double n);
                Number = IsNumber ? n : 0;
            }
            public string Text { get; }
            public int Order { get; }
            public bool IsNumber { get; }
            public double Number { get; }
        }

        private void OnThemeChanged()
        {
            _themeRevision = Theme.Revision;
            // 画刷走 DynamicResource，这里只需要让列头重新取一次字号；染色画刷是按主题算的，得重做
            ApplyZebra();
            _badBrush = null;
            _matchBrush = null;
            _brushEdit = null;
            _brushChanged = null;
            _cellTextBrush = null;
            _cellSelectionTextBrush = null;
            BuildHeaderStrip();
            gridLeft.Items.Refresh();
            gridRight.Items.Refresh();
        }

        /// <summary>斑马纹按 Theme.P.ZebraOn 开关：关掉时 AlternationCount=0，AlternationIndex 恒为 0 不触发条纹。</summary>
        private void ApplyZebra()
        {
            int ac = Theme.P.ZebraOn ? 2 : 0;
            gridLeft.AlternationCount = ac;
            gridRight.AlternationCount = ac;
        }

        /// <summary>外部跳转用：把关键词填进内容过滤并立刻重建视图。</summary>
        public void SetContentFilter(string term)
        {
            txtFilter.Text = term;
            Rebuild();
        }

        private void OnFilterChanged(object sender, TextChangedEventArgs e)
        {
            _debounce.Stop();
            _debounce.Start();
        }

        /// <summary>顶部列头栏：行号列占位 + 冻结列 + 内容列，宽度与网格列一致；点击排序、右键冻结。</summary>
        private void BuildHeaderStrip()
        {
            if (frozenPane.ActualWidth > 0) hdrLeftHost.Width = frozenPane.ActualWidth - 6;
            double headerH = Theme.P.RowHeight + 4;
            double cellH = Math.Max(1, headerH - 1);
            headerStripHost.Height = headerH;
            hdrLeft.Children.Clear();
            hdrRight.Children.Clear();
            var corner = new Border
            {
                Width = LineColWidth,
                Height = cellH,
                BorderThickness = new Thickness(0, 0, 1, 1)
            };
            corner.SetResourceReference(Border.BackgroundProperty, "Tk.DataHeader");
            corner.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            hdrLeft.Children.Add(corner);
            int display = 0;
            for (int col = 0; col < _visibleCols.Length; col++)
            {
                if (!_visibleCols[col]) continue;
                var cell = BuildHeaderCell(col, display, cellH);
                if (display < _frozenCols) hdrLeft.Children.Add(cell);
                else hdrRight.Children.Add(cell);
                display++;
            }
            // 尾部占位：让列头 ScrollViewer 的最大横偏移与主表一致（主表extent含6px补偿、viewport扣了纵滚动条宽），
            // 否则拖到最右时列头比内容少滚一段 → 表头错位
            _hdrPad = new Border { Height = cellH, Width = 0 };
            _hdrPad.SetResourceReference(Border.BackgroundProperty, "Tk.DataHeader");
            hdrRight.Children.Add(_hdrPad);
        }

        private Border BuildHeaderCell(int col, int displayIndex, double height)
        {
            string text = HeaderName(col);
            if (_sortColumn == col) text += _sortAscending ? " ▲" : " ▼";
            var tb = new TextBlock
            {
                Text = text,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 4, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            var cell = new Border
            {
                Width = DataColWidth,
                Height = height,
                BorderThickness = new Thickness(0, 0, 1, 1),
                Child = tb,
                ToolTip = HeaderTooltip(col)
            };
            cell.SetResourceReference(Border.BackgroundProperty, "Tk.DataHeader");
            cell.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            cell.MouseLeftButtonUp += (_, e) => { e.Handled = true; SortByColumn(col); };
            var menu = new ContextMenu();
            cell.ContextMenuOpening += (_, _) =>
            {
                menu.Items.Clear();
                int desired = Math.Min(displayIndex + 1, Math.Max(0, ColCount() - 1));
                var freeze = new MenuItem { Header = $"冻结到此列（前 {desired} 列）", IsChecked = _frozenCols == desired };
                freeze.Click += (_, _) => SetFrozenColumnCount(desired);
                menu.Items.Add(freeze);
                var unfreeze = new MenuItem { Header = "取消冻结列", IsEnabled = _frozenCols > 0 };
                unfreeze.Click += (_, _) => SetFrozenColumnCount(0);
                menu.Items.Add(unfreeze);
            };
            cell.ContextMenu = menu;
            return cell;
        }

        private void SortByColumn(int col)
        {
            if (_editOrigRow >= 0) ExitRowEditMode(commit: true);
            if (_sortColumn == col) _sortAscending = !_sortAscending;
            else { _sortColumn = col; _sortAscending = true; }
            UpdateSortGlyphs();
            Rebuild();
        }

        private void OnHeaderClick(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is not GridViewColumnHeader header || header.Column == null) return;
            if (header.Tag is not int col) return;

            // 排序前先提交/退出当前行编辑，避免 _editOrigRow 指向被排序打乱的行
            if (_editOrigRow >= 0) ExitRowEditMode(commit: true);

            if (_sortColumn == col) _sortAscending = !_sortAscending;
            else { _sortColumn = col; _sortAscending = true; }
            UpdateSortGlyphs();
            Rebuild();
        }

        private void UpdateSortGlyphs()
        {
            foreach (var c in viewLeft.Columns) PaintGlyph(c);
            foreach (var c in viewRight.Columns) PaintGlyph(c);
        }

        private void PaintGlyph(GridViewColumn c)
        {
            if (c.Header is not GridViewColumnHeader h || h.Tag is not int col) return;
            string name = h.Content as string ?? "";
            if (name.EndsWith(" ▲", StringComparison.Ordinal) || name.EndsWith(" ▼", StringComparison.Ordinal))
                name = name.Substring(0, name.Length - 2);
            h.Content = _sortColumn == col ? name + (_sortAscending ? " ▲" : " ▼") : name;
        }

        private void OnColumnMenu(object sender, RoutedEventArgs e)
        {
            if (_columnManagementDisabled) return;
            if (_dt == null || _data == null) return;
            EnsureFileEntriesLoaded();
            var dlg = new ColumnManagerDialog(_dt, (bool[])_visibleCols.Clone(), _frozenRows, 0,
                _rootDir, _filePath, RelativePath, _headerRowIndex, _mappingRowIndex, _columnLinks, _fileEntries)
            { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() == true)
            {
                _visibleCols = dlg.GetCheckedStates();
                if (_visibleCols.Length > 0) _visibleCols[0] = true;
                _columnLinks = dlg.GetColumnLinks();
                // 保存前对模板引用的列清理冗余数据（仅保留 TemplateUid，由运行时实时加载；口径同 WinForms）
                foreach (var link in _columnLinks)
                {
                    if (!string.IsNullOrEmpty(link.TemplateUid))
                    {
                        link.ValueExtractionEnabled = false;
                        link.ExtractSteps = new();
                        link.DisplayColumnHeaders = "";
                        link.FieldLinks = new();
                    }
                }
                CsvSettings.SetColumnLinksByDirectory(_rootDir, _columnLinks);
                foreach (var link in _columnLinks) link.RefreshFromTemplate();
                _linkPlan = ColumnLinkChecker.BuildPlan(_columnLinks, _linkRel, Path.GetFileName(_filePath), _visibleCols.Length);
                RefreshLinkLookups();
                CsvSettings.SetColumnVisibility(_rootDir, RelativePath, _visibleCols);
                CsvSettings.Save();
                BuildColumns(_visibleCols.Length);
                UpdateSortGlyphs();
                UpdateColumnManagerLabel();
                Rebuild();
            }
        }

        /// <summary>关联对话框用的文件清单：递归扫根目录，备注优先显示（口径同 WinForms EnsureFileEntriesLoaded）。</summary>
        private void EnsureFileEntriesLoaded()
        {
            if (_fileEntries.Count > 0) return;
            if (string.IsNullOrEmpty(_rootDir) || !Directory.Exists(_rootDir)) return;
            _fileRemarks = CsvSettings.GetFileRemarksByDirectory(_rootDir);
            _fileEntries.Clear();
            try
            {
                var showHidden = CsvSettings.ShowHiddenFiles;
                foreach (var ext in new[] { "*.csv", "*.xls", "*.xlsx" })
                {
                    foreach (var f in Directory.GetFiles(_rootDir, ext, SearchOption.AllDirectories))
                    {
                        if (!showHidden)
                        {
                            try { if ((File.GetAttributes(f) & FileAttributes.Hidden) == FileAttributes.Hidden) continue; } catch { }
                        }
                        var rel = f.StartsWith(_rootDir, StringComparison.OrdinalIgnoreCase)
                            ? f.Substring(_rootDir.Length).TrimStart(Path.DirectorySeparatorChar) : Path.GetFileName(f);
                        var display = _fileRemarks.TryGetValue(rel, out var remark) && !string.IsNullOrEmpty(remark)
                            ? remark + " (" + Path.GetFileName(f) + ")" : rel;
                        _fileEntries.Add((display, f));
                    }
                }
            }
            catch { }
        }

        /// <summary>双击内容单元格：锁定/只读态不动作（弹窗编辑走右键「弹窗编辑」），否则进入整行编辑（口径同 WinForms）。</summary>
        private void OnCellActivate(object sender, MouseButtonEventArgs e)
        {
            if (!TryHitCell(e.OriginalSource, out var row, out int col)) return;
            if (_isEmbeddedMode || _isEditLocked) return;
            EnterRowEditMode(row.Orig, col);
        }

        /// <summary>点击单元格 → 状态栏显示「行号 Lx–Ly  列 A(0)」（口径同 WinForms 的 _lblCellPos）。</summary>
        private void OnCellMouseDown(object sender, MouseButtonEventArgs e)
        {
            HideTip();
            if (e.OriginalSource is not DependencyObject src) return;
            if (!TryHitCell(src, out var row, out int col)) return;
            if (col == -2)
            {
                ExternalGutterClick?.Invoke(row.DisplayIndex);
                return;
            }
            if (col < 0) return;
            ExternalCellClick?.Invoke(row.DisplayIndex, col);
            string colName = col < 26 ? ((char)('A' + col)).ToString() : $"Col{col}";
            var lr = row.Data.DisplayLineNumber;
            string range = lr == null ? "—"
                : row.Data.PhysicalEndLine > lr.Value ? $"L{lr}–L{row.Data.PhysicalEndLine}" : $"L{lr}";
            txtStatus.ClearValue(TextBlock.ForegroundProperty);
            txtStatus.Text = $"行号 {range}  列 {colName}({col})";
        }

        /// <summary>冻结行带双击：始终打开弹窗编辑（口径同 WinForms OnFrozenCellDoubleClick）。</summary>
        private void OnBandDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject src) return;
            RowVm? row = null;
            int col = -1;
            for (var d = src; d != null; d = VisualTreeHelper.GetParent(d))
            {
                if (d is FrameworkElement fe && fe.DataContext is RowVm r)
                {
                    if (fe.Tag is int c) { row = r; col = c; break; }
                    row ??= r;
                }
            }
            if (row != null && col >= 0) OpenPopupEdit(row, col);
        }

        /// <summary>从命中元素（编辑框或只读文本）回溯出所在行与原始列号。</summary>
        private static bool TryHitCell(object? source, out RowVm row, out int col)
        {
            row = null!;
            col = -1;
            var fe = source as FrameworkElement;
            while (fe != null)
            {
                if (fe.DataContext is RowVm r && fe.Tag is int c) { row = r; col = c; return true; }
                if (fe.DataContext is RowVm r2 && fe is TextBlock || fe is TextBox)
                {
                    // 模板根 Grid 的 DataContext 是行，但 Tag 在子元素上，分开取
                }
                fe = VisualTreeHelper.GetParent(fe) as FrameworkElement;
            }
            // 兜底：只按 DataContext 找行，列从命中的带 Tag 的子元素再取一次
            var src = source as DependencyObject;
            RowVm? foundRow = null;
            while (src != null)
            {
                if (src is FrameworkElement f && f.DataContext is RowVm rv) { foundRow = rv; break; }
                src = VisualTreeHelper.GetParent(src);
            }
            if (foundRow == null) return false;
            int foundCol = -1;
            src = source as DependencyObject;
            while (src != null)
            {
                if (src is FrameworkElement f2 && f2.Tag is int cv) { foundCol = cv; break; }
                src = VisualTreeHelper.GetParent(src);
            }
            row = foundRow; col = foundCol;
            return true;
        }

        // ==================== 行编辑态机（C6.1–C6.9） ====================

        /// <summary>是否允许就地编辑：非嵌入、未锁定、行号合法、且不是冻结行。</summary>
        private bool CanEditRow(int origRow)
            => !_isEmbeddedMode && !_isEditLocked && origRow >= 0 && origRow < _all.Length && origRow >= _frozenRows;

        /// <summary>进入整行编辑（C6.3）：先提交上一个编辑行，快照原值，激活本行的编辑框并聚焦目标列。</summary>
        private void EnterRowEditMode(int origRow, int col)
        {
            if (_isEmbeddedMode || _isEditLocked) return;
            if (origRow < 0 || origRow >= _all.Length) return;
            if (origRow < _frozenRows) return;
            if (_editOrigRow == origRow) return;
            if (_editOrigRow >= 0) ExitRowEditMode(commit: true);

            var vm = _all[origRow];
            _editSnapshot = new List<string>(vm.Data.Cells);
            vm.ChangedCols = null;
            vm.EditRow = true;
            _editOrigRow = origRow;
            _editCol = col >= 0 ? col : 0;
            RefreshCellTemplateMode();
            FocusEditCell(vm, _editCol);
            SetEditHint();
        }

        private void ExitRowEditMode(bool commit)
        {
            if (_editOrigRow < 0) { HideTip(); return; }
            if (_inlineEditBox != null)
            {
                _inlineEditBox.Visibility = Visibility.Collapsed;
                _inlineEditBox.Tag = -1;
            }
            var origRow = _editOrigRow;
            var vm = origRow >= 0 && origRow < _all.Length ? _all[origRow] : null;
            var snapshot = _editSnapshot;
            var isNew = vm?.IsNewRow ?? false;
            HideTip();
            if (vm != null) { vm.EditRow = false; _changedCells(vm, snapshot); }
            _editOrigRow = -1;
            _editSnapshot = null;
            _editCol = -1;
            if (commit && vm != null) CommitRow(vm, origRow, snapshot, isNew);
            else if (!commit && vm != null)
            {
                RollbackRow(vm, origRow, snapshot, isNew);
                vm.NotifyCellsChanged();
            }
            RefreshCellTemplateMode();
            SetEditHint();
        }

        /// <summary>编辑框实时算改过列（红底），提交前也调一次确保最终值入账。</summary>
        private void _changedCells(RowVm vm, List<string>? snapshot)
        {
            if (snapshot == null) { vm.ChangedCols = null; return; }
            HashSet<int>? changed = null;
            var cells = vm.Data.Cells;
            for (int c = 0; c < cells.Count && c < snapshot.Count; c++)
                if (cells[c] != snapshot[c]) (changed ??= new HashSet<int>()).Add(c);
            vm.ChangedCols = changed;
            vm.Unsaved = false; // 编辑期间的黄/红即时反映，提交后再按未保存态重算
        }

        /// <summary>提交（C6.8）：diff 快照→写回 _dt→有改动或新增即落盘，失败转未保存态。</summary>
        private void CommitRow(RowVm vm, int origRow, List<string>? snapshot, bool wasNew)
        {
            bool changed = snapshot == null || vm.ChangedCols is { Count: > 0 };
            // 外部（冲突合并）视图：通知宿主被改的单元格（对齐 WinForms OnMergedCellEndEdit）
            if (changed && snapshot != null && ExternalCellEdited != null)
            {
                var ecells = vm.Data.Cells;
                for (int ec = 0; ec < ecells.Count && ec < snapshot.Count; ec++)
                    if (ecells[ec] != snapshot[ec]) ExternalCellEdited(origRow, ec);
            }
            // 写回 DataTable（保存源真相）。列数以 _dt 为准，越界列丢弃（与 WinForms 整表重序列化一致）
            if (_dt != null && origRow < _dt.Rows.Count)
            {
                var cells = vm.Data.Cells;
                for (int c = 0; c < _dt.Columns.Count; c++)
                    _dt.Rows[origRow][c] = c < cells.Count ? cells[c] : "";
            }
            else if (wasNew && _dt != null)
            {
                // 新行：CommitRow 前 _dt 已同步插过；此处仅确保行数一致
            }

            if (!changed && !wasNew) { vm.ChangedCols = null; return; }
            vm.ChangedCols = null;
            vm.NotifyCellsChanged();
            bool canPatchInView = !wasNew && origRow >= _frozenRows && _sortColumn < 0
                && txtFilter.Text.Trim().Length == 0 && txtAdv.Text.Trim().Length == 0;
            bool saved = canPatchInView ? SaveCurrentFileInPlace() : SaveCurrentFile();
            if (saved) { _unsavedRows.Remove(origRow); }
            else { _unsavedRows.Add(origRow); vm.Unsaved = true; ShowDirtyIndicator(); }
            RefreshCellTemplateMode();
        }

        /// <summary>取消（C6.9）：新增行删掉，否则用快照逐格回滚（防残留值在后续保存写盘）。</summary>
        private void RollbackRow(RowVm vm, int origRow, List<string>? snapshot, bool wasNew)
        {
            if (wasNew && origRow >= 0)
            {
                if (origRow < _data!.Rows.Count) _data.Rows.RemoveAt(origRow);
                if (_dt != null && origRow < _dt.Rows.Count) _dt.Rows.RemoveAt(origRow);
                ReloadFromModel();
                return;
            }
            if (snapshot != null)
            {
                var cells = vm.Data.Cells;
                for (int c = 0; c < cells.Count && c < snapshot.Count; c++) cells[c] = snapshot[c];
                vm.ChangedCols = null;
            }
        }

        // ==================== 保存链（C6.13–C6.19） ====================

        private char Delimiter => _data?.Delimiter ?? _delimiter;

        /// <summary>统一落盘：交给共享层 _cache.SaveFile（内部按 CSV/Excel 分派，含占用重试）。</summary>
        private bool SaveCurrentFile()
        {
            if (_dt == null) return false;
            bool saved;
            try
            {
                saved = _cache.SaveFile(_filePath, _dt, Delimiter);
            }
            catch (Exception ex)
            {
                ShowSaveFailure(ex);
                return false;
            }
            if (saved)
            {
                _pendingStructuralSave = false;
                _hasUnsavedChanges = false;
                _unsavedRows.Clear();
                HideDirtyIndicator();
                ReloadFromModel();
                _cache.NotifyFileSaved(_filePath);
            }
            else
            {
                // CSV 写盘失败时 _cache 内部吞异常返回 false，此处按占用提示走重试（对齐 C6.15）
                _pendingStructuralSave = true;
                MarkDirtyAndStartSaveTimer();
            }
            return saved;
        }

        /// <summary>单格/单行补丁保存：磁盘已代表当前内存模型，只需失效缓存并通知其他页签，不重新解析、不重建表格。</summary>
        private bool SaveCurrentFileInPlace()
        {
            if (_dt == null) return false;
            bool saved;
            try
            {
                saved = FileDataCache.SaveFileDirect(_filePath, _dt, Delimiter);
            }
            catch (Exception ex)
            {
                ShowSaveFailure(ex);
                return false;
            }
            if (!saved)
            {
                MarkDirtyAndStartSaveTimer();
                return false;
            }

            _pendingStructuralSave = false;
            _hasUnsavedChanges = false;
            foreach (int orig in _unsavedRows)
                if (orig >= 0 && orig < _all.Length) _all[orig].Unsaved = false;
            _unsavedRows.Clear();
            _retrySave?.Stop();
            _dirtyBrush = null;
            CheckUniqueColumnDuplicates(false);
            RefreshSavedStatus();
            _cache.InvalidateFile(_filePath);
            _cache.NotifyFileSaved(_filePath);
            return true;
        }

        private void RefreshSavedStatus()
        {
            int visCols = 0;
            for (int i = 0; i < _visibleCols.Length; i++) if (_visibleCols[i]) visCols++;
            txtStatus.ClearValue(TextBlock.ForegroundProperty);
            txtStatus.Text = _isEmbeddedMode && _embeddedInfoText != null
                ? _embeddedInfoText
                : $"显示 {visCols} 列, {_order.Length} 行";
            if (_duplicateWarningText != null)
            {
                txtStatus.Text = _duplicateWarningText;
                txtStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
            }
        }

        private void ShowSaveFailure(Exception ex)
        {
            Alert.Show(Window.GetWindow(this), FileDataCache.DescribeWriteFailure(ex, _filePath,
                "请关闭占用该文件的程序后重试，或另存到其他位置（修改仍在内存中，会自动重试）。"), "保存失败");
            MarkDirtyAndStartSaveTimer();
        }

        /// <summary>保存后从缓存重新解析，行号/行数按磁盘重算（同 WinForms RefreshGridLayout 语义）。</summary>
        private void ReloadFromModel()
        {
            try
            {
                var (dt, data) = _cache.LoadFile(_filePath);
                _dt = dt;
                _data = data;
                var rows = data.Rows;
                _all = new RowVm[rows.Count];
                for (int i = 0; i < rows.Count; i++) _all[i] = new RowVm { Data = rows[i], Index = i, Orig = rows[i].OriginalRowIndex };
                int cols = Math.Max(data.ColumnNames.Count, MaxCellWidth(rows));
                if (_visibleCols.Length != cols)
                {
                    var nv = new bool[cols];
                    for (int i = 0; i < cols; i++) nv[i] = i < _visibleCols.Length ? _visibleCols[i] : true;
                    if (cols > 0) nv[0] = true;
                    _visibleCols = nv;
                    BuildColumns(cols);
                }
                for (int i = 0; i < _all.Length; i++) _all[i].IsBand = i < _frozenRows;
                BuildFrozenRows();
                ApplyMarks();
                Rebuild();
            }
            catch (Exception ex)
            {
                Toast.ShowToast("重载失败: " + Toast.Shorten(ex.Message), ToastKind.Error);
            }
        }

        private void MarkDirtyAndStartSaveTimer()
        {
            _hasUnsavedChanges = true;
            _retrySave?.Stop();
            _retrySave?.Start();
            ShowDirtyIndicator();
        }

        private void TryFlushToDisk()
        {
            if (!_hasUnsavedChanges || _dt == null) return;
            if (_pendingStructuralSave)
            {
                SaveCurrentFile();
                if (!_hasUnsavedChanges) return;
            }
            else if (SaveCurrentFileInPlace()) return;
            _retrySave?.Start();
        }

        private void ShowDirtyIndicator()
        {
            foreach (int orig in _unsavedRows)
                if (orig >= 0 && orig < _all.Length) _all[orig].Unsaved = true;
            txtStatus.Text = $"⚠ 文件被占用，{_unsavedRows.Count} 行修改未保存（等待重试...）";
            txtStatus.Foreground = DirtyBrush();
        }

        private Brush? _dirtyBrush;
        private Brush DirtyBrush()
        {
            if (_dirtyBrush == null)
            {
                var c = Theme.ReadableOnSurfaces(Theme.Signal(Color.FromRgb(200, 130, 30)));
                _dirtyBrush = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
                _dirtyBrush.Freeze();
            }
            return _dirtyBrush;
        }

        private void HideDirtyIndicator()
        {
            _dirtyBrush = null;
            txtStatus.ClearValue(TextBlock.ForegroundProperty);
            Rebuild();
        }

        /// <summary>关页签前强制落盘（C6.19）：仍脏则弹确认让用户决定丢弃。</summary>
        public bool ForceFlushBeforeClose()
        {
            _retrySave?.Stop();
            if (!_hasUnsavedChanges) return true;
            TryFlushToDisk();
            if (!_hasUnsavedChanges) return true;
            return Alert.ShowConfirm(Window.GetWindow(this),
                $"文件被占用无法保存，{_unsavedRows.Count} 行修改仅保留在内存中。\n关闭后修改将丢失，是否继续？",
                "保存失败") == MessageBoxResult.Yes;
        }

        // ==================== 编辑框事件（C6.5–C6.7） ====================

        private void FocusEditCell(RowVm vm, int col)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_inlineEditBox == null || _editOrigRow < 0 || _editOrigRow >= _all.Length) return;
                if (!ReferenceEquals(_all[_editOrigRow], vm)) return;
                if (!PositionInlineEditor(vm, col)) return;
                _inlineEditBox.Tag = col;
                _inlineEditBox.Focus();
                _inlineEditBox.SelectAll();
            }), System.Windows.Threading.DispatcherPriority.Input);
        }

        private TextBlock? FindCellTextByTag(DependencyObject node, int col)
        {
            if (node is TextBlock tb && tb.Tag is int c && c == col) return tb;
            int n = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < n; i++)
            {
                var hit = FindCellTextByTag(VisualTreeHelper.GetChild(node, i), col);
                if (hit != null) return hit;
            }
            return null;
        }

        /// <summary>把唯一的行内编辑框覆盖到目标单元格上；行被滚出视口时隐藏。</summary>
        private bool PositionInlineEditor(RowVm vm, int col)
        {
            var box = _inlineEditBox;
            if (box == null) return false;
            ListViewItem? container = null;
            foreach (var list in new[] { gridRight, gridLeft })
            {
                var c = list.ItemContainerGenerator.ContainerFromItem(vm) as ListViewItem;
                if (c != null && c.IsVisible) { container = c; break; }
            }
            var text = container == null ? null : FindCellTextByTag(container, col);
            var cellRoot = text == null ? null : VisualTreeHelper.GetParent(text) as FrameworkElement;
            if (cellRoot == null || cellRoot.ActualWidth <= 0)
            {
                box.Visibility = Visibility.Collapsed;
                return false;
            }
            var pt = cellRoot.TranslatePoint(new Point(0, 0), editLayer);
            box.Width = cellRoot.ActualWidth;
            box.Height = cellRoot.ActualHeight;
            Canvas.SetLeft(box, pt.X);
            Canvas.SetTop(box, pt.Y);

            _syncingInlineEditor = true;
            try
            {
                var cells = vm.Data.Cells;
                box.Text = col < cells.Count ? cells[col] ?? "" : "";
            }
            finally { _syncingInlineEditor = false; }
            box.Visibility = Visibility.Visible;
            return true;
        }

        private int NextVisibleCol(int cur, bool back)
        {
            if (back)
            {
                for (int c = cur - 1; c >= 0; c--) if (c < _visibleCols.Length && _visibleCols[c]) return c;
            }
            else
            {
                for (int c = cur + 1; c < _visibleCols.Length; c++) if (_visibleCols[c]) return c;
            }
            return -1;
        }

        private void OnEditCellLostFocus(object sender, RoutedEventArgs e)
        {
            if (_committing || _editOrigRow < 0) return;
            if (sender is TextBox tb && tb.Tag is int col && _editOrigRow >= 0 && _editOrigRow < _all.Length)
            {
                var vm = _all[_editOrigRow];
                _changedCells(vm, _editSnapshot);
            }
        }

        private void OnEditCellKeyDown(object sender, KeyEventArgs e)
        {
            if (_editOrigRow < 0) return;
            var vm = _all[_editOrigRow];
            switch (e.Key)
            {
                case Key.Escape:
                    _committing = true;
                    ExitRowEditMode(commit: false);
                    _committing = false;
                    e.Handled = true;
                    break;
                case Key.Enter:
                    // C6.7：Enter 提交整行（无 Ctrl）
                    if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) break;
                    _committing = true;
                    ExitRowEditMode(commit: true);
                    _committing = false;
                    e.Handled = true;
                    break;
                case Key.Tab:
                    // C6.7：行内 Tab 跳到下一可见列的编辑框并重新聚焦（Shift+Tab 反向）
                    if (sender is TextBox t)
                    {
                        _changedCells(vm, _editSnapshot);
                        if (t.Tag is int curCol)
                        {
                            int next = NextVisibleCol(curCol, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                            if (next >= 0)
                            {
                                e.Handled = true;
                                _editCol = next;
                                FocusEditCell(vm, next);
                            }
                        }
                    }
                    break;
                case Key.Delete:
                case Key.D when (Keyboard.Modifiers & ModifierKeys.Control) != 0:
                    e.Handled = true; // C6.7：编辑态吞掉，不触发删/复制整行
                    break;
            }
        }

        /// <summary>顶层按键：非编辑态 F2 进编辑；Ctrl+D 复制行、Delete 删行（C11.1）。</summary>
        private void OnTablePreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_isEmbeddedMode || MinimalUI) return;
            if (_editOrigRow >= 0) return; // 编辑态按键交给编辑框
            var (row, col) = CurrentFocusedCell();
            if (row == null) return;
            if (e.Key == Key.F2) { EnterRowEditMode(row.Orig, col); e.Handled = true; }
            else if (e.Key == Key.D && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            { DuplicateRowAt(row.Orig); e.Handled = true; }
            else if (e.Key == Key.Delete && (Keyboard.Modifiers & ModifierKeys.Control) == 0)
            { DeleteRowAt(row.Orig); e.Handled = true; }
        }

        private (RowVm? row, int col) CurrentFocusedCell()
        {
            var list = gridRight.IsKeyboardFocusWithin ? gridRight : gridLeft;
            var focused = Keyboard.FocusedElement as DependencyObject;
            var item = focused != null
                ? ItemsControl.ContainerFromElement(list, focused) as ListViewItem
                : null;
            var vm = list.SelectedItem as RowVm ?? item?.DataContext as RowVm;
            return (vm, vm != null ? 0 : -1);
        }

        private void SetEditHint()
        {
            // 无独立提示控件，借用状态栏尾注；不覆盖过滤/脏提示
        }

        // ==================== 行操作（C6.10–C6.12） ====================

        /// <summary>插入空行规则的单一入口（C6.10）：embedded→拦截、排序→确认取消、然后按位置插。</summary>
        private void InsertRowAt(int idx)
        {
            if (_isEmbeddedMode) { Alert.Show(Window.GetWindow(this), "当前状态不支持插入行", "提示"); return; }
            if (_editOrigRow >= 0) ExitRowEditMode(commit: true);
            if (!CancelSortForRowOp("插入行")) return;

            int pos = IdxToPosition(idx);
            int colCount = _visibleCols.Length;
            var tr = new TableRow { Cells = new List<string>(new string[colCount]), OriginalRowIndex = pos };
            _data!.Rows.Insert(pos, tr);
            if (_dt != null)
            {
                var dr = _dt.NewRow();
                for (int c = 0; c < _dt.Columns.Count; c++) dr[c] = "";
                _dt.Rows.InsertAt(dr, Math.Min(pos, _dt.Rows.Count));
            }
            RebuildAllFromModel();
            ClearMarks();
            _all[pos].IsNewRow = true;
            EnterRowEditMode(pos, 0);
        }

        /// <summary>WinForms 的 idx 语义换算：0≤idx<Count-1→idx+1、idx<0→0、否则末尾。</summary>
        private int IdxToPosition(int idx)
        {
            int count = _data!.Rows.Count;
            if (idx < 0) return 0;
            if (idx < count - 1) return idx + 1;
            return count;
        }

        /// <summary>复制当前行（C6.11）：整行拷到下一位，进编辑但复制行不算新增（Esc 不删）。</summary>
        private void DuplicateRowAt(int origIdx)
        {
            if (_isEmbeddedMode) { Alert.Show(Window.GetWindow(this), "当前状态不支持复制行", "提示"); return; }
            if (origIdx < 0 || origIdx >= _data!.Rows.Count) return;
            if (!CancelSortForRowOp("复制行")) return;

            var src = _data.Rows[origIdx];
            var copy = new TableRow
            {
                Cells = new List<string>(src.Cells),
                OriginalRowIndex = origIdx + 1,
                PhysicalStartLine = -1,
                PhysicalEndLine = -1
            };
            _data.Rows.Insert(origIdx + 1, copy);
            if (_dt != null && origIdx + 1 <= _dt.Rows.Count)
            {
                var dr = _dt.NewRow();
                for (int c = 0; c < _dt.Columns.Count; c++)
                    dr[c] = c < src.Cells.Count ? src.Cells[c] : "";
                _dt.Rows.InsertAt(dr, Math.Min(origIdx + 1, _dt.Rows.Count));
            }
            RebuildAllFromModel();
            ClearMarks();
            EnterRowEditMode(origIdx + 1, 0);
            bool saved = SaveCurrentFile();
            if (!saved) { _unsavedRows.Add(origIdx + 1); if (origIdx + 1 < _all.Length) _all[origIdx + 1].Unsaved = true; }
            RefreshCellTemplateMode();
        }

        /// <summary>删除当前行（C6.12）：编辑中/冻结行拦截，确认后立即落盘。</summary>
        private void DeleteRowAt(int origIdx)
        {
            if (_isEmbeddedMode) { Alert.Show(Window.GetWindow(this), "当前状态不支持删除行", "提示"); return; }
            if (origIdx < 0 || origIdx >= _data!.Rows.Count) return;
            if (_editOrigRow == origIdx)
            { Alert.Show(Window.GetWindow(this), "请先完成或取消当前行的编辑再删除。", "提示"); return; }
            if (origIdx < _frozenRows)
            { Alert.Show(Window.GetWindow(this), "冻结行不允许删除。请先调整冻结行设置。", "提示"); return; }
            if (Alert.ShowConfirm(Window.GetWindow(this), $"确认删除第 {origIdx + 1} 行？此操作不可撤销。", "确认删除")
                != MessageBoxResult.Yes) return;

            // C4.4：删除前静默取消排序，不弹窗
            _sortColumn = -1;
            _sortAscending = true;
            UpdateSortGlyphs();

            _data.Rows.RemoveAt(origIdx);
            if (_dt != null && origIdx < _dt.Rows.Count) _dt.Rows.RemoveAt(origIdx);
            _markedLines.Remove(origIdx + 1);
            RebuildAllFromModel();
            ClearMarks();
            SaveCurrentFile();
            RefreshCellTemplateMode();
        }

        /// <summary>行操作前的排序取消确认（C4.4/C12.6）。</summary>
        private bool CancelSortForRowOp(string op)
        {
            if (_sortColumn < 0) return true;
            var r = Alert.ShowConfirm(Window.GetWindow(this),
                $"当前处于排序状态，{op}前需要先取消排序。是否继续？", "提示");
            if (r != MessageBoxResult.Yes) return false;
            _sortColumn = -1;
            _sortAscending = true;
            UpdateSortGlyphs();
            return true;
        }

        /// <summary>内存模型（_data/_dt）变更后重建视图行数组，标记按源行号保留。</summary>
        private void RebuildAllFromModel()
        {
            var rows = _data!.Rows;
            // 旧标记以物理行号记账，行位移后无法可靠映射，沿用 WinForms「行数变化后清标记」口径
            _markedLines.Clear();
            _all = new RowVm[rows.Count];
            for (int i = 0; i < rows.Count; i++) _all[i] = new RowVm { Data = rows[i], Index = i, Orig = i };
            if (_visibleCols.Length != rows.Count && rows.Count > 0) { /* 列数不变，行数变化不影响 _visibleCols */ }
            for (int i = 0; i < _all.Length; i++) _all[i].IsBand = i < _frozenRows;
            BuildFrozenRows();
            Rebuild();
            UpdateMarkLabel();
        }

        // ==================== 弹窗编辑（C6.22–C6.23） ====================

        /// <summary>
        /// 打开单元格弹窗。锁定/嵌入/非 xlsx 走只读并给对应文案（C6.22），可编辑则保存即写 _dt 并落盘（C6.23）。
        /// </summary>
        private void OpenPopupEdit(RowVm row, int col)
        {
            if (row == null || col < 0) return;
            var cells = row.Data.Cells;
            string current = col < cells.Count ? cells[col] : "";
            string colName = "";
            if (_headerRowIndex >= 0 && _headerRowIndex < _all.Length)
            {
                var hc = _all[_headerRowIndex].Data.Cells;
                if (col < hc.Count) colName = hc[col] ?? "";
            }
            int origRow = row.Orig;
            bool readOnly = false;
            string roMsg = "";
            Func<string, bool>? onSave = null;
            if (_fileType == TableFileType.Csv)
            {
                if (_isEmbeddedMode) { readOnly = true; roMsg = "当前状态不支持修改"; }
                else onSave = v => ApplyPopupEdit(origRow, col, v);
            }
            else
            {
                var ext = Path.GetExtension(_filePath).ToLowerInvariant();
                if (ext == ".xlsx")
                {
                    if (_isEditLocked) { readOnly = true; roMsg = "当前模式不允许编辑（文件已锁定）"; }
                    else onSave = v => ApplyPopupEdit(origRow, col, v);
                }
                else { readOnly = true; roMsg = "不支持此文件类型的修改"; }
            }
            var dlg = new CellEditDialog(current, origRow, col, _filePath, colName, onSave, readOnly, roMsg)
            { Owner = Window.GetWindow(this) };
            dlg.Show();
        }

        private bool ApplyPopupEdit(int origRow, int col, string value)
        {
            if (_dt == null || _data == null || origRow < 0 || col < 0) return false;
            if (origRow >= _dt.Rows.Count || col >= _dt.Columns.Count) return false;
            if (origRow >= _data.Rows.Count || origRow >= _all.Length) return false;
            if (_all[origRow].IsNewRow)
            {
                _dt.Rows[origRow][col] = value;
                var newCells = _data.Rows[origRow].Cells;
                while (newCells.Count <= col) newCells.Add("");
                newCells[col] = value;
                return SaveCurrentFile();
            }

            _dt.Rows[origRow][col] = value;
            var cells = _data.Rows[origRow].Cells;
            while (cells.Count <= col) cells.Add("");
            cells[col] = value;
            _all[origRow].NotifyCellsChanged();

            bool saved = SaveCurrentFileInPlace();
            if (saved) _unsavedRows.Remove(origRow);
            else
            {
                _unsavedRows.Add(origRow);
                _all[origRow].Unsaved = true;
                ShowDirtyIndicator();
            }
            RefreshCellTemplateMode();
            return saved;
        }

        private Button MakeDialogButton(string text, string styleKey, Action? act)
        {
            var b = new Button
            {
                Content = text,
                MinWidth = 84,
                Margin = new Thickness(8, 0, 0, 0),
                Style = (Style)FindResource(styleKey)
            };
            if (act != null) b.Click += (_, _) => act();
            return b;
        }

        // ==================== 锁定切换（C6.21） ====================

        private void OnToggleLock(object sender, RoutedEventArgs e)
        {
            if (_isEditLocked)
            {
                if (_editOrigRow >= 0) ExitRowEditMode(commit: true);
                var r = Alert.ShowConfirm(Window.GetWindow(this),
                    "Excel文件如果包含公式、宏定义等，编辑后保存可能导致这些内容丢失。\n确认要解锁编辑吗？",
                    "解锁编辑确认");
                if (r != MessageBoxResult.Yes) return;
                _isEditLocked = false;
            }
            else _isEditLocked = true;
            UpdateLockLabel();
        }

        private void UpdateLockLabel()
        {
            btnLock.Content = _isEditLocked ? "已锁定" : "可编辑";
            btnLock.ClearValue(Control.ForegroundProperty);
            if (!_isEditLocked) btnLock.SetResourceReference(Control.ForegroundProperty, "Tk.Mark");
        }

        /// <summary>Ctrl+C 复制选中行（制表符分隔，粘回表格软件即用）。</summary>
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Key == Key.G && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                JumpByDialog();
                e.Handled = true;
                return;
            }
            if (e.Key != Key.C || (Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            var list = gridRight.IsKeyboardFocusWithin ? gridRight : gridLeft;
            if (_markedVms.Count == 0 && list.SelectedItems.Count == 0) return;
            var sb = new StringBuilder();
            // 有标记就按标记复制：标记是跨过滤/排序攒下来的行，比当下选中更贴近用户意图
            if (_markedVms.Count > 0)
                foreach (var row in _markedVms) sb.AppendLine(string.Join("\t", row.Data.Cells));
            else
                foreach (var obj in list.SelectedItems)
                {
                    if (obj is not RowVm row) continue;
                    sb.AppendLine(string.Join("\t", row.Data.Cells));
                }
            try { Clipboard.SetText(sb.ToString()); } catch { }
            e.Handled = true;
        }

        /// <summary>右键菜单按当前右键目标现建，菜单项口径对齐 WinForms 的单元格右键。</summary>
        private ContextMenu BuildContextMenu() => new();

        private void OnRowContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (sender is ListView list && list.ContextMenu is { } menu) PopulateRowMenu(menu, list, Mouse.GetPosition(list));
        }

        private void PopulateRowMenu(ContextMenu menu, ListView list, Point at)
        {
            HideTip();
            menu.Items.Clear();
            var cell = CellUnder(list, at);
            var row = cell?.DataContext as RowVm;
            int col = cell?.Tag is int i ? i : -1;
            string cellText = cell?.Text ?? "";
            bool editing = _editOrigRow >= 0;

            // 行号列（哨兵 -2）走独立菜单，口径同 WinForms ShowRowNumberMenu
            if (col == -2) { PopulateGutterMenu(menu, row); return; }

            // 宿主接管内容格右键（冲突解决模式），口径同 WinForms OnExternalCellMouseDown
            if (row != null && col >= 0 && ExternalCellContextMenu != null)
            {
                ExternalCellContextMenu(menu, row.DisplayIndex, col, cellText);
                return;
            }

            // 顺序严格对齐 WinForms 单元格右键：复制 / 编辑行|退出行编辑 / 弹窗编辑 / ─ / 查看关联表 / 编辑关联表 / ─ / 固定Tips / ─ / 插入×2 / 复制当前行 / 删除当前行 / 清除标记 / ─ / 冻结
            if (!string.IsNullOrEmpty(cellText))
                AddItem(menu, "复制", () => { try { Clipboard.SetText(cellText); } catch { } });

            if (row != null && col >= 0)
            {
                int orig = row.Orig;
                AddItem(menu, "编辑", () => EnterRowEditMode(orig, col), enabled: !_isEmbeddedMode && !_isEditLocked);
                if (editing) AddItem(menu, "退出行编辑", () => ExitRowEditMode(commit: true));
                else AddItem(menu, "编辑行", () => EnterRowEditMode(orig, col), enabled: !_isEmbeddedMode && !_isEditLocked);
                AddItem(menu, "弹窗编辑", () => OpenPopupEdit(row, col), enabled: !_isEmbeddedMode);
            }

            var link = col < 0 ? null : _columnLinks.FirstOrDefault(l =>
                LinkSourceMatcher.Matches(l.SourceFile, _linkRel, Path.GetFileName(_filePath)) &&
                l.SourceColumnIndex == col);
            var first = link?.FieldLinks.FirstOrDefault(f => !string.IsNullOrEmpty(f.TargetFile));
            bool canFollow = first != null && !string.IsNullOrWhiteSpace(cellText)
                && ColumnLinkChecker.IsLinkValueValid(_cache, _filePath, _rootDir, col, cellText, _columnLinks);
            bool hasTarget = first != null && File.Exists(Path.Combine(_rootDir, first.TargetFile));

            if (col >= 0)
            {
                menu.Items.Add(new Separator());
                AddItem(menu, "查看关联表", () =>
                {
                    string target = Path.Combine(_rootDir, first!.TargetFile);
                    if (!File.Exists(target)) { Alert.ShowError(Window.GetWindow(this), "关联文件不存在: " + first.TargetFile); return; }
                    (Window.GetWindow(this) as ReaderWindow)?.OpenLinked(target, cellText);
                }, canFollow);
                AddItem(menu, "编辑关联表", () =>
                {
                    string target = Path.Combine(_rootDir, first!.TargetFile);
                    if (!File.Exists(target)) { Alert.ShowError(Window.GetWindow(this), "关联文件不存在: " + first.TargetFile); return; }
                    (Window.GetWindow(this) as ReaderWindow)?.OpenFile(target);
                }, hasTarget);
            }

            if (cell != null && row != null && col >= 0)
            {
                var tip = TipContentFor(row, col);
                if (tip != null)
                {
                    Point? pinPos = CellPinScreenPos(list, cell);
                    menu.Items.Add(new Separator());
                    AddItem(menu, "固定Tips", () => PinTip(tip, pinPos));
                }
            }

            if (row != null)
            {
                int orig = row.Orig;
                bool rowOpsEnabled = !editing && !_isEditLocked;
                menu.Items.Add(new Separator());
                AddItem(menu, "在上方插入行", () => InsertRowAt(orig - 1), enabled: rowOpsEnabled);
                AddItem(menu, "在下方插入行", () => InsertRowAt(orig), enabled: rowOpsEnabled);
                AddItem(menu, "复制当前行", () => DuplicateRowAt(orig), enabled: rowOpsEnabled);
                AddItem(menu, "删除当前行", () => DeleteRowAt(orig), enabled: rowOpsEnabled);
            }

            if (_markedLines.Count > 0)
                AddItem(menu, $"清除标记（{_markedLines.Count} 行）", ClearMarks);

            if (col >= 0)
            {
                menu.Items.Add(new Separator());
                int display = DisplayIndexOf(col);
                if (display >= 0)
                {
                    int desired = Math.Min(display + 1, Math.Max(0, ColCount() - 1));
                    AddItem(menu, $"冻结到此列（前 {desired} 列）", () => SetFrozenColumnCount(desired));
                }
                AddItem(menu, "取消冻结列", () => SetFrozenColumnCount(0), _frozenCols > 0);
            }
        }

        /// <summary>行号列右键菜单：复制行号 / 只看该行号 / 跳转到行号 / 清除标记（口径同 WinForms）。</summary>
        private void PopulateGutterMenu(ContextMenu menu, RowVm? row)
        {
            var line = row?.Data.DisplayLineNumber;
            if (line != null)
            {
                long ln = line.Value;
                AddItem(menu, $"复制行号 L{ln}", () => { try { Clipboard.SetText(ln.ToString()); } catch { } });
                AddItem(menu, $"只看该行号（@line={ln}）", () => { txtAdv.Text = "@line=" + ln; Rebuild(); });
                AddItem(menu, "跳转到行号…", JumpByDialog);
            }
            else
            {
                AddItem(menu, "该行没有源文件行号", () => { }, enabled: false);
            }
            if (_markedLines.Count > 0)
            {
                menu.Items.Add(new Separator());
                AddItem(menu, $"清除标记（{_markedLines.Count} 行）", ClearMarks);
            }
        }

        private static void AddItem(ContextMenu menu, string header, Action act, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }

        /// <summary>右键不会改选中，按命中位置取当前单元格。</summary>
        private TextBlock? CellUnder(ListView list, Point at)
        {
            var hit = VisualTreeHelper.HitTest(list, at)?.VisualHit;
            while (hit != null)
            {
                if (hit is TextBlock tb && tb.Tag is int) return tb;
                hit = VisualTreeHelper.GetParent(hit);
            }
            return null;
        }

        /// <summary>原始列号 → 显示序（不含行号列）：左栏放冻结列，其余按序排在右栏。</summary>
        private int DisplayIndexOf(int originalCol)
        {
            int shown = 0;
            for (int i = 0; i < _visibleCols.Length; i++)
            {
                if (!_visibleCols[i]) continue;
                if (i == originalCol) return shown;
                shown++;
            }
            return -1;
        }

        /// <summary>列头右键菜单内容：冻结到此列 / 取消冻结列，Excel 式口径（冻结最左侧若干列）。</summary>
        private void PopulateColumnMenu(ContextMenu menu, GridViewColumnHeader header)
        {
            menu.Items.Clear();
            if (header.Column != null)
            {
                int display = DisplayIndexOf(header.Column);
                if (display >= 0)
                {
                    int desired = Math.Min(display + 1, Math.Max(0, ColCount() - 1));
                    var freeze = new MenuItem { Header = $"冻结到此列（前 {desired} 列）", IsChecked = _frozenCols == desired };
                    freeze.Click += (_, _) => SetFrozenColumnCount(desired);
                    menu.Items.Add(freeze);
                }
            }
            var unfreeze = new MenuItem { Header = "取消冻结列", IsEnabled = _frozenCols > 0 };
            unfreeze.Click += (_, _) => SetFrozenColumnCount(0);
            menu.Items.Add(unfreeze);
        }

        /// <summary>列的显示序（不含行号列）：左栏是行号 + 冻结列，其余按序排在右栏。</summary>
        private int DisplayIndexOf(GridViewColumn column)
        {
            int li = viewLeft.Columns.IndexOf(column);
            if (li >= 0) return li - 1;
            int ri = viewRight.Columns.IndexOf(column);
            return ri >= 0 ? _frozenCols + ri : -1;
        }

        /// <summary>冻结列数按文件持久化，和 WinForms 一样至少留一列可滚动。</summary>
        private void SetFrozenColumnCount(int count)
        {
            count = Math.Clamp(count, 0, Math.Max(0, ColCount() - 1));
            if (count == _frozenCols) return;
            _frozenCols = count;
            CsvSettings.SetFileFrozenColumnCount(_rootDir, RelativePath, count);
            BuildColumns(_visibleCols.Length);
            BuildFrozenRows();
            UpdateSortGlyphs();
            Rebuild();
        }

        private void JumpByDialog()
        {
            var dlg = new JumpDialog(Window.GetWindow(this), MaxDisplayLineNumber());
            if (dlg.ShowDialog() == true) JumpToLine(dlg.LineNumber);
        }

        /// <summary>最大行号按物理行号算：一条记录能占多行，所以它可能大于行数。</summary>
        private int MaxDisplayLineNumber()
        {
            var rows = _data?.Rows;
            if (rows == null) return 0;
            int max = rows.Count + _frozenRows;
            for (int i = 0; i < rows.Count; i++) if (rows[i].PhysicalEndLine > max) max = rows[i].PhysicalEndLine;
            return max;
        }

        /// <summary>按源文件物理行号定位：先查可见行，再认冻结区，都没有就把原因写进状态栏。</summary>
        private bool JumpToLine(long line)
        {
            // 跳转只是把视线移过去，不该顺手改掉用户已有的标记，所以压住标记回灌
            _applyingSelection = true;
            try
            {
                for (int i = 0; i < _order.Length; i++)
                {
                    if (_all[_order[i]].Data.DisplayLineNumber != line) continue;
                    gridRight.SelectedIndex = i;
                    gridLeft.SelectedIndex = i;
                    gridRight.UpdateLayout();
                    // 口径同 WinForms RevealRow：目标行上方留 5 行上下文
                    MainScroll?.ScrollToVerticalOffset(Math.Max(0, (i - 5) * RowHeightPx()));
                    return true;
                }
            }
            finally { _applyingSelection = false; }
            if (_frozenRows > 0 && line >= 1 && line <= _frozenRows)
            {
                Toast.ShowToast($"第 {line} 行在冻结区，常驻表头上方", ToastKind.Info, 1600);
                return true;
            }
            bool hidden = false;
            var rows = _data?.Rows;
            if (rows != null)
                for (int i = 0; i < rows.Count; i++)
                    if (rows[i].DisplayLineNumber == line) { hidden = true; break; }
            FailStatus(hidden ? $"行号 {line} 被当前过滤条件隐藏，清空高级过滤后再跳转"
                              : $"没有行号为 {line} 的行（当前最大行号 {MaxDisplayLineNumber()}）");
            return false;
        }

        private void FailStatus(string text)
        {
            txtStatus.Text = text;
            // 口径同 WinForms：错误提示滞留在状态栏，直到下一次刷新/重建才被覆盖
            txtStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
        }
    }
}
