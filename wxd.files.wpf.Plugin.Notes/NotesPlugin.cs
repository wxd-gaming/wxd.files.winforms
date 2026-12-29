using wxd.files.wpf.Plugins;

namespace wxd.files.wpf.Plugin.Notes;

/// <summary>
/// 笔记插件入口（原先是主程序顶栏的「笔记」按钮）。注册两处入口：顶栏独立按钮与托盘菜单。
///
/// 窗口走宿主的单例窗口服务：已打开时置前（必要时从最小化恢复），主窗真正退出时一并收掉，
/// 不会像原先那样靠主窗字段记账——残留顶层窗口挂住进程的问题由契约统一兜住。
///
/// 数据仍在程序目录的 notes.json，不随插件迁移：升级、重装插件都不丢笔记。
/// </summary>
public sealed class NotesPlugin : IPlugin
{
    private const string WindowKey = "notes.main";

    private IHostServices? _host;

    public string Id => "notes";

    public string Name => "笔记";

    public string Version => "1.0.0";

    public string Description => "富文本笔记：标题 + RTF 正文，支持粘贴截图、搜索与自动保存";

    public void Initialize(IPluginRegistry registry, IHostServices host)
    {
        _host = host;
        Host.Bind(host);

        registry.Add(new PluginUiContribution
        {
            Id = "notes.open.topbar",
            Slot = UiSlot.TopBarButton,
            Title = "笔记",
            // Group 留空 = 顶栏独立按钮，不并进「工具 ▾」下拉
            Tooltip = "打开笔记窗口（富文本、粘贴截图、搜索、自动保存）",
            Order = 220,
            Launch = _ => Open(),
        });

        registry.Add(new PluginUiContribution
        {
            Id = "notes.open.tray",
            Slot = UiSlot.TrayMenu,
            Title = "笔记",
            Order = 220,
            Launch = _ => Open(),
        });
    }

    public void Shutdown()
    {
        // 笔记落盘由窗口关闭前的 FlushSave 负责，插件自身没有需要收尾的状态
    }

    private void Open()
    {
        if (_host == null) return;
        _host.Windows.ShowSingleton(WindowKey, () => new NoteWindow());
    }
}
