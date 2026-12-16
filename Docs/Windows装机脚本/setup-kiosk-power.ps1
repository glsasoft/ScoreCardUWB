# 比分牌主机「白天永不息屏 / 不闲置睡眠」：
# 1. 高性能电源方案
# 2. 关闭显示器 / 睡眠 / 休眠 / 混合睡眠 / 无人值守睡眠 超时均为 0（交流+直流）
# 3. 关闭屏保（当前用户 + 默认用户配置单元）
# 注意：不关闭「休眠」功能本身；夜间 23:00→09:00 定时休眠仍由 UWB 设置面板写入计划任务。
# 双击同目录 setup-kiosk-power.bat 即可（会申请管理员权限）。可重复执行。

$ErrorActionPreference = 'Stop'

function Write-Step($msg) {
    Write-Host ''
    Write-Host $msg -ForegroundColor Cyan
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    throw '需要管理员权限。请双击 setup-kiosk-power.bat。'
}

Write-Step '1/3 切换高性能电源方案'
$highPerf = '8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c'
powercfg /setactive $highPerf | Out-Null
powercfg /hibernate on | Out-Null

Write-Step '2/3 闲置超时全部设为永不（0）'
# 显示：VIDEOIDLE；睡眠：STANDBYIDLE / HIBERNATEIDLE / HYBRIDSLEEP / UNATTENDSLEEP
$settings = @(
    @('SUB_VIDEO', 'VIDEOIDLE'),
    @('SUB_SLEEP', 'STANDBYIDLE'),
    @('SUB_SLEEP', 'HIBERNATEIDLE'),
    @('SUB_SLEEP', 'HYBRIDSLEEP'),
    @('SUB_SLEEP', 'UNATTENDSLEEP')
)
foreach ($s in $settings) {
    powercfg /setacvalueindex SCHEME_CURRENT $s[0] $s[1] 0 | Out-Null
    powercfg /setdcvalueindex SCHEME_CURRENT $s[0] $s[1] 0 | Out-Null
}
# 取消「无人值守睡眠」隐藏属性，确保索引可写（与夜间方案脚本一致）
powercfg -attributes SUB_SLEEP 7bc4a2f9-d8fc-4469-b07b-33eb785aaca0 -ATTRIB_HIDE | Out-Null
powercfg /setactive SCHEME_CURRENT | Out-Null

Write-Step '3/3 关闭屏保'
$desktop = 'HKCU:\Control Panel\Desktop'
Set-ItemProperty -Path $desktop -Name ScreenSaveActive -Value '0' -Type String
Set-ItemProperty -Path $desktop -Name ScreenSaveTimeOut -Value '0' -Type String -ErrorAction SilentlyContinue
Remove-ItemProperty -Path $desktop -Name 'SCRNSAVE.EXE' -ErrorAction SilentlyContinue
Set-ItemProperty -Path $desktop -Name PowerOffActive -Value '0' -Type String -ErrorAction SilentlyContinue
& reg.exe add 'HKU\.DEFAULT\Control Panel\Desktop' /v ScreenSaveActive /t REG_SZ /d 0 /f | Out-Null
& reg.exe add 'HKCU\Control Panel\Desktop' /v ScreenSaveActive /t REG_SZ /d 0 /f | Out-Null

$dir = 'C:\ProgramData\ScoreCard'
if (-not (Test-Path -LiteralPath $dir)) {
    New-Item -Path $dir -ItemType Directory -Force | Out-Null
}
$log = Join-Path $dir 'kiosk-power-setup.log'
$line = '{0} setup-kiosk-power applied' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')
Add-Content -LiteralPath $log -Value $line

Write-Host ''
Write-Host '完成：白天不会因闲置息屏/睡眠；夜间定时休眠仍用 UWB「系统设置」配置。' -ForegroundColor Green
Write-Host '日志：' $log
