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
/// 仓库形状是「一个 plugins.json + 一个 plugins.zip」：自检会临时造一个仓库（整包 + 索引），
/// 走一遍 下载 → 校验 → 解压到临时目录 → 复制进 .wxd-work\plugins 的完整链路。
/// 会临时改写 .wxd-work 下的插件目录与商店配置，所以要在构建输出的临时副本里跑，不要在正式安装目录跑。
///
/// 加 <c>--keep-pending</c> 则保留登记的待生效更新，之后再跑一次 <c>--plugin-store-selftest --apply-pending</c>
/// 模拟"下次启动"：应用待生效操作 → 加载插件 → 断言结果，验证「已加载插件的更新在重启后真正落地」。
/// </summary>
internal static class PluginStoreSelfTest
{
    public static async Task<int> RunAsync(string? outDir, bool applyPendingOnly = false, bool keepPending = false)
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
        string workDir = Path.Combine(baseDir, ".wxd-work", "plugin-selftest");
        string tempRoot = Path.Combine(workDir, "temp");

        if (applyPendingOnly)
        {
            var (applyLines, applyFailures) = RunApplyPending();
            lines.AddRange(applyLines);
            failures += applyFailures;
            return Finish(lines, failures, outDir);
        }

        // 样本插件现在都是基础组件（Required=true）：自检要跑卸载流程，得先把标记临时摘掉，结束时还原
        string? restoreManifest = null;
        bool restoreRequired = false;

