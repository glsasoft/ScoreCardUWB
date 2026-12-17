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
            var current = ResolveDisplayPlayer(matchData);
            if (current == null) return;

            string title = BuildTitle(current);
            if (titleLeftText != null) titleLeftText.text = title;
            if (titleRightText != null) titleRightText.text = title;

            ApplyCountdown(current);
        }

        // 和 SCU 的换人规则一致：有人挑战中显示他；没有则显示下一位未结束的玩家（等待上场）；
        // 全部结束后显示最后结束的那位。
        static ScoreCardPlayer ResolveDisplayPlayer(ScoreCardMatchData matchData)
        {
            var players = matchData?.playerList;
            if (players == null) return null;

            ScoreCardPlayer waiting = null;
            foreach (var p in players)
            {
                if (p == null) continue;
                if (p.rangeStatus == RangeStatusChallenging) return p;
                if (waiting == null && p.rangeStatus != RangeStatusFinished && p.rangeStatus != RangeStatusForfeited)
                    waiting = p;
            }
            return waiting ?? matchData.ResolveRangeDisplayPlayer();
        }

        static string BuildTitle(ScoreCardPlayer player)
        {
            string name = string.IsNullOrEmpty(player.customerName)
                ? LocalizationManager.S.GetText("200013", player.id)
                : player.customerName;
            switch (player.rangeStatus)
            {
                case RangeStatusChallenging: return $"{name}挑战中";
                case RangeStatusFinished:
                case RangeStatusForfeited: return $"{name}挑战结束";
                default: return $"{name}等待上场";
            }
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

        // 比赛提前结束：挑战中的读秒停在当前值
        public override void OnMatchEnded()
        {
            m_CountingDown = false;
        }

        // 回赛前等待：恢复默认的 90 秒，不走时
        public override void OnReturnToPreMatch()
        {
            m_CountingDown = false;
            RenderTime(TotalMs);
        }

        void RenderTime(int remainingMs)
        {
            if (timeText == null) return;

            int seconds = remainingMs / 1000;
            int millis = remainingMs % 1000;
            timeText.text = $"{seconds:00}:{millis:000}";
        }
    }
}
