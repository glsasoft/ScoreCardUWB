using System;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// 定位 Mock 与比分牌战斗 Mock 的统一启停桥接（Character 不能直接引用 LetsPiu.UI）。
    /// 由 UwbRuntime 在进入/离开 Mock 时调用 <see cref="Apply"/>；UI 侧 Host 按
    /// <see cref="ActiveModeType"/> 选择具体模式 Mock。
    /// </summary>
    public static class ScoreCardBattleMockToggle
    {
        /// <summary>
        /// 当前绑定的比分牌模式（modeType 字符串，与 ScoreCardGameMode 一致）。
        /// 默认积分 "0"；后续切歼灭/生化等时改此值即可，无需改 UwbRuntime。
        /// </summary>
        public static string ActiveModeType = "0";

        public static Func<bool> IsEnabled;
        public static Action<bool> SetEnabled;

        /// <summary>UI Host 注册：切换 modeType，若 Mock 已在跑则立刻重开。</summary>
        public static Action<string> SetActiveModeTypeAction;

        /// <summary>超级队长测试：参数 true=红队长死亡，false=蓝队长死亡。UI 侧 Mock 注册。</summary>
        public static Action<bool> KillCaptainAction;

        /// <summary>结束比赛并回顾最后击杀：参数为射击者编号、被击杀者编号，0 表示自动挑选。</summary>
        public static Action<int, int> EndMatchAction;

        static bool? s_Pending;

        /// <summary>与定位 Mock 绑定：开定位 Mock 则开当前模式的比分牌 Mock，反之亦然。</summary>
        public static void Apply(bool enabled)
        {
            if (SetEnabled != null)
            {
                SetEnabled(enabled);
                s_Pending = null;
                return;
            }

            s_Pending = enabled;
        }

        /// <summary>切换要比分牌 Mock 的模式。Host 未就绪时只改 ActiveModeType。</summary>
        public static void SetActiveModeType(string modeType)
        {
            if (string.IsNullOrEmpty(modeType))
                modeType = "0";
            if (SetActiveModeTypeAction != null)
            {
                SetActiveModeTypeAction(modeType);
                return;
            }

            ActiveModeType = modeType;
        }

        /// <summary>UI 模块注册完回调后补上未消费的开关请求。</summary>
        public static void FlushPending()
        {
            if (!s_Pending.HasValue || SetEnabled == null)
                return;
            bool on = s_Pending.Value;
            s_Pending = null;
            SetEnabled(on);
        }
    }
}
