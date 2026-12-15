using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 版本对比窗体（对齐 WinForms VersionCompareForm）：顶部历史记录表格 + 底部左右 TablePane 对比表格。
    /// 左右视图每次切换版本都销毁重建，避免列状态残留；数据走线程安全 LRU 缓存。
    /// </summary>
    public sealed class VersionCompareForm : Window
    {
        // ==================== 控件 ====================
        private readonly CheckBox _chkDiffOnly;
        private readonly CheckBox _chkAlwaysLatest;
        private readonly CheckBox _chkIdAlign;
        private readonly TextBlock _lblInfo;
        private readonly ListView _lvHistory;
        private readonly GridView _historyView;
        private readonly GridViewColumn[] _historyCols;
        private readonly ColumnDefinition _colLeft;
        private readonly ColumnDefinition _colRight;
        private readonly Border _leftHost;
        private readonly Border _rightHost;
        private readonly Border _leftHeaderBorder;
        private readonly Border _rightHeaderBorder;
        private readonly TextBlock _txtLeftHeader;
        private readonly TextBlock _txtRightHeader;
        private LoadingWindow? _loading;

        // ==================== 数据 ====================
        private readonly string _filePath;
        private readonly VcsType _vcsType;
        private List<VersionHistoryEntry> _history = new();
        private readonly string _tempDir;
        private int _selectedIndex = 0;
        private readonly int _frozenRows;
        private readonly int _headerRowIndex;
        private readonly int _mappingRowIndex;
        private readonly bool[]? _columnVisibility;

        // 左右两个 TablePane（每次切换版本都销毁重建，避免列状态残留）
        private TablePane? _leftView;
        private TablePane? _rightView;
        /// <summary>宿主阅读器窗口的表格数据缓存；为 null 时左右视图各自持有私有缓存</summary>
        private readonly FileDataCache? _ownerCache;
        private string? _leftRevision;
        private string? _rightRevision;

        // 加载守卫
        private bool _isLoading;

        // 版本数据缓存：key = revision 或 "__CURRENT_FILE__", value = 该版本的 DataTable + FileTableData
        private readonly Dictionary<string, CachedVersionData> _dataCache = new();
        private readonly List<string> _dataCacheAccessOrder = new();
        private readonly object _dataCacheLock = new();
        private const int MaxCachedVersions = 10;
        private const string CurrentFileCacheKey = "__CURRENT_FILE__";

        private sealed record CachedVersionData(DataTable Table, FileTableData Data);

        // 差异数据 —— 记录原始 DataTable 行索引（0-based，不是源文件行号）
        private FileTableData? _leftFullFileData;
        private FileTableData? _rightFullFileData;

        private readonly HashSet<int> _leftDiffRows = new();
        private readonly HashSet<int> _rightDiffRows = new();
        private readonly HashSet<long> _leftDiffCells = new();
        private readonly HashSet<long> _rightDiffCells = new();

        private List<int> _leftRowToOriginalIndex = new();
        private List<int> _rightRowToOriginalIndex = new();

        private List<(DiffRowType diffType, bool isBlankRow)> _leftRowProperties = new();
        private List<(DiffRowType diffType, bool isBlankRow)> _rightRowProperties = new();

        private List<int> _leftColToOriginalIndex = new();
        private List<int> _rightColToOriginalIndex = new();

        private int _diffRowCount = 0;
        private bool _diffComputed = false;
        private bool _syncingScroll = false;

        // ID 对齐相关
        private readonly int _uniqueColumnIndex;
        private int _idColumnIndex = -1;
        private readonly HashSet<int> _leftDeletedRows = new();
        private readonly HashSet<int> _rightAddedRows = new();
        private int _idAlignSkippedRows;

        // 主题相关画刷缓存（版本对比配色走 Theme.CellTint / Theme.Signal，换肤后重建）
        private readonly Dictionary<Color, SolidColorBrush> _brushCache = new();

        private bool _suppressHistorySelection;

        private SolidColorBrush Brush(Color c)
        {
            if (!_brushCache.TryGetValue(c, out var b))
            {
                b = new SolidColorBrush(c);
                b.Freeze();
                _brushCache[c] = b;
            }
            return b;
        }

        // ==================== 构造函数 ====================
        public VersionCompareForm(string filePath, VcsType vcsType,
            int frozenRows, int headerRowIndex,
            string? rootDir = null,
            bool[]? columnVisibility = null,
            int uniqueColumnIndex = -1,
            int mappingRowIndex = -1,
            FileDataCache? cache = null)
        {
            _filePath = filePath;
            _vcsType = vcsType;
            _ownerCache = cache;

            _frozenRows = frozenRows;
            _headerRowIndex = headerRowIndex;
            _mappingRowIndex = mappingRowIndex;
            _columnVisibility = columnVisibility;
            _uniqueColumnIndex = uniqueColumnIndex;

            if (_columnVisibility == null)
            {
                var dir = rootDir ?? Path.GetDirectoryName(filePath) ?? "";
                var ext = Path.GetExtension(filePath).ToLowerInvariant();
                string relPath;
                if (!string.IsNullOrEmpty(dir) && filePath.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                    relPath = filePath.Substring(dir.Length).TrimStart(Path.DirectorySeparatorChar);
                else
                    relPath = Path.GetFileName(filePath);
                _columnVisibility = CsvSettings.GetColumnVisibility(dir, relPath);
            }

            _tempDir = Path.Combine(Path.GetTempPath(), $"wxd_vcs_diff_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_tempDir);

            Title = $"版本对比 - {Path.GetFileName(_filePath)} [{(vcsType == VcsType.Svn ? "SVN" : "Git")}]";
            Width = 1400;
            Height = 900;
            WindowState = WindowState.Maximized;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            SetResourceReference(StyleProperty, "TkWindow");

            // === 顶部控制面板 ===
            _chkDiffOnly = new CheckBox { Content = "仅显示差异行", Style = (Style)FindResource("TkCheck"), Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            _chkAlwaysLatest = new CheckBox { Content = "右侧永远显示最新版本", Style = (Style)FindResource("TkCheck"), Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            _chkIdAlign = new CheckBox { Content = "ID对齐匹配", IsChecked = true, Style = (Style)FindResource("TkCheck"), Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            _lblInfo = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            _chkDiffOnly.Checked += (_, _) => RefreshDiffView();
            _chkDiffOnly.Unchecked += (_, _) => RefreshDiffView();
            _chkAlwaysLatest.Checked += async (_, _) => await LoadComparisonAsync(_selectedIndex);
            _chkAlwaysLatest.Unchecked += async (_, _) => await LoadComparisonAsync(_selectedIndex);
            _chkIdAlign.Checked += async (_, _) => await LoadComparisonAsync(_selectedIndex);
            _chkIdAlign.Unchecked += async (_, _) => await LoadComparisonAsync(_selectedIndex);

            var flowTop = new StackPanel { Orientation = Orientation.Horizontal };
            flowTop.Children.Add(_chkDiffOnly);
            flowTop.Children.Add(_chkAlwaysLatest);
            flowTop.Children.Add(_chkIdAlign);
            flowTop.Children.Add(_lblInfo);
            var topBar = new Border
            {
                Background = (Brush)FindResource("Tk.Chrome"),
                BorderBrush = (Brush)FindResource("Tk.Border"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 6, 8, 6),
                Child = flowTop
            };

            // === 历史记录表格 ===
            _historyView = new GridView();
            _historyCols = new[]
            {
                HistoryColumn("版本号", "Revision"),
                HistoryColumn("提交时间", "Date"),
                HistoryColumn("提交人", "Author"),
                HistoryColumn("提交信息", "Message")
            };
            foreach (var c in _historyCols) _historyView.Columns.Add(c);
            _lvHistory = new ListView
            {
                BorderThickness = new Thickness(0),
                SelectionMode = SelectionMode.Single,
                AlternationCount = 2,
                View = _historyView,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            VirtualizingStackPanel.SetIsVirtualizing(_lvHistory, true);
            _lvHistory.SelectionChanged += OnHistorySelectionChanged;
            _lvHistory.SizeChanged += (_, e) => SizeHistoryColumns(e.NewSize.Width);

            // === 上下分割：历史表格 / 对比区域 ===
            var mainGrid = new Grid();
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(160), MinHeight = 120 });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(_lvHistory, 0);
            mainGrid.Children.Add(_lvHistory);
            var splitMain = new GridSplitter
            {
                Height = 2,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                ResizeDirection = GridResizeDirection.Rows,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                Background = (Brush)FindResource("Tk.Window")
            };
            Grid.SetRow(splitMain, 1);
            mainGrid.Children.Add(splitMain);

            // === 对比区域：左右标签 + TablePane ===
            _colLeft = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
            _colRight = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
            var compareGrid = new Grid();
            compareGrid.ColumnDefinitions.Add(_colLeft);
            compareGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            compareGrid.ColumnDefinitions.Add(_colRight);
            compareGrid.SizeChanged += (_, _) =>
            {
                // 口径同 WinForms：左右视图存在时，窗体尺寸变化把左右拉回 50/50
                if (_leftView != null || _rightView != null)
                {
                    _colLeft.Width = new GridLength(1, GridUnitType.Star);
                    _colRight.Width = new GridLength(1, GridUnitType.Star);
                }
            };
            var splitCompare = new GridSplitter
            {
                Width = 3,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Center,
                ResizeDirection = GridResizeDirection.Columns,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                Background = (Brush)FindResource("Tk.Window")
            };
            Grid.SetColumn(splitCompare, 1);
            compareGrid.Children.Add(splitCompare);

            _txtLeftHeader = new TextBlock
            {
                Text = "旧版本",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _txtLeftHeader.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            _leftHeaderBorder = new Border
            {
                Height = 28,
                BorderBrush = (Brush)FindResource("Tk.GridLine"),
                BorderThickness = new Thickness(1),
                Child = _txtLeftHeader
            };
            _leftHost = new Border();
            var leftPanel = new Grid();
            leftPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
            leftPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(_leftHeaderBorder, 0);
            leftPanel.Children.Add(_leftHeaderBorder);
            Grid.SetRow(_leftHost, 1);
            leftPanel.Children.Add(_leftHost);
            Grid.SetColumn(leftPanel, 0);
            compareGrid.Children.Add(leftPanel);

            _txtRightHeader = new TextBlock
            {
                Text = "新版本",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _txtRightHeader.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            _rightHeaderBorder = new Border
            {
                Height = 28,
                BorderBrush = (Brush)FindResource("Tk.GridLine"),
                BorderThickness = new Thickness(1),
                Child = _txtRightHeader
            };
            _rightHost = new Border();
            var rightPanel = new Grid();
            rightPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
            rightPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(_rightHeaderBorder, 0);
            rightPanel.Children.Add(_rightHeaderBorder);
            Grid.SetRow(_rightHost, 1);
            rightPanel.Children.Add(_rightHost);
            Grid.SetColumn(rightPanel, 2);
            compareGrid.Children.Add(rightPanel);

            Grid.SetRow(compareGrid, 2);
            mainGrid.Children.Add(compareGrid);

            var root = new DockPanel();
            DockPanel.SetDock(topBar, Dock.Top);
            root.Children.Add(topBar);
            root.Children.Add(mainGrid);
            Content = root;

            ApplyTheme();
            Theme.Changed += ApplyTheme;
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) Close();
            };
            ContentRendered += async (_, _) =>
            {
                _colLeft.Width = new GridLength(1, GridUnitType.Star);
                _colRight.Width = new GridLength(1, GridUnitType.Star);
                // 延迟 500ms，确保窗体完成渲染后再检测 SVN/Git（口径同 WinForms）
                await Task.Delay(500);
                await LoadHistoryAsync();
            };
            Closed += (_, _) =>
            {
                Theme.Changed -= ApplyTheme;
                CleanupTempFiles();
            };
        }

        private sealed class HistoryRow
        {
            public string Revision { get; set; } = "";
            public string Date { get; set; } = "";
            public string Author { get; set; } = "";
            public string Message { get; set; } = "";
        }

        private static GridViewColumn HistoryColumn(string header, string path)
            => new()
            {
                Header = header,
                Width = 120,
                CellTemplate = HistoryCellTemplate(path)
            };

        private static DataTemplate HistoryCellTemplate(string path)
        {
            var root = new FrameworkElementFactory(typeof(Grid));
            root.SetValue(FrameworkElement.MarginProperty, new Thickness(-6, 0, -6, 0));

            var gl = new FrameworkElementFactory(typeof(Border));
            gl.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 1, 1));
            gl.SetValue(Border.BorderBrushProperty, new DynamicResourceExtension("Tk.GridLine"));
            gl.SetValue(UIElement.IsHitTestVisibleProperty, false);
            root.AppendChild(gl);

            var tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new Binding(path));
            tb.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            tb.SetValue(TextBlock.PaddingProperty, new Thickness(2, 0, 2, 0));
            tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            root.AppendChild(tb);

            var template = new DataTemplate { VisualTree = root };
            template.Seal();
            return template;
        }

        private void SizeHistoryColumns(double totalWidth)
        {
            if (double.IsNaN(totalWidth) || totalWidth <= 0) return;
            double avail = Math.Max(120, totalWidth - SystemParameters.VerticalScrollBarWidth - 2);
            double[] weights = { 0.15, 0.25, 0.15, 0.45 };
            for (int i = 0; i < _historyCols.Length; i++)
                _historyCols[i].Width = Math.Max(40, avail * weights[i]);
        }

        /// <summary>历史表格只吃令牌（换肤重建样式，口径同 WinForms ThemeGrid.Apply）。</summary>
        private void StyleHistoryGrid()
        {
            var p = Theme.P;
            _lvHistory.Background = Brush(p.Surface);
            _lvHistory.Foreground = Brush(p.Text);

            var headerStyle = new Style(typeof(GridViewColumnHeader));
            headerStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brush(p.Header)));
            headerStyle.Setters.Add(new Setter(Control.ForegroundProperty, Brush(p.Text)));
            headerStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Brush(p.GridLine)));
            headerStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            headerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 4, 6, 4)));
            headerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
            headerStyle.Setters.Add(new Setter(Control.FontFamilyProperty, Theme.Head));
            _historyView.ColumnHeaderContainerStyle = headerStyle;

            var itemStyle = new Style(typeof(ListViewItem));
            double rowH = (double)FindResource("Tk.RowHeight");
            itemStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, rowH));
            itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            itemStyle.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Stretch));
            itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, Brush(p.Text)));
            itemStyle.Setters.Add(new Setter(Control.FontFamilyProperty, Theme.Ui));

            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            bd.SetValue(Border.PaddingProperty, new Thickness(0));
            bd.SetValue(Border.MarginProperty, new Thickness(0));
            var presenter = new FrameworkElementFactory(typeof(GridViewRowPresenter));
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Stretch);
            bd.AppendChild(presenter);
            itemStyle.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListViewItem)) { VisualTree = bd }));

            var trZebra = new Trigger { Property = ItemsControl.AlternationIndexProperty, Value = 1 };
            trZebra.Setters.Add(new Setter(Control.BackgroundProperty, Brush(p.Zebra)));
            itemStyle.Triggers.Add(trZebra);

            var trHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            trHover.Setters.Add(new Setter(Control.BackgroundProperty, Brush(p.Hover)));
            itemStyle.Triggers.Add(trHover);

            var trSel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            trSel.Setters.Add(new Setter(Control.BackgroundProperty, Brush(p.Selection)));
            trSel.Setters.Add(new Setter(Control.ForegroundProperty, Brush(p.SelectionText)));
            itemStyle.Triggers.Add(trSel);

            _lvHistory.ItemContainerStyle = itemStyle;
        }

        /// <summary>容器自身配色：顶栏走 Chrome，分割条走 Window，历史表格按令牌重画；对比表格由 TablePane 自己管。</summary>
        private void ApplyTheme()
        {
            _brushCache.Clear();
            var leftBg = Theme.CellTint(Color.FromRgb(255, 245, 245));
            var rightBg = Theme.CellTint(Color.FromRgb(245, 255, 245));
            _leftHeaderBorder.Background = Brush(leftBg);
            _txtLeftHeader.Foreground = Brush(Theme.EnsureContrast(Theme.Signal(Color.FromRgb(200, 50, 50)), leftBg));
            _rightHeaderBorder.Background = Brush(rightBg);
            _txtRightHeader.Foreground = Brush(Theme.EnsureContrast(Theme.Signal(Color.FromRgb(50, 160, 50)), rightBg));
            ResetInfoStyle();
            StyleHistoryGrid();
            _leftView?.RefreshDiffColors();
            _rightView?.RefreshDiffColors();
        }

        // ==================== Loading 对话框 ====================
        private sealed class SpinnerArc : FrameworkElement
        {
            public double Angle { get; set; }

            protected override void OnRender(DrawingContext dc)
            {
                double cx = 36, cy = 35, r = 22, w = 3.5;
                var bgPen = new Pen(new SolidColorBrush(Theme.P.Divider), w);
                dc.DrawEllipse(null, bgPen, new Point(cx, cy), r, r);

                var arcPen = new Pen(new SolidColorBrush(Theme.P.Accent), w)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                double a0 = Angle * Math.PI / 180.0;
                double a1 = (Angle + 270) * Math.PI / 180.0;
                var p0 = new Point(cx + r * Math.Cos(a0), cy + r * Math.Sin(a0));
                var p1 = new Point(cx + r * Math.Cos(a1), cy + r * Math.Sin(a1));
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(p0, false, false);
                    ctx.ArcTo(p1, new Size(r, r), 0, true, SweepDirection.Clockwise, true, false);
                }
                geo.Freeze();
                dc.DrawGeometry(null, arcPen, geo);
            }
        }

        /// <summary>独立的 Loading 提示窗体（圆角边框 + 旋转圆弧 + 文字，对齐 WinForms LoadingForm）。</summary>
        private sealed class LoadingWindow : Window
        {
            private readonly SpinnerArc _spinner;
            private readonly TextBlock _detail;
            private readonly DispatcherTimer _timer;

            public LoadingWindow()
            {
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                ShowInTaskbar = false;
                Topmost = true;
                Width = 340;
                Height = 160;
                WindowStartupLocation = WindowStartupLocation.Manual;
                var p = Theme.P;
                Background = new SolidColorBrush(p.Surface);

                var root = new Grid();
                root.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(8),
                    BorderBrush = new SolidColorBrush(p.Border),
                    BorderThickness = new Thickness(1)
                });
                var canvas = new Canvas();
                _spinner = new SpinnerArc { Width = 72, Height = 72 };
                Canvas.SetLeft(_spinner, 20);
                Canvas.SetTop(_spinner, 15);
                canvas.Children.Add(_spinner);

                var titleText = new TextBlock
                {
                    Text = "正在加载对比数据...",
                    TextAlignment = TextAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontFamily = Theme.Head,
                    FontSize = Theme.TitleSize,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(p.AccentFg)
                };
                var titleBox = new Border { Width = 300, Height = 28, Child = titleText };
                Canvas.SetLeft(titleBox, 20);
                Canvas.SetTop(titleBox, 95);
                canvas.Children.Add(titleBox);

                _detail = new TextBlock
                {
                    Text = "",
                    TextAlignment = TextAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontFamily = Theme.Ui,
                    FontSize = Theme.BodySize,
                    Foreground = new SolidColorBrush(p.Muted)
                };
                var detailBox = new Border { Width = 300, Height = 20, Child = _detail };
                Canvas.SetLeft(detailBox, 20);
                Canvas.SetTop(detailBox, 125);
                canvas.Children.Add(detailBox);

                root.Children.Add(canvas);
                Content = root;

                _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                _timer.Tick += (_, _) =>
                {
                    _spinner.Angle = (_spinner.Angle + 6) % 360;
                    _spinner.InvalidateVisual();
                };
                Loaded += (_, _) => _timer.Start();
                Closed += (_, _) => _timer.Stop();
            }

            public void SetDetail(string text) => _detail.Text = text;

            public void CloseWindow()
            {
                _timer.Stop();
                Close();
            }
        }

        private void ShowLoading(string? detail = null)
        {
            if (_loading != null) return;
            var win = new LoadingWindow();
            if (!string.IsNullOrEmpty(detail)) win.SetDetail(detail);
            win.Left = Left + (ActualWidth - win.Width) / 2;
            win.Top = Top + (ActualHeight - win.Height) / 2;
            _loading = win;
            win.Show();
            IsEnabled = false;
        }

        private void HideLoading()
        {
            IsEnabled = true;
            if (_loading == null) return;
            var win = _loading;
            _loading = null;
            win.CloseWindow();
        }

        // ==================== 错误提示 ====================
        private void ShowError(string message)
        {
            _lblInfo.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
            _lblInfo.Text = message;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Alert.Show(this, message, "错误");
            }));
        }

        private void ResetInfoStyle()
        {
            _lblInfo.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
        }

        // ==================== 加载历史 ====================
        private async Task LoadHistoryAsync()
        {
            try
            {
                _lblInfo.Text = "正在加载历史记录...";

                var result = _vcsType == VcsType.Svn
                    ? await VersionControlHelper.GetSvnHistoryAsync(_filePath)
                    : await VersionControlHelper.GetGitHistoryAsync(_filePath);

                if (!result.Success)
                {
                    ShowError(result.ErrorMessage!);
                    return;
                }

                _history = result.Entries;

                if (_history.Count == 0)
                {
                    ShowError("该文件没有提交历史记录");
                    return;
                }

                var rows = new List<HistoryRow>(_history.Count);
                foreach (var entry in _history)
                {
                    rows.Add(new HistoryRow
                    {
                        Revision = entry.Revision,
                        Date = entry.CommitDate.ToString("yyyy-MM-dd HH:mm"),
                        Author = entry.Author,
                        Message = entry.Message.Length > 80
                            ? entry.Message.Substring(0, 77) + "..."
                            : entry.Message
                    });
                }

                _suppressHistorySelection = true;
                try
                {
                    _lvHistory.ItemsSource = rows;
                    _selectedIndex = 0;
                    _lvHistory.SelectedIndex = 0;
                }
                finally { _suppressHistorySelection = false; }

                ResetInfoStyle();
                _lblInfo.Text = $"共 {_history.Count} 条历史记录";

                if (rows.Count > 0)
                {
                    // 显式触发加载
                    _ = LoadComparisonAsync(0);
                }
            }
            catch (Exception ex)
            {
                ShowError($"加载失败: {ex.Message}");
            }
        }

        // ==================== 历史选择变更 ====================
        private async void OnHistorySelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressHistorySelection) return;
            var newIndex = _lvHistory.SelectedIndex;
            if (newIndex < 0) return;
            if (newIndex == _selectedIndex) return;
            _selectedIndex = newIndex;
            await LoadComparisonAsync(_selectedIndex);
        }

        // ==================== 加载对比 ====================
        /// <summary>
        /// 版本对比逻辑：
        /// - 左边 = 选中的提交记录
        /// - 右边 = 更新的版本（如果有下一个提交记录则用下一个，否则用当前目录文件）
        /// - 勾选"右侧永远最新"时，右边始终用当前目录文件（最新）
        /// </summary>
        private async Task LoadComparisonAsync(int selectedIndex)
        {
            if (_isLoading) return;
            if (selectedIndex >= _history.Count) return;

            var selected = _history[selectedIndex];

            string leftRevision = selected.FullRevision;
            string leftLabel = $"r{selected.Revision} ({selected.CommitDate:yyyy-MM-dd HH:mm})";

            string rightRevision;
            string rightLabel;

            if (_chkAlwaysLatest.IsChecked == true)
            {
                rightRevision = "";
                rightLabel = "当前文件 (最新)";
            }
            else if (selectedIndex > 0)
            {
                var newer = _history[selectedIndex - 1];
                rightRevision = newer.FullRevision;
                rightLabel = $"r{newer.Revision} ({newer.CommitDate:yyyy-MM-dd HH:mm})";
            }
            else
            {
                rightRevision = "";
                rightLabel = "当前文件 (最新)";
            }

            // 去重：和当前一样则不重新加载
            if (_leftRevision == leftRevision && _rightRevision == rightRevision)
                return;

            _isLoading = true;

            // 阶段0：销毁旧控件并重建新的 TablePane（避免列状态残留）
            RecreateViews();

            ShowLoading($"{leftLabel} ← → {rightLabel}");
            await Task.Delay(50);

            try
            {
                _leftRevision = leftRevision;
                _rightRevision = rightRevision;

                ResetInfoStyle();
                _lblInfo.Text = $"正在加载对比: {leftLabel} ← → {rightLabel}";
                _txtLeftHeader.Text = $"旧版本 - {leftLabel}";
                _txtRightHeader.Text = $"新版本 - {rightLabel}";

                // 阶段1：加载 DataTable + FileTableData（从缓存或导出文件）—— 后台并行执行
                DataTable? leftData = null;
                DataTable? rightData = null;
                FileTableData? leftFullData = null;
                FileTableData? rightFullData = null;
                string? leftError = null;
                string? rightError = null;

                var loadTasks = new List<Task>();
                loadTasks.Add(Task.Run(async () =>
                {
                    (leftData, leftFullData, leftError) = await LoadDataTableAsync(leftRevision, leftLabel);
                }));
                loadTasks.Add(Task.Run(async () =>
                {
                    (rightData, rightFullData, rightError) = await LoadDataTableAsync(rightRevision, rightLabel);
                }));
                await Task.WhenAll(loadTasks);

                // 任一侧没取到数据就不做对比：半张表 + 全红差异只会误导
                if (leftData == null || rightData == null)
                {
                    var message = leftData == null ? leftError : rightError;
                    _leftRevision = null;
                    _rightRevision = null;
                    ShowError(message ?? "版本数据加载失败");
                    return;
                }

                // 阶段2：更新 TablePane 数据
                if (_leftView != null && _columnVisibility != null)
                    _leftView.SetColumnVisibility(_columnVisibility);

                if (_rightView != null && _columnVisibility != null)
                    _rightView.SetColumnVisibility(_columnVisibility);

                _leftView!.SetDataTable(leftData,
                    $"旧版本 {leftLabel} | 行数: {leftData.Rows.Count}", leftFullData);
                _rightView!.SetDataTable(rightData,
                    $"新版本 {rightLabel} | 行数: {rightData.Rows.Count}", rightFullData);

                _leftFullFileData = _leftView?.GetFileData();
                _rightFullFileData = _rightView?.GetFileData();

                _colLeft.Width = new GridLength(1, GridUnitType.Star);
                _colRight.Width = new GridLength(1, GridUnitType.Star);

                // 阶段3：后台计算差异
                _loading?.SetDetail("正在计算差异...");
                await ComputeDiffAsync(leftData, rightData);

                // 阶段3.1：将差异结果回写回 _leftFullFileData / _rightFullFileData 的 TableRow 中
                if (_leftFullFileData != null)
                {
                    foreach (var row in _leftFullFileData.Rows)
                    {
                        row.IsDiffRow = _leftDiffRows.Contains(row.OriginalRowIndex);
                        if (_leftDeletedRows.Contains(row.OriginalRowIndex))
                            row.DiffType = DiffRowType.Deleted;
                        else if (row.IsDiffRow)
                            row.DiffType = DiffRowType.Modified;
                        else
                            row.DiffType = DiffRowType.None;
                    }
                }
                if (_rightFullFileData != null)
                {
                    foreach (var row in _rightFullFileData.Rows)
                    {
                        row.IsDiffRow = _rightDiffRows.Contains(row.OriginalRowIndex);
                        if (_rightAddedRows.Contains(row.OriginalRowIndex))
                            row.DiffType = DiffRowType.Added;
                        else if (row.IsDiffRow)
                            row.DiffType = DiffRowType.Modified;
                        else
                            row.DiffType = DiffRowType.None;
                    }
                }

                // 阶段3.2：ID对齐模式下，构建对齐后的左右 FileTableData（插入空白行使行一一对应）
                if (IsIdAlignUsable(_chkIdAlign.IsChecked == true, _idColumnIndex,
                        leftData.Columns.Count, rightData.Columns.Count) &&
                    _leftFullFileData != null && _rightFullFileData != null)
                {
                    var (alignedLeft, alignedRight) = BuildAlignedTables(
                        _leftFullFileData, _rightFullFileData,
                        leftData, rightData);
                    _leftFullFileData = alignedLeft;
                    _rightFullFileData = alignedRight;
                }

                // 阶段3.5：根据当前列显隐状态重新构建投影后的 FileTableData → DataTable
                var leftColStatesBefore = _columnVisibility;
                var rightColStatesBefore = _columnVisibility;
                var leftVisibleCols = GetVisibleColsFromVisibility();
                var rightVisibleCols = GetVisibleColsFromVisibility();

                if (_leftFullFileData != null && leftVisibleCols.Count > 0 && _leftView != null)
                {
                    var leftProjected = BuildProjectedFileData(_leftFullFileData, leftVisibleCols, diffOnly: false);
                    _leftView.SetColumnVisibility(leftColStatesBefore);
                    _leftView.SetDataTable(BuildDataTableFromFileData(leftProjected), _txtLeftHeader.Text, leftProjected);
                    _leftRowToOriginalIndex = BuildRowIndexMap(leftProjected, out _leftRowProperties);
                    _leftColToOriginalIndex = new List<int>(leftVisibleCols);
                }
                if (_rightFullFileData != null && rightVisibleCols.Count > 0 && _rightView != null)
                {
                    var rightProjected = BuildProjectedFileData(_rightFullFileData, rightVisibleCols, diffOnly: false);
                    _rightView.SetColumnVisibility(rightColStatesBefore);
                    _rightView.SetDataTable(BuildDataTableFromFileData(rightProjected), _txtRightHeader.Text, rightProjected);
                    _rightRowToOriginalIndex = BuildRowIndexMap(rightProjected, out _rightRowProperties);
                    _rightColToOriginalIndex = new List<int>(rightVisibleCols);
                }

                // 阶段4：应用高亮 + 差异行筛选
                ApplyDiffHighlight(_leftView, true);
                ApplyDiffHighlight(_rightView, false);

                if (_chkDiffOnly.IsChecked == true)
                {
                    if (_leftFullFileData != null && _leftView != null && leftVisibleCols.Count > 0)
                    {
                        var leftFiltered = BuildProjectedFileData(_leftFullFileData, leftVisibleCols, diffOnly: true);
                        _leftView.SetColumnVisibility(leftColStatesBefore);
                        _leftView.SetDataTable(BuildDataTableFromFileData(leftFiltered), _txtLeftHeader.Text, leftFiltered);
                        _leftRowToOriginalIndex = BuildRowIndexMap(leftFiltered, out _leftRowProperties);
                        _leftColToOriginalIndex = new List<int>(leftVisibleCols);
                    }
                    if (_rightFullFileData != null && _rightView != null && rightVisibleCols.Count > 0)
                    {
                        var rightFiltered = BuildProjectedFileData(_rightFullFileData, rightVisibleCols, diffOnly: true);
                        _rightView.SetColumnVisibility(rightColStatesBefore);
                        _rightView.SetDataTable(BuildDataTableFromFileData(rightFiltered), _txtRightHeader.Text, rightFiltered);
                        _rightRowToOriginalIndex = BuildRowIndexMap(rightFiltered, out _rightRowProperties);
                        _rightColToOriginalIndex = new List<int>(rightVisibleCols);
                    }
                    ApplyDiffHighlight(_leftView, true);
                    ApplyDiffHighlight(_rightView, false);
                }

                SetupSyncScroll();

                ResetInfoStyle();
                _lblInfo.Text = $"对比: {leftLabel} ← → {rightLabel}  " +
                               $"(差异行: {_diffRowCount})";
                if (_idAlignSkippedRows > 0)
                    _lblInfo.Text += $"  (ID对齐跳过{_idAlignSkippedRows}行:空/重复ID,取消勾选看全部)";
            }
            catch (Exception ex)
            {
                ShowError($"加载失败: {ex.Message}");
            }
            finally
            {
                HideLoading();
                _isLoading = false;
            }
        }

        /// <summary>销毁旧的左右控件并重建新的 TablePane（每次切换版本时调用，避免列状态残留）。</summary>
        private void RecreateViews()
        {
            _leftHost.Child = null;
            _rightHost.Child = null;
            _leftView = null;
            _rightView = null;

            var rootDir = Path.GetDirectoryName(_filePath) ?? "";

            _leftView = TablePane.CreateEmbedded(_ownerCache, _filePath, rootDir,
                _frozenRows, _headerRowIndex, _uniqueColumnIndex, _mappingRowIndex);
            if (_columnVisibility != null)
                _leftView.SetColumnVisibility(_columnVisibility);
            _leftView.DisableColumnManagement();
            _leftHost.Child = _leftView;

            _rightView = TablePane.CreateEmbedded(_ownerCache, _filePath, rootDir,
                _frozenRows, _headerRowIndex, _uniqueColumnIndex, _mappingRowIndex);
            if (_columnVisibility != null)
                _rightView.SetColumnVisibility(_columnVisibility);
            _rightView.DisableColumnManagement();
            _rightHost.Child = _rightView;
        }

        /// <summary>从 _columnVisibility 派生可见列索引列表（第0列始终包含）</summary>
        private List<int> GetVisibleColsFromVisibility()
        {
            var result = new List<int>();
            if (_columnVisibility == null) return result;
            result.Add(0);
            for (int i = 1; i < _columnVisibility.Length; i++)
                if (_columnVisibility[i]) result.Add(i);
            return result;
        }

        /// <summary>加载指定版本的 DataTable + FileTableData（带线程安全缓存）。
        /// revision 为空字符串时，直接读取当前目录文件（不通过 VCS 导出）。</summary>
        private async Task<(DataTable? Data, FileTableData? FullData, string? Error)> LoadDataTableAsync(string revision, string revisionLabel)
        {
            var cacheKey = string.IsNullOrEmpty(revision) ? CurrentFileCacheKey : revision;

            var cached = CacheTryGet(cacheKey);
            if (cached != null)
                return (cached.Table, FileDataCache.CloneFileData(cached.Data), null);

            string? file;
            if (string.IsNullOrEmpty(revision))
            {
                file = _filePath;
            }
            else
            {
                var exportResult = await VersionControlHelper.ExportRevisionAsync(
                    _filePath, _vcsType, revision, _tempDir);
                if (!exportResult.Success)
                    return (null, null, $"导出 {revisionLabel} 失败: {exportResult.ErrorMessage}");
                file = exportResult.TempFile;
            }

            if (file == null || !File.Exists(file))
                return (null, null, $"{revisionLabel} 导出结果为空，未取到版本内容");

            var parsed = await Task.Run(() => ParseFileToDataTable(file));
            if (parsed.Data == null)
                return (null, null, $"{revisionLabel} 读取失败: {parsed.Error}");

            CacheSet(cacheKey, parsed.Data, parsed.FullData);
            return (parsed.Data, FileDataCache.CloneFileData(parsed.FullData), null);
        }

        /// <summary>解析文件为 DataTable + FileTableData（CSV 或 Excel），使用统一的 FileDataCache.LoadFileDirect</summary>
        private static (DataTable? Data, FileTableData FullData, string? Error) ParseFileToDataTable(string filePath)
        {
            try
            {
                var (dataTable, fileData) = FileDataCache.LoadFileDirect(filePath);
                if (dataTable == null)
                    return (null, fileData, $"解析结果为空：{Path.GetFileName(filePath)}");
                return (dataTable, fileData, null);
            }
            catch (Exception ex)
            {
                return (null, new FileTableData(), $"解析文件失败：{Path.GetFileName(filePath)}，{ex.Message}");
            }
        }

        // ==================== 版本数据缓存（线程安全） ====================
        private CachedVersionData? CacheTryGet(string key)
        {
            lock (_dataCacheLock)
            {
                if (!_dataCache.TryGetValue(key, out var data)) return null;
                _dataCacheAccessOrder.Remove(key);
                _dataCacheAccessOrder.Add(key);
                return data;
            }
        }

        private void CacheSet(string key, DataTable table, FileTableData data)
        {
            lock (_dataCacheLock)
            {
                if (_dataCache.ContainsKey(key))
                    _dataCacheAccessOrder.Remove(key);
                else if (_dataCache.Count >= MaxCachedVersions)
                {
                    var oldestKey = _dataCacheAccessOrder.Count > 0 ? _dataCacheAccessOrder[0] : null;
                    if (oldestKey != null)
                    {
                        _dataCache.Remove(oldestKey);
                        _dataCacheAccessOrder.RemoveAt(0);
                    }
                }
                _dataCache[key] = new CachedVersionData(table, data);
                _dataCacheAccessOrder.Add(key);
            }
        }

        // ==================== 清理临时文件 ====================
        private void CleanupTempFiles()
        {
            try
            {
                if (Directory.Exists(_tempDir))
                    Directory.Delete(_tempDir, true);
            }
            catch { }
        }

        // ==================== 差异视图刷新（仅显示差异行开关） ====================
        private void RefreshDiffView()
        {
            if (_leftFullFileData == null || _rightFullFileData == null) return;
            if (_leftView == null || _rightView == null) return;

            var leftColStatesBefore = _columnVisibility;
            var rightColStatesBefore = _columnVisibility;
            var leftVisibleCols = _leftColToOriginalIndex;
            var rightVisibleCols = _rightColToOriginalIndex;

            if (leftVisibleCols.Count == 0 || rightVisibleCols.Count == 0) return;

            if (_chkDiffOnly.IsChecked == true)
            {
                var leftFiltered = BuildProjectedFileData(_leftFullFileData, leftVisibleCols, diffOnly: true);
                _leftView.SetColumnVisibility(leftColStatesBefore);
                _leftView.SetDataTable(BuildDataTableFromFileData(leftFiltered), _txtLeftHeader.Text, leftFiltered);
                _leftRowToOriginalIndex = BuildRowIndexMap(leftFiltered, out _leftRowProperties);
                _leftColToOriginalIndex = new List<int>(leftVisibleCols);

                var rightFiltered = BuildProjectedFileData(_rightFullFileData, rightVisibleCols, diffOnly: true);
                _rightView.SetColumnVisibility(rightColStatesBefore);
                _rightView.SetDataTable(BuildDataTableFromFileData(rightFiltered), _txtRightHeader.Text, rightFiltered);
                _rightRowToOriginalIndex = BuildRowIndexMap(rightFiltered, out _rightRowProperties);
                _rightColToOriginalIndex = new List<int>(rightVisibleCols);
            }
            else
            {
                var leftProjected = BuildProjectedFileData(_leftFullFileData, leftVisibleCols, diffOnly: false);
                _leftView.SetColumnVisibility(leftColStatesBefore);
                _leftView.SetDataTable(BuildDataTableFromFileData(leftProjected), _txtLeftHeader.Text, leftProjected);
                _leftRowToOriginalIndex = BuildRowIndexMap(leftProjected, out _leftRowProperties);
                _leftColToOriginalIndex = new List<int>(leftVisibleCols);

                var rightProjected = BuildProjectedFileData(_rightFullFileData, rightVisibleCols, diffOnly: false);
                _rightView.SetColumnVisibility(rightColStatesBefore);
                _rightView.SetDataTable(BuildDataTableFromFileData(rightProjected), _txtRightHeader.Text, rightProjected);
                _rightRowToOriginalIndex = BuildRowIndexMap(rightProjected, out _rightRowProperties);
                _rightColToOriginalIndex = new List<int>(rightVisibleCols);
            }

            ApplyDiffHighlight(_leftView, true);
            ApplyDiffHighlight(_rightView, false);
            SetupSyncScroll();
        }

        // ==================== 差异计算 ====================
        private async Task ComputeDiffAsync(DataTable? leftData, DataTable? rightData)
        {
            _leftDiffRows.Clear();
            _rightDiffRows.Clear();
            _leftDiffCells.Clear();
            _rightDiffCells.Clear();
            _leftDeletedRows.Clear();
            _rightAddedRows.Clear();
            _idAlignSkippedRows = 0;
            _diffRowCount = 0;
            _diffComputed = false;

            if (leftData == null || rightData == null) return;

            bool useIdAlign = _chkIdAlign.IsChecked == true && DetectIdColumn();
            int dataStartRow = _frozenRows;
            int maxCols = Math.Max(leftData.Columns.Count, rightData.Columns.Count);

            await Task.Run(() =>
            {
                bool idAlignUsable = IsIdAlignUsable(useIdAlign, _idColumnIndex,
                    leftData.Columns.Count, rightData.Columns.Count);

                if (idAlignUsable)
                {
                    int idCol = _idColumnIndex;

                    var leftIdMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    var rightIdMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                    for (int r = dataStartRow; r < leftData.Rows.Count; r++)
                    {
                        string id = leftData.Rows[r][idCol]?.ToString()?.Trim() ?? "";
                        if (!string.IsNullOrEmpty(id) && !leftIdMap.ContainsKey(id))
                            leftIdMap[id] = r;
                    }
                    for (int r = dataStartRow; r < rightData.Rows.Count; r++)
                    {
                        string id = rightData.Rows[r][idCol]?.ToString()?.Trim() ?? "";
                        if (!string.IsNullOrEmpty(id) && !rightIdMap.ContainsKey(id))
                            rightIdMap[id] = r;
                    }

                    var allIds = new HashSet<string>(leftIdMap.Keys, StringComparer.OrdinalIgnoreCase);
                    allIds.UnionWith(rightIdMap.Keys);

                    foreach (var id in allIds)
                    {
                        bool leftExists = leftIdMap.TryGetValue(id, out int leftRow);
                        bool rightExists = rightIdMap.TryGetValue(id, out int rightRow);

                        if (leftExists && !rightExists)
                        {
                            _leftDiffRows.Add(leftRow);
                            _leftDeletedRows.Add(leftRow);
                            for (int c = 0; c < leftData.Columns.Count; c++)
                                _leftDiffCells.Add(EncodeDiffCell(leftRow, c));
                        }
                        else if (!leftExists && rightExists)
                        {
                            _rightDiffRows.Add(rightRow);
                            _rightAddedRows.Add(rightRow);
                            for (int c = 0; c < rightData.Columns.Count; c++)
                                _rightDiffCells.Add(EncodeDiffCell(rightRow, c));
                        }
                        else
                        {
                            bool rowHasDiff = false;
                            var leftDiffCols = new HashSet<int>();
                            var rightDiffCols = new HashSet<int>();

                            for (int col = 0; col < maxCols; col++)
                            {
                                string? leftVal = (col < leftData.Columns.Count)
                                    ? leftData.Rows[leftRow][col]?.ToString() : null;
                                string? rightVal = (col < rightData.Columns.Count)
                                    ? rightData.Rows[rightRow][col]?.ToString() : null;

                                if (leftVal != rightVal)
                                {
                                    rowHasDiff = true;
                                    leftDiffCols.Add(col);
                                    rightDiffCols.Add(col);
                                }
                            }

                            if (rowHasDiff)
                            {
                                _leftDiffRows.Add(leftRow);
                                foreach (var c in leftDiffCols)
                                    _leftDiffCells.Add(EncodeDiffCell(leftRow, c));
                                _rightDiffRows.Add(rightRow);
                                foreach (var c in rightDiffCols)
                                    _rightDiffCells.Add(EncodeDiffCell(rightRow, c));
                            }
                        }
                    }
                }
                else
                {
                    int maxRows = Math.Max(leftData.Rows.Count, rightData.Rows.Count);

                    for (int row = dataStartRow; row < maxRows; row++)
                    {
                        bool rowHasDiff = false;
                        HashSet<int> leftDiffCols = new();
                        HashSet<int> rightDiffCols = new();

                        for (int col = 0; col < maxCols; col++)
                        {
                            string? leftVal = (row < leftData.Rows.Count && col < leftData.Columns.Count)
                                ? leftData.Rows[row][col]?.ToString() : null;
                            string? rightVal = (row < rightData.Rows.Count && col < rightData.Columns.Count)
                                ? rightData.Rows[row][col]?.ToString() : null;

                            if (leftVal != rightVal)
                            {
                                rowHasDiff = true;
                                if (row < leftData.Rows.Count) leftDiffCols.Add(col);
                                if (row < rightData.Rows.Count) rightDiffCols.Add(col);
                            }
                        }

                        if (rowHasDiff)
                        {
                            if (row < leftData.Rows.Count)
                            {
                                _leftDiffRows.Add(row);
                                foreach (var c in leftDiffCols)
                                    _leftDiffCells.Add(EncodeDiffCell(row, c));
                            }
                            if (row < rightData.Rows.Count)
                            {
                                _rightDiffRows.Add(row);
                                foreach (var c in rightDiffCols)
                                    _rightDiffCells.Add(EncodeDiffCell(row, c));
                            }
                        }
                    }
                }
            });

            _diffRowCount = _leftDiffRows.Count + _rightDiffRows.Count;
            _diffComputed = true;
        }

        // ==================== ID列检测 ====================
        private bool DetectIdColumn()
        {
            if (_uniqueColumnIndex >= 0)
            {
                _idColumnIndex = _uniqueColumnIndex;
                return true;
            }
            _idColumnIndex = 0;
            return true;
        }

        // ==================== 构建对齐后的 FileTableData（ID对齐模式） ====================
        private (FileTableData leftAligned, FileTableData rightAligned) BuildAlignedTables(
            FileTableData leftFd, FileTableData rightFd,
            DataTable leftData, DataTable rightData)
        {
            int dataStartRow = _frozenRows;
            int idCol = _idColumnIndex;

            var (leftIdMap, leftSkipped) = BuildIdRowMap(leftFd, dataStartRow, idCol);
            var (rightIdMap, rightSkipped) = BuildIdRowMap(rightFd, dataStartRow, idCol);
            _idAlignSkippedRows = leftSkipped + rightSkipped;

            var leftAligned = new FileTableData();
            var rightAligned = new FileTableData();

            for (int c = 0; c < leftData.Columns.Count; c++)
                leftAligned.ColumnNames.Add(leftData.Columns[c].ColumnName);
            for (int c = 0; c < rightData.Columns.Count; c++)
                rightAligned.ColumnNames.Add(rightData.Columns[c].ColumnName);

            for (int i = 0; i < leftFd.Rows.Count; i++)
            {
                if (leftFd.Rows[i].OriginalRowIndex < dataStartRow)
                    leftAligned.Rows.Add(CloneRow(leftFd.Rows[i], leftFd.ColumnNames.Count));
            }
            for (int i = 0; i < rightFd.Rows.Count; i++)
            {
                if (rightFd.Rows[i].OriginalRowIndex < dataStartRow)
                    rightAligned.Rows.Add(CloneRow(rightFd.Rows[i], rightFd.ColumnNames.Count));
            }

            var idComparison = BuildIdComparison(leftIdMap.Keys.Concat(rightIdMap.Keys));
            var leftIdsOrdered = SortIds(leftIdMap.Keys, idComparison);
            var rightIdsOrdered = SortIds(rightIdMap.Keys, idComparison);
            var allIdsOrdered = MergeOrderedIds(leftIdsOrdered, rightIdsOrdered, idComparison);

            int colCount = Math.Max(leftData.Columns.Count, rightData.Columns.Count);

            foreach (var id in allIdsOrdered)
            {
                bool leftHas = leftIdMap.ContainsKey(id);
                bool rightHas = rightIdMap.ContainsKey(id);

                if (leftHas && rightHas)
                {
                    leftAligned.Rows.Add(CloneRow(leftFd.Rows[leftIdMap[id]], colCount));
                    rightAligned.Rows.Add(CloneRow(rightFd.Rows[rightIdMap[id]], colCount));
                }
                else if (leftHas)
                {
                    var leftRow = CloneRow(leftFd.Rows[leftIdMap[id]], colCount);
                    leftRow.DiffType = DiffRowType.Deleted;
                    leftRow.IsDiffRow = true;
                    leftAligned.Rows.Add(leftRow);
                    rightAligned.Rows.Add(CreateBlankRow(leftFd.Rows[leftIdMap[id]].OriginalRowIndex, colCount, DiffRowType.Deleted));
                }
                else
                {
                    leftAligned.Rows.Add(CreateBlankRow(rightFd.Rows[rightIdMap[id]].OriginalRowIndex, colCount, DiffRowType.Added));
                    var rightRow = CloneRow(rightFd.Rows[rightIdMap[id]], colCount);
                    rightRow.DiffType = DiffRowType.Added;
                    rightRow.IsDiffRow = true;
                    rightAligned.Rows.Add(rightRow);
                }
            }

            return (leftAligned, rightAligned);
        }

        /// <summary>构建左右 ID 共用的全序比较器：全部 ID 可解析为整数时按数值排序，否则按字典序（忽略大小写）。</summary>
        internal static Comparison<string> BuildIdComparison(IEnumerable<string> allIds)
        {
            var ids = allIds.ToList();
            bool numeric = ids.Count > 0 && ids.All(id => int.TryParse(id, out _));
            return (a, b) =>
            {
                int cmp;
                if (numeric && int.TryParse(a, out int na) && int.TryParse(b, out int nb))
                    cmp = na.CompareTo(nb);
                else
                    cmp = string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
                if (cmp != 0) return cmp;
                return string.Compare(a, b, StringComparison.Ordinal);
            };
        }

        internal static List<string> SortIds(IEnumerable<string> ids, Comparison<string> comparison)
        {
            var list = ids.ToList();
            list.Sort(comparison);
            return list;
        }

        internal static List<string> MergeOrderedIds(
            List<string> left, List<string> right, Comparison<string> comparison)
        {
            var merged = new List<string>();
            int lp = 0, rp = 0;
            while (lp < left.Count || rp < right.Count)
            {
                if (lp >= left.Count)
                    merged.Add(right[rp++]);
                else if (rp >= right.Count)
                    merged.Add(left[lp++]);
                else
                {
                    int cmp = comparison(left[lp], right[rp]);
                    if (cmp == 0) { merged.Add(left[lp]); lp++; rp++; }
                    else if (cmp < 0) merged.Add(left[lp++]);
                    else merged.Add(right[rp++]);
                }
            }
            return merged;
        }

        internal static long EncodeDiffCell(int row, int col) => ((long)row << 16) | col;

        internal static (Dictionary<string, int> map, int skipped) BuildIdRowMap(
            FileTableData fd, int dataStartRow, int idCol)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int skipped = 0;
            for (int i = 0; i < fd.Rows.Count; i++)
            {
                var row = fd.Rows[i];
                if (row.OriginalRowIndex < dataStartRow) continue;
                string? id = idCol < row.Cells.Count ? row.Cells[idCol]?.Trim() : null;
                if (string.IsNullOrEmpty(id) || map.ContainsKey(id)) { skipped++; continue; }
                map[id] = i;
            }
            return (map, skipped);
        }

        internal static bool IsIdAlignUsable(bool useIdAlign, int idColumnIndex, int leftColCount, int rightColCount)
            => useIdAlign && idColumnIndex >= 0 && idColumnIndex < leftColCount && idColumnIndex < rightColCount;

        internal static int? ClampSyncScrollIndex(int index, int targetRowCount)
        {
            if (targetRowCount <= 0 || index < 0) return null;
            return Math.Min(index, targetRowCount - 1);
        }

        private static TableRow CloneRow(TableRow src, int colCount)
        {
            var row = new TableRow
            {
                OriginalRowIndex = src.OriginalRowIndex,
                PhysicalStartLine = src.PhysicalStartLine,
                PhysicalEndLine = src.PhysicalEndLine,
                IsDiffRow = src.IsDiffRow,
                DiffType = src.DiffType,
                IsBlankRow = src.IsBlankRow,
                DiffColumns = src.DiffColumns != null ? new HashSet<int>(src.DiffColumns) : null
            };
            for (int i = 0; i < colCount; i++)
                row.Cells.Add(i < src.Cells.Count ? src.Cells[i] : "");
            return row;
        }

        private static TableRow CreateBlankRow(int originalRowIndex, int colCount, DiffRowType oppositeDiffType)
        {
            var row = new TableRow
            {
                OriginalRowIndex = -1,
                IsDiffRow = false,
                DiffType = oppositeDiffType,
                IsBlankRow = true
            };
            for (int i = 0; i < colCount; i++)
                row.Cells.Add("");
            return row;
        }

        // ==================== 构建投影后的 FileTableData（列显隐 + 差异行筛选） ====================
        private FileTableData BuildProjectedFileData(FileTableData source, List<int> visibleCols, bool diffOnly)
        {
            var projected = new FileTableData();

            foreach (var colIdx in visibleCols)
            {
                if (colIdx < source.ColumnNames.Count)
                    projected.ColumnNames.Add(source.ColumnNames[colIdx]);
                else
                    projected.ColumnNames.Add($"Col{colIdx}");
            }

            foreach (var row in source.Rows)
            {
                bool isFrozenRow = row.OriginalRowIndex < _frozenRows && row.OriginalRowIndex >= 0;
                if (isFrozenRow || row.IsBlankRow)
                {
                    projected.Rows.Add(ProjectRow(row, visibleCols));
                    continue;
                }

                if (diffOnly && !row.IsDiffRow)
                    continue;

                projected.Rows.Add(ProjectRow(row, visibleCols));
            }

            return projected;
        }

        private static TableRow ProjectRow(TableRow row, List<int> visibleCols)
        {
            var projRow = new TableRow
            {
                OriginalRowIndex = row.OriginalRowIndex,
                PhysicalStartLine = row.PhysicalStartLine,
                PhysicalEndLine = row.PhysicalEndLine,
                IsDiffRow = row.IsDiffRow,
                DiffType = row.DiffType,
                IsBlankRow = row.IsBlankRow,
                DiffColumns = row.DiffColumns
            };
            foreach (var colIdx in visibleCols)
                projRow.Cells.Add(colIdx < row.Cells.Count ? row.Cells[colIdx] : "");
            return projRow;
        }

        private static DataTable BuildDataTableFromFileData(FileTableData fd)
        {
            var dt = new DataTable();
            foreach (var colName in fd.ColumnNames)
                dt.Columns.Add(colName, typeof(string));
            foreach (var row in fd.Rows)
            {
                var dr = dt.NewRow();
                for (int c = 0; c < Math.Min(row.Cells.Count, dt.Columns.Count); c++)
                    dr[c] = row.Cells[c];
                dt.Rows.Add(dr);
            }
            return dt;
        }

        private List<int> BuildRowIndexMap(FileTableData fd, out List<(DiffRowType diffType, bool isBlankRow)> rowProps)
        {
            var map = new List<int>();
            rowProps = new List<(DiffRowType, bool)>();
            // 跳过前 _frozenRows 行（固定行在内容区不显示）
            for (int i = _frozenRows; i < fd.Rows.Count; i++)
            {
                map.Add(fd.Rows[i].OriginalRowIndex);
                rowProps.Add((fd.Rows[i].DiffType, fd.Rows[i].IsBlankRow));
            }
            return map;
        }

        // ==================== 差异高亮 ====================
        private void ApplyDiffHighlight(TablePane? view, bool isLeft)
        {
            if (view == null) return;
            view.ExternalCellBackground = (rowIndex, col, selected) => DiffCellBrush(isLeft, rowIndex, col, selected);
            view.RefreshDiffColors();
        }

        /// <summary>逐格差异底色（对齐 WinForms OnDiffCellFormatting）：返回 null 表示该格不接管。</summary>
        private Brush? DiffCellBrush(bool isLeft, int rowIndex, int col, bool selected)
        {
            if (rowIndex < 0) return null;
            var rowProps = isLeft ? _leftRowProperties : _rightRowProperties;
            var rowMap = isLeft ? _leftRowToOriginalIndex : _rightRowToOriginalIndex;
            var diffCells = isLeft ? _leftDiffCells : _rightDiffCells;
            var diffRows = isLeft ? _leftDiffRows : _rightDiffRows;

            if (rowIndex >= rowProps.Count) return null;
            var (diffType, isBlankRow) = rowProps[rowIndex];

            if (isBlankRow)
            {
                if (diffType == DiffRowType.Deleted)
                    return selected ? Brush(Theme.CellTint(Color.FromRgb(250, 200, 196))) : Brush(Theme.CellTint(Color.FromRgb(253, 235, 233)));
                if (diffType == DiffRowType.Added)
                    return selected ? Brush(Theme.CellTint(Color.FromRgb(215, 240, 228))) : Brush(Theme.CellTint(Color.FromRgb(232, 250, 240)));
                return selected ? Brush(Theme.P.Hover) : Brush(Theme.P.Surface);
            }

            if (diffType == DiffRowType.Deleted)
                return selected ? Brush(Theme.CellTint(Color.FromRgb(246, 195, 190))) : Brush(Theme.CellTint(Color.FromRgb(250, 219, 216)));

            if (diffType == DiffRowType.Added)
                return selected ? Brush(Theme.CellTint(Color.FromRgb(190, 235, 210))) : Brush(Theme.CellTint(Color.FromRgb(213, 245, 227)));

            if (diffType != DiffRowType.Modified && diffType != DiffRowType.None) return null;

            if (rowIndex >= rowMap.Count) return null;
            int originalRow = rowMap[rowIndex];
            if (!diffRows.Contains(originalRow)) return null;

            // 投影后的表格只含可见列，列号要经原始列映射还原，否则隐藏列会让差异格错位
            var colMap = isLeft ? _leftColToOriginalIndex : _rightColToOriginalIndex;
            int originalCol = col >= 0 && col < colMap.Count ? colMap[col] : col;
            long cellKey = EncodeDiffCell(originalRow, originalCol);
            bool isDiffCell = diffCells.Contains(cellKey);
            if (isDiffCell)
                return selected ? Brush(Theme.CellTint(Color.FromRgb(255, 170, 170))) : Brush(Theme.CellTint(Color.FromRgb(255, 200, 200)));
            return selected ? Brush(Theme.CellTint(Color.FromRgb(250, 245, 190))) : Brush(Theme.CellTint(Color.FromRgb(255, 253, 220)));
        }

        // ==================== 滚动同步 ====================
        private void SetupSyncScroll()
        {
            HookScroll(_leftView, OnLeftGridScroll);
            HookScroll(_rightView, OnRightGridScroll);
        }

        private static void HookScroll(TablePane? pane, ScrollChangedEventHandler handler)
        {
            if (pane == null) return;
            pane.RemoveHandler(ScrollViewer.ScrollChangedEvent, handler);
            pane.AddHandler(ScrollViewer.ScrollChangedEvent, handler);
        }

        private void OnLeftGridScroll(object sender, ScrollChangedEventArgs e)
        {
            if (_syncingScroll) return;
            var leftSv = _leftView?.MainScroll;
            var rightSv = _rightView?.MainScroll;
            if (leftSv == null || rightSv == null) return;
            if (!ReferenceEquals(e.OriginalSource, leftSv)) return;

            _syncingScroll = true;
            try
            {
                if (Math.Abs(e.VerticalChange) > 0.0001)
                {
                    int idx = (int)Math.Round(leftSv.VerticalOffset);
                    int? target = ClampSyncScrollIndex(idx, _rightView!.ContentRowCount);
                    if (target.HasValue)
                        rightSv.ScrollToVerticalOffset(target.Value);
                }
                if (Math.Abs(e.HorizontalChange) > 0.0001)
                    rightSv.ScrollToHorizontalOffset(leftSv.HorizontalOffset);
            }
            finally { _syncingScroll = false; }
        }

        private void OnRightGridScroll(object sender, ScrollChangedEventArgs e)
        {
            if (_syncingScroll) return;
            var leftSv = _leftView?.MainScroll;
            var rightSv = _rightView?.MainScroll;
            if (leftSv == null || rightSv == null) return;
            if (!ReferenceEquals(e.OriginalSource, rightSv)) return;

            _syncingScroll = true;
            try
            {
                if (Math.Abs(e.VerticalChange) > 0.0001)
                {
                    int idx = (int)Math.Round(rightSv.VerticalOffset);
                    int? target = ClampSyncScrollIndex(idx, _leftView!.ContentRowCount);
                    if (target.HasValue)
                        leftSv.ScrollToVerticalOffset(target.Value);
                }
                if (Math.Abs(e.HorizontalChange) > 0.0001)
                    leftSv.ScrollToHorizontalOffset(rightSv.HorizontalOffset);
            }
            finally { _syncingScroll = false; }
        }
    }
}
