using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 单个文件窗格：页签 + 导航 + 面包屑 + 列表（五种视图）+ 底部过滤 + "···" 菜单。
    /// 1:1 对齐 WinForms 的 TabbedFileBrowserPanel/FileBrowserPanel：每页签独立目录/过滤/视图/排序/前进后退历史。
    /// 列表用 ListView：Details 走 GridView，其余视图切 View=null + ItemTemplate + WrapPanel。
    /// </summary>
    public partial class FilePane : UserControl
    {
        // 视图模式：与 WinForms FileListViewMode 同序（0 Details 1 List 2 SmallIcon 3 LargeIcon 4 Tile）
        private const int ViewDetails = 0, ViewList = 1, ViewSmallIcon = 2, ViewLargeIcon = 3, ViewTile = 4;
        private const int MaxTabCount = 10; // M1.31

        private enum SortField { Name, Size, Date }
        private enum SortDirection { Ascending, Descending }

        /// <summary>列表行数据。Name 为显示名（含 VCS 前缀），RawName 供排序/过滤/比较。</summary>
        private sealed class Entry : INotifyPropertyChanged
        {
            public string RawName { get; set; } = "";

            private string _name = "";
            public string Name
            {
                get => _name;
                set { if (_name == value) return; _name = value; PropertyChanged?.Invoke(this, _nameArgs); }
            }

            public string FullPath { get; set; } = "";
            public bool IsDir { get; set; }
            public DateTime ModifiedAt { get; set; }
            public long Length { get; set; }
            public string Modified { get; set; } = "";
            public string Size { get; set; } = "";
            public ImageSource? Icon { get; set; }
            public ImageSource? Big { get; set; }

            private Brush _nameBrush = Brushes.Transparent;
            public Brush NameBrush
            {
                get => _nameBrush;
                set { if (ReferenceEquals(_nameBrush, value)) return; _nameBrush = value; PropertyChanged?.Invoke(this, _nameBrushArgs); }
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            private static readonly PropertyChangedEventArgs _nameArgs = new(nameof(Name));
            private static readonly PropertyChangedEventArgs _nameBrushArgs = new(nameof(NameBrush));
        }

        private sealed class PaneTab : INotifyPropertyChanged
        {
            public int Index { get; set; }
            public string Directory { get; set; } = "";
            public string Filter { get; set; } = "";
            public int ViewMode { get; set; } = ViewDetails;
            public SortField SortField { get; set; } = SortField.Name;
            public SortDirection SortDir { get; set; } = SortDirection.Ascending;
            public readonly List<string> NavBack = new();
            public readonly List<string> NavForward = new();

            public string Title
            {
                get => string.IsNullOrEmpty(Directory) ? "页签 1" : LeafName(Directory);
            }

            public Visibility Closable { get; private set; } = Visibility.Collapsed; // M1.33c（>1 才可关）

            private bool _isActive;
            public bool IsActive
            {
                get => _isActive;
                set { _isActive = value; Raise(nameof(IsActive)); }
            }

            public void SetClosable(bool canClose) { Closable = canClose ? Visibility.Visible : Visibility.Collapsed; Raise(nameof(Closable)); }
            public void RaiseTitle() => Raise(nameof(Title));

            public event PropertyChangedEventHandler? PropertyChanged;
            private void Raise(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
        }

        private sealed record Crumb(string Name, string Path);

        private readonly ObservableCollection<PaneTab> _tabs = new();
        private readonly ObservableCollection<Entry> _items = new();
        private List<Entry> _allDirs = new();
        private List<Entry> _allFiles = new();

        private SortField _sortField = SortField.Name;
        private SortDirection _sortDir = SortDirection.Ascending;
        private int _viewMode = ViewDetails;
        private string _currentDir = "";

        private System.Windows.Threading.DispatcherTimer? _filterTimer;
        private System.Windows.Threading.DispatcherTimer? _saveTimer;
        private CancellationTokenSource? _loadCts;
        private Task _loadTask = Task.CompletedTask;
        private Style? _detailsContainerStyle;
        private bool _suppressPathEvents;
        private bool _hasUnsavedChanges;

        private PaneTab? Current => _tabs.FirstOrDefault(t => t.IsActive);

        public FilePane()
        {
            InitializeComponent();
            tabs.ItemsSource = _tabs;
            lst.ItemsSource = _items;
            lst.AlternationCount = 0;
            _detailsContainerStyle = lst.ItemContainerStyle;
            Theme.Changed += OnThemeChanged;
            Unloaded += (_, _) => { Theme.Changed -= OnThemeChanged; VcsStatusCache.RemoveListener(OnVcsRefreshed); _loadCts?.Cancel(); };

            // 焦点窗格描边（M1.30b）
            DependencyPropertyDescriptor
                .FromProperty(UIElement.IsKeyboardFocusWithinProperty, typeof(FilePane))!
                .AddValueChanged(this, (_, _) => SetFocusRing(IsKeyboardFocusWithin));
            // 点击窗格任意位置（含列表空白区）都先激活当前窗格，拿到焦点描边；
            // ListView 空白区不一定把键盘焦点交给控件自身，这里兜底。
            PreviewMouseDown += (_, _) =>
            {
                if (!IsKeyboardFocusWithin) Focus();
            };
            lst.SizeChanged += (_, _) => AutofitNameColumn();
            lst.PreviewMouseRightButtonDown += OnListRightButtonDown;
            lst.MouseRightButtonUp += OnListRightButtonUp;
            PreviewKeyDown += OnPaneKeyDown; // M2.44 快捷键（文本编辑时让位）
            Focusable = true;
            VcsStatusCache.AddListener(OnVcsRefreshed);
            BuildPluginBar();
        }

        // ==================== 插件注入（PerPane 作用域） ====================

        /// <summary>
        /// 按当前目录与选中项组装插件上下文。必须在点击时调用而不是注册时——
        /// 窗格的当前目录与选中项随时会变，注册时算好的上下文到点击时可能已经过期。
        /// </summary>
        private Plugins.PluginLaunchContext BuildPluginContext(Plugins.UiSlot slot)
        {
            var selected = new List<string>();
            foreach (var item in lst.SelectedItems)
                if (item is Entry entry) selected.Add(entry.FullPath);
            return new Plugins.PluginLaunchContext
            {
                Slot = slot,
                CurrentDirectory = _currentDir,
                SelectedPaths = selected,
                Owner = Window.GetWindow(this)
            };
        }

        /// <summary>底栏插件按钮区：每窗格一份实例，各自持有自己的上下文。</summary>
        private void BuildPluginBar()
        {
            pluginBar.Children.Clear();
            foreach (var contribution in Plugins.PluginHost.Instance.Contributions(Plugins.UiSlot.PaneBottomButton))
            {
                var btn = new Button
                {
                    Content = contribution.Title,
                    Style = (Style)FindResource("TkButton"),
                    Height = Theme.P.ButtonHeight,
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                if (!string.IsNullOrEmpty(contribution.Tooltip)) btn.ToolTip = contribution.Tooltip;
                var captured = contribution;
                btn.Click += (_, _) =>
                    Plugins.PluginInvoker.Launch(captured, BuildPluginContext(Plugins.UiSlot.PaneBottomButton));
                pluginBar.Children.Add(btn);
            }
        }

        /// <summary>
        /// 往「···」更多菜单里追加插件项。Group 为"工具"时并入现有子菜单，
        /// 其它分组名各自新建子菜单，留空则直接挂在菜单根部。
        /// </summary>
        private void AppendPluginMoreItems(ContextMenu menu, MenuItem toolsMenu)
        {
            var contributions = Plugins.PluginHost.Instance.Contributions(Plugins.UiSlot.PaneMoreMenu);
            if (contributions.Count == 0) return;

            var extraGroups = new Dictionary<string, MenuItem>(StringComparer.OrdinalIgnoreCase);
            bool toolsSeparatorAdded = false;
            bool rootAdded = false;

            foreach (var contribution in contributions)
            {
                if (!Plugins.PluginInvoker.CanShow(contribution, BuildPluginContext(Plugins.UiSlot.PaneMoreMenu)))
                    continue;

                var item = Plugins.PluginInvoker.MakeMenuItem(
                    contribution, () => BuildPluginContext(Plugins.UiSlot.PaneMoreMenu));

                if (string.IsNullOrWhiteSpace(contribution.Group))
                {
                    menu.Items.Add(item);
                    rootAdded = true;
                    continue;
                }

                if (string.Equals(contribution.Group, "工具", StringComparison.OrdinalIgnoreCase))
                {
                    if (!toolsSeparatorAdded)
                    {
                        toolsMenu.Items.Add(new Separator());
                        toolsSeparatorAdded = true;
                    }
                    toolsMenu.Items.Add(item);
                    continue;
                }

                if (!extraGroups.TryGetValue(contribution.Group, out var sub))
                {
                    sub = new MenuItem { Header = contribution.Group };
                    extraGroups[contribution.Group] = sub;
                    menu.Items.Add(sub);
                }
                sub.Items.Add(item);
            }

            if (rootAdded) menu.Items.Add(new Separator());
        }

        private void SetFocusRing(bool on)
        {
            card.SetResourceReference(Border.BorderBrushProperty, on ? "Tk.Accent" : "Tk.Border");
            card.BorderThickness = new Thickness(on ? 2 : 1);
        }

        // M2.43：名称列宽 = 可视宽 − 其余列(130+70) − 纵向滚动条 − 行内边距 − 余量，下限 100（仅 Details）。
        // 不预留滚动条/内边距会让三列总和略超视口，从而出现本不该有的横向滚动条。
        private void AutofitNameColumn()
        {
            if (_viewMode != ViewDetails) return;
            double reserve = SystemParameters.VerticalScrollBarWidth + 16; // 滚动条 + 行左右内边距(6+6) + 边框余量
            colName.Width = Math.Max(100, lst.ActualWidth - 200 - reserve);
        }

        // ==================== 页签恢复 / 状态 ====================

        public void Restore(int paneIndex, string fallbackDirectory)
        {
            _paneIndex = paneIndex;
            int count = Math.Clamp(AppStateStore.GetPaneTabCount(paneIndex), 1, MaxTabCount);
            for (int i = 0; i < count; i++)
            {
                var st = AppStateStore.GetTabState(paneIndex, i);
                string dir = st.Directory;
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) dir = fallbackDirectory;
                var tab = NewTab(dir);
                tab.Filter = st.Filter;
                tab.ViewMode = Math.Clamp(st.ViewMode, ViewDetails, ViewTile);
                tab.SortField = (SortField)Math.Clamp(st.SortField, 0, 2);
                tab.SortDir = (SortDirection)Math.Clamp(st.SortDirection, 0, 1);
            }
            if (_tabs.Count == 0) { RefreshTabChrome(); return; }
            int active = Math.Clamp(AppStateStore.GetPaneActiveTab(paneIndex), 0, _tabs.Count - 1);
            Activate(_tabs[active]);
        }

        public void OpenDirectory(string path)
        {
            if (!Directory.Exists(path)) return;
            if (Current == null) { var t = NewTab(path); Activate(t); }
            else Navigate(path);
        }

        private PaneTab NewTab(string directory)
        {
            var tab = new PaneTab { Index = _tabs.Count, Directory = directory };
            _tabs.Add(tab);
            RefreshTabChrome();
            return tab;
        }

        // M1.31：达上限不新增。
        private void OnTabAdd(object sender, RoutedEventArgs e)
        {
            if (_tabs.Count >= MaxTabCount) return;
            var tab = NewTab(Current?.Directory ?? "C:\\");
            Activate(tab);
        }

        private void RefreshTabChrome()
        {
            for (int i = 0; i < _tabs.Count; i++) _tabs[i].Index = i;
            bool canClose = _tabs.Count > 1;
            foreach (var t in _tabs) t.SetClosable(canClose);
            btnTabAdd.IsEnabled = _tabs.Count < MaxTabCount;
            btnTabAdd.ToolTip = _tabs.Count >= MaxTabCount ? "已达到页签上限（10个）" : "新建页签";
        }

        private static string LeafName(string path)
        {
            // 根目录（C:\）保留盘符显示（M1.33b）
            var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmed.Length == 2 && trimmed[1] == ':') return path;
            int idx = trimmed.LastIndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });
            return idx >= 0 && idx < trimmed.Length - 1 ? trimmed.Substring(idx + 1) : trimmed;
        }

        // 切换页签：先把当前页签的实时状态存回，再载入目标页签状态（每页签独立）。
        private void Activate(PaneTab tab)
        {
            StashCurrentTab();
            foreach (var t in _tabs) t.IsActive = ReferenceEquals(t, tab);
            _sortField = tab.SortField;
            _sortDir = tab.SortDir;
            _suppressPathEvents = true;
            txtFilter.Text = tab.Filter;
            _suppressPathEvents = false;
            SetViewMode(tab.ViewMode, repopulate: false);
            _currentDir = tab.Directory;
            Navigate(tab.Directory, pushHistory: false);
        }

        private void StashCurrentTab()
        {
            var cur = Current;
            if (cur == null) return;
            cur.Filter = txtFilter.Text;
            cur.ViewMode = _viewMode;
            cur.SortField = _sortField;
            cur.SortDir = _sortDir;
        }

        private void OnTabClick(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is int idx && idx < _tabs.Count) Activate(_tabs[idx]);
        }

        private void OnTabClose(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if ((sender as FrameworkElement)?.Tag is not int idx || idx >= _tabs.Count) return;
            if (_tabs.Count <= 1) return; // 始终保留至少 1 个
            var tab = _tabs[idx];
            bool wasActive = tab.IsActive;
            _tabs.RemoveAt(idx);
            RefreshTabChrome();
            if (wasActive) Activate(_tabs[Math.Min(idx, _tabs.Count - 1)]);
        }

        // ==================== 导航 ====================

        private void Navigate(string directory) => Navigate(directory, pushHistory: true);

        private void Navigate(string directory, bool pushHistory)
        {
            if (string.IsNullOrEmpty(directory)) { ClearList(); return; }
            try { directory = Path.GetFullPath(directory); } catch { }
            if (!Directory.Exists(directory))
            {
                Toast.ShowToast("无法访问：目录不存在 " + Toast.Shorten(directory), ToastKind.Error, 5000);
                return;
            }
            // 保留根目录尾斜杠
            var trimmed = directory.TrimEnd(Path.DirectorySeparatorChar);
            if (trimmed.Length == 2 && trimmed[1] == ':') trimmed += Path.DirectorySeparatorChar;

            var tab = Current;
            if (tab != null)
            {
                // M2.22：先清旧目录 VCS 缓存
                if (!string.IsNullOrEmpty(_currentDir) &&
                    !string.Equals(_currentDir, trimmed, StringComparison.OrdinalIgnoreCase))
                    VcsStatusCache.Invalidate(_currentDir);

                if (pushHistory && !string.IsNullOrEmpty(_currentDir)
                    && !string.Equals(_currentDir, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    tab.NavBack.Add(_currentDir);
                    tab.NavForward.Clear();
                }
                tab.Directory = trimmed;
                tab.RaiseTitle();
            }

            _currentDir = trimmed;
            CsvSettings.AddRecentPath(trimmed); // M2.22

            _suppressPathEvents = true;
            cmbPath.Text = trimmed;
            _suppressPathEvents = false;
            RefreshCrumbs(trimmed);
            MarkUnsaved(); // M2.11 导航即待保存
            _loadTask = LoadFileListAsync();
            UpdateColumnHeaders();
        }

        private void OnBack(object sender, RoutedEventArgs e) => NavigateBack();
        private void OnForward(object sender, RoutedEventArgs e) => NavigateForward();

        private void NavigateBack()
        {
            var tab = Current;
            if (tab == null || tab.NavBack.Count == 0) return;
            var target = tab.NavBack[^1];
            tab.NavBack.RemoveAt(tab.NavBack.Count - 1);
            if (!string.IsNullOrEmpty(_currentDir)) tab.NavForward.Add(_currentDir);
            Navigate(target, pushHistory: false);
        }

        private void NavigateForward()
        {
            var tab = Current;
            if (tab == null || tab.NavForward.Count == 0) return;
            var target = tab.NavForward[^1];
            tab.NavForward.RemoveAt(tab.NavForward.Count - 1);
            if (!string.IsNullOrEmpty(_currentDir)) tab.NavBack.Add(_currentDir);
            Navigate(target, pushHistory: false);
        }

        private void OnUp(object sender, RoutedEventArgs e)
        {
            try
            {
                var parent = Directory.GetParent(_currentDir);
                if (parent != null) Navigate(parent.FullName);
            }
            catch { }
        }

        /// <summary>启动首屏等待当前导航的目录列表加载完成（WinForms InitializeDeferredAsync 对齐）。</summary>
        public Task WaitForLoadAsync() => _loadTask;

        private void ClearList()
        {
            _allDirs.Clear(); _allFiles.Clear(); _items.Clear();
            txtDirs.Text = "文件夹: 0"; txtFiles.Text = "文件: 0";
        }

        // ==================== 异步加载 + 取消（M2.12） ====================

        private async Task LoadFileListAsync()
        {
            _loadCts?.Cancel();
            _loadCts = new CancellationTokenSource();
            var token = _loadCts.Token;
            loadingMask.Visibility = Visibility.Visible;

            var dir = _currentDir;
            var showHidden = CsvSettings.ShowHiddenFiles;

            List<Entry> dirs = new(), files = new();
            try
            {
                await Task.Run(() =>
                {
                    if (token.IsCancellationRequested) return;
                    try
                    {
                        foreach (var d in Directory.GetDirectories(dir))
                        {
                            if (token.IsCancellationRequested) return;
                            if (!showHidden) { try { if ((File.GetAttributes(d) & FileAttributes.Hidden) == FileAttributes.Hidden) continue; } catch { } }
                            try { dirs.Add(MakeEntry(d, Path.GetFileName(d), true, DateTime.Now, 0)); } catch { }
                        }
                    }
                    catch (UnauthorizedAccessException) { }
                }, token);
                if (token.IsCancellationRequested) return;

                await Task.Run(() =>
                {
                    if (token.IsCancellationRequested) return;
                    try
                    {
                        foreach (var f in Directory.GetFiles(dir))
                        {
                            if (token.IsCancellationRequested) return;
                            if (!showHidden) { try { if ((File.GetAttributes(f) & FileAttributes.Hidden) == FileAttributes.Hidden) continue; } catch { } }
                            try
                            {
                                var fi = new FileInfo(f);
                                files.Add(MakeEntry(f, fi.Name, false, SafeWrite(fi), SafeLength(fi)));
                            }
                            catch { }
                        }
                    }
                    catch (UnauthorizedAccessException) { }
                }, token);
                if (token.IsCancellationRequested) return;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                Toast.ShowToast("读取目录失败: " + Toast.Shorten(ex.Message), ToastKind.Error);
                loadingMask.Visibility = Visibility.Collapsed;
                return;
            }

            if (token.IsCancellationRequested) return;

            // 目录始终按名称自然排序（不受排序字段影响，对齐 WinForms SortDirectories）
            var nameAsc = new NaturalStringComparer(SortOrder.Ascending);
            dirs.Sort((a, b) => _sortDir == SortDirection.Descending
                ? nameAsc.Compare(b.RawName, a.RawName) : nameAsc.Compare(a.RawName, b.RawName));
            SortFiles(files);

            _allDirs = dirs;
            _allFiles = files;
            Repopulate();
            loadingMask.Visibility = Visibility.Collapsed;

            // 异步刷 VCS（缓存命中立即回，否则后台完成后事件回来）
            if (!string.IsNullOrEmpty(_currentDir)) VcsStatusCache.GetOrRefresh(_currentDir);
        }

        private static DateTime SafeWrite(FileInfo fi) { try { return fi.LastWriteTime; } catch { return DateTime.Now; } }

        private static long SafeLength(FileInfo fi) { try { return fi.Length; } catch { return 0; } }

        private Entry MakeEntry(string full, string name, bool isDir, DateTime mtime, long len)
        {
            var e = new Entry
            {
                RawName = name,
                Name = name,
                FullPath = full,
                IsDir = isDir,
                ModifiedAt = mtime,
                Length = len,
                Icon = ShellImages.Small(full, isDir),
            };
            if (!isDir) { e.Modified = mtime.ToString("yyyy-MM-dd HH:mm"); e.Size = len > 0 ? HumanSize(len) : ""; }
            // Details/List/SmallIcon 用 Icon；大图标/平铺 Repopulate 里填 Big
            return e;
        }

        // M2.40：<1024→"N B"；<1MB→F1 KB；<1GB→F1 MB；否则 F2 GB。
        private static string HumanSize(long bytes) => bytes switch
        {
            < 1024 => bytes + " B",
            < 1024 * 1024 => (bytes / 1024.0).ToString("F1") + " KB",
            < 1024L * 1024 * 1024 => (bytes / 1024.0 / 1024.0).ToString("F1") + " MB",
            _ => (bytes / 1024.0 / 1024.0 / 1024.0).ToString("F2") + " GB"
        };

        private void SortFiles(List<Entry> files)
        {
            var cmp = new NaturalStringComparer(SortOrder.Ascending);
            int dir = _sortDir == SortDirection.Ascending ? 1 : -1;
            switch (_sortField)
            {
                case SortField.Size:
                    files.Sort((a, b) => { int r = a.Length.CompareTo(b.Length); return r == 0 ? cmp.Compare(a.RawName, b.RawName) : r * dir; });
                    break;
                case SortField.Date:
                    files.Sort((a, b) => { int r = a.ModifiedAt.CompareTo(b.ModifiedAt); return r == 0 ? cmp.Compare(a.RawName, b.RawName) : r * dir; });
                    break;
                default:
                    files.Sort((a, b) => cmp.Compare(a.RawName, b.RawName) * dir);
                    break;
            }
        }

        // 过滤 + 填充（视图/排序/过滤变化都走这里，不重新枚举）
        private void Repopulate()
        {
            _items.Clear();
            int dirCount = 0, fileCount = 0;
            foreach (var e in _allDirs) if (MatchFilter(e.RawName)) { Prep(e); _items.Add(e); dirCount++; }
            foreach (var e in _allFiles) if (MatchFilter(e.RawName)) { Prep(e); _items.Add(e); fileCount++; }
            txtDirs.Text = "文件夹: " + dirCount;
            txtFiles.Text = "文件: " + fileCount;
        }

        private void Prep(Entry e)
        {
            PrepVcs(e);
            if (NeedsBig) e.Big = ShellImages.Large(e.FullPath, e.IsDir) ?? e.Icon;
            else e.Big = e.Icon;
        }

        /// <summary>只刷 VCS 前缀与颜色（不碰图标）：状态回调走这条，避免整表 Clear+重加造成闪烁与选中/滚动丢失。</summary>
        private void PrepVcs(Entry e)
        {
            if (!e.IsDir)
            {
                var st = VcsStatusCache.GetFileStatus(e.FullPath);
                var prefix = VcsStatusCache.GetStatusPrefix(st);
                e.Name = string.IsNullOrEmpty(prefix) ? e.RawName : prefix + e.RawName;
                e.NameBrush = st != FileVcsStatus.Normal
                    ? BrushOf(Theme.ReadableOnSurfaces(Theme.Signal(ToColor(VcsStatusCache.GetStatusColor(st)))))
                    : TableBrush(e.RawName);
            }
            else
            {
                e.Name = e.RawName;
                e.NameBrush = BrushOf(Theme.P.Text);
            }
        }
        private bool NeedsBig => _viewMode == ViewLargeIcon || _viewMode == ViewTile;

        // 表文件用 Link 色（可点开），其余正文色
        private Brush TableBrush(string name)
        {
            var ext = Path.GetExtension(name).ToLowerInvariant();
            return BrushOf(ext is ".csv" or ".xlsx" or ".xls" or ".xlsm" ? Theme.P.Link : Theme.P.Text);
        }

        private static Color ToColor(System.Drawing.Color c) => Color.FromArgb(c.A, c.R, c.G, c.B);

        // 同色共用一个冻结画刷：每次重算都新建 SolidColorBrush 会让绑定看到"值变了"，整列重绘一次
        private static readonly Dictionary<Color, SolidColorBrush> _brushCache = new();
        private static SolidColorBrush BrushOf(Color c)
        {
            if (!_brushCache.TryGetValue(c, out var b))
            {
                b = new SolidColorBrush(c);
                b.Freeze();
                _brushCache[c] = b;
            }
            return b;
        }

        // ==================== 过滤逻辑（M2.10，与 WinForms FilterItems/MatchTerm 逐字一致，无 3 字门槛） ====================

        private string FilterNow => txtFilter.Text;
        private bool MatchFilter(string name) => FilterMatcher.Match(name, FilterNow);

        private static class FilterMatcher
        {
            public static bool Match(string name, string raw)
            {
                var filter = (raw ?? "").Trim();
                if (filter.Length == 0) return true;
                filter = filter.Replace("||", " | ").Replace("&&", " & ");
                if (filter.Contains('|'))
                {
                    var terms = filter.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    return terms.Any(t => MatchTerm(name, t));
                }
                if (filter.Contains('&'))
                {
                    var terms = filter.Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    return terms.All(t => MatchTerm(name, t));
                }
                return MatchTerm(name, filter);
            }

            private static bool MatchTerm(string name, string term)
            {
                bool lead = term.Length > 0 && term[0] == '*';
                bool trail = term.Length > (lead ? 1 : 0) && term[term.Length - 1] == '*';
                var core = term[(lead ? 1 : 0)..(trail ? term.Length - 1 : term.Length)];
                if (core.Length == 0) return true;
                if (trail && !lead) return name.StartsWith(core, StringComparison.OrdinalIgnoreCase);
                if (lead && !trail) return name.EndsWith(core, StringComparison.OrdinalIgnoreCase);
                return name.Contains(core, StringComparison.OrdinalIgnoreCase);
            }
        }

        // M2.11：过滤 300ms 防抖 + 记入待保存。
        private void OnFilterChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressPathEvents) return;
            MarkUnsaved();
            _filterTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _filterTimer.Tick -= OnFilterTick;
            _filterTimer.Tick += OnFilterTick;
            _filterTimer.Stop();
            _filterTimer.Start();
        }

        private void OnFilterTick(object? sender, EventArgs e)
        {
            _filterTimer?.Stop();
            Repopulate();
            var t = Current; if (t != null) t.Filter = txtFilter.Text;
        }

        private void OnPaneKeyDown(object sender, KeyEventArgs e)
        {
            // M2.44 文本编辑（路径框/过滤框/重命名框）时让位给输入框
            if (IsTextEditing()) return;

            var mods = Keyboard.Modifiers;
            if (mods == ModifierKeys.Control)
            {
                switch (e.Key)
                {
                    case Key.C: CopySelection(false); e.Handled = true; return;
                    case Key.X: CopySelection(true); e.Handled = true; return;
                    case Key.V: PasteFromClipboard(); e.Handled = true; return;
                    case Key.A: SelectAll(); e.Handled = true; return;
                    case Key.F: OpenSearch(); e.Handled = true; return;
                    case Key.N when (mods & ModifierKeys.Shift) != 0: NewFolder(); e.Handled = true; return;
                    case Key.N when (mods & ModifierKeys.Alt) != 0: NewFilePrompt(); e.Handled = true; return;
                }
            }
            else if (mods == ModifierKeys.Alt)
            {
                if (e.Key == Key.Left) { NavigateBack(); e.Handled = true; return; }
                if (e.Key == Key.Right) { NavigateForward(); e.Handled = true; return; }
            }
            else if (mods == ModifierKeys.None)
            {
                switch (e.Key)
                {
                    case Key.Back: OnUp(sender, e); e.Handled = true; return;
                    case Key.F5: RefreshCurrent(); e.Handled = true; return;
                    case Key.F2:
                        if (lst.SelectedItems.Count > 1) OpenBatchRename(); else StartRename();
                        e.Handled = true; return;
                    case Key.Delete: DeleteSelected(); e.Handled = true; return;
                }
            }
        }

        private bool IsTextEditing()
        {
            var f = Keyboard.FocusedElement;
            return f is TextBox || f is ComboBox || (f is DependencyObject d && txtRename.IsKeyboardFocusWithin);
        }

        private void SelectAll()
        {
            lst.SelectAll();
            lst.Focus();
        }

        private void OnListKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                switch (e.Key)
                {
                    case Key.C: CopySelection(false); e.Handled = true; break;
                    case Key.X: CopySelection(true); e.Handled = true; break;
                    case Key.V: PasteFromClipboard(); e.Handled = true; break;
                }
            }
        }

        // ==================== 视图模式（M2.2） ====================

        private void SetViewMode(int mode, bool repopulate = true)
        {
            _viewMode = Math.Clamp(mode, ViewDetails, ViewTile);
            if (_viewMode == ViewDetails)
            {
                lst.View = DetailsView;
                lst.ItemTemplate = null;
                lst.ItemsPanel = (ItemsPanelTemplate)FindResource("VirtualStack");
                lst.ItemContainerStyle = _detailsContainerStyle;
                lst.AlternationCount = 0;
                ScrollViewer.SetHorizontalScrollBarVisibility(lst, ScrollBarVisibility.Auto);
                ScrollViewer.SetVerticalScrollBarVisibility(lst, ScrollBarVisibility.Auto);
            }
            else
            {
                lst.View = null;
                lst.ItemTemplate = (DataTemplate)FindResource(_viewMode switch
                {
                    ViewList => "ListCell",
                    ViewSmallIcon => "SmallIconCell",
                    ViewLargeIcon => "LargeIconCell",
                    _ => "TileCell"
                });
                // 换行优先：宽度钉死为视口宽，WrapPanel 才会折行成多行，从而用「纵向」滚动条
                lst.ItemsPanel = (ItemsPanelTemplate)FindResource("WrapHorizontal");
                lst.ItemContainerStyle = (Style)FindResource("TkIconItem");
                lst.AlternationCount = 0;
                ScrollViewer.SetHorizontalScrollBarVisibility(lst, ScrollBarVisibility.Disabled);
                ScrollViewer.SetVerticalScrollBarVisibility(lst, ScrollBarVisibility.Auto);
            }
            if (repopulate) Repopulate();
            AutofitNameColumn();
        }

        // ==================== 排序列头（M2.6/M2.7） ====================

        private void OnColumnHeaderClick(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not string tag) return;
            var field = tag switch { "Date" => SortField.Date, "Size" => SortField.Size, _ => SortField.Name };
            if (field == _sortField) _sortDir = _sortDir == SortDirection.Ascending ? SortDirection.Descending : SortDirection.Ascending;
            else { _sortField = field; _sortDir = SortDirection.Ascending; }
            var t = Current; if (t != null) { t.SortField = _sortField; t.SortDir = _sortDir; }
            SortFiles(_allFiles);
            Repopulate();
            UpdateColumnHeaders();
            MarkUnsaved();
        }

        private void UpdateColumnHeaders()
        {
            if (lst.View != DetailsView) return;
            string arrow = _sortDir == SortDirection.Ascending ? " ▲" : " ▼";
            hdrName.Content = _sortField == SortField.Name ? "名称" + arrow : "名称";
            hdrDate.Content = _sortField == SortField.Date ? "修改日期" + arrow : "修改日期";
            hdrSize.Content = _sortField == SortField.Size ? "大小" + arrow : "大小";
        }

        // ==================== 面包屑（M3.13 深度过大折叠中段为下拉） ====================

        private void RefreshCrumbs(string directory)
        {
            var list = new List<Crumb>();
            string root = Path.GetPathRoot(directory) ?? "";
            list.Add(new Crumb(LeafName(root), root));
            string rest = directory.Length > root.Length ? directory.Substring(root.Length) : "";
            var parts = rest.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            string cur = root;
            foreach (var p in parts) { cur = Path.Combine(cur, p); list.Add(new Crumb(p, cur)); }

            // 深度过大（>6 段）时折叠中段为一枚 "…"，点击展开全部（功能对齐，不做逐像素宽度算法）
            if (list.Count > 6)
            {
                var shown = new List<Crumb> { list[0], new Crumb("…", "##ellipsis##") };
                shown.AddRange(list.Skip(list.Count - 4));
                crumbs.ItemsSource = shown;
                _foldedHidden = list.GetRange(1, list.Count - 5);
            }
            else
            {
                crumbs.ItemsSource = list;
                _foldedHidden = null;
            }
        }

        private List<Crumb>? _foldedHidden;

        private void OnCrumbClick(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not string path) return;
            if (path == "##ellipsis##") { ShowFoldedMenu((Button)sender); return; }
            Navigate(path);
        }

        private void ShowFoldedMenu(Button anchor)
        {
            if (_foldedHidden == null) return;
            var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var c in _foldedHidden) { var p = c.Path; menu.Items.Add(MenuItem(c.Name, () => { if (Directory.Exists(p)) Navigate(p); })); }
            menu.IsOpen = true;
        }

        // ==================== 路径下拉（M3.11/M3.12） ====================

        private void OnPathDropDownOpened(object sender, EventArgs e)
        {
            _suppressPathEvents = true;
            cmbPath.Items.Clear();
            foreach (var drive in DriveInfo.GetDrives())
                if (SafeReady(drive)) cmbPath.Items.Add(drive.RootDirectory.FullName);
            cmbPath.Items.Add(new Separator());
            foreach (var p in CsvSettings.GetRecentPaths())
                if (Directory.Exists(p) && !cmbPath.Items.OfType<string>().Contains(p))
                    cmbPath.Items.Add(p);
            _suppressPathEvents = false;
        }

        private static bool SafeReady(DriveInfo d) { try { return d.IsReady; } catch { return false; } }

        private void OnPathSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressPathEvents) return;
            if (cmbPath.SelectedItem is string s && !string.IsNullOrEmpty(s) && Directory.Exists(s))
                Navigate(s);
        }

        private void OnPathKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            var input = cmbPath.Text.Trim();
            if (string.IsNullOrEmpty(input)) return;
            if (!Path.IsPathRooted(input) && !string.IsNullOrEmpty(_currentDir)) input = Path.Combine(_currentDir, input);
            Navigate(input);
        }

        // ==================== 主题 / VCS 刷新 ====================

        private void OnThemeChanged() => RefreshVcsDecorations();

        private void OnVcsRefreshed(object? sender, VcsDirectoryStatus status)
        {
            if (!string.Equals(status.DirectoryPath, _currentDir, StringComparison.OrdinalIgnoreCase)) return;
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => OnVcsRefreshed(sender, status)); return; }
            RefreshVcsDecorations();
        }

        /// <summary>
        /// 就地刷已显示条目的前缀/颜色（口径同 WinForms FileBrowserPanel.OnVcsStatusRefreshed）。
        /// 这里以前是 Repopulate()：Clear+逐条重加会让 ListView 整列重建，表现为状态一刷新列表就闪一下，
        /// 选中项和滚动位置也会跟着丢。
        /// </summary>
        private void RefreshVcsDecorations()
        {
            foreach (var e in _items) PrepVcs(e);
        }

        // ==================== 双击 / 打开（M2.21/M2.30） ====================

        private void OnItemActivate(object sender, MouseButtonEventArgs e)
        {
            // 只有真正双击在列表项上才打开；双击空白区域不能把当前选中项当成命中项打开
            if (e.OriginalSource is not DependencyObject src) return;
            if (ItemsControl.ContainerFromElement(lst, src) is not ListViewItem) return;
            if (lst.SelectedItem is not Entry entry) return;
            if (entry.IsDir) { Navigate(entry.FullPath); return; }
            OpenWithShell(entry.FullPath, "open");
        }

        private void OpenWithShell(string path, string verb)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = path, UseShellExecute = true, Verb = verb
                });
            }
            catch (Exception ex) { Toast.ShowToast("无法打开：" + Toast.Shorten(ex.Message), ToastKind.Error, 5000); }
        }

        // ==================== 右键菜单与文件操作（M2.14/M2.19/M2.23–M2.32） ====================

        private void OnListRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (IsInColumnHeader(e.OriginalSource as DependencyObject)) return; // 列头不改选择
            var item = ItemsControl.ContainerFromElement(lst, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item == null) return; // 空白处，交给 Up 清空并弹目录菜单
            if (!item.IsSelected) { lst.SelectedItems.Clear(); item.IsSelected = true; }
        }

        // 系统原生右键菜单：单项 / 空白处（当前目录）/ 列头（当前目录）→ 原生；多选 → 内置菜单（对齐 WinForms）。
        private void OnListRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            var win = Window.GetWindow(this);
            if (IsInColumnHeader(e.OriginalSource as DependencyObject))
            {
                if (!string.IsNullOrEmpty(_currentDir)) ShellContextMenu.ShowAtCursor(win, _currentDir);
                return;
            }
            var item = ItemsControl.ContainerFromElement(lst, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item == null)
            {
                lst.SelectedItems.Clear();
                if (!string.IsNullOrEmpty(_currentDir)) ShellContextMenu.ShowAtCursor(win, _currentDir);
                return;
            }
            var sel = SelectedEntries();
            if (sel.Count == 1) ShellContextMenu.ShowAtCursor(win, sel[0].FullPath);
            else if (sel.Count > 1) ShowMultiContextMenu();
        }

        private static bool IsInColumnHeader(DependencyObject? src)
        {
            while (src != null && src is not ListView)
            {
                if (src is GridViewColumnHeader) return true;
                src = VisualTreeHelper.GetParent(src);
            }
            return false;
        }

        private List<Entry> SelectedEntries() => lst.SelectedItems.OfType<Entry>().ToList();
        private List<string> SelectedPaths() => SelectedEntries().Select(x => x.FullPath).ToList();

        // M2.19 多选菜单序：复制 → 剪切 → 粘贴 → ─ → 删除 → ─ → 复制路径 → 新建文件夹
        private void ShowMultiContextMenu()
        {
            var menu = new ContextMenu();
            var sel = SelectedEntries();
            menu.Items.Add(MenuItem("复制", () => CopySelection(false), sel.Count > 0));
            menu.Items.Add(MenuItem("剪切", () => CopySelection(true), sel.Count > 0));
            menu.Items.Add(MenuItem("粘贴", PasteFromClipboard, HasFileDropInClipboard()));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("删除", DeleteSelected, sel.Count > 0));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("复制路径", () => CopyPaths(sel), sel.Count > 0));
            menu.Items.Add(MenuItem("新建文件夹", NewFolder));

            // 单项与空白处的右键走的是 Windows 原生 shell 菜单，插件项注不进去；
            // 只有多选时的这个内置菜单能承载 PaneContextMenu 贡献。
            foreach (var contribution in Plugins.PluginHost.Instance.Contributions(Plugins.UiSlot.PaneContextMenu))
            {
                if (!Plugins.PluginInvoker.CanShow(contribution, BuildPluginContext(Plugins.UiSlot.PaneContextMenu)))
                    continue;
                menu.Items.Add(Plugins.PluginInvoker.MakeMenuItem(
                    contribution, () => BuildPluginContext(Plugins.UiSlot.PaneContextMenu)));
            }

            menu.PlacementTarget = lst;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        private static MenuItem MenuItem(string header, Action run, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => run();
            return mi;
        }

        private void ActivateEntry(Entry entry)
        {
            if (entry.IsDir) Navigate(entry.FullPath);
            else OpenWithShell(entry.FullPath, "open");
        }

        private void CopySelection(bool cut)
        {
            var sel = SelectedEntries();
            if (sel.Count == 0) return;
            try
            {
                var sc = new System.Collections.Specialized.StringCollection();
                foreach (var e in sel) sc.Add(e.FullPath);
                var data = new System.Windows.DataObject();
                data.SetFileDropList(sc);
                var ms = new System.IO.MemoryStream();
                ms.Write(new byte[] { (byte)(cut ? 2 : 1), 0, 0, 0 }, 0, 4);
                ms.Position = 0;
                data.SetData("Preferred DropEffect", ms);
                Clipboard.SetDataObject(data, true);
                OperationLog.Write("clipboard-copy " + sel.Count + " 项 cut=" + cut);
            }
            catch (Exception ex) { Toast.ShowToast("复制失败：" + Toast.Shorten(ex.Message), ToastKind.Error, 5000); }
        }

        private static bool HasFileDropInClipboard() { try { return Clipboard.ContainsFileDropList(); } catch { return false; } }

        private void PasteFromClipboard()
        {
            if (string.IsNullOrEmpty(_currentDir)) return;
            string[] paths; bool move = false;
            try
            {
                var data = Clipboard.GetDataObject();
                if (data == null || !data.GetDataPresent(DataFormats.FileDrop)) return;
                paths = (string[])data.GetData(DataFormats.FileDrop)!;
                if (data.GetDataPresent("Preferred DropEffect") && data.GetData("Preferred DropEffect") is System.IO.Stream s)
                {
                    var b = new byte[4]; s.Read(b, 0, 4); move = (b[0] & 2) != 0;
                }
            }
            catch (Exception ex) { Toast.ShowToast("读取剪贴板失败：" + Toast.Shorten(ex.Message), ToastKind.Error, 5000); return; }
            if (paths.Length == 0) return;
            if (EnqueueFileOperation(paths, _currentDir, move) && move) { try { Clipboard.Clear(); } catch { } }
        }

        private bool EnqueueFileOperation(string[] paths, string targetDir, bool move)
        {
            var valid = new List<string>(); var blocked = new List<string>();
            foreach (var p in paths)
            {
                if (string.IsNullOrWhiteSpace(p) || !(File.Exists(p) || Directory.Exists(p))) continue;
                if (FileOperationGuard.WouldRecurse(p, targetDir)) blocked.Add(p); else valid.Add(p);
            }
            if (blocked.Count > 0)
            {
                var names = string.Join("、", blocked.Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n)).Take(3));
                string msg = blocked.Count == 1
                    ? $"不能把“{names}”粘贴到它自己或子目录里"
                    : $"不能把选中的 {blocked.Count} 个文件夹粘贴到它自己或子目录里";
                Toast.ShowToast(msg, ToastKind.Error, 5000);
            }
            if (valid.Count == 0) return false;
            FileOperationQueue.Shared.Enqueue(move ? FileOperationKind.Move : FileOperationKind.Copy,
                valid, targetDir, new FileOperationOptions { Conflict = ConflictPolicy.Ask }, AskConflict);
            return true;
        }

        private ConflictAnswer AskConflict(ConflictInfo info)
        {
            OperationLog.Write("conflict-ask " + info.TargetPath);
            try
            {
                return Dispatcher.Invoke(() =>
                {
                    var win = Window.GetWindow(this);
                    if (win == null || !win.IsLoaded)
                    {
                        OperationLog.Write("conflict-skip: 窗体已释放");
                        return new ConflictAnswer(ConflictDecision.Skip);
                    }
                    return ConflictDialog.Ask(win, info);
                });
            }
            catch
            {
                return new ConflictAnswer(ConflictDecision.Skip);
            }
        }

        private void DeleteSelected()
        {
            var sel = SelectedEntries();
            if (sel.Count == 0) return;
            string q = sel.Count == 1 ? $"确定要删除“{sel[0].RawName}”吗？" : $"确定要删除选中的 {sel.Count} 个项目吗？";
            if (Alert.ShowConfirm(Window.GetWindow(this), q, "确认删除") != MessageBoxResult.Yes) return;

            string pFrom = string.Join("\0", sel.Select(e => e.FullPath)) + "\0\0";
            var op = new SHFILEOPSTRUCTW
            {
                hwnd = new System.Windows.Interop.WindowInteropHelper(Window.GetWindow(this)).Handle,
                wFunc = FO_DELETE, pFrom = pFrom, pTo = "",
                fFlags = FOF_ALLOWUNDO | FOF_SIMPLEPROGRESS | FOF_WANTNUKEWARNING, lpszProgressTitle = ""
            };
            int ret;
            try { ret = SHFileOperationW(ref op); }
            catch (Exception ex)
            {
                foreach (var e in sel) { try { if (e.IsDir) Directory.Delete(e.FullPath, true); else File.Delete(e.FullPath); } catch { } }
                Toast.ShowToast("删除异常，已尝试直接删除：" + Toast.Shorten(ex.Message), ToastKind.Warning, 4000);
                _ = LoadFileListAsync(); return;
            }
            if (ret != 0 && ret != 1223 && ret != 0x78) OperationLog.Write("delete ret=" + ret);
            _ = LoadFileListAsync();
        }

        private void CopyPaths(List<Entry> sel)
        {
            if (sel.Count == 0) return;
            try { Clipboard.SetText(string.Join("\r\n", sel.Select(e => e.FullPath))); }
            catch (Exception ex) { Toast.ShowToast("复制失败：" + Toast.Shorten(ex.Message), ToastKind.Error, 5000); }
        }

        private void OpenInExplorer(string dir)
        {
            try { System.Diagnostics.Process.Start("explorer.exe", dir); }
            catch (Exception ex) { Toast.ShowToast("无法打开：" + Toast.Shorten(ex.Message), ToastKind.Error, 5000); }
        }

        // ==================== 新建（M2.28/M2.29/M2.33） ====================

        // WinForms CreateNewFolder：重名自增「 (2)」，随后进入内联重命名
        private void NewFolder()
        {
            if (string.IsNullOrEmpty(_currentDir) || !Directory.Exists(_currentDir)) return;
            try
            {
                string name = "新建文件夹", path = Path.Combine(_currentDir, name);
                int index = 2;
                while (Directory.Exists(path) || File.Exists(path)) { name = $"新建文件夹 ({index++})"; path = Path.Combine(_currentDir, name); }
                Directory.CreateDirectory(path);
                _ = LoadAndRename(path);
            }
            catch (Exception ex) { Toast.ShowToast("新建文件夹失败：" + Toast.Shorten(ex.Message), ToastKind.Error, 5000); }
        }

        private async Task LoadAndRename(string path)
        {
            await LoadFileListAsync();
            var e = _items.FirstOrDefault(x => string.Equals(x.FullPath, path, StringComparison.OrdinalIgnoreCase));
            if (e != null) { lst.SelectedItem = e; lst.ScrollIntoView(e); StartRename(); }
        }

        private void NewTypedFile(string name)
        {
            if (string.IsNullOrEmpty(_currentDir) || !Directory.Exists(_currentDir)) return;
            if (!NewItemService.TryCreateTypedFile(_currentDir, name, out string path, out string? err))
            { Toast.ShowToast("新建文件失败：" + (err ?? ""), ToastKind.Error, 5000); return; }
            _ = LoadFileListAsync();
            SelectPath(path);
        }

        private void NewFilePrompt()
        {
            if (string.IsNullOrEmpty(_currentDir) || !Directory.Exists(_currentDir)) return;
            var name = InputDialog.Prompt(Window.GetWindow(this), "新建文件", "文件名（含扩展名，例如 cfg_quest.csv）", "新建文件.txt");
            if (string.IsNullOrEmpty(name)) return;
            NewTypedFile(name);
        }

        private void SelectPath(string path)
        {
            var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !string.Equals(dir, _currentDir, StringComparison.OrdinalIgnoreCase))
                Navigate(dir);
            int round = 0;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var hit = _items.FirstOrDefault(e => string.Equals(e.FullPath, path, StringComparison.OrdinalIgnoreCase));
                if (hit != null) { lst.SelectedItem = hit; lst.ScrollIntoView(hit); lst.Focus(); }
                else if (++round < 40) timer.Start();
            };
            timer.Start();
        }

        // ==================== F2 内联重命名（M2.27） ====================

        private Entry? _renameTarget;

        private void StartRename()
        {
            if (lst.SelectedItem is not Entry entry) return;
            _renameTarget = entry;
            var container = lst.ItemContainerGenerator.ContainerFromItem(entry) as FrameworkElement;
            double left = 22, top = 0, width = 200, height = 22;
            if (container != null)
            {
                var origin = container.TransformToVisual(lst).Transform(new Point(0, 0));
                double cLeft = origin.X, cTop = origin.Y;
                double cWidth = Math.Max(1, container.ActualWidth), cHeight = Math.Max(1, container.ActualHeight);
                var nameTb = FindItemNameTextBlock(container, entry);
                if (nameTb != null)
                {
                    var nameOrigin = nameTb.TransformToVisual(lst).Transform(new Point(0, 0));
                    double nLeft = nameOrigin.X, nTop = nameOrigin.Y;
                    double nWidth = Math.Max(1, nameTb.ActualWidth), nHeight = Math.Max(1, nameTb.ActualHeight);
                    if (_viewMode == ViewDetails)
                    {
                        left = Math.Max(0, nLeft);
                        top = Math.Max(0, cTop);
                        width = Math.Max(220, cLeft + cWidth - left - 6);
                        height = Math.Max(22, cHeight - 2);
                    }
                    else if (_viewMode == ViewList || _viewMode == ViewSmallIcon)
                    {
                        left = Math.Max(0, nLeft);
                        height = Math.Max(22, nHeight + 4);
                        top = Math.Max(0, nTop + nHeight / 2 - height / 2);
                        double viewportWidth = Math.Max(120, lst.ActualWidth - left - 8);
                        width = Math.Min(Math.Max(220, nWidth + 12), viewportWidth);
                    }
                    else
                    {
                        // LargeIcon / Tile：名称在图标下方或右侧，定位到名称文本区域而不是整个图标容器
                        left = Math.Max(0, nLeft);
                        height = Math.Max(22, nHeight + 4);
                        top = Math.Max(0, nTop - 2);
                        double viewportWidth = Math.Max(120, lst.ActualWidth - left - 8);
                        width = Math.Min(Math.Max(220, nWidth + 12), viewportWidth);
                    }
                }
                else
                {
                    top = cTop; width = Math.Max(80, cWidth - 24); height = Math.Max(20, cHeight - 2);
                }
            }
            txtRename.Text = entry.RawName;
            txtRename.Margin = new Thickness(left, top, 0, 0);
            txtRename.Width = width; txtRename.Height = height;
            txtRename.HorizontalAlignment = HorizontalAlignment.Left; txtRename.VerticalAlignment = VerticalAlignment.Top;
            txtRename.Visibility = Visibility.Visible;
            txtRename.Focus();
            var selection = GetRenameSelection(entry.RawName, entry.IsDir);
            txtRename.Select(selection.start, selection.length);
            txtRename.ScrollToHome();
        }

        private static (int start, int length) GetRenameSelection(string name, bool isDir)
        {
            if (string.IsNullOrEmpty(name)) return (0, 0);
            if (isDir) return (0, name.Length);
            int dot = name.LastIndexOf('.');
            // .gitignore 这类以点开头的隐藏文件名按整体选择；普通文件只选主文件名，保留扩展名
            if (dot <= 0) return (0, name.Length);
            return (0, dot);
        }

        private static TextBlock? FindItemNameTextBlock(DependencyObject root, Entry entry)
        {
            TextBlock? fallback = null;
            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                if (d is TextBlock tb && string.Equals(tb.Text, entry.Name, StringComparison.Ordinal))
                {
                    if (ReferenceEquals(tb.DataContext, entry)) return tb;
                    fallback ??= tb;
                }
                int count = VisualTreeHelper.GetChildrenCount(d);
                for (int i = 0; i < count; i++) stack.Push(VisualTreeHelper.GetChild(d, i));
            }
            return fallback;
        }

        private void OnRenameKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { CommitRename(); e.Handled = true; }
            else if (e.Key == Key.Escape) { CancelRename(); e.Handled = true; }
        }

        private void OnRenameLostFocus(object sender, RoutedEventArgs e) => CommitRename();

        private void CancelRename()
        {
            _renameTarget = null;
            txtRename.Visibility = Visibility.Collapsed;
            lst.Focus();
        }

        private void CommitRename()
        {
            var entry = _renameTarget;
            _renameTarget = null;
            txtRename.Visibility = Visibility.Collapsed;
            if (entry == null) return;
            var newName = txtRename.Text.Trim();
            if (string.IsNullOrEmpty(newName) || newName == entry.RawName) { lst.Focus(); return; }
            try
            {
                var dir = Path.GetDirectoryName(entry.FullPath)!;
                var newPath = Path.Combine(dir, newName);
                if (File.Exists(newPath) || Directory.Exists(newPath)) { Toast.ShowToast("该名称已存在", ToastKind.Warning); return; }
                if (entry.IsDir) Directory.Move(entry.FullPath, newPath); else File.Move(entry.FullPath, newPath);
                _ = LoadFileListAsync();
            }
            catch (Exception ex) { Toast.ShowToast("重命名失败：" + Toast.Shorten(ex.Message), ToastKind.Error, 5000); }
        }

        // ==================== "···" 更多菜单（M2.15–M2.18） ====================

        private void OnMore(object sender, RoutedEventArgs e)
        {
            var btn = (Button)sender;
            var menu = new ContextMenu { FontFamily = Theme.Ui, FontSize = Theme.BodySize };

            menu.Items.Add(MenuItem("打开目录", () => { if (!string.IsNullOrEmpty(_currentDir)) OpenInExplorer(_currentDir); }));

            var newMenu = new MenuItem { Header = "新建" };
            newMenu.Items.Add(ShortcutItem("文件夹", "Ctrl+Shift+N", NewFolder));
            newMenu.Items.Add(MenuItem("文本文档", () => NewTypedFile("新建文本文档.txt")));
            newMenu.Items.Add(MenuItem("Excel 工作表", () => NewTypedFile("新建工作表.xlsx")));
            newMenu.Items.Add(MenuItem("Word 文档", () => NewTypedFile("新建文档.docx")));
            newMenu.Items.Add(MenuItem("CSV 表格", () => NewTypedFile("新建表格.csv")));
            newMenu.Items.Add(MenuItem("JSON 文件", () => NewTypedFile("新建文件.json")));
            newMenu.Items.Add(MenuItem("Markdown 文档", () => NewTypedFile("新建文档.md")));
            newMenu.Items.Add(new Separator());
            newMenu.Items.Add(ShortcutItem("其他文件…", "Ctrl+Alt+N", NewFilePrompt));
            menu.Items.Add(newMenu);

            menu.Items.Add(MenuItem("粘贴", PasteFromClipboard, HasFileDropInClipboard()));
            menu.Items.Add(new Separator());

            menu.Items.Add(MenuItem("搜索", OpenSearch));
            menu.Items.Add(MenuItem("批量重命名", OpenBatchRename));
            menu.Items.Add(MenuItem("传输中心", OpenTransferCenter));
            menu.Items.Add(new Separator());

            // 视图 ▸ 视图模式 / 排序方式
            var viewGroup = new MenuItem { Header = "视图" };
            var viewMode = new MenuItem { Header = "视图模式" };
            string[] vmNames = { "详细信息", "列表", "小图标", "大图标", "平铺" };
            for (int i = 0; i < vmNames.Length; i++)
            {
                int idx = i;
                viewMode.Items.Add(CheckItem(vmNames[i], i == _viewMode, () => { SetViewMode(idx); var t = Current; if (t != null) t.ViewMode = idx; MarkUnsaved(); }));
            }
            var sortGroup = new MenuItem { Header = "排序方式" };
            string[] sfNames = { "名称", "文件大小", "修改日期" };
            SortField[] sfVals = { SortField.Name, SortField.Size, SortField.Date };
            for (int i = 0; i < sfNames.Length; i++)
            {
                var f = sfVals[i];
                sortGroup.Items.Add(CheckItem(sfNames[i], _sortField == f, () => { _sortField = f; SortFiles(_allFiles); Repopulate(); UpdateColumnHeaders(); SyncSortTab(); MarkUnsaved(); }));
            }
            sortGroup.Items.Add(new Separator());
            SortDirection[] sdVals = { SortDirection.Ascending, SortDirection.Descending };
            foreach (var label in new[] { "递增", "递减" })
            {
                var sd = sdVals[Array.IndexOf(new[] { "递增", "递减" }, label)];
                sortGroup.Items.Add(CheckItem(label, _sortDir == sd, () => { _sortDir = sd; SortFiles(_allFiles); Repopulate(); UpdateColumnHeaders(); SyncSortTab(); MarkUnsaved(); }));
            }
            viewGroup.Items.Add(viewMode);
            viewGroup.Items.Add(sortGroup);
            menu.Items.Add(viewGroup);
            menu.Items.Add(new Separator());

            // 工具 ▸ VCS + 日志分析（按当前目录 VCS 类型启用）
            var tools = new MenuItem { Header = "工具" };
            var vcs = (!string.IsNullOrEmpty(_currentDir) && Directory.Exists(_currentDir))
                ? VersionControlHelper.DetectVcs(_currentDir) : VcsType.None;
            tools.Items.Add(MenuItem("SVN 更新", () => OnVcsUpdateClick(VcsType.Svn), vcs == VcsType.Svn));
            tools.Items.Add(MenuItem("SVN 清理", () => OnVcsCleanupClick(VcsType.Svn), vcs == VcsType.Svn));
            tools.Items.Add(new Separator());
            tools.Items.Add(MenuItem("Git 更新", () => OnVcsUpdateClick(VcsType.Git), vcs == VcsType.Git));
            tools.Items.Add(MenuItem("Git 清理", () => OnVcsCleanupClick(VcsType.Git), vcs == VcsType.Git));
            tools.Items.Add(new Separator());
            tools.Items.Add(MenuItem("日志分析", OpenLogAnalysis));
            menu.Items.Add(tools);

            AppendPluginMoreItems(menu, tools);

            menu.PlacementTarget = btn;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top; // 底部按钮向上弹
            menu.HorizontalOffset = -140;
            menu.VerticalOffset = -4;
            menu.IsOpen = true;
        }

        private void SyncSortTab()
        {
            var t = Current; if (t != null) { t.SortField = _sortField; t.SortDir = _sortDir; }
        }

        private static MenuItem CheckItem(string text, bool check, Action run)
        {
            var mi = new MenuItem { Header = text, IsCheckable = true, IsChecked = check };
            mi.Click += (_, _) => run();
            return mi;
        }

        private static MenuItem ShortcutItem(string text, string shortcut, Action run)
        {
            var mi = new MenuItem { Header = text, InputGestureText = shortcut };
            mi.Click += (_, _) => run();
            return mi;
        }

        // ==================== 打开子窗口（部分依赖未移植窗口，暂给出明确反馈） ====================

        private void OpenSearch() => Toast.ShowToast("搜索窗口（WPF 版）待接入", ToastKind.Info, 1600);
        private void OpenBatchRename() => Toast.ShowToast("批量重命名（WPF 版）待接入", ToastKind.Info, 1600);
        private void OpenTransferCenter() => Toast.ShowToast("传输中心（WPF 版）待接入", ToastKind.Info, 1600);
        private void OpenLogAnalysis()
        {
            if (string.IsNullOrEmpty(_currentDir) || !Directory.Exists(_currentDir)) return;
            try
            {
                new LargeFileViewer(_currentDir) { Owner = Window.GetWindow(this) }.Show();
            }
            catch (Exception ex)
            {
                Toast.ShowToast("无法打开日志分析：" + Toast.Shorten(ex.Message), ToastKind.Error, 5000);
            }
        }

        // ==================== VCS 更新 / 清理（M2.38） ====================

        private async void OnVcsUpdateClick(VcsType vcsType)
        {
            if (string.IsNullOrEmpty(_currentDir) || !Directory.Exists(_currentDir)) return;
            var vcsName = vcsType == VcsType.Svn ? "SVN" : "Git";
            try
            {
                if (VersionControlHelper.DetectVcs(_currentDir) != vcsType)
                { Toast.ShowToast($"当前目录不是 {vcsName} 工作副本", ToastKind.Warning); return; }
                var result = await VersionControlHelper.UpdateAsync(_currentDir, vcsType);
                if (!result.Started) { Toast.ShowToast(result.ErrorMessage ?? $"{vcsName} 更新失败", ToastKind.Error, 5000); return; }
                if (result.HasConflicts)
                {
                    var summary = string.Join("\n", result.ConflictLines.Take(20));
                    if (result.ConflictLines.Count > 20) summary += $"\n... 以及另外 {result.ConflictLines.Count - 20} 行冲突信息";
                    Alert.Show(Window.GetWindow(this), $"{vcsName} 更新完成，但检测到 {result.ConflictLines.Count} 个冲突。\n请手动解决冲突后提交。\n\n冲突详情：\n{summary}", $"{vcsName} 更新");
                }
                else if (result.Success) Toast.ShowToast($"{vcsName} 更新完成", ToastKind.Info);
                else Toast.ShowToast($"{vcsName} 更新失败（ExitCode: {result.ExitCode}）", ToastKind.Error, 5000);
                _ = LoadFileListAsync();
            }
            catch (Exception ex) { Toast.ShowToast("更新出错: " + Toast.Shorten(ex.Message), ToastKind.Error, 5000); }
        }

        private async void OnVcsCleanupClick(VcsType vcsType)
        {
            if (string.IsNullOrEmpty(_currentDir) || !Directory.Exists(_currentDir)) return;
            var vcsName = vcsType == VcsType.Svn ? "SVN" : "Git";
            try
            {
                if (VersionControlHelper.DetectVcs(_currentDir) != vcsType)
                { Toast.ShowToast($"当前目录不是 {vcsName} 工作副本", ToastKind.Warning); return; }
                if (vcsType == VcsType.Git &&
                    Alert.ShowConfirm(Window.GetWindow(this),
                        "Git 清理将执行 git gc --prune=now，压缩仓库并清理不可达对象。\n不会删除工作区中未跟踪的文件。是否继续？", "Git 清理") != MessageBoxResult.Yes)
                    return;
                var result = await VersionControlHelper.CleanupAsync(_currentDir, vcsType);
                if (!result.Started) { Toast.ShowToast(result.ErrorMessage ?? $"{vcsName} 清理失败", ToastKind.Error, 5000); return; }
                if (result.Success) Toast.ShowToast($"{vcsName} 清理完成", ToastKind.Info);
                else Toast.ShowToast($"{vcsName} 清理失败（ExitCode: {result.ExitCode}）", ToastKind.Error, 5000);
                _ = LoadFileListAsync();
            }
            catch (Exception ex) { Toast.ShowToast("清理出错: " + Toast.Shorten(ex.Message), ToastKind.Error, 5000); }
        }

        // ==================== 刷新 / 保存状态 ====================

        public void Refresh() => RefreshCurrent();

        public void SaveState(int paneIndex) { _paneIndex = paneIndex; SaveAllTabs(); }

        private void RefreshCurrent()
        {
            if (!string.IsNullOrEmpty(_currentDir) && Directory.Exists(_currentDir)) Navigate(_currentDir, pushHistory: false);
        }

        private void MarkUnsaved()
        {
            _hasUnsavedChanges = true;
            _saveTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3000) };
            _saveTimer.Tick -= OnSaveTick;
            _saveTimer.Tick += OnSaveTick;
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        private void OnSaveTick(object? sender, EventArgs e)
        {
            _saveTimer?.Stop();
            if (_hasUnsavedChanges) { SaveAllTabs(); _hasUnsavedChanges = false; AppStateStore.Save(); }
        }

        private void SaveAllTabs()
        {
            int pane = PaneIndex();
            var cur = Current;
            if (cur != null) { cur.Filter = txtFilter.Text; cur.ViewMode = _viewMode; cur.SortField = _sortField; cur.SortDir = _sortDir; }
            AppStateStore.SetPaneTabCount(pane, Math.Max(1, _tabs.Count));
            for (int i = 0; i < _tabs.Count; i++)
            {
                var t = _tabs[i];
                AppStateStore.SetTabState(pane, i, new TabPageState
                {
                    Directory = t.Directory, Filter = t.Filter, ViewMode = t.ViewMode,
                    SortField = (int)t.SortField, SortDirection = (int)t.SortDir
                });
            }
            AppStateStore.SetPaneActiveTab(pane, Math.Max(0, _tabs.IndexOf(cur!)));
        }

        // 窗格索引（由 MainWindow 传入），供逐窗格/逐页签状态持久化。
        private int _paneIndex;

        private int PaneIndex() => _paneIndex;

        // ==================== 阅读器入口 ====================

        private void OnOpenReader(object sender, RoutedEventArgs e)
        {
            var entry = lst.SelectedItem as Entry;
            if (entry != null && !entry.IsDir && IsTableFile(entry.RawName)) { OpenInReader(entry.FullPath); return; }
            ReaderWindow.Show(Window.GetWindow(this), _currentDir);
        }

        private void OpenInReader(string file) => ReaderWindow.Show(Window.GetWindow(this), _currentDir, file);

        private static bool IsTableFile(string name)
        {
            var ext = Path.GetExtension(name).ToLowerInvariant();
            return ext is ".csv" or ".xlsx" or ".xls" or ".xlsm";
        }

        // SHFileOperation P/Invoke（M2.25 回收站删除）
        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int SHFileOperationW(ref SHFILEOPSTRUCTW lpFileOp);
        private const uint FO_DELETE = 3;
        private const ushort FOF_ALLOWUNDO = 0x40, FOF_SIMPLEPROGRESS = 0x100, FOF_WANTNUKEWARNING = 0x4000;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private struct SHFILEOPSTRUCTW
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }
    }
}
