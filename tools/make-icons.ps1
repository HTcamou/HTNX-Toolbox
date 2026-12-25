param(
    [string]$SourceIconRoot = 'C:\Users\Administrator\Documents\SynologyDrive\图纸资料\文件归档\文件管理系统\项目图标\图标1',
    [string]$OutDir = (Join-Path (Split-Path -Parent $PSScriptRoot) 'assets\icons')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$whiteDir = Join-Path $SourceIconRoot 'png\white-24'
foreach ($name in 'ic-file-plus', 'ic-window', 'ic-warning') {
    $path = Join-Path $whiteDir ($name + '.png')
    if (-not (Test-Path -LiteralPath $path)) {
        throw "找不到图标源文件：$path"
    }
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

function New-TileBrush([System.Drawing.Rectangle]$rect) {
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $rect,
        [System.Drawing.Color]::FromArgb(58, 112, 225),
        [System.Drawing.Color]::FromArgb(31, 79, 216),
        90.0
    )
    return $brush
}

function Draw-TileGlyph(
    [System.Drawing.Graphics]$g,
    [int]$x,
    [int]$y,
    [int]$size,
    [string]$kind
) {
    $rect = New-Object System.Drawing.Rectangle($x, $y, $size, $size)
    $brush = New-TileBrush $rect
    $g.FillRectangle($brush, $rect)
    $brush.Dispose()

    $border = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(40, 86, 204), 1.0)
    $g.DrawRectangle($border, $x, $y, $size - 1, $size - 1)
    $border.Dispose()

    if ($kind -eq 'tol') {
        $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, [Math]::Max(1.4, $size / 11.0))
        $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $u = $size / 24.0
        $g.DrawLine($pen, $x + 7 * $u, $y + 10 * $u, $x + 17 * $u, $y + 10 * $u)
        $g.DrawLine($pen, $x + 12 * $u, $y + 5 * $u, $x + 12 * $u, $y + 15 * $u)
        $g.DrawLine($pen, $x + 7 * $u, $y + 19 * $u, $x + 17 * $u, $y + 19 * $u)
        $pen.Dispose()
        return
    }

    if ($kind -eq 'quick') {
        # 快速视图：主视图居中，上下左右四个面围着，表示六面视图快速布置。
        $white = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
        $u = $size / 24.0
        try {
            $g.FillRectangle($white, $x + 8 * $u, $y + 8 * $u, 8 * $u, 8 * $u)
            $g.FillRectangle($white, $x + 9 * $u, $y + 2.5 * $u, 6 * $u, 4 * $u)
            $g.FillRectangle($white, $x + 9 * $u, $y + 17.5 * $u, 6 * $u, 4 * $u)
            $g.FillRectangle($white, $x + 2.5 * $u, $y + 9 * $u, 4 * $u, 6 * $u)
            $g.FillRectangle($white, $x + 17.5 * $u, $y + 9 * $u, 4 * $u, 6 * $u)
        }
        finally {
            $white.Dispose()
        }
        return
    }

    $file = switch ($kind) {
        'note' { 'ic-file-plus.png' }
        'layout' { 'ic-window.png' }
        'check' { 'ic-warning.png' }
        default { throw "未知图标类型：$kind" }
    }

    $glyph = [System.Drawing.Bitmap]::FromFile((Join-Path $whiteDir $file))
    try {
        $drawSize = [int][Math]::Round($size * 0.76)
        $offset = [int][Math]::Floor(($size - $drawSize) / 2)
        $dest = New-Object System.Drawing.Rectangle -ArgumentList (($x + $offset), ($y + $offset), $drawSize, $drawSize)
        $g.DrawImage($glyph, $dest)
    }
    finally {
        $glyph.Dispose()
    }
}

function New-IconBitmap([string]$kind, [int]$size, [string]$path) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        Draw-TileGlyph $g 0 0 $size $kind
    }
    finally {
        $g.Dispose()
    }
    try {
        $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Bmp)
    }
    finally {
        $bmp.Dispose()
    }
}

$icons = @(
    @{ Kind = 'note';   Base = 'NoteTool' },
    @{ Kind = 'tol';    Base = 'TolTool' },
    @{ Kind = 'layout'; Base = 'LayoutTool' },
    @{ Kind = 'quick';  Base = 'QuickViewTool' },
    @{ Kind = 'check';  Base = 'RetainedTool' }
)

foreach ($icon in $icons) {
    foreach ($size in 16, 24) {
        New-IconBitmap $icon.Kind $size (Join-Path $OutDir ("{0}-{1}.bmp" -f $icon.Base, $size))
    }
}
New-IconBitmap 'tol' 24 (Join-Path $OutDir 'TolTool.bmp')

# 生成一张对应关系预览图，便于确认五个入口的视觉语义
$previewWidth = 880
$previewHeight = 190
$preview = New-Object System.Drawing.Bitmap($previewWidth, $previewHeight, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
$pg = [System.Drawing.Graphics]::FromImage($preview)
try {
    $pg.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $pg.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::ClearTypeGridFit
    $pg.Clear([System.Drawing.Color]::FromArgb(247, 249, 252))

    $titleFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 11, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
    $labelFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 12, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
    $subFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 10, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
    $titleBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(29, 41, 57))
    $subBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(100, 116, 139))
    $pg.DrawString('HTNX工具箱 图标', $titleFont, $titleBrush, 24, 18)
    $pg.DrawString('蓝色底板与「文件上传管理 / 项目图标 / 图标1」的 ribbon 图标保持一致', $subFont, $subBrush, 24, 38)

    $items = @(
        @{ Kind = 'note';   Title = '注释助手'; Sub = '快速注释' },
        @{ Kind = 'tol';    Title = '公差快捷'; Sub = '批量公差' },
        @{ Kind = 'layout'; Title = '视图排版'; Sub = '关联排布' },
        @{ Kind = 'quick';  Title = '快速视图'; Sub = '六面布置' },
        @{ Kind = 'check';  Title = '尺寸检查'; Sub = '悬空尺寸' }
    )
    for ($i = 0; $i -lt $items.Count; $i++) {
        $x = 30 + $i * 168
        $y = 62
        Draw-TileGlyph $pg $x $y 64 $items[$i].Kind
        $pg.DrawString($items[$i].Title, $labelFont, $titleBrush, $x, $y + 72)
        $pg.DrawString($items[$i].Sub, $subFont, $subBrush, $x, $y + 91)
    }

    $preview.Save((Join-Path $OutDir 'icons-preview.png'), [System.Drawing.Imaging.ImageFormat]::Png)
}
finally {
    $pg.Dispose()
    $preview.Dispose()
    $titleFont.Dispose()
    $labelFont.Dispose()
    $subFont.Dispose()
    $titleBrush.Dispose()
    $subBrush.Dispose()
}

Get-ChildItem -LiteralPath $OutDir | Select-Object Name, Length | Format-Table -AutoSize
