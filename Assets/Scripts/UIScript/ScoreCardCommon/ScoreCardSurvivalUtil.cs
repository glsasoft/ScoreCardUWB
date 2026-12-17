using System;
using System.Collections.Generic;
using System.Globalization;
using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.UI;

namespace LetsPiu.UI.ScoreCardCommon
{
    /// <summary>UWB 精简版：战斗顶栏只需要实时存活计数。</summary>
    public static class ScoreCardSurvivalUtil
    {
        public static int CountSurvivors(IList<ScoreCardPlayer> players)
        {
            if (players == null)
                return 0;
            int count = 0;
            for (int i = 0; i < players.Count; i++)
            {
                if (players[i] != null && players[i].IsAlive())
                    count++;
            }
            return count;
        }

        public static void ResolveRedBlueSurvivors(
            ScoreCardMatchData match, out int redSurvivors, out int blueSurvivors)
        {
            redSurvivors = 0;
            blueSurvivors = 0;
            if (match == null)
                return;
            match.SyncTeamListAliases();
            redSurvivors = CountSurvivors(match.team1List ?? match.redTeamList);
            blueSurvivors = CountSurvivors(match.team2List ?? match.blueTeamList);
        }

        public static long ResolveMatchStartTimeMs(ScoreCardMatchData match)
        {
            if (match == null)
                return 0;
            if (match.startTime > 0)
                return match.startTime;
            if (!string.IsNullOrWhiteSpace(match.beginTime)
                && DateTime.TryParse(match.beginTime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                return new DateTimeOffset(dt).ToUnixTimeMilliseconds();
            return 0;
        }

        /// <summary>实战起点 = beginTime + S3 倒计时偏移；无法解析时返回 0。</summary>
        public static long ResolveCombatStartTimeMs(ScoreCardMatchData match)
        {
            long beginMs = ResolveMatchStartTimeMs(match);
            return beginMs > 0 ? beginMs + ScoreCardMatchCountdown.BeginTimeOffsetSec * 1000L : 0;
        }

        /// <summary>预设对战时长（秒）：matchDuration 优先，其次 time，单位为分钟。</summary>
        public static int ResolveMatchDurationSec(ScoreCardMatchData match)
        {
            if (match == null)
                return 0;
            int min = match.matchDuration > 0 ? match.matchDuration : match.time;
            return min > 0 ? min * 60 : 0;
        }

        public static bool IsDeadAtRelativeSecond(ScoreCardPlayer player, int relativeSecond, long startTimeMs)
        {
            if (player == null || !player.finishDeathsTime.HasValue || startTimeMs <= 0)
                return false;
            if (relativeSecond < 0)
                relativeSecond = 0;
            return player.finishDeathsTime.Value <= startTimeMs + (long)relativeSecond * 1000L;
        }

        public static int ToServerSecond(int combatSecond)
        {
            if (combatSecond < 0)
                combatSecond = 0;
            return combatSecond + ScoreCardMatchCountdown.BeginTimeOffsetSec;
        }
    }
}
