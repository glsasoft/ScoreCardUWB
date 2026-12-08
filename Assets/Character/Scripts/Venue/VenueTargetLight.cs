using LetsPiu.Character.Uwb;
using UnityEngine;

namespace LetsPiu.Character
{
    /// <summary>
    /// 场上的一个靶灯。亮灭、短闪都只调灯面材质的自发光强度（美术配表：不需要额外特效）；
    /// 被夺取 / 打碎时熄灯并播一次破散特效。作用（颜色）随服务器下发切换。
    /// </summary>
    [DisallowMultipleComponent]
    public class VenueTargetLight : MonoBehaviour
    {
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
        const float FlashSeconds = 0.25f;
        const float FlashLevel = 3f;
        const float BreakFxLifetime = 3.5f;

        UwbCombatFxCatalog m_Catalog;
        Renderer m_Renderer;
        Material m_Face;
        Color m_BaseEmission;
        GameObject m_BreakPrefab;
        float m_Level = 1f;
        float m_FlashUntil;
        bool m_HasColor;
        bool m_Red;

        public int No { get; private set; }
        public VenueTargetLightRole Role { get; private set; } = VenueTargetLightRole.None;
        public bool Lit { get; set; } = true;

        /// <summary>设置页里选中时闪烁，方便在地图上认出是哪一个。</summary>
        public bool Highlight { get; set; }

        public void Init(int no, UwbCombatFxCatalog catalog)
        {
            No = no;
            m_Catalog = catalog;
            m_Renderer = GetComponentInChildren<Renderer>();
            if (m_Renderer == null)
                return;
            Material[] mats = m_Renderer.sharedMaterials;
            if (mats.Length >= 3)
            {
                if (catalog.targetLightBase0 != null) mats[0] = catalog.targetLightBase0;
                if (catalog.targetLightBase1 != null) mats[1] = catalog.targetLightBase1;
            }
            m_Renderer.sharedMaterials = mats;
            ApplyColor(true);
        }

        public void SetRole(VenueTargetLightRole role)
        {
            Role = role;
            if (role != VenueTargetLightRole.None)
                ApplyColor(VenueTargetLightConfig.IsRed(role));
        }

        void ApplyColor(bool red)
        {
            if (m_HasColor && m_Red == red)
                return;
            Material source = red ? m_Catalog.targetLightRed : m_Catalog.targetLightBlue;
            if (m_Renderer == null || source == null)
                return;
            m_HasColor = true;
            m_Red = red;
            m_BreakPrefab = red ? m_Catalog.targetLightBreakRed : m_Catalog.targetLightBreakBlue;
            if (m_Face != null)
                Destroy(m_Face);
            m_Face = new Material(source);
            m_BaseEmission = source.GetColor(EmissionId);
            Material[] mats = m_Renderer.sharedMaterials;
            mats[Mathf.Min(2, mats.Length - 1)] = m_Face;
            m_Renderer.sharedMaterials = mats;
        }

        public void Flash()
        {
            if (Lit)
                m_FlashUntil = Time.time + FlashSeconds;
        }

        public void Break()
        {
            Lit = false;
            m_FlashUntil = 0f;
            if (m_BreakPrefab == null)
                return;
            GameObject fx = Instantiate(m_BreakPrefab, transform.position, Quaternion.identity, transform.parent);
            fx.SetActive(true);
            Destroy(fx, BreakFxLifetime);
        }

        void Update()
        {
            if (m_Face == null)
                return;

            float target = Lit ? 1f : 0f;
            if (Time.time < m_FlashUntil)
                target = FlashLevel;
            if (Highlight)
                target = 0.2f + 2f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 6f));

            m_Level = Highlight ? target : Mathf.MoveTowards(m_Level, target, Time.deltaTime * 8f);
            m_Face.SetColor(EmissionId, m_BaseEmission * m_Level);
        }

        void OnDestroy()
        {
            if (m_Face != null)
                Destroy(m_Face);
        }
    }
}
