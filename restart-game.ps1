# 重启 Sea Power 的固定流程。
#
# 目的：避免 Steam 弹「启动此游戏时发生错误：游戏已在运行」。
# 原因：直接 Start-Process Sea Power.exe 时，Steam 通过进程检测认为游戏在运行，
# 但进程被杀后 Steam 的「运行中」状态不会立刻同步；此时再直接起 exe 或从 Steam
# 点启动都会撞上这个提示。所以这里统一：彻底杀干净 -> 等进程消失 -> 交给 Steam 启动。

param(
    [string]$GameDir = $env:SEA_POWER_DIR
)

$game = if ($GameDir) { $GameDir } else { Join-Path ${env:ProgramFiles(x86)} 'Steam\steamapps\common\Sea Power' }
$exe  = Join-Path $game 'Sea Power.exe'
if (-not (Test-Path $exe)) {
    Write-Warning ("找不到 Sea Power.exe（{0}）。请设置环境变量 SEA_POWER_DIR 或传 -GameDir。" -f $exe)
    return
}

function Wait-ProcessGone([string]$name, [int]$timeoutSec = 30) {
    $deadline = (Get-Date).AddSeconds($timeoutSec)
    while ((Get-Date) -lt $deadline) {
        if (-not (Get-Process $name -ErrorAction SilentlyContinue)) { return $true }
        Start-Sleep -Milliseconds 500
    }
    return $false
}

# 1) 终结所有残留进程
Get-Process 'Sea Power' -ErrorAction SilentlyContinue | Stop-Process -Force
if (-not (Wait-ProcessGone 'Sea Power' 30)) {
    Write-Warning 'Sea Power 进程 30 秒后仍未退出'
    return
}
Start-Sleep -Seconds 2   # 给 Steam 一点时间更新运行状态

# 2) 通过 Steam 启动（Steam 会正确登记运行状态）
Start-Process 'steam://rungameid/1286220'

# 3) 等进程出现
$deadline = (Get-Date).AddSeconds(60)
while ((Get-Date) -lt $deadline) {
    $p = Get-Process 'Sea Power' -ErrorAction SilentlyContinue
    if ($p) {
        Write-Host ("Sea Power started, pid=" + $p.Id)
        return
    }
    Start-Sleep -Milliseconds 500
}
Write-Warning 'Steam 启动超时，可能被 Steam 客户端拦住，需要手动点一下'
