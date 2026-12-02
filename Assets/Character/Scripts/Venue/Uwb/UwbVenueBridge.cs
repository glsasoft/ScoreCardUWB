using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using UnityEngine;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// 原始推送 → 解析 →（可选录制）→ VenuePlayerSnapshot → VenuePlayerSync。
    /// 网络线程入队，主线程出队推送。
    /// </summary>
    public sealed class UwbVenueBridge
    {
        struct QueuedRaw
        {
            public string json;
            public long netTicks;
        }

        readonly ConcurrentQueue<QueuedRaw> _rawQueue = new ConcurrentQueue<QueuedRaw>();
        readonly Dictionary<int, VenuePlayerSnapshot> _latest = new Dictionary<int, VenuePlayerSnapshot>(64);
        readonly Dictionary<string, long> _lastDeviceTimeMs = new Dictionary<string, long>(64);
        readonly Dictionary<int, double> _lastPoseStamp = new Dictionary<int, double>(64);
        readonly Dictionary<int, Vector3> _lastPoseVenue = new Dictionary<int, Vector3>(64);
        readonly Dictionary<int, double> _clockOffset = new Dictionary<int, double>(64);
        readonly Dictionary<int, double> _clockOffsetAt = new Dictionary<int, double>(64);
        readonly List<VenuePlayerSnapshot> _batch = new List<VenuePlayerSnapshot>(64);
        readonly List<Vector3> _routePoints = new List<Vector3>(32);
        readonly List<float> _routeCum = new List<float>(32);
        int _staleDropped;
        int _ageDropped;
        readonly UwbCoordinateMapper _mapper;
        readonly UwbTagRegistry _registry;
        readonly VenuePlayerSync _sync;
        readonly bool _usePushAll;
        readonly float _pushAllInterval;
        UwbRecorder _recorder;
        UwbSessionTrace _sessionTrace;
        UwbPositionCorrector _corrector;
        VenueSpace _debugSpace;
        UwbRawPositionMarkers _rawMarkers;
        readonly List<Vector3> _correctWaypoints = new List<Vector3>(32);
        float _pushAcc;
        int _accepted;
        int _parseFail;
        float _maxDeviceAgeSec;
        float _sumDeviceAgeSec;
        int _deviceAgeCount;
        Vector3 _lastVenue;

        public int Accepted => _accepted;
        public int ParseFail => _parseFail;
        public int PendingRaw => _rawQueue.Count;
        public int TrackedTags => _latest.Count;
        public float MaxDeviceAgeSec => _maxDeviceAgeSec;
        public float AvgDeviceAgeSec => _deviceAgeCount > 0 ? _sumDeviceAgeSec / _deviceAgeCount : 0f;
        public Vector3 LastVenue => _lastVenue;
        public int StaleDropped => _staleDropped;
        public int AgeDropped => _ageDropped;

        public void ResetAgeStats()
        {
            _maxDeviceAgeSec = 0f;
            _sumDeviceAgeSec = 0f;
            _deviceAgeCount = 0;
            _staleDropped = 0;
            _ageDropped = 0;
        }

        /// <summary>软重连后清空时间戳水位，避免短暂拒收新流。</summary>
        public void ResetFreshnessState()
        {
            _lastDeviceTimeMs.Clear();
            _lastPoseStamp.Clear();
            _lastPoseVenue.Clear();
            _clockOffset.Clear();
            _clockOffsetAt.Clear();
            _sync?.ResetDeviceTimeWatermarks();
            ResetAgeStats();
        }

        // 用 deviceTime 打时间戳：本机时钟偏移跟踪最小到达延迟（缓慢上漂），
        // 且最多落后到达时刻 MaxStampLagSec，网络成批到达时走速不再忽快忽慢
        const double MaxStampLagSec = 0.35d;
        const double OffsetDriftPerSec = 0.05d;

        double StampFor(int playerId, long deviceTimeMs, double now)
        {
            double stamp = now;
            if (deviceTimeMs > 0)
            {
                double dev = deviceTimeMs / 1000d;
                double est = now - dev;
                if (_clockOffset.TryGetValue(playerId, out double offset))
                {
                    double since = Math.Max(0d, now - _clockOffsetAt[playerId]);
                    offset = Math.Min(offset + OffsetDriftPerSec * since, est);
                    offset = Math.Max(offset, est - MaxStampLagSec);
                }
                else
                {
                    offset = est;
                }

                _clockOffset[playerId] = offset;
                _clockOffsetAt[playerId] = now;
                stamp = dev + offset;
            }

            if (_lastPoseStamp.TryGetValue(playerId, out double last) && stamp <= last + 0.001d)
                stamp = last + 0.001d;
            return stamp;
        }

        public UwbVenueBridge(
            VenuePlayerSync sync,
            UwbCoordinateMapper mapper,
            UwbTagRegistry registry,
            bool usePushAll,
            float pushAllInterval)
        {
            _sync = sync;
            _mapper = mapper ?? new UwbCoordinateMapper();
            _registry = registry ?? new UwbTagRegistry();
            _registry.Rebuild();
            _usePushAll = usePushAll;
            _pushAllInterval = Mathf.Max(0.05f, pushAllInterval);
        }

        public void SetRecorder(UwbRecorder recorder)
        {
            _recorder = recorder;
        }

        public void SetSessionTrace(UwbSessionTrace trace)
        {
            _sessionTrace = trace;
        }

        /// <summary>
        /// corrector 为空则不纠偏。debugSpace 非空时，被纠偏超过 0.25m 的点在 Scene 视图画红线（原始→纠偏）。
        /// </summary>
        public void SetCorrector(UwbPositionCorrector corrector, VenueSpace debugSpace = null)
        {
            _corrector = corrector;
            _debugSpace = debugSpace;
        }

        /// <summary>
        /// 场景中显示纠偏前的原始定位点（实时，不随 lagFrames 滞后）。
        /// </summary>
        public void SetRawMarkers(UwbRawPositionMarkers markers)
        {
            _rawMarkers?.Dispose();
            _rawMarkers = markers;
        }

        public void DisposeAids()
        {
            _rawMarkers?.Dispose();
            _rawMarkers = null;
            _corrector = null;
            _debugSpace = null;
        }

        /// <summary>
        /// 热更新偏移：平移纠偏缓冲、最新快照与原始标记，不清空玩家。
        /// </summary>
        public void TranslateVenue(Vector3 venueDelta, VenueSpace space)
        {
            if (venueDelta.sqrMagnitude < 1e-12f)
                return;

            _corrector?.TranslateVenue(venueDelta);

            _batch.Clear();
            foreach (var kv in _latest)
            {
                VenuePlayerSnapshot s = kv.Value;
                if (s == null)
                    continue;
                s.x += venueDelta.x;
                s.y += venueDelta.y;
                s.z += venueDelta.z;
                _latest[kv.Key] = s;
            }

            if (space != null)
            {
                Vector3 worldDelta = space.ToWorld(venueDelta) - space.ToWorld(Vector3.zero);
                _rawMarkers?.TranslateWorld(worldDelta);
            }
        }

        public void OnRawMessage(string raw)
        {
            if (string.IsNullOrEmpty(raw))
                return;
            _rawQueue.Enqueue(new QueuedRaw
            {
                json = raw,
                netTicks = UwbLatencyProbe.NowTicks()
            });
        }

        void DrawCorrection(Vector3 raw, Vector3 corrected)
        {
            if (_debugSpace == null)
                return;
            Vector3 d = corrected - raw;
            d.y = 0f;
            if (d.sqrMagnitude < 0.0625f)
                return;
            Vector3 lift = new Vector3(0f, 0.1f, 0f);
            Debug.DrawLine(
                _debugSpace.ToWorld(raw) + lift,
                _debugSpace.ToWorld(corrected) + lift,
                Color.red,
                0.6f);
        }

        public void Tick(float deltaTime)
        {
            if (_sync == null)
                return;

            // 主线程积压时直接丢掉旧 raw，只留队尾一小段（网页不会排队播历史）
            int pending = _rawQueue.Count;
            if (pending > 48)
            {
                int drop = pending - 16;
                for (int i = 0; i < drop; i++)
                {
                    if (!_rawQueue.TryDequeue(out _))
                        break;
                }
            }

            double now = Time.timeAsDouble;
            while (_rawQueue.TryDequeue(out QueuedRaw queued))
            {
                string raw = queued.json;
                long dequeueTicks = UwbLatencyProbe.NowTicks();

                // Ping/Ack 等心跳不录、不算解析失败
                if (UwbPosParser.IsIgnorableNonPos(raw))
                    continue;

                _recorder?.EnqueueRaw(raw);
                _sessionTrace?.EnqueueRaw(raw);
                if (!UwbPosParser.TryParse(raw, now, out UwbPosEvent evt))
                {
                    _parseFail++;
                    continue;
                }

                var binding = _registry.Resolve(evt.uid, evt.deviceName);
                if (binding == null)
                    continue;

                // 只接受该标签更新的 deviceTime（旧包直接丢）
                string tagKey = !string.IsNullOrEmpty(evt.uid) ? evt.uid : evt.deviceName;
                if (evt.deviceTimeMs > 0 && !string.IsNullOrEmpty(tagKey))
                {
                    if (_lastDeviceTimeMs.TryGetValue(tagKey, out long prevTime) &&
                        evt.deviceTimeMs < prevTime)
                    {
                        _staleDropped++;
                        continue;
                    }
                }

                // 只记统计；不用墙钟 age 丢包。IPS/本机时钟常差数秒，网页也不按墙钟过滤。
                // 新鲜度靠上面的 deviceTime 单调水位（同标签旧包丢弃）。
                if (evt.deviceTimeMs > 0)
                {
                    float ageSec = (float)(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 -
                                           evt.deviceTimeMs / 1000.0);
                    _deviceAgeCount++;
                    _sumDeviceAgeSec += ageSec;
                    if (ageSec > _maxDeviceAgeSec)
                        _maxDeviceAgeSec = ageSec;

                    if (!string.IsNullOrEmpty(tagKey))
                        _lastDeviceTimeMs[tagKey] = evt.deviceTimeMs;
                }

                Vector3 rawVenue = _mapper.ToVenueMeters(evt.rawX, evt.rawY, evt.rawZ);
                Vector3 venue = rawVenue;
                Vector3 venueVel = _mapper.ToVenueVelocity(evt.velX, evt.velY, evt.velZ);
                _lastVenue = venue;

                // 黄点始终跟原始定位；角色走纠偏后的缓冲轨迹
                _rawMarkers?.UpdateMarker(binding.playerId, binding.displayName, rawVenue);

                float yaw = 0f;
                double stamp = StampFor(binding.playerId, evt.deviceTimeMs, now);
                bool didCorrect = false;
                _correctWaypoints.Clear();

                if (_corrector != null)
                {
                    if (!_corrector.Submit(binding.playerId, stamp, rawVenue, yaw,
                            out venue, out yaw, out stamp, out Vector3 correctedRaw, _correctWaypoints))
                        continue;
                    rawVenue = correctedRaw;
                    didCorrect = true;
                    DrawCorrection(rawVenue, venue);
                }

                _sessionTrace?.EnqueuePose(
                    binding.playerId,
                    evt.uid,
                    binding.displayName,
                    evt.deviceTimeMs,
                    rawVenue,
                    venue,
                    didCorrect);

                // 折线按弧长铺在 (prevStamp, stamp] 内：匀速走完本段，终点时刻不后延（不额外滞后）
                if (!_usePushAll)
                    PushRoute(binding, evt, queued, dequeueTicks, venue, venueVel, stamp);
                else
                {
                    var snap = MakeSnap(binding, evt, queued, dequeueTicks, venue, venueVel, stamp);
                    _latest[binding.playerId] = snap;
                    _lastPoseStamp[binding.playerId] = stamp;
                    _lastPoseVenue[binding.playerId] = venue;
                }

                _accepted++;
            }

            _rawMarkers?.Tick();

            if (!_usePushAll)
                return;

            _pushAcc += deltaTime;
            if (_pushAcc < _pushAllInterval)
                return;
            _pushAcc = 0f;
            if (_latest.Count == 0)
                return;

            _batch.Clear();
            foreach (var kv in _latest)
                _batch.Add(kv.Value);
            _sync.PushAll(_batch);
        }

        void PushRoute(
            UwbTagRegistry.Binding binding,
            UwbPosEvent evt,
            QueuedRaw queued,
            long dequeueTicks,
            Vector3 venue,
            Vector3 venueVel,
            double stamp)
        {
            int id = binding.playerId;
            double prevStamp = stamp - 0.05d;
            if (_lastPoseStamp.TryGetValue(id, out double lastStamp) && lastStamp < stamp - 0.001d)
                prevStamp = lastStamp;

            _routePoints.Clear();
            if (_lastPoseVenue.TryGetValue(id, out Vector3 prevVenue))
                _routePoints.Add(prevVenue);
            else
                _routePoints.Add(venue);

            for (int i = 0; i < _correctWaypoints.Count; i++)
                _routePoints.Add(_correctWaypoints[i]);
            _routePoints.Add(venue);

            _routeCum.Clear();
            _routeCum.Add(0f);
            float total = 0f;
            for (int i = 1; i < _routePoints.Count; i++)
            {
                Vector3 a = _routePoints[i - 1];
                Vector3 b = _routePoints[i];
                float dx = b.x - a.x;
                float dz = b.z - a.z;
                total += Mathf.Sqrt(dx * dx + dz * dz);
                _routeCum.Add(total);
            }

            // 按弧长把折线铺进 (prevStamp, stamp]：本段内匀速；终点锁 stamp，不把时间轴往后推
            double span = Math.Max(0.02d, stamp - prevStamp);
            for (int i = 1; i < _routePoints.Count; i++)
            {
                double t = stamp;
                if (total > 1e-4f && i < _routePoints.Count - 1)
                    t = prevStamp + span * (_routeCum[i] / total);

                var snap = MakeSnap(
                    binding, evt, queued, dequeueTicks, _routePoints[i], venueVel, t);
                _latest[id] = snap;
                _sync.Push(snap);
            }

            _lastPoseStamp[id] = stamp;
            _lastPoseVenue[id] = venue;
        }

        VenuePlayerSnapshot MakeSnap(
            UwbTagRegistry.Binding binding,
            UwbPosEvent evt,
            QueuedRaw queued,
            long dequeueTicks,
            Vector3 venue,
            Vector3 venueVel,
            double stamp)
        {
            return new VenuePlayerSnapshot
            {
                id = binding.playerId,
                team = binding.team,
                name = binding.displayName,
                x = venue.x,
                y = venue.y,
                z = venue.z,
                hp = _registry.defaultMaxHp,
                maxHp = _registry.defaultMaxHp,
                firing = false,
                time = stamp,
                latencyNetTicks = queued.netTicks,
                latencyDequeueTicks = dequeueTicks,
                deviceTimeMs = evt.deviceTimeMs,
                uid = evt.uid,
                pendingAtDequeue = _rawQueue.Count,
                velX = venueVel.x,
                velY = venueVel.y,
                velZ = venueVel.z
            };
        }
    }
}
