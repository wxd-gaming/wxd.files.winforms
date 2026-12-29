# release.ps1 - wxd.files.winforms Auto Release Tool (dual publish: Gitee + GitHub)
# Usage: Double-click release.bat (recommended), or right-click -> Run with PowerShell
# Prerequisite: On first run, you will be prompted for your Gitee and GitHub personal
# tokens (GITEE_TOKEN / GITHUB_TOKEN); both are saved to user environment variables.
# Leaving the GitHub token empty publishes to Gitee only.

param(
    [string]$Version = "",
    [string]$ReleaseNotes = "",
    [switch]$Yes,
    [switch]$GiteeOnly,
    [ValidateSet("wpf", "winforms")]
    [string]$Project = "wpf"
)

# ============================================
# Configuration
# ============================================
$GiteeOwner = "wxd-gaming"              # Gitee username/organization
$GiteeRepo  = "wxd.files.winforms"      # Repository name
$GiteeRemoteName = "origin"             # Gitee git remote (falls back to "gitee")

$GithubOwner = "wxd-gaming"             # GitHub username/organization
$GithubRepo  = "wxd.files.winforms"     # Repository name
$GithubRepoUrl = "https://github.com/$GithubOwner/$GithubRepo.git"

if ($Project -eq "winforms") {
    $ProjectDir = Join-Path $PSScriptRoot "wxd.files.winforms"
    $CsprojPath = Join-Path $ProjectDir "wxd.files.winforms.csproj"
} else {
    $ProjectDir = Join-Path $PSScriptRoot "wxd.files.wpf"
    $CsprojPath = Join-Path $ProjectDir "wxd.files.wpf.csproj"
}
$PublishDir  = Join-Path $PSScriptRoot "publish"

# 本仓库实际 remote 可能叫 gitee 而不是 origin，按存在的那个推
try {
    $remotes = @(git remote)
    if ($remotes -notcontains $GiteeRemoteName -and $remotes -contains "gitee") {
        $GiteeRemoteName = "gitee"
    }
} catch { }


# ============================================
# Helpers
# ============================================

# Read token from process/user env; prompt and persist when missing.
# Returns $null when the user skips it (caller decides whether that is fatal).
function Resolve-ApiToken {
    param(
        [string]$EnvName,
        [string]$DisplayName,
        [string]$ScopeHint
    )

    $token = [Environment]::GetEnvironmentVariable($EnvName, "Process")
    if (-not $token) { $token = [Environment]::GetEnvironmentVariable($EnvName, "User") }
    if ($token) { return $token }

    Write-Host "[INFO] $EnvName environment variable not found." -ForegroundColor Yellow
    Write-Host "       A $DisplayName personal token is required to create a Release." -ForegroundColor Yellow
    Write-Host "       How to get one: $DisplayName website -> Settings -> Developer settings -> Personal Access Token" -ForegroundColor Yellow
    Write-Host "       Required scope: $ScopeHint" -ForegroundColor Yellow
    Write-Host
    Write-Host "       Leave it empty and press Enter to skip $DisplayName publishing." -ForegroundColor DarkGray
    Write-Host

    $inputToken = Read-Host "Please enter your $DisplayName personal token"
    if (-not $inputToken) { return $null }

    try {
        [Environment]::SetEnvironmentVariable($EnvName, $inputToken, "User")
        [Environment]::SetEnvironmentVariable($EnvName, $inputToken, "Process")
        Write-Host "[OK] Token saved to user environment variable. You won't need to enter it again." -ForegroundColor Green
    } catch {
        [Environment]::SetEnvironmentVariable($EnvName, $inputToken, "Process")
        Write-Host "[WARN] Could not save token persistently. It will only be valid for this session." -ForegroundColor Yellow
    }
    Write-Host

    return $inputToken
}

# 取 git 自己已经存好的凭据（Windows 凭据管理器），这样 GitHub token 不必再抄一份到
# 环境变量或命令行里。credential.interactive=false：没存过就直接失败返回，不弹交互窗卡住脚本。
function Resolve-GitStoredCredential {
    param([string]$HostName)

    $nl = [char]10
    $query = "protocol=https" + $nl + "host=" + $HostName + $nl + $nl
    try {
        $lines = @($query | & git -c credential.interactive=false credential fill 2>$null)
        foreach ($line in $lines) {
            if ($line -like "password=*") {
                $value = $line.Substring(9).Trim()
                if ($value) { return $value }
            }
        }
    } catch { }
    return $null
}

