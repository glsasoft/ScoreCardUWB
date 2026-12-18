# 按《Windows 远程桌面配置指南》一次性做完，可重复执行。
# 1. 开启远程桌面（3389，服务开机自启，放行防火墙）
#    若系统自带 RDP 组件过旧、服务在跑但不监听 3389，用同目录 rdp-bin 里的
#    Win10 22H2 专业版组件替换。替换后脚本结束时会重启，起来后才监听 3389。
# 2. 用本脚本同目录的 OpenSSH-Win64-v9.5.0.0.msi 安装 sshd
# 3. 给现有的本地 Administrator 设置密码，并让开机直接进入该账户桌面。不新建账户。
# 4. RDP 断开后自动把会话 tscon 回本机控制台，避免卡在登录界面。
# 双击同目录的 setup-rdp-ssh.bat 即可，bat 会申请管理员权限。
# 新机器请整夹拷贝：本脚本、bat、OpenSSH msi、rdp-bin 缺一不可。

$ErrorActionPreference = 'Stop'

$Password = 'Wogemu2022'
$MsiName = 'OpenSSH-Win64-v9.5.0.0.msi'

function Write-Step($msg) {
    Write-Host ''
    Write-Host $msg -ForegroundColor Cyan
}

function Install-RdpComponents {
    $binDir = Join-Path $PSScriptRoot 'rdp-bin'
    if (-not (Test-Path -LiteralPath $binDir)) {
        Write-Host '未找到 rdp-bin，跳过 RDP 组件替换' -ForegroundColor Yellow
        return $false
    }
    $files = @(
        'termsrv.dll',
        'rdpcorets.dll',
        'rdpserverbase.dll',
        'rdpbase.dll',
        'umrdp.dll',
        'rdpudd.dll',
        'rdpcfgex.dll'
    )
    $need = @()
    foreach ($f in $files) {
        $src = Join-Path $binDir $f
        if (-not (Test-Path -LiteralPath $src)) { throw "rdp-bin 缺少 $f" }
        $dst = Join-Path $env:SystemRoot "System32\$f"
        $srcHash = (Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash
        $dstHash = $null
        if (Test-Path -LiteralPath $dst) {
            $dstHash = (Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash
        }
        if ($srcHash -ne $dstHash) { $need += $f }
    }
    if ($need.Count -eq 0) {
        Write-Host 'RDP 组件已与 rdp-bin 一致'
        return $false
    }
    Write-Host ("RDP 组件与 22H2 不一致，将替换：{0}" -f ($need -join ', '))
    foreach ($name in 'UmRdpService', 'TermService') {
        $svc = Get-Service $name -ErrorAction SilentlyContinue
        if ($svc -and $svc.Status -ne 'Stopped') {
            Stop-Service $name -Force -ErrorAction SilentlyContinue
        }
    }
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Service TermService).Status -ne 'Stopped' -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 400
    }
    if ((Get-Service TermService).Status -ne 'Stopped') {
        $procId = (Get-CimInstance Win32_Service -Filter "Name='TermService'").ProcessId
        if ($procId -gt 0) {
            Stop-Process -Id $procId -Force -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 1
        }
    }
    $bak = 'C:\ProgramData\ScoreCard\rdp-dll-backup'
    if (-not (Test-Path -LiteralPath $bak)) {
        New-Item -ItemType Directory -Path $bak -Force | Out-Null
    }
    foreach ($f in $need) {
        $src = Join-Path $binDir $f
        $dst = Join-Path $env:SystemRoot "System32\$f"
        if (Test-Path -LiteralPath $dst) {
            Copy-Item -LiteralPath $dst -Destination (Join-Path $bak $f) -Force -ErrorAction SilentlyContinue
            & takeown.exe /f $dst | Out-Null
            & icacls.exe $dst /grant '*S-1-5-32-544:F' | Out-Null
        }
        try {
            Copy-Item -LiteralPath $src -Destination $dst -Force -ErrorAction Stop
            Write-Host "已替换 $f"
        } catch {
            $bakName = $f + '.bak_old'
            $bakPath = Join-Path $env:SystemRoot "System32\$bakName"
            if (Test-Path -LiteralPath $bakPath) {
                Remove-Item -LiteralPath $bakPath -Force -ErrorAction SilentlyContinue
            }
            Rename-Item -LiteralPath $dst -NewName $bakName -Force
            Copy-Item -LiteralPath $src -Destination $dst -Force
            Move-Item -LiteralPath $bakPath -Destination (Join-Path $bak $bakName) -Force -ErrorAction SilentlyContinue
            Write-Host "已替换 $f（原文件被占用，重启后加载新文件）"
        }
    }
    return $true
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    throw '需要管理员权限。请双击 setup-rdp-ssh.bat，不要直接右键用普通 PowerShell 运行。'
}

