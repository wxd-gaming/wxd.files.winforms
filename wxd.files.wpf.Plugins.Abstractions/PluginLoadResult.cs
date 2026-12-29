namespace wxd.files.wpf.Plugins;

/// <summary>插件加载状态。插件中心据此着色并展示诊断信息。</summary>
public enum PluginLoadState
{
    /// <summary>已成功加载并完成注册。</summary>
    Loaded,

    /// <summary>已被用户禁用，未加载。</summary>
    Disabled,

    /// <summary>清单缺失或解析失败。</summary>
    ManifestInvalid,

    /// <summary>契约 API 版本高于宿主支持的版本，拒绝加载。</summary>
    IncompatibleApi,

    /// <summary>入口程序集或入口类型找不到。</summary>
    EntryNotFound,

    /// <summary>加载或初始化时抛异常。</summary>
    Failed,

    /// <summary>磁盘上存在但本次启动未加载（导入或启用后需重启才生效）。</summary>
    PendingRestart,
}

/// <summary>插件加载结果。宿主保证单个插件失败不影响启动，也不影响其它插件。</summary>
public sealed class PluginLoadResult
{
    /// <summary>插件清单。清单本身解析失败时为 null。</summary>
    public PluginManifest? Manifest { get; init; }

    /// <summary>插件目录绝对路径。</summary>
    public required string Directory { get; init; }

    /// <summary>加载状态。</summary>
    public required PluginLoadState State { get; init; }

    /// <summary>诊断信息。成功时为 null。</summary>
    public string? Diagnostic { get; init; }

    /// <summary>加载失败时的异常。</summary>
    public Exception? Error { get; init; }

    /// <summary>已注册的 UI 贡献条数。</summary>
    public int ContributionCount { get; init; }

    /// <summary>是否加载成功。</summary>
    public bool IsLoaded => State == PluginLoadState.Loaded;

    /// <summary>用于列表展示的名称。清单缺失时回退到目录名。</summary>
    public string DisplayName => Manifest?.Name ?? System.IO.Path.GetFileName(Directory);
}
