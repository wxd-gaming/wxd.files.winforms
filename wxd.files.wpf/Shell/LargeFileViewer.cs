using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 日志分析窗口（对齐 WinForms LargeFileViewer）：
    /// 左侧递归文本文件列表 + 过滤，右侧多标签承载 LargeFileReaderControl。
    /// </summary>
    public sealed class LargeFileViewer : Window
    {
        private sealed class LogFileEntry
        {
            public string Name { get; set; } = "";
            public string FullPath { get; set; } = "";
            public string RelativePath { get; set; } = "";
            public ImageSource? Icon { get; set; }
        }

        private string _currentDir;
        private List<LogFileEntry> _allFiles = new();
        private CancellationTokenSource? _loadingCts;
        private DispatcherTimer? _filterTimer;
        private readonly ObservableCollection<LogFileEntry> _fileItems = new();
        private readonly Dictionary<string, ImageSource?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
        private ImageSource? _defaultIcon;
        private readonly Dictionary<TabItem, string> _tabTitles = new();

        private ListView _lstFiles = null!;
        private GridViewColumn _colFile = null!;
        private TextBox _txtFilter = null!;
        private TextBlock _lblFilterPlaceholder = null!;
        private TextBlock _lblFileCount = null!;
        private TextBlock _lblEmpty = null!;
        private TabControl _tabs = null!;
        private Button _btnTabMenu = null!;

        private static readonly HashSet<string> _textExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".txt", ".log", ".csv", ".json", ".xml", ".yaml", ".yml", ".ini", ".cfg", ".conf",
            ".cs", ".cpp", ".c", ".h", ".hpp", ".py", ".js", ".ts", ".jsx", ".tsx",
            ".java", ".rb", ".go", ".rs", ".swift", ".kt", ".dart",
            ".md", ".rst", ".html", ".css", ".scss", ".less",
            ".sql", ".sh", ".bat", ".ps1", ".vbs",
            ".cfg", ".config", ".props", ".targets",
            ".sln", ".csproj", ".vcxproj",
            ".json", ".xml", ".yml", ".yaml", ".toml"
        };

        public LargeFileViewer(string? initialDir = null)
        {
            _currentDir = initialDir ?? "";
            Title = "日志分析";
            Width = 1200;
            Height = 800;
            MinWidth = 800;
            MinHeight = 600;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            WindowState = WindowState.Maximized;
            SetResourceReference(StyleProperty, "TkWindow");

            BuildUi();
            AppBackground.AttachWindow(this);
            Closed += (_, _) => ShutdownWindow();
            if (!string.IsNullOrEmpty(_currentDir) && Directory.Exists(_currentDir))
                LoadFilesAsync();
            UpdateTitle();
        }

        private static Style StyleOf(string key) => (Style)Application.Current.Resources[key];

        private void BuildUi()
        {
            var root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(400), MinWidth = 200 });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // ==================== 左侧面板 ====================
            var left = new DockPanel();
            var leftTop = new Border { Padding = new Thickness(10, 8, 10, 8) };
            leftTop.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            var topStack = new StackPanel();
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal };
            var btnSelect = new Button { Content = "选择目录", Style = StyleOf("TkButton"), Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand };
            btnSelect.Click += (_, _) => OnSelectFolderClick();
            var btnRefresh = new Button { Content = "刷新", Style = StyleOf("TkGhostButton"), Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand };
            btnRefresh.Click += (_, _) => OnRefreshClick();
            var btnHelp = new Button { Content = "使用说明", Style = StyleOf("TkGhostButton"), Cursor = Cursors.Hand };
            btnHelp.Click += (_, _) => OnHelpClick();
            btnRow.Children.Add(btnSelect);
            btnRow.Children.Add(btnRefresh);
            btnRow.Children.Add(btnHelp);
            topStack.Children.Add(btnRow);

            var filterGrid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            _txtFilter = new TextBox { Style = StyleOf("TkInput") };
            _txtFilter.TextChanged += (_, _) =>
            {
                _lblFilterPlaceholder.Visibility = string.IsNullOrEmpty(_txtFilter.Text) ? Visibility.Visible : Visibility.Collapsed;
                _filterTimer?.Stop();
                _filterTimer?.Start();
            };
            _txtFilter.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { _txtFilter.Text = ""; e.Handled = true; }
            };
            _lblFilterPlaceholder = new TextBlock
            {
                Text = "过滤文件名...",
                IsHitTestVisible = false,
                Margin = new Thickness(7, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _lblFilterPlaceholder.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            filterGrid.Children.Add(_txtFilter);
            filterGrid.Children.Add(_lblFilterPlaceholder);
            topStack.Children.Add(filterGrid);

            _lblFileCount = new TextBlock { Text = "共 0 个文件", Margin = new Thickness(2, 6, 0, 0) };
            _lblFileCount.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblFileCount.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            _lblFileCount.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            topStack.Children.Add(_lblFileCount);

            leftTop.Child = topStack;
            DockPanel.SetDock(leftTop, Dock.Top);
            left.Children.Add(leftTop);

            // 文件列表（Details 单列「文件」）
            _filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _filterTimer.Tick += (_, _) => { _filterTimer!.Stop(); ApplyFileFilter(); };

            var listHost = new Grid();
            _lstFiles = new ListView
            {
                BorderThickness = new Thickness(0),
                SelectionMode = SelectionMode.Single
            };
            _lstFiles.SetResourceReference(Control.BackgroundProperty, "Tk.DataSurface");
            _lstFiles.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _lstFiles.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeList");
            _lstFiles.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            _lstFiles.PreviewMouseLeftButtonUp += OnFileListClick;
            _lstFiles.SizeChanged += (_, _) => FitFileColumn();
            _lstFiles.ItemContainerStyle = BuildListRowStyle();

            var view = new GridView();
            view.ColumnHeaderContainerStyle = BuildHeaderStyle();
            _colFile = new GridViewColumn { Header = "文件", Width = 380, CellTemplate = BuildFileCellTemplate() };
            view.Columns.Add(_colFile);
            _lstFiles.View = view;
            _lstFiles.ItemsSource = _fileItems;
            listHost.Children.Add(_lstFiles);

            _lblEmpty = new TextBlock
            {
                Text = "未找到文本文件",
                Margin = new Thickness(8, 4, 0, 0),
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Left,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            _lblEmpty.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblEmpty.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeList");
            listHost.Children.Add(_lblEmpty);
            left.Children.Add(listHost);
            root.Children.Add(left);
            Grid.SetColumn(left, 0);

            var splitter = new GridSplitter
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            splitter.SetResourceReference(Control.BackgroundProperty, "Tk.Divider");
            root.Children.Add(splitter);
            Grid.SetColumn(splitter, 1);

            // ==================== 右侧页签区 ====================
            var rightGrid = new Grid();
            _tabs = new TabControl { Style = StyleOf("TkTabs") };
            _tabs.SetResourceReference(Control.BackgroundProperty, "Tk.Window");
            _tabs.SelectionChanged += (_, _) => UpdateTitle();
            rightGrid.Children.Add(_tabs);

            _btnTabMenu = new Button
            {
                Content = "▼",
                Style = StyleOf("TkGhostButton"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 6, 0),
                Padding = new Thickness(0),
                MinWidth = 0,
                Cursor = Cursors.Hand
            };
            _btnTabMenu.SetResourceReference(FrameworkElement.WidthProperty, "Tk.ButtonHeight");
            _btnTabMenu.SetResourceReference(FrameworkElement.HeightProperty, "Tk.ButtonHeight");
            _btnTabMenu.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeCaption");
            _btnTabMenu.Click += (_, _) => ShowTabMenu();
            rightGrid.Children.Add(_btnTabMenu);

            root.Children.Add(rightGrid);
            Grid.SetColumn(rightGrid, 2);

            Content = root;
            AddWelcomeTab();
        }

        private Style BuildHeaderStyle()
        {
            var s = new Style(typeof(GridViewColumnHeader));
            s.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Tk.DataHeader")));
            s.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Tk.Text")));
            s.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("Tk.GridLine")));
            s.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            s.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 3, 6, 3)));
            s.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
            s.Setters.Add(new Setter(Control.FontFamilyProperty, new DynamicResourceExtension("Tk.Font")));
            s.Setters.Add(new Setter(Control.FontSizeProperty, new DynamicResourceExtension("Tk.FontSizeList")));
            return s;
        }

        private Style BuildListRowStyle()
        {
            var s = new Style(typeof(ListViewItem));
            s.Setters.Add(new Setter(FrameworkElement.HeightProperty, new DynamicResourceExtension("Tk.RowHeight")));
            s.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 0, 6, 0)));
            s.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            s.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Tk.Text")));
            s.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            s.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            bd.SetValue(FrameworkElement.SnapsToDevicePixelsProperty, true);
            var presenter = new FrameworkElementFactory(typeof(GridViewRowPresenter));
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(presenter);
            s.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListViewItem)) { VisualTree = bd }));
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Tk.Hover")));
            s.Triggers.Add(hover);
            var sel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            sel.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Tk.Selection")));
            sel.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Tk.SelectionText")));
            s.Triggers.Add(sel);
            return s;
        }

        private DataTemplate BuildFileCellTemplate()
        {
            var root = new FrameworkElementFactory(typeof(StackPanel));
            root.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            var img = new FrameworkElementFactory(typeof(Image));
            img.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding("Icon"));
            img.SetValue(FrameworkElement.WidthProperty, 16.0);
            img.SetValue(FrameworkElement.HeightProperty, 16.0);
            img.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0));
            img.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            img.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.HighQuality);
            root.AppendChild(img);
            var tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("RelativePath"));
            tb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            root.AppendChild(tb);
            return new DataTemplate { VisualTree = root };
        }

        private void FitFileColumn()
        {
            if (_colFile == null) return;
            double avail = _lstFiles.ActualWidth - SystemParameters.VerticalScrollBarWidth - 4;
            _colFile.Width = Math.Max(280, avail);
        }

        // ==================== 页签 ====================

        private TabItem AddWelcomeTab()
        {
            var label = new TextBlock
            {
                Text = "在左侧文件列表中选择文件打开\n或点击\"打开文件\"按钮",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            label.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeTitle");
            label.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            var host = new Grid();
            host.SetResourceReference(Panel.BackgroundProperty, "Tk.Window");
            host.Children.Add(label);
            var tab = new TabItem { Header = "欢迎", Content = host, Tag = null };
            _tabs.Items.Add(tab);
            _tabs.SelectedItem = tab;
            return tab;
        }

        private void AddFileTab(TabItem tab, string filePath, LargeFileReaderControl reader)
        {
            var fileName = Path.GetFileName(filePath);
            _tabTitles[tab] = fileName;
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var title = new TextBlock { Text = fileName, VerticalAlignment = VerticalAlignment.Center };
            var close = new TextBlock
            {
                Text = "✕",
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 10,
                Cursor = Cursors.Hand
            };
            var cs = new Style(typeof(TextBlock));
            cs.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("Tk.Muted")));
            var selTrigger = new DataTrigger
            {
                Binding = new System.Windows.Data.Binding("IsSelected")
                {
                    RelativeSource = new System.Windows.Data.RelativeSource(
                        System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(TabItem), 1)
                },
                Value = true
            };
            selTrigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("Tk.AccentText")));
            cs.Triggers.Add(selTrigger);
            close.Style = cs;
            close.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseTab(tab); };
            sp.Children.Add(title);
            sp.Children.Add(close);
            // 路径提示只挂在页签头上，避免继承到日志内容区误弹路径 Tips
            sp.ToolTip = filePath;
            tab.Header = sp;
            tab.Tag = filePath;
            tab.Content = reader;
            tab.ContextMenu = BuildTabContextMenu(tab);

            if (_tabs.Items.Count == 1 && _tabs.Items[0] is TabItem first && first.Tag == null)
                _tabs.Items.Clear();
            _tabs.Items.Add(tab);
            _tabs.SelectedItem = tab;
            UpdateTitle();
        }

        private ContextMenu BuildTabContextMenu(TabItem tab)
        {
            var menu = new ContextMenu();
            var closeCur = new MenuItem { Header = "关闭当前页签" };
            closeCur.Click += (_, _) => CloseTab(tab);
            menu.Items.Add(closeCur);
            var closeOthers = new MenuItem { Header = "关闭其它页签", IsEnabled = _tabs.Items.Count > 1 };
            closeOthers.Click += (_, _) =>
            {
                var others = _tabs.Items.OfType<TabItem>().Where(t => !ReferenceEquals(t, tab)).ToList();
                foreach (var t in others) CloseTab(t);
            };
            menu.Items.Add(closeOthers);
            var closeAll = new MenuItem { Header = "关闭全部页签", IsEnabled = _tabs.Items.Count > 0 };
            closeAll.Click += (_, _) => CloseAllTabs();
            menu.Items.Add(closeAll);
            return menu;
        }

        private string TabText(TabItem tab)
            => _tabTitles.TryGetValue(tab, out var t) ? t : (tab.Header as string ?? "欢迎");

        private void ShowTabMenu()
        {
            var menu = new ContextMenu
            {
                PlacementTarget = _btnTabMenu,
                Placement = PlacementMode.Bottom,
                HorizontalOffset = 0,
                VerticalOffset = 0,
                FontFamily = Theme.Ui,
                FontSize = Theme.ListSize
            };
            foreach (var tab in _tabs.Items.OfType<TabItem>())
            {
                bool current = ReferenceEquals(_tabs.SelectedItem, tab);
                var mi = new MenuItem
                {
                    Header = TabText(tab),
                    IsCheckable = true,
                    IsChecked = current
                };
                if (current) mi.FontWeight = FontWeights.Bold;
                var captured = tab;
                mi.Click += (_, _) => _tabs.SelectedItem = captured;
                menu.Items.Add(mi);
            }
            menu.IsOpen = true;
        }

        private void CloseTab(TabItem tab)
        {
            if (!_tabs.Items.Contains(tab)) return;
            if (tab.Content is LargeFileReaderControl reader) reader.Cleanup();
            _tabTitles.Remove(tab);
            tab.Content = null;
            _tabs.Items.Remove(tab);
            _lstFiles.SelectedItem = null;
            if (_tabs.Items.Count == 0) AddWelcomeTab();
            UpdateTitle();
        }

        private void CloseAllTabs()
        {
            var tabs = _tabs.Items.OfType<TabItem>().ToList();
            foreach (var t in tabs) CloseTab(t);
        }

        private void UpdateTitle()
        {
            string dirText = !string.IsNullOrEmpty(_currentDir) ? $" - {_currentDir}" : "";
            if (_tabs?.SelectedItem is TabItem tab && tab.Tag is string path)
                Title = $"日志分析{dirText} - {Path.GetFileName(path)}";
            else
                Title = $"日志分析{dirText}";
        }

        // ==================== 目录选择 / 扫描 / 过滤 ====================

        private void OnSelectFolderClick()
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "选择包含文本文件的目录",
                Multiselect = false
            };
            if (!string.IsNullOrEmpty(_currentDir) && Directory.Exists(_currentDir))
                dlg.InitialDirectory = _currentDir;
            if (dlg.ShowDialog(this) != true) return;
            _currentDir = dlg.FolderName;
            LoadFilesAsync();
            UpdateTitle();
        }

        private void OnRefreshClick()
        {
            if (!string.IsNullOrEmpty(_currentDir) && Directory.Exists(_currentDir))
                LoadFilesAsync();
        }

        private void OnHelpClick()
        {
            var win = new Window
            {
                Title = "使用说明 - 日志分析",
                Width = 700,
                Height = 560,
                MinWidth = 400,
                MinHeight = 300,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                Owner = this
            };
            win.SetResourceReference(StyleProperty, "TkWindow");
            var root = new DockPanel();
            var bar = new Border { Padding = new Thickness(10, 8, 10, 8), BorderThickness = new Thickness(0, 1, 0, 0) };
            bar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            bar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var close = new Button { Content = "关闭", Style = StyleOf("TkButton"), MinWidth = 76, HorizontalAlignment = HorizontalAlignment.Right };
            close.Click += (_, _) => win.Close();
            bar.Child = close;
            DockPanel.SetDock(bar, Dock.Bottom);
            var text = new TextBox
            {
                Text = LogHelpText.Help,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Style = StyleOf("TkInput")
            };
            text.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            root.Children.Add(bar);
            root.Children.Add(text);
            win.Content = root;
            win.Show();
        }

        private async void LoadFilesAsync()
        {
            _loadingCts?.Cancel();
            _loadingCts = new CancellationTokenSource();
            var token = _loadingCts.Token;
            _lblFileCount.Text = "加载中...";
            try
            {
                var files = await Task.Run(() => ScanFiles(_currentDir, token), token);
                if (token.IsCancellationRequested) return;
                _allFiles = files;
                RefreshFileList();
                ApplyFileFilter();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Alert.ShowError(this, "加载文件失败:" + GlobalConst.NewLine + ex.Message, "错误", ex);
            }
        }

        private static bool IsTextFile(string path)
        {
            var ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext)) return true;
            return _textExtensions.Contains(ext) || ext.Length <= 5;
        }

        private static List<LogFileEntry> ScanFiles(string rootDir, CancellationToken token)
        {
            var files = new List<LogFileEntry>();
            if (!string.IsNullOrEmpty(rootDir) && Directory.Exists(rootDir))
                ScanDirectory(rootDir, rootDir, files, token);
            return files;
        }

        private static void ScanDirectory(string currentDir, string rootDir, List<LogFileEntry> files, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var showHidden = CsvSettings.ShowHiddenFiles;
                foreach (var file in Directory.GetFiles(currentDir))
                {
                    token.ThrowIfCancellationRequested();
                    if (!showHidden)
                    {
                        try { if ((File.GetAttributes(file) & FileAttributes.Hidden) == FileAttributes.Hidden) continue; } catch { }
                    }
                    if (!IsTextFile(file)) continue;
                    files.Add(new LogFileEntry
                    {
                        Name = Path.GetFileName(file),
                        FullPath = file,
                        RelativePath = GetRelativePath(rootDir, file)
                    });
                }
                foreach (var subDir in Directory.GetDirectories(currentDir))
                {
                    token.ThrowIfCancellationRequested();
                    if (!showHidden)
                    {
                        try { if ((File.GetAttributes(subDir) & FileAttributes.Hidden) == FileAttributes.Hidden) continue; } catch { }
                    }
                    ScanDirectory(subDir, rootDir, files, token);
                }
            }
            catch (UnauthorizedAccessException) { }
            catch { }
        }

        private static string GetRelativePath(string basePath, string fullPath)
        {
            if (fullPath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
                return fullPath.Substring(basePath.Length).TrimStart(Path.DirectorySeparatorChar);
            return fullPath;
        }

        private void RefreshFileList()
        {
            _fileItems.Clear();
            _lblEmpty.Visibility = Visibility.Collapsed;
            if (_allFiles.Count == 0)
            {
                _lblEmpty.Visibility = Visibility.Visible;
                _lblFileCount.Text = "共 0 个文件";
                return;
            }
            foreach (var file in _allFiles.OrderBy(f => f.RelativePath))
                _fileItems.Add(WithIcon(file));
            _lblFileCount.Text = $"共 {_fileItems.Count} 个文件";
            FitFileColumn();
        }

        private void ApplyFileFilter()
        {
            string filter = (_txtFilter?.Text ?? "").Trim();
            _fileItems.Clear();
            _lblEmpty.Visibility = Visibility.Collapsed;
            if (_allFiles.Count == 0)
            {
                _lblEmpty.Visibility = Visibility.Visible;
                _lblFileCount.Text = "共 0 个文件";
                return;
            }

            IEnumerable<LogFileEntry> filtered;
            if (filter.Contains("||"))
            {
                var terms = filter.Split(new[] { "||" }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                filtered = _allFiles.OrderBy(f => f.RelativePath)
                    .Where(f => terms.Any(t => f.RelativePath.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0));
            }
            else if (filter.Contains("&&"))
            {
                var terms = filter.Split(new[] { "&&" }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                filtered = _allFiles.OrderBy(f => f.RelativePath)
                    .Where(f => terms.All(t => f.RelativePath.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0));
            }
            else if (!string.IsNullOrEmpty(filter))
            {
                filtered = _allFiles.OrderBy(f => f.RelativePath)
                    .Where(f => f.RelativePath.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
            }
            else
            {
                filtered = _allFiles.OrderBy(f => f.RelativePath);
            }

            foreach (var file in filtered) _fileItems.Add(WithIcon(file));
            if (_fileItems.Count == 0) _lblEmpty.Visibility = Visibility.Visible;
            _lblFileCount.Text = $"共 {_fileItems.Count} 个文件";
            FitFileColumn();
        }

        // ==================== 系统文件图标 ====================

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes,
            out SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }

        private const uint SHGFI_ICON = 0x100;
        private const uint SHGFI_SMALLICON = 0x1;
        private const uint SHGFI_USEFILEATTRIBUTES = 0x10;

        private ImageSource? LoadShellIcon(string ext)
        {
            try
            {
                var shfi = new SHFILEINFO();
                var hr = SHGetFileInfo(ext, 0, out shfi, (uint)Marshal.SizeOf<SHFILEINFO>(),
                    SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES);
                if (hr != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
                {
                    try
                    {
                        var src = Imaging.CreateBitmapSourceFromHIcon(shfi.hIcon, Int32Rect.Empty,
                            BitmapSizeOptions.FromWidthAndHeight(16, 16));
                        src.Freeze();
                        return src;
                    }
                    finally { DestroyIcon(shfi.hIcon); }
                }
            }
            catch { }
            return null;
        }

        private ImageSource? GetIconForFile(string fullPath)
        {
            try
            {
                if (_defaultIcon == null && !_iconCache.ContainsKey(".txt"))
                    _iconCache[".txt"] = LoadShellIcon(".txt");
                if (_defaultIcon == null) _defaultIcon = _iconCache[".txt"];
                var key = Path.GetExtension(fullPath).ToLowerInvariant();
                if (key.Length == 0) return _defaultIcon;
                if (_iconCache.TryGetValue(key, out var cached)) return cached ?? _defaultIcon;
                var icon = LoadShellIcon(key);
                _iconCache[key] = icon;
                return icon ?? _defaultIcon;
            }
            catch { return _defaultIcon; }
        }

        private LogFileEntry WithIcon(LogFileEntry src) => new()
        {
            Name = src.Name,
            FullPath = src.FullPath,
            RelativePath = src.RelativePath,
            Icon = GetIconForFile(src.FullPath)
        };

        // ==================== 打开文件 ====================

        private void OnFileListClick(object sender, MouseButtonEventArgs e)
        {
            if (ItemsControl.ContainerFromElement(_lstFiles, e.OriginalSource as DependencyObject) is not ListViewItem item) return;
            if (item.DataContext is LogFileEntry fe && File.Exists(fe.FullPath))
                OpenFile(fe.FullPath);
        }

        private void OpenFile(string filePath)
        {
            foreach (var tab in _tabs.Items.OfType<TabItem>())
            {
                if (tab.Tag is string path && path.Equals(filePath, StringComparison.OrdinalIgnoreCase))
                {
                    _tabs.SelectedItem = tab;
                    return;
                }
            }

            if (!File.Exists(filePath))
            {
                Alert.ShowError(this, $"文件不存在: {filePath}", "错误");
                return;
            }

            var reader = new LargeFileReaderControl();
            var fileTab = new TabItem();
            reader.FileClosed += (_, _) => CloseTab(fileTab);
            reader.FileExported += (_, _) =>
            {
                if (!string.IsNullOrEmpty(_currentDir) && Directory.Exists(_currentDir))
                    LoadFilesAsync();
            };
            reader.Open(filePath);
            AddFileTab(fileTab, filePath, reader);
        }

        private void ShutdownWindow()
        {
            try
            {
                _filterTimer?.Stop();
                _filterTimer = null;
            }
            catch { }
            try { _loadingCts?.Cancel(); _loadingCts?.Dispose(); _loadingCts = null; } catch { }
            CloseAllTabs();
        }
    }
}
