using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// 命令行 / 菜单：打 Linux x86_64 Release 文件夹包（ScoreCardUWB），用于部署到 x86_64 Ubuntu。
/// 流程：切 StandaloneLinux64 + Architecture=x64 → CreatBundle 离线全包（强制变体收集）→ Release。
/// 需要 Unity Hub 安装 Linux Build Support（IL2CPP）。脚本后端固定 IL2CPP。
/// 输出：Builds/LinuxX64/&lt;product&gt;_v&lt;ver&gt;_&lt;build&gt;_&lt;time&gt;/&lt;product&gt; + _Data。
/// </summary>
public static class LinuxX64ReleaseBuilder
{
    const string DefaultOutputDir = "Builds/LinuxX64";
    const string DefaultVersionName = "1.0.0";
    const string BuildNumberPrefKey = "ScoreCardUWB.LinuxX64Release.BuildNumber";
    const string LegacyBuildNumberPrefKey = "ScoreCardUWB.LinuxArm64Release.BuildNumber";
    const string ArchitectureSetting = "Architecture";
    const string ArchitectureX64 = "x64";

    [MenuItem("Tools/Build/Linux x86_64 Release (Ubuntu)")]
    public static void BuildFromMenu()
    {
        if (!LinuxX64ReleaseVersionWindow.Prompt(out string versionName, out int buildNumber))
        {
            return;
        }

        ApplyVersion(versionName, buildNumber);
        AutoOfflineReleasePipeline.StartLinuxX64(openExplorerOnSuccess: true);
    }

    /// <summary>
    /// 供命令行：Unity -batchmode -executeMethod LinuxX64ReleaseBuilder.Build。
    /// 无界面，版本名沿用上次，Build 号自动 +1。
    /// </summary>
    public static void Build()
    {
        string versionName = PlayerSettings.bundleVersion;
        if (string.IsNullOrWhiteSpace(versionName))
        {
            versionName = DefaultVersionName;
        }

        int buildNumber = GetLastBuildNumber() + 1;
        if (buildNumber < 1)
        {
            buildNumber = 1;
        }

        ApplyVersion(versionName.Trim(), buildNumber);
        AutoOfflineReleasePipeline.StartLinuxX64(openExplorerOnSuccess: false);
    }

    static void ApplyVersion(string versionName, int buildNumber)
    {
        PlayerSettings.bundleVersion = versionName;
        EditorPrefs.SetInt(BuildNumberPrefKey, buildNumber);
    }

    static int GetLastBuildNumber()
    {
        if (EditorPrefs.HasKey(BuildNumberPrefKey))
        {
            return EditorPrefs.GetInt(BuildNumberPrefKey, 0);
        }

        return EditorPrefs.GetInt(LegacyBuildNumberPrefKey, 0);
    }

    public static string GetLinuxPlatformName()
    {
        return BuildPipeline.GetBuildTargetName(BuildTarget.StandaloneLinux64);
    }

