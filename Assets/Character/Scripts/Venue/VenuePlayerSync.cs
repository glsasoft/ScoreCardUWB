using System;
using System.Collections.Generic;
using LetsPiu.Character.Uwb;
using UnityEngine;

namespace LetsPiu.Character
{
    /// <summary>
    /// 客户端位置同步。UWB 延迟模式下按轨迹时间回放（Bridge 已按弧长匀速铺点），
    /// 显示点再短平滑；血量/射击仍用最新包。delay=0 时直播直贴。
    /// </summary>
    [DisallowMultipleComponent]
    public class VenuePlayerSync : MonoBehaviour
    {
        struct Sample
        {
            public double time;
            public Vector3 pos;
            public int hp;
            public int maxHp;
            public int team;
            public string name;
            public bool firing;
        }

        sealed class Track
        {
            public VenuePlayerView view;
            public readonly List<Sample> samples = new List<Sample>(8);
            public double lastPush;
            public double presentedTime;
            public bool started;
            public Quaternion facing;
            public bool hasFacing;
            public Vector3 lastWorld;
            public bool hasLastWorld;
            public float stepEma;
            public double lastArrival;
            public Vector3 venueVel;
            public Vector3 targetWorld;
            public Vector3 displayWorld;
            public Vector3 smoothVel;
            public bool hasTarget;
            public long lastDeviceTimeMs;
            /// <summary>比分牌名册里的玩家；无 UWB 包时也保留在出生点。</summary>
            public bool rosterHeld;
            public bool hasUwbPose;
            /// <summary>最近一次收到该玩家 UWB 定位包的时刻（仅 UWB 包更新，名册占位不更新）。</summary>
            public double lastUwbTime = -1d;
        }

        public static VenuePlayerSync Current { get; private set; }

        /// <summary>每帧角色实际摆放后回调（玩家 id，世界坐标），用于穿墙审计。</summary>
        public event Action<int, Vector3> Presented;

        public int BackSteps { get; private set; }
        public float MaxBackStepSec { get; private set; }

        public int ClampedFrames { get; private set; }
        public int PresentFrames { get; private set; }
        public int StallFrames { get; private set; }
        public int SpikeFrames { get; private set; }
        public float MaxStepM { get; private set; }
        public float MaxArrivalGapSec { get; private set; }
        public float SumArrivalGapSec { get; private set; }
        public int ArrivalCount { get; private set; }
        public int DataJumps { get; private set; }
        public float MaxDataJumpM { get; private set; }
        const float DataJumpM = 1f;

        public void ResetBackStats()
        {
            DataJumps = 0;
            MaxDataJumpM = 0f;
            BackSteps = 0;
            MaxBackStepSec = 0f;
            ClampedFrames = 0;
            PresentFrames = 0;
            StallFrames = 0;
            SpikeFrames = 0;
            MaxStepM = 0f;
            MaxArrivalGapSec = 0f;
            SumArrivalGapSec = 0f;
            ArrivalCount = 0;
        }

        [Tooltip("场馆坐标锚点。留空则用同一个物体上的 VenueSpace，再没有就按场景坐标直接摆。")]
        public VenueSpace space;

        [Tooltip("玩家模型。留空时用胶囊代替，方便美术场景还没好时先看同步。")]
        public GameObject modelPrefab;

        [Tooltip("回放比最新数据包晚多少秒。直播跟手建议 0。")]
        public float interpolationDelay = 0f;

        [Tooltip("多久没收到这个玩家就从场景里拿走。名册模式下不用：超时只虚化不销毁。")]
        public float removeAfterSeconds = 2f;

        [Tooltip("多久没新定位就虚化（网点淡出），恢复定位后取消。")]
        public float locationLostAfterSeconds = 10f;

        [Tooltip("多少米每秒对应角色动画里的走步。跑步大约是这个值的两倍。")]
        public float gaitReferenceSpeed = 1.8f;

        [Tooltip("模型脸朝向和 +Z 不一致时补这个偏航角。")]
        public float modelYawOffset;

        [Tooltip("血条离脚底的高度。按模型身高调。")]
        public float statusHeight = 2.15f;

        public bool snapToGround = true;

