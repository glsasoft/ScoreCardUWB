using System;
using System.Diagnostics;
using System.Text;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// 收包→出队→真正改玩家坐标 的分段耗时。网络线程用 Stopwatch，主线程汇总。
    /// </summary>
    public static class UwbLatencyProbe
    {
        const float FlushIntervalSec = 2f;
        const int DetailEveryN = 25;

        static readonly double TickToMs = 1000.0 / Stopwatch.Frequency;

        static float _flushIn;
        static int _samples;
        static int _detailCounter;

        static float _sumQueueMs;
        static float _sumParseMs;
        static float _sumShowMs;
        static float _sumE2eMs;
        static float _sumDeviceAgeMs;
        static float _maxQueueMs;
        static float _maxParseMs;
        static float _maxShowMs;
        static float _maxE2eMs;
        static float _maxDeviceAgeMs;
        static float _maxPending;
        static long _lastDeviceTimeMs;
        static long _lastDeviceTimeDeltaMs;
        static Vector3 _lastVenue;
        static int _lastPlayerId;
        static string _lastUid = "";

        public static long NowTicks() => Stopwatch.GetTimestamp();

        public static float TicksToMs(long startTicks, long endTicks) =>
            (float)((endTicks - startTicks) * TickToMs);

        public static void RecordPipeline(
            int playerId,
            string uid,
            long netTicks,
            long dequeueTicks,
            long showTicks,
            long deviceTimeMs,
            Vector3 venue,
            int pendingAfter)
        {
            float queueMs = TicksToMs(netTicks, dequeueTicks);
            float parseToShowMs = TicksToMs(dequeueTicks, showTicks);
            float e2eMs = TicksToMs(netTicks, showTicks);
            float deviceAgeMs = 0f;
            if (deviceTimeMs > 0)
            {
                long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                deviceAgeMs = nowMs - deviceTimeMs;
                if (_lastDeviceTimeMs > 0)
                    _lastDeviceTimeDeltaMs = deviceTimeMs - _lastDeviceTimeMs;
                _lastDeviceTimeMs = deviceTimeMs;
            }

            _samples++;
            _sumQueueMs += queueMs;
            _sumParseMs += parseToShowMs;
            _sumShowMs += parseToShowMs;
            _sumE2eMs += e2eMs;
            _sumDeviceAgeMs += deviceAgeMs;
            if (queueMs > _maxQueueMs) _maxQueueMs = queueMs;
            if (parseToShowMs > _maxParseMs) _maxParseMs = parseToShowMs;
            if (parseToShowMs > _maxShowMs) _maxShowMs = parseToShowMs;
            if (e2eMs > _maxE2eMs) _maxE2eMs = e2eMs;
            if (deviceAgeMs > _maxDeviceAgeMs) _maxDeviceAgeMs = deviceAgeMs;
            if (pendingAfter > _maxPending) _maxPending = pendingAfter;

            _lastPlayerId = playerId;
            _lastUid = uid ?? "";
            _lastVenue = venue;

            _detailCounter++;
            if (_detailCounter >= DetailEveryN)
            {
                _detailCounter = 0;
                string wall = DateTimeOffset.Now.ToString("HH:mm:ss.fff");
                long utcNowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                Debug.Log(
                    $"[UwbLagDetail] {wall} id={playerId} uid={_lastUid} " +
                    $"queue={queueMs:0.0}ms parseShow={parseToShowMs:0.0}ms e2e={e2eMs:0.0}ms " +
                    $"deviceAge={deviceAgeMs:0}ms deviceΔ={_lastDeviceTimeDeltaMs}ms " +
                    $"deviceTime={deviceTimeMs} utcNowMs={utcNowMs} pending={pendingAfter} " +
                    $"venue=({venue.x:0.##},{venue.z:0.##})");
            }
        }

        public static void Tick(float deltaTime)
        {
            _flushIn -= deltaTime;
            if (_flushIn > 0f)
                return;
            _flushIn = FlushIntervalSec;
            Flush();
        }

        public static void Flush()
        {
            if (_samples <= 0)
            {
                Debug.Log($"[UwbLagStat] {DateTimeOffset.Now:HH:mm:ss.fff} samples=0 (no Pos applied)");
                return;
            }

            float n = _samples;
            var sb = new StringBuilder(256);
            sb.Append("[UwbLagStat] ").Append(DateTimeOffset.Now.ToString("HH:mm:ss.fff"));
            sb.Append(" n=").Append(_samples);
            sb.Append(" queueAvg=").Append((_sumQueueMs / n).ToString("0.0")).Append("ms");
            sb.Append(" max=").Append(_maxQueueMs.ToString("0.0")).Append("ms");
            sb.Append(" showAvg=").Append((_sumShowMs / n).ToString("0.0")).Append("ms");
            sb.Append(" max=").Append(_maxShowMs.ToString("0.0")).Append("ms");
            sb.Append(" e2eAvg=").Append((_sumE2eMs / n).ToString("0.0")).Append("ms");
            sb.Append(" max=").Append(_maxE2eMs.ToString("0.0")).Append("ms");
            sb.Append(" deviceAgeAvg=").Append((_sumDeviceAgeMs / n).ToString("0")).Append("ms");
            sb.Append(" max=").Append(_maxDeviceAgeMs.ToString("0")).Append("ms");
            sb.Append(" deviceΔ=").Append(_lastDeviceTimeDeltaMs).Append("ms");
            sb.Append(" pendingMax=").Append(_maxPending.ToString("0"));
            sb.Append(" lastId=").Append(_lastPlayerId);
            sb.Append(" venue=(").Append(_lastVenue.x.ToString("0.##")).Append(',')
                .Append(_lastVenue.z.ToString("0.##")).Append(')');
            Debug.Log(sb.ToString());

            _samples = 0;
            _sumQueueMs = _sumParseMs = _sumShowMs = _sumE2eMs = _sumDeviceAgeMs = 0f;
            _maxQueueMs = _maxParseMs = _maxShowMs = _maxE2eMs = _maxDeviceAgeMs = _maxPending = 0f;
        }
    }
}
