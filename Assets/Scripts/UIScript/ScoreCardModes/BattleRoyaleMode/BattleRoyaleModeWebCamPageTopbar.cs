using System.Collections.Generic;
using LetsPiu.Common.Network.Model.ScoreCard;
using TMPro;
using UnityEngine;

namespace LetsPiu.UI.ScoreCardCommon
{
    /// <summary>
    /// 大逃杀 1 号屏顶栏：中央剩余时间 + 下挂「存活 X/N」标签。
    /// <see cref="BattleRoyaleModeFightTopbar"/> 继承本类，中央页顶栏共用倒计时与存活人数。
    /// </summary>
    public class BattleRoyaleModeWebCamPageTopbar : ScoreCardTopBarBase
    {
        [SerializeField] protected TMP_Text timeText;
        [SerializeField] protected TMP_Text aliveText;
        [Tooltip("{0}=存活人数 {1}=参战人数")]
        [SerializeField] protected string aliveFormat = "存活：{0}/{1}";

        public override void ApplyMatchData(ScoreCardMatchData matchData)
        {
            if (matchData == null) return;

            var players = BattleRoyaleModeUtil.ResolvePlayers(matchData);
            if (aliveText != null)
            {
                aliveText.text = string.Format(aliveFormat, ScoreCardSurvivalUtil.CountSurvivors(players), players.Count);
            }

            if (timeText != null)
            {
                ScoreCardMatchCountdown.Attach(gameObject, timeText, matchData, ":");
            }

            ApplyPlayers(matchData, players);
        }

        protected virtual void ApplyPlayers(ScoreCardMatchData matchData, List<ScoreCardPlayer> players) { }
    }
}
