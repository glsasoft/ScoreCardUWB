using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LetsPiu.UI
{
    /// <summary>
    /// 玩家头顶标牌：头像、编号、姓名、血条作为一个整体，跟着人物走。
    /// 预制体：UwbGameHudPanel/TagLayer/TagTemplate，运行时按玩家克隆。
    /// </summary>
    public class UwbPlayerTagItem : MonoBehaviour
    {
        [SerializeField] UwbAvatarView avatarView;
        [SerializeField] RectTransform hpFill;
        [SerializeField] Image hpFillImage;
        [SerializeField] TMP_Text nameText;
        [SerializeField] TMP_Text numberText;
        [SerializeField] CanvasGroup group;
        [SerializeField] GameObject armorIcon;
        [SerializeField] GameObject buffIconRed;
        [SerializeField] GameObject buffIconBlue;

        [Tooltip("血条满格时填充条的宽度（画布单位）")]
        [SerializeField] float hpFullWidth = 110.5f;
        [Tooltip("填充条贴图左侧的投影留白（画布单位）")]
        [SerializeField] float hpLeftMargin = 3f;
        [SerializeField] float deadAlpha = 0.55f;

        public RectTransform Rect => (RectTransform)transform;
        public int Number { get; private set; } = int.MinValue;

        struct Snap
        {
            public RectTransform rt;
            public Vector2 pos;
            public Vector2 size;
            public TMP_Text text;
            public TextAlignmentOptions align;
        }

        const float CompactW = 112f;
        const float CompactH = 34f;

        Snap[] m_Base;
        Vector2 m_RootSize;
        float m_FullWidth;
        float m_LeftMargin;

        int m_Hp = int.MinValue;
        int m_MaxHp;
        string m_Name;
        Sprite m_Avatar;
        bool m_Dead;
        int m_Armor = -1;
        int m_Buff = -1;

        public void Apply(UwbHudPlayer player)
        {
            if (Number != player.number)
            {
                Number = player.number;
                numberText.text = player.number.ToString("D2");
            }

            if (m_Name != player.name)
            {
                m_Name = player.name;
                nameText.text = player.name;
            }

            if (m_Avatar != player.avatar)
            {
                m_Avatar = player.avatar;
                avatarView.SetSprite(player.avatar);
            }

            if (m_Hp != player.hp || m_MaxHp != player.maxHp)
            {
                m_Hp = player.hp;
                m_MaxHp = player.maxHp;
                ApplyHp(player.hp, player.maxHp);
            }

            int armor = player.armor > 0 ? 1 : 0;
            if (m_Armor != armor)
            {
                m_Armor = armor;
                if (armorIcon != null)
                    armorIcon.SetActive(armor > 0);
            }

            int buff = player.hasRedBuff ? 1 : (player.hasBlueBuff ? 2 : 0);
            if (m_Buff != buff)
            {
                m_Buff = buff;
                if (buffIconRed != null)
                    buffIconRed.SetActive(buff == 1);
                if (buffIconBlue != null)
                    buffIconBlue.SetActive(buff == 2);
            }

            SetLocationLostTip(player.locationLost && !player.IsDead);

            bool dead = player.IsDead;
            if (m_Dead != dead || group.alpha == 0f)
            {
                m_Dead = dead;
                group.alpha = dead ? deadAlpha : 1f;
            }
        }

        TMP_Text m_LostTip;

        // 定位暂失：标牌正上方的一行小字，没有设计图，沿用姓名字体，橙黄色醒目但不抢戏
        void SetLocationLostTip(bool lost)
        {
            if (m_LostTip == null)
            {
                if (!lost)
                    return;
                var go = new GameObject("LocationLostTip", typeof(RectTransform));
                go.transform.SetParent(transform, false);
                m_LostTip = go.AddComponent<TextMeshProUGUI>();
                m_LostTip.font = nameText.font;
                m_LostTip.fontSharedMaterial = nameText.fontSharedMaterial;
                m_LostTip.text = "定位暂失";
                m_LostTip.fontSize = 20f;
                m_LostTip.fontStyle = FontStyles.Bold;
                m_LostTip.color = new Color(1f, 0.78f, 0.2f, 1f);
                m_LostTip.alignment = TextAlignmentOptions.Center;
                m_LostTip.raycastTarget = false;
                m_LostTip.enableWordWrapping = false;
                m_LostTip.overflowMode = TextOverflowModes.Overflow;
                var rt = (RectTransform)go.transform;
                rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
                rt.pivot = new Vector2(0.5f, 0f);
                rt.sizeDelta = new Vector2(120f, 24f);
            }

            if (m_LostTip.gameObject.activeSelf != lost)
                m_LostTip.gameObject.SetActive(lost);
            if (lost)
                ((RectTransform)m_LostTip.transform).anchoredPosition = new Vector2(Rect.sizeDelta.x * 0.5f, 2f);
        }

        TMP_Text m_BuffGainTip;
        Coroutine m_BuffGainRoutine;

        /// <summary>标牌旁短显「获得增伤／回复」，上浮淡出；无设计图，自拟。</summary>
        public void ShowBuffGainTip(bool isRed)
        {
            if (nameText == null)
                return;
            if (m_BuffGainTip == null)
            {
                var go = new GameObject("BuffGainTip", typeof(RectTransform));
                go.transform.SetParent(transform, false);
                m_BuffGainTip = go.AddComponent<TextMeshProUGUI>();
                m_BuffGainTip.font = nameText.font;
                m_BuffGainTip.fontSharedMaterial = nameText.fontSharedMaterial;
                m_BuffGainTip.fontSize = 22f;
                m_BuffGainTip.fontStyle = FontStyles.Bold;
                m_BuffGainTip.alignment = TextAlignmentOptions.Center;
                m_BuffGainTip.raycastTarget = false;
                m_BuffGainTip.enableWordWrapping = false;
                m_BuffGainTip.overflowMode = TextOverflowModes.Overflow;
                var rt = (RectTransform)go.transform;
                rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
                rt.pivot = new Vector2(0.5f, 0f);
                rt.sizeDelta = new Vector2(140f, 28f);
            }

            m_BuffGainTip.text = isRed ? "获得增伤" : "获得回复";
            m_BuffGainTip.color = isRed
                ? new Color(1f, 0.4f, 0.35f, 1f)
                : new Color(0.4f, 0.8f, 1f, 1f);
            m_BuffGainTip.gameObject.SetActive(true);
            if (m_BuffGainRoutine != null)
                StopCoroutine(m_BuffGainRoutine);
            m_BuffGainRoutine = StartCoroutine(BuffGainTipRoutine());
        }

        IEnumerator BuffGainTipRoutine()
        {
            var rt = (RectTransform)m_BuffGainTip.transform;
            float x = Rect.sizeDelta.x * 0.5f;
            // 叠在「定位暂失」之上一点
            float y0 = 26f;
            float y1 = 56f;
            for (float t = 0f; t < 1.2f; t += Time.unscaledDeltaTime)
            {
                float u = Mathf.Clamp01(t / 1.2f);
                rt.anchoredPosition = new Vector2(x, Mathf.Lerp(y0, y1, u));
                Color c = m_BuffGainTip.color;
                c.a = u < 0.2f ? (u / 0.2f) : (u > 0.7f ? (1f - (u - 0.7f) / 0.3f) : 1f);
                m_BuffGainTip.color = c;
                yield return null;
            }
            m_BuffGainTip.gameObject.SetActive(false);
            m_BuffGainRoutine = null;
        }

        void ApplyHp(int hp, int maxHp)
        {
            float ratio = maxHp > 0 ? Mathf.Clamp01(hp / (float)maxHp) : 0f;
            bool show = ratio > 0.001f;
            if (hpFillImage.enabled != show)
                hpFillImage.enabled = show;
            if (!show)
                return;

            Vector2 size = hpFill.sizeDelta;
            size.x = (m_Base == null ? hpLeftMargin : m_LeftMargin) + (m_Base == null ? hpFullWidth : m_FullWidth) * ratio;
            hpFill.sizeDelta = size;
        }

        static readonly string[] ChildNames = { "Bg", "Border", "Name", "HpTrack", "HpFill", "Avatar", "Badge", "Number", "ArmorIcon", "BuffIcon_Red", "BuffIcon_Blue" };

        /// <summary>10/20 人档用完整标牌（头像、编号压头像下缘、姓名、血条）；40 人档只留姓名与血条。</summary>
        public void ApplyRosterDensity(UwbHudRosterMode mode)
        {
            if (m_Base == null)
            {
                m_Base = new Snap[ChildNames.Length];
                for (int i = 0; i < ChildNames.Length; i++)
                {
                    Transform t = transform.Find(ChildNames[i]);
                    if (t == null)
                        continue;
                    var rt = (RectTransform)t;
                    m_Base[i] = new Snap
                    {
                        rt = rt,
                        pos = rt.anchoredPosition,
                        size = rt.sizeDelta,
                        text = t.GetComponent<TMP_Text>(),
                    };
                    if (m_Base[i].text != null)
                        m_Base[i].align = m_Base[i].text.alignment;
                }

                m_RootSize = Rect.sizeDelta;
                m_FullWidth = hpFullWidth;
                m_LeftMargin = hpLeftMargin;
            }

            bool compact = mode == UwbHudRosterMode.Forty;
            for (int i = 0; i < m_Base.Length; i++)
            {
                Snap s = m_Base[i];
                if (s.rt == null)
                    continue;
                s.rt.anchoredPosition = s.pos;
                s.rt.sizeDelta = s.size;
                if (s.text != null)
                    s.text.alignment = s.align;
            }

            Rect.sizeDelta = m_RootSize;
            m_FullWidth = hpFullWidth;
            SetShown(5, !compact);
            SetShown(6, !compact);
            SetShown(7, !compact);

            if (compact)
            {
                Rect.sizeDelta = new Vector2(CompactW, CompactH);
                Place(0, 0f, 0f, CompactW, CompactH);
                Place(1, 0f, 0f, CompactW, CompactH);
                Place(2, 6f, 0f, CompactW - 12f, 22f);
                if (m_Base[2].text != null)
                    m_Base[2].text.alignment = TextAlignmentOptions.Center;
                float trackW = CompactW - 16f;
                Place(3, 8f, 22f, trackW, m_Base[3].size.y);
                Place(4, 8f - hpLeftMargin, 22f, m_Base[4].size.x, m_Base[4].size.y);
                Place(8, CompactW - 17f, 3f, 9f, 13f);
                Place(9, CompactW - 32f, 2f, 14f, 14f);
                Place(10, CompactW - 32f, 2f, 14f, 14f);
                m_FullWidth = trackW + (hpFullWidth - m_Base[3].size.x);
            }

            m_Hp = int.MinValue;
        }

        void SetShown(int i, bool shown)
        {
            if (m_Base[i].rt != null)
                m_Base[i].rt.gameObject.SetActive(shown);
        }

        // 局部坐标：左上角为原点，y 向下为正
        void Place(int i, float x, float y, float w, float h)
        {
            if (m_Base[i].rt == null)
                return;
            m_Base[i].rt.anchoredPosition = new Vector2(x, -y);
            m_Base[i].rt.sizeDelta = new Vector2(w, h);
        }
    }
}
