using System.Collections;
using System.Collections.Generic;
using LetsPiu.Character;
using LetsPiu.Common.Network.Model.ScoreCard;
using UnityEngine;

namespace LetsPiu.UI.ScoreCardRuntime
{
    /// <summary>
    /// 持续采样场上小人位姿，击杀时封存前后各约 1 秒的轨迹，比赛结束回顾用。
    /// 只有击杀会写入「最后击杀」；没有任何击杀时才退而求其次用最后一次命中。
    /// 新一局开始（S4 / BEGIN_PLAY）清空。
    /// </summary>
    public static class UwbLastKillRecorder
    {
        const float SampleInterval = 0.1f;
        const float PreSeconds = 1f;
        const float PostSeconds = 1f;
        const int RingCapacity = 24;

        struct PoseSample
        {
            public float time;
            public Vector3 pos;
            public Quaternion rot;
            public int team;
        }

        sealed class Ring
        {
            public readonly PoseSample[] samples = new PoseSample[RingCapacity];
            public int count;
            public int next;
            public float lastSampleTime = -999f;

            public void Push(PoseSample s)
            {
                samples[next] = s;
                next = (next + 1) % RingCapacity;
                if (count < RingCapacity)
                    count++;
                lastSampleTime = s.time;
            }

            public bool TryLatest(out PoseSample s)
            {
                s = default;
                if (count <= 0)
                    return false;
                int i = (next - 1 + RingCapacity) % RingCapacity;
                s = samples[i];
                return true;
            }

            // 取出 [fromTime, toTime] 内的样本，按时间升序写入 dst
            public void CopyRange(float fromTime, float toTime, List<PoseSample> dst)
            {
                for (int k = 0; k < count; k++)
                {
                    int i = (next - count + k + RingCapacity) % RingCapacity;
                    PoseSample s = samples[i];
                    if (s.time + 0.0001f < fromTime)
                        continue;
                    if (s.time - 0.0001f > toTime)
                        break;
                    dst.Add(s);
                }
            }
        }

        struct Clip
        {
            public int shooterId;
            public int victimId;
            public int shooterTeam;
            public int victimTeam;
            public bool hasPos;
            public Vector3 shooterPos;
            public Vector3 victimPos;
            public Quaternion shooterRot;
            public Quaternion victimRot;
            public float killTime;
            public float postUntil;
            public bool postDone;
            public readonly List<PoseSample> shooterTrack;
            public readonly List<PoseSample> victimTrack;

            public Clip(int sid, int vid)
            {
                shooterId = sid;
                victimId = vid;
                shooterTeam = victimTeam = 0;
                hasPos = false;
                shooterPos = victimPos = Vector3.zero;
                shooterRot = victimRot = Quaternion.identity;
                killTime = postUntil = 0f;
                postDone = true;
                shooterTrack = new List<PoseSample>(RingCapacity);
                victimTrack = new List<PoseSample>(RingCapacity);
            }
        }

        static Clip s_Kill = new Clip(0, 0);
        static Clip s_Hit = new Clip(0, 0);
        static readonly Dictionary<int, Ring> s_Rings = new Dictionary<int, Ring>(32);
        static readonly List<VenuePlayerView> s_Views = new List<VenuePlayerView>(16);
        static readonly List<int> s_ScratchIds = new List<int>(32);
        static Host s_Host;

        sealed class Host : MonoBehaviour
        {
            void LateUpdate() => Tick();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (s_Host != null)
                return;
            var go = new GameObject("UwbLastKillRecorderHost");
            Object.DontDestroyOnLoad(go);
            s_Host = go.AddComponent<Host>();
        }

        public static void Clear()
        {
            s_Kill = new Clip(0, 0);
            s_Hit = new Clip(0, 0);
            s_Rings.Clear();
        }