        [Tooltip("是否显示玩家头顶的世界空间血条。UI HUD 接管头顶标牌后设为 false。")]
        [SerializeField] bool showWorldStatus = true;

        public bool ShowWorldStatus
        {
            get => showWorldStatus;
            set
            {
                showWorldStatus = value;
                foreach (Track track in _tracks.Values)
                {
                    if (track.view != null)
                        track.view.StatusVisible = value;
                }
            }
        }

        public int PlayerCount => _tracks.Count;

        /// <summary>战况同步中：场上人物停在当前位置，不再跟着新定位走动；定位包仍照常收进缓冲，解除后自然追上。</summary>
        public bool FreezePresentation { get; set; }

        /// <summary>投屏已下发非空玩家列表后为 true；未下发前场上可显示全部 UWB 标签。</summary>
        public bool HasMatchRoster => _hasMatchRoster;

        /// <summary>把当前场上所有玩家视图追加到 buffer（不清空，不分配）。</summary>
        public void CollectViews(List<VenuePlayerView> buffer)
        {
            foreach (Track track in _tracks.Values)
            {
                if (track.view != null)
                    buffer.Add(track.view);
            }
        }

        /// <summary>设置某玩家的多队队伍色（联盟）；color 为 null 回到红/蓝。</summary>
        public void SetPlayerColorOverride(int id, Color? color)
        {
            if (_tracks.TryGetValue(id, out Track track) && track.view != null)
                track.view.SetColorOverride(color);
        }

        /// <summary>该玩家最近一次收到 UWB 定位距今的秒数；从没收到过定位返回 false。</summary>
        public bool TryGetUwbAge(int id, out float ageSec)
        {
            ageSec = 0f;
            if (!_tracks.TryGetValue(id, out Track track) || track.lastUwbTime < 0d)
                return false;
            ageSec = (float)(Time.timeAsDouble - track.lastUwbTime);
            return true;
        }

        /// <summary>取场上玩家当前世界位姿；人已销毁或从未出现则 false。</summary>
        public bool TryGetWorldPose(int id, out Vector3 worldPos, out Quaternion worldRot, out int team)
        {
            worldPos = Vector3.zero;
            worldRot = Quaternion.identity;
            team = 0;
            if (!_tracks.TryGetValue(id, out Track track) || track.view == null)
                return false;
            worldPos = track.hasTarget ? track.displayWorld : track.view.transform.position;
            worldRot = track.view.transform.rotation;
            team = track.view.Team;
            return true;
        }

        readonly Dictionary<int, Track> _tracks = new Dictionary<int, Track>();
        readonly HashSet<int> _seen = new HashSet<int>();
        readonly HashSet<int> _rosterIds = new HashSet<int>();
        readonly List<int> _remove = new List<int>(8);
        readonly RaycastHit[] _hits = new RaycastHit[16];
        bool _hasMatchRoster;

        Transform _root;

        float worldUiScale = 1;

        void Awake()
        {
            if (space == null)
                space = GetComponent<VenueSpace>();

            if (UIRoot.S && UIRoot.S.worldCanvas)
            {
                //this.transform.SetParent(UIRoot.S.worldCanvas.transform);
                var virtualCamera = GameObject.Find("/SceneBase/Virtual Camera");
                Canvas rootCanvas = UIRoot.S.rootCanvas;
                if (virtualCamera != null && rootCanvas != null)
                {
                    float dis = (transform.position - virtualCamera.transform.position).magnitude;
                    worldUiScale = dis / rootCanvas.planeDistance * rootCanvas.transform.localScale.x;
                }
            }
        }

        void OnEnable()
        {
            Current = this;
            if (_root == null)
            {
                var players = new GameObject("Players");
                players.transform.SetParent(transform, false);
                _root = players.transform;
            }
        }

        void OnDisable()
        {
            if (Current == this)
                Current = null;
            DespawnAll();
        }

        public void Push(VenuePlayerSnapshot snapshot)
        {
            if (snapshot == null)
                return;
            Accept(snapshot);
        }

        /// <summary>上游重连/IPS 重启后 deviceTime 可能回退，清掉水位以免新包一直被当旧包丢弃。</summary>
        public void ResetDeviceTimeWatermarks()
        {
            foreach (Track track in _tracks.Values)
                track.lastDeviceTimeMs = 0;
        }