    /// <summary>切到 Linux64 并把 Architecture 设为 x64；返回原先 architecture 以便还原。</summary>
    public static string ApplyLinuxX64Architecture()
    {
        string platformName = GetLinuxPlatformName();
        string previous = EditorUserBuildSettings.GetPlatformSettings(platformName, ArchitectureSetting);
        EditorUserBuildSettings.SetPlatformSettings(platformName, ArchitectureSetting, ArchitectureX64);
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.IL2CPP);
        Debug.Log(
            $"[LinuxX64ReleaseBuilder] StandaloneLinux64 Architecture: '{previous}' → '{ArchitectureX64}', backend=IL2CPP");
        return previous;
    }

    public static void RestoreArchitecture(string previous)
    {
        string platformName = GetLinuxPlatformName();
        if (string.IsNullOrEmpty(previous))
        {
            EditorUserBuildSettings.SetPlatformSettings(platformName, ArchitectureSetting, ArchitectureX64);
        }
        else
        {
            EditorUserBuildSettings.SetPlatformSettings(platformName, ArchitectureSetting, previous);
        }
    }

    /// <summary>离线全包成功后由 <see cref="AutoOfflineReleasePipeline"/> 调用。</summary>
    public static void BuildPlayerAfterOffline(bool openExplorerOnSuccess)
    {
        string previousArch = null;
        try
        {
            previousArch = ApplyLinuxX64Architecture();

            string[] scenes = EditorBuildSettings.scenes
                .Where(s => s.enabled && !string.IsNullOrEmpty(s.path))
                .Select(s => s.path)
                .ToArray();
            if (scenes.Length == 0)
            {
                Fail("EditorBuildSettings 中没有启用的场景。");
                return;
            }

            EditorUserBuildSettings.standaloneBuildSubtarget = StandaloneBuildSubtarget.Player;
            EditorUserBuildSettings.development = false;
            EditorUserBuildSettings.allowDebugging = false;
            EditorUserBuildSettings.connectProfiler = false;

            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            string folderName =
                $"{PlayerSettings.productName}_v{PlayerSettings.bundleVersion}_{GetLastBuildNumber()}_{DateTime.Now:yyyyMMdd_HHmmss}";
            string outDir = Path.Combine(projectRoot, DefaultOutputDir, folderName);
            Directory.CreateDirectory(outDir);

            string exePath = Path.Combine(outDir, PlayerSettings.productName);

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = exePath,
                target = BuildTarget.StandaloneLinux64,
                targetGroup = BuildTargetGroup.Standalone,
                subtarget = (int)StandaloneBuildSubtarget.Player,
                options = BuildOptions.CompressWithLz4HC,
            };

            string archNow = EditorUserBuildSettings.GetPlatformSettings(
                GetLinuxPlatformName(), ArchitectureSetting);

            Debug.Log(
                $"[LinuxX64ReleaseBuilder] 开始打 Linux x86_64 Release\n" +
                $"  product={PlayerSettings.productName}\n" +
                $"  version={PlayerSettings.bundleVersion} (build {GetLastBuildNumber()})\n" +
                $"  backend=IL2CPP\n" +
                $"  target=StandaloneLinux64 architecture={archNow}\n" +
                $"  scenes={string.Join(", ", scenes)}\n" +
                $"  output={outDir}");

            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;

            if (summary.result != BuildResult.Succeeded)
            {
                Fail(
                    $"打包失败：{summary.result}，errors={summary.totalErrors}。\n" +
                    "请确认 Unity Hub 已安装 Linux Build Support (IL2CPP)。见 Editor.log。");
                return;
            }

            Debug.Log($"[LinuxX64ReleaseBuilder] 成功：{outDir}  size={summary.totalSize} bytes");
            Debug.Log(
                "[LinuxX64ReleaseBuilder] 部署到 x86_64 Ubuntu：拷贝整个输出目录，chmod +x 可执行文件后运行。" +
                "可用 file 命令确认：应显示 x86-64。若缺系统库，按运行时报错补齐。");

            if (openExplorerOnSuccess && Directory.Exists(outDir))
            {
                EditorUtility.RevealInFinder(exePath);
            }

            if (Application.isBatchMode)
            {
                EditorApplication.Exit(0);
            }
        }
        finally
        {
            if (previousArch != null)
            {
                RestoreArchitecture(previousArch);
            }
        }
    }

    static void Fail(string message)
    {
        Debug.LogError("[LinuxX64ReleaseBuilder] " + message);
        if (Application.isBatchMode)
        {
            EditorApplication.Exit(1);
        }
        else
        {
            throw new InvalidOperationException(message);
        }
    }
}

/// <summary>
/// 兼容旧命令行：-executeMethod LinuxArm64ReleaseBuilder.Build。
/// 实际已改为 Linux x86_64 打包。
/// </summary>
[Obsolete("请改用 LinuxX64ReleaseBuilder（产出为 Linux x86_64）")]
public static class LinuxArm64ReleaseBuilder
{
    public static void Build()
    {
        LinuxX64ReleaseBuilder.Build();
    }

