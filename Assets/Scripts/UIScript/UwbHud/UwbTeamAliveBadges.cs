using System.Collections.Generic;
using System.Text;
using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.UI.ScoreCardCommon;
using LetsPiu.UI.ScoreCardRuntime;
using TMPro;
using UnityEngine;

namespace LetsPiu.UI
{
    /// <summary>
    /// 底栏上方的队伍存活角标「红队 · 存活 N/M」。
    /// 红蓝对抗：红队贴红卡左上角、蓝队贴蓝卡右上角，按队色显示；
    /// 联盟对战：各队同一行居中，每段用各自队色（红蓝绿紫黄）。
    /// 无设计图，自拟样式，2026-12-10 定稿。
    /// </summary>
    public sealed class UwbTeamAliveBadges
    {
        const float FontSize = 13f;
        // 负值：把文字压进底栏背景框内（卡片上沿与背景框上沿之间约 21 个单位）
        const float Margin = -2f;
        const float LabelWidth = 520f;
        // 联盟：角标底边离卡片上沿的距离，和红蓝模式一样压进底栏边框内
        const float AllianceMargin = Margin;
        const float LabelHeight = 18f;

        TMP_Text m_Red;
        TMP_Text m_Blue;
        TMP_Text m_Alliance;

        /// <param name="mode">0 红蓝对抗，1 联盟，2 不显示（竞速靶场等）</param>
        public void Refresh(
            UwbPlayerCardItem[] redCards,
            UwbPlayerCardItem[] blueCards,
            IEnumerable<UwbHudPlayer> players,
            int mode,
            ScoreCardMatchData match)
        {
            // 联盟的每队标签只在联盟布局里显示，切到其他模式必须收掉
            HideTeamLabels();
            if (mode == 2)
            {
                SetActive(m_Red, false);
                SetActive(m_Blue, false);
                SetActive(m_Alliance, false);
                return;
            }

            if (!TryGetBounds(redCards, blueCards, out Rect redBox, out Rect blueBox, out Rect allBox, out Transform parent))
                return;

            if (mode == 0)
            {
                SetActive(m_Alliance, false);
                int redAlive = 0, redTotal = 0, blueAlive = 0, blueTotal = 0;
                foreach (UwbHudPlayer p in players)
                {
                    if (p.IsRed)
                    {
                        redTotal++;
                        if (!p.IsDead) redAlive++;
                    }
                    else
                    {
                        blueTotal++;
                        if (!p.IsDead) blueAlive++;
                    }
                }

                EnsureLabel(ref m_Red, parent, redCards, TextAlignmentOptions.BottomLeft);
                EnsureLabel(ref m_Blue, parent, blueCards, TextAlignmentOptions.BottomRight);
                Show(m_Red, redBox, true, "红队", redAlive, redTotal, AllianceTeamUtil.TeamColor(0));
                Show(m_Blue, blueBox, false, "蓝队", blueAlive, blueTotal, AllianceTeamUtil.TeamColor(1));
                return;
            }

        }

        // 联盟对战：每队一个小标签，贴在该队第一张卡的左上角上方
        sealed class TeamInfo
        {
            public int alive;
            public int total;
            public UwbPlayerCardItem firstCard;
            public TMP_Text label;
        }

        readonly TeamInfo[] m_Teams = new TeamInfo[8];

        public void BeginCollect()
        {
            for (int i = 0; i < m_Teams.Length; i++)
            {
                if (m_Teams[i] == null)
                    m_Teams[i] = new TeamInfo();
                m_Teams[i].alive = 0;
                m_Teams[i].total = 0;
                m_Teams[i].firstCard = null;
            }
        }

        /// <summary>按卡片顺序调用，每队第一次出现的卡片作为该队角标的锚点。</summary>
        public void Collect(int team, bool dead, UwbPlayerCardItem card)
        {
            team = Mathf.Clamp(team, 0, m_Teams.Length - 1);
            TeamInfo t = m_Teams[team];
            if (t == null)
                return;
            t.total++;
            if (!dead)
                t.alive++;
            if (t.firstCard == null)
                t.firstCard = card;
        }

        public void ApplyAlliance(Transform parent)
        {
            SetActive(m_Red, false);
            SetActive(m_Blue, false);
            SetActive(m_Alliance, false);
            if (parent == null)
                return;
            for (int team = 0; team < m_Teams.Length; team++)
            {
                TeamInfo t = m_Teams[team];
                if (t == null)
                    continue;
                if (t.total <= 0 || t.firstCard == null)
                {
                    SetActive(t.label, false);
                    continue;
                }

                EnsureLabel(ref t.label, parent, new[] { t.firstCard }, TextAlignmentOptions.BottomLeft);
                if (t.label == null)
                    continue;
                t.label.text = $"{AllianceTeamUtil.TeamName(team)} · 存活 {t.alive}/{t.total}";
                t.label.color = AllianceTeamUtil.TeamColor(team);

                t.firstCard.Rect.GetWorldCorners(s_Corners);
                Vector3 topLeft = parent.InverseTransformPoint(s_Corners[1]);
                var rt = (RectTransform)t.label.transform;
                rt.pivot = new Vector2(0f, 0f);
                rt.anchoredPosition = new Vector2(topLeft.x, topLeft.y + AllianceMargin);
                SetActive(t.label, true);
            }
        }

