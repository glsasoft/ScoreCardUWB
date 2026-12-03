using UnityEngine;

namespace LetsPiu.UI
{
    /// <summary>
    /// 赛前：Virtual Camera 抬到俯视高度，子 Main Camera 用透视俯视；
    /// 进赛：从俯视平滑过渡到比赛斜视（避免瞬间跳切闪烁）。
    /// </summary>
    public static class UwbPrematchMapCamera
    {
        const string VirtualCameraPath = "/SceneBase/Virtual Camera";

        // X：90=正上方垂直俯视，越小越斜（比赛默认约 59）
        static readonly Vector3 FlatEuler = new Vector3(90f, 180f, 0f);
        const float FlatHeight = 90f;
        const float FlatZ = 0f;
        const float FlatFov = 40f;

        static readonly Vector3 MatchPosition = new Vector3(0f, 69f, 44f);
        static readonly Vector3 MatchEuler = new Vector3(59f, 180f, 0f);
        const float MatchFov = 40f;

        // 赛前 → 比赛视角过渡时长
        const float TransitionDuration = 1.2f;

        static bool s_Applied;
        static bool s_Blending;
        static float s_BlendT;
        static Vector3 s_BlendFromPos;
        static Quaternion s_BlendFromRot;
        static float s_BlendFromFov;

        static Transform s_Vcam;
        static Camera s_Cam;

        static GameObject s_VolumeGo;
        static bool s_VolumeWasActive;
        static bool s_VolumeOverride;

        static GameObject s_KeeperGo;

        public static void ApplyFlatMapView()
        {
            // 若正在过渡回比赛视角，先打断
            s_Blending = false;
            s_BlendT = 0f;

            if (!Resolve())
                return;

            if (!s_Applied)
            {
                DisableGlobalVolume();
                EnsureKeeper();
                s_Applied = true;
            }

            ApplyFlat();
        }

        public static void RestoreDefaultView()
        {
            // 已在过渡 / 已是比赛视角：幂等
            if (s_Blending)
                return;

            if (!s_Applied)
            {
                if (Resolve())
                    ApplyMatch();
                RestoreGlobalVolume();
                DestroyKeeper();
                s_Vcam = null;
                s_Cam = null;
                return;
            }

            if (!Resolve())
            {
                s_Applied = false;
                RestoreGlobalVolume();
                DestroyKeeper();
                return;
            }

            s_Applied = false;
            s_BlendFromPos = s_Vcam.position;
            s_BlendFromRot = s_Vcam.rotation;
            s_BlendFromFov = s_Cam != null ? s_Cam.fieldOfView : MatchFov;
            s_BlendT = 0f;
            s_Blending = true;
            EnsureKeeper();
            // Global Volume 等过渡结束再开，避免中途景深突变
        }

        public static void TickKeep()
        {
            if (s_Applied)
            {
                if (s_Vcam == null || s_Cam == null)
                    Resolve();
                ApplyFlat();
                return;
            }

            if (!s_Blending)
            {
                DestroyKeeper();
                return;
            }

            if (s_Vcam == null || s_Cam == null)
            {
                if (!Resolve())
                {
                    FinishBlend();
                    return;
                }
            }

            s_BlendT += Time.deltaTime / TransitionDuration;
            float u = Mathf.Clamp01(s_BlendT);
            // SmoothStep：起停更柔和
            float t = u * u * (3f - 2f * u);

            s_Vcam.position = Vector3.Lerp(s_BlendFromPos, MatchPosition, t);
            s_Vcam.rotation = Quaternion.Slerp(s_BlendFromRot, Quaternion.Euler(MatchEuler), t);

            if (s_Cam != null)
            {
                if (!s_Cam.gameObject.activeSelf)
                    s_Cam.gameObject.SetActive(true);
                s_Cam.orthographic = false;
                s_Cam.fieldOfView = Mathf.Lerp(s_BlendFromFov, MatchFov, t);
            }

            if (u >= 1f)
                FinishBlend();
        }

        static void FinishBlend()
        {
            s_Blending = false;
            s_BlendT = 0f;
            ApplyMatch();
            RestoreGlobalVolume();
            DestroyKeeper();
            s_Vcam = null;
            s_Cam = null;
        }

