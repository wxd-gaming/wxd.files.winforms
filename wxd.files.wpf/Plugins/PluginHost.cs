using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace wxd.files.wpf.Plugins;

/// <summary>
/// 插件宿主：扫描 plugins/ 目录、读清单、加载程序集、实例化入口、收集 UI 贡献。
/// 硬性约束：任何单个插件的失败都只影响它自己——不抛给启动流程，不影响其它插件。
/// </summary>
internal sealed class PluginHost
{
    public static readonly PluginHost Instance = new();

    private readonly List<PluginLoadResult> _results = new();
    private readonly List<LoadedPlugin> _loaded = new();
    private readonly Dictionary<UiSlot, List<PluginUiContribution>> _bySlot = new();

    private bool _loadedOnce;

    private PluginHost() { }

    /// <summary>插件根目录：程序目录下的 plugins/。默认插件与用户导入的插件走同一套加载路径。</summary>
    public static string PluginsRoot => Path.Combine(AppContext.BaseDirectory, "plugins");

    /// <summary>全部扫描结果，含加载失败的，供插件中心展示诊断。</summary>
    public IReadOnlyList<PluginLoadResult> Results => _results;

    /// <summary>已成功加载的插件，按加载顺序。</summary>
    public IReadOnlyList<IPlugin> Loaded => _loaded.Select(p => p.Plugin).ToList();

    /// <summary>取某注入点的全部贡献，按 Order 排序。宿主各容器据此填充。</summary>
    public IReadOnlyList<PluginUiContribution> Contributions(UiSlot slot)
        => _bySlot.TryGetValue(slot, out var list) ? list : Array.Empty<PluginUiContribution>();

    /// <summary>扫描并加载全部插件。重复调用只生效一次。</summary>
    public void LoadAll()
    {
        if (_loadedOnce) return;
        _loadedOnce = true;

        string root = PluginsRoot;
        if (!Directory.Exists(root))
        {
            PluginLog.Write($"插件目录不存在：{root}");
            return;
        }

        foreach (string dir in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var result = LoadOne(dir);
            _results.Add(result);
        }

        PluginLog.Write($"扫描完成：{_results.Count} 个目录，成功 {_loaded.Count} 个");
    }

