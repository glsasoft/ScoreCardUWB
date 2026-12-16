using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Player 不会像 Editor 那样按需编译 Hidden Shader / UI 变体。
/// SoftMask 变体少，放进 Always Included。
/// NBShader / ShaderGraph 变体空间过大，只预加载 HUD 实际用到的变体，避免打包时枚举全部组合。
/// </summary>
public sealed class UwbPlayerShaderInclude : IPreprocessBuildWithReport
{
    const string HudVariantPath = "Assets/Graphics/ShaderVariantsCollect/UwbHudShaderVariants.shadervariants";
    const string SoftMaskVariantPath = "Assets/ProjectSettings/UISoftMaskProjectSettings.asset";

    static readonly string[] AlwaysIncludedShaderNames =
    {
        "Hidden/UI/SoftMask",
        "Hidden/UI/TerminalMaskingShape",
        "Hidden/UI/Default (SoftMaskable)",
    };

    static readonly string[] AlwaysIncludedShaderAssetPaths =
    {
        "Packages/com.coffee.softmask-for-ugui/Shaders/Hidden-UI-SoftMask.shader",
        "Packages/com.coffee.softmask-for-ugui/Shaders/Hidden-UI-TerminalMaskingShape.shader",
        "Packages/com.coffee.softmask-for-ugui/Shaders/Hidden-UI-Default-SoftMaskable.shader",
    };

    static readonly string[] VariantOnlyShaderNames =
    {
        "Effects/NBShader(Legacy)",
        "VFX/PandaShaderSampleURPV1.0",
        "URP/Test/HP",
    };

    static readonly string[] VariantOnlyShaderAssetPaths =
    {
        "Packages/com.xuanxuan.nb.fx/NBShaders/Shader/ParticleBase.shader",
        "Assets/Effect/shader/PandaShader/PandaShaderSampleURPV1.0.shader",
        "Assets/Effect/shader/Test/HP.shader",
        "Assets/Effect/shader/ShaderGraph/通用测试.shadergraph",
        "Assets/Effect/shader/ShaderGraph/溶解.shadergraph",
    };

    public int callbackOrder => 0;

    public void OnPreprocessBuild(BuildReport report)
    {
        Ensure();
    }

    [MenuItem("Tools/Build/Include UWB HUD Shaders")]
    public static void EnsureFromMenu()
    {
        Ensure();
        Debug.Log("[UwbPlayerShaderInclude] SoftMask 已写入 Always Included，HUD 特效变体已写入 Preloaded Shaders");
    }

    public static void Ensure()
    {
        ShaderVariantCollection hudVariants = EnsureHudVariants();
        var alwaysIncluded = CollectShaders(AlwaysIncludedShaderNames, AlwaysIncludedShaderAssetPaths);
        var variantOnly = CollectShaders(VariantOnlyShaderNames, VariantOnlyShaderAssetPaths);

        var graphics = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset");
        if (graphics == null || graphics.Length == 0)
        {
            Debug.LogWarning("[UwbPlayerShaderInclude] 找不到 GraphicsSettings");
            return;
        }

        var so = new SerializedObject(graphics[0]);
        SerializedProperty alwaysIncludedList = so.FindProperty("m_AlwaysIncludedShaders");
        RemoveAlwaysIncluded(alwaysIncludedList, variantOnly);
        AddAlwaysIncluded(alwaysIncludedList, alwaysIncluded);
        AddPreloaded(
            so.FindProperty("m_PreloadedShaders"),
            hudVariants,
            LoadSoftMaskVariants());
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(graphics[0]);
        AssetDatabase.SaveAssets();
    }

    static List<Shader> CollectShaders(string[] shaderNames, string[] shaderAssetPaths)
    {
        var shaders = new List<Shader>();
        for (int i = 0; i < shaderNames.Length; i++)
            AddShader(shaders, Shader.Find(shaderNames[i]));
        for (int i = 0; i < shaderAssetPaths.Length; i++)
            AddShader(shaders, AssetDatabase.LoadAssetAtPath<Shader>(shaderAssetPaths[i]));
        return shaders;
    }

    static void AddShader(List<Shader> shaders, Shader shader)
    {
        if (shader != null && !shaders.Contains(shader))
            shaders.Add(shader);
    }

