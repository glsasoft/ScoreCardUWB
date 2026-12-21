using System;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// Windows 正式包从 C:\ScoreCardUWB 启动时，把当前用户启动文件夹里的快捷方式补上。
    /// 第一次手动安装后不会跑 update-scorecard.ps1，靠这里在首次启动时写入。
    /// </summary>
    public static class WindowsStartupShortcut
    {
        const string InstallDir = @"C:\ScoreCardUWB";
        const string ShortcutName = "ScoreCardUWB.lnk";
        const string PublicShortcut = @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\StartUp\ScoreCardUWB.lnk";

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void EnsureOnStart()
        {
            try
            {
                Ensure();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[WindowsStartupShortcut] " + ex.Message);
            }
        }
#endif

        static void Ensure()
        {
            string exe = GetExePath();
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                return;

            string dir = Path.GetFullPath(Path.GetDirectoryName(exe) ?? "").TrimEnd('\\', '/');
            if (!string.Equals(dir, InstallDir, StringComparison.OrdinalIgnoreCase))
                return;

            string startup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            if (string.IsNullOrEmpty(startup))
                return;

            Directory.CreateDirectory(startup);
            string lnkPath = Path.Combine(startup, ShortcutName);
            WriteShortcut(lnkPath, exe, InstallDir);
            Debug.Log("[WindowsStartupShortcut] 已写入启动项 " + lnkPath);

            try
            {
                if (File.Exists(PublicShortcut))
                    File.Delete(PublicShortcut);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[WindowsStartupShortcut] 未能删除所有用户启动项：" + ex.Message);
            }
        }

        static void WriteShortcut(string lnkPath, string exe, string workDir)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
                throw new InvalidOperationException("无法创建 WScript.Shell");

            object shell = Activator.CreateInstance(shellType);
            object shortcut = shellType.InvokeMember(
                "CreateShortcut",
                System.Reflection.BindingFlags.InvokeMethod,
                null,
                shell,
                new object[] { lnkPath });
            Type shortcutType = shortcut.GetType();
            shortcutType.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { exe });
            shortcutType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { workDir });
            shortcutType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);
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
    }
}
