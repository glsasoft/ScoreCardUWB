using System;
using System.Collections.Generic;
using UnityEngine;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// 地图约束的 HMM 轨迹解码（Viterbi + 固定滞后），每个 raw 点在 time + LookaheadSec 后给出一个纠偏点。
    /// 状态是 0.2m 间距的可走格点；相邻 0.1s 只能走到直线可达、距离不超过 MaxSpeed·BinSec 的格点，
    /// 所以整条轨迹天然不穿墙。观测代价按离 raw 的距离，转移代价按「这一步位移」与「raw 近 0.3s 平均位移」的差，
    /// 解码时用上提前看窗口里的 raw，绕墙会提前起步，不会先卡住再冲。
    /// 断档时按最后速度外推观测、放大噪声，时钟照常推进；长时间没数据后重新起始。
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

        sealed class Bin
        {
            public int index;
            public Vector2 z;
            public bool observed;
            public bool decided;
            public Vector2 decidedPos;
            public int count;
            public int[] cand = new int[256];
            public float[] score = new float[256];
            public int[] back = new int[256];

            public void Ensure(int n)
            {
                if (cand.Length >= n)
                    return;
                int cap = cand.Length;
                while (cap < n)
                    cap *= 2;
                cand = new int[cap];
                score = new float[cap];
                back = new int[cap];
            }
        }

        sealed class Track
        {
            public readonly List<Entry> queue = new List<Entry>(128);
            public readonly Bin[] ring = new Bin[HistoryBins];
            public int lastBin;
            public int binCount;

            public bool hasOpen;
            public int openBin;
            public Vector2 openSum;
            public int openN;
            public double lastDataTime;

            public readonly List<double> obsT = new List<double>(8);
            public readonly List<Vector2> obsP = new List<Vector2>(8);
            public Vector2 vel;

            public Vector2 lastOut;
            public double lastOutTime;
            public bool hasOut;

            public Track()
            {
                for (int i = 0; i < ring.Length; i++)
                    ring[i] = new Bin();
            }

            public Bin At(int binIndex)
            {
                return ring[((binIndex % HistoryBins) + HistoryBins) % HistoryBins];
            }

            public int OldestBin => lastBin - binCount + 1;
        }

        const float BinSec = 0.1f;
        const int LatticeStride = 2;
        const float NoiseSigmaM = 0.35f;
        const float StepSigmaM = 0.12f;
        const float StepSigmaLooseM = 0.4f;
        const float MaxSpeed = 6f;
        const float CandidateRadiusM = 1.4f;
        const int DzBins = 3;
        const float VelWindowSec = 0.35f;
        const float ExtrapSpeed = 3f;
        const float ExtrapSec = 0.3f;
        const int DecideLagBins = 15;
        const float SmoothSigmaBins = 2.5f;
        const int SmoothHalf = 7;
        // 与 UwbStampClock 的最大补偿滞后一致：比这更早的箱不会再来新点，可以按时钟关箱
        const double CloseMarginSec = 0.35d;
        const double IdleResetSec = 3d;
        const double StarveMarginSec = 0.15d;
        // 相邻输出点连线允许擦过的墙格长度：墙格至少一格厚，只够擦角、穿不过墙
        const float GrazeM = 0.12f;
        const float CatchUpSpeed = 6f;
        const int HistoryBins = 96;
        const float LogSnapJumpM = 0.5f;

        readonly UwbVenueWalkGrid _grid;
        readonly Dictionary<int, Track> _tracks = new Dictionary<int, Track>(64);
        readonly List<Vector3> _waypointScratch = new List<Vector3>(32);
        readonly List<Vector3> _drainWaypoints = new List<Vector3>(256);
        readonly List<Vector2> _pathScratch = new List<Vector2>(64);
        readonly List<Vector2> _chain = new List<Vector2>(16);

        int _lc;
        int _lr;
        float _step;
        Vector2[] _node;
        bool[] _nodeOk;
        long[] _okMask;
        int[] _offDi;
        int[] _offDj;
        Vector2[] _offM;
        int[] _slot;
        int[] _slotGen;
        int _gen;
        readonly float[] _smoothW = new float[SmoothHalf * 2 + 1];
        Vector2[] _path = new Vector2[HistoryBins];
        Vector2[] _smoothed = new Vector2[HistoryBins];
        int _decodeLo;
        int _decodeLen;
        double _timeBase;
        bool _hasTimeBase;

        public float LookaheadSec { get; set; }
        /// <summary>播放端总延迟（秒），用于断档时提前出点；0 表示不启用。</summary>
        public float PresentationDelaySec { get; set; }
        public bool LogSnaps { get; set; } = true;
        public List<Vector3> DrainWaypoints => _drainWaypoints;

        public int Outputs { get; private set; }
        public int Moved { get; private set; }
        public int Reacquires { get; private set; }
        public int PathDetours { get; private set; }
        public int CompJumps { get; private set; }
        public int CatchUpCapped { get; private set; }
        public int DecisionBreaks { get; private set; }
        public float MaxDisplacement { get; private set; }
        public double SumDisplacement { get; private set; }

        public UwbPositionCorrector(UwbVenueWalkGrid grid, float lookaheadSec)
        {
            _grid = grid;
            LookaheadSec = Mathf.Max(0f, lookaheadSec);
            for (int i = -SmoothHalf; i <= SmoothHalf; i++)
                _smoothW[i + SmoothHalf] = Mathf.Exp(-0.5f * i * i / (SmoothSigmaBins * SmoothSigmaBins));
            if (_grid != null && _grid.Ready)
                BuildLattice();
        }

        bool Active => _node != null;

        void BuildLattice()
        {
            float cell = _grid.CellSize;
            int cols = Mathf.RoundToInt(_grid.SizeX / cell);
            int rows = Mathf.RoundToInt(_grid.SizeZ / cell);
            _step = cell * LatticeStride;
            _lc = (cols + LatticeStride - 1) / LatticeStride;
            _lr = (rows + LatticeStride - 1) / LatticeStride;
            int n = _lc * _lr;
            _node = new Vector2[n];
            _nodeOk = new bool[n];
            _okMask = new long[n];
            _slot = new int[n];
            _slotGen = new int[n];

            // 格点 = 2×2 子格里可走格心的均值；均值落进墙（对角两格）就退回第一个可走格心
            for (int j = 0; j < _lr; j++)
            {
                for (int i = 0; i < _lc; i++)
                {
                    Vector2 sum = Vector2.zero;
                    Vector2 first = Vector2.zero;
                    int k = 0;
                    for (int dj = 0; dj < LatticeStride; dj++)
                    {
                        for (int di = 0; di < LatticeStride; di++)
                        {
                            float x = _grid.OriginX + (i * LatticeStride + di + 0.5f) * cell;
                            float z = _grid.OriginZ + (j * LatticeStride + dj + 0.5f) * cell;
                            if (!_grid.IsWalkableVenue(x, z))
                                continue;
                            if (k == 0)
                                first = new Vector2(x, z);
                            sum += new Vector2(x, z);
                            k++;
                        }
                    }
                    if (k == 0)
                        continue;
                    Vector2 c = sum / k;
                    int id = j * _lc + i;
                    _node[id] = _grid.IsWalkableVenue(c.x, c.y) ? c : first;
                    _nodeOk[id] = true;
                }
            }

            int rad = Mathf.CeilToInt(MaxSpeed * BinSec / _step);
            var di0 = new List<int>();
            var dj0 = new List<int>();
            for (int dj = -rad; dj <= rad; dj++)
            {
                for (int di = -rad; di <= rad; di++)
                {
                    if (Mathf.Sqrt(di * di + dj * dj) * _step > MaxSpeed * BinSec + 1e-4f)
                        continue;
                    di0.Add(di);
                    dj0.Add(dj);
                }
            }
            _offDi = di0.ToArray();
            _offDj = dj0.ToArray();
            _offM = new Vector2[_offDi.Length];
            for (int k = 0; k < _offM.Length; k++)
                _offM[k] = new Vector2(_offDi[k] * _step, _offDj[k] * _step);

            for (int j = 0; j < _lr; j++)
            {
                for (int i = 0; i < _lc; i++)
                {
                    int id = j * _lc + i;
                    if (!_nodeOk[id])
                        continue;
                    long mask = 0;
                    for (int k = 0; k < _offDi.Length; k++)
                    {
                        int ii = i + _offDi[k];
                        int jj = j + _offDj[k];
                        if (ii < 0 || jj < 0 || ii >= _lc || jj >= _lr)
                            continue;
                        int to = jj * _lc + ii;
                        if (!_nodeOk[to])
                            continue;
                        if ((_offDi[k] == 0 && _offDj[k] == 0) || _grid.SegmentWalkable(_node[id], _node[to]))
                            mask |= 1L << k;
                    }
                    _okMask[id] = mask;
                }
            }
        }

        public void ResetStats()
        {
            Outputs = 0;
            Moved = 0;
            Reacquires = 0;
            PathDetours = 0;
            CompJumps = 0;
            CatchUpCapped = 0;
            DecisionBreaks = 0;
            MaxDisplacement = 0f;
            SumDisplacement = 0d;
        }

        /// <summary>场地整体平移：格点不能跟着平移，解码状态清掉从下一箱重新起始。</summary>
        public void TranslateVenue(Vector3 venueDelta)
        {
            Vector2 xz = new Vector2(venueDelta.x, venueDelta.z);
            if (xz.sqrMagnitude < 1e-12f)
                return;
            foreach (Track t in _tracks.Values)
            {
                t.lastOut += xz;
                t.openSum += xz * t.openN;
                for (int i = 0; i < t.obsP.Count; i++)
                    t.obsP[i] += xz;
                for (int i = 0; i < t.queue.Count; i++)
                {
                    Entry e = t.queue[i];
                    e.pos += venueDelta;
                    t.queue[i] = e;
                }
                t.binCount = 0;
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
            if (!_hasTimeBase)
            {
                _timeBase = time;
                _hasTimeBase = true;
            }
            if (Active)
                Feed(t, time, new Vector2(venuePos.x, venuePos.z));
        }

        /// <summary>处理所有 time ≤ now - LookaheadSec 的点；output 与 DrainWaypoints 在下次调用前有效。</summary>
        public void Drain(double now, List<Output> output)
        {
            output.Clear();
            _drainWaypoints.Clear();
            foreach (KeyValuePair<int, Track> kv in _tracks)
            {
                Track t = kv.Value;
                if (Active && t.hasOpen && now - t.lastDataTime <= IdleResetSec)
                    CloseThrough(t, BinOf(now - CloseMarginSec) - 1);

                double due = now - LookaheadSec;
                // 源断档后播放端快要没点可放：只提前放出下一个点，后面的点照常等满提前看
                // （全放出去会把整段 2s 提前看一起丢掉，纠偏退化成临场反应）
                if (PresentationDelaySec > 0f && t.hasOut && t.queue.Count > 0 &&
                    t.lastOutTime < now - PresentationDelaySec + StarveMarginSec)
                    due = Math.Max(due, t.queue[0].time);
                int n = 0;
                while (n < t.queue.Count && t.queue[n].time <= due)
                    n++;
                if (n == 0)
                    continue;

                _decodeLen = 0;
                if (Active)
                {
                    if (t.hasOpen && BinOf(t.queue[n - 1].time) >= t.openBin)
                        CloseThrough(t, BinOf(t.queue[n - 1].time));
                    Decode(t, Math.Min(t.queue[0].time, t.hasOut ? t.lastOutTime : t.queue[0].time));
                }

                for (int i = 0; i < n; i++)
                    Emit(kv.Key, t, t.queue[i], output);
                t.queue.RemoveRange(0, n);
            }
        }

        public void Clear()
        {
            _tracks.Clear();
        }

        // 时间戳可能是 Unix 秒，直接除 BinSec 会溢出 int：箱号相对第一个点计
        int BinOf(double time)
        {
            return (int)Math.Floor((time - _timeBase) / BinSec);
        }

        double BinCenter(int bin)
        {
            return _timeBase + (bin + 0.5d) * BinSec;
        }

        void Feed(Track t, double time, Vector2 raw)
        {
            int b = BinOf(time);
            if (t.hasOpen && time - t.lastDataTime > IdleResetSec)
            {
                t.hasOpen = false;
                t.binCount = 0;
                t.obsT.Clear();
                t.obsP.Clear();
            }
            t.lastDataTime = time;
            if (!t.hasOpen)
            {
                t.hasOpen = true;
                t.openBin = b;
                t.openSum = Vector2.zero;
                t.openN = 0;
            }
            else if (b < t.openBin)
                return;
            else if (b > t.openBin)
                CloseThrough(t, b - 1);
            t.openSum += raw;
            t.openN++;
        }

        void CloseThrough(Track t, int lastBin)
        {
            while (t.openBin <= lastBin)
            {
                CloseOpen(t);
                t.openBin++;
                t.openSum = Vector2.zero;
                t.openN = 0;
            }
        }

        void CloseOpen(Track t)
        {
            double center = BinCenter(t.openBin);
            Vector2 z;
            float sigma = NoiseSigmaM;
            if (t.openN > 0)
            {
                z = t.openSum / t.openN;
                t.obsT.Add(center);
                t.obsP.Add(z);
                while (t.obsT.Count > 1 && t.obsT[0] < center - VelWindowSec)
                {
                    t.obsT.RemoveAt(0);
                    t.obsP.RemoveAt(0);
                }
                int last = t.obsT.Count - 1;
                t.vel = last > 0
                    ? (t.obsP[last] - t.obsP[0]) / Mathf.Max((float)(t.obsT[last] - t.obsT[0]), BinSec)
                    : Vector2.zero;
            }
            else if (t.obsT.Count > 0)
            {
                // 断档：按最后速度短暂外推后原地保持，越久越不信；断档前常有跳点，速度和外推时长都要封顶，否则会冲出去几米再折回
                float age = (float)(center - t.obsT[t.obsT.Count - 1]);
                z = t.obsP[t.obsP.Count - 1] + Vector2.ClampMagnitude(t.vel, ExtrapSpeed) * Mathf.Min(age, ExtrapSec);
                sigma *= 1f + 2f * age;
            }
            else
                return;

            Step(t, t.openBin, z, sigma, t.openN > 0);
        }

        void Step(Track t, int binIndex, Vector2 z, float sigma, bool observed)
        {
            Bin prev = t.binCount > 0 && t.lastBin == binIndex - 1 ? t.At(binIndex - 1) : null;
            Bin cur = t.At(binIndex);
            cur.index = binIndex;
            cur.z = z;
            cur.observed = observed;
            cur.decided = false;
            GatherCandidates(z, cur);

            float inv2s2 = 1f / (2f * sigma * sigma);
            bool linked = false;
            if (prev != null && prev.count > 0)
            {
                int k3 = Mathf.Min(DzBins, t.binCount);
                Vector2 dz = (z - t.At(binIndex - k3).z) / k3;
                // 参考窗口里有外推箱（断档前后）时 raw 位移不可信，只保留限速与墙约束
                bool dzTrusted = observed;
                for (int k = 1; k <= k3 && dzTrusted; k++)
                    dzTrusted = t.At(binIndex - k).observed;
                float stepSigma = dzTrusted ? StepSigmaM : StepSigmaLooseM;
                _gen++;
                for (int i = 0; i < prev.count; i++)
                {
                    _slot[prev.cand[i]] = i;
                    _slotGen[prev.cand[i]] = _gen;
                }

                float invA = 1f / (2f * stepSigma * stepSigma);
                for (int c = 0; c < cur.count; c++)
                {
                    int node = cur.cand[c];
                    int ci = node % _lc;
                    int cj = node / _lc;
                    float best = float.PositiveInfinity;
                    int arg = -1;
                    for (int k = 0; k < _offDi.Length; k++)
                    {
                        int si = ci - _offDi[k];
                        int sj = cj - _offDj[k];
                        if (si < 0 || sj < 0 || si >= _lc || sj >= _lr)
                            continue;
                        int src = sj * _lc + si;
                        if (_slotGen[src] != _gen || (_okMask[src] & (1L << k)) == 0)
                            continue;
                        int p = _slot[src];
                        float cost = prev.score[p] + (_offM[k] - dz).sqrMagnitude * invA;
                        if (cost < best)
                        {
                            best = cost;
                            arg = p;
                        }
                    }
                    cur.back[c] = arg;
                    cur.score[c] = best + (_node[node] - z).sqrMagnitude * inv2s2;
                    if (arg >= 0)
                        linked = true;
                }
            }

            if (!linked)
            {
                // 新起始，或 raw 跳到 0.1s 内走不到的地方（另一连通区 / 大跳变）：只按观测重新起始
                if (prev != null)
                    Reacquires++;
                for (int c = 0; c < cur.count; c++)
                {
                    cur.back[c] = -1;
                    cur.score[c] = (_node[cur.cand[c]] - z).sqrMagnitude * inv2s2;
                }
                if (prev == null)
                    t.binCount = 0;
            }

            float min = float.PositiveInfinity;
            for (int c = 0; c < cur.count; c++)
                min = Mathf.Min(min, cur.score[c]);
            for (int c = 0; c < cur.count; c++)
                cur.score[c] = float.IsInfinity(cur.score[c]) ? float.PositiveInfinity : cur.score[c] - min;

            t.lastBin = binIndex;
            t.binCount = Mathf.Min(t.binCount + 1, HistoryBins);

            // 固定滞后定案：DecideLagBins 箱之前的状态按当前最优路径定下来，之后不再改写
            if (t.binCount > DecideLagBins)
            {
                int k = ArgMin(cur);
                for (int b = binIndex; b > binIndex - DecideLagBins; b--)
                {
                    int back = t.At(b).back[k];
                    k = back >= 0 ? back : ArgMin(t.At(b - 1));
                }
                Bin d = t.At(binIndex - DecideLagBins);
                d.decidedPos = _node[d.cand[k]];
                d.decided = true;
                Bin dp = t.At(binIndex - DecideLagBins - 1);
                if (t.binCount > DecideLagBins + 1 && dp.decided &&
                    Vector2.Distance(dp.decidedPos, d.decidedPos) > MaxSpeed * BinSec + 0.01f)
                    DecisionBreaks++;
            }
        }

        void GatherCandidates(Vector2 z, Bin bin)
        {
            int i0 = Mathf.FloorToInt((z.x - _grid.OriginX) / _step);
            int j0 = Mathf.FloorToInt((z.y - _grid.OriginZ) / _step);
            int r = Mathf.CeilToInt(CandidateRadiusM / _step) + 1;
            float maxD2 = CandidateRadiusM * CandidateRadiusM;
            int limit = Mathf.Max(_lc, _lr) + Mathf.Max(Mathf.Abs(i0), Mathf.Abs(j0));
            while (true)
            {
                bin.count = 0;
                float nearest = float.PositiveInfinity;
                for (int pass = 0; pass < 2; pass++)
                {
                    for (int j = Mathf.Max(0, j0 - r); j <= Mathf.Min(_lr - 1, j0 + r); j++)
                    {
                        for (int i = Mathf.Max(0, i0 - r); i <= Mathf.Min(_lc - 1, i0 + r); i++)
                        {
                            int id = j * _lc + i;
                            if (!_nodeOk[id])
                                continue;
                            float d2 = (_node[id] - z).sqrMagnitude;
                            if (pass == 0)
                            {
                                nearest = Mathf.Min(nearest, d2);
                                continue;
                            }
                            if (d2 > maxD2)
                                continue;
                            bin.Ensure(bin.count + 1);
                            bin.cand[bin.count++] = id;
                        }
                    }
                    if (pass == 0)
                    {
                        if (float.IsInfinity(nearest))
                            break;
                        // raw 离可走区很远（墙里/场外）：以最近格点为准再放宽 CandidateRadiusM
                        if (nearest > maxD2)
                        {
                            float reach = Mathf.Sqrt(nearest) + CandidateRadiusM;
                            maxD2 = reach * reach;
                        }
                    }
                }
                if (bin.count > 0 || r > limit)
                    return;
                r *= 2;
            }
        }

        /// <summary>从当前最优状态回溯出 [from 时刻所在箱 - SmoothHalf, 最新箱] 的格点路径并高斯平滑。</summary>
        void Decode(Track t, double fromTime)
        {
            _decodeLen = 0;
            if (t.binCount == 0)
                return;
            int lo = Mathf.Max(t.OldestBin, BinOf(fromTime) - SmoothHalf - 1);
            int len = t.lastBin - lo + 1;
            if (_path.Length < len)
            {
                _path = new Vector2[len * 2];
                _smoothed = new Vector2[_path.Length];
            }

            int k = ArgMin(t.At(t.lastBin));
            for (int b = t.lastBin; b >= lo; b--)
            {
                Bin bin = t.At(b);
                _path[b - lo] = bin.decided ? bin.decidedPos : _node[bin.cand[k]];
                if (b == lo)
                    break;
                int back = bin.back[k];
                k = back >= 0 ? back : ArgMin(t.At(b - 1));
            }

            // 核宽取两侧都够的一半：尾部没有后续箱时只用过去会把位置往回拖；
            // 遇到断点（重新起始、定案翻转，一箱走不到）就截止，不把两侧位置混在一起
            float maxStep = MaxSpeed * BinSec + 0.01f;
            for (int i = 0; i < len; i++)
            {
                int half = Mathf.Min(SmoothHalf, len - 1 - i);
                int a = i;
                while (a > i - half && a > 0 && Vector2.Distance(_path[a - 1], _path[a]) <= maxStep)
                    a--;
                int b = i;
                while (b < i + half && Vector2.Distance(_path[b + 1], _path[b]) <= maxStep)
                    b++;
                half = Mathf.Min(i - a, b - i);
                Vector2 sum = Vector2.zero;
                float w = 0f;
                for (int d = -half; d <= half; d++)
                {
                    float wd = _smoothW[d + SmoothHalf];
                    sum += _path[i + d] * wd;
                    w += wd;
                }
                // 平滑点必须和自己的格点在墙的同一侧（薄墙端头掉头时平均会把两侧拉到一起）；
                // 不满足就往格点收缩，不直接退回格点，否则会在平滑点和格点之间来回跳
                Vector2 s = sum / w;
                Vector2 node = _path[i];
                _smoothed[i] = node;
                for (float alpha = 1f; alpha > 0.01f; alpha -= 0.25f)
                {
                    Vector2 q = node + (s - node) * alpha;
                    if (_grid.IsWalkableVenue(q.x, q.y) && _grid.SegmentWalkable(node, q))
                    {
                        _smoothed[i] = q;
                        break;
                    }
                }
                // 贴墙处相邻平滑点直连会切墙角：继续往格点收缩到能和前一点直连，免得输出绕「平滑点→格点→平滑点」折返
                if (i > 0 && !Passable(_smoothed[i - 1], _smoothed[i]))
                {
                    Vector2 q0 = _smoothed[i];
                    for (float alpha = 0.75f; alpha > -0.01f; alpha -= 0.25f)
                    {
                        Vector2 q = node + (q0 - node) * alpha;
                        if (Passable(_smoothed[i - 1], q))
                        {
                            _smoothed[i] = q;
                            break;
                        }
                    }
                }
            }
            _decodeLo = lo;
            _decodeLen = len;
        }


        static int ArgMin(Bin bin)
        {
            int best = 0;
            for (int c = 1; c < bin.count; c++)
            {
                if (bin.score[c] < bin.score[best])
                    best = c;
            }
            return best;
        }

        // 解码结果里 time 落在第 seg 段（第 seg 箱 → 第 seg+1 箱）的 frac 处；只有一箱时 seg = -1
        void Locate(double time, out int seg, out float frac)
        {
            if (_decodeLen < 2)
            {
                seg = -1;
                frac = 0f;
                return;
            }
            double u = (time - _timeBase) / BinSec - 0.5d - _decodeLo;
            u = Math.Max(0d, Math.Min(_decodeLen - 1, u));
            seg = Math.Min((int)Math.Floor(u), _decodeLen - 2);
            frac = (float)(u - seg);
        }

        // 相邻两箱之间的连接折线：平滑点直连可走就直连，否则经两箱格点走（格点之间是 Viterbi 允许的转移，不穿墙）
        string BuildChain(int seg, string mode)
        {
            _chain.Clear();
            Vector2 a = _smoothed[seg];
            Vector2 b = _smoothed[seg + 1];
            _chain.Add(a);
            if (!Passable(a, b))
            {
                Vector2 na = _path[seg];
                Vector2 nb = _path[seg + 1];
                AddChainPoint(na);
                if (!Passable(na, nb))
                {
                    if (_grid.TryFindPath(na, nb, _pathScratch) && _pathScratch.Count >= 2)
                    {
                        _grid.SimplifyPath(_pathScratch);
                        for (int i = 1; i < _pathScratch.Count - 1; i++)
                            AddChainPoint(_pathScratch[i]);
                        if (mode != null)
                        {
                            PathDetours++;
                            mode = "detour";
                        }
                    }
                    else if (mode != null)
                    {
                        CompJumps++;
                        mode = "jump";
                    }
                }
                AddChainPoint(nb);
            }
            AddChainPoint(b);
            if (_chain.Count == 1)
                _chain.Add(b);
            return mode;
        }

        void AddChainPoint(Vector2 p)
        {
            if ((_chain[_chain.Count - 1] - p).sqrMagnitude > 1e-6f)
                _chain.Add(p);
        }

        float ChainLength()
        {
            float len = 0f;
            for (int i = 1; i < _chain.Count; i++)
                len += Vector2.Distance(_chain[i - 1], _chain[i]);
            return len;
        }

        Vector2 ChainPoint(float frac)
        {
            float target = ChainLength() * frac;
            for (int i = 1; i < _chain.Count; i++)
            {
                float d = Vector2.Distance(_chain[i - 1], _chain[i]);
                if (target <= d || i == _chain.Count - 1)
                    return Vector2.Lerp(_chain[i - 1], _chain[i], d > 1e-6f ? Mathf.Clamp01(target / d) : 1f);
                target -= d;
            }
            return _chain[_chain.Count - 1];
        }

        Vector2 PointAt(int seg, float frac)
        {
            if (seg < 0)
                return _smoothed[0];
            BuildChain(seg, null);
            return ChainPoint(frac);
        }

        // 把 (segA, fracA) → (segB, fracB) 之间经过的连接折线顶点追加为拐点
        string AppendChains(int segA, float fracA, int segB, float fracB, string mode)
        {
            if (segA < 0 || segB < 0)
                return mode;
            for (int k = segA; k <= segB; k++)
            {
                string m = BuildChain(k, mode);
                if (m != null)
                    mode = m;
                float total = ChainLength();
                if (total < 1e-6f)
                    continue;
                float cum = 0f;
                for (int j = 1; j < _chain.Count; j++)
                {
                    cum += Vector2.Distance(_chain[j - 1], _chain[j]);
                    float f = cum / total;
                    if ((k > segA || f > fracA + 1e-4f) && (k < segB || f < fracB - 1e-4f))
                        _waypointScratch.Add(new Vector3(_chain[j].x, 0f, _chain[j].y));
                }
            }
            return mode;
        }

        void Emit(int playerId, Track t, Entry e, List<Output> output)
        {
            Vector2 raw = new Vector2(e.pos.x, e.pos.z);
            string mode = "raw";
            Vector2 pos = raw;
            _waypointScratch.Clear();
            if (Active && _decodeLen > 0)
            {
                Locate(e.time, out int segB, out float fracB);
                pos = PointAt(segB, fracB);
                mode = "hmm";
                if (t.hasOut)
                {
                    // 上一输出点通常就在当前解码链上；解码改写过（不在链上）才需要补一段路接回来
                    Locate(t.lastOutTime, out int segA, out float fracA);
                    Vector2 start = PointAt(segA, fracA);
                    if (Vector2.Distance(start, t.lastOut) > 0.01f)
                    {
                        mode = AddLeg(t.lastOut, start, mode);
                        _waypointScratch.Add(new Vector3(start.x, 0f, start.y));
                    }
                    mode = AppendChains(segA, fracA, segB, fracB, mode);
                    if (mode != "jump")
                        pos = LimitCatchUp(t.lastOut, pos, e.time - t.lastOutTime, ref mode);
                }
            }

            float step = t.hasOut ? Vector2.Distance(pos, t.lastOut) : 0f;
            float disp = Vector2.Distance(pos, raw);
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
                    $"raw=({raw.x:0.##},{raw.y:0.##}) out=({pos.x:0.##},{pos.y:0.##}) " +
                    $"shift={disp:0.###}m step={step:0.###}m dt={e.time - t.lastOutTime:0.###}s wp={_waypointScratch.Count}");
            }

            output.Add(new Output
            {
                playerId = playerId,
                time = e.time,
                raw = e.pos,
                pos = new Vector3(pos.x, e.pos.y, pos.y),
                payload = e.payload,
                mode = mode,
                waypointStart = _drainWaypoints.Count,
                waypointCount = _waypointScratch.Count
            });
            _drainWaypoints.AddRange(_waypointScratch);
            t.lastOut = pos;
            t.lastOutTime = e.time;
            t.hasOut = true;
        }

        float BlockedLength(Vector2 a, Vector2 b)
        {
            float len = Vector2.Distance(a, b);
            float ds = _grid.CellSize * 0.25f;
            int n = Mathf.Max(1, Mathf.CeilToInt(len / ds));
            int blocked = 0;
            for (int i = 0; i <= n; i++)
            {
                Vector2 p = Vector2.Lerp(a, b, i / (float)n);
                if (!_grid.IsWalkableVenue(p.x, p.y))
                    blocked++;
            }
            return blocked * len / n;
        }

        bool Passable(Vector2 a, Vector2 b)
        {
            return _grid.SegmentWalkable(a, b) || BlockedLength(a, b) <= GrazeM;
        }

        // 上一输出点 → 拐点 → 本点的折线长于 CatchUpSpeed·dt 时只走到这么远，剩下的由后续点接着追
        Vector2 LimitCatchUp(Vector2 from, Vector2 pos, double dt, ref string mode)
        {
            // 播放端按时间戳插值，预算必须严格按时间戳间隔算：同批到达的点只差 1ms
            float budget = CatchUpSpeed * Mathf.Max((float)dt, 0f);
            float total = 0f;
            Vector2 prev = from;
            for (int i = 0; i <= _waypointScratch.Count; i++)
            {
                Vector2 p = i < _waypointScratch.Count
                    ? new Vector2(_waypointScratch[i].x, _waypointScratch[i].z)
                    : pos;
                float seg = Vector2.Distance(prev, p);
                if (total + seg > budget)
                {
                    Vector2 stop = Vector2.Lerp(prev, p, (budget - total) / Mathf.Max(seg, 1e-4f));
                    _waypointScratch.RemoveRange(i, _waypointScratch.Count - i);
                    CatchUpCapped++;
                    mode = "catch";
                    return stop;
                }
                total += seg;
                prev = p;
            }
            return pos;
        }

        string AddLeg(Vector2 a, Vector2 b, string mode)
        {
            if (Passable(a, b))
                return mode;
            if (!_grid.TryFindPath(a, b, _pathScratch) || _pathScratch.Count < 2)
            {
                CompJumps++;
                return "jump";
            }
            _grid.SimplifyPath(_pathScratch);
            for (int i = 1; i < _pathScratch.Count - 1; i++)
                _waypointScratch.Add(new Vector3(_pathScratch[i].x, 0f, _pathScratch[i].y));
            PathDetours++;
            return "detour";
        }
    }
}
