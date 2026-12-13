using System.ComponentModel;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ExcelDataReader;
using System.Diagnostics;

namespace wxd.files.winforms
{
    /// <summary>CSV/Excel阅读器窗体</summary>
    public partial class CsvReaderForm : WallpaperForm
    {
        // ==================== 控件声明 ====================
        private SplitContainer _splitContainer = new();
        private GlassTreeView _treeFiles = new();
        private TextBox _txtFileFilter = new();
        private ThemeField _fieldFileFilter = new();
        private ThemeTabControl _tabContent = new();
        private Panel _pnlLeft = new GlassPanel();
        private Panel _pnlLeftTop = new GlassPanel();
        private Panel _pnlLeftBottom = new GlassPanel();   // 底部状态栏
        private Panel _pnlTreeHeader = new();   // 左侧列表列头（名称 / 大小）
        private Label _lblFilter = new();
        private Button _btnRefresh = new();
        private ThemeButton _btnHelp = new();
        private Label _lblFileCount = new();
        private ImageList _imgList = new();

        // ==================== 高级内容搜索控件 ====================
        private TextBox _txtContentSearch = new();
        private ThemeField _fieldContentSearch = new();
        private Button _btnContentSearch = new();
        private Button _btnCancelSearch = new();
        private Label _lblSearchProgress = new();
        private Panel _pnlSearchProgress = new();

        // ==================== 状态字段 ====================
        private string _currentDir = "";
        /// <summary>本窗口的表格数据缓存：随窗口关闭释放，与其它目录的阅读器窗口互不干扰</summary>
        private readonly FileDataCache _cache = new();
        private List<FileInfo> _allFiles = new();
        private CancellationTokenSource? _loadingCts;
        private readonly object _lockObj = new();
        private System.Windows.Forms.Timer? _filterDebounceTimer;
        private int _paneIndex = -1;                    // 所属窗格索引（-1表示独立打开，使用全局设置）
        private Dictionary<string, string> _fileRemarks = new(); // 文件备注映射（key: 相对路径）
        // 左侧列表「大小」列的缓存：首次绘制某行时取一次 FileInfo.Length，之后不再碰磁盘
        private readonly Dictionary<string, long> _fileSizes = new(StringComparer.OrdinalIgnoreCase);
        private const int SizeColumnWidth = 72;   // 大小列预留宽度，与列头共用
        private const int TreeGlyphOffset = 26;   // 自绘展开标记距标签左缘的距离（图标列 + 缩进列）

        // ==================== 高级内容搜索状态 ====================
        private CancellationTokenSource? _searchCts;
        private long _searchVersion;                    // 单调递增版本号，用于防抖
        private string _lastContentSearchKeyword = "";

        // ==================== 状态栏匹配计数 ====================
        private int _fileNameMatchCount = -1;   // 文件名过滤匹配数（-1=无文件名过滤）
        private int _contentMatchCount = -1;    // 内容搜索匹配数（-1=无内容搜索）

        // ==================== VCS 状态字段 ====================
        private VcsType _currentVcsType = VcsType.None;
        private bool _showConflictOnly = false;            // 是否只显示冲突文件

        // ==================== VCS 操作面板控件 ====================
        private Button _btnVcsUpdate = new();
        private ThemeCheckBox _chkShowConflictOnly = new();

        // ==================== 数据类 ====================
        private class FileInfo
        {
            public string Name { get; set; } = "";
            public string FullPath { get; set; } = "";
            public string RelativePath { get; set; } = "";
            public FileType Type { get; set; }
        }

        private enum FileType
        {
            Csv,
            Excel
        }

        // ==================== 配色方案：转发到 Theme 令牌 ====================
        private static Color _colorBg => Theme.P.Window;
        private static Color _colorLightBg => Theme.P.Window;
        private static Color _colorSurface => Theme.P.Surface;
        private static Color _colorPanelBg => Theme.P.Header;
        private static Color _colorBorder => Theme.P.Border;
        private static Color _colorLightBorder => Theme.P.Border;
        private static Color _colorLightText => Theme.P.Text;
        private static Color _colorLightTextSecondary => Theme.P.Muted;
        private static Color _colorSuccess => Theme.Signal(Color.FromArgb(22, 163, 74));
        private static Color _colorHeaderBg => Theme.P.Header;
        private static Color _colorAltRow => Theme.P.Zebra;
        private static Color _colorSelectedBg => Theme.P.Selection;
        private static Color _colorGridLine => Theme.P.GridLine;
        private static Color _colorRowNumBg => Theme.P.RowHead;

        // ==================== Win32 API（系统图标）====================
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SHGetFileInfo(
            string pszPath, uint dwFileAttributes,
            out SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }

        private const uint SHGFI_ICON = 0x100;
        private const uint SHGFI_SMALLICON = 0x000000001;
        private const uint SHGFI_USEFILEATTRIBUTES = 0x10;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private const int TVM_SETBKCOLOR = 0x111D;      // TV_FIRST + 29
        private const int CLR_NONE_TV = unchecked((int)0xFFFFFFFF);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public CsvReaderForm(string? initialDir = null, int paneIndex = -1)
        {
            ReaderLog.Write($"CsvReaderForm 构造开始 dir={initialDir}");
            _currentDir = initialDir ?? "";
            _paneIndex = paneIndex;
            InitializeComponent();
            CreateControls();
            ApplyTheme();
            // 独立窗口不在主窗的传播链里，切皮肤只能靠订阅自己重取令牌
            Theme.Changed += ApplyTheme;
            // 左侧 TreeView 的壁纸切片要在 ApplyTheme 之后同步（订阅顺序即执行顺序），
            // 否则刚被主题重算写回的原生底色会盖住切片
            Theme.Changed += SyncTreeWallpaper;
            AppBackground.Changed += OnTreeWallpaperChanged;
            Disposed += (_, _) =>
            {
                Theme.Changed -= ApplyTheme;
                Theme.Changed -= SyncTreeWallpaper;
                AppBackground.Changed -= OnTreeWallpaperChanged;
                InvalidateTreeBack();
                try { _imgList.Dispose(); } catch { }
            };

            // 窗体加载完成后设置splitter距离，并补充 VCS 状态初始化
            this.Shown += async (s, e) =>
            {
                await Task.Delay(200);
                if (_splitContainer.SplitterDistance < 300)
                {
                    _splitContainer.SplitterDistance = 300;
                }
                // 确保 VCS 状态已初始化（构造函数中可能因 Handle 未创建而跳过）
                if (_currentVcsType == VcsType.None && !string.IsNullOrEmpty(_currentDir))
                {
                    _ = InitializeVcsStatusAsync();
                }
            };

            // 如果有初始目录，自动加载
            if (!string.IsNullOrEmpty(_currentDir) && Directory.Exists(_currentDir))
            {
                LoadFilesAsync();
            }

            UpdateTitle();
            ReaderLog.Write("CsvReaderForm 构造完成");
        }

        private void InitializeComponent()
        {
            SuspendLayout();
            ClientSize = new Size(1200, 800);
            Text = "CSV/Excel阅读器";
            Icon = WindowIcons.Reader;
            MinimumSize = new Size(800, 800);
            StartPosition = FormStartPosition.CenterScreen;
            WindowState = FormWindowState.Maximized;
            Font = Theme.Body;
            BackColor = _colorBg;
            Padding = new Padding(0);

            ResumeLayout(false);
        }

        private void CreateControls()
        {
            SuspendLayout();

            // ==================== 左侧面板 ====================
            _pnlLeft.Dock = DockStyle.Fill;
            _pnlLeft.BackColor = _colorSurface;
            _pnlLeft.Padding = new Padding(0);

            // 左侧顶部工具栏：四行紧凑布局，坐标统一由 LayoutLeftTop 计算
            _pnlLeftTop.Dock = DockStyle.Top;
            _pnlLeftTop.BackColor = _colorSurface;
            _pnlLeftTop.Padding = new Padding(0);

            // 刷新按钮
            _btnRefresh = new ThemeButton
            {
                Text = "刷新目录",
                Font = Theme.Body,
            };
            _btnRefresh.Click += OnRefreshClick;

            // 文件数量标签（放在左侧底部状态栏）
            _lblFileCount = new Label
            {
                Text = "共 0 个文件",
                AutoSize = false,
                Font = Theme.Body,
                ForeColor = _colorLightTextSecondary,
                TextAlign = ContentAlignment.MiddleLeft,
                Dock = DockStyle.Fill,
                Padding = new Padding(ThemeMetrics.Gap, 0, 0, 0)
            };

            // 文件名过滤框
            _fieldFileFilter.BackColor = _colorSurface;
            _fieldFileFilter.Placeholder = "文件名过滤，支持 || 和 &&";
            _txtFileFilter = _fieldFileFilter.Edit;
            // 创建过滤防抖定时器（300ms 延迟）
            _filterDebounceTimer = new System.Windows.Forms.Timer { Interval = 300 };
            _filterDebounceTimer.Tick += (s, e) =>
            {
                _filterDebounceTimer!.Stop();
                ApplyFileFilter();
            };

            _txtFileFilter.TextChanged += OnFileFilterChanged;
            _txtFileFilter.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                {
                    _txtFileFilter.Text = "";
                    e.Handled = true;
                }
            };

            // 使用说明按钮（放在刷新按钮右侧）
            _btnHelp = new ThemeButton
            {
                Text = "使用说明",
                Font = Theme.Body,
                Ghost = true,
                Cursor = Cursors.Hand
            };
            _btnHelp.Click += OnHelpClick;

            // ==================== 高级内容搜索 ====================
            _fieldContentSearch.BackColor = _colorSurface;
            _fieldContentSearch.Placeholder = "搜索文件内容...";
            _txtContentSearch = _fieldContentSearch.Edit;

            // 搜索按钮（和内容搜索框同一行，靠右）
            _btnContentSearch = new ThemeButton
            {
                Text = "搜索",
                Primary = true,
                Font = Theme.Body,
            };
            _btnContentSearch.Click += OnContentSearchClick;

            // 搜索框回车键触发搜索，ESC取消搜索
            _txtContentSearch.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    OnContentSearchClick(_btnContentSearch, EventArgs.Empty);
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    OnCancelSearchClick(s, e);
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            };

            // ==================== 搜索进度行（搜索期间顶掉 VCS 那一行，初始隐藏） ====================
            _pnlSearchProgress = new Panel
            {
                Visible = false,
                BackColor = _colorSurface
            };

            _lblSearchProgress = new Label
            {
                Font = Theme.Body,
                ForeColor = _colorLightText,
                BackColor = _colorSurface,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoSize = false,
                Visible = false
            };

            _btnCancelSearch = new ThemeButton
            {
                Text = "清除",
                Font = Theme.Body,
                FillOverride = Theme.P.Danger,
                Visible = false
            };
            _btnCancelSearch.Click += OnCancelSearchClick;

            _pnlSearchProgress.Controls.Add(_lblSearchProgress);
            _pnlSearchProgress.Controls.Add(_btnCancelSearch);

            // ==================== VCS 操作（第四行） ====================
            _btnVcsUpdate = new ThemeButton
            {
                Text = "Git拉取",
                Font = Theme.Body,
                FillOverride = _colorSuccess,
            };
            _btnVcsUpdate.Click += OnVcsUpdateClick;

            _chkShowConflictOnly = new ThemeCheckBox
            {
                Text = "仅显示冲突",
                Font = Theme.Body,
                AutoSize = true,
                Cursor = Cursors.Hand,
                Checked = false,
                AutoCheck = false
            };
            _chkShowConflictOnly.Click += OnShowConflictOnlyClick;

            _pnlLeftTop.Controls.AddRange(new Control[]
            {
                _btnRefresh, _btnHelp, _fieldFileFilter,
                _fieldContentSearch, _btnContentSearch,
                _btnVcsUpdate, _chkShowConflictOnly, _pnlSearchProgress
            });
            LayoutLeftTop();

            // 文件树
            // 初始化图标列表
            _imgList = new ImageList();
            _imgList.ImageSize = new Size(16, 16);
            _imgList.ColorDepth = ColorDepth.Depth32Bit;
            // 添加默认文件夹图标（使用系统图标）
            var folderShfi = default(SHFILEINFO);
            SHGetFileInfo("folder", FILE_ATTRIBUTE_DIRECTORY, out folderShfi, (uint)Marshal.SizeOf(folderShfi),
                          SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES);
            if (folderShfi.hIcon != IntPtr.Zero)
            {
                using (var icon = Icon.FromHandle(folderShfi.hIcon))
                    _imgList.Images.Add("folder", icon.ToBitmap());
                DestroyIcon(folderShfi.hIcon);
            }
            // 添加默认CSV文件图标
            var csvShfi = default(SHFILEINFO);
            SHGetFileInfo(".csv", 0, out csvShfi, (uint)Marshal.SizeOf(csvShfi),
                          SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES);
            if (csvShfi.hIcon != IntPtr.Zero)
            {
                using (var icon = Icon.FromHandle(csvShfi.hIcon))
                    _imgList.Images.Add("default", icon.ToBitmap());
                DestroyIcon(csvShfi.hIcon);
            }

