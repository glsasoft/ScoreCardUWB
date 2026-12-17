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
        // 每位玩家的上场时长：随服务器下发的 turnLimitSeconds 更新，没收到之前按默认 90 秒
        int m_TotalMs = ScoreCardMatchData.DefaultRangeTurnLimitSeconds * 1000;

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
            RenderTime(ClampRemaining((int)(m_TotalMs - (nowMs - m_ChallengeBeginTimeMs))));
        }

        public override void ApplyMatchData(ScoreCardMatchData matchData)
        {
            if (matchData != null)
                m_TotalMs = matchData.RangeTurnLimitMs;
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
                    RenderTime(ClampRemaining((int)(m_TotalMs - (player.elapsedMs ?? 0))));
                    break;

                default: // 未上场：显示整段上场时长，不开始计时
                    m_CountingDown = false;
                    RenderTime(m_TotalMs);
                    break;
            }
        }

        int ClampRemaining(int ms) => Mathf.Clamp(ms, 0, m_TotalMs);

        // 比赛提前结束：挑战中的读秒停在当前值
        public override void OnMatchEnded()
        {
            m_CountingDown = false;
        }

        // 回赛前等待：显示整段上场时长，不走时
        public override void OnReturnToPreMatch()
        {
            m_CountingDown = false;
            RenderTime(m_TotalMs);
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
