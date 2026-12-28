using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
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
    /// 表格阅读器外壳：左栏递归文件树（目录+表格文件）+ 过滤/内容搜索/计数/右键菜单，右侧多页签表格。
    /// 1:1 对齐 WinForms CsvReaderForm 的左栏行为。
    /// </summary>
    public partial class ReaderWindow : Window
    {
        private sealed class NodeVm : INotifyPropertyChanged
        {
            public string Name { get; set; } = "";
            public string Path { get; set; } = "";
            public bool IsDir { get; set; }
            public bool IsPlaceholder { get; set; }
            public bool Loaded { get; set; }
            public ImageSource? Icon { get; set; }
            public string SizeText { get; set; } = "";
            private Brush _textBrush = Brushes.Black;
            public Brush TextBrush
            {
                get => _textBrush;
                set
                {
                    if (ReferenceEquals(_textBrush, value)) return;
                    _textBrush = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TextBrush)));
                }
            }
            public ObservableCollection<NodeVm> Children { get; } = new();

            private string _display = "";
            public string Display
            {
                get => _display;
                set { if (_display == value) return; _display = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Display))); }
            }

            private bool _isExpanded;
            public bool IsExpanded
            {
                get => _isExpanded;
                set { if (_isExpanded == value) return; _isExpanded = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded))); }
            }

            public event PropertyChangedEventHandler? PropertyChanged;
        }

        private sealed class FileEntry
        {
            public string Name = "";
            public string FullPath = "";
            public string RelativePath = "";
        }

        private readonly FileDataCache _cache = new();
        private readonly string _rootDir;
        private readonly DispatcherTimer _nameDebounce;
        private readonly Dictionary<string, string> _fileRemarks = new();
        private List<FileEntry> _allFiles = new();
        private int _fileNameMatchCount = -1;
        private int _contentMatchCount = -1;
        private bool _showConflictOnly;
        private CancellationTokenSource? _scanCts;
        private CancellationTokenSource? _searchCts;
        private DispatcherTimer? _searchTimer;
        private int _searchCompleted, _searchTotal, _searchVersion;

        /// <summary>
        /// 打开阅读器；owner 仅为兼容调用方保留（阅读器是独立顶层窗口，不建立从属关系）；
        /// directory 为空时回退到设置里记的上次目录。
        /// </summary>
        public static ReaderWindow Show(Window? owner, string? directory, string? file = null)
        {
            string dir = directory ?? "";
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                dir = CsvSettings.CsvReaderLastDirectory;
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) dir = @"C:\";
            }
            // 阅读器必须是独立顶层窗口：设置 Owner 会让它作为从属窗始终压在文件夹主窗之上，
            // 既点不到主界面，也不方便同时打开多个文件夹的阅读器做内容对比。
            // 主窗真正退出时由 MainWindow 负责关闭这些阅读器（托盘隐藏主窗时保留）。
            var win = new ReaderWindow(dir, file);
            win.Show();
            return win;
        }

        private ReaderWindow(string rootDir, string? file)
        {
            InitializeComponent();
            AppBackground.AttachWindow(this);
            // 盘符根目录的结尾反斜杠不能去
            _rootDir = rootDir.Length > 3 ? rootDir.TrimEnd(Path.DirectorySeparatorChar) : rootDir;
            Title = "CSV/Excel阅读器 - " + _rootDir;
            _nameDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _nameDebounce.Tick += (_, _) => { _nameDebounce.Stop(); ApplyFileFilter(); };
            Closing += OnClosing;
            Closed += (_, _) =>
            {
                _scanCts?.Cancel();
                _searchCts?.Cancel();
                VcsStatusCache.RemoveListener(OnVcsStatusRefreshed);
                Theme.Changed -= OnReaderThemeChanged;
                // 关闭阅读器时主动断开各表格的数据引用，再释放窗口级缓存并回收内存
                try
                {
                    foreach (var obj in tabs.Items.Cast<object>().ToList())
                        if (obj is TabItem ti) CleanupContent(ti.Content);
                    tabs.Items.Clear();
                }
                catch { }
                _cache.Dispose();
                ReleaseMemorySoon();
            };
            CsvSettings.CsvReaderLastDirectory = rootDir;

            ReloadRemarks();
            var vcs = VersionControlHelper.DetectVcs(_rootDir);
            btnVcsUpdate.Content = vcs == VcsType.Git ? "Git拉取" : "SVN更新";
            // VCS 面板可用性（口径同 WinForms ShowVcsPanel）
            btnVcsUpdate.IsEnabled = vcs != VcsType.None;
            chkConflictOnly.IsEnabled = vcs != VcsType.None;
            Theme.Changed += OnReaderThemeChanged;
            if (vcs != VcsType.None)
            {
                VcsStatusCache.AddListener(OnVcsStatusRefreshed);
                _ = VcsStatusCache.RefreshAsync(_rootDir);
            }

            StartScan();
            BuildTreeFromRoot();

            if (!string.IsNullOrEmpty(file)) OpenFile(file!);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            Theme.ApplyCaption(this);
        }

        private void ReloadRemarks()
        {
            try
            {
                _fileRemarks.Clear();
                foreach (var kv in CsvSettings.GetFileRemarksByDirectory(_rootDir)) _fileRemarks[kv.Key] = kv.Value;
            }
            catch { }
        }

        // ==================== 路径/显示工具 ====================

        private static string LeafName(string path)
        {
            var t = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (t.Length == 2 && t[1] == ':') return path;
            int i = t.LastIndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });
            return i >= 0 && i < t.Length - 1 ? t.Substring(i + 1) : t;
        }

        private string Relative(string fullPath) =>
            fullPath.StartsWith(_rootDir, StringComparison.OrdinalIgnoreCase)
                ? fullPath.Substring(_rootDir.Length).TrimStart(Path.DirectorySeparatorChar)
                : Path.GetFileName(fullPath);

        private string GetFileDisplayText(string fullPath)
        {
            var name = Path.GetFileName(fullPath);
            var rel = Relative(fullPath);
            return _fileRemarks.TryGetValue(rel, out var remark) && !string.IsNullOrEmpty(remark)
                ? remark + " (" + name + ")" : name;
        }

        private static string FormatSize(string path)
        {
            try
            {
                long b = new FileInfo(path).Length;
                if (b <= 0) return "";
                if (b < 1024) return b + " B";
                if (b < 1024 * 1024) return (b / 1024.0).ToString("F1") + " KB";
                if (b < 1024L * 1024 * 1024) return (b / 1024.0 / 1024.0).ToString("F1") + " MB";
                return (b / 1024.0 / 1024.0 / 1024.0).ToString("F2") + " GB";
            }
            catch { return ""; }
        }

        // 同色共用一个冻结画刷：VCS 刷新会给每个文件节点重算画刷，每次新建对象都会被当成"值变了"，
        // 于是整棵树跟着重绘一遍（列表看起来一直在闪）
        private static readonly Dictionary<Color, Brush> _brushCache = new();
        private static Brush BrushOf(Color c)
        {
            if (!_brushCache.TryGetValue(c, out var b))
            {
                b = new SolidColorBrush(c);
                b.Freeze();
                _brushCache[c] = b;
            }
            return b;
        }

        private static bool IsVcsDir(string name) => name == ".svn" || name == ".git" || name == ".wxd-work";

        private static string[] GetSubDirectories(string path)
        {
            if (!Directory.Exists(path)) return Array.Empty<string>();
            var showHidden = CsvSettings.ShowHiddenFiles;
            try
            {
                return Directory.GetDirectories(path).Where(d =>
                {
                    var name = Path.GetFileName(d);
                    if (IsVcsDir(name)) return false;
                    if (!showHidden)
                    {
                        try { return (File.GetAttributes(d) & FileAttributes.Hidden) != FileAttributes.Hidden; }
                        catch { return true; }
                    }
                    return true;
                }).ToArray();
            }
            catch { return Array.Empty<string>(); }
        }

        private static bool IsHiddenFile(string path)
        {
            if (CsvSettings.ShowHiddenFiles) return false;
            try { return (File.GetAttributes(path) & FileAttributes.Hidden) == FileAttributes.Hidden; }
            catch { return false; }
        }

        // ==================== 全量扫描（供过滤/搜索/计数） ====================

        private void StartScan()
        {
            _scanCts?.Cancel();
            _scanCts = new CancellationTokenSource();
            var token = _scanCts.Token;
            var root = _rootDir;
            Task.Run(() =>
            {
                var list = new List<FileEntry>();
                ScanDirectory(root, root, list, token);
                if (token.IsCancellationRequested) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (token.IsCancellationRequested) return;
                    _allFiles = list;
                    UpdateFileCountLabel();
                    if (!string.IsNullOrWhiteSpace(txtNameFilter.Text) || _showConflictOnly) ApplyFileFilter();
                }));
            });
        }

        private void ScanDirectory(string currentDir, string rootDir, List<FileEntry> files, CancellationToken token)
        {
            if (token.IsCancellationRequested) return;
            try
            {
                foreach (var file in Directory.GetFiles(currentDir, "*.csv"))
                {
                    if (token.IsCancellationRequested) return;
                    if (IsHiddenFile(file)) continue;
                    files.Add(new FileEntry { Name = Path.GetFileName(file), FullPath = file, RelativePath = RelativeTo(rootDir, file) });
                }
                foreach (var ext in new[] { "*.xls", "*.xlsx" })
                {
                    foreach (var file in Directory.GetFiles(currentDir, ext))
                    {
                        if (token.IsCancellationRequested) return;
                        if (IsHiddenFile(file)) continue;
                        files.Add(new FileEntry { Name = Path.GetFileName(file), FullPath = file, RelativePath = RelativeTo(rootDir, file) });
                    }
                }
                foreach (var sub in GetSubDirectories(currentDir))
                {
                    if (token.IsCancellationRequested) return;
                    ScanDirectory(sub, rootDir, files, token);
                }
            }
            catch (UnauthorizedAccessException) { }
            catch { }
        }

        private static string RelativeTo(string basePath, string fullPath)
        {
            if (fullPath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
                return fullPath.Substring(basePath.Length).TrimStart(Path.DirectorySeparatorChar);
            return fullPath;
        }

        // ==================== 树构建（懒加载） ====================

        private NodeVm NewDirNode(string dir, bool lazy)
        {
            var node = new NodeVm
            {
                Name = LeafName(dir),
                Path = dir,
                IsDir = true,
                Icon = ShellImages.Small(dir, true),
                TextBrush = BrushOf(Theme.P.Text)
            };
            node.Display = node.Name;
            if (lazy)
            {
                try
                {
                    if (Directory.EnumerateFileSystemEntries(dir).Any())
                    {
                        var ph = new NodeVm { Name = "__placeholder__", Path = "__placeholder__", IsPlaceholder = true };
                        ph.Display = "__placeholder__";
                        node.Children.Add(ph);
                    }
                }
                catch { }
            }
            return node;
        }

        private NodeVm NewFileNode(string file)
        {
            var status = VcsStatusCache.GetFileStatus(file);
            return new NodeVm
            {
                Name = Path.GetFileName(file),
                Path = file,
                IsDir = false,
                Icon = ShellImages.Small(file, false),
                Display = VcsStatusCache.GetStatusPrefix(status) + GetFileDisplayText(file),
                SizeText = FormatSize(file),
                TextBrush = VcsTextBrush(status)
            };
        }

        private static Brush VcsTextBrush(FileVcsStatus status)
        {
            if (status == FileVcsStatus.Normal) return BrushOf(Theme.P.Text);
            var c = VcsStatusCache.GetStatusColor(status);
            return BrushOf(Theme.ReadableOnSurfaces(Theme.Signal(Color.FromArgb(c.A, c.R, c.G, c.B))));
        }

        private void OnReaderThemeChanged() => RefreshTreeVcsStatus(null);

        // ==================== VCS 状态集成（口径同 WinForms InitializeVcsStatusAsync/OnVcsStatusRefreshed） ====================
        private void OnVcsStatusRefreshed(object? sender, VcsDirectoryStatus status)
        {
            if (!Dispatcher.CheckAccess())
            {
                try { Dispatcher.BeginInvoke(new Action(() => OnVcsStatusRefreshed(sender, status))); }
                catch { }
                return;
            }
            var refreshDir = status.DirectoryPath;
            if (string.IsNullOrEmpty(refreshDir) || !refreshDir.StartsWith(_rootDir, StringComparison.OrdinalIgnoreCase)) return;
            if (!string.IsNullOrEmpty(status.ErrorMessage)) return;

            if (_showConflictOnly && string.Equals(refreshDir, _rootDir, StringComparison.OrdinalIgnoreCase))
                ApplyFileFilter();

            RefreshTreeVcsStatus(refreshDir);
        }

        /// <summary>按缓存里的 VCS 状态刷新树节点前缀与颜色；refreshDir 为 null 表示整树重刷（换肤）。</summary>
        private void RefreshTreeVcsStatus(string? refreshDir)
        {
            var roots = tree.Items.OfType<NodeVm>().ToList();
            if (refreshDir == null)
            {
                foreach (var n in roots) UpdateNodeTextWithVcsStatus(n);
                return;
            }
            var target = FindTreeNodeByPath(roots, refreshDir);
            if (target == null)
            {
                if (string.Equals(refreshDir, _rootDir, StringComparison.OrdinalIgnoreCase))
                    foreach (var n in roots) UpdateNodeTextWithVcsStatus(n);
                return;
            }
            foreach (var child in target.Children) UpdateNodeTextWithVcsStatus(child);
            UpdateNodeTextWithVcsStatus(target);
        }

        private static NodeVm? FindTreeNodeByPath(IEnumerable<NodeVm> nodes, string targetPath)
        {
            foreach (var n in nodes)
            {
                if (string.Equals(n.Path, targetPath, StringComparison.OrdinalIgnoreCase)) return n;
                var found = FindTreeNodeByPath(n.Children, targetPath);
                if (found != null) return found;
            }
            return null;
        }

        private void UpdateNodeTextWithVcsStatus(NodeVm node)
        {
            if (node.IsPlaceholder) return;
            if (!string.IsNullOrEmpty(node.Path) && !node.IsDir)
            {
                var status = VcsStatusCache.GetFileStatus(node.Path);
                node.Display = VcsStatusCache.GetStatusPrefix(status) + GetFileDisplayText(node.Path);
                node.TextBrush = VcsTextBrush(status);
            }
            foreach (var child in node.Children) UpdateNodeTextWithVcsStatus(child);
        }

        private void BuildTreeFromRoot()
        {
            tree.Items.Clear();
            if (string.IsNullOrEmpty(_rootDir) || !Directory.Exists(_rootDir)) { UpdateFileCountLabel(); return; }
            var root = NewDirNode(_rootDir, lazy: true);
            EnsureChildren(root);
            root.IsExpanded = true;
            tree.Items.Add(root);
            UpdateFileCountLabel();
        }

        private void OnTreeExpanded(object sender, RoutedEventArgs e)
        {
            if ((e.OriginalSource as TreeViewItem)?.DataContext is NodeVm node) EnsureChildren(node);
        }

        private void EnsureChildren(NodeVm node)
        {
            if (node.Loaded || !node.IsDir) return;
            node.Loaded = true;
            node.Children.Clear();
            try
            {
                foreach (var sub in GetSubDirectories(node.Path))
                    node.Children.Add(NewDirNode(sub, lazy: true));

                var csv = new List<string>();
                var xls = new List<string>();
                var xlsx = new List<string>();
                try { foreach (var f in Directory.EnumerateFiles(node.Path, "*.csv")) if (!IsHiddenFile(f)) csv.Add(f); } catch { }
                try { foreach (var f in Directory.EnumerateFiles(node.Path, "*.xls")) if (!IsHiddenFile(f)) xls.Add(f); } catch { }
                try { foreach (var f in Directory.EnumerateFiles(node.Path, "*.xlsx")) if (!IsHiddenFile(f)) xlsx.Add(f); } catch { }
                foreach (var f in csv) node.Children.Add(NewFileNode(f));
                foreach (var f in xls.Concat(xlsx)) node.Children.Add(NewFileNode(f));
            }
            catch (UnauthorizedAccessException) { }
            catch { }
        }

        // ==================== 过滤（按相对路径/备注，支持 || 和 &&） ====================

        private void OnNameFilterChanged(object sender, TextChangedEventArgs e)
        {
            _nameDebounce.Stop();
            _nameDebounce.Start();
        }

        private void OnNameFilterKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                txtNameFilter.Clear();
                _nameDebounce.Stop();
                ApplyFileFilter();
            }
        }

        private static bool MatchesFilter(string text, string filter)
        {
            if (string.IsNullOrEmpty(filter)) return true;
            if (filter.Contains('|'))
            {
                var terms = filter.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                return terms.Any(t => text.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0);
            }
            if (filter.Contains('&'))
            {
                var terms = filter.Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                return terms.All(t => text.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0);
            }
            return text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void ApplyFileFilter()
        {
            var filter = txtNameFilter.Text.Trim();

            if (_showConflictOnly)
            {
                var conflicted = _allFiles
                    .Where(f => VcsStatusCache.GetFileStatus(f.FullPath) == FileVcsStatus.Conflicted)
                    .OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
                if (!string.IsNullOrEmpty(filter))
                {
                    var pf = filter.Replace("||", " | ").Replace("&&", " & ");
                    conflicted = conflicted.Where(f =>
                    {
                        var remark = _fileRemarks.TryGetValue(f.RelativePath, out var r) ? r : "";
                        return MatchesFilter(f.RelativePath, pf) || (!string.IsNullOrEmpty(remark) && MatchesFilter(remark, pf));
                    }).ToList();
                }
                if (conflicted.Count == 0)
                {
                    tree.Items.Clear();
                    txtFileCount.Text = "无冲突文件";
                    return;
                }
                BuildFilteredTreeFromFiles(conflicted);
                txtFileCount.Text = $"冲突文件: {conflicted.Count} 个（总{_allFiles.Count}）";
                return;
            }

            _contentMatchCount = -1;
            if (string.IsNullOrEmpty(filter))
            {
                _fileNameMatchCount = -1;
                BuildTreeFromRoot();
            }
            else
            {
                var pf = filter.Replace("||", " | ").Replace("&&", " & ");
                var matched = _allFiles.Where(f =>
                {
                    var remark = _fileRemarks.TryGetValue(f.RelativePath, out var r) ? r : "";
                    return MatchesFilter(f.RelativePath, pf) || (!string.IsNullOrEmpty(remark) && MatchesFilter(remark, pf));
                }).OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
                _fileNameMatchCount = matched.Count;
                BuildFilteredTreeFromFiles(matched);
            }
        }

        private void BuildFilteredTreeFromFiles(List<FileEntry> matched)
        {
            tree.Items.Clear();
            if (matched.Count == 0) { UpdateFileCountLabel(); return; }

            var root = NewDirNode(_rootDir, lazy: false);
            root.Loaded = true;
            root.IsExpanded = true;
            tree.Items.Add(root);
            var map = new Dictionary<string, NodeVm>(StringComparer.OrdinalIgnoreCase) { [_rootDir] = root };
            foreach (var f in matched)
            {
                var dir = Path.GetDirectoryName(f.FullPath) ?? _rootDir;
                var parent = GetOrCreateParent(dir, root, map);
                parent.Children.Add(NewFileNode(f.FullPath));
            }
            ExpandAll(root);
            UpdateFileCountLabel();
        }

        private NodeVm GetOrCreateParent(string dirPath, NodeVm root, Dictionary<string, NodeVm> map)
        {
            if (map.TryGetValue(dirPath, out var node)) return node;
            var parentDir = Path.GetDirectoryName(dirPath);
            if (parentDir == null || !parentDir.StartsWith(_rootDir, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(parentDir, dirPath, StringComparison.OrdinalIgnoreCase))
            {
                map[dirPath] = root;
                return root;
            }
            var parent = GetOrCreateParent(parentDir, root, map);
            var thisNode = NewDirNode(dirPath, lazy: false);
            thisNode.Loaded = true;
            thisNode.IsExpanded = true;
            parent.IsExpanded = true;
            parent.Children.Add(thisNode);
            map[dirPath] = thisNode;
            return thisNode;
        }

        private static void ExpandAll(NodeVm node)
        {
            node.IsExpanded = true;
            foreach (var c in node.Children) if (c.IsDir) ExpandAll(c);
        }

        private void UpdateFileCountLabel(int? total = null, int? fileNameMatch = null, int? contentMatch = null)
        {
            int t = total ?? _allFiles.Count;
            int fm = fileNameMatch ?? _fileNameMatchCount;
            int cm = contentMatch ?? _contentMatchCount;
            if (fm < 0 && cm < 0) { txtFileCount.Text = $"共 {t} 个文件"; return; }
            var parts = new List<string> { $"共 {t} 个文件" };
            if (fm >= 0) parts.Add($"文件匹配{fm}个");
            if (cm >= 0) parts.Add($"内容匹配{cm}个");
            txtFileCount.Text = string.Join("  ", parts);
        }

        // ==================== 内容搜索（并行 + 进度 + 取消） ====================

        private void OnContentSearchKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { e.Handled = true; StartContentSearch(); }
            else if (e.Key == Key.Escape) { e.Handled = true; CancelContentSearch(); }
        }

        private void OnContentSearchClick(object sender, RoutedEventArgs e) => StartContentSearch();

        private void OnCancelSearch(object sender, RoutedEventArgs e) => CancelContentSearch();

        private void CancelContentSearch()
        {
            _searchVersion++;
            _searchCts?.Cancel();
            _searchTimer?.Stop();
            searchProgressRow.Visibility = Visibility.Collapsed;
            txtContentSearch.Clear();
            _contentMatchCount = -1;
            ApplyFileFilter();
        }

        private void StartContentSearch()
        {
            var kw = txtContentSearch.Text.Trim();
            if (kw.Length == 0) return;
            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            var token = _searchCts.Token;
            int version = ++_searchVersion;
            var files = _allFiles.ToList();
            _searchCompleted = 0;
            _searchTotal = files.Count;
            searchProgressRow.Visibility = Visibility.Visible;
            txtSearchProgress.Text = $"0 / {files.Count}";
            _searchTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _searchTimer.Tick -= OnSearchTick;
            _searchTimer.Tick += OnSearchTick;
            _searchTimer.Start();

            var matched = new List<FileEntry>();
            var gate = new object();
            Task.Run(() =>
            {
                try
                {
                    Parallel.ForEach(files,
                        new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Environment.ProcessorCount },
                        f =>
                        {
                            if (FileContains(f.FullPath, kw)) { lock (gate) matched.Add(f); }
                            Interlocked.Increment(ref _searchCompleted);
                        });
                }
                catch (OperationCanceledException) { }
                catch (AggregateException) { }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (version != _searchVersion) return;
                    _searchTimer?.Stop();
                    searchProgressRow.Visibility = Visibility.Collapsed;
                    _contentMatchCount = matched.Count;
                    _fileNameMatchCount = -1;
                    if (matched.Count == 0)
                    {
                        tree.Items.Clear();
                        UpdateFileCountLabel();
                        Alert.Show(this, $"未找到包含“{kw}”的文件", "内容搜索");
                    }
                    else
                    {
                        var ordered = matched.OrderBy(x => x.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
                        BuildFilteredTreeFromFiles(ordered);
                    }
                    UpdateFileCountLabel();
                }));
            });
        }

        private void OnSearchTick(object? sender, EventArgs e)
        {
            double pct = _searchTotal > 0 ? _searchCompleted * 100.0 / _searchTotal : 0;
            txtSearchProgress.Text = $"{_searchTotal} / {_searchCompleted} / {_searchCompleted} / {pct:F1}%";
        }

        private bool FileContains(string path, string kw)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            try
            {
                if (ext == ".csv")
                {
                    var text = File.ReadAllText(path, Encoding.UTF8);
                    return text.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch { return false; }
            try
            {
                lock (_cache)
                {
                    var (dt, _) = _cache.LoadFile(path);
                    foreach (System.Data.DataRow row in dt.Rows)
                        foreach (var v in row.ItemArray)
                            if (v != null && v.ToString()!.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
            }
            catch { }
            return false;
        }

        // ==================== 树的点击 / 右键 ====================

        private static NodeVm? NodeFromSource(object? source)
        {
            var d = source as DependencyObject;
            while (d != null)
            {
                if (d is TreeViewItem tvi) return tvi.DataContext as NodeVm;
                d = d is Visual || d is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return null;
        }

        private void OnTreeLeftUp(object sender, MouseButtonEventArgs e)
        {
            var node = NodeFromSource(e.OriginalSource);
            if (node == null || node.IsPlaceholder) return;
            if (!node.IsDir && File.Exists(node.Path))
            {
                // 冲突模式下点击文件打开冲突解决面板（口径同 WinForms OnTreeViewClick）
                if (_showConflictOnly) _ = OpenConflictResolveInTab(node.Path);
                else OpenFile(node.Path);
            }
        }

        private void OnTreeRightUp(object sender, MouseButtonEventArgs e)
        {
            var node = NodeFromSource(e.OriginalSource);
            if (node == null || node.IsPlaceholder) return;
            e.Handled = true;
            string fullPath = node.Path;
            bool isFile = !node.IsDir && File.Exists(fullPath);

            var ctx = new ContextMenu();
            ctx.Items.Add(MenuItem("设置别名", ShowAliasDialog, isFile));
            ctx.Items.Add(new Separator());
            ctx.Items.Add(MenuItem("打开表格", () => { if (isFile) OpenFile(fullPath); }, isFile));
            ctx.Items.Add(MenuItem("编辑表格", () => { if (isFile) OpenInSystemEditor(fullPath); }, isFile));
            ctx.Items.Add(new Separator());
            ctx.Items.Add(MenuItem("复制文件名", () =>
            {
                try { Clipboard.SetText(Path.GetFileNameWithoutExtension(fullPath)); } catch { }
            }, isFile));
            ctx.Items.Add(MenuItem("复制文件路径", () =>
            {
                try { Clipboard.SetText(fullPath); } catch { }
            }, isFile));
            ctx.Items.Add(new Separator());
            ctx.Items.Add(MenuItem("打开所在文件夹", () => OpenInFolder(fullPath), !string.IsNullOrEmpty(fullPath)));
            ctx.Items.Add(MenuItem("历史记录对比", () => OpenHistoryCompare(fullPath), isFile));
            ctx.Items.Add(new Separator());
            bool conflicted = isFile && VcsStatusCache.GetFileStatus(fullPath) == FileVcsStatus.Conflicted;
            ctx.Items.Add(MenuItem("编辑冲突", () => { if (isFile) _ = OpenConflictResolveInTab(fullPath); }, conflicted));
            ctx.PlacementTarget = tree;
            ctx.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            ctx.IsOpen = true;
            _ctxNode = node;
        }

        private NodeVm? _ctxNode;

        private static MenuItem MenuItem(string header, Action act, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => act();
            return mi;
        }

        private void ShowAliasDialog()
        {
            var node = _ctxNode;
            if (node == null || node.IsDir) return;
            string fullPath = node.Path;
            string rel = Relative(fullPath);
            string current = _fileRemarks.TryGetValue(rel, out var r) ? r : "";
            string? res = InputDialog.Prompt(this, "设置别名",
                $"为文件 \"{Path.GetFileName(fullPath)}\" 设置别名：（留空则清除别名）", current, allowEmpty: true);
            if (res == null) return;
            var trimmed = res.Trim();
            if (trimmed == current) return;
            CsvSettings.SetFileRemark(_rootDir, rel, trimmed);
            if (trimmed.Length == 0) _fileRemarks.Remove(rel); else _fileRemarks[rel] = trimmed;
            node.Display = GetFileDisplayText(fullPath);
            foreach (var obj in tabs.Items)
                if (obj is TabItem ti && ti.Tag is string tp && tp.Equals(fullPath, StringComparison.OrdinalIgnoreCase))
                    SetTabHeader(ti, GetFileDisplayText(fullPath));
        }

        private void OpenInSystemEditor(string path)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = path, UseShellExecute = true, Verb = "edit" }); }
            catch
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = path, UseShellExecute = true }); }
                catch (Exception ex) { Alert.Show(this, "无法打开文件: " + Toast.Shorten(ex.Message), "错误"); }
            }
        }

        private void OpenInFolder(string fullPath)
        {
            try
            {
                string folder = File.Exists(fullPath) ? Path.GetDirectoryName(fullPath) ?? "" : fullPath;
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
                string arg = File.Exists(fullPath) ? $"/select,\"{fullPath}\"" : $"\"{folder}\"";
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                { FileName = "explorer", Arguments = arg, UseShellExecute = true });
            }
            catch (Exception ex) { Alert.Show(this, "无法打开文件夹: " + Toast.Shorten(ex.Message), "错误"); }
        }

        private void OpenHistoryCompare(string fullPath)
        {
            if (!File.Exists(fullPath)) return;
            var vcsType = VersionControlHelper.DetectVcs(fullPath);
            if (vcsType == VcsType.None)
            {
                Alert.Show(this, "此文件不受 SVN 或 Git 管控，无法进行历史记录对比。", "非受控文件");
                return;
            }

            var dir = Path.GetDirectoryName(fullPath) ?? "";
            var ext = Path.GetExtension(fullPath).ToLowerInvariant();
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
            string relPath;
            if (!string.IsNullOrEmpty(_rootDir) && fullPath.StartsWith(_rootDir, StringComparison.OrdinalIgnoreCase))
                relPath = fullPath.Substring(_rootDir.Length).TrimStart(Path.DirectorySeparatorChar);
            else
                relPath = Path.GetFileName(fullPath);
            var columnVisibility = CsvSettings.GetColumnVisibility(_rootDir, relPath);
            var form = new VersionCompareForm(fullPath, vcsType, frozenRows, headerRowIndex,
                rootDir: _rootDir, columnVisibility: columnVisibility,
                uniqueColumnIndex: uniqueColumnIndex, mappingRowIndex: mappingRowIndex,
                cache: _cache);
            form.Show();
        }

        // ==================== 在页签中打开冲突解决面板 ====================
        /// <summary>在右侧页签中打开冲突解决面板（口径同 WinForms CsvReaderForm.OpenConflictResolveInTab）。</summary>
        private async Task OpenConflictResolveInTab(string filePath)
        {
            // 检查是否已打开该文件的冲突解决页签
            foreach (var obj in tabs.Items)
            {
                if (obj is TabItem existing && existing.Content is ConflictResolveControl crc &&
                    string.Equals(crc.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                {
                    tabs.SelectedItem = existing;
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
                    Alert.ShowError(this, $"无法读取文件: {filePath}", "错误");
                    return;
                }

                // 加载远程版本
                var tempDir = Path.Combine(Path.GetTempPath(), $"wxd_conflict_load_{Guid.NewGuid():N}");
                Directory.CreateDirectory(tempDir);

                var vcsType = VersionControlHelper.DetectVcs(_rootDir);
                string? remoteRevision = null;
                if (vcsType == VcsType.Git)
                    remoteRevision = "MERGE_HEAD";
                else if (vcsType == VcsType.Svn)
                    remoteRevision = "BASE";

                System.Data.DataTable? remoteData = null;
                FileTableData? remoteFileData = null;
                if (!string.IsNullOrEmpty(remoteRevision))
                {
                    var exportResult = await VersionControlHelper.ExportRevisionAsync(
                        filePath, vcsType, remoteRevision, tempDir);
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

                var control = new ConflictResolveControl(filePath, vcsType,
                    remoteData, localData,
                    frozenRows, headerRowIndex,
                    rootDir: _rootDir,
                    uniqueColumnIndex: uniqueColumnIndex,
                    mappingRowIndex: mappingRowIndex,
                    remoteFileData: remoteFileData,
                    localFileData: localFileData,
                    cache: _cache);

                var tab = new TabItem { Content = control, Tag = filePath };
                SetTabHeader(tab, $"⚠️ 冲突: {Path.GetFileName(filePath)}");
                tabs.Items.Add(tab);
                tabs.SelectedItem = tab;

                // 监听保存完成事件
                control.SaveCompleted += (_, _) =>
                {
                    VcsStatusCache.Invalidate(_rootDir);
                    _ = VcsStatusCache.RefreshAsync(_rootDir);
                    if (_showConflictOnly) ApplyFileFilter();
                };

                // 异步加载对比数据
                await control.LoadComparisonAsync();

                // 清理临时文件
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
            catch (Exception ex)
            {
                Alert.ShowError(this, $"打开冲突解决面板失败: {ex.Message}", "错误", ex);
            }
        }

        // ==================== VCS 更新 / 冲突过滤 ====================

        private async void OnVcsUpdate(object sender, RoutedEventArgs e)
        {
            var vcs = VersionControlHelper.DetectVcs(_rootDir);
            if (vcs == VcsType.None) { Toast.ShowToast("当前目录不是 SVN 或 Git 工作副本", ToastKind.Warning); return; }
            btnVcsUpdate.IsEnabled = false;
            try
            {
                var result = await VersionControlHelper.UpdateAsync(_rootDir, vcs);
                if (!result.Started) Toast.ShowToast(result.ErrorMessage ?? "更新失败", ToastKind.Error, 5000);
                else if (result.Success) Toast.ShowToast("更新完成", ToastKind.Info);
                else Toast.ShowToast("更新失败（ExitCode: " + result.ExitCode + "）", ToastKind.Error, 5000);
                StartScan();
                ApplyFileFilter();
            }
            catch (Exception ex) { Toast.ShowToast("更新出错: " + Toast.Shorten(ex.Message), ToastKind.Error, 5000); }
            finally { btnVcsUpdate.IsEnabled = true; }
        }

        private void OnConflictOnlyChanged(object sender, RoutedEventArgs e)
        {
            _showConflictOnly = chkConflictOnly.IsChecked == true;
            ApplyFileFilter();
        }

        // ==================== 刷新 / 帮助 ====================

        private void OnRefreshDir(object sender, RoutedEventArgs e)
        {
            ReloadRemarks();
            StartScan();
            ApplyFileFilter();
        }

        private void OnHelp(object sender, RoutedEventArgs e)
        {
            Alert.Show(this,
                "表格阅读器使用说明：\n" +
                "• 左侧树中单击表格文件即可在右侧打开页签；\n" +
                "• 文件名过滤支持 || 与 &&，匹配相对路径或备注；\n" +
                "• 内容搜索会扫描当前根目录下所有表格文件；\n" +
                "• 右键文件可设置别名、复制路径、打开所在文件夹。",
                "使用说明");
        }

        // ==================== 页签 ====================

        /// <summary>关联跳转：打开目标表并按值过滤，直接落到相关那一行。</summary>
        public void OpenLinked(string path, string value)
        {
            OpenFile(path);
            if (tabs.SelectedItem is TabItem { Content: TablePane pane }) pane.SetContentFilter(value);
        }

        public void OpenFile(string path)
        {
            if (!File.Exists(path))
            {
                Toast.ShowToast("文件不存在: " + path, ToastKind.Warning);
                return;
            }
            foreach (var obj in tabs.Items)
            {
                if (obj is TabItem existing && existing.Content is TablePane pane &&
                    string.Equals(pane.FilePath, path, StringComparison.OrdinalIgnoreCase))
                {
                    tabs.SelectedItem = existing;
                    return;
                }
            }

            try
            {
                var content = new TablePane(_cache, path, _rootDir);
                var tab = new TabItem { Content = content, Tag = path };
                SetTabHeader(tab, GetFileDisplayText(path));
                tabs.Items.Add(tab);
                tabs.SelectedItem = tab;
            }
            catch (Exception ex)
            {
                Alert.ShowException(this, ex, "打开表格失败");
            }
        }

        private void SetTabHeader(TabItem tab, string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            var close = new TextBlock
            {
                Text = "✕",
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 10,
                Cursor = Cursors.Hand
            };
            var closeStyle = new Style(typeof(TextBlock));
            closeStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty,
                new DynamicResourceExtension("Tk.Muted")));
            var selectedTrigger = new DataTrigger
            {
                Binding = new Binding("IsSelected")
                {
                    RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(TabItem), 1)
                },
                Value = true
            };
            selectedTrigger.Setters.Add(new Setter(TextBlock.ForegroundProperty,
                new DynamicResourceExtension("Tk.AccentText")));
            closeStyle.Triggers.Add(selectedTrigger);
            close.Style = closeStyle;
            close.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseTab(tab); };
            sp.Children.Add(close);
            // 路径提示只挂在页签头上，不能挂在 TabItem 上，否则会继承到表格内容区误弹路径 Tips
            sp.ToolTip = tab.Tag as string;
            tab.Header = sp;
            tab.ContextMenu = BuildTabContextMenu(tab);
        }

        private void CloseTab(TabItem tab)
        {
            if (tab.Content is TablePane pane && !pane.ForceFlushBeforeClose()) return;
            CleanupContent(tab.Content);
            tabs.Items.Remove(tab);
        }

        private void CloseOtherTabs(TabItem keep)
        {
            foreach (var obj in tabs.Items.Cast<object>().ToList())
            {
                if (obj is not TabItem t || ReferenceEquals(t, keep)) continue;
                if (t.Content is TablePane pane && !pane.ForceFlushBeforeClose()) return; // 遇到拒绝即停
                CleanupContent(t.Content);
                tabs.Items.Remove(t);
            }
        }

        private void CloseAllTabs()
        {
            foreach (var obj in tabs.Items.Cast<object>().ToList())
            {
                if (obj is not TabItem t) continue;
                if (t.Content is TablePane pane && !pane.ForceFlushBeforeClose()) return; // 遇到拒绝即停
                CleanupContent(t.Content);
                tabs.Items.Remove(t);
            }
        }

        private static void CleanupContent(object? content)
        {
            if (content == null) return;
            if (content is TablePane pane)
            {
                pane.Cleanup();
                return;
            }
            if (content is DependencyObject d)
            {
                try
                {
                    foreach (var child in LogicalTreeHelper.GetChildren(d))
                        if (child is DependencyObject cd) CleanupContent(cd);
                }
                catch { }
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr min, IntPtr max);

        private static void ReleaseMemorySoon()
        {
            _ = Task.Run(() =>
            {
                try
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                    SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
                }
                catch { }
            });
        }

        /// <summary>页签右键菜单（顺序同 WinForms：复制文件名/路径、编辑文件、关闭当前/其它/全部）。</summary>
        private ContextMenu BuildTabContextMenu(TabItem tab)
        {
            var menu = new ContextMenu();
            string path = tab.Tag as string ?? "";
            menu.Items.Add(MenuItem("复制文件名", () => { try { Clipboard.SetText(Path.GetFileNameWithoutExtension(path)); } catch { } }));
            menu.Items.Add(MenuItem("复制文件路径", () => { try { Clipboard.SetText(path); } catch { } }));
            menu.Items.Add(MenuItem("编辑文件", () => { if (File.Exists(path)) OpenInSystemEditor(path); }));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("关闭当前页签", () => CloseTab(tab)));
            menu.Items.Add(MenuItem("关闭其它页签", () => CloseOtherTabs(tab), tabs.Items.Count > 1));
            menu.Items.Add(MenuItem("关闭全部页签", CloseAllTabs));
            return menu;
        }

        /// <summary>右上角 ▼ 页签下拉：每个页签一项，当前项勾选加粗，点击切换。</summary>
        private void OnTabListMenu(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu();
            foreach (var obj in tabs.Items)
            {
                if (obj is not TabItem tab) continue;
                bool active = ReferenceEquals(tab, tabs.SelectedItem);
                var mi = new MenuItem { Header = TabTitle(tab), IsCheckable = true, IsChecked = active };
                if (active) mi.FontWeight = FontWeights.Bold;
                var t = tab;
                mi.Click += (_, _) => tabs.SelectedItem = t;
                menu.Items.Add(mi);
            }
            menu.PlacementTarget = (Button)sender;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private static string TabTitle(TabItem tab)
        {
            if (tab.Header is StackPanel sp && sp.Children.Count > 0 && sp.Children[0] is TextBlock tb) return tb.Text;
            return tab.Header?.ToString() ?? "";
        }

        /// <summary>关窗时逐页签落盘；任一页签仍有未保存修改且用户拒绝丢弃则取消关闭。</summary>
        private void OnClosing(object? sender, CancelEventArgs e)
        {
            foreach (var obj in tabs.Items)
                if (obj is TabItem { Content: TablePane pane } && !pane.ForceFlushBeforeClose())
                {
                    e.Cancel = true;
                    return;
                }
        }
    }
}
