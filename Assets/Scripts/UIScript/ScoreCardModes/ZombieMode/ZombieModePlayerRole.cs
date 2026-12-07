using System.Collections.Generic;
using LetsPiu.Common.Network.Model.ScoreCard;

namespace LetsPiu.UI.ScoreCardCommon
{
    public enum ZombieModePlayerRole
    {
        Unknown,
        Human,
        Savior,
        SubZombie,
        MotherZombie,
    }

    /// <summary>
    /// 生化模式玩家身份判定。人类 teamType=0，丧尸 teamType=1；
    /// initTeam 表示初始阵营，current teamType 表示当前阵营。
    /// </summary>
    public static class ZombieModePlayerRoleUtil
    {
        const string HumanTeamType = "0";
        const string ZombieTeamType = "1";
        const int MatchInProgress = 1;

        /// <summary>
        /// 进行中或已结束（结算/MVP）都按 teamType 判身份；未开赛不强制身份底。
        /// </summary>
        const int MatchEnded = 4;

        public static bool IsSaviorPhase(int humanAliveCount) => humanAliveCount <= 2;

        public static int CountHumanSurvivors(ScoreCardMatchData matchData)
        {
            if (matchData == null) return 0;

            matchData.SyncTeamListAliases();
            return ScoreCardSurvivalUtil.CountSurvivors(matchData.redTeamList);
        }

        /// <summary>
        /// 生化 S4 槽位填充列表：槽位与 vestId 不对应，按背心编号升序后从左到右、再从上到下填入。
        /// </summary>
        public static List<ScoreCardPlayer> CollectPlayersSortedByVestId(ScoreCardMatchData matchData)
        {
            var result = new List<ScoreCardPlayer>();
            if (matchData == null)
            {
                return result;
            }

            matchData.SyncTeamListAliases();
            AppendPlayers(result, matchData.playerList);
            if (result.Count == 0)
            {
                AppendPlayers(result, matchData.redTeamList);
                AppendPlayers(result, matchData.blueTeamList);
            }

            result.Sort((a, b) => a.vestId.CompareTo(b.vestId));
            return result;
        }

        static void AppendPlayers(List<ScoreCardPlayer> target, List<ScoreCardPlayer> source)
        {
            if (source == null)
            {
                return;
            }

            for (int i = 0; i < source.Count; i++)
            {
                var player = source[i];
                if (player == null)
                {
                    continue;
                }

                bool exists = false;
                for (int j = 0; j < target.Count; j++)
                {
                    if (target[j] != null && target[j].id == player.id)
                    {
                        exists = true;
                        break;
                    }
                }

                if (!exists)
                {
                    target.Add(player);
                }
            }
        }

        public static ZombieModePlayerRole Resolve(
            ScoreCardPlayer player,
            bool isSaviorPhase,
            ScoreCardMatchData matchData)
        {
            if (player == null)
            {
                return ZombieModePlayerRole.Unknown;
            }

            if (matchData == null
                || (matchData.playStatus != MatchInProgress && matchData.playStatus != MatchEnded))
            {
                return ZombieModePlayerRole.Unknown;
            }

            string initTeam = ResolveInitTeam(player);
            string currentTeam = player.teamType ?? initTeam;

            if (currentTeam == ZombieTeamType)
            {
                return initTeam == ZombieTeamType
                    ? ZombieModePlayerRole.MotherZombie
                    : ZombieModePlayerRole.SubZombie;
            }

            if (currentTeam == HumanTeamType)
            {
                return isSaviorPhase && player.IsAlive()
                    ? ZombieModePlayerRole.Savior
                    : ZombieModePlayerRole.Human;
            }

            return ZombieModePlayerRole.Unknown;
        }

        static string ResolveInitTeam(ScoreCardPlayer player)
        {
            if (!string.IsNullOrEmpty(player.initTeam))
            {
                return player.initTeam;
            }

            if (player.initTeamType.HasValue)
            {
                return player.initTeamType.Value.ToString();
            }

            return player.teamType ?? HumanTeamType;
        }
    }
}
