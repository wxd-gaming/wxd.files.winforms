using System;
using System.Collections.Generic;
using System.Linq;

namespace wxd.files.wpf.Plugins;

/// <summary>
/// 顺序设置窗口里的一条记录：一条 UI 贡献 + 它属于哪个插件。
/// 顺序按插件记（见 <see cref="PluginOrderStore"/>），所以条目必须带 PluginId。
/// </summary>
internal sealed class PluginOrderItem
{
    public string ContributionId { get; init; } = "";
    public string PluginId { get; init; } = "";
    public string Title { get; init; } = "";
    public string PluginName { get; init; } = "";

    public string Display => string.IsNullOrEmpty(PluginName) || PluginName == Title
        ? Title
        : $"{Title}　·　{PluginName}";
}

/// <summary>
/// 拖拽排序的纯逻辑：从窗口的鼠标事件里剥出来，窗口与自检共用同一份实现。
///
/// 顺序按**插件**记，所以拖动一条会带着同插件的其它条目一起走——
/// 只挪一条的话，窗口里看到的排列会和保存后宿主重排的结果对不上。
/// 插件内部仍保持原来的相对次序。
/// </summary>
internal static class PluginOrderArranger
{
    public static bool SamePlugin(PluginOrderItem a, PluginOrderItem b)
        => string.Equals(a.PluginId, b.PluginId, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 把 <paramref name="dragged"/> 所属插件的整组条目移到 <paramref name="target"/> 之前或之后。
    /// <paramref name="target"/> 为 null（拖到列表空白处）时整组移到末尾；
    /// 目标与被拖条目同属一个插件、或目标根本不在这个列表里时什么都不做（返回原顺序）——
    /// 落点认不出来的时候宁可不动，也不要把一组入口甩到意外的位置。
    /// </summary>
    public static List<PluginOrderItem> MoveGroup(
        IReadOnlyList<PluginOrderItem> items,
        PluginOrderItem dragged,
        PluginOrderItem? target,
        bool after)
    {
        var group = items.Where(i => SamePlugin(i, dragged)).ToList();
        var rest = items.Where(i => !SamePlugin(i, dragged)).ToList();

        if (group.Count == 0) return items.ToList();
        if (target == null) return rest.Concat(group).ToList();
        if (SamePlugin(target, dragged)) return items.ToList();

        int index = rest.IndexOf(target);
        if (index < 0) return items.ToList();
        if (after) index++;

        return rest.Take(index).Concat(group).Concat(rest.Skip(index)).ToList();
    }

    /// <summary>按插件 Id 顺序（去重、保序）取出，用于落盘。</summary>
    public static List<string> PluginIds(IEnumerable<PluginOrderItem> items)
        => items.Select(i => i.PluginId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
}
