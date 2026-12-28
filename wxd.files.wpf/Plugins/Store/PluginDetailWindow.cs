using System;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using wxd.files.winforms;
using wxd.files.wpf.Plugins;
using wxd.files.wpf.Plugins.Store;

namespace wxd.files.wpf;

/// <summary>
/// 插件详情：点商店卡片打开。卸载、启用/禁用、打开目录、主页这些「管理类」操作都收在这里，
/// 商店卡片上只留「装 / 更新」这一个高频动作——浏览时不被按钮淹没。
/// </summary>
internal sealed class PluginDetailWindow : Window
{
    private readonly PluginStoreWindow.Row _row;
    private readonly CatalogIndex? _index;
    private readonly StoreSource? _source;

    private readonly TextBlock _status = new();
    private readonly ThemeProgressBar _progress = new();
    private readonly Button _btnInstall;
    private readonly Button _btnUpdate;
    private readonly Button _btnUninstall;
    private readonly Button _btnToggle;
    private readonly Button _btnOpenDir;
    private readonly Button _btnHomepage;

    private bool _busy;

    public PluginDetailWindow(PluginStoreWindow.Row row, CatalogIndex? index, StoreSource? source)
    {
        _row = row;
        _index = index;
        _source = source;

        // 页眉图标的绑定靠它；其余文本直接取 row，不走绑定
        DataContext = row;

        Title = string.IsNullOrEmpty(row.Name) ? "插件详情" : row.Name;
        Width = 660;
        Height = 580;
        MinWidth = 480;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(StyleProperty, "TkWindow");

        var root = new DockPanel { LastChildFill = true };

        // ==================== 页眉：图标 + 名称 + 元信息 ====================
        var header = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(16, 14, 16, 14) };
        header.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
        header.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
        DockPanel.SetDock(header, Dock.Top);

        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var iconHost = new Grid { Width = 56, Height = 56, VerticalAlignment = VerticalAlignment.Top };
        var image = new Image { Stretch = Stretch.UniformToFill };
        image.SetBinding(Image.SourceProperty, new Binding(nameof(PluginStoreWindow.Row.Icon)));
        image.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(PluginStoreWindow.Row.IconVisibility)));
        var tile = new Border { CornerRadius = new CornerRadius(10) };
        tile.SetBinding(Border.BackgroundProperty, new Binding(nameof(PluginStoreWindow.Row.FallbackBrush)));
        tile.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(PluginStoreWindow.Row.FallbackVisibility)));
        var initial = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brushes.White,
            FontSize = 22,
            FontWeight = FontWeights.Bold,
        };
        initial.SetBinding(TextBlock.TextProperty, new Binding(nameof(PluginStoreWindow.Row.Initial)));
        tile.Child = initial;
        iconHost.Children.Add(image);
        iconHost.Children.Add(tile);
        Grid.SetColumn(iconHost, 0);
        headerGrid.Children.Add(iconHost);

        var headStack = new StackPanel { Margin = new Thickness(14, 0, 0, 0) };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
        var name = new TextBlock { Text = row.Name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        name.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
        name.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeLarge");
        name.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
        nameRow.Children.Add(name);

        if (!string.IsNullOrEmpty(row.TagText))
        {
            var tag = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            tag.SetResourceReference(Border.BackgroundProperty, "Tk.Selection");
            var tagText = new TextBlock { Text = row.TagText, FontSize = 11 };
            tagText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.SelectionText");
            tag.Child = tagText;
            nameRow.Children.Add(tag);
        }

        var meta = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        meta.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        meta.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
        meta.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
        meta.Text = BuildMetaText();

        headStack.Children.Add(nameRow);
        headStack.Children.Add(meta);
        Grid.SetColumn(headStack, 1);
        headerGrid.Children.Add(headStack);

        header.Child = headerGrid;
        root.Children.Add(header);

        // ==================== 底栏：状态 + 进度 + 操作 ====================
        var bottom = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 10, 16, 10) };
        bottom.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
        bottom.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
        DockPanel.SetDock(bottom, Dock.Bottom);
        var bottomStack = new StackPanel();

        var statusRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _status.TextWrapping = TextWrapping.Wrap;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        _status.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
        _status.Text = row.Required
            ? "基础组件：随主程序附带、宿主强依赖，不可卸载或禁用（可以更新）。"
            : "已加载的插件不能在运行期替换或删除：更新与卸载会登记为待生效，重启后生效。";
        Grid.SetColumn(_status, 0);

        _progress.Width = 160;
        _progress.Height = 10;
        _progress.Margin = new Thickness(12, 0, 0, 0);
        _progress.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_progress, 1);

        statusRow.Children.Add(_status);
        statusRow.Children.Add(_progress);

        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        _btnInstall = MakeButton("安装", OnInstallOrUpdate);
        _btnUpdate = MakeButton("更新", OnInstallOrUpdate);
        _btnUninstall = MakeButton("卸载", OnUninstall);
        _btnToggle = MakeButton(row.Enabled ? "禁用" : "启用", OnToggle);
        _btnOpenDir = MakeButton("打开目录", OnOpenDir);
        _btnHomepage = MakeButton("主页", OnHomepage);
        var close = MakeButton("关闭", Close);
        buttons.Children.Add(_btnInstall);
        buttons.Children.Add(_btnUpdate);
        buttons.Children.Add(_btnUninstall);
        buttons.Children.Add(_btnToggle);
        buttons.Children.Add(_btnOpenDir);
        buttons.Children.Add(_btnHomepage);
        buttons.Children.Add(close);

        bottomStack.Children.Add(statusRow);
        bottomStack.Children.Add(buttons);
        bottom.Child = bottomStack;
        root.Children.Add(bottom);

        // ==================== 正文：说明 + 更新内容 + 目录诊断 ====================
        var body = new Border { Padding = new Thickness(16, 12, 16, 12) };
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var bodyStack = new StackPanel();

        if (!string.IsNullOrEmpty(row.Description))
            bodyStack.Children.Add(MakeParagraph(row.Description));

        if (row.Entry != null && !string.IsNullOrEmpty(row.BundleText))
            bodyStack.Children.Add(MakeParagraph(
                $"安装或更新会先把{row.BundleText}下载到临时目录并校验，通过后再复制进 .wxd-work\\plugins。"));

        if (!string.IsNullOrEmpty(row.ReleaseNotes))
        {
            bodyStack.Children.Add(MakeCaption("更新内容"));
            bodyStack.Children.Add(MakeParagraph(row.ReleaseNotes.Trim()));
        }

        if (row.Installed != null)
        {
            bodyStack.Children.Add(MakeCaption("本机"));
            var local = new StringBuilder();
            local.AppendLine($"目录：{row.Installed.Directory}");
            if (!string.IsNullOrEmpty(row.Installed.Diagnostic)) local.AppendLine($"诊断：{row.Installed.Diagnostic}");
            if (row.Installed.IsLoaded) local.AppendLine($"已注册 {row.Installed.ContributionCount} 个入口");
            if (row.Pending != null) local.AppendLine($"待生效操作：{row.Pending.Op}（重启后生效）");
            bodyStack.Children.Add(MakeParagraph(local.ToString().TrimEnd()));
        }

        if (row.Entry == null)
            bodyStack.Children.Add(MakeParagraph("仓库里没有这个插件的记录（本地导入），无法从商店更新。"));

        scroll.Content = bodyStack;
        body.Child = scroll;
        root.Children.Add(body);

        Content = root;
        AppBackground.AttachWindow(this);

        ApplyButtonStates();
    }

    private string BuildMetaText()
    {
        var meta = new StringBuilder();
        meta.Append($"版本 {_row.Version}");
        if (!string.IsNullOrEmpty(_row.Author)) meta.Append($"  ·  {_row.Author}");
        meta.Append($"  ·  {_row.Category}");
        if (!string.IsNullOrEmpty(_row.BundleText)) meta.Append($"  ·  {_row.BundleText}");
        if (!string.IsNullOrEmpty(_row.UpdatedAt)) meta.Append($"  ·  {_row.UpdatedAt}");
        if (!string.IsNullOrEmpty(_row.SourceText)) meta.Append($"  ·  来源 {_row.SourceText}");
        meta.Append($"  ·  {_row.StateText}");
        return meta.ToString();
    }

    private static TextBlock MakeCaption(string text)
    {
        var tb = new TextBlock { Text = text, Margin = new Thickness(0, 12, 0, 4), FontWeight = FontWeights.SemiBold };
        tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
        tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
        tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
        return tb;
    }

    private static TextBlock MakeParagraph(string text)
    {
        var tb = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
        tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
        tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
        return tb;
    }

    private Button MakeButton(string text, Action act)
    {
        var btn = ToolUi.MakeButton(text, margin: new Thickness(0, 0, 6, 6));
        btn.Click += (_, _) => act();
        return btn;
    }

    private void ApplyButtonStates()
    {
        bool hasSource = _index != null && _source != null && !_busy;
        // 已登记待生效（刚点过更新/卸载）：按钮要禁用，否则会重复下载、重复登记
        bool pending = PluginStoreService.Instance.FindPending(_row.Id) != null;
        // 基础组件随主程序附带、宿主强依赖：只留「更新」，不给卸载与禁用
        bool manageable = _row.Installed != null && !_busy && !_row.Required && !pending;

        _btnInstall.IsEnabled = !pending && _row.Entry != null && _row.Installed == null && hasSource;
        _btnUpdate.IsEnabled = !pending && _row.Entry != null && _row.UpdateAvailable && hasSource;
        _btnUpdate.Content = pending ? "待重启" : "更新";
        _btnUninstall.IsEnabled = manageable;
        _btnToggle.IsEnabled = manageable;
        _btnUninstall.Visibility = _row.Required ? Visibility.Collapsed : Visibility.Visible;
        _btnToggle.Visibility = _row.Required ? Visibility.Collapsed : Visibility.Visible;
        _btnOpenDir.IsEnabled = _row.Installed != null;
        _btnHomepage.IsEnabled = !string.IsNullOrEmpty(_row.Homepage);
        _btnToggle.Content = _row.Enabled ? "禁用" : "启用";
    }

    // ==================== 操作 ====================

    private async void OnInstallOrUpdate()
    {
        if (_row.Entry == null || _index == null || _source == null || _busy) return;

        _busy = true;
        ApplyButtonStates();
        try
        {
            _status.Text = $"正在下载 {_row.Name}…";
            _progress.Value = 0;

            var result = await PluginStoreService.Instance.InstallAsync(_index, _row.Entry, _source, ReportProgress);

            _status.Text = result.Message;
            if (!result.Ok) Alert.ShowError(this, result.Message, "安装插件");
            else
            {
                // 这一行是打开窗口时的快照，装完就让它不能再点一次
                _btnInstall.IsEnabled = false;
                _btnUpdate.IsEnabled = false;
            }
        }
        catch (Exception ex)
        {
            _status.Text = "安装失败：" + ex.Message;
            Alert.ShowError(this, "安装失败：" + ex.Message, "安装插件", ex);
        }
        finally
        {
            _busy = false;
            _progress.Value = 0;
            ApplyButtonStates();
        }
    }

    /// <summary>
    /// 安装进度回调。服务内部用了 ConfigureAwait(false)，回调很可能来自后台线程，
    /// 而 IsLoaded 这类 UI 成员只能在 UI 线程读——先判线程再碰 UI，窗口已关就丢弃。
    /// </summary>
    private void ReportProgress(int percent)
    {
        try
        {
            if (!Dispatcher.CheckAccess())
            {
                if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
                Dispatcher.BeginInvoke(new Action(() => ReportProgress(percent)));
                return;
            }
            if (!IsLoaded) return;
            _progress.Value = percent;
        }
        catch (System.Threading.Tasks.TaskCanceledException)
        {
            // 窗口已关闭、调度器已停：进度条不必再更新，不影响安装本身
        }
    }

    private void OnUninstall()
    {
        if (_row.Installed == null || _row.Required) return;

        string message = $"确定卸载「{_row.Name}」？\n\n插件目录及其全部文件会被删除：\n{_row.Installed.Directory}"
                         + (_row.Installed.IsLoaded ? "\n\n插件本次启动已加载：会登记为待生效，重启后删除。" : "");
        if (Alert.ShowConfirm(this, message, "卸载插件") != MessageBoxResult.Yes) return;

        var result = PluginStoreService.Instance.Uninstall(_row.Id);
        _status.Text = result.Message;
        if (!result.Ok)
        {
            Alert.ShowError(this, result.Message, "卸载插件");
            return;
        }

        _btnUninstall.IsEnabled = false;
        _btnToggle.IsEnabled = false;
        _btnOpenDir.IsEnabled = false;
    }

    private void OnToggle()
    {
        if (_row.Installed == null || string.IsNullOrEmpty(_row.Id) || _row.Required) return;

        bool enable = !_row.Enabled;
        PluginStateStore.SetEnabled(_row.Id, enable);
        _status.Text = $"已{(enable ? "启用" : "禁用")}「{_row.Name}」，重启后生效";
        _btnToggle.Content = enable ? "禁用" : "启用";
    }

    private void OnOpenDir()
    {
        if (_row.Installed == null) return;
        try
        {
            Process.Start(new ProcessStartInfo(_row.Installed.Directory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Alert.ShowError(this, "无法打开目录：" + ex.Message, "插件详情", ex);
        }
    }

    private void OnHomepage()
    {
        if (string.IsNullOrEmpty(_row.Homepage)) return;
        try
        {
            Process.Start(new ProcessStartInfo(_row.Homepage) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Alert.ShowError(this, "无法打开主页：" + ex.Message, "插件详情", ex);
        }
    }
}