        public static void RecordKill(int shooterId, int victimId)
        {
            if (shooterId <= 0 || victimId <= 0 || shooterId == victimId)
                return;
            Seal(ref s_Kill, shooterId, victimId, keepPost: true);
        }

        public static void RecordHit(int shooterId, int victimId)
        {
            if (shooterId <= 0 || victimId <= 0 || shooterId == victimId)
                return;
            // 命中只作没有击杀时的兜底，不占「最后击杀」位；同样封存当时位姿
            Seal(ref s_Hit, shooterId, victimId, keepPost: false);
        }

        static void Seal(ref Clip clip, int shooterId, int victimId, bool keepPost)
        {
            float now = Time.time;
            EnsureSampled(now);

            clip = new Clip(shooterId, victimId)
            {
                killTime = now,
                postUntil = keepPost ? now + PostSeconds : now,
                postDone = !keepPost,
            };

            if (s_Rings.TryGetValue(shooterId, out Ring sr))
            {
                sr.CopyRange(now - PreSeconds, now, clip.shooterTrack);
                if (sr.TryLatest(out PoseSample latest))
                {
                    clip.shooterPos = latest.pos;
                    clip.shooterRot = latest.rot;
                    clip.shooterTeam = latest.team;
                    clip.hasPos = true;
                }
            }

            if (s_Rings.TryGetValue(victimId, out Ring vr))
            {
                vr.CopyRange(now - PreSeconds, now, clip.victimTrack);
                if (vr.TryLatest(out PoseSample latest))
                {
                    clip.victimPos = latest.pos;
                    clip.victimRot = latest.rot;
                    clip.victimTeam = latest.team;
                    clip.hasPos = true;
                }
            }

            // 环里没有时，当场再取一次
            if (!clip.hasPos)
                TryFillFromSync(ref clip);
            else
            {
                if (clip.shooterTrack.Count == 0)
                    TryFillOne(ref clip, shooter: true);
                if (clip.victimTrack.Count == 0)
                    TryFillOne(ref clip, shooter: false);
            }
        }

        static void TryFillFromSync(ref Clip clip)
        {
            bool okS = TryFillOne(ref clip, shooter: true);
            bool okV = TryFillOne(ref clip, shooter: false);
            clip.hasPos = okS && okV;
            if (!clip.hasPos && (okS || okV))
                clip.hasPos = true;
        }

        static bool TryFillOne(ref Clip clip, bool shooter)
        {
            int id = shooter ? clip.shooterId : clip.victimId;
            var sync = VenuePlayerSync.Current;
            if (sync == null || !sync.TryGetWorldPose(id, out Vector3 pos, out Quaternion rot, out int team))
                return false;
            if (shooter)
            {
                clip.shooterPos = pos;
                clip.shooterRot = rot;
                clip.shooterTeam = team;
                clip.shooterTrack.Add(new PoseSample { time = Time.time, pos = pos, rot = rot, team = team });
            }
            else
            {
                clip.victimPos = pos;
                clip.victimRot = rot;
                clip.victimTeam = team;
                clip.victimTrack.Add(new PoseSample { time = Time.time, pos = pos, rot = rot, team = team });
            }

            return true;
        }

        static void Tick()
        {
            float now = Time.time;
            EnsureSampled(now);

            if (s_Kill.shooterId > 0 && !s_Kill.postDone)
                AppendPost(ref s_Kill, now);
        }

