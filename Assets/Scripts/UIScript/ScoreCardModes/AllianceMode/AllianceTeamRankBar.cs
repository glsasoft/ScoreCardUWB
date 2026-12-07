using System.Collections.Generic;
using DG.Tweening;
using UnityEngine;
using UnityEngine.UI;

namespace LetsPiu.UI.ScoreCardCommon
{
    /// <summary>
    /// 联盟对战队伍名次条：按名次从左到右排列各队 <see cref="AllianceTeamRankItem"/>，排序随战况实时变化；
    /// 名次为 1 的队（并列第一时都算）放大显示。每支队固定用同一个图标，名次变化时滑动到新位置。
    /// 间距与对齐方式（左对齐 / 居中）沿用同节点 HorizontalLayoutGroup 的设置，运行时由本组件接管排布。
    /// </summary>
    public class AllianceTeamRankBar : MonoBehaviour
    {
        [SerializeField] AllianceTeamRankItem m_ItemTemplate;
        [SerializeField] float m_MoveSeconds = 0.35f;

        readonly Dictionary<int, AllianceTeamRankItem> m_ItemsByTeam = new Dictionary<int, AllianceTeamRankItem>();
        readonly List<AllianceTeamRankItem> m_Free = new List<AllianceTeamRankItem>();
        float m_Spacing;
        bool m_Center;
        bool m_Initialized;
        bool m_KillEffectsOn;

        /// <summary>顶栏入场完成后打开各队击杀框特效，入场前关闭；之后新出现的队伍直接打开。</summary>
        public void SetKillEffects(bool on)
        {
            m_KillEffectsOn = on;
            foreach (var item in m_ItemsByTeam.Values) item.SetKillEffects(on);
        }

        void EnsureInitialized()
        {
            if (m_Initialized) return;
            m_Initialized = true;

            var layout = GetComponent<HorizontalLayoutGroup>();
            if (layout != null)
            {
                m_Spacing = layout.spacing;
                m_Center = layout.childAlignment == TextAnchor.UpperCenter;
                layout.enabled = false;
            }

            if (m_ItemTemplate != null)
            {
                m_ItemTemplate.gameObject.SetActive(false);
                m_Free.Add(m_ItemTemplate);
            }
        }

        public void Apply(List<AllianceTeamStanding> standings, bool showDamage = false)
        {
            if (m_ItemTemplate == null || standings == null) return;
            EnsureInitialized();

            var present = new HashSet<int>();
            foreach (var s in standings) present.Add(s.teamType);
            var gone = new List<int>();
            foreach (var pair in m_ItemsByTeam)
            {
                if (present.Contains(pair.Key)) continue;
                pair.Value.SetKillEffects(false);
                pair.Value.gameObject.SetActive(false);
                m_Free.Add(pair.Value);
                gone.Add(pair.Key);
            }

            foreach (var teamType in gone) m_ItemsByTeam.Remove(teamType);

            float total = 0f;
            for (int i = 0; i < standings.Count; i++)
            {
                total += m_ItemTemplate.WidthFor(standings[i].rank == 1);
                if (i > 0) total += m_Spacing;
            }

            float x = m_Center ? (((RectTransform)transform).rect.width - total) * 0.5f : 0f;
            foreach (var s in standings)
            {
                bool large = s.rank == 1;
                bool isNew = !m_ItemsByTeam.TryGetValue(s.teamType, out var item);
                if (isNew)
                {
                    item = Rent();
                    m_ItemsByTeam[s.teamType] = item;
                }

                item.Apply(s, large, animate: !isNew, showDamage);
                if (isNew) item.SetKillEffects(m_KillEffectsOn);

                var rt = (RectTransform)item.transform;
                var target = new Vector2(x, 0f);
                rt.DOKill();
                if (isNew) rt.anchoredPosition = target;
                else rt.DOAnchorPos(target, m_MoveSeconds).SetEase(Ease.OutCubic);

                x += item.WidthFor(large) + m_Spacing;
            }
        }

        AllianceTeamRankItem Rent()
        {
            AllianceTeamRankItem item;
            if (m_Free.Count > 0)
            {
                item = m_Free[m_Free.Count - 1];
                m_Free.RemoveAt(m_Free.Count - 1);
            }
            else
            {
                item = Instantiate(m_ItemTemplate, transform);
            }

            var rt = (RectTransform)item.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            item.gameObject.SetActive(true);
            return item;
        }
    }
}
