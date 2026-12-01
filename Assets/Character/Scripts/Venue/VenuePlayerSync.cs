using System;
using System.Collections.Generic;
using UnityEngine;

namespace LetsPiu.Character
{
    /// <summary>
    /// 客户端位置同步。服务器接入后，在主线程把玩家快照交给 Push 或 PushAll。
    /// Push 更新单个玩家；PushAll 用整份名单替换，名单里没有的玩家会立刻移除。
    /// 超过 removeAfterSeconds 没有任何更新的玩家也会移除。
    /// 位置按 interpolationDelay 回放，血量和射击用最新一包，避免血条跟着位置一起滞后。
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
        }

        public static VenuePlayerSync Current { get; private set; }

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

        [Tooltip("回放比最新数据包晚多少秒。要大于发送间隔，两包之间才有缓冲可插值。")]
        public float interpolationDelay = 0.3f;

        [Tooltip("多久没收到这个玩家就从场景里拿走。")]
        public float removeAfterSeconds = 2f;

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

        /// <summary>把当前场上所有玩家视图追加到 buffer（不清空，不分配）。</summary>
        public void CollectViews(List<VenuePlayerView> buffer)
        {
            foreach (Track track in _tracks.Values)
            {
                if (track.view != null)
                    buffer.Add(track.view);
            }
        }

        readonly Dictionary<int, Track> _tracks = new Dictionary<int, Track>();
        readonly HashSet<int> _seen = new HashSet<int>();
        readonly List<int> _remove = new List<int>(8);
        readonly RaycastHit[] _hits = new RaycastHit[16];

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
                if (!_seen.Contains(pair.Key))
                    _remove.Add(pair.Key);
            }
            for (int i = 0; i < _remove.Count; i++)
                Despawn(_remove[i]);
        }

        void LateUpdate()
        {
            double now = Time.timeAsDouble;
            _remove.Clear();
            foreach (KeyValuePair<int, Track> pair in _tracks)
            {
                if (now - pair.Value.lastPush > removeAfterSeconds)
                    _remove.Add(pair.Key);
                else
                    Present(pair.Value);
            }
            for (int i = 0; i < _remove.Count; i++)
                Despawn(_remove[i]);
        }

        void Accept(VenuePlayerSnapshot snapshot)
        {
            Track track = GetOrCreate(snapshot.id);
            // UWB 数据只用来摆位置，时间直接用本地收到的时刻，不对齐服务器时钟
            double arrival = Time.timeAsDouble;
            if (track.lastArrival > 0d)
            {
                float gap = (float)(arrival - track.lastArrival);
                ArrivalCount++;
                SumArrivalGapSec += gap;
                if (gap > MaxArrivalGapSec)
                    MaxArrivalGapSec = gap;
            }
            track.lastArrival = arrival;
            track.lastPush = arrival;
            track.view.SetIdentity(snapshot.name, snapshot.team);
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

            // 缓冲要比回放延迟长，否则回放时间落到最旧的点之前，玩家会被钉在最旧点上走一截停一截
            double keep = sample.time - Math.Max(1d, interpolationDelay + 0.5d);
            int drop = 0;
            while (drop < list.Count - 2 && list[drop + 1].time < keep)
                drop++;
            if (drop > 0)
                list.RemoveRange(0, drop);
            if (list.Count > 32)
                list.RemoveRange(0, list.Count - 32);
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

            Vector3 world = Evaluate(samples, renderTime);
            if (snapToGround)
                world = SnapGround(world, track.view.transform);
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
            Vector3 flat = worldPos - from;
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