        static void EnsureSampled(float now)
        {
            var sync = VenuePlayerSync.Current;
            if (sync == null)
                return;

            s_Views.Clear();
            sync.CollectViews(s_Views);
            s_ScratchIds.Clear();
            for (int i = 0; i < s_Views.Count; i++)
            {
                VenuePlayerView v = s_Views[i];
                if (v == null || v.Id <= 0)
                    continue;
                s_ScratchIds.Add(v.Id);
                if (!s_Rings.TryGetValue(v.Id, out Ring ring))
                {
                    ring = new Ring();
                    s_Rings[v.Id] = ring;
                }

                if (now - ring.lastSampleTime < SampleInterval)
                    continue;
                if (!sync.TryGetWorldPose(v.Id, out Vector3 pos, out Quaternion rot, out int team))
                    continue;
                ring.Push(new PoseSample { time = now, pos = pos, rot = rot, team = team });
            }

            // 清掉已经不在场上的环，避免字典无限涨；正在封存 post 的两人先留着
            if (s_Rings.Count > s_ScratchIds.Count + 4)
            {
                s_ScratchIds.Clear();
                foreach (var kv in s_Rings)
                {
                    int id = kv.Key;
                    if (id == s_Kill.shooterId || id == s_Kill.victimId)
                        continue;
                    bool alive = false;
                    for (int i = 0; i < s_Views.Count; i++)
                    {
                        if (s_Views[i] != null && s_Views[i].Id == id)
                        {
                            alive = true;
                            break;
                        }
                    }

                    if (!alive)
                        s_ScratchIds.Add(id);
                }

                for (int i = 0; i < s_ScratchIds.Count; i++)
                    s_Rings.Remove(s_ScratchIds[i]);
            }
        }

        static void AppendPost(ref Clip clip, float now)
        {
            var sync = VenuePlayerSync.Current;
            if (sync != null)
            {
                if (sync.TryGetWorldPose(clip.shooterId, out Vector3 sp, out Quaternion sr, out int st))
                    clip.shooterTrack.Add(new PoseSample { time = now, pos = sp, rot = sr, team = st });
                if (sync.TryGetWorldPose(clip.victimId, out Vector3 vp, out Quaternion vr, out int vt))
                    clip.victimTrack.Add(new PoseSample { time = now, pos = vp, rot = vr, team = vt });
            }

            if (now >= clip.postUntil)
                clip.postDone = true;
        }

        /// <summary>
        /// 选出回顾用的两个人：整场最后一次击杀；若整场没有击杀，用最后一次射击（命中）。
        /// 两者都没有则不播。位置优先用本场投屏时封存的瞬间位姿；没有封存时再取场上当前位置。
        /// recordedLocal 为真表示两人位置都是本场击杀或射击当时记下的。
        /// </summary>
        public static bool TryPick(out int shooterId, out int victimId, out Vector3 shooterPos, out Vector3 victimPos, out string source, out bool recordedLocal)
        {
            if (TryUse(s_Kill, out shooterId, out victimId, out shooterPos, out victimPos, out recordedLocal))
            {
                source = "最后击杀";
                return true;
            }

            if (TryUse(s_Hit, out shooterId, out victimId, out shooterPos, out victimPos, out recordedLocal))
            {
                source = "最后射击";
                return true;
            }

            shooterId = victimId = 0;
            shooterPos = victimPos = Vector3.zero;
            source = "无";
            recordedLocal = false;
            return false;
        }

        static bool TryUse(Clip r, out int shooterId, out int victimId, out Vector3 shooterPos, out Vector3 victimPos, out bool recordedLocal)
        {
            shooterId = r.shooterId;
            victimId = r.victimId;
            shooterPos = victimPos = Vector3.zero;
            recordedLocal = false;
            if (r.shooterId <= 0 || r.victimId <= 0)
                return false;

            bool shooterSealed = r.shooterTrack.Count > 0;
            bool victimSealed = r.victimTrack.Count > 0;
            if (shooterSealed)
                shooterPos = r.shooterPos;
            if (victimSealed)
                victimPos = r.victimPos;

            if (!shooterSealed || !victimSealed)
            {
                var sync = VenuePlayerSync.Current;
                if (!shooterSealed && (sync == null || !sync.TryGetWorldPose(r.shooterId, out shooterPos, out _, out _)))
                    return false;
                if (!victimSealed && (sync == null || !sync.TryGetWorldPose(r.victimId, out victimPos, out _, out _)))
                    return false;
            }

            recordedLocal = shooterSealed && victimSealed;
            return true;
        }

