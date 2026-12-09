using System.Collections.Generic;
using LetsPiu.UI;
using UnityEngine;

namespace LetsPiu.UI.ScoreCardRuntime
{
    /// <summary>
    /// UWB 战斗短音效 AU01–AU08。单系统输出，不走语音播报队列。
    /// 优先级：开场/收尾 > 高光 > BUFF/复活 > 普通射击命中；高优先级可打断低优先级。
    /// 同类普通命中间隔 ≥0.1 秒，同时最多 4 路。
    /// </summary>
    public sealed class UwbSfxPlayer : MonoBehaviour
    {
        public enum Id
        {
            Au01Countdown = 1,
            Au02MatchStart = 2,
            Au03Shoot = 3,
            Au04Hit = 4,
            Au05Highlight = 5,
            Au06Buff = 6,
            Au07Revive = 7,
            Au08ReplayEnd = 8
        }

        enum Band
        {
            OpeningEnd = 3,
            Highlight = 2,
            BuffRevive = 1,
            Combat = 0
        }

        const string ResourceFolder = "UwbSfx/";
        const string VolumePrefsKey = "UwbSfxVolume";
        const float HitMinInterval = 0.1f;
        const int HitMaxConcurrent = 4;

        static UwbSfxPlayer s_Instance;
        readonly Dictionary<Id, AudioClip[]> m_Clips = new Dictionary<Id, AudioClip[]>(8);
        readonly List<AudioSource> m_Pool = new List<AudioSource>(8);
        float m_Volume = 1f;
        float m_LastHitTime = -10f;
        int m_HitPlaying;
        int m_ShootAlt;
        int m_HitAlt;
        Band m_ActiveBand = Band.Combat;
        float m_ActiveUntil;
        AudioSource m_Exclusive;

        public static UwbSfxPlayer Ensure()
        {
            if (s_Instance != null)
                return s_Instance;
            var go = new GameObject("UwbSfxPlayer");
            DontDestroyOnLoad(go);
            s_Instance = go.AddComponent<UwbSfxPlayer>();
            s_Instance.Init();
            return s_Instance;
        }

        public static void Play(Id id) => Ensure().PlayInternal(id);

        public static void PlayShootAndHit()
        {
            var p = Ensure();
            p.PlayInternal(Id.Au03Shoot);
            p.PlayInternal(Id.Au04Hit);
        }

        public static void PlayOpeningCountdown() => Play(Id.Au01Countdown);

        public static void StopCountdown()
        {
            if (s_Instance != null)
                s_Instance.StopExclusive();
        }

        public static void PlayMatchStartLand() => Play(Id.Au02MatchStart);

        public static void PlayHighlight() => Play(Id.Au05Highlight);

        public static void PlayBuff() => Play(Id.Au06Buff);

        public static void PlayRevive() => Play(Id.Au07Revive);

        public static void PlayReplayEnd() => Play(Id.Au08ReplayEnd);

        public static float Volume
        {
            get => Ensure().m_Volume;
            set
            {
                var p = Ensure();
                p.m_Volume = Mathf.Clamp01(value);
                PlayerPrefs.SetFloat(VolumePrefsKey, p.m_Volume);
                for (int i = 0; i < p.m_Pool.Count; i++)
                {
                    if (p.m_Pool[i] != null && p.m_Pool[i].isPlaying)
                        p.m_Pool[i].volume = p.m_Volume;
                }
            }
        }

        void Init()
        {
            m_Volume = PlayerPrefs.GetFloat(VolumePrefsKey, 1f);
            Load(Id.Au01Countdown, "AU01");
            Load(Id.Au02MatchStart, "AU02");
            Load(Id.Au03Shoot, "AU03", "AU03b");
            Load(Id.Au04Hit, "AU04", "AU04b");
            Load(Id.Au05Highlight, "AU05");
            Load(Id.Au06Buff, "AU06");
            Load(Id.Au07Revive, "AU07");
            Load(Id.Au08ReplayEnd, "AU08");
            for (int i = 0; i < 6; i++)
                m_Pool.Add(CreateSource());
        }

