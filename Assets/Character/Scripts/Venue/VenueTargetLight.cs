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

        // 结构条：BUFF 灯头顶的世界空间血条，始终面向相机
        const float BarWidth = 2.6f;
        const float BarHeight = 0.42f;
        const float BarGap = 0.5f;
        const float BreathSeconds = 1.6f;
        static Material s_BarMaterial;
        Transform m_BarRoot;
        Transform m_BarFill;
        Renderer m_BarFillRenderer;
        int m_Blood;
        int m_MaxBlood;
        float m_BreathUntil;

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
                ApplyColor(VenueTargetLightConfig.IsRed(role), m_ServerColor);
        }

        /// <summary>
        /// 按服务器颜色码上色：0 白 1 红 2 绿 3 蓝 4 黄 5 紫 6 冰蓝 7 粉。
        /// 熄灭时服务器颜色是白，灯本来就不亮，保留熄灭前的颜色给破散特效和下次点亮前的过渡。
        /// </summary>
        public void SetServerColor(int color, bool lit)
        {
            if (!lit || color < 0 || color > 7)
                return;
            m_ServerColor = color;
            if (Role != VenueTargetLightRole.None)
                ApplyColor(VenueTargetLightConfig.IsRed(Role), color);
        }

        /// <summary>新一局回到默认分配：没有服务器颜色前按作用显示红 / 蓝。</summary>
        public void ClearServerColor()
        {
            m_ServerColor = -1;
        }

        // 美术只给了红、蓝两套纯色材质：其他颜色从红色材质复制后改底色和发光色，发光强度沿用原材质
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int ColorId = Shader.PropertyToID("_Color");
        int m_ServerColor = -1;
        int m_Tint = -1;

        // red 是作用的红蓝（结构条颜色用）；color 为 -1 时按作用选红 / 蓝材质
        void ApplyColor(bool red, int color = -1)
        {
            if (m_HasColor && m_Red == red && m_Tint == color)
                return;
            bool blueFace = color < 0 ? !red : color == 3 || color == 6;
            Material source = blueFace ? m_Catalog.targetLightBlue : m_Catalog.targetLightRed;
            if (m_Renderer == null || source == null)
                return;
            m_HasColor = true;
            m_Red = red;
            m_Tint = color;
            m_BreakPrefab = blueFace ? m_Catalog.targetLightBreakBlue : m_Catalog.targetLightBreakRed;
            if (m_Face != null)
                Destroy(m_Face);
            m_Face = new Material(source);
            m_BaseEmission = source.GetColor(EmissionId);
            Color emission, baseColor;
            if (TryTint(color, out emission, out baseColor))
            {
                float intensity = Mathf.Max(m_BaseEmission.r, Mathf.Max(m_BaseEmission.g, m_BaseEmission.b));
                m_BaseEmission = emission * intensity;
                if (m_Face.HasProperty(BaseColorId)) m_Face.SetColor(BaseColorId, baseColor);
                if (m_Face.HasProperty(ColorId)) m_Face.SetColor(ColorId, baseColor);
            }
            Material[] mats = m_Renderer.sharedMaterials;
            mats[Mathf.Min(2, mats.Length - 1)] = m_Face;
            m_Renderer.sharedMaterials = mats;
        }

        // 红、蓝直接用美术材质，返回 false
        static bool TryTint(int color, out Color emission, out Color baseColor)
        {
            switch (color)
            {
                case 0: emission = new Color(1f, 1f, 1f); baseColor = Color.white; return true;
                case 2: emission = new Color(0f, 1f, 0.15f); baseColor = new Color(0.6f, 1f, 0.6f); return true;
                case 4: emission = new Color(1f, 0.75f, 0f); baseColor = new Color(1f, 0.95f, 0.6f); return true;
                case 5: emission = new Color(0.6f, 0f, 1f); baseColor = new Color(0.85f, 0.6f, 1f); return true;
                case 6: emission = new Color(0f, 0.8f, 1f); baseColor = new Color(0.6f, 0.95f, 1f); return true;
                case 7: emission = new Color(1f, 0.2f, 0.6f); baseColor = new Color(1f, 0.7f, 0.85f); return true;
                default: emission = baseColor = Color.white; return false;
            }
        }

        /// <summary>BUFF 灯当前血量；max 小于等于 0 表示这个灯没有结构条。</summary>
        public void SetStructure(int blood, int max)
        {
            m_Blood = blood;
            m_MaxBlood = max;
        }

        /// <summary>脱战回血时轻微呼吸一会儿。</summary>
        public void Breathe()
        {
            m_BreathUntil = Time.time + BreathSeconds;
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
            bool breathing = Lit && Time.time < m_BreathUntil;
            if (breathing)
                target = 0.55f + 0.45f * (0.5f + 0.5f * Mathf.Sin(Time.time * 6f));
            if (Time.time < m_FlashUntil)
                target = FlashLevel;
            if (Highlight)
                target = 0.2f + 2f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 6f));

            m_Level = Highlight || breathing ? target : Mathf.MoveTowards(m_Level, target, Time.deltaTime * 8f);
            m_Face.SetColor(EmissionId, m_BaseEmission * m_Level);
        }

        void LateUpdate()
        {
            bool show = Lit && m_MaxBlood > 0 && m_Blood >= 0 && m_Renderer != null;
            if (!show)
            {
                if (m_BarRoot != null && m_BarRoot.gameObject.activeSelf)
                    m_BarRoot.gameObject.SetActive(false);
                return;
            }

            if (m_BarRoot == null)
                BuildBar();
            if (m_BarRoot == null)
                return;
            if (!m_BarRoot.gameObject.activeSelf)
                m_BarRoot.gameObject.SetActive(true);

            Camera cam = Camera.main;
            if (cam != null)
                m_BarRoot.rotation = Quaternion.LookRotation(cam.transform.forward, cam.transform.up);
            m_BarRoot.position = new Vector3(transform.position.x, m_Renderer.bounds.max.y + BarGap, transform.position.z);

            float ratio = Mathf.Clamp01(m_Blood / (float)m_MaxBlood);
            m_BarFill.localScale = new Vector3(Mathf.Max(0.0001f, BarWidth * ratio), BarHeight * 0.7f, 1f);
            m_BarFill.localPosition = new Vector3(-BarWidth * (1f - ratio) * 0.5f, 0f, -0.02f);
            m_BarFillRenderer.material.color = m_Red ? new Color(1f, 0.25f, 0.2f, 1f) : new Color(0.3f, 0.6f, 1f, 1f);
        }

        void OnDisable()
        {
            if (m_BarRoot != null)
                m_BarRoot.gameObject.SetActive(false);
        }

        void BuildBar()
        {
            if (s_BarMaterial == null)
            {
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null)
                    return;
                s_BarMaterial = new Material(shader);
            }

            m_BarRoot = new GameObject("StructureBar_" + No).transform;
            m_BarRoot.SetParent(transform.parent, false);
            Transform bg = MakeQuad("Bg", new Color(0f, 0f, 0f, 0.65f), out _);
            bg.localScale = new Vector3(BarWidth + 0.2f, BarHeight, 1f);
            m_BarFill = MakeQuad("Fill", Color.white, out m_BarFillRenderer);
        }

        Transform MakeQuad(string name, Color color, out Renderer renderer)
        {
            GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = name;
            Destroy(quad.GetComponent<Collider>());
            quad.transform.SetParent(m_BarRoot, false);
            renderer = quad.GetComponent<Renderer>();
            renderer.sharedMaterial = s_BarMaterial;
            renderer.material.color = color;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return quad.transform;
        }

        void OnDestroy()
        {
            if (m_BarRoot != null)
                Destroy(m_BarRoot.gameObject);
            if (m_Face != null)
                Destroy(m_Face);
        }
    }
}
