namespace wxd.files.wpf.Plugins;

/// <summary>
/// 一条 UI 贡献声明。插件通过 <see cref="IPluginRegistry.Add"/> 注册，宿主按 <see cref="Slot"/> 分发到对应容器。
/// 插件本身无状态——窗格类槽位的每窗格实例由宿主创建，各自持有自己的上下文。
/// </summary>
public sealed class PluginUiContribution
{
    /// <summary>全局唯一标识，建议用「插件 Id.命令名」形式，例如 <c>loganysis.open</c>。</summary>
    public required string Id { get; init; }

    /// <summary>注入点。</summary>
    public required UiSlot Slot { get; init; }

    /// <summary>显示名称（按钮文字或菜单项文字）。</summary>
    public required string Title { get; init; }

    /// <summary>
    /// 归组名。用于 <see cref="UiSlot.PaneMoreMenu"/> 归入现有子菜单（如"工具"），
    /// 也用于顶栏按钮的分组下拉。留空则作为独立项。
    /// </summary>
    public string? Group { get; init; }

    /// <summary>提示文字。顶栏按钮与菜单项都会显示。</summary>
    public string? Tooltip { get; init; }

    /// <summary>
    /// 按钮底色，ARGB 十六进制字符串（如 <c>#7B1FA2</c>），沿用宿主自定义命令的配色约定。
    /// 仅顶栏按钮生效；留空则用主题强调色。
    /// </summary>
    public string? ButtonColor { get; init; }

    /// <summary>
    /// 宿主内置图标键。插件不带图标资源——图标由宿主的资源体系提供，避免插件携带位图。
    /// 留空则不显示图标。
    /// </summary>
    public string? IconKey { get; init; }

    /// <summary>同一槽位内的排序权重，越小越靠前。</summary>
    public int Order { get; init; }

    /// <summary>
    /// 是否显示/启用该项。宿主在菜单展开前调用，返回 false 则该项不出现（或置灰）。
    /// 承接宿主现有的按上下文启用规则，例如"仅当目录是 SVN 工作副本时才显示 SVN 更新"。
    /// 抛异常时宿主按"不显示"处理，不影响其它插件。
    /// </summary>
    public Func<PluginLaunchContext, bool>? CanShow { get; init; }

    /// <summary>点击时执行。异常由宿主捕获并提示，不会拖垮宿主。</summary>
    public required Action<PluginLaunchContext> Launch { get; init; }
}
