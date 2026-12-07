using System;
using DG.Tweening;
using LetsPiu.Base;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LetsPiu.UI.ScoreCardCommon
{
    /// <summary>
    /// 联盟对战队伍名次图标（一支队伍）：名次章 + 队伍图标 + 击杀数；第一名放大，团灭时换黑底并叠「已团灭」。
    /// 预制体按大号（第一名）尺寸搭建，非第一名整体缩到 <see cref="SmallScale"/>。
    /// </summary>
    public class AllianceTeamRankItem : MonoBehaviour
    {
        const float SmallScale = 0.8f;

        // 切图按设计图原样导出：红、绿队部件与名次 1、2 是大号尺寸，其余是小号尺寸，这里统一换算到大号。
        const float LargeFrameWidth = 296f;
        const int LargeNumberMax = 2;

        [Serializable]
        public struct TeamSprites
        {
            public int teamType;
            public Sprite frame;
            public Sprite ring;
            public Sprite disc;
            public Sprite icon;
            public Sprite rankBadge;
            public Sprite killBox;
        }

        [SerializeField] RectTransform m_Body;
        [SerializeField] Image m_Frame;
        [SerializeField] Image m_Ring;
        [SerializeField] Image m_Disc;
        [SerializeField] Image m_Icon;
        [SerializeField] Image m_RankBadge;
        [SerializeField] Image m_RankNumber;
        [SerializeField] Image m_KillBox;
        [SerializeField] TMP_Text m_KillText;
        [Tooltip("特殊样式（同击杀比伤害）时击杀框下方的伤害框，底图跟击杀框一致")]
        [SerializeField] Image m_DamageBox;
        [SerializeField] TMP_Text m_DamageText;
        [SerializeField] Image m_WipeMask;

        [SerializeField] TeamSprites[] m_TeamSprites;
        [Tooltip("团灭用的黑色外框 / 圆环 / 名次章 / 击杀框")]
        [SerializeField] TeamSprites m_WipedSprites;
        [Tooltip("名次数字 1~5")]
        [SerializeField] Sprite[] m_RankNumbers;

        [SerializeField] string m_KillFormat = "击杀：{0}";
        [SerializeField] string m_DamageFormat = "伤害：{0}";

        [Header("击杀框特效（沿用歼灭顶栏，运行时按队伍色着色）")]
        [Tooltip("击杀框背后常驻的光晕")]
        [SerializeField] GameObject m_KillGlow;
        [Tooltip("顶栏入场时击杀框上爆一次的光")]
        [SerializeField] GameObject m_KillBurst;
        [Tooltip("击杀数字的独立画布，排在特效之上")]
        [SerializeField] Canvas m_KillTextCanvas;
        [Tooltip("特效颜色亮度上限。场景全局光晕阈值为 1，压在阈值以下这些特效就不触发光晕")]
        [SerializeField] float m_MaxEffectIntensity = 0.8f;

        // 取自 teamrank-kill box-* 描边的颜色，按 teamType 索引：0 红 1 蓝 2 绿 3 紫 4 黄。
        static readonly Color[] s_TeamColors =
        {
            new Color(1f, 0.17f, 0.18f),
            new Color(0.13f, 0.51f, 1f),
            new Color(0.13f, 1f, 0.52f),
            new Color(0.59f, 0.13f, 1f),
            new Color(1f, 0.72f, 0.03f),
        };

        static readonly int[] s_TintColorIds =
        {
            Shader.PropertyToID("_MT_Color"),
            Shader.PropertyToID("_Color01"),
            Shader.PropertyToID("_Color02"),
            Shader.PropertyToID("_Color03"),
        };

        public int TeamType { get; private set; } = -1;

        const float ResizeSeconds = 0.3f;
        const float KillPunchSeconds = 0.3f;

        Vector2 m_BaseSize;
        int m_LastKills = int.MinValue;
        string m_LastVisualKey;
        bool m_Wiped;
        bool m_EffectsOn;
        int m_TintedTeam = -1;
        MaterialPropertyBlock m_Block;
        readonly System.Collections.Generic.Dictionary<ParticleSystem, ParticleSystem.MinMaxGradient[]> m_OriginalParticleColors =
            new System.Collections.Generic.Dictionary<ParticleSystem, ParticleSystem.MinMaxGradient[]>();

        Vector2 BaseSize
        {
            get
            {
                if (m_BaseSize == Vector2.zero) m_BaseSize = ((RectTransform)transform).sizeDelta;
                return m_BaseSize;
            }
        }

        /// <summary>该图标在名次条里占的宽度（第一名为大号）。</summary>
        public float WidthFor(bool large) => BaseSize.x * (large ? 1f : SmallScale);

        /// <param name="animate">false 时直接定格（首次出现）；true 时大小变化平滑过渡、击杀数增加时跳动。</param>
        /// <param name="showDamage">特殊样式：击杀框下再显示队伍有效总伤害。</param>
        public void Apply(AllianceTeamStanding standing, bool large, bool animate = true, bool showDamage = false)
        {
            m_DamageBox.SafeSetActive(showDamage);
            if (showDamage && m_DamageText != null)
            {
                m_DamageText.text = string.Format(m_DamageFormat, FormatDamage(standing.damage));
            }

            if (m_KillText != null && m_LastKills != standing.kills)
            {
                bool increased = m_LastKills != int.MinValue && standing.kills > m_LastKills;
                m_LastKills = standing.kills;
                m_KillText.text = string.Format(m_KillFormat, standing.kills);
                if (animate && increased)
                {
                    var t = m_KillText.transform;
                    t.DOKill(true);
                    t.DOPunchScale(Vector3.one * 0.35f, KillPunchSeconds, 6, 0.5f);
                }
            }

            string visualKey = $"{standing.teamType}|{standing.rank}|{standing.wiped}|{large}";
            if (visualKey == m_LastVisualKey) return;
            m_LastVisualKey = visualKey;

            TeamType = standing.teamType;
            var sprites = ResolveSprites(standing.teamType);
            bool wiped = standing.wiped;

            var frame = wiped ? m_WipedSprites.frame : sprites.frame;
            float factor = frame != null ? LargeFrameWidth / frame.rect.width : 1f;
            SetSprite(m_Frame, frame, factor);
            SetSprite(m_Ring, wiped ? m_WipedSprites.ring : sprites.ring, factor);
            SetSprite(m_Disc, sprites.disc, factor);
            SetSprite(m_Icon, sprites.icon, factor);
            SetSprite(m_RankBadge, wiped ? m_WipedSprites.rankBadge : sprites.rankBadge, factor);
            SetSprite(m_KillBox, wiped ? m_WipedSprites.killBox : sprites.killBox, factor);
            SetSprite(m_DamageBox, wiped ? m_WipedSprites.killBox : sprites.killBox, factor);
            SetSprite(m_WipeMask, m_WipeMask != null ? m_WipeMask.sprite : null, factor);

            m_Disc.SafeSetActive(!wiped);
            m_Icon.SafeSetActive(!wiped);
            m_RankBadge.SafeSetActive(!wiped);
            m_WipeMask.SafeSetActive(wiped);
            m_Wiped = wiped;
            RefreshKillEffects(false);

            if (m_RankNumber != null && m_RankNumbers != null && m_RankNumbers.Length > 0)
            {
                int number = Mathf.Clamp(standing.rank, 1, m_RankNumbers.Length);
                SetSprite(m_RankNumber, m_RankNumbers[number - 1], number > LargeNumberMax ? 1f / SmallScale : 1f);
            }

            float scale = large ? 1f : SmallScale;
            ((RectTransform)transform).sizeDelta = BaseSize * scale;
            if (m_Body == null) return;

            m_Body.DOKill();
            var target = new Vector3(scale, scale, 1f);
            if (animate) m_Body.DOScale(target, ResizeSeconds).SetEase(Ease.OutBack);
            else m_Body.localScale = target;
        }

        /// <summary>
        /// 打开 / 关闭击杀框特效。由名次条在顶栏入场完成后统一打开（粒子不受 CanvasGroup 透明度影响，不能提前显示）。
        /// 打开时先爆一次光，之后常驻光晕；团灭队不显示。
        /// </summary>
        public void SetKillEffects(bool on)
        {
            m_EffectsOn = on;
            RefreshKillEffects(on);
        }

        void RefreshKillEffects(bool burst)
        {
            bool show = m_EffectsOn && !m_Wiped && TeamType >= 0 && TeamType < s_TeamColors.Length;
            if (!show)
            {
                m_KillGlow.SafeSetActive(false);
                m_KillBurst.SafeSetActive(false);
                return;
            }

            if (m_TintedTeam != TeamType)
            {
                m_TintedTeam = TeamType;
                Tint(m_KillGlow, s_TeamColors[TeamType]);
                Tint(m_KillBurst, s_TeamColors[TeamType]);
            }

            ApplyEffectSorting();
            if (burst)
            {
                m_KillBurst.SafeSetActive(false);
                m_KillBurst.SafeSetActive(true);
            }
            m_KillGlow.SafeSetActive(true);
        }

        // 特效排在所在画布之上，击杀数字的画布再排在特效之上。
        void ApplyEffectSorting()
        {
            var canvas = transform.parent != null ? transform.parent.GetComponentInParent<Canvas>() : null;
            while (canvas != null && !canvas.isRootCanvas && !canvas.overrideSorting)
            {
                canvas = canvas.transform.parent.GetComponentInParent<Canvas>();
            }
            if (canvas == null) return;

            int top = EffectUtility.SetEffectOrder(m_KillGlow, canvas.sortingOrder + 1, new System.Collections.Generic.List<Renderer>());
            top = EffectUtility.SetEffectOrder(m_KillBurst, top + 1, new System.Collections.Generic.List<Renderer>());
            if (m_KillTextCanvas == null) return;
            m_KillTextCanvas.overrideSorting = true;
            m_KillTextCanvas.sortingLayerID = canvas.sortingLayerID;
            m_KillTextCanvas.sortingOrder = top + 1;
        }

        // 原特效是红 / 蓝色：每个颜色保留偏白程度，只把色相换成队伍色；白色部分保持白色。
        // 原特效的 HDR 亮度很高，再统一压到 m_MaxEffectIntensity 以下，避免被全局光晕放大成一片白。
        void Tint(GameObject root, Color team)
        {
            if (root == null) return;
            if (m_Block == null) m_Block = new MaterialPropertyBlock();

            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                var mat = r.sharedMaterial;
                if (mat == null) continue;
                m_Block.Clear();
                foreach (int id in s_TintColorIds)
                {
                    if (mat.HasProperty(id)) m_Block.SetColor(id, Recolor(mat.GetColor(id), team));
                }
                r.SetPropertyBlock(m_Block);
            }

            foreach (var ps in root.GetComponentsInChildren<ParticleSystem>(true))
            {
                var main = ps.main;
                var col = ps.colorOverLifetime;
                if (!m_OriginalParticleColors.TryGetValue(ps, out var original))
                {
                    original = new[] { main.startColor, col.color };
                    m_OriginalParticleColors[ps] = original;
                }
                main.startColor = Recolor(original[0], team);
                if (col.enabled) col.color = Recolor(original[1], team);
            }
        }

        Color Recolor(Color c, Color team)
        {
            float max = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
            if (max <= 0f) return c;
            float whiteness = Mathf.Min(c.r, Mathf.Min(c.g, c.b)) / max;
            var tinted = Color.Lerp(team, Color.white, whiteness) * Mathf.Min(max, m_MaxEffectIntensity);
            tinted.a = c.a;
            return tinted;
        }

        ParticleSystem.MinMaxGradient Recolor(ParticleSystem.MinMaxGradient g, Color team)
        {
            switch (g.mode)
            {
                case ParticleSystemGradientMode.Color:
                    return new ParticleSystem.MinMaxGradient(Recolor(g.color, team));
                case ParticleSystemGradientMode.TwoColors:
                    return new ParticleSystem.MinMaxGradient(Recolor(g.colorMin, team), Recolor(g.colorMax, team));
                case ParticleSystemGradientMode.Gradient:
                    return new ParticleSystem.MinMaxGradient(Recolor(g.gradient, team));
                case ParticleSystemGradientMode.TwoGradients:
                    return new ParticleSystem.MinMaxGradient(Recolor(g.gradientMin, team), Recolor(g.gradientMax, team));
                default:
                    return g;
            }
        }

        Gradient Recolor(Gradient g, Color team)
        {
            var keys = g.colorKeys;
            for (int i = 0; i < keys.Length; i++) keys[i].color = Recolor(keys[i].color, team);
            var result = new Gradient { mode = g.mode };
            result.SetKeys(keys, g.alphaKeys);
            return result;
        }

        TeamSprites ResolveSprites(int teamType)
        {
            if (m_TeamSprites != null)
            {
                foreach (var s in m_TeamSprites)
                {
                    if (s.teamType == teamType) return s;
                }
            }

            return m_TeamSprites != null && m_TeamSprites.Length > 0 ? m_TeamSprites[0] : default;
        }

        // 千以上按 K 显示并保留一位小数，避免靠伤害分名次的两队显示成同一个数。
        static string FormatDamage(int damage) =>
            damage >= 1000 ? $"{damage / 1000f:0.#}K" : damage.ToString();

        static void SetSprite(Image image, Sprite sprite, float factor)
        {
            if (image == null || sprite == null) return;
            image.sprite = sprite;
            image.SetNativeSize();
            image.rectTransform.sizeDelta *= factor;
        }
    }
}