$edition = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').EditionID
if ($edition -match 'Home|^Core') {
    throw "当前版本是 $edition。家庭版不能当远程桌面服务端，需要专业版或企业版。"
}

Write-Step '1/4 开启远程桌面'
Set-ItemProperty 'HKLM:\System\CurrentControlSet\Control\Terminal Server' -Name fDenyTSConnections -Value 0
$policyKey = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services'
if (Test-Path $policyKey) {
    Set-ItemProperty $policyKey -Name fDenyTSConnections -Value 0
}
Set-Service TermService -StartupType Automatic
$rdpDllReplaced = Install-RdpComponents
if (-not $rdpDllReplaced) {
    Start-Service TermService
}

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

Write-Step '2/4 安装 OpenSSH'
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

Write-Step '3/4 设置本地 Administrator 密码'
$admin = Get-LocalUser | Where-Object { $_.SID.Value.EndsWith('-500') } | Select-Object -First 1
if (-not $admin) { throw '找不到内置本地 Administrator（SID 以 -500 结尾的账户）' }

$secure = ConvertTo-SecureString $Password -AsPlainText -Force
Set-LocalUser -Name $admin.Name -Password $secure -PasswordNeverExpires $true
if (-not $admin.Enabled) {
    Enable-LocalUser -Name $admin.Name
    Write-Host "$($admin.Name) 之前是禁用的，已启用"
}
# 清掉“下次登录必须改密码”，否则会挡住开机自动登录
& net.exe user $admin.Name /logonpasswordchg:no | Out-Null
if ($LASTEXITCODE -ne 0) { throw "清除下次登录必须改密码失败，退出码 $LASTEXITCODE" }
& net.exe user $admin.Name /expires:never | Out-Null
if ($LASTEXITCODE -ne 0) { throw "设置账户永不过期失败，退出码 $LASTEXITCODE" }
Write-Host "已把 $($admin.Name) 的密码设为脚本中的密码，并设为永不过期"

$winlogon = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
New-ItemProperty -Path $winlogon -Name AutoAdminLogon -Value '1' -PropertyType String -Force | Out-Null
New-ItemProperty -Path $winlogon -Name DefaultUserName -Value $admin.Name -PropertyType String -Force | Out-Null
New-ItemProperty -Path $winlogon -Name DefaultDomainName -Value $env:COMPUTERNAME -PropertyType String -Force | Out-Null
New-ItemProperty -Path $winlogon -Name DefaultPassword -Value $Password -PropertyType String -Force | Out-Null
# ForceAutoLogon=1 会导致 Windows App/RDP 连不上（0x5）。开机自动登录靠 AutoAdminLogon 即可；
# RDP 断开后回桌面靠下面的 tscon 任务，不要改回 1。
New-ItemProperty -Path $winlogon -Name ForceAutoLogon -Value '0' -PropertyType String -Force | Out-Null
$personal = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Personalization'
if (-not (Test-Path $personal)) { New-Item -Path $personal -Force | Out-Null }
New-ItemProperty -Path $personal -Name NoLockScreen -Value 1 -PropertyType DWord -Force | Out-Null
New-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' -Name DisableCAD -Value 1 -PropertyType DWord -Force | Out-Null
Write-Host "已设置开机自动登录 $($admin.Name)，并关闭锁屏。重启后直接进入桌面。"

Write-Step '4/4 RDP 断开后自动回到本机桌面'
$scoreDir = 'C:\ProgramData\ScoreCard'
if (-not (Test-Path -LiteralPath $scoreDir)) {
    New-Item -Path $scoreDir -ItemType Directory -Force | Out-Null
}
$returnScript = Join-Path $scoreDir 'rdp-return-console.ps1'
@'
# RDP 断开后，把已断开的用户会话扔回本机 console，避免卡在登录界面。
$ErrorActionPreference = 'SilentlyContinue'
$log = 'C:\ProgramData\ScoreCard\rdp-return-console.log'
function Write-ReturnLog([string]$msg) {
    $line = '{0} {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $msg
    Add-Content -LiteralPath $log -Value $line -ErrorAction SilentlyContinue
}

