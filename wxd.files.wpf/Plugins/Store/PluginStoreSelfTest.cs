using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace wxd.files.wpf.Plugins.Store;

/// <summary>
/// 插件商店端到端自检：<c>--plugin-store-selftest [输出目录]</c>。
///
/// 会临时建 plugin-repo/、改写 plugins/ 下的样本插件，所以要在构建输出的临时副本里跑，
/// 不要直接在正式安装目录跑。跑完会清掉自己造出来的仓库与暂存目录。
///
/// 加 <c>--apply-pending</c> 则只模拟"下次启动"：应用待生效操作 → 加载插件 → 断言结果，
/// 用于验证「已加载插件的更新在重启后真正落地」这条链路。
/// </summary>
internal static class PluginStoreSelfTest
{
    public static async Task<int> RunAsync(string? outDir, bool applyPendingOnly = false)
    {
        var lines = new List<string>();
        int failures = 0;

        void Check(bool ok, string message)
        {
            lines.Add((ok ? "[通过] " : "[失败] ") + message);
            if (!ok) failures++;
        }

        void Skip(string message) => lines.Add("[跳过] " + message);

        string baseDir = AppContext.BaseDirectory;
        string repoDir = Path.Combine(baseDir, "plugin-repo");
        string pkgDir = Path.Combine(repoDir, "packages");
        string workDir = Path.Combine(baseDir, ".wxd-work", "plugin-selftest");

        if (applyPendingOnly)
        {
            var (applyLines, applyFailures) = RunApplyPending();
            lines.AddRange(applyLines);
            failures += applyFailures;
            return Finish(lines, failures, outDir);
        }

        try
        {
            Directory.CreateDirectory(pkgDir);
            Directory.CreateDirectory(workDir);

            string? sampleDir = FindSamplePlugin();
            if (sampleDir == null)
            {
                Skip("plugins/ 下没有带 plugin.json 的样本插件");
                return Finish(lines, failures, outDir);
            }

            string sampleId = ReadField(Path.Combine(sampleDir, "plugin.json"), "Id") ?? "";
            string dirName = Path.GetFileName(sampleDir);
            Check(!string.IsNullOrEmpty(sampleId), $"样本插件 Id 可读：{sampleId}");

            // ==================== 1. 打一个改过版本号的包 ====================
            const string newVersion = "9.9.9";
            string packSource = Path.Combine(workDir, "pack-src");
            DeleteDirectory(packSource);
            CopyDirectory(sampleDir, packSource);
            RewriteField(Path.Combine(packSource, "plugin.json"), "Version", newVersion);

            string zipPath = Path.Combine(pkgDir, sampleId + ".zip");
            if (File.Exists(zipPath)) File.Delete(zipPath);
            ZipFile.CreateFromDirectory(packSource, zipPath);

            string md5 = await PluginStoreClient.ComputeMd5Async(zipPath);
            string sha256 = PluginStoreClient.ComputeSha256(zipPath);

            // ==================== 2. 写索引 ====================
            var index = new CatalogIndex
            {
                GeneratedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Plugins =
                {
                    new CatalogEntry
                    {
                        Id = sampleId,
                        Name = "自检样本",
                        Version = newVersion,
                        Description = "插件商店自检用",
                        Author = "selftest",
                        Category = "自检",
                        Tags = new List<string> { "selftest" },
                        ApiVersion = PluginApi.Version,
                        DownloadUrl = "packages/" + sampleId + ".zip",
                        Md5 = md5,
                        Sha256 = sha256,
                        Size = new FileInfo(zipPath).Length,
                        UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd"),
                        ReleaseNotes = "自检包",
                    },
                },
            };

            File.WriteAllText(
                Path.Combine(repoDir, "catalog.json"),
                JsonSerializer.Serialize(index, new JsonSerializerOptions { WriteIndented = true }));

            // 只留本地源：自检不联网
            PluginStoreService.Instance.SetSources(new[] { PluginStoreClient.DefaultCatalogSource });

            // ==================== 3. 拉索引 ====================
            var fetched = await PluginStoreService.Instance.FetchCatalogAsync();
            Check(fetched.Ok, "本地仓库索引可拉取" + (fetched.Ok ? "" : "：" + string.Join("；", fetched.Errors)));
            if (!fetched.Ok) return Finish(lines, failures, outDir);

            Check(fetched.Index!.Plugins.Count == 1, "索引解析出 1 条");
            var entry = PluginStoreService.PickEntry(fetched.Index, sampleId);
            Check(entry != null && string.Equals(entry.Md5, md5, StringComparison.OrdinalIgnoreCase),
                "按 Id 取到条目且 MD5 与本地一致");

            // ==================== 4. 安装（此刻插件未加载 → 直接替换） ====================
            var install = await PluginStoreService.Instance.InstallAsync(entry!, fetched.Client!);
            Check(install.Ok, "安装成功：" + install.Message);

            string installedManifest = Path.Combine(PluginHost.PluginsRoot, dirName, "plugin.json");
            Check(File.Exists(installedManifest), "插件目录已就位");
            Check(ReadField(installedManifest, "Version") == newVersion, $"安装后的清单版本为 {newVersion}");
            Check(Directory.Exists(PluginStoreService.BackupRoot)
                  && Directory.GetDirectories(PluginStoreService.BackupRoot).Length > 0,
                "旧版本已备份到 .wxd-work/plugin-backup");

            // ==================== 5. 校验值不符 / 缺校验值必须拒绝 ====================
            var tampered = CopyEntry(entry!);
            tampered.Md5 = new string('0', 32);
            var tamperedResult = await PluginStoreService.Instance.InstallAsync(tampered, fetched.Client!);
            Check(!tamperedResult.Ok, "MD5 不一致时拒绝安装：" + tamperedResult.Message);

            var noMd5 = CopyEntry(entry!);
            noMd5.Md5 = "";
            var noMd5Result = await PluginStoreService.Instance.InstallAsync(noMd5, fetched.Client!);
            Check(!noMd5Result.Ok, "缺少 MD5 时拒绝安装：" + noMd5Result.Message);

            // ==================== 6. 包内越界路径（zip slip）必须拒绝 ====================
            string evilZip = Path.Combine(pkgDir, "evil.zip");
            if (File.Exists(evilZip)) File.Delete(evilZip);
            using (var archive = ZipFile.Open(evilZip, ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(archive.CreateEntry("../evil.txt").Open()))
                    writer.Write("boom");
                using (var writer = new StreamWriter(archive.CreateEntry("plugin.json").Open()))
                    writer.Write("{\"Id\":\"evil-plugin\",\"Name\":\"越界测试\",\"Version\":\"1.0.0\"," +
                                "\"EntryAssembly\":\"none.dll\",\"EntryType\":\"X\",\"ApiVersion\":1}");
            }

            var evilEntry = new CatalogEntry
            {
                Id = "evil-plugin",
                Name = "越界测试",
                Version = "1.0.0",
                ApiVersion = PluginApi.Version,
                DownloadUrl = "packages/evil.zip",
                Md5 = await PluginStoreClient.ComputeMd5Async(evilZip),
            };

            var evilResult = await PluginStoreService.Instance.InstallAsync(evilEntry, fetched.Client!);
            Check(!evilResult.Ok, "包内越界路径被拒绝：" + evilResult.Message);
            Check(!File.Exists(Path.Combine(PluginStoreService.StagingRoot, "evil.txt")),
                "越界文件没有写到暂存目录之外");
            Check(!File.Exists(Path.Combine(PluginHost.PluginsRoot, "evil.txt")),
                "越界文件没有写进 plugins/");

            // ==================== 7. 卸载 ====================
            var uninstall = PluginStoreService.Instance.Uninstall(sampleId);
            Check(uninstall.Ok, "卸载成功：" + uninstall.Message);
            Check(!Directory.Exists(Path.Combine(PluginHost.PluginsRoot, dirName)), "插件目录已删除");

            // ==================== 8. 已加载插件走待生效路径 ====================
            string? backup = Directory.Exists(PluginStoreService.BackupRoot)
                ? Directory.GetDirectories(PluginStoreService.BackupRoot, sampleId + ".*")
                    .OrderByDescending(d => d, StringComparer.Ordinal)
                    .FirstOrDefault()
                : null;

            if (backup == null)
            {
                Skip("没有可回滚的备份，跳过待生效路径检查");
            }
            else
            {
                CopyDirectory(backup, Path.Combine(PluginHost.PluginsRoot, dirName));
                PluginHost.Instance.LoadAll();

                bool loaded = PluginHost.Instance.Results.Any(r => r.IsLoaded
                    && string.Equals(r.Manifest?.Id, sampleId, StringComparison.OrdinalIgnoreCase));

                if (!loaded)
                {
                    Skip("样本插件未能加载，跳过待生效路径检查");
                }
                else
                {
                    var pendingResult = await PluginStoreService.Instance.InstallAsync(entry!, fetched.Client!);
                    Check(pendingResult.Ok, "已加载插件的更新被登记为待生效：" + pendingResult.Message);

                    var pending = PluginStoreService.Instance.FindPending(sampleId);
                    Check(pending != null && pending.Op == "update", "待生效记录已写入 plugin-pending.json");
                    Check(pending != null && Directory.Exists(pending.StagingDir), "暂存目录保留给下次启动");
                }
            }
        }
        catch (Exception ex)
        {
            Check(false, "自检异常：" + ex);
        }
        finally
        {
            try { PluginStoreService.Instance.ResetPendingForSelfTest(); } catch { }
            try { PluginStoreService.Instance.SetSources(Array.Empty<string>()); } catch { }
            DeleteDirectory(repoDir);
            DeleteDirectory(workDir);
        }

        return Finish(lines, failures, outDir);
    }