        try
        {
            Directory.CreateDirectory(repoDir);
            Directory.CreateDirectory(workDir);

            // 自检不能碰真实临时目录里用户下载的整包与解压结果
            PluginStoreService.TempRootOverride = tempRoot;

            // ==================== 0. 随主程序附带的那份（local 源） ====================
            // 发布脚本会往程序目录放 plugins.json + plugins.zip；这里确认商店真的认得它们
            string localIndex = PluginStoreClient.LocalCatalogPath;
            string localBundle = Path.Combine(baseDir, PluginStoreClient.BundleAssetName);
            if (File.Exists(localIndex) && File.Exists(localBundle))
            {
                PluginStoreService.Instance.SetSources(new[] { "local" });
                var local = await PluginStoreService.Instance.FetchCatalogAsync();
                Check(local.Ok, "随包索引可作为本地源读取" + (local.Ok ? "" : "：" + string.Join("；", local.Errors)));
                if (local.Ok)
                {
                    string bundleUrl = new PluginStoreClient(local.Source!).ResolveBundleUrl(local.Index!);
                    Check(File.Exists(bundleUrl), $"本地源能解析到整包：{bundleUrl}");
                    Check(local.Index!.Bundle != null && PluginStoreClient.IsValidMd5(local.Index.Bundle.Md5),
                        "随包索引带有效的整包 MD5");
                }
            }
            else
            {
                Skip("程序目录没有 plugins.json / plugins.zip，跳过随包源检查");
            }

            string? sampleDir = FindSamplePlugin();
            if (sampleDir == null)
            {
                Skip(".wxd-work/plugins 下没有带 plugin.json 的样本插件");
                return Finish(lines, failures, outDir);
            }

            string sampleId = ReadField(Path.Combine(sampleDir, "plugin.json"), "Id") ?? "";
            string dirName = Path.GetFileName(sampleDir);
            Check(!string.IsNullOrEmpty(sampleId), $"样本插件 Id 可读：{sampleId}");

            // ==================== 0.5 基础组件：不可卸载 ====================
            string sampleManifest = Path.Combine(sampleDir, "plugin.json");
            restoreManifest = sampleManifest;
            restoreRequired = ReadBoolField(sampleManifest, "Required");

            RewriteBoolField(sampleManifest, "Required", true);
            var requiredUninstall = PluginStoreService.Instance.Uninstall(sampleId);
            Check(!requiredUninstall.Ok && requiredUninstall.Message.Contains("基础组件"),
                "基础组件不可卸载：" + requiredUninstall.Message);

            if (requiredUninstall.Ok)
            {
                // 样本目录已被删掉，后面每一步都会踩空：到此为止，别把连锁失败也算进报告
                Check(false, "基础组件判定未生效，样本插件已被卸载，后续用例无法继续");
                return Finish(lines, failures, outDir);
            }

            // 后续用例要跑真实的卸载与更新流程，标记先摘掉
            RewriteBoolField(sampleManifest, "Required", false);

            // ==================== 1. 打整包：包内一层目录就是一个插件 ====================
            const string newVersion = "9.9.9";
            string packSource = Path.Combine(workDir, "pack-src");
            DeleteDirectory(packSource);
            string packPluginDir = Path.Combine(packSource, dirName);
            CopyDirectory(sampleDir, packPluginDir);
            RewriteField(Path.Combine(packPluginDir, "plugin.json"), "Version", newVersion);

            string zipPath = Path.Combine(repoDir, PluginStoreClient.BundleAssetName);
            if (File.Exists(zipPath)) File.Delete(zipPath);
            ZipFile.CreateFromDirectory(packSource, zipPath);

            string md5 = await PluginStoreClient.ComputeMd5Async(zipPath);
            string sha256 = PluginStoreClient.ComputeSha256(zipPath);

            // ==================== 2. 写索引 ====================
            var index = new CatalogIndex
            {
                GeneratedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Bundle = new BundleInfo
                {
                    File = PluginStoreClient.BundleAssetName,
                    Md5 = md5,
                    Sha256 = sha256,
                    Size = new FileInfo(zipPath).Length,
                    Version = newVersion,
                    UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                },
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
                        Path = dirName,
                        UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd"),
                        ReleaseNotes = "自检包",
                    },
                },
            };

            string indexPath = Path.Combine(repoDir, PluginStoreClient.CatalogAssetName);
            File.WriteAllText(
                indexPath,
                JsonSerializer.Serialize(index, new JsonSerializerOptions { WriteIndented = true }));

            // 只留本地源：自检不联网
            PluginStoreService.Instance.SetSources(new[] { indexPath });

            // ==================== 3. 拉索引 ====================
            int updateEvents = 0;
            void OnUpdatesChanged() => updateEvents++;
            PluginStoreService.Instance.UpdatesChanged += OnUpdatesChanged;
            CatalogFetchResult fetched;
            try
            {
                fetched = await PluginStoreService.Instance.FetchCatalogAsync();
            }
            finally
            {
                PluginStoreService.Instance.UpdatesChanged -= OnUpdatesChanged;
            }
            Check(fetched.Ok, "本地仓库索引可拉取" + (fetched.Ok ? "" : "：" + string.Join("；", fetched.Errors)));
            if (!fetched.Ok) return Finish(lines, failures, outDir);

            // 主界面「插件商店」角标的数据源：拉到索引后应算出 1 个可更新，并通知订阅方
            Check(PluginStoreService.Instance.UpdateCount == 1,
                $"拉到索引后可更新数量为 1（实际 {PluginStoreService.Instance.UpdateCount}）");
            Check(updateEvents > 0, $"可更新变化事件已触发（{updateEvents} 次）");

            Check(fetched.Index!.Plugins.Count == 1, "索引解析出 1 条");
            Check(fetched.Index.Bundle != null
                  && string.Equals(fetched.Index.Bundle.Md5, md5, StringComparison.OrdinalIgnoreCase),
                "索引里的整包 MD5 与本地整包一致");

            var entry = PluginStoreService.PickEntry(fetched.Index, sampleId);
            Check(entry != null && entry.ResolvePath() == dirName, $"按 Id 取到条目且包内目录名为 {dirName}");
            if (entry == null) return Finish(lines, failures, outDir);

            // ==================== 4. 安装（此刻插件未加载 → 直接替换） ====================
            var install = await PluginStoreService.Instance.InstallAsync(fetched.Index, entry, fetched.Source!);
            Check(install.Ok, "安装成功：" + install.Message);

            Check(File.Exists(PluginStoreService.TempBundleFile), "整包已下载到临时目录");
            Check(Directory.Exists(Path.Combine(PluginStoreService.TempExtractedRoot, dirName)),
                "整包已解压到临时目录");

            string? installedDir = FindInstalledDir(sampleId);
            Check(installedDir != null, "插件目录已就位（.wxd-work/plugins）");
            Check(installedDir != null
                  && ReadField(Path.Combine(installedDir, "plugin.json"), "Version") == newVersion,
                $"安装后的清单版本为 {newVersion}");
            Check(Directory.Exists(PluginStoreService.BackupRoot)
                  && Directory.GetDirectories(PluginStoreService.BackupRoot).Length > 0,
                "旧版本已备份到 .wxd-work/plugin-backup");
            Check(PluginStoreService.Instance.FindRecord(sampleId) != null, "安装记录已写入");

            // ==================== 4.1 进度回调来自后台线程（UI 调用方必须自己切回去） ====================
            // 服务内部全程 ConfigureAwait(false)，95 / 100 这两次回调必然落在线程池线程上。
            // 商店窗口曾经在这里直接读 IsLoaded，导致整次安装被判失败——这条用例把契约钉住。
            int callerThreadId = Environment.CurrentManagedThreadId;
            var progressValues = new List<int>();
            var progressThreads = new HashSet<int>();
            Exception? progressError = null;
            var withProgress = await PluginStoreService.Instance.InstallAsync(fetched.Index, entry, fetched.Source!, p =>
            {
                try
                {
                    progressValues.Add(p);
                    progressThreads.Add(Environment.CurrentManagedThreadId);
                }
                catch (Exception ex)
                {
                    progressError = ex;
                }
            });
            Check(withProgress.Ok, "带进度回调安装成功：" + withProgress.Message);
            Check(progressError == null, "进度回调未抛异常" + (progressError == null ? "" : "：" + progressError.Message));
            Check(progressValues.Count > 0, $"进度回调被调用 {progressValues.Count} 次");
            Check(progressThreads.Any(id => id != callerThreadId),
                "进度回调来自非调用线程——UI 调用方必须先切回 UI 线程再碰界面成员");

            // ==================== 5. 整包校验值不符 / 缺校验值必须拒绝 ====================
            var tampered = CopyIndex(fetched.Index);
            tampered.Bundle!.Md5 = new string('0', 32);
            var tamperedResult = await PluginStoreService.Instance.InstallAsync(tampered, entry, fetched.Source!);
            Check(!tamperedResult.Ok, "整包 MD5 不一致时拒绝安装：" + tamperedResult.Message);

            var noMd5 = CopyIndex(fetched.Index);
            noMd5.Bundle!.Md5 = "";
            var noMd5Result = await PluginStoreService.Instance.InstallAsync(noMd5, entry, fetched.Source!);
            Check(!noMd5Result.Ok, "缺少整包 MD5 时拒绝安装：" + noMd5Result.Message);

            // ==================== 6. 索引里的越界目录名必须拒绝 ====================
            var badPathEntry = CopyEntry(entry);
            badPathEntry.Path = "..";
            var badPathResult = await PluginStoreService.Instance.InstallAsync(fetched.Index, badPathEntry, fetched.Source!);
            Check(!badPathResult.Ok, "索引里越界的插件目录名被拒绝：" + badPathResult.Message);

            // ==================== 7. 整包内越界路径（zip slip）必须拒绝 ====================
            string evilZip = Path.Combine(repoDir, "evil.zip");
            if (File.Exists(evilZip)) File.Delete(evilZip);
            using (var archive = ZipFile.Open(evilZip, ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(archive.CreateEntry("../evil.txt").Open()))
                    writer.Write("boom");
                using (var writer = new StreamWriter(archive.CreateEntry("evil-plugin/plugin.json").Open()))
                    writer.Write("{\"Id\":\"evil-plugin\",\"Name\":\"越界测试\",\"Version\":\"1.0.0\"," +
                                "\"EntryAssembly\":\"none.dll\",\"EntryType\":\"X\",\"ApiVersion\":1}");
            }

            var evilIndex = new CatalogIndex
            {
                Bundle = new BundleInfo
                {
                    File = "evil.zip",
                    Md5 = await PluginStoreClient.ComputeMd5Async(evilZip),
                },
                Plugins =
                {
                    new CatalogEntry
                    {
                        Id = "evil-plugin",
                        Name = "越界测试",
                        Version = "1.0.0",
                        Path = "evil-plugin",
                        ApiVersion = PluginApi.Version,
                    },
                },
            };

            var evilResult = await PluginStoreService.Instance.InstallAsync(evilIndex, evilIndex.Plugins[0], fetched.Source!);
            Check(!evilResult.Ok, "整包内越界路径被拒绝：" + evilResult.Message);

            string escaped = Path.GetFullPath(Path.Combine(PluginStoreService.TempExtractedRoot, "..", "evil.txt"));
            Check(!File.Exists(escaped), "越界文件没有写到解压目录之外");
            Check(!File.Exists(Path.Combine(PluginHost.PluginsRoot, "evil.txt")), "越界文件没有写进插件目录");

            // ==================== 8. 卸载 ====================
            var uninstall = PluginStoreService.Instance.Uninstall(sampleId);
            Check(uninstall.Ok, "卸载成功：" + uninstall.Message);
            Check(installedDir == null || !Directory.Exists(installedDir), "插件目录已删除");

            // ==================== 9. 已加载插件走待生效路径 ====================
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
                string restoreDir = Path.Combine(PluginHost.PluginsRoot, dirName);
                CopyDirectory(backup, restoreDir);
                PluginHost.Instance.LoadAll();

                bool loaded = PluginHost.Instance.Results.Any(r => r.IsLoaded
                    && string.Equals(r.Manifest?.Id, sampleId, StringComparison.OrdinalIgnoreCase));

                if (!loaded)
                {
                    Skip("样本插件未能加载，跳过待生效路径检查");
                }
                else
                {
                    var pendingResult = await PluginStoreService.Instance.InstallAsync(fetched.Index, entry, fetched.Source!);
                    Check(pendingResult.Ok, "已加载插件的更新被登记为待生效：" + pendingResult.Message);
                    Check(PluginStoreService.Instance.UpdateCount == 0,
                        $"更新已下载待重启后可更新数量归零（实际 {PluginStoreService.Instance.UpdateCount}）");

                    var pending = PluginStoreService.Instance.FindPending(sampleId);
                    Check(pending != null && pending.Op == "update", "待生效记录已写入 plugin-pending.json");
                    Check(pending != null && Directory.Exists(pending.StagingDir), "暂存目录保留给下次启动");
                    Check(pending != null
                          && Path.GetFullPath(pending.StagingDir)
                              .StartsWith(Path.GetFullPath(PluginStoreService.StagingRoot), StringComparison.OrdinalIgnoreCase),
                        "暂存目录在 .wxd-work 下（不依赖会被系统清理的临时目录）");

                    if (keepPending) lines.Add("[提示] 已保留待生效记录：再跑一次 --plugin-store-selftest --apply-pending 验证重启落地");
                }
            }
        }
        catch (Exception ex)
        {
            Check(false, "自检异常：" + ex);
        }
        finally
        {
            if (restoreManifest != null)
            {
                try { RewriteBoolField(restoreManifest, "Required", restoreRequired); } catch { }
            }
            if (!keepPending)
            {
                try { PluginStoreService.Instance.ResetPendingForSelfTest(); } catch { }
            }
            try { PluginStoreService.Instance.SetSources(Array.Empty<string>()); } catch { }
            PluginStoreService.TempRootOverride = null;
            DeleteDirectory(repoDir);
            DeleteDirectory(workDir);
        }

        return Finish(lines, failures, outDir);
    }

    private static int Finish(List<string> lines, int failures, string? outDir)
    {
        lines.Add($"插件商店自检完成：检查 {lines.Count(l => l.StartsWith('[') && !l.StartsWith("[跳过]") && !l.StartsWith("[提示]"))} 项，失败 {failures} 项");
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

    /// <summary>按清单 Id 找已装目录——目录名未必等于 Id（导入的插件尤其如此）。</summary>
    private static string? FindInstalledDir(string id)
    {
        if (!Directory.Exists(PluginHost.PluginsRoot)) return null;
        return Directory.GetDirectories(PluginHost.PluginsRoot)
            .FirstOrDefault(d =>
            {
                string manifest = Path.Combine(d, "plugin.json");
                return File.Exists(manifest)
                       && string.Equals(ReadField(manifest, "Id"), id, StringComparison.OrdinalIgnoreCase);
            });
    }

    private static CatalogIndex CopyIndex(CatalogIndex index) => new()
    {
        GeneratedAt = index.GeneratedAt,
        Bundle = index.Bundle == null
            ? null
            : new BundleInfo
            {
                File = index.Bundle.File,
                Md5 = index.Bundle.Md5,
                Sha256 = index.Bundle.Sha256,
                Size = index.Bundle.Size,
                Version = index.Bundle.Version,
                UpdatedAt = index.Bundle.UpdatedAt,
            },
        Plugins = index.Plugins.Select(CopyEntry).ToList(),
    };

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
        Path = entry.Path,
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

        // 字段不存在就按契约属性名原样新增：宿主读清单大小写不敏感，但清单风格统一用大写驼峰
        root[field] = value;
        File.WriteAllText(manifestPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static bool ReadBoolField(string manifestPath, string field)
    {
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(manifestPath))?.AsObject();
            if (root == null) return false;
            foreach (string key in new[] { field, field.ToLowerInvariant() })
                if (root.TryGetPropertyValue(key, out var node) && node != null)
                    return node.GetValue<bool>();
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>改写布尔字段。必须写成真正的 JSON 布尔——写成字符串会让清单反序列化失败。</summary>
    private static void RewriteBoolField(string manifestPath, string field, bool value)
    {
        var root = JsonNode.Parse(File.ReadAllText(manifestPath))?.AsObject();
        if (root == null) return;

        // 字段不存在就按契约属性名原样新增：宿主读清单大小写不敏感，但清单风格统一用大写驼峰
        root[field] = JsonValue.Create(value);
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