        static void ApplyFlat()
        {
            if (s_Vcam != null)
            {
                s_Vcam.position = new Vector3(0f, FlatHeight, FlatZ);
                s_Vcam.rotation = Quaternion.Euler(FlatEuler);
            }

            if (s_Cam == null)
                return;

            if (!s_Cam.gameObject.activeSelf)
                s_Cam.gameObject.SetActive(true);

            s_Cam.ResetProjectionMatrix();
            s_Cam.usePhysicalProperties = false;
            s_Cam.orthographic = false;
            s_Cam.fieldOfView = FlatFov;
        }

        static void ApplyMatch()
        {
            if (s_Vcam != null)
            {
                s_Vcam.position = MatchPosition;
                s_Vcam.rotation = Quaternion.Euler(MatchEuler);
            }

            if (s_Cam == null)
                return;

            if (!s_Cam.gameObject.activeSelf)
                s_Cam.gameObject.SetActive(true);

            s_Cam.ResetProjectionMatrix();
            s_Cam.usePhysicalProperties = false;
            s_Cam.orthographic = false;
            s_Cam.fieldOfView = MatchFov;
        }

        static void EnsureKeeper()
        {
            if (s_KeeperGo == null)
            {
                s_KeeperGo = new GameObject("UwbPrematchMapCameraKeeper");
                Object.DontDestroyOnLoad(s_KeeperGo);
                s_KeeperGo.AddComponent<UwbPrematchMapCameraKeeper>();
            }

            s_KeeperGo.SetActive(true);
        }

        static void DestroyKeeper()
        {
            if (s_KeeperGo == null)
                return;
            s_KeeperGo.SetActive(false);
            Object.Destroy(s_KeeperGo);
            s_KeeperGo = null;
        }

        static void DisableGlobalVolume()
        {
            s_VolumeOverride = false;
            s_VolumeGo = null;

            GameObject go = FindVolumeGo();
            if (go == null)
                return;

            s_VolumeGo = go;
            s_VolumeWasActive = go.activeSelf;
            if (go.activeSelf)
                go.SetActive(false);
            s_VolumeOverride = true;
        }

        static void RestoreGlobalVolume()
        {
            if (!s_VolumeOverride || s_VolumeGo == null)
            {
                s_VolumeGo = null;
                s_VolumeOverride = false;
                return;
            }

            if (s_VolumeGo.activeSelf != s_VolumeWasActive)
                s_VolumeGo.SetActive(s_VolumeWasActive);
            s_VolumeGo = null;
            s_VolumeOverride = false;
        }

        static bool Resolve()
        {
            GameObject go = GameObject.Find(VirtualCameraPath);
            if (go == null)
                go = GameObject.Find("Virtual Camera");
            if (go == null)
                go = FindInLoadedScenes("Virtual Camera");
            if (go == null)
                return false;

            s_Vcam = go.transform;
            s_Cam = go.GetComponentInChildren<Camera>(true);
            return s_Vcam != null && s_Cam != null;
        }

        static GameObject FindInLoadedScenes(string name)
        {
            int sceneCount = UnityEngine.SceneManagement.SceneManager.sceneCount;
            for (int s = 0; s < sceneCount; s++)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(s);
                if (!scene.isLoaded)
                    continue;
                GameObject[] roots = scene.GetRootGameObjects();
                for (int i = 0; i < roots.Length; i++)
                {
                    Transform found = FindChildRecursive(roots[i].transform, name);
                    if (found != null)
                        return found.gameObject;
                }
            }

            return null;
        }

        static Transform FindChildRecursive(Transform parent, string name)
        {
            if (parent.name == name)
                return parent;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform found = FindChildRecursive(parent.GetChild(i), name);
                if (found != null)
                    return found;
            }

            return null;
        }

        static GameObject FindVolumeGo()
        {
            GameObject go = GameObject.Find("Global Volume");
            if (go != null)
                return go;
            return FindInLoadedScenes("Global Volume");
        }
    }

    sealed class UwbPrematchMapCameraKeeper : MonoBehaviour
    {
        void LateUpdate()
        {
            UwbPrematchMapCamera.TickKeep();
        }
    }
}