        public void PushAll(IReadOnlyList<VenuePlayerSnapshot> snapshots)
        {
            if (snapshots == null)
                return;

            _seen.Clear();
            for (int i = 0; i < snapshots.Count; i++)
            {
                VenuePlayerSnapshot snapshot = snapshots[i];
                if (snapshot == null)
                    continue;
                _seen.Add(snapshot.id);
                Accept(snapshot);
            }

            _remove.Clear();
            foreach (KeyValuePair<int, Track> pair in _tracks)
            {
                if (_seen.Contains(pair.Key))
                    continue;
                // 名册占位玩家不依赖本帧 UWB 包，不能被空帧清掉
                if (pair.Value.rosterHeld)
                    continue;
                // 还没有玩家列表时，短暂没进本帧的标签也保留，超时只虚化
                if (!_hasMatchRoster)
                    continue;
                _remove.Add(pair.Key);
            }
            for (int i = 0; i < _remove.Count; i++)
                Despawn(_remove[i]);
        }

        void LateUpdate()
        {
            double now = Time.timeAsDouble;
            float lostAfter = Mathf.Max(0.5f, locationLostAfterSeconds);
            _remove.Clear();
            foreach (KeyValuePair<int, Track> pair in _tracks)
            {
                Track track = pair.Value;
                bool stale = now - track.lastPush > lostAfter;
                // 曾经有过定位、超时没新包 → 虚化；名册占位从未定位过的不虚化
                if (track.view != null)
                    track.view.SetLocationLost(track.hasUwbPose && stale);

                // 有玩家列表后只留名册内；没有列表时超时不销毁，只虚化
                if (_hasMatchRoster)
                {
                    if (!track.rosterHeld && !_rosterIds.Contains(pair.Key))
                        _remove.Add(pair.Key);
                }
                else if (!track.hasUwbPose && !track.rosterHeld
                         && now - track.lastPush > Mathf.Max(removeAfterSeconds, lostAfter))
                {
                    _remove.Add(pair.Key);
                }

                // 战况同步中：人物停住，不应用新位姿
                if (FreezePresentation)
                    continue;

                if (interpolationDelay <= 0f)
                    PresentLive(track, now);
                else
                    Present(track);
            }
            for (int i = 0; i < _remove.Count; i++)
                Despawn(_remove[i]);
        }

        /// <summary>
        /// 按比分牌名册保证场上有对应小人：无定位时停在己方出生点附近，有定位后改跟 UWB。
        /// 一旦收到非空名册，清掉所有未绑定玩家的小人，之后只认名册内 id。
        /// venueTeam：0=蓝（右上），1=红（左下）。
        /// </summary>
        public void SyncRosterPlayers(IReadOnlyList<VenueRosterEntry> roster)
        {
            if (_root == null)
            {
                var players = new GameObject("Players");
                players.transform.SetParent(transform, false);
                _root = players.transform;
            }

            _seen.Clear();
            _rosterIds.Clear();
            int redSlot = 0;
            int blueSlot = 0;
            if (roster != null)
            {
                for (int i = 0; i < roster.Count; i++)
                {
                    VenueRosterEntry entry = roster[i];
                    if (entry.id <= 0)
                        continue;
                    _seen.Add(entry.id);
                    _rosterIds.Add(entry.id);
                    int slot = entry.venueTeam == 0 ? blueSlot++ : redSlot++;
                    EnsureRosterPlayer(entry, slot);
                }
            }

            if (_rosterIds.Count > 0)
                _hasMatchRoster = true;

            _remove.Clear();
            foreach (KeyValuePair<int, Track> pair in _tracks)
            {
                if (_seen.Contains(pair.Key))
                    continue;
                // 已有玩家列表：名册外的一律清掉（含仍有 UWB 轨迹的未绑定标签）
                if (_hasMatchRoster)
                    _remove.Add(pair.Key);
                else if (pair.Value.rosterHeld && !pair.Value.hasUwbPose)
                    _remove.Add(pair.Key);
                else
                    pair.Value.rosterHeld = false;
            }
            for (int i = 0; i < _remove.Count; i++)
                Despawn(_remove[i]);
        }

