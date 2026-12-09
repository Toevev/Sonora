<#
.SYNOPSIS
    生成 Sonora 应用多分辨率图标 Assets/Sonora.ico（16, 24, 32, 48, 64, 256）。
.DESCRIPTION
    严格复用 Styles/SonoraDesignSystem.xaml 中关于页的蓝底圆角方形渐变 + 白色声波矢量几何，
    通过 WPF PresentationCore 在离屏以 96 DPI 抗锯齿渲染为透明 PNG 帧并打包为标准多帧 .ico。
#>

[CmdletBinding()]
param(
    [string]$OutputPath = ""
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $repoRoot = Split-Path -Parent $PSScriptRoot
    $OutputPath = Join-Path $repoRoot "Assets\Sonora.ico"
}

Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName PresentationFramework
Add-Type -AssemblyName WindowsBase

function New-SonoraIconPngBytes {
    param(
        [Parameter(Mandatory = $true)]
        [int]$Size
    )

    $visual = New-Object System.Windows.Media.DrawingVisual
    [System.Windows.Media.RenderOptions]::SetEdgeMode($visual, [System.Windows.Media.EdgeMode]::Unspecified)

    $dc = $visual.RenderOpen()
    try {
        # 留出轻微透明安全边距（约 3.5%），贴合 Windows 11 任务栏图标视觉比例
        $pad = [Math]::Max(0.5, $Size * 0.035)
        $boxSize = $Size - ($pad * 2.0)
        $cornerRadius = $boxSize * (15.0 / 56.0)
        $rect = New-Object System.Windows.Rect($pad, $pad, $boxSize, $boxSize)

        # 蓝底圆角方形渐变（Win11 Fluent 经典蓝色梯度）
        $bgBrush = New-Object System.Windows.Media.LinearGradientBrush
        $bgBrush.StartPoint = New-Object System.Windows.Point(0.08, 0.0)
        $bgBrush.EndPoint = New-Object System.Windows.Point(0.92, 1.0)
        [void]$bgBrush.GradientStops.Add((New-Object System.Windows.Media.GradientStop([System.Windows.Media.Color]::FromRgb(0x28, 0x94, 0xF4), 0.0)))
        [void]$bgBrush.GradientStops.Add((New-Object System.Windows.Media.GradientStop([System.Windows.Media.Color]::FromRgb(0x00, 0x67, 0xC0), 0.58)))
        [void]$bgBrush.GradientStops.Add((New-Object System.Windows.Media.GradientStop([System.Windows.Media.Color]::FromRgb(0x00, 0x4E, 0x98), 1.0)))
        $bgBrush.Freeze()

        $dc.DrawRoundedRectangle($bgBrush, $null, $rect, $cornerRadius, $cornerRadius)

        # 极柔和顶部微高光边，增强深浅色任务栏上的立体质感
        if ($Size -ge 24) {
            $rimBrush = New-Object System.Windows.Media.LinearGradientBrush
            $rimBrush.StartPoint = New-Object System.Windows.Point(0.5, 0.0)
            $rimBrush.EndPoint = New-Object System.Windows.Point(0.5, 1.0)
            [void]$rimBrush.GradientStops.Add((New-Object System.Windows.Media.GradientStop([System.Windows.Media.Color]::FromArgb(0x40, 0xFF, 0xFF, 0xFF), 0.0)))
            [void]$rimBrush.GradientStops.Add((New-Object System.Windows.Media.GradientStop([System.Windows.Media.Color]::FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.45)))
            $rimBrush.Freeze()

            $rimStroke = [Math]::Max(1.0, $Size * 0.014)
            $rimPen = New-Object System.Windows.Media.Pen($rimBrush, $rimStroke)
            $rimPen.Freeze()

            $inset = $rimStroke * 0.5
            $rimRect = New-Object System.Windows.Rect(
                ($rect.X + $inset),
                ($rect.Y + $inset),
                ($rect.Width - $rimStroke),
                ($rect.Height - $rimStroke)
            )
            $dc.DrawRoundedRectangle($null, $rimPen, $rimRect, [Math]::Max(1.0, $cornerRadius - $inset), [Math]::Max(1.0, $cornerRadius - $inset))
        }

        # 精确复用 AboutPage.xaml 与 SonoraDesignSystem.xaml 中的 32x32 声波矢量坐标（占比 34/56）
        $waveBox = $boxSize * (34.0 / 56.0)
        $scale = $waveBox / 32.0
        $offsetX = $pad + (($boxSize - $waveBox) * 0.5)
        $offsetY = $pad + (($boxSize - $waveBox) * 0.5)

        $transform = New-Object System.Windows.Media.TransformGroup
        [void]$transform.Children.Add((New-Object System.Windows.Media.ScaleTransform($scale, $scale)))
        [void]$transform.Children.Add((New-Object System.Windows.Media.TranslateTransform($offsetX, $offsetY)))
        $transform.Freeze()

        $dc.PushTransform($transform)

        # 小尺寸帧适当增粗线宽以防 16/24px 缩小后发虚
        $strokeBoost = if ($Size -le 16) { 1.28 } elseif ($Size -le 24) { 1.16 } elseif ($Size -le 32) { 1.08 } else { 1.0 }

        # 副轨回声波（与 SonoraLogoEchoWaveGeometry 完全一致）
        $echoGeometry = [System.Windows.Media.Geometry]::Parse(
            "M 4,16 C 7.2,16 8.6,21.0 11.4,21.0 C 14.2,21.0 15.0,11.5 17.8,11.5 C 20.6,11.5 21.6,20.5 24.0,20.5 C 25.8,20.5 26.6,16 28,16"
        )
        $echoBrush = New-Object System.Windows.Media.SolidColorBrush([System.Windows.Media.Color]::FromArgb(0x6B, 0xFF, 0xFF, 0xFF))
        $echoBrush.Freeze()
        $echoPen = New-Object System.Windows.Media.Pen($echoBrush, (2.0 * $strokeBoost))
        $echoPen.StartLineCap = [System.Windows.Media.PenLineCap]::Round
        $echoPen.EndLineCap = [System.Windows.Media.PenLineCap]::Round
        $echoPen.LineJoin = [System.Windows.Media.PenLineJoin]::Round
        $echoPen.Freeze()
        $dc.DrawGeometry($null, $echoPen, $echoGeometry)

        # 主轨声波（与 SonoraLogoPrimaryWaveGeometry 完全一致）
        $primaryGeometry = [System.Windows.Media.Geometry]::Parse(
            "M 4,16 C 6.8,16 7.8,9.5 10.6,9.5 C 13.4,9.5 14.0,23.5 16.8,23.5 C 19.6,23.5 20.2,7.5 22.8,7.5 C 25.0,7.5 25.8,16 28,16"
        )
        $primaryBrush = [System.Windows.Media.Brushes]::White
        $primaryPen = New-Object System.Windows.Media.Pen($primaryBrush, (2.8 * $strokeBoost))
        $primaryPen.StartLineCap = [System.Windows.Media.PenLineCap]::Round
        $primaryPen.EndLineCap = [System.Windows.Media.PenLineCap]::Round
        $primaryPen.LineJoin = [System.Windows.Media.PenLineJoin]::Round
        $primaryPen.Freeze()
        $dc.DrawGeometry($null, $primaryPen, $primaryGeometry)

        $dc.Pop()
    }
    finally {
        $dc.Close()
    }

    $rtb = New-Object System.Windows.Media.Imaging.RenderTargetBitmap(
        $Size,
        $Size,
        96.0,
        96.0,
        [System.Windows.Media.PixelFormats]::Pbgra32
    )
    $rtb.Render($visual)

    $encoder = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    [void]$encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($rtb))

    $ms = New-Object System.IO.MemoryStream
    try {
        $encoder.Save($ms)
        [byte[]]$bytes = $ms.ToArray()
        return ,$bytes
    }
    finally {
        $ms.Dispose()
    }
}

