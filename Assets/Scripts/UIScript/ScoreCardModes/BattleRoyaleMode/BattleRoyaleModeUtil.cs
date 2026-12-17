using System.Collections.Generic;
using LetsPiu.Base.Localization;
using LetsPiu.Common.Network.Model.ScoreCard;

namespace LetsPiu.UI.ScoreCardCommon
{
    /// <summary>
    /// 大逃杀全员混战：服务端只有一个队伍「混战」，所有人都在 team1；按 id 排序得到固定的入场顺序。
    /// UWB 精简版：只保留顶栏用到的玩家列表、击杀王、名字和时间格式化。
    /// </summary>
    public static class BattleRoyaleModeUtil
    {
        public static List<ScoreCardPlayer> ResolvePlayers(ScoreCardMatchData matchData)
        {
            var result = CollectPlayers(matchData);
            result.Sort((a, b) => a.id.CompareTo(b.id));
            return result;
        }

        static List<ScoreCardPlayer> CollectPlayers(ScoreCardMatchData matchData)
        {
            var result = new List<ScoreCardPlayer>();
            if (matchData == null) return result;

            matchData.SyncTeamListAliases();
            if (matchData.playerList != null && matchData.playerList.Count > 0)
            {
                result.AddRange(matchData.playerList);
            }
            else
            {
                foreach (var (_, players) in matchData.GetNonEmptyTeams())
                {
                    if (players != null) result.AddRange(players);
                }
            }

            result.RemoveAll(p => p == null);
            return result;
        }

        /// <summary>击杀最多者，同击杀比有效伤害；全场无人击杀时返回 null。</summary>
        public static ScoreCardPlayer ResolveTopKiller(List<ScoreCardPlayer> players)
        {
            ScoreCardPlayer best = null;
            foreach (var p in players)
            {
                if (p.killNum <= 0) continue;
                if (best == null
                    || p.killNum > best.killNum
                    || (p.killNum == best.killNum && p.outputDamage > best.outputDamage))
                {
                    best = p;
                }
            }
            return best;
        }

        public static string DisplayName(ScoreCardPlayer player)
        {
            if (player == null) return "";
            return string.IsNullOrEmpty(player.customerName)
                ? LocalizationManager.S.GetText("200013", player.id)
                : player.customerName;
        }

        public static string FormatSeconds(int seconds)
        {
            if (seconds < 0) seconds = 0;
            return $"{seconds / 60:D2}:{seconds % 60:D2}";
        }
    }
}
