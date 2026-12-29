namespace wxd.files.wpf.Plugins;

/// <summary>
/// 插件入口。宿主从 <c>plugin.json</c> 清单读到 <see cref="PluginManifest.EntryType"/> 后反射实例化。
/// 一个插件程序集只暴露一个实现类。
/// </summary>
public interface IPlugin
{
    /// <summary>插件唯一标识，须与清单中的 <see cref="PluginManifest.Id"/> 一致，用作存储目录名。</summary>
    string Id { get; }

    /// <summary>显示名称，用于插件中心。</summary>
    string Name { get; }

    /// <summary>插件自身版本，与契约版本无关。</summary>
    string Version { get; }

    /// <summary>一句话说明，用于插件中心列表。</summary>
    string Description { get; }

    /// <summary>
    /// 注册 UI 贡献并取用宿主服务。此处只做声明式注册，不要在这里创建窗口或做重活——
    /// 宿主启动时同步调用，阻塞会拖慢首屏。
    /// </summary>
    void Initialize(IPluginRegistry registry, IHostServices host);

    /// <summary>
    /// 主窗退出时调用，用于落盘与释放。宿主保证在窗口全部关闭后调用一次。
    /// 插件应在此处把防抖中的写盘操作同步刷完。
    /// </summary>
    void Shutdown();
}

/// <summary>插件注册表。插件在 <see cref="IPlugin.Initialize"/> 中调用 <see cref="Add"/> 声明贡献。</summary>
public interface IPluginRegistry
{
    /// <summary>
    /// 注册一条 UI 贡献。同一 <see cref="PluginUiContribution.Id"/> 重复注册时后者覆盖前者。
    /// </summary>
    void Add(PluginUiContribution contribution);
}
