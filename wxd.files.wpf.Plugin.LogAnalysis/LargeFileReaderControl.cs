using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace wxd.files.wpf.Plugin.LogAnalysis
{
    /// <summary>
    /// 日志分析阅读器控件（对齐 WinForms LargeFileReaderControl）：
    /// 虚拟行视图 + 后台行索引 + 全文搜索/导航/导出/反向导出 + 详情弹窗/格式化/切割。
    /// </summary>
    public partial class LargeFileReaderControl : UserControl
    {
        private Button _btnOpenFile = null!, _btnGotoLine = null!, _btnClearCache = null!;
        private Grid _fldGoto = null!;
        private TextBox _txtGotoLine = null!, _txtContext = null!, _txtDetail = null!;
        private TextBlock _lblGotoPlaceholder = null!;
        private ComboBox _cboSearch = null!;
        private CheckBox _chkCaseSensitive = null!, _chkRegex = null!;
        private Button _btnExport = null!, _btnReverseExport = null!, _btnCancelExport = null!;
        private ThemeSegmented _segNav = null!;
        private TextBlock _lblStatus = null!;
        private TextBlock _lblContextLines = null!;
        private Border _toolHost = null!;
        private Canvas _toolPanel = null!;
        private Border _detailHost = null!;
        private LogLineListView _lstContent = null!;
        private Border _statusBar = null!;
        private TextBlock _lblFileModify = null!, _lblFileSize = null!, _lblFileLines = null!;
        private TextBlock _lblCacheSize = null!, _lblSearchPos = null!, _lblCurLine = null!;
        private DispatcherTimer _timer = null!, _timerScroll = null!;

        // 搜索状态
        private long _searchCurrentIndex = -1;
        private long _lastNavigatedMatchLine = -1;
        private CancellationTokenSource? _searchCts;
        private CancellationTokenSource? _exportCts;
        private int _exportRunning;
        private string _lastSearch = "";
        private bool _hasuserNavigated;
        private readonly LinkedList<KeyValuePair<string, SearchResultSet>> _recentSearches = new();
        private long _recentSearchesBytes;
        private const long MaxRecentSearchesBytes = 800L * 1024 * 1024;
        private const int MaxRecentSearchesCount = 5;

        private string? _filePath;
        private long _fileLength;
        private volatile long[]? _lineOffsets;
        private volatile bool _indexReady;
        private volatile bool _cancel;
        private const int CHUNK = 4 * 1024 * 1024;
        private const int DISPLAY_LINE_LIMIT = 8 * 1024;
        private const int FULL_LINE_LIMIT = 64 * 1024 * 1024;
        private const int DETAIL_LINE_LIMIT = 256 * 1024;
        private const int MAX_SCROLL_RANGE = 10 * 1024 * 1024;
        private const int TAIL_EMPTY_LINES = 2;
        private const long SPLIT_LINE_THRESHOLD = 1_000_000_000L;
        private const long SPLIT_LINES_PER_FILE = 500_000_000L;
        private long _idxCount;
        private long _indexBytesDone;
        private int _lastIndexPct = -1;

        private const long BLOCK_SIZE = 100L * 1024 * 1024;
        private const int MAX_BLOCK_COUNT = 128;
        private const int MAX_PARALLEL = 4;
        private const int BACK_SEARCH_STEP = 64 * 1024;
        private int _blockCount;
        private readonly ConcurrentDictionary<int, BlockIndexResult> _blockResults = new();
        private CancellationTokenSource? _indexCts;
        private long _partialMaxLine;
        private long _longestLineOffset = -1;
        private long _longestLineBytes;
        private const long ParallelSearchLineThreshold = 50_000;
        private const int SearchSegmentLines = 65_536;
        private int _searchProgressQueued;
        private int _autoJumpTried;
        private const long AutoJumpProximityLines = 1_000;

        private sealed class BlockIndexResult
        {
            public List<long> LineStarts = null!;
            public long MaxLineLen;
            public long MaxLineOffset;
        }

        private FileStream? _readStream;
        private Task? _indexTask;
        /// <summary>关闭时释放的索引超过这个大小才强制回收（小文件交给 GC 自己处理，不制造无谓停顿）。</summary>
        private const long ReleaseMemoryThresholdBytes = 8L * 1024 * 1024;
        private readonly object _readLock = new();
        private readonly ConcurrentDictionary<int, string> _cache = new();
        private volatile int _cS = -1, _cE = -1;

        public string? FilePath => _filePath;
        public event EventHandler? FileClosed;
        public event EventHandler? FileExported;

        private Window? OwnerWindow => Window.GetWindow(this);
        private bool _themeHooked;

        public LargeFileReaderControl()
        {
            BuildUi();
            ApplyTheme();
            Loaded += (_, _) =>
            {
                if (!_themeHooked) { _themeHooked = true; Theme.Changed += OnThemeChanged; }
                ApplyTheme();
            };
            Unloaded += (_, _) =>
            {
                if (_themeHooked) { _themeHooked = false; Theme.Changed -= OnThemeChanged; }
            };
            try { RefreshSearchHistory(); } catch { }
        }

        private void OnThemeChanged()
        {
            if (!Dispatcher.CheckAccess())
            {
                try { Dispatcher.BeginInvoke(new Action(ApplyTheme)); } catch { }
                return;
            }
            ApplyTheme();
        }

        private static Style StyleOf(string key) => (Style)System.Windows.Application.Current.Resources[key];

        private static void Ref(FrameworkElement el, DependencyProperty prop, string key)
        {
            if (el is FrameworkElement fe) fe.SetResourceReference(prop, key);
        }

        private TextBlock MakeCaptionLabel(string text, bool muted = true)
        {
            var tb = new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 16, 0)
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, muted ? "Tk.Muted" : "Tk.Text");
            tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            return tb;
        }

        private static Border MakeChromeBar(UIElement child, bool topBorder)
        {
            var b = new Border
            {
                BorderThickness = topBorder ? new Thickness(0, 1, 0, 0) : new Thickness(0, 0, 0, 1),
                Child = child
            };
            b.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            b.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            return b;
        }

        private void BuildUi()
        {
            var root = new DockPanel();

            // ===== 底部状态栏 =====
            _lblFileModify = MakeCaptionLabel("最后修改：-");
            _lblFileSize = MakeCaptionLabel("大小：-");
            _lblFileLines = MakeCaptionLabel("行数：-");
            _lblCacheSize = MakeCaptionLabel("缓存：0B");
            _lblSearchPos = MakeCaptionLabel("");
            _lblCurLine = MakeCaptionLabel("行：1");
            var statusFlow = new StackPanel { Orientation = Orientation.Horizontal };
            statusFlow.Children.Add(_lblFileModify);
            statusFlow.Children.Add(_lblFileSize);
            statusFlow.Children.Add(_lblCacheSize);
            statusFlow.Children.Add(_lblCurLine);
            statusFlow.Children.Add(_lblFileLines);
            statusFlow.Children.Add(_lblSearchPos);
            var statusWrap = new Border { Padding = new Thickness(8, 0, 8, 0), Child = statusFlow, ClipToBounds = true };
            _statusBar = MakeChromeBar(statusWrap, topBorder: true);
            _statusBar.Height = Theme.P.RowHeight;
            DockPanel.SetDock(_statusBar, Dock.Bottom);
            root.Children.Add(_statusBar);

            // ===== 选中行详情框 =====
            _txtDetail = new TextBox
            {
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                // TkInput 样式默认垂直居中；预览框要像 WinForms 多行 TextBox 一样从左上角开始排并自动换行
                VerticalContentAlignment = VerticalAlignment.Top,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                TextAlignment = TextAlignment.Left,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(4, 2, 4, 2),
                Style = StyleOf("TkInput")
            };
            _txtDetail.SetResourceReference(Control.FontFamilyProperty, "Tk.FontCode");
            _txtDetail.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeCode");
            _txtDetail.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _txtDetail.SetResourceReference(TextBoxBase.SelectionBrushProperty, "Tk.Selection");
            _txtDetail.SetResourceReference(TextBoxBase.SelectionTextBrushProperty, "Tk.SelectionText");
            ToolTipService.SetInitialShowDelay(_txtDetail, 0);
            ToolTipService.SetShowDuration(_txtDetail, 30000);
            _detailHost = new Border
            {
                Height = 72,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Child = _txtDetail
            };
            _detailHost.SetResourceReference(Border.BackgroundProperty, "Tk.DataSurface");
            _detailHost.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            DockPanel.SetDock(_detailHost, Dock.Bottom);

            // ===== 工具区 =====
            _toolPanel = new Canvas { ClipToBounds = true };
            _toolHost = MakeChromeBar(_toolPanel, topBorder: true);
            _toolHost.Padding = new Thickness(0, 1, 0, 0);
            _toolHost.Height = 88;
            _toolHost.SizeChanged += (_, _) => LayoutToolbar();
            DockPanel.SetDock(_toolHost, Dock.Bottom);
            root.Children.Add(_toolHost);

            // 停靠顺序（对齐 WinForms）：状态栏最底 → 工具区 → 详情框 → 列表填满剩余
            root.Children.Add(_detailHost);

            CreateToolbarControls();

            // ===== 行列表 =====
            _lstContent = new LogLineListView();
            _lstContent.GetLineText = idx => _cache.TryGetValue((int)idx, out var v) ? v : ReadLine(idx);
            _lstContent.SelectedIndexChanged += (_, _) =>
            {
                try { UpdateDetail(); } catch { }
                try { RefreshCurLineLabel(); } catch { }
            };
            _lstContent.ItemDoubleClick += idx => _ = ShowDetailAsync(idx);
            _lstContent.VScrollChanged += (_, _) => UpdateScrollPos();
            root.Children.Add(_lstContent);

            Content = root;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _timer.Tick += (_, _) => Tick();
            _timerScroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _timerScroll.Tick += (_, _) => UpdateScrollPos();
        }

        private Grid MakeFieldHost(out TextBox edit, out TextBlock placeholder, string phText, out Grid host)
        {
            edit = new TextBox { Style = StyleOf("TkInput"), MinHeight = 0 };
            placeholder = new TextBlock
            {
                Text = phText,
                IsHitTestVisible = false,
                Margin = new Thickness(7, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            placeholder.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            placeholder.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            host = new Grid();
            host.Children.Add(edit);
            host.Children.Add(placeholder);
            var editRef = edit;
            var phRef = placeholder;
            edit.TextChanged += (_, _) => phRef.Visibility =
                string.IsNullOrEmpty(editRef.Text) ? Visibility.Visible : Visibility.Collapsed;
            return host;
        }

        private void CreateToolbarControls()
        {
            _btnOpenFile = new Button { Content = "打开文件", Style = StyleOf("TkButton"), Cursor = Cursors.Hand };
            _btnOpenFile.Click += (_, _) => OnOpen();
            _btnClearCache = new Button { Content = "清理缓存", Style = StyleOf("TkGhostButton"), Cursor = Cursors.Hand };
            _btnClearCache.Click += (_, _) => OnClearCache();

            Grid gotoHost = MakeFieldHost(out _txtGotoLine, out _lblGotoPlaceholder, "跳转到行号", out _fldGoto);
            _txtGotoLine.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { OnGoto(); e.Handled = true; }
            };
            _btnGotoLine = new Button { Content = "跳转", Style = StyleOf("TkGhostButton"), Cursor = Cursors.Hand };
            _btnGotoLine.Click += (_, _) => OnGoto();

            _lblStatus = new TextBlock
            {
                Text = "请打开一个文本文件",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblStatus.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            _lblStatus.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");

            _cboSearch = new ComboBox
            {
                Style = StyleOf("TkCombo"),
                IsEditable = true,
                IsTextSearchEnabled = false,
                StaysOpenOnEdit = true
            };
            TextSearch.SetTextPath(_cboSearch, "Keyword");
            _cboSearch.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { OnSearch(); e.Handled = true; }
            };
            _cboSearch.SelectionChanged += OnSearchHistorySelected;

            _chkCaseSensitive = new CheckBox { Content = "Aa", Style = StyleOf("TkCheck"), VerticalContentAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            _chkRegex = new CheckBox { Content = ".*", Style = StyleOf("TkCheck"), VerticalContentAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };

            _segNav = new ThemeSegmented { Items = new[] { "|<", "上一个", "下一个", ">|" } };
            _segNav.SegmentClicked += i =>
            {
                switch (i)
                {
                    case 0: OnSearchFirst(); break;
                    case 1: OnSearchPrev(); break;
                    case 2: OnSearchNext(); break;
                    case 3: OnSearchLast(); break;
                }
            };

            _btnExport = new Button { Content = "导出结果", Style = StyleOf("TkGhostButton"), Cursor = Cursors.Hand };
            _btnExport.Click += (_, _) => OnExport();
            _btnReverseExport = new Button { Content = "反向导出", Style = StyleOf("TkGhostButton"), Cursor = Cursors.Hand };
            _btnReverseExport.Click += (_, _) => OnReverseExport();
            _btnCancelExport = new Button { Content = "取消", Style = StyleOf("TkGhostButton"), Cursor = Cursors.Hand, Visibility = Visibility.Collapsed };
            _btnCancelExport.Click += (_, _) => OnCancelExport();

            _lblContextLines = new TextBlock { Text = "上下行", VerticalAlignment = VerticalAlignment.Center };
            _lblContextLines.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblContextLines.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            _lblContextLines.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");

            _txtContext = new TextBox { Text = "0", Style = StyleOf("TkInput"), MinHeight = 0 };
            _txtContext.PreviewTextInput += (_, e) =>
            {
                foreach (char c in e.Text) if (!char.IsDigit(c)) { e.Handled = true; return; }
            };
            _txtContext.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Up) { StepContextLines(1); e.Handled = true; }
                else if (e.Key == Key.Down) { StepContextLines(-1); e.Handled = true; }
            };
            _txtContext.PreviewMouseWheel += (_, e) =>
            {
                StepContextLines(e.Delta > 0 ? 1 : -1);
                e.Handled = true;
            };

            _toolPanel.Children.Add(_btnOpenFile);
            _toolPanel.Children.Add(_btnClearCache);
            _toolPanel.Children.Add(_fldGoto);
            _toolPanel.Children.Add(_btnGotoLine);
            _toolPanel.Children.Add(_lblStatus);
            _toolPanel.Children.Add(_cboSearch);
            _toolPanel.Children.Add(_chkCaseSensitive);
            _toolPanel.Children.Add(_chkRegex);
            _toolPanel.Children.Add(_segNav);
            _toolPanel.Children.Add(_lblContextLines);
            _toolPanel.Children.Add(_txtContext);
            _toolPanel.Children.Add(_btnExport);
            _toolPanel.Children.Add(_btnReverseExport);
            _toolPanel.Children.Add(_btnCancelExport);

            LayoutToolbar();
        }

        // ==================== 工具区布局（对齐 WinForms LayoutToolbar） ====================

        private static double MeasureText(string text, FontFamily family, double size)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            try
            {
                var tf = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                var ft = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, tf, size, Brushes.Black, 1.0);
                return Math.Ceiling(ft.WidthIncludingTrailingWhitespace);
            }
            catch { return 0; }
        }

        // TkButton 水平内边距 12×2 + 边框 2 + 字体渲染余量，避免按钮文字末尾被裁掉
        private static double FitWidth(string text) => Math.Max(52, MeasureText(text, Theme.Ui, Theme.BodySize) + 30);

        private static void Place(Canvas canvas, UIElement el, double x, double y, double? width = null, double? height = null)
        {
            if (el is FrameworkElement fe)
            {
                if (width.HasValue) fe.Width = width.Value;
                if (height.HasValue) fe.Height = height.Value;
                fe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            }
            Canvas.SetLeft(el, x);
            Canvas.SetTop(el, y);
        }

        private void LayoutToolbar()
        {
            if (_toolPanel == null) return;
            int margin = 10, gap = 6, group = 14;
            const int searchMin = 220;
            const int statusMin = 140;
            const int rowPad = 4;
            int rowH = Theme.P.ButtonHeight;
            double availW = _toolHost.ActualWidth > 0 ? _toolHost.ActualWidth : 900;
            int w = Math.Max(360, (int)availW - margin * 2);
            int y1 = rowPad;

            double wOpen = FitWidth("打开文件");
            double wClear = FitWidth("清理缓存");
            double wGoto = FitWidth("跳转");
            int wCtx = 64;
            double wExport = FitWidth("导出结果");
            double wReverse = FitWidth("反向导出");
            double flagsW = CheckWidth("Aa") + 2 + CheckWidth(".*");
            double labelCtxW = MeasureText("上下行", Theme.Ui, Theme.CaptionSize);
            double ctxW = labelCtxW + 4 + wCtx;
            double expW = wExport + gap + wReverse;
            double leftRow1 = wOpen + gap + wClear + group + 130 + gap + wGoto;
            double rightRow1 = ctxW + group + expW;

            double x = margin;
            Place(_toolPanel, _btnOpenFile, x, y1, wOpen, rowH); x += wOpen + gap;
            Place(_toolPanel, _btnClearCache, x, y1, wClear, rowH); x += wClear + group;
            Place(_toolPanel, _fldGoto, x, y1, 130, rowH); x += 130 + gap;
            Place(_toolPanel, _btnGotoLine, x, y1, wGoto, rowH);

            bool splitRight = w - leftRow1 - rightRow1 >= group * 2 + statusMin;
            double statusW = MeasureText(_lblStatus.Text, Theme.Ui, Theme.CaptionSize) + 2;
            bool exporting = _btnCancelExport.Visibility == Visibility.Visible;
            double cancelW = exporting ? FitWidth("取消") : 0;
            double leadW = exporting ? cancelW + gap : 0;
            double statusX = splitRight ? x + wGoto + group : margin + w - statusW - leadW;
            double statusLimit = splitRight ? margin + w - rightRow1 - group : margin + w;
            if (exporting)
                Place(_toolPanel, _btnCancelExport, statusX, y1, cancelW, rowH);
            bool showStatus = statusX + leadW + statusW <= statusLimit;
            _lblStatus.Visibility = showStatus ? Visibility.Visible : Visibility.Collapsed;
            if (showStatus)
                Place(_toolPanel, _lblStatus, statusX + leadW, y1 + (rowH - 16) / 2.0, statusW, 16);

            double navTailW;
            {
                _segNav.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                navTailW = gap + flagsW + group + _segNav.DesiredSize.Width;
            }
            double fullTailW = navTailW + group + ctxW + group + expW;
            int y2 = y1 + rowH + gap;
            int y = y2;

            x = margin;
            bool fold = !splitRight && w < searchMin + fullTailW;
            bool navFold = w < searchMin + navTailW;
            double searchW = navFold ? w : Math.Max(searchMin, w - (fold || splitRight ? navTailW : fullTailW));
            int navRowY = navFold ? y2 + rowH + gap : y2;
            double navX = navFold ? margin + w - (flagsW + group + _segNav.DesiredSize.Width) : margin + searchW + gap;
            Place(_toolPanel, _cboSearch, x, y2, searchW, rowH);
            x = navX;
            double chkW1 = CheckWidth("Aa"), chkW2 = CheckWidth(".*");
            Place(_toolPanel, _chkCaseSensitive, x, navRowY + (rowH - 18) / 2.0, chkW1, 18);
            x += chkW1 + 2;
            Place(_toolPanel, _chkRegex, x, navRowY + (rowH - 18) / 2.0, chkW2, 18);
            x += chkW2 + group;
            Place(_toolPanel, _segNav, x, navRowY + (rowH - _segNav.DesiredSize.Height) / 2.0,
                _segNav.DesiredSize.Width, _segNav.DesiredSize.Height);

            if (splitRight)
            {
                double ex = margin + w - expW;
                Place(_toolPanel, _btnExport, ex, y1, wExport, rowH);
                Place(_toolPanel, _btnReverseExport, ex + wExport + gap, y1, wReverse, rowH);
                double cx = ex - group - ctxW;
                Place(_toolPanel, _lblContextLines, cx, y1 + (rowH - 16) / 2.0, labelCtxW, 16);
                Place(_toolPanel, _txtContext, cx + labelCtxW + 4, y1, wCtx, rowH);
            }
            else
            {
                if (fold || navFold) { y = navRowY + rowH + gap; x = margin; }
                else x = x - group; // nav right + group
                if (!fold && !navFold) x = margin + searchW + gap + flagsW + 2 + group + _segNav.DesiredSize.Width + group;

                Place(_toolPanel, _lblContextLines, x, y + (rowH - 16) / 2.0, labelCtxW, 16);
                x += labelCtxW + 4;
                Place(_toolPanel, _txtContext, x, y, wCtx, rowH);
                double ex = margin + w - expW;
                Place(_toolPanel, _btnExport, ex, y, wExport, rowH);
                Place(_toolPanel, _btnReverseExport, ex + wExport + gap, y, wReverse, rowH);
                y += rowH;
            }

            int lineY = splitRight ? y2 + rowH : y;
            int h = Math.Max(lineY, navFold ? navRowY + rowH : y2 + rowH) + rowPad;
            _toolHost.Height = h;
            _toolPanel.Height = h;
        }

        private static double CheckWidth(string text)
        {
            return 20 + MeasureText(text, Theme.Ui, Theme.BodySize);
        }

        private void StepContextLines(int delta)
        {
            int v = ContextLines + delta;
            _txtContext.Text = Math.Clamp(v, 0, 999).ToString();
        }

        private int ContextLines => int.TryParse(_txtContext.Text, out var v) ? Math.Clamp(v, 0, 999) : 0;

        public void ApplyTheme()
        {
            if (_statusBar == null) return;
            _statusBar.Height = Theme.P.RowHeight;
            _txtDetail.SetResourceReference(Control.FontFamilyProperty, "Tk.FontCode");
            _txtDetail.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeCode");
            _lstContent.ApplyTheme();
            LayoutToolbar();
        }

        // ==================== 打开文件 ====================

        private void OnOpen()
        {
            var d = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "文本文件|*.txt;*.log;*.csv;*.json;*.xml;*.cs;*.cpp;*.h;*.py;*.js|所有文件|*.*",
                CheckFileExists = true
            };
            if (d.ShowDialog(OwnerWindow) != true) return;
            Open(d.FileName);
        }

        public void Open(string path)
        {
            Cleanup();
            if (!File.Exists(path))
            {
                PostUi(() => Alert.ShowError(OwnerWindow, $"文件不存在: {path}", "错误"));
                return;
            }

            _filePath = path;
            _fileLength = new FileInfo(path).Length;
            _cancel = false; _indexReady = false; _idxCount = 0; _indexBytesDone = 0; _lastIndexPct = -1;
            _longestLineOffset = -1; _longestLineBytes = 0;
            _lstContent.SetMaxLineWidth(0);
            _lstContent.SetTotalLines(0);
            _lstContent.ClearSelection();

            try { FileCacheStore.CheckFileValid(path, _fileLength, File.GetLastWriteTime(path)); } catch { }

            try
            {
                var fi = new FileInfo(path);
                _lblFileModify.Text = $"最后修改：{fi.LastWriteTime:yyyy-MM-dd HH:mm:ss}";
                _lblFileSize.Text = $"大小：{FormatSize(_fileLength)}";
                _lblFileLines.Text = "行数：索引中...";
                _lblCacheSize.Text = "缓存：0B";
                _lblSearchPos.Text = "";
                _lblCurLine.Text = "行：1";
            }
            catch { }

            int loaded = 0;
            _readStream?.Dispose();
            _readStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, FileOptions.RandomAccess);

            try
            {
                var firstOffsets = new List<long> { 0 };
                var scanBuf = new byte[65536];
                long scanPos = 0;
                while (firstOffsets.Count <= 50 && scanPos < _fileLength)
                {
                    _readStream.Seek(scanPos, SeekOrigin.Begin);
                    int n = _readStream.Read(scanBuf, 0, scanBuf.Length);
                    if (n <= 0) break;
                    for (int i = 0; i < n; i++)
                    {
                        if (scanBuf[i] == GlobalConst.LfChar)
                        {
                            firstOffsets.Add(scanPos + i + 1);
                            if (firstOffsets.Count > 50) break;
                        }
                    }
                    scanPos += n;
                }
                if (firstOffsets.Count == 1 && _fileLength > 0) firstOffsets.Add(_fileLength);

                for (int idx = 0; idx < firstOffsets.Count - 1 && idx < 50; idx++)
                {
                    long s = firstOffsets[idx], e = firstOffsets[idx + 1];
                    int lineLen = (int)Math.Min(e - s, FULL_LINE_LIMIT);
                    if (lineLen <= 0) continue;
                    _readStream.Seek(s, SeekOrigin.Begin);
                    var lineBuf = new byte[lineLen];
                    int got = 0;
                    while (got < lineLen) { int r = _readStream.Read(lineBuf, got, lineLen - got); if (r <= 0) break; got += r; }
                    string fullText = got > 0
                        ? Encoding.UTF8.GetString(lineBuf, 0, got).TrimEnd(GlobalConst.CrChar, GlobalConst.LfChar)
                        : "";
                    _cache[idx] = TruncateLineText(fullText);
                    loaded++;
                }
            }
            catch { }

            _lstContent.SetTotalLines(Math.Max(loaded, 1));
            _cS = 0; _cE = loaded - 1;

            Status($"前 {loaded} 行已加载，正在构建索引...");
            _lblFileLines.Text = "行数：索引中...";
            _lstContent.InvalidateLineList();
            _timer.Start();
            _indexTask = Task.Run(() => BuildIndex());
        }

        // ==================== 索引构建 ====================

        private void BuildIndex()
        {
            try
            {
                _indexCts?.Cancel();
                _indexCts = new CancellationTokenSource();
                var token = _indexCts.Token;
                _blockCount = _fileLength <= BLOCK_SIZE ? 1 : (int)Math.Min((_fileLength + BLOCK_SIZE - 1) / BLOCK_SIZE, MAX_BLOCK_COUNT);
                if (_blockCount <= 1)
                {
                    BuildIndexSingleThread(token);
                    return;
                }

                var bounds = ComputeBlockBoundaries();
                _blockResults.Clear();
                _indexBytesDone = 0;
                _lastIndexPct = -1;
                _partialMaxLine = 0;
                var options = new ParallelOptions { MaxDegreeOfParallelism = MAX_PARALLEL, CancellationToken = token };
                try
                {
                    Parallel.For(0, _blockCount, options, blockId =>
                    {
                        if (_cancel) return;
                        var result = BuildBlockIndex(blockId, bounds[blockId].start, bounds[blockId].end, token);
                        // 关窗后不要再把块结果塞回控件：_blockResults 里的 List<long> 加起来就是整份索引
                        if (result == null || _cancel) return;
                        _blockResults[blockId] = result;
                        UpdatePartialIndex();
                    });
                }
                catch (OperationCanceledException) { _blockResults.Clear(); return; }
                if (_cancel) { _blockResults.Clear(); return; }
                _lineOffsets = MergeBlockResults();
                _idxCount = _lineOffsets.Length;
                _indexBytesDone = _fileLength;
                _indexReady = true;
            }
            catch (Exception ex)
            {
                _blockResults.Clear();
                ReportIndexFailure(ex);
            }
        }

        private void ReportIndexFailure(Exception ex)
        {
            _indexReady = false;
            string msg = ex.GetBaseException().Message;
            PostUi(() =>
            {
                _lblFileLines.Text = "行数：索引失败";
                Status("行索引构建失败");
                Alert.ShowError(OwnerWindow, $"行索引构建失败：{msg}", "错误");
            });
        }

        private void BuildIndexSingleThread(CancellationToken token)
        {
            try
            {
                var est = Math.Max(_fileLength / 40L, 1024L);
                if (est > int.MaxValue) est = int.MaxValue;
                var off = new List<long>((int)est) { 0 };
                using var fs = new FileStream(_filePath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, CHUNK, FileOptions.SequentialScan);
                var buf = new byte[CHUNK];
                long pos = 0; int n;
                long lineStart = 0;
                long maxLen = 0, maxOff = -1;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    if (_cancel || token.IsCancellationRequested) return;
                    for (int i = 0; i < n; i++, pos++)
                    {
                        if (buf[i] == GlobalConst.LfChar)
                        {
                            off.Add(pos + 1);
                            long lineLen = pos - lineStart;
                            if (lineLen > maxLen) { maxLen = lineLen; maxOff = lineStart; }
                            lineStart = pos + 1;
                        }
                    }
                    _idxCount = off.Count - 1;
                    Interlocked.Add(ref _indexBytesDone, n);
                }
                if (_fileLength > lineStart)
                {
                    long lineLen = _fileLength - lineStart;
                    if (lineLen > maxLen) { maxLen = lineLen; maxOff = lineStart; }
                }
                _longestLineOffset = maxOff;
                _longestLineBytes = maxLen;
                if (off.Count > 1 && off[off.Count - 1] >= _fileLength) off.RemoveAt(off.Count - 1);
                _lineOffsets = off.ToArray();
                _idxCount = _lineOffsets.Length;
                _indexBytesDone = _fileLength;
                _indexReady = true;
            }
            catch (Exception ex) { ReportIndexFailure(ex); }
        }

        private (long start, long end)[] ComputeBlockBoundaries()
        {
            var bounds = new (long, long)[_blockCount];
            long baseSize = _fileLength / _blockCount;
            long remainder = _fileLength % _blockCount;
            long acc = 0;
            for (int i = 0; i < _blockCount; i++)
            {
                long size = baseSize + (i < remainder ? 1 : 0);
                bounds[i] = (acc, acc + size);
                acc += size;
            }
            return bounds;
        }

        private long FindPrevNewlineEnd(long position, FileStream fs, out bool found)
            => FindPrevNewlineEndCore(fs, position, FULL_LINE_LIMIT, BACK_SEARCH_STEP,
                n => Interlocked.Add(ref _indexBytesDone, n), out found);

        internal static long FindPrevNewlineEndCore(Stream fs, long position, int maxBack, int step,
            Action<int>? onBytesRead, out bool found)
        {
            found = false;
            long back = Math.Min(position, maxBack);
            long searchStart = position - back;
            var buf = new byte[step];
            long chunkEnd = position;
            while (chunkEnd > searchStart)
            {
                long chunkStart = Math.Max(searchStart, chunkEnd - step);
                int need = (int)(chunkEnd - chunkStart);
                fs.Position = chunkStart;
                int got = 0;
                while (got < need) { int r = fs.Read(buf, got, need - got); if (r <= 0) break; got += r; }
                if (got > 0) onBytesRead?.Invoke(got);
                for (int i = got - 1; i >= 0; i--)
                {
                    if (buf[i] == GlobalConst.LfChar)
                    {
                        found = true;
                        return chunkStart + i + 1;
                    }
                }
                if (got < need) break;
                chunkEnd = chunkStart;
            }
            return searchStart;
        }

        private BlockIndexResult? BuildBlockIndex(int blockId, long blockStart, long blockEnd, CancellationToken token)
        {
            using var fs = new FileStream(_filePath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, FileOptions.SequentialScan);
            long firstLineStart = 0;
            bool addFirstLine = false;
            if (blockId > 0) firstLineStart = FindPrevNewlineEnd(blockStart, fs, out addFirstLine);
            var scan = ScanBlock(fs, firstLineStart, blockEnd, CHUNK, addFirstLine, token,
                n => Interlocked.Add(ref _indexBytesDone, n));
            if (scan == null) return null;
            return new BlockIndexResult
            {
                LineStarts = scan.Value.LineStarts,
                MaxLineLen = scan.Value.MaxLineLen,
                MaxLineOffset = scan.Value.MaxLineOffset
            };
        }

        internal struct BlockScanResult
        {
            public List<long> LineStarts;
            public long MaxLineLen;
            public long MaxLineOffset;
        }

        internal static BlockScanResult? ScanBlock(Stream fs, long firstLineStart, long blockEnd, int chunkSize,
            bool addFirstLineStart, CancellationToken token, Action<int>? onBytesRead = null)
        {
            var lineStarts = new List<long>();
            if (addFirstLineStart) lineStarts.Add(firstLineStart);
            fs.Position = firstLineStart;
            var buf = new byte[chunkSize];
            long pos = firstLineStart;
            long lineStart = firstLineStart;
            long maxLen = 0, maxOff = -1;
            while (pos < blockEnd)
            {
                if (token.IsCancellationRequested) return null;
                int toRead = (int)Math.Min(buf.Length, blockEnd - pos);
                int n = fs.Read(buf, 0, toRead);
                if (n <= 0) break;
                for (int i = 0; i < n; i++)
                {
                    if (buf[i] == GlobalConst.LfChar)
                    {
                        long nextLineStart = pos + i + 1;
                        long lineLen = pos + i - lineStart;
                        if (lineLen > maxLen) { maxLen = lineLen; maxOff = lineStart; }
                        if (nextLineStart < blockEnd) lineStarts.Add(nextLineStart);
                        lineStart = nextLineStart;
                    }
                }
                pos += n;
                onBytesRead?.Invoke(n);
            }
            if (pos > lineStart)
            {
                long lineLen = pos - lineStart;
                if (lineLen > maxLen) { maxLen = lineLen; maxOff = lineStart; }
            }
            return new BlockScanResult { LineStarts = lineStarts, MaxLineLen = maxLen, MaxLineOffset = maxOff };
        }

        private long[] MergeBlockResults()
        {
            long maxLen = 0, maxOff = -1;
            var perBlock = new List<long>?[_blockCount];
            for (int i = 0; i < _blockCount; i++)
            {
                if (!_blockResults.TryRemove(i, out var br)) continue;
                perBlock[i] = br.LineStarts;
                if (br.MaxLineLen > maxLen) { maxLen = br.MaxLineLen; maxOff = br.MaxLineOffset; }
            }
            _blockResults.Clear();
            _longestLineOffset = maxOff;
            _longestLineBytes = maxLen;
            return MergeBlockLineStarts(perBlock, _fileLength);
        }

        internal static long[] MergeBlockLineStarts(IReadOnlyList<List<long>?> perBlock, long fileLength)
        {
            long count = 1;
            for (int i = 0; i < perBlock.Count; i++)
                if (perBlock[i] != null) count += perBlock[i]!.Count;
            // 末尾那个等于文件长度的偏移不算一行：提前扣掉长度，填充时跳过，
            // 免得先分配 count 再 Array.Resize 整份拷一遍（1 亿行就是 800MB 的白拷，峰值直接翻倍）
            long last = -1;
            for (int i = perBlock.Count - 1; i >= 0; i--)
            {
                var starts = perBlock[i];
                if (starts == null || starts.Count == 0) continue;
                last = starts[starts.Count - 1];
                break;
            }
            if (last >= fileLength && count > 1) count--;
            var merged = new long[Math.Max(1, count)];
            int w = 1;
            for (int i = 0; i < perBlock.Count; i++)
            {
                var starts = perBlock[i];
                if (starts == null) continue;
                foreach (var off in starts)
                    if (off > merged[w - 1] && off < fileLength) merged[w++] = off;
            }
            // 正常情况下 w 已等于长度；有重复/乱序导致少写时才需要缩一下
            if (w < merged.Length) Array.Resize(ref merged, w);
            return merged;
        }

        private long CountContinuousBuiltLines()
        {
            long total = 1;
            for (int i = 0; i < _blockCount; i++)
            {
                if (!_blockResults.TryGetValue(i, out var br)) break;
                total += br.LineStarts.Count;
            }
            return total;
        }

        private void UpdatePartialIndex()
        {
            long continuous = CountContinuousBuiltLines();
            if (continuous <= _partialMaxLine) return;
            _partialMaxLine = continuous;
            _idxCount = continuous;
            PostUi(() =>
            {
                if (_indexReady) return;
                int newSize = (int)Math.Min(_partialMaxLine, int.MaxValue);
                if (newSize > _lstContent.TotalLines)
                {
                    _lstContent.SetTotalLines(newSize);
                    _lstContent.InvalidateLineList();
                }
            });
        }

        private void Tick()
        {
            if (_indexReady)
            {
                _timer.Stop();
                if (_lineOffsets != null && _lineOffsets.Length > SPLIT_LINE_THRESHOLD)
                {
                    CheckAndPromptSplit(_lineOffsets.Length);
                    return;
                }
                Status("");
                _lblFileLines.Text = $"行数：{_idxCount:N0}";
                RefreshCacheSizeStatus();
                _lstContent.SetTotalLines(_idxCount + TAIL_EMPTY_LINES);
                SetHorizontalScrollOnce();
                _timerScroll.Start();
                _lstContent.InvalidateLineList();
                return;
            }
            int pct = _fileLength <= 0 ? 0 : (int)Math.Min(99, _indexBytesDone * 100 / _fileLength);
            string scanned = $"{FormatSize(_indexBytesDone)} / {FormatSize(_fileLength)}";
            _lblFileLines.Text = _partialMaxLine > 0
                ? $"行数：已构建 {_partialMaxLine:N0} 行（扫描 {pct}%）"
                : $"行数：索引中 {pct}%（{scanned}）";
            if (pct != _lastIndexPct)
            {
                _lastIndexPct = pct;
                Status($"正在构建索引 {pct}%（{scanned}）");
            }
            RefreshCacheSizeStatus();
        }

        private void UpdateScrollPos()
        {
            try
            {
                RefreshCurLineLabel();
                RefreshCacheSizeStatus();
                EnsureVisibleCache();
            }
            catch { }
        }

        private void EnsureVisibleCache()
        {
            if (_filePath == null || _lineOffsets == null) return;
            int top = _lstContent.TopIndex;
            int visible = Math.Max(1, _lstContent.ViewportHeight / Math.Max(_lstContent.RowHeight, 1));
            int start = Math.Max(0, top - 5);
            int end = (int)Math.Min(_lstContent.TotalLines - 1, top + visible + 5);
            if (start > end) return;
            if (_cS >= 0 && start >= _cS && end <= _cE) return;
            for (int i = _cS; i <= _cE; i++) if (i < start || i > end) _cache.TryRemove(i, out _);
            for (int i = start; i <= end; i++) if (!_cache.ContainsKey(i)) _cache[i] = ReadLine(i);
            _cS = start; _cE = end;
        }

        private static string TruncateLineText(string fullText)
        {
            if (fullText.Length > DISPLAY_LINE_LIMIT)
                return fullText.Substring(0, DISPLAY_LINE_LIMIT) + "...更多";
            return fullText;
        }

        private void SetHorizontalScrollOnce()
        {
            try
            {
                int clientW = _lstContent.ViewportWidth;
                string? text = null;
                var off = _lineOffsets;
                if (off != null && _longestLineOffset >= 0)
                {
                    int idx = Array.BinarySearch(off, _longestLineOffset);
                    if (idx >= 0) text = ReadLine(idx);
                }
                if (text == null && !_cache.IsEmpty)
                {
                    var kv = _cache.OrderByDescending(p => p.Value?.Length ?? 0).FirstOrDefault();
                    text = kv.Value;
                }
                int maxW = clientW;
                if (!string.IsNullOrEmpty(text))
                {
                    double candidate = _lstContent.MeasureContentWidth(text) + 60;
                    if (candidate > 0) maxW = Math.Max(clientW, (int)Math.Ceiling(candidate));
                }
                maxW = Math.Min(maxW, MAX_SCROLL_RANGE);
                _lstContent.SetMaxLineWidth(maxW);
            }
            catch { }
        }

        private string ReadLine(long idx)
        {
            var off = _lineOffsets;
            if (off == null || _readStream == null || idx >= off.Length) return "";
            long s = off[idx], e = (idx + 1 < off.Length) ? off[idx + 1] : _fileLength;
            int lineLen = (int)Math.Min(e - s, FULL_LINE_LIMIT);
            if (lineLen <= 0) return "";
            lock (_readLock)
            {
                try
                {
                    _readStream.Seek(s, SeekOrigin.Begin);
                    var buf = new byte[lineLen]; int got = 0;
                    while (got < lineLen) { int r = _readStream.Read(buf, got, lineLen - got); if (r <= 0) break; got += r; }
                    string fullText = got > 0
                        ? Encoding.UTF8.GetString(buf, 0, got).TrimEnd(GlobalConst.CrChar, GlobalConst.LfChar)
                        : "";
                    return TruncateLineText(fullText);
                }
                catch { return "[err]"; }
            }
        }

        private string ReadLineWithStream(FileStream fs, long idx)
        {
            var off = _lineOffsets;
            if (off == null || idx >= off.Length) return "";
            long s = off[idx], e = (idx + 1 < off.Length) ? off[idx + 1] : _fileLength;
            int lineLen = (int)Math.Min(e - s, FULL_LINE_LIMIT);
            if (lineLen <= 0) return "";
            try
            {
                fs.Seek(s, SeekOrigin.Begin);
                var buf = new byte[lineLen]; int got = 0;
                while (got < lineLen) { int r = fs.Read(buf, got, lineLen - got); if (r <= 0) break; got += r; }
                string fullText = got > 0
                    ? Encoding.UTF8.GetString(buf, 0, got).TrimEnd(GlobalConst.CrChar, GlobalConst.LfChar)
                    : "";
                if (fullText.Length > DISPLAY_LINE_LIMIT)
                    return fullText.Substring(0, DISPLAY_LINE_LIMIT) + "...更多";
                return fullText;
            }
            catch { return ""; }
        }

        private static string? ReadLineForExport(FileStream fs, long[] offsets, long fileLength, long idx)
        {
            if ((ulong)idx >= (ulong)offsets.Length) return null;
            long s = offsets[idx];
            long e = idx + 1 < offsets.Length ? offsets[idx + 1] : fileLength;
            int lineLen = (int)Math.Min(e - s, FULL_LINE_LIMIT);
            if (lineLen <= 0) return "";
            try
            {
                fs.Seek(s, SeekOrigin.Begin);
                var buf = new byte[lineLen];
                int got = 0;
                while (got < lineLen)
                {
                    int r = fs.Read(buf, got, lineLen - got);
                    if (r <= 0) break;
                    got += r;
                }
                return got > 0
                    ? Encoding.UTF8.GetString(buf, 0, got).TrimEnd(GlobalConst.CrChar, GlobalConst.LfChar)
                    : "";
            }
            catch { return null; }
        }

        private string? ReadLineFull(long idx, out bool truncated)
        {
            truncated = false;
            var off = _lineOffsets;
            if (off == null || _readStream == null || idx >= off.Length) { return null; }
            long s = off[idx], e = (idx + 1 < off.Length) ? off[idx + 1] : _fileLength;
            long lineLen = e - s;
            if (lineLen <= 0) return null;
            if (lineLen > FULL_LINE_LIMIT) { truncated = true; lineLen = FULL_LINE_LIMIT; }
            int len = (int)lineLen;
            lock (_readLock)
            {
                try
                {
                    _readStream.Seek(s, SeekOrigin.Begin);
                    var buf = new byte[len]; int got = 0;
                    while (got < len) { int r = _readStream.Read(buf, got, len - got); if (r <= 0) break; got += r; }
                    return got > 0
                        ? Encoding.UTF8.GetString(buf, 0, got).TrimEnd(GlobalConst.CrChar, GlobalConst.LfChar)
                        : null;
                }
                catch { return null; }
            }
        }

        private void PostUi(Action action)
        {
            try
            {
                if (Dispatcher == null || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
                Dispatcher.BeginInvoke(action);
            }
            catch { }
        }

        private void Status(string s)
        {
            if (_lblStatus == null) return;
            PostUi(() =>
            {
                _lblStatus.Text = s;
                LayoutToolbar();
            });
        }

        internal static string FormatSize(long b)
        {
            string[] u = { "B", "KB", "MB", "GB", "TB" };
            double v = b; int o = 0;
            while (v >= 1024 && o < 4) { o++; v /= 1024; }
            return $"{v:0.##}{u[o]}";
        }

        private void RefreshCacheSizeStatus()
        {
            try
            {
                long bytes = string.IsNullOrEmpty(_filePath) ? 0 : FileCacheStore.GetMemorySize(_filePath);
                _lblCacheSize.Text = $"缓存：{FormatSize(bytes)}";
            }
            catch { }
        }

        // ==================== 选中行详情 / 行号 ====================

        private void UpdateDetail()
        {
            if (_txtDetail == null) return;
            long idx = -1; int selCount = 0;
            foreach (var s in _lstContent.SelectedIndices)
            {
                selCount++;
                if (idx < 0 || s < idx) idx = s;
            }
            if (idx < 0 || idx >= _lstContent.TotalLines)
            {
                _txtDetail.Text = "";
                _txtDetail.ToolTip = null;
                _txtDetail.CaretIndex = 0;
                _txtDetail.ScrollToHome();
                return;
            }
            bool over64 = false;
            string full = ReadLineFull(idx, out over64) ?? "";
            bool capped = full.Length > DETAIL_LINE_LIMIT;
            _txtDetail.Text = capped ? full.Substring(0, DETAIL_LINE_LIMIT) : full;
            _txtDetail.CaretIndex = 0;
            _txtDetail.ScrollToHome();
            long lineBytes = 0;
            var off = _lineOffsets;
            if (off != null && idx < off.Length)
                lineBytes = (idx + 1 < off.Length ? off[idx + 1] : _fileLength) - off[idx];
            string note = over64 ? "（超过 64MB，已截断）"
                        : capped ? "（超大行，仅显示前 256KB，双击查看完整）"
                        : selCount > 1 ? $"（已选 {selCount} 行，显示首行）"
                        : "";
            _txtDetail.ToolTip = $"行 {idx + 1:N0} — {FormatSize(lineBytes)}{note}";
        }

        private void RefreshCurLineLabel()
        {
            long cur = -1;
            foreach (var s in _lstContent.SelectedIndices)
                if (cur < 0 || s < cur) cur = s;
            if (cur < 0) cur = _lstContent.TopIndex;
            _lblCurLine.Text = $"行：第{cur + 1:N0}行";
        }

        private void OnGoto()
        {
            if (!long.TryParse(_txtGotoLine.Text, out long ln) || ln < 1)
            {
                Alert.Show(OwnerWindow, "请输入有效行号", "提示");
                return;
            }
            long virtualSize = _lstContent.TotalLines;
            if (ln > virtualSize)
            {
                Alert.Show(OwnerWindow, $"超出范围，共 {virtualSize:N0} 行", "提示");
                return;
            }
            _lstContent.SelectRow(ln - 1);
            _lstContent.Focus();
        }

        // ==================== 双击详情弹窗 ====================

        private async Task ShowDetailAsync(long idx)
        {
            if (idx < 0 || idx >= _lstContent.TotalLines) return;
            _lstContent.SelectRow(idx);
            string originalText = _cache.TryGetValue((int)idx, out var v) ? v : "";
            if (string.IsNullOrEmpty(originalText)) return;

            bool isFullTruncated = false;
            string? fullLine = ReadLineFull(idx, out isFullTruncated);
            if (string.IsNullOrEmpty(fullLine)) fullLine = originalText;
            string sizeLabel = FormatSize(Encoding.UTF8.GetByteCount(fullLine));
            var owner = OwnerWindow;

            var f = new Window
            {
                Title = $"行 {idx + 1} — {sizeLabel}",
                Width = 950,
                Height = 550,
                MinWidth = 400,
                MinHeight = 280,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                ShowInTaskbar = false,
                Owner = owner
            };
            f.SetResourceReference(Window.StyleProperty, "TkWindow");

            if (isFullTruncated)
                Alert.Show(owner, "该行内容超过 64MB，已截断显示前 64MB。" + Environment.NewLine + $"行号：{idx + 1}", "内容过大");

            var segView = new ThemeSegmented { Items = new[] { "格式化", "原始" }, ActiveIndex = 0 };
            var topPanel = new Border { Height = Theme.P.ButtonHeight + 12 };
            topPanel.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            topPanel.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            topPanel.BorderThickness = new Thickness(0, 0, 0, 1);
            var topGrid = new Grid();
            topGrid.Children.Add(segView);
            segView.HorizontalAlignment = HorizontalAlignment.Left;
            segView.VerticalAlignment = VerticalAlignment.Center;
            segView.Margin = new Thickness(10, 0, 0, 0);
            topPanel.Child = topGrid;

            var rtb = new RichTextBox
            {
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = Theme.Code,
                FontSize = Theme.CodeSize
            };
            rtb.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            rtb.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            rtb.SetResourceReference(Control.FontFamilyProperty, "Tk.FontCode");
            rtb.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeCode");
            rtb.SetResourceReference(TextBoxBase.SelectionBrushProperty, "Tk.Selection");
            rtb.SetResourceReference(TextBoxBase.SelectionTextBrushProperty, "Tk.SelectionText");
            var doc = new FlowDocument { PagePadding = new Thickness(4), PageWidth = 10000 };
            rtb.Document = doc;
            SetRichPlain(rtb, "正在格式化...");

            string formattedText = "";
            segView.SegmentClicked += async i =>
            {
                segView.ActiveIndex = i;
                if (i == 1)
                {
                    rtb.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                    rtb.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                    doc.PageWidth = Math.Max(120, rtb.ActualWidth > 40 ? rtb.ActualWidth - 20 : 800);
                    SetRichPlain(rtb, fullLine);
                    return;
                }
                SetRichPlain(rtb, "正在构建 RTF...");
                rtb.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
                doc.PageWidth = 10000;
                var clickDeadline = LogTextFormatter.Deadline.FromSeconds(5.0);
                string? rtf = null;
                try { rtf = await Task.Run(() => LogTextFormatter.BuildRtfForLine(formattedText, clickDeadline)); }
                catch { }
                if (!f.IsLoaded && f.Dispatcher.HasShutdownStarted) return;
                LoadRtfOrPlain(rtb, rtf, fullLine);
            };

            var root = new DockPanel();
            DockPanel.SetDock(topPanel, Dock.Top);
            root.Children.Add(topPanel);
            root.Children.Add(rtb);
            f.Content = root;
            f.Show();

            try { formattedText = await Task.Run(() => LogTextFormatter.BuildFormattedText(fullLine)); }
            catch { formattedText = fullLine; }
            var autoDeadline = LogTextFormatter.Deadline.FromSeconds(5.0);
            string? autoRtf = null;
            try { autoRtf = await Task.Run(() => LogTextFormatter.BuildRtfForLine(formattedText, autoDeadline)); }
            catch { }
            LoadRtfOrPlain(rtb, autoRtf, fullLine);
        }

        private static void SetRichPlain(RichTextBox rtb, string text)
        {
            rtb.Document.Blocks.Clear();
            var tr = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
            tr.Text = text ?? "";
        }

        private static void LoadRtfOrPlain(RichTextBox rtb, string? rtf, string fallbackPlain)
        {
            if (rtf == null)
            {
                SetRichPlain(rtb, fallbackPlain);
                return;
            }
            try
            {
                rtb.Document.Blocks.Clear();
                using var ms = new MemoryStream(Encoding.ASCII.GetBytes(rtf));
                var tr = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
                tr.Load(ms, DataFormats.Rtf);
            }
            catch
            {
                try { SetRichPlain(rtb, fallbackPlain); } catch { }
            }
        }

        // ==================== Cleanup ====================

        public void Cleanup()
        {
            _cancel = true;
            try { _timer?.Stop(); } catch { }
            try { _timerScroll?.Stop(); } catch { }
            try { _indexCts?.Cancel(); } catch { }
            try { _exportCts?.Cancel(); } catch { }
            // 行偏移是 LOH 上的大数组（8GB 日志约 1GB）：先量出这次要释放多少，
            // 置空后若够大就安排一次强制回收——只置 null 不触发 Gen2 回收的话，
            // 任务管理器里进程还占着这块内存，看着像没释放。
            // 测量放在独立方法里：不让 Cleanup 的栈帧继续捏着数组，否则后台回收跑起来时数组还有根。
            long releasedIndexBytes = MeasureIndexBytes(_lineOffsets, _blockResults);
            Task? indexTask = _indexTask;
            _indexTask = null;
            string? oldPath = _filePath;
            _indexReady = false;
            _partialMaxLine = 0;
            _indexBytesDone = 0;
            _lastIndexPct = -1;
            _filePath = null;
            _lineOffsets = null;
            _blockResults.Clear();
            _searchCts?.Cancel();
            _searchCurrentIndex = -1;
            _lastNavigatedMatchLine = -1;
            _lastSearch = "";
            _recentSearches.Clear();
            _recentSearchesBytes = 0;
            if (!string.IsNullOrEmpty(oldPath))
            {
                try { FileCacheStore.UnloadFile(oldPath); } catch { }
            }
            try { _lstContent.SetTotalLines(0); } catch { }
            _cache.Clear();
            _cS = _cE = -1;
            lock (_readLock) { _readStream?.Dispose(); _readStream = null; }
            try
            {
                _lblSearchPos.Text = "";
                _lblCacheSize.Text = "缓存：0B";
                _lblCurLine.Text = "行：1";
                _txtDetail.Text = "";
                _txtDetail.ToolTip = null;
            }
            catch { }
            // 索引还在构建中就关窗：单线程路径（<=100MB）没有块结果可量，按文件大小兜底触发
            bool bigIndexPending = indexTask is { IsCompleted: false } && _fileLength >= 64L * 1024 * 1024;
            if (releasedIndexBytes >= ReleaseMemoryThresholdBytes || bigIndexPending)
                ReleaseLargeMemoryAsync(indexTask);
        }

        /// <summary>估算当前索引占用：行偏移数组 + 尚未合并的块结果（只返回字节数，不把数组带出栈帧）。</summary>
        private static long MeasureIndexBytes(long[]? offsets, ConcurrentDictionary<int, BlockIndexResult> blocks)
        {
            long total = offsets == null ? 0 : (long)offsets.Length * sizeof(long);
            foreach (var block in blocks.Values)
            {
                var starts = block?.LineStarts;
                if (starts != null) total += (long)starts.Capacity * sizeof(long);
            }
            return total;
        }

        /// <summary>
        /// 大索引释放：等取消中的索引任务退出后，做一次压缩回收，再把工作集还给系统。
        /// 放后台线程做，避免关窗时卡 UI；小文件不触发（阈值见 <see cref="ReleaseMemoryThresholdBytes"/>）。
        /// </summary>
        private static void ReleaseLargeMemoryAsync(Task? indexTask)
        {
            _ = Task.Run(async () =>
            {
                try { if (indexTask != null) await Task.WhenAny(indexTask, Task.Delay(8000)); } catch { }
                // 关窗调用栈（Close → Closed → CloseTab → Cleanup）还没完全退出时，数组可能还被栈帧临时引用着，
                // 立刻回收会白跑一次：先让收尾跑完再压缩回收；没降下来就再试一次
                long before = GC.GetTotalMemory(false);
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    await Task.Delay(250);
                    try
                    {
                        // 第一次先做普通强制回收（便宜，不搬动其它页签还在用的活数组）；没降下来再压缩回收
                        bool compacting = attempt > 0;
                        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: compacting);
                        GC.WaitForPendingFinalizers();
                        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: compacting);
                    }
                    catch { break; }
                    long now = GC.GetTotalMemory(false);
                    if (now <= before - ReleaseMemoryThresholdBytes / 2) break;
                    before = now;
                }
                TrimWorkingSet();
            });
        }

        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimumWorkingSetSize, IntPtr maximumWorkingSetSize);

        private static void TrimWorkingSet()
        {
            try
            {
                using var p = Process.GetCurrentProcess();
                SetProcessWorkingSetSize(p.Handle, new IntPtr(-1), new IntPtr(-1));
            }
            catch { }
        }
    }
}
