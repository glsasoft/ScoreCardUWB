using System;
using System.Collections.Generic;
using UnityEngine;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// 用 deviceTime 打时间戳：本机时钟偏移跟踪最小到达延迟（缓慢上漂），
    /// 且最多落后到达时刻 MaxStampLagSec，网络成批到达时走速不再忽快忽慢。同一玩家时间戳单调递增。
    /// </summary>
    public sealed class UwbStampClock
    {
        const double MaxStampLagSec = 0.35d;
        const double OffsetDriftPerSec = 0.05d;

        readonly Dictionary<int, double> _offset = new Dictionary<int, double>(64);
        readonly Dictionary<int, double> _offsetAt = new Dictionary<int, double>(64);
        readonly Dictionary<int, double> _last = new Dictionary<int, double>(64);

        public double Stamp(int playerId, long deviceTimeMs, double now)
        {
            double stamp = now;
            if (deviceTimeMs > 0)
            {
                double dev = deviceTimeMs / 1000d;
                double est = now - dev;
                if (_offset.TryGetValue(playerId, out double offset))
                {
                    double since = Math.Max(0d, now - _offsetAt[playerId]);
                    offset = Math.Min(offset + OffsetDriftPerSec * since, est);
                    offset = Math.Max(offset, est - MaxStampLagSec);
                }
                else
                {
                    offset = est;
                }

                _offset[playerId] = offset;
                _offsetAt[playerId] = now;
                stamp = dev + offset;
            }

            if (_last.TryGetValue(playerId, out double last) && stamp <= last + 0.001d)
                stamp = last + 0.001d;
            _last[playerId] = stamp;
            return stamp;
        }

        public void Clear()
        {
            _offset.Clear();
            _offsetAt.Clear();
            _last.Clear();
        }
    }

    /// <summary>VenuePlayerSync 延迟回放参数（评测复用同一组）。</summary>
    public static class UwbPlayback
    {
        // 源断档后回放时间从停下处按此倍速追回 now-delay
        public const float CatchUpRate = 1.5f;
        // 落后超过此秒数不再追，直接对齐
        public const double MaxRenderLagSec = 3d;
    }

    public static class UwbRoute
    {
        /// <summary>
        /// 把 start → 拐点 → end 的折线按弧长铺进 (prevStamp, stamp]：本段匀速，终点锁 stamp。
        /// 输出不含 start。
        /// </summary>
        public static void Spread(
            Vector3 start,
            List<Vector3> waypoints,
            int waypointStart,
            int waypointCount,
            Vector3 end,
            double prevStamp,
            double stamp,
            List<Vector3> outPoints,
            List<double> outTimes)
        {
            outPoints.Clear();
            outTimes.Clear();
            float total = 0f;
            Vector3 prev = start;
            for (int i = 0; i <= waypointCount; i++)
            {
                Vector3 p = i < waypointCount ? waypoints[waypointStart + i] : end;
                float dx = p.x - prev.x;
                float dz = p.z - prev.z;
                total += Mathf.Sqrt(dx * dx + dz * dz);
                outPoints.Add(p);
                outTimes.Add(total);
                prev = p;
            }

            double span = Math.Max(0.02d, stamp - prevStamp);
            int last = outPoints.Count - 1;
            for (int i = 0; i < last; i++)
                outTimes[i] = total > 1e-4f ? prevStamp + span * (outTimes[i] / total) : stamp;
            outTimes[last] = stamp;
        }
    }
}
