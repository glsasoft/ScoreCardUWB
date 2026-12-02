using System;
using System.Collections.Generic;
using UnityEngine;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// 几何纠偏，按 raw 时间（秒）推进，带「提前看」：
    /// - 点先入队，过 LookaheadSec 才处理；处理时能看到之后 LookaheadSec 内的 raw
    /// - 飞点门限：速度超过 SpikeSpeed 的跳点先挂起，持续一段时间才接受
    /// - 抗抖：站立 StillRadius 内钉住；走动时沿前进方向快跟、横向慢跟
    /// - raw 可走 → 直跟；进墙 → 投影到当前连通区最近可走点
    /// - 直线穿墙 → 以前方窗口里 raw 最远处为终点规划一次最短路，按「路长 ÷ 剩余时间」匀速走完，
    ///   不随每包 raw 重规划；上限 MaxPlanSpeed
    /// - raw 长时间落在别的连通区（无路可走）→ 直接跳过去
    /// </summary>
    public sealed class UwbPositionCorrector
    {
        public struct Output
        {
            public int playerId;
            public double time;
            public Vector3 raw;
            public Vector3 pos;
            public object payload;
            public string mode;
            // 本点与上一输出点之间的折线拐点，位于 DrainWaypoints[waypointStart, waypointStart + waypointCount)
            public int waypointStart;
            public int waypointCount;
        }

        struct Entry
        {
            public double time;
            public Vector3 pos;
            public object payload;
        }

        const float LogSnapJumpM = 0.5f;
        const float PathSampleStepM = 0.35f;

        const float SpikeSpeed = 7f;
        const float SpikeMinM = 0.8f;
        const float SpikeClusterM = 1.5f;
        const float SpikeConfirmSec = 0.25f;
        const float JumpRampSpeed = 3f;
        const float MaxStepSec = 3f;
        const double StarveMarginSec = 0.15d;

        // 站立：离锚点 StillRadius 内钉住；最近 StillWindowSec 内净位移与散布都小才判回站立
        const float StillRadiusM = 0.5f;
        const float StillWindowSec = 1f;
        const float StillNetM = 0.35f;
        const float StillSpreadM = 0.35f;
        const float VelWindowSec = 0.4f;
        const float AlongTauSec = 0.08f;
        const float LateralTauSec = 0.4f;
        const float SlowTauSec = 0.2f;

        const float MaxDirectSpeed = 6f;
        const float CatchUpSec = 1f;
        const float MaxPlanSpeed = 6f;
        const float MinPlanSec = 0.15f;
        const float OtherComponentJumpSec = 0.8f;


        const int StickyRays = 16;
        const float StickyStepM = 0.25f;
        const float StickySlackM = 0.6f;

        sealed class Track
        {
            public readonly List<Entry> queue = new List<Entry>(128);

            public Vector2 lastOut;
            public bool hasLast;
            public double lastTime;
            public bool hasTime;

            public Vector2 acceptedRaw;
            public double acceptedTime;
            public bool hasAccepted;
            public Vector2 pendingRaw;
            public double pendingSince;
            public bool hasPending;

            public Vector2 smooth;
            public Vector2 anchor;
            public Vector2 vel;
            public bool hasSmooth;
            public bool moving;
            public readonly List<double> histTime = new List<double>(64);
            public readonly List<Vector2> histPos = new List<Vector2>(64);

            public double otherCompSince = -1d;

            public readonly List<Vector2> plan = new List<Vector2>(32);
            public bool hasPlan;
            public float planLen;
            public float planDone;
            public float planSpeed;
            public double planEnd;
        }

        readonly UwbVenueWalkGrid _grid;
        readonly Dictionary<int, Track> _tracks = new Dictionary<int, Track>(64);
        readonly List<Vector2> _pathScratch = new List<Vector2>(64);
        readonly List<Vector3> _waypointScratch = new List<Vector3>(32);
        readonly List<Vector3> _drainWaypoints = new List<Vector3>(256);

        public float LookaheadSec { get; set; }
        /// <summary>播放端总延迟（秒），用于断档时提前出点；0 表示不启用。</summary>
        public float PresentationDelaySec { get; set; }
        public bool LogSnaps { get; set; } = true;
        public List<Vector3> DrainWaypoints => _drainWaypoints;

        public int Outputs { get; private set; }
        public int Moved { get; private set; }
        public int Reacquires { get; private set; }
        public int SideFlipBlocked { get; private set; }
        public int SegmentBlocked { get; private set; }
        public int PathDetours { get; private set; }
        public int SpikeHeld { get; private set; }
        public int SpikeAccepted { get; private set; }
        public int CompJumps { get; private set; }
        public int JumpRamps { get; private set; }
        public int Plans { get; private set; }
        public int PlanSpeedCapped { get; private set; }
        public float MaxDisplacement { get; private set; }
        public double SumDisplacement { get; private set; }

        public UwbPositionCorrector(UwbVenueWalkGrid grid, float lookaheadSec)
        {
            _grid = grid;
            LookaheadSec = Mathf.Max(0f, lookaheadSec);
        }

        public void ResetStats()
        {
            Outputs = 0;
            Moved = 0;
            Reacquires = 0;
            SideFlipBlocked = 0;
            SegmentBlocked = 0;
            PathDetours = 0;
            SpikeHeld = 0;
            SpikeAccepted = 0;
            CompJumps = 0;
            JumpRamps = 0;
            Plans = 0;
            PlanSpeedCapped = 0;
            MaxDisplacement = 0f;
            SumDisplacement = 0d;
        }

        public void TranslateVenue(Vector3 venueDelta)
        {
            Vector2 xz = new Vector2(venueDelta.x, venueDelta.z);
            if (xz.sqrMagnitude < 1e-12f)
                return;
            foreach (Track t in _tracks.Values)
            {
                t.lastOut += xz;
                t.acceptedRaw += xz;
                t.pendingRaw += xz;
                t.smooth += xz;
                t.anchor += xz;
                for (int i = 0; i < t.histPos.Count; i++)
                    t.histPos[i] += xz;
                for (int i = 0; i < t.plan.Count; i++)
                    t.plan[i] += xz;
                for (int i = 0; i < t.queue.Count; i++)
                {
                    Entry e = t.queue[i];
                    e.pos += venueDelta;
                    t.queue[i] = e;
                }
            }
        }

        /// <summary>入队一个 raw 点（time 需对同一玩家单调递增）。结果由 Drain 在 time + LookaheadSec 之后给出。</summary>
        public void Enqueue(int playerId, double time, Vector3 venuePos, object payload)
        {
            if (!_tracks.TryGetValue(playerId, out Track t))
            {
                t = new Track();
                _tracks.Add(playerId, t);
            }

            t.queue.Add(new Entry { time = time, pos = venuePos, payload = payload });
        }

        /// <summary>处理所有 time ≤ now - LookaheadSec 的点；output 与 DrainWaypoints 在下次调用前有效。</summary>
        public void Drain(double now, List<Output> output)
        {
            output.Clear();
            _drainWaypoints.Clear();
            foreach (KeyValuePair<int, Track> kv in _tracks)
            {
                Track t = kv.Value;
                double due = now - LookaheadSec;
                // 源断档后播放端快要没点可放：本玩家不再等提前看，立刻出点，断档容忍度回到整段总延迟
                if (PresentationDelaySec > 0f && t.hasTime &&
                    t.lastTime < now - PresentationDelaySec + StarveMarginSec)
                    due = now;
                int n = 0;
                while (n < t.queue.Count && t.queue[n].time <= due)
                {
                    ConditionFuture(t, n);
                    Entry e = t.queue[n];
                    _waypointScratch.Clear();
                    Vector2 outXz = Process(kv.Key, t, e, n + 1, _waypointScratch, out string mode);
                    output.Add(new Output
                    {
                        playerId = kv.Key,
                        time = e.time,
                        raw = e.pos,
                        pos = new Vector3(outXz.x, e.pos.y, outXz.y),
                        payload = e.payload,
                        mode = mode,
                        waypointStart = _drainWaypoints.Count,
                        waypointCount = _waypointScratch.Count
                    });
                    _drainWaypoints.AddRange(_waypointScratch);
                    n++;
                }

                if (n > 0)
                    t.queue.RemoveRange(0, n);
            }
        }

        public void Clear()
        {
            _tracks.Clear();
        }

        /// <summary>
        /// 用前方窗口预处理 raw：一闪即回的飞点直接抹掉；落地不回的跳变改成以跳点为中心、约 JumpRampSpeed 的匀速过渡，
        /// 角色提前起步、不再「先卡住再冲」。start 为即将处理的点。
        /// </summary>
        void ConditionFuture(Track t, int start)
        {
            List<Entry> q = t.queue;
            for (int j = start + 1; j < q.Count; j++)
            {
                Vector2 prev = Xz(q[j - 1].pos);
                Vector2 cur = Xz(q[j].pos);
                float d = Vector2.Distance(prev, cur);
                float el = Mathf.Max((float)(q[j].time - q[j - 1].time), 0.02f);
                if (d <= SpikeMinM || d / el <= SpikeSpeed)
                    continue;

                int k = j;
                while (k + 1 < q.Count && Vector2.Distance(Xz(q[k + 1].pos), cur) <= SpikeClusterM)
                    k++;
                bool persisted = q[k].time - q[j].time >= SpikeConfirmSec;
                if (!persisted && k + 1 >= q.Count)
                    return;

                if (!persisted)
                {
                    Vector2 after = Xz(q[k + 1].pos);
                    double t0 = q[j - 1].time;
                    double span = Math.Max(q[k + 1].time - t0, 1e-3);
                    for (int m = j; m <= k; m++)
                        SetXz(q, m, Vector2.Lerp(prev, after, (float)((q[m].time - t0) / span)));
                    SpikeHeld++;
                    j = k;
                    continue;
                }

                Vector2 delta = cur - prev;
                double tj = q[j].time;
                double maxHalf = tj - q[start].time;
                double ramp = Math.Min(Math.Max(d / JumpRampSpeed, 0.3d), 2d * maxHalf);
                if (ramp < 0.05d)
                    continue;
                double ts = tj - ramp * 0.5d;
                double te = ts + ramp;
                for (int m = start; m < q.Count && q[m].time < te; m++)
                {
                    if (q[m].time < ts)
                        continue;
                    float u = (float)((q[m].time - ts) / ramp);
                    Vector2 p = Xz(q[m].pos);
                    SetXz(q, m, m < j ? p + delta * u : p - delta * (1f - u));
                }
                JumpRamps++;
            }
        }

        static Vector2 Xz(Vector3 v)
        {
            return new Vector2(v.x, v.z);
        }

        static void SetXz(List<Entry> q, int i, Vector2 p)
        {
            Entry e = q[i];
            e.pos = new Vector3(p.x, e.pos.y, p.y);
            q[i] = e;
        }

        Vector2 Process(int playerId, Track t, Entry e, int futureStart, List<Vector3> waypoints, out string modeOut)
        {
            double time = e.time;
            // 上限放宽到 MaxStepSec：源断档后一步就能跟上，时间上的过渡交给播放端按时间戳插值
            float dt = t.hasTime ? Mathf.Clamp((float)(time - t.lastTime), 0.005f, MaxStepSec) : 0.02f;
            t.lastTime = time;
            t.hasTime = true;

            Vector2 raw = new Vector2(e.pos.x, e.pos.z);
            string mode = "raw";

            Vector2 gated = GateSpike(t, raw, time, dt, ref mode);
            Vector2 filtered = Smooth(t, gated, time, dt, ref mode);
            float speed = t.vel.magnitude;

            Vector2 ideal = filtered;
            if (_grid != null && _grid.Ready)
            {
                ideal = ChooseIdeal(t, filtered, time, out bool forceJump, ref mode);
                if (forceJump)
                    t.hasPlan = false;
                else if (t.hasLast)
                    ideal = FollowOrPlan(t, futureStart, time, t.lastOut, ideal, dt, speed, waypoints, ref mode);
            }

            float disp = Vector2.Distance(ideal, raw);
            float step = t.hasLast ? Vector2.Distance(ideal, t.lastOut) : 0f;
            Outputs++;
            SumDisplacement += disp;
            if (disp > 0.3f)
                Moved++;
            if (disp > MaxDisplacement)
                MaxDisplacement = disp;

            if (LogSnaps && step >= LogSnapJumpM)
            {
                Debug.LogWarning(
                    $"[UwbCorrectSnap] id={playerId} mode={mode} " +
                    $"raw=({raw.x:0.##},{raw.y:0.##}) out=({ideal.x:0.##},{ideal.y:0.##}) " +
                    $"shift={disp:0.###}m step={step:0.###}m dt={dt:0.###}s spd={speed:0.##} " +
                    $"wp={waypoints.Count}");
            }

            t.lastOut = ideal;
            t.hasLast = true;
            modeOut = mode;
            return ideal;
        }

        Vector2 GateSpike(Track t, Vector2 raw, double time, float dt, ref string mode)
        {
            if (!t.hasAccepted)
            {
                Accept(t, raw, time);
                return raw;
            }

            float dist = Vector2.Distance(raw, t.acceptedRaw);
            float elapsed = Mathf.Max((float)(time - t.acceptedTime), dt);
            if (dist <= SpikeMinM || dist / elapsed <= SpikeSpeed)
            {
                Accept(t, raw, time);
                return raw;
            }

            if (!t.hasPending || Vector2.Distance(raw, t.pendingRaw) > SpikeClusterM)
            {
                t.pendingRaw = raw;
                t.pendingSince = time;
                t.hasPending = true;
            }
            else
            {
                t.pendingRaw = raw;
                if (time - t.pendingSince >= SpikeConfirmSec)
                {
                    SpikeAccepted++;
                    mode = "spikeOk";
                    Accept(t, raw, time);
                    return raw;
                }
            }

            SpikeHeld++;
            mode = "spikeHold";
            return t.acceptedRaw;
        }

        static void Accept(Track t, Vector2 raw, double time)
        {
            t.acceptedRaw = raw;
            t.acceptedTime = time;
            t.hasAccepted = true;
            t.hasPending = false;
        }

        Vector2 Smooth(Track t, Vector2 p, double time, float dt, ref string mode)
        {
            t.histTime.Add(time);
            t.histPos.Add(p);
            int drop = 0;
            while (drop < t.histTime.Count - 1 && t.histTime[drop] < time - StillWindowSec)
                drop++;
            if (drop > 0)
            {
                t.histTime.RemoveRange(0, drop);
                t.histPos.RemoveRange(0, drop);
            }

            if (!t.hasSmooth)
            {
                t.smooth = p;
                t.anchor = p;
                t.vel = Vector2.zero;
                t.moving = false;
                t.hasSmooth = true;
                return p;
            }

            // 相邻包速度在 45Hz 下噪声很大，用 VelWindowSec 内位移估速度
            int k = 0;
            while (k < t.histTime.Count - 1 && t.histTime[k] < time - VelWindowSec)
                k++;
            float span = (float)(time - t.histTime[k]);
            t.vel = span > 0.05f ? (p - t.histPos[k]) / span : Vector2.zero;
            float speed = t.vel.magnitude;

            if (!t.moving)
            {
                if (Vector2.Distance(p, t.anchor) <= StillRadiusM)
                {
                    t.smooth = t.anchor;
                    return t.anchor;
                }

                t.moving = true;
            }
            else if (time - t.histTime[0] >= StillWindowSec * 0.8f && IsStillWindow(t, p))
            {
                t.moving = false;
                t.anchor = t.smooth;
                mode = "still";
                return t.smooth;
            }

            Vector2 d = p - t.smooth;
            if (speed > 0.4f)
            {
                Vector2 h = t.vel / speed;
                Vector2 along = Vector2.Dot(d, h) * h;
                Vector2 lateral = d - along;
                t.smooth += along * Alpha(dt, AlongTauSec) + lateral * Alpha(dt, LateralTauSec);
            }
            else
            {
                t.smooth += d * Alpha(dt, SlowTauSec);
            }

            return t.smooth;
        }

        static bool IsStillWindow(Track t, Vector2 p)
        {
            if (Vector2.Distance(p, t.histPos[0]) >= StillNetM)
                return false;
            Vector2 mean = Vector2.zero;
            for (int i = 0; i < t.histPos.Count; i++)
                mean += t.histPos[i];
            mean /= t.histPos.Count;
            for (int i = 0; i < t.histPos.Count; i++)
            {
                if (Vector2.Distance(t.histPos[i], mean) >= StillSpreadM)
                    return false;
            }
            return true;
        }

        static float Alpha(float dt, float tau)
        {
            return 1f - Mathf.Exp(-dt / tau);
        }

        Vector2 ChooseIdeal(Track t, Vector2 p, double time, out bool forceJump, ref string mode)
        {
            forceJump = false;

            Vector2 near = p;
            bool walkable = _grid.IsWalkableVenue(p.x, p.y);
            if (!walkable)
            {
                Reacquires++;
                if (!_grid.TryProjectToWalkable(p.x, p.y, out near))
                {
                    mode = "hold";
                    return t.hasLast ? t.lastOut : p;
                }
                mode = mode == "raw" ? "projectRaw" : mode + "+project";

                // raw 在障碍里时最近点会在障碍两侧来回翻：优先选角色能直线走到的那一侧
                if (t.hasLast && TryProjectSticky(p, t.lastOut, Vector2.Distance(near, p), out Vector2 sticky))
                {
                    if (Vector2.Distance(sticky, near) > 0.05f)
                        mode = mode + "+sticky";
                    near = sticky;
                }
            }

            if (!t.hasLast ||
                !_grid.TryGetComponentId(t.lastOut.x, t.lastOut.y, out int preferComp) ||
                !_grid.TryGetComponentId(near.x, near.y, out int nearComp) ||
                nearComp == preferComp)
            {
                t.otherCompSince = -1d;
                return near;
            }

            // raw 落在别的连通区：先留在本区离 raw 最近处，持续够久才跳过去
            if (t.otherCompSince < 0d)
                t.otherCompSince = time;
            if (time - t.otherCompSince >= OtherComponentJumpSec)
            {
                t.otherCompSince = -1d;
                CompJumps++;
                forceJump = true;
                mode = mode + "+compJump";
                return near;
            }

            if (_grid.TryProjectToWalkable(p.x, p.y, preferComp, out Vector2 sameSide))
            {
                mode = mode + "+sameComp";
                return sameSide;
            }

            return t.lastOut;
        }

        bool TryProjectSticky(Vector2 raw, Vector2 lastOut, float nearestDist, out Vector2 best)
        {
            best = default;
            if (!_grid.TryGetComponentId(lastOut.x, lastOut.y, out int comp))
                return false;

            float maxR = nearestDist + StickySlackM;
            float bestScore = float.PositiveInfinity;
            for (int d = 0; d < StickyRays; d++)
            {
                float a = d * (Mathf.PI * 2f / StickyRays);
                Vector2 dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                for (float r = StickyStepM; r <= maxR + 1e-3f; r += StickyStepM)
                {
                    Vector2 c = raw + dir * r;
                    if (!_grid.TryGetComponentId(c.x, c.y, out int cc) || cc != comp)
                        continue;
                    if (_grid.SegmentWalkable(lastOut, c))
                    {
                        float score = Vector2.Distance(c, lastOut) + r;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            best = c;
                        }
                    }
                    break;
                }
            }

            return bestScore < float.PositiveInfinity;
        }

        Vector2 FollowOrPlan(
            Track t,
            int futureStart,
            double time,
            Vector2 from,
            Vector2 want,
            float dt,
            float rawSpeed,
            List<Vector3> waypoints,
            ref string mode)
        {
            if (t.hasPlan)
                return AdvancePlan(t, time, dt, waypoints, ref mode);

            float gap = Vector2.Distance(from, want);
            if (gap < 0.02f)
                return want;

            if (_grid.SegmentWalkable(from, want))
                return StraightToward(from, want, MaxDirectSpeed * dt, waypoints, ref mode);

            SegmentBlocked++;

            // 以前方窗口里能到达的最远 raw 为终点，只规划这一次
            Vector2 goal = want;
            double goalTime = time;
            PickPlanGoal(t, futureStart, time, from, ref goal, ref goalTime);

            _pathScratch.Clear();
            if (!_grid.TryFindPath(from, goal, _pathScratch) || _pathScratch.Count < 2)
                return SlideAlongEdge(from, want, gap, rawSpeed, dt, ref mode);

            PathDetours++;
            _grid.SimplifyPath(_pathScratch);
            ShortcutPathEnds(_pathScratch, from, goal);
            float plen = PathLength(_pathScratch);
            float chord = Mathf.Max(Vector2.Distance(from, goal), 0.2f);
            float spanSec = (float)(goalTime - time);
            float planSpeed;
            if (spanSec >= MinPlanSec)
            {
                planSpeed = plen / spanSec;
            }
            else
            {
                // 无提前量（LookaheadSec=0）：退回按 raw 速度×绕路比追，至少 CatchUpSec 内追上
                planSpeed = Mathf.Max(rawSpeed * (plen / chord), plen / CatchUpSec);
                spanSec = 0f;
            }

            if (planSpeed > MaxPlanSpeed)
            {
                PlanSpeedCapped++;
                planSpeed = MaxPlanSpeed;
            }

            Plans++;
            mode = mode + "+plan";
            t.plan.Clear();
            t.plan.AddRange(_pathScratch);
            t.planLen = plen;
            t.planDone = 0f;
            t.planSpeed = Mathf.Max(planSpeed, 0.3f);
            t.planEnd = spanSec > 0f ? goalTime : time + plen / t.planSpeed;
            t.hasPlan = true;
            return AdvancePlan(t, time, dt, waypoints, ref mode);
        }

        void PickPlanGoal(Track t, int futureStart, double time, Vector2 from, ref Vector2 goal, ref double goalTime)
        {
            if (!_grid.TryGetComponentId(from.x, from.y, out int comp))
                return;

            Vector2 prev = t.acceptedRaw;
            double prevTime = time;
            Vector2 best = goal;
            double bestTime = time;
            for (int i = futureStart; i < t.queue.Count; i++)
            {
                Entry f = t.queue[i];
                if (f.time > time + LookaheadSec + 1e-6)
                    break;
                Vector2 p = new Vector2(f.pos.x, f.pos.z);
                float elapsed = Mathf.Max((float)(f.time - prevTime), 0.02f);
                // 前方的飞点不当终点
                if (Vector2.Distance(p, prev) > SpikeMinM && Vector2.Distance(p, prev) / elapsed > SpikeSpeed)
                    continue;
                prev = p;
                prevTime = f.time;

                Vector2 c = p;
                if (!_grid.TryGetComponentId(c.x, c.y, out int cc) || cc != comp)
                {
                    if (!_grid.TryProjectToWalkable(p.x, p.y, comp, out c))
                        continue;
                }

                best = c;
                bestTime = f.time;
            }

            goal = best;
            goalTime = bestTime;
        }

        Vector2 AdvancePlan(Track t, double time, float dt, List<Vector3> waypoints, ref string mode)
        {
            float step = t.planSpeed * dt;
            // 到点还没走完（被限速）：按上限继续走，不瞬移
            if (time >= t.planEnd)
                step = Mathf.Max(step, MaxPlanSpeed * dt);
            step = Mathf.Min(step, t.planLen - t.planDone);

            float d0 = t.planDone;
            t.planDone += step;
            FillPlanWaypoints(t.plan, d0, t.planDone, waypoints);
            Vector2 p = PointAtDistance(t.plan, t.planDone);
            if (t.planDone >= t.planLen - 1e-3f)
                t.hasPlan = false;
            mode = mode + "+planStep";
            return p;
        }

        Vector2 SlideAlongEdge(Vector2 from, Vector2 want, float gap, float rawSpeed, float dt, ref string mode)
        {
            SideFlipBlocked++;
            mode = mode + "+nopath";
            Vector2 edge = LastWalkableOnSegment(from, want);
            float soft = Mathf.Max(rawSpeed, 1f) * dt;
            if (Vector2.Distance(from, edge) < 0.05f && gap > 0.2f)
            {
                Vector2 slid = Vector2.MoveTowards(from, want, Mathf.Min(soft, gap));
                if (_grid.IsWalkableVenue(slid.x, slid.y) && _grid.SegmentWalkable(from, slid))
                    return slid;
                if (_grid.TryProjectToWalkable(slid.x, slid.y, out Vector2 p) &&
                    _grid.SegmentWalkable(from, p) &&
                    Vector2.Distance(from, p) <= soft + 0.05f)
                    return p;
            }

            return edge;
        }

        Vector2 StraightToward(Vector2 from, Vector2 want, float allow, List<Vector3> waypoints, ref string mode)
        {
            float gap = Vector2.Distance(from, want);
            if (gap <= allow)
            {
                if (gap >= PathSampleStepM * 1.5f)
                    DensifySegment(from, want, waypoints);
                return want;
            }

            Vector2 step = Vector2.MoveTowards(from, want, allow);
            DensifySegment(from, step, waypoints);
            mode = mode + "+cap";
            return step;
        }

        void ShortcutPathEnds(List<Vector2> path, Vector2 from, Vector2 want)
        {
            if (path == null || path.Count < 2)
                return;

            path[0] = from;
            path[path.Count - 1] = want;

            for (int j = path.Count - 1; j >= 2; j--)
            {
                if (!_grid.SegmentWalkable(from, path[j]))
                    continue;
                path.RemoveRange(1, j - 1);
                break;
            }
        }

        static float PathLength(List<Vector2> path)
        {
            float len = 0f;
            for (int i = 1; i < path.Count; i++)
                len += Vector2.Distance(path[i - 1], path[i]);
            return len;
        }

        static Vector2 PointAtDistance(List<Vector2> path, float dist)
        {
            if (path.Count == 0)
                return default;
            float left = Mathf.Max(0f, dist);
            for (int i = 1; i < path.Count; i++)
            {
                float seg = Vector2.Distance(path[i - 1], path[i]);
                if (seg >= left)
                    return seg < 1e-5f ? path[i] : Vector2.Lerp(path[i - 1], path[i], left / seg);
                left -= seg;
            }

            return path[path.Count - 1];
        }

        // 本步 [d0, d1] 内的拐点必须带上，否则直线插值会切角穿墙；长段再按 PathSampleStepM 加密
        static void FillPlanWaypoints(List<Vector2> path, float d0, float d1, List<Vector3> waypoints)
        {
            float acc = 0f;
            for (int i = 1; i < path.Count && waypoints.Count < 24; i++)
            {
                float seg = Vector2.Distance(path[i - 1], path[i]);
                float s0 = Mathf.Max(d0, acc);
                float s1 = Mathf.Min(d1, acc + seg);
                if (seg > 1e-5f && s1 > s0 + 1e-4f)
                {
                    int n = Mathf.FloorToInt((s1 - s0) / PathSampleStepM);
                    for (int k = 1; k <= n; k++)
                    {
                        float u = (s0 + (s1 - s0) * k / (n + 1f) - acc) / seg;
                        Vector2 p = Vector2.Lerp(path[i - 1], path[i], u);
                        waypoints.Add(new Vector3(p.x, 0f, p.y));
                    }

                    if (acc + seg < d1 - 1e-4f)
                        waypoints.Add(new Vector3(path[i].x, 0f, path[i].y));
                }

                acc += seg;
                if (acc >= d1)
                    break;
            }
        }

        Vector2 LastWalkableOnSegment(Vector2 from, Vector2 to)
        {
            if (_grid.IsWalkableVenue(to.x, to.y) && _grid.SegmentWalkable(from, to))
                return to;
            if (!_grid.IsWalkableVenue(from.x, from.y))
            {
                if (_grid.TryProjectToWalkable(from.x, from.y, out Vector2 s))
                    return s;
                return from;
            }

            Vector2 lo = from;
            Vector2 hi = to;
            for (int i = 0; i < 14; i++)
            {
                Vector2 mid = (lo + hi) * 0.5f;
                if (_grid.IsWalkableVenue(mid.x, mid.y) && _grid.SegmentWalkable(from, mid))
                    lo = mid;
                else
                    hi = mid;
            }

            return lo;
        }

        void DensifySegment(Vector2 from, Vector2 to, List<Vector3> waypoints)
        {
            if (waypoints == null)
                return;
            float len = Vector2.Distance(from, to);
            if (len < PathSampleStepM * 1.5f)
                return;
            int n = Mathf.Clamp(Mathf.FloorToInt(len / PathSampleStepM), 1, 6);
            for (int i = 1; i <= n; i++)
            {
                float u = i / (n + 1f);
                Vector2 p = Vector2.Lerp(from, to, u);
                waypoints.Add(new Vector3(p.x, 0f, p.y));
            }
        }
    }
}
