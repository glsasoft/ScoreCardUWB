using System;
using UnityEngine;

namespace LetsPiu.Character
{
    /// <summary>
    /// 基地防御大炮：平时 Idle；收到防御击中后先转向目标，再播开火动画，结束后回 Idle。
    /// 挂在 Cannon_Skin 上；LateUpdate 在动画结果上叠加朝向偏转。
    /// </summary>
    public class VenueCannonAim : MonoBehaviour
    {
        const float TurnInSeconds = 0.28f;
        const float HoldSeconds = 1.6f;
        const float TurnOutSeconds = 0.5f;

        Transform m_Yaw;
        Transform m_Barrel;
        Animator m_Animator;
        Vector3 m_Target;
        float m_Start = -100f;
        bool m_FireStarted;
        Action m_OnFireStarted;

        public Transform Barrel => m_Barrel;

        /// <summary>炮口朝外方向（炮管本地 -X，Point Light 在这一侧）。</summary>
        public Vector3 MuzzleForward
        {
            get
            {
                Resolve();
                if (m_Barrel == null)
                    return transform.forward;
                Vector3 f = -m_Barrel.right;
                return f.sqrMagnitude > 0.0001f ? f.normalized : transform.forward;
            }
        }

        /// <summary>炮口世界位置（炮管上的 Point Light 挂点），找不到时退回炮身位置抬高。</summary>
        public Vector3 MuzzleWorld
        {
            get
            {
                Resolve();
                if (m_Barrel != null)
                {
                    Transform pl = m_Barrel.Find("Point Light");
                    if (pl != null)
                        return pl.position;
                    return m_Barrel.position + MuzzleForward * 1.5f;
                }

                return transform.position + Vector3.up * 2f;
            }
        }

        /// <summary>再沿炮口朝外挪一点，避免特效埋进炮管模型里。</summary>
        public Vector3 MuzzleWorldOutward(float extraMeters = 1.2f) =>
            MuzzleWorld + MuzzleForward * Mathf.Max(0f, extraMeters);

        void Awake()
        {
            Resolve();
            PlayIdle();
        }

        void OnEnable()
        {
            PlayIdle();
        }

        void Resolve()
        {
            if (m_Yaw != null)
                return;
            foreach (Transform t in GetComponentsInChildren<Transform>(true))
            {
                if (t.name == "Cannon_Rotation_xy") m_Yaw = t;
                else if (t.name == "Cannon_Barrel") m_Barrel = t;
            }

            m_Animator = GetComponent<Animator>();
        }

        void PlayIdle()
        {
            Resolve();
            if (m_Animator != null && m_Animator.isActiveAndEnabled)
                m_Animator.Play("Cannon_Idle", 0, 0f);
        }

        /// <summary>
        /// 转向 worldTarget；转入过半后播开火动画并回调（炮口短闪等）。
        /// 朝向目标取水平面上「炮口 → 被击中小人」的方向。
        /// </summary>
        public void Fire(Vector3 worldTarget, Action onFireStarted = null)
        {
            Resolve();
            m_Target = worldTarget;
            m_Start = Time.time;
            m_FireStarted = false;
            m_OnFireStarted = onFireStarted;
        }

        void LateUpdate()
        {
            if (m_Yaw == null || m_Barrel == null)
                return;
            float t = Time.time - m_Start;
            float total = TurnInSeconds + HoldSeconds + TurnOutSeconds;
            if (t < 0f || t > total)
                return;

            // 转向过半时开炮（边转边打），避免一开局就播 Fire
            if (!m_FireStarted && t >= TurnInSeconds * 0.55f)
            {
                m_FireStarted = true;
                if (m_Animator != null && m_Animator.isActiveAndEnabled)
                    m_Animator.Play("Cannon_Fire", 0, 0f);
                Action cb = m_OnFireStarted;
                m_OnFireStarted = null;
                cb?.Invoke();
            }

            float w;
            if (t < TurnInSeconds)
                w = Mathf.SmoothStep(0f, 1f, t / TurnInSeconds);
            else if (t < TurnInSeconds + HoldSeconds)
                w = 1f;
            else
                w = 1f - Mathf.SmoothStep(0f, 1f, (t - TurnInSeconds - HoldSeconds) / TurnOutSeconds);

            // 炮口方向取炮管本地 -X（炮口 Point Light 在 -X 一侧）
            Vector3 forward = -m_Barrel.right;
            forward.y = 0f;
            Vector3 toTarget = m_Target - m_Yaw.position;
            toTarget.y = 0f;
            if (forward.sqrMagnitude < 0.0001f || toTarget.sqrMagnitude < 0.0001f)
                return;
            float delta = Vector3.SignedAngle(forward, toTarget, Vector3.up) * w;
            m_Yaw.rotation = Quaternion.AngleAxis(delta, Vector3.up) * m_Yaw.rotation;
        }
    }
}
