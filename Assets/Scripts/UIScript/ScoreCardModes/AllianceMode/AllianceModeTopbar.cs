using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.UI;
using TMPro;
using UnityEngine;

namespace LetsPiu.UI.ScoreCardCommon
{
    /// <summary>
    /// 联盟对战顶栏：剩余时间 + 队伍名次条。UWB 无页面入场动画，直接显示。
    /// </summary>
    public class AllianceModeTopbar : ScoreCardTopBarBase
    {
        [SerializeField] TMP_Text m_TimeText;
        [SerializeField] AllianceTeamRankBar m_RankBar;
        [SerializeField] string m_TimeSeparator = ":";

        protected override void OnEnable()
        {
            base.OnEnable();
            if (m_RankBar != null)
                m_RankBar.SetKillEffects(true);
        }

        public override void ApplyMatchData(ScoreCardMatchData matchData)
        {
            if (matchData == null)
                return;

            if (m_TimeText != null)
                ScoreCardMatchCountdown.Attach(gameObject, m_TimeText, matchData, m_TimeSeparator);

            if (m_RankBar != null)
                m_RankBar.Apply(AllianceTeamUtil.BuildStandings(matchData));
        }
    }
}
