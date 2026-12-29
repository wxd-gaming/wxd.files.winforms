using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace wxd.files.wpf.Plugins.Store;

/// <summary>
/// 仓库客户端：解析仓库源、拉索引、下载整包。
///
/// 仓库就是「一个 plugins.json + 一个 plugins.zip」：索引描述有哪些插件，整包是这些插件的 dll 与清单汇总。
/// 源有三种：Release 附件（双镜像，口径同主程序更新）、随主程序附带的本地文件、用户自定义的 http(s)/本地地址。
/// 三者走同一套流程，只差传输层。
/// </summary>
internal sealed class PluginStoreClient
{
    public const string CatalogAssetName = "plugins.json";
    public const string BundleAssetName = "plugins.zip";

    /// <summary>发布镜像：Gitee 在前（国内直连快），GitHub 兜底。公开仓库读接口无需 token。</summary>
    private static readonly (string Name, string LatestApi)[] Mirrors =
    {
        ("Gitee", "https://gitee.com/api/v5/repos/wxd-gaming/wxd.files.winforms/releases/latest"),
        ("GitHub", "https://api.github.com/repos/wxd-gaming/wxd.files.winforms/releases/latest"),
    };

    /// <summary>
    /// GitHub 不带 User-Agent 一律返回 403（主程序 UpdateHelper 已踩过），Gitee 不挑，统一带上。
    /// 查索引用短超时（断网时商店要马上给结论），下载整包用长超时。
    /// </summary>
    private static readonly HttpClient Api = CreateHttpClient(TimeSpan.FromSeconds(15));

    private static readonly HttpClient Download = CreateHttpClient(TimeSpan.FromMinutes(5));

