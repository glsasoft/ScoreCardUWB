using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.UI.ScoreCardRuntime;
using UnityEngine;

namespace LetsPiu.UI.ScoreCardCommon
{
    public interface IScoreCardTopBar
    {
        void ApplyMatchData(ScoreCardMatchData matchData);
    }

    public readonly struct ScoreCardTopScore
    {
        public readonly int redTop;
        public readonly int blueTop;
        public readonly int redKills;
        public readonly int blueKills;

        public ScoreCardTopScore(int redTop, int blueTop, int redKills, int blueKills)
        {
            this.redTop = redTop;
            this.blueTop = blueTop;
            this.redKills = redKills;
            this.blueKills = blueKills;
        }
    }

    /// <summary>
    /// 各模式顶栏基类。订阅 MatchDataHub；UWB 无回顾页，IsReviewPlayback 恒为 false。
    /// </summary>
    public abstract class ScoreCardTopBarBase : MonoBehaviour, IScoreCardTopBar
    {
        [SerializeField] string modeType = "0";

        public string ModeType => modeType;

        public int MaxEffectOrder { get; protected set; }

        protected bool IsReviewPlayback => false;

        protected virtual void OnEnable()
        {
            EventManager.Instance.AddEvent<ScoreCardMatchData>(EventMsg.ScoreCardMatchDataEvent, ApplyMatchData);
            EventManager.Instance.AddEvent<ScoreCardTopScore>(EventMsg.ScoreCardTopScoreEvent, ApplyTopScore);
            if (ScoreCardMatchDataHub.Current != null)
                ApplyMatchData(ScoreCardMatchDataHub.Current);
        }

        protected virtual void OnDisable()
        {
            EventManager.Instance.RemoveEvent<ScoreCardMatchData>(EventMsg.ScoreCardMatchDataEvent, ApplyMatchData);
            EventManager.Instance.RemoveEvent<ScoreCardTopScore>(EventMsg.ScoreCardTopScoreEvent, ApplyTopScore);
        }

        public abstract void ApplyMatchData(ScoreCardMatchData matchData);

        public virtual void ApplyTopScore(ScoreCardTopScore data) { }

        public virtual void ApplyReviewTimelineTime(int displaySeconds) { }

        /// <summary>比赛结束（含提前结束）：停掉本顶栏的倒计时，时间保持不动。</summary>
        public virtual void OnMatchEnded()
        {
            ScoreCardMatchCountdown.Freeze(gameObject);
        }

        /// <summary>回到赛前等待：倒计时恢复默认，显示本场总时长。</summary>
        public virtual void OnReturnToPreMatch()
        {
            ScoreCardMatchCountdown.ResetToDefault(gameObject);
        }

        /// <summary>
        /// 积分条会把 UwbHudTopBarRoot 抬到面板之上。模式顶栏里没单独画布的背景图跟这层走，
        /// 文字和特效必须从这一层再往上排，否则只剩背景框。
        /// </summary>
        protected int ResolveOverlaySortingOrder()
        {
            int order = 0;
            var canvases = GetComponentsInParent<Canvas>(true);
            for (int i = 0; i < canvases.Length; i++)
            {
                var canvas = canvases[i];
                if (canvas == null)
                    continue;
                if (canvas.transform == transform || canvas.transform.IsChildOf(transform))
                    continue;
                if (!canvas.overrideSorting && !canvas.isRootCanvas)
                    continue;
                if (canvas.sortingOrder > order)
                    order = canvas.sortingOrder;
            }
            return order;
        }
    }

    public static class ScoreCardTopBarSwitcher
    {
        public static void ApplyForCurrentMode(ScoreCardTopBarBase[] bars)
        {
            if (bars == null)
                return;

            string current = ScoreCardModeRegistry.Current.modeType;
            string mode = System.Array.Exists(bars, b => b != null && b.ModeType == current)
                ? current
                : ScoreCardModeRegistry.ResolveTopBarMode(current);

            for (int i = 0; i < bars.Length; i++)
            {
                if (bars[i] == null)
                    continue;
                bool match = bars[i].ModeType == mode;
                if (bars[i].gameObject.activeSelf != match)
                    bars[i].gameObject.SetActive(match);
            }
        }
    }
}
