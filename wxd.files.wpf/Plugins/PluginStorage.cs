using System;
using System.IO;
using System.Text;
using wxd.files.winforms;

namespace wxd.files.wpf.Plugins;

/// <summary>
/// 契约 IPluginStorage 的宿主实现。每个插件一个独立目录 .wxd-work/plugins/&lt;id&gt;/，
/// 插件自己的配置与数据只写在这里，绝不写宿主的 settings.json（那是整文件读改写，会互相覆盖）。
/// </summary>
internal sealed class PluginStorage : IPluginStorage
{
    /// <summary>
    /// 自检用：把插件存储根目录指到别处。插件目录与插件存储目录本来是同一个（<c>.wxd-work/plugins/&lt;id&gt;/</c>），
    /// 自检从临时目录加载插件时，存储却会落回插件根目录——那会在商店里多出几个没有 plugin.json 的坏条目。
    /// </summary>
    internal static string? RootOverride { get; set; }

    private static string Root => RootOverride ?? Path.Combine(AppContext.BaseDirectory, ".wxd-work", "plugins");

    private readonly string _dir;

    public PluginStorage(string pluginId)
    {
        // 插件 Id 会被拼进路径，必须挡住分隔符与相对路径段，否则插件能写到自己的目录之外
        if (string.IsNullOrWhiteSpace(pluginId))
            throw new ArgumentException("插件 Id 不能为空", nameof(pluginId));
        foreach (char c in Path.GetInvalidFileNameChars())
            if (pluginId.Contains(c))
                throw new ArgumentException($"插件 Id 含非法字符：{pluginId}", nameof(pluginId));

        _dir = Path.Combine(Root, pluginId);
    }

    public string Directory
    {
        get
        {
            try { System.IO.Directory.CreateDirectory(_dir); } catch { }
            return _dir;
        }
    }

    public string Resolve(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("文件名不能为空", nameof(fileName));
        string full = Path.GetFullPath(Path.Combine(Directory, fileName));
        string root = Path.GetFullPath(Directory);
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"文件名越出插件目录：{fileName}", nameof(fileName));
        return full;
    }

    public T? Load<T>(string fileName) where T : class
    {
        try
        {
            string path = Resolve(fileName);
            if (!File.Exists(path)) return null;
            string json = File.ReadAllText(path);
            return System.Text.Json.JsonSerializer.Deserialize<T>(json);
        }
        catch
        {
            // 读失败按"没有配置"处理：插件应当能以默认状态启动，而不是被一份坏文件挡住
            return null;
        }
    }

    public void Save<T>(string fileName, T value) where T : class
    {
        try
        {
            string path = Resolve(fileName);
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
            string json = System.Text.Json.JsonSerializer.Serialize(value, new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true
            });
            if (!AtomicFileWriter.TryWriteAllText(path, json, out string error))
                PluginLog.Write($"写 {fileName} 失败：{error}");
        }
        catch (Exception ex)
        {
            PluginLog.Write($"写 {fileName} 异常：{ex.Message}");
        }
    }

    /// <summary>写盘是同步的，没有待刷队列；保留此方法是为了让插件可以无条件调用。</summary>
    public void Flush() { }
}

/// <summary>插件日志：追加到 .wxd-work/logs/plugins.log。任何失败都静默，不因写日志影响功能。</summary>
internal static class PluginLog
{
    private static readonly object _lock = new();

    public static void Write(string message)
    {
        try
        {
            string dir = Path.Combine(AppContext.BaseDirectory, ".wxd-work", "logs");
            System.IO.Directory.CreateDirectory(dir);
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}";
            lock (_lock)
                File.AppendAllText(Path.Combine(dir, "plugins.log"), line, Encoding.UTF8);
        }
        catch { }
    }

    /// <summary>按插件 Id 前缀包装成契约 IPluginLog。</summary>
    public static IPluginLog For(string pluginId) => new Scoped(pluginId);

    private sealed class Scoped : IPluginLog
    {
        private readonly string _prefix;

        public Scoped(string pluginId) => _prefix = "[" + pluginId + "] ";

        public void Info(string message) => Write(_prefix + message);

        public void Warn(string message) => Write(_prefix + "WARN " + message);

        public void Error(string message, Exception? ex = null)
            => Write(_prefix + "ERROR " + message + (ex == null ? "" : Environment.NewLine + ex));
    }
}
