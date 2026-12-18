using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// 夜间自动休眠/早晨唤醒：写入 Windows 计划任务（与门店机人工测试同一机制）。
    /// </summary>
    public static class WindowsNightPowerSchedule
    {
        public const string PrefEnabled = "ScoreCardUWB_NightPower_Enabled";
        public const string PrefHibernate = "ScoreCardUWB_NightPower_Hibernate";
        public const string PrefWake = "ScoreCardUWB_NightPower_Wake";
        public const string PrefBootstrapped = "ScoreCardUWB_NightPower_Bootstrapped";
        public const string PrefScriptVersion = "ScoreCardUWB_NightPower_ScriptVersion";

        // 系统任务脚本版本；升高后，已启用的机器下次启动会按已保存的时间自动重写一次系统任务
        // v3：晨间唤醒拉起 UWB 后，当天自动 reboot 一次，冷启动重置显卡（休眠唤醒后 RTX 常 Error 43）
        // v4：同时写入白天永不息屏/闲置睡眠（VIDEOIDLE 等=0）并关屏保；夜间定时休眠不变
        const int ScriptVersion = 4;

        public const string DefaultHibernate = "23:00";
        public const string DefaultWake = "09:00";

        public const string TaskHibernate = "ScoreCardUWB-NightHibernate";
        public const string TaskWake = "ScoreCardUWB-MorningWake";
        public const string TaskGuard = "ScoreCardUWB-NightGuard";
        public const string TaskStart = "ScoreCardUWB-MorningStart";

        public struct Status
        {
            public bool enabled;
            public string hibernateHHmm;
            public string wakeHHmm;
            public string message;
        }

        public static bool IsSupportedPlatform
        {
            get
            {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
                return true;
#elif UNITY_EDITOR_WIN
                return false;
#else
                return false;
#endif
            }
        }

        public static Status Load()
        {
            return new Status
            {
                enabled = PlayerPrefs.GetInt(PrefEnabled, 0) == 1,
                hibernateHHmm = NormalizeOrDefault(PlayerPrefs.GetString(PrefHibernate, DefaultHibernate), DefaultHibernate),
                wakeHHmm = NormalizeOrDefault(PlayerPrefs.GetString(PrefWake, DefaultWake), DefaultWake),
                message = ""
            };
        }

        /// <summary>
        /// 首次启动自动启用默认 23:00 休眠 / 09:00 开机并写入系统任务；只成功执行一次。
        /// Prefs 在主线程写入；系统任务在后台线程注册，避免卡住 Unity。
        /// </summary>
        public static void EnsureDefaultAppliedOnceAsync(Action<bool, string> done)
        {
            if (PlayerPrefs.GetInt(PrefBootstrapped, 0) == 1)
            {
                ReinstallIfScriptOutdatedAsync(done);
                return;
            }

            // 先落盘标记与默认时间，避免上次卡在 PowerShell 被杀后反复阻塞启动
            PlayerPrefs.SetInt(PrefBootstrapped, 1);
            PlayerPrefs.SetInt(PrefScriptVersion, ScriptVersion);
            PlayerPrefs.SetInt(PrefEnabled, 1);
            PlayerPrefs.SetString(PrefHibernate, DefaultHibernate);
            PlayerPrefs.SetString(PrefWake, DefaultWake);
            PlayerPrefs.Save();

            if (!TryParseHHmm(DefaultHibernate, out int hibH, out int hibM, out _) ||
                !TryParseHHmm(DefaultWake, out int wakeH, out int wakeM, out _))
            {
                done?.Invoke(false, "默认时间无效");
                return;
            }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string message;
                bool ok;
                try
                {
                    ok = RunPowerShell(BuildInstallScript(hibH, hibM, wakeH, wakeM), out string installOut, out string installErr);
                    if (ok && installOut.IndexOf("NIGHT_POWER_OK", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        message = "已启用：每天 " + DefaultHibernate + " 休眠，" + DefaultWake + " 开机；唤醒后当天 reboot 一次重置显卡；休眠时段内意外唤醒会自动再休眠";
                        Debug.Log("[WindowsNightPowerSchedule] 首次启动已自动设置夜间电源：" + message);
                    }
                    else
                    {
                        ok = false;
                        message = "写入系统计划任务失败：" + FirstLine(installErr, installOut);
                        Debug.LogWarning("[WindowsNightPowerSchedule] " + message);
                    }
                }
                catch (Exception ex)
                {
                    ok = false;
                    message = ex.Message;
                    Debug.LogWarning("[WindowsNightPowerSchedule] 首次自动设置异常：" + ex);
                }

                done?.Invoke(ok, message);
            });
#else
            done?.Invoke(true, "已保存默认夜间电源配置（非 Windows 正式包，未写系统任务）");
#endif
        }

        // 已启用但系统任务还是旧版脚本：按已保存的时间后台重写一次
        static void ReinstallIfScriptOutdatedAsync(Action<bool, string> done)
        {
            Status s = Load();
            if (!s.enabled || PlayerPrefs.GetInt(PrefScriptVersion, 1) >= ScriptVersion ||
                !TryParseHHmm(s.hibernateHHmm, out int hibH, out int hibM, out _) ||
                !TryParseHHmm(s.wakeHHmm, out int wakeH, out int wakeM, out _))
            {
                done?.Invoke(false, null);
                return;
            }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            // 先在主线程落盘版本标记，失败时在设置面板点一次「保存并应用」即可
            PlayerPrefs.SetInt(PrefScriptVersion, ScriptVersion);
            PlayerPrefs.Save();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool ok = false;
                string message;
                try
                {
                    ok = RunPowerShell(BuildInstallScript(hibH, hibM, wakeH, wakeM), out string installOut, out string installErr)
                         && installOut.IndexOf("NIGHT_POWER_OK", StringComparison.OrdinalIgnoreCase) >= 0;
                    message = ok ? "夜间电源系统任务已升级到新版" : "升级夜间电源系统任务失败：" + FirstLine(installErr, installOut);
                    if (ok)
                        Debug.Log("[WindowsNightPowerSchedule] " + message);
                    else
                        Debug.LogWarning("[WindowsNightPowerSchedule] " + message);
                }
                catch (Exception ex)
                {
                    message = ex.Message;
                    Debug.LogWarning("[WindowsNightPowerSchedule] 升级异常：" + ex);
                }

                done?.Invoke(ok, message);
            });
