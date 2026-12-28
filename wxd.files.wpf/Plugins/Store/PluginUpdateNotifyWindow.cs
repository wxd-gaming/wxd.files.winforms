using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using wxd.files.winforms;
using wxd.files.wpf.Plugins;
using wxd.files.wpf.Plugins.Store;

namespace wxd.files.wpf;

/// <summary>
/// 插件更新提示窗：发现更新 → 下载校验 → 提示重启。
/// 三按钮口径同主程序 UpdateNotifyForm：立即更新 / 跳过此版本 / 取消。
/// </summary>
internal sealed class PluginUpdateNotifyWindow : Window
{
    private readonly List<PluginUpdateInfo> _updates;

    private readonly TextBlock _summary = new();
    private readonly TextBlock _status = new();
    private readonly TextBox _detail;
    private readonly ThemeProgressBar _progress = new();
    private readonly TextBlock _percent = new();
    private readonly Button _btnUpdate;
    private readonly Button _btnSkip;
    private readonly Button _btnCancel;
    private readonly Button _btnRestart;

    private bool _closed;
    private bool _busy;

    public PluginUpdateNotifyWindow(List<PluginUpdateInfo> updates)
    {
        _updates = updates;

        Title = "插件更新";
        Width = 660;
        Height = 500;
        MinWidth = 520;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Topmost = true;
        SetResourceReference(StyleProperty, "TkWindow");

        var root = new DockPanel { LastChildFill = true };

        // ==================== 页眉 ====================
        var top = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(12, 10, 12, 10) };
        top.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
        top.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
        DockPanel.SetDock(top, Dock.Top);
        var topStack = new StackPanel();
        _summary.Text = $"发现 {_updates.Count} 个插件有更新";
        _summary.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
        _summary.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
        _summary.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
        _status.Margin = new Thickness(0, 4, 0, 0);
        _status.TextWrapping = TextWrapping.Wrap;
        _status.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        _status.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
        _status.Text = "更新会先把整包下载到临时目录并校验，再复制进 .wxd-work；已加载的插件不能运行期替换，重启后生效。";
        topStack.Children.Add(_summary);
        topStack.Children.Add(_status);
        top.Child = topStack;
        root.Children.Add(top);

