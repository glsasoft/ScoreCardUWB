using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.UI;
using TMPro;
using UnityEngine;

namespace LetsPiu.UI.ScoreCardCommon
{
    /// <summary>
    /// UWB 精简版竞速顶栏：显示当前选手与倒计时，完整 rangeStatus 逻辑后续补齐。
    /// </summary>
    public class SpeedShootingFightTopbar : ScoreCardTopBarBase
    {
        [SerializeField] TMP_Text timeText;
        [SerializeField] TMP_Text playerNameText;

        public override void ApplyMatchData(ScoreCardMatchData matchData)
        {
            if (matchData == null)
                return;

            if (timeText != null)
                ScoreCardMatchCountdown.Attach(gameObject, timeText, matchData, ":");

            if (playerNameText == null)
                return;

            var player = ResolveDisplayPlayer(matchData);
            playerNameText.text = player != null
                ? (string.IsNullOrEmpty(player.customerName) ? ("#" + player.id) : player.customerName)
                : string.Empty;
        }

        static ScoreCardPlayer ResolveDisplayPlayer(ScoreCardMatchData match)
        {
            match.SyncTeamListAliases();
            var list = match.team1List ?? match.redTeamList ?? match.playerList;
            if (list == null || list.Count == 0)
                return null;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && list[i].IsAlive())
                    return list[i];
            }
            return list[0];
        }
    }
}
