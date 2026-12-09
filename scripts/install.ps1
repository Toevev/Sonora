<#
.SYNOPSIS
    Sonora • 朗声 免管理员教室部署脚本。
.DESCRIPTION
    1. 优先检测 D:\ 是否存在且可写（避开教室电脑 C 盘还原卡），默认安装至 D:\Sonora；
       否则回退至 %LocalAppData%\Sonora。
    2. 升级安装时自动结束旧进程，严格保留已有 config.json、history.json 与 Reports\ 简报目录。
    3. 创建桌面与开始菜单快捷方式，并在 HKCU\...\Run 写入开机静默自启项（支持 -SkipAutoStart）。
#>

[CmdletBinding()]
param(
    [string]$InstallDir = "",
    [string]$SourceDir = "",
    [switch]$SkipAutoStart,
    [switch]$SkipShortcuts,
    [switch]$NoLaunch
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($SourceDir)) {
    $SourceDir = $PSScriptRoot
}

$sourceExe = Join-Path $SourceDir "Sonora.exe"
if (-not (Test-Path -LiteralPath $sourceExe)) {
    throw "未在安装源目录找到 Sonora.exe：$SourceDir"
}

function Test-DirectoryWritable {
    param([Parameter(Mandatory = $true)][string]$Path)
    try {
        if (-not (Test-Path -LiteralPath $Path)) {
            return $false
        }
        $probeFile = Join-Path $Path (".sonora_write_probe_" + [Guid]::NewGuid().ToString("N") + ".tmp")
        [System.IO.File]::WriteAllText($probeFile, "ok")
        Remove-Item -LiteralPath $probeFile -Force -ErrorAction SilentlyContinue
        return $true
    }
    catch {
        return $false
    }
}

if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    if (Test-DirectoryWritable -Path "D:\") {
        $InstallDir = "D:\Sonora"
    }
    else {
        $InstallDir = Join-Path $env:LOCALAPPDATA "Sonora"
    }
}

Write-Host "==========================================" -ForegroundColor Cyan
Write-Host "  Sonora • 朗声 教室免管理员安装向导" -ForegroundColor Cyan
Write-Host "==========================================" -ForegroundColor Cyan
Write-Host "安装目标目录：$InstallDir"

if (-not (Test-Path -LiteralPath $InstallDir)) {
    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
}

# 升级安装时温和关闭并清理旧 Sonora 进程，避免占用 Sonora.exe
$runningProcs = Get-Process -Name "Sonora" -ErrorAction SilentlyContinue
if ($runningProcs) {
    Write-Host "检测到正在运行的 Sonora 实例，正在关闭以进行升级..." -ForegroundColor Yellow
    foreach ($proc in $runningProcs) {
        try {
            if ($proc.MainWindowHandle -ne [IntPtr]::Zero) {
                $null = $proc.CloseMainWindow()
            }
        }
        catch {
        }
    }

    Start-Sleep -Milliseconds 800

    $remaining = Get-Process -Name "Sonora" -ErrorAction SilentlyContinue
    foreach ($proc in $remaining) {
        try {
            Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
        }
        catch {
        }
    }

    Start-Sleep -Milliseconds 400
}

# 严格跳过脚本自身与用户数据文件/目录，确保升级不覆盖配置与历史简报
$skipNames = @(
    "install.ps1",
    "一键安装.cmd",
    "config.json",
    "config.bad.json",
    "config.json.tmp",
    "history.json",
    "history.bad.json",
    "history.json.tmp",
    "Reports",
    "_update_staging",
    "Sonora.exe.bak"
)

