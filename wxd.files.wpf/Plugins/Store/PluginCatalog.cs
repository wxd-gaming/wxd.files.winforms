using System;
using System.Collections.Generic;
using wxd.files.wpf.Plugins;

namespace wxd.files.wpf.Plugins.Store;

/// <summary>
/// 仓库索引（plugins.json）。整个仓库就是「一个 json + 一个 zip」：
/// json 描述有哪些插件，zip 是这些插件的 dll 与清单汇总。
/// 发布时由 release 脚本生成并作为 Release 附件上传，主程序也随包附带一份作为离线种子。
/// </summary>
internal sealed class CatalogIndex
{
    /// <summary>索引生成时间，仅用于展示。</summary>
    public string GeneratedAt { get; set; } = "";

    /// <summary>整包信息：zip 的文件名与校验值。</summary>
    public BundleInfo? Bundle { get; set; }

    /// <summary>仓库里的全部插件。</summary>
    public List<CatalogEntry> Plugins { get; set; } = new();
}

/// <summary>整包（plugins.zip）的信息。校验值口径与主程序更新一致：缺 MD5 一律拒绝安装。</summary>
internal sealed class BundleInfo
{
    /// <summary>包文件名，缺省 plugins.zip。相对地址按索引所在位置解析。</summary>
    public string File { get; set; } = "plugins.zip";

    /// <summary>整包 MD5（小写十六进制）。缺失或无效一律拒绝安装——没有校验值就无法确认下载内容。</summary>
    public string Md5 { get; set; } = "";

    /// <summary>可选的 SHA256（小写十六进制）。填了就额外校验。</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>包大小（字节），仅用于展示。</summary>
    public long Size { get; set; }

    /// <summary>整包版本（一般是主程序的发布版本号），仅用于展示。</summary>
    public string Version { get; set; } = "";

    /// <summary>打包时间，仅用于展示。</summary>
    public string UpdatedAt { get; set; } = "";
}

/// <summary>仓库里的一条插件记录。</summary>
internal sealed class CatalogEntry
{
    /// <summary>插件 Id，须与包内 plugin.json 的 Id 一致。</summary>
    public string Id { get; set; } = "";

    /// <summary>显示名称。</summary>
    public string Name { get; set; } = "";

    /// <summary>仓库中的版本。</summary>
    public string Version { get; set; } = "0.0.0";

    /// <summary>一句话说明。</summary>
    public string Description { get; set; } = "";

    /// <summary>作者。</summary>
    public string Author { get; set; } = "";

    /// <summary>分类，用于商店分组。</summary>
    public string Category { get; set; } = "未分类";

    /// <summary>标签，参与搜索。</summary>
    public List<string> Tags { get; set; } = new();

    /// <summary>该版本要求的契约 API 版本。</summary>
    public int ApiVersion { get; set; } = PluginApi.Version;

    /// <summary>插件在整包里的目录名，缺省用 Id。</summary>
    public string Path { get; set; } = "";

    /// <summary>该版本发布日期。</summary>
    public string UpdatedAt { get; set; } = "";

    /// <summary>更新说明。</summary>
    public string ReleaseNotes { get; set; } = "";

    /// <summary>主页地址。</summary>
    public string Homepage { get; set; } = "";

    /// <summary>图标地址，可留空；留空时商店用名称首字生成色块。</summary>
    public string IconUrl { get; set; } = "";

    /// <summary>搜索用：把名称、作者、说明、分类、标签拼成一段可匹配文本。</summary>
    public string SearchText => $"{Name} {Author} {Description} {Category} {string.Join(' ', Tags)} {Id}".ToLowerInvariant();

    /// <summary>包内目录名（未填时退回 Id）。</summary>
    public string ResolvePath() => string.IsNullOrWhiteSpace(Path) ? Id : Path.Trim();
}

/// <summary>
/// 一个仓库源：索引地址 + 整包地址。
/// 远程源来自 Release 附件（双镜像），本地源是随主程序附带的那份。
/// </summary>
internal sealed class StoreSource
{
    /// <summary>来源展示名（Gitee / GitHub / 本地随包 / 自定义地址）。</summary>
    public string Name { get; init; } = "";

    /// <summary>plugins.json 的地址：http(s) 或本地路径。</summary>
    public string CatalogUrl { get; init; } = "";

    /// <summary>plugins.zip 的地址；留空时按索引里的 Bundle.File 相对索引地址解析。</summary>
    public string BundleUrl { get; init; } = "";

