param(
    [string]$SourceIconRoot = 'C:\Users\Administrator\Documents\SynologyDrive\图纸资料\文件归档\文件管理系统\项目图标\图标2\htnx-toolbox',
    [string]$OutDir = (Join-Path (Split-Path -Parent $PSScriptRoot) 'assets\icons')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

# 图标库目录偶尔被同步成不含应用模块的状态；目录缺 png 时从同级的 icons.zip 里解压出来用。
$PngRoot = Join-Path $SourceIconRoot 'png'
$AppIco = Join-Path $SourceIconRoot 'app-icon.ico'
if (-not (Test-Path -LiteralPath $PngRoot)) {
    $zip = Join-Path (Split-Path -Parent $SourceIconRoot) '图标2-蓝底白符-icons.zip'
    if (-not (Test-Path -LiteralPath $zip)) {
        throw "找不到图标源目录 $PngRoot，也找不到图标包 $zip"
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $extract = Join-Path $env:TEMP 'htnx_icon_pack_src'
    if (Test-Path -LiteralPath $extract) { Remove-Item -LiteralPath $extract -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $extract | Out-Null
    [System.IO.Compression.ZipFile]::ExtractToDirectory($zip, $extract)
    $PngRoot = Join-Path $extract '图标2\htnx-toolbox\png'
    if (-not (Test-Path -LiteralPath $PngRoot)) {
        throw "图标包里找不到 图标2\htnx-toolbox\png"
    }
    $AppIco = Join-Path $extract '图标2\htnx-toolbox\app-icon.ico'
}

$icons = @(
    @{ Id = 'note';   Base = 'NoteTool';     Title = '注释助手'; Sub = '快速注释' },
    @{ Id = 'tol';    Base = 'TolTool';      Title = '公差快捷'; Sub = '批量公差' },
    @{ Id = 'layout'; Base = 'LayoutTool';   Title = '视图排版'; Sub = '关联排布' },
    @{ Id = 'quick';  Base = 'QuickViewTool'; Title = '快速视图'; Sub = '六面布置' },
    @{ Id = 'check';  Base = 'RetainedTool'; Title = '尺寸检查'; Sub = '悬空尺寸' }
)

foreach ($icon in $icons) {
    foreach ($size in 16, 24, 32, 48, 64, 128, 256) {
        $path = Join-Path $PngRoot ("{0}\{1}.png" -f $size, $icon.Id)
        if (-not (Test-Path -LiteralPath $path)) {
            throw "找不到图标源文件：$path"
        }
    }
}
$htnxPath = Join-Path $PngRoot '64\htnx.png'
if (-not (Test-Path -LiteralPath $htnxPath)) {
    throw "找不到主图标源文件：$htnxPath"
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

# NX 菜单/工具条读 24 位 BMP；把图标库透明圆角铺到同色蓝底上，
# 避免老式菜单位图出现白角（图标库 PNG 原件保持不动）。
function Convert-PngToBmp24([string]$srcPath, [string]$dstPath, [int]$size) {
    $src = [System.Drawing.Bitmap]::FromFile($srcPath)
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $g.Clear([System.Drawing.Color]::FromArgb(255, 56, 130, 226))
        $g.DrawImage($src, 0, 0, $size, $size)
        $bmp.Save($dstPath, [System.Drawing.Imaging.ImageFormat]::Bmp)
    }
    finally {
        $g.Dispose()
        $bmp.Dispose()
        $src.Dispose()
    }
}

# 用 256px 高分辨率源图缩到 16/24，比直接拿 16/24 小图再转格式更干净。
foreach ($icon in $icons) {
    $master = Join-Path $PngRoot ("256\{0}.png" -f $icon.Id)
    foreach ($size in 16, 24) {
        $dst = Join-Path $OutDir ("{0}-{1}.bmp" -f $icon.Base, $size)
        Convert-PngToBmp24 $master $dst $size
    }
}
Convert-PngToBmp24 (Join-Path $PngRoot '256\tol.png') (Join-Path $OutDir 'TolTool.bmp') 24

# 面板窗口/任务栏用多帧 ICO：16/24/32/48/64/128/256 七档，系统按 DPI 自动取清晰的那一帧。
function New-MultiFrameIco([string]$id, [string]$dstPath) {
    $sizes = @(16, 24, 32, 48, 64, 128, 256)
    $entries = @()
    foreach ($sz in $sizes) {
        $png = Join-Path $PngRoot ("{0}\{1}.png" -f $sz, $id)
        $bytes = [System.IO.File]::ReadAllBytes($png)
        $entries += @{ Width = $sz; Height = $sz; Bytes = $bytes }
    }
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    try {
        $bw.Write([UInt16]0)
        $bw.Write([UInt16]1)
        $bw.Write([UInt16]$entries.Count)
        $offset = 6 + 16 * $entries.Count
        foreach ($e in $entries) {
            $wb = $e.Width
            $hb = $e.Height
            if ($wb -ge 256) { $wb = 0 }
            if ($hb -ge 256) { $hb = 0 }
            $bw.Write([byte]$wb)
            $bw.Write([byte]$hb)
            $bw.Write([byte]0)
            $bw.Write([byte]0)
            $bw.Write([UInt16]1)
            $bw.Write([UInt16]32)
            $bw.Write([UInt32]$e.Bytes.Length)
            $bw.Write([UInt32]$offset)
            $offset += $e.Bytes.Length
        }
        foreach ($e in $entries) { $bw.Write($e.Bytes) }
        $bw.Flush()
        [System.IO.File]::WriteAllBytes($dstPath, $ms.ToArray())
    }
    finally {
        $bw.Dispose()
        $ms.Dispose()
    }
}

foreach ($icon in $icons) {
    New-MultiFrameIco $icon.Id (Join-Path $OutDir ("{0}.ico" -f $icon.Base))
}

# 检查更新入口沿用 HTNX 主图标：菜单/工具条 24 位图 + 窗口多帧 ICO
Convert-PngToBmp24 (Join-Path $PngRoot '256\htnx.png') (Join-Path $OutDir 'Htnx-16.bmp') 16
Convert-PngToBmp24 (Join-Path $PngRoot '256\htnx.png') (Join-Path $OutDir 'Htnx-24.bmp') 24
New-MultiFrameIco 'htnx' (Join-Path $OutDir 'Htnx.ico')

# 安装包和卸载入口共用图标库的七帧 ICO
if (Test-Path -LiteralPath $AppIco) {
    $installerDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'installer'
    if (Test-Path -LiteralPath $installerDir) {
        Copy-Item -LiteralPath $AppIco -Destination (Join-Path $installerDir 'app-icon.ico') -Force
    }
}

# 生成一张对应关系预览图（安装包和服务端预览共用）
$previewWidth = 1040
$previewHeight = 210
$preview = New-Object System.Drawing.Bitmap($previewWidth, $previewHeight, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
$pg = [System.Drawing.Graphics]::FromImage($preview)
try {
    $pg.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $pg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $pg.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::ClearTypeGridFit
    $pg.Clear([System.Drawing.Color]::FromArgb(247, 249, 252))

    $titleFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 12, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
    $labelFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 12, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
    $subFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 10, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
    $titleBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(29, 41, 57))
    $subBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(100, 116, 139))
    $pg.DrawString('HTNX工具箱 图标（甲 · 蓝底白符）', $titleFont, $titleBrush, 24, 18)
    $pg.DrawString('取自图标2 / htnx-toolbox：菜单与工具条 24，面板窗口多帧 ICO 16～256，安装包 app-icon.ico', $subFont, $subBrush, 24, 40)

    $items = @(
        @{ Path = $htnxPath; Title = 'HTNX工具箱'; Sub = '主图标 / 安装包' },
        @{ Path = (Join-Path $PngRoot '64\quick.png'); Title = '快速视图'; Sub = '六面布置' },
        @{ Path = (Join-Path $PngRoot '64\note.png'); Title = '注释助手'; Sub = '快速注释' },
        @{ Path = (Join-Path $PngRoot '64\tol.png'); Title = '公差快捷'; Sub = '批量公差' },
        @{ Path = (Join-Path $PngRoot '64\layout.png'); Title = '视图排版'; Sub = '关联排布' },
        @{ Path = (Join-Path $PngRoot '64\check.png'); Title = '尺寸检查'; Sub = '悬空尺寸' }
    )
    for ($i = 0; $i -lt $items.Count; $i++) {
        $x = 30 + $i * 168
        $y = 66
        $img = [System.Drawing.Bitmap]::FromFile($items[$i].Path)
        try { $pg.DrawImage($img, $x, $y, 64, 64) } finally { $img.Dispose() }
        $pg.DrawString($items[$i].Title, $labelFont, $titleBrush, $x, $y + 72)
        $pg.DrawString($items[$i].Sub, $subFont, $subBrush, $x, $y + 91)
    }
}
finally {
    $pg.Dispose()
}
$preview.Save((Join-Path $OutDir 'icons-preview.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$preview.Dispose()

Write-Host "已生成图标：$OutDir（来源：$PngRoot）"