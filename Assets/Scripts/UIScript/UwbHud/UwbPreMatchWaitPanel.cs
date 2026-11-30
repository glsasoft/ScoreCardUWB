using LetsPiu.UI.ScoreCardRuntime;
using LetsPiu.UIDefine;
using UnityEngine;

namespace LetsPiu.UI
{
    /// <summary>
    /// UWB 赛前等待独立面板（胜利条件、机制条、地图标注）。
    /// 在收到 S1～S2 投屏后打开；进入 S3/S4（开打）后关闭。
    /// </summary>
    [RequireComponent(typeof(Canvas))]
    public class UwbPreMatchWaitPanel : AbstractPanel
    {
        [SerializeField] UwbHudTopBar topBar;

        public override void OnOpen(object[] args)
        {
            base.OnOpen(args);
            UwbGameHudPanel.EnsureUiCamera();
            UwbPrematchMapCamera.ApplyFlatMapView();
            UwbHudData.Phase = UwbHudPhase.PreMatchWait;
            UwbHudData.RedScore = 0;
            UwbHudData.BlueScore = 0;
            UwbHudData.RedEliminated = 0;
            UwbHudData.BlueEliminated = 0;
            SyncMatchDurationFromHub();
            // 赛前固定显示总时长，不进入倒计时
            UwbHudData.RemainSeconds = UwbHudData.MatchDurationSeconds;
            if (topBar != null)
            {
                Transform topRoot = topBar.transform.parent != null
                                    && topBar.transform.parent.name == "UwbHudTopBarRoot"
                    ? topBar.transform.parent
                    : topBar.transform;
                topRoot.gameObject.SetActive(true);
                topBar.SetTaskBarVisible(false);
                topBar.Refresh();
            }
        }

        public override void OnClose()
        {
            UwbPrematchMapCamera.RestoreDefaultView();
            if (UwbHudData.IsPreMatchWait)
                UwbHudData.Phase = UwbHudPhase.Fighting;
            base.OnClose();
        }

        void LateUpdate()
        {
            if (topBar != null)
                topBar.Refresh();
        }

        void OnDestroy()
        {
            UwbPrematchMapCamera.RestoreDefaultView();
        }

        /// <summary>S1 / 历史 S1-1、S1-2 / 任意 S2-x。</summary>
        public static bool IsPreMatchSubCode(string subCode)
        {
            if (string.IsNullOrEmpty(subCode))
                return false;
            if (string.Equals(subCode, Common.Network.Model.ScoreCard.ScoreCardSubCode.S1,
                    System.StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(subCode, "S1-1", System.StringComparison.OrdinalIgnoreCase)
                || string.Equals(subCode, "S1-2", System.StringComparison.OrdinalIgnoreCase))
                return true;
            return subCode.StartsWith("S2", System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>进入倒计时或正式比分时关掉赛前面板。</summary>
        public static bool IsLeavePreMatchSubCode(string subCode)
        {
            if (string.IsNullOrEmpty(subCode))
                return false;
            return Common.Network.Model.ScoreCard.ScoreCardCommand.IsS3EntrySubCode(subCode)
                   || string.Equals(subCode, Common.Network.Model.ScoreCard.ScoreCardSubCode.S4,
                       System.StringComparison.OrdinalIgnoreCase);
        }

        public static void OpenIfNeeded()
        {
            if (UIModule.S == null)
                return;
            UIModule.S.OpenPanel(UIID.UwbPreMatchWaitPanel);
        }

        public static void CloseIfOpen()
        {
            if (UIModule.S != null)
                UIModule.S.ClosePanel(UIID.UwbPreMatchWaitPanel);
            // 面板未挂上 / OnClose 未跑到时，也强制恢复比赛斜视
            UwbPrematchMapCamera.RestoreDefaultView();
        }

        static void SyncMatchDurationFromHub()
        {
            var match = ScoreCardMatchDataHub.Current;
            if (match == null)
                return;
            int durationMin = match.matchDuration > 0 ? match.matchDuration : match.time;
            if (durationMin > 0)
                UwbHudData.MatchDurationSeconds = durationMin * 60f;
        }
    }
}