    private static int Finish(List<string> lines, int failures, string? outDir)
    {
        lines.Add($"插件商店自检完成：检查 {lines.Count(l => l.StartsWith('[') && !l.StartsWith("[跳过]"))} 项，失败 {failures} 项");
        string report = string.Join(Environment.NewLine, lines);
        Console.WriteLine(report);

        if (!string.IsNullOrEmpty(outDir))
        {
            try
            {
                Directory.CreateDirectory(outDir);
                File.WriteAllText(Path.Combine(outDir, "plugin-store-selftest.txt"), report, Encoding.UTF8);
            }
            catch { }
        }

        return failures == 0 ? 0 : 1;
    }

    // ==================== 小工具 ====================

    /// <summary>
    /// 模拟"下次启动"：先把待生效操作落到磁盘，再加载插件。
    /// 此刻插件程序集还没被加载，目录可以自由替换——这正是启动顺序里 ApplyPending 必须在 LoadAll 之前的原因。
    /// </summary>
    private static (List<string> Lines, int Failures) RunApplyPending()
    {
        var lines = new List<string>();
        int failures = 0;

        void Check(bool ok, string message)
        {
            lines.Add((ok ? "[通过] " : "[失败] ") + message);
            if (!ok) failures++;
        }

        var ops = PluginStoreService.Instance.Pending.ToList();
        Check(ops.Count > 0, $"启动时读到 {ops.Count} 条待生效记录");
        if (ops.Count == 0) return (lines, failures);

        var op = ops[0];
        PluginStoreService.Instance.ApplyPending();

        Check(PluginStoreService.Instance.Pending.Count == 0, "待生效记录已清空");

        string manifest = Path.Combine(PluginHost.PluginsRoot, op.DirName, "plugin.json");
        Check(File.Exists(manifest), $"插件目录存在：{op.DirName}");
        Check(ReadField(manifest, "Version") == op.Version, $"清单版本已更新为 {op.Version}");

        if (string.Equals(op.Op, "update", StringComparison.OrdinalIgnoreCase))
        {
            Check(Directory.Exists(PluginStoreService.BackupRoot)
                  && Directory.GetDirectories(PluginStoreService.BackupRoot, op.Id + ".*").Length > 0,
                "旧版本已备份");
        }

        // 更新后的包必须真的能加载，否则这次更新就是坏的
        PluginHost.Instance.LoadAll();
        bool loaded = PluginHost.Instance.Results.Any(r => r.IsLoaded
            && string.Equals(r.Manifest?.Id, op.Id, StringComparison.OrdinalIgnoreCase));
        Check(loaded, $"更新后的插件可正常加载：{op.Id}");

        return (lines, failures);
    }

