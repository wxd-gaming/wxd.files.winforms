using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 表格阅读器：左侧目录树 + 文件列表，右侧多页签表格。
    /// 对应 WinForms 的 CsvReaderForm。解析/缓存/设置全部复用逻辑层，
    /// 这一层只管"选目录 → 选文件 → 开页签"。
    /// </summary>
    public partial class ReaderWindow : Window
    {
        private sealed class DirNode
        {
            public string Name { get; set; } = "";
            public string Path { get; set; } = "";
            public bool Loaded { get; set; }
            public ObservableCollection<DirNode> Children { get; } = new();
        }

        private sealed class FileItem
        {
            public string Name { get; set; } = "";
            public string FullPath { get; set; } = "";
            public string Remark { get; set; } = "";
        }

        private static readonly string[] TableExtensions = { ".csv", ".xlsx", ".xls", ".xlsm" };

        private readonly FileDataCache _cache = new();
        private readonly string _rootDir;
        private readonly DispatcherTimer _debounce;
        private string _currentDir = "";

        /// <summary>打开阅读器；directory 为空时回退到设置里记的上次目录。</summary>
        public static ReaderWindow Show(Window? owner, string? directory, string? file = null)
        {
            string dir = directory ?? "";
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                dir = CsvSettings.CsvReaderLastDirectory;
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) dir = @"C:\";
            }
            var win = new ReaderWindow(dir, file) { Owner = owner };
            win.Show();
            return win;
        }

        private ReaderWindow(string rootDir, string? file)
        {
            InitializeComponent();
            // 盘符根目录的结尾反斜杠不能去（"C:" 会变成 C 盘当前目录，且设置档键名对不上）
            _rootDir = rootDir.Length > 3 ? rootDir.TrimEnd(Path.DirectorySeparatorChar) : rootDir;
            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _debounce.Tick += (_, _) => { _debounce.Stop(); LoadFiles(); };
            Closed += (_, _) => _cache.Dispose();
            CsvSettings.CsvReaderLastDirectory = rootDir;

            var root = new DirNode { Name = string.IsNullOrEmpty(_rootDir) ? "此电脑" : _rootDir, Path = _rootDir };
            tree.Items.Add(root);
            Expand(root);
            txtRoot.Text = _rootDir;
            // SelectedItem 是只读的，展开后由用户点选；这里直接把当前目录初始化成根
            _currentDir = _rootDir;
            LoadFiles();

            if (!string.IsNullOrEmpty(file)) OpenFile(file!);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            Theme.ApplyCaption(this);
        }

        // ============ 目录树 ============

        private static bool IsTable(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            return Array.IndexOf(TableExtensions, ext) >= 0;
        }

        /// <summary>先塞一个占位子节点让节点带出展开箭头，真正枚举推迟到 Expanded。</summary>
        private static void Expand(DirNode node)
        {
            node.Children.Add(new DirNode { Name = "…" });
        }

        private void OnTreeExpanded(object sender, RoutedEventArgs e)
        {
            if ((e.OriginalSource as TreeViewItem)?.DataContext is DirNode node) EnsureChildren(node);
        }

        private void EnsureChildren(DirNode node)
        {
            if (node.Loaded) return;
            node.Children.Clear();
            node.Loaded = true;
            try
            {
                foreach (var d in Directory.EnumerateDirectories(node.Path))
                {
                    var di = new DirectoryInfo(d);
                    if (!CsvSettings.ShowHiddenFiles && (di.Attributes & FileAttributes.Hidden) != 0) continue;
                    var child = new DirNode { Name = di.Name, Path = di.FullName };
                    Expand(child);
                    node.Children.Add(child);
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }

        private void OnTreeChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (e.NewValue is not DirNode node) return;
            EnsureChildren(node);
            _currentDir = node.Path;
            LoadFiles();
        }

        // ============ 文件列表 ============

        private void OnNameFilterChanged(object sender, TextChangedEventArgs e)
        {
            _debounce.Stop();
            _debounce.Start();
        }

        private void LoadFiles()
        {
            files.ItemsSource = null;
            if (string.IsNullOrEmpty(_currentDir) || !Directory.Exists(_currentDir)) return;

            var matcher = ContentFilterMatcher.Parse(txtNameFilter.Text);
            Dictionary<string, string> remarks;
            try { remarks = CsvSettings.GetFileRemarksByDirectory(_rootDir); }
            catch { remarks = new Dictionary<string, string>(); }

            var list = new List<FileItem>();
            try
            {
                foreach (var f in Directory.EnumerateFiles(_currentDir))
                {
                    if (!IsTable(f)) continue;
                    var fi = new FileInfo(f);
                    if (!CsvSettings.ShowHiddenFiles && (fi.Attributes & FileAttributes.Hidden) != 0) continue;
                    if (!matcher.Matches(fi.Name)) continue;
                    list.Add(new FileItem
                    {
                        Name = fi.Name,
                        FullPath = fi.FullName,
                        Remark = remarks.TryGetValue(Relative(fi.FullName), out var r) ? r : ""
                    });
                }
            }
            catch (Exception ex)
            {
                Toast.ShowToast("读取目录失败: " + Toast.Shorten(ex.Message), ToastKind.Warning);
                return;
            }

            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            files.ItemsSource = list;
        }

        private string Relative(string fullPath) =>
            fullPath.StartsWith(_rootDir, StringComparison.OrdinalIgnoreCase)
                ? fullPath.Substring(_rootDir.Length).TrimStart(Path.DirectorySeparatorChar)
                : Path.GetFileName(fullPath);

        private void OnFileActivate(object sender, RoutedEventArgs e)
        {
            if (files.SelectedItem is FileItem item) OpenFile(item.FullPath);
        }

        // ============ 页签 ============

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
                var tab = new TabItem { Content = content, Header = Path.GetFileName(path), Tag = path };
                tabs.Items.Add(tab);
                tabs.SelectedItem = tab;
            }
            catch (Exception ex)
            {
                Alert.ShowException(this, ex, "打开表格失败");
            }
        }

        private void OnOpenFile(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择表格文件",
                Filter = "表格文件|*.csv;*.xlsx;*.xls;*.xlsm|所有文件|*.*",
                InitialDirectory = Directory.Exists(_currentDir) ? _currentDir : _rootDir,
                Multiselect = true
            };
            if (dlg.ShowDialog(this) != true) return;
            foreach (var f in dlg.FileNames) OpenFile(f);
        }

        private void OnCloseTab(object sender, RoutedEventArgs e)
        {
            if (tabs.SelectedItem is not TabItem tab) return;
            tabs.Items.Remove(tab);
        }
    }
}
