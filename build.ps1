<#
    编译并安装“HTNX工具箱”（Siemens NX 2306 制图插件集）。

    用法（在 PowerShell 里执行）：
        .\build.ps1                      # 自动找本机 NX，默认装到 C:\NXNoteTool
        .\build.ps1 -NxBase "C:\Program Files\Siemens\NX 12.0"
        .\build.ps1 -InstallDir "D:\NXNoteTool"
        .\build.ps1 -Register            # 顺手写进 NX 的 custom_dirs.dat（需管理员）

    提示：安装目录尽量用纯英文路径（如 C:\NXNoteTool），
          NX 的菜单脚本和 DLL 加载对中文路径偶尔会出问题。

    说明：DLL 必须用目标机器上那个 NX 版本的 NXOpen 程序集编译，
          所以换 NX 版本（比如从 2306 换到 12.0）要在这个版本上重新跑一次。
#>
param(
    [string]$InstallDir = "",
    [string]$NxBase = "",
    [switch]$Register,
    # 只重编 NoteTool.Core.dll（日常改功能用这个，NX 开着也能编，点菜单即生效）
    [switch]$CoreOnly
)

$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    # 默认用纯英文目录，避免 NX 菜单脚本/DLL 加载碰到中文路径的问题
    $InstallDir = Join-Path $env:SystemDrive 'NXNoteTool'
}

function Write-Step([string]$text) {
    Write-Host ""
    Write-Host "== $text" -ForegroundColor Cyan
}

# ---------------------------------------------------------------- 1. 找 NX
Write-Step "定位 NX 安装目录"

if ([string]::IsNullOrWhiteSpace($NxBase)) { $NxBase = $env:UGII_BASE_DIR }

if ([string]::IsNullOrWhiteSpace($NxBase) -or -not (Test-Path -LiteralPath $NxBase)) {
    $roots = @(
        'C:\Program Files\Siemens',
        'D:\Program Files\Siemens',
        'C:\Program Files (x86)\Siemens',
        'D:\Siemens'
    )
    $found = @()
    foreach ($r in $roots) {
        if (Test-Path -LiteralPath $r) {
            $found += Get-ChildItem -LiteralPath $r -Directory -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -match '^NX' } |
                ForEach-Object { $_.FullName }
        }
    }
    if ($found.Count -eq 0) {
        throw "没有自动找到 NX。请用 -NxBase 指定安装根目录，例如：-NxBase 'C:\Program Files\Siemens\NX 12.0'"
    }
    $NxBase = ($found | Sort-Object -Descending)[0]
}

$managed = Join-Path $NxBase 'NXBIN\managed'
if (-not (Test-Path -LiteralPath (Join-Path $managed 'NXOpen.dll'))) {
    throw "在 $managed 下找不到 NXOpen.dll，请确认 -NxBase 指向的是 NX 安装根目录。"
}
Write-Host "NX 目录：$NxBase"

# ---------------------------------------------------------------- 2. 找编译器
Write-Step "准备 .NET 编译器"

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $csc)) {
    throw "找不到 csc.exe（.NET Framework 4.x 自带），请确认系统装了 .NET Framework 4.8。"
}
Write-Host "编译器：$csc"

# ---------------------------------------------------------------- 3. 编译
# 拆成多个 DLL：
#   NoteTool.Core.dll   全部功能/界面，编译后不锁文件，可热替换
#   NoteTool.dll        很小的加载器，NX 菜单指向它，负责按字节加载 Core
#   TolTool.dll         公差快捷加载器
#   LayoutTool.dll      视图排版加载器
#   RetainedTool.dll    尺寸检查加载器（批量选中悬空尺寸）
#   QuickViewTool.dll   快速视图加载器（六面视图快速布置）
#   UpdateTool.dll      检查更新加载器（独立线程检查 GitHub 批次 Release 并下载校验）
Write-Step "编译 NoteTool.Core.dll + NoteTool.dll"

