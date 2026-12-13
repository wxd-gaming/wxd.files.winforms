using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace wxd.files.winforms
{
    /// <summary>单个窗格文件夹管理器控件</summary>
    public partial class FileBrowserPanel : UserControl
    {
        // ==================== 视图模式枚举 ====================
        public enum FileListViewMode
        {
            Details,    // 详细信息
            List,       // 列表
            SmallIcon,  // 小图标
            LargeIcon,  // 大图标
            Tile        // 平铺
        }

        // ==================== 排序枚举 ====================
        /// <summary>排序字段</summary>
        public enum SortField
        {
            Name,   // 名称
            Size,   // 文件大小
            Date    // 修改日期
        }

        /// <summary>排序方向</summary>
        public enum SortDirection
        {
            Ascending,  // 递增
            Descending  // 递减
        }

        // ==================== 控件声明 ====================
        private ComboBox? _cboPath;      // 路径选择下拉框（替代原先的 TextBox 路径 + 磁盘下拉框）
        private Button? _btnUp;
        private Button? _btnBack;
        private Button? _btnForward;
        private FlowLayoutPanel? _pnlBreadcrumb;
        private int _breadcrumbHeight = 28;
        private System.Windows.Forms.Timer? _breadcrumbRebuildTimer;
        private int _breadcrumbBuiltWidth = -1;
        private bool _rebuildingBreadcrumb;
        private bool _breadcrumbVisible = true;
        private readonly List<string> _navBack = new();
        private readonly List<string> _navForward = new();
        private ListView _lstFiles = new();
        private TextBox? _txtFilter;
        private ThemeField _pnlFilter = new();
        private ImageList _imgList = new();
        private Panel? _pnlToolbar;
        private Panel? _pnlBottom;
        private Button? _btnMoreActions;
        private ContextMenuStrip? _menuMoreActions;
        private Button? _btnOpenCsvReader;
        private ToolStripMenuItem? _menuViewModeItem;
        private readonly ToolStripMenuItem[] _viewModeSubItems = new ToolStripMenuItem[5];

        // 排序方式二级菜单
        private ToolStripMenuItem? _menuSortFieldItem;
        private readonly ToolStripMenuItem[] _sortFieldSubItems = new ToolStripMenuItem[3]; // 名称/大小/日期
        private readonly ToolStripMenuItem[] _sortDirectionSubItems = new ToolStripMenuItem[2]; // 递增/递减

        // 当前排序状态
        private SortField _sortField = SortField.Name;
        private SortDirection _sortDirection = SortDirection.Ascending;

        // ==================== 状态字段 ====================
        private string _currentDir = "";
        /// <summary>当前目录变更时触发（参数为新路径）</summary>
        public event Action<string>? DirectoryChanged;
        private string _filterText = "";
        private List<FileInfo> _allFiles = new();
        private List<DirInfo> _allDirs = new();
        private bool _suppressEvents = false;
        private bool _isLoading = false;
        private bool _isDark = false;
        private Label? _lblLoading;
        private Label? _lblFileCount;
        private FileListViewMode _viewMode = FileListViewMode.Details;
        private ImageList _imgListLarge = new();
        private ToolTip _pathToolTip = new();
        private ImagePreviewToolTip? _imagePreviewTip;
        private System.Windows.Forms.Timer? _filterDebounceTimer;
        private System.Windows.Forms.Timer? _saveDebounceTimer;
        private bool _hasUnsavedChanges = false;
        private bool _menuMoreActionsVisible = false;
        private string _savedFilterForCompare = "";
        private ToolStripMenuItem? _menuSvnUpdateItem;
        private ToolStripMenuItem? _menuSvnCleanupItem;
        private ToolStripMenuItem? _menuGitUpdateItem;
        private ToolStripMenuItem? _menuGitCleanupItem;

        // ==================== VCS 状态字段 ====================
        private VcsDirectoryStatus? _vcsStatus;

        // ==================== Win32 API ====================
        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern int SaveDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern bool RestoreDC(IntPtr hdc, int saved);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SHGetFileInfo(
            string pszPath, uint dwFileAttributes,
            out SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO lpExecInfo);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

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

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr ILCreateFromPath(string pszPath);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern void ILFree(IntPtr pidl);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SHBrowseForFolder(ref BROWSEINFO lpbi);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int SHGetPathFromIDList(IntPtr pidl, StringBuilder pszPath);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHBindToParent(IntPtr pidl, [MarshalAs(UnmanagedType.LPStruct)] ref Guid riid, out IntPtr ppv, out IntPtr pidlChild);

        [DllImport("ole32.dll")]
        private static extern int CoCreateInstance([MarshalAs(UnmanagedType.LPStruct)] ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, [MarshalAs(UnmanagedType.LPStruct)] ref Guid riid, out IntPtr ppv);

        [DllImport("ole32.dll")]
        private static extern void CoTaskMemFree(IntPtr pv);

        // ==================== IShellItemImageFactory (用于获取缩略图) ====================
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern IShellItemImageFactory SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid);

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
        private interface IShellItemImageFactory
        {
            IntPtr GetImage(
                [In, MarshalAs(UnmanagedType.Struct)] ref Size size,
                [In] SIIGBF flags);
        }

        [Flags]
        private enum SIIGBF
        {
            ResizeToFit = 0x00,
            BiggerSizeOk = 0x01,
            MemoryOnly = 0x02,
            IconOnly = 0x04,
            ThumbnailOnly = 0x08,
            InCacheOnly = 0x10,
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHELLEXECUTEINFO
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            [MarshalAs(UnmanagedType.LPTStr)] public string lpVerb;
            [MarshalAs(UnmanagedType.LPTStr)] public string lpFile;
            [MarshalAs(UnmanagedType.LPTStr)] public string lpParameters;
            [MarshalAs(UnmanagedType.LPTStr)] public string lpDirectory;
            public int nShow;
            public IntPtr hInstApp;
            public IntPtr lpIDList;
            [MarshalAs(UnmanagedType.LPTStr)] public string lpClass;
            public IntPtr hkeyClass;
            public uint dwHotKey;
            public IntPtr hIconMonitorOrProcess;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BROWSEINFO
        {
            public IntPtr hwndOwner;
            public IntPtr pidlRoot;
            public string pszDisplayName;
            public string lpszTitle;
            public uint ulFlags;
            public IntPtr lpfn;
            public IntPtr lParam;
            public int iImage;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CMINVOKECOMMANDINFO
        {
            public int cbSize;
            public int fMask;
            public IntPtr hwnd;
            public IntPtr lpVerb;
            public string lpParameters;
            public string lpDirectory;
            public int nShow;
            public int dwHotKey;
            public IntPtr hIcon;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public uint fFlags;
            public int fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);



        // ==================== 常量 ====================
        private const uint SHGFI_ICON = 0x100;
        private const uint SHGFI_SMALLICON = 0x000000001;
        private const uint SHGFI_USEFILEATTRIBUTES = 0x10;
        private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
        private const uint SEE_MASK_INVOKEIDLIST = 0xC;
        private const uint SEE_MASK_FLAG_NO_UI = 0x400;
        private const uint LVM_ARRANGE = 0x1016;
        private const uint LVM_SETEXTENDEDLISTVIEWSTYLE = 0x1000 + 54;
        private const uint LVM_SETBKCOLOR = 0x1000;
        private const uint LVM_SETTEXTBKCOLOR = 0x1026;
        // 透明背景模式在 INFOTIP 弹出时会把行抹掉并冻结重绘，只在切换时清除它
        private const int LVS_EX_TRANSPARENTBKGND = 0x00400000;
        private const int LVS_EX_DOUBLEBUFFER = 0x00010000;
        private const int CLR_NONE = unchecked((int)0xFFFFFFFF);
        private const int WM_NOTIFY = 0x004E;
        private const int NM_CUSTOMDRAW = -12;
        private const int CDDS_PREPAINT = 0x00000001;

        // 文件操作常量
        private const uint FO_MOVE = 1;
        private const uint FO_COPY = 2;
        private const uint FO_DELETE = 3;
        private const uint FOF_NOCONFIRMMKDIR = 0x200;
        private const uint FOF_ALLOWUNDO = 0x40;
        private const uint FOF_NOCONFIRMATION = 0x10;
        private const uint FOF_SIMPLEPROGRESS = 0x100;   // 显示进度对话框
        private const uint FOF_WANTNUKEWARNING = 0x4000; // 删除大文件时显示警告

        // 上下文菜单常量
        private const int GCS_VERBA = 0x0000;
        private const int GCS_VERBW = 0x0001;
        private const int GCS_VALIDATEA = 0x0002;
        private const int GCS_VALIDATEW = 0x0003;
        private const int GCS_HELPTEXTA = 0x0004;
        private const int GCS_HELPTEXTW = 0x0005;
        private const int GCS_VERB = GCS_VERBW;
        private const int GCS_HELPTEXT = GCS_HELPTEXTW;
        private const int CMIC_MASK_HOTKEY = 0x20;
        private const int CMIC_MASK_ICON = 0x10;
        private const int CMIC_MASK_FLAG_NO_UI = 0x400;
        private const int CMIC_MASK_UNICODE = 0x4000;
        private const int CMIC_MASK_NO_CONSOLE = unchecked((int)0x8000);
        private const int CMF_NORMAL = 0x00000000;
        private const int CMF_DEFAULTONLY = 0x00000001;
        private const int CMF_VERBSONLY = 0x00000002;
        private const int CMF_EXPLORE = 0x00000004;
        private const int CMF_NOVERBS = 0x00000008;
        private const int CMF_CANRENAME = 0x00000010;
        private const int CMF_NODEFAULT = 0x00000020;
        private const int CMF_INCLUDESTATIC = 0x00000040;
        private const int CMF_ITEMMENU = 0x00000080;
        private const int CMF_EXTENDEDVERBS = 0x00000100;
        private const int CMF_DISABLEDVERBS = 0x00000200;
        private const int CMF_ASYNCVERBSTATE = 0x00000400;
        private const int CMF_OPTIMIZEFORINVOKE = 0x00000800;
        private const int CMF_SYNCCASCADEMENU = 0x00001000;
        private const int CMF_DONOTPICKDEFAULT = 0x00002000;
        private const int CMF_RESERVED = unchecked((int)0xffff0000);

        // 界面标识符
        private static readonly Guid IID_IContextMenu = new Guid("000214e4-0000-0000-c000-000000000046");
        private static readonly Guid IID_IShellFolder = new Guid("000214e6-0000-0000-c000-000000000046");
        private static readonly Guid CLSID_ShellFolder = new Guid("00021400-0000-0000-c000-000000000046");

        // ==================== 配色：转发到 Theme 令牌 ====================
        // 明暗与皮肤已由 Theme.Set 决定，两组常量映射同一批令牌，保留原有 isDark 三元写法即可。
        private static Color _colorLightToolbarBg => Theme.P.Chrome;
        private static Color _colorLightBorder => Theme.P.Border;
        private static Color _colorLightTextPrimary => Theme.P.Text;
        private static Color _colorLightTextSecondary => Theme.P.Muted;
        private static Color _colorLightBackColor => Theme.P.Window;

        private static Color _colorDarkToolbarBg => Theme.P.Chrome;
        private static Color _colorDarkBorder => Theme.P.Border;
        private static Color _colorDarkTextPrimary => Theme.P.Text;
        private static Color _colorDarkTextSecondary => Theme.P.Muted;
        private static Color _colorDarkBackColor => Theme.P.Window;

        // 当前配色
        private Color _colorToolbarBg;
        private Color _colorBorder;
        private Color _colorTextPrimary;
        private Color _colorTextSecondary;

        // ==================== 数据类 ====================
        private class DirInfo { public string Name = ""; public string FullName = ""; }
        private class FileItemTag { public string FullName = ""; public bool IsDir; }
        /// <summary>下拉选项中的分隔线占位</summary>
        private class SeparatorItem
        {
            public override string ToString() => "──────────";
        }

        // ==================== 名称排序比较器 ====================
        /// <summary>自然排序比较器：将连续数字段按数值比较，其余字符按字典序（忽略大小写）比较</summary>
        private class NaturalSortComparer : IComparer<string>
        {
            public int Compare(string? x, string? y)
            {
                if (x == null && y == null) return 0;
                if (x == null) return -1;
                if (y == null) return 1;

                int i = 0, j = 0;
                while (i < x.Length && j < y.Length)
                {
                    char cx = x[i];
                    char cy = y[j];

                    // 两个字符都是数字：提取完整数字段按数值比较
                    if (char.IsDigit(cx) && char.IsDigit(cy))
                    {
                        int xStart = i;
                        while (i < x.Length && char.IsDigit(x[i])) i++;
                        int yStart = j;
                        while (j < y.Length && char.IsDigit(y[j])) j++;

                        int xLen = i - xStart;
                        int yLen = j - yStart;
                        if (xLen != yLen)
                            return xLen.CompareTo(yLen);

                        for (int k = 0; k < xLen; k++)
                        {
                            int r = x[xStart + k].CompareTo(y[yStart + k]);
                            if (r != 0) return r;
                        }
                        continue;
                    }

                    int result = char.ToUpperInvariant(cx).CompareTo(char.ToUpperInvariant(cy));
                    if (result != 0)
                        return result;

                    i++;
                    j++;
                }

                return (x.Length - i).CompareTo(y.Length - j);
            }
        }

        // ==================== 属性 ====================
        public string CurrentDirectory => _currentDir;
        public string FilterText => _filterText;

        /// <summary>窗格索引 (0~9)</summary>
        public int PaneIndex { get; }

        /// <summary>窗格内页签索引 (0~9)</summary>
        public int TabIndex { get; }

        /// <summary>旧 PanelIndex（兼容保留，实际等于 PaneIndex）</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int PanelIndex => PaneIndex;

        /// <summary>状态变更事件（参数：触发面板 + 新状态快照）</summary>
        public event Action<FileBrowserPanel, TabPageState>? StateChanged;

        // ==================== 构造 & 初始化 ====================
        public FileBrowserPanel() : this(0, 0) { }

        public FileBrowserPanel(int paneIndex, int tabIndex) : this(paneIndex, tabIndex, skipAutoNavigate: false) { }

        /// <summary>
        /// 完整构造函数
        /// </summary>
        /// <param name="paneIndex">窗格索引 (0~9)</param>
        /// <param name="tabIndex">窗格内页签索引 (0~9)</param>
        /// <param name="skipAutoNavigate">是否跳过自动导航到上次目录（用于启动优化，先显示UI再加载数据）</param>
        public FileBrowserPanel(int paneIndex, int tabIndex, bool skipAutoNavigate)
        {
            PaneIndex = paneIndex;
            TabIndex = tabIndex;

            // 从 AppStateStore 读取保存的状态
            var savedState = AppStateStore.GetTabState(paneIndex, tabIndex);

            // 默认使用浅色主题
            SetThemeColors(false);
            InitializeComponent();
            InitImageList();
            CreateControls();
            RebuildPathComboItems();
            FileOperationQueue.Shared.JobChanged += OnSharedJobChanged;

            // ==== 第一步：恢复视图模式 ====
            _viewMode = (FileListViewMode)Math.Max(0, Math.Min(4, savedState.ViewMode));

            // ==== 恢复排序状态 ====
            _sortField = (SortField)savedState.SortField;
            _sortDirection = (SortDirection)savedState.SortDirection;

            // 面板句柄创建后延迟恢复视图（确保子控件句柄也已就绪）
            HandleCreated += (_, _) => BeginInvoke(new Action(() =>
            {
                PopulateListView();
                SyncViewModeMenuCheck();
                SyncSortMenuCheck();
                UpdateColumnHeaderSortIndicator();
            }));
            _suppressEvents = true;
            SyncViewModeMenuCheck();
            _suppressEvents = false;

            // ==== 第二步：恢复过滤关键词 ====
            if (!string.IsNullOrEmpty(savedState.Filter))
            {
                _filterText = savedState.Filter;
                if (_txtFilter != null) _txtFilter.Text = savedState.Filter;
            }

            // ==== 第三步：导航到上次目录（可被跳过） ====
            if (!skipAutoNavigate)
            {
                var startPath = savedState.Directory;
                if (!string.IsNullOrEmpty(startPath) && Directory.Exists(startPath))
                    NavigateTo(startPath, restoreFilter: false, saveState: false);
                else
                    NavigateTo(GetFirstDrive(), restoreFilter: false, saveState: false);
            }
        }

        /// <summary>
        /// 延迟初始化：在面板UI已显示后，异步恢复导航到保存的目录。
        /// 配合 skipAutoNavigate=true 使用，实现启动时先显示主界面再加载数据的效果。
        /// </summary>
        public void InitializeDeferred()
        {
            var savedState = AppStateStore.GetTabState(PaneIndex, TabIndex);
            var startPath = savedState.Directory;
            if (!string.IsNullOrEmpty(startPath) && Directory.Exists(startPath))
                NavigateTo(startPath, restoreFilter: false, saveState: false);
            else
                NavigateTo(GetFirstDrive(), restoreFilter: false, saveState: false);
        }

        /// <summary>异步版本的延迟初始化，等待文件列表加载完成</summary>
        public async Task InitializeDeferredAsync()
        {
            var savedState = AppStateStore.GetTabState(PaneIndex, TabIndex);
            var startPath = savedState.Directory;
            if (!string.IsNullOrEmpty(startPath) && Directory.Exists(startPath))
                await NavigateToAsync(startPath, restoreFilter: false, saveState: false);
            else
                await NavigateToAsync(GetFirstDrive(), restoreFilter: false, saveState: false);
        }

        /// <summary>设置主题颜色</summary>
        private void SetThemeColors(bool isDark)
        {
            if (isDark)
            {
                _colorToolbarBg = _colorDarkToolbarBg;
                _colorBorder = _colorDarkBorder;
                _colorTextPrimary = _colorDarkTextPrimary;
                _colorTextSecondary = _colorDarkTextSecondary;
            }
            else
            {
                _colorToolbarBg = _colorLightToolbarBg;
                _colorBorder = _colorLightBorder;
                _colorTextPrimary = _colorLightTextPrimary;
                _colorTextSecondary = _colorLightTextSecondary;
            }
        }

        /// <summary>应用主题（公共方法，由主窗体调用）</summary>
        public void ApplyTheme(bool isDark)
        {
            _isDark = isDark;
            SetThemeColors(isDark);

            // 更新背景色
            BackColor = Theme.P.Window;

            // 更新工具栏
            if (_pnlToolbar != null)
            {
                _breadcrumbHeight = Math.Max(26, Theme.Caption.Height + 8);
                _pnlToolbar.BackColor = _colorToolbarBg;
                _pnlToolbar.Height = _pnlToolbar.Padding.Vertical + 2 + ThemeMetrics.RowH
                    + (_breadcrumbVisible ? 4 + _breadcrumbHeight : 0);
            }

            // 更新底部面板
            if (_pnlBottom != null)
            {
                _pnlBottom.BackColor = _colorToolbarBg;
                _pnlBottom.Height = ThemeMetrics.BarHeight;
            }

            // 更新路径下拉框
            if (_cboPath != null)
            {
                _cboPath.BackColor = Theme.P.Surface;
                _cboPath.ForeColor = _colorTextPrimary;
                _cboPath.Height = ThemeMetrics.RowH;
                _btnUp?.Height = ThemeMetrics.RowH;
                _btnBack?.Height = ThemeMetrics.RowH;
                _btnForward?.Height = ThemeMetrics.RowH;
            }

            if (_pnlBreadcrumb != null)
            {
                _pnlBreadcrumb.Height = _breadcrumbHeight;
                _pnlBreadcrumb.BackColor = _colorToolbarBg;
                RebuildBreadcrumb();
            }

            LayoutToolbar();

            // 更新过滤输入域：行高随皮肤变，尺寸和位置一起重算
            if (_txtFilter != null)
            {
                _pnlFilter.ApplyTheme();
                _btnMoreActions?.Height = ThemeMetrics.RowH;
                _btnOpenCsvReader?.Height = ThemeMetrics.RowH;
                LayoutBottomBar();
            }

            // 更新数量标签
            if (_lblFileCount != null)
            {
                _lblFileCount.ForeColor = _colorTextSecondary;
                _lblFileCount.BackColor = Color.Transparent;
                _lblFileCount.Font = Theme.Caption;
                SizeFileCountLabel();
            }

            // 更新列表视图。原生列头/滚动条的明暗由应用级明暗模式决定，
            // 运行时切肤要等 ThemeRefresh 重建句柄；这里手动 SetWindowTheme("Explorer")
            // 反而会把深色滚动条拉回浅色，所以不再干预窗口主题
            _lstFiles.Font = Theme.List;
            _lstFiles.BackColor = Theme.P.Surface;
            _lstFiles.ForeColor = _colorTextPrimary;

            // 按钮配色由 ThemeButton 实时读令牌，这里只需要重绘
            _btnUp?.Invalidate();
            _btnBack?.Invalidate();
            _btnForward?.Invalidate();
            _btnMoreActions?.Invalidate();
            _btnOpenCsvReader?.Invalidate();

            // 更新更多操作菜单主题
            if (_menuMoreActions != null)
            {
                _menuMoreActions.BackColor = Theme.P.Surface;
                _menuMoreActions.ForeColor = _colorTextPrimary;
            }

            SyncListViewWallpaper();
            Invalidate();
        }

        // ==================== 壁纸背景（列表自绘背景） ====================

        // 列表背景预合成缓存：壁纸切片 + 卡片玻璃层，NM_CUSTOMDRAW 的 PREPAINT 阶段画进列表
        private Bitmap? _listBack;
        private string _listBackKey = "";

        /// <summary>
        /// 背景图启用时列表背景改为自绘切片。不用 LVS_EX_TRANSPARENTBKGND（透明背景样式与
        /// INFOTIP 共存时行会消失且重绘冻结）。切片画在 comctl32 自己的双缓冲绘制管线里，
        /// 悬停高亮/选中逐帧重绘不闪。
        /// </summary>
        private void SyncListViewWallpaper()
        {
            if (_lstFiles == null || _lstFiles.IsDisposed) return;
            InvalidateListBack();
            if (!_lstFiles.IsHandleCreated) return;
            // 清掉旧版透明背景样式，恢复原生绘制
            SendMessage(_lstFiles.Handle, LVM_SETEXTENDEDLISTVIEWSTYLE,
                (IntPtr)LVS_EX_TRANSPARENTBKGND, IntPtr.Zero);
            // 原生双缓冲：悬停高亮/滚动逐帧重绘不闪
            SendMessage(_lstFiles.Handle, LVM_SETEXTENDEDLISTVIEWSTYLE,
                (IntPtr)LVS_EX_DOUBLEBUFFER, (IntPtr)LVS_EX_DOUBLEBUFFER);
            RefreshListBack();
            _lstFiles.Invalidate();
        }

        private void InvalidateListBack()
        {
            _listBack?.Dispose();
            _listBack = null;
            _listBackKey = "";
        }

        /// <summary>列表背景位图：壁纸切片 + 卡片玻璃层，按列表尺寸/位置与背景状态缓存。</summary>
        private Bitmap? GetListBack()
        {
            if (!AppBackground.IsActive) return null;
            var size = _lstFiles.ClientSize;
            if (size.Width <= 0 || size.Height <= 0) return null;

            var offset = Point.Empty;
            for (Control? c = _lstFiles; c != null && c is not Form; c = c.Parent)
                offset.Offset(c.Left, c.Top);
            string key = $"{size.Width}x{size.Height}@{offset.X},{offset.Y}:{AppBackground.StateStamp}";
            if (_listBack != null && _listBackKey == key && _listBack.Size == size)
                return _listBack;

            InvalidateListBack();
            var bmp = new Bitmap(size.Width, size.Height);
            using (var g = Graphics.FromImage(bmp))
            {
                if (!AppBackground.PaintSlice(_lstFiles, g))
                {
                    bmp.Dispose();
                    return null;
                }
                using var veil = new SolidBrush(AppBackground.Veil(Theme.P.Surface, AppBackground.CardAlphaFor(Theme.P.Surface)));
                g.FillRectangle(veil, new Rectangle(Point.Empty, size));
            }
            _listBack = bmp;
            _listBackKey = key;
            return bmp;
        }

        /// <summary>重建切片并配置列表颜色：有壁纸时底色交给自绘，无壁纸时恢复实色。</summary>
        private void RefreshListBack()
        {
            if (_lstFiles == null || _lstFiles.IsDisposed || !_lstFiles.IsHandleCreated) return;
            if (GetListBack() != null)
            {
                // 列表底/文字底都清空：comctl32 不再自己填，行文字直接压自绘切片上
                SendMessage(_lstFiles.Handle, LVM_SETBKCOLOR, IntPtr.Zero, (IntPtr)CLR_NONE);
                SendMessage(_lstFiles.Handle, LVM_SETTEXTBKCOLOR, IntPtr.Zero, (IntPtr)CLR_NONE);
            }
            else
            {
                // 背景关闭：恢复实色底（LVM_SETBKCOLOR 与 BackColor 同步）
                var surfaceColor = Theme.P.Surface;
                int surface = (surfaceColor.B << 16) | (surfaceColor.G << 8) | surfaceColor.R;
                SendMessage(_lstFiles.Handle, LVM_SETBKCOLOR, IntPtr.Zero, (IntPtr)surface);
                SendMessage(_lstFiles.Handle, LVM_SETTEXTBKCOLOR, IntPtr.Zero, (IntPtr)surface);
            }
        }

        /// <summary>NM_CUSTOMDRAW 的 PREPAINT 阶段：在 comctl32 绘制管线里先把壁纸切片铺满。</summary>
        private bool HandleListCustomDraw(ref Message m)
        {
            if (_listBack == null || _lstFiles == null || !_lstFiles.IsHandleCreated) return false;
            var nmh = Marshal.PtrToStructure<NMHDR>(m.LParam);
            if (nmh.hwndFrom != _lstFiles.Handle || nmh.code != NM_CUSTOMDRAW) return false;
            var cd = Marshal.PtrToStructure<NMCUSTOMDRAW>(m.LParam);
            if (cd.dwDrawStage != CDDS_PREPAINT) return false;
            // comctl32 会周期性用空矩形发 PREPAINT（悬停计时器触发），此时 hdc 是
            // 双缓冲缓存位图：不裁剪地整张贴壁纸会把缓存里的行抹掉，之后重放缓存就满屏空白
            if (cd.right <= cd.left || cd.bottom <= cd.top) return false;
            // GDI+ 会改动传入 DC 的映射/裁剪，comctl32 之后复用同一个 DC 画行
            int saved = SaveDC(cd.hdc);
            try
            {
                using (var g = Graphics.FromHdcInternal(cd.hdc))
                {
                    // 局部重绘（悬停行条带）只画更新区，避免覆盖缓存其他部分
                    g.SetClip(new Rectangle(cd.left, cd.top,
                        cd.right - cd.left, cd.bottom - cd.top));
                    g.DrawImageUnscaled(_listBack, 0, 0);
                }
            }
            finally
            {
                RestoreDC(cd.hdc, saved);
            }
            m.Result = IntPtr.Zero;
            return true;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NOTIFY && HandleListCustomDraw(ref m)) return;
            base.WndProc(ref m);
        }

        /// <summary>
        /// 列表滚动监视：comctl32 滚动时做位复制，已画好的壁纸会跟着内容一起平移，
        /// 滚动后整表重画一次让壁纸重新按视口对齐。
        /// </summary>
        private sealed class ListScrollWatcher : NativeWindow
        {
            internal Action? Scrolled;

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                switch (m.Msg)
                {
                    case 0x0115: // WM_VSCROLL
                    case 0x0114: // WM_HSCROLL
                    case 0x020A: // WM_MOUSEWHEEL
                        Scrolled?.Invoke();
                        break;
                    case 0x0100: // WM_KEYDOWN：方向键 / PgUp / PgDn / Home / End 也会滚
                        int vk = (int)m.WParam;
                        if (vk == 0x26 || vk == 0x28 || vk == 0x21 || vk == 0x22 || vk == 0x24 || vk == 0x23)
                            Scrolled?.Invoke();
                        break;
                }
            }
        }

        private readonly ListScrollWatcher _listScrollWatcher = new();

        private void OnAppBackgroundChanged()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(OnAppBackgroundChanged)); } catch { }
                return;
            }
            SyncListViewWallpaper();
        }

        private void InitializeComponent()
        {
            SuspendLayout();
            // 
            // FileBrowserPanel
            // 
            Name = "FileBrowserPanel";
            Size = new Size(896, 758);
            ResumeLayout(false);
        }

        /// <summary>实际创建和布局所有控件</summary>
        private void CreateControls()
        {
            SuspendLayout();

            BackColor = _colorLightBackColor; // 默认浅色背景
            // 外框交给窗格卡片绘制，这里再描一圈会露出方角
            BorderStyle = BorderStyle.None;
            Padding = new Padding(1);

            // ===== 工具栏面板（顶部）=====
            // 玻璃面板：背景图开启时按固定透明度透出壁纸，关闭时与原实色完全一致
            _pnlToolbar = new GlassPanel
            {
                Dock = DockStyle.Top,
                Height = ThemeMetrics.BarHeight + 34,   // 创建后再按字体高度重算
                BackColor = _colorToolbarBg,
                Padding = new Padding(ThemeMetrics.Margin, 0,
                                     ThemeMetrics.Margin, 0)
            };

            _cboPath = new ThemeComboBox
            {
                Width = 200,
                Height = ThemeMetrics.RowH,
                Font = Theme.Body,
                Anchor = AnchorStyles.Top | AnchorStyles.Left,
                DropDownStyle = ComboBoxStyle.DropDown,
                FlatStyle = FlatStyle.Flat,
                AutoCompleteMode = AutoCompleteMode.SuggestAppend,
                AutoCompleteSource = AutoCompleteSource.FileSystem
            };
            _cboPath.KeyDown += OnPathKeyDown;
            _cboPath.SelectedIndexChanged += OnPathComboSelectedIndexChanged;

            _btnBack = new ThemeButton
            {
                Text = "←",
                Size = new Size(ThemeButton.FitWidth("←"), ThemeMetrics.RowH),
                Font = Theme.Body,
                Anchor = AnchorStyles.Top | AnchorStyles.Left
            };
            _btnBack.Click += (s, e) => NavigateBack();
            _btnBack.Enabled = false;

            _btnForward = new ThemeButton
            {
                Text = "→",
                Size = new Size(ThemeButton.FitWidth("→"), ThemeMetrics.RowH),
                Font = Theme.Body,
                Anchor = AnchorStyles.Top | AnchorStyles.Left
            };
            _btnForward.Click += (s, e) => NavigateForward();
            _btnForward.Enabled = false;

            _btnUp = new ThemeButton
            {
                Text = "上级",
                Size = new Size(ThemeButton.FitWidth("上级"), ThemeMetrics.RowH),
                Font = Theme.Body,
                Anchor = AnchorStyles.Top | AnchorStyles.Left
            };
            _btnUp.Click += (s, e) => GoUp();

            _breadcrumbHeight = Math.Max(26, Theme.Caption.Height + 8);
            _pnlToolbar.Height = _pnlToolbar.Padding.Vertical + 2 + ThemeMetrics.RowH
                + 4 + _breadcrumbHeight;
            _pnlBreadcrumb = new GlassFlowPanel
            {
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Height = _breadcrumbHeight,
                WrapContents = false,
                AutoScroll = false,   // 不显示横向滚动条：22px 高度再扣掉滚动条会看不清文字
                FlowDirection = FlowDirection.LeftToRight,
                Padding = new Padding(2, 4, 2, 0),
                Margin = Padding.Empty,
                BackColor = _colorToolbarBg
            };

            _breadcrumbRebuildTimer = new System.Windows.Forms.Timer { Interval = 150 };
            _breadcrumbRebuildTimer.Tick += (_, _) =>
            {
                _breadcrumbRebuildTimer?.Stop();
                if (!_rebuildingBreadcrumb) RebuildBreadcrumb();
            };
            _pnlBreadcrumb.SizeChanged += (_, _) =>
            {
                if (_rebuildingBreadcrumb) return;
                if (_breadcrumbBuiltWidth == _pnlBreadcrumb.ClientSize.Width) return;
                _breadcrumbRebuildTimer?.Stop();
                _breadcrumbRebuildTimer?.Start();
            };

            _pnlToolbar.Controls.AddRange(new Control[] { _cboPath, _btnBack, _btnForward, _btnUp, _pnlBreadcrumb });

            // 路径框吃满剩余宽度，「上级」钉在右侧；两个条共用同一套度量
            _pnlToolbar.Resize += (s, e) => LayoutToolbar();
            LayoutToolbar();

            // ===== 文件列表（中间区域）=====
            _lstFiles.Dock = DockStyle.Fill;
            _lstFiles.View = View.Details;
            _lstFiles.FullRowSelect = true;
            _lstFiles.GridLines = false; // 去掉网格线
            _lstFiles.HeaderStyle = ColumnHeaderStyle.Clickable;
            _lstFiles.SmallImageList = _imgList;
            _lstFiles.Font = Theme.List;
            _lstFiles.MultiSelect = true;
            _lstFiles.ShowItemToolTips = true;

            // 添加列：名称列自适应宽度，其他列固定宽度
            _lstFiles.Columns.Add("名称", 220, HorizontalAlignment.Left);
            _lstFiles.Columns.Add("修改日期", 130, HorizontalAlignment.Left);
            _lstFiles.Columns.Add("大小", 70, HorizontalAlignment.Right);

            // 监听列宽调整事件，保持名称列自适应
            _lstFiles.ColumnWidthChanged += OnColumnWidthChanged;
            _lstFiles.Resize += OnListViewResize;

            _lstFiles.DoubleClick += OnFileDoubleClick;
            _lstFiles.AllowDrop = true;
            _lstFiles.KeyDown += OnListKeyDown;
            _lstFiles.ItemDrag += OnListItemDrag;
            _lstFiles.DragEnter += OnListDragEnter;
            _lstFiles.DragOver += OnListDragOver;
            _lstFiles.DragDrop += OnListDragDrop;
            _lstFiles.MouseUp += OnListViewMouseUp;
            _lstFiles.ColumnClick += OnColumnHeaderClick;
            _lstFiles.SelectedIndexChanged += (s, e) =>
            {
                if (_lstFiles.SelectedItems.Count > 0) _lstFiles.Focus();
            };

            // ===== 底部面板（包含过滤框和打开资源管理器按钮）=====
            // 高度和顶部工具栏同一条公式，皮肤换了行高两个条一起变
            _pnlBottom = new GlassPanel
            {
                Height = ThemeMetrics.BarHeight,
                Dock = DockStyle.Bottom,
                BackColor = _colorToolbarBg,
                Padding = new Padding(ThemeMetrics.Margin, ThemeMetrics.RowPad,
                                     ThemeMetrics.Margin, ThemeMetrics.RowPad)
            };

            // 打开CSV阅读器按钮 - 使用 Anchor 定位在右侧
            _btnOpenCsvReader = new ThemeButton
            {
                Size = new Size(ThemeButton.FitWidth("阅读器"), ThemeMetrics.RowH),
                Text = "阅读器",
                Font = Theme.Body,
                Primary = true
            };
            _btnOpenCsvReader.Click += OnOpenCsvReaderClick;

            // 更多操作折叠按钮 - 使用 Anchor 定位在右侧
            _btnMoreActions = new ThemeButton
            {
                Size = new Size(ThemeButton.FitWidth("···", 32), ThemeMetrics.RowH),
                Text = "···",
                Font = Theme.Body
            };

            // 创建下拉菜单：按「文件 / 查找 / 视图 / 工具」分组
            _menuMoreActions = new ContextMenuStrip { Font = Theme.Body };

            _menuMoreActions.Items.Add("打开目录", null, OnOpenExplorerClick);

            var menuNew = new ToolStripMenuItem("新建");
            menuNew.DropDownItems.Add(new ToolStripMenuItem("文件夹", null, (s, e) => CreateNewFolder())
            {
                ShortcutKeyDisplayString = "Ctrl+Shift+N"
            });
            menuNew.DropDownItems.Add(new ToolStripMenuItem("文本文档", null, (s, e) => CreateNewFile("新建文本文档.txt")));
            menuNew.DropDownItems.Add(new ToolStripMenuItem("Excel 工作表", null, (s, e) => CreateNewFile("新建工作表.xlsx")));
            menuNew.DropDownItems.Add(new ToolStripMenuItem("Word 文档", null, (s, e) => CreateNewFile("新建文档.docx")));
            menuNew.DropDownItems.Add(new ToolStripMenuItem("CSV 表格", null, (s, e) => CreateNewFile("新建表格.csv")));
            menuNew.DropDownItems.Add(new ToolStripMenuItem("JSON 文件", null, (s, e) => CreateNewFile("新建文件.json")));
            menuNew.DropDownItems.Add(new ToolStripMenuItem("Markdown 文档", null, (s, e) => CreateNewFile("新建文档.md")));
            menuNew.DropDownItems.Add(new ToolStripSeparator());
            menuNew.DropDownItems.Add(new ToolStripMenuItem("其他文件…", null, (s, e) => CreateNewFile())
            {
                ShortcutKeyDisplayString = "Ctrl+Alt+N"
            });
            _menuMoreActions.Items.Add(menuNew);

            _menuMoreActions.Items.Add(new ToolStripMenuItem("粘贴", null, (s, e) => PasteFromClipboard()));
            _menuMoreActions.Items.Add(new ToolStripSeparator());

            _menuMoreActions.Items.Add("搜索", null, (s, e) => OpenSearch());
            _menuMoreActions.Items.Add("批量重命名", null, (s, e) => OpenBatchRename());
            _menuMoreActions.Items.Add("传输中心", null, (s, e) => TransferCenterForm.ShowCenter(FindForm()));
            _menuMoreActions.Items.Add(new ToolStripSeparator());

            // 视图模式二级菜单
            _menuViewModeItem = new ToolStripMenuItem("视图模式");
            string[] viewModeNames = { "详细信息", "列表", "小图标", "大图标", "平铺" };
            for (int i = 0; i < viewModeNames.Length; i++)
            {
                int idx = i;
                _viewModeSubItems[i] = new ToolStripMenuItem(viewModeNames[i], null, (s, e) => OnViewModeMenuChanged(idx))
                {
                    CheckOnClick = true
                };
                _menuViewModeItem.DropDownItems.Add(_viewModeSubItems[i]);
            }
            _viewModeSubItems[(int)_viewMode].Checked = true;

            // 排序方式二级菜单
            _menuSortFieldItem = new ToolStripMenuItem("排序方式");
            string[] sortFieldNames = { "名称", "文件大小", "修改日期" };
            for (int i = 0; i < sortFieldNames.Length; i++)
            {
                int idx = i;
                _sortFieldSubItems[i] = new ToolStripMenuItem(sortFieldNames[i], null, (s, e) => OnSortFieldChanged(idx))
                {
                    CheckOnClick = true
                };
                _menuSortFieldItem.DropDownItems.Add(_sortFieldSubItems[i]);
            }

            _menuSortFieldItem.DropDownItems.Add(new ToolStripSeparator());
            string[] sortDirNames = { "递增", "递减" };
            for (int i = 0; i < sortDirNames.Length; i++)
            {
                int idx = i;
                _sortDirectionSubItems[i] = new ToolStripMenuItem(sortDirNames[i], null, (s, e) => OnSortDirectionChanged(idx))
                {
                    CheckOnClick = true
                };
                _menuSortFieldItem.DropDownItems.Add(_sortDirectionSubItems[i]);
            }

            _sortFieldSubItems[(int)_sortField].Checked = true;
            _sortDirectionSubItems[(int)_sortDirection].Checked = true;

            var menuViewGroup = new ToolStripMenuItem("视图");
            menuViewGroup.DropDownItems.Add(_menuViewModeItem);
            menuViewGroup.DropDownItems.Add(_menuSortFieldItem);
            _menuMoreActions.Items.Add(menuViewGroup);

            _menuMoreActions.Items.Add(new ToolStripSeparator());

            // 工具：VCS 更新 + 日志分析
            var menuTools = new ToolStripMenuItem("工具");
            _menuSvnUpdateItem = new ToolStripMenuItem("SVN 更新", null, (s, e) => OnVcsUpdateClick(VcsType.Svn));
            _menuSvnCleanupItem = new ToolStripMenuItem("SVN 清理", null, (s, e) => OnVcsCleanupClick(VcsType.Svn));
            _menuGitUpdateItem = new ToolStripMenuItem("Git 更新", null, (s, e) => OnVcsUpdateClick(VcsType.Git));
            _menuGitCleanupItem = new ToolStripMenuItem("Git 清理", null, (s, e) => OnVcsCleanupClick(VcsType.Git));
            _menuSvnUpdateItem.Enabled = false;
            _menuSvnCleanupItem.Enabled = false;
            _menuGitUpdateItem.Enabled = false;
            _menuGitCleanupItem.Enabled = false;
            menuTools.DropDownItems.Add(_menuSvnUpdateItem);
            menuTools.DropDownItems.Add(_menuSvnCleanupItem);
            menuTools.DropDownItems.Add(new ToolStripSeparator());
            menuTools.DropDownItems.Add(_menuGitUpdateItem);
            menuTools.DropDownItems.Add(_menuGitCleanupItem);
            menuTools.DropDownItems.Add(new ToolStripSeparator());
            menuTools.DropDownItems.Add(new ToolStripMenuItem("日志分析", null, OnLogAnalysisClick));
            _menuMoreActions.Items.Add(menuTools);

            _menuMoreActions.Font = Theme.Body;

            // Ԥ��Ⱦ�˵��Ի�ȡ��ȷ�ĸ߶ȣ���һ����ʾǰ Height Ϊ 0��
            _menuMoreActions.Show(_btnMoreActions, new Point(-9999, -9999));
            _menuMoreActions.Hide();

            _menuMoreActions.Closed += (s, e) =>
            {
                // 延迟重置标志位，防止 Click 事件重入导致闪一下
                var timer = new System.Windows.Forms.Timer { Interval = 200 };
                timer.Tick += (s2, e2) =>
                {
                    timer.Stop();
                    timer.Dispose();
                    _menuMoreActionsVisible = false;
                };
                timer.Start();
            };

            _btnMoreActions.Click += (s, e) =>
            {
                if (_menuMoreActions == null) return;
                if (_menuMoreActionsVisible)
                {
                    _menuMoreActions.Close();
                    _menuMoreActionsVisible = false;
                }
                else
                {
                    _menuMoreActionsVisible = true;
                    _menuMoreActions.Show(_btnMoreActions, new Point(_btnMoreActions.Width - _menuMoreActions.Width, -_menuMoreActions.Height - 2));
                }
            };

            // 文件/文件夹数量标签（两行文案，宽高都按当前文案和字体量，别写死）
            _lblFileCount = new Label
            {
                Text = "文件夹: 0" + Environment.NewLine + "文件: 0",
                TextAlign = ContentAlignment.MiddleLeft,
                Font = Theme.Caption,
                ForeColor = _colorTextSecondary,
                BackColor = Color.Transparent,   // 父面板是玻璃条，透明才能透出壁纸
                Anchor = AnchorStyles.Top | AnchorStyles.Left
            };
            SizeFileCountLabel();

            // 过滤框 - 用共享的圆角输入域，描边/聚焦态都由 ThemeField 负责
            // 具体位置由 LayoutBottomBar 统一算，这里只声明尺寸基准
            _pnlFilter = new ThemeField
            {
                Size = new Size(200, ThemeMetrics.RowH),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Placeholder = FilterPlaceholder
            };
            _txtFilter = _pnlFilter.Edit;

            // 创建过滤防抖定时器（300ms 延迟）
            _filterDebounceTimer = new System.Windows.Forms.Timer { Interval = 300 };
            _filterDebounceTimer.Tick += (s, e) =>
            {
                _filterDebounceTimer!.Stop();
                ApplyFilter();
            };

            // 创建保存防抖定时器（3秒延迟）
            _saveDebounceTimer = new System.Windows.Forms.Timer { Interval = 3000 };
            _saveDebounceTimer.Tick += (s, e) =>
            {
                _saveDebounceTimer!.Stop();
                if (_hasUnsavedChanges)
                {
                    SavePanelState();
                    _hasUnsavedChanges = false;
                }
            };

            _txtFilter.TextChanged += OnFilterTextChanged;
            _txtFilter.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                {
                    _txtFilter.Text = "";
                    _filterText = "";
                    ApplyFilter();
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            };

            _pnlBottom.Controls.Add(_lblFileCount);
            _pnlBottom.Controls.Add(_pnlFilter);
            _pnlBottom.Controls.Add(_btnOpenCsvReader);
            _pnlBottom.Controls.Add(_btnMoreActions);

            // 底部面板大小改变时按主题度量重排
            _pnlBottom.Resize += (s, e) => LayoutBottomBar();
            LayoutBottomBar();

            Controls.Add(_lstFiles);
            Controls.Add(_pnlBottom);
            Controls.Add(_pnlToolbar);

            // 壁纸开启时列表空区透出背景图（详见 SyncListViewWallpaper）
            AppBackground.Changed += OnAppBackgroundChanged;
            _lstFiles.HandleCreated += (_, _) =>
            {
                // 滚动后壁纸要重画对齐视口
                _listScrollWatcher.Scrolled = () =>
                {
                    if (_listBack != null && _lstFiles.IsHandleCreated && !_lstFiles.IsDisposed)
                        _lstFiles.Invalidate();
                };
                _listScrollWatcher.AssignHandle(_lstFiles.Handle);
                SyncListViewWallpaper();
            };
            SyncListViewWallpaper();

            // 初始化图片悬停预览
            _imagePreviewTip = new ImagePreviewToolTip(_lstFiles);

            MinimumSize = new Size(280, 280);
            ResumeLayout(false);
        }

        private const string FilterPlaceholder = "关键词过滤，支持 ||、&&、*锚定";

        /// <summary>
        /// 顶部路径栏：路径框吃满剩余宽度，「上级」按钮钉在右侧。
        /// 用的是面板的 DisplayRectangle，左右留白只在 Padding 里写一次。
        /// </summary>
        private void LayoutToolbar()
        {
            if (_pnlToolbar == null || _cboPath == null || _btnUp == null) return;

            // ComboBox 的实际高度由字体决定，可能比 RowH 高
            int rowH = Math.Max(22, _cboPath.PreferredHeight);
            int neededHeight = _pnlToolbar.Padding.Vertical + 2 + rowH
                + (_breadcrumbVisible ? 4 + _breadcrumbHeight : 0);
            if (_pnlToolbar.Height != neededHeight)
                _pnlToolbar.Height = neededHeight;

            var area = _pnlToolbar.DisplayRectangle;
            int top = area.Top + 2;   // 离顶部 2px

            int x = area.Left;
            if (_btnBack != null)
            {
                _btnBack.SetBounds(x, top, _btnBack.Width, rowH);
                x += _btnBack.Width + ThemeMetrics.Gap;
            }
            if (_btnForward != null)
            {
                _btnForward.SetBounds(x, top, _btnForward.Width, rowH);
                x += _btnForward.Width + ThemeMetrics.Gap;
            }
            _btnUp.SetBounds(area.Right - _btnUp.Width, top, _btnUp.Width, rowH);
            _cboPath.SetBounds(x, top, Math.Max(80, _btnUp.Left - ThemeMetrics.Gap - x), rowH);

            if (_pnlBreadcrumb != null)
            {
                _pnlBreadcrumb.Visible = _breadcrumbVisible;
                if (_breadcrumbVisible)
                {
                    int breadcrumbTop = top + rowH + 4;
                    _pnlBreadcrumb.SetBounds(area.Left, breadcrumbTop,
                        Math.Max(0, area.Width), _breadcrumbHeight);
                }
            }
        }

        /// <summary>
        /// 数量标签按当前文案量出宽高：写死宽度的话，文件数上万会把数字截掉，
        /// 而且过滤框紧跟在它右边，宽度不准就是一条缝或一次重叠。
        /// </summary>
        private void SizeFileCountLabel()
        {
            if (_lblFileCount == null) return;
            int w = 0, lineH = 0, lines = 0;
            foreach (var line in _lblFileCount.Text.Split(GlobalConst.LfChar))
            {
                var sz = TextRenderer.MeasureText(line.TrimEnd(GlobalConst.CrChar), Theme.Caption);
                w = Math.Max(w, sz.Width);
                lineH = Math.Max(lineH, sz.Height);
                lines++;
            }
            // 文案是上下两行，高度得按两行算，只量一行会把第二行裁掉
            _lblFileCount.Width = w + 8;
            _lblFileCount.Height = lineH * lines;
        }

        /// <summary>
        /// 底部工具条从右往左重排：更多按钮、阅读器按钮、过滤框、计数标签。
        /// 位置全部由 ThemeMetrics 推导，所以换皮肤（行高变）只需要再调一次这个方法。
        /// </summary>
        private void LayoutBottomBar()
        {
            if (_pnlBottom == null) return;

            int rowH = ThemeMetrics.RowH;
            var area = _pnlBottom.DisplayRectangle;
            int top = area.Top + Math.Max(0, (area.Height - rowH) / 2);
            int right = area.Right;

            if (_btnMoreActions != null)
            {
                _btnMoreActions.SetBounds(right - _btnMoreActions.Width, top, _btnMoreActions.Width, rowH);
                right = _btnMoreActions.Left - ThemeMetrics.Gap;
            }
            if (_btnOpenCsvReader != null)
            {
                _btnOpenCsvReader.SetBounds(right - _btnOpenCsvReader.Width, top,
                                            _btnOpenCsvReader.Width, rowH);
                right = _btnOpenCsvReader.Left - ThemeMetrics.Group;
            }

            int filterLeft = area.Left;
            if (_lblFileCount != null)
            {
                _lblFileCount.Left = area.Left;
                // 两行文案比一行控件高，按整个底栏垂直居中（吃掉上下 Padding 的留白，底栏不加高）
                _lblFileCount.Top = Math.Max(0, (_pnlBottom.ClientSize.Height - _lblFileCount.Height) / 2);
                filterLeft = _lblFileCount.Right + ThemeMetrics.Group;
            }

            _pnlFilter?.SetBounds(filterLeft, top,
                Math.Max(60, right - filterLeft), rowH);
        }

        // ==================== 图标列表 ====================
        private void InitImageList()
        {
            _imgList.ImageSize = new Size(16, 16);
            _imgList.ColorDepth = ColorDepth.Depth32Bit;

            var folderShfi = default(SHFILEINFO);
            SHGetFileInfo(@"C:\Windows", FILE_ATTRIBUTE_DIRECTORY, out folderShfi, (uint)Marshal.SizeOf(folderShfi),
                          SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES);
            _imgList.Images.Add("folder", Icon.FromHandle(folderShfi.hIcon));

            var fileShfi = default(SHFILEINFO);
            SHGetFileInfo(".txt", 0, out fileShfi, (uint)Marshal.SizeOf(fileShfi),
                          SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES);
            _imgList.Images.Add("file_default", Icon.FromHandle(fileShfi.hIcon));

            // 大图标列表（48×48）
            _imgListLarge.ImageSize = new Size(48, 48);
            _imgListLarge.ColorDepth = ColorDepth.Depth32Bit;

            var largeFolderShfi = default(SHFILEINFO);
            SHGetFileInfo(@"C:\Windows", FILE_ATTRIBUTE_DIRECTORY, out largeFolderShfi, (uint)Marshal.SizeOf(largeFolderShfi),
                          SHGFI_ICON | SHGFI_USEFILEATTRIBUTES);
            _imgListLarge.Images.Add("folder", Icon.FromHandle(largeFolderShfi.hIcon));

            var largeFileShfi = default(SHFILEINFO);
            SHGetFileInfo(".txt", 0, out largeFileShfi, (uint)Marshal.SizeOf(largeFileShfi),
                          SHGFI_ICON | SHGFI_USEFILEATTRIBUTES);
            _imgListLarge.Images.Add("file_default", Icon.FromHandle(largeFileShfi.hIcon));
        }

        // ==================== 路径下拉框 ====================
        /// <summary>重建路径下拉框选项：磁盘盘符 + 最近访问路径</summary>
        private void RebuildPathComboItems()
        {
            if (_cboPath == null) return;
            _suppressEvents = true;
            _cboPath.Items.Clear();

            // 添加磁盘盘符
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady))
                _cboPath.Items.Add(drive.RootDirectory.FullName);

            // 添加分隔线
            _cboPath.Items.Add(new SeparatorItem());

            // 添加最近访问路径
            var recents = CsvSettings.GetRecentPaths();
            foreach (var p in recents)
            {
                if (Directory.Exists(p) && !_cboPath.Items.Contains(p))
                    _cboPath.Items.Add(p);
            }

            _suppressEvents = false;
        }

        private string GetFirstDrive()
        {
            // 从路径下拉框中找第一个有效的盘符选项
            if (_cboPath != null)
            {
                foreach (var item in _cboPath.Items)
                {
                    if (item is string s && Directory.Exists(s) && s.Length >= 2 && s[1] == ':')
                        return s;
                }
            }
            return "C:\\";
        }

        /// <summary>下拉框选中项变化——当用户从下拉列表中选择时触发</summary>
        private void OnPathComboSelectedIndexChanged(object? sender, EventArgs e)
        {
            if (_suppressEvents || _cboPath?.SelectedItem == null) return;

            // 忽略分隔线选中
            if (_cboPath.SelectedItem is SeparatorItem) return;

            var selected = _cboPath.SelectedItem.ToString();
            if (!string.IsNullOrEmpty(selected) && Directory.Exists(selected))
                NavigateTo(selected);
        }

        // ==================== 导航操作 ====================
        public void NavigateTo(string path, bool restoreFilter = true, bool saveState = true, bool recordHistory = true)
        {
            try
            {
                if (!string.IsNullOrEmpty(path))
                    path = Path.GetFullPath(path);
                if (!Directory.Exists(path)) return;
                // 保留根目录的尾部反斜杠：C:\ 不能 Trim 成 C:
                var trimmed = path.TrimEnd(Path.DirectorySeparatorChar);
                if (trimmed.Length == 2 && trimmed[1] == ':')
                    trimmed = trimmed + Path.DirectorySeparatorChar;

                // ★ 先清除旧目录的 VCS 缓存（在设置新 _currentDir 之前）
                if (!string.IsNullOrEmpty(_currentDir) &&
                    !string.Equals(_currentDir, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    VcsStatusCache.Invalidate(_currentDir);
                }

                if (recordHistory && !string.IsNullOrEmpty(_currentDir)
                    && !string.Equals(_currentDir, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    _navBack.Add(_currentDir);
                    _navForward.Clear();
                }

                _currentDir = trimmed;
                UpdateNavButtons();
                DirectoryChanged?.Invoke(_currentDir);
                // 记录到最近访问历史
                CsvSettings.AddRecentPath(_currentDir);
                // 重建下拉框选项（刷新驱动器和最近路径）
                RebuildPathComboItems();
                RefreshUI();
                RebuildBreadcrumb();
                if (saveState)
                {
                    // 标记需要保存，重启保存定时器
                    _hasUnsavedChanges = true;
                    _saveDebounceTimer?.Stop();
                    _saveDebounceTimer?.Start();
                }
                // 异步加载文件列表
                _ = LoadFileListAsync();
                // 更新更多按钮菜单中的 VCS 更新项文本
                UpdateVcsMenuText();
            }
            catch (Exception ex)
            {
                ToastForm.ShowToast("无法访问：" + ShortText(ex.Message), ToastKind.Error, 5000);
            }
        }

        /// <summary>异步版本的导航，等待文件列表加载完成后再返回</summary>
        public async Task NavigateToAsync(string path, bool restoreFilter = true, bool saveState = true, bool recordHistory = true)
        {
            try
            {
                if (!string.IsNullOrEmpty(path))
                    path = Path.GetFullPath(path);
                if (!Directory.Exists(path)) return;
                var trimmed = path.TrimEnd(Path.DirectorySeparatorChar);
                var newDir = trimmed.Length == 2 && trimmed[1] == ':'
                    ? trimmed + Path.DirectorySeparatorChar
                    : trimmed;
                if (recordHistory && !string.IsNullOrEmpty(_currentDir)
                    && !string.Equals(_currentDir, newDir, StringComparison.OrdinalIgnoreCase))
                {
                    _navBack.Add(_currentDir);
                    _navForward.Clear();
                }
                _currentDir = newDir;
                UpdateNavButtons();
                DirectoryChanged?.Invoke(_currentDir);
                VcsStatusCache.Invalidate(_currentDir);
                CsvSettings.AddRecentPath(_currentDir);
                RebuildPathComboItems();
                RefreshUI();
                RebuildBreadcrumb();
                if (saveState)
                {
                    _hasUnsavedChanges = true;
                    _saveDebounceTimer?.Stop();
                    _saveDebounceTimer?.Start();
                }
                await LoadFileListAsync();
                // 更新更多按钮菜单中的 VCS 更新项文本
                UpdateVcsMenuText();
            }
            catch (Exception ex)
            {
                ToastForm.ShowToast("无法访问：" + ShortText(ex.Message), ToastKind.Error, 5000);
            }
        }

        private void GoUp()
        {
            try
            {
                var parent = Directory.GetParent(_currentDir);
                if (parent != null) NavigateTo(parent.FullName);
            }
            catch { }
        }

        private void NavigateBack()
        {
            if (_navBack.Count == 0) return;
            var target = _navBack[^1];
            _navBack.RemoveAt(_navBack.Count - 1);
            if (!string.IsNullOrEmpty(_currentDir))
                _navForward.Add(_currentDir);
            NavigateTo(target, recordHistory: false);
        }

        private void NavigateForward()
        {
            if (_navForward.Count == 0) return;
            var target = _navForward[^1];
            _navForward.RemoveAt(_navForward.Count - 1);
            if (!string.IsNullOrEmpty(_currentDir))
                _navBack.Add(_currentDir);
            NavigateTo(target, recordHistory: false);
        }

        private void UpdateNavButtons()
        {
            if (_btnBack != null) _btnBack.Enabled = _navBack.Count > 0;
            if (_btnForward != null) _btnForward.Enabled = _navForward.Count > 0;
        }

        private void RebuildBreadcrumb()
        {
            if (_pnlBreadcrumb == null || _rebuildingBreadcrumb) return;

            _rebuildingBreadcrumb = true;
            _pnlBreadcrumb.SuspendLayout();
            try
            {
                _pnlBreadcrumb.Controls.Clear();
                if (string.IsNullOrEmpty(_currentDir)) return;

                string root = Path.GetPathRoot(_currentDir) ?? "";
                if (string.IsNullOrEmpty(root)) return;

                string rest = _currentDir.Substring(root.Length);
                var parts = rest.Split(Path.DirectorySeparatorChar,
                    StringSplitOptions.RemoveEmptyEntries);

                // 根目录只有 "D:" 一段，面包屑没有信息量；直接隐藏，把高度还给列表
                _breadcrumbVisible = parts.Length > 0;
                _pnlBreadcrumb.Visible = _breadcrumbVisible;
                if (!_breadcrumbVisible)
                {
                    _breadcrumbBuiltWidth = _pnlBreadcrumb.ClientSize.Width;
                    return;
                }

                var segments = new List<(string Text, string Path)>
                {
                    (DisplaySegment(root), root)
                };
                string current = root;
                foreach (var part in parts)
                {
                    current = Path.Combine(current, part);
                    segments.Add((part, current));
                }

                int available = _pnlBreadcrumb.ClientSize.Width - _pnlBreadcrumb.Padding.Horizontal;
                if (available <= 0) available = _pnlBreadcrumb.Width > 0 ? _pnlBreadcrumb.Width : 1000;

                const int linkPadding = 10;
                const int separatorWidth = 13;
                int labelWidth = TextRenderer.MeasureText("路径", Theme.Caption).Width + 3;
                int maxSegmentWidth = Math.Max(80, Math.Min(240, available / 3));

                var widths = segments
                    .Select(s => Math.Min(
                        TextRenderer.MeasureText(s.Text, Theme.Caption).Width + linkPadding,
                        maxSegmentWidth))
                    .ToArray();

                int total = labelWidth + widths.Sum() + separatorWidth * (segments.Count - 1);
                int tailStart = 1;
                bool hasHidden = false;

                if (total > available)
                {
                    // 从末尾往前塞，塞不下就把中间段折叠成“…”下拉
                    const int ellipsisWidth = 26;
                    int remaining = available - labelWidth - widths[0] - separatorWidth - ellipsisWidth;
                    int used = 0;
                    int start = segments.Count;

                    for (int i = segments.Count - 1; i >= 1; i--)
                    {
                        int cost = widths[i] + separatorWidth;
                        if (used + cost > remaining && start != segments.Count) break;
                        used += cost;
                        start = i;
                    }

                    if (start >= segments.Count) start = segments.Count - 1;
                    tailStart = start;
                    hasHidden = start > 1;
                }

                AddBreadcrumbLabel("路径", labelWidth);
                AddBreadcrumbLinkFixed(segments[0].Text, segments[0].Path, widths[0], false);

                if (hasHidden)
                {
                    AddBreadcrumbSeparatorFixed(separatorWidth);
                    AddBreadcrumbEllipsis(segments.Skip(1).Take(tailStart - 1).ToList());
                }

                for (int i = tailStart; i < segments.Count; i++)
                {
                    AddBreadcrumbSeparatorFixed(separatorWidth);
                    AddBreadcrumbLinkFixed(segments[i].Text, segments[i].Path, widths[i],
                        i == segments.Count - 1);
                }

                _breadcrumbBuiltWidth = _pnlBreadcrumb.ClientSize.Width;
            }
            finally
            {
                _pnlBreadcrumb.ResumeLayout();
                _rebuildingBreadcrumb = false;
                LayoutToolbar();
            }
        }

        private static string DisplaySegment(string segment)
        {
            var trimmed = segment.TrimEnd(Path.DirectorySeparatorChar);
            return string.IsNullOrEmpty(trimmed) ? segment : trimmed;
        }

        private void AddBreadcrumbLabel(string text, int width)
        {
            if (_pnlBreadcrumb == null) return;
            _pnlBreadcrumb.Controls.Add(new Label
            {
                Text = text,
                AutoSize = false,
                Width = width,
                Height = Math.Max(16, _breadcrumbHeight - 8),
                TextAlign = ContentAlignment.MiddleLeft,
                Font = Theme.Caption,
                ForeColor = _colorTextSecondary,
                BackColor = Color.Transparent,
                Margin = new Padding(1, 2, 3, 0)
            });
        }

        private void AddBreadcrumbLinkFixed(string text, string path, int width, bool isCurrent)
        {
            if (_pnlBreadcrumb == null) return;

            var linkColor = Theme.Signal(Color.FromArgb(0, 102, 204));
            var baseBack = Theme.CellTint(Color.FromArgb(234, 243, 252));
            var hoverBack = Theme.CellTint(Color.FromArgb(210, 230, 250));

            var link = new LinkLabel
            {
                Text = text,
                AutoSize = false,
                Width = Math.Max(24, width),
                Height = Math.Max(16, _breadcrumbHeight - 8),
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = Theme.Caption,
                LinkBehavior = LinkBehavior.AlwaysUnderline,
                LinkColor = linkColor,
                ActiveLinkColor = linkColor,
                VisitedLinkColor = linkColor,
                BackColor = isCurrent ? hoverBack : baseBack,
                Cursor = Cursors.Hand,
                Padding = new Padding(4, 0, 4, 0),
                Margin = new Padding(1, 2, 1, 0),
                Tag = path
            };

            link.LinkClicked += (s, e) =>
            {
                if (s is LinkLabel l && l.Tag is string target && Directory.Exists(target))
                    NavigateTo(target);
            };
            link.MouseEnter += (s, e) => { if (s is LinkLabel l) l.BackColor = hoverBack; };
            link.MouseLeave += (s, e) =>
            {
                if (s is LinkLabel l) l.BackColor = isCurrent ? hoverBack : baseBack;
            };
            _pathToolTip.SetToolTip(link, path);
            _pnlBreadcrumb.Controls.Add(link);
        }

        private void AddBreadcrumbSeparatorFixed(int width)
        {
            if (_pnlBreadcrumb == null) return;
            _pnlBreadcrumb.Controls.Add(new Label
            {
                Text = "›",
                AutoSize = false,
                Width = width,
                Height = Math.Max(16, _breadcrumbHeight - 8),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = Theme.Caption,
                ForeColor = _colorTextSecondary,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 2, 0, 0)
            });
        }

        private void AddBreadcrumbEllipsis(List<(string Text, string Path)> hidden)
        {
            if (_pnlBreadcrumb == null || hidden.Count == 0) return;

            var menu = new ContextMenuStrip { Font = Theme.Body };
            foreach (var (text, path) in hidden)
            {
                var item = new ToolStripMenuItem(text) { ToolTipText = path, Tag = path };
                item.Click += (_, _) =>
                {
                    if (Directory.Exists(path)) NavigateTo(path);
                };
                menu.Items.Add(item);
            }

            var link = new LinkLabel
            {
                Text = "…",
                AutoSize = false,
                Width = 26,
                Height = Math.Max(16, _breadcrumbHeight - 8),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = Theme.Caption,
                LinkBehavior = LinkBehavior.NeverUnderline,
                LinkColor = _colorTextSecondary,
                ActiveLinkColor = _colorTextPrimary,
                BackColor = Theme.CellTint(Color.FromArgb(240, 244, 248)),
                Cursor = Cursors.Hand,
                Margin = new Padding(1, 2, 1, 0)
            };

            link.Click += (_, _) => menu.Show(link, new Point(0, link.Height));
            link.Disposed += (_, _) => menu.Dispose();
            _pathToolTip.SetToolTip(link, "展开被折叠的 " + hidden.Count + " 层目录");
            _pnlBreadcrumb.Controls.Add(link);
        }


        private void AddBreadcrumbSeparator()
        {
            if (_pnlBreadcrumb == null) return;
            _pnlBreadcrumb.Controls.Add(new Label
            {
                Text = "›",
                AutoSize = true,
                ForeColor = _colorTextSecondary,
                BackColor = Color.Transparent,
                Font = Theme.Caption,
                Margin = new Padding(2, 3, 2, 0)
            });
        }

        private void AddBreadcrumbLink(string text, string path)
        {
            if (_pnlBreadcrumb == null) return;
            // 做成可点的"胶囊"：蓝字 + 下划线 + 浅色底，hover 加深，避免看起来像普通文字
            var linkColor = Theme.Signal(Color.FromArgb(0, 102, 204));
            var baseBack = Theme.CellTint(Color.FromArgb(234, 243, 252));
            var hoverBack = Theme.CellTint(Color.FromArgb(210, 230, 250));
            var link = new LinkLabel
            {
                Text = text,
                AutoSize = true,
                Font = Theme.Caption,
                LinkBehavior = LinkBehavior.AlwaysUnderline,
                LinkColor = linkColor,
                ActiveLinkColor = linkColor,
                VisitedLinkColor = linkColor,
                BackColor = baseBack,
                Cursor = Cursors.Hand,
                Padding = new Padding(4, 1, 4, 1),
                Margin = new Padding(1, 2, 1, 0),
                Tag = path
            };
            link.LinkClicked += (s, e) =>
            {
                if (s is LinkLabel l && l.Tag is string target && Directory.Exists(target))
                    NavigateTo(target);
            };
            link.MouseEnter += (s, e) => { if (s is LinkLabel l) l.BackColor = hoverBack; };
            link.MouseLeave += (s, e) => { if (s is LinkLabel l) l.BackColor = baseBack; };
            _pathToolTip.SetToolTip(link, "点击跳转到 " + path);
            _pnlBreadcrumb.Controls.Add(link);
        }

        private void OnPathKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                if (_cboPath == null) return;
                var input = _cboPath.Text.Trim();
                if (!string.IsNullOrEmpty(input))
                {
                    if (!Path.IsPathRooted(input) && !string.IsNullOrEmpty(_currentDir))
                        input = Path.Combine(_currentDir, input);
                    NavigateTo(input);
                }
            }
        }

        // ==================== 刷新 UI ====================
        private void RefreshUI()
        {
            _suppressEvents = true;

            if (_cboPath != null)
            {
                _cboPath.Text = _currentDir;
                _pathToolTip.SetToolTip(_cboPath, _currentDir);
            }

            // 同步选中项：尝试在下拉框中找到匹配项
            if (_cboPath != null)
            {
                int targetIdx = -1;
                for (int i = 0; i < _cboPath.Items.Count; i++)
                {
                    if (_cboPath.Items[i] is SeparatorItem) continue;
                    var itemText = _cboPath.Items[i].ToString() ?? "";
                    if (_currentDir.Equals(itemText, StringComparison.OrdinalIgnoreCase))
                    {
                        targetIdx = i;
                        break;
                    }
                }
                if (targetIdx >= 0 && _cboPath.SelectedIndex != targetIdx)
                    _cboPath.SelectedIndex = targetIdx;
            }

            _suppressEvents = false;
        }

        private CancellationTokenSource? _loadCts;

        /// <summary>异步加载文件列表，避免界面卡顿</summary>
        private async Task LoadFileListAsync()
        {
            // 取消之前的加载任务
            _loadCts?.Cancel();
            _loadCts = new CancellationTokenSource();
            var token = _loadCts.Token;

            ShowLoading();

            try
            {
                var dirs = new List<DirInfo>();
                var files = new List<FileInfo>();

                // 在后台线程加载目录
                await Task.Run(() =>
                {
                    if (token.IsCancellationRequested) return;

                    try
                    {
                        var showHidden = CsvSettings.ShowHiddenFiles;
                        foreach (var dir in Directory.GetDirectories(_currentDir))
                        {
                            if (token.IsCancellationRequested) return;
                            // 不显示隐藏文件夹时，跳过隐藏属性的目录
                            if (!showHidden)
                            {
                                try { if ((File.GetAttributes(dir) & FileAttributes.Hidden) == FileAttributes.Hidden) continue; } catch { }
                            }
                            try { dirs.Add(new DirInfo { Name = Path.GetFileName(dir), FullName = dir }); } catch { }
                        }
                        SortDirectories(dirs);

                        if (token.IsCancellationRequested) return;

                        foreach (var file in Directory.GetFiles(_currentDir))
                        {
                            if (token.IsCancellationRequested) return;
                            // 不显示隐藏文件时，跳过隐藏属性的文件
                            if (!showHidden)
                            {
                                try { if ((File.GetAttributes(file) & FileAttributes.Hidden) == FileAttributes.Hidden) continue; } catch { }
                            }
                            try { files.Add(new FileInfo(file)); } catch { }
                        }
                        SortFiles(files);
                    }
                    catch (UnauthorizedAccessException) { }
                }, token);

                if (token.IsCancellationRequested) return;

                // 更新数据
                _allDirs = dirs;
                _allFiles = files;

                // 在 UI 线程更新列表
                if (!token.IsCancellationRequested)
                {
                    if (IsHandleCreated && !IsDisposed)
                    {
                        Invoke(() => ApplyFilter());
                    }
                }

                // 异步刷新 VCS 状态（不阻塞 UI 加载）
                if (!token.IsCancellationRequested && !string.IsNullOrEmpty(_currentDir))
                {
                    _ = InitializeVcsStatusAsync();
                }
            }
            catch (OperationCanceledException)
            {
                // 任务被取消，忽略
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"加载文件列表失败: {ex.Message}");
            }
            finally
            {
                HideLoading();
            }
        }

        /// <summary>显示加载提示</summary>
        private void ShowLoading()
        {
            if (_lblLoading == null)
            {
                _lblLoading = new Label
                {
                    Text = "正在加载...",
                    AutoSize = false,
                    TextAlign = ContentAlignment.MiddleCenter,
                    Font = Theme.Title,
                    ForeColor = _colorTextSecondary,
                    BackColor = Color.Transparent,
                    Visible = false
                };
                // 添加到列表视图上层，居中显示
                _lstFiles.Controls.Add(_lblLoading);
                _lblLoading.BringToFront();
            }

            _lblLoading.Visible = true;
            _lblLoading.Size = _lstFiles.ClientSize;
            _lblLoading.Location = new Point(0, 0);
            _isLoading = true;
        }

        /// <summary>隐藏加载提示</summary>
        private void HideLoading()
        {
            if (_lblLoading != null)
            {
                _lblLoading.Visible = false;
            }
            _isLoading = false;
        }

        // ==================== 打开资源管理器 ====================
        private void OnOpenExplorerClick(object? sender, EventArgs e)
        {
            if (!string.IsNullOrEmpty(_currentDir) && Directory.Exists(_currentDir))
            {
                try
                {
                    Process.Start("explorer.exe", _currentDir);
                }
                catch (Exception ex)
                {
                    ToastForm.ShowToast("无法打开资源管理器：" + ShortText(ex.Message), ToastKind.Error, 5000);
                }
            }
        }

        // ==================== 打开CSV阅读器 ====================
        private void OnOpenCsvReaderClick(object? sender, EventArgs e)
        {
            try
            {
                var csvForm = new CsvReaderForm(_currentDir, PanelIndex);
                csvForm.Show();
            }
            catch (Exception ex)
            {
                ToastForm.ShowToast("无法打开 CSV 阅读器：" + ShortText(ex.Message), ToastKind.Error, 5000);
            }
        }

        // ==================== 打开日志分析 ====================
        private void OnLogAnalysisClick(object? sender, EventArgs e)
        {
            try
            {
                var viewer = new LargeFileViewer(_currentDir);
                viewer.Show();
            }
            catch (Exception ex)
            {
                ToastForm.ShowToast("无法打开日志分析：" + ShortText(ex.Message), ToastKind.Error, 5000);
            }
        }

        // ==================== VCS 更新 / 清理 ====================
        /// <summary>根据当前目录的 VCS 类型启用/禁用 SVN、Git 的更新与清理项</summary>
        private void UpdateVcsMenuText()
        {
            if (_menuSvnUpdateItem == null || _menuSvnCleanupItem == null ||
                _menuGitUpdateItem == null || _menuGitCleanupItem == null)
                return;

            var vcsType = (!string.IsNullOrEmpty(_currentDir) && Directory.Exists(_currentDir))
                ? VersionControlHelper.DetectVcs(_currentDir)
                : VcsType.None;

            var isSvn = vcsType == VcsType.Svn;
            var isGit = vcsType == VcsType.Git;

            _menuSvnUpdateItem.Enabled = isSvn;
            _menuSvnCleanupItem.Enabled = isSvn;
            _menuGitUpdateItem.Enabled = isGit;
            _menuGitCleanupItem.Enabled = isGit;
        }

        /// <summary>取错误信息第一行，避免飘窗被长 stderr 撑得过高。</summary>
        private static string ShortText(string? text, int max = 160)
        {
            var line = (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault() ?? "";
            return line.Length <= max ? line : line[..max] + "…";
        }

        private async void OnVcsUpdateClick(VcsType vcsType)
        {
            if (string.IsNullOrEmpty(_currentDir) || !Directory.Exists(_currentDir))
                return;

            var vcsName = vcsType == VcsType.Svn ? "SVN" : "Git";

            try
            {
                var detected = VersionControlHelper.DetectVcs(_currentDir);
                if (detected != vcsType)
                {
                    ToastForm.ShowToast($"当前目录不是 {vcsName} 工作副本", ToastKind.Warning);
                    return;
                }

                var result = await VersionControlHelper.UpdateAsync(_currentDir, vcsType);

                if (!result.Started)
                {
                    ToastForm.ShowToast(result.ErrorMessage ?? $"{vcsName} 更新失败", ToastKind.Error, 5000);
                    return;
                }

                if (result.HasConflicts)
                {
                    var conflictSummary = string.Join(GlobalConst.Lf, result.ConflictLines.Take(20));
                    if (result.ConflictLines.Count > 20)
                        conflictSummary += $"{GlobalConst.Lf}... 以及另外 {result.ConflictLines.Count - 20} 行冲突信息";

                    var msg = $"{vcsName} 更新完成，但检测到 {result.ConflictLines.Count} 个冲突。{GlobalConst.Lf}请手动解决冲突后提交。{GlobalConst.Lf}{GlobalConst.Lf}冲突详情：{GlobalConst.Lf}{conflictSummary}";
                    AlertForm.Show(this.FindForm(), msg, $"{vcsName} 更新", AlertType.Warning);
                }
                else if (result.Success)
                {
                    ToastForm.ShowToast($"{vcsName} 更新完成", ToastKind.Info);
                }
                else
                {
                    ToastForm.ShowToast(
                        $"{vcsName} 更新失败（ExitCode: {result.ExitCode}）{GlobalConst.Lf}{ShortText(result.Error)}",
                        ToastKind.Error, 5000);
                }
            }
            catch (Exception ex)
            {
                ToastForm.ShowToast($"更新出错: {ex.Message}", ToastKind.Error, 5000);
            }
        }

        private async void OnVcsCleanupClick(VcsType vcsType)
        {
            if (string.IsNullOrEmpty(_currentDir) || !Directory.Exists(_currentDir))
                return;

            var vcsName = vcsType == VcsType.Svn ? "SVN" : "Git";

            try
            {
                var detected = VersionControlHelper.DetectVcs(_currentDir);
                if (detected != vcsType)
                {
                    ToastForm.ShowToast($"当前目录不是 {vcsName} 工作副本", ToastKind.Warning);
                    return;
                }

                if (vcsType == VcsType.Git)
                {
                    var confirm = MessageBox.Show(FindForm(),
                        "Git 清理将执行 git gc --prune=now，压缩仓库并清理不可达对象。" + GlobalConst.Lf
                        + "不会删除工作区中未跟踪的文件。是否继续？",
                        "Git 清理", MessageBoxButtons.OKCancel, MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2);
                    if (confirm != DialogResult.OK)
                        return;
                }

                var result = await VersionControlHelper.CleanupAsync(_currentDir, vcsType);

                if (!result.Started)
                {
                    ToastForm.ShowToast(result.ErrorMessage ?? $"{vcsName} 清理失败", ToastKind.Error, 5000);
                    return;
                }

                if (result.Success)
                {
                    ToastForm.ShowToast($"{vcsName} 清理完成", ToastKind.Info);
                }
                else
                {
                    ToastForm.ShowToast(
                        $"{vcsName} 清理失败（ExitCode: {result.ExitCode}）{GlobalConst.Lf}{ShortText(result.Error)}",
                        ToastKind.Error, 5000);
                }
            }
            catch (Exception ex)
            {
                ToastForm.ShowToast($"清理出错: {ex.Message}", ToastKind.Error, 5000);
            }
        }

        // ==================== VCS 状态集成 ====================
        /// <summary>初始化 VCS 状态检测（异步刷新，事件驱动 UI 更新）</summary>
        private async Task InitializeVcsStatusAsync()
        {
            if (string.IsNullOrEmpty(_currentDir)) return;
            if (IsDisposed) return;

            // 使用事件派发器 AddListener/RemoveListener 替代 static event +=/-=，
            // 避免多个实例间误删其他实例的订阅
            VcsStatusCache.RemoveListener(OnVcsStatusRefreshed);
            VcsStatusCache.AddListener(OnVcsStatusRefreshed);

            // 获取当前目录状态（立即返回，不阻塞），
            // 缓存缺失或过期时会自动触发后台刷新，刷新完成后通过事件通知
            _vcsStatus = VcsStatusCache.GetOrRefresh(_currentDir);
        }

        /// <summary>VCS 状态刷新完成回调 — 更新 ListView 项的前景色</summary>
        private void OnVcsStatusRefreshed(object? sender, VcsDirectoryStatus status)
        {
            if (!string.Equals(status.DirectoryPath, _currentDir, StringComparison.OrdinalIgnoreCase)) return;

            if (InvokeRequired)
            {
                try { Invoke(() => OnVcsStatusRefreshed(sender, status)); }
                catch { }
                return;
            }

            if (IsDisposed || _lstFiles.IsDisposed) return;

            _vcsStatus = status;

            // 如果刷新失败，显示错误信息
            if (!string.IsNullOrEmpty(status.ErrorMessage))
            {
                Debug.WriteLine($"[VcsStatusCache] 刷新失败: {status.ErrorMessage}");
                return;
            }

            // 遍历列表项更新前景色和文本前缀
            _lstFiles.BeginUpdate();
            foreach (ListViewItem item in _lstFiles.Items)
            {
                if (item.Tag is FileItemTag tag && !tag.IsDir)
                {
                    var fileStatus = VcsStatusCache.GetFileStatus(tag.FullName);
                    var prefix = VcsStatusCache.GetStatusPrefix(fileStatus);
                    var baseName = Path.GetFileName(tag.FullName);
                    if (fileStatus != FileVcsStatus.Normal)
                    {
                        item.ForeColor = VcsStatusCache.GetStatusColor(fileStatus);
                        item.Text = prefix + baseName;
                    }
                    else
                    {
                        item.ForeColor = _colorTextPrimary; // 恢复默认
                        item.Text = baseName;
                    }
                }
            }
            _lstFiles.EndUpdate();
        }

        // ==================== 过滤逻辑 ====================
        private void OnFilterTextChanged(object? sender, EventArgs e)
        {
            if (_suppressEvents || _txtFilter == null) return;
            _filterText = _txtFilter.Text;

            // 标记需要保存，重启保存定时器
            _hasUnsavedChanges = true;
            _saveDebounceTimer?.Stop();
            _saveDebounceTimer?.Start();

            // 防抖：重启定时器，300ms 内无新输入才真正过滤
            _filterDebounceTimer?.Stop();
            _filterDebounceTimer?.Start();
        }

        private void PopulateListView()
        {
            if (_lstFiles == null || _lstFiles.IsDisposed) return;

            _lstFiles.BeginUpdate();

            // ===== 先清空并重置到 Details，清除原生控件之前残留的间距/布局状态 =====
            _lstFiles.Items.Clear();
            _lstFiles.View = View.Details;
            _lstFiles.SmallImageList = null;
            _lstFiles.LargeImageList = null;
            _lstFiles.HeaderStyle = ColumnHeaderStyle.Clickable;

            // ===== 根据当前视图模式配置 ListView =====
            switch (_viewMode)
            {
                case FileListViewMode.Details:
                    _lstFiles.View = View.Details;
                    _lstFiles.HeaderStyle = ColumnHeaderStyle.Clickable;
                    _lstFiles.SmallImageList = _imgList;
                    break;
                case FileListViewMode.List:
                    _lstFiles.View = View.List;
                    _lstFiles.HeaderStyle = ColumnHeaderStyle.None;
                    _lstFiles.SmallImageList = _imgList;
                    break;
                case FileListViewMode.LargeIcon:
                    // 清理大图标缓存（保留 "folder" 基础图标）
                    ClearLargeImageListCache();
                    _lstFiles.View = View.LargeIcon;
                    _lstFiles.HeaderStyle = ColumnHeaderStyle.None;
                    _lstFiles.LargeImageList = _imgListLarge;
                    break;
                case FileListViewMode.Tile:
                    // 清理大图标缓存（保留 "folder" 基础图标）
                    ClearLargeImageListCache();
                    _lstFiles.View = View.Tile;
                    _lstFiles.HeaderStyle = ColumnHeaderStyle.None;
                    _lstFiles.LargeImageList = _imgListLarge;
                    _lstFiles.TileSize = new Size(180, 56);
                    break;
                default: // SmallIcon — 先用 List 绕过布局 bug，填充完再切
                    _lstFiles.View = View.List;
                    _lstFiles.HeaderStyle = ColumnHeaderStyle.None;
                    _lstFiles.SmallImageList = _imgList;
                    break;
            }

            // ===== 填充数据 =====
            int dirCount = 0;
            int fileCount = 0;

            // 直接过滤对象本身：旧写法先取名字、再 First(...) 反查，n 个文件就是 n² 次字符串比较
            foreach (var info in FilterItems(_allDirs, d => d.Name))
            {
                AddListViewItem(info.Name, info.FullName, isDir: true);
                dirCount++;
            }

            foreach (var fi in FilterItems(_allFiles, f => f.Name))
            {
                AddListViewItem(fi.Name, fi.FullName, isDir: false, fi.LastWriteTime, fi.Length);
                fileCount++;
            }

            // ===== 更新统计 =====
            if (_lblFileCount != null)
            {
                _lblFileCount.Text = $"文件夹: {dirCount}" + Environment.NewLine + $"文件: {fileCount}";
                // 数字位数变了标签宽度就得重新量，紧跟在它右边的过滤框是按它的 Right 摆的
                SizeFileCountLabel();
                LayoutBottomBar();
            }

            // ===== 列宽调整（仅 Details 模式）=====
            if (_viewMode == FileListViewMode.Details)
                AutoResizeColumns();

            _lstFiles.EndUpdate();

            // ===== SmallIcon：填充完后切回 SmallIcon，触发原生控件正确布局（用 BeginUpdate 避免闪烁）=====
            if (_viewMode == FileListViewMode.SmallIcon)
            {
                _lstFiles.BeginUpdate();
                _lstFiles.View = View.SmallIcon;
                _lstFiles.EndUpdate();
            }

            // ===== 更新列头排序标记（仅 Details 模式可见列头）=====
            UpdateColumnHeaderSortIndicator();

            // 切换视图模式后原生控件可能重置扩展样式，补一次透明背景
            SyncListViewWallpaper();
        }

        private void ApplyFilter()
        {
            PopulateListView();
        }

        private IEnumerable<T> FilterItems<T>(IEnumerable<T> items, Func<T, string> nameSelector)
        {
            var filter = _filterText.Trim();
            if (string.IsNullOrEmpty(filter)) return items;

            filter = filter.Replace("||", " | ").Replace("&&", " & ");

            if (filter.Contains('|'))
            {
                var terms = filter.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                return items.Where(i => terms.Any(t => MatchTerm(nameSelector(i), t)));
            }
            else if (filter.Contains('&'))
            {
                var terms = filter.Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                return items.Where(i => terms.All(t => MatchTerm(nameSelector(i), t)));
            }
            else
            {
                return items.Where(i => MatchTerm(nameSelector(i), filter));
            }
        }

        /// <summary>
        /// 单个过滤词与文件名的匹配规则。
        /// 词首/词尾的 * 是锚点：<c>1.3.*</c> 只匹配前缀，<c>*.3</c> 只匹配后缀，
        /// 两端都没有 * 时保持原来的包含匹配。锚点可以和 ||、&& 组合使用。
        /// </summary>
        private static bool MatchTerm(string name, string term)
        {
            bool hasLeadStar = term.Length > 0 && term[0] == '*';
            bool hasTrailStar = term.Length > (hasLeadStar ? 1 : 0) && term[term.Length - 1] == '*';

            var core = term[(hasLeadStar ? 1 : 0)..(hasTrailStar ? term.Length - 1 : term.Length)];
            if (core.Length == 0) return true;

            if (hasTrailStar && !hasLeadStar)
                return name.StartsWith(core, StringComparison.OrdinalIgnoreCase);
            if (hasLeadStar && !hasTrailStar)
                return name.EndsWith(core, StringComparison.OrdinalIgnoreCase);

            return name.Contains(core, StringComparison.OrdinalIgnoreCase);
        }

        // ==================== 列表项操作 ====================
        private void AddListViewItem(string name, string fullName, bool isDir,
                                DateTime lastWrite = default, long size = 0)
        {
            // 对文件应用 VCS 状态前缀（直接查询缓存，不依赖 _vcsStatus 状态）
            var displayName = name;
            if (!isDir)
            {
                var fileStatus = VcsStatusCache.GetFileStatus(fullName);
                var prefix = VcsStatusCache.GetStatusPrefix(fileStatus);
                if (!string.IsNullOrEmpty(prefix))
                    displayName = prefix + name;
            }
            var item = new ListViewItem(displayName);
            item.Tag = new FileItemTag { FullName = fullName, IsDir = isDir };
            // 图片文件使用自定义图片预览，不设置 ToolTipText 避免与预览冲突
            if (!isDir && IsImageExtension(fullName))
                item.ToolTipText = null;
            else
                item.ToolTipText = fullName;

            if (isDir)
            {
                item.ImageKey = "folder";
                // 确保大图标列表也有 folder
                if (!_imgListLarge.Images.ContainsKey("folder"))
                {
                    var shfi = default(SHFILEINFO);
                    SHGetFileInfo(@"C:\Windows", FILE_ATTRIBUTE_DIRECTORY, out shfi, (uint)Marshal.SizeOf(shfi),
                                  SHGFI_ICON | SHGFI_USEFILEATTRIBUTES);
                    if (shfi.hIcon != IntPtr.Zero)
                        _imgListLarge.Images.Add("folder", Icon.FromHandle(shfi.hIcon));
                }
                item.SubItems.Add("");
                item.SubItems.Add("");
            }
            else
            {
                var iconKey = GetFileIconKey(fullName);
                // 小图标模式默认使用系统扩展名图标
                item.ImageKey = iconKey;

                // ---- 大图标缩略图处理（用于 LargeIcon / Tile 模式）----
                if (IsImageExtension(fullName))
                {
                    var thumbKey = "thumb_" + Math.Abs(fullName.GetHashCode()).ToString();
                    if (!_imgListLarge.Images.ContainsKey(thumbKey))
                    {
                        var thumb = TryGetShellThumbnail(fullName, 48);
                        if (thumb != null)
                            _imgListLarge.Images.Add(thumbKey, thumb);
                    }
                    // 大图标模式使用缩略图 key
                    if (_viewMode is FileListViewMode.LargeIcon or FileListViewMode.Tile)
                        item.ImageKey = thumbKey;
                }
                else
                {
                    // 非图片文件：为大图标列表准备系统图标（使用扩展名 + USEFILEATTRIBUTES，避免锁定文件）
                    if (!_imgListLarge.Images.ContainsKey(iconKey))
                    {
                        var shfi = default(SHFILEINFO);
                        var ext = Path.GetExtension(fullName).ToLowerInvariant();
                        SHGetFileInfo(ext, 0, out shfi, (uint)Marshal.SizeOf(shfi), SHGFI_ICON | SHGFI_USEFILEATTRIBUTES);
                        if (shfi.hIcon != IntPtr.Zero)
                            _imgListLarge.Images.Add(iconKey, Icon.FromHandle(shfi.hIcon));
                    }
                }
                item.SubItems.Add(lastWrite == default ? "" : lastWrite.ToString("yyyy-MM-dd HH:mm"));
                item.SubItems.Add(size > 0 ? FormatFileSize(size) : "");
            }

            // 应用 VCS 状态颜色（直接查询缓存，不依赖 _vcsStatus 状态）
            if (!isDir)
            {
                var fileStatus = VcsStatusCache.GetFileStatus(fullName);
                if (fileStatus != FileVcsStatus.Normal)
                    item.ForeColor = VcsStatusCache.GetStatusColor(fileStatus);
            }

            _lstFiles.Items.Add(item);
        }

        private string GetFileIconKey(string filePath)
        {
            return GetFileIconKeyInternal(filePath, small: true);
        }

        private string GetFileIconKeyInternal(string filePath, bool small)
        {
            try
            {
                var key = Path.GetExtension(filePath).ToLowerInvariant();
                var list = small ? _imgList : _imgListLarge;
                if (!list.Images.ContainsKey(key))
                {
                    uint flags = SHGFI_ICON | SHGFI_USEFILEATTRIBUTES;
                    if (small) flags |= SHGFI_SMALLICON;
                    var shfi = default(SHFILEINFO);
                    // 使用扩展名而非完整路径，避免 Shell 缓存锁定文件/目录
                    SHGetFileInfo(key, 0, out shfi, (uint)Marshal.SizeOf(shfi), flags);
                    if (shfi.hIcon != IntPtr.Zero)
                    {
                        list.Images.Add(key, Icon.FromHandle(shfi.hIcon));
                        return key;
                    }
                }
                else return key;
            }
            catch { }
            return "file_default";
        }


        internal static string FormatFileSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("F1") + " KB";
            if (bytes < 1024 * 1024 * 1024) return (bytes / (1024.0 * 1024)).ToString("F1") + " MB";
            return (bytes / (1024.0 * 1024 * 1024)).ToString("F2") + " GB";
        }

        // ==================== 缩略图支持 ====================

        /// <summary>常见图片扩展名集合</summary>
        private static readonly HashSet<string> _imageExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tiff", ".tif", ".webp", ".ico", ".wdp"
        };

        /// <summary>判断是否为常见图片文件</summary>
        private static bool IsImageExtension(string filePath)
        {
            var ext = Path.GetExtension(filePath);
            return !string.IsNullOrEmpty(ext) && _imageExtensions.Contains(ext);
        }

        /// <summary>通过 Windows Shell API (IShellItemImageFactory) 获取文件缩略图</summary>
        private static Bitmap? TryGetShellThumbnail(string filePath, int size)
        {
            try
            {
                // 只对图片文件尝试获取缩略图，避免对非图片文件产生无谓开销
                if (!IsImageExtension(filePath)) return null;

                var guid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"); // IID_IShellItemImageFactory
                var factory = SHCreateItemFromParsingName(filePath, IntPtr.Zero, guid);
                var sz = new Size(size, size);
                var hBitmap = factory.GetImage(ref sz, SIIGBF.ThumbnailOnly | SIIGBF.BiggerSizeOk);
                if (hBitmap != IntPtr.Zero)
                {
                    var bitmap = Image.FromHbitmap(hBitmap);
                    // 释放 GDI 对象
                    DeleteObject(hBitmap);
                    return bitmap;
                }
            }
            catch
            {
                // 缩略图获取失败（文件损坏、格式不支持等），静默回退到系统图标
            }
            return null;
        }

        /// <summary>清理大图标列表中非基础的缓存条目（切换目录/视图时调用）</summary>
        private void ClearLargeImageListCache()
        {
            var keysToRemove = _imgListLarge.Images.Keys
                .Cast<string>()
                .Where(k => k != "folder")
                .ToList();
            foreach (var key in keysToRemove)
            {
                if (_imgListLarge.Images[key] is IDisposable d)
                    d.Dispose();
                _imgListLarge.Images.RemoveByKey(key);
            }
        }

        private void AutoResizeColumns()
        {
            // 名称列铺满剩余宽度，其他列保持固定宽度
            OnListViewResize(null, EventArgs.Empty);
        }

        // ==================== 视图模式切换 ====================
        private void OnViewModeMenuChanged(int newIndex)
        {
            if (_suppressEvents) return;
            if (newIndex < 0 || newIndex >= _viewModeSubItems.Length) return;
            for (int i = 0; i < _viewModeSubItems.Length; i++)
                _viewModeSubItems[i].Checked = (i == newIndex);
            _viewMode = (FileListViewMode)newIndex;
            // 用 PopulateListView 重新渲染列表（switch 内部根据 _viewMode 切换布局）
            PopulateListView();

            // 立即通知状态变更
            try { SavePanelState(); }
            catch { }
        }

        private void SyncViewModeMenuCheck()
        {
            for (int i = 0; i < _viewModeSubItems.Length; i++)
            {
                if (_viewModeSubItems[i] != null)
                    _viewModeSubItems[i].Checked = (i == (int)_viewMode);
            }
        }

        // ==================== 排序方式切换 ====================

        /// <summary>排序字段菜单点击</summary>
        private void OnSortFieldChanged(int newIndex)
        {
            if (_suppressEvents) return;
            if (newIndex < 0 || newIndex >= _sortFieldSubItems.Length) return;
            _sortField = (SortField)newIndex;
            SyncSortMenuCheck();
            RefreshCurrentDirectory();
            try { SavePanelState(); }
            catch { }
        }

        /// <summary>排序方向菜单点击</summary>
        private void OnSortDirectionChanged(int newIndex)
        {
            if (_suppressEvents) return;
            if (newIndex < 0 || newIndex >= _sortDirectionSubItems.Length) return;
            _sortDirection = (SortDirection)newIndex;
            SyncSortMenuCheck();
            RefreshCurrentDirectory();
            try { SavePanelState(); }
            catch { }
        }

        /// <summary>同步排序菜单勾选状态</summary>
        private void SyncSortMenuCheck()
        {
            for (int i = 0; i < _sortFieldSubItems.Length; i++)
            {
                if (_sortFieldSubItems[i] != null)
                    _sortFieldSubItems[i].Checked = (i == (int)_sortField);
            }
            for (int i = 0; i < _sortDirectionSubItems.Length; i++)
            {
                if (_sortDirectionSubItems[i] != null)
                    _sortDirectionSubItems[i].Checked = (i == (int)_sortDirection);
            }
        }

        /// <summary>目录排序：始终按名称自然排序（保持稳定顺序，符合资源管理器行为）</summary>
        private void SortDirectories(List<DirInfo> dirs)
        {
            var cmp = new NaturalSortComparer();
            if (_sortDirection == SortDirection.Descending)
                dirs.Sort((a, b) => cmp.Compare(b.Name, a.Name));
            else
                dirs.Sort((a, b) => cmp.Compare(a.Name, b.Name));
        }

        /// <summary>文件排序：按当前字段和方向排序</summary>
        private void SortFiles(List<FileInfo> files)
        {
            var cmp = new NaturalSortComparer();
            int dir = _sortDirection == SortDirection.Ascending ? 1 : -1;
            switch (_sortField)
            {
                case SortField.Size:
                    files.Sort((a, b) =>
                    {
                        int r = a.Length.CompareTo(b.Length);
                        return r == 0 ? cmp.Compare(a.Name, b.Name) : r * dir;
                    });
                    break;
                case SortField.Date:
                    files.Sort((a, b) =>
                    {
                        int r = a.LastWriteTime.CompareTo(b.LastWriteTime);
                        return r == 0 ? cmp.Compare(a.Name, b.Name) : r * dir;
                    });
                    break;
                default: // Name
                    files.Sort((a, b) => cmp.Compare(a.Name, b.Name) * dir);
                    break;
            }
        }

        /// <summary>更新 Details 视图列头排序标记（▲/▼），其他视图模式不做处理</summary>
        private void UpdateColumnHeaderSortIndicator()
        {
            if (_lstFiles == null || _lstFiles.IsDisposed) return;
            if (_lstFiles.Columns.Count < 3) return;

            // 仅 Details 模式显示列头
            if (_viewMode != FileListViewMode.Details) return;

            string arrow = _sortDirection == SortDirection.Ascending ? " ▲" : " ▼";

            // 列头顺序：0=名称, 1=修改日期, 2=大小
            // 重置文本（去除已有箭头）
            _lstFiles.Columns[0].Text = "名称";
            _lstFiles.Columns[1].Text = "修改日期";
            _lstFiles.Columns[2].Text = "大小";

            switch (_sortField)
            {
                case SortField.Size:
                    _lstFiles.Columns[2].Text = "大小" + arrow;
                    break;
                case SortField.Date:
                    _lstFiles.Columns[1].Text = "修改日期" + arrow;
                    break;
                default: // Name
                    _lstFiles.Columns[0].Text = "名称" + arrow;
                    break;
            }
        }

        /// <summary>列头点击：切换排序字段，再次点击同列则切换方向</summary>
        private void OnColumnHeaderClick(object? sender, ColumnClickEventArgs e)
        {
            // 列0=名称, 列1=修改日期, 列2=大小
            SortField newField = e.Column switch
            {
                0 => SortField.Name,
                1 => SortField.Date,
                2 => SortField.Size,
                _ => _sortField
            };

            if (newField == _sortField)
            {
                // 同列再次点击：切换方向
                _sortDirection = _sortDirection == SortDirection.Ascending
                    ? SortDirection.Descending
                    : SortDirection.Ascending;
            }
            else
            {
                _sortField = newField;
                // 切换字段时默认递增
                _sortDirection = SortDirection.Ascending;
            }

            SyncSortMenuCheck();
            RefreshCurrentDirectory();
            try { SavePanelState(); }
            catch { }
        }

        // ==================== 双击 & 右键菜单 ====================
        private void OnFileDoubleClick(object? sender, EventArgs e)
        {
            if (_lstFiles.SelectedItems.Count == 0) return;
            var tag = _lstFiles.SelectedItems[0].Tag as FileItemTag;
            if (tag == null) return;

            if (tag.IsDir)
                NavigateTo(tag.FullName);
            else
                OpenWithShell(tag.FullName, "open");
        }

        /// <summary>处理 ListView 大小变化，使名称列自适应剩余宽度</summary>
        private void OnListViewResize(object? sender, EventArgs e)
        {
            if (_lstFiles.Columns.Count < 3) return;

            // 计算其他列的总宽度
            int otherColumnsWidth = 0;
            for (int i = 1; i < _lstFiles.Columns.Count; i++)
            {
                otherColumnsWidth += _lstFiles.Columns[i].Width;
            }

            // 名称列宽度 = 列表宽度 - 其他列宽度 - 滚动条宽度(如果有)
            int newWidth = _lstFiles.ClientSize.Width - otherColumnsWidth - 4;
            if (newWidth < 100) newWidth = 100; // 最小宽度

            _lstFiles.Columns[0].Width = newWidth;

            // 尺寸变了要换一张同尺寸的壁纸切片
            RefreshListBack();
        }

        /// <summary>处理列宽手动调整，保持名称列自适应</summary>
        private void OnColumnWidthChanged(object? sender, ColumnWidthChangedEventArgs e)
        {
            // 如果调整的不是名称列（第0列），则重新计算名称列宽度
            if (e.ColumnIndex != 0)
            {
                OnListViewResize(sender, EventArgs.Empty);
            }
        }

        /// <summary>处理 ListView 鼠标释放事件（用于右键菜单）</summary>
        private void OnListViewMouseUp(object? sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;

            Debug.WriteLine($"MouseUp事件触发: X={e.X}, Y={e.Y}");

            // 直接使用 MouseUp 事件处理右键，避免 MouseClick 在空白处不触发的问题
            var hit = _lstFiles.HitTest(e.Location);

            // 检测列头区域
            if (IsPointOnColumnHeader(e.Location))
            {
                Debug.WriteLine("MouseUp: 点击列头区域");
                ShowSystemContextMenuForPaths(new[] { _currentDir });
                return;
            }

            // 如果点击的是列表项
            if (hit.Item != null)
            {
                int columnIndex = 0;
                if (hit.SubItem != null)
                    columnIndex = hit.Item.SubItems.IndexOf(hit.SubItem);

                // 如果点击的项未选中，则只选中它（取消其他选择）
                if (!hit.Item.Selected)
                {
                    _lstFiles.SelectedItems.Clear();
                    hit.Item.Selected = true;
                }
                // 如果点击的项已选中，则保持当前多选状态不变

                ShowContextMenuForSelectedItems();
            }
            else
            {
                // 点击空白区域：取消所有选择，显示目录背景菜单
                _lstFiles.SelectedItems.Clear();
                Debug.WriteLine("MouseUp: 点击空白区域");
                if (!string.IsNullOrEmpty(_currentDir) && Directory.Exists(_currentDir))
                    ShowSystemContextMenuForPaths(new[] { _currentDir });
            }
        }

        /// <summary>获取当前选中项的完整路径列表</summary>
        private List<string> GetSelectedFullPaths()
        {
            var paths = new List<string>();
            foreach (ListViewItem item in _lstFiles.SelectedItems)
            {
                if (item.Tag is FileItemTag t)
                    paths.Add(t.FullName);
            }
            return paths;
        }

        /// <summary>为当前选中项显示右键菜单</summary>
        private void ShowContextMenuForSelectedItems()
        {
            var paths = GetSelectedFullPaths();
            if (paths.Count == 0)
            {
                if (!string.IsNullOrEmpty(_currentDir) && Directory.Exists(_currentDir))
                    ShowSystemContextMenuForPaths(new[] { _currentDir });
                return;
            }

            if (paths.Count == 1)
            {
                // 单个文件/文件夹：使用系统原生右键菜单
                ShowSystemContextMenu(paths[0]);
            }
            else
            {
                // 多个文件/文件夹：使用内置右键菜单（拷贝、删除、复制路径等）
                ShowMultiSelectContextMenu(paths);
            }
        }

        /// <summary>检测点击位置是否在列头上</summary>
        private bool IsPointOnColumnHeader(Point pt)
        {
            if (_lstFiles.HeaderStyle != ColumnHeaderStyle.None && _lstFiles.Columns.Count > 0)
            {
                int headerHeight = GetListViewHeaderHeight();
                return pt.Y <= headerHeight;
            }
            return false;
        }

        /// <summary>获取 ListView 列头的精确高度</summary>
        private int GetListViewHeaderHeight()
        {
            const int LVM_GETHEADER = 0x101F;
            IntPtr hHeader = SendMessage(_lstFiles.Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
            if (hHeader == IntPtr.Zero) return 24;

            const int WM_GETFONT = 0x31;
            IntPtr hFont = SendMessage(hHeader, WM_GETFONT, IntPtr.Zero, IntPtr.Zero);
            using var font = Font.FromHfont(hFont);
            return font.Height + 8;
        }

        /// <summary>显示系统右键上下文菜单（单个路径）</summary>
        private void ShowSystemContextMenu(string itemPath)
        {
            // 检查控件状态，防止在已释放状态下处理事件
            if (this.IsDisposed || !this.IsHandleCreated) return;

            Debug.WriteLine($"ShowSystemContextMenu: path='{itemPath}', exists={Directory.Exists(itemPath) || File.Exists(itemPath)}");

            try
            {
                // 使用 Windows Shell API 显示系统右键菜单
                WindowsShellContextMenu.ShowAtCursor(itemPath, this);
            }
            catch (Exception ex)
            {
                // 如果失败，使用备用菜单
                Debug.WriteLine($"显示系统右键菜单失败: {ex.Message}");
                ShowFallbackContextMenu(itemPath);
            }

        }

        /// <summary>显示系统右键上下文菜单（支持多路径——仅当仅一个路径时使用 Shell API）</summary>
        private void ShowSystemContextMenuForPaths(string[] paths)
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;
            if (paths.Length == 0) return;

            if (paths.Length == 1)
            {
                ShowSystemContextMenu(paths[0]);
            }
            else
            {
                ShowMultiSelectContextMenu(new List<string>(paths));
            }
        }

        /// <summary>多选右键菜单：复制、剪切、删除、复制路径</summary>
        private void ShowMultiSelectContextMenu(List<string> paths)
        {
            try
            {
                var menu = new ContextMenuStrip();
                menu.Font = Theme.Body;

                ToolStripMenuItem itemCopy = new ToolStripMenuItem("复制", null, (s, e) => CopyFilesToClipboard(paths, false));
                ToolStripMenuItem itemCut = new ToolStripMenuItem("剪切", null, (s, e) => CopyFilesToClipboard(paths, true));
                ToolStripMenuItem itemPaste = new ToolStripMenuItem("粘贴", null, (s, e) => PasteFromClipboard())
                {
                    Enabled = HasFileDropInClipboard()
                };
                ToolStripMenuItem itemDelete = new ToolStripMenuItem("删除", null, (s, e) => DeleteFiles(paths));
                ToolStripMenuItem itemCopyPath = new ToolStripMenuItem("复制路径", null, (s, e) => CopyPathsToClipboard(paths));
                ToolStripMenuItem itemNewFolder = new ToolStripMenuItem("新建文件夹", null, (s, e) => CreateNewFolder());

                menu.Items.Add(itemCopy);
                menu.Items.Add(itemCut);
                menu.Items.Add(itemPaste);
                menu.Items.Add("-");
                menu.Items.Add(itemDelete);
                menu.Items.Add("-");
                menu.Items.Add(itemCopyPath);
                menu.Items.Add(itemNewFolder);

                menu.Show(Cursor.Position);
            }
            catch
            {
                // 忽略
            }
        }

        /// <summary>复制或剪切文件/文件夹到剪贴板</summary>
        private void CopyFilesToClipboard(List<string> paths, bool cut)
        {
            if (paths.Count == 0) return;

            try
            {
                var collection = new System.Collections.Specialized.StringCollection();
                collection.AddRange(paths.ToArray());

                var data = new DataObject();
                data.SetFileDropList(collection);

                // 显式写 Preferred DropEffect：复制=Copy，剪切=Move。
                // 不能 using：剪贴板在 SetDataObject 之后才去读这个流。
                var ms = new System.IO.MemoryStream();
                var effect = cut ? (int)DragDropEffects.Move : (int)DragDropEffects.Copy;
                ms.Write(BitConverter.GetBytes(effect), 0, 4);
                ms.Position = 0;
                data.SetData("Preferred DropEffect", ms);
                Clipboard.SetDataObject(data);

                OperationLog.Write("clipboard-copy " + paths.Count + " 项 cut=" + cut
                    + " dirs=" + paths.Count(Directory.Exists));
            }
            catch (Exception ex)
            {
                ToastForm.ShowToast("复制到剪贴板失败：" + ShortText(ex.Message), ToastKind.Error, 5000);
            }
        }

        private static bool HasFileDropInClipboard()
        {
            try { return Clipboard.ContainsFileDropList(); }
            catch { return false; }
        }

        /// <summary>从剪贴板粘贴（支持 Explorer / 本程序复制的 CF_HDROP，剪切按 Preferred DropEffect 判断）</summary>
        private void PasteFromClipboard()
        {
            if (string.IsNullOrEmpty(_currentDir) || !Directory.Exists(_currentDir)) return;

            string[]? paths = null;
            bool move = false;
            try
            {
                var data = Clipboard.GetDataObject();
                if (data == null) return;
                paths = data.GetData(DataFormats.FileDrop) as string[];
                if (data.GetData("Preferred DropEffect") is System.IO.MemoryStream ms)
                {
                    ms.Position = 0;
                    var buf = new byte[4];
                    if (ms.Read(buf, 0, 4) == 4)
                        move = (DragDropEffects)BitConverter.ToInt32(buf, 0) == DragDropEffects.Move;
                }
            }
            catch { return; }

            if (paths == null || paths.Length == 0) return;
            OperationLog.Write("paste " + paths.Length + " 项 -> " + _currentDir + " move=" + move
                + " dirs=" + paths.Count(Directory.Exists));
            if (EnqueueFileOperation(paths, _currentDir, move) && move)
            {
                try { Clipboard.Clear(); } catch { }
            }
        }

        /// <summary>复制/移动一组路径到目标目录，使用 Shell 原生操作（带进度、可撤销）</summary>
        private bool RunFileOperation(string[] paths, string targetDir, bool move)
        {
            try
            {
                if (!Directory.Exists(targetDir)) return false;

                string normalizedTarget = targetDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var valid = paths
                    .Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
                    .Where(p =>
                    {
                        var full = Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar);
                        var target = normalizedTarget.TrimEnd(Path.DirectorySeparatorChar);
                        // 不允许把目录复制/移动到自身或自己的子目录
                        return !string.Equals(full, target, StringComparison.OrdinalIgnoreCase)
                               && !target.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                    })
                    .ToArray();
                if (valid.Length == 0) return false;

                var from = string.Join("\0", valid) + "\0\0";
                var to = normalizedTarget + "\0\0";
                var op = new SHFILEOPSTRUCT
                {
                    hwnd = this.Handle,
                    wFunc = move ? FO_MOVE : FO_COPY,
                    pFrom = from,
                    pTo = to,
                    fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR | FOF_SIMPLEPROGRESS
                };

                int ret = SHFileOperation(ref op);
                // 1223 = ERROR_CANCELLED：用户在系统“目标文件夹访问被拒绝”等对话框里点了取消，
                // 不是程序错误，不要弹“文件操作失败”
                if (ret == 1223 || op.fAnyOperationsAborted != 0) return false;
                if (ret != 0)
                {
                    ToastForm.ShowToast("文件操作失败（代码 " + ret + "）", ToastKind.Error, 5000);
                    return false;
                }

                _ = LoadFileListAsync();
                return true;
            }
            catch (Exception ex)
            {
                ToastForm.ShowToast("文件操作失败：" + ShortText(ex.Message), ToastKind.Error, 5000);
                return false;
            }
        }

        // ==================== 搜索 ====================
        /// <summary>打开搜索窗口，结果双击定位到本窗格。</summary>
        private void OpenSearch()
        {
            var form = new FileSearchForm(_currentDir, SelectPath);
            var owner = FindForm();
            if (owner != null) form.Show(owner);
            else form.Show();
        }

        /// <summary>批量重命名选中的文件；目录暂不支持。</summary>
        private void OpenBatchRename()
        {
            var files = GetSelectedFullPaths().Where(File.Exists).ToList();
            if (files.Count == 0)
            {
                ToastForm.ShowToast("请先选择要重命名的文件（暂不支持文件夹）", ToastKind.Warning);
                return;
            }

            using var form = new BatchRenameForm(files);
            form.ShowDialog(FindForm());
            _ = LoadFileListAsync();
        }

        /// <summary>定位到指定文件/目录：必要时先导航，再等列表加载完选中。</summary>
        public void SelectPath(string path)
        {
            if (IsDisposed || string.IsNullOrWhiteSpace(path)) return;

            string full;
            try { full = Path.GetFullPath(path); }
            catch { return; }

            if (Directory.Exists(full))
            {
                if (!string.Equals(_currentDir, full, StringComparison.OrdinalIgnoreCase))
                    NavigateTo(full);
                return;
            }

            var directory = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return;
            if (!string.Equals(_currentDir, directory, StringComparison.OrdinalIgnoreCase))
                NavigateTo(directory);

            int ticks = 0;
            var timer = new System.Windows.Forms.Timer { Interval = 120 };
            timer.Tick += (_, _) =>
            {
                ticks++;
                if (IsDisposed || _lstFiles.IsDisposed)
                {
                    timer.Stop();
                    timer.Dispose();
                    return;
                }

                var found = _lstFiles.Items.Cast<ListViewItem>().FirstOrDefault(i =>
                    i.Tag is FileItemTag tag &&
                    string.Equals(tag.FullName, full, StringComparison.OrdinalIgnoreCase));

                if (found == null && ticks < 40) return;

                timer.Stop();
                timer.Dispose();
                if (found == null) return;

                _lstFiles.SelectedItems.Clear();
                found.Selected = true;
                found.Focused = true;
                found.EnsureVisible();
                _lstFiles.Focus();
            };
            timer.Start();
        }

        // ==================== 传输队列 ====================
        /// <summary>把复制/移动交给共享传输队列后立即返回；同名冲突回到 UI 线程询问。</summary>
        private bool EnqueueFileOperation(string[] paths, string targetDir, bool move)
        {
            OperationLog.Write("enqueue-request " + paths.Length + " 项 -> " + targetDir + " move=" + move);
            if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir))
            {
                OperationLog.Write("enqueue-rejected: 目标目录不存在 " + targetDir);
                return false;
            }

            var validList = new List<string>();
            var blocked = new List<string>();

            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path) || !(File.Exists(path) || Directory.Exists(path)))
                    continue;

                if (FileOperationGuard.WouldRecurse(path, targetDir))
                {
                    blocked.Add(path);
                    continue;
                }

                validList.Add(path);
            }

            if (blocked.Count > 0)
            {
                var names = string.Join("、", blocked
                    .Select(Path.GetFileName)
                    .Where(name => !string.IsNullOrEmpty(name))
                    .Take(3));
                var message = blocked.Count == 1
                    ? $"不能把“{names}”粘贴到它自己或子目录里"
                    : $"不能把选中的 {blocked.Count} 个文件夹粘贴到它自己或子目录里";
                ToastForm.ShowToast(message, ToastKind.Error);
                OperationLog.Write("enqueue-blocked-recursive " + string.Join("; ", blocked));
            }

            if (validList.Count == 0)
            {
                OperationLog.Write("enqueue-rejected: 过滤后没有有效来源");
                return false;
            }

            var valid = validList.ToArray();
            var options = new FileOperationOptions { Conflict = ConflictPolicy.Ask };
            FileOperationQueue.Shared.Enqueue(
                move ? FileOperationKind.Move : FileOperationKind.Copy,
                valid,
                targetDir,
                options,
                AskConflict);
            return true;
        }

        /// <summary>冲突回调：工作线程 → UI 线程弹框；窗口已销毁时按跳过处理。</summary>
        private ConflictAnswer AskConflict(ConflictInfo info)
        {
            OperationLog.Write("conflict-ask " + info.TargetPath);
            if (IsDisposed || !IsHandleCreated)
            {
                OperationLog.Write("conflict-skip: 窗体已释放");
                return new ConflictAnswer(ConflictDecision.Skip);
            }
            try
            {
                return (ConflictAnswer)Invoke(new Func<ConflictAnswer>(
                    () => ConflictDialog.Ask(FindForm(), info)));
            }
            catch
            {
                return new ConflictAnswer(ConflictDecision.Skip);
            }
        }

        /// <summary>任务结束后，若源目录或目标目录就是本窗格，就刷新列表。</summary>
        private void OnSharedJobChanged(object? sender, FileOperationJob job)
        {
            if (job.State is not (FileOperationState.Completed or FileOperationState.Failed)) return;
            if (IsDisposed) return;

            bool affected = string.Equals(job.Destination, _currentDir, StringComparison.OrdinalIgnoreCase)
                || job.Sources.Any(s => string.Equals(
                    Path.GetDirectoryName(s), _currentDir, StringComparison.OrdinalIgnoreCase));
            if (!affected) return;
            OperationLog.Write("job-changed " + job.State + " dest=" + (job.Destination ?? "-"));

            try
            {
                if (IsHandleCreated)
                    BeginInvoke(new Action(() => { if (!IsDisposed) _ = LoadFileListAsync(); }));
            }
            catch
            {
                // 窗口正在关闭
            }
        }

        /// <summary>按默认文件名新建常用文件；.xlsx/.docx 生成可打开的最小文件，重名时提示。</summary>
        private void CreateNewFile(string defaultName)
        {
            if (string.IsNullOrEmpty(_currentDir) || !Directory.Exists(_currentDir)) return;

            if (!NewItemService.TryCreateTypedFile(_currentDir, defaultName, out var path, out var error))
            {
                ToastForm.ShowToast("新建文件失败：" + ShortText(error), ToastKind.Error, 5000);
                return;
            }

            _ = LoadFileListAsync();
            SelectPath(path);
        }

        /// <summary>新建空文件，创建后定位到它。</summary>
        private void CreateNewFile()
        {
            if (string.IsNullOrEmpty(_currentDir) || !Directory.Exists(_currentDir)) return;

            using var dialog = new NewItemDialog(
                "新建文件",
                "文件名（含扩展名，例如 cfg_quest.csv）",
                "新建文件.txt",
                name => NewItemService.Validate(_currentDir, name));

            if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;

            if (!NewItemService.TryCreateTypedFile(_currentDir, dialog.Value, out var path, out var error))
            {
                ToastForm.ShowToast("新建文件失败：" + ShortText(error), ToastKind.Error, 5000);
                return;
            }

            _ = LoadFileListAsync();
            SelectPath(path);
        }

        /// <summary>新建文件夹并进入重命名</summary>
        private async void CreateNewFolder()
        {
            if (string.IsNullOrEmpty(_currentDir) || !Directory.Exists(_currentDir)) return;

            try
            {
                string name = "新建文件夹";
                string path = Path.Combine(_currentDir, name);
                int index = 2;
                while (Directory.Exists(path) || File.Exists(path))
                {
                    name = $"新建文件夹 ({index++})";
                    path = Path.Combine(_currentDir, name);
                }

                Directory.CreateDirectory(path);
                await LoadFileListAsync();

                var item = _lstFiles.Items.Cast<ListViewItem>()
                    .FirstOrDefault(i => string.Equals(i.Text, name, StringComparison.OrdinalIgnoreCase));
                if (item != null)
                {
                    _lstFiles.SelectedItems.Clear();
                    item.Selected = true;
                    item.Focused = true;
                    StartRename();
                }
            }
            catch (Exception ex)
            {
                ToastForm.ShowToast("新建文件夹失败：" + ShortText(ex.Message), ToastKind.Error, 5000);
            }
        }

        /// <summary>复制路径列表到剪贴板</summary>
        private void CopyPathsToClipboard(List<string> paths)
        {
            try
            {
                Clipboard.SetText(string.Join(Environment.NewLine, paths));
            }
            catch { }
        }

        /// <summary>删除选中文件/文件夹（使用系统 Shell API，显示原生进度对话框）</summary>
        private void DeleteFiles(List<string> paths)
        {
            if (paths.Count == 0) return;

            string msg = paths.Count == 1
                ? $"确定要删除 \"{Path.GetFileName(paths[0])}\" 吗？"
                : $"确定要删除选中的 {paths.Count} 个项目吗？";

            var result = AlertForm.ShowConfirm(this.FindForm(), msg, "确认删除", AlertType.Warning);
            if (result != DialogResult.Yes) return;

            try
            {
                // 用 \0 分隔文件路径，最后以 \0\0 结尾
                var fromBuf = string.Join("\0", paths) + "\0\0";

                var fileOp = new SHFILEOPSTRUCT
                {
                    hwnd = this.Handle,
                    wFunc = FO_DELETE,
                    pFrom = fromBuf,
                    fFlags = FOF_ALLOWUNDO | FOF_SIMPLEPROGRESS | FOF_WANTNUKEWARNING
                };

                int ret = SHFileOperation(ref fileOp);
                if (ret != 0)
                {
                    // 用户取消不算错误
                    if (fileOp.fAnyOperationsAborted == 0 && ret != 0x78) // 0x78 = DE_SAMEFILE
                    {
                        // 只提示可能部分失败，不弹错误框干扰用户
                        Debug.WriteLine($"SHFileOperation 返回: {ret}");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"系统删除 API 失败，使用逐文件删除: {ex.Message}");
                // 降级：同步逐文件删除（后台线程避免卡UI）
                Task.Run(() =>
                {
                    foreach (var p in paths)
                    {
                        try
                        {
                            if (Directory.Exists(p))
                                Directory.Delete(p, true);
                            else if (File.Exists(p))
                                File.Delete(p);
                        }
                        catch { }
                    }
                }).ContinueWith(_ =>
                {
                    if (!this.IsDisposed)
                    {
                        try { BeginInvoke(() => RefreshCurrent()); }
                        catch { }
                    }
                });
                return;
            }

            // 完成后刷新
            RefreshCurrent();
        }

        /// <summary>显示备用右键菜单</summary>
        private void ShowFallbackContextMenu(string itemPath)
        {
            try
            {
                if (!File.Exists(itemPath) && !Directory.Exists(itemPath)) return;

                var menu = new ContextMenuStrip { Font = Theme.Body };
                var isDir = Directory.Exists(itemPath);

                // 基本操作
                menu.Items.Add("打开", null, (s, e) => OpenWithShell(itemPath, "open"));
                if (isDir)
                    menu.Items.Add("在资源管理器中打开", null, (s, e) => OpenWithShell(itemPath, "explore"));

                menu.Items.Add("-");
                menu.Items.Add("属性", null, (s, e) =>
                {
                    var info = new SHELLEXECUTEINFO
                    {
                        cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
                        fMask = SEE_MASK_FLAG_NO_UI,
                        hwnd = this.Handle,
                        lpVerb = "properties",
                        lpFile = itemPath,
                        nShow = 1
                    };
                    ShellExecuteEx(ref info);
                });
                menu.Items.Add("复制路径", null, (s, e) => Clipboard.SetText(itemPath));

                // 显示菜单
                menu.Show(Cursor.Position);
            }
            catch
            {
                // 如果备用方法也失败，就什么也不做
            }
        }





        private void OpenWithShell(string filePath, string verb)
        {
            try
            {
                if (this.IsDisposed || !this.IsHandleCreated)
                {
                    return;
                }

                // 如果是文件，使用 UseShellExecute 直接打开，避免 cmd.exe 中间进程锁定目录
                if (File.Exists(filePath))
                {
                    var startInfo = new ProcessStartInfo
                    {
                        FileName = filePath,
                        UseShellExecute = true,
                        Verb = verb
                    };
                    Process.Start(startInfo);
                    return;
                }

                // 如果是文件夹，使用 ShellExecuteEx
                if (Directory.Exists(filePath))
                {
                    var info = new SHELLEXECUTEINFO
                    {
                        cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
                        fMask = SEE_MASK_FLAG_NO_UI,
                        hwnd = this.Handle,
                        lpVerb = verb,
                        lpFile = filePath,
                        nShow = 1
                    };
                    ShellExecuteEx(ref info);
                }
            }
            catch (ObjectDisposedException)
            {
                // 忽略已释放的对象异常
                return;
            }
            catch (Exception ex)
            {
                ToastForm.ShowToast("无法打开：" + ShortText(ex.Message), ToastKind.Error, 5000);
            }
        }

        // ==================== 焦点高亮 ====================
        private static FileBrowserPanel? _focusedPanel = null;

        /// <summary>焦点描边由外层窗格卡片绘制，这里只暴露状态</summary>
        internal bool PaneHasFocus => _focusedPanel == this;

        private void InvalidateFocusRing()
        {
            Invalidate();
            for (Control? c = Parent; c != null; c = c.Parent)
            {
                if (c is TabbedFileBrowserPanel pane)
                {
                    pane.Invalidate();
                    return;
                }
            }
        }

        protected override void OnEnter(EventArgs e)
        {
            base.OnEnter(e);
            var prev = _focusedPanel;
            _focusedPanel = this;
            if (prev != null && prev != this) prev.InvalidateFocusRing();
            InvalidateFocusRing();
        }

        protected override void OnLeave(EventArgs e)
        {
            base.OnLeave(e);
            if (_focusedPanel == this) _focusedPanel = null;
            InvalidateFocusRing();
        }

        private bool IsTextEditing()
        {
            if (_cboPath?.Focused == true || _txtFilter?.Focused == true) return true;
            foreach (Control control in _lstFiles.Controls)
            {
                if (control is TextBoxBase && control.Focused) return true;
            }
            return false;
        }

        // ==================== 键盘快捷键 ====================
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // 任何文本编辑（路径框、过滤框、F2 行内重命名）时，键盘交给输入框，
            // 否则 Delete/F2/Backspace 会误触发文件操作或导航
            if (IsTextEditing())
                return base.ProcessCmdKey(ref msg, keyData);

            // 列表有焦点时直接在 ProcessCmdKey 处理剪贴板，避免个别 ListView 主题/输入法吞掉 KeyDown
            if (_lstFiles.Focused && keyData == (Keys.Control | Keys.C))
            {
                CopyFilesToClipboard(GetSelectedFullPaths(), cut: false);
                return true;
            }
            if (_lstFiles.Focused && keyData == (Keys.Control | Keys.X))
            {
                CopyFilesToClipboard(GetSelectedFullPaths(), cut: true);
                return true;
            }
            if (_lstFiles.Focused && keyData == (Keys.Control | Keys.V))
            {
                PasteFromClipboard();
                return true;
            }

            if (keyData == (Keys.Alt | Keys.Left))
            {
                NavigateBack();
                return true;
            }
            if (keyData == (Keys.Alt | Keys.Right))
            {
                NavigateForward();
                return true;
            }
            if (keyData == Keys.Back)
            {
                GoUp();
                return true;
            }
            if (keyData == Keys.F5)
            {
                RefreshCurrent();
                return true;
            }
            if (keyData == Keys.F2)
            {
                if (_lstFiles.SelectedItems.Count > 1) OpenBatchRename();
                else StartRename();
                return true;
            }
            if (keyData == Keys.Delete)
            {
                var paths = GetSelectedFullPaths();
                if (paths.Count > 0)
                {
                    DeleteFiles(paths);
                    return true;
                }
            }
            if (keyData == (Keys.Control | Keys.A))
            {
                // 全选
                if (_lstFiles.Items.Count > 0)
                {
                    foreach (ListViewItem item in _lstFiles.Items)
                        item.Selected = true;
                }
                return true;
            }
            if (keyData == (Keys.Control | Keys.Shift | Keys.N))
            {
                CreateNewFolder();
                return true;
            }
            if (keyData == (Keys.Control | Keys.Alt | Keys.N))
            {
                CreateNewFile();
                return true;
            }
            if (keyData == (Keys.Control | Keys.F))
            {
                OpenSearch();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void OnListKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.C)
            {
                var paths = GetSelectedFullPaths();
                if (paths.Count > 0)
                {
                    CopyFilesToClipboard(paths, cut: false);
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            }
            else if (e.Control && e.KeyCode == Keys.X)
            {
                var paths = GetSelectedFullPaths();
                if (paths.Count > 0)
                {
                    CopyFilesToClipboard(paths, cut: true);
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            }
            else if (e.Control && e.KeyCode == Keys.V)
            {
                PasteFromClipboard();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        // ==================== 拖拽复制/移动 ====================
        private void OnListItemDrag(object? sender, ItemDragEventArgs e)
        {
            var paths = GetSelectedFullPaths();
            if (paths.Count == 0) return;

            var data = new DataObject();
            data.SetData(DataFormats.FileDrop, paths.ToArray());
            var effect = (ModifierKeys & Keys.Shift) != 0 ? DragDropEffects.Move : DragDropEffects.Copy;
            var ms = new System.IO.MemoryStream();
            ms.Write(BitConverter.GetBytes((int)effect), 0, 4);
            ms.Position = 0;
            data.SetData("Preferred DropEffect", ms);

            var result = DoDragDrop(data, DragDropEffects.Copy | DragDropEffects.Move);
            if (result == DragDropEffects.Move)
                _ = LoadFileListAsync();
        }

        private void OnListDragEnter(object? sender, DragEventArgs e)
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) != true)
            {
                e.Effect = DragDropEffects.None;
                return;
            }
            e.Effect = (ModifierKeys & Keys.Shift) != 0 ? DragDropEffects.Move : DragDropEffects.Copy;
        }

        private void OnListDragOver(object? sender, DragEventArgs e)
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) != true)
            {
                e.Effect = DragDropEffects.None;
                return;
            }
            e.Effect = (ModifierKeys & Keys.Shift) != 0 ? DragDropEffects.Move : DragDropEffects.Copy;
        }

        private void OnListDragDrop(object? sender, DragEventArgs e)
        {
            var paths = e.Data?.GetData(DataFormats.FileDrop) as string[];
            if (paths == null || paths.Length == 0) return;

            string target = _currentDir;
            var point = _lstFiles.PointToClient(new Point(e.X, e.Y));
            var item = _lstFiles.GetItemAt(point.X, point.Y);
            if (item?.Tag is FileItemTag tag && tag.IsDir)
                target = tag.FullName;

            bool move = e.Effect == DragDropEffects.Move;
            OperationLog.Write("drop " + paths.Length + " 项 -> " + target + " move=" + move);
            EnqueueFileOperation(paths, target, move);
        }

        // ==================== F2 重命名 ====================
        private void StartRename()
        {
            if (_lstFiles.SelectedItems.Count == 0) return;
            var item = _lstFiles.SelectedItems[0];
            var tag = item.Tag as FileItemTag;
            if (tag == null) return;

            var tb = new TextBox
            {
                Text = item.Text,
                Bounds = item.Bounds,
                Left = item.Bounds.Left + 18,
                Width = item.Bounds.Width - 20,
                Font = _lstFiles.Font,
                BackColor = _isDark ? _colorDarkBackColor : Color.White,
                ForeColor = _isDark ? _colorDarkTextPrimary : _colorTextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
            };

            void CommitRename(object? s, EventArgs e)
            {
                var newName = tb.Text.Trim();
                if (!string.IsNullOrEmpty(newName) && newName != item.Text)
                {
                    var dir = Path.GetDirectoryName(tag.FullName)!;
                    var newPath = Path.Combine(dir, newName);
                    if (!File.Exists(newPath) && !Directory.Exists(newPath))
                    {
                        try
                        {
                            if (tag.IsDir)
                                Directory.Move(tag.FullName, newPath);
                            else
                                File.Move(tag.FullName, newPath);
                            _ = LoadFileListAsync();
                        }
                        catch (Exception ex)
                        {
                            ToastForm.ShowToast("重命名失败：" + ShortText(ex.Message), ToastKind.Error, 5000);
                        }
                    }
                    else
                    {
                        ToastForm.ShowToast("该名称已存在", ToastKind.Warning);
                    }
                }
                tb.LostFocus -= CommitRename;
                tb.KeyDown -= OnRenameKeyDown;
                tb.Dispose();
            }

            void OnRenameKeyDown(object? s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    CommitRename(tb, EventArgs.Empty);
                    e.SuppressKeyPress = true;
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    tb.LostFocus -= CommitRename;
                    tb.KeyDown -= OnRenameKeyDown;
                    tb.Dispose();
                }
            }

            tb.LostFocus += CommitRename;
            tb.KeyDown += OnRenameKeyDown;
            _lstFiles.Controls.Add(tb);
            tb.Focus();
            tb.SelectAll();
        }

        // ==================== 公共接口 & 状态持久化 ====================
        /// <summary>刷新当前目录（通常用于显示隐藏设置变更后重新加载）</summary>
        public void RefreshCurrentDirectory()
        {
            if (!string.IsNullOrEmpty(_currentDir) && Directory.Exists(_currentDir))
                NavigateTo(_currentDir, restoreFilter: false);
        }

        public void RefreshCurrent()
        {
            RefreshCurrentDirectory();
        }

        /// <summary>构建当前状态的快照</summary>
        public TabPageState GetCurrentState()
        {
            return new TabPageState
            {
                Directory = _currentDir,
                Filter = _filterText,
                ViewMode = (int)_viewMode,
                SortField = (int)_sortField,
                SortDirection = (int)_sortDirection,
            };
        }

        /// <summary>触发状态变更通知，将当前状态写入 AppStateStore（仅更新内存，不持久化到文件）</summary>
        private void SavePanelState()
        {
            try
            {
                var state = GetCurrentState();
                System.Diagnostics.Debug.WriteLine($"SavePanelState: PaneIndex={PaneIndex}, TabIndex={TabIndex}, Filter={state.Filter}");
                // 通过事件通知 TabbedFileBrowserPanel → AppStateStore.SetTabState()
                StateChanged?.Invoke(this, state);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"SavePanelState Error: {ex.Message}");
            }
        }

        /// <summary>强制立即保存当前面板状态</summary>
        public void ForceSaveState()
        {
            // 停止定时器
            _saveDebounceTimer?.Stop();
            _hasUnsavedChanges = false;
            // 立即保存
            SavePanelState();
        }

        protected override void Dispose(bool disposing)
        {
            // 取消 VCS 状态与传输队列事件订阅
            VcsStatusCache.RemoveListener(OnVcsStatusRefreshed);
            FileOperationQueue.Shared.JobChanged -= OnSharedJobChanged;
            AppBackground.Changed -= OnAppBackgroundChanged;
            _listScrollWatcher.ReleaseHandle();

            // 停止定时器并立即保存
            _saveDebounceTimer?.Stop();
            _filterDebounceTimer?.Stop();
            if (_hasUnsavedChanges)
            {
                SavePanelState();
                _hasUnsavedChanges = false;
            }
            if (disposing)
            {
                _filterDebounceTimer?.Dispose();
                _saveDebounceTimer?.Dispose();
                _pathToolTip?.Dispose();
                _imagePreviewTip?.Dispose();
                _breadcrumbRebuildTimer?.Dispose();
                _menuMoreActions?.Dispose();
                _imgList?.Dispose();
                _imgListLarge?.Dispose();
                _lstFiles?.Dispose();
                InvalidateListBack();
            }
            base.Dispose(disposing);
        }
    }

    // ==================== 图片悬停预览提示控件 ====================
    /// <summary>
    /// 图片悬停预览提示控件 — 鼠标放在图片文件上时显示大图预览
    /// </summary>
    public class ImagePreviewToolTip : IDisposable
    {
        private readonly ListView _listView;
        private readonly ToolStripDropDown _dropDown;
        private readonly PictureBox _pictureBox;
        private string? _currentImagePath;
        private CancellationTokenSource? _loadCts;
        private System.Windows.Forms.Timer? _hoverTimer;
        private bool _disposed;

        // 最大预览尺寸
        private const int MaxPreviewWidth = 400;
        private const int MaxPreviewHeight = 400;

        // 常见图片扩展名
        private static readonly HashSet<string> _imageExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tiff", ".tif", ".webp", ".ico", ".wdp"
        };

        /// <summary>判断是否为常见图片文件</summary>
        private static bool IsImageExtension(string filePath)
        {
            var ext = Path.GetExtension(filePath);
            return !string.IsNullOrEmpty(ext) && _imageExtensions.Contains(ext);
        }

        public ImagePreviewToolTip(ListView listView)
        {
            _listView = listView;

            _pictureBox = new PictureBox
            {
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.FromKnownColor(KnownColor.Window),
                BorderStyle = BorderStyle.FixedSingle
            };

            _dropDown = new ToolStripDropDown
            {
                AutoClose = false,
                Padding = Padding.Empty,
                Margin = Padding.Empty,
            };

            var host = new ToolStripControlHost(_pictureBox)
            {
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                AutoSize = false
            };
            _dropDown.Items.Add(host);

            _dropDown.MouseLeave += (s, e) => Hide();
            _listView.MouseLeave += (s, e) => Hide();
            _listView.MouseMove += OnListViewMouseMove;

            _hoverTimer = new System.Windows.Forms.Timer { Interval = 400 };
            _hoverTimer.Tick += OnHoverTimerTick;
        }

        private void OnListViewMouseMove(object? sender, MouseEventArgs e)
        {
            var hit = _listView.HitTest(e.Location);
            var tag = hit.Item?.Tag;
            if (tag != null)
            {
                // 通过反射方式获取 FullName 和 IsDir（避免依赖 FileItemTag 类型）
                var fullName = GetTagProperty(tag, "FullName") as string;
                var isDir = GetTagProperty(tag, "IsDir") as bool? ?? false;
                if (!string.IsNullOrEmpty(fullName) && !isDir && IsImageExtension(fullName))
                {
                    if (fullName != _currentImagePath)
                    {
                        _currentImagePath = fullName;
                        _hoverTimer?.Stop();
                        _hoverTimer?.Start();
                    }
                    return;
                }
            }
            Hide();
        }

        /// <summary>通过反射安全获取 Tag 对象的字段或属性值</summary>
        private static object? GetTagProperty(object tag, string propName)
        {
            try
            {
                // 先查找属性
                var prop = tag.GetType().GetProperty(propName);
                if (prop != null) return prop.GetValue(tag);
                // 再查找字段（FileItemTag 使用公有字段）
                var field = tag.GetType().GetField(propName);
                return field?.GetValue(tag);
            }
            catch
            {
                return null;
            }
        }

        private void OnHoverTimerTick(object? sender, EventArgs e)
        {
            _hoverTimer?.Stop();
            _ = ShowPreviewAsync();
        }

        private async Task ShowPreviewAsync()
        {
            if (string.IsNullOrEmpty(_currentImagePath) || !File.Exists(_currentImagePath))
                return;

            _loadCts?.Cancel();
            _loadCts = new CancellationTokenSource();
            var token = _loadCts.Token;

            try
            {
                var image = await Task.Run(() =>
                {
                    if (token.IsCancellationRequested) return null;
                    try { return Image.FromFile(_currentImagePath); }
                    catch { return null; }
                }, token);

                if (image == null || token.IsCancellationRequested) return;

                int width, height;
                if (image.Width > image.Height)
                {
                    width = Math.Min(image.Width, MaxPreviewWidth);
                    height = image.Height * width / image.Width;
                }
                else
                {
                    height = Math.Min(image.Height, MaxPreviewHeight);
                    width = image.Width * height / image.Height;
                }

                _pictureBox.Size = new Size(width, height);
                _pictureBox.Image = image;

                var host = (ToolStripControlHost)_dropDown.Items[0];
                host.Size = _pictureBox.Size;
                _dropDown.Size = _pictureBox.Size;

                var pos = Cursor.Position;
                pos.Offset(10, 10);

                var screen = Screen.FromPoint(pos).WorkingArea;
                if (pos.X + _dropDown.Width > screen.Right)
                    pos.X = screen.Right - _dropDown.Width - 5;
                if (pos.Y + _dropDown.Height > screen.Bottom)
                    pos.Y = screen.Bottom - _dropDown.Height - 5;

                if (!_disposed && !token.IsCancellationRequested)
                {
                    _dropDown.Show(pos);
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        public void Hide()
        {
            _currentImagePath = null;
            _hoverTimer?.Stop();
            _dropDown.Close();
            _pictureBox.Image?.Dispose();
            _pictureBox.Image = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _hoverTimer?.Dispose();
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _dropDown.Dispose();
            _pictureBox.Dispose();
        }
    }

    // Native 接口定义
    internal static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct CMINVOKECOMMANDINFOEX
        {
            public int cbSize;
            public int fMask;
            public IntPtr hwnd;
            public IntPtr lpVerb;
            public string lpParameters;
            public string lpDirectory;
            public int nShow;
            public int dwHotKey;
            public IntPtr hIcon;
            public string lpTitle;
            public string lpVerbW;
            public string lpParametersW;
            public string lpDirectoryW;
            public string lpTitleW;
            public POINT ptInvoke;
        }

        [ComImport]
        [Guid("000214e4-0000-0000-c000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IContextMenu
        {
            [PreserveSig]
            int QueryContextMenu(
                IntPtr hMenu,
                uint indexMenu,
                uint idCmdFirst,
                uint idCmdLast,
                uint uFlags);

            [PreserveSig]
            int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);

            [PreserveSig]
            int GetCommandString(
                uint idCmd,
                uint uFlags,
                IntPtr pReserved,
                [MarshalAs(UnmanagedType.LPStr)] out string pszName,
                uint cchMax);
        }

        [ComImport]
        [Guid("000214e6-0000-0000-c000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellFolder
        {
            void ParseDisplayName(
                IntPtr hwnd,
                IntPtr pbc,
                [MarshalAs(UnmanagedType.LPWStr)] string pszDisplayName,
                out uint pchEaten,
                out IntPtr ppidl,
                ref uint pdwAttributes);

            void EnumObjects(
                IntPtr hwnd,
                uint grfFlags,
                out IntPtr enumIDList);

            void BindToObject(
                IntPtr pidl,
                IntPtr pbc,
                ref Guid riid,
                out IntPtr ppv);

            void BindToStorage(
                IntPtr pidl,
                IntPtr pbc,
                ref Guid riid,
                out IntPtr ppv);

            void CompareIDs(
                IntPtr lParam,
                IntPtr pidl1,
                IntPtr pidl2);

            void CreateViewObject(
                IntPtr hwndOwner,
                ref Guid riid,
                out IntPtr ppv);

            void GetAttributesOf(
                uint cidl,
                IntPtr apidl,
                ref uint rgfInOut);

            void GetUIObjectOf(
                IntPtr hwndOwner,
                uint cidl,
                IntPtr apidl,
                ref Guid riid,
                IntPtr rgfReserved,
                out IntPtr ppv);

            void GetDisplayNameOf(
                IntPtr pidl,
                uint uFlags,
                out IntPtr pName);

            void SetNameOf(
                IntPtr hwnd,
                IntPtr pidl,
                [MarshalAs(UnmanagedType.LPWStr)] string pszName,
                uint uFlags,
                out IntPtr ppidlOut);
        }
    }
}