        /// <summary>回到等待开赛、尚无玩家列表时调用：允许再次显示全部 UWB 标签。</summary>
        public void ClearMatchRoster()
        {
            _hasMatchRoster = false;
            _rosterIds.Clear();
            foreach (Track track in _tracks.Values)
                track.rosterHeld = false;
        }

        void EnsureRosterPlayer(VenueRosterEntry entry, int slotIndex)
        {
            Track track = GetOrCreate(entry.id);
            track.rosterHeld = true;
            track.lastPush = Time.timeAsDouble;
            string displayName = string.IsNullOrEmpty(entry.name) ? ("玩家" + entry.id) : entry.name;
            track.view.SetIdentity(displayName, entry.venueTeam);

            int hp = entry.hp;
            int maxHp = entry.maxHp > 0 ? entry.maxHp : 100;
            if (ScoreCardCombatState.TryGet(entry.id, out var combat))
            {
                hp = combat.hp;
                maxHp = combat.maxHp;
            }

            // 已有 UWB 位姿：只跟定位，名册只负责保住 track、刷新队色/名字
            if (track.hasUwbPose)
                return;

            // 已在出生点占位：只刷血量，避免每次名册同步把人拽回
            if (track.started && track.hasTarget)
            {
                ApplyLivePose(track, track.displayWorld, hp, maxHp);
                if (track.samples.Count > 0)
                {
                    Sample s = track.samples[track.samples.Count - 1];
                    s.hp = hp;
                    s.maxHp = maxHp;
                    s.team = entry.venueTeam;
                    s.name = displayName;
                    track.samples[track.samples.Count - 1] = s;
                }
                return;
            }

            Vector3 venue = RosterSpawnVenue(entry.venueTeam, slotIndex);
            Vector3 world = ToWorld(venue);
            if (snapToGround)
                world = SnapGround(world, track.view.transform);

            track.samples.Clear();
            track.samples.Add(new Sample
            {
                time = Time.timeAsDouble,
                pos = world,
                hp = hp,
                maxHp = maxHp,
                team = entry.venueTeam,
                name = displayName,
                firing = false
            });
            track.presentedTime = Time.timeAsDouble;
            track.started = true;
            track.venueVel = Vector3.zero;
            track.targetWorld = world;
            track.hasTarget = true;
            track.displayWorld = world;
            track.smoothVel = Vector3.zero;
            ApplyLivePose(track, world, hp, maxHp);
        }

        // 与 Mock 大炮位置一致：红队左下、蓝队右上（场馆 XZ）
        static readonly Vector2 RedSpawnXz = new Vector2(10.5f, 4.6f);
        static readonly Vector2 BlueSpawnXz = new Vector2(-9.4f, -12.1f);

        static Vector3 RosterSpawnVenue(int venueTeam, int slotIndex)
        {
            Vector2 home = venueTeam == 0 ? BlueSpawnXz : RedSpawnXz;
            // 在出生点附近散开，避免全叠在一起
            float angle = slotIndex * 0.9f;
            float radius = 0.6f + (slotIndex % 5) * 0.35f;
            float x = home.x + Mathf.Cos(angle) * radius;
            float z = home.y + Mathf.Sin(angle) * radius;
            return new Vector3(x, 0f, z);
        }