    static ShaderVariantCollection EnsureHudVariants()
    {
        var svc = AssetDatabase.LoadAssetAtPath<ShaderVariantCollection>(HudVariantPath);
        if (svc == null)
        {
            svc = new ShaderVariantCollection();
            AssetDatabase.CreateAsset(svc, HudVariantPath);
        }

        AddHudVariants(svc, Shader.Find("Effects/NBShader(Legacy)"));
        AddHudVariants(svc, Shader.Find("VFX/PandaShaderSampleURPV1.0"));
        AddHudVariants(svc, Shader.Find("URP/Test/HP"));
        AddHudVariants(svc, AssetDatabase.LoadAssetAtPath<Shader>("Assets/Effect/shader/ShaderGraph/通用测试.shadergraph"));
        AddHudVariants(svc, AssetDatabase.LoadAssetAtPath<Shader>("Assets/Effect/shader/ShaderGraph/溶解.shadergraph"));
        AddVariant(svc, Shader.Find("Hidden/UI/SoftMask"), PassType.Normal, null);
        AddVariant(svc, Shader.Find("Hidden/UI/TerminalMaskingShape"), PassType.Normal, null);
        AddVariant(svc, Shader.Find("Hidden/UI/Default (SoftMaskable)"), PassType.Normal, "SOFTMASKABLE");
        AddVariant(svc, Shader.Find("Hidden/UI/Default (SoftMaskable)"), PassType.Normal, "SOFTMASKABLE UNITY_UI_CLIP_RECT");
        EditorUtility.SetDirty(svc);
        return svc;
    }

    static ShaderVariantCollection LoadSoftMaskVariants()
    {
        Object[] assets = AssetDatabase.LoadAllAssetsAtPath(SoftMaskVariantPath);
        if (assets == null)
            return null;
        for (int i = 0; i < assets.Length; i++)
        {
            if (assets[i] is ShaderVariantCollection svc)
                return svc;
        }

        return null;
    }

    static void AddHudVariants(ShaderVariantCollection svc, Shader shader)
    {
        AddVariant(svc, shader, PassType.ScriptableRenderPipeline, null);
        AddVariant(svc, shader, PassType.ScriptableRenderPipeline, "UNITY_UI_CLIP_RECT");
        AddVariant(svc, shader, PassType.Normal, null);
        AddVariant(svc, shader, PassType.Normal, "UNITY_UI_CLIP_RECT");
    }

    static void AddVariant(ShaderVariantCollection svc, Shader shader, PassType passType, string keywords)
    {
        if (svc == null || shader == null)
            return;

        try
        {
            var variant = string.IsNullOrEmpty(keywords)
                ? new ShaderVariantCollection.ShaderVariant(shader, passType)
                : new ShaderVariantCollection.ShaderVariant(shader, passType, keywords.Split(' '));
            svc.Add(variant);
        }
        catch (System.ArgumentException)
        {
            // 关键字组合当前 Shader 不接受时跳过，避免阻断打包。
        }
    }

    static void AddAlwaysIncluded(SerializedProperty list, List<Shader> shaders)
    {
        if (list == null)
            return;

        for (int i = 0; i < shaders.Count; i++)
        {
            Shader shader = shaders[i];
            if (ContainsObject(list, shader))
                continue;
            int index = list.arraySize;
            list.InsertArrayElementAtIndex(index);
            list.GetArrayElementAtIndex(index).objectReferenceValue = shader;
        }
    }

    static void RemoveAlwaysIncluded(SerializedProperty list, List<Shader> shaders)
    {
        if (list == null || shaders == null)
            return;

        for (int i = list.arraySize - 1; i >= 0; i--)
        {
            Object value = list.GetArrayElementAtIndex(i).objectReferenceValue;
            if (value == null || !shaders.Contains(value as Shader))
                continue;

            list.DeleteArrayElementAtIndex(i);
            if (i < list.arraySize && list.GetArrayElementAtIndex(i).objectReferenceValue == null)
                list.DeleteArrayElementAtIndex(i);
        }
    }

    static void AddPreloaded(SerializedProperty list, params ShaderVariantCollection[] collections)
    {
        if (list == null)
            return;

        for (int i = 0; i < collections.Length; i++)
        {
            ShaderVariantCollection svc = collections[i];
            if (svc == null || ContainsObject(list, svc))
                continue;
            int index = list.arraySize;
            list.InsertArrayElementAtIndex(index);
            list.GetArrayElementAtIndex(index).objectReferenceValue = svc;
        }
    }

    static bool ContainsObject(SerializedProperty list, Object obj)
    {
        for (int i = 0; i < list.arraySize; i++)
        {
            if (list.GetArrayElementAtIndex(i).objectReferenceValue == obj)
                return true;
        }

        return false;
    }
}
