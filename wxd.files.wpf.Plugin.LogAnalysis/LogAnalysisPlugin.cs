using System;
using System.IO;
using System.Text.Json.Serialization;
using wxd.files.wpf.Plugins;

namespace wxd.files.wpf.Plugin.LogAnalysis;

/// <summary>
/// 日志分析插件入口。注册三处入口：窗格「···」菜单（注入当前目录）、
/// 顶栏按钮与托盘菜单（无注入，自行弹目录选择框）。
/// </summary>
public sealed class LogAnalysisPlugin : IPlugin
{
    private const string MainWindowKey = "loganysis.main";
    private const string StateFile = "state.json";

    private IHostServices? _host;

    public string Id => "log-analysis";

    public string Name => "日志分析";

    public string Version => "1.0.1";

    public string Description => "递归扫描文本文件并分页阅读，支持多关键字搜索与命中定位";

    private sealed class State
    {
        [JsonPropertyName("lastDirectory")]
        public string LastDirectory { get; set; } = "";
    }

    public void Initialize(IPluginRegistry registry, IHostServices host)
    {
        _host = host;
        Host.Bind(host);

        // 窗格菜单：注入当前目录，直接打开，不必再让用户选一次
        registry.Add(new PluginUiContribution
        {
            Id = "loganysis.open.pane",
            Slot = UiSlot.PaneMoreMenu,
            Title = "日志分析",
            Group = "工具",
            Order = 100,
            CanShow = ctx => ctx.HasValidDirectory,
            Launch = ctx => OpenViewer(ctx.CurrentDirectory),
        });

        // 顶栏按钮：无参数注入，弹目录选择框（与迁移前主窗按钮行为一致）
        registry.Add(new PluginUiContribution
        {
            Id = "loganysis.open.topbar",
            Slot = UiSlot.TopBarButton,
            Title = "日志分析",
            Order = 100,
            Launch = _ => OpenWithPicker(),
        });

        // 托盘菜单：同样无注入；宿主在主窗隐藏时不会给 Owner
        registry.Add(new PluginUiContribution
        {
            Id = "loganysis.open.tray",
            Slot = UiSlot.TrayMenu,
            Title = "日志分析",
            Order = 100,
            Launch = _ => OpenWithPicker(),
        });
    }

    public void Shutdown()
    {
        // 存储是同步写的，没有待刷队列；窗口由宿主统一收尾
    }

    private void OpenViewer(string? directory)
    {
        if (_host == null) return;
        _host.Windows.ShowSingleton(MainWindowKey, () => new LargeFileViewer(directory));
    }

    private void OpenWithPicker()
    {
        if (_host == null) return;

        var state = _host.Storage.Load<State>(StateFile) ?? new State();
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择包含文本文件的目录",
            Multiselect = false,
        };
        if (!string.IsNullOrEmpty(state.LastDirectory) && Directory.Exists(state.LastDirectory))
            dialog.InitialDirectory = state.LastDirectory;

        var owner = _host.Windows.GetOwner();
        bool? ok = owner == null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        if (ok != true) return;

        string dir = dialog.FolderName;
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

        state.LastDirectory = dir;
        _host.Storage.Save(StateFile, state);
        OpenViewer(dir);
    }
}