#else
            done?.Invoke(false, null);
#endif
        }

        static string GetExePath()
        {
            try
            {
                using (Process p = Process.GetCurrentProcess())
                    return p.MainModule != null ? p.MainModule.FileName : "";
            }
            catch
            {
                return "";
            }
        }

        public static bool TryParseHHmm(string text, out int hour, out int minute, out string error)
        {
            hour = 0;
            minute = 0;
            error = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                error = "时间不能为空";
                return false;
            }

            string t = text.Trim();
            if (!TimeSpan.TryParseExact(t, @"h\:mm", CultureInfo.InvariantCulture, out TimeSpan span) &&
                !TimeSpan.TryParseExact(t, @"hh\:mm", CultureInfo.InvariantCulture, out span) &&
                !TimeSpan.TryParse(t, CultureInfo.InvariantCulture, out span))
            {
                error = "时间格式应为 HH:mm，例如 23:00";
                return false;
            }

            if (span.TotalHours >= 24 || span.Hours < 0 || span.Minutes < 0 || span.Seconds != 0)
            {
                error = "时间超出范围，请用 00:00～23:59";
                return false;
            }

            hour = span.Hours;
            minute = span.Minutes;
            return true;
        }

        public static string FormatHHmm(int hour, int minute)
        {
            return hour.ToString("00", CultureInfo.InvariantCulture) + ":" +
                   minute.ToString("00", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 保存并应用到系统。enabled=false 时卸载计划任务。
        /// </summary>
        public static bool Apply(bool enabled, string hibernateHHmm, string wakeHHmm, out string message)
        {
            message = null;
            if (!TryParseHHmm(hibernateHHmm, out int hibH, out int hibM, out string errHib))
            {
                message = errHib;
                return false;
            }

            if (!TryParseHHmm(wakeHHmm, out int wakeH, out int wakeM, out string errWake))
            {
                message = errWake;
                return false;
            }

            string hib = FormatHHmm(hibH, hibM);
            string wake = FormatHHmm(wakeH, wakeM);
            if (hib == wake)
            {
                message = "休眠时间与开机时间不能相同";
                return false;
            }

            PlayerPrefs.SetInt(PrefEnabled, enabled ? 1 : 0);
            PlayerPrefs.SetString(PrefHibernate, hib);
            PlayerPrefs.SetString(PrefWake, wake);
            PlayerPrefs.SetInt(PrefScriptVersion, ScriptVersion);
            PlayerPrefs.Save();

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (!enabled)
            {
                if (!RunPowerShell(BuildUninstallScript(), out string uninstallOut, out string uninstallErr))
                {
                    message = "已保存关闭，但卸载计划任务失败：" + FirstLine(uninstallErr, uninstallOut);
                    return false;
                }

                message = "已关闭夜间自动休眠/开机，并移除系统计划任务";
                return true;
            }

            if (!RunPowerShell(BuildInstallScript(hibH, hibM, wakeH, wakeM), out string installOut, out string installErr))
            {
                message = "保存成功，但写入系统计划任务失败：" + FirstLine(installErr, installOut);
                return false;
            }

            if (installOut.IndexOf("NIGHT_POWER_OK", StringComparison.OrdinalIgnoreCase) < 0)
            {
                message = "写入系统计划任务未确认成功：" + FirstLine(installOut, installErr);
                return false;
            }

            message = "已启用：每天 " + hib + " 休眠，" + wake + " 开机；唤醒后当天 reboot 一次重置显卡；休眠时段内意外唤醒会自动再休眠";
            return true;
#else
            if (enabled)
                message = "已保存配置（当前非 Windows 正式包，未写入系统计划任务；门店包运行时会生效）";
            else
                message = "已保存关闭（当前非 Windows 正式包，未改系统任务）";
            return true;
#endif
        }

        static string NormalizeOrDefault(string value, string fallback)
        {
            if (TryParseHHmm(value, out int h, out int m, out _))
                return FormatHHmm(h, m);
            return fallback;
        }

        static string FirstLine(string primary, string secondary)
        {
            string s = string.IsNullOrWhiteSpace(primary) ? secondary : primary;
            if (string.IsNullOrWhiteSpace(s))
                return "无输出";
            s = s.Replace("\r\n", "\n").Trim();
            int n = s.IndexOf('\n');
            return n > 0 ? s.Substring(0, n).Trim() : s;
        }

        static string BuildInstallScript(int hibH, int hibM, int wakeH, int wakeM)
        {
            string hibTime = FormatHHmm(hibH, hibM);
            string wakeTime = FormatHHmm(wakeH, wakeM);
            const string guardPath = @"C:\ProgramData\ScoreCard\night-power-guard.ps1";
            const string startPath = @"C:\ProgramData\ScoreCard\morning-start-uwb.ps1";
            string exePath = GetExePath().Replace("'", "''");
            // 外层 C# 插值；内层 PowerShell 单引号 here-string，数字已烘焙进守护脚本
            return $@"
$ErrorActionPreference = 'Stop'
powercfg /hibernate on | Out-Null

# 比分牌主机：高性能 + 白天永不因闲置息屏/睡眠（夜间仍靠计划任务 shutdown /h）
powercfg /setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c | Out-Null
foreach ($pair in @(
  @('SUB_VIDEO','VIDEOIDLE'),
  @('SUB_SLEEP','STANDBYIDLE'),
  @('SUB_SLEEP','HIBERNATEIDLE'),
  @('SUB_SLEEP','HYBRIDSLEEP'),
  @('SUB_SLEEP','UNATTENDSLEEP')
)) {{
  powercfg /setacvalueindex SCHEME_CURRENT $pair[0] $pair[1] 0 | Out-Null
  powercfg /setdcvalueindex SCHEME_CURRENT $pair[0] $pair[1] 0 | Out-Null
}}
# 定时唤醒属于无人值守唤醒，Windows 约 2 分钟无操作就会再次睡眠；取消该超时，让休眠时段外保持开机
powercfg -attributes SUB_SLEEP 7bc4a2f9-d8fc-4469-b07b-33eb785aaca0 -ATTRIB_HIDE | Out-Null
powercfg /setacvalueindex SCHEME_CURRENT SUB_SLEEP 7bc4a2f9-d8fc-4469-b07b-33eb785aaca0 0 | Out-Null
powercfg /setdcvalueindex SCHEME_CURRENT SUB_SLEEP 7bc4a2f9-d8fc-4469-b07b-33eb785aaca0 0 | Out-Null
powercfg /setactive SCHEME_CURRENT | Out-Null

# 关闭屏保。不要用 reg delete：值不存在时 reg 把错误写到 stderr，
# ErrorActionPreference=Stop 会因此中断，界面只看到 #< CLIXML。
New-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name ScreenSaveActive -Value '0' -PropertyType String -Force | Out-Null
Remove-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name 'SCRNSAVE.EXE' -ErrorAction SilentlyContinue

$dir = 'C:\ProgramData\ScoreCard'
if (-not (Test-Path -LiteralPath $dir)) {{ New-Item -Path $dir -ItemType Directory -Force | Out-Null }}

$guardPath = '{guardPath}'
@'
$ErrorActionPreference = 'SilentlyContinue'
$now = Get-Date
$hib = Get-Date -Hour {hibH} -Minute {hibM} -Second 0
$wake = Get-Date -Hour {wakeH} -Minute {wakeM} -Second 0
$inWindow = $false
if ({hibH} -gt {wakeH} -or ({hibH} -eq {wakeH} -and {hibM} -gt {wakeM})) {{
  if ($now -ge $hib -or $now -lt $wake) {{ $inWindow = $true }}
}} else {{
  if ($now -ge $hib -and $now -lt $wake) {{ $inWindow = $true }}
}}
$log = 'C:\ProgramData\ScoreCard\night-power-guard.log'
$line = '{{0}} inWindow={{1}} now={{2}}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $inWindow, $now.ToString('HH:mm:ss')
Add-Content -LiteralPath $log -Value $line -ErrorAction SilentlyContinue
if (-not $inWindow) {{ exit 0 }}
Start-Sleep -Seconds 120
& ""$env:SystemRoot\System32\shutdown.exe"" /h
'@ | Set-Content -LiteralPath $guardPath -Encoding UTF8

$startPath = '{startPath}'
@'
$ErrorActionPreference = 'SilentlyContinue'
$exe = '{exePath}'
$log = 'C:\ProgramData\ScoreCard\morning-start-uwb.log'
$stamp = 'C:\ProgramData\ScoreCard\morning-gpu-reset.stamp'
function Write-MorningLog([string]$msg) {{
  Add-Content -LiteralPath $log -Value ((Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + ' ' + $msg) -ErrorAction SilentlyContinue
}}
if (-not $exe -or -not (Test-Path -LiteralPath $exe)) {{
  Write-MorningLog 'exe not found'
  exit 0
}}
Start-Sleep -Seconds 20
$name = [System.IO.Path]::GetFileNameWithoutExtension($exe)
$running = Get-Process -Name $name -ErrorAction SilentlyContinue
if (-not $running) {{
  Start-Process -FilePath $exe -WorkingDirectory (Split-Path -Parent $exe)
  Write-MorningLog ('started ' + $exe)
}} else {{
  Write-MorningLog 'already running'
}}
# 休眠唤醒后 NVIDIA 常 Error 43 退回基本显示驱动；当天只 reboot 一次做冷启动重置，stamp 防循环
$today = Get-Date -Format 'yyyy-MM-dd'
$already = $false
if (Test-Path -LiteralPath $stamp) {{
  $prev = (Get-Content -LiteralPath $stamp -Raw -ErrorAction SilentlyContinue)
  if ($prev -and $prev.Trim() -eq $today) {{ $already = $true }}
}}
if (-not $already) {{
  Set-Content -LiteralPath $stamp -Value $today -Encoding ASCII
  Write-MorningLog 'schedule morning gpu-reset reboot'
  Start-Sleep -Seconds 40
  & ""$env:SystemRoot\System32\shutdown.exe"" /r /t 10 /c ""ScoreCardUWB morning GPU reset after hibernate wake""
  exit 0
}}
Write-MorningLog 'gpu-reset already done today, keep running'
'@ | Set-Content -LiteralPath $startPath -Encoding UTF8

function Remove-ScoreTask([string]$name) {{
  Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue
}}

Remove-ScoreTask '{TaskHibernate}'
Remove-ScoreTask '{TaskWake}'
Remove-ScoreTask '{TaskGuard}'
Remove-ScoreTask '{TaskStart}'

$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
$settingsWake = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -WakeToRun
$settingsNoWake = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable

$hibAction = New-ScheduledTaskAction -Execute ""$env:SystemRoot\System32\shutdown.exe"" -Argument '/h'
$hibTrigger = New-ScheduledTaskTrigger -Daily -At ([datetime]::ParseExact('{hibTime}','HH:mm',[System.Globalization.CultureInfo]::InvariantCulture))
Register-ScheduledTask -TaskName '{TaskHibernate}' -Action $hibAction -Trigger $hibTrigger -Principal $principal -Settings $settingsNoWake -Force | Out-Null

$wakeAction = New-ScheduledTaskAction -Execute 'cmd.exe' -Argument '/c exit 0'
$wakeTrigger = New-ScheduledTaskTrigger -Daily -At ([datetime]::ParseExact('{wakeTime}','HH:mm',[System.Globalization.CultureInfo]::InvariantCulture))
Register-ScheduledTask -TaskName '{TaskWake}' -Action $wakeAction -Trigger $wakeTrigger -Principal $principal -Settings $settingsWake -Force | Out-Null

# 唤醒后确保 UWB 在运行：必须在已登录用户的桌面会话里启动（SYSTEM 起不了有界面的程序）
$startUser = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
$startPrincipal = New-ScheduledTaskPrincipal -UserId $startUser -LogonType Interactive -RunLevel Highest
$startAction = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument ('-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File ""' + $startPath + '""')
$startTrigger = New-ScheduledTaskTrigger -Daily -At ([datetime]::ParseExact('{wakeTime}','HH:mm',[System.Globalization.CultureInfo]::InvariantCulture))
Register-ScheduledTask -TaskName '{TaskStart}' -Action $startAction -Trigger $startTrigger -Principal $startPrincipal -Settings $settingsNoWake -Force | Out-Null

$guardArg = '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File ""' + $guardPath + '""'
$guardAction = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $guardArg
$guardStart = (Get-Date).AddMinutes(1)
$guardTrigger = New-ScheduledTaskTrigger -Once -At $guardStart -RepetitionInterval (New-TimeSpan -Minutes 5) -RepetitionDuration (New-TimeSpan -Days 9999)
Register-ScheduledTask -TaskName '{TaskGuard}' -Action $guardAction -Trigger $guardTrigger -Principal $principal -Settings $settingsNoWake -Force | Out-Null

Write-Output 'NIGHT_POWER_OK'
Write-Output ('HIBERNATE=' + '{hibTime}')
Write-Output ('WAKE=' + '{wakeTime}')
";
        }

        static string BuildUninstallScript()
        {
            return $@"
$ErrorActionPreference = 'SilentlyContinue'
Unregister-ScheduledTask -TaskName '{TaskHibernate}' -Confirm:$false -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName '{TaskWake}' -Confirm:$false -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName '{TaskGuard}' -Confirm:$false -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName '{TaskStart}' -Confirm:$false -ErrorAction SilentlyContinue
Remove-Item -LiteralPath 'C:\ProgramData\ScoreCard\night-power-guard.ps1' -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath 'C:\ProgramData\ScoreCard\morning-start-uwb.ps1' -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath 'C:\ProgramData\ScoreCard\morning-gpu-reset.stamp' -Force -ErrorAction SilentlyContinue
Write-Output 'NIGHT_POWER_REMOVED'
";
        }

        static bool RunPowerShell(string script, out string stdout, out string stderr)
        {
            stdout = "";
            stderr = "";
            try
            {
                string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -ExecutionPolicy Bypass -EncodedCommand " + encoded,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                using (var proc = Process.Start(psi))
                {
                    if (proc == null)
                    {
                        stderr = "无法启动 powershell";
                        return false;
                    }

                    // 并行读 stdout/stderr，避免管道缓冲区塞满导致互相卡死
                    var outTask = proc.StandardOutput.ReadToEndAsync();
                    var errTask = proc.StandardError.ReadToEndAsync();
                    if (!proc.WaitForExit(90000))
                    {
                        try { proc.Kill(); } catch { /* ignore */ }
                        stderr = "powershell 超时";
                        return false;
                    }

                    stdout = outTask.Result ?? "";
                    stderr = errTask.Result ?? "";

                    if (proc.ExitCode != 0)
                    {
                        if (string.IsNullOrWhiteSpace(stderr))
                            stderr = "exit=" + proc.ExitCode + " " + stdout;
                        return false;
                    }

                    return true;
                }
            }
            catch (Exception ex)
            {
                stderr = ex.Message;
                Debug.LogWarning("[WindowsNightPowerSchedule] " + ex);
                return false;
            }
        }
    }
}
