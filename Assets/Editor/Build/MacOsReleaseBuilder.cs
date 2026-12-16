using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// 命令行 / 菜单：打 macOS Release .app（ScoreCardUWB）。
/// 流程：切 StandaloneOSX → CreatBundle 离线全包（强制变体收集）→ Release。
/// 需要 Unity Hub 安装 Mac Build Support。
/// 脚本后端固定 Mono：当前编辑器的 Mac Support 只带 _mono Player 变体，
/// 选 IL2CPP 会报「scripting backend (IL2CPP) is not installed」；
/// 且 IL2CPP 下 AB 编译会误引用 Editor CoreModule，触发 collections CS7036。
/// 默认仅 ARM64：新版 Xcode 对 Universal（x64ARM64）fat dylib 做 strip 常报
/// 「unsupported object file format」。本机 M 系列只需要 ARM64。
/// 输出：Builds/MacOS/&lt;product&gt;_v&lt;ver&gt;_&lt;build&gt;_&lt;time&gt;/&lt;product&gt;.app
/// </summary>
public static class MacOsReleaseBuilder
{
    const string DefaultOutputDir = "Builds/MacOS";
    const string DefaultVersionName = "1.0.0";
    const string BuildNumberPrefKey = "ScoreCardUWB.MacOsRelease.BuildNumber";

    [MenuItem("Tools/Build/macOS Release (.app)")]
    public static void BuildFromMenu()
    {
        if (!MacOsReleaseVersionWindow.Prompt(out string versionName, out int buildNumber))
            return;

        ApplyVersion(versionName, buildNumber);
        AutoOfflineReleasePipeline.StartMacOs(openExplorerOnSuccess: true);
    }

    /// <summary>
    /// 供命令行：Unity -batchmode -executeMethod MacOsReleaseBuilder.Build。
    /// 无界面，版本名沿用上次，Build 号自动 +1。
    /// </summary>
    public static void Build()
    {
        string versionName = PlayerSettings.bundleVersion;
        if (string.IsNullOrWhiteSpace(versionName))
            versionName = DefaultVersionName;

        int buildNumber = GetLastBuildNumber() + 1;
        if (buildNumber < 1)
            buildNumber = 1;

        ApplyVersion(versionName.Trim(), buildNumber);
        AutoOfflineReleasePipeline.StartMacOs(openExplorerOnSuccess: false);
    }

    static void ApplyVersion(string versionName, int buildNumber)
    {
        PlayerSettings.bundleVersion = versionName;
        EditorPrefs.SetInt(BuildNumberPrefKey, buildNumber);
    }

    static int GetLastBuildNumber()
    {
        return EditorPrefs.GetInt(BuildNumberPrefKey, 0);
    }

    /// <summary>离线 AB / Player 统一 Mono + ARM64。</summary>
    public static void ApplyMacOsOfflineBuildSettings()
    {
        ApplyMacOsBuildSettings();
    }

    const string MacBundleId = "com.glsa.scorecarduwb";