$coreSource = Join-Path $scriptDir 'src\NoteTool.cs'
$tolSource = Join-Path $scriptDir 'src\TolTool.cs'
$layoutSource = Join-Path $scriptDir 'src\LayoutTool.cs'
$retainedSource = Join-Path $scriptDir 'src\RetainedTool.cs'
$quickSource = Join-Path $scriptDir 'src\QuickViewTool.cs'
$updateCoreSource = Join-Path $scriptDir 'src\UpdateCore.cs'
$updateSource = Join-Path $scriptDir 'src\UpdateTool.cs'
$versionSource = Join-Path $scriptDir 'src\VersionInfo.cs'
$loaderSource = Join-Path $scriptDir 'src\NoteTool.Loader.cs'
$tolLoaderSource = Join-Path $scriptDir 'src\TolTool.Loader.cs'
$layoutLoaderSource = Join-Path $scriptDir 'src\LayoutTool.Loader.cs'
$retainedLoaderSource = Join-Path $scriptDir 'src\RetainedTool.Loader.cs'
$quickLoaderSource = Join-Path $scriptDir 'src\QuickViewTool.Loader.cs'
$updateLoaderSource = Join-Path $scriptDir 'src\UpdateTool.Loader.cs'
if (-not (Test-Path -LiteralPath $coreSource)) {
    throw "找不到核心源码：$coreSource"
}
if (-not (Test-Path -LiteralPath $tolSource)) {
    throw "找不到公差源码：$tolSource"
}
if (-not (Test-Path -LiteralPath $layoutSource)) {
    throw "找不到视图排版源码：$layoutSource"
}
if (-not (Test-Path -LiteralPath $retainedSource)) {
    throw "找不到尺寸检查源码：$retainedSource"
}
if (-not (Test-Path -LiteralPath $quickSource)) {
    throw "找不到快速视图源码：$quickSource"
}
if (-not (Test-Path -LiteralPath $updateCoreSource)) {
    throw "找不到检查更新核心源码：$updateCoreSource"
}
if (-not (Test-Path -LiteralPath $updateSource)) {
    throw "找不到检查更新源码：$updateSource"
}
if (-not (Test-Path -LiteralPath $loaderSource)) {
    throw "找不到加载器源码：$loaderSource"
}
if (-not (Test-Path -LiteralPath $tolLoaderSource)) {
    throw "找不到公差加载器源码：$tolLoaderSource"
}
if (-not (Test-Path -LiteralPath $layoutLoaderSource)) {
    throw "找不到视图排版加载器源码：$layoutLoaderSource"
}
if (-not (Test-Path -LiteralPath $retainedLoaderSource)) {
    throw "找不到尺寸检查加载器源码：$retainedLoaderSource"
}
if (-not (Test-Path -LiteralPath $quickLoaderSource)) {
    throw "找不到快速视图加载器源码：$quickLoaderSource"
}
if (-not (Test-Path -LiteralPath $updateLoaderSource)) {
    throw "找不到检查更新加载器源码：$updateLoaderSource"
}

New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
$startupDir = Join-Path $InstallDir 'startup'
New-Item -ItemType Directory -Force -Path $startupDir | Out-Null

# NX 只把 application / startup 目录里的 DLL 当“用户出口”来加载，
# 放在别处的 DLL 会被当成普通文件丢给 Windows 打开（会弹“没有关联应用”的框）。
$appDir = Join-Path $InstallDir 'application'
New-Item -ItemType Directory -Force -Path $appDir | Out-Null

$dll = Join-Path $appDir 'NoteTool.dll'
$coreDll = Join-Path $appDir 'NoteTool.Core.dll'
$tolDll = Join-Path $appDir 'TolTool.dll'
$layoutDll = Join-Path $appDir 'LayoutTool.dll'
$retainedDll = Join-Path $appDir 'RetainedTool.dll'
$quickDll = Join-Path $appDir 'QuickViewTool.dll'
$updateDll = Join-Path $appDir 'UpdateTool.dll'

$commonRefs = @(
    '/r:System.Windows.Forms.dll',
    '/r:System.Drawing.dll',
    '/r:System.Core.dll'
)
$nxRefs = @(
    "/r:$(Join-Path $managed 'NXOpen.dll')",
    "/r:$(Join-Path $managed 'NXOpen.UF.dll')",
    "/r:$(Join-Path $managed 'NXOpen.Utilities.dll')",
    "/r:$(Join-Path $managed 'NXOpenUI.dll')"
)

$coreArgs = @('/nologo','/target:library','/platform:x64','/codepage:65001',"/out:$coreDll") +
            $nxRefs + $commonRefs + @($versionSource, $coreSource, $tolSource, $layoutSource, $retainedSource, $quickSource, $updateCoreSource, $updateSource)

& $csc $coreArgs
if ($LASTEXITCODE -ne 0) {
    throw "编译核心失败，csc 返回 $LASTEXITCODE"
}
Write-Host "已生成：$coreDll" -ForegroundColor Green

