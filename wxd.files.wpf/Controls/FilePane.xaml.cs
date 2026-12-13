using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 单个文件窗格：页签 + 导航 + 面包屑 + 列表 + 底部过滤。
    /// 对应 WinForms 的 TabbedFileBrowserPanel/FileBrowserPanel，但列表用 ListView 绑定，
    /// 不再自绘行，所以行高、选中色、斑马纹都靠样式触发器，切皮肤时不需要整树刷色。
    /// </summary>
    public partial class FilePane : UserControl
    {
        private static readonly Brush FolderBrush = Freeze(Color.FromRgb(0xF2, 0xC1, 0x4E));

        /// <summary>页签项。Title/IsActive 必须是属性，WPF 绑定不认字段。</summary>
        private sealed class PaneTab : INotifyPropertyChanged
        {
            public int Index { get; set; }
            public string Title { get; set; } = "";
            public bool Closable { get; } = true;
            public string Directory { get; set; } = "";

            private bool _isActive;
            public bool IsActive
            {
                get => _isActive;
                set { _isActive = value; PropertyChanged?.Invoke(this, ArgIsActive); }
            }

            private static readonly PropertyChangedEventArgs ArgIsActive = new(nameof(IsActive));
            public event PropertyChangedEventHandler? PropertyChanged;
        }

        private sealed class Entry
        {
            public string Name { get; set; } = "";
            public string FullPath { get; set; } = "";
            public bool IsDir { get; set; }
            public DateTime ModifiedAt { get; set; }
            public long Length { get; set; }
            public string Modified { get; set; } = "";
            public string Size { get; set; } = "";
            public string Glyph { get; set; } = "";
            public Brush GlyphBrush { get; set; } = FolderBrush;
            public Brush NameBrush { get; set; } = Brushes.Transparent;
        }

        private readonly ObservableCollection<PaneTab> _tabs = new();
        private readonly ObservableCollection<Entry> _items = new();
        private readonly List<string> _history = new();
        private int _historyPos = -1;
        private SortField _sortField = SortField.Name;
        private SortDirection _sortDir = SortDirection.Ascending;

        private PaneTab? Current => _tabs.FirstOrDefault(t => t.IsActive);

        public FilePane()
        {
            InitializeComponent();
            tabs.ItemsSource = _tabs;
            lst.ItemsSource = _items;
            lst.AlternationCount = 2;
            Theme.Changed += OnThemeChanged;
            Unloaded += (_, _) => Theme.Changed -= OnThemeChanged;
        }

        /// <summary>从设置档恢复页签并打开活动页签的目录。</summary>
        public void Restore(int paneIndex, string fallbackDirectory)
        {
            int count = Math.Clamp(AppStateStore.GetPaneTabCount(paneIndex), 1, 12);
            for (int i = 0; i < count; i++)
            {
                var st = AppStateStore.GetTabState(paneIndex, i);
                string dir = st.Directory;
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) dir = fallbackDirectory;
                AddTab(dir, activate: false);
            }
            if (_tabs.Count == 0) return;
            int active = Math.Clamp(AppStateStore.GetPaneActiveTab(paneIndex), 0, _tabs.Count - 1);
            Activate(_tabs[active]);
            if (!string.IsNullOrEmpty(_tabs[active].Directory)) Load();
        }

        public void OpenDirectory(string path)
        {
            if (!Directory.Exists(path)) return;
            if (Current == null) AddTab(path, activate: true);
            else Navigate(path);
        }

        private void AddTab(string directory, bool activate)
        {
            var tab = new PaneTab
            {
                Index = _tabs.Count,
                Title = string.IsNullOrEmpty(directory) ? "新页签" : LeafName(directory),
                Directory = directory
            };
            _tabs.Add(tab);
            for (int i = 0; i < _tabs.Count; i++) _tabs[i].Index = i;
            if (activate) Activate(tab);
        }

        private static string LeafName(string path)
        {
            var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            int idx = trimmed.LastIndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });
            return idx >= 0 && idx < trimmed.Length - 1 ? trimmed.Substring(idx + 1) : trimmed;
        }

        private void Activate(PaneTab tab)
        {
            foreach (var t in _tabs) t.IsActive = ReferenceEquals(t, tab);
            _history.Clear();
            _historyPos = -1;
            Navigate(tab.Directory, pushHistory: false);
        }

        private void Navigate(string directory) => Navigate(directory, pushHistory: true);

        private void Navigate(string directory, bool pushHistory)
        {
            if (string.IsNullOrEmpty(directory))
            {
                _items.Clear();
                txtDirs.Text = "文件夹: 0";
                txtFiles.Text = "文件: 0";
                return;
            }
            if (!Directory.Exists(directory))
            {
                Toast.ShowToast("目录不存在: " + directory, ToastKind.Warning);
                return;
            }

            var tab = Current;
            if (tab != null)
            {
                tab.Directory = directory;
                tab.Title = LeafName(directory);
            }

            if (pushHistory)
            {
                if (_historyPos < _history.Count - 1) _history.RemoveRange(_historyPos + 1, _history.Count - _historyPos - 1);
                _history.Add(directory);
                _historyPos = _history.Count - 1;
            }

            Load();
            RefreshCrumbs(directory);
            cmbPath.Text = directory;
        }

        private void Load()
        {
            var tab = Current;
            _items.Clear();
            if (tab == null || string.IsNullOrEmpty(tab.Directory)) return;

            var matcher = ContentFilterMatcher.Parse(txtFilter.Text);
            List<Entry> dirs = new(), files = new();
            try
            {
                foreach (var d in Directory.EnumerateDirectories(tab.Directory))
                {
                    var di = new DirectoryInfo(d);
                    if (!CsvSettings.ShowHiddenFiles && (di.Attributes & FileAttributes.Hidden) != 0) continue;
                    if (!matcher.Matches(di.Name)) continue;
                    dirs.Add(new Entry
                    {
                        Name = di.Name,
                        FullPath = di.FullName,
                        IsDir = true,
                        ModifiedAt = di.LastWriteTime,
                        Modified = di.LastWriteTime.ToString("yyyy-MM-dd HH:mm")
                    });
                }
                foreach (var f in Directory.EnumerateFiles(tab.Directory))
                {
                    var fi = new FileInfo(f);
                    if (!CsvSettings.ShowHiddenFiles && (fi.Attributes & FileAttributes.Hidden) != 0) continue;
                    if (!matcher.Matches(fi.Name)) continue;
                    files.Add(new Entry
                    {
                        Name = fi.Name,
                        FullPath = fi.FullName,
                        IsDir = false,
                        ModifiedAt = fi.LastWriteTime,
                        Length = SafeLength(fi),
                        Modified = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                        Size = HumanSize(SafeLength(fi))
                    });
                }
            }
            catch (Exception ex)
            {
                Toast.ShowToast("读取目录失败: " + Toast.Shorten(ex.Message), ToastKind.Error);
                return;
            }

            Sort(dirs);
            Sort(files);
            foreach (var e in dirs.Concat(files))
            {
                ApplyStyle(e);
                _items.Add(e);
            }

            txtDirs.Text = "文件夹: " + dirs.Count;
            txtFiles.Text = "文件: " + files.Count;
        }

        private static long SafeLength(FileInfo fi)
        {
            try { return fi.Length; } catch { return 0; }
        }

        private static string HumanSize(long bytes) => bytes switch
        {
            < 1024 => bytes + " B",
            < 1024 * 1024 => (bytes / 1024.0).ToString("0.#") + " KB",
            < 1024L * 1024 * 1024 => (bytes / 1024.0 / 1024.0).ToString("0.#") + " MB",
            _ => (bytes / 1024.0 / 1024.0 / 1024.0).ToString("0.##") + " GB"
        };

        /// <summary>图标与文字色：目录用暖黄文件夹字形，表文件用 Link 色（和 WinForms 里“可点开的表”一致）。</summary>
        private void ApplyStyle(Entry e)
        {
            e.Glyph = e.IsDir ? "" : ExtensionGlyph(e.Name);
            e.GlyphBrush = e.IsDir ? FolderBrush : Freeze(Theme.P.Muted);
            e.NameBrush = Freeze(IsTableFile(e.Name) ? Theme.P.Link : Theme.P.Text);
        }

        private static bool IsTableFile(string name)
        {
            var ext = Path.GetExtension(name).ToLowerInvariant();
            return ext is ".csv" or ".xlsx" or ".xls" or ".xlsm";
        }

        private static string ExtensionGlyph(string name) => Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".csv" or ".tsv" or ".xls" or ".xlsx" or ".xlsm" => "",
            ".txt" or ".log" or ".md" => "",
            ".json" or ".xml" or ".yaml" or ".yml" => "",
            ".bat" or ".cmd" or ".ps1" => "",
            _ => ""
        };

        private static SolidColorBrush Freeze(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private void Sort(List<Entry> list)
        {
            bool asc = _sortDir == SortDirection.Ascending;
            var cmp = new NaturalStringComparer(asc ? SortOrder.Ascending : SortOrder.Descending);
            switch (_sortField)
            {
                case SortField.Name:
                    list.Sort((a, b) => cmp.Compare(a.Name, b.Name));
                    break;
                case SortField.Modified:
                    list.Sort((a, b) => asc ? b.ModifiedAt.CompareTo(a.ModifiedAt) : a.ModifiedAt.CompareTo(b.ModifiedAt));
                    break;
                default:
                    list.Sort((a, b) => asc ? b.Length.CompareTo(a.Length) : a.Length.CompareTo(b.Length));
                    break;
            }
        }

        private enum SortField { Name, Modified, Size }
        private enum SortDirection { Ascending, Descending }

        private void RefreshCrumbs(string directory)
        {
            var list = new List<Crumb>();
            var path = directory;
            while (!string.IsNullOrEmpty(path))
            {
                list.Insert(0, new Crumb(LeafName(path), path));
                var parent = Path.GetDirectoryName(path.TrimEnd('\\'));
                path = parent == path ? "" : parent ?? "";
            }
            crumbs.ItemsSource = list;
        }

        private readonly record struct Crumb(string Name, string Path);

        private void OnThemeChanged()
        {
            foreach (var e in _items) ApplyStyle(e);
        }

        private void OnTabClick(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is int idx && idx < _tabs.Count) Activate(_tabs[idx]);
        }

        private void OnTabClose(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if ((sender as FrameworkElement)?.Tag is not int idx || idx >= _tabs.Count) return;
            bool wasActive = _tabs[idx].IsActive;
            _tabs.RemoveAt(idx);
            for (int i = 0; i < _tabs.Count; i++) _tabs[i].Index = i;
            if (_tabs.Count == 0)
            {
                AddTab(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), activate: true);
                return;
            }
            if (wasActive) Activate(_tabs[Math.Min(idx, _tabs.Count - 1)]);
        }

        private void OnTabAdd(object sender, RoutedEventArgs e)
            => AddTab(Current?.Directory ?? "C:\\", activate: true);

        private void OnBack(object sender, RoutedEventArgs e)
        {
            if (_historyPos <= 0) return;
            _historyPos--;
            Navigate(_history[_historyPos], pushHistory: false);
        }

        private void OnForward(object sender, RoutedEventArgs e)
        {
            if (_historyPos >= _history.Count - 1) return;
            _historyPos++;
            Navigate(_history[_historyPos], pushHistory: false);
        }

        private void OnUp(object sender, RoutedEventArgs e)
        {
            var dir = Current?.Directory;
            if (string.IsNullOrEmpty(dir)) return;
            var parent = Path.GetDirectoryName(dir.TrimEnd('\\'));
            if (!string.IsNullOrEmpty(parent)) Navigate(parent);
        }

        private void OnPathKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            var text = cmbPath.Text;
            if (Directory.Exists(text)) Navigate(text);
            else Toast.ShowToast("目录不存在: " + text, ToastKind.Warning);
        }

        private void OnCrumbClick(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is string path) Navigate(path);
        }

        private void OnFilterChanged(object sender, TextChangedEventArgs e) => Load();

        private void OnSortName(object sender, RoutedEventArgs e)
        {
            if (_sortField == SortField.Name)
                _sortDir = _sortDir == SortDirection.Ascending ? SortDirection.Descending : SortDirection.Ascending;
            else
            {
                _sortField = SortField.Name;
                _sortDir = SortDirection.Ascending;
            }
            ((GridViewColumnHeader)sender).Content = "名称 " + (_sortDir == SortDirection.Ascending ? "▲" : "▼");
            Load();
        }

        private void OnItemActivate(object sender, MouseButtonEventArgs e)
        {
            if (lst.SelectedItem is not Entry entry) return;
            if (entry.IsDir) { Navigate(entry.FullPath); return; }
            if (IsTableFile(entry.Name)) { OpenInReader(entry.FullPath); return; }
            // 日志/文本阅读器还没移植过来，先给出明确反馈而不是静默无响应
            Toast.ShowToast("文本阅读器（WPF 版）待接入: " + entry.Name, ToastKind.Info, 1600);
        }

        private void OnOpenReader(object sender, RoutedEventArgs e)
        {
            var entry = lst.SelectedItem as Entry;
            if (entry != null && !entry.IsDir && IsTableFile(entry.Name)) { OpenInReader(entry.FullPath); return; }
            ReaderWindow.Show(Window.GetWindow(this), Current?.Directory);
        }

        /// <summary>用当前页签目录作为阅读器根目录打开表格，配置档口径和 WinForms 一致。</summary>
        private void OpenInReader(string file)
            => ReaderWindow.Show(Window.GetWindow(this), Current?.Directory, file);

        private void OnMore(object sender, RoutedEventArgs e)
            => Toast.ShowToast("窗格菜单（WPF 版）待接入", ToastKind.Info, 1600);

        /// <summary>把当前页签状态写回设置档（保存状态/关窗时调用）。</summary>
        public void SaveState(int paneIndex)
        {
            AppStateStore.SetPaneTabCount(paneIndex, Math.Max(1, _tabs.Count));
            for (int i = 0; i < _tabs.Count; i++)
            {
                AppStateStore.SetTabState(paneIndex, i, new TabPageState
                {
                    Directory = _tabs[i].Directory,
                    Filter = txtFilter.Text,
                    SortField = (int)_sortField,
                    SortDirection = (int)_sortDir
                });
            }
            AppStateStore.SetPaneActiveTab(paneIndex, Math.Max(0, _tabs.IndexOf(Current!)));
        }
    }
}