        void Accept(VenuePlayerSnapshot snapshot)
        {
            // 已有玩家列表后，忽略未绑定到名册的标签，不再生成小人
            if (_hasMatchRoster && !_rosterIds.Contains(snapshot.id))
                return;

            Track track = GetOrCreate(snapshot.id);
            track.hasUwbPose = true;
            if (track.view != null)
                track.view.SetLocationLost(false);
            // 优先用快照时间（绕路拐点会略早于终点），否则用本地到达时刻
            double arrival = snapshot.time > 1d ? snapshot.time : Time.timeAsDouble;
            double wallNow = Time.timeAsDouble;
            if (track.lastArrival > 0d)
            {
                float gap = (float)(wallNow - track.lastArrival);
                ArrivalCount++;
                SumArrivalGapSec += gap;
                if (gap > MaxArrivalGapSec)
                    MaxArrivalGapSec = gap;
            }
            track.lastArrival = wallNow;
            track.lastPush = wallNow;
            track.lastUwbTime = wallNow;
            track.view.SetIdentity(snapshot.name, snapshot.team);

            if (snapshot.deviceTimeMs > 0 &&
                track.lastDeviceTimeMs > 0 &&
                snapshot.deviceTimeMs < track.lastDeviceTimeMs &&
                interpolationDelay > 0f)
            {
                RecordLatency(snapshot, track.hasLastWorld ? track.lastWorld : default);
                return;
            }

            if (snapshot.deviceTimeMs > 0 && interpolationDelay > 0f)
                track.lastDeviceTimeMs = snapshot.deviceTimeMs;

            // 直播即时：丢弃更旧 deviceTime；收到就立刻贴点
            if (interpolationDelay <= 0f)
            {
                if (snapshot.deviceTimeMs > 0 &&
                    track.lastDeviceTimeMs > 0 &&
                    snapshot.deviceTimeMs < track.lastDeviceTimeMs)
                {
                    RecordLatency(snapshot, track.hasLastWorld ? track.lastWorld : default);
                    return;
                }

                if (snapshot.deviceTimeMs > 0)
                    track.lastDeviceTimeMs = snapshot.deviceTimeMs;

                Vector3 world = ToWorld(new Vector3(snapshot.x, snapshot.y, snapshot.z));
                if (snapToGround)
                    world = SnapGround(world, track.view.transform);
                if (track.samples.Count > 0)
                {
                    Vector3 jump = world - track.samples[track.samples.Count - 1].pos;
                    jump.y = 0f;
                    float dist = jump.magnitude;
                    if (dist > DataJumpM)
                        DataJumps++;
                    if (dist > MaxDataJumpM)
                        MaxDataJumpM = dist;
                }

                var sample = new Sample
                {
                    time = arrival,
                    pos = world,
                    hp = snapshot.hp,
                    maxHp = snapshot.maxHp,
                    team = snapshot.team,
                    name = snapshot.name,
                    firing = snapshot.firing
                };
                track.samples.Clear();
                track.samples.Add(sample);
                track.presentedTime = arrival;
                track.started = true;
                track.venueVel = new Vector3(snapshot.velX, snapshot.velY, snapshot.velZ);
                track.targetWorld = world;
                track.hasTarget = true;
                track.displayWorld = world;
                track.smoothVel = Vector3.zero;
                ApplyLivePose(track, world, snapshot.hp, snapshot.maxHp);
                RecordLatency(snapshot, world);
                return;
            }

            AddSample(track, new Sample
            {
                time = arrival,
                pos = new Vector3(snapshot.x, snapshot.y, snapshot.z),
                hp = snapshot.hp,
                maxHp = snapshot.maxHp,
                team = snapshot.team,
                name = snapshot.name,
                firing = snapshot.firing
            });
            RecordLatency(snapshot, track.samples.Count > 0 ? track.samples[track.samples.Count - 1].pos : default);
        }

        void PresentLive(Track track, double now)
        {
            _ = now;
            // Accept 已按网页方式瞬时贴点；这里只做保底刷新（例如地面吸附变化）
            if (!track.hasTarget || track.view == null)
                return;

            Vector3 world = track.targetWorld;
            if (snapToGround)
                world = SnapGround(world, track.view.transform);
            track.displayWorld = world;
            track.smoothVel = Vector3.zero;

            int hp = track.samples.Count > 0 ? track.samples[0].hp : 100;
            int maxHp = track.samples.Count > 0 ? track.samples[0].maxHp : 100;
            ApplyLivePose(track, world, hp, maxHp);
        }

        void ApplyLivePose(Track track, Vector3 world, int hp, int maxHp)
        {
            Quaternion rot = FacingLatest(track, world);
            if (ScoreCardCombatState.TryGet(track.view.Id, out var combat))
            {
                hp = combat.hp;
                maxHp = combat.maxHp;
            }

            track.view.Show(world, rot, hp, maxHp);
            RecordStep(track, world);
            Presented?.Invoke(track.view.Id, world);
        }

