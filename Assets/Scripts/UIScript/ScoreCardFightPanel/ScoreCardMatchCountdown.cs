using System;
using System.Globalization;
using LetsPiu.Common.Network.Model.ScoreCard;
using TMPro;
using UnityEngine;

namespace LetsPiu.UI
{
    /// <summary>
    /// 比赛进行中顶部倒计时：以 beginTime 为锚点、matchDuration 为总时长，逐秒刷新剩余时间。
    /// 仅 playStatus==1（比赛进行中）时运行；S6 回放等非进行态不接管 TimeText。
    /// <para>
    /// 与服务器约定：BEGIN_PLAY / S4 的 <c>beginTime</c> 是开赛时钟起点（含 S3 倒计时视频），
    /// 实战从 <c>beginTime + <see cref="BeginTimeOffsetSec"/></c> 起算；本组件用该偏移起算剩余时间，
    /// 避免把 S3 视频再算进已用时长。若取不到或解析失败 <c>beginTime</c>，不启动倒计时。
    /// </para>
    /// 由各战斗页 / 摄像头页在 OnOpen 时通过 <see cref="Attach"/> 挂载并配置。
    /// </summary>
    public class ScoreCardMatchCountdown : MonoBehaviour
    {
        const string LogTag = "[MatchCountdown]";
        const int MatchInProgress = 1;

        /// <summary>S3 倒计时视频时长；S4 倒计时从 beginTime 之后再偏移这么多秒起算。</summary>
        public const int BeginTimeOffsetSec = 7;

        TMP_Text m_Text;
        TMP_Text[] m_MirrorTexts;
        string m_Separator = "  ";
        float m_EndRealtime;
        bool m_Running;

        // 本场诊断：多 Topbar 共用一份，便于 END_PLAY 时对比「UI 归零 vs 服务器结束」。
        static string s_BeginTimeRaw;
        static DateTime s_EffectiveBegin;
        static int s_DurationSec;
        static float s_EndRealtime;
        static bool s_HasSession;
        static bool s_LoggedZero;
        static DateTime s_ZeroWallClock;
        static float s_ZeroRealtime;

        /// <summary>剩余毫秒；已归零或未运行时为 0。</summary>
        public long GetRemainingMs()
        {
            if (!s_HasSession && !m_Running) return 0;
            float end = s_HasSession ? s_EndRealtime : m_EndRealtime;
            float remaining = end - Time.realtimeSinceStartup;
            return (long)(Mathf.Max(0f, remaining) * 1000f);
        }

        /// <summary>带符号剩余毫秒：归零后为负，表示 UI 已到 0 后又过了多久。</summary>
        public static long GetSignedRemainingMs()
        {
            if (!s_HasSession) return 0;
            return (long)((s_EndRealtime - Time.realtimeSinceStartup) * 1000f);
        }

        /// <summary>
        /// 在 <paramref name="host"/> 上确保挂载本组件，并按场次数据启动倒计时。
        /// 无 beginTime / 解析失败时不启动，并移除已有倒计时组件。
        /// </summary>
        /// <param name="separator">分秒之间的分隔符（战斗页用两个空格留给冒号图，摄像头页用 ":"）。</param>
        public static void Attach(
            GameObject host,
            TMP_Text timeText,
            ScoreCardMatchData md,
            string separator = "  ",
            TMP_Text[] mirrorTexts = null)
        {
            if (host == null || timeText == null || md == null) return;
            if (md.playStatus != MatchInProgress) return;

            // UWB 无 S6 回顾战斗页；倒计时只服务进行中场次。
            int durationMin = md.matchDuration > 0 ? md.matchDuration : md.time;
            if (durationMin <= 0
                || string.IsNullOrWhiteSpace(md.beginTime)
                || !TryParseBeginTime(md.beginTime, out DateTime begin))
            {
                Debug.LogWarning(
                    $"{LogTag} 未启动：beginTime 缺失或无法解析 " +
                    $"(beginTime='{md.beginTime}', matchDuration={durationMin}, host={host.name})");
                Detach(host);
                return;
            }

            var countdown = host.GetComponent<ScoreCardMatchCountdown>();
            if (countdown == null) countdown = host.AddComponent<ScoreCardMatchCountdown>();
            countdown.Configure(timeText, begin, md.beginTime, durationMin, separator, mirrorTexts);
        }

