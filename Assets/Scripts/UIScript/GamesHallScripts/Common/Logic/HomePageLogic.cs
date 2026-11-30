using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.Main.Common.Scripts;
using LetsPiu.UI;
using LetsPiu.UIDefine;
using UnityEngine;

namespace LetsPiu.UI.UIScript.GamesHallScripts.Common.Logic
{
    public class HomePageLogic : AbstractPanel
    {
        protected override void OnEnable()
        {
            base.OnEnable();
            EventManager.Instance.AddEvent<ScoreCardCommand>(EventMsg.ScoreCardCommandEvent, OnScoreCardCommand);
        }

        protected override void OnDisable()
        {
            EventManager.Instance.RemoveEvent<ScoreCardCommand>(EventMsg.ScoreCardCommandEvent, OnScoreCardCommand);
            base.OnDisable();
        }

        public override void OnOpen(object[] args)
        {
            base.OnOpen(args);

            // 进入大厅即显示「游戏中」HUD；赛前等待面板在收到 S1～S2 后再开
            UIModule.S.OpenPanel(UIID.UwbGameHudPanel);

#if UNITY_ANDROID && !UNITY_EDITOR
            _ = LoraSerialBridge.Instance;
#endif
        }

        void OnScoreCardCommand(ScoreCardCommand cmd)
        {
            if (cmd == null || string.IsNullOrEmpty(cmd.subCode))
                return;

            // 只响应切屏类 PAGE（以及 BEGIN_PLAY）；忽略语音 NOTICE / 战斗 EVENT 噪声
            if (!cmd.IsScreenSwitch() && !ScoreCardCommand.IsS3EntrySubCode(cmd.subCode))
                return;

            if (UwbPreMatchWaitPanel.IsPreMatchSubCode(cmd.subCode))
            {
                UwbPreMatchWaitPanel.OpenIfNeeded();
                return;
            }

            if (UwbPreMatchWaitPanel.IsLeavePreMatchSubCode(cmd.subCode))
            {
                UwbPreMatchWaitPanel.CloseIfOpen();
                return;
            }
        }
    }
}