        void RecordLatency(VenuePlayerSnapshot snapshot, Vector3 world)
        {
            if (snapshot == null || snapshot.latencyNetTicks <= 0)
                return;
            long showTicks = UwbLatencyProbe.NowTicks();
            long dequeue = snapshot.latencyDequeueTicks > 0
                ? snapshot.latencyDequeueTicks
                : showTicks;
            UwbLatencyProbe.RecordPipeline(
                snapshot.id,
                snapshot.uid,
                snapshot.latencyNetTicks,
                dequeue,
                showTicks,
                snapshot.deviceTimeMs,
                new Vector3(snapshot.x, snapshot.y, snapshot.z),
                snapshot.pendingAtDequeue);
        }

        Track GetOrCreate(int id)
        {
            if (_tracks.TryGetValue(id, out Track track))
                return track;

            var go = modelPrefab != null ? Instantiate(modelPrefab, _root) : CreatePlaceholder();
            go.transform.SetParent(_root, false);
            VenuePlayerView view = go.GetComponent<VenuePlayerView>();
            if (view == null)
                view = go.AddComponent<VenuePlayerView>();
            Renderer tint = modelPrefab == null ? go.GetComponentInChildren<Renderer>() : null;
            view.Bind(id, tint, gaitReferenceSpeed, statusHeight, worldUiScale);
            view.StatusVisible = showWorldStatus;
            if (VenuePrematchLook.Active)
                VenuePrematchLook.ApplyTo(view);

            track = new Track { view = view };
            _tracks.Add(id, track);
            return track;
        }

        GameObject CreatePlaceholder()
        {
            var root = new GameObject("Player");
            var body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            body.name = "Body";
            Collider collider = body.GetComponent<Collider>();
            if (collider != null)
                Destroy(collider);
            body.transform.SetParent(root.transform, false);
            body.transform.localPosition = new Vector3(0f, 1f, 0f);
            return root;
        }

        void AddSample(Track track, Sample sample)
        {
            List<Sample> list = track.samples;
            int count = list.Count;
            if (count > 0 && sample.time < list[count - 1].time - 0.0001d)
                return;

            // 写入前转成世界坐标并贴地，之后插值直接用这些点。挡墙由 UwbPositionCorrector 负责。
            Vector3 world = ToWorld(sample.pos);
            if (snapToGround)
                world = SnapGround(world, track.view.transform);
            sample.pos = world;

            // 相邻两个输入点之间的水平距离：大了说明是数据本身在跳（Mock 故障或纠偏输出），不是渲染的问题
            if (count > 0)
            {
                Vector3 jump = world - list[count - 1].pos;
                jump.y = 0f;
                float dist = jump.magnitude;
                if (dist > DataJumpM)
                    DataJumps++;
                if (dist > MaxDataJumpM)
                    MaxDataJumpM = dist;
            }

            if (count > 0 && sample.time - list[count - 1].time < 0.0001d)
                list[count - 1] = sample;
            else
                list.Add(sample);

            // 缓冲要比回放延迟长，否则回放时间落到最旧的点之前，玩家会被钉在最旧点上走一截停一截；
            // 断档后回放时间会落后于 now-delay，未播放的点不能裁
            double keep = sample.time - Math.Max(1d, interpolationDelay + 0.75d);
            if (track.started)
                keep = Math.Min(keep, track.presentedTime - 0.1d);
            int drop = 0;
            while (drop < list.Count - 2 && list[drop + 1].time < keep)
                drop++;
            if (drop > 0)
                list.RemoveRange(0, drop);
            // 2s 延迟 + 拐点采样需要更长队列，32 会裁掉历史导致卡顿后瞬移
            int maxSamples = Mathf.Clamp(
                Mathf.CeilToInt((interpolationDelay + (float)Uwb.UwbPlayback.MaxRenderLagSec + 1.5f) * 60f),
                64,
                512);
            if (list.Count > maxSamples)
                list.RemoveRange(0, list.Count - maxSamples);
        }