$loaderArgs = @('/nologo','/target:library','/platform:x64','/codepage:65001',"/out:$dll") +
              $nxRefs + $commonRefs + @($loaderSource)

if ($CoreOnly) {
    Write-Host "只编核心：跳过加载器 NoteTool.dll" -ForegroundColor Yellow
}
else {
    & $csc $loaderArgs
    if ($LASTEXITCODE -ne 0) {
        if (Test-Path -LiteralPath $dll) {
            Write-Host "加载器被 NX 占用，保留旧文件（只有改 NoteTool.Loader.cs 时才需要关 NX 重编）" -ForegroundColor Yellow
        }
        else {
            throw "编译加载器失败，csc 返回 $LASTEXITCODE"
        }
    }
    else {
        Write-Host "已生成：$dll" -ForegroundColor Green
    }
}

# 公差快捷的加载器；第一次必须生成，之后 CoreOnly 可跳过，避免 NX 占用时报错
$tolLoaderArgs = @('/nologo','/target:library','/platform:x64','/codepage:65001',"/out:$tolDll") +
                 $nxRefs + $commonRefs + @($tolLoaderSource)

if ($CoreOnly -and (Test-Path -LiteralPath $tolDll)) {
    Write-Host "只编核心：跳过加载器 TolTool.dll" -ForegroundColor Yellow
}
else {
    & $csc $tolLoaderArgs
    if ($LASTEXITCODE -ne 0) {
        if (Test-Path -LiteralPath $tolDll) {
            Write-Host "TolTool.dll 被 NX 占用，保留旧文件（改 TolTool.Loader.cs 时需要关 NX 重编）" -ForegroundColor Yellow
        }
        else {
            throw "编译公差加载器失败，csc 返回 $LASTEXITCODE"
        }
    }
    else {
        Write-Host "已生成：$tolDll" -ForegroundColor Green
    }
}

# 视图排版的加载器；第一次必须生成，之后 CoreOnly 可跳过
$layoutLoaderArgs = @('/nologo','/target:library','/platform:x64','/codepage:65001',"/out:$layoutDll") +
                    $nxRefs + $commonRefs + @($layoutLoaderSource)

if ($CoreOnly -and (Test-Path -LiteralPath $layoutDll)) {
    Write-Host "只编核心：跳过加载器 LayoutTool.dll" -ForegroundColor Yellow
}
else {
    & $csc $layoutLoaderArgs
    if ($LASTEXITCODE -ne 0) {
        if (Test-Path -LiteralPath $layoutDll) {
            Write-Host "LayoutTool.dll 被 NX 占用，保留旧文件（改 LayoutTool.Loader.cs 时需要关 NX 重编）" -ForegroundColor Yellow
        }
        else {
            throw "编译视图排版加载器失败，csc 返回 $LASTEXITCODE"
        }
    }
    else {
        Write-Host "已生成：$layoutDll" -ForegroundColor Green
    }
}

# 尺寸检查的加载器；第一次必须生成，之后 CoreOnly 可跳过
$retainedLoaderArgs = @('/nologo','/target:library','/platform:x64','/codepage:65001',"/out:$retainedDll") +
                      $nxRefs + $commonRefs + @($retainedLoaderSource)

if ($CoreOnly -and (Test-Path -LiteralPath $retainedDll)) {
    Write-Host "只编核心：跳过加载器 RetainedTool.dll" -ForegroundColor Yellow
}
else {
    & $csc $retainedLoaderArgs
    if ($LASTEXITCODE -ne 0) {
        if (Test-Path -LiteralPath $retainedDll) {
            Write-Host "RetainedTool.dll 被 NX 占用，保留旧文件（改 RetainedTool.Loader.cs 时需要关 NX 重编）" -ForegroundColor Yellow
        }
        else {
            throw "编译尺寸检查加载器失败，csc 返回 $LASTEXITCODE"
        }
    }
    else {
        Write-Host "已生成：$retainedDll" -ForegroundColor Green
    }
}

# 快速视图的加载器；第一次必须生成，之后 CoreOnly 可跳过
$quickLoaderArgs = @('/nologo','/target:library','/platform:x64','/codepage:65001',"/out:$quickDll") +
                   $nxRefs + $commonRefs + @($quickLoaderSource)

