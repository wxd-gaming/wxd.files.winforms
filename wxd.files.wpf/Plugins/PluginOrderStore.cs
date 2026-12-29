using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using wxd.files.winforms;

namespace wxd.files.wpf.Plugins;

/// <summary>
/// 插件显示顺序：用户在各注入点里拖拽出来的先后次序，落盘在 <c>.wxd-work/plugin-order.json</c>。
///
/// 存的是**插件 Id 顺序**而不是贡献 Id 顺序：一个插件在同一个注入点里可能注册多条贡献
/// （例如工具插件既挂顶栏又挂窗格菜单），按插件排好之后，它自己的多条贡献仍按声明的 Order 相对排列。
/// 这样做的另一个好处是顺序与「装没装」无关——先排好序、之后再装插件，新插件会落在已排好的位置。
///
/// 没排过的插件一律排在已排插件之后，保持插件自己声明的 Order 口径（即用户没动过的地方行为不变）。
/// </summary>
internal sealed class PluginOrderStore
{
    public static readonly PluginOrderStore Instance = new();

    private readonly object _lock = new();
    private Dictionary<string, List<string>> _slots = new(StringComparer.OrdinalIgnoreCase);
    private bool _loaded;

    private PluginOrderStore() { }

    /// <summary>自检用：把顺序文件重定向到别处，不碰用户真实的顺序文件。</summary>
    internal static string? PathOverride { get; set; }

    /// <summary>顺序文件：{exe}/.wxd-work/plugin-order.json。</summary>
    public static string FilePath
        => PathOverride ?? Path.Combine(AppContext.BaseDirectory, ".wxd-work", "plugin-order.json");

    private sealed class Model
    {
        /// <summary>注入点名（TopBarButton / PaneBottomButton / PaneMoreMenu / PaneContextMenu / TrayMenu）→ 插件 Id 顺序。</summary>
        public Dictionary<string, List<string>> Slots { get; set; } = new();
    }

    private void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(FilePath)) return;
            var model = JsonSerializer.Deserialize<Model>(File.ReadAllText(FilePath));
            if (model?.Slots != null) _slots = new Dictionary<string, List<string>>(model.Slots, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            // 顺序文件坏了不该拦住启动：退回默认顺序即可
            PluginLog.Write("读取插件顺序失败，已退回默认顺序：" + ex.Message);
            _slots = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>自检用：丢掉内存里的缓存，下次读取时重新读盘（模拟重启后重新加载）。</summary>
    internal void Invalidate()
    {
        lock (_lock)
        {
            _loaded = false;
            _slots = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>某注入点里用户排好的插件 Id 顺序；没排过返回空列表。</summary>
    public IReadOnlyList<string> Get(UiSlot slot)
    {
        lock (_lock)
        {
            EnsureLoaded();
            return _slots.TryGetValue(slot.ToString(), out var list)
                ? list.ToList()
                : (IReadOnlyList<string>)Array.Empty<string>();
        }
    }

    /// <summary>保存某注入点的顺序。传空列表等于恢复该注入点的默认顺序。</summary>
    public void Save(UiSlot slot, IEnumerable<string> pluginIds)
    {
        lock (_lock)
        {
            EnsureLoaded();
            var list = pluginIds.Where(id => !string.IsNullOrWhiteSpace(id))
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .ToList();
            if (list.Count == 0) _slots.Remove(slot.ToString());
            else _slots[slot.ToString()] = list;
            Persist();
        }
    }

    /// <summary>清空全部自定义顺序，回到插件自己声明的 Order。</summary>
    public void ClearAll()
    {
        lock (_lock)
        {
            EnsureLoaded();
            _slots.Clear();
            Persist();
        }
    }

    private void Persist()
    {
        try
        {
            string dir = Path.GetDirectoryName(FilePath) ?? "";
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(new Model { Slots = _slots },
                new JsonSerializerOptions { WriteIndented = true });
            AtomicFileWriter.TryWriteAllText(FilePath, json);
        }
        catch (Exception ex)
        {
            PluginLog.Write("写入插件顺序失败：" + ex.Message);
        }
    }
}
