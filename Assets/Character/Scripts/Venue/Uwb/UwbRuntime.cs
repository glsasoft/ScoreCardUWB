using System.IO;
using LetsPiu;
using UnityEngine;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// UWB 定位入口。启动默认 LiveWs（IPS Tool WebSocket）；连不上不回落 Mock。
    /// Mock 仅会话内手动「应用」，不作为开机默认写盘。仿真回放不落盘。
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(50)]
    public class UwbRuntime : MonoBehaviour
    {
        [Header("总开关")]
        [SerializeField] bool enableUwb = true;

        [Header("数据源（开机强制 LiveWs；Mock 仅会话内手动应用）")]
        [SerializeField] UwbSourceMode sourceMode = UwbSourceMode.LiveWs;

        [Header("WebSocket（LiveWs / IPS Tool）")]
        [SerializeField] string wsUrl = "ws://localhost:8080/api/v1/ws";

        [Header("MQTT（LiveMqtt）")]
        [SerializeField] string mqttBrokerUrl = "mqtt://192.168.0.15:1883";
        [SerializeField] string mqttTopic = "ips/pos";
        [SerializeField] string mqttClientId = "";

        [Header("UDP（LiveUdp）")]
        [SerializeField] int udpListenPort = 9000;
        [SerializeField] string udpLocalAddress = "";

        [Header("Mock")]
        [SerializeField] int mockTagCount = 20;
        [SerializeField] bool mockRosterCycle;
        [SerializeField] float mockAreaX = 18f;
        [SerializeField] float mockAreaY = 10f;
        [SerializeField] float mockMoveSpeed = 1.2f;
        [SerializeField] float mockIntervalSec = 0.1f;
        [SerializeField] bool mockSimulateGlitch = true;

        static readonly int[] MockRosterCycleSizes = { 10, 20, 40 };
        int _mockRosterCycleIndex;
        /// <summary>固定人数偏好（循环模式换档时不改，便于切回固定）。</summary>
        int _mockFixedTagCount = 20;

        [Header("仿真回放（设置面板「仿真」页使用）")]
        [SerializeField] string replayFilePath = "";
        [SerializeField] bool replayLoop = true;
        [SerializeField] float replaySpeed = 1f;
        [SerializeField] float replayRangeStart = -1f;
        [SerializeField] float replayRangeEnd = -1f;

        [Header("录制目录")]
        [SerializeField] string recordDirectory = "";
        [SerializeField] int recordMaxQueue = 20000;

        [Header("场馆映射")]
        [SerializeField] UwbCoordinateMapper mapper = new UwbCoordinateMapper();
        [SerializeField] UwbTagRegistry tagRegistry = new UwbTagRegistry();

        public static UwbRuntime Current { get; private set; }

        public UwbTagRegistry TagRegistry => tagRegistry;

        [Header("推送到 VenuePlayerSync")]
        [SerializeField] VenuePlayerSync sync;
        [SerializeField] bool usePushAll = false;
        [SerializeField] float pushAllInterval = 0.1f;

        [Header("每次运行会话日志（新建文件，不删旧）")]
        [SerializeField] bool enableSessionTrace = true;
        [Tooltip("留空则用 RecordDirectory/sessions")]
        [SerializeField] string sessionTraceDirectory = "";

        bool _recordJsonl = UwbConfigData.DefaultRecordJsonl;

        [Header("渲染前纠偏（统一表现延迟，默认 2s）")]
        [SerializeField] bool enableCorrection = true;
        [Tooltip("纠偏网格格子（米）。格子越大墙被画得越厚，0.25 会把门洞和窄道堵死")]
        [SerializeField] float correctionGridCell = 0.1f;
        [Tooltip("所有玩家统一的总表现延迟（秒）= 纠偏提前看 + 播放缓冲。以本地 uwb_config.json 为准")]
        [SerializeField] float livePresentationDelaySec = 2.5f;
        [Tooltip("纠偏提前看（秒）：纠偏处理每个点时能看到之后这么久的 raw，绕障碍时一次规划到前方出口")]
        [SerializeField] float correctionLookaheadSec = 2f;
        [SerializeField] bool correctionDebugDraw = true;
        [Tooltip("地面显示纠偏用可走网格：红=不可走，绿=最大连通区，其他颜色=孤立连通区（设置面板「系统设置」页可开关）")]
        [SerializeField] bool drawCorrectionGrid = false;
        [Tooltip("纠偏网格里无碰撞障碍箱（s_slg_obstruct*）四周外扩（米）。过大会把箱子间过道堵死")]
        [SerializeField] float correctionObstructPadM = 0.05f;
        [Tooltip("场景中显示纠偏前的真实定位点（黄色柱），实时跟随未穿墙调整的位置（设置面板「系统设置」页可开关）")]
        [SerializeField] bool showRawPositionMarker = true;

        [Header("与旧 MockFeed 共存")]
        [SerializeField] bool disableLegacyMockFeed = true;

        [Header("设置面板")]
        [SerializeField] bool ensureSettingsPanel = true;

        IUwbTransport _transport;
        UwbMqttTransport _mqtt;
        UwbWsTransport _ws;
        UwbVenueBridge _bridge;
        UwbRecorder _recorder;
        UwbSessionTrace _sessionTrace;
        public const float CorrectionAgentRadiusM = 0f;
        public const float MinPresentationDelaySec = 0.5f;
        public const float MaxPresentationDelaySec = 6f;
        UwbPositionCorrector _corrector;
        UwbVenueWalkGrid _physGrid;
        GameObject _gridViewGo;
        float _baseInterpolationDelay;
        float _maxFrameDt;
        float _logTimer;
        bool _alertShown;
        float _staleAgeHoldSec;
        float _staleReconnectCooldown;
        float _staleBackoffSec = 20f;
        int _staleWatchAccepted;

        public UwbSourceMode ActiveMode => sourceMode;
        public int AcceptedCount => _bridge != null ? _bridge.Accepted : 0;
        public int TrackedTags => _bridge != null ? _bridge.TrackedTags : 0;
        public string RecordPath => _recorder != null ? _recorder.FilePath : null;
        public string SessionTracePath => _sessionTrace != null ? _sessionTrace.FilePath : null;
        public string RecordDirectory =>
            string.IsNullOrEmpty(recordDirectory) ? UwbRecordStore.DefaultDirectory : recordDirectory;
        public string SessionTraceDirectory =>
            string.IsNullOrEmpty(sessionTraceDirectory)
                ? Path.Combine(RecordDirectory, "sessions")
                : sessionTraceDirectory;
        public float PresentationDelaySec =>
            Mathf.Clamp(livePresentationDelaySec, MinPresentationDelaySec, MaxPresentationDelaySec);
        public float CorrectionLookaheadSec =>
            Mathf.Clamp(correctionLookaheadSec, 0f, PresentationDelaySec - MinPresentationDelaySec);

        /// <summary>热更新总延迟与纠偏提前看，不重连、不清场。</summary>
        public void SetPresentationDelay(float totalSec, float lookaheadSec)
        {
            livePresentationDelaySec = totalSec;
            correctionLookaheadSec = lookaheadSec;
            if (_corrector != null)
            {
                _corrector.LookaheadSec = CorrectionLookaheadSec;
                _corrector.PresentationDelaySec = PresentationDelaySec;
            }
            if (sync != null)
            {
                sync.interpolationDelay = PresentationDelaySec;
                _baseInterpolationDelay = PresentationDelaySec;
            }
            Debug.Log($"[UwbRuntime] delay total={PresentationDelaySec:0.##}s lookahead={CorrectionLookaheadSec:0.##}s");
        }

        public bool IsMqttConnected => _mqtt != null && _mqtt.IsRunning;
        public bool IsWsConnected => _ws != null && _ws.IsRunning;

        void Awake()
        {
            Current = this;
            if (sync == null)
                sync = GetComponent<VenuePlayerSync>();
            if (string.IsNullOrEmpty(recordDirectory))
                recordDirectory = UwbRecordStore.DefaultDirectory;

            // 本地 uwb_config.json 优先；没有则用代码预制默认（含现场偏移）
            // 只加载连接/偏移等参数；运行模式不跟盘
            UwbConfigData disk = UwbConfigFile.LoadOrDefault();
            ApplyConfig(disk, restart: false, applySourceMode: false);
            // 调试开关只在启动时从盘读取；面板「应用」不带这两项，不走 ApplyConfig 覆盖
            drawCorrectionGrid = disk.drawCorrectionGrid;
            showRawPositionMarker = disk.showRawPositionMarker;
            _recordJsonl = disk.recordJsonl;

            // 启动固定连 IPS Tool WebSocket；Mock 仅设置里手动「应用」
            sourceMode = UwbSourceMode.LiveWs;

            if (ensureSettingsPanel)
                UwbSettingsPanel.EnsureExists();
        }

        void OnEnable()
        {
            if (!enableUwb)
                return;
            if (disableLegacyMockFeed)
            {
                var legacy = GetComponent<VenuePlayerMockFeed>();
                if (legacy != null)
                    legacy.playing = false;
            }

            StartPipeline();
        }

        void OnDestroy()
        {
            if (Current == this)
                Current = null;
        }

        void OnDisable()
        {
            StopPipeline();
        }

        void Update()
        {
            if (!enableUwb)
                return;
            float dt = Time.deltaTime;
            _transport?.Tick(dt);
            _bridge?.Tick(dt);
            UwbLatencyProbe.Tick(dt);
            TickStaleStreamWatchdog(dt);

            // 实时优先：不再把纠偏 LagSeconds 叠进回放延迟（那会把人钉住几秒）
            if (dt > _maxFrameDt)
                _maxFrameDt = dt;

            _logTimer += dt;
            if (_logTimer < 5f || _bridge == null)
                return;
            _logTimer = 0f;
            Debug.Log(
                $"[UwbFrame] maxFrameDt={_maxFrameDt * 1000f:0}ms res={Screen.width}x{Screen.height} " +
                $"delay={(sync != null ? sync.interpolationDelay : 0f):0.###}s " +
                $"fps={(1f / Mathf.Max(0.0001f, Time.smoothDeltaTime)):0} " +
                $"backSteps={(sync != null ? sync.BackSteps : 0)} maxBack={(sync != null ? sync.MaxBackStepSec : 0f):0.###}s");
            _maxFrameDt = 0f;
            if (sync != null)
            {
                float avgGap = sync.ArrivalCount > 0 ? sync.SumArrivalGapSec / sync.ArrivalCount : 0f;
                Debug.Log(
                    $"[UwbSmooth] players={sync.PlayerCount} frames={sync.PresentFrames} " +
                    $"stall={sync.StallFrames} spike={sync.SpikeFrames} maxStep={sync.MaxStepM:0.###}m " +
                    $"clamped={sync.ClampedFrames} arrivalAvg={avgGap * 1000f:0}ms arrivalMax={sync.MaxArrivalGapSec * 1000f:0}ms " +
                    $"dataJump>1m={sync.DataJumps} maxDataJump={sync.MaxDataJumpM:0.##}m");
                sync.ResetBackStats();
            }
            Debug.Log(
                $"[UwbRuntime] mode={sourceMode} accepted={_bridge.Accepted} fail={_bridge.ParseFail} " +
                $"tags={_bridge.TrackedTags} pending={_bridge.PendingRaw} " +
                $"staleDrop={_bridge.StaleDropped} ageDrop={_bridge.AgeDropped} " +
                $"deviceAgeAvg={_bridge.AvgDeviceAgeSec:0.###}s max={_bridge.MaxDeviceAgeSec:0.###}s " +
                $"utcNowMs={System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()} " +
                $"lastVenue=({_bridge.LastVenue.x:0.##},{_bridge.LastVenue.z:0.##}) " +
                $"ws={(IsWsConnected ? "up" : "down")} mqtt={(IsMqttConnected ? "up" : "down")} " +
                $"correction={(_corrector != null ? "on" : "off")}");
            _bridge.ResetAgeStats();
            if (_corrector != null && _corrector.Outputs > 0)
            {
                Debug.Log(
                    $"[UwbCorrect] out={_corrector.Outputs} moved>0.3m={_corrector.Moved} " +
                    $"avgShift={(_corrector.SumDisplacement / _corrector.Outputs):0.###}m " +
                    $"maxShift={_corrector.MaxDisplacement:0.##}m reacq={_corrector.Reacquires} " +
                    $"detour={_corrector.PathDetours} compJump={_corrector.CompJumps} catchCap={_corrector.CatchUpCapped} " +
                    $"lookahead={_corrector.LookaheadSec:0.##}s");
                _corrector.ResetStats();
            }
        }

        public UwbConfigData ExportConfig()
        {
            Vector3 offset = mapper != null ? mapper.offsetMeters : Vector3.zero;
            Vector3 scale = mapper != null ? mapper.scale : Vector3.one;
            return new UwbConfigData
            {
                enableUwb = enableUwb,
                // 导出会话态仅供面板显示；写盘时再剥离 Mock 与仿真回放
                sourceMode = sourceMode.ToString(),
                wsUrl = wsUrl,
                mqttBrokerUrl = mqttBrokerUrl,
                mqttTopic = mqttTopic,
                mqttClientId = mqttClientId,
                udpListenPort = udpListenPort,
                udpLocalAddress = udpLocalAddress,
                mockTagCount = _mockFixedTagCount > 0 ? _mockFixedTagCount : mockTagCount,
                mockRosterCycle = mockRosterCycle,
                mockAreaX = mockAreaX,
                mockAreaY = mockAreaY,
                mockMoveSpeed = mockMoveSpeed,
                mockIntervalSec = mockIntervalSec,
                replayFilePath = replayFilePath,
                replayLoop = replayLoop,
                replaySpeed = replaySpeed,
                replayRangeStart = replayRangeStart,
                replayRangeEnd = replayRangeEnd,
                offsetX = offset.x,
                offsetY = offset.y,
                offsetZ = offset.z,
                yawDegrees = mapper != null ? mapper.yawDegrees : -90f,
                scaleX = scale.x,
                scaleY = scale.y,
                scaleZ = scale.z,
                flattenHeight = mapper == null || mapper.flattenHeight,
                presentationDelaySec = PresentationDelaySec,
                correctionLookaheadSec = CorrectionLookaheadSec,
                drawCorrectionGrid = drawCorrectionGrid,
                showRawPositionMarker = showRawPositionMarker,
                recordJsonl = _recordJsonl
            };
        }

        /// <summary>
        /// 写盘用配置：Mock 与仿真回放不落盘为开机模式，固定写成 LiveWs。
        /// </summary>
        public UwbConfigData ExportConfigForDisk()
        {
            UwbConfigData data = ExportConfig();
            if (sourceMode == UwbSourceMode.Mock || sourceMode == UwbSourceMode.Replay)
                data.sourceMode = UwbSourceMode.LiveWs.ToString();
            else
                data.sourceMode = sourceMode.ToString();
            return data;
        }

        public void ApplyConfig(UwbConfigData data, bool restart)
        {
            ApplyConfig(data, restart, applySourceMode: true);
        }

        public void ApplyConfig(UwbConfigData data, bool restart, bool applySourceMode)
        {
            if (data == null)
                return;

            enableUwb = data.enableUwb;
            if (applySourceMode)
                sourceMode = UwbConfigFile.ParseMode(data.sourceMode, sourceMode);

            if (!string.IsNullOrWhiteSpace(data.wsUrl))
                wsUrl = data.wsUrl;
            mqttBrokerUrl = data.mqttBrokerUrl ?? mqttBrokerUrl;
            mqttTopic = data.mqttTopic ?? mqttTopic;
            mqttClientId = data.mqttClientId ?? "";
            udpListenPort = data.udpListenPort;
            udpLocalAddress = data.udpLocalAddress ?? "";
            _mockFixedTagCount = Mathf.Max(1, data.mockTagCount);
            mockRosterCycle = data.mockRosterCycle;
            if (mockRosterCycle)
            {
                _mockRosterCycleIndex = 0;
                mockTagCount = MockRosterCycleSizes[0];
            }
            else
            {
                mockTagCount = _mockFixedTagCount;
            }

            mockAreaX = data.mockAreaX;
            mockAreaY = data.mockAreaY;
            mockMoveSpeed = data.mockMoveSpeed > 0f ? data.mockMoveSpeed : mockMoveSpeed;
            mockIntervalSec = data.mockIntervalSec > 0f ? data.mockIntervalSec : mockIntervalSec;
            replayFilePath = data.replayFilePath ?? "";
            replayLoop = data.replayLoop;
            replaySpeed = data.replaySpeed > 0f ? data.replaySpeed : 1f;
            replayRangeStart = data.replayRangeStart;
            replayRangeEnd = data.replayRangeEnd;
            if (data.presentationDelaySec > 0f)
                SetPresentationDelay(data.presentationDelaySec, Mathf.Max(0f, data.correctionLookaheadSec));

            ApplyMapperFields(data, translatePlayers: !restart);

            if (restart && isActiveAndEnabled)
                RestartPipeline();
        }

        /// <summary>
        /// 仅改对齐参数：热更新 mapper，并平移已有玩家/纠偏缓冲，不重连、不清场。
        /// </summary>
        public void ApplyAlignmentLive(float offsetX, float offsetY, float offsetZ, float yawDegrees)
        {
            if (mapper == null)
                mapper = new UwbCoordinateMapper();

            var data = new UwbConfigData
            {
                offsetX = offsetX,
                offsetY = offsetY,
                offsetZ = offsetZ,
                yawDegrees = yawDegrees,
                scaleX = mapper.scale.x,
                scaleY = mapper.scale.y,
                scaleZ = mapper.scale.z,
                flattenHeight = mapper.flattenHeight
            };
            ApplyMapperFields(data, translatePlayers: true);
        }

        /// <summary>
        /// 连接/模式是否变化；仅对齐参数变化时返回 false，避免清场导致玩家消失。
        /// </summary>
        public bool NeedsPipelineRestart(UwbConfigData data, bool applySourceMode)
        {
            if (data == null)
                return false;
            if (data.enableUwb != enableUwb)
                return true;
            if (applySourceMode)
            {
                UwbSourceMode next = UwbConfigFile.ParseMode(data.sourceMode, sourceMode);
                if (next != sourceMode)
                    return true;
            }

            if (!string.IsNullOrWhiteSpace(data.wsUrl) &&
                !string.Equals((data.wsUrl ?? "").Trim(), (wsUrl ?? "").Trim(), System.StringComparison.Ordinal))
                return true;
            if (!string.Equals((data.mqttBrokerUrl ?? "").Trim(), (mqttBrokerUrl ?? "").Trim(), System.StringComparison.Ordinal))
                return true;
            if (!string.Equals((data.mqttTopic ?? "").Trim(), (mqttTopic ?? "").Trim(), System.StringComparison.Ordinal))
                return true;
            if (!string.Equals((data.mqttClientId ?? "").Trim(), (mqttClientId ?? "").Trim(), System.StringComparison.Ordinal))
                return true;
            if (data.udpListenPort != udpListenPort)
                return true;
            if (!string.Equals((data.udpLocalAddress ?? "").Trim(), (udpLocalAddress ?? "").Trim(), System.StringComparison.Ordinal))
                return true;

            int wantMock = Mathf.Max(1, data.mockTagCount);
            if (data.mockRosterCycle != mockRosterCycle)
                return true;
            if (!data.mockRosterCycle && wantMock != (_mockFixedTagCount > 0 ? _mockFixedTagCount : mockTagCount))
                return true;
            if (!Mathf.Approximately(data.mockAreaX, mockAreaX) || !Mathf.Approximately(data.mockAreaY, mockAreaY))
                return true;
            if (data.mockMoveSpeed > 0f && !Mathf.Approximately(data.mockMoveSpeed, mockMoveSpeed))
                return true;
            if (data.mockIntervalSec > 0f && !Mathf.Approximately(data.mockIntervalSec, mockIntervalSec))
                return true;

            if (!string.Equals((data.replayFilePath ?? "").Trim(), (replayFilePath ?? "").Trim(), System.StringComparison.Ordinal))
                return true;
            if (data.replayLoop != replayLoop)
                return true;
            if (data.replaySpeed > 0f && !Mathf.Approximately(data.replaySpeed, replaySpeed))
                return true;
            if (!Mathf.Approximately(data.replayRangeStart, replayRangeStart) ||
                !Mathf.Approximately(data.replayRangeEnd, replayRangeEnd))
                return true;

            return false;
        }

        void ApplyMapperFields(UwbConfigData data, bool translatePlayers)
        {
            if (mapper == null)
                mapper = new UwbCoordinateMapper();

            Vector3 oldOffset = mapper.offsetMeters;
            float oldYaw = mapper.yawDegrees;
            Vector3 newOffset = new Vector3(data.offsetX, data.offsetY, data.offsetZ);

            mapper.offsetMeters = newOffset;
            mapper.yawDegrees = data.yawDegrees;
            mapper.scale = new Vector3(
                data.scaleX == 0f ? 1f : data.scaleX,
                data.scaleY == 0f ? 1f : data.scaleY,
                data.scaleZ == 0f ? 1f : data.scaleZ);
            mapper.flattenHeight = data.flattenHeight;

            if (!translatePlayers)
                return;

            // yaw 变了无法用平移补偿；只热改 offset 时平移场上物体
            if (!Mathf.Approximately(oldYaw, data.yawDegrees))
                return;

            Vector3 venueDelta = newOffset - oldOffset;
            if (venueDelta.sqrMagnitude < 1e-12f)
                return;

            VenueSpace space = sync != null && sync.space != null
                ? sync.space
                : GetComponent<VenueSpace>();
            _bridge?.TranslateVenue(venueDelta, space);
            if (sync != null && space != null)
            {
                Vector3 worldDelta = space.ToWorld(venueDelta) - space.ToWorld(Vector3.zero);
                sync.TranslateAllWorld(worldDelta);
            }
        }

        [ContextMenu("Restart Pipeline")]
        /// <summary>
        /// 网页同 WS 上 deviceAge≈0；若 Unity 连续多秒看到包时间戳落后数秒，重连清掉可能的陈旧流。
        /// </summary>
        void TickStaleStreamWatchdog(float dt)
        {
            if (_staleReconnectCooldown > 0f)
                _staleReconnectCooldown -= dt;

            if (_bridge == null || sourceMode != UwbSourceMode.LiveWs || !IsWsConnected || _ws == null)
            {
                _staleAgeHoldSec = 0f;
                return;
            }

            // 墙钟 deviceAge 常因 IPS/本机时钟差偏大，不能当断线依据。
            // 只在「连着但长时间收不到任何 Pos」时软重连。
            int posCount = _ws.PosReceivedCount;
            if (posCount != _staleWatchAccepted)
            {
                _staleWatchAccepted = posCount;
                _staleAgeHoldSec = 0f;
                _staleBackoffSec = 20f;
                return;
            }

            _staleAgeHoldSec += dt;
            if (_staleAgeHoldSec < 8f || _staleReconnectCooldown > 0f)
                return;

            _staleAgeHoldSec = 0f;
            // 场上一直没有标签数据时（夜间、标签未开机）重连也没有意义，间隔逐次翻倍，最长 10 分钟，收到 Pos 后恢复 20 秒
            _staleReconnectCooldown = _staleBackoffSec;
            _staleBackoffSec = Mathf.Min(_staleBackoffSec * 2f, 600f);
            Debug.LogWarning("[UwbRuntime] 已连接但 8s 无 Pos，软重连 WebSocket（不清场）");
            ReconnectLiveTransportSoft();
        }

        /// <summary>
        /// 只重连传输层，保留场上玩家与标签绑定，避免「延迟变好后人都没了」。
        /// </summary>
        void ReconnectLiveTransportSoft()
        {
            if (sourceMode != UwbSourceMode.LiveWs &&
                sourceMode != UwbSourceMode.LiveMqtt &&
                sourceMode != UwbSourceMode.LiveUdp)
                return;

            if (_transport != null)
            {
                _transport.RawMessageReceived -= OnRawFromTransport;
                if (_mqtt != null)
                {
                    _mqtt.Connected -= OnMqttConnected;
                    _mqtt.ConnectFailed -= OnMqttConnectFailed;
                }

                if (_ws != null)
                {
                    _ws.Connected -= OnWsConnected;
                    _ws.ConnectFailed -= OnWsConnectFailed;
                }

                _transport.Dispose();
                _transport = null;
                _mqtt = null;
                _ws = null;
            }

            _bridge?.ResetFreshnessState();
            _staleAgeHoldSec = 0f;
            _staleWatchAccepted = -1;
            _alertShown = false;
            _transport = CreateTransport();
            if (_transport == null)
            {
                Debug.LogWarning("[UwbRuntime] 软重连失败：无法创建传输");
                return;
            }

            _mqtt = _transport as UwbMqttTransport;
            if (_mqtt != null)
            {
                _mqtt.Connected += OnMqttConnected;
                _mqtt.ConnectFailed += OnMqttConnectFailed;
            }

            _ws = _transport as UwbWsTransport;
            if (_ws != null)
            {
                _ws.Connected += OnWsConnected;
                _ws.ConnectFailed += OnWsConnectFailed;
            }

            _transport.RawMessageReceived += OnRawFromTransport;
            _transport.Start();
            Debug.Log("[UwbRuntime] soft reconnect transport started");
        }

        public void RestartPipeline()
        {
            StopPipeline();
            // 切换模式/Mock 人数前清场，避免旧玩家残留
            if (sync != null)
                sync.ClearAllPlayers();
            if (tagRegistry != null)
            {
                tagRegistry.bindings.Clear();
                tagRegistry.Rebuild();
            }

            if (enableUwb && isActiveAndEnabled)
                StartPipeline();
        }

        /// <summary>
        /// 仿真：清空场上位置后，用录制 jsonl 的 UWB raw 跑一遍完整纠偏回放（不循环）。
        /// 不启用比分牌/射击 Mock，不写盘为开机模式。
        /// </summary>
        public bool StartSimulationOnce(string jsonlPath, float speed, out string error)
        {
            error = null;
            if (!isActiveAndEnabled)
            {
                error = "UwbRuntime 未激活（请先进入场馆画面）";
                return false;
            }

            if (sync == null)
            {
                error = "缺少 VenuePlayerSync";
                return false;
            }

            if (string.IsNullOrWhiteSpace(jsonlPath) || !File.Exists(jsonlPath))
            {
                error = "请选择有效的录制文件";
                return false;
            }

            if (!UwbReplayTransport.TryCountRawFrames(jsonlPath, out int frames) || frames <= 0)
            {
                error = "文件中没有可回放的 UWB raw 数据";
                return false;
            }

            // 先清场再开跑，避免上一局残留位置
            sync.ClearAllPlayers();
            if (tagRegistry != null)
            {
                tagRegistry.bindings.Clear();
                tagRegistry.Rebuild();
            }

            enableUwb = true;
            enableCorrection = true;
            sourceMode = UwbSourceMode.Replay;
            replayFilePath = jsonlPath;
            replayLoop = false;
            replaySpeed = Mathf.Clamp(speed, 0.1f, 8f);
            replayRangeStart = -1f;
            replayRangeEnd = -1f;

            ScoreCardBattleMockToggle.Apply(false);
            RestartPipeline();
            Debug.Log(
                $"[UwbRuntime] simulation once frames={frames} speed={replaySpeed:0.##} " +
                $"file={jsonlPath} sessionTrace={SessionTracePath ?? "(off)"}");
            return true;
        }

        void StartPipeline()
        {
            _alertShown = false;
            if (sync == null)
            {
                Debug.LogError("[UwbRuntime] VenuePlayerSync missing");
                return;
            }

            // 真机 / 仿真 / Mock 同走逐包铺点与同一套延迟、提前看
            _bridge = new UwbVenueBridge(sync, mapper, tagRegistry, usePushAll, pushAllInterval);
            SetupCorrection();
            SetupRawMarkers();
            SetupSessionTrace();

            if (sync != null && sync.removeAfterSeconds < 15f)
                sync.removeAfterSeconds = 30f;

            if (sourceMode == UwbSourceMode.LiveWs)
            {
                if (!UwbWsTransport.TryParseUrl(wsUrl, out _))
                {
                    ShowServerAlert("请设置服务器", "未配置有效的 WebSocket 地址，请打开设置填写。");
                    Debug.LogWarning("[UwbRuntime] WS 地址无效");
                    return;
                }
            }
            else if (sourceMode == UwbSourceMode.LiveMqtt)
            {
                if (string.IsNullOrWhiteSpace(mqttBrokerUrl) ||
                    !UwbMqttTransport.TryParseBrokerUrl(mqttBrokerUrl, out _, out _, out _, out _))
                {
                    ShowServerAlert("请设置服务器", "未配置有效的 MQTT 地址，请打开设置填写 Broker。");
                    Debug.LogWarning("[UwbRuntime] MQTT 地址无效，不启动 Mock");
                    return;
                }
            }

            bool live = sourceMode == UwbSourceMode.LiveWs ||
                        sourceMode == UwbSourceMode.LiveMqtt ||
                        sourceMode == UwbSourceMode.LiveUdp;
            _transport = CreateTransport();
            if (_transport == null)
            {
                if (sourceMode == UwbSourceMode.LiveWs)
                    ShowServerAlert("请设置服务器", "无法创建 WebSocket 连接，请检查 IPS Tool 地址。");
                else if (sourceMode == UwbSourceMode.LiveMqtt)
                    ShowServerAlert("请设置服务器", "无法创建 MQTT 连接，请检查服务器配置。");
                else if (sourceMode == UwbSourceMode.Replay)
                    Debug.LogWarning("[UwbRuntime] 仿真回放无文件，不回放");
                return;
            }

            if (live && _recordJsonl)
                StartRecorder();

            _mqtt = _transport as UwbMqttTransport;
            if (_mqtt != null)
            {
                _mqtt.Connected += OnMqttConnected;
                _mqtt.ConnectFailed += OnMqttConnectFailed;
            }

            _ws = _transport as UwbWsTransport;
            if (_ws != null)
            {
                _ws.Connected += OnWsConnected;
                _ws.ConnectFailed += OnWsConnectFailed;
            }

            _transport.RawMessageReceived += OnRawFromTransport;
            _transport.Start();
            // 钩子必须先于比分牌 Mock 启动：它一启动就会同步读取本场人数，晚了会拿到默认的 20 人
            if (sourceMode == UwbSourceMode.Mock)
            {
                UwbMockBattleHooks.SetMockPlayerCount = ApplyMockTagCount;
                UwbMockBattleHooks.TakeMatchPlayerCount = TakeMatchPlayerCount;
            }
            else
            {
                UwbMockBattleHooks.SetMockPlayerCount = null;
                UwbMockBattleHooks.TakeMatchPlayerCount = null;
            }

            // 先挡住真实 MQTT，再开比分 Mock，避免开 Mock 的瞬间真服消息改名册
            bool mock = sourceMode == UwbSourceMode.Mock;
            SetIgnoreRealMqtt(mock);
            // 定位 Mock 与当前模式比分牌 Mock 绑定启停（ActiveModeType，默认积分）
            ScoreCardBattleMockToggle.Apply(mock);

            Debug.Log(
                $"[UwbRuntime] started mode={sourceMode} record={(_recorder != null ? _recorder.FilePath : "off")} " +
                $"sessionTrace={(_sessionTrace != null ? _sessionTrace.FilePath : "off")}");
        }

        /// <summary>本场人数：固定=手填；循环=10→20→40 并推进。</summary>
        int TakeMatchPlayerCount()
        {
            if (!mockRosterCycle)
                return Mathf.Max(2, _mockFixedTagCount > 0 ? _mockFixedTagCount : mockTagCount);

            int n = MockRosterCycleSizes[_mockRosterCycleIndex % MockRosterCycleSizes.Length];
            _mockRosterCycleIndex = (_mockRosterCycleIndex + 1) % MockRosterCycleSizes.Length;
            return n;
        }

        /// <summary>
        /// 仅重建定位 Mock 人数；不开关比分牌 Mock（避免循环换档时把积分循环杀掉）。
        /// </summary>
        void ApplyMockTagCount(int count)
        {
            count = Mathf.Clamp(count, 2, 40);
            if ((count & 1) != 0)
                count++;
            bool same = count == mockTagCount && _transport is UwbMockTransport;
            mockTagCount = count;
            if (!mockRosterCycle)
                _mockFixedTagCount = count;
            if (!enableUwb || !isActiveAndEnabled || sourceMode != UwbSourceMode.Mock)
                return;
            // 人数未变时不重建 Transport，但仍要清掉联盟遗留的「仅 teamType0=红」绑定，
            // 否则积分 Mock 的 CollectLiveTeams 会读到红 8 / 蓝 32。
            if (same)
            {
                NormalizeMockTagTeamsEven();
                return;
            }

            RestartMockTransportOnly();
        }

        /// <summary>
        /// 把 TagRegistry 与场上小人按 playerId 奇偶均分红蓝（与自动绑定一致）。
        /// 联盟名册曾把 teamType 1~4 全绑成蓝，切回两队模式且人数不变时必须纠正。
        /// </summary>
        public void NormalizeMockTagTeamsEven()
        {
            if (tagRegistry != null)
            {
                for (int i = 0; i < tagRegistry.bindings.Count; i++)
                {
                    UwbTagRegistry.Binding b = tagRegistry.bindings[i];
                    if (b == null || b.playerId <= 0)
                        continue;
                    b.team = UwbTagRegistry.TeamOfId(b.playerId);
                }
            }

            if (sync == null)
                return;
            var views = new System.Collections.Generic.List<VenuePlayerView>(64);
            sync.CollectViews(views);
            for (int i = 0; i < views.Count; i++)
            {
                VenuePlayerView v = views[i];
                if (v == null)
                    continue;
                v.SetIdentity(v.DisplayName, UwbTagRegistry.TeamOfId(v.Id));
            }
        }

        void RestartMockTransportOnly()
        {
            if (_transport != null)
            {
                _transport.RawMessageReceived -= OnRawFromTransport;
                _transport.Dispose();
                _transport = null;
            }

            _bridge?.DisposeAids();
            if (_bridge != null)
                _bridge.SetSessionTrace(null);
            _bridge = null;
            // 先还原回放延迟，否则 SetupCorrection 会把「基础延迟+纠偏滞后」当成新的基础延迟，每换一次人数就多加一次滞后
            if (_corrector != null && sync != null)
                sync.interpolationDelay = _baseInterpolationDelay;
            _corrector = null;
            _physGrid = null;
            DestroyCorrectionGridView();
            _sessionTrace?.Dispose();
            _sessionTrace = null;
            _recorder?.Dispose();
            _recorder = null;

            if (sync != null)
                sync.ClearAllPlayers();
            if (tagRegistry != null)
            {
                tagRegistry.bindings.Clear();
                tagRegistry.Rebuild();
            }

            _bridge = new UwbVenueBridge(sync, mapper, tagRegistry, usePushAll, pushAllInterval);
            SetupCorrection();
            SetupRawMarkers();
            SetupSessionTrace();
            _transport = CreateTransport();
            if (_transport == null)
                return;

            _transport.RawMessageReceived += OnRawFromTransport;
            _transport.Start();
            Debug.Log($"[UwbRuntime] mock roster resized tags={mockTagCount} (score mock kept)");
        }

        /// <summary>
        /// 实体墙网格：不做人体外扩（0.22m 会把贴墙走的真实点判成不可走），半径取小值，细格。
        /// 纠偏判断「是否穿墙」和 Mock 生成「真的穿墙」的故障都用它，两边拓扑一致。
        /// </summary>
        UwbVenueWalkGrid GetPhysicalGrid(VenueSpace space)
        {
            if (_physGrid == null)
            {
                _physGrid = UwbVenueWalkGrid.BuildForMap(
                    space, mockAreaX, mockAreaY, correctionGridCell, Layer.Obstacles, CorrectionAgentRadiusM,
                    Mathf.Max(0f, correctionObstructPadM));
                if (_recordJsonl && _physGrid != null)
                    ExportGrid(_physGrid);
            }

            return _physGrid;
        }

        // 供离线评测复用同一张网格
        void ExportGrid(UwbVenueWalkGrid grid)
        {
            try
            {
                string dir = Path.Combine(RecordDirectory, "eval");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "grid_runtime.txt");
                File.WriteAllText(path, grid.ToText());
                Debug.Log("[UwbRuntime] grid exported " + path);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[UwbRuntime] grid export failed: " + e.Message);
            }
        }

        /// <summary>设置面板「显示纠偏网格」：打包后也可见，只在本次运行生效。</summary>
        public bool CorrectionGridVisible
        {
            get => drawCorrectionGrid;
            set
            {
                drawCorrectionGrid = value;
                RefreshCorrectionGridView();
            }
        }

        public bool RawMarkerVisible
        {
            get => showRawPositionMarker;
            set
            {
                showRawPositionMarker = value;
                if (value)
                    SetupRawMarkers();
                else
                    _bridge?.SetRawMarkers(null);
            }
        }

        void RefreshCorrectionGridView()
        {
            DestroyCorrectionGridView();
            if (!drawCorrectionGrid || _physGrid == null)
                return;

            VenueSpace space = sync != null && sync.space != null ? sync.space : GetComponent<VenueSpace>();
            Mesh mesh = _physGrid.BuildDebugMesh(space);
            if (mesh == null)
                return;

            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null)
                shader = Shader.Find("UI/Default");
            _gridViewGo = new GameObject("UwbCorrectionGridDebug");
            _gridViewGo.AddComponent<MeshFilter>().sharedMesh = mesh;
            var rend = _gridViewGo.AddComponent<MeshRenderer>();
            rend.sharedMaterial = new Material(shader);
            rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            rend.receiveShadows = false;
        }

        void DestroyCorrectionGridView()
        {
            if (_gridViewGo == null)
                return;
            var filter = _gridViewGo.GetComponent<MeshFilter>();
            var rend = _gridViewGo.GetComponent<MeshRenderer>();
            if (filter != null && filter.sharedMesh != null)
                Destroy(filter.sharedMesh);
            if (rend != null && rend.sharedMaterial != null)
                Destroy(rend.sharedMaterial);
            Destroy(_gridViewGo);
            _gridViewGo = null;
        }

        void SetupCorrection()
        {
            _corrector = null;
            float delay = PresentationDelaySec;
            if (sync != null)
            {
                sync.interpolationDelay = delay;
                _baseInterpolationDelay = delay;
            }

            if (!enableCorrection)
            {
                _bridge?.SetCorrector(null, null);
                Debug.Log($"[UwbRuntime] correction=off delay={delay:0.##}s");
                return;
            }

            VenueSpace space = sync.space != null ? sync.space : GetComponent<VenueSpace>();
            UwbVenueWalkGrid grid = GetPhysicalGrid(space);
            if (grid == null || !grid.Ready)
            {
                _bridge?.SetCorrector(null, null);
                Debug.LogWarning("[UwbRuntime] 纠偏网格不可用，本次不纠偏");
                return;
            }

            _corrector = new UwbPositionCorrector(grid, CorrectionLookaheadSec)
            {
                PresentationDelaySec = delay
            };
            _bridge.SetCorrector(_corrector, correctionDebugDraw ? space : null);
            RefreshCorrectionGridView();
            Debug.Log($"[UwbRuntime] correction=on delay={delay:0.##}s lookahead={CorrectionLookaheadSec:0.##}s cell={grid.CellSize}");
        }

        void SetupRawMarkers()
        {
            if (_bridge == null || !showRawPositionMarker)
                return;
            VenueSpace space = sync != null && sync.space != null
                ? sync.space
                : GetComponent<VenueSpace>();
            if (space == null)
            {
                Debug.LogWarning("[UwbRuntime] 无 VenueSpace，无法显示原始位置标记");
                return;
            }

            _bridge.SetRawMarkers(new UwbRawPositionMarkers(space));
        }

        void StartRecorder()
        {
            Directory.CreateDirectory(RecordDirectory);
            _recorder = new UwbRecorder(RecordDirectory, recordMaxQueue);
            _bridge.SetRecorder(_recorder);
        }

        /// <summary>jsonl 记录开关（真机按日 raw + 会话日志，含仿真），运行中切换立即生效。</summary>
        public bool RecordJsonl
        {
            get => _recordJsonl;
            set
            {
                if (_recordJsonl == value)
                    return;
                _recordJsonl = value;
                if (_bridge == null)
                    return;

                SetupSessionTrace();
                _bridge.SetRecorder(null);
                _recorder?.Dispose();
                _recorder = null;
                bool live = sourceMode == UwbSourceMode.LiveWs ||
                            sourceMode == UwbSourceMode.LiveMqtt ||
                            sourceMode == UwbSourceMode.LiveUdp;
                if (value && live && _transport != null)
                    StartRecorder();
            }
        }

        void SetupSessionTrace()
        {
            _bridge?.SetSessionTrace(null);
            _sessionTrace?.Dispose();
            _sessionTrace = null;
            if (!enableSessionTrace || _bridge == null)
                return;
            if (!_recordJsonl)
                return;

            _sessionTrace = new UwbSessionTrace(
                SessionTraceDirectory,
                sourceMode.ToString(),
                _corrector != null);
            _bridge.SetSessionTrace(_sessionTrace);
        }

        void StopPipeline()
        {
            if (_corrector != null && sync != null)
                sync.interpolationDelay = _baseInterpolationDelay;
            _corrector = null;
            _physGrid = null;
            DestroyCorrectionGridView();
            _bridge?.DisposeAids();

            if (_mqtt != null)
            {
                _mqtt.Connected -= OnMqttConnected;
                _mqtt.ConnectFailed -= OnMqttConnectFailed;
                _mqtt = null;
            }

            if (_ws != null)
            {
                _ws.Connected -= OnWsConnected;
                _ws.ConnectFailed -= OnWsConnectFailed;
                _ws = null;
            }

            if (_transport != null)
            {
                _transport.RawMessageReceived -= OnRawFromTransport;
                _transport.Dispose();
                _transport = null;
            }

            if (_bridge != null)
                _bridge.SetSessionTrace(null);
            _sessionTrace?.Dispose();
            _sessionTrace = null;
            _recorder?.Dispose();
            _recorder = null;
            _bridge = null;
            UwbMockBattleHooks.SetMockPlayerCount = null;
            UwbMockBattleHooks.TakeMatchPlayerCount = null;
            ScoreCardBattleMockToggle.Apply(false);
            SetIgnoreRealMqtt(false);
        }

        static void SetIgnoreRealMqtt(bool ignore)
        {
            if (MqttConnector.IgnoreRealMessages == ignore)
                return;
            MqttConnector.IgnoreRealMessages = ignore;
            Debug.Log(ignore
                ? "[UwbRuntime] Mock 中，忽略真实 MQTT"
                : "[UwbRuntime] 已退出 Mock，恢复接收真实 MQTT");
        }

        void OnRawFromTransport(string raw)
        {
            _bridge?.OnRawMessage(raw);
        }

        void OnMqttConnected()
        {
            Debug.Log("[UwbRuntime] MQTT connected");
            UnityMainThread.Post(CloseServerAlert);
        }

        const string ServerAlertTitle = "服务器连接失败";

        void CloseServerAlert()
        {
            _alertShown = false;
            if (UwbSettingsPanel.Current != null)
                UwbSettingsPanel.Current.CloseAlertIfTitle(ServerAlertTitle);
        }

        void OnMqttConnectFailed(string error)
        {
            // 主线程弹窗（MQTTnet 回调可能在后台线程）
            string msg = string.IsNullOrEmpty(error) ? "无法连接 MQTT 服务器" : error;
            UnityMainThread.Post(() =>
                ShowServerAlert("服务器连接失败", "请设置服务器 / 服务器连接失败\n" + msg));
        }

        void OnWsConnected()
        {
            Debug.Log("[UwbRuntime] WS connected");
            UnityMainThread.Post(CloseServerAlert);
        }

        void OnWsConnectFailed(string error)
        {
            string msg = string.IsNullOrEmpty(error) ? "无法连接 IPS WebSocket" : error;
            UnityMainThread.Post(() =>
                ShowServerAlert("服务器连接失败", "请设置服务器 / 服务器连接失败\n" + msg));
        }

        void ShowServerAlert(string title, string body)
        {
            if (_alertShown)
                return;
            _alertShown = true;
            if (UwbSettingsPanel.Current != null)
                UwbSettingsPanel.Current.ShowAlert(title, body);
            else
                Debug.LogWarning("[UwbRuntime] " + title + " " + body);
        }

        IUwbTransport CreateTransport()
        {
            switch (sourceMode)
            {
                case UwbSourceMode.LiveWs:
                {
                    if (!UwbWsTransport.TryParseUrl(wsUrl, out _))
                        return null;
                    return new UwbWsTransport(wsUrl);
                }
                case UwbSourceMode.LiveMqtt:
                {
                    if (!UwbMqttTransport.TryParseBrokerUrl(mqttBrokerUrl, out string host, out int port,
                            out string user, out string pass))
                        return null;
                    return new UwbMqttTransport(host, port, user, pass, mqttTopic, mqttClientId);
                }
                case UwbSourceMode.LiveUdp:
                    return new UwbUdpTransport(udpListenPort, udpLocalAddress);
                case UwbSourceMode.Mock:
                {
                    VenueSpace space = sync != null ? sync.space : null;
                    if (space == null)
                        space = GetComponent<VenueSpace>();
                    // 按整张地图包围盒建可走网格，避免中心对称裁切漏区
                    UwbVenueWalkGrid grid = UwbVenueWalkGrid.BuildForMap(space, mockAreaX, mockAreaY);
                    return new UwbMockTransport(
                        mockTagCount, mockAreaX, mockAreaY, mockMoveSpeed, mockIntervalSec, grid,
                        mockSimulateGlitch, mockSimulateGlitch ? GetPhysicalGrid(space) : null);
                }

                case UwbSourceMode.Replay:
                {
                    string path = replayFilePath;
                    if (string.IsNullOrEmpty(path) || !File.Exists(path))
                        return null;
                    return new UwbReplayTransport(path, replayLoop, replaySpeed, replayRangeStart, replayRangeEnd);
                }
                default:
                    return null;
            }
        }
    }

    /// <summary>把后台线程回调抛回主线程（简易队列）。</summary>
    static class UnityMainThread
    {
        static readonly System.Collections.Concurrent.ConcurrentQueue<System.Action> Queue =
            new System.Collections.Concurrent.ConcurrentQueue<System.Action>();
        static bool _hooked;

        public static void Post(System.Action action)
        {
            if (action == null)
                return;
            EnsureHook();
            Queue.Enqueue(action);
        }

        static void EnsureHook()
        {
            if (_hooked)
                return;
            _hooked = true;
            var go = new GameObject("UwbMainThreadPump");
            Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<Pump>();
        }

        sealed class Pump : MonoBehaviour
        {
            void Update()
            {
                while (Queue.TryDequeue(out System.Action a))
                {
                    try { a(); } catch (System.Exception e) { Debug.LogWarning(e.Message); }
                }
            }
        }
    }
}
