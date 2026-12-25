namespace wxd.files.wpf.Plugins;

/// <summary>
/// 契约 API 版本。宿主与插件都编译在同一份契约上，版本号只增不改：
/// 新增能力时递增版本号并保留旧成员，旧插件继续工作；删除或改签名视为破坏性变更，必须换主版本号。
/// 宿主加载插件时比对 <see cref="PluginManifest.ApiVersion"/>，不兼容则拒绝加载并给出诊断，不影响启动。
/// </summary>
public static class PluginApi
{
    /// <summary>当前契约版本。v1：六个 UiSlot、PluginLaunchContext、IHostServices 全部子服务。</summary>
    public const int Version = 1;
}