    /// <summary>切 StandaloneOSX：Mono + ARM64；失败时仅打日志，不阻断。</summary>
    public static void ApplyMacOsBuildSettings()
    {
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Standalone, MacBundleId);
        UwbPlayerShaderInclude.Ensure();
        string archName = TrySetMacArchitectureArm64();
        Debug.Log(
            $"[MacOsReleaseBuilder] StandaloneOSX backend=Mono architecture={archName} bundleId={MacBundleId}");
    }

    /// <summary>
    /// 强制仅 ARM64。注意：属性类型是 UnityEditor.Build.OSArchitecture（不是已过时的 MacOSArchitecture）。
    /// 之前设错类型时会静默保持 x64ARM64，触发新 Xcode 对 fat dylib 的 strip 失败。
    /// </summary>
    static string TrySetMacArchitectureArm64()
    {
        try
        {
            Type settingsType = Type.GetType(
                "UnityEditor.OSXStandalone.UserBuildSettings,UnityEditor.OSXStandalone.Extensions");
            // 正确类型在 CoreModule：x64=0, ARM64=1, x64ARM64=2
            Type osArchType = Type.GetType("UnityEditor.Build.OSArchitecture,UnityEditor.CoreModule");
            if (settingsType == null || osArchType == null)
            {
                Debug.LogWarning("[MacOsReleaseBuilder] 未找到 OSArchitecture API，使用当前架构设置");
                return "unknown";
            }

            object arm64 = Enum.Parse(osArchType, "ARM64");
            var prop = settingsType.GetProperty("architecture");
            if (prop == null)
            {
                Debug.LogWarning("[MacOsReleaseBuilder] UserBuildSettings.architecture 不存在");
                return "unknown";
            }

            prop.SetValue(null, arm64);
            object now = prop.GetValue(null);
            return now != null ? now.ToString() : "ARM64";
        }
        catch (Exception e)
        {
            Debug.LogWarning("[MacOsReleaseBuilder] 设置 ARM64 架构失败: " + e.Message);
            return "failed";
        }
    }

    /// <summary>离线全包成功后由 <see cref="AutoOfflineReleasePipeline"/> 调用。</summary>
    public static void BuildPlayerAfterOffline(bool openExplorerOnSuccess)
    {
        try
        {
            ApplyMacOsBuildSettings();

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

            string appPath = Path.Combine(outDir, PlayerSettings.productName + ".app");

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = appPath,
                target = BuildTarget.StandaloneOSX,
                targetGroup = BuildTargetGroup.Standalone,
                subtarget = (int)StandaloneBuildSubtarget.Player,
                options = BuildOptions.CompressWithLz4HC,
            };

            Debug.Log(
                $"[MacOsReleaseBuilder] 开始打 macOS Release\n" +
                $"  product={PlayerSettings.productName}\n" +
                $"  version={PlayerSettings.bundleVersion} (build {GetLastBuildNumber()})\n" +
                $"  backend=Mono\n" +
                $"  target=StandaloneOSX architecture=ARM64\n" +
                $"  scenes={string.Join(", ", scenes)}\n" +
                $"  output={appPath}");

            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;

            if (summary.result != BuildResult.Succeeded)
            {
                Fail(
                    $"打包失败：{summary.result}，errors={summary.totalErrors}。\n" +
                    "若报 IL2CPP is not installed：本机 Mac Support 仅含 Mono Player，请保持 Mono。\n" +
                    "若仍是 strip unsupported object file format：确认日志里没有 Link_Mac_x64，\n" +
                    "并删除 Library/Bee 后重打。见 Editor.log。");
                return;
            }

            Debug.Log($"[MacOsReleaseBuilder] 成功：{appPath}  size={summary.totalSize} bytes");
            Debug.Log(
                "[MacOsReleaseBuilder] 首次运行若被拦截：系统设置 → 隐私与安全性 → 仍要打开；" +
                "或 xattr -cr 清除隔离属性后再开。");

            if (openExplorerOnSuccess && Directory.Exists(outDir))
                EditorUtility.RevealInFinder(appPath);

            if (Application.isBatchMode)
                EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Fail(e.Message);
        }
    }

    static void Fail(string message)
    {
        Debug.LogError("[MacOsReleaseBuilder] " + message);
        if (Application.isBatchMode)
            EditorApplication.Exit(1);
        else
            throw new InvalidOperationException(message);
    }
}

/// <summary>菜单打包前确认版本名和 Build 号。</summary>
class MacOsReleaseVersionWindow : EditorWindow
{
    const string DefaultVersionName = "1.0.0";
    const string BuildNumberPrefKey = "ScoreCardUWB.MacOsRelease.BuildNumber";

    string m_VersionName;
    int m_BuildNumber;
    bool m_Confirmed;

    public static bool Prompt(out string versionName, out int buildNumber)
    {
        var window = CreateInstance<MacOsReleaseVersionWindow>();
        string current = PlayerSettings.bundleVersion;
        window.m_VersionName = string.IsNullOrWhiteSpace(current) ? DefaultVersionName : current.Trim();
        int next = EditorPrefs.GetInt(BuildNumberPrefKey, 0) + 1;
        window.m_BuildNumber = next < 1 ? 1 : next;
        window.titleContent = new GUIContent("设置 macOS 版本");
        window.minSize = new Vector2(520f, 240f);
        window.ShowModalUtility();

        versionName = window.m_VersionName;
        buildNumber = window.m_BuildNumber;
        bool confirmed = window.m_Confirmed;
        DestroyImmediate(window);
        return confirmed;
    }

    void OnGUI()
    {
        EditorGUILayout.Space(8f);
        EditorGUILayout.HelpBox(
            "将自动：切到 macOS → CreatBundle 离线全包（收集全部 Shader 变体）→ 打 Release .app。\n" +
            "前提：Unity Hub 安装 Mac Build Support。\n" +
            "后端：Mono；架构：仅 ARM64（Apple Silicon）。\n" +
            "输出：Builds/MacOS/…/ScoreCardUWB.app",
            MessageType.Info);
        EditorGUILayout.Space(6f);
        m_VersionName = EditorGUILayout.TextField("版本号", m_VersionName);
        m_BuildNumber = EditorGUILayout.IntField("Build 号", m_BuildNumber);
        EditorGUILayout.Space(4f);
        EditorGUILayout.LabelField(
            "输出目录",
            $"Builds/MacOS/{PlayerSettings.productName}_v{m_VersionName}_{m_BuildNumber}_时间/");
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
