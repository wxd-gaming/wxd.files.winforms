using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 数据库驱动管理：按数据库类型切换（MySQL / SQLite / PostgreSQL / SQL Server），
    /// 固定版本从 NuGet 按需下载/校验/解压，或离线导入 nupkg；HBase 不需要下载驱动。
    /// </summary>
    internal sealed class DbDriverDialog : Window
    {
        private static readonly DbProviderDefinition[] DriverProviders = DbProviderCatalog.All
            .Where(p => !string.IsNullOrEmpty(p.DriverId) && DbDriverCatalog.Find(p.DriverId) != null)
            .ToArray();

        private DbProviderDefinition _provider;
        private DbDriverManager _manager;
        private readonly ComboBox _providerCombo;
        private readonly TextBlock _titleText = new();
        private readonly TextBlock _infoText = new();
        private readonly TextBlock _hintText = new();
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
        private bool _suppressProviderChange;

        public DbDriverDialog(DbProviderDefinition? provider = null)
        {
            _provider = ResolveDriverProvider(provider ?? DbProviderCatalog.MySql);
            _manager = new DbDriverManager(RequireDefinition(_provider));
            Title = _provider.ShortName + " 驱动管理";
            Width = 620;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);

            var root = new DockPanel { LastChildFill = true };
            var body = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };

            var headRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _titleText.Text = "驱动（按需下载，不随主程序发布）";
            _titleText.FontWeight = FontWeights.SemiBold;
            _titleText.VerticalAlignment = VerticalAlignment.Center;
            _titleText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            _titleText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            _titleText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeList");
            Grid.SetColumn(_titleText, 0);
            headRow.Children.Add(_titleText);

            _providerCombo = ToolUi.MakeCombo(220, new Thickness(12, 0, 0, 0),
                DriverProviders.Select(p => (object)(p.ShortName + "（" + p.DisplayName + "）")).ToArray());
            _providerCombo.HorizontalAlignment = HorizontalAlignment.Right;
            AutomationProperties.SetAutomationId(_providerCombo, "dbDriverType");
            _providerCombo.SelectionChanged += OnProviderChanged;
            Grid.SetColumn(_providerCombo, 1);
            headRow.Children.Add(_providerCombo);
            body.Children.Add(headRow);

            _infoText.TextWrapping = TextWrapping.Wrap;
            _infoText.Margin = new Thickness(0, 2, 0, 10);
            _infoText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _infoText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _infoText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            body.Children.Add(_infoText);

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
            AutomationProperties.SetAutomationId(_lblState, "dbDriverState");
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
            AutomationProperties.SetAutomationId(_lblStatus, "dbDriverStatus");
            _lblStatus.Margin = new Thickness(0, 8, 0, 0);
            _lblStatus.TextWrapping = TextWrapping.Wrap;
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblStatus.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblStatus.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            stateStack.Children.Add(_lblStatus);
            _progress.Height = 10;
            _progress.Margin = new Thickness(0, 8, 0, 0);
            stateStack.Children.Add(_progress);
            stateBox.Child = stateStack;
            body.Children.Add(stateBox);

            _hintText.TextWrapping = TextWrapping.Wrap;
            _hintText.Margin = new Thickness(0, 10, 0, 0);
            _hintText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _hintText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _hintText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            body.Children.Add(_hintText);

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
            AutomationProperties.SetAutomationId(_btnDownload, "dbDriverDownload");
            AutomationProperties.SetAutomationId(_btnImport, "dbDriverImport");
            AutomationProperties.SetAutomationId(_btnRemove, "dbDriverRemove");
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
            _suppressProviderChange = true;
            int index = Array.FindIndex(DriverProviders, p => p.Kind == _provider.Kind);
            _providerCombo.SelectedIndex = index >= 0 ? index : 0;
            _suppressProviderChange = false;
            ApplyProviderTexts();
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

        private static DbProviderDefinition ResolveDriverProvider(DbProviderDefinition provider)
        {
            foreach (var p in DriverProviders)
                if (p.Kind == provider.Kind) return p;
            return DbProviderCatalog.MySql;
        }

        private static DbDriverDefinition RequireDefinition(DbProviderDefinition provider)
            => DbDriverCatalog.Find(provider.DriverId)
               ?? throw new InvalidOperationException("未知的数据库驱动类型：" + provider.ProviderId);

        private void OnProviderChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressProviderChange) return;
            int index = _providerCombo.SelectedIndex;
            if (index < 0 || index >= DriverProviders.Length) return;
            if (DriverProviders[index].Kind == _provider.Kind) return;
            if (_busy)
            {
                // 安装/移除过程中不允许切类型
                _suppressProviderChange = true;
                int current = Array.FindIndex(DriverProviders, p => p.Kind == _provider.Kind);
                _providerCombo.SelectedIndex = current >= 0 ? current : 0;
                _suppressProviderChange = false;
                return;
            }
            _provider = DriverProviders[index];
            _manager = new DbDriverManager(RequireDefinition(_provider));
            Title = _provider.ShortName + " 驱动管理";
            _lblStatus.Text = "";
            ApplyProviderTexts();
            RefreshState();
        }

        private void ApplyProviderTexts()
        {
            var def = RequireDefinition(_provider);
            _titleText.Text = $"{_provider.ShortName} 驱动（按需下载，不随主程序发布）";
            _infoText.Text = $"驱动：{def.Description}\n许可：{def.LicenseName} · 安装目录独立于主程序，按需由可回收加载上下文加载";
            _hintText.Text = "下载源：NuGet 官方源，失败时自动回退国内镜像（华为云）。\n离线安装需同时选择：" +
                             string.Join("、", def.Packages.Select(p => $"{p.Id}.{p.Version}.nupkg"));
        }

        /// <summary>确保指定数据库类型的驱动已安装；HBase 不需要下载驱动，直接返回 true。</summary>
        public static bool EnsureDriver(DbProviderDefinition provider, Window? owner)
        {
            if (string.IsNullOrEmpty(provider.DriverId)) return true;
            var def = DbDriverCatalog.Find(provider.DriverId);
            if (def == null) return true;
            var manager = new DbDriverManager(def);
            if (manager.IsInstalled) return true;
            var result = Alert.ShowConfirm(owner,
                $"{provider.ShortName} 驱动尚未安装。\n驱动不随主程序发布，需要按需下载固定版本 {def.Version}。\n\n是否现在打开驱动管理下载？",
                $"缺少 {provider.ShortName} 驱动");
            if (result != MessageBoxResult.Yes) return false;
            var dlg = new DbDriverDialog(provider) { Owner = owner };
            dlg.ShowDialog();
            return manager.IsInstalled;
        }

        public static bool EnsureMysqlDriver(Window? owner) => EnsureDriver(DbProviderCatalog.MySql, owner);

        private void RefreshState()
        {
            var st = _manager.GetStatus();
            string name = _provider.ShortName;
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
            _providerCombo.IsEnabled = !_busy;
            if (!_busy)
            {
                _progress.Marquee = false;
                _progress.Value = st.Installed ? 100 : 0;
            }
            if (!_busy && string.IsNullOrEmpty(_lblStatus.Text))
                _lblStatus.Text = st.Installed
                    ? $"驱动已就绪，可以连接 {name}。"
                    : $"点击“下载并安装”获取 {name} 驱动。";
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
            string name = _provider.ShortName;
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
                Alert.ShowError(this, name + " 驱动安装失败：\n" + ex.Message, "驱动安装失败", ex);
            }
            finally
            {
                if (!_closing)
                {
                    SetBusy(false, _lblStatus.Text);
                    _lblStatus.SetResourceReference(TextBlock.ForegroundProperty,
                        _lblStatus.Text.StartsWith("安装失败", StringComparison.Ordinal) ? "Tk.DangerFg" : "Tk.Muted");
                }
            }
        }

        private async void OnImportClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            string name = _provider.ShortName;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = $"选择 {name} 驱动 nupkg（可多选）",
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
            string name = _provider.ShortName;
            if (Alert.ShowConfirm(this, $"确定移除已安装的 {name} 驱动吗？\n移除后需要重新下载或导入才能连接 {name}。", "移除驱动") != MessageBoxResult.Yes)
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
