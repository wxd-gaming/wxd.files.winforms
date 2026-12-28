using wxd.files.wpf.Plugins;

namespace wxd.files.wpf.Plugin.TextCompare;

/// <summary>
/// 文本比对插件入口。注册两处入口：主窗顶栏按钮与托盘右键菜单（与迁出前的两个入口一一对应）。
/// 顶栏与托盘都是全局槽位，不注入目录与选中项——插件自己弹窗口，路径由用户在窗口里选或拖进来。
/// </summary>
public sealed class TextComparePlugin : IPlugin
{
    private const string WindowKey = "text-compare.main";

    private IHostServices? _host;

    public string Id => "text-compare";

    public string Name => "文本比对";

    public string Version => "1.0.0";

    public string Description => "左右两个文件按行比对：文本走 Myers 行级差分，csv/xlsx/xls 走逐单元格比对";

    public void Initialize(IPluginRegistry registry, IHostServices host)
    {
        _host = host;
        Host.Bind(host);

        registry.Add(new PluginUiContribution
        {
            Id = "text-compare.open.topbar",
            Slot = UiSlot.TopBarButton,
            Title = "文本比对",
            Tooltip = "左右两个文件按行比对；csv/xlsx/xls 逐单元格比对",
            Order = 200,
            Launch = _ => Open(),
        });

        registry.Add(new PluginUiContribution
        {
            Id = "text-compare.open.tray",
            Slot = UiSlot.TrayMenu,
            Title = "文本比对",
            Order = 200,
            Launch = _ => Open(),
        });
    }

    public void Shutdown()
    {
        // 窗口由宿主统一收尾（ShowSingleton 登记的单例随主窗退出关闭）；无落盘状态
    }

    private void Open()
    {
        if (_host == null) return;
        _host.Windows.ShowSingleton(WindowKey, () => new TextCompareWindow(_host));
    }
}
