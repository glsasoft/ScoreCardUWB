using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace LetsPiu.Character.Uwb
{
    public enum UwbDisplayFitMode
    {
        /// <summary>固定 1920x1080 渲染，再等比例放大到显示器内最大的 16:9 区域，多余区域留黑边。</summary>
        Fixed1080 = 0,

        /// <summary>按显示器原生分辨率铺满窗口，不留黑边。</summary>
        Adaptive = 1,
    }

    /// <summary>
    /// 显示适配。固定模式：相机视口锁成居中 16:9，并用 URP 渲染缩放让内部渲染高度固定为 1080（不会超采样）。
    /// 渲染缩放只改内部渲染分辨率，输入、UI 点击坐标不受影响。Android 由 LeftPanel 系列组件负责，这里跳过。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class UwbDisplayFit : MonoBehaviour
    {
        const string HostName = "UwbDisplayFit_Host";
        const string PrefKey = "UwbSettings_DisplayFitMode";
        const float TargetAspect = 16f / 9f;
        const float TargetRenderHeight = 1080f;

        static UwbDisplayFit s_Instance;
        static UwbDisplayFitMode s_Mode = UwbDisplayFitMode.Fixed1080;

        Camera _clearCamera;
        Camera[] _buffer = new Camera[16];
        UniversalRenderPipelineAsset _scaledAsset;
        float _originalRenderScale = 1f;

        public static UwbDisplayFitMode Mode => s_Mode;

        public static void SetMode(UwbDisplayFitMode mode)
        {
            if (mode == s_Mode)
                return;

            s_Mode = mode;
            PlayerPrefs.SetInt(PrefKey, (int)mode);
            PlayerPrefs.Save();
            if (s_Instance != null)
                s_Instance.OnModeChanged();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (Application.platform == RuntimePlatform.Android || s_Instance != null)
                return;

            s_Mode = PlayerPrefs.GetInt(PrefKey, (int)UwbDisplayFitMode.Fixed1080) == (int)UwbDisplayFitMode.Adaptive
                ? UwbDisplayFitMode.Adaptive
                : UwbDisplayFitMode.Fixed1080;

            var host = new GameObject(HostName);
            DontDestroyOnLoad(host);
            s_Instance = host.AddComponent<UwbDisplayFit>();
        }

        void OnDestroy()
        {
            RestoreRenderScale();
            if (s_Instance == this)
                s_Instance = null;
            if (_clearCamera != null)
                Destroy(_clearCamera.gameObject);
        }

        void LateUpdate()
        {
            if (s_Mode == UwbDisplayFitMode.Fixed1080)
                ApplyFixed();
        }

        void OnModeChanged()
        {
            if (s_Mode == UwbDisplayFitMode.Fixed1080)
            {
                ApplyFixed();
                return;
            }

            RestoreRenderScale();
            if (_clearCamera != null)
            {
                Destroy(_clearCamera.gameObject);
                _clearCamera = null;
            }

            ForEachSceneCamera(cam => cam.rect = new Rect(0f, 0f, 1f, 1f));
        }

        void ApplyFixed()
        {
            int sw = Screen.width;
            int sh = Screen.height;
            if (sw <= 0 || sh <= 0)
                return;

            Rect target = ComputeViewport(sw, sh);
            EnsureClearCamera(sw, sh);
            ApplyRenderScale(Mathf.Min(1f, TargetRenderHeight / target.height));
            ForEachSceneCamera(cam =>
            {
                if (cam.pixelRect != target)
                    cam.pixelRect = target;
            });
        }

        static Rect ComputeViewport(int sw, int sh)
        {
            float w;
            float h;
            if ((float)sw / sh > TargetAspect)
            {
                h = sh;
                w = Mathf.Round(h * TargetAspect);
            }
            else
            {
                w = sw;
                h = Mathf.Round(w / TargetAspect);
            }

            return new Rect(Mathf.Floor((sw - w) * 0.5f), Mathf.Floor((sh - h) * 0.5f), w, h);
        }

        void ApplyRenderScale(float scale)
        {
            var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (asset == null)
                return;

            if (_scaledAsset != asset)
            {
                RestoreRenderScale();
                _scaledAsset = asset;
                _originalRenderScale = asset.renderScale;
            }

            if (!Mathf.Approximately(asset.renderScale, scale))
                asset.renderScale = scale;
        }

        void RestoreRenderScale()
        {
            if (_scaledAsset == null)
                return;

            _scaledAsset.renderScale = _originalRenderScale;
            _scaledAsset = null;
        }

        void EnsureClearCamera(int sw, int sh)
        {
            if (_clearCamera == null)
            {
                var go = new GameObject("UwbDisplayFit_ClearCam");
                go.transform.SetParent(transform, false);
                _clearCamera = go.AddComponent<Camera>();
                _clearCamera.clearFlags = CameraClearFlags.SolidColor;
                _clearCamera.backgroundColor = Color.black;
                _clearCamera.cullingMask = 0;
                _clearCamera.depth = -100f;
                _clearCamera.orthographic = true;
                _clearCamera.allowHDR = false;
                _clearCamera.allowMSAA = false;
            }

            var full = new Rect(0f, 0f, sw, sh);
            if (_clearCamera.pixelRect != full)
                _clearCamera.pixelRect = full;
        }

        void ForEachSceneCamera(System.Action<Camera> action)
        {
            int count = Camera.allCamerasCount;
            if (_buffer.Length < count)
                _buffer = new Camera[count];

            count = Camera.GetAllCameras(_buffer);
            for (int i = 0; i < count; i++)
            {
                Camera cam = _buffer[i];
                if (cam == null || cam == _clearCamera || cam.targetTexture != null || cam.targetDisplay != 0)
                    continue;
                action(cam);
            }
        }
    }
}