    private static HttpClient CreateHttpClient(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("wxd.files.winforms");
        return client;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly StoreSource _source;

    public PluginStoreClient(StoreSource source) => _source = source;

    public StoreSource Source => _source;

    /// <summary>随主程序附带的索引位置：程序目录下的 plugins.json（离线种子）。</summary>
    public static string LocalCatalogPath => Path.Combine(AppContext.BaseDirectory, CatalogAssetName);

    /// <summary>
    /// 查各镜像的最新 Release，取里面的 plugins.json 与 plugins.zip 附件作为仓库源。
    /// 某个镜像不可用或没挂附件就跳过，不影响其它镜像。
    /// </summary>
    public static async Task<List<StoreSource>> ResolveReleaseSourcesAsync(string? mirror = null, CancellationToken ct = default)
    {
        var list = new List<StoreSource>();

        foreach (var (name, api) in Mirrors)
        {
            if (mirror != null && !string.Equals(mirror, name, StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                string json = await Api.GetStringAsync(api, ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);

                if (!doc.RootElement.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                {
                    PluginLog.Write($"镜像 {name} 的最新 Release 没有附件列表");
                    continue;
                }

                string? catalog = null;
                string? bundle = null;
                foreach (var asset in assets.EnumerateArray())
                {
                    string assetName = asset.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? "" : "";
                    string? url = asset.TryGetProperty("browser_download_url", out var urlProp) ? urlProp.GetString() : null;
                    if (string.IsNullOrEmpty(url)) continue;

                    if (string.Equals(assetName, CatalogAssetName, StringComparison.OrdinalIgnoreCase)) catalog = url;
                    else if (string.Equals(assetName, BundleAssetName, StringComparison.OrdinalIgnoreCase)) bundle = url;
                }

                if (catalog == null)
                {
                    PluginLog.Write($"镜像 {name} 的最新 Release 里没有 {CatalogAssetName}");
                    continue;
                }

                list.Add(new StoreSource { Name = name, CatalogUrl = catalog, BundleUrl = bundle ?? "" });
            }
            catch (Exception ex)
            {
                PluginLog.Write($"镜像 {name} 不可用：{ex.Message}");
            }
        }

        return list;
    }

    /// <summary>拉取索引。失败时抛异常，由调用方转成提示。</summary>
    public async Task<CatalogIndex> FetchCatalogAsync(CancellationToken ct = default)
    {
        string json;
        if (_source.IsRemote)
        {
            json = await Api.GetStringAsync(_source.CatalogUrl, ct).ConfigureAwait(false);
        }
        else
        {
            string path = ResolveLocalPath(_source.CatalogUrl);
            if (!File.Exists(path)) throw new FileNotFoundException($"仓库索引不存在：{path}", path);
            json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        }

        var index = JsonSerializer.Deserialize<CatalogIndex>(json, JsonOptions);
        if (index == null) throw new InvalidDataException("索引解析结果为空");
        index.Plugins ??= new List<CatalogEntry>();
        return index;
    }

    /// <summary>
    /// 下载整包到指定文件，返回下载后的实际字节数。
    /// 进度用 Action&lt;int&gt; 而不是 Progress&lt;T&gt;：后者会合并回调，进度条会跳过中间值。
    /// </summary>
    public async Task<long> DownloadBundleAsync(
        CatalogIndex index,
        string destFile,
        Action<int>? onProgress = null,
        CancellationToken ct = default)
    {
        string url = ResolveBundleUrl(index);

        string? dir = Path.GetDirectoryName(destFile);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        if (IsHttp(url))
        {
            using var response = await Download.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? -1;
            await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var output = new FileStream(destFile, FileMode.Create, FileAccess.Write, FileShare.None);

            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                read += n;
                if (total > 0) onProgress?.Invoke((int)(read * 100 / total));
            }
        }
        else
        {
            string local = ResolveLocalPath(url);
            if (!File.Exists(local)) throw new FileNotFoundException($"找不到插件整包：{local}", local);
            onProgress?.Invoke(0);
            File.Copy(local, destFile, overwrite: true);
        }

        onProgress?.Invoke(100);

        var info = new FileInfo(destFile);
        if (!info.Exists || info.Length == 0) throw new InvalidDataException("下载的插件整包为空");
        return info.Length;
    }

    /// <summary>取图标字节；失败返回 null，商店退回首字色块。</summary>
    public async Task<byte[]?> TryFetchIconAsync(string iconUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(iconUrl)) return null;
        try
        {
            string url = ResolveAgainst(_source.CatalogUrl, iconUrl);
            if (IsHttp(url)) return await Api.GetByteArrayAsync(url, ct).ConfigureAwait(false);

            string local = ResolveLocalPath(url);
            return File.Exists(local) ? await File.ReadAllBytesAsync(local, ct).ConfigureAwait(false) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>整包地址：源里带了就用源的，否则按索引里的 Bundle.File 相对索引地址解析。</summary>
    public string ResolveBundleUrl(CatalogIndex index)
    {
        if (!string.IsNullOrWhiteSpace(_source.BundleUrl)) return _source.BundleUrl;

        string file = string.IsNullOrWhiteSpace(index.Bundle?.File) ? BundleAssetName : index.Bundle!.File;
        return ResolveAgainst(_source.CatalogUrl, file);
    }

    /// <summary>
    /// 算文件的 MD5（小写十六进制）。直接复用主程序更新的实现，口径一致——
    /// 商店不另写一份哈希代码，避免两边校验规则漂移。
    /// </summary>
    public static Task<string> ComputeMd5Async(string file) => UpdateHelper.ComputeFileMd5Async(file);

    /// <summary>算文件的 SHA256（小写十六进制）。索引里填了就额外校验。</summary>
    public static string ComputeSha256(string file)
    {
        using var stream = File.OpenRead(file);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>与主程序更新同一口径：32 位十六进制才算有效 MD5。</summary>
    public static bool IsValidMd5(string? md5)
    {
        if (string.IsNullOrEmpty(md5) || md5.Length != 32) return false;
        foreach (char ch in md5)
            if (!Uri.IsHexDigit(ch)) return false;
        return true;
    }

    /// <summary>把相对地址按索引所在位置解析成绝对地址。</summary>
    private static string ResolveAgainst(string catalogUrl, string relativeOrAbsolute)
    {
        if (IsHttp(relativeOrAbsolute)) return relativeOrAbsolute;
        if (Path.IsPathRooted(relativeOrAbsolute)) return relativeOrAbsolute;

        if (IsHttp(catalogUrl))
        {
            int slash = catalogUrl.LastIndexOf('/');
            string baseUrl = slash > 0 ? catalogUrl[..(slash + 1)] : catalogUrl + "/";
            return baseUrl + relativeOrAbsolute.Replace('\\', '/');
        }

        string catalogDir = Path.GetDirectoryName(ResolveLocalPath(catalogUrl)) ?? AppContext.BaseDirectory;
        return Path.Combine(catalogDir, relativeOrAbsolute);
    }

    private static bool IsHttp(string value)
        => value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string ResolveLocalPath(string path)
        => Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path);
}
