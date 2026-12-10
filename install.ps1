<#
.SYNOPSIS
    cfst Windows 安装器（对齐 install.sh 功能）

.DESCRIPTION
    从 GitHub Releases 的 latest.json 读取版本与资产信息，下载匹配的 windows-x64
    软件包，校验文件大小与 SHA-256，安装到独立版本目录，并生成固定启动器。
    重复执行同一条命令即可检查更新。

.PARAMETER Force
    强制重装当前版本，并允许降级。

.PARAMETER ManifestUrl
    覆盖 latest.json 地址（默认 CFST_MANIFEST_URL 或项目 Release 地址）。

.PARAMETER Target
    覆盖平台识别。当前仅支持 windows-x64。

.PARAMETER InstallDir
    安装目录（位置参数）。默认 CFST_HOME 或 $env:LOCALAPPDATA\Programs\cfst。

.EXAMPLE
    .\install.ps1
    .\install.ps1 -Force
    .\install.ps1 D:\apps\cfst
    .\install.ps1 -Target windows-x64 D:\apps\cfst
#>

[CmdletBinding()]
param(
    [switch]$Force,
    [string]$ManifestUrl,
    [string]$Target,
    [Parameter(Position = 0)]
    [string]$InstallDir
)

$ErrorActionPreference = 'Stop'

$PROGRAM            = 'cfst'
$REPO_OWNER         = 'codingriver'
$REPO_NAME          = 'CloudflareSpeedTest-CSharp'
$DEFAULT_MANIFEST   = "https://github.com/${REPO_OWNER}/${REPO_NAME}/releases/latest/download/latest.json"
$DEFAULT_INSTALLDIR = Join-Path $env:LOCALAPPDATA "Programs\${PROGRAM}"
$SUPPORTED_TARGETS  = @('windows-x64')

# GitHub 加速镜像（与 install.sh 保持一致，国内网络可自动回退）
$GITHUB_MIRRORS = @(
    'https://gh-proxy.303066.xyz',
    'https://gh-proxy.com',
    'https://gh-proxy.org',
    'https://mirror.ghproxy.com',
    'https://ghfast.top',
    'https://ghp.ci',
    'https://gh.kk.cc',
    'https://gh.aptv.app',
    'https://gh.927223.xyz',
    'https://gh.haonice.com',
    'https://github.akams.cn',
    'https://ui.ghproxy.cc',
    'https://gh.ddc.top',
    'https://gh-proxy.net',
    'https://hub.gitmirror.com',
    'https://github.moeyy.xyz',
    'https://ghfie.geekertao.top',
    'https://proxy.606055.xyz'
)

if (-not $ManifestUrl) { $ManifestUrl = if ($env:CFST_MANIFEST_URL) { $env:CFST_MANIFEST_URL } else { $DEFAULT_MANIFEST } }
if (-not $InstallDir)  { $InstallDir  = if ($env:CFST_HOME)         { $env:CFST_HOME }         else { $DEFAULT_INSTALLDIR } }
if (-not $Target)      { $Target      = 'windows-x64' }

function Write-Log  { param([string]$m) Write-Host $m }
function Write-Die  { param([string]$m) throw $m }
function Write-Step { param([string]$m) Write-Host "  $m" -ForegroundColor DarkGray }

