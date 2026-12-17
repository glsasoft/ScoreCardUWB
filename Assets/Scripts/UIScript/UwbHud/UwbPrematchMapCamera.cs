using UnityEngine;

namespace LetsPiu.UI
{
    /// <summary>
    /// 赛前：Virtual Camera 抬到俯视高度；离开赛前由开赛运镜接手，不再做俯视→斜视过渡。
    /// </summary>
    public static class UwbPrematchMapCamera
    {
        const string VirtualCameraPath = "/SceneBase/Virtual Camera";

        static readonly Vector3 FlatEuler = new Vector3(90f, 180f, 0f);
        const float FlatHeight = 90f;
        const float FlatZ = 0f;
        const float FlatFov = 40f;

        static readonly Vector3 MatchPosition = new Vector3(0f, 69f, 44f);
        static readonly Vector3 MatchEuler = new Vector3(59f, 180f, 0f);
        const float MatchFov = 40f;

        static bool s_Applied;

        static Transform s_Vcam;
        static Camera s_Cam;

        static GameObject s_VolumeGo;
        static bool s_VolumeWasActive;
        static bool s_VolumeOverride;

        static GameObject s_KeeperGo;

        public static bool IsFlatActive => s_Applied;

        /// <summary>赛前俯视地图用的相机，等待页把复活点标注投到这块画面上。</summary>
        public static Camera MapCamera
        {
            get
            {
                if (s_Cam == null)
                    Resolve();
                return s_Cam;
            }
        }

        public static void ApplyFlatMapView()
        {
            UwbOpeningCamera.CancelKeepPose();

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

        /// <summary>停止俯视锁定，保留当前机位，交给开赛运镜。</summary>
        public static void ReleaseFlatKeep()
        {
            if (!s_Applied)
                return;

            s_Applied = false;
            DestroyKeeper();
            // Global Volume 仍关着，等运镜结束再开
            s_Vcam = null;
            s_Cam = null;
        }

        /// <summary>中止俯视/运镜，立刻回到比赛斜视（关面板、销毁等清理路径）。</summary>
        public static void RestoreDefaultView()
        {
            UwbOpeningCamera.StopAndSnapMatch();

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
            ApplyMatch();
            RestoreGlobalVolume();
            DestroyKeeper();
            s_Vcam = null;
            s_Cam = null;
        }

        /// <summary>开赛：从当前俯视接到红→蓝→中运镜，再落到比赛斜视。</summary>
        public static void PlayOpeningThenMatch()
        {
            if (!s_Applied && !Resolve())
            {
                RestoreDefaultView();
                return;
            }

            // 先停俯视锁定，保留当前位姿给运镜做进入过渡
            if (s_Applied)
                ReleaseFlatKeep();
            else if (!Resolve())
            {
                RestoreDefaultView();
                return;
            }

            // 运镜播完后由 Opening 落到比赛机位；这里先挂一个收尾回调式恢复 Volume
            // Opening 结束后没有回调，用 Keeper 轮询 IsPlaying
            EnsureOpeningWatch();
            UwbOpeningCamera.PlayFromCurrent();
        }

        public static void TickKeep()
        {
            if (!s_Applied)
                return;

            if (s_Vcam == null || s_Cam == null)
                Resolve();
            ApplyFlat();
        }

        static void ApplyFlat()
        {
            if (s_Vcam != null)
            {
                s_Vcam.localPosition = new Vector3(0f, FlatHeight, FlatZ);
                s_Vcam.localRotation = Quaternion.Euler(FlatEuler);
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
                s_Vcam.localPosition = MatchPosition;
                s_Vcam.localRotation = Quaternion.Euler(MatchEuler);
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

        static GameObject s_OpeningWatchGo;

        static void EnsureOpeningWatch()
        {
            if (s_OpeningWatchGo == null)
            {
                s_OpeningWatchGo = new GameObject("UwbOpeningVolumeWatch");
                Object.DontDestroyOnLoad(s_OpeningWatchGo);
                s_OpeningWatchGo.AddComponent<UwbOpeningVolumeWatch>();
            }

            s_OpeningWatchGo.SetActive(true);
        }

        internal static void OnOpeningFinished()
        {
            RestoreGlobalVolume();
            LetsPiu.UI.ScoreCardRuntime.UwbSfxPlayer.PlayMatchStartLand();
            if (s_OpeningWatchGo != null)
            {
                s_OpeningWatchGo.SetActive(false);
                Object.Destroy(s_OpeningWatchGo);
                s_OpeningWatchGo = null;
            }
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

    sealed class UwbOpeningVolumeWatch : MonoBehaviour
    {
        bool m_SawPlaying;

        void LateUpdate()
        {
            if (UwbOpeningCamera.IsPlaying)
            {
                m_SawPlaying = true;
                return;
            }

            if (m_SawPlaying)
                UwbPrematchMapCamera.OnOpeningFinished();
        }
    }
}
