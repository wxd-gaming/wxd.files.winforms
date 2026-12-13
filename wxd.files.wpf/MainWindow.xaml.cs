using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 主窗外壳：顶部工具条 + 多窗格区。
    /// 窗格排布用 UniformGrid（横向/纵向/流式三种），对应 WinForms 里手工算 bounds 的
    /// ApplyLayout——WPF 有布局系统，缩放窗口时窗格自己重排，不需要监听 Resize 重算。
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly List<FilePane> _panes = new();
        private UniformGrid? _grid;

        public MainWindow()
        {
            InitializeComponent();
            Title = BuildTitle();
            Theme.Changed += OnThemeChanged;
            Closed += (_, _) => SaveAllState();
            BuildPanes();
        }

        /// <summary>标题栏：基础名 + 程序集版本 + 低权限提示，和 WinForms 版一致。</summary>
        private static string BuildTitle()
        {
            var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            string title = ver == null ? "多窗格文件夹管理器" : $"多窗格文件夹管理器 v{ver}";
            return ProcessIntegrity.IsLow ? title + "（低权限：SVN 右键可能不可用）" : title;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            Theme.ApplyCaption(this);
        }

        private void OnThemeChanged()
        {
            // 画刷走 DynamicResource 会自动跟随，这里只需要补标题栏明暗
            Theme.ApplyCaption(this);
        }

        private void BuildPanes()
        {
            int count = Math.Clamp(CsvSettings.PaneCount, 1, 10);
            _grid = new UniformGrid { Rows = 0, Columns = 0 };
            ApplyLayout(_grid, count, CsvSettings.LayoutIndex);
            _grid.Margin = new Thickness(6);
            host.Children.Clear();
            host.Children.Add(_grid);

            _panes.Clear();
            string fallback = CsvSettings.CsvReaderLastDirectory;
            if (string.IsNullOrEmpty(fallback) || !System.IO.Directory.Exists(fallback)) fallback = @"C:\";

            for (int i = 0; i < count; i++)
            {
                var pane = new FilePane();
                _grid.Children.Add(pane);
                _panes.Add(pane);
                pane.Restore(i, i == 0 ? fallback : @"C:\");
            }
        }

        /// <summary>0=横向一排，1=纵向一列，2=流式（接近正方形的网格，5 个窗格即 3×2）。</summary>
        private static void ApplyLayout(UniformGrid grid, int count, int layoutIndex)
        {
            switch (layoutIndex)
            {
                case 0:
                    grid.Rows = 1;
                    grid.Columns = count;
                    break;
                case 1:
                    grid.Rows = count;
                    grid.Columns = 1;
                    break;
                default:
                    grid.Columns = (int)Math.Ceiling(Math.Sqrt(count));
                    grid.Rows = (int)Math.Ceiling((double)count / grid.Columns);
                    break;
            }
        }

        private void SaveAllState()
        {
            for (int i = 0; i < _panes.Count; i++) _panes[i].SaveState(i);
            AppStateStore.Save();
        }

        // ============ 菜单 ============

        private void OnViewMenu(object sender, RoutedEventArgs e) => ShowMenu(sender as Button,
            ("显示隐藏文件夹", () =>
            {
                CsvSettings.ShowHiddenFiles = !CsvSettings.ShowHiddenFiles;
                Toast.ShowToast(CsvSettings.ShowHiddenFiles ? "已显示隐藏文件" : "已隐藏隐藏文件", ToastKind.Info, 1400);
            }),
            ("刷新各窗格", () => BuildPanes()),
            ("保存状态", SaveAllState));

        private void OnLayoutMenu(object sender, RoutedEventArgs e) => ShowMenu(sender as Button,
            ("横向布局", () => SetLayout(0)),
            ("纵向布局", () => SetLayout(1)),
            ("纵横交错流式布局", () => SetLayout(2)),
            ("增加窗格", () => ChangePanes(+1)),
            ("减少窗格", () => ChangePanes(-1)));

        private void OnThemeMenu(object sender, RoutedEventArgs e)
        {
            var items = new List<(string, Action)>
            {
                (Theme.Dark ? "切到浅色" : "切到深色", () => Theme.Set(Theme.Skin, !Theme.Dark)),
            };
            for (int i = 0; i <= 7; i++)
            {
                int skin = i;
                items.Add((SkinName((UiSkin)i), () => Theme.Set((UiSkin)skin, Theme.Dark)));
            }
            items.Add(("字号 +", () => Theme.SetFontSize(Theme.UiFontSizePx + 1)));
            items.Add(("字号 -", () => Theme.SetFontSize(Theme.UiFontSizePx - 1)));
            ShowMenu(sender as Button, items.ToArray());
        }

        private static string SkinName(UiSkin skin) => skin switch
        {
            UiSkin.Sky => "天蓝提质",
            UiSkin.Dense => "密集工具",
            UiSkin.Nord => "北欧蓝灰 Nord",
            UiSkin.Solarized => "暖沙护眼 Solarized",
            UiSkin.Gruvbox => "复古暖棕 Gruvbox",
            UiSkin.Dracula => "德古拉紫 Dracula",
            UiSkin.Mint => "薄荷绿",
            _ => "淑女粉"
        };

        private void SetLayout(int index)
        {
            CsvSettings.LayoutIndex = index;
            if (_grid != null) ApplyLayout(_grid, _panes.Count, index);
        }

        private void ChangePanes(int delta)
        {
            int next = Math.Clamp(CsvSettings.PaneCount + delta, 1, 10);
            if (next == CsvSettings.PaneCount) return;
            SaveAllState();
            CsvSettings.PaneCount = next;
            BuildPanes();
        }

        /// <summary>
        /// 工具条按钮的下拉菜单。WinForms 版是 ContextMenuStrip 自绘，
        /// WPF 用 ContextMenu + Popup.PlacementTarget 就够，主题色由样式层给。
        /// </summary>
        private void ShowMenu(Button? anchor, params (string text, Action run)[] items)
        {
            if (anchor == null) return;
            var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
            foreach (var (text, run) in items)
            {
                var mi = new MenuItem { Header = text };
                var action = run;
                mi.Click += (_, _) => action();
                menu.Items.Add(mi);
            }
            menu.IsOpen = true;
        }

        // ============ 独立窗口入口（尚未移植，先明确反馈） ============

        private void OnOpenReader(object sender, RoutedEventArgs e)
            => ReaderWindow.Show(this, null);

        private void OnOpenLogs(object sender, RoutedEventArgs e)
            => Toast.ShowToast("日志分析窗口（WPF 版）待接入", ToastKind.Info, 1600);

        private void OnCompareText(object sender, RoutedEventArgs e)
            => Toast.ShowToast("文本比对窗口（WPF 版）待接入", ToastKind.Info, 1600);

        private void OnOpenToolbox(object sender, RoutedEventArgs e)
            => Toast.ShowToast("工具箱（WPF 版）待接入", ToastKind.Info, 1600);

        private void OnOpenNotes(object sender, RoutedEventArgs e)
            => Toast.ShowToast("笔记窗口（WPF 版）待接入", ToastKind.Info, 1600);

        private void OnOpenSettings(object sender, RoutedEventArgs e)
            => Toast.ShowToast("设置窗口（WPF 版）待接入", ToastKind.Info, 1600);

        private void OnSaveState(object sender, RoutedEventArgs e)
        {
            SaveAllState();
            Toast.ShowToast("已保存窗格状态", ToastKind.Info, 1400);
        }

        private void OnAbout(object sender, RoutedEventArgs e)
            => Alert.Show(this,
                "wxd-gaming · WPF 移植版\n\n" +
                "逻辑层（CSV/XLSX 解析、缓存、设置、比对、工具箱引擎）与 WinForms 版共用同一份源码；\n" +
                "界面层正在逐个窗口翻译，当前已可用：多窗格浏览、主题切换、字号调整。",
                "关于");
    }
}
