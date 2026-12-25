using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 主窗外壳：顶部工具条 + 多窗格区。
    /// 窗格排布用 PaneGrid 精确复刻 WinForms Form1 的 DoHorizontal/DoVertical/DoFlow
    /// （整数除法、最后一格吃剩余、流式 gap=4、3/5/7 特例、固定网格表）。
    /// 顶栏分段控件三段「窗格/布局/主题」，菜单项序与勾选规则同 WinForms。
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly List<FilePane> _panes = new();
        private readonly List<Button> _cmdActionButtons = new();
        private TrayIcon? _trayIcon;
        private ShotHotkey? _shotHotkey;
        private ShotKeyHook? _shotKeyHook;
        private NoteWindow? _noteWindow;
        private ToolboxWindow? _toolboxWindow;
        private DbWindow? _dbWindow;
        private bool _allowExit;
        private bool _trayHintShown;

        public MainWindow()
        {
            InitializeComponent();
            segSettings.Items = new[] { "窗格", "布局", "主题" };
            segSettings.ActiveIndex = 0;
            AppBackground.AttachWindow(this);
            Title = BuildTitle();
            Theme.Changed += OnThemeChanged;
            Loaded += (_, _) => SyncTrayIcon();
            Closing += OnMainClosing;
            Closed += (_, _) =>
            {
                Theme.Changed -= OnThemeChanged;
                _shotHotkey?.Dispose();
                _shotHotkey = null;
                _shotKeyHook?.Dispose();
                _shotKeyHook = null;
                _trayIcon?.Dispose();
                _trayIcon = null;
                // 阅读器是独立顶层窗口，不随主窗自动关闭；主窗真正退出时把它们一并收掉，
                // 否则托盘退出/关主窗后进程会被残留的阅读器窗口挂住。隐藏到托盘时不会触发 Closed。
                var readers = new List<Window>();
                foreach (Window w in Application.Current.Windows)
                    if (w is ReaderWindow && !ReferenceEquals(w, this)) readers.Add(w);
                foreach (var reader in readers)
                {
                    try { reader.Close(); } catch { }
                }
                SaveAllState();
                // 插件先落盘并关掉自己登记过的窗口，再刷宿主自己的防抖写盘
                Plugins.PluginHost.Instance.Shutdown();
                // 设置/最近路径是防抖后台写，退出前同步落盘（口径同 WinForms Form1）
                CsvSettings.FlushSettings();
                CsvSettings.FlushRecentPaths();
            };
            RebuildCmdActionButtons();
            RebuildPluginButtons();
            EqualizeActionWidths();
        }

        /// <summary>启动首屏异步初始化窗格：逐个创建并等待目录列表加载完成，中间让出 UI 线程驱动启动动画。</summary>
        internal async Task InitializePanesAsync(Action<int, string>? progress)
        {
            int count = Math.Clamp(CsvSettings.PaneCount, 1, 10);
            host.LayoutIndex = CsvSettings.LayoutIndex;
            host.Children.Clear();
            _panes.Clear();
            string fallback = CsvSettings.CsvReaderLastDirectory;
            if (string.IsNullOrEmpty(fallback) || !System.IO.Directory.Exists(fallback)) fallback = @"C:\";
            for (int i = 0; i < count; i++)
            {
                progress?.Invoke((int)(i * 100.0 / count), $"正在加载窗格 {i + 1}/{count}...");
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                var pane = new FilePane();
                host.Children.Add(pane);
                _panes.Add(pane);
                pane.Restore(i, i == 0 ? fallback : @"C:\");
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                try { await pane.WaitForLoadAsync(); } catch { }
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }
            progress?.Invoke(100, "初始化完成！");
        }

        /// <summary>标题栏：基础名 + WPF 标记 + 程序集版本 + 低权限提示，不影响发布程序集/文件名。</summary>
        private static string BuildTitle()
        {
            var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            const string baseTitle = "多窗格文件夹管理器（WPF）";
            string title = ver == null ? baseTitle : $"{baseTitle} v{ver}";
            return ProcessIntegrity.IsLow ? title + "（低权限：SVN 右键可能不可用）" : title;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            Theme.ApplyCaption(this);
            SyncShotHotkey();
        }

        /// <summary>热键当前状态文本，设置界面直接显示；空串表示还没注册过。</summary>
        internal string ShotHotkeyStatus { get; private set; } = "";

        /// <summary>按设置档注册/注销全局截屏热键。占用失败只提示一次，不拦启动。</summary>
        internal void SyncShotHotkey()
        {
            _shotHotkey?.Dispose();
            _shotHotkey = null;
            _shotKeyHook?.Dispose();
            _shotKeyHook = null;
            string label = ShotHotkey.Format((uint)CsvSettings.ShotHotkeyMods, (uint)CsvSettings.ShotHotkeyVk);
            if (!CsvSettings.ShotHotkeyEnabled)
            {
                ShotHotkeyStatus = $"热键 {label} 已在设置中关闭";
                return;
            }
            // 主窗已关闭/句柄不可用（例如设置窗在关闭时回调这里）时直接跳过，别拿无效 HWND 去注册
            if (new System.Windows.Interop.WindowInteropHelper(this).Handle == IntPtr.Zero)
            {
                ShotHotkeyStatus = $"热键 {label} 未注册：主窗口句柄不可用";
                return;
            }
            var hk = ShotHotkey.TryRegister(this, (uint)CsvSettings.ShotHotkeyMods, (uint)CsvSettings.ShotHotkeyVk,
                () => ShotService.Start(this), out string? err);
            // 远程会话里注入键不走热键派发，所以无论热键成没成都再挂一份按键监听；
            // 两边同时命中也没关系，ShotService._busy 会把第二次挡掉。
            var hook = ShotKeyHook.TryInstall(this, (uint)CsvSettings.ShotHotkeyMods, (uint)CsvSettings.ShotHotkeyVk,
                () => ShotService.Start(this), out string? hookErr);
            _shotHotkey = hk;
            _shotKeyHook = hook;
            if (hk == null && hook == null)
            {
                ShotHotkeyStatus = $"热键 {label} 注册失败：{err ?? "未知原因"}，可改用其它组合键或从托盘菜单截屏";
                Toast.ShowToast(ShotHotkeyStatus, ToastKind.Warning, 5000);
            }
            else if (hk != null && hook != null)
            {
                ShotHotkeyStatus = $"热键 {label} 已生效（含按键监听，远程会话也可触发）";
            }
            else if (hook != null)
            {
                ShotHotkeyStatus = $"热键 {label} 已生效（按键监听模式；系统热键不可用：{err}）";
            }
            else
            {
                ShotHotkeyStatus = $"热键 {label} 已生效（按键监听装不上：{hookErr}）";
            }
        }

        /// <summary>
        /// 改键录入期间放开全局热键：正在生效的组合键会被系统截走，输入框根本收不到那次按键，
        /// 用户就会觉得"改不了键"。录完（输入框失焦或设置窗关闭）由 ResumeShotHotkey 补注册。
        /// </summary>
        internal void SuspendShotHotkey()
        {
            _shotHotkey?.Dispose();
            _shotHotkey = null;
            _shotKeyHook?.Dispose();
            _shotKeyHook = null;
        }

        internal void ResumeShotHotkey() { if (_shotHotkey == null && _shotKeyHook == null) SyncShotHotkey(); }

        private void StartShot() => ShotService.Start(this);

        private void OnThemeChanged()
        {
            Theme.ApplyCaption(this);
            EqualizeActionWidths();
            RebuildCmdActionButtons();
        }

        private void BuildPanes()
        {
            int count = Math.Clamp(CsvSettings.PaneCount, 1, 10);
            host.LayoutIndex = CsvSettings.LayoutIndex;
            host.Children.Clear();
            _panes.Clear();

            string fallback = CsvSettings.CsvReaderLastDirectory;
            if (string.IsNullOrEmpty(fallback) || !System.IO.Directory.Exists(fallback)) fallback = @"C:\";

            for (int i = 0; i < count; i++)
            {
                var pane = new FilePane();
                host.Children.Add(pane);
                _panes.Add(pane);
                pane.Restore(i, i == 0 ? fallback : @"C:\");
            }
        }

        private void SaveAllState()
        {
            for (int i = 0; i < _panes.Count; i++) _panes[i].SaveState(i);
            AppStateStore.Save();
        }

        /// <summary>五个动作按钮统一宽度 = max(文字宽 + 24, 84)，对应 WinForms FitWidth(text, 84)。</summary>
        private void EqualizeActionWidths()
        {
            string[] texts = { "阅读器", "日志分析", "文本比对", "工具箱", "数据库", "笔记" };
            Button[] buttons = { btnReader, btnLogs, btnCompare, btnToolbox, btnDatabase, btnNotes };
            var typeface = new Typeface(Theme.Ui, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            double max = 84;
            foreach (var t in texts)
            {
                var ft = new FormattedText(t, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    typeface, Theme.BodySize, Brushes.Black, 96);
                double w = Math.Max(84, Math.Ceiling(ft.WidthIncludingTrailingWhitespace) + 28);
                if (w > max) max = w;
            }
            // 对齐 WinForms LayoutTopBar：主操作按钮统一宽度、高度 RowH+4；顶栏高 BarHeight+6
            double actionH = Theme.P.ButtonHeight + 4;
            foreach (var b in buttons)
            {
                b.Width = max;
                b.Height = actionH;
            }
            topBar.Height = Theme.P.ButtonHeight + 22;
            segSettings.InvalidateMeasure();
        }

        // ============ 分段控件 + 三个菜单 ============

        private void OnSegmentClicked(int index)
        {
            segSettings.ActiveIndex = index;
            var menu = index switch
            {
                0 => BuildPaneMenu(),
                1 => BuildLayoutMenu(),
                _ => BuildThemeMenu()
            };
            var rect = segSettings.SegmentRect(index);
            menu.PlacementTarget = segSettings;
            menu.Placement = PlacementMode.Bottom;
            menu.HorizontalOffset = rect.Left;
            menu.VerticalOffset = 2;
            menu.IsOpen = true;
        }

        private static ContextMenu NewSegmentMenu()
        {
            // WinForms Form1.NewMenu：菜单字号用 Theme.List
            return new ContextMenu { FontFamily = Theme.Ui, FontSize = Theme.ListSize };
        }

        private ContextMenu BuildPaneMenu()
        {
            var menu = NewSegmentMenu();
            int current = Math.Clamp(CsvSettings.PaneCount, 1, 10);
            for (int i = 1; i <= 10; i++)
            {
                int n = i;
                menu.Items.Add(CheckItem($"{n} 个窗格", n == current, () => SetPaneCount(n)));
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(CheckItem("显示隐藏文件", CsvSettings.ShowHiddenFiles, () =>
            {
                CsvSettings.ShowHiddenFiles = !CsvSettings.ShowHiddenFiles;
                foreach (var p in _panes) p.Refresh();
                Toast.ShowToast(CsvSettings.ShowHiddenFiles ? "已显示隐藏文件" : "已隐藏隐藏文件", ToastKind.Info, 1400);
            }));
            return menu;
        }

        private ContextMenu BuildLayoutMenu()
        {
            int current = CsvSettings.LayoutIndex;
            var menu = NewSegmentMenu();
            menu.Items.Add(CheckItem("横向布局", current == 0, () => SetLayout(0)));
            menu.Items.Add(CheckItem("纵向布局", current == 1, () => SetLayout(1)));
            menu.Items.Add(CheckItem("纵横交错流式布局", current == 2, () => SetLayout(2)));
            return menu;
        }

        private ContextMenu BuildThemeMenu()
        {
            var menu = NewSegmentMenu();
            menu.Items.Add(CheckItem("深色", Theme.Dark, () => Theme.Set(Theme.Skin, true)));
            menu.Items.Add(CheckItem("浅色", !Theme.Dark, () => Theme.Set(Theme.Skin, false)));
            menu.Items.Add(new Separator());
            menu.Items.Add(ActionItem("界面设置…", () => OnOpenSettings(this, new RoutedEventArgs())));
            menu.Items.Add(new Separator());
            for (int i = 0; i <= 8; i++)
            {
                int skin = i;
                menu.Items.Add(CheckItem(SkinName((UiSkin)i), Theme.Skin == (UiSkin)i,
                    () => Theme.Set((UiSkin)skin, Theme.Dark)));
            }
            return menu;
        }

        private static string SkinName(UiSkin skin) => skin switch
        {
            UiSkin.Sky => "天蓝提质",
            UiSkin.Dense => "密集工具",
            UiSkin.Nord => "北欧蓝灰",
            UiSkin.Solarized => "暖沙护眼",
            UiSkin.Gruvbox => "复古暖棕",
            UiSkin.Dracula => "德古拉紫",
            UiSkin.Mint => "薄荷绿",
            UiSkin.Rose => "淑女粉",
            _ => "纯色"
        };

        private static MenuItem CheckItem(string text, bool isChecked, Action run)
        {
            var mi = new MenuItem { Header = text, IsCheckable = true, IsChecked = isChecked };
            mi.Click += (_, _) => run();
            return mi;
        }

        private static MenuItem ActionItem(string text, Action run)
        {
            var mi = new MenuItem { Header = text };
            mi.Click += (_, _) => run();
            return mi;
        }

        private void SetLayout(int index)
        {
            CsvSettings.LayoutIndex = index;
            host.LayoutIndex = index;
        }

        private void SetPaneCount(int count)
        {
            count = Math.Clamp(count, 1, 10);
            if (count == CsvSettings.PaneCount) return;
            SaveAllState();
            CsvSettings.PaneCount = count;
            BuildPanes();
        }

        // ============ 独立窗口入口（尚未移植，先明确反馈） ============

        private void OnOpenReader(object sender, RoutedEventArgs e)
        {
            var lastDir = CsvSettings.CsvReaderLastDirectory;
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "选择包含CSV/Excel文件的目录",
                Multiselect = false
            };
            if (!string.IsNullOrEmpty(lastDir) && System.IO.Directory.Exists(lastDir))
                dlg.InitialDirectory = lastDir;
            if (dlg.ShowDialog(this) != true) return;
            var dir = dlg.FolderName;
            if (string.IsNullOrEmpty(dir) || !System.IO.Directory.Exists(dir)) return;
            CsvSettings.CsvReaderLastDirectory = dir;
            try
            {
                ReaderWindow.Show(this, dir);
            }
            catch (Exception ex)
            {
                Toast.ShowToast("打开阅读器失败：" + ex.Message, ToastKind.Error, 5000);
            }
        }

        private void OnOpenLogs(object sender, RoutedEventArgs e)
        {
            var lastDir = CsvSettings.LargeFileViewerLastDirectory;
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "选择包含文本文件的目录",
                Multiselect = false
            };
            if (!string.IsNullOrEmpty(lastDir) && System.IO.Directory.Exists(lastDir))
                dlg.InitialDirectory = lastDir;
            if (dlg.ShowDialog(this) != true) return;
            var dir = dlg.FolderName;
            if (string.IsNullOrEmpty(dir) || !System.IO.Directory.Exists(dir)) return;
            CsvSettings.LargeFileViewerLastDirectory = dir;
            try
            {
                new LargeFileViewer(dir) { Owner = this }.Show();
            }
            catch (Exception ex)
            {
                Toast.ShowToast("无法打开日志分析：" + Toast.Shorten(ex.Message), ToastKind.Error, 5000);
            }
        }

        private void OnCompareText(object sender, RoutedEventArgs e)
            => Toast.ShowToast("文本比对窗口（WPF 版）待接入", ToastKind.Info, 1600);

        private void OnOpenToolbox(object sender, RoutedEventArgs e)
        {
            if (_toolboxWindow != null)
            {
                if (_toolboxWindow.WindowState == WindowState.Minimized)
                    _toolboxWindow.WindowState = WindowState.Normal;
                _toolboxWindow.Activate();
                return;
            }
            var win = new ToolboxWindow();
            win.Closed += (_, _) => { if (ReferenceEquals(_toolboxWindow, win)) _toolboxWindow = null; };
            _toolboxWindow = win;
            // 主窗收起到托盘时不能当 Owner，否则从托盘菜单打开的工具箱会跟着被隐藏
            if (IsVisible) win.Owner = this;
            win.Show();
        }

        private void OnOpenNotes(object sender, RoutedEventArgs e)
        {
            if (_noteWindow != null)
            {
                if (_noteWindow.WindowState == WindowState.Minimized)
                    _noteWindow.WindowState = WindowState.Normal;
                _noteWindow.Activate();
                return;
            }
            var win = new NoteWindow();
            win.Closed += (_, _) => { if (ReferenceEquals(_noteWindow, win)) _noteWindow = null; };
            _noteWindow = win;
            win.Show();
        }

        private void OnOpenDatabase(object sender, RoutedEventArgs e)
        {
            if (_dbWindow != null)
            {
                if (_dbWindow.WindowState == WindowState.Minimized)
                    _dbWindow.WindowState = WindowState.Normal;
                _dbWindow.Activate();
                return;
            }
            var win = new DbWindow();
            win.Closed += (_, _) => { if (ReferenceEquals(_dbWindow, win)) _dbWindow = null; };
            _dbWindow = win;
            if (IsVisible) win.Owner = this;
            win.Show();
        }

        private void OnOpenSettings(object sender, RoutedEventArgs e)
        {
            var dlg = new SettingsForm { Owner = this };
            dlg.TrayPreferenceChanged += (_, _) => SyncTrayIcon();
            dlg.ShowDialog();
            SyncTrayIcon();
        }

        // ==================== 托盘图标 ====================

        private void OnMainClosing(object? sender, CancelEventArgs e)
        {
            if (_allowExit || !CsvSettings.TrayIconEnabled || _trayIcon == null) return;
            e.Cancel = true;
            SaveAllState();
            HideToTray();
        }

        private void SyncTrayIcon()
        {
            bool wanted = CsvSettings.TrayIconEnabled;
            if (wanted && _trayIcon == null)
            {
                try
                {
                    _trayIcon = new TrayIcon(this, ShowMainWindow,
                        () => OnOpenReader(this, new RoutedEventArgs()),
                        () => OnOpenLogs(this, new RoutedEventArgs()),
                        () => OnCompareText(this, new RoutedEventArgs()),
                        () => OnOpenToolbox(this, new RoutedEventArgs()),
                        () => OnOpenDatabase(this, new RoutedEventArgs()),
                        () => OnOpenNotes(this, new RoutedEventArgs()),
                        StartShot,
                        ExitFromTray);
                }
                catch { _trayIcon = null; }
            }
            else if (!wanted && _trayIcon != null)
            {
                if (!IsVisible) ShowMainWindow();
                _trayIcon.Dispose();
                _trayIcon = null;
            }
        }

        private void ShowMainWindow()
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        /// <summary>同目录再次启动时由单实例事件唤起：从托盘/最小化恢复到前台。</summary>
        internal void ActivateFromSecondLaunch()
        {
            if (_allowExit) return;
            ShowMainWindow();
            if (IsVisible)
            {
                try
                {
                    Topmost = true;
                    Topmost = false;
                    Activate();
                }
                catch { }
            }
        }

        private void HideToTray()
        {
            if (!IsVisible) return;
            Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                _trayIcon?.ShowHideBalloon();
            }
        }

        private void ExitFromTray()
        {
            _allowExit = true;
            _trayIcon?.Dispose();
            _trayIcon = null;
            Close();
        }

        private void OnOpenCommands(object sender, RoutedEventArgs e)
        {
            var dlg = new CustomCommandManagerForm { Owner = this };
            dlg.ShowDialog();
            RebuildCmdActionButtons();
        }

        // ==================== 顶栏插件按钮（Global 作用域，无参数注入） ====================

        /// <summary>
        /// 顶栏插件按钮。顶栏点击不注入任何上下文——插件需要目录时自行弹选择框，
        /// 这与内置的阅读器/日志分析按钮当前行为一致。
        /// </summary>
        private void RebuildPluginButtons()
        {
            pluginPanel.Children.Clear();
            foreach (var contribution in Plugins.PluginHost.Instance.Contributions(Plugins.UiSlot.TopBarButton))
            {
                var btn = MakeCommandButton(contribution.Title, ParseCommandColor(contribution.ButtonColor), contribution.Tooltip);
                var captured = contribution;
                btn.Click += (_, _) => Plugins.PluginInvoker.Launch(captured, BuildGlobalPluginContext(Plugins.UiSlot.TopBarButton));
                pluginPanel.Children.Add(btn);
            }
        }

        /// <summary>全局槽位的上下文：只带 Owner，不带目录与选中项。</summary>
        private Plugins.PluginLaunchContext BuildGlobalPluginContext(Plugins.UiSlot slot)
            => new() { Slot = slot, Owner = IsVisible ? this : null };

        // ==================== 顶栏动态自定义命令按钮 ====================

        private void RebuildCmdActionButtons()
        {
            foreach (var b in _cmdActionButtons) actionPanel.Children.Remove(b);
            _cmdActionButtons.Clear();

            var commands = CsvSettings.GetCustomCommands();
            if (commands.Count == 0) return;

            var standalone = commands.Where(c => string.IsNullOrWhiteSpace(c.GroupName)).ToList();
            var grouped = commands.Where(c => !string.IsNullOrWhiteSpace(c.GroupName))
                                  .GroupBy(c => c.GroupName)
                                  .ToList();

            foreach (var cmd in standalone)
            {
                var btn = MakeCommandButton(cmd.Name, ParseCommandColor(cmd.ButtonColor), CommandTooltip(cmd));
                var captured = cmd;
                btn.Click += (_, _) => ExecuteCustomCommand(captured);
                AddCommandButton(btn);
            }

            foreach (var group in grouped)
            {
                var first = group.First();
                var groupList = group.ToList();
                var groupText = group.Key + " \u25BE";
                var groupTip = string.Join("\n", groupList.Select(c => c.Name));
                var btn = MakeCommandButton(groupText, ParseCommandColor(first.ButtonColor), groupTip);
                btn.Click += (_, _) => ShowCommandGroupMenu(btn, groupList);
                AddCommandButton(btn);
            }
        }

        private void AddCommandButton(Button btn)
        {
            actionPanel.Children.Add(btn);
            _cmdActionButtons.Add(btn);
        }

        private static Color ParseCommandColor(string? text)
            => CommandColorUtil.Parse(text, Theme.P.Accent);

        private Button MakeCommandButton(string text, Color fill, string? tooltip)
        {
            var fillBrush = new SolidColorBrush(fill);
            fillBrush.Freeze();
            var foreBrush = new SolidColorBrush(Theme.BestTextOn(fill));
            foreBrush.Freeze();
            var typeface = new Typeface(Theme.Ui, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                typeface, Theme.BodySize, Brushes.Black, 1.0);
            // TkButton 水平内边距 12×2 + 边框 2 + 字体渲染余量，避免末尾字符被裁掉
            double width = Math.Max(52, Math.Ceiling(ft.WidthIncludingTrailingWhitespace) + 30);
            var btn = new Button
            {
                Content = text,
                Style = (Style)FindResource("TkButton"),
                Width = width,
                Height = Theme.P.ButtonHeight,
                Background = fillBrush,
                BorderBrush = fillBrush,
                Foreground = foreBrush,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetInitialShowDelay(btn, 300);
            ToolTipService.SetShowDuration(btn, 10000);
            if (!string.IsNullOrEmpty(tooltip)) btn.ToolTip = tooltip;
            return btn;
        }

        private static string? CommandTooltip(CustomCommandItem cmd)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(cmd.Command)) parts.Add($"命令: {cmd.Command}");
            if (!string.IsNullOrWhiteSpace(cmd.WorkDir)) parts.Add($"目录: {cmd.WorkDir}");
            return parts.Count > 0 ? string.Join("\n", parts) : null;
        }

        private void ShowCommandGroupMenu(Button btn, List<CustomCommandItem> groupCommands)
        {
            var menu = new ContextMenu
            {
                PlacementTarget = btn,
                Placement = PlacementMode.Bottom,
                HorizontalOffset = 0,
                VerticalOffset = 0
            };
            foreach (var cmd in groupCommands)
            {
                var mi = new MenuItem { Header = cmd.Name };
                var tip = CommandTooltip(cmd);
                if (!string.IsNullOrEmpty(tip))
                {
                    mi.ToolTip = tip;
                    ToolTipService.SetInitialShowDelay(mi, 300);
                    ToolTipService.SetShowDuration(mi, 10000);
                }
                var captured = cmd;
                mi.Click += (_, _) => ExecuteCustomCommand(captured);
                menu.Items.Add(mi);
            }
            menu.IsOpen = true;
        }

        private void ExecuteCustomCommand(CustomCommandItem item)
        {
            var cmd = item.Command;
            if (string.IsNullOrWhiteSpace(cmd)) return;
            var fullCmd = string.Join(" & ",
                cmd.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None)
                   .Select(line => line.Trim())
                   .Where(line => line.Length > 0));
            if (fullCmd.Length == 0) return;

            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/d /s /c \"" + fullCmd + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = !item.ShowWindow
                };
                var workDir = item.WorkDir;
                if (!string.IsNullOrWhiteSpace(workDir) && System.IO.Directory.Exists(workDir))
                    psi.WorkingDirectory = workDir;
                var proc = new System.Diagnostics.Process { StartInfo = psi };
                int notified = 0;
                void NotifyDone()
                {
                    if (System.Threading.Interlocked.Exchange(ref notified, 1) != 0) return;
                    try
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (!Dispatcher.HasShutdownStarted)
                                Toast.ShowToast($"命令 [{item.Name}] 执行完成", ToastKind.Info, 2000);
                        }));
                    }
                    catch { }
                }
                proc.Exited += (_, _) => NotifyDone();
                proc.Start();
                if (proc.HasExited) NotifyDone();
                else
                {
                    proc.EnableRaisingEvents = true;
                    if (proc.HasExited) NotifyDone();
                }
            }
            catch (Exception ex)
            {
                Toast.ShowToast($"执行命令 [{item.Name}] 失败：{ex.Message}", ToastKind.Error, 5000);
            }
        }

        private void OnSaveState(object sender, RoutedEventArgs e)
        {
            SaveAllState();
            Toast.ShowToast("已保存窗格状态", ToastKind.Info, 1400);
        }

        private void OnAbout(object sender, RoutedEventArgs e)
        {
            var dlg = new UpdateForm { Owner = this };
            dlg.ShowDialog();
        }
    }
}