        public void Hide()
        {
            SetActive(m_Red, false);
            SetActive(m_Blue, false);
            SetActive(m_Alliance, false);
            HideTeamLabels();
        }

        void HideTeamLabels()
        {
            for (int i = 0; i < m_Teams.Length; i++)
            {
                if (m_Teams[i] != null)
                    SetActive(m_Teams[i].label, false);
            }
        }

        static void SetActive(TMP_Text t, bool on)
        {
            if (t != null && t.gameObject.activeSelf != on)
                t.gameObject.SetActive(on);
        }

        void Show(TMP_Text label, Rect box, bool leftAligned, string teamName, int alive, int total, Color color)
        {
            if (label == null)
                return;
            if (total <= 0)
            {
                SetActive(label, false);
                return;
            }

            label.text = $"{teamName} · 存活 {alive}/{total}";
            label.color = color;
            Place(label, box, leftAligned ? 0f : 1f);
            SetActive(label, true);
        }

        // box 是父节点本地坐标下的卡片包围盒；pivotX 0 贴左缘、1 贴右缘、0.5 居中，底边在包围盒上缘之上
        static void Place(TMP_Text label, Rect box, float pivotX)
        {
            var rt = (RectTransform)label.transform;
            rt.pivot = new Vector2(pivotX, 0f);
            float x = pivotX <= 0f ? box.xMin : (pivotX >= 1f ? box.xMax : box.center.x);
            rt.anchoredPosition = new Vector2(x, box.yMax + Margin);
            rt.SetAsLastSibling();
        }

        void EnsureLabel(ref TMP_Text label, Transform parent, UwbPlayerCardItem[] cards, TextAlignmentOptions align)
        {
            if (label != null)
            {
                if (label.transform.parent != parent)
                    label.transform.SetParent(parent, false);
                return;
            }

            var go = new GameObject("TeamAlive", typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(LabelWidth, LabelHeight);
            label = go.AddComponent<TextMeshProUGUI>();
            label.fontSize = FontSize;
            label.fontStyle = FontStyles.Bold;
            label.alignment = align;
            label.raycastTarget = false;
            label.enableWordWrapping = false;
            label.overflowMode = TextOverflowModes.Overflow;
            label.richText = true;

            TMP_Text src = FindFontSource(cards);
            if (src != null)
            {
                label.font = src.font;
                label.fontSharedMaterial = src.fontSharedMaterial;
            }
        }

        static TMP_Text FindFontSource(UwbPlayerCardItem[] cards)
        {
            if (cards == null)
                return null;
            for (int i = 0; i < cards.Length; i++)
            {
                if (cards[i] == null)
                    continue;
                TMP_Text t = cards[i].GetComponentInChildren<TMP_Text>(true);
                if (t != null)
                    return t;
            }

            return null;
        }

        // 用卡片世界四角换算到共同父节点的本地坐标，得到各队与全体包围盒
        static bool TryGetBounds(
            UwbPlayerCardItem[] redCards,
            UwbPlayerCardItem[] blueCards,
            out Rect redBox,
            out Rect blueBox,
            out Rect allBox,
            out Transform parent)
        {
            redBox = blueBox = allBox = default;
            parent = null;
            Transform p = FirstParent(redCards) ?? FirstParent(blueCards);
            if (p == null)
                return false;
            parent = p;

            bool hasRed = Accumulate(redCards, p, out redBox);
            bool hasBlue = Accumulate(blueCards, p, out blueBox);
            if (!hasRed && !hasBlue)
                return false;
            if (!hasRed)
                redBox = blueBox;
            if (!hasBlue)
                blueBox = redBox;
            float xMin = Mathf.Min(redBox.xMin, blueBox.xMin);
            float xMax = Mathf.Max(redBox.xMax, blueBox.xMax);
            float yMin = Mathf.Min(redBox.yMin, blueBox.yMin);
            float yMax = Mathf.Max(redBox.yMax, blueBox.yMax);
            allBox = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
            return true;
        }

        static Transform FirstParent(UwbPlayerCardItem[] cards)
        {
            if (cards == null)
                return null;
            for (int i = 0; i < cards.Length; i++)
            {
                if (cards[i] != null)
                    return cards[i].transform.parent;
            }

            return null;
        }

        static readonly Vector3[] s_Corners = new Vector3[4];

        static bool Accumulate(UwbPlayerCardItem[] cards, Transform parent, out Rect box)
        {
            box = default;
            if (cards == null)
                return false;
            bool any = false;
            float xMin = 0, xMax = 0, yMin = 0, yMax = 0;
            for (int i = 0; i < cards.Length; i++)
            {
                UwbPlayerCardItem c = cards[i];
                if (c == null || !c.gameObject.activeInHierarchy)
                    continue;
                c.Rect.GetWorldCorners(s_Corners);
                for (int k = 0; k < 4; k++)
                {
                    Vector3 lp = parent.InverseTransformPoint(s_Corners[k]);
                    if (!any)
                    {
                        xMin = xMax = lp.x;
                        yMin = yMax = lp.y;
                        any = true;
                    }
                    else
                    {
                        xMin = Mathf.Min(xMin, lp.x);
                        xMax = Mathf.Max(xMax, lp.x);
                        yMin = Mathf.Min(yMin, lp.y);
                        yMax = Mathf.Max(yMax, lp.y);
                    }
                }
            }

            if (any)
                box = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
            return any;
        }
    }
}
