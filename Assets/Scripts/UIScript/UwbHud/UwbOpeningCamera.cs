using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace LetsPiu.UI
{
    /// <summary>
    /// 开赛运镜：赛前俯视 → Cam_red → Cam_blue → Cam_mid（三段之间硬切）→ 比赛斜视。
    /// 整段运镜按倒计时电台音的长度整体加速，收到开赛消息立刻和倒计时一起开始，运镜结束正好是「开始」。
    /// 采样用 PlayableGraph：AnimationClip.SampleAnimation 在打包后对非 Legacy 片段不生效。
    /// </summary>
    public static class UwbOpeningCamera
    {
        const string ConfigResourcePath = "UwbOpeningCameraConfig";
        const string VirtualCameraPath = "/SceneBase/Virtual Camera";
        const float EnterBlendDuration = 0.5f;
        const float ExitBlendDuration = 0.5f;

        static readonly Vector3 MatchPosition = new Vector3(0f, 69f, 44f);
        static readonly Vector3 MatchEuler = new Vector3(59f, 180f, 0f);
        const float MatchFov = 40f;

        enum Phase
        {
            Idle,
            EnterBlend,
            PlayClip,
            ExitBlend,
        }

        static Phase s_Phase;
        static int s_ClipIndex;
        static float s_PhaseT;
        static float s_ClipTime;
        static Vector3 s_BlendFromPos;
        static Quaternion s_BlendFromRot;
        static Vector3 s_BlendToPos;
        static Quaternion s_BlendToRot;
        static float s_BlendDuration;
        static AnimationClip[] s_Clips;
        static GameObject s_CountdownPrefab;
        static bool s_Playing;
        static float s_TimeScale = 1f;

        static Transform s_Vcam;
        static Camera s_Cam;
        static Animator s_Animator;
        static bool s_AnimatorWasEnabled;
        static GameObject s_KeeperGo;

        static PlayableGraph s_Graph;
        static AnimationClipPlayable s_ClipPlayable;
        static AnimationClip s_GraphClip;
        static Animator s_SampleAnimator;
        static bool s_SampleAnimatorAdded;

        public static bool IsPlaying => s_Playing;

        public static void PlayFromCurrent()
        {
            if (s_Playing)
                return;
            if (!Resolve())
            {
                SnapMatch();
                return;
            }

            if (!EnsureClips())
            {
                SnapMatch();
                return;
            }

            DisableAnimator();
            EnsureKeeper();
            s_Playing = true;
            s_ClipIndex = 0;
            s_TimeScale = Mathf.Max(1f, NaturalDuration() / UwbOpeningCountdown.AudioToMatchStart);
            UwbOpeningCountdown.Begin(UwbOpeningCountdown.AudioToMatchStart, s_CountdownPrefab);
            BeginBlend(
                s_Vcam.localPosition,
                s_Vcam.localRotation,
                PoseAt(s_Clips[0], 0f),
                EnterBlendDuration,
                Phase.EnterBlend);
            ApplyFov();
        }

        /// <summary>给最后击杀回顾等代码运镜取虚拟相机；用完由 StopAndSnapMatch 复位。</summary>
        internal static bool TryGetCamera(out Transform vcam, out Camera cam)
        {
            bool ok = Resolve();
            vcam = s_Vcam;
            cam = s_Cam;
            return ok;
        }

        public static void StopAndSnapMatch()
        {
            if (!s_Playing && s_KeeperGo == null)
            {
                if (Resolve())
                    ApplyMatchPose();
                return;
            }

            Finish(true);
        }

        /// <summary>停掉运镜，不改当前机位（赛前重新进俯视时用）。</summary>
        public static void CancelKeepPose()
        {
            if (!s_Playing && s_KeeperGo == null)
                return;
            UwbOpeningCountdown.Stop();
            s_Playing = false;
            s_Phase = Phase.Idle;
            RestoreAnimator();
            DestroyKeeper();
            s_Vcam = null;
            s_Cam = null;
        }

        public static void Tick()
        {
            if (!s_Playing)
                return;

            if (s_Vcam == null || s_Cam == null)
            {
                if (!Resolve())
                {
                    Finish(true);
                    return;
                }

                DisableAnimator();
            }

            float dt = Time.deltaTime;
            UwbOpeningCountdown.Tick(dt);
            // 运镜按倒计时时长整体加速：倒计时走真实时间，运镜走加速时间，两者同时结束
            float camDt = dt * s_TimeScale;
            switch (s_Phase)
            {
                case Phase.EnterBlend:
                case Phase.ExitBlend:
                    TickBlend(camDt);
                    break;
                case Phase.PlayClip:
                    TickPlay(camDt);
                    break;
                default:
                    Finish(true);
                    break;
            }
        }

        static void TickBlend(float dt)
        {
            s_PhaseT += dt / Mathf.Max(0.01f, s_BlendDuration);
            float u = Mathf.Clamp01(s_PhaseT);
            float t = u * u * (3f - 2f * u);
            s_Vcam.localPosition = Vector3.Lerp(s_BlendFromPos, s_BlendToPos, t);
            s_Vcam.localRotation = Quaternion.Slerp(s_BlendFromRot, s_BlendToRot, t);
            ApplyFov();
            if (u < 1f)
                return;

            if (s_Phase == Phase.ExitBlend)
            {
                Finish(false);
                return;
            }

            if (s_Phase == Phase.EnterBlend)
            {
                s_ClipTime = 0f;
                s_Phase = Phase.PlayClip;
                SampleClip(s_Clips[s_ClipIndex], 0f);
            }
        }

        static void TickPlay(float dt)
        {
            AnimationClip clip = s_Clips[s_ClipIndex];
            float len = Mathf.Max(0.01f, clip.length);
            s_ClipTime += dt;
            if (s_ClipTime < len)
            {
                SampleClip(clip, s_ClipTime);
                return;
            }

            SampleClip(clip, len);
            s_ClipIndex++;
            if (s_ClipIndex < s_Clips.Length)
            {
                // 三段运镜之间直接硬切
                s_ClipTime = 0f;
                SampleClip(s_Clips[s_ClipIndex], 0f);
                return;
            }

            Pose last = CapturePose();
            BeginBlend(
                last.pos,
                last.rot,
                new Pose { pos = MatchPosition, rot = Quaternion.Euler(MatchEuler) },
                ExitBlendDuration,
                Phase.ExitBlend);
        }

        static void BeginBlend(Vector3 fromPos, Quaternion fromRot, Pose to, float duration, Phase phase)
        {
            s_BlendFromPos = fromPos;
            s_BlendFromRot = fromRot;
            s_BlendToPos = to.pos;
            s_BlendToRot = to.rot;
            s_BlendDuration = duration;
            s_PhaseT = 0f;
            s_Phase = phase;
        }

        static void Finish(bool snap)
        {
            if (snap)
                UwbOpeningCountdown.Stop();
            else
                UwbOpeningCountdown.Finish();
            s_Playing = false;
            s_Phase = Phase.Idle;
            if (Resolve())
            {
                if (snap)
                    ApplyMatchPose();
                else
                    ApplyMatchPose();
            }

            RestoreAnimator();
            DestroyKeeper();
            s_Vcam = null;
            s_Cam = null;
        }

        static void ApplyMatchPose()
        {
            if (s_Vcam != null)
            {
                s_Vcam.localPosition = MatchPosition;
                s_Vcam.localRotation = Quaternion.Euler(MatchEuler);
            }

            ApplyFov();
        }

        static void SnapMatch()
        {
            UwbOpeningCountdown.Stop();
            if (Resolve())
                ApplyMatchPose();
            RestoreAnimator();
            DestroyKeeper();
            s_Playing = false;
            s_Phase = Phase.Idle;
            s_Vcam = null;
            s_Cam = null;
        }

        static void ApplyFov()
        {
            if (s_Cam == null)
                return;
            if (!s_Cam.gameObject.activeSelf)
                s_Cam.gameObject.SetActive(true);
            s_Cam.ResetProjectionMatrix();
            s_Cam.usePhysicalProperties = false;
            s_Cam.orthographic = false;
            s_Cam.fieldOfView = MatchFov;
        }

        static void SampleClip(AnimationClip clip, float time)
        {
            if (clip == null || s_Vcam == null)
                return;
            EvaluateClip(clip, time);
            ApplyFov();
        }

        static void EvaluateClip(AnimationClip clip, float time)
        {
            time = Mathf.Clamp(time, 0f, clip.length);
            if (!EnsureSampleGraph(clip))
            {
                clip.SampleAnimation(s_Vcam.gameObject, time);
                return;
            }

            s_ClipPlayable.SetTime(time);
            s_Graph.Evaluate(0f);
        }

        static bool EnsureSampleGraph(AnimationClip clip)
        {
            if (s_Graph.IsValid() && s_GraphClip == clip && s_SampleAnimator != null)
                return true;

            DestroySampleGraph();
            if (s_Vcam == null)
                return false;

            if (s_SampleAnimator == null)
            {
                s_SampleAnimator = s_Vcam.GetComponent<Animator>();
                s_SampleAnimatorAdded = false;
                if (s_SampleAnimator == null)
                {
                    s_SampleAnimator = s_Vcam.gameObject.AddComponent<Animator>();
                    s_SampleAnimatorAdded = true;
                }
            }

            s_Graph = PlayableGraph.Create("UwbOpeningCameraSampler");
            s_Graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var output = AnimationPlayableOutput.Create(s_Graph, "Sample", s_SampleAnimator);
            s_ClipPlayable = AnimationClipPlayable.Create(s_Graph, clip);
            s_ClipPlayable.SetApplyFootIK(false);
            output.SetSourcePlayable(s_ClipPlayable);
            s_GraphClip = clip;
            s_Graph.Play();
            return true;
        }

        static void DestroySampleGraph()
        {
            if (s_Graph.IsValid())
                s_Graph.Destroy();
            s_GraphClip = null;
        }

        static void DestroySampler()
        {
            DestroySampleGraph();
            if (s_SampleAnimatorAdded && s_SampleAnimator != null)
                Object.Destroy(s_SampleAnimator);
            s_SampleAnimator = null;
            s_SampleAnimatorAdded = false;
        }

        struct Pose
        {
            public Vector3 pos;
            public Quaternion rot;
        }

        static Pose CapturePose()
        {
            return new Pose
            {
                pos = s_Vcam.localPosition,
                rot = s_Vcam.localRotation,
            };
        }

        static Pose PoseAt(AnimationClip clip, float time)
        {
            if (clip == null || s_Vcam == null)
                return CapturePose();

            Vector3 pos = s_Vcam.localPosition;
            Quaternion rot = s_Vcam.localRotation;
            EvaluateClip(clip, time);
            Pose p = CapturePose();
            s_Vcam.localPosition = pos;
            s_Vcam.localRotation = rot;
            return p;
        }

        static bool EnsureClips()
        {
            if (s_Clips != null && s_Clips.Length == 3
                && s_Clips[0] != null && s_Clips[1] != null && s_Clips[2] != null)
                return true;

            var cfg = Resources.Load<UwbOpeningCameraConfig>(ConfigResourcePath);
            if (cfg == null || cfg.camRed == null || cfg.camBlue == null || cfg.camMid == null)
            {
                Debug.LogWarning("[UwbOpeningCamera] 缺少 Resources/UwbOpeningCameraConfig 或三段动画引用");
                return false;
            }

            // 顺序：红近景 → 蓝近景 → 中间鸟瞰
            s_Clips = new[] { cfg.camRed, cfg.camBlue, cfg.camMid };
            s_CountdownPrefab = cfg.countdownPrefab;
            return true;
        }

        // 运镜自然时长（未加速）：进入过渡 + 三段动画 + 落到比赛机位的过渡
        static float NaturalDuration()
        {
            float total = EnterBlendDuration + ExitBlendDuration;
            for (int i = 0; i < s_Clips.Length; i++)
                total += s_Clips[i].length;
            return total;
        }

        static void DisableAnimator()
        {
            if (s_Vcam == null)
                return;
            s_Animator = s_Vcam.GetComponent<Animator>();
            if (s_Animator == null)
                s_Animator = s_Vcam.GetComponentInChildren<Animator>(true);
            if (s_Animator == null || s_Animator == s_SampleAnimator)
            {
                s_Animator = null;
                return;
            }
            s_AnimatorWasEnabled = s_Animator.enabled;
            s_Animator.enabled = false;
        }

        static void RestoreAnimator()
        {
            if (s_Animator != null)
                s_Animator.enabled = s_AnimatorWasEnabled;
            s_Animator = null;
            DestroySampler();
        }

        static void EnsureKeeper()
        {
            if (s_KeeperGo == null)
            {
                s_KeeperGo = new GameObject("UwbOpeningCameraKeeper");
                Object.DontDestroyOnLoad(s_KeeperGo);
                s_KeeperGo.AddComponent<UwbOpeningCameraKeeper>();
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
    }

    sealed class UwbOpeningCameraKeeper : MonoBehaviour
    {
        void LateUpdate()
        {
            UwbOpeningCamera.Tick();
        }
    }
}
