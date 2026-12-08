using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using LetsPiu.Character;
using UnityEngine;
using Random = UnityEngine.Random;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// Mock 干净版：每人一个目标；到达后在 ≤10m 的对角方向再随机下一个目标，A* 过去。
    /// </summary>
    public sealed class UwbMockTransport : IUwbTransport
    {
        const float GoalMinDistM = 2f;
        const float GoalMaxDistM = 10f;
        const float PathMaxLenM = 16f;
        const float StartStaggerMaxSec = 6f;
        const float DwellMinSec = 0.5f;
        const float DwellMaxSec = 3f;
        const int GoalCandidateCount = 16;

        // 场馆外墙范围（场馆坐标，松江万达地图）。共用网格的最大连通区包含墙外，
        // Mock 的出生点、目标点都只从这个矩形内的可走点里取，人就不会跑到地图四周
        const float ArenaMinX = -10f;
        const float ArenaMaxX = 10.57f;
        const float ArenaMinZ = -14.53f;
        const float ArenaMaxZ = 5.85f;
        const float ArenaInsetM = 0.3f;
        // 两队复活点 = 场景里两门大炮的位置（场馆坐标）。team 0 红队（默认相机左下），team 1 蓝队（右上）
        static readonly Vector2 RedCannonXz = new Vector2(10.5f, 4.6f);
        static readonly Vector2 BlueCannonXz = new Vector2(-9.4f, -12.1f);
        const float ArenaScanStepM = 0.25f;
        struct Agent
        {
            public string uid;
            public string deviceName;
            /// <summary>与 UwbTagRegistry 自动编号对齐的预期 playerId（MOCK0001→1）。</summary>
            public int playerId;
            /// <summary>0=红（左下出生），1=蓝（右上出生）。</summary>
            public int team;
            public Vector3 pos;
            public Vector3 vel;
            public List<Vector2> path;
            public int pathIndex;
            public float speed;
            public int salt;
            public float pause;
            public bool returningHome;

            // 对外输出点（真值 pos 之上叠加 UWB 故障），不影响寻路
            public Vector3 emit;

            public float cornerCd;
            public bool cutActive;
            public Vector2 cutStart;
            public Vector2 cutEnd;
            public float cutArc;
            public float cutDone;

            public float jumpCd;
            public float jumpTimer;
            public Vector2 jumpOffset;

            // 录制回放：不在回家、也不在追赶时，就按录制轨迹逐点发出
            public bool rejoin;
            public int trackIdx;
            public float trackOffsetSec;
            public float trackPrevT;

            // 竞速靶场单人上场：0=自由走动 1=不在场（不动不发） 2=走回停靠点，到了转 1
            public int phase;
            public Vector2 parkPoint;
        }

        // 录制轨迹：真实 UWB 原始坐标（未经 mapper），每个标签一条
        sealed class Track
        {
            public float[] t;
            public Vector3[] raw;
            public Vector3[] vel;
            public Vector2[] venue;
        }

        const string TrackResourceName = "UwbMockTrack";
        const float RejoinSpeedMps = 3f;
        const float RejoinCloseM = 2f;

        // 穿墙角：路线拐弯处输出点走弦线抄近路，削掉直角
        const float CornerLookNearM = 1.2f;
        const float CornerLookFarM = 2.6f;
        const float CornerMinAngleDeg = 55f;
        const float CornerCooldownSec = 3f;
        const float CornerCutProb = 0.45f;

        // 穿墙：贴墙行走时输出点瞬间跳到墙另一侧，停留片刻后跳回
        const float JumpProbeM = 0.5f;
        const float JumpMinM = 0.6f;
        const float JumpMaxM = 1.0f;
        const float JumpHoldMinSec = 0.6f;
        const float JumpHoldMaxSec = 2.0f;
        const float JumpCdMinSec = 8f;
        const float JumpCdMaxSec = 25f;

        // 真实 UWB 的原始坐标要经过「旋转 + 偏移」才到场馆坐标；Mock 的真值在场馆坐标，
        // 发出前反推回原始坐标，管线看到的就和真机一致。对齐参数读已保存的 uwb_config.json，不依赖 UwbRuntime
        UwbCoordinateMapper _map;
        float _cos;
        float _sin;
        Track[] _tracks;
        float _trackLen;
        float _clock;
        readonly bool _simulateGlitch;
        int _cornerCuts;
        int _wallJumps;

        readonly List<Vector2> _candBuf = new List<Vector2>(GoalCandidateCount);
        // 矩形内可走点，且属于矩形内可走格最多的那个连通区
        readonly List<Vector2> _arenaPts = new List<Vector2>(512);
        int _arenaComp = -1;

        readonly int _tagCount;
        readonly float _areaX;
        readonly float _areaY;
        readonly float _moveSpeed;
        readonly float _interval;
        readonly UwbVenueWalkGrid _grid;
        // 判定「是否真的穿墙」用的实体墙网格（小半径、细格），漫游走位用 _grid
        readonly UwbVenueWalkGrid _phys;
        readonly bool _usePath;
        Agent[] _agents;
        float _acc;
        long _cnt;
        bool _running;

        public bool IsRunning => _running;
        public event Action<string> RawMessageReceived;

        public UwbMockTransport(
            int tagCount,
            float areaX,
            float areaY,
            float moveSpeed,
            float intervalSec,
            UwbVenueWalkGrid walkGrid = null,
            bool simulateGlitch = true,
            UwbVenueWalkGrid physicalGrid = null)
        {
            _simulateGlitch = simulateGlitch;
            _phys = physicalGrid != null ? physicalGrid : walkGrid;
            _tagCount = Mathf.Max(1, tagCount);
            _areaX = Mathf.Max(1f, areaX);
            _areaY = Mathf.Max(1f, areaY);
            _moveSpeed = Mathf.Max(0.1f, moveSpeed);
            _interval = Mathf.Max(0.02f, intervalSec > 0f ? intervalSec : 0.1f);
            _grid = walkGrid;
            _usePath = walkGrid != null && walkGrid.Ready;
        }

        public void Start()
        {
            BuildArenaPoints();
            LoadAlignment();
            _tracks = _usePath ? LoadTracks() : null;
            _clock = 0f;
            _agents = new Agent[_tagCount];
            for (int i = 0; i < _tagCount; i++)
            {
                int team = i % 2; // 与 TagRegistry 默认 team=(_nextAutoId-1)%2 一致：0红（T1、T3…）1蓝
                Vector2 start = PickTeamSpawn(team);
                _agents[i] = new Agent
                {
                    uid = "MOCK" + (i + 1).ToString("D4"),
                    deviceName = "T" + (i + 1),
                    playerId = i + 1,
                    team = team,
                    pos = new Vector3(start.x, start.y, 1.2f),
                    vel = Vector3.zero,
                    path = new List<Vector2>(48),
                    pathIndex = 0,
                    speed = _moveSpeed * Random.Range(0.85f, 1.2f),
                    salt = 1000 + i * 97,
                    pause = Random.Range(0.2f, StartStaggerMaxSec * 0.5f),
                    emit = new Vector3(start.x, start.y, 1.2f),
                    jumpCd = Random.Range(JumpCdMinSec * 0.5f, JumpCdMaxSec),
                    // 标签不够用时循环复用，用不同时间偏移错开
                    trackIdx = _tracks != null ? i % _tracks.Length : 0,
                    trackOffsetSec = _tracks != null ? (i / _tracks.Length) * 37f : 0f
                };
                // 回放模式：先在出生点停一会儿，再追到轨迹上
                if (_tracks != null)
                    _agents[i].rejoin = true;
                else
                    PlanNewGoal(ref _agents[i]);
            }

            var modeBehavior = UwbMockModeBehaviors.ApplyActiveMode();
            BindBattleHooks();
            _acc = 0f;
            _cnt = 0;
            _running = true;
            Debug.Log(
                $"[UwbMock] start tags={_tagCount} hz={(1f / _interval):0.#} " +
                $"mode={(_tracks != null ? "recorded-track" : _usePath ? "A*-oneGoal" : "free-fallback")} " +
                $"walkable={(_grid != null ? _grid.WalkableCount : 0)} " +
                $"largest={(_grid != null ? _grid.LargestComponentSize : 0)} arenaPts={_arenaPts.Count} " +
                $"spawn=teamCorners battleMode={modeBehavior.ModeType}");
        }

        public void Stop()
        {
            if (_running && _simulateGlitch)
                Debug.Log($"[UwbMock] glitch summary cornerCuts={_cornerCuts} wallJumps={_wallJumps}");
            _running = false;
            ClearBattleHooks();
        }

        public void Tick(float deltaTime)
        {
            if (!_running || _agents == null)
                return;

            if (_usePath)
                _grid.DecayGoalHeat(deltaTime);
            _clock += deltaTime;

            for (int i = 0; i < _agents.Length; i++)
            {
                if (_agents[i].phase == 1)
                    continue;
                UpdateReturnHomeFlag(ref _agents[i]);
                if (_tracks != null)
                {
                    StepRecorded(ref _agents[i], i, deltaTime);
                    CheckParked(ref _agents[i]);
                    continue;
                }

                Vector3 before = _agents[i].pos;
                Step(ref _agents[i], deltaTime);
                float moved = Vector2.Distance(
                    new Vector2(before.x, before.y),
                    new Vector2(_agents[i].pos.x, _agents[i].pos.y));
                UpdateEmit(ref _agents[i], moved, deltaTime);
                CheckParked(ref _agents[i]);
            }

            _acc += deltaTime;
            if (_acc < _interval)
                return;
            // 扣掉一个间隔而不是清零：发包速率不被帧时间量化，和真实 UWB 的固定速率一致
            _acc -= _interval;
            if (_acc > _interval)
                _acc = 0f;

            long ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            for (int i = 0; i < _agents.Length; i++)
            {
                if (_agents[i].phase == 1)
                    continue;
                // 跟着录制轨迹走的人已经在 StepRecorded 里按录制采样点发过了
                if (_tracks != null && !_agents[i].returningHome && !_agents[i].rejoin)
                    continue;
                _cnt++;
                RawMessageReceived?.Invoke(BuildPosJson(_agents[i], _cnt, ms));
            }
        }

        public void Dispose()
        {
            Stop();
        }

        /// <summary>
        /// 在真值轨迹（a.pos，寻路结果）上叠加 UWB 故障得到输出点 a.emit；真值与寻路完全不受影响。
        /// </summary>
        void UpdateEmit(ref Agent a, float moved, float dt)
        {
            Vector2 truth = new Vector2(a.pos.x, a.pos.y);
            Vector2 e = truth;

            if (_simulateGlitch && _usePath)
            {
                // 穿墙角
                a.cornerCd -= dt;
                if (a.cutActive)
                {
                    a.cutDone += moved;
                    float t = a.cutDone / Mathf.Max(0.01f, a.cutArc);
                    if (t >= 1f)
                        a.cutActive = false;
                    else
                        e = Vector2.Lerp(a.cutStart, a.cutEnd, t);
                }
                else if (a.cornerCd <= 0f && moved > 0.0001f &&
                         TryDetectCorner(a, truth, out Vector2 exit, out float arc))
                {
                    a.cornerCd = CornerCooldownSec;
                    // 只有弦线真的穿过实体墙角才算穿角；拐的是开阔处的虚拟拐点，不构成错误
                    if (Random.value < CornerCutProb && !_phys.SegmentWalkable(truth, exit))
                    {
                        a.cutActive = true;
                        a.cutStart = truth;
                        a.cutEnd = exit;
                        a.cutArc = arc;
                        a.cutDone = 0f;
                        _cornerCuts++;
                    }
                }

                // 穿墙：瞬间跳到墙另一侧，停留后跳回
                if (a.jumpTimer > 0f)
                {
                    a.jumpTimer -= dt;
                    // 真值走开后偏移点不再隔着墙，就不算穿墙了，结束这次故障
                    if (_phys.SegmentWalkable(truth, truth + a.jumpOffset))
                        a.jumpTimer = 0f;
                    else
                        e += a.jumpOffset;
                    if (a.jumpTimer <= 0f)
                        a.jumpOffset = Vector2.zero;
                }
                else
                {
                    a.jumpCd -= dt;
                    if (a.jumpCd <= 0f && moved > 0.0001f)
                    {
                        Vector2 heading = new Vector2(a.vel.x, a.vel.y);
                        if (TryPickWallJump(truth, heading, out Vector2 jump))
                        {
                            a.jumpOffset = jump;
                            a.jumpTimer = Random.Range(JumpHoldMinSec, JumpHoldMaxSec);
                            a.jumpCd = Random.Range(JumpCdMinSec, JumpCdMaxSec);
                            e += a.jumpOffset;
                            _wallJumps++;
                        }
                        else
                            a.jumpCd = 0.3f;
                    }
                }
            }

            a.emit = new Vector3(e.x, e.y, a.pos.z);
        }

        /// <summary>
        /// 取一个真正越过实体墙的偏移：朝墙的一侧，幅度从随机起点逐步加大，
        /// 直到 真值→偏移点 的直线被墙挡住（偏移点落在墙另一侧或墙里）。
        /// </summary>
        bool TryPickWallJump(Vector2 truth, Vector2 heading, out Vector2 offset)
        {
            offset = default;
            if (!_phys.TryWallSideNormal(truth, heading, JumpProbeM, out Vector2 n))
                return false;

            float m = Random.Range(JumpMinM, JumpMaxM);
            for (float mag = m; mag <= JumpMaxM + 0.3f; mag += 0.1f)
            {
                Vector2 target = truth + n * mag;
                if (_phys.SegmentWalkable(truth, target))
                    continue;
                offset = n * mag;
                return true;
            }

            return false;
        }

        bool TryDetectCorner(Agent a, Vector2 truth, out Vector2 exit, out float arc)
        {
            exit = default;
            arc = 0f;
            if (a.path == null || a.pathIndex >= a.path.Count)
                return false;

            Vector2 pA = AheadPoint(a, truth, CornerLookNearM, out float arcA);
            Vector2 pC = AheadPoint(a, truth, CornerLookFarM, out float arcC);
            if (arcC - arcA < 0.6f)
                return false;

            Vector2 h1 = pA - truth;
            Vector2 h2 = pC - pA;
            if (h1.magnitude < 0.3f || h2.magnitude < 0.3f)
                return false;
            if (Vector2.Angle(h1, h2) < CornerMinAngleDeg)
                return false;

            exit = pC;
            arc = arcC;
            return true;
        }

        static Vector2 AheadPoint(Agent a, Vector2 from, float dist, out float walked)
        {
            Vector2 cur = from;
            float left = dist;
            walked = 0f;
            for (int i = a.pathIndex; i < a.path.Count; i++)
            {
                Vector2 wp = a.path[i];
                float seg = Vector2.Distance(cur, wp);
                if (seg >= left)
                {
                    walked += left;
                    return seg > 1e-5f ? cur + (wp - cur) / seg * left : cur;
                }

                left -= seg;
                walked += seg;
                cur = wp;
            }

            return cur;
        }

        void Step(ref Agent a, float dt)
        {
            if (_usePath)
                StepAlongPath(ref a, dt);
            else
                StepFree(ref a, dt);
            a.pos.z = 1.2f;
        }

        void StepAlongPath(ref Agent a, float dt)
        {
            if (a.pause > 0f)
            {
                a.pause -= dt;
                a.vel = Vector3.zero;
                return;
            }

            if (a.path == null || a.path.Count == 0 || a.pathIndex >= a.path.Count)
            {
                if (a.returningHome)
                    PlanHome(ref a);
                else if (a.rejoin)
                    PlanRejoin(ref a);
                else
                    PlanNewGoal(ref a);
                if (a.path == null || a.path.Count == 0)
                {
                    a.vel = Vector3.zero;
                    return;
                }
            }

            Vector2 wp = a.path[a.pathIndex];
            Vector3 target = new Vector3(wp.x, wp.y, a.pos.z);
            Vector3 to = target - a.pos;
            to.z = 0f;
            float dist = to.magnitude;

            if (dist < 0.2f)
            {
                a.pathIndex++;
                if (a.pathIndex >= a.path.Count)
                {
                    a.vel = Vector3.zero;
                    if (a.returningHome)
                    {
                        // 死透后停在复活点等比分牌 MQTT 发 PLAYER_REVIVE
                        a.pause = 0.5f;
                        return;
                    }

                    // 追赶走完一段：路径留空，由 StepRecorded 判断追上没有、没追上再规划下一段
                    if (a.rejoin)
                    {
                        a.path.Clear();
                        return;
                    }

                    a.pause = Random.Range(DwellMinSec, DwellMaxSec);
                    PlanNewGoal(ref a);
                    return;
                }

                wp = a.path[a.pathIndex];
                target = new Vector3(wp.x, wp.y, a.pos.z);
                to = target - a.pos;
                to.z = 0f;
                dist = to.magnitude;
            }

            if (dist < 0.0001f)
            {
                a.vel = Vector3.zero;
                return;
            }

            Vector3 dir = to / dist;
            float spd = a.rejoin ? RejoinSpeedMps : a.speed;
            float step = spd * dt;
            if (step >= dist)
            {
                a.pos = target;
                a.vel = dir * spd;
                a.pathIndex++;
            }
            else
            {
                a.vel = dir * spd;
                a.pos += a.vel * dt;
            }
        }

        void StepFree(ref Agent a, float dt)
        {
            if (a.path == null)
                a.path = new List<Vector2>(4);
            if (a.path.Count == 0)
            {
                a.path.Add(RandomRectPoint());
                a.pathIndex = 0;
            }

            Vector2 wp = a.path[a.path.Count - 1];
            Vector3 target = new Vector3(wp.x, wp.y, a.pos.z);
            Vector3 to = target - a.pos;
            to.z = 0f;
            if (to.magnitude < 0.5f)
            {
                a.path.Clear();
                a.path.Add(RandomRectPoint());
                a.pathIndex = 0;
                return;
            }

            Vector3 dir = to.normalized;
            a.vel = dir * a.speed;
            a.pos += a.vel * dt;
            ClampInArea(ref a.pos);
        }

        /// <summary>
        /// 下一个目标：距离 2~10m，且相对当前位置为对角方向，再 A* 过去。
        /// </summary>
        void PlanNewGoal(ref Agent a)
        {
            a.path.Clear();
            a.pathIndex = 0;
            if (!_usePath)
                return;

            Vector2 from = new Vector2(a.pos.x, a.pos.y);
            if (!InArena(from))
            {
                if (TryRandomArenaPoint(out Vector2 snap))
                {
                    a.pos.x = snap.x;
                    a.pos.y = snap.y;
                    from = snap;
                }
                else
                    return;
            }

            int n = _grid.PickGoalCandidates(from, GoalMinDistM, GoalMaxDistM, GoalCandidateCount, _candBuf);
            // 每段路用新的 salt，同一对起终点也会走不同走廊，避免固定一条蚁路
            int legSalt = Random.Range(1, int.MaxValue);
            for (int i = 0; i < n; i++)
            {
                Vector2 goal = _candBuf[i];
                if (!InArena(goal))
                    continue;
                if (!_grid.TryFindPath(from, goal, a.path, legSalt) || a.path.Count < 2 || !PathInArena(a.path))
                {
                    a.path.Clear();
                    continue;
                }

                // 绕路过长（要绕大半圈才到）的目标直接放弃，避免全员挤在外圈走廊
                if (PathLength(a.path) > PathMaxLenM)
                {
                    a.path.Clear();
                    continue;
                }

                // 拉直：去掉 A* 格点阶梯，走出自然的直线 + 绕墙角
                SimplifyInArena(a.path);

                _grid.AddGoalHeat(goal);
                return;
            }

            a.path.Clear();
            // 候选全不合格：停一小会儿，下一帧重新抽
            a.pause = Mathf.Max(a.pause, 0.5f);
        }

        static float PathLength(List<Vector2> path)
        {
            float len = 0f;
            for (int i = 1; i < path.Count; i++)
                len += Vector2.Distance(path[i - 1], path[i]);
            return len;
        }

        void UpdateReturnHomeFlag(ref Agent a)
        {
            if (a.phase != 0)
                return;
            var behavior = UwbMockModeBehaviors.Current;
            bool allowHome = behavior == null || behavior.ReturnHomeOnDeath;
            bool dead = ScoreCardCombatState.TryGet(a.playerId, out var combat) && combat.hp <= 0;
            if (dead && allowHome && !a.returningHome)
            {
                a.returningHome = true;
                a.rejoin = false;
                a.pause = 0f;
                PlanHome(ref a);
            }
            else if ((!dead || !allowHome) && a.returningHome)
            {
                a.returningHome = false;
                a.path.Clear();
                a.pathIndex = 0;
                if (_tracks != null)
                {
                    // 复活后从出生点追回录制轨迹
                    a.rejoin = true;
                    a.pause = 0f;
                }
                else
                {
                    a.pause = Random.Range(DwellMinSec, DwellMaxSec);
                    PlanNewGoal(ref a);
                }
            }
        }

        void PlanHome(ref Agent a)
        {
            PlanTo(ref a, TeamHome(a.team));
        }

        void PlanTo(ref Agent a, Vector2 home)
        {
            a.path.Clear();
            a.pathIndex = 0;
            if (_usePath && _grid.TryFindPath(new Vector2(a.pos.x, a.pos.y), home, a.path, a.salt | 1)
                && a.path.Count >= 2)
            {
                SimplifyInArena(a.path);
                return;
            }

            a.path.Clear();
            a.path.Add(new Vector2(a.pos.x, a.pos.y));
            a.path.Add(home);
            a.pathIndex = 0;
        }

        // 竞速靶场：playerId 上场；0 无人上场；负数恢复全员自由走动
        void SetOnlyActive(int playerId)
        {
            if (_agents == null)
                return;
            for (int i = 0; i < _agents.Length; i++)
            {
                ref Agent a = ref _agents[i];
                if (playerId < 0 || a.playerId == playerId)
                {
                    a.phase = 0;
                    a.returningHome = false;
                    a.cutActive = false;
                    a.path.Clear();
                    a.pathIndex = 0;
                    a.pause = 0.3f;
                    if (_tracks != null)
                        a.rejoin = true;
                    else
                        PlanNewGoal(ref a);
                }
                else if (a.phase == 0)
                {
                    a.phase = 2;
                    a.rejoin = false;
                    a.returningHome = true;
                    a.pause = 0f;
                    a.parkPoint = PickTeamSpawn(a.team);
                    PlanTo(ref a, a.parkPoint);
                }
            }
        }

        void CheckParked(ref Agent a)
        {
            if (a.phase != 2)
                return;
            if (Vector2.Distance(new Vector2(a.pos.x, a.pos.y), a.parkPoint) < 0.5f)
            {
                a.phase = 1;
                a.vel = Vector3.zero;
                a.returningHome = false;
            }
        }

        Vector2 TeamHome(int team)
        {
            bool topRight = team == 0;
            if (TryPickArenaHome(team, 0f, out Vector2 p))
                return p;
            float hx = _areaX * 0.5f - 1f;
            float hy = _areaY * 0.5f - 1f;
            return topRight ? new Vector2(hx, hy) : new Vector2(-hx, -hy);
        }

        Vector2 PickTeamSpawn(int team)
        {
            // 出生点附近随机散开，避免全叠在同一格
            if (TryPickArenaHome(team, 2.8f, out Vector2 p))
                return p;
            Vector2 home = TeamHome(team);
            return home + new Vector2(Random.Range(-2f, 2f), Random.Range(-2f, 2f));
        }

        /// <summary>新一场开始：全体立刻回到己方出生点附近并重新寻路。</summary>
        public void ResetAllToTeamSpawns()
        {
            if (_agents == null)
                return;
            for (int i = 0; i < _agents.Length; i++)
            {
                int team = _agents[i].team;
                Vector2 start = PickTeamSpawn(team);
                _agents[i].pos = new Vector3(start.x, start.y, 1.2f);
                _agents[i].emit = _agents[i].pos;
                _agents[i].vel = Vector3.zero;
                _agents[i].returningHome = false;
                _agents[i].cutActive = false;
                _agents[i].jumpTimer = 0f;
                _agents[i].jumpOffset = Vector2.zero;
                _agents[i].path.Clear();
                _agents[i].pathIndex = 0;
                _agents[i].pause = Random.Range(0.15f, 1.2f);
                if (_tracks != null)
                    _agents[i].rejoin = true;
                else
                    PlanNewGoal(ref _agents[i]);
            }
        }

        void BindBattleHooks()
        {
            UwbMockBattleHooks.GetSpawnVenueXz = team => TeamHome(team);
            // 3D 层队伍号 0=蓝 1=红，Mock 内部 0=红 1=蓝，取炮位前要反转
            UwbMockBattleHooks.GetCannonVenueXz = venueTeam => TeamHome(1 - venueTeam);
            UwbMockBattleHooks.GetPlayerVenueXz = playerId =>
            {
                if (_agents == null)
                    return null;
                for (int i = 0; i < _agents.Length; i++)
                {
                    if (_agents[i].playerId == playerId)
                        return new Vector2(_agents[i].pos.x, _agents[i].pos.y);
                }

                return null;
            };
            UwbMockBattleHooks.IsNearHome = (playerId, radius) =>
            {
                if (_agents == null)
                    return false;
                for (int i = 0; i < _agents.Length; i++)
                {
                    if (_agents[i].playerId != playerId)
                        continue;
                    Vector2 home = TeamHome(_agents[i].team);
                    Vector2 p = new Vector2(_agents[i].pos.x, _agents[i].pos.y);
                    return Vector2.Distance(p, home) <= Mathf.Max(0.5f, radius);
                }

                return false;
            };
            UwbMockBattleHooks.ResetAllToTeamSpawns = ResetAllToTeamSpawns;
            UwbMockBattleHooks.SetOnlyActivePlayer = SetOnlyActive;
        }

        static void ClearBattleHooks()
        {
            UwbMockBattleHooks.GetSpawnVenueXz = null;
            UwbMockBattleHooks.GetCannonVenueXz = null;
            UwbMockBattleHooks.GetPlayerVenueXz = null;
            UwbMockBattleHooks.IsNearHome = null;
            UwbMockBattleHooks.ResetAllToTeamSpawns = null;
            UwbMockBattleHooks.SetOnlyActivePlayer = null;
        }

        void BuildArenaPoints()
        {
            _arenaPts.Clear();
            _arenaComp = -1;
            if (!_usePath)
                return;

            var ids = new List<int>(512);
            var counts = new Dictionary<int, int>();
            for (float z = ArenaMinZ + ArenaInsetM; z <= ArenaMaxZ - ArenaInsetM; z += ArenaScanStepM)
            {
                for (float x = ArenaMinX + ArenaInsetM; x <= ArenaMaxX - ArenaInsetM; x += ArenaScanStepM)
                {
                    if (!_grid.IsWalkableVenue(x, z) || !_grid.TryGetComponentId(x, z, out int id))
                        continue;
                    _arenaPts.Add(new Vector2(x, z));
                    ids.Add(id);
                    counts[id] = counts.TryGetValue(id, out int c) ? c + 1 : 1;
                }
            }

            int best = 0;
            foreach (var kv in counts)
            {
                if (kv.Value > best)
                {
                    best = kv.Value;
                    _arenaComp = kv.Key;
                }
            }

            for (int i = _arenaPts.Count - 1; i >= 0; i--)
            {
                if (ids[i] != _arenaComp)
                    _arenaPts.RemoveAt(i);
            }
        }

        // 没扫出场内点（网格没就绪）时不做限制
        bool InArena(Vector2 p)
        {
            if (_arenaComp < 0)
                return true;
            if (p.x < ArenaMinX + ArenaInsetM || p.x > ArenaMaxX - ArenaInsetM ||
                p.y < ArenaMinZ + ArenaInsetM || p.y > ArenaMaxZ - ArenaInsetM)
                return false;
            return _grid.TryGetComponentId(p.x, p.y, out int id) && id == _arenaComp;
        }

        bool PathInArena(List<Vector2> path)
        {
            for (int i = 0; i < path.Count; i++)
            {
                if (!InArena(path[i]))
                    return false;
            }

            return true;
        }

        // 拉直会抄近路穿过没清掉的场外格子，拉直后有点出了场地就改用没拉直的 A* 路径
        void SimplifyInArena(List<Vector2> path)
        {
            var original = new List<Vector2>(path);
            _grid.SimplifyPath(path);
            if (!PathInArena(path))
            {
                path.Clear();
                path.AddRange(original);
            }
        }

        bool TryRandomArenaPoint(out Vector2 p)
        {
            if (_arenaPts.Count == 0)
            {
                p = default;
                return false;
            }

            p = _arenaPts[Random.Range(0, _arenaPts.Count)];
            return true;
        }

        // 取离本队大炮最近的场内可走点；spreadM>0 时在「最近距离 + spreadM」范围内随机，出生点不叠在同一格
        bool TryPickArenaHome(int team, float spreadM, out Vector2 p)
        {
            p = default;
            if (_arenaPts.Count == 0)
                return false;

            Vector2 corner = team == 0 ? RedCannonXz : BlueCannonXz;
            float nearest = float.MaxValue;
            Vector2 nearestPt = default;
            for (int i = 0; i < _arenaPts.Count; i++)
            {
                float d = Vector2.Distance(_arenaPts[i], corner);
                if (d < nearest)
                {
                    nearest = d;
                    nearestPt = _arenaPts[i];
                }
            }

            if (spreadM <= 0f)
            {
                p = nearestPt;
                return true;
            }

            float limit = nearest + spreadM;
            int picked = 0;
            for (int i = 0; i < _arenaPts.Count; i++)
            {
                if (Vector2.Distance(_arenaPts[i], corner) > limit)
                    continue;
                // 水塘抽样：范围内每个点被选中的概率相同
                picked++;
                if (Random.Range(0, picked) == 0)
                    p = _arenaPts[i];
            }

            return picked > 0;
        }

        Vector2 RandomRectPoint()
        {
            float hx = Mathf.Max(0.5f, _areaX * 0.5f - 0.5f);
            float hy = Mathf.Max(0.5f, _areaY * 0.5f - 0.5f);
            return new Vector2(Random.Range(-hx, hx), Random.Range(-hy, hy));
        }

        void ClampInArea(ref Vector3 p)
        {
            float hx = _areaX * 0.5f;
            float hy = _areaY * 0.5f;
            p.x = Mathf.Clamp(p.x, -hx, hx);
            p.y = Mathf.Clamp(p.y, -hy, hy);
        }

        // 读已保存的对齐参数（偏移 / 旋转 / 缩放）。反推按默认轴向：场馆 X←PosX、场馆 Z←PosY
        void LoadAlignment()
        {
            UwbConfigData cfg = UwbConfigFile.LoadOrDefault();
            _map = new UwbCoordinateMapper
            {
                yawDegrees = cfg.yawDegrees,
                offsetMeters = new Vector3(cfg.offsetX, cfg.offsetY, cfg.offsetZ),
                scale = new Vector3(cfg.scaleX, cfg.scaleY, cfg.scaleZ),
                flattenHeight = cfg.flattenHeight
            };
            float rad = _map.yawDegrees * Mathf.Deg2Rad;
            _cos = Mathf.Cos(rad);
            _sin = Mathf.Sin(rad);
        }

        static float SafeScale(float s)
        {
            return Mathf.Abs(s) < 1e-4f ? 1f : s;
        }

        // 场馆坐标 → 原始坐标：减偏移 → 反向旋转 → 除缩放（UwbCoordinateMapper.ToVenueMeters 的逆）
        Vector3 RawFromVenue(float venueX, float venueZ, float height)
        {
            float x = venueX - _map.offsetMeters.x;
            float z = venueZ - _map.offsetMeters.z;
            float rx = x * _cos + z * _sin;
            float rz = -x * _sin + z * _cos;
            return new Vector3(rx / SafeScale(_map.scale.x), rz / SafeScale(_map.scale.z), height);
        }

        Vector3 RawVelFromVenue(float venueVelX, float venueVelZ)
        {
            float rx = venueVelX * _cos + venueVelZ * _sin;
            float rz = -venueVelX * _sin + venueVelZ * _cos;
            return new Vector3(rx / SafeScale(_map.scale.x), rz / SafeScale(_map.scale.z), 0f);
        }

        Track[] LoadTracks()
        {
            TextAsset asset = Resources.Load<TextAsset>(TrackResourceName);
            if (asset == null)
            {
                Debug.LogWarning("[UwbMock] 找不到录制轨迹 Resources/" + TrackResourceName + "，退回随机走位");
                return null;
            }

            var tagIds = new List<int>();
            var times = new Dictionary<int, List<float>>();
            var raws = new Dictionary<int, List<Vector3>>();
            var vels = new Dictionary<int, List<Vector3>>();
            CultureInfo inv = CultureInfo.InvariantCulture;
            foreach (string line in asset.text.Split('\n'))
            {
                if (line.Length == 0 || line[0] == '#')
                    continue;
                string[] f = line.Split(' ');
                if (f.Length < 8)
                    continue;
                int tag = int.Parse(f[0], inv);
                if (!times.ContainsKey(tag))
                {
                    tagIds.Add(tag);
                    times[tag] = new List<float>();
                    raws[tag] = new List<Vector3>();
                    vels[tag] = new List<Vector3>();
                }

                times[tag].Add(float.Parse(f[1], inv));
                raws[tag].Add(new Vector3(float.Parse(f[2], inv), float.Parse(f[3], inv), float.Parse(f[4], inv)));
                vels[tag].Add(new Vector3(float.Parse(f[5], inv), float.Parse(f[6], inv), float.Parse(f[7], inv)));
            }

            if (tagIds.Count == 0)
                return null;

            tagIds.Sort();
            var tracks = new Track[tagIds.Count];
            _trackLen = 0f;
            int total = 0;
            int inside = 0;
            for (int i = 0; i < tracks.Length; i++)
            {
                int tag = tagIds[i];
                var tr = new Track
                {
                    t = times[tag].ToArray(),
                    raw = raws[tag].ToArray(),
                    vel = vels[tag].ToArray()
                };
                tr.venue = new Vector2[tr.t.Length];
                for (int k = 0; k < tr.t.Length; k++)
                {
                    Vector3 v = _map.ToVenueMeters(tr.raw[k].x, tr.raw[k].y, tr.raw[k].z);
                    tr.venue[k] = new Vector2(v.x, v.z);
                    total++;
                    if (v.x >= ArenaMinX && v.x <= ArenaMaxX && v.z >= ArenaMinZ && v.z <= ArenaMaxZ)
                        inside++;
                }

                _trackLen = Mathf.Max(_trackLen, tr.t[tr.t.Length - 1]);
                tracks[i] = tr;
            }

            Debug.Log(
                $"[UwbMock] 录制轨迹 tags={tracks.Length} samples={total} len={_trackLen:0.#}s " +
                $"inArena={(total > 0 ? inside * 100f / total : 0f):0.#}%");
            return tracks;
        }

        // 回放时间轴来回走（到头倒放）：首尾位置连续，不用把所有人瞬移回起点
        float TrackTimeAt(Agent a, float extraSec)
        {
            float p = Mathf.Repeat(_clock + a.trackOffsetSec + extraSec, 2f * _trackLen);
            return p < _trackLen ? p : 2f * _trackLen - p;
        }

        static int UpperBound(float[] arr, float v)
        {
            int lo = 0;
            int hi = arr.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (arr[mid] <= v)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            return lo;
        }

        static int LowerBound(float[] arr, float v)
        {
            int lo = 0;
            int hi = arr.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (arr[mid] < v)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            return lo;
        }

        static Vector2 TrackVenueAt(Track tr, float t)
        {
            int k = Mathf.Clamp(UpperBound(tr.t, t) - 1, 0, tr.t.Length - 1);
            return tr.venue[k];
        }

        Vector2 NearestArenaPoint(Vector2 p)
        {
            Vector2 best = p;
            float bestD = float.MaxValue;
            for (int i = 0; i < _arenaPts.Count; i++)
            {
                float d = (_arenaPts[i] - p).sqrMagnitude;
                if (d < bestD)
                {
                    bestD = d;
                    best = _arenaPts[i];
                }
            }

            return best;
        }

        // 回家 / 追赶中走合成路径（输出 = 真值，不叠故障）；追上录制轨迹后逐点发录制的原始数据
        void StepRecorded(ref Agent a, int agentIdx, float dt)
        {
            if (a.returningHome)
            {
                StepAlongPath(ref a, dt);
                a.pos.z = 1.2f;
                a.emit = a.pos;
                return;
            }

            Track tr = _tracks[a.trackIdx];
            float t = TrackTimeAt(a, 0f);
            if (a.rejoin)
            {
                Vector2 here = new Vector2(a.pos.x, a.pos.y);
                Vector2 trackNow = TrackVenueAt(tr, t);
                // 录制点本身可能落在墙里 / 场外（走不过去），走到离它最近的场内可走点也算追上
                if (Vector2.Distance(here, trackNow) < RejoinCloseM ||
                    Vector2.Distance(here, NearestArenaPoint(trackNow)) < 0.5f)
                {
                    a.rejoin = false;
                    a.trackPrevT = t;
                    a.path.Clear();
                    a.pathIndex = 0;
                }
                else
                {
                    StepAlongPath(ref a, dt);
                    a.pos.z = 1.2f;
                    a.emit = a.pos;
                    return;
                }
            }

            float prev = a.trackPrevT;
            a.trackPrevT = t;
            long ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (t > prev)
            {
                for (int k = UpperBound(tr.t, prev); k < tr.t.Length && tr.t[k] <= t; k++)
                    EmitTrackSample(ref a, tr, k, false, ms);
            }
            else if (t < prev)
            {
                for (int k = LowerBound(tr.t, prev) - 1; k >= 0 && tr.t[k] >= t; k--)
                    EmitTrackSample(ref a, tr, k, true, ms);
            }
        }

        void EmitTrackSample(ref Agent a, Track tr, int k, bool reverse, long ms)
        {
            Vector3 v = reverse ? -tr.vel[k] : tr.vel[k];
            _cnt++;
            RawMessageReceived?.Invoke(BuildRawJson(a.uid, a.deviceName, tr.raw[k], v, _cnt, ms));
            Vector3 venueVel = _map.ToVenueVelocity(v.x, v.y, v.z);
            a.pos = new Vector3(tr.venue[k].x, tr.venue[k].y, 1.2f);
            a.vel = new Vector3(venueVel.x, venueVel.z, 0f);
            a.emit = a.pos;
        }

        // 目标取「按追赶速度走到时，录制轨迹那一刻所在的位置」，追上的概率更高
        void PlanRejoin(ref Agent a)
        {
            a.path.Clear();
            a.pathIndex = 0;
            Track tr = _tracks[a.trackIdx];
            Vector2 here = new Vector2(a.pos.x, a.pos.y);
            Vector2 now = TrackVenueAt(tr, TrackTimeAt(a, 0f));
            float lead = Vector2.Distance(here, now) / RejoinSpeedMps;
            Vector2 goal = NearestArenaPoint(TrackVenueAt(tr, TrackTimeAt(a, lead)));
            if (_grid.TryFindPath(here, goal, a.path, a.salt | 1) && a.path.Count >= 2)
            {
                SimplifyInArena(a.path);
                return;
            }

            a.path.Clear();
            a.path.Add(here);
            a.path.Add(goal);
        }

        string BuildPosJson(Agent a, long cnt, long ms)
        {
            Vector3 rawPos = RawFromVenue(a.emit.x, a.emit.y, a.emit.z);
            Vector3 rawVel = RawVelFromVenue(a.vel.x, a.vel.y);
            return BuildRawJson(a.uid, a.deviceName, rawPos, rawVel, cnt, ms);
        }

        static string BuildRawJson(string uid, string deviceName, Vector3 rawPos, Vector3 rawVel, long cnt, long ms)
        {
            var sb = new StringBuilder(256);
            sb.Append("{\"data\":{");
            sb.Append("\"cnt\":").Append(cnt).Append(',');
            sb.Append("\"mapId\":1,");
            sb.Append("\"noiseRadius\":0,");
            sb.Append("\"pos\":[")
                .Append(F(rawPos.x)).Append(',')
                .Append(F(rawPos.y)).Append(',')
                .Append(F(rawPos.z)).Append("],");
            sb.Append("\"vel\":[")
                .Append(F(rawVel.x)).Append(',')
                .Append(F(rawVel.y)).Append(',')
                .Append(F(rawVel.z)).Append("],");
            sb.Append("\"time\":").Append(ms).Append(',');
            sb.Append("\"z\":").Append(F(rawPos.z));
            sb.Append("},\"deviceName\":\"").Append(deviceName).Append("\",");
            sb.Append("\"name\":\"Pos\",");
            sb.Append("\"uid\":\"").Append(uid).Append("\"}");
            return sb.ToString();
        }

        static string F(float v)
        {
            return v.ToString("0.####", CultureInfo.InvariantCulture);
        }
    }
}
