# 按《Windows 远程桌面配置指南》一次性做完三件事，可重复执行。
# 1. 开启远程桌面（3389，服务开机自启，放行防火墙）
# 2. 用本脚本同目录的 OpenSSH-Win64-v9.5.0.0.msi 安装 sshd
# 3. 创建 rdpuser（密码与指南一致），可远程桌面，也可 SSH
# 双击同目录的 setup-rdp-ssh.bat 即可，bat 会申请管理员权限。

$ErrorActionPreference = 'Stop'

$UserName = 'rdpuser'
$Password = 'Wogemu2022'
$MsiName = 'OpenSSH-Win64-v9.5.0.0.msi'

function Write-Step($msg) {
    Write-Host ''
    Write-Host $msg -ForegroundColor Cyan
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    throw '需要管理员权限。请双击 setup-rdp-ssh.bat，不要直接右键用普通 PowerShell 运行。'
}

$edition = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').EditionID
if ($edition -match 'Home|^Core') {
    throw "当前版本是 $edition。家庭版不能当远程桌面服务端，需要专业版或企业版。"
}

Write-Step '1/3 开启远程桌面'
Set-ItemProperty 'HKLM:\System\CurrentControlSet\Control\Terminal Server' -Name fDenyTSConnections -Value 0
$policyKey = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services'
if (Test-Path $policyKey) {
    Set-ItemProperty $policyKey -Name fDenyTSConnections -Value 0
}
Set-Service TermService -StartupType Automatic
Start-Service TermService

$rdpRules = @(Get-NetFirewallRule -Name 'RemoteDesktop*' -ErrorAction SilentlyContinue)
if ($rdpRules.Count -gt 0) {
    Enable-NetFirewallRule -Name ($rdpRules.Name)
} else {
    New-NetFirewallRule -Name 'RDP-3389' -DisplayName 'Remote Desktop 3389' -Enabled True -Direction Inbound -Protocol TCP -Action Allow -LocalPort 3389 | Out-Null
}

Get-NetConnectionProfile | Where-Object { $_.NetworkCategory -eq 'Public' } | ForEach-Object {
    try {
        Set-NetConnectionProfile -InterfaceIndex $_.InterfaceIndex -NetworkCategory Private
        Write-Host "网络 $($_.InterfaceAlias) 是公用网络，已改为专用网络"
    } catch {
        Write-Host "网络 $($_.InterfaceAlias) 改专用网络失败：$($_.Exception.Message)" -ForegroundColor Yellow
    }
}

Write-Step '2/3 安装 OpenSSH'
$sshd = Get-Service sshd -ErrorAction SilentlyContinue
if ($sshd) {
    Write-Host 'sshd 服务已存在，跳过安装'
} else {
    $msi = Join-Path $PSScriptRoot $MsiName
    if (-not (Test-Path -LiteralPath $msi)) {
        throw "找不到安装包：$msi 。请把 $MsiName 和本脚本放在同一个文件夹。"
    }
    $log = Join-Path $env:TEMP 'openssh-install.log'
    Write-Host "正在安装 $MsiName"
    $arg = '/i "{0}" /qn /norestart /l*v "{1}"' -f $msi, $log
    $proc = Start-Process msiexec.exe -ArgumentList $arg -Wait -PassThru
    if ($proc.ExitCode -notin 0, 3010, 1638) {
        throw "OpenSSH 安装失败，msiexec 退出码 $($proc.ExitCode)，日志：$log"
    }
    $installScript = 'C:\Program Files\OpenSSH\install-sshd.ps1'
    for ($i = 0; $i -lt 20; $i++) {
        $sshd = Get-Service sshd -ErrorAction SilentlyContinue
        if ($sshd) { break }
        Start-Sleep -Seconds 1
    }
    if (-not $sshd -and (Test-Path -LiteralPath $installScript)) {
        & $installScript
        $sshd = Get-Service sshd -ErrorAction SilentlyContinue
    }
    if (-not $sshd) {
        throw "安装结束但没有 sshd 服务。日志：$log"
    }
}