if ($CoreOnly -and (Test-Path -LiteralPath $quickDll)) {
    Write-Host "只编核心：跳过加载器 QuickViewTool.dll" -ForegroundColor Yellow
}
else {
    & $csc $quickLoaderArgs
    if ($LASTEXITCODE -ne 0) {
        if (Test-Path -LiteralPath $quickDll) {
            Write-Host "QuickViewTool.dll 被 NX 占用，保留旧文件（改 QuickViewTool.Loader.cs 时需要关 NX 重编）" -ForegroundColor Yellow
        }
        else {
            throw "编译快速视图加载器失败，csc 返回 $LASTEXITCODE"
        }
    }
    else {
        Write-Host "已生成：$quickDll" -ForegroundColor Green
    }
}

# 检查更新的加载器；第一次必须生成，之后 CoreOnly 可跳过
$updateLoaderArgs = @('/nologo','/target:library','/platform:x64','/codepage:65001',"/out:$updateDll") +
                    $nxRefs + $commonRefs + @($updateLoaderSource)

if ($CoreOnly -and (Test-Path -LiteralPath $updateDll)) {
    Write-Host "只编核心：跳过加载器 UpdateTool.dll" -ForegroundColor Yellow
}
else {
    & $csc $updateLoaderArgs
    if ($LASTEXITCODE -ne 0) {
        if (Test-Path -LiteralPath $updateDll) {
            Write-Host "UpdateTool.dll 被 NX 占用，保留旧文件（改 UpdateTool.Loader.cs 时需要关 NX 重编）" -ForegroundColor Yellow
        }
        else {
            throw "编译检查更新加载器失败，csc 返回 $LASTEXITCODE"
        }
    }
    else {
        Write-Host "已生成：$updateDll" -ForegroundColor Green
    }
}

# ---------------------------------------------------------------- 4. 模板文件
Write-Step "准备注释模板"

$tplSource = Join-Path $scriptDir '注释模板.txt'
$tplTarget = Join-Path $appDir '注释模板.txt'
if ((Test-Path -LiteralPath $tplSource) -and -not (Test-Path -LiteralPath $tplTarget)) {
    Copy-Item -LiteralPath $tplSource -Destination $tplTarget
    Write-Host "已复制模板：$tplTarget" -ForegroundColor Green
}
elseif (Test-Path -LiteralPath $tplTarget) {
    Write-Host "模板已存在，保留原内容：$tplTarget"
}

# 公差预设：只复制一次，之后用户自己改，不覆盖
$tolTplSource = Join-Path $scriptDir '公差预设.txt'
$tolTplTarget = Join-Path $appDir '公差预设.txt'
if ((Test-Path -LiteralPath $tolTplSource) -and -not (Test-Path -LiteralPath $tolTplTarget)) {
    Copy-Item -LiteralPath $tolTplSource -Destination $tolTplTarget
    Write-Host "已复制公差预设：$tolTplTarget" -ForegroundColor Green
}
elseif (Test-Path -LiteralPath $tolTplTarget) {
    Write-Host "公差预设已存在，保留原内容：$tolTplTarget"
}

# 图标：源文件在工程 assets\icons，构建时按 NX 的位图名复制到 application。
# NX 会自动识别 application 目录里的自定义位图，菜单/工具条只写位图名，
# 不写绝对路径——.men 对带盘符的 BITMAP 兼容性不稳定，容易导致菜单整段加载失败。
$iconSourceDir = Join-Path $scriptDir 'assets\icons'
$iconFamilies = [ordered]@{
    'nx_note'     = 'NoteTool'
    'nx_tol'      = 'TolTool'
    'nx_layout'   = 'LayoutTool'
    'nx_retained' = 'RetainedTool'
    'nx_quick'    = 'QuickViewTool'
    'nx_update'   = 'UpdateTool'
}
# NX 按尺寸后缀自动选位图：.sc=16、.lc=24、.2s=32、.2l=48、.8s=128（菜单/工具条写基础名即可）。
$iconSizes = [ordered]@{
    'sc' = 16
    'lc' = 24
    '2s' = 32
    '2l' = 48
    '8s' = 128
}
foreach ($baseName in $iconFamilies.Keys) {
    $base = $iconFamilies[$baseName]
    foreach ($suffix in $iconSizes.Keys) {
        $size = $iconSizes[$suffix]
        $iconSource = Join-Path $iconSourceDir ("{0}-{1}.bmp" -f $base, $size)
        if (-not (Test-Path -LiteralPath $iconSource)) {
            throw "缺少图标文件：$iconSource（先运行 tools\make-icons.ps1）"
        }
        Copy-Item -LiteralPath $iconSource -Destination (Join-Path $appDir ("{0}.{1}.bmp" -f $baseName, $suffix)) -Force
    }
}
# 清理旧版单尺寸位图（nx_*_16.bmp / nx_*_24.bmp），避免旧小图残留被误用。
foreach ($baseName in $iconFamilies.Keys) {
    foreach ($oldName in @(("{0}_16.bmp" -f $baseName), ("{0}_24.bmp" -f $baseName), ("{0}_32.bmp" -f $baseName))) {
        $oldPath = Join-Path $appDir $oldName
        if (Test-Path -LiteralPath $oldPath) { Remove-Item -LiteralPath $oldPath -Force }
    }
}
# 保留旧文件名，避免旧工具条或手工配置找不到 TolTool.bmp
Copy-Item -LiteralPath (Join-Path $iconSourceDir 'TolTool.bmp') -Destination (Join-Path $appDir 'TolTool.bmp') -Force