$tmpDir = ''
function Cleanup {
    if ($tmpDir -and (Test-Path -LiteralPath $tmpDir)) {
        Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
trap { Cleanup }

# 镜像 URL 拼接：仅对 github.com / raw.githubusercontent.com / objects.githubusercontent.com 生效
function Get-MirrorUrl {
    param([string]$Mirror, [string]$Url)
    $m = $Mirror.TrimEnd('/')
    if ($Url -match '^https://(github\.com|raw\.githubusercontent\.com|objects\.githubusercontent\.com)/') {
        return "$m/$Url"
    }
    return $null
}

# 带镜像回退的下载：网络类错误自动切换镜像
function Download-File {
    param([string]$Url, [string]$Out)

    $attempts = @($Url)
    foreach ($mirror in $GITHUB_MIRRORS) {
        $mu = Get-MirrorUrl -Mirror $mirror -Url $Url
        if ($mu) { $attempts += $mu }
    }

    $lastError = ''
    foreach ($u in $attempts) {
        Write-Log "Downloading: $u"
        try {
            $wc = New-Object System.Net.WebClient
            $wc.Headers.Add('User-Agent', 'cfst-installer')
            try {
                $wc.DownloadFile($u, $Out)
                if ((Get-Item -LiteralPath $Out).Length -gt 0) { return }
            } finally {
                $wc.Dispose()
            }
            $lastError = 'downloaded file is empty'
        } catch {
            $lastError = $_.Exception.Message
        }
        if (Test-Path -LiteralPath $Out) { Remove-Item -LiteralPath $Out -Force -ErrorAction SilentlyContinue }
    }
    Write-Die "failed to download $Url : $lastError"
}

function Get-JsonAsset {
    param([object]$Manifest, [string]$AssetName)
    @($Manifest.assets | Where-Object { $_.name -eq $AssetName })
}

function Get-FileSha256 {
    param([string]$File)
    (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Test-Sha256 { param([string]$s) $s -match '^[0-9a-f]{64}$' }

# 版本比较：去 v 前缀，按前 3 段数值比较。返回 -1/0/1
function Compare-Version {
    param([string]$A, [string]$B)
    $pa = @(($A -replace '^v', '') -split '[.-]')
    $pb = @(($B -replace '^v', '') -split '[.-]')
    for ($i = 0; $i -lt 3; $i++) {
        $ai = 0; $bi = 0
        if ($i -lt $pa.Count) { [void][int]::TryParse($pa[$i], [ref]$ai) }
        if ($i -lt $pb.Count) { [void][int]::TryParse($pb[$i], [ref]$bi) }
        if ($ai -gt $bi) { return 1 }
        if ($ai -lt $bi) { return -1 }
    }
    return 0
}

# 校验压缩包内路径：必须全部位于期望顶层目录内，禁止绝对路径与 .. 穿越
# 用 tar -tzf 列条目（与 install.sh 一致），传相对文件名以兼容 GNU tar 与 bsdtar
function Test-ArchivePaths {
    param([string]$WorkDir, [string]$ArchiveName, [string]$Top)
    Push-Location -LiteralPath $WorkDir
    try {
        $lines = @(& tar.exe -tzf $ArchiveName 2>$null)
        if ($LASTEXITCODE -ne 0) { return $false }
        $ok = $true; $seen = $false
        foreach ($name in $lines) {
            $name = $name -replace '\\', '/'
            if ([string]::IsNullOrEmpty($name) -or $name.StartsWith('/') -or $name -match '(^|/)\.\.(/|$)') { $ok = $false; break }
            if (-not ($name -eq $Top -or $name.StartsWith("$Top/"))) { $ok = $false; break }
            $seen = $true
        }
        return ($ok -and $seen)
    } finally { Pop-Location }
}

function Write-Launcher {
    param([string]$Launcher)
    $cmd = @"
@echo off
setlocal
set "CFST_HOME=%~dp0"
for /f "usebackq delims=" %%i in ("%CFST_HOME%.current-release") do set "CURRENT=%%i"
if not defined CURRENT (
  echo cfst: invalid current release 1>&2
  exit /b 1
)
"%CFST_HOME%releases\%CURRENT%\${PROGRAM}.exe" %*
"@
    $tmp = "$Launcher.tmp.$PID"
    [System.IO.File]::WriteAllText($tmp, $cmd, [System.Text.Encoding]::ASCII)
    Move-Item -LiteralPath $tmp -Destination $Launcher -Force
}

function Copy-DefaultConfig {
    param([string]$Src, [string]$Dst)
    if (-not (Test-Path -LiteralPath $Src -PathType Container)) { return }
    Get-ChildItem -LiteralPath $Src -File -Recurse | ForEach-Object {
        $rel = $_.FullName.Substring($Src.Length).TrimStart('\', '/')
        $target = Join-Path $Dst $rel
        if (-not (Test-Path -LiteralPath $target)) {
            $parent = Split-Path -Parent $target
            New-Item -ItemType Directory -Path $parent -Force | Out-Null
            Copy-Item -LiteralPath $_.FullName -Destination $target
        }
    }
}

# ===== 前置检查 =====
if ($SUPPORTED_TARGETS -notcontains $Target) {
    Write-Die "unsupported target: $Target (supported: $($SUPPORTED_TARGETS -join ', '))"
}
foreach ($cmd in @('tar.exe')) {
    if (-not (Get-Command $cmd -ErrorAction SilentlyContinue)) {
        Write-Die "required command not found: $cmd（Windows 10 1803+ 自带 tar.exe）"
    }
}
New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
$InstallDir = (Resolve-Path -LiteralPath $InstallDir).Path

$tmpDir = Join-Path $InstallDir (".install-tmp.$PID")
New-Item -ItemType Directory -Path $tmpDir -Force | Out-Null

Write-Log 'cfst installer'
Write-Step "install dir: $InstallDir"
Write-Step "target:      $Target"
Write-Step "manifest:    $ManifestUrl"

# ===== 读取清单 =====
$manifestFile = Join-Path $tmpDir 'latest.json'
Download-File -Url $ManifestUrl -Out $manifestFile
try {
    $manifest = Get-Content -LiteralPath $manifestFile -Raw -Encoding UTF8 | ConvertFrom-Json
} catch {
    Write-Die "failed to parse manifest: $($_.Exception.Message)"
}

$assetName = "${PROGRAM}-${Target}.tar.gz"
$matches = @(Get-JsonAsset -Manifest $manifest -AssetName $assetName)
if ($matches.Count -ne 1) { Write-Die "manifest does not contain exactly one asset named $assetName" }
$asset = $matches[0]
$version      = [string]$manifest.version
$assetUrl     = [string]$asset.url
$expectedSize = [string]$asset.size
$expectedSha  = [string]$asset.sha256

if ($version -notmatch '^[0-9A-Za-z.+-]+$') { Write-Die "invalid manifest version: $version" }
if ($assetUrl -notmatch '^https?://')       { Write-Die "invalid asset URL: $assetUrl" }
if ($expectedSize -notmatch '^[0-9]+$')     { Write-Die "invalid asset size: $expectedSize" }
if (-not (Test-Sha256 $expectedSha))        { Write-Die "invalid asset sha256: $expectedSha" }

# ===== 本地版本比对 =====
$versionFile = Join-Path $InstallDir '.installed-version'
$localVersion = ''
if (Test-Path -LiteralPath $versionFile) { $localVersion = (Get-Content -LiteralPath $versionFile -Raw).Trim() }
Write-Step "local:       $(if ($localVersion) { $localVersion } else { 'none' })"
Write-Step "remote:      $version"

if ($localVersion -and -not $Force) {
    $cmp = Compare-Version -A $localVersion -B $version
    $currentFile = Join-Path $InstallDir '.current-release'
    $launcher = Join-Path $InstallDir "${PROGRAM}.cmd"
    if ($cmp -eq 0 -and (Test-Path -LiteralPath $currentFile) -and (Test-Path -LiteralPath $launcher)) {
        Write-Log 'Already up to date.'
        Cleanup
        return
    }
    if ($cmp -gt 0) {
        Write-Log 'Local version is newer than remote; skipped. Use -Force to downgrade.'
        Cleanup
        return
    }
}

# ===== 下载并校验包 =====
Write-Log "Downloading $assetName..."
$archiveFile = Join-Path $tmpDir $assetName
Download-File -Url $assetUrl -Out $archiveFile

$actualSize = (Get-Item -LiteralPath $archiveFile).Length
if ("$actualSize" -ne $expectedSize) { Write-Die "size mismatch: expected $expectedSize, got $actualSize" }
$actualSha = Get-FileSha256 -File $archiveFile
if ($actualSha -ne $expectedSha)     { Write-Die "sha256 mismatch: expected $expectedSha, got $actualSha" }

$topDir = "${PROGRAM}-${Target}"
if (-not (Test-ArchivePaths -WorkDir $tmpDir -ArchiveName $assetName -Top $topDir)) { Write-Die 'archive contains invalid paths' }

# ===== 解压与包内校验（相对路径，兼容 GNU tar / bsdtar）=====
$extractDir = Join-Path $tmpDir 'extract'
New-Item -ItemType Directory -Path $extractDir -Force | Out-Null
Push-Location -LiteralPath $tmpDir
try { & tar.exe -xzf $assetName -C 'extract' } finally { Pop-Location }
if ($LASTEXITCODE -ne 0) { Write-Die 'failed to extract archive' }
$packageDir = Join-Path $extractDir $topDir
if (-not (Test-Path -LiteralPath $packageDir -PathType Container)) { Write-Die "package top directory missing: $topDir" }

$pkgVersionFile = Join-Path $packageDir 'VERSION'
if (-not (Test-Path -LiteralPath $pkgVersionFile)) { Write-Die 'package VERSION missing' }
if ((Get-Content -LiteralPath $pkgVersionFile -Raw).Trim() -ne $version) { Write-Die 'package VERSION does not match manifest' }

$exePath = Join-Path $packageDir "${PROGRAM}.exe"
if (-not (Test-Path -LiteralPath $exePath)) { Write-Die "package executable missing: ${PROGRAM}.exe" }
$programVersion = (& $exePath --version 2>$null | Out-String).Trim()
if ($programVersion -ne $version) { Write-Die "program --version ($programVersion) does not match manifest ($version)" }

# ===== 安装 =====
$shaPrefix   = $expectedSha.Substring(0, 8)
$releaseName = "${version}-${Target}-${shaPrefix}"
$releaseParent = Join-Path $InstallDir 'releases'
New-Item -ItemType Directory -Path $releaseParent -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $InstallDir 'config') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $InstallDir 'data')   -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $InstallDir 'res')    -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $InstallDir 'publish') -Force | Out-Null
Copy-DefaultConfig -Src (Join-Path $packageDir 'config') -Dst (Join-Path $InstallDir 'config')

$releaseDir = Join-Path $releaseParent $releaseName
if (Test-Path -LiteralPath $releaseDir) { Remove-Item -LiteralPath $releaseDir -Recurse -Force }
Move-Item -LiteralPath $packageDir -Destination $releaseDir

$curTmp = "$versionFile.tmp.$PID"
[System.IO.File]::WriteAllText($curTmp, "$version`n", [System.Text.Encoding]::ASCII)
Move-Item -LiteralPath $curTmp -Destination $versionFile -Force

$currentFile = Join-Path $InstallDir '.current-release'
$curTmp2 = "$currentFile.tmp.$PID"
[System.IO.File]::WriteAllText($curTmp2, "$releaseName`n", [System.Text.Encoding]::ASCII)
Move-Item -LiteralPath $curTmp2 -Destination $currentFile -Force

Write-Launcher -Launcher (Join-Path $InstallDir "${PROGRAM}.cmd")

Write-Log "Installed cfst $version."
Write-Log "Run: $(Join-Path $InstallDir "${PROGRAM}.cmd")"
Cleanup
