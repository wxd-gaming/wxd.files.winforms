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
/// 仓库客户端：拉索引、下载插件包、校验。
/// 本地路径与 http(s) 地址走同一套流程，只差传输层——所以先在本地目录把商店跑通，
/// 将来换成 Gitee/GitHub 的 raw 地址时不用改代码。
/// </summary>
internal sealed class PluginStoreClient
{
    /// <summary>
    /// GitHub 不带 User-Agent 一律返回 403（主程序 UpdateHelper 已踩过），Gitee 不挑，统一带上。
    /// 超时取 30 秒：商店是用户主动打开的界面，等得起；启动静默检查靠多源兜底，不靠长超时。
    /// </summary>
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("wxd.files.winforms");
        return client;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>默认索引位置：程序目录下的 plugin-repo/catalog.json。</summary>
    public static string DefaultCatalogSource
        => Path.Combine(AppContext.BaseDirectory, "plugin-repo", "catalog.json");

    private readonly string _source;

    public PluginStoreClient(string? catalogSource)
        => _source = string.IsNullOrWhiteSpace(catalogSource) ? DefaultCatalogSource : catalogSource.Trim();

    /// <summary>当前索引地址（已补默认值）。</summary>
    public string Source => _source;

    public bool IsRemote => IsHttp(_source);

    /// <summary>来源展示名：商店状态栏与安装记录用。</summary>
    public string SourceName
    {
        get
        {
            if (!IsRemote) return "本地仓库";
            try
            {
                string host = new Uri(_source).Host.ToLowerInvariant();
                if (host.Contains("gitee")) return "Gitee";
                if (host.Contains("github")) return "GitHub";
                return host;
            }
            catch
            {
                return "远程仓库";
            }
        }
    }

    /// <summary>拉取索引。失败时抛异常，由调用方转成提示。</summary>
    public async Task<CatalogIndex> FetchCatalogAsync(CancellationToken ct = default)
    {
        string json;
        if (IsRemote)
        {
            // raw 地址走 CDN：索引更新后短时间内可能还拿到旧版，加时间戳绕过缓存
            string url = _source + (_source.Contains('?') ? "&t=" : "?t=") + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            json = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
        }
        else
        {
            string path = ResolveLocalPath(_source);
            if (!File.Exists(path)) throw new FileNotFoundException($"仓库索引不存在：{path}", path);
            json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        }

        var index = JsonSerializer.Deserialize<CatalogIndex>(json, JsonOptions);
        if (index == null) throw new InvalidDataException("索引解析结果为空");
        index.Plugins ??= new List<CatalogEntry>();
        return index;
    }

    /// <summary>
    /// 下载插件包到指定文件，返回下载后的实际字节数。
    /// 进度用 Action&lt;int&gt; 而不是 Progress&lt;T&gt;：后者会合并回调，进度条会跳过中间值。
    /// </summary>
    public async Task<long> DownloadPackageAsync(
        CatalogEntry entry,
        string destFile,
        Action<int>? onProgress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(entry.DownloadUrl))
            throw new InvalidDataException($"「{entry.Name}」在仓库里没有下载地址");

        string? dir = Path.GetDirectoryName(destFile);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string url = ResolveAgainstCatalog(entry.DownloadUrl);

        if (IsHttp(url))
        {
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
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
            if (!File.Exists(local)) throw new FileNotFoundException($"仓库里找不到插件包：{local}", local);
            onProgress?.Invoke(0);
            File.Copy(local, destFile, overwrite: true);
        }

        onProgress?.Invoke(100);

        var info = new FileInfo(destFile);
        if (!info.Exists || info.Length == 0) throw new InvalidDataException("下载的插件包为空");
        return info.Length;
    }

    /// <summary>取图标字节；失败返回 null，商店退回首字色块。</summary>
    public async Task<byte[]?> TryFetchIconAsync(string iconUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(iconUrl)) return null;
        try
        {
            string url = ResolveAgainstCatalog(iconUrl);
            if (IsHttp(url)) return await Http.GetByteArrayAsync(url, ct).ConfigureAwait(false);

            string local = ResolveLocalPath(url);
            return File.Exists(local) ? await File.ReadAllBytesAsync(local, ct).ConfigureAwait(false) : null;
        }
        catch
        {
            return null;
        }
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

    /// <summary>把包地址按索引所在位置解析成绝对地址。</summary>
    private string ResolveAgainstCatalog(string relativeOrAbsolute)
    {
        if (IsHttp(relativeOrAbsolute)) return relativeOrAbsolute;
        if (Path.IsPathRooted(relativeOrAbsolute)) return relativeOrAbsolute;

        if (IsRemote)
        {
            int slash = _source.LastIndexOf('/');
            string baseUrl = slash > 0 ? _source[..(slash + 1)] : _source + "/";
            return baseUrl + relativeOrAbsolute.Replace('\\', '/');
        }

        string catalogDir = Path.GetDirectoryName(ResolveLocalPath(_source)) ?? AppContext.BaseDirectory;
        return Path.Combine(catalogDir, relativeOrAbsolute);
    }

    private static bool IsHttp(string value)
        => value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string ResolveLocalPath(string path)
        => Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path);
}
