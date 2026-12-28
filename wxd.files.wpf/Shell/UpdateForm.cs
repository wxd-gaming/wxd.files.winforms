using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>更新管理窗体：使用说明 + 检查更新 + 进度条（对齐 WinForms UpdateForm）。</summary>
    public sealed class UpdateForm : Window
    {
        private const int Edge = 10;
        private const int Gap = 6;
        private const int Group = 14;
        private const int RowPad = 8;

        private static int RowH => Theme.P.ButtonHeight;
        private static int BarH => RowH + RowPad * 2;

        private readonly Border _topBar;
        private readonly Border _statusRow;
        private readonly Border _bar;
        private readonly Canvas _topCanvas;
        private readonly Canvas _statusCanvas;
        private readonly Canvas _barCanvas;
        private readonly TextBlock _lblTitle;
        private readonly TextBlock _lblLastCheck;
        private readonly TextBlock _lblStatus;
        private readonly TextBlock _lblProgressText;
        private readonly ThemeProgressBar _progressBar;
        private readonly RichTextBox _rtbContent;
        private readonly Button _btnCheckUpdate;
        private readonly Button _btnChangelog;
        private readonly Button _btnForceReinstall;
        private readonly Button _btnClose;

        private CheckResult? _lastCheckResult;

        private const string HelpContent = @"📂 多窗格文件夹管理器（WPF） - 使用说明
━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

◆ 顶栏操作

  · 【窗格 / 布局 / 主题】—— 三段胶囊，点哪段弹对应菜单
    ├ 窗格：1~10 个窗格、显示隐藏文件
    ├ 布局：横向、纵向、纵横交错流式三种模式
    └ 主题：深色 / 浅色、界面设置…、9 种皮肤
        （天蓝提质、密集工具、北欧蓝灰、暖沙护眼、复古暖棕、
          德古拉紫、薄荷绿、淑女粉、纯色）

  · 插件按钮区 —— 已安装的插件把自己的入口注入这里
    （阅读器、日志分析、文本比对、数据库、笔记；工具类插件
      收在「工具 ▾」下拉里，装了才出现）

  · 【保存状态】—— 手动保存当前所有窗格的目录和过滤条件
  · 【命令管理】—— 管理自定义命令按钮
  · 【插件商店】—— 安装、更新、卸载、禁用插件，调整显示顺序
  · 【设置】—— 字体字号、托盘、截屏、背景图
  · 【关于】—— 版本信息、检查更新、更新记录、强制重装


◆ 插件（插件商店）

  · 插件默认不预装：先到「插件商店」按分类浏览，点卡片上的 + 安装
  · 支持搜索、按分类/状态筛选、更新、卸载、禁用/启用
  · 已安装插件卡片显示当前版本与安装时间，可更新时显示目标版本
  · 已加载的插件运行期不能替换：更新/卸载会标为「待重启」，
    点商店里的「重启程序」后生效
  · 【调整顺序…】—— 拖动条目左侧四个圆点手柄，调整顶栏按钮、
    窗格底栏按钮、窗格「···」菜单、窗格右键菜单、托盘菜单里的
    插件顺序；同一插件的多个入口一起移动，保存后立即生效
  · 【导入本地插件…】—— 选择含 plugin.json 的插件目录导入
  · 【仓库设置…】—— 配置插件仓库源（按行顺序尝试）与启动检查
  · 插件存放位置：程序目录下的 .wxd-work/plugins


◆ 主题与背景图

  · 深色 / 浅色：全局明暗模式，所有窗口与已装插件跟随
  · 9 种皮肤：天蓝提质、密集工具、北欧蓝灰、暖沙护眼、复古暖棕、
    德古拉紫、薄荷绿、淑女粉、纯色（纯色不叠背景图）
  · 背景图：在「设置 → 背景图」选择图片、启用、选铺放方式
    （等比填满 / 等比适应 / 拉伸铺满 / 原始尺寸居中 / 平铺）
    并调不透明度；图片缓存到 .wxd-work/background.b64


◆ 设置

  · 界面页
    ├ 字体 / 字号：立即生效，布局随之缩放
    ├ 托盘：启用托盘图标（单击恢复主窗，右键菜单可退出）
    └ 截屏：全局截屏热键、自动跳过水印/叠加层窗口、排除/保留规则
  · 背景图页：选择图片、启用开关、铺放方式、不透明度


◆ 窗格文件管理

  · 路径框
    ├ 下拉选择磁盘盘符或最近访问的路径
    ├ 直接输入路径后按回车跳转
    └ 支持 UNC 网络路径

  · 导航 —— 面包屑路径条、上级按钮、后退/前进（Alt+← / Alt+→）

  · 文件列表
    ├ 双击文件夹进入该目录
    ├ 双击文件用系统默认程序打开
    └ 右键弹出 Windows 原生右键菜单（支持多选文件）

  · 底部过滤框
    ├ 输入关键词实时过滤文件列表（300ms 防抖）
    ├ 支持 || 运算符：匹配任意关键词（或）
    ├ 支持 && 运算符：同时匹配所有关键词（与）
    └ 支持 * 锚定：1.3.* 只要开头，*.3 只要结尾

  · 【···】菜单
    ├ 打开目录、新建（文件夹 / 文本文档 / Excel 工作表 /
    │  Word 文档 / CSV 表格 / JSON 文件 / Markdown 文档 / 其他文件…）
    ├ 粘贴、搜索、批量重命名、传输中心
    ├ 视图 ▸ 视图模式（详细信息 / 列表 / 小图标 / 大图标 / 平铺）
    │       排序方式（名称 / 文件大小 / 修改日期，递增 / 递减）
    ├ 工具 ▸ SVN 更新/清理、Git 更新/清理（按当前目录 VCS 类型启用）
    └ 已安装插件注入的入口（如日志分析）


◆ 键盘快捷键

  · F2             —— 重命名当前选中的文件/文件夹
  · F5             —— 刷新当前窗格的文件列表
  · Delete         —— 删除选中的文件/文件夹
  · Ctrl+A         —— 全选当前窗格中的所有文件
  · Ctrl+C / X / V —— 复制 / 剪切 / 粘贴
  · Ctrl+F         —— 搜索
  · Alt+← / Alt+→  —— 后退 / 前进
  · Backspace      —— 返回上级目录


◆ 窗格数量与布局

  · 数量范围：1~10 个窗格
  · 横向布局：所有窗格一行等分宽度
  · 纵向布局：所有窗格一列等分高度
  · 纵横交错流式布局：
    ├ 3/5/7 个窗格：左侧流式排列 + 右侧一个占满高度
    └ 其他数量：网格流式排列


◆ 目录级配置

  · 阅读器插件中每个目录的配置独立存储
  · 配置文件位于目录下的 .wxd-work/config.json
  · 包含：冻结行、表头行、列关联、列显隐、文件备注等
  · 配置随文件夹一起移植，无需重复设置


◆ 状态记忆（自动保存 & 自动恢复）

  · 每个窗格的当前目录、过滤条件、视图模式、排序方式
  · 窗格数量、布局方式、主题与皮肤、背景图
  · 显示隐藏文件开关状态
  · 自定义命令按钮配置
  · 已安装插件与插件显示顺序
  · 关闭窗口时自动保存，重启程序自动恢复


◆ 更新检查

  · 程序启动时自动检查是否有新版本
  · 点击「关于」窗口中的「检查更新」手动检测
  · 发现新版本时显示更新日志，可选择下载或跳过
  · 支持跳过指定版本，下次不重复提示
  · 可通过「强制重装」重新下载当前版本
  · 「更新记录」查看历史版本说明
  · 插件更新在「插件商店」里单独进行，不必更新主程序";

        public UpdateForm()
        {
            // 当前版本 - 优先从 config 读取（与更新检测对比用同一个版本号）
            var configVersion = UpdateHelper.GetCurrentVersion();
            string verStr;
            if (!string.IsNullOrEmpty(configVersion))
            {
                verStr = $"v{configVersion}";
            }
            else
            {
                var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                verStr = ver != null ? $"v{ver}" : "未知";
            }

            Title = "关于 - wxd.files.winforms（WPF）";
            Width = 700;
            Height = 720;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");

            var root = new DockPanel { LastChildFill = true };

            // ==================== 页眉两行：标题 + 上次检测时间 ====================
            _topBar = new Border { BorderThickness = new Thickness(0, 0, 0, 1) };
            _topBar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            _topBar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            _topCanvas = new Canvas();
            _lblTitle = new TextBlock { Text = $"wxd.files.winforms（WPF）  {verStr}" };
            _lblTitle.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            _lblTitle.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            _lblTitle.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            _lblLastCheck = new TextBlock { Text = LastCheckText() };
            _lblLastCheck.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblLastCheck.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            _lblLastCheck.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _topCanvas.Children.Add(_lblTitle);
            _topCanvas.Children.Add(_lblLastCheck);
            _topBar.Child = _topCanvas;
            _topBar.SizeChanged += (_, _) => LayoutTopBar();
            DockPanel.SetDock(_topBar, Dock.Top);
            root.Children.Add(_topBar);

            // ==================== 按钮条 ====================
            _bar = new Border { BorderThickness = new Thickness(0, 1, 0, 0) };
            _bar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            _bar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            _barCanvas = new Canvas();
            _btnForceReinstall = MakeButton("强制重装", false);
            _btnChangelog = MakeButton("更新记录", false);
            _btnCheckUpdate = MakeButton("检查更新", false);
            _btnClose = MakeButton("关闭", true);
            _btnClose.IsDefault = true;
            _btnClose.IsCancel = true;
            _btnForceReinstall.Click += OnForceReinstallClick;
            _btnChangelog.Click += (_, _) =>
            {
                var dlg = new ChangelogWindow { Owner = this };
                dlg.ShowDialog();
            };
            _btnCheckUpdate.Click += OnCheckUpdateClick;
            _btnClose.Click += (_, _) => Close();
            _barCanvas.Children.Add(_btnForceReinstall);
            _barCanvas.Children.Add(_btnChangelog);
            _barCanvas.Children.Add(_btnCheckUpdate);
            _barCanvas.Children.Add(_btnClose);
            _bar.Child = _barCanvas;
            _bar.SizeChanged += (_, _) => LayoutBar();
            DockPanel.SetDock(_bar, Dock.Bottom);
            root.Children.Add(_bar);

            // ==================== 状态行 ====================
            _statusRow = new Border();
            _statusRow.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            _statusCanvas = new Canvas();
            _progressBar = new ThemeProgressBar();
            _lblProgressText = new TextBlock { Text = "", TextAlignment = TextAlignment.Right };
            _lblProgressText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblProgressText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblProgressText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            _lblStatus = new TextBlock { Text = "就绪", TextAlignment = TextAlignment.Left, TextTrimming = TextTrimming.CharacterEllipsis };
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblStatus.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblStatus.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            _statusCanvas.Children.Add(_progressBar);
            _statusCanvas.Children.Add(_lblProgressText);
            _statusCanvas.Children.Add(_lblStatus);
            _statusRow.Child = _statusCanvas;
            _statusRow.SizeChanged += (_, _) => LayoutStatusRow();
            DockPanel.SetDock(_statusRow, Dock.Bottom);
            root.Children.Add(_statusRow);

            // ==================== 正文 ====================
            _rtbContent = new RichTextBox
            {
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                IsTabStop = false,
                Padding = new Thickness(4)
            };
            _rtbContent.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            _rtbContent.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _rtbContent.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            _rtbContent.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            SetPlainText(_rtbContent, HelpContent);

            var body = new Border
            {
                BorderThickness = new Thickness(1),
                Margin = new Thickness(Edge + 6, Group, Edge + 6, Gap),
                Child = _rtbContent
            };
            body.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            body.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            root.Children.Add(body);

            Content = root;

            ApplyMetrics();
            LayoutTopBar();
            LayoutStatusRow();
            LayoutBar();
            SizeChanged += (_, _) => { LayoutTopBar(); LayoutStatusRow(); LayoutBar(); };
            Theme.Changed += OnThemeChanged;
            Loaded += (_, _) =>
            {
                LayoutTopBar();
                LayoutStatusRow();
                LayoutBar();
                try
                {
                    _rtbContent.CaretPosition = _rtbContent.Document.ContentStart;
                    _rtbContent.ScrollToHome();
                }
                catch { }
                _btnClose.Focus();
            };
            Closed += (_, _) => Theme.Changed -= OnThemeChanged;
        }

        private static Button MakeButton(string text, bool primary)
        {
            var b = new Button { Content = text };
            b.SetResourceReference(StyleProperty, primary ? "TkButton" : "TkGhostButton");
            return b;
        }

        private static void SetPlainText(RichTextBox rtb, string text)
        {
            rtb.Document.Blocks.Clear();
            if (string.IsNullOrEmpty(text)) return;
            var range = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
            range.Text = text;
        }

        private static string LastCheckText()
        {
            var lastCheckDt = UpdateHelper.GetLastCheckTimePublic();
            if (lastCheckDt == DateTime.MinValue)
                return "尚未检测过更新（每天自动检测一次）";

            var checkedToday = lastCheckDt.Date == DateTime.Now.Date;
            string remainText = checkedToday ? "（今日已检测）" : "（可手动检测更新）";
            return $"上次检测: {lastCheckDt:yyyy-MM-dd HH:mm}  {remainText}";
        }

        private void OnThemeChanged()
        {
            ApplyMetrics();
            LayoutTopBar();
            LayoutStatusRow();
            LayoutBar();
        }

        private void ApplyMetrics()
        {
            _topBar.Height = BarH + RowH;
            _statusRow.Height = BarH;
            _bar.Height = BarH;
            _progressBar.Height = Math.Max(10, RowH - 8);
            _progressBar.Width = 200;
        }

        private void LayoutTopBar()
        {
            double m = Edge + 6;
            double y = RowPad;
            _lblTitle.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double titleH = _lblTitle.DesiredSize.Height;
            _lblTitle.Width = Math.Max(0, (ActualWidth > 0 ? ActualWidth : Width) - m * 2);
            _lblTitle.Height = titleH;
            Canvas.SetLeft(_lblTitle, m);
            Canvas.SetTop(_lblTitle, y);
            _lblLastCheck.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _lblLastCheck.Width = Math.Max(0, (ActualWidth > 0 ? ActualWidth : Width) - m * 2);
            _lblLastCheck.Height = _lblLastCheck.DesiredSize.Height;
            Canvas.SetLeft(_lblLastCheck, m + 1);
            Canvas.SetTop(_lblLastCheck, y + titleH + 2);
        }

        private void LayoutStatusRow()
        {
            double m = Edge + 6;
            int rowH = RowH;
            int y = (int)((_statusRow.Height - rowH) / 2);
            const double barW = 200;
            const double textW = 44;
            double width = _statusRow.ActualWidth > 0 ? _statusRow.ActualWidth : Width;
            double height = _statusRow.Height;
            double barH = Math.Max(10, rowH - 8);
            double barX = Math.Max(m, width - m - textW - Gap - barW);
            double barY = (height - barH) / 2;

            _progressBar.Width = barW;
            _progressBar.Height = barH;
            Canvas.SetLeft(_progressBar, barX);
            Canvas.SetTop(_progressBar, barY);

            _lblProgressText.Width = textW;
            _lblProgressText.Height = rowH;
            Canvas.SetLeft(_lblProgressText, barX + barW + Gap);
            Canvas.SetTop(_lblProgressText, y);

            _lblStatus.Width = Math.Max(60, barX - m - Group);
            _lblStatus.Height = rowH;
            Canvas.SetLeft(_lblStatus, m);
            Canvas.SetTop(_lblStatus, y);
        }

        private void LayoutBar()
        {
            // 用按钮条客户区宽度，避免把窗口边框算进去导致按钮整体右偏/右侧贴边
            double width = _barCanvas.ActualWidth > 0 ? _barCanvas.ActualWidth : _bar.ActualWidth;
            if (width <= 0) width = Math.Max(0, Width - 16);
            double x = width - Edge;
            var buttons = new[] { _btnClose, _btnCheckUpdate, _btnChangelog, _btnForceReinstall };
            foreach (var b in buttons)
            {
                string text = b.Content as string ?? "";
                double w = DialogUi.FitWidth(text);
                b.Width = w;
                b.Height = RowH;
                Canvas.SetLeft(b, Math.Max(0, x - w));
                Canvas.SetTop(b, RowPad);
                x -= w + Gap;
            }
        }

        private async void OnCheckUpdateClick(object sender, RoutedEventArgs e)
        {
            _btnCheckUpdate.IsEnabled = false;
            _lblStatus.Text = "正在检查更新...";
            _progressBar.Marquee = true;

            try
            {
                _lastCheckResult = await UpdateHelper.CheckManualAsync();
                _lblLastCheck.Text = LastCheckText();

                if (_lastCheckResult.HasUpdate)
                {
                    _lblStatus.Text = $"发现新版本 v{_lastCheckResult.RemoteVersion}！";

                    // 统一使用 UpdateNotifyForm 弹窗（点击"立即更新"后内部切换为下载进度界面）
                    var notifyForm = new UpdateNotifyForm(_lastCheckResult) { Owner = this };
                    notifyForm.ShowDialog();

                    if (notifyForm.UserChoice == 2)
                    {
                        UpdateHelper.AddSkippedVersion(_lastCheckResult.RemoteVersion);
                        _lblStatus.Text = $"已跳过版本 v{_lastCheckResult.RemoteVersion}";
                    }
                    else if (notifyForm.UserChoice == 3)
                    {
                        _lblStatus.Text = $"已忽略版本 v{_lastCheckResult.RemoteVersion}，下次启动时再次提示";
                    }
                    // UserChoice == 1 → UpdateNotifyForm 内部已处理下载和退出
                }
                else
                {
                    _lblStatus.Text = "已是最新版本！";
                }
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "检查更新失败";
                Alert.ShowError(this, $"检查更新失败：{ex.Message}", "网络错误", ex);
            }
            finally
            {
                _progressBar.Marquee = false;
                _progressBar.Value = 0;
                _btnCheckUpdate.IsEnabled = true;
            }
        }

        private void OnForceReinstallClick(object sender, RoutedEventArgs e)
        {
            if (_lastCheckResult == null)
            {
                OnCheckUpdateClick(sender, e);
                return;
            }

            var result = Alert.ShowConfirm(this,
                $"当前版本 v{_lastCheckResult.CurrentVersion}，确定要强制重装吗？\n" +
                "将重新下载并覆盖当前程序文件。",
                "强制重装");

            if (result != MessageBoxResult.Yes) return;

            // 用 UpdateNotifyForm 展示强制重装的下载进度
            var notifyForm = new UpdateNotifyForm(_lastCheckResult) { Owner = this };
            notifyForm.ShowDialog();
            // UserChoice == 1 → UpdateNotifyForm 内部已处理下载和退出
        }

        /// <summary>便捷方法：显示更新窗体</summary>
        public static void ShowUpdateForm(Window? owner)
        {
            var form = new UpdateForm();
            if (owner != null) form.Owner = owner;
            form.ShowDialog();
        }
    }
}
