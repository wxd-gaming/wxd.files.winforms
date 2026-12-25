namespace wxd.files.wpf.Plugins;

/// <summary>
/// 插件清单，对应插件目录下的 <c>plugin.json</c>。宿主据此加载插件，插件中心据此展示。
/// </summary>
public sealed class PluginManifest
{
    /// <summary>插件唯一标识，用作存储目录名与日志前缀。建议用小写字母与连字符。</summary>
    public string Id { get; set; } = "";

    /// <summary>显示名称。</summary>
    public string Name { get; set; } = "";

    /// <summary>插件版本。</summary>
    public string Version { get; set; } = "1.0.0";

    /// <summary>一句话说明。</summary>
    public string Description { get; set; } = "";

    /// <summary>作者。</summary>
    public string Author { get; set; } = "";

    /// <summary>入口程序集文件名（相对插件目录），例如 <c>wxd.files.wpf.Plugin.LogAnalysis.dll</c>。</summary>
    public string EntryAssembly { get; set; } = "";

    /// <summary>入口类型的全名，须实现 <see cref="IPlugin"/>。</summary>
    public string EntryType { get; set; } = "";

    /// <summary>
    /// 插件编译时依据的契约 API 版本。宿主加载前比对 <see cref="PluginApi.Version"/>：
    /// 高于宿主支持的版本则拒绝加载（插件用了宿主不认识的新契约）。
    /// </summary>
    public int ApiVersion { get; set; } = PluginApi.Version;

    /// <summary>是否默认启用。宿主另存启用状态，用户在插件中心的改动优先于此项。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>是否为随主程序分发的默认插件（仅用于插件中心的来源标记，不影响加载行为）。</summary>
    public bool BuiltIn { get; set; }
}
