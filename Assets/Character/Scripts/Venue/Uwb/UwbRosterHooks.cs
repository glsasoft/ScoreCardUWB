using System;
using System.Collections.Generic;
using LetsPiu.Common.Network.Model.ScoreCard;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// 比分牌侧能力的跨程序集入口。Character 不能引用 UI 程序集，
    /// 由 ScoreCardMatchRuntime / Mock 启动时注册，设置页通过这里调用。
    /// </summary>
    public static class UwbRosterHooks
    {
        /// <summary>把当前场次名册里的玩家填进列表（先清空）。</summary>
        public static Action<List<ScoreCardPlayer>> CollectRoster;

        /// <summary>强制进入「战况同步中」（冻结 + 遮罩，并等待快照）。</summary>
        public static Action ForceSyncLost;

        /// <summary>丢弃暂存并直接解除「战况同步中」（调试用）。</summary>
        public static Action ClearSyncLost;

        /// <summary>Mock：立刻推一条 REFRESH_DATA 快照以解除同步（验证先快照后事件）。</summary>
        public static Action PushMockRefreshSnapshot;

        /// <summary>返回同步状态文案；未注册时为 null。</summary>
        public static Func<string> SyncStatusText;

        /// <summary>收起赛前等待，切到比赛中画面（机位/顶栏）。UI 侧注册。</summary>
        public static Action EnterFightingView;
    }
}
