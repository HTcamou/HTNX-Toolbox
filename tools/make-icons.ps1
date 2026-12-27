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
    @{ Id = 'check';  Base = 'RetainedTool'; Title = '尺寸检查'; Sub = '悬空尺寸' },
    @{ Id = 'update'; Base = 'UpdateTool';   Title = '检查更新'; Sub = '版本更新' }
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

# NX 菜单/工具条读取应用目录里的位图；透明圆角必须保留 alpha，
# 之前铺成不透明蓝底会出现方块角。这里输出 32 位带 alpha 的 BMP，
# 配合 build.ps1 的 NX 多尺寸命名（sc/lc/2s/2l/8s）保证各位置按原尺寸显示不缩放。
# 注意：GDI+ 自带 BMP 编码器只写 40 字节 BITMAPINFOHEADER，alpha 会被当成保留位丢掉；
# 这里手写 BITMAPV4HEADER + BI_BITFIELDS + AlphaMask，GDI+/NX 才会按 32 位透明位图读取。
function Save-BmpV4Argb([System.Drawing.Bitmap]$bmp, [string]$dstPath) {
    $w = $bmp.Width
    $h = $bmp.Height
    $rect = New-Object System.Drawing.Rectangle(0, 0, $w, $h)
    $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        $stride = $w * 4
        $pixels = New-Object byte[] ($stride * $h)
        for ($y = 0; $y -lt $h; $y++) {
            $rowPtr = [IntPtr]::Add($data.Scan0, $y * $data.Stride)
            [System.Runtime.InteropServices.Marshal]::Copy($rowPtr, $pixels, $y * $stride, $stride)
        }
    }
    finally {
        $bmp.UnlockBits($data)
    }

    $fs = [System.IO.File]::Create($dstPath)
    $bw = New-Object System.IO.BinaryWriter($fs)
    try {
        $bw.Write([byte]0x42); $bw.Write([byte]0x4D)          # BM
        $bw.Write([uint32](122 + $pixels.Length))             # 文件大小
        $bw.Write([uint16]0); $bw.Write([uint16]0)
        $bw.Write([uint32]122)                                # 像素数据偏移 14+108

        $bw.Write([uint32]108)                                # BITMAPV4HEADER 大小
        $bw.Write([int32]$w); $bw.Write([int32]$h)             # 正高度 = 自下而上
        $bw.Write([uint16]1); $bw.Write([uint16]32)            # 1 平面，32 位
        $bw.Write([uint32]3)                                  # BI_BITFIELDS
        $bw.Write([uint32]$pixels.Length)
        $bw.Write([int32]2835); $bw.Write([int32]2835)         # 72 DPI
        $bw.Write([uint32]0); $bw.Write([uint32]0)
        $bw.Write([uint32]0x00FF0000)                          # RedMask
        $bw.Write([uint32]0x0000FF00)                          # GreenMask
        $bw.Write([uint32]0x000000FF)                          # BlueMask
        $bw.Write([uint32]4278190080)                          # AlphaMask 0xFF000000
        $bw.Write([uint32]0x206E6957)                          # ColorSpace = 'Win '
        $bw.Write((New-Object byte[] 36))                      # Endpoints
        $bw.Write((New-Object byte[] 12))                      # Gamma RGB

        for ($y = $h - 1; $y -ge 0; $y--) {
            $bw.Write($pixels, $y * $stride, $stride)
        }
        $bw.Flush()
    }
    finally {
        $bw.Dispose()
        $fs.Dispose()
    }
}

function Convert-PngToBmp32([string]$srcPath, [string]$dstPath, [int]$size) {
    $src = [System.Drawing.Bitmap]::FromFile($srcPath)
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.Clear([System.Drawing.Color]::Transparent)
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
        $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $g.DrawImage($src, 0, 0, $size, $size)
        Save-BmpV4Argb $bmp $dstPath
    }
    finally {
        $g.Dispose()
        $bmp.Dispose()
        $src.Dispose()
    }
}

# 用 256px 高分辨率源图按 NX 需要的各档尺寸缩放（菜单 16、工具条 24、功能区 32/48/128）。
foreach ($icon in $icons) {
    $master = Join-Path $PngRoot ("256\{0}.png" -f $icon.Id)
    foreach ($size in 16, 24, 32, 48, 128) {
        $dst = Join-Path $OutDir ("{0}-{1}.bmp" -f $icon.Base, $size)
        Convert-PngToBmp32 $master $dst $size
    }
}
Convert-PngToBmp32 (Join-Path $PngRoot '256\tol.png') (Join-Path $OutDir 'TolTool.bmp') 24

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

# 安装包和卸载入口共用图标库的七帧 ICO
if (Test-Path -LiteralPath $AppIco) {
    $installerDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'installer'
    if (Test-Path -LiteralPath $installerDir) {
        Copy-Item -LiteralPath $AppIco -Destination (Join-Path $installerDir 'app-icon.ico') -Force
    }
}

# 生成一张对应关系预览图（安装包和服务端预览共用）
$previewWidth = 1212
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
    $pg.DrawString('取自图标2 / htnx-toolbox：NX 多尺寸位图（16/24/32/48/128，32 位透明 BMP），面板窗口多帧 ICO 16～256，安装包 app-icon.ico', $subFont, $subBrush, 24, 40)

    $items = @(
        @{ Path = $htnxPath; Title = 'HTNX工具箱'; Sub = '主图标 / 安装包' },
        @{ Path = (Join-Path $PngRoot '64\note.png'); Title = '注释助手'; Sub = '快速注释' },
        @{ Path = (Join-Path $PngRoot '64\tol.png'); Title = '公差快捷'; Sub = '批量公差' },
        @{ Path = (Join-Path $PngRoot '64\layout.png'); Title = '视图排版'; Sub = '关联排布' },
        @{ Path = (Join-Path $PngRoot '64\quick.png'); Title = '快速视图'; Sub = '六面布置' },
        @{ Path = (Join-Path $PngRoot '64\check.png'); Title = '尺寸检查'; Sub = '悬空尺寸' },
        @{ Path = (Join-Path $PngRoot '64\update.png'); Title = '检查更新'; Sub = '版本更新' }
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