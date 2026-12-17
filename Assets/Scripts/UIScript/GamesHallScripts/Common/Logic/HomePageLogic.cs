using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.Main.Common.Scripts;
using LetsPiu.UI;
using LetsPiu.UI.ScoreCardRuntime;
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

            // 进入大厅先显示默认（荣耀积分）等待开赛界面，收到 S3/S4 才转场进战斗；S1～S2 会重复打开，已开则不重复
            UIModule.S.OpenPanel(UIID.UwbGameHudPanel);
            UwbPreMatchWaitPanel.OpenIfNeeded();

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

            // S1～S4 只要带了 modeType 就更新当前模式（不带则沿用），赛前顶栏也跟着切
            ScoreCardModeSync.TryApplyFromCommand(cmd);

            if (UwbPreMatchWaitPanel.IsPreMatchSubCode(cmd.subCode))
            {
                // 有投屏场次数据时先写入 Hub，赛前面板可取时长等
                var match = cmd.ToMatchData();
                if (match != null)
                    ScoreCardMatchDataHub.Publish(match);
                // S1/S2 若已带玩家列表，立刻按名册清掉未绑定标签；否则放开显示全部标签
                ScoreCardMatchRuntime.SyncVenueRosterFromHub();
                // 赛前消息到达：上一场没走完的顶栏倒计时一律恢复默认
                UwbModeTopBarHost.Current?.NotifyReturnToPreMatch();
                UwbPreMatchWaitPanel.OpenIfNeeded();
                return;
            }

            if (UwbPreMatchWaitPanel.IsLeavePreMatchSubCode(cmd.subCode))
            {
                // S3：倒计时画面先记文档，后边与开赛运镜一起接；当前仍直接关赛前
                // S4 / BEGIN_PLAY：进入比赛中画面
                UwbPreMatchWaitPanel.CloseIfOpen();
                return;
            }

            // 等待页上的回顾切屏只带了模式和名单，顶栏要按全员存活显示，时间条仍走赛前默认。
            if (UwbHudData.IsPreMatchWait)
            {
                var match = cmd.ToMatchData();
                if (match != null)
                    ScoreCardMatchDataHub.Publish(match);
            }
        }
    }
}
