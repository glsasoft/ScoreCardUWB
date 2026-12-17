using System.Collections.Generic;
using LetsPiu.Common.Network.Model.ScoreCard;

namespace LetsPiu.UI.ScoreCardRuntime
{
    public enum ScoreCardTopMetric
    {
        Score,
        Survive,
    }

    public sealed class ScoreCardModeProfile
    {
        public readonly string modeType;
        public readonly string modeDisplayName;
        public readonly ScoreCardTopMetric topMetric;
        public readonly string taskTitle;
        public readonly string taskBody;
        public readonly string victoryCondition;

        public ScoreCardModeProfile(
            string modeType,
            string modeDisplayName,
            ScoreCardTopMetric topMetric,
            string taskTitle,
            string taskBody,
            string victoryCondition)
        {
            this.modeType = modeType;
            this.modeDisplayName = modeDisplayName;
            this.topMetric = topMetric;
            this.taskTitle = taskTitle;
            this.taskBody = taskBody;
            this.victoryCondition = victoryCondition;
        }
    }

    /// <summary>
    /// 比分牌模式注册表。带 modeType 的消息才 SetCurrentMode；不带则沿用上一模式。
    /// </summary>
    public static class ScoreCardModeRegistry
    {
        static readonly Dictionary<string, ScoreCardModeProfile> s_Map =
            new Dictionary<string, ScoreCardModeProfile>();

        static ScoreCardModeProfile s_Current;

        static ScoreCardModeRegistry()
        {
            const string ScoreVictory =
                "命中与击杀可获取积分。游戏结束时，团队积分较高的一方胜利。若双方积分相同，则判定平局。";
            s_Map[ScoreCardGameMode.Score] = new ScoreCardModeProfile(
                ScoreCardGameMode.Score, "荣耀积分", ScoreCardTopMetric.Score,
                "任务说明", "积分战斗得分，为团队扩大积分优势", ScoreVictory);
            s_Map[ScoreCardGameMode.Annihilation] = new ScoreCardModeProfile(
                ScoreCardGameMode.Annihilation, "歼灭模式", ScoreCardTopMetric.Survive,
                "任务说明", "消灭对方全部队员，保留我方更多存活",
                "率先淘汰敌方全部成员的一方胜利。时间结束双方均未团灭时，比较双方存活人数，存活人数多的队伍获胜。");
            s_Map[ScoreCardGameMode.SuperCaptain] = new ScoreCardModeProfile(
                ScoreCardGameMode.SuperCaptain, "超级队长", ScoreCardTopMetric.Score,
                "任务说明", "保护己方队长，击倒对方队长",
                "游戏结束时，队长击杀数较多的队伍将胜利。若击杀数相同则队长伤害较高的队伍胜利。");
            s_Map[ScoreCardGameMode.Alliance] = new ScoreCardModeProfile(
                ScoreCardGameMode.Alliance, "联盟对战", ScoreCardTopMetric.Survive,
                "任务说明", "多队混战，按存活与击杀争夺排名",
                "击杀敌方目标，最后存活的队伍直接胜利。时间结束仍有多队存活时，先比击杀数，同分再比有效伤害。");
            s_Map[ScoreCardGameMode.Zombie] = new ScoreCardModeProfile(
                ScoreCardGameMode.Zombie, "生化模式", ScoreCardTopMetric.Survive,
                "任务说明", "人类坚守至终局，或感染体完成转化",
                "人类胜利条件——存活到时间结束，或消灭全部丧尸。最后两名人类将成为救世者。\n丧尸胜利条件——歼灭全部人类，使其感染为丧尸。");
            s_Map[ScoreCardGameMode.BattleRoyale] = new ScoreCardModeProfile(
                ScoreCardGameMode.BattleRoyale, "大逃杀", ScoreCardTopMetric.Score,
                "任务说明", "淘汰其他玩家，坚持到最后一人。",
                "只剩一人立即获胜；8分钟到时多人存活，先比击杀数，再比有效伤害。");
            s_Map[ScoreCardGameMode.Fire] = new ScoreCardModeProfile(
                ScoreCardGameMode.Fire, "火力积分", ScoreCardTopMetric.Score,
                "任务说明", "火力输出得分，为团队扩大积分优势",
                "命中与击杀可获取积分。任一方团灭即结束比赛，最终按团队积分判定胜负。积分较高者胜，积分相同则平局。");
            s_Map[ScoreCardGameMode.Defense] = new ScoreCardModeProfile(
                ScoreCardGameMode.Defense, "攻防积分", ScoreCardTopMetric.Score,
                "任务说明", "攻防对抗得分，为团队扩大积分优势", ScoreVictory);
            s_Map[ScoreCardGameMode.SpeedShooting] = new ScoreCardModeProfile(
                ScoreCardGameMode.SpeedShooting, "竞速靶场", ScoreCardTopMetric.Score,
                "任务说明", "依次上场打靶，比速度与连击",
                "在时间限制内，击灭全部目标即挑战成功。成功玩家中，最终成绩用时最短者获胜。");
        }

