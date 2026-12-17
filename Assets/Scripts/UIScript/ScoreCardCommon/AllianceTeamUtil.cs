using System.Collections.Generic;
using LetsPiu.Common.Network.Model.ScoreCard;

namespace LetsPiu.UI.ScoreCardCommon
{
    /// <summary>联盟对战一支队伍的实时战况与名次。</summary>
    public sealed class AllianceTeamStanding
    {
        public int teamType;
        public int playerCount;
        public int aliveCount;
        public int kills;
        public int assists;
        public int deaths;
        public int damage;
        public bool wiped;
        public long wipeTime;
        /// <summary>从 1 起；同击杀同伤害并列同名次，后一名跳序。</summary>
        public int rank;
        /// <summary>预测胜率 0~100，见 <see cref="AllianceTeamUtil.ApplyWinRates"/>。</summary>
        public float winRate;
    }

    /// <summary>
    /// 联盟对战按 teamType（0 红、1 蓝、2 绿、3 紫、4 黄）区分队伍，不按 team1~teamN 序号。
    /// </summary>
    public static class AllianceTeamUtil
    {
        /// <summary>界面上的队伍顺序：红、蓝、绿、紫、黄（teamType 0、1、2、3、4）。</summary>
        public static readonly int[] DisplayOrder = { 0, 1, 2, 3, 4 };

        static readonly string[] s_TeamNames = { "红队", "蓝队", "绿队", "紫队", "黄队" };

        static readonly UnityEngine.Color[] s_TeamColors =
        {
            new UnityEngine.Color(0.93f, 0.25f, 0.25f),
            new UnityEngine.Color(0.25f, 0.55f, 1f),
            new UnityEngine.Color(0.25f, 0.8f, 0.4f),
            new UnityEngine.Color(0.65f, 0.4f, 0.95f),
            new UnityEngine.Color(0.97f, 0.8f, 0.2f),
        };

        /// <summary>队伍色（底栏圆角描边、3D 小人共用）：红、蓝、绿、紫、黄。</summary>
        public static UnityEngine.Color TeamColor(int teamType) =>
            s_TeamColors[UnityEngine.Mathf.Clamp(teamType, 0, s_TeamColors.Length - 1)];

        public static string TeamName(int teamType) =>
            teamType >= 0 && teamType < s_TeamNames.Length ? s_TeamNames[teamType] : $"队伍{teamType}";

        /// <summary>本场存在的队伍，按 <see cref="DisplayOrder"/> 排。</summary>
        public static List<int> TeamsInDisplayOrder(Dictionary<int, List<ScoreCardPlayer>> playersByTeam)
        {
            var teams = new List<int>();
            foreach (int t in DisplayOrder)
            {
                if (playersByTeam.ContainsKey(t)) teams.Add(t);
            }
            return teams;
        }

        /// <summary>
        /// 按名次排好的各队战况：未团灭队按 总击杀 → 有效总伤害 降序，两项都相同则并列；
        /// 团灭队排在其后，按全灭时间从晚到早。
        /// </summary>
        public static List<AllianceTeamStanding> BuildStandings(ScoreCardMatchData matchData)
        {
            var standings = new List<AllianceTeamStanding>();
            foreach (var pair in CollectPlayersByTeamType(matchData))
            {
                var s = new AllianceTeamStanding { teamType = pair.Key, playerCount = pair.Value.Count };
                foreach (var player in pair.Value)
                {
                    if (player == null) continue;
                    s.kills += player.killNum;
                    s.assists += player.assistNum;
                    s.damage += player.outputDamage;
                    if (!player.IsDead()) s.aliveCount++;
                    if (player.finishDeathsTime.HasValue && player.finishDeathsTime.Value > s.wipeTime)
                    {
                        s.wipeTime = player.finishDeathsTime.Value;
                    }
                }

                s.deaths = s.playerCount - s.aliveCount;
                s.wiped = s.playerCount > 0 && s.aliveCount == 0;
                standings.Add(s);
            }

            Rank(standings);
            return standings;
        }

        /// <summary>
        /// 未团灭的队（或同一时刻团灭的队）里存在总击杀相同的两队，即名次要靠有效总伤害二次比较（S6-3 / S8 特殊样式）。
        /// </summary>
        public static bool UsedDamageTiebreak(List<AllianceTeamStanding> standings)
        {
            for (int i = 0; i < standings.Count; i++)
            {
                for (int j = i + 1; j < standings.Count; j++)
                {
                    var a = standings[i];
                    var b = standings[j];
                    if (SameGroup(a, b) && a.kills == b.kills) return true;
                }
            }
            return false;
        }