$sizes = @(16, 24, 32, 48, 64, 256)
$frames = New-Object System.Collections.Generic.List[object]

foreach ($s in $sizes) {
    $png = New-SonoraIconPngBytes -Size $s
    $frames.Add([PSCustomObject]@{
        Size  = $s
        Bytes = $png
    })
}

$outDir = Split-Path -Parent $OutputPath
if (-not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

$fs = [System.IO.File]::Create($OutputPath)
$bw = New-Object System.IO.BinaryWriter($fs)
try {
    # ICONDIR (6 bytes)
    $bw.Write([UInt16]0)             # Reserved
    $bw.Write([UInt16]1)             # Type: 1 = ICO
    $bw.Write([UInt16]$frames.Count) # Image count

    $dataOffset = 6 + (16 * $frames.Count)

    # ICONDIRENTRY (16 bytes each)
    foreach ($frame in $frames) {
        $dimByte = if ($frame.Size -ge 256) { [Byte]0 } else { [Byte]$frame.Size }
        $bw.Write($dimByte)                      # Width
        $bw.Write($dimByte)                      # Height
        $bw.Write([Byte]0)                       # ColorCount
        $bw.Write([Byte]0)                       # Reserved
        $bw.Write([UInt16]1)                     # Planes
        $bw.Write([UInt16]32)                    # BitCount (32-bit RGBA)
        $bw.Write([UInt32]$frame.Bytes.Length)   # BytesInRes
        $bw.Write([UInt32]$dataOffset)           # ImageOffset
        $dataOffset += $frame.Bytes.Length
    }

    # Image payloads (PNG frames)
    foreach ($frame in $frames) {
        $bw.Write($frame.Bytes)
    }
}
finally {
    $bw.Dispose()
    $fs.Dispose()
}

$fileInfo = Get-Item $OutputPath
Write-Host "Generated $OutputPath ($($fileInfo.Length) bytes, $($frames.Count) frames: $($sizes -join ', '))"
