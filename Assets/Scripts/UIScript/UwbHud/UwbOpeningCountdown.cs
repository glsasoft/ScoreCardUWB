using LetsPiu.UI.ScoreCardRuntime;
using UnityEngine;

namespace LetsPiu.UI
{
    /// <summary>
    /// 开场倒计时：美术特效 VFX_UWB_2.5DView_Countdown + 音效 AU01（Radio.mp3）。
    /// 时机沿用 ScoreCardUnity：收到开赛消息立刻开始，电台音与倒计时同时开始，开赛时刻落在电台音约 7.7 秒处；
    /// UWB 开场运镜整体加速到同样的 7.7 秒，运镜结束即开赛。
    /// AU01 里 5 声短促节拍在 2.93 / 3.88 / 4.84 / 5.87 / 6.73 秒，开赛长音从 6.73 秒起。
    /// </summary>
    public static class UwbOpeningCountdown
    {
        /// <summary>电台音开始到开赛的时长（秒）；开赛运镜按这个时长整体加速，和倒计时同时开始同时结束。</summary>
        internal const float AudioToMatchStart = 7.7f;
        const float FirstBeat = 2.93f;

        // 数字 5、4、3、2、1、开始 相对「5」出现时刻的延迟，对齐 AU01 节拍
        static readonly float[] Delays = { 0f, 0.95f, 1.91f, 2.94f, 3.80f, 4.77f };

        static GameObject s_Prefab;
        static GameObject s_Instance;
        static float s_Elapsed;
        static float s_AudioAt;
        static float s_VfxAt;
        static bool s_Active;
        static bool s_AudioStarted;

        internal static void Begin(float totalDuration, GameObject prefab)
        {
            Stop();
            s_Prefab = prefab;
            s_Elapsed = 0f;
            s_AudioAt = Mathf.Max(0f, totalDuration - AudioToMatchStart);
            s_VfxAt = s_AudioAt + FirstBeat;
            s_AudioStarted = false;
            s_Active = true;
        }

        internal static void Tick(float dt)
        {
            if (!s_Active)
                return;

            s_Elapsed += dt;
            if (!s_AudioStarted && s_Elapsed >= s_AudioAt)
            {
                s_AudioStarted = true;
                UwbSfxPlayer.PlayOpeningCountdown();
            }

            if (s_Instance == null && s_Prefab != null && s_Elapsed >= s_VfxAt)
                SpawnVfx();
        }

        /// <summary>运镜正常结束：停止计时，保留「开始」特效播完。</summary>
        internal static void Finish()
        {
            s_Active = false;
            if (s_Instance != null)
            {
                Object.Destroy(s_Instance, 1.2f);
                s_Instance = null;
            }
        }

        /// <summary>被打断：特效和电台音立即清掉。</summary>
        internal static void Stop()
        {
            bool had = s_Active || s_Instance != null;
            s_Active = false;
            DestroyInstance();
            if (had)
                UwbSfxPlayer.StopCountdown();
        }

        static void SpawnVfx()
        {
            if (!UwbOpeningCamera.TryGetCamera(out Transform vcam, out Camera cam))
                return;

            s_Instance = Object.Instantiate(s_Prefab, cam.transform);
            s_Instance.transform.localPosition = Vector3.zero;
            s_Instance.transform.localRotation = Quaternion.identity;

            var systems = s_Instance.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < systems.Length; i++)
            {
                int idx = DelayIndex(systems[i].gameObject.name);
                if (idx < 0)
                    continue;
                ParticleSystem.MainModule main = systems[i].main;
                main.startDelay = Delays[idx];
            }

            for (int i = 0; i < systems.Length; i++)
            {
                systems[i].Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                systems[i].Play(false);
            }
        }

        static int DelayIndex(string n)
        {
            if (n.StartsWith("Start"))
                return 5;
            if (!n.StartsWith("Number") || n.Length < 7)
                return -1;
            int d = n[6] - '0';
            return d >= 1 && d <= 5 ? 5 - d : -1;
        }

        static void DestroyInstance()
        {
            if (s_Instance != null)
                Object.Destroy(s_Instance);
            s_Instance = null;
        }
    }
}