        /// <summary>比赛结束（含玩家全灭等提前结束）：停止走时，时间显示保持在结束那一刻。</summary>
        public static void Freeze(GameObject host)
        {
            if (host == null) return;
            var countdown = host.GetComponent<ScoreCardMatchCountdown>();
            if (countdown != null) countdown.StopRunning();
        }

        /// <summary>回到赛前等待：停止走时、移除组件，时间恢复显示本场总时长（赛前默认状态）。</summary>
        public static void ResetToDefault(GameObject host)
        {
            if (host == null) return;
            var countdown = host.GetComponent<ScoreCardMatchCountdown>();
            if (countdown == null) return;

            countdown.StopRunning();
            if (s_DurationSec > 0)
                countdown.Render(s_DurationSec);
            s_HasSession = false;
            Destroy(countdown);
        }

        /// <summary>停止并移除倒计时组件，避免 S6 回放结束后 Update 再次覆盖 TimeText。</summary>
        public static void Detach(GameObject host)
        {
            if (host == null) return;

            var countdown = host.GetComponent<ScoreCardMatchCountdown>();
            if (countdown == null) return;

            countdown.StopRunning();
            Destroy(countdown);
        }

        /// <summary>
        /// END_PLAY / S5-1 到达时打对齐日志：UI 是否已归零、归零后等了多久、与 endTime 差多少。
        /// </summary>
        public static void LogEndPlayAlignment(string subCode, ScoreCardMatchData matchData = null)
        {
            string endTime = matchData?.endTime;
            string beginTime = matchData?.beginTime ?? s_BeginTimeRaw;

            if (!s_HasSession)
            {
                Debug.LogWarning(
                    $"{LogTag} {subCode} 到达但本场倒计时未启动 " +
                    $"(beginTime='{beginTime}', endTime='{endTime}')");
                return;
            }

            long signedMs = GetSignedRemainingMs();
            float sinceZeroSec = s_LoggedZero
                ? Time.realtimeSinceStartup - s_ZeroRealtime
                : 0f;

            string align;
            if (signedMs > 500)
            {
                align = $"UI仍剩 {signedMs / 1000f:F1}s（服务器偏早结束）";
            }
            else if (signedMs < -500)
            {
                align = $"UI已归零后等了 {-signedMs / 1000f:F1}s 才收到结束（疑似延迟）";
            }
            else
            {
                align = "与 UI 00:00 基本对齐";
            }

            string zeroInfo = s_LoggedZero
                ? $"zeroAt={s_ZeroWallClock:yyyy-MM-dd HH:mm:ss.fff} sinceZero={sinceZeroSec:F2}s"
                : "zeroAt=(尚未归零)";

            string endWallDiff = "";
            if (!string.IsNullOrWhiteSpace(endTime)
                && TryParseBeginTime(endTime, out DateTime endWall))
            {
                DateTime expectedZero = s_EffectiveBegin.AddSeconds(s_DurationSec);
                endWallDiff =
                    $" endTime={endTime} expectedZero={expectedZero:yyyy-MM-dd HH:mm:ss} " +
                    $"endTime-expectedZero={(endWall - expectedZero).TotalSeconds:+0.0;-0.0;0}s";
            }

            Debug.Log(
                $"{LogTag} {subCode} 对齐: {align} | signedRemain={signedMs}ms | {zeroInfo} | " +
                $"beginTime={beginTime} effectiveBegin={s_EffectiveBegin:yyyy-MM-dd HH:mm:ss} " +
                $"duration={s_DurationSec}s offset=+{BeginTimeOffsetSec}s{endWallDiff}");
        }