    public static void BuildFromMenu()
    {
        LinuxX64ReleaseBuilder.BuildFromMenu();
    }

    public static string ApplyLinuxArm64Architecture()
    {
        return LinuxX64ReleaseBuilder.ApplyLinuxX64Architecture();
    }

    public static void BuildPlayerAfterOffline(bool openExplorerOnSuccess)
    {
        LinuxX64ReleaseBuilder.BuildPlayerAfterOffline(openExplorerOnSuccess);
    }
}

/// <summary>菜单打包前确认版本名和 Build 号。</summary>
class LinuxX64ReleaseVersionWindow : EditorWindow
{
    const string DefaultVersionName = "1.0.0";
    const string BuildNumberPrefKey = "ScoreCardUWB.LinuxX64Release.BuildNumber";
    const string LegacyBuildNumberPrefKey = "ScoreCardUWB.LinuxArm64Release.BuildNumber";

    string m_VersionName;
    int m_BuildNumber;
    bool m_Confirmed;

    public static bool Prompt(out string versionName, out int buildNumber)
    {
        var window = CreateInstance<LinuxX64ReleaseVersionWindow>();
        string current = PlayerSettings.bundleVersion;
        window.m_VersionName = string.IsNullOrWhiteSpace(current) ? DefaultVersionName : current.Trim();
        int next = GetLastBuildNumber() + 1;
        window.m_BuildNumber = next < 1 ? 1 : next;
        window.titleContent = new GUIContent("设置 Linux x86_64 版本");
        window.minSize = new Vector2(520f, 240f);
        window.ShowModalUtility();

        versionName = window.m_VersionName;
        buildNumber = window.m_BuildNumber;
        bool confirmed = window.m_Confirmed;
        DestroyImmediate(window);
        return confirmed;
    }

    static int GetLastBuildNumber()
    {
        if (EditorPrefs.HasKey(BuildNumberPrefKey))
        {
            return EditorPrefs.GetInt(BuildNumberPrefKey, 0);
        }

        return EditorPrefs.GetInt(LegacyBuildNumberPrefKey, 0);
    }

    void OnGUI()
    {
        EditorGUILayout.Space(8f);
        EditorGUILayout.HelpBox(
            "将自动：切到 Linux64(x86_64) → CreatBundle 离线全包（收集全部 Shader 变体）→ 打 Release。\n" +
            "前提：Unity Hub 安装 Linux Build Support（IL2CPP）。\n" +
            "目标：x86_64 Ubuntu。输出无 .exe，需在目标机 chmod +x。\n" +
            "若切换平台失败，请先安装 Linux 模块后重开工程。",
            MessageType.Info);
        EditorGUILayout.Space(6f);
        m_VersionName = EditorGUILayout.TextField("版本号", m_VersionName);
        m_BuildNumber = EditorGUILayout.IntField("Build 号", m_BuildNumber);
        EditorGUILayout.Space(4f);
        EditorGUILayout.LabelField(
            "输出目录",
            $"Builds/LinuxX64/{PlayerSettings.productName}_v{m_VersionName}_{m_BuildNumber}_时间/");
        EditorGUILayout.Space(10f);

        EditorGUILayout.BeginHorizontal();
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("取消", GUILayout.Width(90f)))
        {
            m_Confirmed = false;
            Close();
        }

        if (GUILayout.Button("开始打包", GUILayout.Width(90f)))
        {
            if (string.IsNullOrWhiteSpace(m_VersionName))
            {
                EditorUtility.DisplayDialog("版本号", "版本号不能为空。", "确定");
                return;
            }

            if (m_BuildNumber < 1)
            {
                EditorUtility.DisplayDialog("Build 号", "Build 号必须大于 0。", "确定");
                return;
            }

            m_VersionName = m_VersionName.Trim();
            m_Confirmed = true;
            Close();
        }

        EditorGUILayout.EndHorizontal();
    }
}
