using System;
using System.IO;
using System.Windows;
using wxd.files.wpf.Plugins;

namespace wxd.files.wpf.Plugin.Reader;

/// <summary>
/// 表格阅读器插件入口（原先是主程序顶栏的「阅读器」按钮与托盘菜单项）。
///
/// 阅读器是<strong>独立顶层窗口</strong>，刻意不设 Owner：设了 Owner 会让它作为从属窗始终压在文件夹主窗之上，
/// 既点不到主界面，也不方便同时打开多个文件夹的阅读器做内容对比。所以这里不走宿主的单例窗口服务，
/// 每次启动都新建窗口，改用 <see cref="IWindowService.TrackForExit"/> 登记——主窗真正退出时由宿主一并收掉
/// （托盘隐藏主窗时不触发），否则残留的顶层窗口会挂住进程。
///
/// 四个注入点：
///   顶栏按钮 / 托盘菜单 —— 无参数注入，弹目录选择框（初始目录取设置里记的上次目录）；
///   窗格「···」更多菜单 —— 注入当前目录，直接打开，不再弹框；
///   窗格列表右键菜单   —— 注入选中项：选中目录就打开该目录，选中文件就打开其所在目录并定位到该文件。
///
/// 数据位置不变：表格配置（冻结行、表头行、列显隐、列关联、备注、最近目录）由 <c>CsvSettings</c> 读写
/// <c>AppContext.BaseDirectory/.wxd-work</c> 下的 config.json，与宿主共用同一份文件——插件与宿主同进程，
/// 迁移后路径天然一致，升级或重装插件不会丢配置。
/// </summary>
public sealed class ReaderPlugin : IPlugin
{
    private IHostServices? _host;

    public string Id => "reader";

    public string Name => "阅读器";

    public string Version => "1.0.0";

    public string Description =>
        "CSV/Excel 表格阅读器：目录树、多页签表格、冻结行列、筛选与内容搜索、列关联、单元格编辑、版本对比与冲突解决";

    public void Initialize(IPluginRegistry registry, IHostServices host)
    {
        _host = host;
        // 迁过来的窗口代码通过 Kit/Host.cs 的 Host 静态持有者取宿主能力（主题、提示、对话框、存储）
        Host.Bind(host);

        registry.Add(new PluginUiContribution
        {
            Id = "reader.open.topbar",
            Slot = UiSlot.TopBarButton,
            Title = "阅读器",
            // Group 留空 = 顶栏独立按钮，不并进「工具 ▾」下拉
            Tooltip = "打开 CSV/Excel 阅读器（选择目录）",
            Order = 200,
            Launch = ctx => OpenWithPicker(ctx.Owner),
        });

        registry.Add(new PluginUiContribution
        {
            Id = "reader.open.tray",
            Slot = UiSlot.TrayMenu,
            Title = "打开阅读器",
            Order = 200,
            Launch = _ => OpenWithPicker(null),
        });

        registry.Add(new PluginUiContribution
        {
            Id = "reader.open.pane",
            Slot = UiSlot.PaneMoreMenu,
            Title = "用阅读器打开当前目录",
            Tooltip = "在表格阅读器里打开当前窗格所在目录",
            Order = 200,
            CanShow = ctx => ctx.HasValidDirectory,
            Launch = ctx => Open(ctx.CurrentDirectory, null, ctx.Owner),
        });

        // 窗格底栏的「阅读器」按钮（原先是宿主 FilePane 里写死的那个）：
        // 选中的是表格文件就定位到该文件，否则打开当前目录——口径与迁出前完全一致。
        registry.Add(new PluginUiContribution
        {
            Id = "reader.open.pane.bottom",
            Slot = UiSlot.PaneBottomButton,
            Title = "阅读器",
            Tooltip = "用 CSV/Excel 阅读器打开当前目录（选中表格文件时定位到该文件）",
            Order = 200,
            Launch = ctx => OpenFromPane(ctx),
        });

        registry.Add(new PluginUiContribution
        {
            Id = "reader.open.selection",
            Slot = UiSlot.PaneContextMenu,
            Title = "用阅读器打开",
            Tooltip = "在表格阅读器里打开选中的目录或文件",
            Order = 200,
            CanShow = ctx => ctx.HasSelection,
            Launch = ctx => OpenSelection(ctx),
        });
    }

    public void Shutdown()
    {
        // 阅读器窗口由宿主随主窗退出统一关闭；插件自身没有需要落盘的状态
    }

    /// <summary>顶栏 / 托盘入口：弹目录选择框，初始目录取设置里记的上次目录。</summary>
    private void OpenWithPicker(Window? owner)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择包含CSV/Excel文件的目录",
            Multiselect = false,
        };
        string lastDir = CsvSettings.CsvReaderLastDirectory;
        if (!string.IsNullOrEmpty(lastDir) && Directory.Exists(lastDir)) dlg.InitialDirectory = lastDir;
        if (dlg.ShowDialog(owner) != true) return;
        string dir = dlg.FolderName;
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        Open(dir, null, owner);
    }

    /// <summary>右键菜单入口：选中目录直接打开；选中文件则打开其所在目录并定位到该文件。</summary>
    private void OpenSelection(PluginLaunchContext ctx)
    {
        string? target = ctx.SelectedPaths.Count > 0 ? ctx.SelectedPaths[0] : ctx.SelectedPath;
        if (string.IsNullOrEmpty(target)) return;

        if (Directory.Exists(target))
        {
            Open(target, null, ctx.Owner);
            return;
        }
        if (File.Exists(target))
        {
            string? dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir)) Open(dir, target, ctx.Owner);
            return;
        }
        Report("打开阅读器失败：路径不存在 " + target);
    }

    /// <summary>
    /// 窗格底栏按钮：选中项里有表格文件就定位到它，否则打开当前目录。
    /// 口径对齐迁出前宿主 FilePane 的内置按钮。
    /// </summary>
    private void OpenFromPane(PluginLaunchContext ctx)
    {
        foreach (string path in ctx.SelectedPaths)
        {
            if (!File.Exists(path) || !IsTableFile(path)) continue;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) { Open(dir, path, ctx.Owner); return; }
        }
        Open(ctx.CurrentDirectory, null, ctx.Owner);
    }

    private static bool IsTableFile(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".csv" or ".xlsx" or ".xls" or ".xlsm";
    }

    private void Open(string? directory, string? file, Window? owner)
    {
        if (_host == null) return;
        try
        {
            // owner 仅作异常提示的归属窗口；阅读器本身是独立顶层窗口，不建立从属关系
            ReaderWindow win = ReaderWindow.Show(owner, directory, file);
            _host.Windows.TrackForExit(win);
        }
        catch (Exception ex)
        {
            Report("打开阅读器失败：" + ex.Message, ex);
        }
    }

    private void Report(string message, Exception? ex = null)
    {
        if (_host == null) return;
        if (ex == null) _host.Log.Warn(message);
        else _host.Log.Error(message, ex);
        _host.Toast.Show(message, PluginToastKind.Error, 5000);
    }
}