        static void CollectViews()
        {
            s_Views.Clear();
            VenuePlayerSync.Current?.CollectViews(s_Views);
        }

        /// <summary>回顾用队伍色：优先封存值，场上找不到人也不丢颜色。</summary>
        public static int TeamOfView(int id)
        {
            if (s_Kill.shooterId == id)
                return s_Kill.shooterTeam;
            if (s_Kill.victimId == id)
                return s_Kill.victimTeam;
            if (s_Hit.shooterId == id)
                return s_Hit.shooterTeam;
            if (s_Hit.victimId == id)
                return s_Hit.victimTeam;
            CollectViews();
            for (int i = 0; i < s_Views.Count; i++)
            {
                if (s_Views[i] != null && s_Views[i].Id == id)
                    return s_Views[i].Team;
            }

            return 0;
        }
    }

    /// <summary>
    /// 比赛结束后的最后击杀回顾：隐藏 HUD 和场上真人模型，用两个临时演员重演
    /// 「射击者面向被击杀者开枪 → 弹道推进 → 被击杀者中弹倒下」三个镜头，全部代码运镜。
    /// 不产生任何比分、击杀播报等副作用。
    /// </summary>
    public static class UwbLastKillReplay
    {
        const float ShotSeconds = 2f;
        const float LastShotSeconds = 2.5f;
        const float BlendSeconds = 0.3f;
        const float MinGap = 5f;
        const float MaxGap = 8f;
        const float ReplayFov = 35f;
        const float EyeHeight = 1.3f;

        struct Pose
        {
            public Vector3 pos;
            public Vector3 look;
        }

        static readonly List<VenuePlayerView> s_Views = new List<VenuePlayerView>(16);
        static readonly List<Renderer> s_HiddenRenderers = new List<Renderer>(256);
        static readonly List<CanvasGroup> s_HiddenHud = new List<CanvasGroup>(16);
        static readonly List<float> s_HudAlpha = new List<float>(16);
        static readonly List<GameObject> s_DisabledHud = new List<GameObject>(4);
        static GameObject s_Shooter;
        static GameObject s_Victim;
        static GameObject s_Tracer;
        static Animator s_VcamAnimator;
        static bool s_VcamAnimatorWasOn;
        static bool s_Active;

        public static bool IsActive => s_Active;

