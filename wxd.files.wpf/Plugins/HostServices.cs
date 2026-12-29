namespace wxd.files.wpf.Plugins;

/// <summary>
/// 契约 IHostServices 的宿主实现。七个服务里只有 Storage 与 Log 是每插件一份，
/// 其余都是进程级单例——插件拿到的宿主能力完全一致，差别只在各自的数据目录与日志前缀。
/// </summary>
internal sealed class HostServices : IHostServices
{
    private HostServices(string pluginId)
    {
        Storage = new PluginStorage(pluginId);
        Log = PluginLog.For(pluginId);
    }

    public IThemeService Theme => PluginThemeService.Instance;

    public IUiFactory Ui => PluginUiFactory.Instance;

    public IToastService Toast => PluginToastService.Instance;

    public IAlertService Alert => PluginAlertService.Instance;

    public IWindowService Windows => PluginWindowService.Instance;

    public IPluginStorage Storage { get; }

    public IHostSettings Settings => PluginHostSettings.Instance;

    public IPluginLog Log { get; }

    /// <summary>为指定插件创建一份宿主服务。</summary>
    internal static HostServices For(string pluginId) => new(pluginId);
}
