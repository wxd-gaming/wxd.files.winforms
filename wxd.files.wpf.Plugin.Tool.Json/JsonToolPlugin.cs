using wxd.files.wpf.Plugins;

namespace wxd.files.wpf.Plugin.Tool.Json;

/// <summary>
/// JSON 工具插件入口（原先是工具箱里的一个页签）。注册两处入口：顶栏「工具」分组按钮与窗格「···」菜单。
/// 面板带文件读写与未保存标记：窗口标题跟随面板标题，关闭前询问是否丢弃修改。
/// </summary>
public sealed class JsonToolPlugin : IPlugin
{
    private const string WindowKey = "tool-json.main";

    private IHostServices? _host;

    public string Id => "tool-json";

    public string Name => "JSON 工具";

    public string Version => "1.0.0";

    public string Description => "JSON 格式化、压缩、key 排序、树形预览与搜索，可打开与保存文件";

    public void Initialize(IPluginRegistry registry, IHostServices host)
    {
        _host = host;
        Host.Bind(host);

        registry.Add(new PluginUiContribution
        {
            Id = "tool-json.open.topbar",
            Slot = UiSlot.TopBarButton,
            Title = "JSON",
            Group = "工具",
            Tooltip = "JSON 格式化、压缩、key 排序与树形预览",
            Order = 210,
            Launch = _ => Open(),
        });

        registry.Add(new PluginUiContribution
        {
            Id = "tool-json.open.pane",
            Slot = UiSlot.PaneMoreMenu,
            Title = "JSON 工具",
            Group = "工具",
            Order = 210,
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
        _host.Windows.ShowSingleton(WindowKey, () =>
        {
            var panel = new JsonToolPanel();
            var window = new ToolWindow("JSON 工具", panel,
                width: 1320, height: 820, minWidth: 900, minHeight: 560,
                confirmClose: panel.ConfirmClose);
            panel.CaptionChanged += (_, _) => window.SetTitle(panel.TabCaption);
            return window;
        });
    }
}
