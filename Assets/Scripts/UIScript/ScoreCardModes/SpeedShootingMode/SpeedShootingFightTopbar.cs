using System;
using LetsPiu.Base.Localization;
using LetsPiu.Common.Network.Model.ScoreCard;
using TMPro;
using UnityEngine;

namespace LetsPiu.UI.ScoreCardCommon
{
    /// <summary>
    /// 竞速靶场顶部条：S4 左右对称显示当前挑战中玩家名字与倒计时。
    /// </summary>
    public class SpeedShootingFightTopbar : ScoreCardTopBarBase
    {
        const int TotalMs = 90 * 1000;

        const int RangeStatusChallenging = 2;
        const int RangeStatusFinished = 3;
        const int RangeStatusForfeited = 4;

        [SerializeField] TMP_Text titleLeftText;
        [SerializeField] TMP_Text titleRightText;
        [SerializeField] TMP_Text timeText;

        long m_ChallengeBeginTimeMs;
        bool m_CountingDown;

        void Update()
        {
            if (!m_CountingDown) return;

            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            RenderTime(ClampRemaining((int)(TotalMs - (nowMs - m_ChallengeBeginTimeMs))));
        }

        public override void ApplyMatchData(ScoreCardMatchData matchData)
        {
            var current = matchData?.ResolveRangeDisplayPlayer();
            if (current == null) return;

            string title = BuildChallengeTitle(current);
            if (titleLeftText != null) titleLeftText.text = title;
            if (titleRightText != null) titleRightText.text = title;

            ApplyCountdown(current);
        }

        static string BuildChallengeTitle(ScoreCardPlayer player)
        {
            string name = string.IsNullOrEmpty(player.customerName)
                ? LocalizationManager.S.GetText("200013", player.id)
                : player.customerName;
            return $"{name}挑战中";
        }

        void ApplyCountdown(ScoreCardPlayer player)
        {
            switch (player.rangeStatus)
            {
                case RangeStatusChallenging:
                    m_CountingDown = true;
                    m_ChallengeBeginTimeMs = player.beginTime ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    break;

                case RangeStatusFinished:
                case RangeStatusForfeited:
                    m_CountingDown = false;
                    RenderTime(ClampRemaining((int)(TotalMs - (player.elapsedMs ?? 0))));
                    break;

                default: // 未上场：固定 90 秒，不开始计时
                    m_CountingDown = false;
                    RenderTime(TotalMs);
                    break;
            }
        }

        static int ClampRemaining(int ms) => Mathf.Clamp(ms, 0, TotalMs);

        void RenderTime(int remainingMs)
        {
            if (timeText == null) return;

            int seconds = remainingMs / 1000;
            int millis = remainingMs % 1000;
            timeText.text = $"{seconds:00}:{millis:000}";
        }
    }
}