        public static ScoreCardModeProfile Get(string modeType)
        {
            if (!string.IsNullOrEmpty(modeType) && s_Map.TryGetValue(modeType, out var profile))
                return profile;
            return s_Map[ScoreCardGameMode.Score];
        }

        public static ScoreCardModeProfile Current => s_Current ?? s_Map[ScoreCardGameMode.Score];

        public static void SetCurrentMode(string modeType)
        {
            bool wasBattleRoyale = s_Current != null && s_Current.modeType == ScoreCardGameMode.BattleRoyale;
            s_Current = Get(modeType);
            LetsPiu.Character.VenueTargetLights.CurrentModeType = s_Current.modeType;

            // 大逃杀全员混战都在红队；进出该模式时把标签和场上小人的队别一起切换
            bool battleRoyale = s_Current.modeType == ScoreCardGameMode.BattleRoyale;
            if (battleRoyale == wasBattleRoyale)
                return;
            LetsPiu.Character.Uwb.UwbTagRegistry.ForcedTeam = battleRoyale ? 1 : (int?)null;
            LetsPiu.Character.Uwb.UwbRuntime.Current?.NormalizeMockTagTeamsEven();
        }

        /// <summary>火力/攻防暂无专属顶栏时回退到积分顶栏，只换模式名。</summary>
        public static bool SharesScoreTopBar(string modeType)
        {
            return modeType == ScoreCardGameMode.Score
                   || modeType == ScoreCardGameMode.Fire
                   || modeType == ScoreCardGameMode.Defense;
        }

        public static string ResolveTopBarMode(string modeType)
        {
            return SharesScoreTopBar(modeType) ? ScoreCardGameMode.Score : modeType;
        }

        public static IReadOnlyList<(string modeType, string displayName)> ListModes()
        {
            return new[]
            {
                (ScoreCardGameMode.Score, s_Map[ScoreCardGameMode.Score].modeDisplayName),
                (ScoreCardGameMode.Annihilation, s_Map[ScoreCardGameMode.Annihilation].modeDisplayName),
                (ScoreCardGameMode.SuperCaptain, s_Map[ScoreCardGameMode.SuperCaptain].modeDisplayName),
                (ScoreCardGameMode.Alliance, s_Map[ScoreCardGameMode.Alliance].modeDisplayName),
                (ScoreCardGameMode.Zombie, s_Map[ScoreCardGameMode.Zombie].modeDisplayName),
                (ScoreCardGameMode.BattleRoyale, s_Map[ScoreCardGameMode.BattleRoyale].modeDisplayName),
                (ScoreCardGameMode.Fire, s_Map[ScoreCardGameMode.Fire].modeDisplayName),
                (ScoreCardGameMode.Defense, s_Map[ScoreCardGameMode.Defense].modeDisplayName),
                (ScoreCardGameMode.SpeedShooting, s_Map[ScoreCardGameMode.SpeedShooting].modeDisplayName),
            };
        }
    }
}
