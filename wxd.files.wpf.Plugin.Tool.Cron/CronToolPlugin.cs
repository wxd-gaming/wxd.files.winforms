using wxd.files.wpf.Plugins;

namespace wxd.files.wpf.Plugin.Tool.Cron;

/// <summary>
/// Cron 工具插件入口（原先是工具箱里的一个页签）。注册两处入口：顶栏「工具」分组按钮与窗格「···」菜单。
/// </summary>
public sealed class CronToolPlugin : IPlugin
{
    private const string WindowKey = "tool-cron.main";

    private IHostServices? _host;

    public string Id => "tool-cron";

    public string Name => "Cron 工具";

    public string Version => "1.0.0";

    public string Description => "Cron 表达式解析与可视化生成，支持标准 / Quartz / Spring 三套规范";

    public void Initialize(IPluginRegistry registry, IHostServices host)
    {
        _host = host;
        Host.Bind(host);

        registry.Add(new PluginUiContribution
        {
            Id = "tool-cron.open.topbar",
            Slot = UiSlot.TopBarButton,
            Title = "Cron",
            Group = "工具",
            Tooltip = "Cron 表达式解析与生成",
            Order = 260,
            Launch = _ => Open(),
        });

        registry.Add(new PluginUiContribution
        {
            Id = "tool-cron.open.pane",
            Slot = UiSlot.PaneMoreMenu,
            Title = "Cron 工具",
            Group = "工具",
            Order = 260,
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
            () => new ToolWindow("Cron 工具", new CronToolPanel(), width: 1200, height: 800, minWidth: 900, minHeight: 600));
    }
}
