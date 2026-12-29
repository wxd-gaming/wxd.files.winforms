namespace wxd.files.wpf.Plugins;

/// <summary>
/// 插件 UI 注入点。插件在 <see cref="IPlugin.Initialize"/> 里声明自己接受哪些槽位，
/// 由宿主决定该槽位注入什么上下文——插件不判断自己从哪儿被调起，因此新增槽位时插件零改动。
/// </summary>
public enum UiSlot
{
    /// <summary>主窗顶部导航栏按钮。全局单例，无参数注入（插件自行弹选择框）。</summary>
    TopBarButton,

    /// <summary>
    /// 单文件窗格底栏独立按钮。每窗格一份实例（最多 10 份），注入 CurrentDirectory 与 SelectedPaths。
    /// </summary>
    PaneBottomButton,

    /// <summary>
    /// 单文件窗格右下角「···」更多菜单项。每窗格一份实例，注入 CurrentDirectory 与 SelectedPaths；
    /// 可用 <see cref="PluginUiContribution.Group"/> 归入现有子菜单（如"工具"）。
    /// </summary>
    PaneMoreMenu,

    /// <summary>单文件窗格列表右键菜单项。每窗格一份实例，注入 CurrentDirectory 与 SelectedPaths。</summary>
    PaneContextMenu,

    /// <summary>托盘图标右键菜单项。全局单例，无参数注入；主窗可能已隐藏，不传 Owner。</summary>
    TrayMenu,

    /// <summary>文件双击 / 打开方式。全局单例，注入 SelectedPath（单个被打开的文件）。</summary>
    FileOpen,
}

/// <summary>注入点作用域，决定宿主创建几份实例。</summary>
public enum UiSlotScope
{
    /// <summary>全局单例，整进程一份。</summary>
    Global,

    /// <summary>每窗格一份实例，各实例持有自己的上下文。</summary>
    PerPane,
}

/// <summary>槽位作用域查询。宿主与插件共用同一份口径，避免两边各写一套 if。</summary>
public static class UiSlotInfo
{
    /// <summary>返回该槽位的作用域。</summary>
    public static UiSlotScope ScopeOf(UiSlot slot) => slot switch
    {
        UiSlot.PaneBottomButton => UiSlotScope.PerPane,
        UiSlot.PaneMoreMenu => UiSlotScope.PerPane,
        UiSlot.PaneContextMenu => UiSlotScope.PerPane,
        _ => UiSlotScope.Global,
    };

    /// <summary>该槽位是否注入 CurrentDirectory（活动页签目录）。</summary>
    public static bool InjectsDirectory(UiSlot slot)
        => slot is UiSlot.PaneBottomButton or UiSlot.PaneMoreMenu or UiSlot.PaneContextMenu;

    /// <summary>该槽位是否注入选中项路径列表。</summary>
    public static bool InjectsSelection(UiSlot slot)
        => slot is UiSlot.PaneBottomButton or UiSlot.PaneMoreMenu or UiSlot.PaneContextMenu or UiSlot.FileOpen;
}