        // 未团灭队与同一时刻团灭的队各自成组，组内才比击杀和伤害（策划「同时全灭处理」）。
        static bool SameGroup(AllianceTeamStanding a, AllianceTeamStanding b) =>
            a.wiped == b.wiped && (!a.wiped || a.wipeTime == b.wipeTime);

        static void Rank(List<AllianceTeamStanding> standings)
        {
            standings.Sort((a, b) =>
            {
                if (a.wiped != b.wiped) return a.wiped ? 1 : -1;
                if (a.wiped && a.wipeTime != b.wipeTime) return b.wipeTime.CompareTo(a.wipeTime);
                if (a.kills != b.kills) return b.kills.CompareTo(a.kills);
                if (a.damage != b.damage) return b.damage.CompareTo(a.damage);
                return a.teamType.CompareTo(b.teamType);
            });

            for (int i = 0; i < standings.Count; i++)
            {
                var s = standings[i];
                var prev = i > 0 ? standings[i - 1] : null;
                bool tied = prev != null && SameGroup(s, prev) && s.kills == prev.kills && s.damage == prev.damage;
                s.rank = tied ? prev.rank : i + 1;
            }
        }

        /// <summary>
        /// 策划「S4 胜率计算」：仅对仍有存活成员的队伍计算并归一化到 100%，团灭队 0%，只剩一队存活时该队 100%。
        /// 胜率分 = 0.65 × 存活人数/初始人数 + 0.35 × 队伍总击杀/max(1, 存活队中最高总击杀)。
        /// 后端 WIN_RATE 目前只算红蓝两队，联盟先由客户端按此计算。
        /// </summary>
        public static void ApplyWinRates(List<AllianceTeamStanding> standings)
        {
            int maxKills = 1;
            foreach (var s in standings)
            {
                if (s.aliveCount > 0) maxKills = System.Math.Max(maxKills, s.kills);
            }

            float total = 0f;
            foreach (var s in standings)
            {
                s.winRate = s.aliveCount > 0
                    ? 0.65f * s.aliveCount / s.playerCount + 0.35f * s.kills / maxKills
                    : 0f;
                total += s.winRate;
            }

            foreach (var s in standings)
            {
                s.winRate = total > 0f ? s.winRate / total * 100f : 0f;
            }
        }

        /// <summary>
        /// 按 teamType 分组，同队按马甲号排序。baseData 下发了 teamN.teamType 时以它为准（空队也会返回），
        /// 否则退回按玩家自身 teamType 分组。
        /// </summary>
        public static Dictionary<int, List<ScoreCardPlayer>> CollectPlayersByTeamType(ScoreCardMatchData matchData)
        {
            var result = new Dictionary<int, List<ScoreCardPlayer>>();
            if (matchData == null) return result;
            matchData.SyncTeamListAliases();

            var teamLists = new[] { matchData.team1List, matchData.team2List, matchData.team3List, matchData.team4List, matchData.team5List };
            bool hasTeamTypes = false;
            for (int i = 0; i < teamLists.Length; i++)
            {
                // UWB 数据类暂无 teamN.teamType，按 team1~team5 序号对应 teamType 0~4
                if (teamLists[i] == null || teamLists[i].Count == 0) continue;
                hasTeamTypes = true;
                result[i] = new List<ScoreCardPlayer>(teamLists[i]);
            }

            if (!hasTeamTypes && matchData.playerList != null)
            {
                foreach (var player in matchData.playerList)
                {
                    if (player == null || !int.TryParse(player.teamType, out int teamType)) continue;
                    if (!result.TryGetValue(teamType, out var list))
                    {
                        list = new List<ScoreCardPlayer>();
                        result[teamType] = list;
                    }

                    list.Add(player);
                }
            }

            foreach (var list in result.Values)
            {
                list.Sort(CompareByVest);
            }

            return result;
        }

        // 未绑马甲的排最后。
        static int CompareByVest(ScoreCardPlayer a, ScoreCardPlayer b)
        {
            int va = a != null && a.vestId > 0 ? a.vestId : int.MaxValue;
            int vb = b != null && b.vestId > 0 ? b.vestId : int.MaxValue;
            return va != vb ? va.CompareTo(vb) : (a?.id ?? 0).CompareTo(b?.id ?? 0);
        }
    }
}
