#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// 离线评测：把会话日志里的 pose raw 按原到达节奏重放，经 真实时间戳 → 真实纠偏器 → 同 VenuePlayerSync 的缓冲插值，
    /// 统计屏幕上角色轨迹的冲刺 / 卡住 / 偏离 raw / 进墙。
    /// </summary>
    public static class UwbCorrectionEval
    {
        public struct Pose
        {
            public double arrival;
            public int id;
            public long deviceTime;
            public Vector3 raw;
        }

        public sealed class Variant
        {
            public string name;
            public float delay;
            public float lookahead;
            public UwbVenueWalkGrid grid;
            public bool rawOnly;
        }

        public sealed class Result
        {
            public string name;
            public int players;
            public double seconds;
            public int rushes;
            public int rushRawJump;
            public int rushGap;
            public double rushSec;
            public int freezes;
            public double freezeSec;
            public float offsetP50;
            public float offsetP95;
            public float offsetMax;
            public float speedP99;
            public float speedMax;
            public float accelP95;
            public float accelP99;
            public int pops;
            public double inWallPct;
            public int detours;
            public int compJumps;
            public int reacquires;
            public int catchCapped;
            public int breaks;
            public readonly List<string> events = new List<string>();
        }

        const double FrameSec = 1d / 60d;
        // 冲刺：落后 raw ≥ RushLagM 时，速度 > RushSpeed 且比 raw 同期快 RushExcess 以上，持续 ≥ RushMinSec
        const float RushSpeed = 3.5f;
        const float RushExcess = 1.5f;
        const double RushMinSec = 0.15d;
        const float RushLagM = 0.8f;
        const float RawJumpM = 1.5f;
        const float RawJumpSpeed = 10f;
        // 卡住：角色几乎不动而 raw 同期在走，持续 ≥ FreezeMinSec
        const float FreezeSpeed = 0.15f;
        const float FreezeRawSpeed = 0.8f;
        const double FreezeMinSec = 0.6d;
        const float MovingRawSpeed = 0.3f;
        const double WarmupSec = 3d;
        const float PopStepM = 0.08f;
        const double GoneSec = 3d;

        struct S
        {
            public double t;
            public Vector2 p;
        }

        sealed class Track
        {
            public readonly List<S> samples = new List<S>(256);
            public readonly List<double> rawT = new List<double>(4096);
            public readonly List<Vector2> rawP = new List<Vector2>(4096);
            public bool started;
            public double presented;
            public Vector2 display;
            public bool hasDisplay;
            public Vector2 lastVel;
            public bool hasVel;
            public Vector3 lastOut;
            public bool hasOut;
            public double lastStamp;
            public double firstArrival = -1d;
            public double lastArrival;
            public double rushRun;
            public float rushPeak;
            public float rushLag;
            public double rushBehind;
            public double freezeRun;
        }

        // pose 行的 ms 是纠偏输出时刻，不是到达时刻（旧版断档会一次放出整段队列）；
        // 真实到达时刻取同 uid + deviceTime 的 raw 行
        public static List<Pose> LoadSession(string path)
        {
            var arrivals = new Dictionary<string, double>(100000);
            foreach (string line in File.ReadLines(path))
            {
                if (line.IndexOf("\"kind\":\"raw\"", StringComparison.Ordinal) < 0 ||
                    !TryNumber(line, "\"ms\":", 0, out double rms) ||
                    !TryNumber(line, "\\\"time\\\":", 0, out double rdev) ||
                    !TryQuoted(line, "\\\"uid\\\":\\\"", "\\\"", out string ruid))
                    continue;
                string key = ruid + ":" + (long)rdev;
                if (!arrivals.ContainsKey(key))
                    arrivals.Add(key, rms / 1000d);
            }

            var list = new List<Pose>(100000);
            foreach (string line in File.ReadLines(path))
            {
                if (line.IndexOf("\"kind\":\"pose\"", StringComparison.Ordinal) < 0)
                    continue;
                int r = line.IndexOf("\"raw\":{", StringComparison.Ordinal);
                if (r < 0 ||
                    !TryNumber(line, "\"ms\":", 0, out double ms) ||
                    !TryNumber(line, "\"id\":", 0, out double id) ||
                    !TryNumber(line, "\"deviceTime\":", 0, out double dev) ||
                    !TryNumber(line, "\"x\":", r, out double x) ||
                    !TryNumber(line, "\"z\":", r, out double z))
                    continue;
                double arrival = ms / 1000d;
                if (TryQuoted(line, "\"uid\":\"", "\"", out string uid) &&
                    arrivals.TryGetValue(uid + ":" + (long)dev, out double arr))
                    arrival = arr;
                list.Add(new Pose
                {
                    arrival = arrival,
                    id = (int)id,
                    deviceTime = (long)dev,
                    raw = new Vector3((float)x, 0f, (float)z)
                });
            }

            list.Sort((a, b) => a.arrival.CompareTo(b.arrival));
            return list;
        }

        static bool TryQuoted(string s, string key, string end, out string v)
        {
            v = null;
            int i = s.IndexOf(key, StringComparison.Ordinal);
            if (i < 0)
                return false;
            i += key.Length;
            int j = s.IndexOf(end, i, StringComparison.Ordinal);
            if (j < 0)
                return false;
            v = s.Substring(i, j - i);
            return true;
        }

        static bool TryNumber(string s, string key, int from, out double v)
        {
            v = 0d;
            int i = s.IndexOf(key, from, StringComparison.Ordinal);
            if (i < 0)
                return false;
            i += key.Length;
            int j = i;
            while (j < s.Length && (char.IsDigit(s[j]) || s[j] == '-' || s[j] == '.' || s[j] == 'E' || s[j] == 'e' || s[j] == '+'))
                j++;
            return double.TryParse(s.Substring(i, j - i), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        // 离线分析用：每帧回调 (id, 回放时刻, 显示位置, 同时刻 raw)
        public static Action<int, double, Vector2, Vector2> FrameTap;

        public static Result Run(List<Pose> poses, Variant v, UwbVenueWalkGrid wallGrid)
        {
            var res = new Result { name = v.name };
            if (poses.Count == 0)
                return res;

            var clock = new UwbStampClock();
            UwbPositionCorrector corr = v.rawOnly
                ? null
                : new UwbPositionCorrector(v.grid, v.lookahead) { LogSnaps = false, PresentationDelaySec = v.delay };
            var tracks = new Dictionary<int, Track>(32);
            var outs = new List<UwbPositionCorrector.Output>(64);
            var pts = new List<Vector3>(32);
            var times = new List<double>(32);
            var offsets = new List<float>(200000);
            var speeds = new List<float>(400000);
            var accels = new List<float>(400000);
            long frames = 0;
            long inWall = 0;

            double t0 = poses[0].arrival;
            double tEnd = poses[poses.Count - 1].arrival + v.delay + 0.5d;
            int next = 0;
            for (double now = t0; now <= tEnd; now += FrameSec)
            {
                while (next < poses.Count && poses[next].arrival <= now)
                {
                    Pose p = poses[next++];
                    if (!tracks.TryGetValue(p.id, out Track tr))
                    {
                        tr = new Track();
                        tracks.Add(p.id, tr);
                    }

                    if (tr.firstArrival < 0d)
                        tr.firstArrival = now;
                    tr.lastArrival = now;
                    double stamp = clock.Stamp(p.id, p.deviceTime, now);
                    Vector2 xz = new Vector2(p.raw.x, p.raw.z);
                    tr.rawT.Add(stamp);
                    tr.rawP.Add(xz);
                    if (corr != null)
                        corr.Enqueue(p.id, stamp, p.raw, null);
                    else
                        AddSample(tr, stamp, xz, now, v.delay);
                }

                if (corr != null)
                {
                    corr.Drain(now, outs);
                    for (int i = 0; i < outs.Count; i++)
                    {
                        UwbPositionCorrector.Output o = outs[i];
                        Track tr = tracks[o.playerId];
                        Vector3 start = tr.hasOut ? tr.lastOut : o.pos;
                        double prev = tr.hasOut && tr.lastStamp < o.time - 0.001d ? tr.lastStamp : o.time - 0.05d;
                        UwbRoute.Spread(start, corr.DrainWaypoints, o.waypointStart, o.waypointCount, o.pos, prev, o.time, pts, times);
                        for (int k = 0; k < pts.Count; k++)
                            AddSample(tr, times[k], new Vector2(pts[k].x, pts[k].z), now, v.delay);
                        tr.lastOut = o.pos;
                        tr.hasOut = true;
                        tr.lastStamp = o.time;
                    }
                }

                foreach (KeyValuePair<int, Track> kv in tracks)
                {
                    int id = kv.Key;
                    Track tr = kv.Value;
                    if (tr.samples.Count == 0)
                        continue;
                    Vector2 prevDisplay = tr.display;
                    bool hadDisplay = tr.hasDisplay;
                    double rt = Present(tr, now, v.delay);
                    if (!hadDisplay || now - tr.firstArrival < WarmupSec || now - tr.lastArrival > GoneSec)
                        continue;

                    Vector2 vel = (tr.display - prevDisplay) / (float)FrameSec;
                    float speed = vel.magnitude;
                    if (tr.hasVel)
                        accels.Add(Vector2.Distance(vel, tr.lastVel) / (float)FrameSec);
                    tr.lastVel = vel;
                    tr.hasVel = true;
                    Vector2 rawRef = RawAt(tr, rt);
                    FrameTap?.Invoke(id, rt - t0, tr.display, rawRef);
                    float rawSpeed = Vector2.Distance(RawAt(tr, rt + 0.5d), RawAt(tr, rt - 0.5d));
                    frames++;
                    speeds.Add(speed);
                    // 弹跳：单帧走出 PopStepM 以上而 raw 同期慢走（人做不到的瞬移）
                    if (speed * (float)FrameSec > PopStepM && (rawSpeed < 2f || speed > 8f))
                    {
                        res.pops++;
                        res.events.Add($"pop id={id} t={rt - t0:0.00} step={speed * (float)FrameSec:0.00} at=({tr.display.x:0.00},{tr.display.y:0.00}) rawSpd={rawSpeed:0.0}");
                    }
                    if (rawSpeed > MovingRawSpeed)
                        offsets.Add(Vector2.Distance(tr.display, rawRef));
                    if (wallGrid != null && !wallGrid.IsWalkableVenue(tr.display.x, tr.display.y))
                        inWall++;

                    float off = Vector2.Distance(tr.display, rawRef);
                    if (speed > RushSpeed && speed > rawSpeed + RushExcess)
                    {
                        tr.rushRun += FrameSec;
                        tr.rushPeak = Mathf.Max(tr.rushPeak, speed);
                        tr.rushLag = Mathf.Max(tr.rushLag, off);
                        tr.rushBehind = Math.Max(tr.rushBehind, now - v.delay - rt);
                    }
                    else
                    {
                        if (tr.rushLag < RushLagM)
                            tr.rushRun = 0d;
                        else if (CloseRun(ref tr.rushRun, RushMinSec, ref res.rushes, ref res.rushSec))
                        {
                            string cause = "other";
                            if (tr.rushBehind > 0.2d)
                            {
                                res.rushGap++;
                                cause = "gap";
                            }
                            else if (HasRawJump(tr, rt - 2.5d, rt + 0.3d))
                            {
                                res.rushRawJump++;
                                cause = "rawJump";
                            }
                            res.events.Add($"rush id={id} t={rt - t0:0.0} peak={tr.rushPeak:0.0} lag={tr.rushLag:0.0} rawSpd={rawSpeed:0.0} cause={cause}");
                        }
                        tr.rushRun = 0d;
                        tr.rushPeak = 0f;
                        tr.rushLag = 0f;
                        tr.rushBehind = 0d;
                    }

                    if (speed < FreezeSpeed && rawSpeed > FreezeRawSpeed)
                        tr.freezeRun += FrameSec;
                    else if (CloseRun(ref tr.freezeRun, FreezeMinSec, ref res.freezes, ref res.freezeSec))
                        res.events.Add($"freeze id={id} t={rt - t0:0.0} off={off:0.0}");
                }
            }

            foreach (Track tr in tracks.Values)
            {
                if (tr.rushLag >= RushLagM)
                    CloseRun(ref tr.rushRun, RushMinSec, ref res.rushes, ref res.rushSec);
                CloseRun(ref tr.freezeRun, FreezeMinSec, ref res.freezes, ref res.freezeSec);
            }

            res.players = tracks.Count;
            res.seconds = poses[poses.Count - 1].arrival - t0;
            offsets.Sort();
            speeds.Sort();
            accels.Sort();
            res.accelP95 = Pct(accels, 0.95f);
            res.accelP99 = Pct(accels, 0.99f);
            res.offsetP50 = Pct(offsets, 0.5f);
            res.offsetP95 = Pct(offsets, 0.95f);
            res.offsetMax = offsets.Count > 0 ? offsets[offsets.Count - 1] : 0f;
            res.speedP99 = Pct(speeds, 0.99f);
            res.speedMax = speeds.Count > 0 ? speeds[speeds.Count - 1] : 0f;
            res.inWallPct = frames > 0 ? 100d * inWall / frames : 0d;
            if (corr != null)
            {
                res.detours = corr.PathDetours;
                res.compJumps = corr.CompJumps;
                res.reacquires = corr.Reacquires;
                res.catchCapped = corr.CatchUpCapped;
                res.breaks = corr.DecisionBreaks;
            }

            return res;
        }

        static bool CloseRun(ref double run, double minSec, ref int count, ref double total)
        {
            bool hit = run >= minSec;
            if (hit)
            {
                count++;
                total += run;
            }
            run = 0d;
            return hit;
        }

        // raw 自身在此时段有 ≥ RawJumpM、速度 ≥ RawJumpSpeed 的跳变（人不可能做到，属定位重捕）
        static bool HasRawJump(Track tr, double from, double to)
        {
            List<double> ts = tr.rawT;
            for (int i = 1; i < ts.Count; i++)
            {
                if (ts[i] < from)
                    continue;
                if (ts[i] > to)
                    break;
                float d = Vector2.Distance(tr.rawP[i], tr.rawP[i - 1]);
                double el = Math.Max(ts[i] - ts[i - 1], 0.02d);
                if (d >= RawJumpM && d / el >= RawJumpSpeed)
                    return true;
            }
            return false;
        }

        static float Pct(List<float> sorted, float q)
        {
            if (sorted.Count == 0)
                return 0f;
            return sorted[Mathf.Clamp(Mathf.FloorToInt(q * (sorted.Count - 1)), 0, sorted.Count - 1)];
        }

        // 与 VenuePlayerSync.AddSample 一致
        static void AddSample(Track tr, double t, Vector2 p, double now, float delay)
        {
            _ = now;
            List<S> s = tr.samples;
            int c = s.Count;
            if (c > 0 && t < s[c - 1].t - 0.0001d)
                return;

            if (c > 0 && t - s[c - 1].t < 0.0001d)
                s[c - 1] = new S { t = t, p = p };
            else
                s.Add(new S { t = t, p = p });

            double keep = t - Math.Max(1d, delay + 0.75d);
            if (tr.started)
                keep = Math.Min(keep, tr.presented - 0.1d);
            int drop = 0;
            while (drop < s.Count - 2 && s[drop + 1].t < keep)
                drop++;
            if (drop > 0)
                s.RemoveRange(0, drop);
            int maxSamples = Mathf.Clamp(Mathf.CeilToInt((delay + (float)UwbPlayback.MaxRenderLagSec + 1.5f) * 60f), 64, 512);
            if (s.Count > maxSamples)
                s.RemoveRange(0, s.Count - maxSamples);
        }

        // 与 VenuePlayerSync.Present / Evaluate 一致（含断档后倍速追回）
        static double Present(Track tr, double now, float delay)
        {
            List<S> s = tr.samples;
            int last = s.Count - 1;
            double rt = s.Count == 1 ? s[0].t : now - delay;
            if (tr.started && s.Count > 1)
            {
                double behind = rt - tr.presented;
                if (behind > 0d && behind < UwbPlayback.MaxRenderLagSec)
                    rt = Math.Min(rt, tr.presented + FrameSec * UwbPlayback.CatchUpRate);
            }
            if (rt > s[last].t)
                rt = s[last].t;
            if (rt < s[0].t)
                rt = s[0].t;
            if (tr.started && rt < tr.presented)
                rt = tr.presented;

            Vector2 pos;
            if (rt <= s[0].t)
                pos = s[0].p;
            else if (rt >= s[last].t)
                pos = s[last].p;
            else
            {
                int i = 0;
                while (i < last - 1 && s[i + 1].t < rt)
                    i++;
                double span = s[i + 1].t - s[i].t;
                float u = span > 0.00001d ? (float)((rt - s[i].t) / span) : 1f;
                pos = Vector2.Lerp(s[i].p, s[i + 1].p, u);
            }

            tr.display = pos;
            tr.hasDisplay = true;
            tr.presented = rt;
            tr.started = true;
            return rt;
        }

        static Vector2 RawAt(Track tr, double t)
        {
            List<double> ts = tr.rawT;
            int n = ts.Count;
            if (t <= ts[0])
                return tr.rawP[0];
            if (t >= ts[n - 1])
                return tr.rawP[n - 1];
            int lo = 0;
            int hi = n - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (ts[mid] <= t)
                    lo = mid;
                else
                    hi = mid;
            }

            double span = ts[hi] - ts[lo];
            float u = span > 1e-6 ? (float)((t - ts[lo]) / span) : 1f;
            return Vector2.Lerp(tr.rawP[lo], tr.rawP[hi], u);
        }

        public static string BuildReport(string session, List<Result> results)
        {
            var sb = new StringBuilder();
            Result first = results.Count > 0 ? results[0] : null;
            sb.Append("### ").Append(session).Append('\n');
            if (first != null)
                sb.Append($"标签 {first.players} 个，时长 {first.seconds:0}s\n\n");
            sb.Append("| 方案 | 落后冲刺(raw跳变/断档追回/其他) | 冲刺总秒 | 卡住次数 | 卡住总秒 | 偏离raw p50 | p95 | max | 速度p99 | 速度max | 加速度p95 | p99 | 弹跳帧 | 进墙帧% | 补路/跳区/重新起始/追赶限速/定案断点 |\n");
            sb.Append("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|\n");
            foreach (Result r in results)
            {
                sb.Append($"| {r.name} | {r.rushes} ({r.rushRawJump}/{r.rushGap}/{r.rushes - r.rushRawJump - r.rushGap}) | {r.rushSec:0.0} | {r.freezes} | {r.freezeSec:0.0} | " +
                          $"{r.offsetP50:0.00} | {r.offsetP95:0.00} | {r.offsetMax:0.0} | {r.speedP99:0.0} | {r.speedMax:0.0} | {r.accelP95:0.0} | {r.accelP99:0.0} | {r.pops} | " +
                          $"{r.inWallPct:0.00} | {r.detours}/{r.compJumps}/{r.reacquires}/{r.catchCapped}/{r.breaks} |\n");
            }
            sb.Append('\n');
            return sb.ToString();
        }
    }
}
#endif