        void Present(Track track)
        {
            List<Sample> samples = track.samples;
            if (samples.Count == 0)
                return;

            int last = samples.Count - 1;
            // 回放时间跟着本地时钟走。若钉在「最新一包的时间」上，两包之间位置不变，下一包到了才跳一截。
            double renderTime = samples.Count == 1
                ? samples[0].time
                : Time.timeAsDouble - Math.Max(0d, interpolationDelay);
            // 源断档超过缓冲时人会停在最后一点；新数据到了不直接跳到 now-delay，而是从停下处按 CatchUpRate 倍速追回，
            // 落后超过 MaxRenderLagSec 才放弃追赶直接对齐
            if (track.started && samples.Count > 1)
            {
                double behind = renderTime - track.presentedTime;
                if (behind > 0d && behind < Uwb.UwbPlayback.MaxRenderLagSec)
                    renderTime = Math.Min(renderTime, track.presentedTime + Time.deltaTime * Uwb.UwbPlayback.CatchUpRate);
            }
            if (renderTime > samples[last].time)
            {
                renderTime = samples[last].time;
                if (samples.Count > 1)
                    ClampedFrames++;
            }
            if (renderTime < samples[0].time)
                renderTime = samples[0].time;
            // 回放延迟变大时只是停一会儿，不能让回放时间倒退，否则走动的人会一起往回缩
            if (track.started && renderTime < track.presentedTime)
            {
                float back = (float)(track.presentedTime - renderTime);
                BackSteps++;
                if (back > MaxBackStepSec)
                    MaxBackStepSec = back;
                renderTime = track.presentedTime;
            }

            // 直接跟轨迹回放点：不再限速 SmoothDamp（限速会在目标超前后额外拖出数秒）
            Vector3 world = Evaluate(samples, renderTime);
            if (snapToGround)
                world = SnapGround(world, track.view.transform);
            track.displayWorld = world;
            track.hasTarget = true;
            track.smoothVel = Vector3.zero;

            Quaternion rot = Facing(track, samples, renderTime, world);

            Sample newest = samples[last];
            int hp = newest.hp;
            int maxHp = newest.maxHp;
            // 比分牌 MQTT 战斗态覆盖定位默认血量（击中/阵亡/复活）。
            if (ScoreCardCombatState.TryGet(track.view.Id, out var combat))
            {
                hp = combat.hp;
                maxHp = combat.maxHp;
            }

            track.view.Show(world, rot, hp, maxHp);
            RecordStep(track, world);
            Presented?.Invoke(track.view.Id, world);

            if (!track.started)
                track.presentedTime = renderTime - 0.0001d;
            //if (newest.hp > 0)
            //{
            //    for (int i = 0; i < samples.Count; i++)
            //    {
            //        Sample sample = samples[i];
            //        if (sample.firing && sample.time > track.presentedTime && sample.time <= renderTime)
            //        {
            //            track.view.Fire();
            //            break;
            //        }
            //    }
            //}

            track.presentedTime = renderTime;
            track.started = true;
        }

        void RecordStep(Track track, Vector3 world)
        {
            if (track.hasLastWorld)
            {
                Vector3 d = world - track.lastWorld;
                d.y = 0f;
                float step = d.magnitude;
                PresentFrames++;
                if (step > MaxStepM)
                    MaxStepM = step;
                // 走动中的玩家，某一帧几乎不动或突然跨出几倍的步子，就算一次不均匀
                if (track.stepEma > 0.01f)
                {
                    if (step < track.stepEma * 0.1f)
                        StallFrames++;
                    else if (step > track.stepEma * 3f)
                        SpikeFrames++;
                }
                track.stepEma += (step - track.stepEma) * 0.1f;
            }
            track.lastWorld = world;
            track.hasLastWorld = true;
        }

        static Vector3 Evaluate(List<Sample> samples, double time)
        {
            if (time <= samples[0].time)
                return samples[0].pos;

            int last = samples.Count - 1;
            if (time >= samples[last].time)
                return samples[last].pos;

            int index = 0;
            while (index < last - 1 && samples[index + 1].time < time)
                index++;
            Sample a = samples[index];
            Sample b = samples[index + 1];
            double span = b.time - a.time;
            float t = span > 0.00001d ? (float)((time - a.time) / span) : 1f;
            return Vector3.Lerp(a.pos, b.pos, t);
        }

