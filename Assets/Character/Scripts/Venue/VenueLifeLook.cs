using GLSAQuadView;
using LetsPiu.Graphics;
using UnityEngine;

namespace LetsPiu.Character
{
    /// <summary>
    /// 玩家生死时的材质表现，时间点照搬美术的 Ani_Soldier_MatDead / Ani_Soldier_MatReborn：
    /// 死亡：0.07 秒换成 M_Dead，0.67～1.33 秒溶解进度 0→1，之后保持到复活。
    /// 复活：换回原材质；1.5 秒内从下往上溶解显形；之后进入保护期，菲涅尔 Hit Flash Intensity 保持 10，结束改回 0。
    /// 直接写 DeadSkinSwitcher / RoleMaterialController 的字段，不依赖 Animator 状态。
    /// </summary>
    [DisallowMultipleComponent]
    public class VenueLifeLook : MonoBehaviour
    {
        const float DeadSwitchTime = 1f / 15f;
        const float DeadDissolveStart = 2f / 3f;
        const float DeadDissolveEnd = 4f / 3f;
        const float RebornHoldTime = 0.167f;
        const float RebornEndTime = 1.5f;
        const float ProtectFlashIntensity = 10f;
        static readonly Color ProtectFlashColor = new Color(0.4f, 1f, 0f, 1f);

        /// <summary>复活保护时长（秒）。ScoreCardUnity 比分牌无此字段，UWB 固定写死。</summary>
        public static float DefaultProtectSeconds = 3f;

        const float HitFlashSeconds = 0.15f;
        const float HitFlashIntensity = 3f;
        static readonly Color HitFlashColor = new Color(1f, 0.55f, 0.5f, 1f);

        enum Phase { Alive, Dead, Reborn }

        DeadSkinSwitcher m_Dead;
        RoleMaterialController m_Role;
        Phase m_Phase = Phase.Alive;
        float m_PhaseTime;
        float m_ProtectSeconds;
        float m_FlashLeft;

        void Awake()
        {
            m_Dead = GetComponentInChildren<DeadSkinSwitcher>(true);
            m_Role = GetComponentInChildren<RoleMaterialController>(true);
        }

        /// <summary>受击短闪：只在活着且不在保护期时播，约 0.15 秒线性回落。</summary>
        public void Flash()
        {
            if (m_Phase != Phase.Alive || m_Role == null)
                return;
            m_Role.hitFlashColor = HitFlashColor;
            m_FlashLeft = HitFlashSeconds;
        }

        bool m_LocationLost;

        public bool LocationLost => m_LocationLost;

        /// <summary>定位暂失虚化；恢复定位时关掉。</summary>
        public void SetLocationLost(bool lost)
        {
            if (m_LocationLost == lost)
                return;
            m_LocationLost = lost;
            if (m_Role == null)
                m_Role = GetComponentInChildren<RoleMaterialController>(true);
            m_Role?.SetLocationLostLook(lost);
        }

        public void OnDied()
        {
            if (m_Phase == Phase.Dead)
                return;
            m_Phase = Phase.Dead;
            m_PhaseTime = 0f;
            m_FlashLeft = 0f;
            if (m_Role != null)
            {
                m_Role.niloDissolveOn = false;
                m_Role.hitFlashIntensity = 0f;
            }
        }

        public void OnRevived()
        {
            if (m_Phase != Phase.Dead)
                return;
            m_Phase = Phase.Reborn;
            m_PhaseTime = 0f;
            m_ProtectSeconds = DefaultProtectSeconds;
            if (m_Dead != null)
            {
                m_Dead.isDead = false;
                m_Dead.dissolve = 0f;
            }
            if (m_Role != null)
            {
                m_Role.hitFlashColor = ProtectFlashColor;
                m_Role.niloDissolveOn = true;
                m_Role.niloDissolveAmount = 1f;
            }
        }

        void Update()
        {
            if (m_FlashLeft > 0f)
            {
                m_FlashLeft -= Time.deltaTime;
                if (m_Role != null && m_Phase == Phase.Alive)
                    m_Role.hitFlashIntensity = m_FlashLeft > 0f ? HitFlashIntensity * (m_FlashLeft / HitFlashSeconds) : 0f;
            }

            if (m_Phase == Phase.Alive)
                return;

            m_PhaseTime += Time.deltaTime;

            if (m_Phase == Phase.Dead)
            {
                if (m_Dead == null)
                    return;
                m_Dead.isDead = m_PhaseTime >= DeadSwitchTime;
                m_Dead.dissolve = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(DeadDissolveStart, DeadDissolveEnd, m_PhaseTime));
                return;
            }

            if (m_Role == null)
            {
                m_Phase = Phase.Alive;
                return;
            }

            bool dissolving = m_PhaseTime < RebornEndTime;
            m_Role.niloDissolveOn = dissolving;
            m_Role.niloDissolveAmount = dissolving
                ? 1f - Mathf.InverseLerp(RebornHoldTime, RebornEndTime, m_PhaseTime)
                : 0f;

            bool protecting = m_PhaseTime >= RebornHoldTime && m_PhaseTime < RebornHoldTime + m_ProtectSeconds;
            m_Role.hitFlashIntensity = protecting ? ProtectFlashIntensity : 0f;

            if (!dissolving && !protecting)
                m_Phase = Phase.Alive;
        }
    }
}
