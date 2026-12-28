using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace wxd.files.winforms
{
    internal sealed class DbDriverPackageSpec
    {
        public string Id { get; set; } = "";
        public string Version { get; set; } = "";
        public string Sha512Base64 { get; set; } = "";
        public string Sha512Hex
        {
            get
            {
                try { return Convert.ToHexString(Convert.FromBase64String(Sha512Base64)).ToLowerInvariant(); }
                catch { return Sha512Base64; }
            }
        }
    }

    internal sealed class DbDriverDefinition
    {
        public string ProviderId { get; set; } = "mysql";
        public string DisplayName { get; set; } = "MySQL / MariaDB";
        public string Version { get; set; } = "2.3.7";
        public string EntryAssemblyName { get; set; } = "MySqlConnector";
        public string EntryTypeName { get; set; } = "MySqlConnector.MySqlConnection";
        public string LicenseName { get; set; } = "MIT";
        public string LicenseUrl { get; set; } = "https://licenses.nuget.org/MIT";
        public string ProjectUrl { get; set; } = "https://mysqlconnector.net/";
        public string Description { get; set; } = "MySqlConnector 2.3.7（纯托管 ADO.NET MySQL 驱动）";
        public List<DbDriverPackageSpec> Packages { get; set; } = new();
    }

    internal static class DbDriverCatalog
    {
        public static readonly DbDriverDefinition Mysql = new()
        {
            ProviderId = "mysql",
            DisplayName = "MySQL / MariaDB",
            Version = "2.3.7",
            EntryAssemblyName = "MySqlConnector",
            EntryTypeName = "MySqlConnector.MySqlConnection",
            LicenseName = "MIT",
            LicenseUrl = "https://licenses.nuget.org/MIT",
            ProjectUrl = "https://mysqlconnector.net/",
            Description = "MySqlConnector 2.3.7（纯托管 ADO.NET MySQL 驱动）",
            Packages = new List<DbDriverPackageSpec>
            {
                new()
                {
                    Id = "MySqlConnector",
                    Version = "2.3.7",
                    Sha512Base64 = "nhOsAyRWK+U8QrOshdz4IMDB3JIK2ceZbLkC/d77zQavnyIIGrg8dYss+BlCJ7+IK7mab+O0ZIwJhlDKgApUvA=="
                },
                new()
                {
                    Id = "Microsoft.Extensions.Logging.Abstractions",
                    Version = "7.0.1",
                    Sha512Base64 = "qMw9I3fzHXWulzw+qjhSUeUdO9cO7IAAPXhgUnCYsLdyAARsexr4iCruqMy/q0Aci/U5Gv5hXLFdlbvTBPK78A=="
                }
            }
        };

        public static readonly DbDriverDefinition Sqlite = new()
        {
            ProviderId = "sqlite",
            DisplayName = "SQLite",
            Version = "8.0.10",
            EntryAssemblyName = "Microsoft.Data.Sqlite",
            EntryTypeName = "Microsoft.Data.Sqlite.SqliteConnection",
            LicenseName = "MIT",
            LicenseUrl = "https://licenses.nuget.org/MIT",
            ProjectUrl = "https://learn.microsoft.com/dotnet/standard/data/sqlite/",
            Description = "Microsoft.Data.Sqlite 8.0.10 + SQLitePCLRaw 2.1.6（内置 e_sqlite3 原生库）",
            Packages = new List<DbDriverPackageSpec>
            {
                new()
                {
                    Id = "Microsoft.Data.Sqlite.Core",
                    Version = "8.0.10",
                    Sha512Base64 = "ZKd0NfhYDxHY920ADQ8bPJuixcL+EW4HJD/N81g+PZ4gB+XoFZXFKOc7tWes+HkTfvU8vLN//Oq7gzG9lMxFSw=="
                },
                new()
                {
                    Id = "SQLitePCLRaw.bundle_e_sqlite3",
                    Version = "2.1.6",
                    Sha512Base64 = "aRaQRN70jpQ6rGJNg75yrgmwRrf0usHvzSrrvgL6mEeti8UwOwWDSzmIDAXjPOZKUaNPWIehO7w1dh1yzghrrw=="
                },
                new()
                {
                    Id = "SQLitePCLRaw.core",
                    Version = "2.1.6",
                    Sha512Base64 = "Frw5zVMl3qN+FWT8Moo1lm1tggh4KQ2UXcV0lrcW1JNbU0KFmJrzL6e9Je+aiseVtj5qGQRNP4ShBNZDMZRzvg=="
                },
                new()
                {
                    Id = "SQLitePCLRaw.provider.e_sqlite3",
                    Version = "2.1.6",
                    Sha512Base64 = "UnzsdPLr7/I4s7sfiYY3V2ZZU3qm8sWkOEscGwlMt3K/6G8FwToQICR71z/th1nAv1aKHABZwdh7u+0tsQGHAQ=="
                },
                new()
                {
                    Id = "SQLitePCLRaw.lib.e_sqlite3",
                    Version = "2.1.6",
                    Sha512Base64 = "aVQ/ysavZSC2OO0Axfj43Fl0c3Y4LFYcqCkEeAIUs+dcxCkxBsSj9vZxtz1ZEZWADESvotTcUzqCV7AP33fWYw=="
                }
            }
        };

        public static readonly DbDriverDefinition PostgreSql = new()
        {
            ProviderId = "postgresql",
            DisplayName = "PostgreSQL",
            Version = "8.0.5",
            EntryAssemblyName = "Npgsql",
            EntryTypeName = "Npgsql.NpgsqlConnection",
            LicenseName = "PostgreSQL License",
            LicenseUrl = "https://licenses.nuget.org/PostgreSQL",
            ProjectUrl = "https://www.npgsql.org/",
            Description = "Npgsql 8.0.5（纯托管 ADO.NET PostgreSQL 驱动）",
            Packages = new List<DbDriverPackageSpec>
            {
                new()
                {
                    Id = "Npgsql",
                    Version = "8.0.5",
                    Sha512Base64 = "U3NlqC8FOZQeD90QnQSTQFNZFU5tPCplI1tuZ9sxL7/4RR9u6+mTCu92sAMmypBBFf0GKv4q/h64Cx8caECHHA=="
                },
                new()
                {
                    Id = "Microsoft.Extensions.Logging.Abstractions",
                    Version = "8.0.0",
                    Sha512Base64 = "UKCt2W0w2QWA+44ColzqCqFfTSJ0Qnm1rP4YzIVot0QCqgYtXbE8xYh6CL/STgfLyIsvwQ7o7sLDft87zaf4pw=="
                },
                new()
                {
                    Id = "Microsoft.Extensions.DependencyInjection.Abstractions",
                    Version = "8.0.0",
                    Sha512Base64 = "lLwF7Sl1UQlWXZzfyQEIfuH6CDAt2jkxBryaC9c4Tw3CtsLxI8G9U/zga6vb+oRdxtIqFjxLBkbFJR3MWurCgg=="
                }
            }
        };

        public static readonly DbDriverDefinition SqlServer = new()
        {
            ProviderId = "sqlserver",
            DisplayName = "SQL Server",
            Version = "4.9.0",
            EntryAssemblyName = "System.Data.SqlClient",
            EntryTypeName = "System.Data.SqlClient.SqlConnection",
            LicenseName = "MIT",
            LicenseUrl = "https://licenses.nuget.org/MIT",
            ProjectUrl = "https://github.com/dotnet/SqlClient",
            Description = "System.Data.SqlClient 4.9.0（ADO.NET SQL Server 驱动，含 win-x64 SNI 原生库）",
            Packages = new List<DbDriverPackageSpec>
            {
                new()
                {
                    Id = "System.Data.SqlClient",
                    Version = "4.9.0",
                    Sha512Base64 = "DiLn/z7M5RsdNReDeDSzBBwF+ZdAv1Vh0YDEDepddKqG+fgSk3okhvb7M6R8yvA3Ah+R+Md/Bdwwel40dlh+1A=="
                },
                new()
                {
                    Id = "runtime.win-x64.runtime.native.System.Data.SqlClient.sni",
                    Version = "4.4.0",
                    Sha512Base64 = "nU4qKCZlA/++QR5ssYki67krFmfU5Agfq6RsFuI9T+kNrwENVlCuzvrW9Dx6uTiLDKZE9NCiqk6dj54HIINF/Q=="
                }
            }
        };

        public static IReadOnlyList<DbDriverDefinition> All => new[] { Mysql, Sqlite, PostgreSql, SqlServer };

        public static DbDriverDefinition? Find(string providerId)
        {
            string id = (providerId ?? "").Trim().ToLowerInvariant();
            foreach (var d in All)
                if (string.Equals(d.ProviderId, id, StringComparison.OrdinalIgnoreCase)) return d;
            return null;
        }
    }

    internal sealed record DbDriverProgress(string Message, int? Percent = null);

    internal sealed class DbDriverStatus
    {
        public bool Installed { get; set; }
        public string Version { get; set; } = "";
        public string Directory { get; set; } = "";
        public string EntryAssembly { get; set; } = "";
        public string License { get; set; } = "";
        public string? InstalledAt { get; set; }
    }

    internal sealed class DbDriverManifest
    {
        public string ProviderId { get; set; } = "";
        public string DriverVersion { get; set; } = "";
        public string EntryAssembly { get; set; } = "";
        public string EntryType { get; set; } = "";
        public string InstalledAt { get; set; } = "";
        public List<string> Files { get; set; } = new();
        public List<DbDriverPackageSpec> Packages { get; set; } = new();
        public Dictionary<string, string> TfmSelections { get; set; } = new();
    }

    /// <summary>
    /// 驱动管理器：按目录固定版本从 NuGet（或离线 nupkg）下载/校验/解压，驱动目录独立于主 exe。
    /// 主程序不引用任何数据库 SDK，运行时由 ALC 从驱动目录加载。
    /// </summary>
    internal sealed class DbDriverManager
    {
        private static readonly HttpClient Http = CreateHttpClient();
        private static readonly JsonSerializerOptions ManifestJsonOptions = new() { WriteIndented = true };
        private static readonly string[] TfmPriority =
        {
            "net10.0", "net9.0", "net8.0", "net7.0", "net6.0", "net5.0",
            "netcoreapp3.1", "netstandard2.1", "netstandard2.0",
            "net48", "net471", "net462"
        };

        private readonly DbDriverDefinition _definition;

        public DbDriverManager(DbDriverDefinition? definition = null)
        {
            _definition = definition ?? DbDriverCatalog.Mysql;
        }

        public DbDriverDefinition Definition => _definition;

        public static string DriversRoot =>
            Path.Combine(AppContext.BaseDirectory, ".wxd-work", "db-drivers");

        public string ProviderRoot => Path.Combine(DriversRoot, _definition.ProviderId);

        public string InstallDirectory => Path.Combine(ProviderRoot, _definition.Version);

        public string ManifestPath => Path.Combine(InstallDirectory, "installed.json");

        public string PackagesCacheDirectory => Path.Combine(DriversRoot, "packages");

        /// <summary>随程序包发布的离线 nupkg 目录（存在时可在无网络下自动安装驱动）。</summary>
        public static string BundledPackagesDirectory =>
            Path.Combine(AppContext.BaseDirectory, ".wxd-work", "db-driver-packages");

        public bool IsInstalled => GetStatus().Installed;

        /// <summary>收集本地可用的 nupkg（随包目录 + 已下载缓存），供离线安装使用。</summary>
        public IReadOnlyList<string> FindLocalPackageFiles()
        {
            var files = new List<string>();
            foreach (string dir in new[] { BundledPackagesDirectory, PackagesCacheDirectory })
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    files.AddRange(Directory.GetFiles(dir, "*.nupkg"));
                }
                catch
                {
                    // 目录不可读时跳过，交由上层回退到在线下载
                }
            }
            return files;
        }

        /// <summary>驱动缺失时用本地 nupkg 静默安装；包不齐或校验失败返回 false，不抛异常。</summary>
        public async Task<bool> TryInstallFromLocalPackagesAsync(IProgress<DbDriverProgress>? progress = null,
            CancellationToken ct = default)
        {
            if (IsInstalled) return true;
            var files = FindLocalPackageFiles();
            if (files.Count == 0) return false;
            try
            {
                await InstallFromLocalPackagesAsync(files, progress, ct).ConfigureAwait(false);
                return IsInstalled;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return false;
            }
        }

        public DbDriverStatus GetStatus()
        {
            var status = new DbDriverStatus
            {
                Version = _definition.Version,
                Directory = InstallDirectory,
                EntryAssembly = _definition.EntryAssemblyName,
                License = _definition.LicenseName
            };
            try
            {
                if (!File.Exists(ManifestPath)) return status;
                var manifest = JsonSerializer.Deserialize<DbDriverManifest>(File.ReadAllText(ManifestPath));
                if (manifest == null) return status;
                if (!string.Equals(manifest.ProviderId, _definition.ProviderId, StringComparison.OrdinalIgnoreCase)) return status;
                if (string.IsNullOrEmpty(manifest.EntryAssembly) ||
                    !File.Exists(Path.Combine(InstallDirectory, manifest.EntryAssembly + ".dll")))
                    return status;
                if (manifest.Files.Count > 0 &&
                    manifest.Files.Any(f => !File.Exists(Path.Combine(InstallDirectory, f))))
                    return status;
                status.Installed = true;
                status.InstalledAt = manifest.InstalledAt;
            }
            catch
            {
                status.Installed = false;
            }
            return status;
        }

        public async Task InstallFromNuGetAsync(IProgress<DbDriverProgress>? progress = null, CancellationToken ct = default)
        {
            Directory.CreateDirectory(DriversRoot);
            Directory.CreateDirectory(ProviderRoot);
            string staging = Path.Combine(ProviderRoot, _definition.Version + ".staging-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(staging);
                var manifest = new DbDriverManifest
                {
                    ProviderId = _definition.ProviderId,
                    DriverVersion = _definition.Version,
                    EntryAssembly = _definition.EntryAssemblyName,
                    EntryType = _definition.EntryTypeName,
                    InstalledAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                };
                var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < _definition.Packages.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var spec = _definition.Packages[i];
                    progress?.Report(new DbDriverProgress(
                        $"正在下载 {spec.Id} {spec.Version}（{i + 1}/{_definition.Packages.Count}）…"));
                    byte[] bytes = await GetPackageBytesAsync(spec, progress, ct).ConfigureAwait(false);
                    VerifySha512(bytes, spec);
                    progress?.Report(new DbDriverProgress($"正在校验并解压 {spec.Id} {spec.Version}…"));
                    string tfm = ExtractPackage(bytes, staging, files, out var extracted);
                    manifest.TfmSelections[spec.Id + " " + spec.Version] = tfm;
                    manifest.Packages.Add(new DbDriverPackageSpec
                    {
                        Id = spec.Id,
                        Version = spec.Version,
                        Sha512Base64 = spec.Sha512Base64
                    });
                    foreach (var f in extracted) manifest.Files.Add(f);
                }
                manifest.Files = manifest.Files.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
                string json = JsonSerializer.Serialize(manifest, ManifestJsonOptions);
                await File.WriteAllTextAsync(Path.Combine(staging, "installed.json"), json, ct).ConfigureAwait(false);
                ReplaceInstallDirectory(staging);
                progress?.Report(new DbDriverProgress($"{_definition.DisplayName} 驱动 {_definition.Version} 已安装"));
            }
            catch
            {
                TryDeleteDirectory(staging);
                throw;
            }
        }

        public async Task InstallFromLocalPackagesAsync(IEnumerable<string> nupkgPaths,
            IProgress<DbDriverProgress>? progress = null, CancellationToken ct = default)
        {
            var paths = nupkgPaths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (paths.Count == 0) throw new InvalidOperationException("未选择任何 .nupkg 文件");

            var provided = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in paths)
            {
                ct.ThrowIfCancellationRequested();
                if (!File.Exists(path)) throw new FileNotFoundException("找不到 nupkg 文件", path);
                byte[] bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
                var (id, version) = ReadPackageIdentity(bytes);
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(version))
                    throw new InvalidOperationException($"无法识别包标识：{Path.GetFileName(path)}");
                provided[$"{id}|{version}"] = bytes;
            }

            var missing = _definition.Packages
                .Where(spec => !provided.ContainsKey($"{spec.Id}|{spec.Version}"))
                .Select(spec => $"{spec.Id} {spec.Version}")
                .ToList();
            if (missing.Count > 0)
            {
                string need = string.Join("、", _definition.Packages.Select(s => $"{s.Id}.{s.Version}.nupkg"));
                throw new InvalidOperationException("缺少离线 NuGet 包：" + string.Join("、", missing) + "\n请同时选择：" + need);
            }

            Directory.CreateDirectory(DriversRoot);
            Directory.CreateDirectory(ProviderRoot);
            string staging = Path.Combine(ProviderRoot, _definition.Version + ".staging-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(staging);
                var manifest = new DbDriverManifest
                {
                    ProviderId = _definition.ProviderId,
                    DriverVersion = _definition.Version,
                    EntryAssembly = _definition.EntryAssemblyName,
                    EntryType = _definition.EntryTypeName,
                    InstalledAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                };
                var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var spec in _definition.Packages)
                {
                    ct.ThrowIfCancellationRequested();
                    byte[] bytes = provided[$"{spec.Id}|{spec.Version}"];
                    progress?.Report(new DbDriverProgress($"正在校验并解压 {spec.Id} {spec.Version}…"));
                    VerifySha512(bytes, spec);
                    string tfm = ExtractPackage(bytes, staging, files, out var extracted);
                    manifest.TfmSelections[spec.Id + " " + spec.Version] = tfm;
                    manifest.Packages.Add(new DbDriverPackageSpec
                    {
                        Id = spec.Id,
                        Version = spec.Version,
                        Sha512Base64 = spec.Sha512Base64
                    });
                    foreach (var f in extracted) manifest.Files.Add(f);
                }
                manifest.Files = manifest.Files.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
                string json = JsonSerializer.Serialize(manifest, ManifestJsonOptions);
                await File.WriteAllTextAsync(Path.Combine(staging, "installed.json"), json, ct).ConfigureAwait(false);
                ReplaceInstallDirectory(staging);
                progress?.Report(new DbDriverProgress($"{_definition.DisplayName} 驱动 {_definition.Version} 已安装（离线）"));
            }
            catch
            {
                TryDeleteDirectory(staging);
                throw;
            }
        }

        public void RemoveDriver()
        {
            if (!Directory.Exists(InstallDirectory)) return;
            // 已断开连接后，可回收 ALC 要等 GC 才真正卸载并释放 DLL 文件句柄
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            // 先探测是否仍被当前进程加载（加载过的驱动通常要重启进程才能释放），
            // 避免删掉 manifest 后 DLL 删不掉造成半残状态。
            foreach (var file in Directory.GetFiles(InstallDirectory, "*", SearchOption.AllDirectories))
            {
                try
                {
                    using var fs = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    throw new InvalidOperationException(
                        $"{_definition.DisplayName} 驱动正被当前程序占用（已加载的驱动需重启程序后才能释放）。\n" +
                        "请重启程序后再移除驱动，或保留驱动直接使用。", ex);
                }
            }
            try
            {
                Directory.Delete(InstallDirectory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new InvalidOperationException(
                    "驱动文件正被占用，请重启程序后再移除驱动。\n" + ex.Message, ex);
            }
        }

        private async Task<byte[]> GetPackageBytesAsync(DbDriverPackageSpec spec,
            IProgress<DbDriverProgress>? progress, CancellationToken ct)
        {
            string idLower = spec.Id.ToLowerInvariant();
            string verLower = spec.Version.ToLowerInvariant();
            string cachePath = Path.Combine(PackagesCacheDirectory, $"{idLower}.{verLower}.nupkg");
            if (File.Exists(cachePath))
            {
                try
                {
                    byte[] cached = await File.ReadAllBytesAsync(cachePath, ct).ConfigureAwait(false);
                    VerifySha512(cached, spec);
                    progress?.Report(new DbDriverProgress($"使用本地缓存 {spec.Id} {spec.Version}"));
                    return cached;
                }
                catch (OperationCanceledException) { throw; }
                catch { /* 缓存损坏则重新下载 */ }
            }

            string[] urls =
            {
                $"https://api.nuget.org/v3-flatcontainer/{idLower}/{verLower}/{idLower}.{verLower}.nupkg",
                $"https://repo.huaweicloud.com/repository/nuget/v3/{idLower}/{verLower}/{idLower}.{verLower}.nupkg"
            };
            Exception? lastError = null;
            foreach (var url in urls)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.UserAgent.ParseAdd("wxd-files-db/1.0");
                    using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    resp.EnsureSuccessStatusCode();
                    byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    VerifySha512(bytes, spec);
                    Directory.CreateDirectory(PackagesCacheDirectory);
                    string tmp = cachePath + ".tmp-" + Guid.NewGuid().ToString("N");
                    await File.WriteAllBytesAsync(tmp, bytes, ct).ConfigureAwait(false);
                    File.Move(tmp, cachePath, overwrite: true);
                    return bytes;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    lastError = ex;
                }
            }
            throw new InvalidOperationException(
                $"下载 {spec.Id} {spec.Version} 失败：{lastError?.Message ?? "网络不可用"}。\n可改用“导入 nupkg”离线安装。", lastError);
        }

        private static void VerifySha512(byte[] bytes, DbDriverPackageSpec spec)
        {
            byte[] hash = SHA512.HashData(bytes);
            string actual = Convert.ToBase64String(hash);
            if (!string.Equals(actual, spec.Sha512Base64, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"包 {spec.Id} {spec.Version} SHA512 校验失败（期望 {spec.Sha512Hex}，实际 {Convert.ToHexString(hash).ToLowerInvariant()}）");
        }

        private static string ExtractPackage(byte[] bytes, string staging, HashSet<string> files, out List<string> extracted)
        {
            extracted = new List<string>();
            using var ms = new MemoryStream(bytes, writable: false);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);

            var tfms = zip.Entries
                .Where(e => e.FullName.StartsWith("lib/", StringComparison.OrdinalIgnoreCase))
                .Select(e =>
                {
                    string rest = e.FullName.Substring(4);
                    int slash = rest.IndexOf('/');
                    return slash > 0 ? rest[..slash] : "";
                })
                .Where(t => t.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            string tfm = TfmPriority.FirstOrDefault(p => tfms.Contains(p, StringComparer.OrdinalIgnoreCase))
                         ?? tfms.OrderByDescending(t => t, StringComparer.OrdinalIgnoreCase).FirstOrDefault()
                         ?? "";
            if (tfm.Length == 0)
            {
                // 纯原生运行时包（如 SQL Server SNI）：没有托管程序集，只需提取 win-x64 原生库
                ExtractDlls(zip, "runtimes/win-x64/native/", staging, files, extracted, isNative: true);
                if (extracted.Count > 0) return "native";
                throw new InvalidOperationException("nupkg 中没有可用的 lib/<tfm> 程序集");
            }

            string prefix = "lib/" + tfm + "/";
            ExtractDlls(zip, prefix, staging, files, extracted, isNative: false);
            // 运行时专用实现（如 System.Data.SqlClient 的 Windows 版、SQLitePCLRaw 的 win 运行时库）覆盖 lib/<tfm> 同名文件
            ExtractDlls(zip, "runtimes/win/lib/" + tfm + "/", staging, files, extracted, isNative: false);
            ExtractDlls(zip, "runtimes/win-x64/lib/" + tfm + "/", staging, files, extracted, isNative: false);

            // 若包带 Windows 原生库，一并提取到 native/ 供 ALC 的 LoadUnmanagedDll 解析
            ExtractDlls(zip, "runtimes/win-x64/native/", staging, files, extracted, isNative: true);

            if (extracted.Count == 0)
                throw new InvalidOperationException($"nupkg 的 lib/{tfm} 中没有 DLL 程序集");
            return tfm;
        }

        private static void ExtractDlls(ZipArchive zip, string prefix, string staging,
            HashSet<string> files, List<string> extracted, bool isNative)
        {
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.Length <= prefix.Length) continue;
                if (!entry.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                string relative = entry.FullName.Substring(prefix.Length);
                if (!isNative && relative.Contains('/')) continue; // 只取当前目录下的直接文件
                if (!relative.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                string fileName = Path.GetFileName(relative);
                if (string.IsNullOrEmpty(fileName)) continue;
                string destDir = isNative ? Path.Combine(staging, "native") : staging;
                Directory.CreateDirectory(destDir);
                string dest = Path.Combine(destDir, fileName);
                using (var input = entry.Open())
                using (var output = File.Create(dest))
                    input.CopyTo(output);
                string rel = isNative ? "native/" + fileName : fileName;
                files.Add(rel);
                if (!extracted.Contains(rel, StringComparer.OrdinalIgnoreCase)) extracted.Add(rel);
            }
        }

        private static (string Id, string Version) ReadPackageIdentity(byte[] bytes)
        {
            try
            {
                using var ms = new MemoryStream(bytes, writable: false);
                using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
                var nuspec = zip.Entries.FirstOrDefault(e =>
                    e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase) &&
                    !e.FullName.Contains('/'));
                if (nuspec == null)
                    nuspec = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
                if (nuspec == null) return ("", "");
                using var stream = nuspec.Open();
                var doc = XDocument.Load(stream);
                var ns = doc.Root?.Name.Namespace ?? XNamespace.None;
                var metadata = doc.Root?.Element(ns + "metadata");
                string id = metadata?.Element(ns + "id")?.Value?.Trim() ?? "";
                string version = metadata?.Element(ns + "version")?.Value?.Trim() ?? "";
                return (id, version);
            }
            catch
            {
                return ("", "");
            }
        }

        private void ReplaceInstallDirectory(string staging)
        {
            Directory.CreateDirectory(ProviderRoot);
            string? backup = null;
            if (Directory.Exists(InstallDirectory))
            {
                backup = InstallDirectory + ".old-" + Guid.NewGuid().ToString("N");
                Directory.Move(InstallDirectory, backup);
            }
            try
            {
                Directory.Move(staging, InstallDirectory);
                if (backup != null) TryDeleteDirectory(backup);
            }
            catch
            {
                if (backup != null && !Directory.Exists(InstallDirectory))
                {
                    try { Directory.Move(backup, InstallDirectory); } catch { }
                }
                throw;
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
        }

        private static HttpClient CreateHttpClient()
        {
            var handler = new HttpClientHandler { AllowAutoRedirect = true };
            return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(90) };
        }
    }
}
