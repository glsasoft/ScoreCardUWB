# 安装 Nooploop IPS Tool 定位服务：复制到 C:\IPSTool，注册开机计划任务（SYSTEM），放行防火墙并立即启动。
# 安装包 IPS Tool v1.1.5.exe 与本脚本放在同一个文件夹。可重复执行，已有数据 C:\IPSTool\data 不会被删除。
# 装完后还需手动：浏览器打开 http://localhost:8080，把「系统」里的本机验证码发给厂商换许可证并验证。

$ErrorActionPreference = 'Stop'

$InstallerName = 'IPS Tool v1.1.5.exe'
$Dest = 'C:\IPSTool'
$ExePath = Join-Path $Dest 'IPSTool.exe'
$TaskName = 'IPSTool'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    throw '需要管理员权限。请双击 setup-ips.bat。'
}

$src = Join-Path $PSScriptRoot $InstallerName
if (-not (Test-Path -LiteralPath $src)) {
    throw "找不到安装包：$src 。请把 $InstallerName 和本脚本放在同一个文件夹。"
}

if (-not (Test-Path 'HKLM:\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64')) {
    Write-Host '未检测到 VC++ 运行库，请先安装 https://aka.ms/vs/17/release/vc_redist.x64.exe' -ForegroundColor Yellow
}

Write-Host '1/3 复制程序' -ForegroundColor Cyan
Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
Stop-Process -Name IPSTool -Force -ErrorAction SilentlyContinue
Start-Sleep 2
New-Item -ItemType Directory -Force $Dest | Out-Null
Copy-Item -LiteralPath $src -Destination $ExePath -Force

Write-Host '2/3 注册开机自启任务与防火墙' -ForegroundColor Cyan
$a = New-ScheduledTaskAction -Execute $ExePath -WorkingDirectory $Dest
$t = New-ScheduledTaskTrigger -AtStartup
$p = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -RunLevel Highest -LogonType ServiceAccount
$s = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
Register-ScheduledTask -TaskName $TaskName -Action $a -Trigger $t -Principal $p -Settings $s -Force | Out-Null

Remove-NetFirewallRule -DisplayName $TaskName -ErrorAction SilentlyContinue
New-NetFirewallRule -DisplayName $TaskName -Direction Inbound -Program $ExePath -Action Allow -Profile Any | Out-Null

Write-Host '3/3 启动' -ForegroundColor Cyan
Start-ScheduledTask -TaskName $TaskName
Start-Sleep 6
$listen = Get-NetTCPConnection -State Listen -LocalPort 8080 -ErrorAction SilentlyContinue
if ($listen) {
    Write-Host 'IPS Tool 已运行，端口 8080 正常。请打开 http://localhost:8080 完成许可证验证。' -ForegroundColor Green
} else {
    Write-Host '8080 未监听，请查看 C:\IPSTool\data\server\logs' -ForegroundColor Red
}