        public static IEnumerator Play()
        {
            VenuePlayerSync sync = VenuePlayerSync.Current;
            if (sync == null || sync.modelPrefab == null)
                yield break;
            if (!UwbOpeningCamera.TryGetCamera(out Transform vcam, out Camera cam))
                yield break;
            if (!UwbLastKillRecorder.TryPick(out int shooterId, out int victimId, out Vector3 sPos, out Vector3 vPos, out string source, out bool recordedLocal))
                yield break;

            Debug.Log($"[最后击杀回顾] 来源={source} 射击者={shooterId} 被击杀者={victimId} 本场记录={recordedLocal}");

            s_Active = true;
            UwbOpeningCamera.StopAndSnapMatch();
            UwbOpeningCamera.TryGetCamera(out vcam, out cam);

            s_Views.Clear();
            sync.CollectViews(s_Views);
            Transform parent = s_Views.Count > 0 && s_Views[0] != null ? s_Views[0].transform.parent : null;
            HideLiveWorld();
            HideHud();
            // HighlightHost 在 HideHud 时保留，标题条叠在回顾画面上
            UwbHighlightHost.EnsureOnHud()?.ShowLastKill(
                ResolvePlayerName(shooterId), ResolvePlayerName(victimId));
            s_VcamAnimator = vcam.GetComponentInChildren<Animator>(true);
            if (s_VcamAnimator != null)
            {
                s_VcamAnimatorWasOn = s_VcamAnimator.enabled;
                s_VcamAnimator.enabled = false;
            }

            // 本场投屏记下了两人当时的位置：按真实距离回放。没有这场记录时，仍压到 5～8 米。
            Vector3 flat = vPos - sPos;
            flat.y = 0f;
            if (flat.sqrMagnitude < 0.01f)
                flat = Vector3.forward;
            Vector3 dir = flat.normalized;
            Vector3 s = sPos;
            Vector3 v = vPos;
            if (!recordedLocal)
            {
                float gap = Mathf.Clamp(flat.magnitude, MinGap, MaxGap);
                v = s + dir * gap;
            }
            else if (flat.sqrMagnitude < 0.01f)
            {
                v = s + dir * MinGap;
            }
            Vector3 right = Vector3.Cross(Vector3.up, dir);
            Quaternion shooterRot = Quaternion.LookRotation(dir, Vector3.up);
            Quaternion victimRot = Quaternion.LookRotation(-dir, Vector3.up);

            int shooterTeam = UwbLastKillRecorder.TeamOfView(shooterId);
            VenuePlayerView shooter = SpawnActor(sync, parent, -1, s);
            VenuePlayerView victim = SpawnActor(sync, parent, -2, v);
            s_Shooter = shooter.gameObject;
            s_Victim = victim.gameObject;
            Transform fxShooter = shooter.transform;
            Transform fxVictim = victim.transform;
            VenueCombatFxPlayer fx = VenueCombatFxPlayer.Current;

            cam.fieldOfView = ReplayFov;
            Vector3 chestOffset = Vector3.up * EyeHeight;
            // 优先用演员身上的 Point003 枪口；没有再估胸口前一点
            Vector3 muzzle = shooter != null ? shooter.MuzzleWorldPosition : (s + dir * 0.6f + chestOffset);
            Vector3 victimChest = v + chestOffset;
            Color tracerColor = shooterTeam == 1 ? new Color(1f, 0.35f, 0.3f) : new Color(0.25f, 0.55f, 1f);

            float total = ShotSeconds * 2f + LastShotSeconds;
            Pose prevEnd = default;
            int lastShot = -1;
            bool fired1 = false, fired2 = false, killed = false;
            for (float t = 0f; t < total; t += Time.deltaTime)
            {
                int shot = t < ShotSeconds ? 0 : (t < ShotSeconds * 2f ? 1 : 2);
                float local = t - shot * ShotSeconds;
                if (shot != lastShot)
                {
                    if (shot > 0)
                        prevEnd = EvalShot(shot - 1, shot == 1 ? ShotSeconds : ShotSeconds, s, v, dir, right, muzzle, victimChest);
                    lastShot = shot;
                }

                if (shot == 0 && !fired1 && local >= 0.6f)
                {
                    fired1 = true;
                    shooter.FireToward(victimChest);
                    fx?.PlayReplayMuzzle(fxShooter, shooterTeam, shooterRot);
                    UwbSfxPlayer.Play(UwbSfxPlayer.Id.Au03Shoot);
                }

                if (shot == 1 && !fired2)
                {
                    fired2 = true;
                    shooter.FireToward(victimChest);
                    fx?.PlayReplayMuzzle(fxShooter, shooterTeam, shooterRot);
                    s_Tracer = CreateTracer(tracerColor);
                    UwbSfxPlayer.Play(UwbSfxPlayer.Id.Au03Shoot);
                }

                if (shot == 2 && !killed)
                {
                    killed = true;
                    DestroyTracer();
                    fx?.PlayReplayKilled(fxVictim);
                    UwbSfxPlayer.Play(UwbSfxPlayer.Id.Au04Hit);
                }

                shooter.Show(s, shooterRot, 100, 100);
                victim.Show(v, victimRot, killed ? 0 : 100, 100);
                if (shot == 1)
                    UpdateTracer(local, muzzle, victimChest, dir);

                Pose pose = EvalShot(shot, local, s, v, dir, right, muzzle, victimChest);
                if (shot > 0 && local < BlendSeconds)
                {
                    float k = Mathf.SmoothStep(0f, 1f, local / BlendSeconds);
                    pose.pos = Vector3.Lerp(prevEnd.pos, pose.pos, k);
                    pose.look = Vector3.Lerp(prevEnd.look, pose.look, k);
                }

                ApplyPose(vcam, pose, s.y);
                yield return null;
            }

            UwbSfxPlayer.PlayReplayEnd();
        }

