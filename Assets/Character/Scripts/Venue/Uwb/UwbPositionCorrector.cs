using System.Collections.Generic;
using UnityEngine;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// 几何纠偏，按 raw 时间（秒）推进：
    /// - 飞点门限：速度超过 SpikeSpeed 的跳点先挂起，持续一段时间才接受
    /// - 抗抖：站立 StillRadius 内钉住；走动时沿前进方向快跟、横向慢跟
    /// - raw 可走 → 直跟；进墙 → 投影到当前连通区最近可走点
    /// - 直线穿墙 → 沿最短路推进，速度 = max(raw 速度×绕路比, 落后量/CatchUpSec)，上限 MaxCatchSpeed
    /// - raw 长时间落在别的连通区（无路可走）→ 直接跳过去
    /// </summary>
    public sealed class UwbPositionCorrector
    {
        const float LogSnapJumpM = 0.5f;
        const float PathSampleStepM = 0.35f;
        const float MaxPathMeters = 10f;

        const float SpikeSpeed = 7f;
        const float SpikeMinM = 0.8f;
        const float SpikeClusterM = 1.5f;
        const float SpikeConfirmSec = 0.25f;

        // 站立：离锚点 StillRadius 内钉住；最近 StillWindowSec 内净位移与散布都小才判回站立
        const float StillRadiusM = 0.5f;
        const float StillWindowSec = 1f;
        const float StillNetM = 0.35f;
        const float StillSpreadM = 0.35f;
        const float VelWindowSec = 0.4f;
        const float AlongTauSec = 0.08f;
        const float LateralTauSec = 0.4f;
        const float SlowTauSec = 0.2f;

        const float MaxDirectSpeed = 12f;
        const float CatchUpSec = 0.6f;
        const float MaxCatchSpeed = 10f;
        const float OtherComponentJumpSec = 0.8f;

        // 绕路超过 max(LongDetourMinM, 直线×LongDetourRatio) 视为长绕：先等 LongDetourWaitSec
        const float LongDetourMinM = 3f;
        const float LongDetourRatio = 2.5f;
        const float LongDetourWaitSec = 1.5f;
        // 直线上不可走总长不超过此值才允许直穿；墙按「厚度 + 2×人体半径 0.15m」被堵，取 0.35m 避免穿过实墙
        const float ThinObstacleM = 0.35f;

        const int StickyRays = 16;
        const float StickyStepM = 0.25f;
        const float StickySlackM = 0.6f;

        sealed class Track
        {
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
            public double waitSince = -1d;
        }

        readonly UwbVenueWalkGrid _grid;
        readonly Dictionary<int, Track> _tracks = new Dictionary<int, Track>(64);
        readonly List<Vector2> _pathScratch = new List<Vector2>(64);
        readonly List<Vector3> _waypointScratch = new List<Vector3>(32);

        public int Outputs { get; private set; }
        public int ViterbiRuns { get; private set; }
        public int Moved { get; private set; }
        public int Breaks { get; private set; }
        public int Reacquires { get; private set; }
        public int SideFlipBlocked { get; private set; }
        public int SegmentBlocked { get; private set; }
        public int PathDetours { get; private set; }
        public int SpikeHeld { get; private set; }
        public int SpikeAccepted { get; private set; }
        public int CompJumps { get; private set; }
        public int ThinCrossings { get; private set; }
        public int LongDetourHolds { get; private set; }
        public float MaxDisplacement { get; private set; }
        public double SumDisplacement { get; private set; }
        public float LagSeconds { get; private set; }

        public UwbPositionCorrector(UwbVenueWalkGrid grid, int lagFrames, float presentationDelaySec = 2f)
        {
            _grid = grid;
            _ = lagFrames;
            LagSeconds = Mathf.Clamp(presentationDelaySec, 0.5f, 3f);
        }

        public void ResetStats()
        {
            Outputs = 0;
            ViterbiRuns = 0;
            Moved = 0;
            Breaks = 0;
            Reacquires = 0;
            SideFlipBlocked = 0;
            SegmentBlocked = 0;
            PathDetours = 0;
            SpikeHeld = 0;
            SpikeAccepted = 0;
            CompJumps = 0;
            ThinCrossings = 0;
            LongDetourHolds = 0;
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
            }
        }

        public bool Submit(
            int playerId,
            double time,
            Vector3 venuePos,
            float yaw,
            out Vector3 outPos,
            out float outYaw,
            out double outTime,
            out Vector3 outRaw,
            List<Vector3> waypoints)
        {
            outRaw = venuePos;
            outYaw = yaw;
            outTime = time;
            waypoints?.Clear();

            if (!_tracks.TryGetValue(playerId, out Track t))
            {
                t = new Track();
                _tracks.Add(playerId, t);
            }

            float dt = t.hasTime ? Mathf.Clamp((float)(time - t.lastTime), 0.005f, 0.3f) : 0.02f;
            t.lastTime = time;
            t.hasTime = true;

            Vector2 raw = new Vector2(venuePos.x, venuePos.z);
            string mode = "raw";

            Vector2 gated = GateSpike(t, raw, time, dt, ref mode);
            Vector2 filtered = Smooth(t, gated, time, dt, ref mode);
            float speed = t.vel.magnitude;

            Vector2 ideal = filtered;
            if (_grid != null && _grid.Ready)
            {
                ideal = ChooseIdeal(t, filtered, time, out bool forceJump, ref mode);
                if (t.hasLast && !forceJump)
                    ideal = FollowOrDetour(t, time, t.lastOut, ideal, dt, speed, waypoints, ref mode);
            }

            float disp = Vector2.Distance(ideal, raw);
            float step = t.hasLast ? Vector2.Distance(ideal, t.lastOut) : 0f;
            Outputs++;
            SumDisplacement += disp;
            if (disp > 0.3f)
                Moved++;
            if (disp > MaxDisplacement)
                MaxDisplacement = disp;

            if (step >= LogSnapJumpM)
            {
                Debug.LogWarning(
                    $"[UwbCorrectSnap] id={playerId} mode={mode} " +
                    $"raw=({raw.x:0.##},{raw.y:0.##}) out=({ideal.x:0.##},{ideal.y:0.##}) " +
                    $"shift={disp:0.###}m step={step:0.###}m dt={dt:0.###}s spd={speed:0.##} " +
                    $"wp={(waypoints != null ? waypoints.Count : 0)}");
            }

            t.lastOut = ideal;
            t.hasLast = true;
            outPos = new Vector3(ideal.x, venuePos.y, ideal.y);
            return true;
        }

        public bool Submit(
            int playerId,
            double time,
            Vector3 venuePos,
            float yaw,
            out Vector3 outPos,
            out float outYaw,
            out double outTime,
            out Vector3 outRaw)
        {
            _waypointScratch.Clear();
            return Submit(playerId, time, venuePos, yaw,
                out outPos, out outYaw, out outTime, out outRaw, _waypointScratch);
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

        float BlockedLengthOnSegment(Vector2 a, Vector2 b)
        {
            float len = Vector2.Distance(a, b);
            int n = Mathf.Max(1, Mathf.CeilToInt(len / 0.05f));
            int blocked = 0;
            for (int i = 1; i < n; i++)
            {
                Vector2 p = Vector2.Lerp(a, b, i / (float)n);
                if (!_grid.IsWalkableVenue(p.x, p.y))
                    blocked++;
            }
            return len * blocked / n;
        }

        Vector2 FollowOrDetour(
            Track t,
            double time,
            Vector2 from,
            Vector2 want,
            float dt,
            float rawSpeed,
            List<Vector3> waypoints,
            ref string mode)
        {
            float gap = Vector2.Distance(from, want);
            if (gap < 0.02f)
            {
                t.waitSince = -1d;
                return want;
            }

            float allowDirect = Mathf.Max(MaxDirectSpeed * dt, 0.3f);
            if (_grid.SegmentWalkable(from, want))
            {
                t.waitSince = -1d;
                return StraightToward(from, want, allowDirect, waypoints, ref mode);
            }

            SegmentBlocked++;
            _pathScratch.Clear();
            if (_grid.TryFindPath(from, want, _pathScratch) && _pathScratch.Count >= 2)
            {
                PathDetours++;
                mode = mode + "+detour";
                _grid.SimplifyPath(_pathScratch);
                ShortcutPathEnds(_pathScratch, from, want);

                float plen = PathLength(_pathScratch);
                float chord = Mathf.Max(gap, 0.2f);
                if (plen > Mathf.Max(LongDetourMinM, chord * LongDetourRatio))
                {
                    // 直线只隔着很薄一层不可走（多为网格把过道 / 箱角堵了）：直接跟 raw 穿过去
                    if (BlockedLengthOnSegment(from, want) <= ThinObstacleM)
                    {
                        ThinCrossings++;
                        t.waitSince = -1d;
                        mode = mode + "+thin";
                        return StraightToward(from, want, allowDirect, waypoints, ref mode);
                    }

                    // 绕远路：先贴墙等 raw 出来，避免被跳动的目标带着绕大圈；等够了才真绕
                    if (t.waitSince < 0d)
                        t.waitSince = time;
                    if (time - t.waitSince < LongDetourWaitSec)
                    {
                        LongDetourHolds++;
                        mode = mode + "+wait";
                        Vector2 wallEdge = LastWalkableOnSegment(from, want);
                        return Vector2.MoveTowards(from, wallEdge, Mathf.Max(rawSpeed, 1.5f) * dt);
                    }

                    mode = mode + "+long";
                }
                else
                {
                    t.waitSince = -1d;
                }

                float follow = rawSpeed * (plen / chord);
                float catchUp = plen / CatchUpSec;
                float speed = Mathf.Min(Mathf.Max(follow, catchUp), MaxCatchSpeed);
                float budget = Mathf.Min(plen, Mathf.Max(speed * dt, 0.05f));
                Vector2 advanced = AdvanceAlongPath(_pathScratch, budget);
                FillPathWaypointsUntil(_pathScratch, advanced, waypoints);
                return advanced;
            }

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

        Vector2 AdvanceAlongPath(List<Vector2> path, float budget)
        {
            if (path == null || path.Count == 0)
                return default;
            if (path.Count == 1)
                return path[0];

            float left = Mathf.Max(0.05f, budget);
            Vector2 cur = path[0];
            for (int i = 1; i < path.Count; i++)
            {
                Vector2 next = path[i];
                float seg = Vector2.Distance(cur, next);
                if (seg <= left)
                {
                    left -= seg;
                    cur = next;
                    continue;
                }

                return Vector2.MoveTowards(cur, next, left);
            }

            return path[path.Count - 1];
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

        void FillPathWaypointsUntil(List<Vector2> path, Vector2 until, List<Vector3> waypoints)
        {
            if (waypoints == null || path == null || path.Count < 2)
                return;

            float traveled = 0f;
            Vector2 prev = path[0];
            for (int i = 1; i < path.Count; i++)
            {
                Vector2 cur = path[i];
                float seg = Vector2.Distance(prev, cur);
                if (seg < 1e-4f)
                    continue;

                float toUntil = Vector2.Distance(prev, until);
                bool hitUntil = toUntil <= seg + 0.05f &&
                                Vector2.Distance(cur, until) + toUntil <= seg + 0.12f;
                Vector2 end = hitUntil ? until : cur;
                float useLen = Vector2.Distance(prev, end);
                int n = Mathf.Max(1, Mathf.CeilToInt(useLen / PathSampleStepM));
                for (int k = 1; k < n; k++)
                {
                    if (waypoints.Count >= 12)
                        return;
                    Vector2 p = Vector2.Lerp(prev, end, k / (float)n);
                    waypoints.Add(new Vector3(p.x, 0f, p.y));
                }

                traveled += useLen;
                if (hitUntil || traveled >= MaxPathMeters)
                    return;
                prev = cur;
            }
        }
    }
}