        // ==================== 按钮条 ====================
        var bar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 8, 12, 8) };
        bar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
        bar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
        DockPanel.SetDock(bar, Dock.Bottom);

        var barGrid = new Grid();
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var progressHost = new Grid { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        progressHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        progressHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _progress.Height = 12;
        _progress.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(_progress, 0);
        _percent.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
        _percent.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        _percent.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
        _percent.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_percent, 1);
        progressHost.Children.Add(_progress);
        progressHost.Children.Add(_percent);
        Grid.SetColumn(progressHost, 0);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        _btnSkip = ToolUi.MakeButton("跳过此版本", margin: new Thickness(0, 0, 6, 0));
        _btnCancel = ToolUi.MakeButton("取消", margin: new Thickness(0, 0, 6, 0));
        _btnUpdate = ToolUi.MakeButton("立即更新", primary: true, margin: new Thickness(0));
        _btnRestart = ToolUi.MakeButton("立即重启", primary: true, margin: new Thickness(0));
        _btnRestart.Visibility = Visibility.Collapsed;
        _btnUpdate.IsDefault = true;
        _btnSkip.Click += (_, _) => { SkipAll(); Close(); };
        _btnCancel.Click += (_, _) => Close();
        _btnUpdate.Click += OnUpdateClick;
        _btnRestart.Click += (_, _) => PluginStoreService.Instance.RestartApp();
        buttons.Children.Add(_btnSkip);
        buttons.Children.Add(_btnCancel);
        buttons.Children.Add(_btnUpdate);
        buttons.Children.Add(_btnRestart);
        Grid.SetColumn(buttons, 1);

        barGrid.Children.Add(progressHost);
        barGrid.Children.Add(buttons);
        bar.Child = barGrid;
        root.Children.Add(bar);

        // ==================== 正文 ====================
        var body = new Border { Margin = new Thickness(12, 10, 12, 10) };
        _detail = ToolUi.MakeEditor(readOnly: true);
        _detail.Text = BuildDetailText();
        body.Child = ToolUi.Bordered(_detail);
        root.Children.Add(body);

        Content = root;
        AppBackground.AttachWindow(this);

        Closed += (_, _) => _closed = true;
    }

    private string BuildDetailText()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < _updates.Count; i++)
        {
            var u = _updates[i];
            sb.AppendLine($"━━━ {u.Entry.Name} ━━━");
            sb.AppendLine($"当前版本：v{u.InstalledVersion}    最新版本：v{u.Entry.Version}    来源：{u.SourceName}");
            if (!string.IsNullOrWhiteSpace(u.Entry.Description))
                sb.AppendLine(u.Entry.Description.Trim());
            if (!string.IsNullOrWhiteSpace(u.Entry.ReleaseNotes))
            {
                sb.AppendLine();
                sb.AppendLine("更新内容：");
                sb.AppendLine(u.Entry.ReleaseNotes.Trim());
            }
            if (i < _updates.Count - 1) sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    }

    private void SkipAll()
    {
        foreach (var u in _updates)
            PluginStoreService.Instance.SkipVersion(u.Entry.Id, u.Entry.Version);
    }

    /// <summary>
    /// 安装进度回调。服务内部用了 ConfigureAwait(false)，回调很可能来自后台线程，
    /// 而 IsLoaded / _progress 这类 UI 成员只能在 UI 线程碰——先判线程再碰 UI，窗口已关就丢弃。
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
            if (_closed || !IsLoaded) return;
            _progress.Value = percent;
            _percent.Text = percent + "%";
        }
        catch (System.Threading.Tasks.TaskCanceledException)
        {
            // 窗口已关闭、调度器已停：进度条不必再更新，不影响更新本身
        }
    }

    private async void OnUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        SetButtons(false);

        var done = new List<string>();
        var failed = new List<string>();

        try
        {
            for (int i = 0; i < _updates.Count; i++)
            {
                var u = _updates[i];
                _status.Text = $"正在下载 {u.Entry.Name}（{i + 1}/{_updates.Count}）…";
                _progress.Value = 0;
                _percent.Text = "0%";

                var result = await PluginStoreService.Instance.InstallAsync(u.Index, u.Entry, u.Source, ReportProgress);

                if (result.Ok) done.Add($"{u.Entry.Name} v{u.Entry.Version}");
                else failed.Add($"{u.Entry.Name}：{result.Message}");
            }
        }
        catch (Exception ex)
        {
            failed.Add("更新过程异常：" + ex.Message);
        }
        finally
        {
            _busy = false;
        }

        var sb = new StringBuilder();
        if (done.Count > 0)
        {
            sb.AppendLine("已下载并校验通过，重启后生效：");
            foreach (string name in done) sb.AppendLine("  · " + name);
        }
        if (failed.Count > 0)
        {
            if (sb.Length > 0) sb.AppendLine();
            sb.AppendLine("未完成：");
            foreach (string line in failed) sb.AppendLine("  · " + line);
        }
        _status.Text = sb.ToString().TrimEnd();
        _percent.Text = "";

        _btnUpdate.Visibility = Visibility.Collapsed;
        _btnSkip.Visibility = Visibility.Collapsed;
        if (done.Count > 0) _btnRestart.Visibility = Visibility.Visible;
        _btnCancel.Content = "关闭";
        SetButtons(true);
    }

    private void SetButtons(bool enabled)
    {
        _btnUpdate.IsEnabled = enabled;
        _btnSkip.IsEnabled = enabled;
        _btnCancel.IsEnabled = enabled;
        _btnRestart.IsEnabled = enabled;
    }
}