$sourcePrefix = (Resolve-Path -LiteralPath $SourceDir).Path.TrimEnd('\') + '\'
Get-ChildItem -LiteralPath $SourceDir -Recurse -Force | ForEach-Object {
    $full = $_.FullName
    if (-not $full.StartsWith($sourcePrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        return
    }

    $rel = $full.Substring($sourcePrefix.Length)
    $firstSegment = ($rel -split '\\')[0]
    foreach ($skip in $skipNames) {
        if ($firstSegment.Equals($skip, [System.StringComparison]::OrdinalIgnoreCase)) {
            return
        }
    }

    if ($rel.EndsWith(".log", [System.StringComparison]::OrdinalIgnoreCase)) {
        return
    }

    $dest = Join-Path $InstallDir $rel
    if ($_.PSIsContainer) {
        if (-not (Test-Path -LiteralPath $dest)) {
            New-Item -ItemType Directory -Path $dest -Force | Out-Null
        }
        return
    }

    $destParent = Split-Path -Parent $dest
    if (-not [string]::IsNullOrWhiteSpace($destParent) -and -not (Test-Path -LiteralPath $destParent)) {
        New-Item -ItemType Directory -Path $destParent -Force | Out-Null
    }

    Copy-Item -LiteralPath $full -Destination $dest -Force
}

$installedExe = Join-Path $InstallDir "Sonora.exe"
if (-not (Test-Path -LiteralPath $installedExe)) {
    throw "文件复制完成但未找到目标可执行文件：$installedExe"
}

Write-Host "程序文件已安装（已有配置与简报记录已完整保留）。" -ForegroundColor Green

if (-not $SkipShortcuts) {
    $wshShell = New-Object -ComObject WScript.Shell

    $desktopDir = [Environment]::GetFolderPath("Desktop")
    if (-not [string]::IsNullOrWhiteSpace($desktopDir)) {
        $oldDesktopLink = Join-Path $desktopDir "Sonora 朗声.lnk"
        if (Test-Path -LiteralPath $oldDesktopLink) {
            Remove-Item -LiteralPath $oldDesktopLink -Force -ErrorAction SilentlyContinue
        }

        $desktopLink = $wshShell.CreateShortcut((Join-Path $desktopDir "Sonora.lnk"))
        $desktopLink.TargetPath = $installedExe
        $desktopLink.WorkingDirectory = $InstallDir
        $desktopLink.IconLocation = "$installedExe,0"
        $desktopLink.Description = "Sonora • 朗声 早读音量监测与提醒"
        $desktopLink.Save()
        Write-Host "已创建桌面快捷方式。"
    }

    $startMenuPrograms = [Environment]::GetFolderPath("Programs")
    if (-not [string]::IsNullOrWhiteSpace($startMenuPrograms)) {
        $menuFolder = Join-Path $startMenuPrograms "Sonora"
        if (-not (Test-Path -LiteralPath $menuFolder)) {
            New-Item -ItemType Directory -Path $menuFolder -Force | Out-Null
        }

        $oldMenuLink = Join-Path $menuFolder "Sonora 朗声.lnk"
        if (Test-Path -LiteralPath $oldMenuLink) {
            Remove-Item -LiteralPath $oldMenuLink -Force -ErrorAction SilentlyContinue
        }

        $menuLink = $wshShell.CreateShortcut((Join-Path $menuFolder "Sonora.lnk"))
        $menuLink.TargetPath = $installedExe
        $menuLink.WorkingDirectory = $InstallDir
        $menuLink.IconLocation = "$installedExe,0"
        $menuLink.Description = "Sonora • 朗声 早读音量监测与提醒"
        $menuLink.Save()
        Write-Host "已创建开始菜单快捷方式。"
    }
}

if (-not $SkipAutoStart) {
    $runKeyPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
    if (-not (Test-Path -LiteralPath $runKeyPath)) {
        New-Item -Path $runKeyPath -Force | Out-Null
    }

    $autoStartCmd = "`"$installedExe`" --silent"
    Set-ItemProperty -LiteralPath $runKeyPath -Name "Sonora" -Value $autoStartCmd
    Write-Host "已写入当前用户开机静默自启项（无需管理员权限）。"
}
else {
    Write-Host "已跳过开机自启注册。"
}

if (-not $NoLaunch) {
    Write-Host "正在启动 Sonora • 朗声..." -ForegroundColor Cyan
    Start-Process -FilePath $installedExe -WorkingDirectory $InstallDir | Out-Null
}

Write-Host "安装完成！" -ForegroundColor Green