    private static string? FindSamplePlugin()
    {
        if (!Directory.Exists(PluginHost.PluginsRoot)) return null;
        return Directory.GetDirectories(PluginHost.PluginsRoot)
            .FirstOrDefault(d => File.Exists(Path.Combine(d, "plugin.json")));
    }

    private static CatalogEntry CopyEntry(CatalogEntry entry) => new()
    {
        Id = entry.Id,
        Name = entry.Name,
        Version = entry.Version,
        Description = entry.Description,
        Author = entry.Author,
        Category = entry.Category,
        Tags = new List<string>(entry.Tags),
        ApiVersion = entry.ApiVersion,
        DownloadUrl = entry.DownloadUrl,
        Md5 = entry.Md5,
        Sha256 = entry.Sha256,
        Size = entry.Size,
        UpdatedAt = entry.UpdatedAt,
        ReleaseNotes = entry.ReleaseNotes,
        Homepage = entry.Homepage,
        IconUrl = entry.IconUrl,
    };

    private static string? ReadField(string manifestPath, string field)
    {
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(manifestPath))?.AsObject();
            if (root == null) return null;
            foreach (string key in new[] { field, field.ToLowerInvariant() })
                if (root.TryGetPropertyValue(key, out var node) && node != null)
                    return node.GetValue<string>();
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static void RewriteField(string manifestPath, string field, string value)
    {
        var root = JsonNode.Parse(File.ReadAllText(manifestPath))?.AsObject();
        if (root == null) return;

        string key = root.ContainsKey(field) ? field : field.ToLowerInvariant();
        root[key] = value;
        File.WriteAllText(manifestPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        foreach (string dir in Directory.GetDirectories(source))
            CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
    }

    private static void DeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch { }
    }
}