# 面板窗口图标：多帧 ICO（16/24/32/48/64/128/256）直接放到 application，窗体按 nx_*.ico 读取
$iconIcoMap = [ordered]@{
    'nx_note'     = 'NoteTool.ico'
    'nx_tol'      = 'TolTool.ico'
    'nx_layout'   = 'LayoutTool.ico'
    'nx_retained' = 'RetainedTool.ico'
    'nx_quick'    = 'QuickViewTool.ico'
    'nx_update'   = 'UpdateTool.ico'
}
foreach ($targetName in $iconIcoMap.Keys) {
    $iconSource = Join-Path $iconSourceDir $iconIcoMap[$targetName]
    if (-not (Test-Path -LiteralPath $iconSource)) {
        throw "缺少窗口图标文件：$iconSource（先运行 tools\make-icons.ps1）"
    }
    Copy-Item -LiteralPath $iconSource -Destination (Join-Path $appDir ($targetName + '.ico')) -Force
}
Write-Host "已更新图标：$appDir" -ForegroundColor Green

# ---------------------------------------------------------------- 5. 菜单脚本
Write-Step "生成 NX 菜单脚本"

$menText = @"
VERSION 120

! HTNX工具箱 —— 菜单脚本（由 build.ps1 自动生成，换目录后重跑一次即可）

EDIT UG_GATEWAY_MAIN_MENUBAR

BEFORE UG_HELP
CASCADE_BUTTON HTNX_MENU
LABEL HTNX工具箱
END_OF_BEFORE

MENU HTNX_MENU
BUTTON NXNOTE_INSERT
LABEL 快速注释...
BITMAP nx_note
ACTIONS $dll
BUTTON NXTOL_LAUNCH
LABEL 打开公差快捷...
BITMAP nx_tol
ACTIONS $tolDll
BUTTON NXLAYOUT_LAUNCH
LABEL 打开视图排版...
BITMAP nx_layout
ACTIONS $layoutDll
BUTTON NXQUICK_LAUNCH
LABEL 快速布置视图...
BITMAP nx_quick
ACTIONS $quickDll
BUTTON NXRETAINED_SELECT
LABEL 选中悬空尺寸...
BITMAP nx_retained
ACTIONS $retainedDll
BUTTON NXUPDATE_CHECK
LABEL 检查更新...
BITMAP nx_update
ACTIONS $updateDll
END_OF_MENU
"@

$menPath = Join-Path $startupDir 'NoteTool.men'
[System.IO.File]::WriteAllText($menPath, $menText, [System.Text.Encoding]::GetEncoding(936))
Write-Host "已生成：$menPath" -ForegroundColor Green

# 工具条：六个入口放在同一条“HTNX工具箱”里，图标与菜单共用同一套资源。
# 文件名仍保留 TolTool.tbr，避免旧安装目录里残留两个同名工具条。
$tbrText = @"
TITLE HTNX工具箱
VERSION 170
DOCK TOP
BUTTON NXNOTE_INSERT
LABEL 注释助手
BITMAP nx_note
ACTION $dll
SEPARATOR
BUTTON NXTOL_LAUNCH
LABEL 公差快捷
BITMAP nx_tol
ACTION $tolDll
SEPARATOR
BUTTON NXLAYOUT_LAUNCH
LABEL 视图排版
BITMAP nx_layout
ACTION $layoutDll
SEPARATOR
BUTTON NXQUICK_LAUNCH
LABEL 快速视图
BITMAP nx_quick
ACTION $quickDll
SEPARATOR
BUTTON NXRETAINED_SELECT
LABEL 尺寸检查
BITMAP nx_retained
ACTION $retainedDll
SEPARATOR
BUTTON NXUPDATE_CHECK
LABEL 检查更新
BITMAP nx_update
ACTION $updateDll
"@

