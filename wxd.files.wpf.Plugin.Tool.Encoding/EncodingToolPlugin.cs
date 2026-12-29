using wxd.files.wpf.Plugins;

namespace wxd.files.wpf.Plugin.Tool.Encoding;

/// <summary>
/// 编码工具插件入口（原先是工具箱里的一个页签）。注册两处入口：顶栏「工具」分组按钮与窗格「···」菜单。
/// </summary>
public sealed class EncodingToolPlugin : IPlugin
{
    private const string WindowKey = "tool-encoding.main";

    private IHostServices? _host;

    public string Id => "tool-encoding";

    public string Name => "编码工具";

    public string Version => "1.0.0";

    public string Description => "Unicode/UTF-8 Hex/Base64/URL/HTML 编解码，MD5 与 SHA256 哈希";

    public void Initialize(IPluginRegistry registry, IHostServices host)
    {
        _host = host;
        Host.Bind(host);

        registry.Add(new PluginUiContribution
        {
            Id = "tool-encoding.open.topbar",
            Slot = UiSlot.TopBarButton,
            Title = "编码",
            Group = "工具",
            Tooltip = "编解码与哈希",
            Order = 240,
            Launch = _ => Open(),
        });

        registry.Add(new PluginUiContribution
        {
            Id = "tool-encoding.open.pane",
            Slot = UiSlot.PaneMoreMenu,
            Title = "编码工具",
            Group = "工具",
            Order = 240,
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
            () => new ToolWindow("编码工具", new EncodingToolPanel(), width: 1000, height: 700, minWidth: 700, minHeight: 480));
    }
}
