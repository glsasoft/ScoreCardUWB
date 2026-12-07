using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.UI.ScoreCardCommon;
using UnityEngine;

namespace LetsPiu.UI
{
    /// <summary>
    /// 把现有 UWB 积分顶栏（UwbScoreBar + UwbHudTopBar）登记为 modeType=0，
    /// 供 <see cref="ScoreCardTopBarSwitcher"/> 与其它模式顶栏一起切换。
    /// </summary>
    public class UwbScoreModeTopBarAdapter : ScoreCardTopBarBase
    {
        [SerializeField] UwbHudTopBar hudTopBar;

        void Awake()
        {
            if (hudTopBar == null)
                hudTopBar = GetComponentInChildren<UwbHudTopBar>(true);
        }

        public override void ApplyMatchData(ScoreCardMatchData matchData)
        {
            // 积分顶栏数据仍由 ScoreCardMatchRuntime → UwbHudData → UwbHudTopBar.Refresh 驱动
            if (hudTopBar != null)
                hudTopBar.Refresh();
        }
    }
}