            _treeFiles = new GlassTreeView
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.FixedSingle,
                Font = Theme.Body,
                FullRowSelect = true,
                HideSelection = false,
                ImageList = _imgList,
                BackColor = _colorSurface,
                ForeColor = Theme.P.Text,
                ShowPlusMinus = false,
                ShowLines = false,
                ShowRootLines = false,
                Indent = 10,
                ItemHeight = Theme.P.RowHeight,
                PathSeparator = "\\",
                DrawMode = TreeViewDrawMode.OwnerDrawText
            };
            // 宽度变化（拖动分隔条、缩放窗口）后必须整行重画，否则大小列会留在旧坐标上叠字
            _treeFiles.Resize += (s, e) => { RebuildTreeBack(); _treeFiles.Invalidate(); };
            // 句柄建立即同步原生底色（有壁纸时给 CLR_NONE，否则目录节点还是实底）；
            // 延到消息循环下一拍会在首帧留出实底节点
            _treeFiles.HandleCreated += (s, e) => SyncTreeWallpaper();
            // 节点展开时动态加载子目录
            _treeFiles.BeforeExpand += OnTreeBeforeExpand;
            _treeFiles.NodeMouseClick += OnTreeViewClick;
            _treeFiles.NodeMouseDoubleClick += OnTreeViewDoubleClick;
            _treeFiles.MouseDown += OnTreeViewMouseDown;
            _treeFiles.DrawNode += OnTreeViewDrawNode;
            // 滚动后壁纸切片要重新按视口对齐
            _treeFiles.Scrolled = () => _treeFiles.Invalidate();

            // 左侧底部状态栏（必须先创建再添加）
            _pnlLeftBottom = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = ThemeMetrics.RowH,
                BackColor = Theme.P.Header,
                Padding = new Padding(0)
            };
            _pnlLeftBottom.Controls.Add(_lblFileCount);

            // 用一个 Panel 包裹 TreeView，Panel 的 Dock=Fill 与状态栏同级，
            // 通过 Panel 的 Padding.Bottom 在 TreeView 底部留出间距，避免内容被状态栏遮挡
            var treeContainer = new GlassPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(0, 0, 0, ThemeMetrics.RowH),
                BackColor = _colorSurface
            };
            _treeFiles.Dock = DockStyle.Fill;
            _treeFiles.Parent = treeContainer;

            // 列表列头：和文件面板一样给「名称 / 大小」两列，行内大小右对齐在同一列宽
            _pnlTreeHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = Theme.P.RowHeight,
                BackColor = Theme.P.Header
            };
            // 宽度变化后整条重画，否则「大小」会留在旧位置
            _pnlTreeHeader.Resize += (s, e) => _pnlTreeHeader.Invalidate();
            _pnlTreeHeader.Paint += OnTreeHeaderPaint;
            // 后加入的控件先参与 Dock 计算，所以列头（Top）必须晚于树（Fill）加入
            treeContainer.Controls.Add(_pnlTreeHeader);

            // 添加控件到左侧面板（注意顺序：Top > Fill > Bottom）
            _pnlLeft.Controls.Add(_pnlLeftBottom);
            _pnlLeft.Controls.Add(treeContainer);
            _pnlLeft.Controls.Add(_pnlLeftTop);

            // ==================== 右侧标签页 ====================
            _tabContent = new ThemeTabControl
            {
                Dock = DockStyle.Fill,
                Font = Theme.Body,
                ItemSize = new Size(200, Theme.P.ButtonHeight + 4),
                SizeMode = TabSizeMode.Fixed,
                Multiline = true,
                BackColor = _colorSurface,
                Padding = new Point(12, 4)
            };
            // 没有页签时 TabControl 只会用系统灰铺底，皮肤色盖不住它，直接隐藏让下层面板顶上
            _tabContent.Visible = false;
            _tabContent.ControlAdded += (s, e) => _tabContent.Visible = true;
            _tabContent.ControlRemoved += (s, e) => _tabContent.Visible = _tabContent.TabPages.Count > 0;

            // ▼ 下拉按钮（列出所有打开的标签页）
            var btnTabMenu = new ThemeButton
            {
                Text = "▼",
                Size = new Size(ThemeMetrics.RowH, ThemeMetrics.RowH),
                Location = new Point(0, ThemeMetrics.Gap),
                Font = Theme.Caption,
                Ghost = true,
                Cursor = Cursors.Hand,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Padding = new Padding(0),
                Margin = new Padding(0)
            };
            btnTabMenu.Click += (s, e) => ShowTabMenu(btnTabMenu);

            // 标签页面板：TabControl + ▼按钮（覆盖在右上角）
            var tabPanel = new GlassPanel
            {
                Dock = DockStyle.Fill,
                BackColor = _colorSurface
            };
            tabPanel.SizeChanged += (s, e) =>
            {
                btnTabMenu.Location = new Point(tabPanel.Width - btnTabMenu.Width - ThemeMetrics.Gap,
                                                ThemeMetrics.Gap);
            };
            tabPanel.Controls.Add(_tabContent);
            tabPanel.Controls.Add(btnTabMenu);
            btnTabMenu.BringToFront();

            // ==================== 分割容器 ====================
            _splitContainer = new SplitContainer
            {
                Dock = DockStyle.Fill,
                SplitterDistance = 400,
                FixedPanel = FixedPanel.Panel1,
                BackColor = _colorLightBorder
            };
            _splitContainer.Panel1.Controls.Add(_pnlLeft);
            _splitContainer.Panel2.Controls.Add(tabPanel);

            Controls.Add(_splitContainer);

            // 调整大小处理
            _pnlLeftTop.Resize += (s, e) => LayoutLeftTop();

            ResumeLayout(false);
        }

        /// <summary>
        /// 左上图区布局：按钮行 / 文件名过滤 / 内容搜索+搜索按钮 / VCS 行，
        /// 搜索进行中在搜索行和 VCS 行之间多插一行进度，图区随之长高一行（RowH + gap）。
        /// </summary>
        private void LayoutLeftTop()
        {
            const int margin = ThemeMetrics.Margin;
            const int gap = ThemeMetrics.Gap;
            int rowH = ThemeMetrics.RowH;
            int w = Math.Max(140, _pnlLeftTop.Width - margin * 2);
            int y = margin;

            _btnRefresh.SetBounds(margin, y, ThemeButton.FitWidth(_btnRefresh.Text), rowH);
            _btnHelp.SetBounds(_btnRefresh.Right + gap, y, ThemeButton.FitWidth(_btnHelp.Text), rowH);

            y += rowH + gap;
            _fieldFileFilter.SetBounds(margin, y, w, rowH);

            y += rowH + gap;
            int searchBtnW = ThemeButton.FitWidth(_btnContentSearch.Text);
            _fieldContentSearch.SetBounds(margin, y, w - searchBtnW - gap, rowH);
            _btnContentSearch.SetBounds(margin + w - searchBtnW, y, searchBtnW, rowH);

            if (_pnlSearchProgress.Visible)
            {
                const int cancelBtnW = 52;
                y += rowH + gap;
                _pnlSearchProgress.SetBounds(margin, y, w, rowH);
                _btnCancelSearch.SetBounds(w - cancelBtnW, 0, cancelBtnW, rowH);
                _lblSearchProgress.SetBounds(0, 0, Math.Max(40, w - cancelBtnW - gap), rowH);
            }

            y += rowH + gap;
            _btnVcsUpdate.SetBounds(margin, y, ThemeButton.FitWidth(_btnVcsUpdate.Text), rowH);
            var chkSize = _chkShowConflictOnly.PreferredSize;
            _chkShowConflictOnly.SetBounds(_btnVcsUpdate.Right + ThemeMetrics.Group,
                y + (rowH - chkSize.Height) / 2, chkSize.Width, chkSize.Height);

            _pnlLeftTop.Height = y + rowH + margin;
        }

        /// <summary>显示/隐藏搜索进度行，并让图区按新的行数重排。</summary>
        private void SetSearchProgressVisible(bool visible)
        {
            _pnlSearchProgress.Visible = visible;
            _btnCancelSearch.Visible = visible;
            _lblSearchProgress.Visible = visible;
            LayoutLeftTop();
        }

        private void ApplyTheme()
        {
            BackColor = _colorBg;
            _pnlLeft.BackColor = _colorSurface;
            _fieldFileFilter.ApplyTheme();
            _fieldContentSearch.ApplyTheme();
            LayoutLeftTop();
            _treeFiles.BackColor = _colorSurface;
            _treeFiles.ForeColor = Theme.P.Text;
            _pnlTreeHeader.BackColor = Theme.P.Header;
            _pnlTreeHeader.Invalidate();
            _treeFiles.Invalidate();
            _tabContent.BackColor = _colorSurface;
            _tabContent.Invalidate();
            // 界面上还有一批创建时一次性取色的局部控件，逐个重赋容易漏，统一按旧令牌→新令牌平移一次
            ThemeRecolor.Apply(this);
        }

        // ==================== 目录图标常量 ====================
        private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;

        // ==================== 树形展开 ====================
        /// <summary>获取系统图标的索引（返回ImageList中的索引）</summary>
        private int GetSystemIconIndex(string path, bool isDir)
        {
            // 先算 key 并查缓存：同一扩展名只调一次 Shell。
            // 旧实现每次调用都 SHGetFileInfo 拿一个 HICON，命中缓存时既不 Add 也不 Destroy，
            // 打开上千个 CSV 就把进程 GDI 句柄耗尽，随后 TextBox/Font 创建失败、进程崩溃。
            string key;
            string searchPath;
            if (isDir)
            {
                key = "dir_" + path.GetHashCode();
                searchPath = path;
            }
            else
            {
                var ext = Path.GetExtension(path).ToLowerInvariant();
                key = "file_" + ext;
                searchPath = string.IsNullOrEmpty(ext) ? ".csv" : ext;
            }

            int existing = _imgList.Images.IndexOfKey(key);
            if (existing >= 0) return existing;

            var shfi = default(SHFILEINFO);
            uint flags = SHGFI_ICON | SHGFI_SMALLICON;
            if (isDir)
                SHGetFileInfo(searchPath, FILE_ATTRIBUTE_DIRECTORY, out shfi, (uint)Marshal.SizeOf(shfi), flags);
            else
                SHGetFileInfo(searchPath, 0, out shfi, (uint)Marshal.SizeOf(shfi), flags | SHGFI_USEFILEATTRIBUTES);

            if (shfi.hIcon != IntPtr.Zero)
            {
                try
                {
                    // 必须立刻转成 Bitmap 再加入：ImageList 会延迟到 CreateHandle 才真正转图标，
                    // 如果先把 HICON 销毁，TreeView 创建句柄时会报“无法将图像添加到 ImageList”
                    using (var icon = Icon.FromHandle(shfi.hIcon))
                        _imgList.Images.Add(key, icon.ToBitmap());
                }
                finally
                {
                    DestroyIcon(shfi.hIcon);   // Icon.FromHandle 不拥有句柄，必须手动释放
                }
                return _imgList.Images.IndexOfKey(key);
            }

            return isDir ? _imgList.Images.IndexOfKey("folder") : _imgList.Images.IndexOfKey("default");
        }

        /// <summary>展开节点前，动态加载其子目录和文件</summary>
        private void OnTreeBeforeExpand(object? sender, TreeViewCancelEventArgs e)
        {
            var node = e.Node;
            var fullPath = node.Tag as string ?? "";

            // 如果节点已经有子节点且第一个子节点是占位的虚节点，则清除并真正加载
            if (node.Nodes.Count == 1 && node.Nodes[0].Tag is string placeholder && placeholder == "__placeholder__")
            {
                node.Nodes.Clear();

                _treeFiles.BeginUpdate();
                try
                {
                    LoadChildrenToNode(node, fullPath);
                }
                finally
                {
                    _treeFiles.EndUpdate();
                }

                // 加载子节点后：
                // 只刷新当前展开目录本身的 VCS 状态（子文件夹展开时再单独刷新）
                // 注意：VCS 状态刷新是异步的，这里不立即更新节点文本
                // 等 OnVcsStatusRefreshed 事件触发后再更新 UI，避免同步 File.Exists 开销
                if (!string.IsNullOrEmpty(fullPath) && Directory.Exists(fullPath))
                {
                    _ = VcsStatusCache.RefreshAsync(fullPath);
                }
            }
        }

        /// <summary>获取文件在树中的显示文本（有备注时显示"备注名 (文件名)"）</summary>
        private string GetFileDisplayText(string fileFullPath)
        {
            var fileName = Path.GetFileName(fileFullPath);
            var relativePath = GetRelativePath(_currentDir, fileFullPath);
            if (_fileRemarks.TryGetValue(relativePath, out var remark) && !string.IsNullOrEmpty(remark))
                return remark + " (" + fileName + ")";
            return fileName;
        }

        /// <summary>递归加载目录到树节点</summary>
        private void LoadChildrenToNode(TreeNode parentNode, string dirPath)
        {
            try
            {
                var showHidden = CsvSettings.ShowHiddenFiles;

                // ★ 一次性获取所有子目录
                var subDirs = GetSubDirectories(dirPath);

                // ★ 只扫描匹配扩展名的文件（减少不相关文件的扫描）
                var csvFiles = new List<string>();
                var xlsFiles = new List<string>();
                var xlsxFiles = new List<string>();

                foreach (var file in Directory.EnumerateFiles(dirPath, "*.csv"))
                {
                    if (!showHidden) { try { if ((File.GetAttributes(file) & FileAttributes.Hidden) == FileAttributes.Hidden) continue; } catch { } }
                    csvFiles.Add(file);
                }
                foreach (var file in Directory.EnumerateFiles(dirPath, "*.xls"))
                {
                    if (!showHidden) { try { if ((File.GetAttributes(file) & FileAttributes.Hidden) == FileAttributes.Hidden) continue; } catch { } }
                    xlsFiles.Add(file);
                }
                foreach (var file in Directory.EnumerateFiles(dirPath, "*.xlsx"))
                {
                    if (!showHidden) { try { if ((File.GetAttributes(file) & FileAttributes.Hidden) == FileAttributes.Hidden) continue; } catch { } }
                    xlsxFiles.Add(file);
                }

                // 加载子目录 — 对每个子目录轻量检查是否有任何内容（文件或子目录）
                foreach (var subDir in subDirs)
                {
                    var dirName = Path.GetFileName(subDir);
                    var dirNode = new TreeNode(dirName)
                    {
                        Tag = subDir,
                        ImageKey = "folder",
                        SelectedImageKey = "folder"
                    };
                    dirNode.ImageIndex = GetSystemIconIndex(subDir, true);
                    dirNode.SelectedImageIndex = dirNode.ImageIndex;

                    // 轻量检查子目录是否有任何条目（文件或子目录），有则添加占位节点
                    // EnumerateFileSystemEntries.Any() 会在找到第一个条目时停止枚举，非常高效
                    try
                    {
                        if (Directory.EnumerateFileSystemEntries(subDir).Any())
                            dirNode.Nodes.Add(new TreeNode("__placeholder__") { Tag = "__placeholder__" });
                    }
                    catch { }

                    parentNode.Nodes.Add(dirNode);
                }

                // 加载CSV文件
                foreach (var file in csvFiles)
                {
                    var fileNode = new TreeNode(GetFileDisplayText(file))
                    {
                        Tag = file,
                        ImageKey = "default",
                        SelectedImageKey = "default"
                    };
                    fileNode.ImageIndex = GetSystemIconIndex(file, false);
                    fileNode.SelectedImageIndex = fileNode.ImageIndex;
                    parentNode.Nodes.Add(fileNode);
                }

                // 加载Excel文件
                foreach (var file in xlsFiles.Concat(xlsxFiles))
                {
                    var fileNode = new TreeNode(GetFileDisplayText(file))
                    {
                        Tag = file,
                        ImageKey = "default",
                        SelectedImageKey = "default"
                    };
                    fileNode.ImageIndex = GetSystemIconIndex(file, false);
                    fileNode.SelectedImageIndex = fileNode.ImageIndex;
                    parentNode.Nodes.Add(fileNode);
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (Exception) { }
        }

        /// <summary>获取目录下的子目录，自动忽略 .svn、.git、.wxd-work 等非内容文件夹，并根据全局设置过滤隐藏文件夹</summary>
        private static string[] GetSubDirectories(string path)
        {
            if (!Directory.Exists(path)) return Array.Empty<string>();
            var showHidden = CsvSettings.ShowHiddenFiles;
            return Directory.GetDirectories(path)
                .Where(d =>
                {
                    var name = Path.GetFileName(d);
                    if (IsVcsDir(name)) return false;
                    if (!showHidden)
                    {
                        try { return (File.GetAttributes(d) & FileAttributes.Hidden) != FileAttributes.Hidden; }
                        catch { return true; }
                    }
                    return true;
                })
                .ToArray();
        }

        /// <summary>检查目录名是否为版本控制目录或项目配置目录</summary>
        private static bool IsVcsDir(string dirName)
        {
            return dirName == ".svn" || dirName == ".git" || dirName == ".wxd-work";
        }

        /// <summary>检查目录下是否有符合条件的文件或子目录</summary>
        private bool HasChildFilesOrDirectories(string dirPath)
        {
            try
            {
                if (GetSubDirectories(dirPath).Length > 0)
                    return true;
                var showHidden = CsvSettings.ShowHiddenFiles;
                if (Directory.GetFiles(dirPath, "*.csv").Any(f => showHidden || !IsFileHidden(f)))
                    return true;
                if (Directory.GetFiles(dirPath, "*.xls").Any(f => showHidden || !IsFileHidden(f)))
                    return true;
                if (Directory.GetFiles(dirPath, "*.xlsx").Any(f => showHidden || !IsFileHidden(f)))
                    return true;
            }
            catch { }
            return false;
        }

        private static bool IsFileHidden(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.Hidden) == FileAttributes.Hidden; }
            catch { return false; }
        }

        private void UpdateTitle()
        {
            if (!string.IsNullOrEmpty(_currentDir))
                Text = $"CSV/Excel阅读器 - {_currentDir}";
            else
                Text = "CSV/Excel阅读器";
        }

        // ==================== VCS 状态集成 ====================
        /// <summary>初始化 VCS 状态检测（异步刷新，事件驱动 UI 更新）</summary>
        private async Task InitializeVcsStatusAsync()
        {
            if (string.IsNullOrEmpty(_currentDir)) return;
            if (IsDisposed) return;

            _currentVcsType = VersionControlHelper.DetectVcs(_currentDir);

            // 使用事件派发器 AddListener/RemoveListener 替代 static event +=/-=，
            // 避免多个 CsvReaderForm 实例间误删其他实例的订阅
            VcsStatusCache.RemoveListener(OnVcsStatusRefreshed);

            if (_currentVcsType != VcsType.None)
            {
                // 显示 VCS 操作面板
                ShowVcsPanel(true);

                // 先订阅事件再触发刷新，避免竞态条件（刷新完成但事件还没订阅）
                VcsStatusCache.AddListener(OnVcsStatusRefreshed);
                _ = VcsStatusCache.RefreshAsync(_currentDir);
            }
            else
            {
                // 无 VCS，隐藏 VCS 操作面板
                ShowVcsPanel(false);
            }
        }

        /// <summary>显示/隐藏 VCS 操作面板</summary>
        private void ShowVcsPanel(bool show)
        {
            if (InvokeRequired)
            {
                try { Invoke(() => ShowVcsPanel(show)); } catch { }
                return;
            }
            _btnVcsUpdate.Enabled = show;
            _chkShowConflictOnly.Enabled = show;
            if (show)
            {
                // 更新按钮文本
                _btnVcsUpdate.Text = _currentVcsType == VcsType.Svn ? "SVN更新" : "Git拉取";
            }
        }

        /// <summary>
        /// VCS 状态刷新完成回调 — 更新 TreeView 节点文本。
        /// 不仅处理 _currentDir（根目录）的刷新，也处理子文件夹的独立缓存刷新。
        /// </summary>
        private void OnVcsStatusRefreshed(object? sender, VcsDirectoryStatus status)
        {
            var refreshDir = status.DirectoryPath;

            // 只关心当前树中已展开的目录（_currentDir 及其子目录）
            if (!refreshDir.StartsWith(_currentDir, StringComparison.OrdinalIgnoreCase))
                return;

            if (InvokeRequired)
            {
                try { Invoke(() => OnVcsStatusRefreshed(sender, status)); }
                catch { }
                return;
            }

            if (IsDisposed || _treeFiles.IsDisposed) return;

            // 如果刷新失败，输出调试信息
            if (!string.IsNullOrEmpty(status.ErrorMessage))
            {
                Debug.WriteLine($"[VcsStatusCache] 刷新失败: {status.ErrorMessage}");
                return;
            }

            // 检测是否有冲突文件
            bool hasConflictedFiles = VcsStatusCache.HasAnyConflictedFiles(_currentDir);

            // 如果在冲突过滤模式，刷新冲突列表
            if (_showConflictOnly && string.Equals(refreshDir, _currentDir, StringComparison.OrdinalIgnoreCase))
            {
                ApplyFileFilter();
            }

            // 找到对应的树节点（从根开始查找）
            var targetNode = FindTreeNodeByPath(_treeFiles.Nodes, refreshDir);
            if (targetNode == null)
            {
                // 如果是根目录刷新，更新整个树
                if (string.Equals(refreshDir, _currentDir, StringComparison.OrdinalIgnoreCase))
                {
                    _treeFiles.BeginUpdate();
                    try
                    {
                        UpdateNodeTextWithVcsStatus(_treeFiles.Nodes);
                    }
                    catch (Exception ex)
                    {
                        ReaderLog.Exception("UpdateNodeTextWithVcsStatus(根)", ex);
                    }
                    finally
                    {
                        _treeFiles.EndUpdate();
                    }
                    _treeFiles.Invalidate(); // 触发 DrawNode 重绘，使用新颜色
                }
                // 非根目录找不到节点（节点可能还未展开），不做更新
                return;
            }

            // 更新该节点下的所有文件节点的文本（添加 VCS 状态前缀）
            _treeFiles.BeginUpdate();
            try
            {
                UpdateNodeTextWithVcsStatus(targetNode.Nodes);
            }
            catch (Exception ex)
            {
                ReaderLog.Exception("UpdateNodeTextWithVcsStatus(子目录)", ex);
            }
            finally
            {
                _treeFiles.EndUpdate();
            }

            // 同时更新该节点本身的文本（如果是文件夹且没有直接文件，文本不会变化，这没问题）
            UpdateNodeTextWithVcsStatusForSingleNode(targetNode);
            _treeFiles.Invalidate(); // 触发 DrawNode 重绘，使用新颜色
        }

        /// <summary>更新单个树节点的文本（如果是文件则添加 VCS 状态前缀）</summary>
        private void UpdateNodeTextWithVcsStatusForSingleNode(TreeNode node)
        {
            var fullPath = node.Tag as string;
            if (!string.IsNullOrEmpty(fullPath) && File.Exists(fullPath))
            {
                var status = VcsStatusCache.GetFileStatus(fullPath);
                var prefix = VcsStatusCache.GetStatusPrefix(status);
                var baseText = GetFileDisplayText(fullPath);
                node.Text = prefix + baseText;
            }
        }

        /// <summary>在树节点集合中查找指定路径的节点（递归）</summary>
        private static TreeNode? FindTreeNodeByPath(TreeNodeCollection nodes, string targetPath)
        {
            foreach (TreeNode node in nodes)
            {
                if (node.Tag is string nodePath &&
                    string.Equals(nodePath, targetPath, StringComparison.OrdinalIgnoreCase))
                    return node;
                if (node.Nodes.Count > 0)
                {
                    var found = FindTreeNodeByPath(node.Nodes, targetPath);
                    if (found != null) return found;
                }
            }
            return null;
        }

        /// <summary>递归更新树节点文本，添加 VCS 状态前缀</summary>
        private void UpdateNodeTextWithVcsStatus(TreeNodeCollection nodes)
        {
            foreach (TreeNode node in nodes)
            {
                var fullPath = node.Tag as string;
                if (!string.IsNullOrEmpty(fullPath) && (File.Exists(fullPath) || Directory.Exists(fullPath)))
                {
                    var status = VcsStatusCache.GetFileStatus(fullPath);
                    var prefix = VcsStatusCache.GetStatusPrefix(status);
                    var baseText = GetFileDisplayText(fullPath);
                    node.Text = prefix + baseText;
                }
                if (node.Nodes.Count > 0)
                {
                    UpdateNodeTextWithVcsStatus(node.Nodes);
                }
            }
        }

        /// <summary>OwnerDrawText 绘制节点 — 根据 VCS 状态设置文字颜色</summary>
        private void OnTreeViewDrawNode(object? sender, DrawTreeNodeEventArgs e)
        {
            // 如果节点没有 tag 或者不是文件路径，使用默认绘制
            // 注意：避免在绘制中调用 File.Exists（文件节点由 LoadChildrenToNode 添加，存在性已确认）
            if (e.Node.Tag is not string fullPath)
            {
                if (!IsTreeGlassActive)
                {
                    e.DrawDefault = true;
                    return;
                }
                // 壁纸开启时原生底色是 CLR_NONE，目录节点画不出选中高亮底，自绘保持视觉一致
                bool dirSelected = (e.State & TreeNodeStates.Selected) != 0;
                int rowRight0 = _treeFiles.ClientSize.Width;
                if (dirSelected)
                {
                    using var dirBg = new SolidBrush(_colorSelectedBg);
                    e.Graphics.FillRectangle(dirBg, new Rectangle(0, e.Bounds.Top, rowRight0, e.Bounds.Height));
                }
                else
                {
                    BlitTreeSlice(e.Graphics, 0, e.Bounds.Top, rowRight0, e.Bounds.Height);
                }
                DrawTreeIcon(e, -1);
                var dirTextRect = e.Bounds;
                dirTextRect.X += 2;
                dirTextRect.Width = Math.Max(20, rowRight0 - SizeColumnWidth - dirTextRect.X - 6);
                TextRenderer.DrawText(e.Graphics, e.Node.Text, _treeFiles.Font, dirTextRect,
                    dirSelected ? Theme.P.SelectionText : Theme.P.Text, Color.Empty,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                return;
            }

            // 背景：选中/非选中
            bool selected = (e.State & TreeNodeStates.Selected) != 0;
            var backColor = selected
                ? _colorSelectedBg
                : _treeFiles.BackColor;

            // 获取 VCS 状态对应的颜色
            var status = VcsStatusCache.GetFileStatus(fullPath);
            // Normal 的状态色是写死的黑色，深色底上等于隐形，这里回落到主题正文色；
            // 选中时状态色（如已删除的浅灰）压在淡彩选中底上同样看不清，统一改回选中文字色，
            // 状态提示还有行首图标和文字前缀，不必靠颜色硬撑
            var textColor = selected
                ? Theme.P.SelectionText
                : status == FileVcsStatus.Normal ? Theme.P.Text : VcsStatusCache.GetStatusColor(status);

            // 绘制背景：选中时整行高亮，右侧留出大小列后仍然铺满。
            // WinForms 在 OwnerDrawText 的 ITEMPREPAINT 里已经先用 BackColor 实底填过整行，
            // DrawNode 里壁纸开启时必须把切片条带贴回去，行才能透出壁纸
            bool glass = IsTreeGlassActive;
            int rowRight = _treeFiles.ClientSize.Width;
            if (selected || !glass)
            {
                using var bgBrush = new SolidBrush(backColor);
                e.Graphics.FillRectangle(bgBrush, new Rectangle(0, e.Bounds.Top, rowRight, e.Bounds.Height));
            }
            else
            {
                BlitTreeSlice(e.Graphics, 0, e.Bounds.Top, rowRight, e.Bounds.Height);
            }
            // 透明文字底：TextRenderer 遇 Color.Empty 不填底，文字直接压在切片上
            var textBack = glass && !selected ? Color.Empty : backColor;

            // 展开/收起标记：主题化 TreeView 的箭头只在悬停时出现，这里自绘常驻三角
            int glyphLeft = -1;
            if (e.Node.Nodes.Count > 0)
            {
                glyphLeft = Math.Max(2, e.Bounds.Left - TreeGlyphOffset);
                int gy = e.Bounds.Top + (e.Bounds.Height - 8) / 2;
                using var glyphBrush = new SolidBrush(selected ? Theme.P.SelectionText : Theme.P.Muted);
                Point[] arrow = e.Node.IsExpanded
                    ? new[] { new Point(glyphLeft, gy), new Point(glyphLeft + 8, gy), new Point(glyphLeft + 4, gy + 7) }
                    : new[] { new Point(glyphLeft, gy), new Point(glyphLeft, gy + 8), new Point(glyphLeft + 7, gy + 4) };
                e.Graphics.FillPolygon(glyphBrush, arrow);
            }

            // 绘制节点图标：背景填充会盖掉控件画的图，按 ImageList 自己补画一次
            DrawTreeIcon(e, glyphLeft);

            // 绘制文字
            var text = e.Node.Text;
            var textRect = e.Bounds;
            // 缩进图标宽度
            textRect.X += 2;
            textRect.Width = Math.Max(20, rowRight - SizeColumnWidth - textRect.X - 6);

            TextRenderer.DrawText(e.Graphics, text, _treeFiles.Font, textRect, textColor,
                textBack, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            // 大小列：目录和占位节点取不到长度，自然留空
            var sizeBytes = GetFileSize(fullPath);
            if (sizeBytes >= 0)
            {
                var sizeRect = new Rectangle(rowRight - SizeColumnWidth - 6, e.Bounds.Top, SizeColumnWidth, e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, FileBrowserPanel.FormatFileSize(sizeBytes), _treeFiles.Font, sizeRect,
                    selected ? Theme.P.SelectionText : Theme.P.Muted, textBack,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            }
        }

        /// <summary>文件大小：每个路径只 stat 一次，之后走缓存，避免绘制时反复访问磁盘</summary>
        private long GetFileSize(string path)
        {
            if (!_fileSizes.TryGetValue(path, out var len))
            {
                try { len = new System.IO.FileInfo(path).Length; }
                catch { len = -1; }
                _fileSizes[path] = len;
            }
            return len;
        }

        /// <summary>左侧列表列头：名称 / 大小，与行内右对齐的大小列共用宽度</summary>
        private void OnTreeHeaderPaint(object? sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            var rect = _pnlTreeHeader.ClientRectangle;

            using (var pen = new Pen(Theme.P.Divider, 1))
                g.DrawLine(pen, 0, rect.Bottom - 1, rect.Right, rect.Bottom - 1);

            var muted = Theme.P.Muted;
            TextRenderer.DrawText(g, "名称", Theme.Head,
                new Rectangle(8, 0, Math.Max(20, rect.Width - SizeColumnWidth - 14), rect.Height), muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, "大小", Theme.Head,
                new Rectangle(rect.Right - SizeColumnWidth - 6, 0, SizeColumnWidth, rect.Height), muted,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        // ==================== 左侧 TreeView 壁纸底 ====================

        /// <summary>左侧列表是原生 TreeView（OwnerDrawText），背景不走 OnPaintBackground；
        /// 与 FileBrowserPanel 的列表同套路：PREPAINT 阶段在 comctl32 绘制管线里铺
        /// 「壁纸切片 + 卡片遮罩」，原生底色给 CLR_NONE，非选中行文字直接压切片上。</summary>
        private bool IsTreeGlassActive => AppBackground.IsActive && _treeFiles.WallBack != null;

        private Bitmap? _treeBack;
        private string _treeBackKey = "";

        /// <summary>重建并挂上列表背景切片（按尺寸/位置/壁纸状态缓存）</summary>
        private void RebuildTreeBack()
        {
            InvalidateTreeBack();
            if (_treeFiles.IsDisposed || !_treeFiles.IsHandleCreated) return;
            _treeFiles.WallBack = GetTreeBack();
        }

        private void InvalidateTreeBack()
        {
            if (_treeFiles != null) _treeFiles.WallBack = null;
            _treeBack?.Dispose();
            _treeBack = null;
            _treeBackKey = "";
        }

        /// <summary>列表背景位图：壁纸切片 + 卡片玻璃层，按列表尺寸/位置与背景状态缓存。</summary>
        private Bitmap? GetTreeBack()
        {
            if (!AppBackground.IsActive) return null;
            var size = _treeFiles.ClientSize;
            if (size.Width <= 0 || size.Height <= 0) return null;

            var offset = Point.Empty;
            for (Control? c = _treeFiles; c != null && c is not Form; c = c.Parent)
                offset.Offset(c.Left, c.Top);
            string key = $"{size.Width}x{size.Height}@{offset.X},{offset.Y}:{AppBackground.StateStamp}";
            if (_treeBack != null && _treeBackKey == key && _treeBack.Size == size)
                return _treeBack;

            InvalidateTreeBack();
            var bmp = new Bitmap(size.Width, size.Height);
            using (var g = Graphics.FromImage(bmp))
            {
                if (!AppBackground.PaintSlice(_treeFiles, g))
                {
                    bmp.Dispose();
                    return null;
                }
                using var veil = new SolidBrush(AppBackground.Veil(Theme.P.Surface, AppBackground.CardAlphaFor(Theme.P.Surface)));
                g.FillRectangle(veil, new Rectangle(Point.Empty, size));
            }
            _treeBack = bmp;
            _treeBackKey = key;
            return bmp;
        }

        /// <summary>壁纸/主题变化后同步：重建切片，并把原生底色在实色与 CLR_NONE 之间切换。</summary>
        private void SyncTreeWallpaper()
        {
            if (_treeFiles == null || _treeFiles.IsDisposed) return;
            RebuildTreeBack();
            if (!_treeFiles.IsHandleCreated) return;
            if (_treeFiles.WallBack != null)
            {
                // 原生不再填底：目录节点（DrawDefault）的文字直接压在切片上
                SendMessage(_treeFiles.Handle, TVM_SETBKCOLOR, IntPtr.Zero, (IntPtr)CLR_NONE_TV);
            }
            else
            {
                var c = _treeFiles.BackColor;
                int solid = (c.B << 16) | (c.G << 8) | c.R;
                SendMessage(_treeFiles.Handle, TVM_SETBKCOLOR, IntPtr.Zero, (IntPtr)solid);
            }
            _treeFiles.Invalidate();
        }

        private void OnTreeWallpaperChanged()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(OnTreeWallpaperChanged)); } catch { }
                return;
            }
            SyncTreeWallpaper();
        }

        /// <summary>把列表切片的行条带贴回去（整图按 (0,0) 贴 + 裁剪到行，内容与 PREPAINT 铺的一致）</summary>
        private void BlitTreeSlice(Graphics g, int x, int y, int w, int h)
        {
            var slice = _treeFiles.WallBack;
            if (slice == null || w <= 0 || h <= 0) return;
            var state = g.Save();
            try
            {
                g.SetClip(new Rectangle(x, y, w, h));
                g.DrawImageUnscaled(slice, 0, 0);
            }
            finally
            {
                g.Restore(state);
            }
        }

        /// <summary>
        /// TreeView 子类：反射回来的 NM_CUSTOMDRAW PREPAINT 里铺壁纸切片。
        /// comctl32 会周期性用空矩形发 PREPAINT（悬停计时器），此时 hdc 是双缓冲缓存位图，
        /// 不看矩形就整张贴会把缓存里的行抹掉（同 FileBrowserPanel 的超级闪烁坑）。
        /// </summary>
        private sealed class GlassTreeView : TreeView
        {
            internal Bitmap? WallBack;
            internal Action? Scrolled;

            private const int OCM_NOTIFY = 0x204E;          // WM_REFLECT + WM_NOTIFY
            private const int NM_CUSTOMDRAW = -12;
            private const int CDDS_PREPAINT = 0x00000001;
            private const int WM_VSCROLL = 0x0115;
            private const int WM_HSCROLL = 0x0114;
            private const int WM_MOUSEWHEEL = 0x020A;
            private const int WM_KEYDOWN = 0x0100;

            [StructLayout(LayoutKind.Sequential)]
            private struct NMHDR
            {
                public IntPtr hwndFrom;
                public IntPtr idFrom;
                public int code;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct NMCUSTOMDRAW
            {
                public NMHDR hdr;
                public int dwDrawStage;
                public IntPtr hdc;
                public int left;
                public int top;
                public int right;
                public int bottom;
                public IntPtr dwItemSpec;
                public int uItemState;
                public IntPtr lItemlParam;
            }

            [DllImport("gdi32.dll")]
            private static extern int SaveDC(IntPtr hdc);
            [DllImport("gdi32.dll")]
            private static extern bool RestoreDC(IntPtr hdc, int saved);

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == OCM_NOTIFY && WallBack != null) BlitPrepaint(m.LParam);
                base.WndProc(ref m);
                switch (m.Msg)
                {
                    case WM_VSCROLL:
                    case WM_HSCROLL:
                    case WM_MOUSEWHEEL:
                        Scrolled?.Invoke();
                        break;
                    case WM_KEYDOWN:
                        int vk = (int)m.WParam;
                        if (vk == 0x26 || vk == 0x28 || vk == 0x21 || vk == 0x22 || vk == 0x24 || vk == 0x23)
                            Scrolled?.Invoke();
                        break;
                }
            }

            private void BlitPrepaint(IntPtr lParam)
            {
                var cd = Marshal.PtrToStructure<NMCUSTOMDRAW>(lParam);
                if (cd.hdr.hwndFrom != Handle || cd.hdr.code != NM_CUSTOMDRAW) return;
                if (cd.dwDrawStage != CDDS_PREPAINT) return;
                // 空矩形跳过；局部重绘（悬停行条带）只画更新区，避免覆盖缓存其他部分
                if (cd.right <= cd.left || cd.bottom <= cd.top) return;
                // GDI+ 会改动传入 DC 的映射/裁剪，comctl32 之后复用同一个 DC 画行
                int saved = SaveDC(cd.hdc);
                try
                {
                    using var g = Graphics.FromHdcInternal(cd.hdc);
                    g.SetClip(new Rectangle(cd.left, cd.top, cd.right - cd.left, cd.bottom - cd.top));
                    g.DrawImageUnscaled(WallBack, 0, 0);
                }
                finally
                {
                    RestoreDC(cd.hdc, saved);
                }
            }
        }

        private void DrawTreeIcon(DrawTreeNodeEventArgs e, int glyphLeft)
        {
            var imageList = _treeFiles.ImageList;
            int imageIndex = e.Node.ImageIndex;
            if (imageIndex < 0 && imageList != null && !string.IsNullOrEmpty(e.Node.ImageKey))
                imageIndex = imageList.Images.IndexOfKey(e.Node.ImageKey);
            if (imageList == null || imageIndex < 0 || imageIndex >= imageList.Images.Count) return;
            var image = imageList.Images[imageIndex];
            int iconX = Math.Max(2, e.Bounds.Left - image.Width - 4);
            // 有展开箭头时把图标右移，保证箭头和图标之间留 2px，不能互相遮挡
            if (glyphLeft >= 0)
                iconX = Math.Max(iconX, glyphLeft + 8 + 2);
            int iconY = e.Bounds.Top + (e.Bounds.Height - image.Height) / 2;
            e.Graphics.DrawImage(image, new Rectangle(iconX, iconY, image.Width, image.Height));
        }

        private void OnRefreshClick(object? sender, EventArgs e)
        {
            // 退出冲突模式
            if (_showConflictOnly)
            {
                _showConflictOnly = false;
                _chkShowConflictOnly.Checked = false;
            }
            if (!string.IsNullOrEmpty(_currentDir) && Directory.Exists(_currentDir))
            {
                LoadFilesAsync();
            }
        }

        private void OnHelpClick(object? sender, EventArgs e)
        {
            const string helpText = @"📊 CSV/Excel 阅读器 - 使用说明
━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

◆ 基本操作

  · 【选择目录】—— 选择包含 CSV 或 Excel 文件的文件夹
    （程序会自动递归扫描所有子目录中的表格文件）

  · 【刷新 ↻】—— 重新加载当前目录的文件列表
    （当目录内文件有变动时使用）

  · 【过滤文件】—— 输入关键词实时筛选文件名
    ├ 支持 || 运算符：匹配任意关键词（或）
    ├ 支持 && 运算符：同时匹配所有关键词（与）
    ├ 同时匹配文件名和备注名
    └ 按 Esc 键快速清空过滤，恢复完整目录树


◆ 高级内容搜索

  · 在文件列表上方的搜索框中输入关键词，点击搜索按钮
  · 异步遍历所有 CSV/Excel 文件内容，查找包含关键词的文件
  · 搜索过程中显示进度条，可随时点击取消按钮中断搜索
  · 搜索结果直接替换文件树，只显示匹配的文件
  · 取消搜索后自动恢复完整文件列表
  · 支持回车键快捷触发搜索


◆ 文件树操作

  · 以树形结构展示目录及子目录下所有 CSV/Excel 文件
  · 展开文件夹节点时异步加载子目录（延迟加载，避免卡顿）
  · 自动忽略 .svn / .git 等版本控制目录
  · 单击/双击文件节点在右侧标签页中打开文件

  · 右键菜单功能：
    ├ 打开文件：在右侧标签页中打开
    ├ 编辑文件：用系统默认程序打开（如 Excel）
    ├ 打开所在文件夹：在资源管理器中定位文件
    └ 设置备注名：为文件设置易识别的别名


◆ 支持的文件格式

  · CSV 文件（.csv）
    ├ 自动识别分隔符：逗号、制表符、分号等
    └ 集成 ExcelDataReader，支持多种编码格式

  · Excel 文件（.xls / .xlsx）
    └ 读取第一个工作表的内容


◆ 标签页操作

  · 点击标签页标题切换已打开的文件
  · 点击标签页上的 × 关闭文件
  · 右键标签页弹出菜单：关闭当前 / 关闭其它 / 关闭全部
  · 点击右上角 ▼ 按钮可快速定位到任意打开的标签页
  · 支持同时打开多个文件，无数量限制
  · 有备注名的文件，标签页标题显示备注名


◆ 表格操作

  · 【排序】—— 点击列标题按该列升序/降序排列
    （再次点击切换排序方向）

  · 【行过滤】—— 在表格上方过滤框中输入关键词筛选行
    ├ 支持 || 运算符（或）
    └ 支持 && 运算符（与）

  · 【行号】—— 最左侧行号区显示该行在源文件中的物理行号（CSV/Excel 的真实行），
    它不是数据列；描述类字段里有换行时，同一条记录只占一个行号（取起始行）
    ├ 左键点行号：标记该行（Ctrl 可多选），状态栏显示行号区间
    ├ 右键点行号：复制行号 / 只看该行号 / 跳转到行号 / 清除标记
    └ 高级过滤可用 @line 虚拟列：@line=128、@line>=100 and @line<=200

  · 【列选择】—— 点击列选择按钮勾选要显示/隐藏的列
    └ 列显隐状态自动保存到目录级配置中

  · 【重新加载】—— 点击重新加载按钮刷新当前表格数据

  · 【右键菜单】（点击单元格弹出）
    ├ 复制单元格：复制当前单元格内容
    ├ 编辑单元格：直接编辑单元格内容
    ├ 查看关联表：以独立窗口打开关联的目标文件并高亮匹配行
    └ 固定Tips：将当前单元格的关联提示信息钉在表格上


◆ 列关联（跨文件列关联分析）

  · 在列选择对话框中为每列配置关联目标
  · 设置关联的目标文件、目标列，以及可选的显示列
  · 显示列映射：将关联列的 ID 映射为目标文件中易读的名称
    （例如：技能ID 4002 映射为 火球术）
  · 鼠标悬停单元格时弹出 tooltip，显示关联信息
  · 匹配的单元格以绿色高亮，不匹配的以红色高亮
  · 关联表可通过右键菜单在独立窗口打开，支持高亮定位


◆ 版本历史对比

  · 打开 SVN 或 Git 管理的 CSV/Excel 文件时
  · 表格顶部自动显示历史记录按钮
  · 点击后打开版本对比窗口，展示所有提交历史
  · 选中两条记录即可对比任意两个版本的差异
  · 差异单元格以高亮颜色标记


◆ 文件备注

  · 为文件设置别名备注，便于识别
  · 树形列表和标签页标题都会显示备注名


◆ 目录级配置

  · 冻结行、表头行、列关联、列显隐、文件备注等配置信息
  · 自动存储在目录下的 .wxd-work/config.json 文件中
  · 可随文件夹一起移植到其他位置，保持配置不变";

            HelpForm.ShowHelp(this, "使用说明 - CSV/Excel 阅读器", helpText);
        }

        // ==================== VCS 操作按钮事件 ====================

        /// <summary>点击"更新"按钮 — 执行 SVN update 或 Git pull</summary>
        private async void OnVcsUpdateClick(object? sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(_currentDir) || _currentVcsType == VcsType.None)
            {
                ToastForm.ShowToast("当前目录不受 SVN 或 Git 管控", ToastKind.Warning);
                return;
            }

            _btnVcsUpdate.Enabled = false;
            _btnVcsUpdate.Text = "正在更新...";

            try
            {
                var vcsName = _currentVcsType == VcsType.Svn ? "SVN" : "Git";
                var result = await VersionControlHelper.UpdateAsync(_currentDir, _currentVcsType);

                if (!result.Started)
                {
                    ToastForm.ShowToast(result.ErrorMessage ?? "更新失败", ToastKind.Error, 5000);
                    return;
                }

                if (result.HasConflicts)
                {
                    var conflictSummary = string.Join(GlobalConst.NewLine, result.ConflictLines.Take(20));
                    if (result.ConflictLines.Count > 20)
                        conflictSummary += $"{GlobalConst.NewLine}... 以及另外 {result.ConflictLines.Count - 20} 行冲突信息";

                    var msg = $"{vcsName} 更新完成，但检测到 {result.ConflictLines.Count} 个冲突。{GlobalConst.NewLine}请手动解决冲突后提交。{GlobalConst.NewLine}{GlobalConst.NewLine}冲突详情：{GlobalConst.NewLine}{conflictSummary}";
                    AlertForm.Show(this, msg, $"{vcsName} 更新", AlertType.Warning);
                }
                else if (result.Success)
                {
                    ToastForm.ShowToast($"{vcsName} 更新成功", ToastKind.Info);
                }
                else
                {
                    ToastForm.ShowToast($"{vcsName} 更新失败：{ToastForm.Shorten(result.Error)}",
                        ToastKind.Error, 5000);
                    return;
                }

                // 刷新 VCS 状态和文件列表
                VcsStatusCache.Invalidate(_currentDir);
                await VcsStatusCache.RefreshAsync(_currentDir);
                OnRefreshClick(null, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                ToastForm.ShowToast($"更新操作异常: {ex.Message}", ToastKind.Error, 5000);
            }
            finally
            {
                _btnVcsUpdate.Enabled = true;
                _btnVcsUpdate.Text = "🔄 更新";
            }
        }

        /// <summary>点击"仅显示冲突"复选框 — 切换冲突过滤模式</summary>
        private async void OnShowConflictOnlyClick(object? sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(_currentDir) || _currentVcsType == VcsType.None)
            {
                AlertForm.Show(this, "当前目录不受 SVN 或 Git 管控。",
                    "提示", AlertType.Information);
                return;
            }

            // 切换状态
            if (_showConflictOnly)
            {
                // 退出冲突模式
                _showConflictOnly = false;
                _chkShowConflictOnly.Checked = false;
                _txtFileFilter.Text = "";
                ApplyFileFilter();
                return;
            }

            // 进入冲突模式：不检查是否有冲突文件，直接过滤，没有冲突则列表为空
            _showConflictOnly = true;
            _chkShowConflictOnly.Checked = true;
            _txtFileFilter.Text = "";
            ApplyFileFilter();
        }

        // ==================== 在 TabPage 中打开冲突解决面板 ====================
        /// <summary>在右侧 TabPage 中打开冲突解决面板</summary>
        private async Task OpenConflictResolveInTab(string filePath)
        {
            if (!System.IO.File.Exists(filePath)) return;

            // 检查是否已打开该文件的冲突解决页签
            var conflictTag = $"__conflict__{filePath}";
            foreach (TabPage tab in _tabContent.TabPages)
            {
                if (tab.Tag is string tag && tag == conflictTag)
                {
                    _tabContent.SelectedTab = tab;
                    return;
                }
            }

            var dir = Path.GetDirectoryName(filePath) ?? "";
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            int frozenRows, headerRowIndex, uniqueColumnIndex, mappingRowIndex;
            if (ext == ".csv")
            {
                frozenRows = CsvSettings.GetCsvFrozenRowsByDirectory(dir);
                headerRowIndex = CsvSettings.GetCsvHeaderRowIndexByDirectory(dir);
                uniqueColumnIndex = CsvSettings.GetCsvUniqueColumnIndexByDirectory(dir);
                mappingRowIndex = CsvSettings.GetCsvMappingRowIndexByDirectory(dir);
            }
            else
            {
                frozenRows = CsvSettings.GetExcelFrozenRowsByDirectory(dir);
                headerRowIndex = CsvSettings.GetExcelHeaderRowIndexByDirectory(dir);
                uniqueColumnIndex = CsvSettings.GetExcelUniqueColumnIndexByDirectory(dir);
                mappingRowIndex = CsvSettings.GetExcelMappingRowIndexByDirectory(dir);
            }

            try
            {
                // 加载本地版本
                var (localData, localFileData) = await Task.Run(() => ConflictResolveControl.LoadDataTableFromFile(filePath));
                if (localData == null)
                {
                    AlertForm.Show(this, $"无法读取文件: {filePath}", "错误", AlertType.Error);
                    return;
                }

                // 加载远程版本
                var tempDir = Path.Combine(Path.GetTempPath(), $"wxd_conflict_load_{Guid.NewGuid():N}");
                Directory.CreateDirectory(tempDir);

                string? remoteRevision = null;
                if (_currentVcsType == VcsType.Git)
                    remoteRevision = "MERGE_HEAD";
                else if (_currentVcsType == VcsType.Svn)
                    remoteRevision = "BASE";

                DataTable? remoteData = null;
                FileTableData? remoteFileData = null;
                if (!string.IsNullOrEmpty(remoteRevision))
                {
                    var exportResult = await VersionControlHelper.ExportRevisionAsync(
                        filePath, _currentVcsType, remoteRevision, tempDir);
                    if (exportResult.Success && exportResult.TempFile != null && File.Exists(exportResult.TempFile))
                    {
                        (remoteData, remoteFileData) = await Task.Run(() => ConflictResolveControl.LoadDataTableFromFile(exportResult.TempFile));
                    }
                }

                if (remoteData == null)
                {
                    // 拿不到远程版本就用本地兜底，行号同源所以本地解析结果可直接复用
                    remoteData = localData.Copy();
                    remoteFileData = localFileData;
                }

                // 创建冲突解决控件
                var control = new ConflictResolveControl(filePath, _currentVcsType,
                    remoteData, localData,
                    frozenRows, headerRowIndex,
                    rootDir: _currentDir,
                    uniqueColumnIndex: uniqueColumnIndex,
                    mappingRowIndex: mappingRowIndex,
                    remoteFileData: remoteFileData,
                    localFileData: localFileData,
                    cache: _cache)
                {
                    Dock = DockStyle.Fill
                };

                var tabPage = new TabPage($"⚠️ 冲突: {Path.GetFileName(filePath)}")
                {
                    Tag = conflictTag,
                    ToolTipText = filePath,
                    BackColor = _colorSurface
                };
                tabPage.Controls.Add(control);
                _tabContent.TabPages.Add(tabPage);
                _tabContent.SelectedTab = tabPage;
                AddCloseButtonToTab(tabPage);

                // 监听保存完成事件
                control.SaveCompleted += (s, e) =>
                {
                    // 刷新 VCS 状态
                    VcsStatusCache.Invalidate(_currentDir);
                    _ = VcsStatusCache.RefreshAsync(_currentDir);

                    // 如果在冲突模式，刷新冲突列表
                    if (_showConflictOnly)
                    {
                        ApplyFileFilter();
                    }
                };

                // 异步加载对比数据
                await control.LoadComparisonAsync();

                // 清理临时文件
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
            catch (Exception ex)
            {
                AlertForm.Show(this, $"打开冲突解决面板失败: {ex.Message}",
                    "错误", AlertType.Error, exception: ex);
            }
        }

        // ==================== 异步加载文件 ====================
        private async void LoadFilesAsync()
        {
            ReaderLog.Write($"LoadFilesAsync 开始 dir={_currentDir}");
            // 重新扫描目录，大小缓存作废
            _fileSizes.Clear();

            // 取消之前的加载任务
            _loadingCts?.Cancel();
            _loadingCts = new CancellationTokenSource();
            var token = _loadingCts.Token;

            _treeFiles.Nodes.Clear();
            _allFiles.Clear();

            try
            {
                await Task.Run(() =>
                {
                    // 扫描所有文件（保持与之前一致，用于过滤和关联表）
                    var files = new List<FileInfo>();
                    ScanDirectory(_currentDir, _currentDir, files, token);
                    lock (_lockObj)
                    {
                        _allFiles = files;
                    }
                });
                if (!token.IsCancellationRequested)
                {
                    ReaderLog.Write($"目录扫描完成 dir={_currentDir}");
                    this.Invoke(() =>
                    {
                        try
                        {
                            _fileRemarks = CsvSettings.GetFileRemarksByDirectory(_currentDir);
                            BuildTreeFromRoot();
                            ApplyFileFilter();
                            ReaderLog.Write($"树构建完成 dir={_currentDir}");
                            // VCS 状态检测
                            _ = InitializeVcsStatusAsync();
                        }
                        catch (Exception uiEx)
                        {
                            ReaderLog.Exception("LoadFilesAsync UI 更新", uiEx);
                            throw;
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
                // 忽略取消异常
            }
            catch (Exception ex)
            {
                ReaderLog.Exception("LoadFilesAsync", ex);
                this.Invoke(() =>
                {
                    AlertForm.Show(this, $"加载文件失败:" + GlobalConst.NewLine + ex.Message, "错误", AlertType.Error, exception: ex);
                });
            }
        }

        private void ScanFiles(string rootDir, CancellationToken token)
        {
            var files = new List<FileInfo>();
            ScanDirectory(rootDir, rootDir, files, token);
            lock (_lockObj)
            {
                _allFiles = files;
            }
        }

        private void ScanDirectory(string currentDir, string rootDir, List<FileInfo> files, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();

            try
            {
                var showHidden = CsvSettings.ShowHiddenFiles;

                // 获取当前目录的CSV文件
                foreach (var file in Directory.GetFiles(currentDir, "*.csv"))
                {
                    token.ThrowIfCancellationRequested();
                    if (!showHidden)
                    {
                        try { if ((File.GetAttributes(file) & FileAttributes.Hidden) == FileAttributes.Hidden) continue; } catch { }
                    }
                    var relativePath = GetRelativePath(rootDir, file);
                    files.Add(new FileInfo
                    {
                        Name = Path.GetFileName(file),
                        FullPath = file,
                        RelativePath = relativePath,
                        Type = FileType.Csv
                    });
                }

                // 获取当前目录的Excel文件
                foreach (var ext in new[] { "*.xls", "*.xlsx" })
                {
                    foreach (var file in Directory.GetFiles(currentDir, ext))
                    {
                        if (token.IsCancellationRequested)
                            return;
                        if (!showHidden)
                        {
                            try { if ((File.GetAttributes(file) & FileAttributes.Hidden) == FileAttributes.Hidden) continue; } catch { }
                        }
                        var relativePath = GetRelativePath(rootDir, file);
                        files.Add(new FileInfo
                        {
                            Name = Path.GetFileName(file),
                            FullPath = file,
                            RelativePath = relativePath,
                            Type = FileType.Excel
                        });
                    }
                }

                // 递归子目录（GetSubDirectories 已内置隐藏过滤）
                foreach (var subDir in GetSubDirectories(currentDir))
                {
                    token.ThrowIfCancellationRequested();
                    ScanDirectory(subDir, rootDir, files, token);
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (Exception) { }
        }

        private string GetRelativePath(string basePath, string fullPath)
        {
            if (fullPath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
            {
                var relative = fullPath.Substring(basePath.Length).TrimStart(Path.DirectorySeparatorChar);
                return relative;
            }
            return fullPath;
        }

        // ==================== 统一状态栏更新 ====================
        /// <summary>统一更新文件数量状态栏，显示三层匹配信息</summary>
        /// <param name="totalFiles">总文件数</param>
        /// <param name="fileNameMatch">文件名匹配数（-1=无过滤）</param>
        /// <param name="contentMatch">内容匹配数（-1=无内容搜索）</param>
        private void UpdateFileCountLabel(int totalFiles, int fileNameMatch, int contentMatch)
        {
            // 无任何过滤
            if (fileNameMatch < 0 && contentMatch < 0)
            {
                _lblFileCount.Text = $"共 {totalFiles} 个文件";
                return;
            }

            var parts = new List<string> { $"共 {totalFiles} 个文件" };

            // 文件名匹配
            if (fileNameMatch >= 0)
                parts.Add($"文件匹配{fileNameMatch}个");

            // 内容匹配
            if (contentMatch >= 0)
                parts.Add($"内容匹配{contentMatch}个");

            _lblFileCount.Text = string.Join("  ", parts);
        }

        // ==================== 构建树形结构 ====================
        private void BuildTreeFromRoot()
        {
            _treeFiles.BeginUpdate();
            _treeFiles.Nodes.Clear();

            if (string.IsNullOrEmpty(_currentDir) || !Directory.Exists(_currentDir))
            {
                _treeFiles.EndUpdate();
                UpdateFileCountLabel(0, -1, -1);
                return;
            }

            // 创建根节点（使用目录名）
            var rootNode = new TreeNode(Path.GetFileName(_currentDir))
            {
                Tag = _currentDir,
                ImageKey = "folder",
                SelectedImageKey = "folder"
            };
            rootNode.ImageIndex = GetSystemIconIndex(_currentDir, true);
            rootNode.SelectedImageIndex = rootNode.ImageIndex;

            // 添加占位节点以显示展开箭头（延迟加载）
            rootNode.Nodes.Add(new TreeNode("__placeholder__") { Tag = "__placeholder__" });

            _treeFiles.Nodes.Add(rootNode);
            rootNode.Expand();

            _treeFiles.EndUpdate();

            UpdateFileCountLabel(_allFiles.Count, _fileNameMatchCount, _contentMatchCount);
        }

        // ==================== 文件过滤 ====================
        private void OnFileFilterChanged(object? sender, EventArgs e)
        {
            _filterDebounceTimer?.Stop();
            _filterDebounceTimer?.Start();
        }

        private void ApplyFileFilter()
        {
            var filter = _txtFileFilter.Text.Trim();

            // 冲突过滤模式
            if (_showConflictOnly)
            {
                // 过滤出所有冲突文件
                var conflictedFiles = _allFiles
                    .Where(f => VcsStatusCache.GetFileStatus(f.FullPath) == FileVcsStatus.Conflicted)
                    .OrderBy(f => f.RelativePath)
                    .ToList();

                if (conflictedFiles.Count == 0)
                {
                    _treeFiles.BeginUpdate();
                    _treeFiles.Nodes.Clear();
                    _treeFiles.EndUpdate();
                    _lblFileCount.Text = "无冲突文件";
                    return;
                }

                // 如果还有文本过滤，取交集
                if (!string.IsNullOrEmpty(filter))
                {
                    var processedFilter = filter.Replace("||", " | ").Replace("&&", " & ");
                    conflictedFiles = conflictedFiles
                        .Where(f =>
                        {
                            var remark = _fileRemarks.TryGetValue(f.RelativePath, out var r) ? r : "";
                            return MatchesFilter(f.RelativePath, processedFilter) ||
                                   (!string.IsNullOrEmpty(remark) && MatchesFilter(remark, processedFilter));
                        })
                        .ToList();
                }

                BuildFilteredTreeFromFiles(conflictedFiles);
                _lblFileCount.Text = $"冲突文件: {conflictedFiles.Count} 个（总{_allFiles.Count}）";
                return;
            }

            // 正常过滤逻辑（任何文件名过滤操作都清除内容搜索计数，因为可见文件列表已改变）
            _contentMatchCount = -1;

            if (string.IsNullOrEmpty(filter))
            {
                _fileNameMatchCount = -1;
                BuildTreeFromRoot();
            }
            else
            {
                var processedFilter = filter.Replace("||", " | ").Replace("&&", " & ");
                var matchedFiles = _allFiles
                    .Where(f =>
                    {
                        var remark = _fileRemarks.TryGetValue(f.RelativePath, out var r) ? r : "";
                        return MatchesFilter(f.RelativePath, processedFilter) ||
                               (!string.IsNullOrEmpty(remark) && MatchesFilter(remark, processedFilter));
                    })
                    .OrderBy(f => f.RelativePath)
                    .ToList();

                _fileNameMatchCount = matchedFiles.Count;
                BuildFilteredTreeFromFiles(matchedFiles);
            }
        }

        /// <summary>根据过滤后的文件列表构建全展开的过滤树</summary>
        private void BuildFilteredTreeFromFiles(List<FileInfo> matchedFiles)
        {
            _treeFiles.BeginUpdate();
            _treeFiles.Nodes.Clear();

            if (matchedFiles.Count == 0)
            {
                _treeFiles.EndUpdate();
                UpdateFileCountLabel(_allFiles.Count, _fileNameMatchCount, _contentMatchCount);
                return;
            }

            // 使用字典按目录路径组织节点，key 为目录路径
            var dirNodes = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
            var rootDir = _currentDir;

            // 创建根节点
            var rootName = Path.GetFileName(rootDir);
            var rootNode = new TreeNode(rootName)
            {
                Tag = rootDir,
                ImageKey = "folder",
                SelectedImageKey = "folder"
            };
            rootNode.ImageIndex = GetSystemIconIndex(rootDir, true);
            rootNode.SelectedImageIndex = rootNode.ImageIndex;
            _treeFiles.Nodes.Add(rootNode);
            dirNodes[rootDir] = rootNode;

            foreach (var file in matchedFiles)
            {
                var dirPath = Path.GetDirectoryName(file.FullPath) ?? rootDir;
                TreeNode parentNode = GetOrCreateParentNode(dirPath, rootDir, dirNodes);

                var fileNode = new TreeNode(GetFileDisplayText(file.FullPath))
                {
                    Tag = file.FullPath,
                    ImageKey = "default",
                    SelectedImageKey = "default"
                };
                fileNode.ImageIndex = GetSystemIconIndex(file.FullPath, false);
                fileNode.SelectedImageIndex = fileNode.ImageIndex;
                parentNode.Nodes.Add(fileNode);
            }

            // 展开所有节点
            _treeFiles.ExpandAll();

            _treeFiles.EndUpdate();
            // 不在这里设置 _fileNameMatchCount / _contentMatchCount，由调用者（ApplyFileFilter 或 OnContentSearchClick）负责设置
            UpdateFileCountLabel(_allFiles.Count, _fileNameMatchCount, _contentMatchCount);
        }

        /// <summary>获取或创建文件所在的父目录节点（递归创建缺失的中间目录）</summary>
        private TreeNode GetOrCreateParentNode(string dirPath, string rootDir, Dictionary<string, TreeNode> dirNodes)
        {
            if (dirNodes.TryGetValue(dirPath, out var node))
                return node;

            // 递归创建父节点
            var parentDir = Path.GetDirectoryName(dirPath);
            if (parentDir == null || string.Equals(dirPath, rootDir, StringComparison.OrdinalIgnoreCase))
                return dirNodes[rootDir];

            // 如果父目录不在根目录范围内，挂在根下
            if (!parentDir.StartsWith(rootDir, StringComparison.OrdinalIgnoreCase))
                return dirNodes[rootDir];

            var parentNode = GetOrCreateParentNode(parentDir, rootDir, dirNodes);

            var thisNode = new TreeNode(Path.GetFileName(dirPath))
            {
                Tag = dirPath,
                ImageKey = "folder",
                SelectedImageKey = "folder"
            };
            thisNode.ImageIndex = GetSystemIconIndex(dirPath, true);
            thisNode.SelectedImageIndex = thisNode.ImageIndex;
            parentNode.Nodes.Add(thisNode);
            dirNodes[dirPath] = thisNode;
            return thisNode;
        }

        private bool MatchesFilter(string text, string filter)
        {
            if (string.IsNullOrEmpty(filter))
                return true;

            if (filter.Contains('|'))
            {
                var terms = filter.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                return terms.Any(t => text.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0);
            }
            else if (filter.Contains('&'))
            {
                var terms = filter.Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                return terms.All(t => text.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0);
            }
            else
            {
                return text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }

        // ==================== 树文件选择处理 ====================
        private void OnTreeViewClick(object? sender, TreeNodeMouseClickEventArgs e)
        {
            // 只响应左键点击，右键由 OnTreeViewMouseDown 处理
            if (e.Button != MouseButtons.Left) return;

            var fullPath = e.Node.Tag as string ?? "";
            if (System.IO.File.Exists(fullPath))
            {
                if (_showConflictOnly)
                {
                    // 冲突模式下点击文件打开冲突解决面板
                    _ = OpenConflictResolveInTab(fullPath);
                }
                else
                {
                    var fileType = DetectFileType(fullPath);
                    OpenFile(fullPath, fileType);
                }
            }
            else if (Directory.Exists(fullPath) && e.X < e.Node.Bounds.Left - 6)
            {
                // 点在展开标记（含图标）这一格里：单击直接展开/收起，不必双击
                e.Node.Toggle();
                _treeFiles.Invalidate();
            }
        }

        private void OnTreeViewDoubleClick(object? sender, TreeNodeMouseClickEventArgs e)
        {
            // 只响应左键双击
            if (e.Button != MouseButtons.Left) return;

            var fullPath = e.Node.Tag as string ?? "";
            if (System.IO.File.Exists(fullPath))
            {
                if (_showConflictOnly)
                {
                    // 冲突模式下双击打开冲突解决面板
                    _ = OpenConflictResolveInTab(fullPath);
                }
                else
                {
                    var fileType = DetectFileType(fullPath);
                    OpenFile(fullPath, fileType);
                }
            }
        }

        /// <summary>文件树节点右键菜单</summary>
        private void OnTreeViewMouseDown(object? sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            var hitInfo = _treeFiles.HitTest(e.X, e.Y);
            if (hitInfo?.Node == null) return;
            var node = hitInfo.Node;
            var fullPath = node.Tag as string ?? "";

            // 选中当前右键点击的节点
            _treeFiles.SelectedNode = node;

            var ctx = new ContextMenuStrip();
            ctx.Font = Theme.Body;

            // 1. 设置别名（仅文件节点可用）
            var isFile = System.IO.File.Exists(fullPath);
            var mnuRemark = new ToolStripMenuItem("设置别名");
            mnuRemark.Enabled = isFile;
            mnuRemark.Click += (s, args) =>
            {
                if (!isFile) return;
                var relativePath = GetRelativePath(_currentDir, fullPath);
                var currentRemark = _fileRemarks.TryGetValue(relativePath, out var r) ? r : "";
                using var inputForm = new Form
                {
                    Text = "设置别名",
                    ClientSize = new Size(380, 120),
                    StartPosition = FormStartPosition.CenterParent,
                    FormBorderStyle = FormBorderStyle.FixedDialog,
                    MaximizeBox = false,
                    MinimizeBox = false,
                    Font = Theme.Body,
                    BackColor = Theme.P.Window
                };
                var lbl = new Label
                {
                    Text = "为文件 \"" + Path.GetFileName(fullPath) + "\" 设置别名：（留空则清除别名）",
                    Location = new Point(ThemeMetrics.Margin, ThemeMetrics.RowPad),
                    Size = new Size(inputForm.ClientSize.Width - ThemeMetrics.Margin * 2, 32),
                    AutoSize = false,
                    ForeColor = Theme.P.Text
                };
                var field = new ThemeField
                {
                    Location = new Point(ThemeMetrics.Margin, 48),
                    Size = new Size(inputForm.ClientSize.Width - ThemeMetrics.Margin * 2, ThemeMetrics.RowH)
                };
                field.Edit.Text = currentRemark;

                var btnClear = DialogButtonBar.Make("清除");
                var btnOk = DialogButtonBar.Make("确定", primary: true);
                btnOk.DialogResult = DialogResult.OK;
                btnClear.DialogResult = DialogResult.Cancel;

                var btnBar = DialogButtonBar.Create(out _);
                btnBar.Controls.Add(btnOk);
                btnBar.Controls.Add(btnClear);
                DialogButtonBar.LayoutRight(btnBar, btnClear, btnOk);

                inputForm.Controls.AddRange(new Control[] { lbl, field, btnBar });
                inputForm.AcceptButton = btnOk;
                inputForm.CancelButton = btnClear;
                if (inputForm.ShowDialog(this) == DialogResult.OK)
                {
                    var trimmed = field.Edit.Text.Trim();
                    if (trimmed != currentRemark)
                    {
                        CsvSettings.SetFileRemark(_currentDir, relativePath, trimmed);
                        if (string.IsNullOrEmpty(trimmed))
                            _fileRemarks.Remove(relativePath);
                        else
                            _fileRemarks[relativePath] = trimmed;
                        // 刷新树显示
                        _treeFiles.BeginUpdate();
                        node.Text = GetFileDisplayText(fullPath);
                        _treeFiles.EndUpdate();
                        // 同步更新已打开的页签标题
                        foreach (TabPage tab in _tabContent.TabPages)
                        {
                            if (tab.Tag is string tabPath && tabPath.Equals(fullPath, StringComparison.OrdinalIgnoreCase))
                            {
                                tab.Text = GetFileDisplayText(fullPath);
                                break;
                            }
                        }
                    }
                }
            };

            // 2. 打开表格（和左键单击一样）
            var mnuOpen = new ToolStripMenuItem("打开表格");
            mnuOpen.Enabled = System.IO.File.Exists(fullPath);
            mnuOpen.Click += (s, args) =>
            {
                if (System.IO.File.Exists(fullPath))
                    OpenFile(fullPath, DetectFileType(fullPath));
            };

            // 3. 编辑表格（用系统默认编辑器打开）
            var mnuEdit = new ToolStripMenuItem("编辑表格");
            mnuEdit.Enabled = System.IO.File.Exists(fullPath);
            mnuEdit.Click += (s, args) => OpenFileInSystemEditor(fullPath);

            // 4. 复制文件名（不含后缀）
            var mnuCopyFileName = new ToolStripMenuItem("复制文件名");
            mnuCopyFileName.Enabled = isFile;
            mnuCopyFileName.Click += (s, args) => CopyFileNameToClipboard(fullPath);

            // 5. 复制文件路径（完整路径）
            var mnuCopyFilePath = new ToolStripMenuItem("复制文件路径");
            mnuCopyFilePath.Enabled = isFile;
            mnuCopyFilePath.Click += (s, args) => CopyFilePathToClipboard(fullPath);

            // 6. 打开文件夹（定位到该文件）
            var mnuOpenFolder = new ToolStripMenuItem("打开所在文件夹");
            mnuOpenFolder.Enabled = !string.IsNullOrEmpty(fullPath);
            mnuOpenFolder.Click += (s, args) =>
            {
                try
                {
                    string folderPath = System.IO.File.Exists(fullPath)
                        ? System.IO.Path.GetDirectoryName(fullPath) ?? ""
                        : fullPath;
                    if (!string.IsNullOrEmpty(folderPath) && System.IO.Directory.Exists(folderPath))
                    {
                        // explorer /select,"filepath" 可定位到具体文件
                        string arg = System.IO.File.Exists(fullPath)
                            ? $"/select,\"{fullPath}\""
                            : $"\"{folderPath}\"";
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = "explorer",
                            Arguments = arg,
                            UseShellExecute = true
                        });
                    }
                }
                catch (Exception ex)
                {
                    AlertForm.Show(this, $"无法打开文件夹: {ex.Message}", "错误", AlertType.Error, exception: ex);
                }
            };

            // 7. 历史记录对比（始终显示，点击时检测 VCS 类型）
            var mnuHistory = new ToolStripMenuItem("历史记录对比");
            mnuHistory.Enabled = isFile;
            mnuHistory.Click += (s, args) =>
            {
                if (!System.IO.File.Exists(fullPath)) return;
                var vcsType = VersionControlHelper.DetectVcs(fullPath);
                if (vcsType == VcsType.None)
                {
                    AlertForm.Show(this,
                        "此文件不受 SVN 或 Git 管控，无法进行历史记录对比。",
                        "非受控文件", AlertType.Information);
                    return;
                }

                var ext = Path.GetExtension(fullPath).ToLowerInvariant();
                int frozenRows, headerRowIndex, uniqueColumnIndex, mappingRowIndex;
                if (ext == ".csv")
                {
                    frozenRows = CsvSettings.GetCsvFrozenRowsByDirectory(_currentDir);
                    headerRowIndex = CsvSettings.GetCsvHeaderRowIndexByDirectory(_currentDir);
                    uniqueColumnIndex = CsvSettings.GetCsvUniqueColumnIndexByDirectory(_currentDir);
                    mappingRowIndex = CsvSettings.GetCsvMappingRowIndexByDirectory(_currentDir);
                }
                else
                {
                    frozenRows = CsvSettings.GetExcelFrozenRowsByDirectory(_currentDir);
                    headerRowIndex = CsvSettings.GetExcelHeaderRowIndexByDirectory(_currentDir);
                    uniqueColumnIndex = CsvSettings.GetExcelUniqueColumnIndexByDirectory(_currentDir);
                    mappingRowIndex = CsvSettings.GetExcelMappingRowIndexByDirectory(_currentDir);
                }
                // 获取列可见性配置
                string relPath;
                if (!string.IsNullOrEmpty(_currentDir) && fullPath.StartsWith(_currentDir, StringComparison.OrdinalIgnoreCase))
                    relPath = fullPath.Substring(_currentDir.Length).TrimStart(Path.DirectorySeparatorChar);
                else
                    relPath = Path.GetFileName(fullPath);
                var columnVisibility = CsvSettings.GetColumnVisibility(_currentDir, relPath);
                var form = new VersionCompareForm(fullPath, vcsType, frozenRows, headerRowIndex,
                    rootDir: _currentDir, columnVisibility: columnVisibility,
                    uniqueColumnIndex: uniqueColumnIndex, mappingRowIndex: mappingRowIndex,
                    cache: _cache);
                form.Show();
            };

            // 8. 编辑冲突（仅冲突文件可用）
            var mnuEditConflict = new ToolStripMenuItem("编辑冲突");
            mnuEditConflict.Enabled = isFile && VcsStatusCache.GetFileStatus(fullPath) == FileVcsStatus.Conflicted;
            mnuEditConflict.Click += async (s, args) =>
            {
                if (!isFile) return;
                await OpenConflictResolveInTab(fullPath);
            };

            ctx.Items.AddRange(new ToolStripItem[]
            {
                mnuRemark,
                new ToolStripSeparator(),
                mnuOpen,
                mnuEdit,
                new ToolStripSeparator(),
                mnuCopyFileName,
                mnuCopyFilePath,
                new ToolStripSeparator(),
                mnuOpenFolder,
                mnuHistory,
                new ToolStripSeparator(),
                mnuEditConflict,
            });
            ctx.Show(_treeFiles, e.Location);
        }

        private static FileType DetectFileType(string filePath)
        {
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".csv") return FileType.Csv;
            return FileType.Excel;
        }

        // ==================== 文件打开处理 ====================
        private void OpenFile(string filePath, FileType fileType)
        {
            // 检查是否已经打开
            foreach (TabPage tab in _tabContent.TabPages)
            {
                if (tab.Tag is string path && path.Equals(filePath, StringComparison.OrdinalIgnoreCase))
                {
                    _tabContent.SelectedTab = tab;
                    return;
                }
            }

            var options = new TableBrowserOptions(filePath)
            {
                PaneIndex = _paneIndex,
                RootDir = _currentDir,
                InitialContentFilter = _lastContentSearchKeyword,
                Cache = _cache,   // ★ 本窗口所有标签页共用一份表格数据缓存
            };
            Control viewer = new TableBrowserControl(options) { Dock = DockStyle.Fill };

            // 创建新标签页（有备注时显示"备注名 (文件名)"）
            var tabPage = new TabPage(GetFileDisplayText(filePath))
            {
                Tag = filePath,
                ToolTipText = filePath,
                BackColor = _colorSurface
            };
            tabPage.Controls.Add(viewer);
            // 插页签的多轮重绘冻结后一次上屏，避免页签底/表格默认色露中间帧
            RedrawSuspended(() =>
            {
                _tabContent.TabPages.Add(tabPage);
                _tabContent.SelectedTab = tabPage;
                tabPage.CreateControl();
                AddCloseButtonToTab(tabPage);
            });

            // 注册关联表事件
            if (viewer is TableBrowserControl browserControl)
            {
                browserControl.LinkTableRequested += OnViewerLinkTableRequested;
                browserControl.EditLinkTableRequested += OnViewerEditLinkTableRequested;
            }
        }

        /// <summary>处理查看控件的关联表请求 — 以独立新窗口打开关联文件</summary>
        private void OnViewerLinkTableRequested(object? sender, EventArgs e)
        {
            using var dialog = new LinkTableSelectorDialog(
                _allFiles.Select(f =>
                {
                    var display = GetFileDisplayText(f.FullPath);
                    return (display, f.FullPath);
                }).ToList());
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                var linkedPath = dialog.SelectedFilePath;
                if (string.IsNullOrEmpty(linkedPath) || !File.Exists(linkedPath)) return;

                // 在新独立窗口中打开关联文件，标题栏也使用备注名显示
                var displayName = GetFileDisplayText(linkedPath);
                var linkOptions = new TableBrowserOptions(linkedPath) { RootDir = _currentDir, Cache = _cache };
                var standaloneForm = new CsvReaderStandaloneForm(linkOptions, new LinkOpenOptions { DisplayName = displayName });
                standaloneForm.Show(this);
            }
        }

        /// <summary>处理编辑关联表请求 — 在当前窗体的标签页中打开关联文件</summary>
        private void OnViewerEditLinkTableRequested(object? sender, TableBrowserControl.EditLinkTableEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.TargetFilePath) && File.Exists(e.TargetFilePath))
            {
                OpenFile(e.TargetFilePath, DetectFileType(e.TargetFilePath));
            }
        }

        private void AddCloseButtonToTab(TabPage tabPage)
        {
            // 事件处理程序只在第一次添加标签页时注册一次
            if (!_tabCloseHandlerAdded)
            {
                _tabCloseHandlerAdded = true;

                // 使用TabControl的MouseDown事件处理关闭与右键菜单
                _tabContent.MouseDown += (s, e) =>
                {
                    for (int i = 0; i < _tabContent.TabPages.Count; i++)
                    {
                        var tabRect = _tabContent.GetTabRect(i);
                        var closeRect = new Rectangle(tabRect.Right - 16, tabRect.Top + 4, 12, 12);

                        if (e.Button == MouseButtons.Left && closeRect.Contains(e.Location))
                        {
                            CloseTab(i);
                            return;
                        }
                        if (e.Button == MouseButtons.Right && tabRect.Contains(e.Location))
                        {
                            ShowTabContextMenu(_tabContent.PointToScreen(e.Location), i);
                            return;
                        }
                    }
                };

                // 重绘标签页以显示关闭按钮和圆角
                _tabContent.DrawMode = TabDrawMode.OwnerDrawFixed;
                _tabContent.DrawItem += (s, e) =>
                {
                    var tabPage = _tabContent.TabPages[e.Index];
                    var tabRect = _tabContent.GetTabRect(e.Index);
                    bool isSelected = _tabContent.SelectedIndex == e.Index;

                    // 页签本体四周留了 2px 缝，先按皮肤底色铺一层，否则缝里露的是 comctl32 的系统灰。
                    // 这里只能铺自己这一格：DrawItem 给的 Graphics 没有裁到本页签矩形（ClipBounds 是无限大），
                    // 用 Clear 会把整条页签带连同别处画好的页签一起刷掉，最后只剩画得最晚的那个页签。
                    using (var bandBrush = new SolidBrush(Theme.P.Window))
                        e.Graphics.FillRectangle(bandBrush, tabRect);

                    // 选中页签底部多延伸2px，与内容区无缝衔接
                    int bottomExtra = isSelected ? 2 : 0;
                    var roundRect = new Rectangle(
                        tabRect.X + 2, tabRect.Y + 2,
                        tabRect.Width - 4, tabRect.Height - 2 + bottomExtra);
                    int radius = 6;

                    Color bgColor, borderColor;
                    if (isSelected)
                    {
                        bgColor = Theme.P.Accent;
                        borderColor = Theme.P.Accent;
                    }
                    else
                    {
                        bgColor = Theme.P.Selection;
                        borderColor = Theme.P.Border;
                    }

                    using (var path = new GraphicsPath())
                    {
                        // 顶部左圆角
                        path.AddArc(roundRect.X, roundRect.Y, radius * 2, radius * 2, 180, 90);
                        // 顶部右圆角
                        path.AddArc(roundRect.Right - radius * 2, roundRect.Y, radius * 2, radius * 2, 270, 90);
                        // 右侧直线
                        path.AddLine(roundRect.Right, roundRect.Y + radius, roundRect.Right, roundRect.Bottom);
                        // 底部直线（无圆角）
                        path.AddLine(roundRect.Right, roundRect.Bottom, roundRect.X, roundRect.Bottom);
                        // 左侧直线
                        path.AddLine(roundRect.X, roundRect.Bottom, roundRect.X, roundRect.Y + radius);
                        path.CloseFigure();

                        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

                        using (var brush = new SolidBrush(bgColor))
                        {
                            e.Graphics.FillPath(brush, path);
                        }

                        // 绘制圆角边框
                        using (var pen = new Pen(borderColor, 1f))
                        {
                            e.Graphics.DrawPath(pen, path);
                        }
                    }

                    // 绘制文本
                    var textRect = new Rectangle(tabRect.X + 10, tabRect.Y + 4, tabRect.Width - 32, tabRect.Height - 8);
                    Color textColor = isSelected ? Theme.P.AccentText : Theme.P.SelectionText;
                    TextRenderer.DrawText(e.Graphics, tabPage.Text, _tabContent.Font, textRect, textColor,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

                    // 绘制关闭按钮
                    var closeRect = new Rectangle(tabRect.Right - 18, tabRect.Top + 6, 12, 12);
                    Color closeColor = isSelected ? Theme.Mix(Theme.P.Accent, Color.White, 0.5f) : Theme.P.Muted;
                    using (var pen = new Pen(closeColor, 1.5f))
                    {
                        e.Graphics.DrawLine(pen, closeRect.Left + 2, closeRect.Top + 2, closeRect.Right - 2, closeRect.Bottom - 2);
                        e.Graphics.DrawLine(pen, closeRect.Right - 2, closeRect.Top + 2, closeRect.Left + 2, closeRect.Bottom - 2);
                    }

                    // 选中页签底部遮盖 TabControl 默认的分隔线
                    if (isSelected)
                    {
                        using (var coverPen = new Pen(bgColor, 2f))
                        {
                            e.Graphics.DrawLine(coverPen,
                                roundRect.X + 1, roundRect.Bottom,
                                roundRect.Right - 1, roundRect.Bottom);
                        }
                    }
                };
            }
        }

        private bool _tabCloseHandlerAdded = false;

        /// <summary>关闭指定页签，返回是否成功关闭（false = 用户取消）</summary>
        private bool CloseTab(int tabIndex)
        {
            if (tabIndex < 0 || tabIndex >= _tabContent.TabPages.Count)
                return false;

            var tabPage = _tabContent.TabPages[tabIndex];

            // ★ 关闭前检查是否有未保存的修改
            foreach (Control ctrl in tabPage.Controls)
            {
                if (ctrl is TableBrowserControl browser)
                {
                    if (!browser.ForceFlushBeforeClose())
                        return false;  // 用户选择不关闭
                    break;
                }
            }

            // 释放标签页中的控件资源
            foreach (Control ctrl in tabPage.Controls)
            {
                ctrl.Dispose();
            }

            _tabContent.TabPages.RemoveAt(tabIndex);

            // 清除TreeView选中状态，允许重新打开同一文件
            _treeFiles.SelectedNode = null;
            return true;
        }

        /// <summary>▼按钮下拉菜单 — 列出所有打开的标签页</summary>
        private void ShowTabMenu(Button btn)
        {
            var menu = new ContextMenuStrip();
            menu.Font = Theme.Body;
            for (int i = 0; i < _tabContent.TabPages.Count; i++)
            {
                var tp = _tabContent.TabPages[i];
                bool isCurrent = (i == _tabContent.SelectedIndex);
                var item = new ToolStripMenuItem(tp.Text)
                {
                    Tag = i,
                    Checked = isCurrent,
                    CheckState = isCurrent ? CheckState.Checked : CheckState.Unchecked,
                    Font = isCurrent ? Theme.BodyBold : Theme.Body
                };
                item.Click += (s, e) =>
                {
                    if (s is ToolStripMenuItem mi && mi.Tag is int idx)
                        _tabContent.SelectedIndex = idx;
                };
                menu.Items.Add(item);
            }
            menu.Show(btn, new Point(0, btn.Height));
        }

        /// <summary>右键菜单 — 关闭页签</summary>
        private void ShowTabContextMenu(Point screenPoint, int tabIndex)
        {
            var menu = new ContextMenuStrip();
            menu.Font = Theme.Body;

            // 获取当前页签的文件路径
            var tabPage = _tabContent.TabPages[tabIndex];
            var filePath = tabPage.Tag as string;
            var fileExists = !string.IsNullOrEmpty(filePath) && System.IO.File.Exists(filePath);

            // 1. 复制文件名（不含后缀）
            var mnuCopyFileName = new ToolStripMenuItem("复制文件名");
            mnuCopyFileName.Enabled = fileExists;
            mnuCopyFileName.Click += (s, e) => CopyFileNameToClipboard(filePath!);
            menu.Items.Add(mnuCopyFileName);

            // 2. 复制文件路径（完整路径）
            var mnuCopyFilePath = new ToolStripMenuItem("复制文件路径");
            mnuCopyFilePath.Enabled = fileExists;
            mnuCopyFilePath.Click += (s, e) => CopyFilePathToClipboard(filePath!);
            menu.Items.Add(mnuCopyFilePath);

            // 3. 编辑文件（用系统默认编辑器打开）
            var mnuEdit = new ToolStripMenuItem("编辑文件");
            mnuEdit.Enabled = fileExists;
            mnuEdit.Click += (s, e) => OpenFileInSystemEditor(filePath!);
            menu.Items.Add(mnuEdit);

            menu.Items.Add(new ToolStripSeparator());

            // 4. 关闭当前页签
            var itemClose = new ToolStripMenuItem("关闭当前页签");
            itemClose.Click += (s, e) => CloseTab(tabIndex);
            menu.Items.Add(itemClose);

            // 5. 关闭其它页签
            var itemCloseOthers = new ToolStripMenuItem("关闭其它页签");
            itemCloseOthers.Enabled = _tabContent.TabPages.Count > 1;
            itemCloseOthers.Click += (s, e) =>
            {
                for (int i = _tabContent.TabPages.Count - 1; i >= 0; i--)
                {
                    if (i != tabIndex)
                    {
                        if (!CloseTab(i))
                            break;  // 用户取消，停止关闭
                    }
                }
            };
            menu.Items.Add(itemCloseOthers);

            // 6. 关闭全部页签
            var itemCloseAll = new ToolStripMenuItem("关闭全部页签");
            itemCloseAll.Enabled = _tabContent.TabPages.Count > 0;
            itemCloseAll.Click += (s, e) => CloseAllTabs();
            menu.Items.Add(itemCloseAll);

            menu.Show(screenPoint);
        }

        private void CloseAllTabs()
        {
            while (_tabContent.TabPages.Count > 0)
            {
                if (!CloseTab(0))
                    break;  // 用户取消，停止关闭
            }
        }

        // ==================== 公共辅助方法 ====================

        /// <summary>复制文件名（不含后缀）到剪贴板</summary>
        private void CopyFileNameToClipboard(string filePath)
        {
            try
            {
                Clipboard.SetText(Path.GetFileNameWithoutExtension(filePath));
            }
            catch (Exception ex)
            {
                AlertForm.Show(this, $"复制失败: {ex.Message}", "错误", AlertType.Error, exception: ex);
            }
        }

        /// <summary>复制完整文件路径到剪贴板</summary>
        private void CopyFilePathToClipboard(string filePath)
        {
            try
            {
                Clipboard.SetText(filePath);
            }
            catch (Exception ex)
            {
                AlertForm.Show(this, $"复制失败: {ex.Message}", "错误", AlertType.Error, exception: ex);
            }
        }

        /// <summary>用系统默认编辑器打开文件</summary>
        private void OpenFileInSystemEditor(string filePath)
        {
            if (!System.IO.File.Exists(filePath)) return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = filePath,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                AlertForm.Show(this, $"无法打开文件: {ex.Message}", "错误", AlertType.Error, exception: ex);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // 取消静态事件订阅，避免已关闭的实例仍被后台线程回调
            VcsStatusCache.RemoveListener(OnVcsStatusRefreshed);

            _loadingCts?.Cancel();
            _searchCts?.Cancel();

            // 检查所有打开的标签页是否有未保存的修改
            for (int i = _tabContent.TabPages.Count - 1; i >= 0; i--)
            {
                var tabPage = _tabContent.TabPages[i];
                foreach (Control ctrl in tabPage.Controls)
                {
                    if (ctrl is TableBrowserControl browser)
                    {
                        if (!browser.ForceFlushBeforeClose())
                        {
                            e.Cancel = true;  // 用户取消关闭
                            return;
                        }
                        break;
                    }
                }
            }

            base.OnFormClosing(e);
        }

        /// <summary>窗口真正关闭：释放本窗口的表格数据缓存（缓存的 DataTable/FileTableData/关联 lookup 一起回收）</summary>
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _cache.Dispose();
            base.OnFormClosed(e);
        }

        // ==================== 高级内容搜索 ====================

        /// <summary>点击搜索按钮 — 异步遍历所有文件内容查找关键词</summary>
        private async void OnContentSearchClick(object? sender, EventArgs e)
        {
            var keyword = _txtContentSearch.Text.Trim();
            if (string.IsNullOrEmpty(keyword))
            {
                AlertForm.Show(this, "请输入要搜索的内容关键词", "提示", AlertType.Information);
                return;
            }
            if (_allFiles.Count == 0)
            {
                AlertForm.Show(this, "请先选择目录加载文件", "提示", AlertType.Information);
                return;
            }

            // ★ 防抖：取消之前的搜索，递增版本号
            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            var cts = _searchCts;
            var myVersion = Interlocked.Increment(ref _searchVersion);
            var token = cts.Token;

            // ★ 在后台线程开始前快照 _allFiles，避免并发修改
            List<FileInfo> filesSnapshot;
            lock (_lockObj)
            {
                filesSnapshot = new List<FileInfo>(_allFiles);
            }

            // ★ 根据文件名过滤条件筛选当前可见文件
            var filter = _txtFileFilter.Text.Trim();
            var hasFilter = !string.IsNullOrEmpty(filter);
            List<FileInfo> visibleList;
            if (hasFilter)
            {
                var processedFilter = filter.Replace("||", " | ").Replace("&&", " & ");
                visibleList = filesSnapshot
                    .Where(f =>
                    {
                        var remark = _fileRemarks.TryGetValue(f.RelativePath, out var r) ? r : "";
                        return MatchesFilter(f.RelativePath, processedFilter) ||
                               (!string.IsNullOrEmpty(remark) && MatchesFilter(remark, processedFilter));
                    })
                    .ToList();
            }
            else
            {
                visibleList = filesSnapshot;
            }

            if (visibleList.Count == 0)
            {
                AlertForm.Show(this, hasFilter ? "文件名过滤后没有可见的文件" : "没有可搜索的文件", "提示", AlertType.Information);
                return;
            }

            // 进入搜索模式：禁用搜索按钮，显示进度标签和取消按钮
            _btnContentSearch.Enabled = false;
            SetSearchProgressVisible(true);
            _lblSearchProgress.Text = $"{visibleList.Count} / 0 / 0 / 0.0%";
            _lastContentSearchKeyword = keyword;

            // ★ 强制立即重绘，让用户感知搜索已开始（避免同步准备阶段阻塞 UI 重绘）
            _pnlSearchProgress.Refresh();
            _lblSearchProgress.Refresh();
            _btnContentSearch.Refresh();

            var totalFiles = visibleList.Count;
            var matchedFiles = new ConcurrentBag<FileInfo>();   // ★ 线程安全集合
            var processing = 0;   // 正在处理的文件数（Interlocked 操作）
            var completed = 0;    // 已完成的文件数（Interlocked 操作）
            var lastProgressTime = 0L;  // 上次UI更新的毫秒时间戳（防并发Invoke）

            try
            {
                await Task.Run(() =>
                {
                    var options = new ParallelOptions
                    {
                        CancellationToken = token,
                        MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount)
                    };

                    try
                    {
                        Parallel.ForEach(visibleList, options, file =>
                        {

                        if (token.IsCancellationRequested)
                            return;

                            // ★ 正在处理标记 +1
                            Interlocked.Increment(ref processing);

                            try
                            {
                                if (FileContainsTextSimple(file.FullPath, file.Type, keyword))
                                    matchedFiles.Add(file);  // ConcurrentBag 无需 lock
                            }
                            finally
                            {
                                // ★ 正在处理标记 -1
                                Interlocked.Decrement(ref processing);
                                // ★ 已处理标记 +1
                                var done = Interlocked.Increment(ref completed);

                                // ★ 进度更新节流：首个文件立即反馈，之后每 300ms 更新一次，最后一个文件必定更新
                                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                                var last = Interlocked.Read(ref lastProgressTime);
                                if (done == 1 || now - last >= 300 || done == totalFiles)
                                {
                                    // ★ CAS 更新时间戳，只有一个线程能成功 Invoke，减少UI竞争
                                    if (Interlocked.CompareExchange(ref lastProgressTime, now, last) == last)
                                    {
                                        try
                                        {
                                            this.Invoke(() =>
                                            {
                                                if (myVersion == Volatile.Read(ref _searchVersion))
                                                    UpdateSearchProgress(done, processing, totalFiles);
                                            });
                                        }
                                        catch { }  // ObjectDisposedException 等
                                    }
                                }
                            }
                        });
                    }
                    catch (OperationCanceledException) { /* Parallel.ForEach 取消时抛出，吞掉 */ }
                });
            }
            catch (OperationCanceledException)
            {
                // 取消是预期的，恢复 UI 状态后退出
                _lblSearchProgress.Text = "";
                SetSearchProgressVisible(false);
                _btnContentSearch.Enabled = true;
                return;
            }
            catch (Exception ex)
            {
                this.Invoke(() =>
                {
                    AlertForm.Show(this, $"搜索出错: {ex.Message}", "错误", AlertType.Error, exception: ex);
                });
                return;
            }

            // ★ 最终防抖检查：如果版本号已变，不更新 UI
            if (myVersion != _searchVersion)
                return;

            // 搜索正常完成
            _lblSearchProgress.Text = $"{totalFiles} / 0 / {totalFiles} / 100.0%";
            _btnContentSearch.Enabled = true;

            if (matchedFiles.Count > 0)
            {
                _contentMatchCount = matchedFiles.Count;
                BuildFilteredTreeFromFiles(matchedFiles.ToList());
            }
            else
            {
                _treeFiles.BeginUpdate();
                _treeFiles.Nodes.Clear();
                _treeFiles.EndUpdate();
                _contentMatchCount = 0;
                UpdateFileCountLabel(_allFiles.Count, _fileNameMatchCount >= 0 ? _fileNameMatchCount : -1, _contentMatchCount);
                AlertForm.Show(this, $"未找到包含\"{keyword}\"的文件", "搜索结果", AlertType.Information);
            }
        }

        /// <summary>点击取消按钮 — 取消正在进行的搜索，清空搜索框，恢复文件列表初始状态</summary>
        private void OnCancelSearchClick(object? sender, EventArgs e)
        {
            _searchCts?.Cancel();
            Interlocked.Increment(ref _searchVersion);

            // 清空搜索框
            _txtContentSearch.Text = "";
            _lastContentSearchKeyword = "";
            // 进度标签归零并隐藏
            _lblSearchProgress.Text = "";
            SetSearchProgressVisible(false);
            // 恢复搜索按钮可用
            _btnContentSearch.Enabled = true;
            // 清除内容搜索计数
            _contentMatchCount = -1;
            // 文件列表恢复文件名过滤状态（而不是直接 BuildTreeFromRoot）
            ApplyFileFilter();
        }

        /// <summary>更新搜索进度：总/正在处理/已处理/百分比</summary>
        private void UpdateSearchProgress(int completed, int processing, int total)
        {
            if (total <= 0) return;
            var pct = (double)completed / total * 100;
            _lblSearchProgress.Text = $"{total} / {processing} / {completed} / {pct:F1}%";
        }

        /// <summary>判断文件内容是否包含关键词（简化版，不依赖 CancellationToken）</summary>
        private bool FileContainsTextSimple(string filePath, FileType fileType, string keyword)
        {
            try
            {
                if (fileType == FileType.Csv)
                {
                    return SearchCsvContentSimple(filePath, keyword);
                }
                else if (fileType == FileType.Excel)
                {
                    return SearchExcelContent(filePath, keyword);
                }
            }
            catch
            {
                // 跳过无法读取的文件
            }
            return false;
        }

        /// <summary>逐行搜索CSV文件内容（简化版，优先使用本窗口的缓存）</summary>
        private bool SearchCsvContentSimple(string filePath, string keyword)
        {
            // ★ 优先尝试从缓存读取
            try
            {
                var readOnlyData = _cache.GetDataTableReadOnly(filePath);

                if (readOnlyData != null)
                {
                    foreach (DataRow row in readOnlyData.Rows)
                    {
                        foreach (var item in row.ItemArray)
                        {
                            var val = item?.ToString() ?? "";
                            if (val.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                                return true;
                        }
                    }
                    return false;
                }
            }
            catch { }

            // 回退到磁盘读取
            var encodings = new[] { Encoding.UTF8, Encoding.GetEncoding("GBK"), Encoding.Default };
            foreach (var encoding in encodings)
            {
                try
                {
                    using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var reader = new StreamReader(fs, encoding, true);
                    string? line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                    return false;
                }
                catch { continue; }
            }
            return false;
        }

        /// <summary>搜索Excel文件内容（优先使用本窗口的缓存）</summary>
        private bool SearchExcelContent(string filePath, string keyword)
        {
            // ★ 优先尝试从缓存读取
            try
            {
                var readOnlyData = _cache.GetDataTableReadOnly(filePath);

                if (readOnlyData != null)
                {
                    foreach (DataRow row in readOnlyData.Rows)
                    {
                        foreach (var item in row.ItemArray)
                        {
                            var val = item?.ToString() ?? "";
                            if (val.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                                return true;
                        }
                    }
                    return false;
                }
            }
            catch { }

            // 回退到磁盘读取
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = ExcelReaderFactory.CreateReader(fs);
            var dataSet = reader.AsDataSet(new ExcelDataSetConfiguration
            {
                ConfigureDataTable = _ => new ExcelDataTableConfiguration
                {
                    UseHeaderRow = false
                }
            });

            if (dataSet.Tables.Count == 0)
                return false;

            var sheet = dataSet.Tables[0];
            for (int r = 0; r < sheet.Rows.Count; r++)
            {
                for (int c = 0; c < sheet.Columns.Count; c++)
                {
                    var val = sheet.Rows[r][c]?.ToString() ?? "";
                    if (val.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            return false;
        }
    }
}
