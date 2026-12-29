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

    /// <summary>
    /// 清单反序列化选项：与商店侧保持一致（大小写不敏感、允许注释与尾逗号）。
    /// 清单是第三方手写的 JSON，字段名大小写不该决定插件能不能加载。
    /// </summary>
    internal static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly List<PluginLoadResult> _results = new();
    private readonly List<LoadedPlugin> _loaded = new();
    private readonly Dictionary<UiSlot, List<PluginUiContribution>> _bySlot = new();

    /// <summary>贡献 Id → 注册它的插件 Id。排序按插件排，所以要能反查归属。</summary>
    private readonly Dictionary<string, string> _ownerByContributionId = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>用户调整了显示顺序。宿主各容器据此重建自己的插件区。</summary>
    public event Action? OrderChanged;

    private bool _loadedOnce;

    private PluginHost() { }

    /// <summary>
    /// 插件根目录：.wxd-work/plugins/。商店装进来的、导入的、默认插件都放这里，启动时统一从这里加载。
    /// 旧版本放在程序目录的 plugins/，由 PluginStoreService.MigrateLegacyPlugins 在启动时搬过来。
    /// </summary>
    public static string PluginsRoot => Path.Combine(AppContext.BaseDirectory, ".wxd-work", "plugins");

    /// <summary>全部扫描结果，含加载失败的，供插件中心展示诊断。</summary>
    public IReadOnlyList<PluginLoadResult> Results => _results;

    /// <summary>已成功加载的插件 Id，按加载顺序。零引用插件没有 IPlugin 实例，所以这里只给 Id。</summary>
    public IReadOnlyList<string> LoadedIds => _loaded.Select(p => p.Id).ToList();

    /// <summary>
    /// 取某注入点的全部贡献。用户排过序的插件按用户顺序在前，其余按插件声明的 Order 排在后面。
    /// <paramref name="applyUserOrder"/> 传 false 时完全按插件声明的 Order（顺序设置窗口「恢复默认」用）。
    /// </summary>
    public IReadOnlyList<PluginUiContribution> Contributions(UiSlot slot, bool applyUserOrder = true)
    {
        if (!_bySlot.TryGetValue(slot, out var list) || list.Count == 0)
            return Array.Empty<PluginUiContribution>();

        if (!applyUserOrder) return list;

        var saved = PluginOrderStore.Instance.Get(slot);
        if (saved.Count == 0) return list;   // 用户没排过：保持插件声明的 Order 口径

        return list.Select((item, index) => (Item: item, Index: index, Rank: RankOf(saved, OwnerOf(item.Id))))
                   .OrderBy(t => t.Rank)
                   .ThenBy(t => t.Item.Order)
                   .ThenBy(t => t.Index)
                   .Select(t => t.Item)
                   .ToList();
    }

    /// <summary>某条贡献属于哪个插件；查不到返回 null。</summary>
    public string? OwnerOf(string contributionId)
        => _ownerByContributionId.TryGetValue(contributionId, out string? owner) ? owner : null;

    /// <summary>通知各容器重建插件区（顺序调整后由设置界面调用）。</summary>
    public void NotifyOrderChanged() => OrderChanged?.Invoke();

    private static int RankOf(IReadOnlyList<string> saved, string? pluginId)
    {
        if (string.IsNullOrEmpty(pluginId)) return int.MaxValue;
        for (int i = 0; i < saved.Count; i++)
            if (string.Equals(saved[i], pluginId, StringComparison.OrdinalIgnoreCase)) return i;
        return int.MaxValue;   // 没排过的插件一律排在后面
    }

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

    /// <summary>
    /// 自检用：加载单个插件目录并登记结果，走的是与 <see cref="LoadAll"/> 完全相同的那条路径。
    /// 生产流程只用 LoadAll——它按目录顺序扫全量，且重复调用只生效一次。
    /// </summary>
    internal PluginLoadResult LoadDirectory(string dir)
    {
        var result = LoadOne(dir);
        _results.Add(result);
        return result;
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
            manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(manifestPath), ManifestJsonOptions);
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

        // 基础组件忽略禁用状态：宿主强依赖它，禁用等于把用户锁在门外
        if (!manifest.Required && !PluginStateStore.IsEnabled(manifest.Id))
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
            if (type == null)
                return new PluginLoadResult
                {
                    Directory = dir,
                    Manifest = manifest,
                    State = PluginLoadState.EntryNotFound,
                    Diagnostic = $"入口类型不存在：{manifest.EntryType}"
                };

            List<PluginUiContribution> items;
            Action? shutdown;

            if (typeof(IPlugin).IsAssignableFrom(type))
            {
                // 强类型通道：实现 IPlugin，注入点在代码里注册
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
                items = registry.Items;
                shutdown = plugin.Shutdown;
            }
            else if (ConventionPlugin.TryCreate(type, manifest, out var convention, out string conventionDiagnostic)
                     && convention != null)
            {
                // 零引用通道：不引用契约，入口按约定反射调用，注入点来自清单的 Contributions，主题来自清单的 Theme
                var conventionHost = HostServices.For(manifest.Id);
                convention.Initialize(conventionHost);
                if (!TryBuildManifestContributions(manifest, convention, out items, out string contributionDiagnostic))
                    return new PluginLoadResult
                    {
                        Directory = dir,
                        Manifest = manifest,
                        State = PluginLoadState.EntryNotFound,
                        Diagnostic = contributionDiagnostic
                    };
                // 订阅放在最后：前面任何一步失败都不该留下一个还在收主题事件的插件实例
                convention.StartThemeSubscription();
                shutdown = convention.Shutdown;
            }
            else
            {
                return new PluginLoadResult
                {
                    Directory = dir,
                    Manifest = manifest,
                    State = PluginLoadState.EntryNotFound,
                    Diagnostic = conventionDiagnostic
                };
            }

            _loaded.Add(new LoadedPlugin(manifest.Id, shutdown));
            foreach (var item in items)
            {
                if (!_bySlot.TryGetValue(item.Slot, out var list))
                    _bySlot[item.Slot] = list = new List<PluginUiContribution>();
                list.Add(item);
                _ownerByContributionId[item.Id] = manifest.Id;
            }
            foreach (var list in _bySlot.Values)
                list.Sort((a, b) => a.Order.CompareTo(b.Order));

            PluginLog.Write($"已加载 {manifest.Id} v{manifest.Version}，注册 {items.Count} 条贡献");
            return new PluginLoadResult
            {
                Directory = dir,
                Manifest = manifest,
                State = PluginLoadState.Loaded,
                ContributionCount = items.Count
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
    /// 把清单里的 <c>Contributions</c> 变成 UI 贡献。Slot 用字符串写，解析失败或声明不完整时整只插件拒绝加载——
    /// 宁可启动时就说清楚，也不让一个坏声明在菜单里变成一个点了没反应的按钮。
    /// </summary>
    private static bool TryBuildManifestContributions(
        PluginManifest manifest,
        ConventionPlugin plugin,
        out List<PluginUiContribution> items,
        out string diagnostic)
    {
        items = new List<PluginUiContribution>();
        diagnostic = "";

        foreach (var declared in manifest.Contributions)
        {
            if (string.IsNullOrWhiteSpace(declared.Id) || string.IsNullOrWhiteSpace(declared.Title))
            {
                diagnostic = "清单里的注入点声明缺少 Id 或 Title";
                return false;
            }

            if (!Enum.TryParse(declared.Slot, ignoreCase: true, out UiSlot slot)
                || !Enum.IsDefined(typeof(UiSlot), slot))
            {
                diagnostic = $"清单里的注入点名称无效：{declared.Slot}（可用：{string.Join(" / ", Enum.GetNames<UiSlot>())}）";
                return false;
            }

            bool requireDirectory = declared.RequireDirectory;
            bool requireSelection = declared.RequireSelection;
            string id = declared.Id;

            items.Add(new PluginUiContribution
            {
                Id = id,
                Slot = slot,
                Title = declared.Title,
                Group = declared.Group,
                Tooltip = declared.Tooltip,
                ButtonColor = declared.ButtonColor,
                IconKey = declared.IconKey,
                Order = declared.Order,
                CanShow = requireDirectory || requireSelection
                    ? ctx => (!requireDirectory || ctx.HasValidDirectory)
                             && (!requireSelection || ctx.HasSelection)
                    : null,
                Launch = ctx => plugin.Run(id, ctx.CurrentDirectory, ctx.SelectedPaths.ToArray()),
            });
        }

        return true;
    }

    /// <summary>
    /// 主窗真正退出时调用：先让插件落盘，再关掉插件登记过的窗口。
    /// 单个插件 Shutdown 抛异常不影响其它插件。
    /// </summary>
    public void Shutdown()
    {
        foreach (var loaded in _loaded)
        {
            try { loaded.Shutdown?.Invoke(); }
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
                try { manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(manifestPath), ManifestJsonOptions); }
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
        public LoadedPlugin(string id, Action? shutdown)
        {
            Id = id;
            Shutdown = shutdown;
        }

        /// <summary>插件 Id。零引用插件没有 IPlugin 实例，只记 Id。</summary>
        public string Id { get; }

        /// <summary>主窗退出时调用；零引用插件可能没有 Shutdown 方法。</summary>
        public Action? Shutdown { get; }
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
