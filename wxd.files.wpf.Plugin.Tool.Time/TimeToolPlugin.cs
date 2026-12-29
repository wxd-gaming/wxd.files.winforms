using wxd.files.wpf.Plugins;

namespace wxd.files.wpf.Plugin.Tool.Time;

/// <summary>
/// 时间戳工具插件入口（原先是工具箱里的一个页签）。注册两处入口：顶栏「工具」分组按钮与窗格「···」菜单。
/// </summary>
public sealed class TimeToolPlugin : IPlugin
{
    private const string WindowKey = "tool-time.main";

    private IHostServices? _host;

    public string Id => "tool-time";

    public string Name => "时间戳工具";

    public string Version => "1.0.0";

    public string Description => "秒/毫秒/纳秒时间戳换算，日期时间与时间戳互转";

    public void Initialize(IPluginRegistry registry, IHostServices host)
    {
        _host = host;
        Host.Bind(host);

        registry.Add(new PluginUiContribution
        {
            Id = "tool-time.open.topbar",
            Slot = UiSlot.TopBarButton,
            Title = "时间戳",
            Group = "工具",
            Tooltip = "时间戳与日期时间互转",
            Order = 230,
            Launch = _ => Open(),
        });

        registry.Add(new PluginUiContribution
        {
            Id = "tool-time.open.pane",
            Slot = UiSlot.PaneMoreMenu,
            Title = "时间戳工具",
            Group = "工具",
            Order = 230,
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
            () => new ToolWindow("时间戳工具", new TimeToolPanel(), width: 900, height: 640, minWidth: 640, minHeight: 460));
    }
}