        const double FaceWindow = 0.25d;
        const float FaceMinDistance = 0.08f;

        Quaternion Facing(Track track, List<Sample> samples, double renderTime, Vector3 worldPos)
        {
            // 没有服务器朝向。看这一小段水平位移；太短就保持上次，免得定位抖动把人转圈。
            Vector3 from = Evaluate(samples, renderTime - FaceWindow);
            return FinishFacing(track, worldPos - from);
        }

        Quaternion FacingLatest(Track track, Vector3 worldPos)
        {
            Vector3 flat = track.hasLastWorld ? worldPos - track.lastWorld : Vector3.zero;
            return FinishFacing(track, flat);
        }

        Quaternion FinishFacing(Track track, Vector3 flat)
        {
            flat.y = 0f;
            if (flat.sqrMagnitude >= FaceMinDistance * FaceMinDistance)
            {
                Quaternion want = Quaternion.LookRotation(flat, Vector3.up);
                track.facing = track.hasFacing
                    ? Quaternion.Slerp(track.facing, want, 1f - Mathf.Exp(-10f * Time.deltaTime))
                    : want;
                track.hasFacing = true;
            }

            Quaternion rot = track.hasFacing ? track.facing : DefaultFacing();
            if (modelYawOffset != 0f)
                rot *= Quaternion.Euler(0f, modelYawOffset, 0f);
            return rot;
        }

        Quaternion DefaultFacing()
        {
            Vector3 forward = ToWorld(Vector3.forward) - ToWorld(Vector3.zero);
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.0001f)
                return Quaternion.identity;
            return Quaternion.LookRotation(forward, Vector3.up);
        }

        Vector3 SnapGround(Vector3 world, Transform ignore)
        {
            Vector3 origin = world + Vector3.up * 4f;
            int count = Physics.RaycastNonAlloc(origin, Vector3.down, _hits, 8f, 1 << Layer.MAP, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            bool found = false;
            Vector3 point = world;
            for (int i = 0; i < count; i++)
            {
                Transform hit = _hits[i].collider.transform;
                if (hit == ignore || hit.IsChildOf(ignore))
                    continue;
                if (_hits[i].distance >= best)
                    continue;
                best = _hits[i].distance;
                point = _hits[i].point;
                found = true;
            }
            if (found)
                world.y = point.y;
            return world;
        }

        Vector3 ToWorld(Vector3 venue)
        {
            return space != null ? space.ToWorld(venue) : venue;
        }

        void Despawn(int id)
        {
            if (!_tracks.TryGetValue(id, out Track track))
                return;
            _tracks.Remove(id);
            if (track.view != null)
                Destroy(track.view.gameObject);
        }

        /// <summary>
        /// 清空场上全部玩家（切换数据源/Mock 人数时调用，避免残留）。
        /// </summary>
        public void ClearAllPlayers()
        {
            DespawnAll();
        }

        /// <summary>
        /// 定位包因过期被丢弃时仍刷新存活时间，避免人从场上消失。
        /// </summary>
        public void KeepAlive(int id)
        {
            if (!_tracks.TryGetValue(id, out Track track))
                return;
            double now = Time.timeAsDouble;
            track.lastPush = now;
            track.lastArrival = now;
        }

        /// <summary>
        /// 把场上玩家的插值样本与当前显示一并平移（世界坐标）。改偏移量时用，避免清场重连。
        /// </summary>
        public void TranslateAllWorld(Vector3 worldDelta)
        {
            if (worldDelta.sqrMagnitude < 1e-12f)
                return;
            foreach (Track track in _tracks.Values)
            {
                List<Sample> samples = track.samples;
                for (int i = 0; i < samples.Count; i++)
                {
                    Sample s = samples[i];
                    s.pos += worldDelta;
                    samples[i] = s;
                }

                if (track.hasLastWorld)
                    track.lastWorld += worldDelta;
                if (track.view != null)
                    track.view.transform.position += worldDelta;
            }
        }

        void DespawnAll()
        {
            foreach (Track track in _tracks.Values)
            {
                if (track.view != null)
                    Destroy(track.view.gameObject);
            }
            _tracks.Clear();
        }
    }
}