    private PluginLoadResult LoadOne(string dir)
    {
        string manifestPath = Path.Combine(dir, "plugin.json");
        if (!File.Exists(manifestPath))
            return new PluginLoadResult
            {
                Directory = dir,
                State = PluginLoadState.ManifestInvalid,
                Diagnostic = "缺少 plugin.json"
            };

        PluginManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(manifestPath));
        }
        catch (Exception ex)
        {
            return new PluginLoadResult
            {
                Directory = dir,
                State = PluginLoadState.ManifestInvalid,
                Diagnostic = "plugin.json 解析失败：" + ex.Message,
                Error = ex
            };
        }

        if (manifest == null || string.IsNullOrWhiteSpace(manifest.Id))
            return new PluginLoadResult
            {
                Directory = dir,
                State = PluginLoadState.ManifestInvalid,
                Diagnostic = "plugin.json 缺少 id"
            };

        if (!PluginStateStore.IsEnabled(manifest.Id))
            return new PluginLoadResult
            {
                Directory = dir,
                Manifest = manifest,
                State = PluginLoadState.Disabled,
                Diagnostic = "已在插件中心禁用"
            };

        // 插件用了宿主不认识的新契约：拒绝加载，而不是让它在运行期莫名其妙地崩
        if (manifest.ApiVersion > PluginApi.Version)
            return new PluginLoadResult
            {
                Directory = dir,
                Manifest = manifest,
                State = PluginLoadState.IncompatibleApi,
                Diagnostic = $"插件要求契约 v{manifest.ApiVersion}，宿主只支持到 v{PluginApi.Version}，请升级主程序"
            };

        string dll = Path.Combine(dir, manifest.EntryAssembly);
        if (string.IsNullOrWhiteSpace(manifest.EntryAssembly) || !File.Exists(dll))
            return new PluginLoadResult
            {
                Directory = dir,
                Manifest = manifest,
                State = PluginLoadState.EntryNotFound,
                Diagnostic = $"入口程序集不存在：{manifest.EntryAssembly}"
            };

        try
        {
            var assembly = Assembly.LoadFrom(dll);
            var type = assembly.GetType(manifest.EntryType, throwOnError: false);
            if (type == null || !typeof(IPlugin).IsAssignableFrom(type))
                return new PluginLoadResult
                {
                    Directory = dir,
                    Manifest = manifest,
                    State = PluginLoadState.EntryNotFound,
                    Diagnostic = $"入口类型未实现 IPlugin：{manifest.EntryType}"
                };

            if (Activator.CreateInstance(type) is not IPlugin plugin)
                return new PluginLoadResult
                {
                    Directory = dir,
                    Manifest = manifest,
                    State = PluginLoadState.EntryNotFound,
                    Diagnostic = $"入口类型无法实例化：{manifest.EntryType}"
                };

            var registry = new Registry();
            plugin.Initialize(registry, HostServices.For(manifest.Id));

            var loaded = new LoadedPlugin(plugin, registry.Items);
            _loaded.Add(loaded);
            foreach (var item in registry.Items)
            {
                if (!_bySlot.TryGetValue(item.Slot, out var list))
                    _bySlot[item.Slot] = list = new List<PluginUiContribution>();
                list.Add(item);
            }
            foreach (var list in _bySlot.Values)
                list.Sort((a, b) => a.Order.CompareTo(b.Order));

            PluginLog.Write($"已加载 {manifest.Id} v{manifest.Version}，注册 {registry.Items.Count} 条贡献");
            return new PluginLoadResult
            {
                Directory = dir,
                Manifest = manifest,
                State = PluginLoadState.Loaded,
                ContributionCount = registry.Items.Count
            };
        }
        catch (Exception ex)
        {
            PluginLog.Write($"加载 {manifest.Id} 失败：{ex}");
            return new PluginLoadResult
            {
                Directory = dir,
                Manifest = manifest,
                State = PluginLoadState.Failed,
                Diagnostic = ex.Message,
                Error = ex
            };
        }
    }

    /// <summary>
    /// 主窗真正退出时调用：先让插件落盘，再关掉插件登记过的窗口。
    /// 单个插件 Shutdown 抛异常不影响其它插件。
    /// </summary>
    public void Shutdown()
    {
        foreach (var loaded in _loaded)
        {
            try { loaded.Plugin.Shutdown(); }
            catch (Exception ex) { PluginLog.Write($"Shutdown 失败：{ex.Message}"); }
        }
        PluginWindowService.Instance.CloseTracked();
    }

    /// <summary>
    /// 重新扫描磁盘并合并本次启动的加载结果，供插件商店展示。
    /// 只读清单，不加载程序集——已加载的插件不能在运行期卸载，新导入的插件一律标为待重启；
    /// 本次启动扫到过的目录原样返回加载结果，失败与不兼容不会被「待重启」掩盖。
    /// </summary>
    public IReadOnlyList<PluginLoadResult> Snapshot()
    {
        var results = new List<PluginLoadResult>();
        string root = PluginsRoot;
        if (!Directory.Exists(root)) return results;

        var knownByDir = _results
            .ToDictionary(r => Path.GetFullPath(r.Directory), r => r, StringComparer.OrdinalIgnoreCase);

        foreach (string dir in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            string full = Path.GetFullPath(dir);

            // 本次启动扫到过的目录一律返回真实结果：加载失败、契约不兼容、清单无效都必须如实显示，
            // 不能一律退回「待重启」——那会把故障藏起来。唯一的例外是启用状态刚被商店改过。
            if (knownByDir.TryGetValue(full, out var known))
            {
                string? knownId = known.Manifest?.Id;
                bool enabledNow = string.IsNullOrEmpty(knownId) || PluginStateStore.IsEnabled(knownId);
                if (known.State == PluginLoadState.Disabled && enabledNow)
                {
                    results.Add(new PluginLoadResult
                    {
                        Directory = dir,
                        Manifest = known.Manifest,
                        State = PluginLoadState.PendingRestart,
                        Diagnostic = "已启用，重启后生效",
                    });
                    continue;
                }

                results.Add(known);
                continue;
            }

            string manifestPath = Path.Combine(dir, "plugin.json");
            PluginManifest? manifest = null;
            string? diagnostic = null;
            if (!File.Exists(manifestPath))
            {
                diagnostic = "缺少 plugin.json";
            }
            else
            {
                try { manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(manifestPath)); }
                catch (Exception ex) { diagnostic = "plugin.json 解析失败：" + ex.Message; }
            }

            bool enabled = manifest == null || PluginStateStore.IsEnabled(manifest.Id);
            results.Add(new PluginLoadResult
            {
                Directory = dir,
                Manifest = manifest,
                State = manifest == null ? PluginLoadState.ManifestInvalid : PluginLoadState.PendingRestart,
                Diagnostic = diagnostic ?? (enabled ? "重启后生效" : "已禁用，重启后生效"),
            });
        }

        return results;
    }

    private sealed class LoadedPlugin
    {
        public LoadedPlugin(IPlugin plugin, List<PluginUiContribution> items)
        {
            Plugin = plugin;
            Items = items;
        }

        public IPlugin Plugin { get; }

        public List<PluginUiContribution> Items { get; }
    }

    /// <summary>单个插件的注册表。同 Id 重复注册时后者覆盖前者。</summary>
    private sealed class Registry : IPluginRegistry
    {
        public List<PluginUiContribution> Items { get; } = new();

        public void Add(PluginUiContribution contribution)
        {
            if (contribution == null) throw new ArgumentNullException(nameof(contribution));
            if (string.IsNullOrWhiteSpace(contribution.Id))
                throw new ArgumentException("贡献必须带 Id", nameof(contribution));
            Items.RemoveAll(c => string.Equals(c.Id, contribution.Id, StringComparison.OrdinalIgnoreCase));
            Items.Add(contribution);
        }
    }
}
