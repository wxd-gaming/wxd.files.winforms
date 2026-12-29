using System.IO;
using System.Windows;

namespace wxd.files.wpf.Plugins;

/// <summary>
/// 插件启动上下文。宿主按 <see cref="UiSlot"/> 组装并传入，插件按需读取。
/// 所有字段都可能为空——插件必须容忍"没有目录""没有选中项"，不能假设一定被注入了参数。
/// </summary>
public sealed class PluginLaunchContext
{
    /// <summary>本次启动来自哪个注入点。插件据此区分行为（例如顶栏启动时自行弹目录选择框）。</summary>
    public UiSlot Slot { get; init; }

    /// <summary>
    /// 当前活动页签的目录路径。仅 <see cref="UiSlot.PaneBottomButton"/> /
    /// <see cref="UiSlot.PaneMoreMenu"/> / <see cref="UiSlot.PaneContextMenu"/> 注入，其余为 null。
    /// </summary>
    public string? CurrentDirectory { get; init; }

    /// <summary>
    /// 选中项的完整路径列表（目录与文件均可能包含）。仅窗格类槽位注入，其余为空集合。
    /// </summary>
    public IReadOnlyList<string> SelectedPaths { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 单个被打开的文件路径。仅 <see cref="UiSlot.FileOpen"/> 注入，其余为 null。
    /// </summary>
    public string? SelectedPath { get; init; }

    /// <summary>宿主窗口，可作为插件窗口的 Owner。主窗收起到托盘时为 null——此时插件不得设置 Owner。</summary>
    public Window? Owner { get; init; }

    /// <summary>
    /// 扩展参数。新增注入语义时宿主先放进这里，插件可提前使用，等契约正式升版后再转正为强类型属性。
    /// 这样"只发插件不更新主程序"在参数扩展上也能成立。
    /// </summary>
    public IReadOnlyDictionary<string, string> Extra { get; init; } = new Dictionary<string, string>();

    /// <summary>读取扩展参数，不存在时返回 null。</summary>
    public string? GetExtra(string key)
        => Extra.TryGetValue(key, out string? value) ? value : null;

    /// <summary>当前目录是否存在且有效。窗格类槽位下 CurrentDirectory 可能指向已删除的目录。</summary>
    public bool HasValidDirectory
        => !string.IsNullOrEmpty(CurrentDirectory) && Directory.Exists(CurrentDirectory);

    /// <summary>是否有选中项。</summary>
    public bool HasSelection => SelectedPaths.Count > 0 || !string.IsNullOrEmpty(SelectedPath);
}
