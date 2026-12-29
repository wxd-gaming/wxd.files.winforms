using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using wxd.files.winforms;

namespace wxd.files.wpf.Plugins.Store;

/// <summary>
/// 插件商店服务：仓库源、索引拉取、整包下载与校验、安装/更新/卸载、待生效操作与静默更新检查。
///
/// 三条硬规则（口径对齐主程序更新）：
/// 1. 没有有效 MD5 就不安装——无法确认下载内容时宁可放弃。
/// 2. 整包与索引必须同源：拉索引命中哪个源，就从哪个源下载整包并校验。
/// 3. 已加载的插件不在运行期替换或删除（程序集被进程占用），改为登记待生效，下次启动应用。
///
/// 磁盘布局：
/// - 整包与解压结果放用户临时目录（%TEMP%\wxd.files.winforms\plugins\），商店从那里读；
/// - 装好的插件放 .wxd-work\plugins\&lt;目录名&gt;\，启动时从这里加载；
/// - 待生效的更新放 .wxd-work\plugin-stage\，旧版本备份放 .wxd-work\plugin-backup\。
/// </summary>
internal sealed class PluginStoreService
{
    public static readonly PluginStoreService Instance = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    private readonly object _lock = new();

    private readonly StoreConfig _config;
    private readonly InstallRecords _records;
    private readonly PendingOps _pending;

    /// <summary>最近一次成功拉到的仓库索引：安装/更新/跳过之后据此重算可更新列表，不必重新联网。</summary>
    private CatalogFetchResult? _lastFetched;

    private List<PluginUpdateInfo> _knownUpdates = new();

    /// <summary>已知的可更新插件（排除已跳过与已下载待重启的）。主界面「插件商店」角标据此显示数量。</summary>
    public int UpdateCount
    {
        get { lock (_lock) return _knownUpdates.Count; }
    }

    public IReadOnlyList<PluginUpdateInfo> KnownUpdates
    {
        get { lock (_lock) return _knownUpdates.ToList(); }
    }

    /// <summary>可更新插件集合发生变化（拉到索引、安装/更新/跳过之后）。可能来自后台线程，订阅方自行切回 UI 线程。</summary>
    public event Action? UpdatesChanged;

    private PluginStoreService()
    {
        _config = LoadJson(ConfigPath, () => new StoreConfig());
        _config.Sources ??= new List<string>();
        _config.SkippedVersions ??= new Dictionary<string, List<string>>();

        _records = LoadJson(RecordsPath, () => new InstallRecords());
        _records.Installed ??= new Dictionary<string, InstallRecord>();

        _pending = LoadJson(PendingPath, () => new PendingOps());
        _pending.Items ??= new List<PendingOp>();
    }

    // ==================== 路径 ====================

    private static string WorkDir => Path.Combine(AppContext.BaseDirectory, ".wxd-work");

    private static string ConfigPath => Path.Combine(WorkDir, "plugin-store.json");

    private static string RecordsPath => Path.Combine(WorkDir, "plugin-installs.json");

    private static string PendingPath => Path.Combine(WorkDir, "plugin-pending.json");

    /// <summary>暂存根目录：待生效的更新放这里（不能放 temp，temp 会被系统清）。</summary>
    public static string StagingRoot => Path.Combine(WorkDir, "plugin-stage");

    /// <summary>备份根目录：更新前把旧版本整目录挪到这里，出了问题能回滚。</summary>
    public static string BackupRoot => Path.Combine(WorkDir, "plugin-backup");

    /// <summary>自检用：把临时目录改到别处，避免自检清掉真实下载的整包与解压结果。</summary>
    internal static string? TempRootOverride { get; set; }

    /// <summary>下载与解压都在用户临时目录：商店从那里读，用户选装时再复制进 .wxd-work。</summary>
    public static string TempRoot => TempRootOverride ?? Path.Combine(Path.GetTempPath(), "wxd.files.winforms", "plugins");

    /// <summary>临时目录里的整包文件。</summary>
    public static string TempBundleFile => Path.Combine(TempRoot, PluginStoreClient.BundleAssetName);

    /// <summary>临时目录里的解压结果。</summary>
    public static string TempExtractedRoot => Path.Combine(TempRoot, "extracted");

    private static string Now => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    // ==================== 仓库源 ====================

    /// <summary>
    /// 默认源：先查双镜像的 Release 附件，再回落随主程序附带的那份。
    /// 断网、仓库没发布时商店照样能用本地包安装。
    /// </summary>
    public static IReadOnlyList<string> DefaultSources { get; } = new[] { "release", "local" };

    public StoreConfig Config => _config;

    /// <summary>实际生效的源条目：配置里没写就用默认。</summary>
    public IReadOnlyList<string> EffectiveSources => _config.Sources.Count > 0 ? _config.Sources : DefaultSources;

    public IReadOnlyList<PendingOp> Pending => _pending.Items;

