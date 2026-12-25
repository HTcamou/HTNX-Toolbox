param(
    [Parameter(Mandatory = $true)]
    [string]$InstallDir,
    [switch]$Unregister
)

$ErrorActionPreference = 'Stop'
$install = [System.IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
$logPath = Join-Path $install 'install.log'
$failed = $false

function Write-InstallLog {
    param([string]$Message)
    try {
        $line = '[{0}] {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Message
        Add-Content -LiteralPath $logPath -Value $line -Encoding UTF8 -ErrorAction SilentlyContinue
    } catch {
        # 日志失败不影响安装
    }
}

$customDirsFiles = New-Object System.Collections.Generic.List[string]
function Add-CustomDirsCandidate {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { return }
    if (-not (Test-Path -LiteralPath $Path)) { return }
    if (-not $customDirsFiles.Contains($Path)) {
        $customDirsFiles.Add($Path)
    }
}

# 优先使用 NX 当前环境变量，再检查 NX 2306 的默认路径。
if ($env:UGII_BASE_DIR) {
    Add-CustomDirsCandidate (Join-Path $env:UGII_BASE_DIR 'UGII\menus\custom_dirs.dat')
}
foreach ($nxRoot in @(
    'C:\Program Files\Siemens\NX2306',
    'C:\Program Files (x86)\Siemens\NX2306'
)) {
    Add-CustomDirsCandidate (Join-Path $nxRoot 'UGII\menus\custom_dirs.dat')
}

if ($customDirsFiles.Count -eq 0) {
    Write-InstallLog '未找到 NX 2306 的 custom_dirs.dat，跳过自动注册。'
    exit 2
}

$encoding = [System.Text.Encoding]::GetEncoding(936)
foreach ($customDirsFile in $customDirsFiles) {
    try {
        $text = [System.IO.File]::ReadAllText($customDirsFile, $encoding)
        $lines = New-Object System.Collections.Generic.List[string]
        foreach ($line in ($text -split "`r?`n")) {
            $lines.Add($line)
        }

        $changed = $false
        $found = $false
        foreach ($line in $lines) {
            if ($line.Trim() -ieq $install) {
                $found = $true
                break
            }
        }

        if ($Unregister) {
            if ($found) {
                $kept = New-Object System.Collections.Generic.List[string]
                foreach ($line in $lines) {
                    if ($line.Trim() -ine $install) {
                        $kept.Add($line)
                    }
                }
                $lines = $kept
                $changed = $true
            }
        }
        elseif (-not $found) {
            $lines.Add('')
            $lines.Add($install)
            $changed = $true
        }

        if ($changed) {
            $backup = $customDirsFile + '.NXNoteTool.bak'
            if (-not (Test-Path -LiteralPath $backup)) {
                Copy-Item -LiteralPath $customDirsFile -Destination $backup -Force
            }

            $output = ($lines -join "`r`n").TrimEnd("`r`n") + "`r`n"
            [System.IO.File]::WriteAllText($customDirsFile, $output, $encoding)
            $action = if ($Unregister) { '移除' } else { '写入' }
            Write-InstallLog "$action custom_dirs.dat：$customDirsFile"
        }
        else {
            Write-InstallLog "custom_dirs.dat 已包含：$install"
        }
    }
    catch {
        $failed = $true
        Write-InstallLog "处理 custom_dirs.dat 失败：$customDirsFile；$($_.Exception.Message)"
    }
}

if ($failed) { exit 1 }
exit 0