    public bool IsRemote => IsHttp(CatalogUrl);

    private static bool IsHttp(string value)
        => value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
}

/// <summary>商店配置（.wxd-work/plugin-store.json）。</summary>
internal sealed class StoreConfig
{
    /// <summary>
    /// 仓库源列表，按顺序尝试，第一个能拉到索引的胜出——口径同主程序的双镜像。
    /// 条目可以是 <c>release</c>（Gitee + GitHub 的 Release 附件）、<c>release:gitee</c>、<c>release:github</c>，
    /// 也可以是 plugins.json 的本地路径或 http(s) 地址；留空则用默认顺序。
    /// </summary>
    public List<string> Sources { get; set; } = new();

    /// <summary>启动后是否静默检查一次更新（跨天一次，同主程序节奏）。</summary>
    public bool CheckOnStartup { get; set; } = true;

    /// <summary>上次检查时间（ISO 8601）。跨天检查的判据。</summary>
    public string LastCheckTime { get; set; } = "";

    /// <summary>已跳过的版本：插件 Id → 版本号列表。</summary>
    public Dictionary<string, List<string>> SkippedVersions { get; set; } = new();
}

/// <summary>安装记录：区分「从商店装的」与「手工导入的」，并记住装的是哪个版本。</summary>
internal sealed class InstallRecord
{
    public string Version { get; set; } = "";
    public string Source { get; set; } = "store";
    public string Sha256 { get; set; } = "";
    public string InstalledAt { get; set; } = "";
}

/// <summary>安装记录表。</summary>
internal sealed class InstallRecords
{
    public Dictionary<string, InstallRecord> Installed { get; set; } = new();
}

/// <summary>安装结果。</summary>
internal sealed class StoreOperationResult
{
    public bool Ok { get; init; }
    public string Message { get; init; } = "";

    public static StoreOperationResult Fail(string message) => new() { Ok = false, Message = message };

    public static StoreOperationResult Success(string message) => new() { Ok = true, Message = message };
}

/// <summary>
/// 待生效的插件操作（.wxd-work/plugin-pending.json）。
/// 本次启动已加载的插件不能在运行期替换或删除——程序集被进程占用，文件删不掉也换不掉。
/// 所以更新与卸载先登记在这里，下次启动、插件加载之前统一应用（口径同主程序更新：退出后再替换）。
/// </summary>
internal sealed class PendingOp
{
    /// <summary>插件 Id。</summary>
    public string Id { get; set; } = "";

    /// <summary>操作类型：<c>update</c> 或 <c>uninstall</c>。</summary>
    public string Op { get; set; } = "";

    /// <summary>update 用：已校验过的暂存目录（绝对路径，在 .wxd-work 下，不依赖 temp）。</summary>
    public string StagingDir { get; set; } = "";

    /// <summary>目标目录名（插件根目录下的子目录名，不含分隔符）。</summary>
    public string DirName { get; set; } = "";

    /// <summary>update 用：仓库里的版本号。</summary>
    public string Version { get; set; } = "";

    /// <summary>来源名（Gitee / GitHub / 本地随包）。</summary>
    public string Source { get; set; } = "";

    /// <summary>整包 SHA256（可空）。</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>登记时间。</summary>
    public string CreatedAt { get; set; } = "";
}

/// <summary>待生效操作表。</summary>
internal sealed class PendingOps
{
    public List<PendingOp> Items { get; set; } = new();
}

/// <summary>拉索引的结果：命中的源 + 索引 + 前面失败的源。</summary>
internal sealed class CatalogFetchResult
{
    /// <summary>索引。全部源都失败时为 null。</summary>
    public CatalogIndex? Index { get; init; }

    /// <summary>命中源。整包地址与校验值都从它解析，保证同源。</summary>
    public StoreSource? Source { get; init; }

    /// <summary>命中源的展示名。</summary>
    public string SourceName { get; init; } = "";

    /// <summary>依次失败的原因，用于商店里提示。</summary>
    public List<string> Errors { get; init; } = new();

    public bool Ok => Index != null && Source != null;
}

/// <summary>一条可用的更新：仓库记录 + 本机已装版本 + 命中的仓库源。</summary>
internal sealed class PluginUpdateInfo
{
    public required CatalogEntry Entry { get; init; }

    public required string InstalledVersion { get; init; }

    public required CatalogIndex Index { get; init; }

    public required StoreSource Source { get; init; }

    public required string SourceName { get; init; }
}
