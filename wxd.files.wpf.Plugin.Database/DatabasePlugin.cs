using wxd.files.wpf.Plugins;

namespace wxd.files.wpf.Plugin.Database;

/// <summary>
/// 数据库插件入口（原先是主程序顶栏的「数据库」按钮）。注册顶栏独立按钮与托盘菜单。
///
/// 窗口走宿主的单例窗口服务：已打开时置前（必要时从最小化恢复），主窗真正退出时一并收掉。
///
/// 数据位置不变：连接档案（DPAPI 密文）、驱动目录与驱动包、备份记录、执行历史、筛选与保存的查询
/// 都由各 Store 用 <c>AppContext.BaseDirectory</c> 拼出，落在 <c>.wxd-work</c> 下。
/// 插件与宿主同进程，迁移后路径天然一致——升级、重装插件都不丢数据。
/// </summary>
public sealed class DatabasePlugin : IPlugin
{
    private const string WindowKey = "database.main";

    private IHostServices? _host;

    public string Id => "database";

    public string Name => "数据库";

    public string Version => "1.0.0";

    public string Description =>
        "数据库客户端：连接管理、对象树、表数据与结构、SQL 编辑器、查询构建器、导入导出与备份、用户权限与运维";

    public void Initialize(IPluginRegistry registry, IHostServices host)
    {
        _host = host;
        Host.Bind(host);

        registry.Add(new PluginUiContribution
        {
            Id = "database.open.topbar",
            Slot = UiSlot.TopBarButton,
            Title = "数据库",
            // Group 留空 = 顶栏独立按钮，不并进「工具 ▾」下拉
            Tooltip = "打开数据库窗口（连接、对象树、SQL、导入导出与备份）",
            Order = 230,
            Launch = _ => Open(),
        });

        registry.Add(new PluginUiContribution
        {
            Id = "database.open.tray",
            Slot = UiSlot.TrayMenu,
            Title = "数据库",
            Order = 230,
            Launch = _ => Open(),
        });
    }

    public void Shutdown()
    {
        // 连接与会话由窗口关闭流程收尾；插件自身没有需要落盘的状态
    }

    private void Open()
    {
        if (_host == null) return;
        _host.Windows.ShowSingleton(WindowKey, () => new DbWindow());
    }
}
