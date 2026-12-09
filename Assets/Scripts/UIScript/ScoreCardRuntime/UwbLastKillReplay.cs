using System.Collections;
using System.Collections.Generic;
using LetsPiu.Character;
using UnityEngine;

namespace LetsPiu.UI.ScoreCardRuntime
{
    /// <summary>
    /// 记住本场最后一次击杀的射击者与被击杀者，比赛结束时回顾用。
    /// 只有击杀会写入「最后击杀」，普通命中不会覆盖它；没有任何击杀时才退而求其次用最后一次命中。
    /// 新一局开始（S4 / BEGIN_PLAY）清空。
    /// </summary>
    public static class UwbLastKillRecorder
    {
        struct Record
        {
            public int shooterId;
            public int victimId;
            public bool hasPos;
            public Vector3 shooterPos;
            public Vector3 victimPos;
        }

        static Record s_Kill;
        static Record s_Hit;
        static readonly List<VenuePlayerView> s_Views = new List<VenuePlayerView>(16);

        public static void Clear()
        {
            s_Kill = default;
            s_Hit = default;
        }

        public static void RecordKill(int shooterId, int victimId)
        {
            if (shooterId <= 0 || victimId <= 0 || shooterId == victimId)
                return;
            s_Kill = new Record { shooterId = shooterId, victimId = victimId };
            CollectViews();
            if (TryFind(shooterId, out VenuePlayerView s) && TryFind(victimId, out VenuePlayerView v))
            {
                s_Kill.hasPos = true;
                s_Kill.shooterPos = s.transform.position;
                s_Kill.victimPos = v.transform.position;
            }
        }

        public static void RecordHit(int shooterId, int victimId)
        {
            if (shooterId <= 0 || victimId <= 0 || shooterId == victimId)
                return;
            s_Hit = new Record { shooterId = shooterId, victimId = victimId };
        }

        /// <summary>
        /// 选出回顾用的两个人：最后击杀 → 最后命中 → 场上随机两个敌对玩家。
        /// 位置优先用击杀当时记下的，记录里没有就取场上现在的；取不到位置的记录视为无效，往下一级找。
        /// </summary>
        public static bool TryPick(out int shooterId, out int victimId, out Vector3 shooterPos, out Vector3 victimPos, out string source)
        {
            CollectViews();
            if (TryUse(s_Kill, out shooterId, out victimId, out shooterPos, out victimPos))
            {
                source = "最后击杀";
                return true;
            }

            if (TryUse(s_Hit, out shooterId, out victimId, out shooterPos, out victimPos))
            {
                source = "最后命中";
                return true;
            }

            if (TryRandomHostile(out shooterId, out victimId, out shooterPos, out victimPos))
            {
                source = "随机敌对";
                return true;
            }

            source = "无";
            return false;
        }

        static bool TryUse(Record r, out int shooterId, out int victimId, out Vector3 shooterPos, out Vector3 victimPos)
        {
            shooterId = r.shooterId;
            victimId = r.victimId;
            shooterPos = victimPos = Vector3.zero;
            if (r.shooterId <= 0 || r.victimId <= 0)
                return false;
            if (r.hasPos)
            {
                shooterPos = r.shooterPos;
                victimPos = r.victimPos;
                return true;
            }

            if (!TryFind(r.shooterId, out VenuePlayerView s) || !TryFind(r.victimId, out VenuePlayerView v))
                return false;
            shooterPos = s.transform.position;
            victimPos = v.transform.position;
            return true;
        }

        static bool TryRandomHostile(out int shooterId, out int victimId, out Vector3 shooterPos, out Vector3 victimPos)
        {
            shooterId = victimId = 0;
            shooterPos = victimPos = Vector3.zero;
            int n = s_Views.Count;
            if (n < 2)
                return false;
            int start = Random.Range(0, n);
            for (int i = 0; i < n; i++)
            {
                VenuePlayerView a = s_Views[(start + i) % n];
                if (a == null)
                    continue;
                int off = Random.Range(0, n);
                for (int j = 0; j < n; j++)
                {
                    VenuePlayerView b = s_Views[(off + j) % n];
                    if (b == null || b == a || b.Team == a.Team)
                        continue;
                    shooterId = a.Id;
                    victimId = b.Id;
                    shooterPos = a.transform.position;
                    victimPos = b.transform.position;
                    return true;
                }
            }

            return false;
        }

        static bool TryFind(int id, out VenuePlayerView view)
        {
            for (int i = 0; i < s_Views.Count; i++)
            {
                if (s_Views[i] != null && s_Views[i].Id == id)
                {
                    view = s_Views[i];
                    return true;
                }
            }

            view = null;
            return false;
        }

        static void CollectViews()
        {
            s_Views.Clear();
            VenuePlayerSync.Current?.CollectViews(s_Views);
        }

        public static int TeamOfView(int id)
        {
            CollectViews();
            return TryFind(id, out VenuePlayerView v) ? v.Team : 0;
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
            if (!UwbLastKillRecorder.TryPick(out int shooterId, out int victimId, out Vector3 sPos, out Vector3 vPos, out string source))
                yield break;

            Debug.Log($"[最后击杀回顾] 来源={source} 射击者={shooterId} 被击杀者={victimId}");

            s_Active = true;
            UwbOpeningCamera.StopAndSnapMatch();
            UwbOpeningCamera.TryGetCamera(out vcam, out cam);

            s_Views.Clear();
            sync.CollectViews(s_Views);
            Transform parent = s_Views.Count > 0 && s_Views[0] != null ? s_Views[0].transform.parent : null;
            HideLiveWorld();
            HideHud();
            s_VcamAnimator = vcam.GetComponentInChildren<Animator>(true);
            if (s_VcamAnimator != null)
            {
                s_VcamAnimatorWasOn = s_VcamAnimator.enabled;
                s_VcamAnimator.enabled = false;
            }

            // 两人距离压到合适范围，方向沿用真实连线
            Vector3 flat = vPos - sPos;
            flat.y = 0f;
            if (flat.sqrMagnitude < 0.01f)
                flat = Vector3.forward;
            Vector3 dir = flat.normalized;
            float gap = Mathf.Clamp(flat.magnitude, MinGap, MaxGap);
            Vector3 s = sPos;
            Vector3 v = s + dir * gap;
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
            Vector3 muzzle = s + dir * 0.6f + chestOffset;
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
