# 把一份新的 ScoreCardUWB 版本目录覆盖到 C:\ScoreCardUWB，并设置开机启动。
# 用法：把版本文件夹拖到 update-scorecard.bat 上，例如：
#   C:\Users\Administrator\Desktop\ScoreCardUWB_v1.0.0_1_20261204_122009
# 已在运行时会先结束进程再覆盖。可重复执行。
# 开机启动只写到 Administrator 的启动文件夹，避免其他账户登录时再开一份。

param(
    [string]$SourcePath
)

$ErrorActionPreference = 'Stop'
$Dest = 'C:\ScoreCardUWB'
$ExeName = 'ScoreCardUWB.exe'

function Write-Step($msg) {
    Write-Host ''
    Write-Host $msg -ForegroundColor Cyan
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    throw '需要管理员权限。请把版本文件夹拖到 update-scorecard.bat 上。'
}

$SourcePath = $SourcePath.Trim().Trim('"')
if (-not $SourcePath) {
    throw '没有收到版本文件夹。请把文件夹拖到 update-scorecard.bat 上，或在命令行传入路径。'
}
if (-not (Test-Path -LiteralPath $SourcePath)) {
    throw "找不到文件夹：$SourcePath"
}
$SourcePath = (Resolve-Path -LiteralPath $SourcePath).Path
if ($SourcePath.TrimEnd('\') -eq $Dest) {
    throw '源文件夹不能就是 C:\ScoreCardUWB'
}
$srcExe = Join-Path $SourcePath $ExeName
if (-not (Test-Path -LiteralPath $srcExe)) {
    throw "这个文件夹里没有 $ExeName ：$SourcePath"
}

Write-Step '1/4 结束正在运行的程序'
$running = @(Get-Process ScoreCardUWB -ErrorAction SilentlyContinue)
if ($running.Count -eq 0) {
    Write-Host '当前没有运行'
} else {
    $running | Stop-Process -Force
    for ($i = 0; $i -lt 15; $i++) {
        if (-not (Get-Process ScoreCardUWB -ErrorAction SilentlyContinue)) { break }
        Start-Sleep -Seconds 1
    }
    if (Get-Process ScoreCardUWB -ErrorAction SilentlyContinue) {
        throw 'ScoreCardUWB 仍在运行，无法覆盖文件'
    }
    Write-Host '已结束'
}
Start-Sleep -Seconds 1

Write-Step '2/4 覆盖到 C:\ScoreCardUWB'
if (-not (Test-Path -LiteralPath $Dest)) {
    New-Item -ItemType Directory -Path $Dest | Out-Null
}
& robocopy $SourcePath $Dest /MIR /NFL /NDL /NJH /NJS /NP /R:2 /W:1 | Out-Null
$copyCode = $LASTEXITCODE
if ($copyCode -ge 8) {
    throw "覆盖失败，robocopy 退出码 $copyCode"
}
$srcHash = (Get-FileHash -LiteralPath $srcExe -Algorithm SHA256).Hash
$dstExe = Join-Path $Dest $ExeName
$dstHash = (Get-FileHash -LiteralPath $dstExe -Algorithm SHA256).Hash
if ($srcHash -ne $dstHash) {
    throw '覆盖后 ScoreCardUWB.exe 和源文件不一致'
}
$srcCount = (Get-ChildItem -LiteralPath $SourcePath -Recurse -File).Count
$dstCount = (Get-ChildItem -LiteralPath $Dest -Recurse -File).Count
Write-Host "已覆盖。源文件 $srcCount 个，C:\ScoreCardUWB 现在 $dstCount 个"

Write-Step '3/4 设置开机启动'
$admin = Get-LocalUser | Where-Object { $_.SID.Value.EndsWith('-500') } | Select-Object -First 1
if (-not $admin) { throw '找不到内置本地 Administrator（SID 以 -500 结尾的账户）' }
$profile = Get-CimInstance Win32_UserProfile | Where-Object { $_.SID -eq $admin.SID.Value -and -not $_.Special } | Select-Object -First 1
$profilePath = $null
if ($profile) { $profilePath = $profile.LocalPath }
if (-not $profilePath -and (Test-Path 'C:\Users\Administrator')) { $profilePath = 'C:\Users\Administrator' }
if (-not $profilePath) { throw "找不到 $($admin.Name) 的用户目录。请先用这个账户登录一次桌面。" }

$startup = Join-Path $profilePath 'AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup'
New-Item -ItemType Directory -Force -Path $startup | Out-Null
$lnkPath = Join-Path $startup 'ScoreCardUWB.lnk'
$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut($lnkPath)
$lnk.TargetPath = $dstExe
$lnk.WorkingDirectory = $Dest
$lnk.Save()

$publicLnk = 'C:\ProgramData\Microsoft\Windows\Start Menu\Programs\StartUp\ScoreCardUWB.lnk'
if (Test-Path -LiteralPath $publicLnk) {
    Remove-Item -LiteralPath $publicLnk -Force
    Write-Host '已去掉所有用户启动文件夹里的快捷方式，避免登录其他账户时再开一份'
}

$check = $shell.CreateShortcut($lnkPath)
if ($check.TargetPath -ne $dstExe -or $check.WorkingDirectory -ne $Dest) {
    throw "开机启动快捷方式不正确：$($check.TargetPath)"
}
Write-Host "开机启动：$lnkPath"
Write-Host "目标 $($check.TargetPath)"
Write-Host "起始位置 $($check.WorkingDirectory)"

Write-Step '4/4 启动新版本'
Start-Process -FilePath $dstExe -WorkingDirectory $Dest
Start-Sleep -Seconds 2
$started = Get-Process ScoreCardUWB -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $started) { throw '程序没有启动起来' }
Write-Host "已启动，进程 $($started.Id)"

Write-Host ''
Write-Host '完成。' -ForegroundColor Green
Write-Host '桌面上的版本文件夹还在，没有删除。'
Write-Host '设备注册数据在 AppData 里，这次覆盖不会清掉。'