        void Load(Id id, params string[] names)
        {
            var list = new List<AudioClip>(names.Length);
            for (int i = 0; i < names.Length; i++)
            {
                var clip = Resources.Load<AudioClip>(ResourceFolder + names[i]);
                if (clip != null)
                    list.Add(clip);
                else
                    Debug.LogWarning("[UwbSfx] 缺少 " + ResourceFolder + names[i]);
            }

            m_Clips[id] = list.ToArray();
        }

        AudioSource CreateSource()
        {
            var src = gameObject.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.loop = false;
            src.spatialBlend = 0f;
            return src;
        }

        void PlayInternal(Id id)
        {
            if (!m_Clips.TryGetValue(id, out AudioClip[] clips) || clips == null || clips.Length == 0)
                return;

            Band band = BandOf(id);
            bool combat = band == Band.Combat;

            if (combat)
            {
                if (UwbHudData.Phase != UwbHudPhase.Fighting && !UwbLastKillReplay.IsActive)
                    return;
                if (Time.unscaledTime < m_ActiveUntil && band < m_ActiveBand)
                    return;
                if (id == Id.Au04Hit)
                {
                    if (Time.unscaledTime - m_LastHitTime < HitMinInterval)
                        return;
                    if (m_HitPlaying >= HitMaxConcurrent)
                        return;
                }
            }
            else
            {
                if (Time.unscaledTime < m_ActiveUntil && band < m_ActiveBand)
                    return;
                if (band > m_ActiveBand || Time.unscaledTime >= m_ActiveUntil)
                    StopExclusive();
            }

            AudioClip clip = Pick(id, clips);
            if (clip == null)
                return;

            AudioSource src = combat ? Rent() : RentExclusive();
            if (src == null)
                return;

            src.clip = clip;
            src.volume = m_Volume;
            src.Play();

            if (combat && id == Id.Au04Hit)
            {
                m_LastHitTime = Time.unscaledTime;
                m_HitPlaying++;
                StartCoroutine(ReleaseHitSlot(clip.length));
            }

            if (!combat)
            {
                m_ActiveBand = band;
                m_ActiveUntil = Time.unscaledTime + clip.length;
                m_Exclusive = src;
            }
        }

        System.Collections.IEnumerator ReleaseHitSlot(float delay)
        {
            yield return new WaitForSecondsRealtime(delay);
            if (m_HitPlaying > 0)
                m_HitPlaying--;
        }

        AudioClip Pick(Id id, AudioClip[] clips)
        {
            if (clips.Length == 1)
                return clips[0];
            if (id == Id.Au03Shoot)
            {
                int i = m_ShootAlt % clips.Length;
                m_ShootAlt++;
                return clips[i];
            }

            if (id == Id.Au04Hit)
            {
                int i = m_HitAlt % clips.Length;
                m_HitAlt++;
                return clips[i];
            }

            return clips[0];
        }

        static Band BandOf(Id id)
        {
            switch (id)
            {
                case Id.Au01Countdown:
                case Id.Au02MatchStart:
                case Id.Au08ReplayEnd:
                    return Band.OpeningEnd;
                case Id.Au05Highlight:
                    return Band.Highlight;
                case Id.Au06Buff:
                case Id.Au07Revive:
                    return Band.BuffRevive;
                default:
                    return Band.Combat;
            }
        }

        AudioSource Rent()
        {
            for (int i = 0; i < m_Pool.Count; i++)
            {
                AudioSource s = m_Pool[i];
                if (s != null && !s.isPlaying)
                    return s;
            }

            if (m_Pool.Count >= 8)
            {
                for (int i = 0; i < m_Pool.Count; i++)
                {
                    if (m_Pool[i] != m_Exclusive)
                    {
                        m_Pool[i].Stop();
                        return m_Pool[i];
                    }
                }
            }

            var created = CreateSource();
            m_Pool.Add(created);
            return created;
        }

        AudioSource RentExclusive()
        {
            StopExclusive();
            return Rent();
        }

        void StopExclusive()
        {
            if (m_Exclusive != null && m_Exclusive.isPlaying)
                m_Exclusive.Stop();
            m_Exclusive = null;
            m_ActiveUntil = 0f;
            m_ActiveBand = Band.Combat;
        }

        void OnDestroy()
        {
            if (s_Instance == this)
                s_Instance = null;
        }
    }
}
