using LetsPiu.Common.Network.Model.ScoreCard;

namespace LetsPiu.UI.ScoreCardRuntime
{
    /// <summary>
    /// 从比分牌消息同步当前模式到 Registry / HUD。
    /// 规则对齐 ScoreCardUnity：只有消息里带了 modeType 才更新，不带则沿用。
    /// </summary>
    public static class ScoreCardModeSync
    {
        public static bool TryApplyFromCommand(ScoreCardCommand cmd)
        {
            if (cmd == null)
                return false;
            var match = cmd.ToMatchData();
            return TryApplyFromMatch(match);
        }

        public static bool TryApplyFromMatch(ScoreCardMatchData match)
        {
            if (match == null || string.IsNullOrEmpty(match.modeType))
                return false;

            var before = ScoreCardModeRegistry.Current.modeType;
            ScoreCardModeRegistry.SetCurrentMode(match.modeType);
            ApplyHudFromCurrent();

            if (match.matchDuration > 0 || match.time > 0)
            {
                int durationMin = match.matchDuration > 0 ? match.matchDuration : match.time;
                UwbHudData.MatchDurationSeconds = durationMin * 60f;
                if (UwbHudData.IsPreMatchWait)
                    UwbHudData.RemainSeconds = UwbHudData.MatchDurationSeconds;
            }

            return before != ScoreCardModeRegistry.Current.modeType;
        }

        public static void ApplyHudFromCurrent()
        {
            var profile = ScoreCardModeRegistry.Current;
            UwbHudData.ModeType = profile.modeType;
            UwbHudData.ModeDisplayName = profile.modeDisplayName;
            UwbHudData.TaskTitle = profile.taskTitle;
            UwbHudData.TaskBody = profile.taskBody;
        }
    }
}
