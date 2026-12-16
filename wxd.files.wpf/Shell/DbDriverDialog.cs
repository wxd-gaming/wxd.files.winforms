using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>MySQL 驱动管理：固定版本从 NuGet 按需下载/校验/解压，或离线导入 nupkg。</summary>
    internal sealed class DbDriverDialog : Window
    {
        private readonly DbDriverManager _manager = new(DbDriverCatalog.Mysql);
        private readonly TextBlock _lblState = new();
        private readonly TextBlock _lblPath = new();
        private readonly TextBlock _lblStatus = new();
        private readonly ThemeProgressBar _progress = new();
        private readonly Button _btnDownload;
        private readonly Button _btnImport;
        private readonly Button _btnRemove;
        private readonly Button _btnClose;
        private CancellationTokenSource? _cts;
        private bool _busy;
        private bool _closing;

        public DbDriverDialog()
        {
            Title = "MySQL 驱动管理";
            Width = 600;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);

            var root = new DockPanel { LastChildFill = true };
            var body = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };

            var title = new TextBlock { Text = "MySQL 驱动（按需下载，不随主程序发布）", FontWeight = FontWeights.SemiBold };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            title.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            title.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeList");
            body.Children.Add(title);

            var info = new TextBlock
            {
                Text = "驱动：MySqlConnector 2.3.7 + Microsoft.Extensions.Logging.Abstractions 7.0.1\n" +
                       "许可：MIT（Copyright 2016–2024 Bradley Grainger）  ·  纯托管，无需原生库",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 10)
            };
            info.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            info.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            info.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            body.Children.Add(info);

            var stateBox = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Padding = new Thickness(12, 10, 12, 10)
            };
            stateBox.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            stateBox.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            var stateStack = new StackPanel();
            stateStack.Children.Add(_lblState);
            System.Windows.Automation.AutomationProperties.SetAutomationId(_lblState, "dbDriverState");
            _lblState.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            _lblState.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            _lblState.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            _lblPath.TextWrapping = TextWrapping.Wrap;
            _lblPath.Margin = new Thickness(0, 4, 0, 0);
            _lblPath.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblPath.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontMono");
            _lblPath.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            stateStack.Children.Add(_lblPath);
            _lblStatus.Text = "";
            System.Windows.Automation.AutomationProperties.SetAutomationId(_lblStatus, "dbDriverStatus");
            _lblStatus.Margin = new Thickness(0, 8, 0, 0);
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblStatus.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblStatus.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            stateStack.Children.Add(_lblStatus);
            _progress.Height = 10;
            _progress.Margin = new Thickness(0, 8, 0, 0);
            stateStack.Children.Add(_progress);
            stateBox.Child = stateStack;
            body.Children.Add(stateBox);

            var hint = new TextBlock
            {
                Text = "下载源：NuGet 官方源，失败时自动回退国内镜像（华为云）。\n" +
                       "离线安装需同时选择 MySqlConnector.2.3.7.nupkg 与 Microsoft.Extensions.Logging.Abstractions.7.0.1.nupkg。",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0)
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            hint.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            hint.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            body.Children.Add(hint);

            var bar = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 8, 16, 8)
            };
            bar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            bar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ops = new StackPanel { Orientation = Orientation.Horizontal };
            _btnDownload = DialogUi.Btn("下载并安装", primary: true);
            _btnImport = DialogUi.Btn("导入 nupkg…");
            _btnRemove = DialogUi.Btn("移除驱动");
            _btnImport.Margin = new Thickness(8, 0, 0, 0);
            _btnRemove.Margin = new Thickness(8, 0, 0, 0);
            System.Windows.Automation.AutomationProperties.SetAutomationId(_btnDownload, "dbDriverDownload");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_btnImport, "dbDriverImport");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_btnRemove, "dbDriverRemove");
            _btnDownload.Click += OnDownloadClick;
            _btnImport.Click += OnImportClick;
            _btnRemove.Click += OnRemoveClick;
            ops.Children.Add(_btnDownload);
            ops.Children.Add(_btnImport);
            ops.Children.Add(_btnRemove);
            Grid.SetColumn(ops, 0);
            barGrid.Children.Add(ops);

            _btnClose = DialogUi.Btn("关闭", primary: false);
            _btnClose.MinWidth = 76;
            _btnClose.IsCancel = true;
            _btnClose.Click += (_, _) => Close();
            Grid.SetColumn(_btnClose, 1);
            barGrid.Children.Add(_btnClose);
            bar.Child = barGrid;
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);
            root.Children.Add(body);

            Content = root;
            Loaded += (_, _) => RefreshState();
            Closing += (_, _) =>
            {
                _closing = true;
                try { _cts?.Cancel(); } catch { }
            };
            Closed += (_, _) =>
            {
                try { _cts?.Dispose(); } catch { }
            };
            RefreshState();
        }

        public static bool EnsureMysqlDriver(Window? owner)
        {
            var manager = new DbDriverManager(DbDriverCatalog.Mysql);
            if (manager.IsInstalled) return true;
            var result = Alert.ShowConfirm(owner,
                "MySQL 驱动尚未安装。\n驱动不随主程序发布，需要按需下载固定版本（约 3.4 MB）。\n\n是否现在打开驱动管理下载？",
                "缺少 MySQL 驱动");
            if (result != MessageBoxResult.Yes) return false;
            var dlg = new DbDriverDialog { Owner = owner };
            dlg.ShowDialog();
            return manager.IsInstalled;
        }

        private void RefreshState()
        {
            var st = _manager.GetStatus();
            _lblState.Text = st.Installed
                ? $"状态：已安装  v{st.Version}"
                : $"状态：未安装（需要 v{st.Version}）";
            _lblState.SetResourceReference(TextBlock.ForegroundProperty, st.Installed ? "Tk.SuccessFg" : "Tk.Text");
            _lblPath.Text = "安装目录：" + st.Directory;
            _btnDownload.Content = st.Installed ? "重新安装" : "下载并安装";
            _btnDownload.Width = Math.Max(84, DialogUi.FitWidth(_btnDownload.Content?.ToString() ?? ""));
            _btnDownload.IsEnabled = !_busy;
            _btnImport.IsEnabled = !_busy;
            _btnRemove.IsEnabled = !_busy && st.Installed;
            if (!_busy)
            {
                _progress.Marquee = false;
                _progress.Value = st.Installed ? 100 : 0;
            }
            if (!_busy && string.IsNullOrEmpty(_lblStatus.Text))
                _lblStatus.Text = st.Installed ? "驱动已就绪，可以连接 MySQL。" : "点击“下载并安装”获取 MySQL 驱动。";
        }

        private void SetBusy(bool busy, string status)
        {
            _busy = busy;
            _lblStatus.Text = status;
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _progress.Marquee = busy;
            if (!busy) _progress.Value = 0;
            RefreshState();
        }

        private async void OnDownloadClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            SetBusy(true, "准备下载…");
            var progress = new Progress<DbDriverProgress>(p =>
            {
                if (_closing) return;
                _lblStatus.Text = p.Message;
            });
            try
            {
                await _manager.InstallFromNuGetAsync(progress, _cts.Token);
                if (_closing) return;
                _lblStatus.Text = "安装完成，驱动已就绪。";
                _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.SuccessFg");
            }
            catch (OperationCanceledException)
            {
                if (_closing) return;
                _lblStatus.Text = "已取消安装。";
            }
            catch (Exception ex)
            {
                if (_closing) return;
                _lblStatus.Text = "安装失败：" + ex.Message;
                _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
                Alert.ShowError(this, "MySQL 驱动安装失败：\n" + ex.Message, "驱动安装失败", ex);
            }
            finally
            {
                if (!_closing)
                {
                    SetBusy(false, _lblStatus.Text);
                    _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, _lblStatus.Text.StartsWith("安装失败", StringComparison.Ordinal) ? "Tk.DangerFg" : "Tk.Muted");
                }
            }
        }

        private async void OnImportClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择 MySQL 驱动 nupkg（可多选）",
                Filter = "NuGet 包 (*.nupkg)|*.nupkg",
                Multiselect = true
            };
            if (dlg.ShowDialog(this) != true) return;
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            SetBusy(true, "正在校验离线包…");
            var progress = new Progress<DbDriverProgress>(p =>
            {
                if (_closing) return;
                _lblStatus.Text = p.Message;
            });
            try
            {
                await _manager.InstallFromLocalPackagesAsync(dlg.FileNames, progress, _cts.Token);
                if (_closing) return;
                _lblStatus.Text = "离线安装完成，驱动已就绪。";
                _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.SuccessFg");
            }
            catch (OperationCanceledException)
            {
                if (_closing) return;
                _lblStatus.Text = "已取消安装。";
            }
            catch (Exception ex)
            {
                if (_closing) return;
                _lblStatus.Text = "离线安装失败：" + ex.Message;
                _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
                Alert.ShowError(this, "离线安装失败：\n" + ex.Message, "驱动安装失败", ex);
            }
            finally
            {
                if (!_closing)
                {
                    bool error = _lblStatus.Text.StartsWith("离线安装失败", StringComparison.Ordinal);
                    SetBusy(false, _lblStatus.Text);
                    _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, error ? "Tk.DangerFg" : "Tk.Muted");
                }
            }
        }

        private void OnRemoveClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (Alert.ShowConfirm(this, "确定移除已安装的 MySQL 驱动吗？\n移除后需要重新下载或导入才能连接 MySQL。", "移除驱动") != MessageBoxResult.Yes)
                return;
            try
            {
                _manager.RemoveDriver();
                _lblStatus.Text = "驱动已移除。";
                _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                RefreshState();
            }
            catch (Exception ex)
            {
                Alert.ShowError(this, "移除驱动失败：" + ex.Message, "移除失败");
            }
        }
    }
}