        static Pose EvalShot(int shot, float local, Vector3 s, Vector3 v, Vector3 dir, Vector3 right, Vector3 muzzle, Vector3 victimChest)
        {
            var p = new Pose();
            if (shot == 0)
            {
                float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(local / ShotSeconds));
                p.pos = s - dir * Mathf.Lerp(3.6f, 3.0f, k) + right * 0.9f + Vector3.up * 1.5f;
                p.look = s + dir * 2.5f + Vector3.up * 0.9f;
            }
            else if (shot == 1)
            {
                float u = Mathf.Clamp01(local / ShotSeconds);
                Vector3 bullet = Vector3.Lerp(muzzle, victimChest, u);
                p.pos = bullet - dir * 1.4f + right * 0.3f + Vector3.up * 0.9f;
                p.look = bullet + dir * 2f;
            }
            else
            {
                float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(local / LastShotSeconds));
                p.pos = v - dir * Mathf.Lerp(4.2f, 3.6f, k) - right * 1.4f + Vector3.up * 2.0f;
                p.look = v + Vector3.up * 0.4f;
            }

            return p;
        }

        static void ApplyPose(Transform vcam, Pose pose, float groundY)
        {
            pose.pos.y = Mathf.Max(pose.pos.y, groundY + 0.3f);
            Vector3 forward = pose.look - pose.pos;
            if (forward.sqrMagnitude < 0.0001f)
                return;
            vcam.localPosition = pose.pos;
            vcam.localRotation = Quaternion.LookRotation(forward, Vector3.up);
        }

        static VenuePlayerView SpawnActor(VenuePlayerSync sync, Transform parent, int id, Vector3 pos)
        {
            GameObject go = parent != null ? Object.Instantiate(sync.modelPrefab, parent) : Object.Instantiate(sync.modelPrefab);
            go.transform.position = pos;
            VenuePlayerView view = go.GetComponent<VenuePlayerView>();
            if (view == null)
                view = go.AddComponent<VenuePlayerView>();
            view.Bind(id, null, sync.gaitReferenceSpeed, sync.statusHeight, 1f);
            view.StatusVisible = false;
            return view;
        }

        static GameObject CreateTracerObject()
        {
            var go = new GameObject("ReplayTracer");
            var lr = go.AddComponent<LineRenderer>();
            lr.positionCount = 2;
            lr.startWidth = 0.02f;
            lr.endWidth = 0.1f;
            lr.useWorldSpace = true;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            Shader shader = Shader.Find("Sprites/Default");
            if (shader != null)
                lr.sharedMaterial = new Material(shader);
            return go;
        }

        static GameObject CreateTracer(Color color)
        {
            GameObject go = CreateTracerObject();
            var lr = go.GetComponent<LineRenderer>();
            lr.startColor = new Color(color.r, color.g, color.b, 0f);
            lr.endColor = color;
            return go;
        }

        static void UpdateTracer(float local, Vector3 from, Vector3 to, Vector3 dir)
        {
            if (s_Tracer == null)
                return;
            float u = Mathf.Clamp01(local / ShotSeconds);
            Vector3 head = Vector3.Lerp(from, to, u);
            Vector3 tail = head - dir * Mathf.Min(0.9f, (head - from).magnitude);
            var lr = s_Tracer.GetComponent<LineRenderer>();
            lr.SetPosition(0, tail);
            lr.SetPosition(1, head);
        }

        static void DestroyTracer()
        {
            if (s_Tracer == null)
                return;
            var lr = s_Tracer.GetComponent<LineRenderer>();
            if (lr != null && lr.sharedMaterial != null)
                Object.Destroy(lr.sharedMaterial);
            Object.Destroy(s_Tracer);
            s_Tracer = null;
        }

        static string ResolvePlayerName(int playerId)
        {
            var match = ScoreCardMatchDataHub.Current;
            var p = ScoreCardPlayerMergeUtil.FindPlayer(match, playerId);
            if (p != null && !string.IsNullOrEmpty(p.customerName))
                return p.customerName;
            return playerId > 0 ? playerId.ToString() : "?";
        }

        static void HideLiveWorld()
        {
            s_HiddenRenderers.Clear();
            for (int i = 0; i < s_Views.Count; i++)
            {
                if (s_Views[i] == null)
                    continue;
                Renderer[] rs = s_Views[i].GetComponentsInChildren<Renderer>(true);
                for (int j = 0; j < rs.Length; j++)
                {
                    if (rs[j] != null && rs[j].enabled)
                    {
                        rs[j].enabled = false;
                        s_HiddenRenderers.Add(rs[j]);
                    }
                }
            }
        }

        static void HideHud()
        {
            s_HiddenHud.Clear();
            s_HudAlpha.Clear();
            s_DisabledHud.Clear();
            var host = UwbHighlightHost.Current;
            if (host == null)
                return;
            Transform hud = host.transform.parent != null ? host.transform.parent : host.transform;
            for (int i = 0; i < hud.childCount; i++)
            {
                Transform c = hud.GetChild(i);
                if (c == host.transform)
                    continue;
                // 顶栏含嵌套 Canvas，HUD 会清掉它的 CanvasGroup，只能整体停用
                if (c.GetComponent<Canvas>() != null)
                {
                    if (c.gameObject.activeSelf)
                    {
                        c.gameObject.SetActive(false);
                        s_DisabledHud.Add(c.gameObject);
                    }

                    continue;
                }

                var group = c.GetComponent<CanvasGroup>();
                if (group == null)
                    group = c.gameObject.AddComponent<CanvasGroup>();
                s_HiddenHud.Add(group);
                s_HudAlpha.Add(group.alpha);
                group.alpha = 0f;
            }
        }

        /// <summary>幂等：恢复真人模型、HUD、相机，销毁临时演员。黑场期间或被新一局打断时调用。</summary>
        public static void Cleanup()
        {
            if (!s_Active)
                return;
            s_Active = false;
            UwbHighlightHost.Current?.HideBanner();

            DestroyTracer();
            if (s_Shooter != null)
                Object.Destroy(s_Shooter);
            if (s_Victim != null)
                Object.Destroy(s_Victim);
            s_Shooter = s_Victim = null;

            for (int i = 0; i < s_HiddenRenderers.Count; i++)
            {
                if (s_HiddenRenderers[i] != null)
                    s_HiddenRenderers[i].enabled = true;
            }

            s_HiddenRenderers.Clear();

            for (int i = 0; i < s_HiddenHud.Count; i++)
            {
                if (s_HiddenHud[i] != null)
                    s_HiddenHud[i].alpha = s_HudAlpha[i];
            }

            s_HiddenHud.Clear();
            s_HudAlpha.Clear();

            for (int i = 0; i < s_DisabledHud.Count; i++)
            {
                if (s_DisabledHud[i] != null)
                    s_DisabledHud[i].SetActive(true);
            }

            s_DisabledHud.Clear();

            if (s_VcamAnimator != null)
                s_VcamAnimator.enabled = s_VcamAnimatorWasOn;
            s_VcamAnimator = null;
            UwbOpeningCamera.StopAndSnapMatch();
        }
    }
}