        void Configure(
            TMP_Text text,
            DateTime beginTime,
            string beginTimeRaw,
            int matchDurationMin,
            string separator,
            TMP_Text[] mirrorTexts)
        {
            m_Text = text;
            m_MirrorTexts = mirrorTexts;
            m_Separator = string.IsNullOrEmpty(separator) ? "  " : separator;

            int total = matchDurationMin * 60;

            // REFRESH_DATA / 多 Topbar 会反复 Attach：同一 beginTime+时长视为本场续用，不重打启动日志、不重置归零标记。
            bool sameSession = s_HasSession
                && s_DurationSec == total
                && string.Equals(s_BeginTimeRaw, beginTimeRaw, StringComparison.Ordinal);

            if (sameSession)
            {
                float remain = s_EndRealtime - Time.realtimeSinceStartup;
                m_EndRealtime = s_EndRealtime;
                m_Running = remain > 0f;
                Render(Mathf.Max(0f, remain));
                return;
            }

            // beginTime = BEGIN_PLAY / S3 起点；实战倒计时从其后 +7s（跳过倒计时视频）起算。
            DateTime effectiveBegin = beginTime.AddSeconds(BeginTimeOffsetSec);
            DateTime now = DateTime.Now;
            double elapsed = (now - effectiveBegin).TotalSeconds;
            float remaining = Mathf.Clamp((float)(total - elapsed), 0f, total);

            m_EndRealtime = Time.realtimeSinceStartup + remaining;
            m_Running = remaining > 0f;

            s_BeginTimeRaw = beginTimeRaw;
            s_EffectiveBegin = effectiveBegin;
            s_DurationSec = total;
            s_EndRealtime = m_EndRealtime;
            s_HasSession = true;
            s_LoggedZero = false;

            DateTime expectedZero = effectiveBegin.AddSeconds(total);
            Debug.Log(
                $"{LogTag} 启动 host={gameObject.name} beginTime={beginTimeRaw} " +
                $"effectiveBegin={effectiveBegin:yyyy-MM-dd HH:mm:ss}(+{BeginTimeOffsetSec}s) " +
                $"duration={total}s elapsed={elapsed:F1}s remaining={remaining:F1}s " +
                $"display={FormatRemaining(remaining)} expectedZero={expectedZero:yyyy-MM-dd HH:mm:ss} " +
                $"now={now:yyyy-MM-dd HH:mm:ss.fff}");

            if (!m_Running)
            {
                MarkZeroReached("启动时剩余已为0");
            }

            Render(remaining);
        }

        void StopRunning()
        {
            m_Running = false;
        }

        void Update()
        {
            if (!m_Running) return;

            float remaining = m_EndRealtime - Time.realtimeSinceStartup;
            if (remaining <= 0f)
            {
                remaining = 0f;
                m_Running = false;
                MarkZeroReached("Update归零");
            }
            Render(remaining);
        }

        void MarkZeroReached(string reason)
        {
            if (s_LoggedZero) return;

            s_LoggedZero = true;
            s_ZeroWallClock = DateTime.Now;
            s_ZeroRealtime = Time.realtimeSinceStartup;
            Debug.Log(
                $"{LogTag} UI到达00:00 reason={reason} wall={s_ZeroWallClock:yyyy-MM-dd HH:mm:ss.fff} " +
                $"effectiveBegin={s_EffectiveBegin:yyyy-MM-dd HH:mm:ss} duration={s_DurationSec}s " +
                "（此后若 END_PLAY 延迟到达，对齐日志会打印 sinceZero）");
        }

        void Render(float remaining)
        {
            if (m_Text == null) return;

            string formatted = FormatRemaining(remaining);
            m_Text.text = formatted;

            if (m_MirrorTexts == null) return;

            for (int i = 0; i < m_MirrorTexts.Length; i++)
            {
                if (m_MirrorTexts[i] != null)
                {
                    m_MirrorTexts[i].text = formatted;
                }
            }
        }

        string FormatRemaining(float remaining)
        {
            int seconds = Mathf.CeilToInt(Mathf.Max(0f, remaining));
            int min = seconds / 60;
            int sec = seconds % 60;
            return $"{min:D2}{m_Separator}{sec:D2}";
        }

        static bool TryParseBeginTime(string value, out DateTime result)
        {
            return DateTime.TryParse(
                value, CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
        }
    }
}
