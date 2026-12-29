using System;
using System.Windows;
using wxd.files.winforms;

namespace wxd.files.wpf.Plugins;

/// <summary>契约 IToastService 的宿主实现：转发到 internal 的 Toast。</summary>
internal sealed class PluginToastService : IToastService
{
    public static readonly PluginToastService Instance = new();

    private PluginToastService() { }

    public void Show(string message, PluginToastKind kind = PluginToastKind.Warning, int durationMs = 2000)
        => Toast.ShowToast(message, kind switch
        {
            PluginToastKind.Info => ToastKind.Info,
            PluginToastKind.Error => ToastKind.Error,
            _ => ToastKind.Warning,
        }, durationMs);

    public string Shorten(string? text, int max = 160) => Toast.Shorten(text, max);
}

/// <summary>契约 IHostSettings 的宿主实现：只暴露插件需要与宿主保持一致的那几项。</summary>
internal sealed class PluginHostSettings : IHostSettings
{
    public static readonly PluginHostSettings Instance = new();

    private PluginHostSettings() { }

    public bool ShowHiddenFiles => CsvSettings.ShowHiddenFiles;
}

/// <summary>
/// 契约 IAlertService 的宿主实现：转发到 internal 的 Alert。
/// owner 传 null 时由 Alert 自行处理（主窗隐藏时不设 Owner）。
/// </summary>
internal sealed class PluginAlertService : IAlertService
{
    public static readonly PluginAlertService Instance = new();

    private PluginAlertService() { }

    public void Show(string message, string title = "提示", Window? owner = null)
        => Alert.Show(owner, message, title);

    public void ShowError(string message, string title = "错误", Exception? exception = null, Window? owner = null)
        => Alert.ShowError(owner, message, title, exception);

    // Alert.ShowConfirm 走 YesNo 按钮组：确定 = Yes(6)、取消 = No(7)，不是 OK(1)。
    // 之前按 OK 比较，弹窗点「确定」也返回 false，插件里的保存/删除/提交确认全部被当成取消。
    public bool Confirm(string message, string title = "确认", Window? owner = null)
        => Alert.ShowConfirm(owner, message, title) == MessageBoxResult.Yes;
}
