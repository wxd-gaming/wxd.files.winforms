using wxd.files.wpf.Plugins;

namespace wxd.files.wpf.Plugin.Tool.Yaml;

/// <summary>
/// YAML 工具插件入口（原先是工具箱里的一个页签）。注册两处入口：顶栏「工具」分组按钮与窗格「···」菜单。
/// 窗口由 <see cref="ToolWindow"/> 承载，宿主按 key 复用单例。
/// </summary>
public sealed class YamlToolPlugin : IPlugin
{
    private const string WindowKey = "tool-yaml.main";

    private IHostServices? _host;

    public string Id => "tool-yaml";

    public string Name => "YAML 工具";

    public string Version => "1.0.0";

    public string Description => "YAML ↔ JSON 互转与 YAML 语法校验";

    public void Initialize(IPluginRegistry registry, IHostServices host)
    {
        _host = host;
        Host.Bind(host);

        registry.Add(new PluginUiContribution
        {
            Id = "tool-yaml.open.topbar",
            Slot = UiSlot.TopBarButton,
            Title = "YAML",
            Group = "工具",
            Tooltip = "YAML ↔ JSON 互转与语法校验",
            Order = 220,
            Launch = _ => Open(),
        });

        registry.Add(new PluginUiContribution
        {
            Id = "tool-yaml.open.pane",
            Slot = UiSlot.PaneMoreMenu,
            Title = "YAML 工具",
            Group = "工具",
            Order = 220,
            Launch = _ => Open(),
        });
    }

    public void Shutdown()
    {
        // 无落盘状态；窗口由宿主统一收尾
    }

    private void Open()
    {
        if (_host == null) return;
        _host.Windows.ShowSingleton(WindowKey,
            () => new ToolWindow("YAML 工具", new YamlToolPanel(), width: 980, height: 700, minWidth: 640, minHeight: 460));
    }
}
