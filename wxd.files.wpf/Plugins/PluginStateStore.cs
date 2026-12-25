using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using wxd.files.winforms;

namespace wxd.files.wpf.Plugins;

/// <summary>
/// 插件启用状态存储：.wxd-work/plugins.json。
/// 单独一个文件而不是写进宿主的 settings.json——后者是整文件读改写，混进插件状态会互相覆盖。
/// </summary>
internal static class PluginStateStore
{
    private sealed class State
    {
        public List<string> Disabled { get; set; } = new();
    }

    private static readonly object _lock = new();
    private static State? _state;

    private static string Path_ => Path.Combine(AppContext.BaseDirectory, ".wxd-work", "plugins.json");

    private static State Load()
    {
        if (_state != null) return _state;
        lock (_lock)
        {
            if (_state != null) return _state;
            var state = new State();
            try
            {
                if (File.Exists(Path_))
                {
                    var loaded = JsonSerializer.Deserialize<State>(File.ReadAllText(Path_));
                    if (loaded?.Disabled != null) state = loaded;
                }
            }
            catch { }
            _state = state;
            return state;
        }
    }

    public static bool IsEnabled(string pluginId) => !Load().Disabled.Contains(pluginId, StringComparer.OrdinalIgnoreCase);

    public static void SetEnabled(string pluginId, bool enabled)
    {
        var state = Load();
        lock (_lock)
        {
            state.Disabled.RemoveAll(id => string.Equals(id, pluginId, StringComparison.OrdinalIgnoreCase));
            if (!enabled) state.Disabled.Add(pluginId);
            try
            {
                string dir = Path.GetDirectoryName(Path_)!;
                Directory.CreateDirectory(dir);
                string json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });
                if (!AtomicFileWriter.TryWriteAllText(Path_, json, out string error))
                    PluginLog.Write($"写插件状态失败：{error}");
            }
            catch (Exception ex)
            {
                PluginLog.Write($"写插件状态异常：{ex.Message}");
            }
        }
    }
}
