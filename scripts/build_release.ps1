<#
.SYNOPSIS
    构建 Sonora 正式发布产物（独立单文件、更新包、latest.json 与免管理员教室安装器）。
.DESCRIPTION
    自动读取 Sonora.csproj 中的 <Version>，执行 win-x64 自包含单文件发布，
    并在 dist/ 下生成：
      1) Sonora_win-x64_<version>.zip
      2) latest.json（自动计算上述 zip 的 SHA-256）
      3) Sonora_Installer_<version>.zip（含发布产物、install.ps1 与 一键安装.cmd）
#>

[CmdletBinding()]
param(
    [string]$DotnetExe = "dotnet",
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$MinSupported = "26.12.0",
    [string[]]$Notes = @(
        "修复一键安装脚本在中文 Windows 终端下的编码与换行符报错问题",
        "精简关于页，移除开源协议与 GitHub 仓库入口",
        "将桌面与开始菜单快捷方式重命名为 Sonora，升级时自动清理旧快捷方式"
    ),
    [string]$PubDate = ""
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$csprojPath = Join-Path $repoRoot "Sonora.csproj"
$installPs1Path = Join-Path $PSScriptRoot "install.ps1"
$installCmdPath = Join-Path $PSScriptRoot "一键安装.cmd"

if (-not (Test-Path -LiteralPath $csprojPath)) {
    throw "未找到项目文件：$csprojPath"
}

if (-not (Test-Path -LiteralPath $installPs1Path) -or -not (Test-Path -LiteralPath $installCmdPath)) {
    throw "未找到安装脚本：scripts/install.ps1 或 scripts/一键安装.cmd"
}

[xml]$csprojXml = Get-Content -LiteralPath $csprojPath -Encoding UTF8
$version = [string]($csprojXml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
if ([string]::IsNullOrWhiteSpace($version)) {
    throw "无法从 Sonora.csproj 读取 <Version>"
}
$version = $version.Trim()

if ([string]::IsNullOrWhiteSpace($PubDate)) {
    $PubDate = (Get-Date).ToString("yyyy-MM-ddTHH:mm:ssK")
}

$distDir = Join-Path $repoRoot "dist"
$stagingRoot = Join-Path $distDir "_staging_$version"
$publishDir = Join-Path $stagingRoot "publish"
$installerStagingDir = Join-Path $stagingRoot "installer"

if (Test-Path -LiteralPath $distDir) {
    Remove-Item -LiteralPath $distDir -Recurse -Force
}
New-Item -ItemType Directory -Path $publishDir -Force | Out-Null
New-Item -ItemType Directory -Path $installerStagingDir -Force | Out-Null

Write-Host "==> 正在发布 Sonora v$version ($Runtime / $Configuration)..." -ForegroundColor Cyan
& $DotnetExe publish $csprojPath `
    -c $Configuration `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $publishDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish 失败，退出码：$LASTEXITCODE"
}

$publishedExe = Join-Path $publishDir "Sonora.exe"
if (-not (Test-Path -LiteralPath $publishedExe)) {
    throw "发布输出中未找到 Sonora.exe：$publishedExe"
}

# 清理不需要的调试符号与开发临时文件
Get-ChildItem -LiteralPath $publishDir -Recurse -File | Where-Object {
    $_.Extension -in @(".pdb", ".xml")
} | Remove-Item -Force -ErrorAction SilentlyContinue

Add-Type -AssemblyName System.IO.Compression.FileSystem

# 1. 打包便携更新 zip：Sonora_win-x64_<version>.zip
$assetName = "Sonora_${Runtime}_${version}.zip"
$releaseZipPath = Join-Path $distDir $assetName
if (Test-Path -LiteralPath $releaseZipPath) {
    Remove-Item -LiteralPath $releaseZipPath -Force
}
[System.IO.Compression.ZipFile]::CreateFromDirectory($publishDir, $releaseZipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

# 计算 64 位小写 SHA-256
$sha256 = (Get-FileHash -LiteralPath $releaseZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($sha256.Length -ne 64) {
    throw "SHA-256 计算结果长度异常：$sha256"
}

# 2. 生成更新清单 latest.json（UTF-8 无 BOM）
$manifestObj = [ordered]@{
    version       = $version
    pub_date      = $PubDate
    min_supported = $MinSupported
    asset_name    = $assetName
    sha256        = $sha256
    notes         = @($Notes | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
}

$manifestJson = $manifestObj | ConvertTo-Json -Depth 5
$latestJsonPath = Join-Path $distDir "latest.json"
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($latestJsonPath, $manifestJson + "`n", $utf8NoBom)

# 3. 打包教室免管理员安装器：Sonora_Installer_<version>.zip
Copy-Item -Path (Join-Path $publishDir "*") -Destination $installerStagingDir -Recurse -Force

# 规范化写入 install.ps1（单个 UTF-8 BOM + CRLF）与 一键安装.cmd（纯 ASCII、无 BOM + CRLF）
$utf8Bom = New-Object System.Text.UTF8Encoding($true)
$ps1Content = [System.IO.File]::ReadAllText($installPs1Path, [System.Text.Encoding]::UTF8).TrimStart([char]0xFEFF)
$ps1Content = $ps1Content.Replace("`r`n", "`n").Replace("`r", "`n").Replace("`n", "`r`n")
[System.IO.File]::WriteAllText((Join-Path $installerStagingDir "install.ps1"), $ps1Content, $utf8Bom)

$cmdContent = [System.IO.File]::ReadAllText($installCmdPath, [System.Text.Encoding]::UTF8).TrimStart([char]0xFEFF)
foreach ($ch in $cmdContent.ToCharArray()) {
    if ([int]$ch -gt 0x7F) {
        throw "scripts/一键安装.cmd 包含非 ASCII 字符（码点 0x$([int]$ch | ForEach-Object { $_.ToString('X4') })），已中止打包"
    }
}
$cmdContent = $cmdContent.Replace("`r`n", "`n").Replace("`r", "`n").Replace("`n", "`r`n")
[System.IO.File]::WriteAllText((Join-Path $installerStagingDir "一键安装.cmd"), $cmdContent, [System.Text.Encoding]::ASCII)

$installerName = "Sonora_Installer_${version}.zip"
$installerZipPath = Join-Path $distDir $installerName
if (Test-Path -LiteralPath $installerZipPath) {
    Remove-Item -LiteralPath $installerZipPath -Force
}
[System.IO.Compression.ZipFile]::CreateFromDirectory($installerStagingDir, $installerZipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

# 清理临时中间目录
Remove-Item -LiteralPath $stagingRoot -Recurse -Force -ErrorAction SilentlyContinue

Write-Host ""
Write-Host "打包完成，dist/ 产物如下：" -ForegroundColor Green
Get-ChildItem -LiteralPath $distDir -File | ForEach-Object {
    Write-Host ("  - {0} ({1:N0} bytes)" -f $_.Name, $_.Length)
}
Write-Host ("SHA-256 ({0}): {1}" -f $assetName, $sha256)
