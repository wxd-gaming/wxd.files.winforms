using wxd.files.wpf.Plugins;

namespace wxd.files.wpf.Plugin.Tool.Http;

/// <summary>
/// HTTP 工具插件入口（原先是工具箱里的一个页签）。注册两处入口：顶栏「工具」分组按钮与窗格「···」菜单。
/// 已保存的请求存在插件自己的存储目录里；工具箱时代的旧存档首次启动时自动迁过来。
/// </summary>
public sealed class HttpToolPlugin : IPlugin
{
    private const string WindowKey = "tool-http.main";

    private IHostServices? _host;

    public string Id => "tool-http";

    public string Name => "HTTP 工具";

    public string Version => "1.0.1";

    public string Description => "HTTP 请求调试：参数键值表、请求头、响应查看，支持保存请求与并发压测";

    public void Initialize(IPluginRegistry registry, IHostServices host)
    {
        _host = host;
        Host.Bind(host);

        registry.Add(new PluginUiContribution
        {
            Id = "tool-http.open.topbar",
            Slot = UiSlot.TopBarButton,
            Title = "HTTP",
            Group = "工具",
            Tooltip = "HTTP 请求调试与压测",
            Order = 250,
            Launch = _ => Open(),
        });

        registry.Add(new PluginUiContribution
        {
            Id = "tool-http.open.pane",
            Slot = UiSlot.PaneMoreMenu,
            Title = "HTTP 工具",
            Group = "工具",
            Order = 250,
            Launch = _ => Open(),
        });
    }

    public void Shutdown()
    {
        // 存档是同步写的，没有待刷队列；窗口由宿主统一收尾
    }

    private void Open()
    {
        if (_host == null) return;
        _host.Windows.ShowSingleton(WindowKey,
            () => new ToolWindow("HTTP 工具", new HttpToolPanel(), width: 1320, height: 820, minWidth: 1000, minHeight: 620));
    }
}