$tbrPath = Join-Path $startupDir 'TolTool.tbr'
[System.IO.File]::WriteAllText($tbrPath, $tbrText, [System.Text.Encoding]::GetEncoding(936))
Write-Host "已生成：$tbrPath" -ForegroundColor Green

# NX 2306 默认是 Ribbon 界面，只有 .tbr 不会自动出现；
# 新的功能区选项卡 .rtb 必须放在 startup 目录，NX 启动时才会自动加载到顶部功能区。
# 旧版误放在 application 目录不会被 NX 自动识别，这里顺手清理掉。
# 按钮定义复用 .men 里的 ID，图标仍从 application 的 nx_*.sc/lc/2s/2l/8s.bmp 多尺寸位图取。
$rtbText = @"
TITLE HTNX工具箱
VERSION 170

BEGIN_GROUP NXNOTE_TOOLS_GROUP
LABEL HTNX工具箱

BUTTON NXNOTE_INSERT
RIBBON_STYLE MEDIUM_IMAGE_AND_TEXT

BUTTON NXTOL_LAUNCH
RIBBON_STYLE MEDIUM_IMAGE_AND_TEXT

BUTTON NXLAYOUT_LAUNCH
RIBBON_STYLE MEDIUM_IMAGE_AND_TEXT

BUTTON NXQUICK_LAUNCH
RIBBON_STYLE MEDIUM_IMAGE_AND_TEXT

BUTTON NXRETAINED_SELECT
RIBBON_STYLE MEDIUM_IMAGE_AND_TEXT

BUTTON NXUPDATE_CHECK
RIBBON_STYLE MEDIUM_IMAGE_AND_TEXT

END_GROUP
"@

$rtbPath = Join-Path $startupDir 'NXNoteTools.rtb'
[System.IO.File]::WriteAllText($rtbPath, $rtbText, [System.Text.Encoding]::GetEncoding(936))
Write-Host "已生成：$rtbPath" -ForegroundColor Green
$legacyRtb = Join-Path $appDir 'NXNoteTools.rtb'
if (Test-Path -LiteralPath $legacyRtb) {
    Remove-Item -LiteralPath $legacyRtb -Force
    Write-Host "已清理旧版 application 下的 NXNoteTools.rtb" -ForegroundColor Yellow
}

# ---------------------------------------------------------------- 6. 可选注册
if ($Register) {
    Write-Step "注册到 NX（custom_dirs.dat）"
    $customDirs = Join-Path $NxBase 'UGII\menus\custom_dirs.dat'
    if (-not (Test-Path -LiteralPath $customDirs)) {
        Write-Warning "找不到 $customDirs，这一步跳过。"
    }
    else {
        $content = Get-Content -LiteralPath $customDirs -Raw -ErrorAction SilentlyContinue
        if ($content -like "*$InstallDir*") {
            Write-Host "custom_dirs.dat 里已经有这个目录，无需重复写入。"
        }
        else {
            Copy-Item -LiteralPath $customDirs -Destination ($customDirs + '.bak') -Force
            [System.IO.File]::AppendAllText($customDirs, "`r`n$InstallDir`r`n", [System.Text.Encoding]::Default)
            Write-Host "已写入 custom_dirs.dat，原文件备份为 custom_dirs.dat.bak" -ForegroundColor Green
        }
    }
}

# ---------------------------------------------------------------- 7. 收尾提示
Write-Host ""
Write-Host "全部完成。" -ForegroundColor Green
Write-Host ""
Write-Host "让它在 NX 菜单里出现（两种任选其一，改完重启 NX）："
Write-Host "  A. 系统环境变量里加 UGII_USER_DIR = $InstallDir"
Write-Host "  B. 把 $InstallDir 这一行加到 $NxBase\UGII\menus\custom_dirs.dat"
Write-Host ""
Write-Host "只想先试一下效果：NX 里点 文件 → 执行 → NX Open，选中："
Write-Host "  $dll"