Start-Sleep -Seconds 2
try {
    $lines = @(& "$env:SystemRoot\System32\qwinsta.exe" 2>&1 | ForEach-Object { "$_" })
    Write-ReturnLog ('qwinsta | ' + ($lines -join ' || '))
    foreach ($line in $lines) {
        if ($line -match 'SESSIONNAME|会话') { continue }
        $s = $line
        if ($s.StartsWith('>')) { $s = $s.Substring(1) }
        if ($s.Length -lt 48) { continue }
        $sessionName = $s.Substring(0, 19).Trim()
        $userName = $s.Substring(19, 22).Trim()
        $idStr = $s.Substring(41, 5).Trim()
        $state = $s.Substring(46).Trim()
        if (-not $userName) { continue }
        if ($idStr -notmatch '^\d+$') { continue }
        if ($state -notmatch '^(Disc|Disconnected|断开)') { continue }
        if ($sessionName -eq 'services') { continue }
        Write-ReturnLog ("tscon id=$idStr user=$userName session=$sessionName state=$state")
        $p = Start-Process -FilePath "$env:SystemRoot\System32\tscon.exe" -ArgumentList @($idStr, '/dest:console') -Wait -PassThru -WindowStyle Hidden
        Write-ReturnLog ("tscon exit=$($p.ExitCode)")
    }
} catch {
    Write-ReturnLog ('ERR ' + $_.Exception.Message)
}
'@ | Set-Content -LiteralPath $returnScript -Encoding UTF8

$taskName = 'RdpReturnToConsole'
Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
$taskXml = @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>RDP 断开后把用户会话 tscon 回本机控制台，避免卡在登录界面</Description>
  </RegistrationInfo>
  <Triggers>
    <EventTrigger>
      <Enabled>true</Enabled>
      <Subscription>&lt;QueryList&gt;&lt;Query Id="0" Path="Microsoft-Windows-TerminalServices-LocalSessionManager/Operational"&gt;&lt;Select Path="Microsoft-Windows-TerminalServices-LocalSessionManager/Operational"&gt;*[System[(EventID=24 or EventID=40)]]&lt;/Select&gt;&lt;/Query&gt;&lt;/QueryList&gt;</Subscription>
    </EventTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>S-1-5-18</UserId>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <Enabled>true</Enabled>
    <Hidden>true</Hidden>
    <ExecutionTimeLimit>PT2M</ExecutionTimeLimit>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>powershell.exe</Command>
      <Arguments>-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "$returnScript"</Arguments>
    </Exec>
  </Actions>
</Task>
"@
Register-ScheduledTask -TaskName $taskName -Xml $taskXml -Force | Out-Null
Write-Host "已安装 $returnScript，并注册计划任务 $taskName（事件 24/40）"

if ($rdpDllReplaced) {
    Write-Host ''
    Write-Host 'RDP 组件已换成 22H2 版本。15 秒后重启，起来后才会监听 3389。' -ForegroundColor Yellow
    Write-Host 'SSH、自动登录、断开回桌面都已写好，重启后不用再运行本脚本。'
    & shutdown.exe /r /t 15 /c "RDP components updated"
    exit 0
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

$returnTask = Get-ScheduledTask -TaskName 'RdpReturnToConsole' -ErrorAction SilentlyContinue
Write-Host ("RdpReturnToConsole 任务：{0}" -f $(if ($returnTask) { $returnTask.State } else { '未注册' }))

Write-Host ''
Write-Host '完成。' -ForegroundColor Green
Write-Host "远程桌面和 SSH 都用 $($admin.Name)，密码 $Password"
Write-Host "例如：ssh $($admin.Name)@这台机器的IP"
Write-Host '重启后会自动进入 Administrator 桌面，不用按回车，也不用再输入密码。'
Write-Host '用 Windows App 远程退出后，会自动把会话接回本机屏幕（无需注销/重启）。'