Set-Service -Name sshd -StartupType Automatic
Start-Service sshd

$sshRule = Get-NetFirewallRule -Name 'sshd','OpenSSH-Server-In-TCP' -ErrorAction SilentlyContinue
if (-not $sshRule) {
    New-NetFirewallRule -Name sshd -DisplayName 'OpenSSH Server (sshd)' -Enabled True -Direction Inbound -Protocol TCP -Action Allow -LocalPort 22 | Out-Null
} else {
    Enable-NetFirewallRule -Name $sshRule.Name
}

if (-not (Test-Path 'HKLM:\SOFTWARE\OpenSSH')) {
    New-Item 'HKLM:\SOFTWARE\OpenSSH' | Out-Null
}
New-ItemProperty -Path 'HKLM:\SOFTWARE\OpenSSH' -Name DefaultShell -Value 'C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe' -PropertyType String -Force | Out-Null

Write-Step '3/3 创建 rdpuser'
$secure = ConvertTo-SecureString $Password -AsPlainText -Force
$existing = Get-LocalUser -Name $UserName -ErrorAction SilentlyContinue
if (-not $existing) {
    New-LocalUser -Name $UserName -Password $secure -FullName '远程桌面专用' -Description 'RDP and SSH' -PasswordNeverExpires -AccountNeverExpires | Out-Null
    Write-Host "已创建 $UserName"
} else {
    Set-LocalUser -Name $UserName -Password $secure -PasswordNeverExpires $true
    if (-not $existing.Enabled) { Enable-LocalUser -Name $UserName }
    Write-Host "$UserName 已存在，密码已同步为指南中的密码，并设为永不过期"
}
& net.exe user $UserName /expires:never | Out-Null

foreach ($group in @('Administrators', 'Remote Desktop Users')) {
    $members = & net.exe localgroup $group
    $already = $members | Where-Object { $_.Trim() -eq $UserName }
    if (-not $already) {
        & net.exe localgroup $group $UserName /add | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "把 $UserName 加入 $group 失败" }
        Write-Host "已加入 $group"
    } else {
        Write-Host "已在 $group 中"
    }
}

Write-Step '检查结果'
$listen3389 = $null
$listen22 = $null
foreach ($i in 1..15) {
    $listen3389 = Get-NetTCPConnection -LocalPort 3389 -State Listen -ErrorAction SilentlyContinue
    $listen22 = Get-NetTCPConnection -LocalPort 22 -State Listen -ErrorAction SilentlyContinue
    if ($listen3389 -and $listen22) { break }
    Start-Sleep -Seconds 1
}
$deny = (Get-ItemProperty 'HKLM:\System\CurrentControlSet\Control\Terminal Server').fDenyTSConnections
$term = Get-Service TermService
$ssh = Get-Service sshd
Write-Host ("远程桌面开关 fDenyTSConnections = {0}（0 为允许）" -f $deny)
Write-Host ("TermService  {0}  {1}" -f $term.Status, $term.StartType)
Write-Host ("sshd         {0}  {1}" -f $ssh.Status, $ssh.StartType)
Write-Host ("3389 监听：{0}" -f $(if ($listen3389) { '是' } else { '否' }))
Write-Host ("22 监听：{0}" -f $(if ($listen22) { '是' } else { '否' }))

if ($deny -ne 0 -or $term.Status -ne 'Running' -or $ssh.Status -ne 'Running' -or -not $listen3389 -or -not $listen22) {
    throw '有项目未就绪，请看上面的检查结果。'
}

Write-Host ''
Write-Host '完成。' -ForegroundColor Green
Write-Host "SSH：ssh $UserName@这台机器的IP    密码 $Password"
Write-Host '远程桌面：同一密码可用。要看到开机自启的比分牌，请用 Administrator 登录。'