    public void SetSources(IEnumerable<string> sources)
    {
        lock (_lock)
        {
            _config.Sources = sources
                .Select(s => s?.Trim() ?? "")
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            SaveConfig();
        }
    }

    public void SetCheckOnStartup(bool enabled)
    {
        lock (_lock)
        {
            _config.CheckOnStartup = enabled;
            SaveConfig();
        }
    }

    /// <summary>把源条目展开成具体源：release 走镜像 API，local 是随包那份，其余按地址直连。</summary>
    private static async Task<List<StoreSource>> BuildSourcesAsync(IEnumerable<string> entries, CancellationToken ct)
    {
        var list = new List<StoreSource>();

        foreach (string raw in entries)
        {
            string entry = raw.Trim();
            if (entry.Length == 0) continue;

            if (entry.Equals("release", StringComparison.OrdinalIgnoreCase))
            {
                list.AddRange(await PluginStoreClient.ResolveReleaseSourcesAsync(null, ct).ConfigureAwait(false));
            }
            else if (entry.StartsWith("release:", StringComparison.OrdinalIgnoreCase))
            {
                string mirror = entry["release:".Length..].Trim();
                list.AddRange(await PluginStoreClient.ResolveReleaseSourcesAsync(mirror, ct).ConfigureAwait(false));
            }
            else if (entry.Equals("local", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(new StoreSource { Name = "本地随包", CatalogUrl = PluginStoreClient.LocalCatalogPath });
            }
            else
            {
                list.Add(new StoreSource { Name = NameOf(entry), CatalogUrl = entry });
            }
        }

        return list;
    }

    private static string NameOf(string catalogUrl)
    {
        if (!catalogUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !catalogUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return "本地仓库";

        try
        {
            string host = new Uri(catalogUrl).Host.ToLowerInvariant();
            if (host.Contains("gitee")) return "Gitee";
            if (host.Contains("github")) return "GitHub";
            return host;
        }
        catch
        {
            return "远程仓库";
        }
    }

    /// <summary>按顺序尝试各源，返回第一个成功的。全部失败时 Ok 为 false，Errors 里带原因。</summary>
    public async Task<CatalogFetchResult> FetchCatalogAsync(CancellationToken ct = default)
    {
        var errors = new List<string>();
        var sources = await BuildSourcesAsync(EffectiveSources, ct).ConfigureAwait(false);

        if (sources.Count == 0)
            errors.Add("没有可用的仓库源（Release 附件不可用，也没有随包索引）");

        foreach (var source in sources)
        {
            try
            {
                var index = await new PluginStoreClient(source).FetchCatalogAsync(ct).ConfigureAwait(false);
                PluginLog.Write($"仓库索引命中 {source.Name}（{index.Plugins.Count} 个插件）：{source.CatalogUrl}");
                var result = new CatalogFetchResult
                {
                    Index = index,
                    Source = source,
                    SourceName = source.Name,
                    Errors = errors,
                };
                PublishKnownUpdates(result);
                return result;
            }
            catch (Exception ex)
            {
                errors.Add($"{source.Name}：{ex.Message}");
                PluginLog.Write($"仓库源不可用 {source.Name}：{ex.Message}");
            }
        }

        return new CatalogFetchResult { Errors = errors };
    }

    // ==================== 更新判定 ====================

    /// <summary>仓库版本是否新于本机版本。版本号不可比较但不相同时，保守当作有更新。</summary>
    public static bool IsNewer(string? remote, string? local)
    {
        if (string.IsNullOrWhiteSpace(remote)) return false;
        if (string.Equals(remote.Trim(), local?.Trim(), StringComparison.OrdinalIgnoreCase)) return false;

        if (Version.TryParse(Clean(remote), out var r) && Version.TryParse(Clean(local ?? ""), out var l))
            return r > l;

        return true;
    }

    private static string Clean(string version) => version.Trim().TrimStart('v', 'V');

    /// <summary>同 Id 出现多条时取版本最高的一条（索引通常只放最新版，这里只是兜底）。</summary>
    public static CatalogEntry? PickEntry(CatalogIndex index, string id)
    {
        CatalogEntry? best = null;
        foreach (var entry in index.Plugins)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Id)) continue;
            if (!string.Equals(entry.Id, id, StringComparison.OrdinalIgnoreCase)) continue;
            if (best == null || IsNewer(entry.Version, best.Version)) best = entry;
        }
        return best;
    }

    /// <summary>本机已装插件里，仓库有更新版本的那些。已登记待生效更新的不再重复提示。</summary>
    public List<PluginUpdateInfo> FindUpdates(CatalogFetchResult fetched)
    {
        var list = new List<PluginUpdateInfo>();
        if (!fetched.Ok) return list;

        foreach (var result in PluginHost.Instance.Snapshot())
        {
            var manifest = result.Manifest;
            if (manifest == null || string.IsNullOrWhiteSpace(manifest.Id)) continue;
            if (HasPending(manifest.Id, "update")) continue;

            var entry = PickEntry(fetched.Index!, manifest.Id);
            if (entry == null || !IsNewer(entry.Version, manifest.Version)) continue;

            list.Add(new PluginUpdateInfo
            {
                Entry = entry,
                InstalledVersion = manifest.Version,
                Index = fetched.Index!,
                Source = fetched.Source!,
                SourceName = fetched.SourceName,
            });
        }

        return list;
    }

    /// <summary>
    /// 按最近一次拉到的索引重算「可更新插件」并通知订阅方（主界面角标）。
    /// 排除已跳过版本的、已登记待生效更新的、待重启卸载的——这些都不该再催用户更新。
    /// </summary>
    private void PublishKnownUpdates(CatalogFetchResult? fetched = null)
    {
        if (fetched != null) _lastFetched = fetched;
        var source = _lastFetched;

        List<PluginUpdateInfo> updates;
        if (source == null || !source.Ok)
        {
            updates = new List<PluginUpdateInfo>();
        }
        else
        {
            updates = FindUpdates(source)
                .Where(u => !IsSkipped(u.Entry.Id, u.Entry.Version))
                .Where(u => !HasPending(u.Entry.Id, "uninstall"))
                .ToList();
        }

        bool changed;
        lock (_lock)
        {
            changed = _knownUpdates.Count != updates.Count
                      || _knownUpdates.Zip(updates).Any(p =>
                          !string.Equals(p.First.Entry.Id, p.Second.Entry.Id, StringComparison.OrdinalIgnoreCase)
                          || !string.Equals(p.First.Entry.Version, p.Second.Entry.Version, StringComparison.OrdinalIgnoreCase));
            _knownUpdates = updates;
        }
        if (changed) UpdatesChanged?.Invoke();
    }

    public bool IsSkipped(string id, string version)
        => _config.SkippedVersions.TryGetValue(id, out var list)
           && list.Any(v => string.Equals(v, version, StringComparison.OrdinalIgnoreCase));

    public void SkipVersion(string id, string version)
    {
        lock (_lock)
        {
            if (!_config.SkippedVersions.TryGetValue(id, out var list))
                _config.SkippedVersions[id] = list = new List<string>();
            if (!list.Any(v => string.Equals(v, version, StringComparison.OrdinalIgnoreCase)))
                list.Add(version);
            SaveConfig();
        }
        // 跳过之后角标要马上少一个
        PublishKnownUpdates();
    }

    // ==================== 整包 ====================

    /// <summary>
    /// 保证临时目录里有一份校验通过、已解压的整包，返回解压根目录。
    /// 已有整包且 MD5 与索引一致就不重复下载；解压结果带标记，标记一致就不重复解压。
    /// </summary>
    private async Task<string> EnsureBundleAsync(
        CatalogIndex index,
        StoreSource source,
        Action<int>? onProgress,
        CancellationToken ct)
    {
        var bundle = index.Bundle;
        if (bundle == null || !PluginStoreClient.IsValidMd5(bundle.Md5))
            throw new InvalidDataException("仓库索引缺少整包 MD5 校验值，已取消安装（没有校验值就无法确认下载内容）");

        Directory.CreateDirectory(TempRoot);
        string marker = Path.Combine(TempExtractedRoot, ".bundle.md5");

        bool zipValid = false;
        if (File.Exists(TempBundleFile))
        {
            string existing = await PluginStoreClient.ComputeMd5Async(TempBundleFile).ConfigureAwait(false);
            zipValid = string.Equals(existing, bundle.Md5, StringComparison.OrdinalIgnoreCase);
        }

        if (!zipValid)
        {
            await new PluginStoreClient(source)
                .DownloadBundleAsync(index, TempBundleFile, p => onProgress?.Invoke(p * 9 / 10), ct)
                .ConfigureAwait(false);

            string md5 = await PluginStoreClient.ComputeMd5Async(TempBundleFile).ConfigureAwait(false);
            if (!string.Equals(md5, bundle.Md5, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(TempBundleFile);
                throw new InvalidDataException("插件整包校验失败（MD5 与索引不一致），文件可能已损坏或被改动。");
            }

            if (!string.IsNullOrWhiteSpace(bundle.Sha256))
            {
                string sha = PluginStoreClient.ComputeSha256(TempBundleFile);
                if (!string.Equals(sha, bundle.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFile(TempBundleFile);
                    throw new InvalidDataException("插件整包校验失败（SHA256 与索引不一致）。");
                }
            }

            TryDeleteDirectory(TempExtractedRoot); // 整包换了，旧解压结果作废
        }

        if (Directory.Exists(TempExtractedRoot)
            && File.Exists(marker)
            && string.Equals(File.ReadAllText(marker).Trim(), bundle.Md5, StringComparison.OrdinalIgnoreCase))
        {
            onProgress?.Invoke(95);
            return TempExtractedRoot;
        }

        TryDeleteDirectory(TempExtractedRoot);
        Directory.CreateDirectory(TempExtractedRoot);
        ExtractZipSafely(TempBundleFile, TempExtractedRoot);
        File.WriteAllText(marker, bundle.Md5);
        onProgress?.Invoke(95);

        return TempExtractedRoot;
    }

    // ==================== 安装 / 更新 ====================

    /// <summary>
    /// 从仓库安装或更新一个插件：整包下到临时目录并校验 → 从解压结果复制进 .wxd-work\plugins。
    /// 已加载的插件不会在运行期替换，而是把新版本复制到暂存目录并登记待生效。
    /// </summary>
    public async Task<StoreOperationResult> InstallAsync(
        CatalogIndex index,
        CatalogEntry entry,
        StoreSource source,
        Action<int>? onProgress = null,
        CancellationToken ct = default)
    {
        if (index == null || entry == null) return StoreOperationResult.Fail("没有选中插件");
        if (!IsSafeId(entry.Id)) return StoreOperationResult.Fail($"插件 Id 不合法：{entry.Id}");
        if (entry.ApiVersion > PluginApi.Version)
            return StoreOperationResult.Fail(
                $"「{entry.Name}」要求契约 v{entry.ApiVersion}，当前主程序只支持到 v{PluginApi.Version}，请先升级主程序");

        string? stage = null;
        bool keepStaging = false;

        try
        {
            onProgress?.Invoke(0);
            string extracted = await EnsureBundleAsync(index, source, onProgress, ct).ConfigureAwait(false);

            // 索引里的目录名只能是单层目录名：带分隔符或 .. 就可能指到解压目录之外
            string dirInBundle = entry.ResolvePath();
            if (!IsSafeDirName(dirInBundle))
                return StoreOperationResult.Fail($"索引里的插件目录名不合法：{dirInBundle}");

            string pluginDir = Path.Combine(extracted, dirInBundle);
            if (!File.Exists(Path.Combine(pluginDir, "plugin.json")))
                return StoreOperationResult.Fail($"整包里找不到插件目录：{dirInBundle}");

            var manifest = ReadManifest(pluginDir);
            if (manifest == null) return StoreOperationResult.Fail("插件包里的 plugin.json 解析失败");
            if (!string.Equals(manifest.Id, entry.Id, StringComparison.OrdinalIgnoreCase))
                return StoreOperationResult.Fail($"插件包里的 Id（{manifest.Id}）与索引记录（{entry.Id}）不一致，已取消安装");
            if (manifest.ApiVersion > PluginApi.Version)
                return StoreOperationResult.Fail($"插件包要求契约 v{manifest.ApiVersion}，当前主程序只支持到 v{PluginApi.Version}");
            if (string.IsNullOrWhiteSpace(manifest.EntryAssembly)
                || !File.Exists(Path.Combine(pluginDir, manifest.EntryAssembly)))
                return StoreOperationResult.Fail($"插件包里的入口程序集不存在：{manifest.EntryAssembly}");

            string targetDir = ResolveTargetDir(entry.Id);
            string dirName = Path.GetFileName(targetDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            if (IsLoadedThisSession(entry.Id))
            {
                // 程序集被进程占用，删不掉也换不掉：复制到暂存目录，登记待生效，下次启动、加载插件之前应用
                Directory.CreateDirectory(StagingRoot);
                stage = Path.Combine(StagingRoot, entry.Id + "-" + Guid.NewGuid().ToString("N"));
                CopyDirectory(pluginDir, stage);
                keepStaging = true;

                AddPending(new PendingOp
                {
                    Id = entry.Id,
                    Op = "update",
                    StagingDir = stage,
                    DirName = dirName,
                    Version = entry.Version,
                    Source = source.Name,
                    Sha256 = index.Bundle?.Sha256 ?? "",
                    CreatedAt = Now,
                });

                onProgress?.Invoke(100);
                PluginLog.Write($"已下载 {entry.Id} v{entry.Version}，登记为待生效更新");
                PublishKnownUpdates();
                return StoreOperationResult.Success(
                    $"「{entry.Name}」v{entry.Version} 已下载并校验通过，重启后生效（插件本次启动已加载，不能运行期替换）");
            }

            Directory.CreateDirectory(PluginHost.PluginsRoot);
            if (Directory.Exists(targetDir)) BackupDirectory(targetDir, entry.Id);
            CopyDirectory(pluginDir, targetDir);

            SaveRecord(entry.Id, new InstallRecord
            {
                Version = entry.Version,
                Source = source.Name,
                Sha256 = index.Bundle?.Sha256 ?? "",
                InstalledAt = Now,
            });

            onProgress?.Invoke(100);
            PluginLog.Write($"已安装 {entry.Id} v{entry.Version}（{source.Name}）");
            PublishKnownUpdates();
            return StoreOperationResult.Success($"「{entry.Name}」v{entry.Version} 安装完成，重启后生效");
        }
        catch (OperationCanceledException)
        {
            return StoreOperationResult.Fail("安装已取消");
        }
        catch (Exception ex)
        {
            PluginLog.Write($"安装 {entry.Id} 失败：{ex}");
            return StoreOperationResult.Fail("安装失败：" + ex.Message);
        }
        finally
        {
            // 待生效的暂存目录要留着；其余情况（成功搬走或中途失败）一律清掉
            if (stage != null && !keepStaging) TryDeleteDirectory(stage);
        }
    }

    /// <summary>卸载插件。已加载的插件登记为待生效，重启后删除。</summary>
    public StoreOperationResult Uninstall(string id)
    {
        if (!IsSafeId(id)) return StoreOperationResult.Fail($"插件 Id 不合法：{id}");

        var existing = PluginHost.Instance.Snapshot()
            .FirstOrDefault(r => string.Equals(r.Manifest?.Id, id, StringComparison.OrdinalIgnoreCase));
        if (existing == null) return StoreOperationResult.Fail("这个插件没有安装");

        if (existing.Manifest?.Required == true)
            return StoreOperationResult.Fail($"「{existing.DisplayName}」是基础组件，随主程序附带，不可卸载（可以更新）");

        string dir = Path.GetFullPath(existing.Directory);
        string root = Path.GetFullPath(PluginHost.PluginsRoot);
        if (!dir.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            return StoreOperationResult.Fail("只能卸载插件目录内的插件");

        string dirName = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        if (IsLoadedThisSession(id))
        {
            AddPending(new PendingOp { Id = id, Op = "uninstall", DirName = dirName, CreatedAt = Now });
            PluginLog.Write($"已登记卸载 {id}（本次启动已加载）");
            PublishKnownUpdates();
            return StoreOperationResult.Success($"已登记卸载「{existing.DisplayName}」，重启后生效（插件本次启动已加载）");
        }

        try
        {
            Directory.Delete(dir, recursive: true);
            RemoveRecord(id);
            PluginStateStore.SetEnabled(id, true);
            PluginLog.Write($"已卸载 {id}");
            PublishKnownUpdates();
            return StoreOperationResult.Success($"已卸载「{existing.DisplayName}」");
        }
        catch (Exception ex)
        {
            PluginLog.Write($"卸载 {id} 失败：{ex.Message}");
            return StoreOperationResult.Fail("卸载失败：" + ex.Message);
        }
    }

    /// <summary>导入本地插件目录：整目录复制进插件根目录，重启后生效。</summary>
    public StoreOperationResult ImportLocal(string sourceDir)
    {
        try
        {
            if (!File.Exists(Path.Combine(sourceDir, "plugin.json")))
                return StoreOperationResult.Fail("所选目录里没有 plugin.json，不是有效的插件目录");

            var manifest = ReadManifest(sourceDir);
            if (manifest == null || string.IsNullOrWhiteSpace(manifest.Id))
                return StoreOperationResult.Fail("plugin.json 解析失败或缺少 id");
            if (manifest.ApiVersion > PluginApi.Version)
                return StoreOperationResult.Fail(
                    $"插件要求契约 v{manifest.ApiVersion}，当前主程序只支持到 v{PluginApi.Version}，请先升级主程序");

            string name = Path.GetFileName(sourceDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!IsSafeDirName(name)) return StoreOperationResult.Fail($"插件目录名不合法：{name}");

            string target = Path.Combine(PluginHost.PluginsRoot, name);
            if (Directory.Exists(target)) return StoreOperationResult.Fail($"插件目录已存在：{target}");

            Directory.CreateDirectory(PluginHost.PluginsRoot);
            CopyDirectory(sourceDir, target);
            PluginLog.Write($"已导入本地插件 {manifest.Id}（{target}）");
            return StoreOperationResult.Success($"已导入「{manifest.Name}」，重启后生效");
        }
        catch (Exception ex)
        {
            PluginLog.Write($"导入本地插件失败：{ex}");
            return StoreOperationResult.Fail("导入失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 旧版本把插件放在程序目录的 plugins\ 下；现在统一放 .wxd-work\plugins\。
    /// 升级后第一次启动把还没搬过去的插件复制过来，已有的不动（用户可能刚更新过）。
    /// </summary>
    public void MigrateLegacyPlugins()
    {
        try
        {
            string legacy = Path.Combine(AppContext.BaseDirectory, "plugins");
            if (!Directory.Exists(legacy)) return;

            Directory.CreateDirectory(PluginHost.PluginsRoot);
            foreach (string dir in Directory.GetDirectories(legacy))
            {
                if (!File.Exists(Path.Combine(dir, "plugin.json"))) continue;

                string name = Path.GetFileName(dir);
                string target = Path.Combine(PluginHost.PluginsRoot, name);
                if (Directory.Exists(target)) continue;

                CopyDirectory(dir, target);
                PluginLog.Write($"已从旧 plugins/ 迁移插件：{name}");
            }
        }
        catch (Exception ex)
        {
            PluginLog.Write("迁移旧插件目录失败：" + ex.Message);
        }
    }

    // ==================== 待生效操作 ====================

    /// <summary>
    /// 启动时、插件加载之前调用：把上次登记的更新与卸载落到磁盘。
    /// 此刻插件程序集还没被加载，目录可以自由替换与删除。
    /// </summary>
    public void ApplyPending()
    {
        if (_pending.Items.Count == 0) return;

        var remaining = new List<PendingOp>();
        foreach (var op in _pending.Items.ToList())
        {
            bool ok;
            try
            {
                ok = op.Op switch
                {
                    "update" => ApplyPendingUpdate(op),
                    "uninstall" => ApplyPendingUninstall(op),
                    _ => true,
                };
            }
            catch (Exception ex)
            {
                PluginLog.Write($"应用待生效操作失败 {op.Id}/{op.Op}：{ex}");
                ok = false;
            }

            if (!ok) remaining.Add(op);
        }

        lock (_lock)
        {
            _pending.Items = remaining;
            SavePending();
        }

        CleanStagingRoot(remaining);
    }

    private bool ApplyPendingUpdate(PendingOp op)
    {
        if (!IsSafeId(op.Id) || !IsSafeDirName(op.DirName))
        {
            PluginLog.Write($"待生效更新的 Id 或目录名不合法，已跳过：{op.Id}/{op.DirName}");
            return true; // 永远修不好的记录直接丢掉，别每次启动都重试
        }

        string stage = op.StagingDir;
        if (string.IsNullOrWhiteSpace(stage) || !Directory.Exists(stage) || !File.Exists(Path.Combine(stage, "plugin.json")))
        {
            PluginLog.Write($"待生效更新缺少暂存目录，已跳过：{op.Id}");
            return true;
        }

        string target = Path.Combine(PluginHost.PluginsRoot, op.DirName);
        Directory.CreateDirectory(PluginHost.PluginsRoot);
        if (Directory.Exists(target)) BackupDirectory(target, op.Id);
        Directory.Move(stage, target);

        SaveRecord(op.Id, new InstallRecord
        {
            Version = op.Version,
            Source = op.Source,
            Sha256 = op.Sha256,
            InstalledAt = Now,
        });

        PluginLog.Write($"已应用更新 {op.Id} v{op.Version}");
        return true;
    }

    private bool ApplyPendingUninstall(PendingOp op)
    {
        if (!IsSafeDirName(op.DirName))
        {
            PluginLog.Write($"待生效卸载的目录名不合法，已跳过：{op.DirName}");
            return true;
        }

        string target = Path.Combine(PluginHost.PluginsRoot, op.DirName);
        if (Directory.Exists(target))
        {
            try { Directory.Delete(target, recursive: true); }
            catch (Exception ex)
            {
                PluginLog.Write($"删除插件目录失败 {target}：{ex.Message}");
                return false;
            }
        }

        RemoveRecord(op.Id);
        PluginStateStore.SetEnabled(op.Id, true);
        PluginLog.Write($"已应用卸载 {op.Id}");
        return true;
    }

    private bool HasPending(string id, string op)
        => _pending.Items.Any(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)
                                   && string.Equals(p.Op, op, StringComparison.OrdinalIgnoreCase));

    public PendingOp? FindPending(string id)
        => _pending.Items.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>自检用：丢弃全部待生效记录并清掉暂存目录。</summary>
    internal void ResetPendingForSelfTest()
    {
        lock (_lock)
        {
            _pending.Items.Clear();
            SavePending();
        }
        CleanStagingRoot(Array.Empty<PendingOp>());
    }

    private void AddPending(PendingOp op)
    {
        var staleDirs = new List<string>();
        lock (_lock)
        {
            // 同一个插件重复登记（用户连点两次「更新」）：旧的暂存目录要一并清掉，否则永远留在 plugin-stage
            foreach (var old in _pending.Items)
            {
                if (!string.Equals(old.Id, op.Id, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrEmpty(old.StagingDir)
                    && !string.Equals(old.StagingDir, op.StagingDir, StringComparison.OrdinalIgnoreCase))
                    staleDirs.Add(old.StagingDir);
            }
            _pending.Items.RemoveAll(p => string.Equals(p.Id, op.Id, StringComparison.OrdinalIgnoreCase));
            _pending.Items.Add(op);
            SavePending();
        }
        foreach (string dir in staleDirs) TryDeleteDirectory(dir);
    }

    // ==================== 静默更新检查 ====================

    /// <summary>
    /// 启动后延迟触发一次：每次启动都拉一次索引刷新主界面「插件商店」的更新角标；
    /// 跨天第一次发现更新（且没被跳过）才弹三按钮提示窗（立即更新 / 跳过此版本 / 取消）。
    /// 必须在 UI 线程调用；任何失败都静默，不阻塞启动。
    /// </summary>
    public async Task CheckSilentAsync()
    {
        try
        {
            if (!_config.CheckOnStartup) return;
            bool firstToday = !(DateTime.TryParse(_config.LastCheckTime, out var last) && last.Date == DateTime.Now.Date);

            // 检查时间放在拉取之前：拉不到也不至于每次启动都重试一整轮
            if (firstToday)
            {
                lock (_lock)
                {
                    _config.LastCheckTime = Now;
                    SaveConfig();
                }
            }

            // FetchCatalogAsync 成功后会把可更新列表推到 UpdateCount/UpdatesChanged，主界面角标随之出现
            var fetched = await FetchCatalogAsync().ConfigureAwait(true);
            if (!fetched.Ok || !firstToday) return;

            var updates = FindUpdates(fetched)
                .Where(u => !IsSkipped(u.Entry.Id, u.Entry.Version))
                .ToList();
            if (updates.Count == 0) return;

            var window = new PluginUpdateNotifyWindow(updates);
            window.ShowDialog();
        }
        catch (Exception ex)
        {
            PluginLog.Write("静默检查插件更新失败：" + ex.Message);
        }
    }

    // ==================== 重启 ====================

    /// <summary>
    /// 待生效的更新/卸载要重启才生效：写一个「等旧进程真正退出后再启动」的批处理，再走正常退出流程让插件落盘。
    ///
    /// 单实例锁是 .wxd-work/app.lock 上的独占句柄，旧进程没退出时新实例会被挡住——而且它不弹提示，
    /// 是发信号让已有实例显示窗口后自己悄悄退出，表现出来就是「点了重启，窗口关了，程序没起来」。
    /// 所以这里不能靠固定等几秒（关插件窗口 + 落盘常常超过 3 秒），必须按 PID 轮询到旧进程真的没了再启动。
    ///
    /// 另：批处理必须写**无 BOM** 的 ASCII——带 BOM 时 cmd 会把首行解析成乱码命令，
    /// 早先那版就是 UTF-8 带 BOM + 固定等 3 秒，脚本没跑完就随进程一起没了。
    /// </summary>
    public void RestartApp()
    {
        string bat;
        try
        {
            string exe = Environment.ProcessPath ?? "";
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            {
                PluginLog.Write("重启失败：取不到当前进程路径");
                return;
            }

            int pid = Environment.ProcessId;
            string procName = Path.GetFileNameWithoutExtension(exe);

            bat = Path.Combine(Path.GetTempPath(), $"wxd_plugin_restart_{Guid.NewGuid():N}.bat");
            var content = new StringBuilder();
            content.AppendLine("@echo off");
            content.AppendLine("set tries=0");
            content.AppendLine(":wait");
            // 进程还在就继续等；进程没了（tasklist 只回一句 INFO: No tasks...）就跳去启动。
            // tasklist / find 必须写死系统目录：PATH 里常有同名程序（Git Bash 的 find、某些工具的 tasklist），
            // 被劫持后 errorlevel 会一直是「没找到」，脚本就会在旧进程还没退出时抢跑。
            content.AppendLine($"\"%SystemRoot%\\System32\\tasklist.exe\" /fi \"PID eq {pid}\" /nh | \"%SystemRoot%\\System32\\find.exe\" /i \"{procName}\" > nul");
            content.AppendLine("if errorlevel 1 goto launch");
            content.AppendLine("set /a tries=%tries%+1");
            content.AppendLine("if %tries% geq 90 goto launch");
            content.AppendLine("ping 127.0.0.1 -n 2 > nul");
            content.AppendLine("goto wait");
            content.AppendLine(":launch");
            // 进程刚退出时句柄可能还没完全释放，再垫一秒
            content.AppendLine("ping 127.0.0.1 -n 2 > nul");
            content.AppendLine($"start \"\" \"{exe.Replace("%", "%%")}\"");
            content.AppendLine("del /f /q \"%~f0\" > nul 2>&1");
            content.AppendLine("exit /b 0");
            File.WriteAllText(bat, content.ToString(), new UTF8Encoding(false));

            Process.Start(new ProcessStartInfo
            {
                FileName = bat,
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            PluginLog.Write($"已启动重启脚本（等待旧进程 {pid} 退出）：{bat}");
        }
        catch (Exception ex)
        {
            PluginLog.Write("重启失败：" + ex.Message);
            return;
        }

        if (Application.Current?.MainWindow is MainWindow main) main.AllowExit();
        Application.Current?.Shutdown();

        // 兜底：窗口没能在几秒内收干净就强退，否则新实例会一直撞上单实例锁
        _ = Task.Run(async () =>
        {
            await Task.Delay(8000).ConfigureAwait(false);
            Environment.Exit(0);
        });
    }

    // ==================== 记录读写 ====================

    public InstallRecord? FindRecord(string id)
        => _records.Installed.TryGetValue(KeyOf(id), out var record) ? record : null;

    private void SaveRecord(string id, InstallRecord record)
    {
        lock (_lock)
        {
            _records.Installed[KeyOf(id)] = record;
            SaveRecords();
        }
    }

    private void RemoveRecord(string id)
    {
        lock (_lock)
        {
            if (_records.Installed.Remove(KeyOf(id))) SaveRecords();
        }
    }

    private static string KeyOf(string id) => id.ToLowerInvariant();

    private void SaveConfig() => SaveJson(ConfigPath, _config);

    private void SaveRecords() => SaveJson(RecordsPath, _records);

    private void SavePending() => SaveJson(PendingPath, _pending);

    private static T LoadJson<T>(string path, Func<T> fallback) where T : class
    {
        try
        {
            if (!File.Exists(path)) return fallback();
            var value = JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions);
            return value ?? fallback();
        }
        catch (Exception ex)
        {
            // 读失败按"没有配置"处理：商店不能被一份坏文件挡住
            PluginLog.Write($"读 {Path.GetFileName(path)} 失败：{ex.Message}");
            return fallback();
        }
    }

    private static void SaveJson<T>(string path, T value)
    {
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(value, JsonOptions);
            if (!AtomicFileWriter.TryWriteAllText(path, json, out string error))
                PluginLog.Write($"写 {Path.GetFileName(path)} 失败：{error}");
        }
        catch (Exception ex)
        {
            PluginLog.Write($"写 {Path.GetFileName(path)} 异常：{ex.Message}");
        }
    }

    // ==================== 磁盘工具 ====================

    private static bool IsLoadedThisSession(string id)
        => PluginHost.Instance.Results.Any(r => r.IsLoaded
                                               && string.Equals(r.Manifest?.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>已装插件的目录：沿用磁盘上已有的目录名（导入的插件目录名未必等于 Id），否则用 Id。</summary>
    private static string ResolveTargetDir(string id)
    {
        var existing = PluginHost.Instance.Snapshot()
            .FirstOrDefault(r => string.Equals(r.Manifest?.Id, id, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            string full = Path.GetFullPath(existing.Directory);
            string root = Path.GetFullPath(PluginHost.PluginsRoot);
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return full;
        }
        return Path.Combine(PluginHost.PluginsRoot, id);
    }

    private static void BackupDirectory(string dir, string id)
    {
        try
        {
            Directory.CreateDirectory(BackupRoot);
            string dest = Path.Combine(BackupRoot, $"{id}.{DateTime.Now:yyyyMMdd_HHmmss}");
            Directory.Move(dir, dest);
            PruneBackups(id);
        }
        catch (Exception ex)
        {
            PluginLog.Write($"备份 {dir} 失败：{ex.Message}");
        }
    }

    /// <summary>每个插件只留最近 3 份备份，别让 .wxd-work 无限膨胀。</summary>
    private static void PruneBackups(string id)
    {
        try
        {
            var old = Directory.GetDirectories(BackupRoot, id + ".*")
                .OrderByDescending(d => d, StringComparer.Ordinal)
                .Skip(3)
                .ToList();
            foreach (string dir in old) TryDeleteDirectory(dir);
        }
        catch { }
    }

    /// <summary>解压到目标目录，逐条挡住越界路径（zip slip）。</summary>
    private static void ExtractZipSafely(string zipPath, string destDir)
    {
        string root = Path.GetFullPath(destDir);
        if (!root.EndsWith(Path.DirectorySeparatorChar)) root += Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            string target = Path.GetFullPath(Path.Combine(destDir, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"插件整包内含越界路径：{entry.FullName}");

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(target); // 纯目录条目
                continue;
            }

            string? parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static PluginManifest? ReadManifest(string dir)
    {
        try
        {
            string path = Path.Combine(dir, "plugin.json");
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(path), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        foreach (string dir in Directory.GetDirectories(source))
            CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
    }

    private static void TryDeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch { }
    }

    private static void TryDeleteFile(string file)
    {
        try
        {
            if (File.Exists(file)) File.Delete(file);
        }
        catch { }
    }

    /// <summary>清掉暂存根目录里没被待生效操作引用的残渣。</summary>
    private static void CleanStagingRoot(IEnumerable<PendingOp> remaining)
    {
        try
        {
            if (!Directory.Exists(StagingRoot)) return;

            var keep = remaining
                .Where(p => !string.IsNullOrWhiteSpace(p.StagingDir))
                .Select(p => Path.GetFullPath(p.StagingDir))
                .ToList();

            foreach (string dir in Directory.GetDirectories(StagingRoot))
            {
                string full = Path.GetFullPath(dir);
                bool referenced = keep.Any(k => k.StartsWith(full, StringComparison.OrdinalIgnoreCase));
                if (!referenced) TryDeleteDirectory(dir);
            }
        }
        catch { }
    }

    private static bool IsSafeId(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        if (id.Contains('\\') || id.Contains('/') || id.Contains("..")) return false;
        foreach (char c in Path.GetInvalidFileNameChars())
            if (id.Contains(c)) return false;
        return true;
    }

    private static bool IsSafeDirName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.Contains('\\') || name.Contains('/') || name.Contains("..")) return false;
        if (name == "." || name == "..") return false;
        foreach (char c in Path.GetInvalidFileNameChars())
            if (name.Contains(c)) return false;
        return true;
    }
}
