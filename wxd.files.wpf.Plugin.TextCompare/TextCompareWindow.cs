using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using wxd.files.wpf.Plugins;

namespace wxd.files.wpf.Plugin.TextCompare;

/// <summary>
/// 文本 / 表格比对窗口：左右各选一个文件，按行做差分。
///
/// 两种模式自动切换（看扩展名）：
///   文本（txt/xml/yaml/json/ini/log…）：按行差分，网格是「行号 + 整行内容」；
///   表格（csv/xlsx/xls）：按行号一一对齐、逐单元格比较，网格是「行号 + A/B/C… 列」。
///     表格模式不认表头行、不做冻结行，也不复用阅读器的任何界面逻辑。
///
/// 两边网格绑定同一份「按行对齐」的结果（<see cref="TextDiffEngine"/> / <see cref="TableDiffEngine"/>），
/// 所以行数天然一致、滚动同步不会错位：
///   修改 = 黄色（表格模式精确到单元格），左侧独有 = 红色，右侧独有 = 绿色，另一侧的空位 = 灰色。
/// 勾选「只保留差异行」后只显示有差异的行，行号仍是原文件行号。
/// </summary>
internal sealed class TextCompareWindow : Window
{
    // ==================== 行视图模型 ====================

    /// <summary>
    /// 一个单元格：文字 + 差异底色 + 前景色。着色在生成行时就算好，列样式直接绑定。
    /// 底色与前景色恒为非 null——列样式把它们绑到单元格上，绑到 null 会把 DataGridCell 的
    /// Foreground 显式设成 null，TextBlock 的继承链就断了，文字会整片看不见。
    /// </summary>
    private sealed class CellVm
    {
        public string Text { get; init; } = "";
        public Brush Background { get; init; } = Brushes.Transparent;
        public Brush Foreground { get; init; } = Brushes.Black;
    }

    /// <summary>一行：行号 + 若干单元格。文本模式只有一个单元格，表格模式按列数。</summary>
    private sealed class RowVm
    {
        public string LineNumber { get; init; } = "";
        public IReadOnlyList<CellVm> Cells { get; init; } = Array.Empty<CellVm>();
    }

    private const string LastDirectoryFile = "last-directory.json";
    private const string TitleText = "文本比对";

    // ==================== 控件 ====================

    private readonly IHostServices _host;
    private readonly ToolField _fldLeft = new();
    private readonly ToolField _fldRight = new();
    private readonly Button _btnBrowseLeft;
    private readonly Button _btnBrowseRight;
    private readonly Button _btnCompare;
    private readonly Button _btnSwap;
    private readonly CheckBox _chkOnlyDiff;
    private readonly CheckBox _chkSortKeys;
    private readonly TextBlock _lblStatus;
    private readonly TextBlock _lblLeftTitle;
    private readonly TextBlock _lblRightTitle;
    private readonly DataGrid _gridLeft;
    private readonly DataGrid _gridRight;

    private readonly ObservableCollection<RowVm> _leftRows = new();
    private readonly ObservableCollection<RowVm> _rightRows = new();

    // ==================== 比对状态 ====================

    private List<TextDiffLine> _diff = new();
    private List<TextDiffLine> _display = new();
    private List<TableDiffRow> _tableDiff = new();
    private List<TableDiffRow> _tableDisplay = new();
    private bool _tableMode;
    private int _tableColumnCount;
    private int _compareVersion;
    private string _compareNote = "";
    private bool _syncingScroll;
    private bool _busy;
    private int _leftLineCount;
    private int _rightLineCount;

    private Brush _selectionBrush = Brushes.Transparent;
    private Brush _mutedBrush = Brushes.Gray;
    private Brush _textBrush = Brushes.Black;

    // 当前已建好的列结构（模式 + 数据列数）。结构没变就不重建列，见 ConfigureColumns。
    private bool _columnsBuilt;
    private bool _columnsTable;
    private int _columnsDataCount;

