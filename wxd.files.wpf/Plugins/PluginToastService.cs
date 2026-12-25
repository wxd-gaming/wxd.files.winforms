using System;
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
