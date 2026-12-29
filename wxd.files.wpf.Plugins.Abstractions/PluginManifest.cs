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

    /// <summary>
    /// 是否基础组件（随主程序附带、宿主强依赖）。宿主对基础组件**忽略禁用状态强制加载**，
    /// 商店不提供卸载与禁用——缺了它宿主会少一块必备功能，不能让用户把自己锁在门外。
    /// 仍然可以更新：更新走商店的整包流程，与普通插件一致。
    /// </summary>
    public bool Required { get; set; }

    /// <summary>
    /// 在清单里声明的注入点。**只对零引用插件生效**：入口类型没有实现 <see cref="IPlugin"/> 时，
    /// 宿主按这些声明生成 UI 贡献，并按约定反射调用入口类型的 <c>Run(string id, string? directory, string[] selected)</c>。
    /// 实现了 <see cref="IPlugin"/> 的插件仍走代码注册，此项被忽略——避免同一条入口被注册两次。
    /// </summary>
    public List<PluginManifestContribution> Contributions { get; set; } = new();

    /// <summary>
    /// 在清单里声明的主题需求。**只对零引用插件生效**：宿主按声明把主题信息注入给入口类型
    /// （<c>Initialize</c> 的能力门面里带一个 <c>Theme</c> 成员），声明订阅时在外观变化后
    /// 按约定回调入口类型的 <c>OnThemeChanged(object theme)</c>。
    /// 实现了 <see cref="IPlugin"/> 的插件走 <c>IThemeService</c>，此项被忽略。
    /// </summary>
    public PluginManifestTheme Theme { get; set; } = new();
}

/// <summary>
/// 清单里声明的主题需求。零引用插件拿不到契约类型，所以主题信息只能由宿主按声明注入：
/// 调色板只注入 <see cref="Colors"/> 里点名的键，度量与字体由 <see cref="Metrics"/> 控制，
/// 外观变化后的推送由 <see cref="Subscribe"/> 决定。
/// </summary>
public sealed class PluginManifestTheme
{
    /// <summary>
    /// 需要的调色板颜色键，与 <see cref="ThemePalette"/> 的字段同名（大小写不敏感）。
    /// 留空则不注入调色板；写了不存在的键则整只插件拒绝加载——与注入点名称同一口径。
    /// </summary>
    public List<string> Colors { get; set; } = new();

    /// <summary>
    /// 外观变化（皮肤、明暗、字号档位、壁纸遮罩）后，宿主重建主题对象并回调入口类型的
    /// <c>public void OnThemeChanged(object theme)</c>。声明为 true 时入口类型必须提供该方法。
    /// </summary>
    public bool Subscribe { get; set; }

    /// <summary>是否注入字号、行高、按钮高、圆角与字体。默认 true。</summary>
    public bool Metrics { get; set; } = true;
}

/// <summary>
/// 清单里声明的一条 UI 贡献。字段与 <see cref="PluginUiContribution"/> 对应，
/// 差别是 <see cref="Slot"/> 用字符串写（宿主按枚举名解析），且显示条件只能是「要目录 / 要选中项」这两种声明式判断——
/// 委托形式的 <c>CanShow</c> / <c>Launch</c> 表达不了，需要复杂逻辑时改用实现 <see cref="IPlugin"/> 的强类型插件。
/// </summary>
public sealed class PluginManifestContribution
{
    /// <summary>全局唯一标识，建议用「插件 Id.命令名」形式。</summary>
    public string Id { get; set; } = "";

    /// <summary>注入点名称，与 <see cref="UiSlot"/> 枚举同名（大小写不敏感）。宿主解析失败时拒绝加载整个插件。</summary>
    public string Slot { get; set; } = "";

    /// <summary>显示名称（按钮文字或菜单项文字）。</summary>
    public string Title { get; set; } = "";

    /// <summary>归组名：窗格「···」菜单归入现有子菜单，顶栏按钮按组收成一个下拉。留空则作为独立项。</summary>
    public string? Group { get; set; }

    /// <summary>提示文字。</summary>
    public string? Tooltip { get; set; }

    /// <summary>按钮底色（ARGB 十六进制字符串，如 <c>#7B1FA2</c>），仅顶栏按钮生效。</summary>
    public string? ButtonColor { get; set; }

    /// <summary>宿主内置图标键。插件不带图标资源，留空则不显示图标。</summary>
    public string? IconKey { get; set; }

    /// <summary>同一槽位内的排序权重，越小越靠前。</summary>
    public int Order { get; set; }

    /// <summary>仅在上下文带有效目录时显示（等价于强类型插件的 <c>ctx.HasValidDirectory</c>）。</summary>
    public bool RequireDirectory { get; set; }

    /// <summary>仅在上下文有选中项时显示（等价于强类型插件的 <c>ctx.HasSelection</c>）。</summary>
    public bool RequireSelection { get; set; }
}