# 手工拼 multipart 上传，不走 curl.exe：curl 的 -F/-H 会带 access_token 进进程命令行，
# 本机任意进程都能从进程列表读到，日志里也可能留下。
function Invoke-MultipartUpload {
    param(
        [string]$Uri,
        [hashtable]$Fields,
        [string]$FileField,
        [string]$FilePath,
        [string]$FileName,
        [hashtable]$Headers = $null
    )

    $boundary = "wxdrel" + [Guid]::NewGuid().ToString("N")
    $CRLF = [string][char]13 + [string][char]10
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    $stream = New-Object System.IO.MemoryStream

    try {
        $parts = New-Object System.Collections.Generic.List[string]
        foreach ($key in $Fields.Keys) {
            $parts.Add("--" + $boundary + $CRLF)
            $parts.Add('Content-Disposition: form-data; name="' + $key + '"' + $CRLF + $CRLF)
            $parts.Add([string]$Fields[$key] + $CRLF)
        }
        $parts.Add("--" + $boundary + $CRLF)
        $parts.Add('Content-Disposition: form-data; name="' + $FileField + '"; filename="' + $FileName + '"' + $CRLF)
        $parts.Add("Content-Type: application/octet-stream" + $CRLF + $CRLF)

        foreach ($part in $parts) {
            $bytes = $utf8.GetBytes($part)
            $stream.Write($bytes, 0, $bytes.Length)
        }
        $fileBytes = [System.IO.File]::ReadAllBytes($FilePath)
        $stream.Write($fileBytes, 0, $fileBytes.Length)
        $tail = $utf8.GetBytes($CRLF + "--" + $boundary + "--" + $CRLF)
        $stream.Write($tail, 0, $tail.Length)

        return Invoke-RestMethod -Uri $Uri -Method Post -Body $stream.ToArray() `
            -ContentType ("multipart/form-data; boundary=" + $boundary) -Headers $Headers
    } finally {
        $stream.Dispose()
    }
}

# Find the git remote that points at the GitHub repo; create one if absent.
function Resolve-GithubRemoteName {
    foreach ($line in (& git remote -v 2>$null)) {
        if ($line -match "^(\S+)\s+\S*github\.com[/:]$GithubOwner/$GithubRepo(\.git)?\s+\(fetch\)") {
            return $Matches[1]
        }
    }
    & git remote add github $GithubRepoUrl 2>&1 | Out-Null
    Write-Host "  [INFO] Added git remote 'github' -> $GithubRepoUrl" -ForegroundColor Gray
    return "github"
}

# 上传一个附件到已建好的 Gitee Release（与 EXE 同一套 multipart 口径）。
function Publish-GiteeAttachment {
    param(
        [string]$ReleaseId,
        [string]$FilePath,
        [string]$FileName
    )

    $uploadUrl = "https://gitee.com/api/v5/repos/$GiteeOwner/$GiteeRepo/releases/$ReleaseId/attach_files"
    $null = Invoke-MultipartUpload -Uri $uploadUrl `
        -Fields @{ access_token = $GiteeToken } `
        -FileField "file" -FilePath $FilePath -FileName $FileName
}

# 上传一个附件到已建好的 GitHub Release；同名附件先删再传，脚本重跑不会 422。
function Publish-GithubAsset {
    param(
        [string]$ReleaseId,
        [string]$FilePath,
        [string]$FileName,
        [hashtable]$Headers
    )

    $api = "https://api.github.com/repos/$GithubOwner/$GithubRepo"
    $existingAssets = @(Invoke-RestMethod -Uri "$api/releases/$ReleaseId/assets" -Method Get -Headers $Headers)
    foreach ($asset in $existingAssets) {
        if ($asset.name -eq $FileName) {
            Invoke-RestMethod -Uri "$api/releases/assets/$($asset.id)" -Method Delete -Headers $Headers | Out-Null
        }
    }

    $uploadUrl = "https://uploads.github.com/repos/$GithubOwner/$GithubRepo/releases/$ReleaseId/assets?name=$FileName"
    $bytes = [System.IO.File]::ReadAllBytes($FilePath)
    return Invoke-RestMethod -Uri $uploadUrl -Method Post -Body $bytes `
        -ContentType "application/octet-stream" -Headers $Headers
}

# ============================================
# 0. Pre-checks
# ============================================
Write-Host
Write-Host "========================================" -ForegroundColor Cyan
Write-Host "  wxd.files.winforms Auto Release Tool" -ForegroundColor Cyan
Write-Host "  (dual publish: Gitee + GitHub)" -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan
Write-Host

$GiteeToken = Resolve-ApiToken -EnvName "GITEE_TOKEN" -DisplayName "Gitee" -ScopeHint "projects"
if (-not $GiteeToken) {
    Write-Host "[ERROR] Gitee token cannot be empty. Cancelled." -ForegroundColor Red
    Read-Host "Press any key to exit..."
    exit 1
}

# GitHub is optional: without a token the script still publishes to Gitee only.
# 顺序：环境变量 → git 已存的凭据（凭据管理器，publish-github 一直走这条）→ 才交互索要。
# 从凭据管理器取到的那份只留在本进程，不回写环境变量，避免多一份长期存在的副本。
$GithubToken = if ($GiteeOnly) { $null } else {
    $fromEnv = [Environment]::GetEnvironmentVariable("GITHUB_TOKEN", "Process")
    if (-not $fromEnv) { $fromEnv = [Environment]::GetEnvironmentVariable("GITHUB_TOKEN", "User") }
    if ($fromEnv) { $fromEnv } else { Resolve-GitStoredCredential -HostName "github.com" }
}
if (-not $GithubToken -and -not $GiteeOnly) {
    Write-Host "[INFO] No GITHUB_TOKEN env var and no stored git credential for github.com." -ForegroundColor Yellow
    $GithubToken = Resolve-ApiToken -EnvName "GITHUB_TOKEN" -DisplayName "GitHub" -ScopeHint "repo (classic token)"
} elseif ($GithubToken -and -not [Environment]::GetEnvironmentVariable("GITHUB_TOKEN", "User")) {
    Write-Host "[INFO] GitHub credential taken from the git credential store (process only)." -ForegroundColor DarkGray
}

# Check csproj file
if (-not (Test-Path $CsprojPath)) {
    Write-Host "[ERROR] Project file not found: $CsprojPath" -ForegroundColor Red
    Read-Host "Press any key to exit..."
    exit 1
}

# ============================================
# 1. Input version number
# ============================================
if (-not $Version) {
    # Read current version from latest git tag as reference
    $currentTag = ""
    try {
        $currentTag = git describe --tags --abbrev=0 2>$null
        if ($currentTag -match "^v") {
            $currentTag = $currentTag.Substring(1)
        }
    } catch {}
    # ★ 自动计算下一个版本号（patch 自增）
    $suggestedVersion = ""
    if ($currentTag -match '^(\d+)\.(\d+)\.(\d+)\.(\d+)$') {
        $parts = $currentTag -split '\.'
        $nextPatch = [int]$parts[3] + 1
        $suggestedVersion = "$($parts[0]).$($parts[1]).$($parts[2]).$nextPatch"
    }

    if ($currentTag) {
        Write-Host "Current version: $currentTag" -ForegroundColor Yellow
    }
    if ($suggestedVersion) {
        Write-Host "Suggested next version: $suggestedVersion (press Enter to accept)" -ForegroundColor Green
    }

    $Version = Read-Host "Enter new version number (e.g. 1.0.2.4)"

    # ★ 如果用户直接回车且存在建议版本号，使用建议版本号
    if (-not $Version -and $suggestedVersion) {
        $Version = $suggestedVersion
        Write-Host "Using suggested version: $Version" -ForegroundColor Green
    }
}

if (-not $Version) {
    Write-Host "[ERROR] Version number cannot be empty." -ForegroundColor Red
    Read-Host "Press any key to exit..."
    exit 1
}

$TagName = "v$Version"
$ExeName = "wxd.files.winforms.exe"

# ============================================
# 2. Input release notes
# ============================================
if (-not $ReleaseNotes) {
    Write-Host
    Write-Host "Enter release notes (multi-line, empty line to finish):" -ForegroundColor Yellow
    $lines = @()
    while ($true) {
        $line = Read-Host ">"
        if (-not $line) { break }
        $lines += $line
    }
    $ReleaseNotes = $lines -join "`n"
}

if (-not $ReleaseNotes.Trim()) {
    Write-Host "[WARN] Release notes is empty, using default." -ForegroundColor Yellow
    $ReleaseNotes = "Release $TagName"
}

# ============================================
# 3. Confirm information
# ============================================
Write-Host
Write-Host "========================================" -ForegroundColor Cyan
Write-Host "  Release Information" -ForegroundColor Cyan
Write-Host "========================================"
Write-Host "  Version : $Version" -ForegroundColor White
Write-Host "  Tag     : $TagName" -ForegroundColor White
Write-Host "  File    : $ExeName" -ForegroundColor White
if ($GithubToken) {
    Write-Host "  Targets : Gitee + GitHub" -ForegroundColor White
} else {
    Write-Host "  Targets : Gitee only (no GitHub token)" -ForegroundColor Yellow
}
Write-Host "  Notes   :" -ForegroundColor White
foreach ($line in ($ReleaseNotes -split "`n")) {
    Write-Host "            $line" -ForegroundColor Gray
}
Write-Host "========================================"
Write-Host

if (-not $Yes) {
    $confirm = Read-Host "Confirm release? (y/n)"
    if ($confirm -ne 'y' -and $confirm -ne 'Y') {
        Write-Host "Release cancelled." -ForegroundColor Yellow
        Read-Host "Press any key to exit..."
        exit 0
    }
}

# ============================================
# 4. Build project
# ============================================
Write-Host
Write-Host "[1/8] Building project (dotnet publish)..." -ForegroundColor Cyan
Write-Host

# Clean old publish directory
if (Test-Path $PublishDir) {
    Remove-Item -Recurse -Force $PublishDir
}

$publishArgs = @(
    "publish", $CsprojPath,
    "-c", "Release",
    "-r", "win-x64",
    "-o", $PublishDir,
    "-p:Version=$Version",
    "-p:AssemblyVersion=$Version",
    "-p:FileVersion=$Version",
    "--self-contained", "false",
    "-p:PublishSingleFile=true",
    "-p:IncludeNativeLibrariesForSelfExtract=true"
)

$publishOutput = & dotnet $publishArgs 2>&1
$publishExitCode = $LASTEXITCODE

# Output build result
if ($publishOutput) {
    foreach ($line in $publishOutput) {
        if ($line -match "error") {
            Write-Host $line -ForegroundColor Red
        } elseif ($line -match "warning") {
            Write-Host $line -ForegroundColor Yellow
        } else {
            Write-Host $line -ForegroundColor Gray
        }
    }
}

if ($publishExitCode -ne 0) {
    Write-Host "[ERROR] Build failed, exit code: $publishExitCode" -ForegroundColor Red
    Read-Host "Press any key to exit..."
    exit 1
}

Write-Host "[1/8] Build successful!" -ForegroundColor Green

# ============================================
# 5. Locate published EXE (single-file mode)
# ============================================
Write-Host
Write-Host "[2/8] Locating published EXE..." -ForegroundColor Cyan

$ExeName = "wxd.files.winforms.exe"
$ExePath = Join-Path $PublishDir $ExeName

if (-not (Test-Path $ExePath)) {
    Write-Host "[ERROR] Published EXE not found: $ExePath" -ForegroundColor Red
    Read-Host "Press any key to exit..."
    exit 1
}

$exeSize = [math]::Round((Get-Item $ExePath).Length / 1MB, 2)
Write-Host "[2/8] EXE found: $ExeName ($exeSize MB)" -ForegroundColor Green

# ============================================
# 6. Generate MD5 (of EXE, not ZIP)
# ============================================
Write-Host
Write-Host "[3/8] Generating MD5 of EXE..." -ForegroundColor Cyan

$md5 = (Get-FileHash $ExePath -Algorithm MD5).Hash.ToLower()

# ★ 校验 MD5 有效性（32位十六进制）
if ([string]::IsNullOrEmpty($md5) -or $md5.Length -ne 32) {
    Write-Host "[ERROR] MD5 computation failed or invalid: '$md5'" -ForegroundColor Red
    Read-Host "Press any key to exit..."
    exit 1
}

Write-Host "[3/8] MD5 generated: $md5" -ForegroundColor Green

# ============================================
# 6b. 打包插件整包（仅 WPF）
#     一个插件一个模块 → 汇总成一个 plugins.zip + 一个 plugins.json：
#     商店从临时目录读整包与索引，用户选装时再复制进 .wxd-work\plugins。
# ============================================
$PluginZipPath = $null
$PluginIndexPath = $null
$PluginCount = 0

if ($Project -eq "wpf") {
    Write-Host
    Write-Host "[插件 1/3] 构建插件模块..." -ForegroundColor Cyan

    Add-Type -AssemblyName System.IO.Compression.FileSystem

    $pluginProjects = @(Get-ChildItem -Path $PSScriptRoot -Directory -Filter "wxd.files.wpf.Plugin.*" |
        Where-Object { Test-Path (Join-Path $_.FullName "plugin.json") } |
        Sort-Object Name)

    if ($pluginProjects.Count -eq 0) {
        Write-Host "  [INFO] 没有发现插件模块（wxd.files.wpf.Plugin.*），跳过插件打包" -ForegroundColor Yellow
    } else {
        $bundleRoot = Join-Path $PSScriptRoot "dist\plugin-bundle"
        if (Test-Path $bundleRoot) { Remove-Item -Recurse -Force $bundleRoot }
        New-Item -ItemType Directory -Path $bundleRoot -Force | Out-Null

        $pluginTime = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
        # 用普通数组而不是 ArrayList：JavaScriptSerializer 序列化嵌套的 ArrayList 会报循环引用
        $entries = @()
        # 随主程序预装的插件目录名（store.json 里 defaultInstall=true 的那些）
        $defaultDirs = @()

        foreach ($proj in $pluginProjects) {
            $csproj = Get-ChildItem -Path $proj.FullName -Filter "*.csproj" | Select-Object -First 1
            if (-not $csproj) {
                Write-Host "  [WARN] $($proj.Name) 下没有 csproj，已跳过" -ForegroundColor Yellow
                continue
            }

            Write-Host "  构建 $($proj.Name) ..." -ForegroundColor Gray
            $buildOutput = & dotnet build $csproj.FullName -c Release -v m 2>&1
            if ($LASTEXITCODE -ne 0) {
                Write-Host "[ERROR] 插件构建失败：$($proj.Name)" -ForegroundColor Red
                $buildOutput | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
                Read-Host "Press any key to exit..."
                exit 1
            }

            $manifestPath = Join-Path $proj.FullName "plugin.json"
            $manifest = Get-Content $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json

            # 商店元数据（分类、标签、主页、图标、更新说明）放可选的 store.json，没有就用默认值
            $storePath = Join-Path $proj.FullName "store.json"
            $store = $null
            if (Test-Path $storePath) { $store = Get-Content $storePath -Raw -Encoding UTF8 | ConvertFrom-Json }

            # 包内目录名：store.json 的 path 优先，否则用插件 Id（Id 本身就要能当目录名）
            $dirName = if ($store -and $store.path) { [string]$store.path } else { [string]$manifest.id }
            if (-not $dirName -or $dirName -match '[\\/]' -or $dirName -match '\.\.') {
                Write-Host "[ERROR] 插件 $($proj.Name) 的包内目录名不合法：$dirName" -ForegroundColor Red
                Read-Host "Press any key to exit..."
                exit 1
            }

            $pluginOutDir = Join-Path $proj.FullName "bin\Release\net10.0-windows7.0"
            $entryAssembly = [string]$manifest.entryAssembly
            if (-not $entryAssembly -or -not (Test-Path (Join-Path $pluginOutDir $entryAssembly))) {
                $found = Get-ChildItem -Path (Join-Path $proj.FullName "bin\Release") -Recurse -Filter $entryAssembly -ErrorAction SilentlyContinue |
                    Select-Object -First 1
                if (-not $found) {
                    Write-Host "[ERROR] 找不到插件入口程序集：$entryAssembly（$($proj.Name)）" -ForegroundColor Red
                    Read-Host "Press any key to exit..."
                    exit 1
                }
                $pluginOutDir = $found.DirectoryName
            }

            $stageDir = Join-Path $bundleRoot $dirName
            New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
            Copy-Item $manifestPath (Join-Path $stageDir "plugin.json") -Force

            # 契约程序集不打包：宿主自带一份，插件目录里再放一份会各加载各的
            Get-ChildItem -Path $pluginOutDir -Filter "*.dll" |
                Where-Object { $_.Name -notlike "wxd.files.wpf.Plugins.Abstractions*" } |
                ForEach-Object { Copy-Item $_.FullName (Join-Path $stageDir $_.Name) -Force }

            # 先把可选项算成确定的值再进哈希表：$(if …) 包空数组会变成 $null，
            # 而 JavaScriptSerializer 序列化到 $null 会在反射里报循环引用
            $category = "未分类"
            if ($store -and $store.category) { $category = [string]$store.category }

            $tagList = @()
            if ($store -and $store.tags) { $tagList = @($store.tags) }

            $notes = ""
            if ($store -and $store.releaseNotes) { $notes = [string]$store.releaseNotes }

            $homepage = ""
            if ($store -and $store.homepage) { $homepage = [string]$store.homepage }

            $iconUrl = ""
            if ($store -and $store.iconUrl) { $iconUrl = [string]$store.iconUrl }

            # 是否随主程序预装由 store.json 的 defaultInstall 决定：
            # 工具插件默认 false——发布包里只出现在商店里，用户自己装；
            # 这样装完主程序就能对比「未安装 / 安装 / 安装后」三种状态。
            $defaultInstall = $false
            if ($store -and $store.defaultInstall) { $defaultInstall = $true }
            # 基础组件（plugin.json 里 Required=true）必须随主程序附带：宿主强依赖它，不给卸载与禁用
            if ($manifest.required) { $defaultInstall = $true }
            if ($defaultInstall) { $defaultDirs += $dirName }

            $entry = [ordered]@{
                id           = [string]$manifest.id
                name         = [string]$manifest.name
                version      = [string]$manifest.version
                description  = [string]$manifest.description
                author       = [string]$manifest.author
                category     = $category
                tags         = $tagList
                apiVersion   = [int]$manifest.apiVersion
                path         = $dirName
                updatedAt    = $pluginTime
                releaseNotes = $notes
                homepage     = $homepage
                iconUrl      = $iconUrl
            }
            $entries += $entry

            Write-Host "  已收集 $dirName（$($manifest.name) v$($manifest.version)）" -ForegroundColor Gray
        }

        if ($entries.Count -eq 0) {
            Write-Host "  [WARN] 没有收集到任何插件，跳过整包打包" -ForegroundColor Yellow
        } else {
            Write-Host
            Write-Host "[插件 2/3] 生成 plugins.zip ..." -ForegroundColor Cyan

            $PluginZipPath = Join-Path $PublishDir "plugins.zip"
            if (Test-Path $PluginZipPath) { Remove-Item -Force $PluginZipPath }
            [System.IO.Compression.ZipFile]::CreateFromDirectory($bundleRoot, $PluginZipPath)

            $zipMd5 = (Get-FileHash $PluginZipPath -Algorithm MD5).Hash.ToLower()
            $zipSha = (Get-FileHash $PluginZipPath -Algorithm SHA256).Hash.ToLower()
            $zipSize = (Get-Item $PluginZipPath).Length

            Write-Host "[插件 3/3] 生成 plugins.json ..." -ForegroundColor Cyan

            $indexObject = [ordered]@{
                generatedAt = $pluginTime
                bundle      = [ordered]@{
                    file      = "plugins.zip"
                    md5       = $zipMd5
                    sha256    = $zipSha
                    size      = $zipSize
                    version   = $Version
                    updatedAt = $pluginTime
                }
                plugins     = $entries
            }

            # 用 ConvertTo-Json 生成索引；再把 \uXXXX 还原成字符，索引文件能直接打开看。
            # （JavaScriptSerializer 序列化这里的 [ordered] 字典会报循环引用，踩过坑就不再用它）
            $indexJson = $indexObject | ConvertTo-Json -Depth 8
            $indexJson = [regex]::Replace($indexJson, '\\u([0-9a-fA-F]{4})', {
                param($m)
                [char][Convert]::ToInt32($m.Groups[1].Value, 16)
            })

            $PluginIndexPath = Join-Path $PublishDir "plugins.json"
            [System.IO.File]::WriteAllText(
                $PluginIndexPath,
                $indexJson,
                (New-Object System.Text.UTF8Encoding($false)))

            # 随主程序附带一份：只预装标记了 defaultInstall 的插件（默认插件直接就位，商店断网时也能从本地源装）。
            # 其余插件只进整包与索引，用户在商店里自行安装。
            $deployRoot = Join-Path $PublishDir ".wxd-work\plugins"
            New-Item -ItemType Directory -Path $deployRoot -Force | Out-Null
            foreach ($dir in $defaultDirs) {
                Copy-Item (Join-Path $bundleRoot $dir) $deployRoot -Recurse -Force
            }

            $PluginCount = $entries.Count
            $zipMb = [math]::Round($zipSize / 1MB, 2)
            Write-Host "[插件] 整包就绪：$PluginCount 个插件，$zipMb MB，MD5 $zipMd5" -ForegroundColor Green
            $preinstalled = $defaultDirs.Count
            $optional = $entries.Count - $preinstalled
            Write-Host "  预装 $preinstalled 个（$($defaultDirs -join ', ')）；其余 $optional 个默认未安装，在插件商店里安装" -ForegroundColor Gray
        }
    }
}

# ============================================
# 7. Create Git Tag, push master + tag to both remotes
# ============================================
Write-Host
Write-Host "[4/8] Creating Git Tag..." -ForegroundColor Cyan

# Create tag only (no commit of md5.txt)
git tag -a $TagName -m "$ReleaseNotes" 2>$null
if ($LASTEXITCODE -ne 0) {
    Write-Host "[WARN] Tag creation may have failed (may already exist), continuing..." -ForegroundColor Yellow
}

$GithubRemoteName = $null
if ($GithubToken) {
    $GithubRemoteName = Resolve-GithubRemoteName
}

Write-Host "  Pushing master + tag to Gitee ($GiteeRemoteName)..."
git push $GiteeRemoteName master 2>&1 | ForEach-Object { Write-Host "  $_" -ForegroundColor Gray }
git push $GiteeRemoteName $TagName 2>&1 | ForEach-Object { Write-Host "  $_" -ForegroundColor Gray }

if ($GithubRemoteName) {
    Write-Host "  Pushing master + tag to GitHub ($GithubRemoteName)..."
    git push $GithubRemoteName master 2>&1 | ForEach-Object { Write-Host "  $_" -ForegroundColor Gray }
    git push $GithubRemoteName $TagName 2>&1 | ForEach-Object { Write-Host "  $_" -ForegroundColor Gray }
}

Write-Host "[4/8] Tag pushed" -ForegroundColor Green

# ============================================
# 8. Create Gitee Release via API
# ============================================
Write-Host
Write-Host "[5/8] Creating Gitee Release..." -ForegroundColor Cyan

# ★ 双引号串里反引号是转义符，字面反引号要写成 ``；MD5 必须保持 `xxx` 反引号包裹，
#   已发布的旧客户端只认这种写法，去掉反引号会让它解析不到校验值而拒绝更新
$releaseTime = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
$releaseBody = "## $TagName`n`n**Release Time**: $releaseTime`n`n$ReleaseNotes`n`n---`n`n**MD5**: ``${md5}```n**File**: $ExeName`n**Size**: $exeSize MB"

# ★ 使用 JavaScriptSerializer 替代 ConvertTo-Json，避免中文字符被转义为 \uXXXX 导致乱码
Add-Type -AssemblyName System.Web.Extensions
$serializer = New-Object System.Web.Script.Serialization.JavaScriptSerializer
$apiBody = $serializer.Serialize(@{
    access_token     = $GiteeToken
    tag_name         = $TagName
    name             = $TagName
    body             = $releaseBody
    target_commitish = "master"
    prerelease       = $false
})

$utf8Bytes = [System.Text.Encoding]::UTF8.GetBytes($apiBody)

try {
    $releaseResponse = Invoke-RestMethod `
        -Uri "https://gitee.com/api/v5/repos/$GiteeOwner/$GiteeRepo/releases" `
        -Method Post `
        -Body $utf8Bytes `
        -ContentType "application/json; charset=utf-8"

    $releaseId = $releaseResponse.id
    # Fallback: if html_url is empty, construct it manually
    $releaseUrl = if ($releaseResponse.html_url) { 
        $releaseResponse.html_url 
    } else { 
        "https://gitee.com/$GiteeOwner/$GiteeRepo/releases/$TagName" 
    }
    Write-Host "[5/8] Release created successfully!" -ForegroundColor Green
    Write-Host "  Release ID : $releaseId" -ForegroundColor Gray
    Write-Host "  URL        : $releaseUrl" -ForegroundColor Cyan
} catch {
    $errorMsg = $_.Exception.Message
    Write-Host "[ERROR] Create Release failed: $errorMsg" -ForegroundColor Red

    if ($errorMsg -match "401" -or $errorMsg -match "403" -or $errorMsg -match "Unauthorized") {
        Write-Host "  Please check that GITEE_TOKEN is correct and has 'projects' permission." -ForegroundColor Yellow
    }
    if ($errorMsg -match "422|already|exist") {
        Write-Host "  A Release for this Tag may already exist. Please check." -ForegroundColor Yellow
    }

    Read-Host "Press any key to exit..."
    exit 1
}

# ============================================
# 9. Upload EXE as attachment (Win10/Win11 compatible)
# ============================================
Write-Host
Write-Host "[6/8] Uploading EXE as attachment..." -ForegroundColor Cyan

try {
    $uploadUrl = "https://gitee.com/api/v5/repos/$GiteeOwner/$GiteeRepo/releases/$releaseId/attach_files"

    $null = Invoke-MultipartUpload -Uri $uploadUrl `
        -Fields @{ access_token = $GiteeToken } `
        -FileField "file" -FilePath $ExePath -FileName $ExeName

    Write-Host "[6/8] EXE uploaded successfully!" -ForegroundColor Green
} catch {
    $errorMsg = $_.Exception.Message
    Write-Host "[WARN] EXE upload failed: $errorMsg" -ForegroundColor Yellow
    Write-Host "  You can upload $ExeName manually on the Release page later." -ForegroundColor Yellow
}

# 插件整包与索引：商店靠这两个附件展示与安装（缺了插件商店就没有远程源）
if ($PluginZipPath -and $PluginIndexPath) {
    foreach ($pair in @(
            @{ Path = $PluginIndexPath; Name = "plugins.json" },
            @{ Path = $PluginZipPath; Name = "plugins.zip" })) {
        try {
            Publish-GiteeAttachment -ReleaseId $releaseId -FilePath $pair.Path -FileName $pair.Name
            Write-Host "  $($pair.Name) uploaded to Gitee." -ForegroundColor Green
        } catch {
            $errorMsg = $_.Exception.Message
            Write-Host "[WARN] $($pair.Name) upload to Gitee failed: $errorMsg" -ForegroundColor Yellow
            Write-Host "  You can upload $($pair.Name) manually on the Release page later." -ForegroundColor Yellow
        }
    }
}

# ============================================
# 10. Publish the same release to GitHub (skipped without token)
# ============================================
$githubReleaseUrl = $null

if (-not $GithubToken) {
    Write-Host
    Write-Host "[7/8] [8/8] GitHub publishing skipped (no GITHUB_TOKEN and no stored git credential)." -ForegroundColor Yellow
} else {
    # api.github.com 只接受 TLS 1.2，PS 5.1 默认协议可能更低
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

    $ghApi = "https://api.github.com/repos/$GithubOwner/$GithubRepo"
    $ghHeaders = @{
        "Authorization" = "token $GithubToken"
        "Accept"        = "application/vnd.github+json"
        "User-Agent"    = "wxd.files.winforms release script"
    }

    Write-Host
    Write-Host "[7/8] Creating GitHub Release..." -ForegroundColor Cyan

    $ghPayload = $serializer.Serialize(@{
        tag_name         = $TagName
        name             = $TagName
        body             = $releaseBody
        target_commitish = "master"
        prerelease       = $false
        draft            = $false
    })
    $ghBytes = [System.Text.Encoding]::UTF8.GetBytes($ghPayload)

    $ghReleaseId = $null
    try {
        # 先查该 Tag 是否已有 Release：存在就改正文复用 id，脚本重跑不会被 422 挡住
        $ghRelease = $null
        try {
            $ghRelease = Invoke-RestMethod -Uri "$ghApi/releases/tags/$TagName" -Method Get -Headers $ghHeaders
        } catch {
            $ghRelease = $null
        }

        if ($ghRelease) {
            $ghReleaseId = $ghRelease.id
            Invoke-RestMethod -Uri "$ghApi/releases/$ghReleaseId" -Method Patch `
                -Body $ghBytes -ContentType "application/json; charset=utf-8" -Headers $ghHeaders | Out-Null
            Write-Host "[7/8] GitHub Release updated (already existed for this tag)." -ForegroundColor Green
        } else {
            $ghRelease = Invoke-RestMethod -Uri "$ghApi/releases" -Method Post `
                -Body $ghBytes -ContentType "application/json; charset=utf-8" -Headers $ghHeaders
            $ghReleaseId = $ghRelease.id
            Write-Host "[7/8] GitHub Release created successfully!" -ForegroundColor Green
        }

        $githubReleaseUrl = if ($ghRelease.html_url) {
            $ghRelease.html_url
        } else {
            "https://github.com/$GithubOwner/$GithubRepo/releases/tag/$TagName"
        }
        Write-Host "  Release ID : $ghReleaseId" -ForegroundColor Gray
        Write-Host "  URL        : $githubReleaseUrl" -ForegroundColor Cyan
    } catch {
        $errorMsg = $_.Exception.Message
        Write-Host "[WARN] GitHub Release creation failed: $errorMsg" -ForegroundColor Yellow
        if ($errorMsg -match "401|403|Bad credentials") {
            Write-Host "  Please check that the GitHub credential (GITHUB_TOKEN or the git credential store) is correct and has 'repo' scope." -ForegroundColor Yellow
        }
    }

    if ($ghReleaseId) {
        Write-Host
        Write-Host "[8/8] Uploading EXE to GitHub Release..." -ForegroundColor Cyan

        $ghUploadUrl = "https://uploads.github.com/repos/$GithubOwner/$GithubRepo/releases/$ghReleaseId/assets?name=$ExeName"

        try {
            # 同名附件会 422，先删旧的再传，保证重复执行也能得到最新文件
            $existingAssets = @(Invoke-RestMethod -Uri "$ghApi/releases/$ghReleaseId/assets" -Method Get -Headers $ghHeaders)
            foreach ($asset in $existingAssets) {
                if ($asset.name -eq $ExeName) {
                    Invoke-RestMethod -Uri "$ghApi/releases/assets/$($asset.id)" -Method Delete -Headers $ghHeaders | Out-Null
                }
            }

            # GitHub 收原始字节体即可，不需要 curl；token 只走请求头，不进命令行
            $exeBytes = [System.IO.File]::ReadAllBytes($ExePath)
            $ghAsset = Invoke-RestMethod -Uri $ghUploadUrl -Method Post -Body $exeBytes `
                -ContentType "application/octet-stream" -Headers $ghHeaders

            if ($ghAsset.id) {
                Write-Host "[8/8] EXE uploaded to GitHub successfully! ($($ghAsset.size) bytes)" -ForegroundColor Green
            } else {
                Write-Host "[WARN] GitHub EXE upload returned no asset id." -ForegroundColor Yellow
                Write-Host "  You can upload $ExeName manually on the Release page later." -ForegroundColor Yellow
            }
        } catch {
            $errorMsg = $_.Exception.Message
            Write-Host "[WARN] GitHub EXE upload failed: $errorMsg" -ForegroundColor Yellow
            Write-Host "  You can upload $ExeName manually on the Release page later." -ForegroundColor Yellow
        }

        # 插件整包与索引：与 Gitee 同一对文件，保证两个镜像内容一致
        if ($PluginZipPath -and $PluginIndexPath) {
            foreach ($pair in @(
                    @{ Path = $PluginIndexPath; Name = "plugins.json" },
                    @{ Path = $PluginZipPath; Name = "plugins.zip" })) {
                try {
                    $asset = Publish-GithubAsset -ReleaseId $ghReleaseId -FilePath $pair.Path -FileName $pair.Name -Headers $ghHeaders
                    if ($asset.id) {
                        Write-Host "  $($pair.Name) uploaded to GitHub. ($($asset.size) bytes)" -ForegroundColor Green
                    } else {
                        Write-Host "[WARN] GitHub $($pair.Name) upload returned no asset id." -ForegroundColor Yellow
                    }
                } catch {
                    $errorMsg = $_.Exception.Message
                    Write-Host "[WARN] $($pair.Name) upload to GitHub failed: $errorMsg" -ForegroundColor Yellow
                    Write-Host "  You can upload $($pair.Name) manually on the Release page later." -ForegroundColor Yellow
                }
            }
        }
    }
}

# ============================================
# Done
# ============================================
Write-Host
Write-Host "========================================" -ForegroundColor Green
Write-Host "  Release Complete!" -ForegroundColor Green
Write-Host "========================================" -ForegroundColor Green
Write-Host "  Version : $TagName" -ForegroundColor White
Write-Host "  MD5     : $md5" -ForegroundColor White
Write-Host "  File    : $ExeName (${exeSize} MB)" -ForegroundColor White
if ($PluginCount -gt 0) {
    $pluginMb = [math]::Round((Get-Item $PluginZipPath).Length / 1MB, 2)
    Write-Host "  Plugins : $PluginCount 个，plugins.zip ${pluginMb} MB（已随包附带并上传双镜像）" -ForegroundColor White
}
Write-Host "  Gitee   : $releaseUrl" -ForegroundColor Cyan
if ($githubReleaseUrl) {
    Write-Host "  GitHub  : $githubReleaseUrl" -ForegroundColor Cyan
} else {
    Write-Host "  GitHub  : not published" -ForegroundColor Yellow
}
Write-Host "========================================" -ForegroundColor Green
Write-Host

if (-not $Yes) {
    Read-Host "Press any key to exit..."
}