    public TextCompareWindow(IHostServices host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));

        Title = TitleText;
        Width = 1280;
        Height = 780;
        MinWidth = 900;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(StyleProperty, "TkWindow");

        _btnBrowseLeft = ToolUi.MakeFlatButton("浏览…", new Thickness(0));
        _btnBrowseRight = ToolUi.MakeFlatButton("浏览…", new Thickness(0));
        _btnCompare = ToolUi.MakeButton("比对", primary: true, margin: new Thickness(0, 0, ToolUi.Group, 0));
        _btnSwap = ToolUi.MakeFlatButton("交换左右", new Thickness(0, 0, ToolUi.Gap, 0));
        _btnSwap.ToolTip = "交换左右两侧文件；两侧文件都在时按新方向重新比对";
        _chkOnlyDiff = ToolUi.MakeCheckBox("只保留差异行");
        _chkSortKeys = ToolUi.MakeCheckBox("对比前按 key 排序");
        _chkSortKeys.Visibility = Visibility.Collapsed;
        _chkSortKeys.Margin = new Thickness(0, 0, ToolUi.Group, 0);
        _lblStatus = ToolUi.MakeHint("选择左右两个文件后点「比对」", new Thickness(0));
        _lblLeftTitle = ToolUi.MakeHint("左：未选择文件", new Thickness(ToolUi.Edge, 0, 0, 0));
        _lblRightTitle = ToolUi.MakeHint("右：未选择文件", new Thickness(ToolUi.Edge, 0, 0, 0));
        _gridLeft = MakeGrid(_leftRows);
        _gridRight = MakeGrid(_rightRows);

        Content = BuildLayout();
        AppBackground.AttachWindow(this);

        _btnBrowseLeft.Click += (_, _) => BrowseInto(left: true);
        _btnBrowseRight.Click += (_, _) => BrowseInto(left: false);
        _btnCompare.Click += (_, _) => BeginCompare();
        _btnSwap.Click += (_, _) => SwapSides();
        _chkOnlyDiff.Checked += (_, _) => OnFilterChanged();
        _chkOnlyDiff.Unchecked += (_, _) => OnFilterChanged();
        _chkSortKeys.Checked += (_, _) => OnSortKeysChanged();
        _chkSortKeys.Unchecked += (_, _) => OnSortKeysChanged();

        _fldLeft.Edit.KeyDown += OnPathKeyDown;
        _fldRight.Edit.KeyDown += OnPathKeyDown;

        AllowDrop = true;
        DragEnter += OnDragEnter;
        Drop += OnWindowDrop;
        _gridLeft.Drop += (_, e) => OnGridDrop(_gridLeft, e);
        _gridRight.Drop += (_, e) => OnGridDrop(_gridRight, e);
        _gridLeft.DragEnter += OnDragEnter;
        _gridRight.DragEnter += OnDragEnter;

        _gridLeft.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnGridScrollChanged));
        _gridRight.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnGridScrollChanged));

        Theme.Changed += OnThemeChanged;
        Closed += (_, _) => Theme.Changed -= OnThemeChanged;

        RefreshBrushes();
        ConfigureColumns(table: false, 0);

        Loaded += (_, _) =>
        {
            _fldLeft.Edit.Focus();
            string? lastDirectory = LoadLastDirectory();
            if (string.IsNullOrEmpty(lastDirectory) || !Directory.Exists(lastDirectory)) return;
            // 上次选过文件的目录只用来当浏览框的起点，不预填路径——填了反而像是记住了上次的对比
            _browseStart = lastDirectory;
        };
    }

    private string? _browseStart;

    // ==================== 布局 ====================

    private UIElement BuildLayout()
    {
        var root = new DockPanel { LastChildFill = true };

        // ---------- 顶栏：左文件 / 右文件 / 操作行 ----------
        var top = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(ToolUi.Edge, ToolUi.RowPad, ToolUi.Edge, ToolUi.RowPad) };
        top.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
        top.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
        DockPanel.SetDock(top, Dock.Top);

        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        topGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ToolUi.RowH + 8) });
        topGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ToolUi.RowH + 8) });
        topGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ToolUi.RowH + 14) });

        void AddFileRow(int row, string caption, ToolField field, Button browse)
        {
            var label = ToolUi.MakeLabel(caption, muted: true);
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(label, row);
            Grid.SetColumn(label, 0);
            topGrid.Children.Add(label);

            field.Height = ToolUi.RowH;
            field.Margin = new Thickness(0, 0, ToolUi.Gap, 0);
            field.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(field, row);
            Grid.SetColumn(field, 1);
            topGrid.Children.Add(field);

            browse.Height = ToolUi.RowH;
            browse.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(browse, row);
            Grid.SetColumn(browse, 2);
            topGrid.Children.Add(browse);
        }

        _fldLeft.Placeholder = "选择左侧文件，或把文件拖进来";
        _fldRight.Placeholder = "选择右侧文件，或把文件拖进来";
        AddFileRow(0, "左文件", _fldLeft, _btnBrowseLeft);
        AddFileRow(1, "右文件", _fldRight, _btnBrowseRight);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(_btnCompare);
        actions.Children.Add(_btnSwap);
        actions.Children.Add(_chkOnlyDiff);
        actions.Children.Add(_chkSortKeys);
        actions.Children.Add(_lblStatus);
        Grid.SetRow(actions, 2);
        Grid.SetColumnSpan(actions, 3);
        topGrid.Children.Add(actions);

        top.Child = topGrid;
        root.Children.Add(top);

        // ---------- 主体：左右两个网格 ----------
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });

        var splitter = new GridSplitter
        {
            Width = 6,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
        };
        splitter.SetResourceReference(Control.BackgroundProperty, "Tk.Divider");
        Grid.SetColumn(splitter, 1);
        body.Children.Add(splitter);

        var leftPane = MakePane(_lblLeftTitle, _gridLeft);
        Grid.SetColumn(leftPane, 0);
        body.Children.Add(leftPane);

        var rightPane = MakePane(_lblRightTitle, _gridRight);
        Grid.SetColumn(rightPane, 2);
        body.Children.Add(rightPane);

        root.Children.Add(body);
        return root;
    }

    private static UIElement MakePane(TextBlock title, DataGrid grid)
    {
        var panel = new DockPanel { LastChildFill = true };
        title.Height = 26;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        DockPanel.SetDock(title, Dock.Top);
        panel.Children.Add(title);
        panel.Children.Add(grid);
        return panel;
    }

    private DataGrid MakeGrid(ObservableCollection<RowVm> rows)
    {
        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            CanUserResizeRows = false,
            CanUserReorderColumns = false,
            CanUserSortColumns = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            SelectionUnit = DataGridSelectionUnit.Cell,
            SelectionMode = DataGridSelectionMode.Extended,
            GridLinesVisibility = DataGridGridLinesVisibility.All,
            EnableRowVirtualization = true,
            EnableColumnVirtualization = false,
            ItemsSource = rows,
            AllowDrop = true,
            // DataGrid 默认行底色是白色：未修改的单元格底色是 Transparent，深色主题下就会露出白条，
            // 配上提亮后的正文色几乎看不见。设成透明，让底色透出网格的 Tk.Surface（含背景图的半透明遮罩）。
            RowBackground = Brushes.Transparent,
        };
        // 行虚拟化用 Standard 而不是 Recycling：回收容器会把上一批行的单元格状态带过来，
        // 配合「每次绑定都重建列」会偶发出现整行底色对、文字却是旧的（截图里单行灰底无字）。
        // 比对结果最多几千行，Standard 的开销可以接受，换来渲染结果确定。
        VirtualizingPanel.SetIsVirtualizing(grid, true);
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Standard);

        grid.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
        grid.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
        grid.SetResourceReference(Control.BorderBrushProperty, "Tk.Border");
        grid.SetResourceReference(DataGrid.RowHeightProperty, "Tk.RowHeight");

        // 宿主没有 DataGrid 样式：列头样式由插件自带，颜色一律走 Tk.* 资源键，换肤自动跟随
        var headerStyle = new Style(typeof(DataGridColumnHeader));
        headerStyle.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Tk.Header")));
        headerStyle.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Tk.Text")));
        headerStyle.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("Tk.GridLine")));
        headerStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
        headerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 0, 6, 0)));
        headerStyle.Setters.Add(new Setter(Control.FontFamilyProperty, new DynamicResourceExtension("Tk.Font")));
        headerStyle.Setters.Add(new Setter(Control.FontSizeProperty, new DynamicResourceExtension("Tk.FontSize")));
        headerStyle.Setters.Add(new Setter(Control.HeightProperty, new DynamicResourceExtension("Tk.RowHeight")));
        headerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
        headerStyle.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        grid.ColumnHeaderStyle = headerStyle;

        return grid;
    }

    /// <summary>
    /// 按模式重建两侧网格的列。表格模式列数取自两边最大列数。
    /// 列结构没变（模式与列数都相同）就整段跳过：重建列会丢掉用户调好的列宽，
    /// 也会让正在虚拟化的网格把旧容器重新挂回新列上。只有换肤时传 <paramref name="force"/>，
    /// 因为单元格样式里的选中底色是创建时取的画刷快照。
    /// </summary>
    private void ConfigureColumns(bool table, int dataColumnCount, bool force = false)
    {
        if (!force && _columnsBuilt && _columnsTable == table && _columnsDataCount == dataColumnCount)
            return;

        foreach (var grid in new[] { _gridLeft, _gridRight })
        {
            grid.Columns.Clear();

            var lineNumberColumn = new DataGridTextColumn
            {
                Header = "行号",
                Binding = new Binding(nameof(RowVm.LineNumber)),
                Width = new DataGridLength(64),
                MinWidth = 48,
                CanUserResize = false,
                IsReadOnly = true,
            };
            lineNumberColumn.ElementStyle = MakeTextStyle(rightAlign: true);
            lineNumberColumn.CellStyle = MakeCellStyle(index: -1);
            grid.Columns.Add(lineNumberColumn);

            if (!table)
            {
                var textColumn = new DataGridTextColumn
                {
                    Header = "内容",
                    Binding = new Binding("Cells[0].Text"),
                    Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                    MinWidth = 120,
                    IsReadOnly = true,
                };
                textColumn.ElementStyle = MakeTextStyle();
                textColumn.CellStyle = MakeCellStyle(0);
                grid.Columns.Add(textColumn);
                continue;
            }

            for (int i = 0; i < dataColumnCount; i++)
            {
                bool last = i == dataColumnCount - 1;
                var cellColumn = new DataGridTextColumn
                {
                    Header = ColumnName(i),
                    Binding = new Binding($"Cells[{i}].Text"),
                    Width = last ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(96),
                    MinWidth = last ? 96 : 60,
                    IsReadOnly = true,
                };
                cellColumn.ElementStyle = MakeTextStyle();
                cellColumn.CellStyle = MakeCellStyle(i);
                grid.Columns.Add(cellColumn);
            }
        }

        _columnsBuilt = true;
        _columnsTable = table;
        _columnsDataCount = dataColumnCount;
    }

    private static Style MakeTextStyle(bool rightAlign = false)
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.FontFamilyProperty, new DynamicResourceExtension("Tk.FontMono")));
        style.Setters.Add(new Setter(TextBlock.FontSizeProperty, new DynamicResourceExtension("Tk.FontSizeMono")));
        style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.None));
        if (rightAlign)
            style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
        return style;
    }

    /// <summary>
    /// 单元格样式：底色与前景直接绑定到该列的单元格视图模型。
    /// <paramref name="index"/> 为 -1 表示行号列（不参与差异着色，文字用次要色）。
    /// </summary>
    private Style MakeCellStyle(int index)
    {
        var style = new Style(typeof(DataGridCell));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("Tk.GridLine")));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 0, 6, 0)));
        style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));

        if (index >= 0)
        {
            style.Setters.Add(new Setter(Control.BackgroundProperty, new Binding($"Cells[{index}].Background")));
            style.Setters.Add(new Setter(Control.ForegroundProperty, new Binding($"Cells[{index}].Foreground")));
        }
        else
        {
            style.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Tk.Surface")));
            style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Tk.Muted")));
        }

        // 选中底色恒定：不跟着差异着色走，否则选中一个差异格就看不出它本来是红是绿
        var selected = new Trigger { Property = DataGridCell.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, _selectionBrush));
        selected.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Tk.Text")));
        style.Triggers.Add(selected);

        return style;
    }

    /// <summary>列头字母：A、B…Z、AA…（和 Excel 列口径一致）。</summary>
    private static string ColumnName(int index)
    {
        var sb = new StringBuilder();
        int value = index;
        do
        {
            sb.Insert(0, (char)('A' + value % 26));
            value = value / 26 - 1;
        } while (value >= 0);
        return sb.ToString();
    }

    // ==================== 主题 ====================

    private void OnThemeChanged()
    {
        RefreshBrushes();
        // 换肤必须重建列：单元格样式里的选中底色是建列时取的画刷快照
        ConfigureColumns(_tableMode, _tableMode ? _tableColumnCount : 0, force: true);
        BuildRows();
    }

    /// <summary>差异底色一律过 <see cref="Theme.CellTint"/>：深色皮肤下自动压暗，文字压得住底色。</summary>
    private void RefreshBrushes()
    {
        _selectionBrush = Frozen(Theme.CellTint(Color.FromRgb(210, 220, 235)));
        _mutedBrush = Frozen(Theme.P.Muted);
        _textBrush = Frozen(Theme.P.Text);
    }

    private static Brush Tint(byte r, byte g, byte b) => Frozen(Theme.CellTint(Color.FromRgb(r, g, b)));

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    // ==================== 选择文件 ====================

    private void BrowseInto(bool left)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = left ? "选择左侧文件" : "选择右侧文件",
            CheckFileExists = true,
            Filter = "文本文件 (*.txt;*.csv;*.json;*.xml;*.log;*.ini;*.cfg;*.yaml;*.yml)|*.txt;*.csv;*.json;*.xml;*.log;*.ini;*.cfg;*.yaml;*.yml|所有文件 (*.*)|*.*"
        };

        var field = left ? _fldLeft : _fldRight;
        string current = field.Edit.Text.Trim();
        if (File.Exists(current))
        {
            dialog.InitialDirectory = Path.GetDirectoryName(current) ?? "";
            dialog.FileName = Path.GetFileName(current);
        }
        else if (!string.IsNullOrEmpty(_browseStart) && Directory.Exists(_browseStart))
        {
            dialog.InitialDirectory = _browseStart;
        }

        if (dialog.ShowDialog(this) != true) return;
        SetFile(left, dialog.FileName);
    }

    private void SetFile(bool left, string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        if (left) _fldLeft.Edit.Text = path;
        else _fldRight.Edit.Text = path;

        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) SaveLastDirectory(dir);

        UpdateSortKeysVisibility();

        if (File.Exists(_fldLeft.Edit.Text.Trim()) && File.Exists(_fldRight.Edit.Text.Trim())
            && _diff.Count == 0)
            BeginCompare();   // 两个文件都齐了就先比一次，省一次点击
    }

    private void UpdateSortKeysVisibility()
    {
        string leftPath = _fldLeft.Edit.Text.Trim();
        string rightPath = _fldRight.Edit.Text.Trim();
        _chkSortKeys.Visibility = File.Exists(leftPath) && File.Exists(rightPath)
                                   && IsKeySortable(leftPath) && IsKeySortable(rightPath)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnSortKeysChanged()
    {
        string leftPath = _fldLeft.Edit.Text.Trim();
        string rightPath = _fldRight.Edit.Text.Trim();
        if (File.Exists(leftPath) && File.Exists(rightPath))
            BeginCompare();
    }

    private static bool IsKeySortable(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".json" or ".yaml" or ".yml";
    }

    private void OnPathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        BeginCompare();
    }

    /// <summary>交换左右两侧文件。只有路径，没有别的状态：结果方向由下一次比对按当前路径重新算。</summary>
    private void SwapSides()
    {
        if (_busy) return;
        string left = _fldLeft.Edit.Text;
        _fldLeft.Edit.Text = _fldRight.Edit.Text;
        _fldRight.Edit.Text = left;
        UpdateSortKeysVisibility();

        // 两侧文件都在就顺手按新方向重比一次：否则界面还留着旧方向的左右网格与标题，看起来像没换
        string leftPath = _fldLeft.Edit.Text.Trim();
        string rightPath = _fldRight.Edit.Text.Trim();
        if (File.Exists(leftPath) && File.Exists(rightPath)) BeginCompare();
    }

    private void OnFilterChanged()
    {
        if (_tableMode ? _tableDiff.Count == 0 : _diff.Count == 0) return;
        BindGrids();
    }

    // ==================== 比对 ====================

    private async void BeginCompare()
    {
        if (_busy) return;

        string leftPath = _fldLeft.Edit.Text.Trim();
        string rightPath = _fldRight.Edit.Text.Trim();

        if (!File.Exists(leftPath))
        {
            Alert.Show(this, "左文件不存在，请先选择。", TitleText);
            return;
        }
        if (!File.Exists(rightPath))
        {
            Alert.Show(this, "右文件不存在，请先选择。", TitleText);
            return;
        }

        try
        {
            if (!ConfirmLargeFiles(leftPath, rightPath)) return;
        }
        catch (Exception ex)
        {
            Alert.ShowError(this, "读取文件信息失败：" + ex.Message, TitleText, ex);
            return;
        }

        bool leftIsTable = SimpleTableReader.IsTableFile(leftPath);
        bool rightIsTable = SimpleTableReader.IsTableFile(rightPath);
        if (leftIsTable != rightIsTable)
        {
            Alert.Show(this, "两边文件类型不一致：表格（csv/xlsx/xls）请对表格，文本请对文本。", TitleText);
            return;
        }

        _chkSortKeys.Visibility = !leftIsTable && IsKeySortable(leftPath) && IsKeySortable(rightPath)
            ? Visibility.Visible
            : Visibility.Collapsed;

        int version = ++_compareVersion;
        _compareNote = "";
        var stopwatch = Stopwatch.StartNew();
        SetBusy(true, leftIsTable ? "正在读取并比对表格…" : "正在读取并比对…");

        try
        {
            if (leftIsTable)
            {
                var leftRows = await Task.Run(() => SimpleTableReader.ReadRows(leftPath));
                var rightRows = await Task.Run(() => SimpleTableReader.ReadRows(rightPath));
                var tableDiff = await Task.Run(() => TableDiffEngine.Compare(leftRows, rightRows));

                if (version != _compareVersion) return;

                _tableMode = true;
                _tableDiff = tableDiff;
                _diff = new List<TextDiffLine>();
                _leftLineCount = leftRows.Count;
                _rightLineCount = rightRows.Count;
                _tableColumnCount = TableDiffEngine.MaxColumnCount(tableDiff);
                UpdateTitles(leftPath, rightPath);
                _compareNote = $" · 用时 {stopwatch.ElapsedMilliseconds} ms";
                BindGrids();
            }
            else
            {
                var leftLines = await Task.Run(() => TextFileReader.ReadAllLines(leftPath));
                var rightLines = await Task.Run(() => TextFileReader.ReadAllLines(rightPath));

                string? sortError = null;
                if (_chkSortKeys.IsChecked == true)
                {
                    var leftSorted = await Task.Run(() => SortLinesForCompare(leftPath, leftLines));
                    var rightSorted = await Task.Run(() => SortLinesForCompare(rightPath, rightLines));
                    leftLines = leftSorted.Lines;
                    rightLines = rightSorted.Lines;
                    sortError = leftSorted.Error ?? rightSorted.Error;
                }

                var diff = await Task.Run(() => TextDiffEngine.Compare(leftLines, rightLines));

                if (version != _compareVersion) return;

                _tableMode = false;
                _tableDiff = new List<TableDiffRow>();
                _leftLineCount = leftLines.Length;
                _rightLineCount = rightLines.Length;
                _diff = diff;
                UpdateTitles(leftPath, rightPath);
                _compareNote = $" · 用时 {stopwatch.ElapsedMilliseconds} ms";
                if (_chkSortKeys.IsChecked == true)
                    _compareNote += sortError == null
                        ? " · 已按 key 排序"
                        : " · key 排序失败：" + sortError;
                BindGrids();
            }
        }
        catch (Exception ex)
        {
            if (version == _compareVersion)
                Alert.ShowError(this, "比对失败：" + ex.Message, TitleText, ex);
        }
        finally
        {
            if (version == _compareVersion)
            {
                SetBusy(false);
                UpdateStatus();
            }
        }
    }

    /// <summary>超过 20MB 先问一句，避免用户以为界面卡死。</summary>
    private bool ConfirmLargeFiles(string leftPath, string rightPath)
    {
        const long limit = 20L * 1024 * 1024;
        long size = Math.Max(new FileInfo(leftPath).Length, new FileInfo(rightPath).Length);
        if (size <= limit) return true;

        return Alert.ShowConfirm(this,
            $"文件较大（最大 {size / 1024 / 1024} MB），比对可能需要较长时间，是否继续？",
            TitleText) == MessageBoxResult.Yes;
    }

    /// <summary>比对前把 key 顺序归一（JSON 递归排序；YAML 保守排序，不支持就返回原文）。</summary>
    private static (string[] Lines, string? Error) SortLinesForCompare(string path, string[] lines)
    {
        if (!IsKeySortable(path)) return (lines, null);

        string text = string.Join("\n", lines);
        try
        {
            if (string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
            {
                var parsed = JsonToolEngine.Parse(text);
                if (!parsed.Success) return (lines, parsed.Error ?? "JSON 解析失败");
                text = JsonToolEngine.Format(parsed.Root, sortKeys: true);
            }
            else
            {
                if (!YamlKeySorter.TrySort(text, out string sorted))
                    return (lines, "YAML 结构暂不支持排序（含锚点/根序列/多文档等）");
                text = sorted;
            }

            return (text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'), null);
        }
        catch (Exception ex)
        {
            return (lines, ex.Message);
        }
    }

    private void UpdateTitles(string leftPath, string rightPath)
    {
        string suffix = _tableMode ? "（表格）" : "";
        _lblLeftTitle.Text = "左：" + Path.GetFileName(leftPath) + suffix;
        _lblRightTitle.Text = "右：" + Path.GetFileName(rightPath) + suffix;
    }

    private void SetBusy(bool busy, string? message = null)
    {
        _busy = busy;
        _btnCompare.IsEnabled = !busy;
        _btnSwap.IsEnabled = !busy;
        _btnBrowseLeft.IsEnabled = !busy;
        _btnBrowseRight.IsEnabled = !busy;
        _chkOnlyDiff.IsEnabled = !busy;
        _chkSortKeys.IsEnabled = !busy;
        Cursor = busy ? Cursors.Wait : Cursors.Arrow;
        if (message != null) _lblStatus.Text = message;
    }

    // ==================== 绑定与着色 ====================

    private void BindGrids()
    {
        if (_tableMode)
            _tableDisplay = _chkOnlyDiff.IsChecked == true ? TableDiffEngine.OnlyDifferences(_tableDiff) : _tableDiff;
        else
            _display = _chkOnlyDiff.IsChecked == true ? TextDiffEngine.OnlyDifferences(_diff) : _diff;

        ConfigureColumns(_tableMode, _tableMode ? _tableColumnCount : 0);
        BuildRows();

        foreach (var grid in new[] { _gridLeft, _gridRight })
        {
            var viewer = FindScrollViewer(grid);
            viewer?.ScrollToTop();
        }

        UpdateStatus();
    }

    private void BuildRows()
    {
        _leftRows.Clear();
        _rightRows.Clear();

        if (_tableMode)
        {
            foreach (var row in _tableDisplay)
            {
                _leftRows.Add(BuildTableRow(row, left: true));
                _rightRows.Add(BuildTableRow(row, left: false));
            }
            return;
        }

        foreach (var line in _display)
        {
            _leftRows.Add(BuildTextRow(line, left: true));
            _rightRows.Add(BuildTextRow(line, left: false));
        }
    }

    private RowVm BuildTextRow(TextDiffLine line, bool left)
    {
        int? number = left ? line.LeftLineNumber : line.RightLineNumber;
        string text = left ? line.LeftText : line.RightText;

        Brush background = line.Kind switch
        {
            TextDiffKind.Modified => Tint(255, 238, 170),
            TextDiffKind.Deleted => left ? Tint(255, 200, 200) : Tint(242, 242, 242),
            TextDiffKind.Added => left ? Tint(242, 242, 242) : Tint(200, 238, 200),
            _ => Brushes.Transparent
        };

        // 对侧没有这一行（新增/删除）时内容用次要色，提示「这里没有内容」
        Brush foreground = number == null ? _mutedBrush : _textBrush;

        return new RowVm
        {
            LineNumber = number?.ToString() ?? "",
            Cells = new[] { new CellVm { Text = text, Background = background, Foreground = foreground } }
        };
    }

    /// <summary>表格模式着色：修改行只染发生变化的单元格，新增/删除整行染色；行号列不染色。</summary>
    private RowVm BuildTableRow(TableDiffRow row, bool left)
    {
        int? number = left ? row.LeftRowNumber : row.RightRowNumber;
        var cells = left ? row.LeftCells : row.RightCells;
        bool hasRow = number != null;
        Brush foreground = hasRow ? _textBrush : _mutedBrush;

        var list = new List<CellVm>(_tableColumnCount);
        for (int i = 0; i < _tableColumnCount; i++)
        {
            string text = i < cells.Length ? cells[i] : "";
            Brush background = row.Kind switch
            {
                TableRowDiffKind.Modified => row.DiffColumns.Contains(i) ? Tint(255, 200, 200) : Brushes.Transparent,
                TableRowDiffKind.Deleted => left ? Tint(255, 200, 200) : Tint(242, 242, 242),
                TableRowDiffKind.Added => left ? Tint(242, 242, 242) : Tint(200, 238, 200),
                _ => Brushes.Transparent
            };
            list.Add(new CellVm { Text = text, Background = background, Foreground = foreground });
        }

        return new RowVm { LineNumber = number?.ToString() ?? "", Cells = list };
    }

    private void UpdateStatus()
    {
        if (_tableMode)
        {
            UpdateTableStatus();
            return;
        }

        if (_diff.Count == 0)
        {
            _lblStatus.Text = _compareNote.Length > 0
                ? "两文件内容一致" + _compareNote
                : "选择左右两个文件后点「比对」";
            return;
        }

        int modified = 0, added = 0, deleted = 0;
        foreach (var line in _diff)
        {
            switch (line.Kind)
            {
                case TextDiffKind.Modified: modified++; break;
                case TextDiffKind.Added: added++; break;
                case TextDiffKind.Deleted: deleted++; break;
            }
        }

        var parts = new List<string> { $"左 {_leftLineCount} 行", $"右 {_rightLineCount} 行" };

        if (modified + added + deleted == 0)
        {
            parts.Add("两文件内容一致");
        }
        else
        {
            parts.Add($"修改 {modified}");
            parts.Add($"新增 {added}");
            parts.Add($"删除 {deleted}");
            if (_chkOnlyDiff.IsChecked == true)
                parts.Add($"仅显示差异 {_display.Count} 行");
        }

        _lblStatus.Text = string.Join(" · ", parts) + _compareNote;
    }

    private void UpdateTableStatus()
    {
        if (_tableDiff.Count == 0)
        {
            _lblStatus.Text = "两边都是空表" + _compareNote;
            return;
        }

        int modified = 0, added = 0, deleted = 0, diffCells = 0;
        foreach (var row in _tableDiff)
        {
            switch (row.Kind)
            {
                case TableRowDiffKind.Modified:
                    modified++;
                    diffCells += row.DiffColumns.Count;
                    break;
                case TableRowDiffKind.Added: added++; break;
                case TableRowDiffKind.Deleted: deleted++; break;
            }
        }

        var parts = new List<string>
        {
            "表格比对",
            $"左 {_leftLineCount} 行 × {_tableColumnCount} 列",
            $"右 {_rightLineCount} 行 × {_tableColumnCount} 列"
        };

        if (modified + added + deleted == 0)
        {
            parts.Add("两边内容一致");
        }
        else
        {
            parts.Add($"修改 {modified} 行（{diffCells} 处单元格）");
            parts.Add($"新增 {added} 行");
            parts.Add($"删除 {deleted} 行");
            if (_chkOnlyDiff.IsChecked == true)
                parts.Add($"仅显示差异 {_tableDisplay.Count} 行");
        }

        _lblStatus.Text = string.Join(" · ", parts) + _compareNote;
    }

    // ==================== 滚动同步 / 拖拽 ====================

    private void OnGridScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_syncingScroll) return;
        if (e.OriginalSource is not ScrollViewer source) return;

        var sourceGrid = _gridLeft.IsAncestorOf(source) ? _gridLeft : _gridRight;
        var targetGrid = ReferenceEquals(sourceGrid, _gridLeft) ? _gridRight : _gridLeft;
        var target = FindScrollViewer(targetGrid);
        if (target == null) return;

        _syncingScroll = true;
        try
        {
            // 两侧行数天然一致（共用同一份差分结果），按偏移同步不会错位
            if (Math.Abs(target.VerticalOffset - e.VerticalOffset) > 0.5)
                target.ScrollToVerticalOffset(e.VerticalOffset);
            if (Math.Abs(target.HorizontalOffset - e.HorizontalOffset) > 0.5)
                target.ScrollToHorizontalOffset(e.HorizontalOffset);
        }
        finally
        {
            _syncingScroll = false;
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScrollViewer(child) is { } nested) return nested;
        }
        return null;
    }

    private static void OnDragEnter(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;

        if (files.Length >= 2)
        {
            SetFile(left: true, files[0]);
            SetFile(left: false, files[1]);
            return;
        }

        bool leftEmpty = string.IsNullOrWhiteSpace(_fldLeft.Edit.Text);
        SetFile(leftEmpty, files[0]);
    }

    private void OnGridDrop(DataGrid grid, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        SetFile(ReferenceEquals(grid, _gridLeft), files[0]);
    }

    // ==================== 目录记忆（插件自己的存储） ====================

    private string? LoadLastDirectory()
    {
        try { return _host.Storage.Load<LastDirectory>(LastDirectoryFile)?.Directory; }
        catch { return null; }
    }

    private void SaveLastDirectory(string directory)
    {
        _browseStart = directory;
        try { _host.Storage.Save(LastDirectoryFile, new LastDirectory { Directory = directory }); }
        catch { /* 记不住目录不影响比对 */ }
    }

    private sealed class LastDirectory
    {
        public string Directory { get; set; } = "";
    }
}
