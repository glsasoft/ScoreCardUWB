using System.Collections.Generic;
using System.Globalization;
using System.IO;
using LetsPiu.Common.Network.Model.ScoreCard;
using UnityEngine;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// UWB 设置面板。连点 2 次弹出。
        /// 顶栏 Tab：0~3 数据源（点「应用」），4 仿真（点「开始」跑一次），5 系统设置，6 地图标定。
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(200)]
    public class UwbSettingsPanel : MonoBehaviour
    {
        const string HostName = "UwbSettingsPanel_Host";
        const int TapNeed = 2;
        const float TapWindowSec = 1.2f;
        const float TitleHeight = 38f;
        const float CloseWidth = 40f;
        const float Pad = 10f;
        const float TabHeight = 32f;
        const int ModeCount = 4;
        const int SimTabIndex = 4;
        const int SystemTabIndex = 5;
        const int TargetLightTabIndex = 6;
        const int TagTabIndex = 7;
        const float FooterHeight = 30f;
        const string OpacityPrefKey = "UwbSettings_Opacity";
        const float MinOpacity = 0.25f;
        const string ShowFpsPrefKey = "UwbSettings_ShowFps";
        const float FpsRefreshSec = 0.5f;

        public static UwbSettingsPanel Current { get; private set; }

        [SerializeField] bool dontDestroyOnLoad = true;
        [SerializeField] int fontSize = 20;

        /// <summary>
        /// 确保全局设置面板存在（Login/注册页也需要，否则无法双击退出）。
        /// UwbRuntime 未就绪时仍可改连接配置并退出程序。
        /// </summary>
        public static UwbSettingsPanel EnsureExists()
        {
            if (Current != null)
                return Current;

            var existing = Object.FindObjectOfType<UwbSettingsPanel>();
            if (existing != null)
            {
                Current = existing;
                return existing;
            }

            var host = new GameObject(HostName);
            return host.AddComponent<UwbSettingsPanel>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void BootstrapAfterSceneLoad()
        {
            EnsureExists();
        }

        bool _showFps;
        float _fpsValue;
        float _fpsElapsed;
        int _fpsFrames;
        GUIStyle _fpsStyle;
        GUIStyle _fpsShadowStyle;

        bool _visible;
        int _tapCount;
        float _lastTapTime = -999f;
        Vector2 _scroll;
        string _status = "";
        Rect _windowRect;
        bool _hasWindowPos;
        bool _dragging;
        Vector2 _dragGrab;

        /// <summary>当前顶栏 Tab（0~3 模式编辑，4 仿真，5 系统设置）</summary>
        int _editTab;

        /// <summary>已生效模式索引 0~3</summary>
        int _appliedTab;

        string _wsUrl = "ws://localhost:8080/api/v1/ws";
        string _mqttUrl = "";
        string _mqttTopic = "";
        string _mqttClientId = "";
        string _udpPort = "9000";
        string _udpLocal = "";
        string _mockCount = "20";
        /// <summary>0=固定人数，1=10/20/40 循环。</summary>
        int _mockRosterMode;
        readonly string[] _mockRosterModeLabels = { "固定人数", "循环 10/20/40" };
        readonly string[] _mockBattleModeTypes =
        {
            ScoreCardGameMode.Score,
            ScoreCardGameMode.Annihilation,
            ScoreCardGameMode.SuperCaptain,
            ScoreCardGameMode.Alliance,
            ScoreCardGameMode.Zombie,
            ScoreCardGameMode.BattleRoyale,
            ScoreCardGameMode.Fire,
            ScoreCardGameMode.Defense,
            ScoreCardGameMode.SpeedShooting,
        };
        readonly string[] _mockBattleModeLabels =
        {
            "荣耀积分", "歼灭", "超队长", "联盟",
            "生化", "大逃杀", "火力积分", "攻防积分", "竞速靶场",
        };
        int _mockBattleModeIndex;
        string _mockAreaX = "18";
        string _mockAreaY = "10";
        string _delayTotal = "2.5";
        string _delayLookahead = "2";
        bool _ipsBusy;
        string _offsetX = "0";
        string _offsetY = "0";
        string _offsetZ = "0";
        string _offsetStep = "0.1";
        string _yawDegrees = "-90";
        readonly string[] _modeNames = { "LiveWs", "LiveMqtt", "LiveUdp", "Mock" };
        readonly string[] _modeLabels = { "真机WS", "真机MQTT", "真机UDP", "Mock" };
        readonly string[] _tabLabels = { "真机WS", "真机MQTT", "真机UDP", "Mock", "仿真", "系统设置", "地图标定", "标签绑定" };

        bool IsSystemTab => _editTab == SystemTabIndex;
        bool IsTargetLightTab => _editTab == TargetLightTabIndex;
        bool IsTagTab => _editTab == TagTabIndex;

        VenueTargetLightLayout _tlEdit;
        int _tlSel;
        string _tlX = "";
        string _tlShort = "";
        string _tlZ = "";
        string _tlStep = "0.5";
        // -1 未选，0 蓝方出生点，1 红方出生点
        int _spawnSel = -1;
        string _spawnX = "";
        string _spawnZ = "";
        string _spawnStep = "0.5";
        string _spawnYaw = "0";
        string _spawnYawStep = "5";
        bool IsSimTab => _editTab == SimTabIndex;

        List<UwbRecordFileInfo> _simFiles = new List<UwbRecordFileInfo>();
        int _simFileIndex = -1;
        string _simPath = "";
        string _simSpeed = "1";
        string _simProbe = "";
        Vector2 _simScroll;

        bool _alertVisible;
        string _alertTitle = "";
        string _alertBody = "";

        bool _nightPowerEnabled;
        string _nightHibernateHHmm = WindowsNightPowerSchedule.DefaultHibernate;
        string _nightWakeHHmm = WindowsNightPowerSchedule.DefaultWake;
        string _nightPowerStatus = "";
        bool _confirmClearRegister;
        bool _confirmResetAll;

        GUIStyle _box;
        GUIStyle _titleBar;
        GUIStyle _contentBox;
        GUIStyle _label;
        GUIStyle _footerLabel;
        GUIStyle _field;
        GUIStyle _btn;
        GUIStyle _title;
        GUIStyle _closeBtn;
        GUIStyle _tabIdle;
        GUIStyle _tabEdit;
        GUIStyle _tabApplied;
        GUIStyle _selectedBtn;
        bool _stylesReady;
        float _opacity = -1f;
        readonly List<Texture2D> _ownedTextures = new List<Texture2D>();

        void Awake()
        {
            if (dontDestroyOnLoad)
            {
                if (Current != null && Current != this)
                {
                    Destroy(gameObject);
                    return;
                }

                if (gameObject.name != HostName)
                {
                    var host = new GameObject(HostName);
                    var moved = host.AddComponent<UwbSettingsPanel>();
                    moved.dontDestroyOnLoad = true;
                    moved.fontSize = fontSize;
                    DontDestroyOnLoad(host);
                    Destroy(this);
                    return;
                }

                DontDestroyOnLoad(gameObject);
            }

            Current = this;
            _showFps = PlayerPrefs.GetInt(ShowFpsPrefKey, 0) == 1;
            LoadNightPowerUi();
            WindowsNightPowerSchedule.EnsureDefaultAppliedOnceAsync((ok, msg) =>
            {
                if (!ok || string.IsNullOrEmpty(msg))
                    return;
                // 回调可能在后台线程，状态仅作日志；UI 下次打开系统设置时再刷新
                Debug.Log("[NightPower] bootstrap: " + msg);
            });
            LoadNightPowerUi();
        }

        void LoadNightPowerUi()
        {
            WindowsNightPowerSchedule.Status st = WindowsNightPowerSchedule.Load();
            _nightPowerEnabled = st.enabled;
            _nightHibernateHHmm = st.hibernateHHmm;
            _nightWakeHHmm = st.wakeHHmm;
            _nightPowerStatus = st.enabled
                ? ("已启用 " + st.hibernateHHmm + " 休眠 / " + st.wakeHHmm + " 开机（唤醒后 reboot 重置显卡）")
                : "未启用";
        }

        void OnDestroy()
        {
            if (Current == this)
                Current = null;
            for (int i = 0; i < _ownedTextures.Count; i++)
            {
                if (_ownedTextures[i] != null)
                    Destroy(_ownedTextures[i]);
            }

            _ownedTextures.Clear();
            _stylesReady = false;
        }

        public void ShowAlert(string title, string body)
        {
            _alertTitle = title ?? "";
            _alertBody = body ?? "";
            _alertVisible = true;
        }

        public void CloseAlertIfTitle(string title)
        {
            if (_alertVisible && _alertTitle == title)
                _alertVisible = false;
        }

        void Update()
        {
            // 用 Update 收点击，避免注册页 uGUI 吃掉 OnGUI 的 MouseDown
            HandleTapFromInput();
            SampleFps();
        }

        void SampleFps()
        {
            if (!_showFps)
                return;
            _fpsFrames++;
            _fpsElapsed += Time.unscaledDeltaTime;
            if (_fpsElapsed < FpsRefreshSec)
                return;
            _fpsValue = _fpsFrames / _fpsElapsed;
            _fpsFrames = 0;
            _fpsElapsed = 0f;
        }

        void DrawFps()
        {
            if (!_showFps)
                return;
            if (_fpsStyle == null)
            {
                _fpsStyle = new GUIStyle(GUI.skin.label) { fontSize = 28, fontStyle = FontStyle.Bold };
                _fpsStyle.normal.textColor = Color.green;
                _fpsShadowStyle = new GUIStyle(_fpsStyle);
                _fpsShadowStyle.normal.textColor = Color.black;
            }

            string text = "FPS: " + _fpsValue.ToString("0");
            GUI.Label(new Rect(13f, 9f, 260f, 44f), text, _fpsShadowStyle);
            GUI.Label(new Rect(12f, 8f, 260f, 44f), text, _fpsStyle);
        }

        void SetShowFps(bool value)
        {
            _showFps = value;
            _fpsValue = 0f;
            _fpsFrames = 0;
            _fpsElapsed = 0f;
            PlayerPrefs.SetInt(ShowFpsPrefKey, value ? 1 : 0);
            PlayerPrefs.Save();
        }

        void OnGUI()
        {
            DrawFps();
            DrawAlertIfNeeded();
            SyncTargetLightPreview();
            if (!_visible)
                return;

            EnsureStyles();
            EnsureWindowRect();
            HandleWindowDragAndClose();
            if (_opacity < 0f)
                _opacity = Mathf.Clamp(PlayerPrefs.GetFloat(OpacityPrefKey, 0.85f), MinOpacity, 1f);

            // 整个窗口（底色、文字、按钮）统一乘透明度，底下的场景能透出来
            Color uiColor = GUI.color;
            GUI.color = new Color(uiColor.r, uiColor.g, uiColor.b, uiColor.a * _opacity);

            // Windows Player 上 GUIStyle.background 的运行时贴图常画不出来，改用 whiteTexture 铺底。
            FillRect(_windowRect, new Color(0.08f, 0.08f, 0.1f, 0.96f));

            Rect titleRect = new Rect(_windowRect.x, _windowRect.y, _windowRect.width - CloseWidth, TitleHeight);
            FillRect(new Rect(_windowRect.x, _windowRect.y, _windowRect.width, TitleHeight),
                new Color(0.14f, 0.14f, 0.16f, 1f));
            GUI.Label(
                new Rect(titleRect.x + 14f, titleRect.y, titleRect.width - 20f, TitleHeight),
                "UWB 设置",
                _title);

            Rect closeRect = new Rect(_windowRect.xMax - CloseWidth, _windowRect.y, CloseWidth, TitleHeight);
            if (GUI.Button(closeRect, "×", _closeBtn))
            {
                _visible = false;
                _dragging = false;
                GUI.color = uiColor;
                return;
            }

            float y = _windowRect.y + TitleHeight + 6f;
            float innerW = _windowRect.width - Pad * 2f;
            float x0 = _windowRect.x + Pad;

            y += DrawTopTabs(new Rect(x0, y, innerW, TabHeight)) + 6f;

            if (IsSystemTab)
            {
                GUI.Label(new Rect(x0, y, innerW, 28f),
                    "当前生效数据源: " + _modeLabels[Mathf.Clamp(_appliedTab, 0, ModeCount - 1)] +
                    "　　本页为系统设置（无需点应用）",
                    _label);
            }
            else if (IsSimTab)
            {
                GUI.Label(new Rect(x0, y, innerW, 28f),
                    "仿真：选日志后点「开始」跑一次（无射击/比分 Mock）",
                    _label);
            }
            else if (IsTargetLightTab)
            {
                GUI.Label(new Rect(x0, y, innerW, 28f),
                    "地图标定：靶灯和出生点改动立即生效，点「保存到本机」后重启也保留（无需点应用）",
                    _label);
            }
            else if (IsTagTab)
            {
                GUI.Label(new Rect(x0, y, innerW, 28f),
                    "标签绑定：服务器玩家列表里的 uwbCode（标签 uid）与实时定位对照，只读（无需点应用）",
                    _label);
            }
            else
            {
                GUI.Label(
                    new Rect(x0, y, innerW, 28f),
                    "当前生效: " + _modeLabels[Mathf.Clamp(_appliedTab, 0, ModeCount - 1)] +
                    "　　编辑中: " + _modeLabels[Mathf.Clamp(_editTab, 0, ModeCount - 1)] +
                    "（点「应用」后切换）",
                    _label);
            }

            y += 30f;

            if (!string.IsNullOrEmpty(_status))
            {
                GUI.Label(new Rect(x0, y, innerW, 26f), _status, _label);
                y += 26f;
            }

            bool hasBottomButton = !(IsSystemTab || IsTargetLightTab || IsTagTab);
            float contentBottomPad = (hasBottomButton ? 50f : 4f) + FooterHeight;
            Rect contentRect = new Rect(x0, y, innerW, _windowRect.yMax - y - contentBottomPad - Pad);
            FillRect(contentRect, new Color(0.12f, 0.12f, 0.14f, 1f));
            GUILayout.BeginArea(new Rect(contentRect.x + 12f, contentRect.y + 10f,
                contentRect.width - 24f, contentRect.height - 16f));
            _scroll = GUILayout.BeginScrollView(_scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar);

            if (IsSystemTab)
            {
                DrawSystemSettingsContent();
            }
            else if (IsTargetLightTab)
            {
                DrawTargetLightContent();
            }
            else if (IsTagTab)
            {
                DrawTagBindingContent();
            }
            else if (IsSimTab)
            {
                DrawSimContent();
            }
            else
            {
                switch (_editTab)
                {
                    case 0:
                        GUILayout.Label("真机 WebSocket（IPS Tool）", _title);
                        GUILayout.Label("开机默认；应用后将持续使用此模式。", _label);
                        _wsUrl = LabeledField("WS URL", _wsUrl);
                        GUILayout.Label("例: ws://localhost:8080/api/v1/ws", _label);
                        GUILayout.Label(RecordLogLabel(), _label);
                        break;
                    case 1:
                        GUILayout.Label("真机 MQTT", _title);
                        GUILayout.Label("应用后将持续使用此模式。", _label);
                        _mqttUrl = LabeledField("Broker URL", _mqttUrl);
                        _mqttTopic = LabeledField("Topic", _mqttTopic);
                        _mqttClientId = LabeledField("ClientId(可空)", _mqttClientId);
                        GUILayout.Label(RecordLogLabel(), _label);
                        break;
                    case 2:
                        GUILayout.Label("真机 UDP", _title);
                        GUILayout.Label("应用后将持续使用此模式。", _label);
                        _udpPort = LabeledField("Listen Port", _udpPort);
                        _udpLocal = LabeledField("Local Address(可空)", _udpLocal);
                        GUILayout.Label(RecordLogLabel(), _label);
                        break;
                    case 3:
                        GUILayout.Label("Mock", _title);
                        GUILayout.Label("应用后将持续使用此模式；不录制。", _label);
                        GUILayout.Label("人数模式", _label);
                        _mockRosterMode = GUILayout.SelectionGrid(
                            _mockRosterMode, _mockRosterModeLabels, 2, _btn, GUILayout.Height(40));
                        if (_mockRosterMode == 0)
                            _mockCount = LabeledField("固定人数（手动输入）", _mockCount);
                        else
                            GUILayout.Label("每场依次：10 → 20 → 40 → 10 …（应用后按此启动）", _label);
                        _mockAreaX = LabeledField("Area X(米)", _mockAreaX);
                        _mockAreaY = LabeledField("Area Y(米)", _mockAreaY);
                        GUILayout.Space(8);
                        GUILayout.Label("比分牌战斗 Mock（按模式）", _title);
                        GUILayout.Label("与定位 Mock 绑定：应用本 Tab 即自动开，离开 Mock 即关。", _label);
                        GUILayout.Label("切换后立刻按所选 modeType 重发 S1→赛前 / S4→比赛中。", _label);
                        SyncMockBattleModeIndexFromActive();
                        int nextMode = GUILayout.SelectionGrid(
                            _mockBattleModeIndex, _mockBattleModeLabels, 4, _btn,
                            GUILayout.Height(40 * ((_mockBattleModeLabels.Length + 3) / 4)));
                        if (nextMode != _mockBattleModeIndex)
                        {
                            _mockBattleModeIndex = nextMode;
                            string modeType = _mockBattleModeTypes[
                                Mathf.Clamp(_mockBattleModeIndex, 0, _mockBattleModeTypes.Length - 1)];
                            ScoreCardBattleMockToggle.SetActiveModeType(modeType);
                            _status = "已切换 Mock 模式 → " +
                                      _mockBattleModeLabels[_mockBattleModeIndex] +
                                      " (modeType=" + modeType + ")";
                        }

                        string activeType = string.IsNullOrEmpty(ScoreCardBattleMockToggle.ActiveModeType)
                            ? ScoreCardGameMode.Score
                            : ScoreCardBattleMockToggle.ActiveModeType;
                        GUILayout.Label(
                            "当前模式：" + _mockBattleModeLabels[
                                Mathf.Clamp(_mockBattleModeIndex, 0, _mockBattleModeLabels.Length - 1)] +
                            "  modeType=" + activeType,
                            _label);
                        bool scoreMockOn = ScoreCardBattleMockToggle.IsEnabled != null &&
                                           ScoreCardBattleMockToggle.IsEnabled();
                        GUILayout.Label(
                            scoreMockOn
                                ? "状态：已随定位 Mock 启动"
                                : "状态：未启动（点下方「应用」切到 Mock 后生效）",
                            _label);

                        GUILayout.Space(8);
                        GUILayout.Label("超级队长测试：需选「超队长」模式且 Mock 已开始比赛（赛前等待结束后）", _label);
                        GUILayout.BeginHorizontal();
                        if (GUILayout.Button("红队长死亡", _btn, GUILayout.Height(44)))
                            TriggerCaptainDeath(true);
                        if (GUILayout.Button("蓝队长死亡", _btn, GUILayout.Height(44)))
                            TriggerCaptainDeath(false);
                        GUILayout.EndHorizontal();

                        GUILayout.Space(8);
                        GUILayout.Label("最后击杀回顾：编号填 0 自动挑一对敌对玩家；点后立即击杀并结束比赛，回顾播完自动重开一局", _label);
                        _replayShooter = LabeledField("射击者编号（0=自动）", _replayShooter);
                        _replayVictim = LabeledField("被击杀者编号（0=自动）", _replayVictim);
                        if (GUILayout.Button("结束比赛并回顾最后击杀", _btn, GUILayout.Height(44)))
                            TriggerEndMatch();

                        GUILayout.Space(12);
                        GUILayout.Label("战况同步（P33）：断流冻结 + 重连先快照后事件", _title);
                        string syncSt = UwbRosterHooks.SyncStatusText != null
                            ? UwbRosterHooks.SyncStatusText()
                            : "未注册";
                        GUILayout.Label("状态：" + syncSt, _label);
                        GUILayout.BeginHorizontal();
                        if (GUILayout.Button("模拟断流", _btn, GUILayout.Height(44)))
                        {
                            UwbRosterHooks.ForceSyncLost?.Invoke();
                            _status = "已进入「战况同步中」：人物冻结，后续命中会暂存等待快照";
                        }
                        if (GUILayout.Button("推送快照解除", _btn, GUILayout.Height(44)))
                        {
                            if (UwbRosterHooks.PushMockRefreshSnapshot != null)
                            {
                                UwbRosterHooks.PushMockRefreshSnapshot.Invoke();
                                _status = "已推送 REFRESH_DATA：丢弃断流期间命中并解除同步";
                            }
                            else
                            {
                                UwbRosterHooks.ClearSyncLost?.Invoke();
                                _status = "Mock 快照未就绪，已直接解除同步遮罩";
                            }
                        }
                        if (GUILayout.Button("直接解除", _btn, GUILayout.Height(44)))
                        {
                            UwbRosterHooks.ClearSyncLost?.Invoke();
                            _status = "已丢弃暂存并解除「战况同步中」";
                        }
                        GUILayout.EndHorizontal();
                        break;
                }

                GUILayout.Space(12);
                GUILayout.Label("坐标对齐（只改标签，不转 3D 地图）", _title);
                _yawDegrees = LabeledField("Yaw 度（UWB→场馆，默认-90）", _yawDegrees);
                GUILayout.Label("水平面是 XZ：左右调 X，前后调 Z。Y 是高度，贴地开启时改了也不生效。", _label);
                _offsetX = LabeledField("Offset X（水平左右）", _offsetX);
                _offsetZ = LabeledField("Offset Z（水平前后）", _offsetZ);
                _offsetY = LabeledField("Offset Y（高度，贴地时无效）", _offsetY);
                DrawOffsetPad();

                UwbRuntime runtime = FindRuntime();
                if (runtime != null)
                {
                    GUILayout.Space(8);
                    GUILayout.Label(
                        $"运行状态: mode={runtime.ActiveMode} accepted={runtime.AcceptedCount} tags={runtime.TrackedTags}",
                        _label);
                }
            }

            GUILayout.EndScrollView();
            GUILayout.EndArea();

            if (IsSimTab)
            {
                float btnH = 40f;
                float yBtn = _windowRect.yMax - Pad - FooterHeight - btnH;
                Rect simRect = new Rect(x0, yBtn, innerW, btnH);
                if (GUI.Button(simRect, "开始仿真（清场后跑一次所选日志）", _btn))
                    StartSimulationOnce();
            }
            else if (!IsSystemTab && !IsTargetLightTab && !IsTagTab)
            {
                float btnH = 40f;
                float yBtn = _windowRect.yMax - Pad - FooterHeight - btnH;
                Rect applyRect = new Rect(x0, yBtn, innerW, btnH);
                if (GUI.Button(applyRect,
                        "应用（切换到「" + _modeLabels[Mathf.Clamp(_editTab, 0, ModeCount - 1)] + "」并保存）", _btn))
                    ApplyAndSave();
            }

            DrawOpacityFooter(uiColor);
        }

        // 右下角透明度滑块，自己用不透明绘制，调到最低也不会看不见
        void DrawOpacityFooter(Color restoreColor)
        {
            GUI.color = restoreColor;
            float sliderW = 150f;
            float labelW = 120f;
            float y = _windowRect.yMax - Pad - FooterHeight + 4f;
            float right = _windowRect.xMax - Pad;
            GUI.Label(new Rect(right - sliderW - labelW - 8f, y - 3f, labelW, 26f), "透明度 " + Mathf.RoundToInt(_opacity * 100f) + "%", _footerLabel);
            float next = GUI.HorizontalSlider(new Rect(right - sliderW, y + 4f, sliderW, 18f), _opacity, MinOpacity, 1f);
            if (!Mathf.Approximately(next, _opacity))
            {
                _opacity = next;
                PlayerPrefs.SetFloat(OpacityPrefKey, _opacity);
            }
        }

        static void QuitApp()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        // 在地图标定页时把靶灯全部显示出来并让选中的那个闪烁；选中出生点时在地图上循环播复活特效
        void SyncTargetLightPreview()
        {
            VenueTargetLights host = VenueTargetLights.Current;
            bool editing = _visible && IsTargetLightTab && _tlEdit != null;
            if (host != null)
            {
                host.ShowAll = editing;
                int sel = editing && _spawnSel < 0 && _tlSel >= 0 && _tlSel < _tlEdit.lights.Count ? _tlEdit.lights[_tlSel].no : 0;
                if (host.SelectedNo != sel)
                    host.SelectedNo = sel;
            }

            VenueCombatFxPlayer fx = VenueCombatFxPlayer.Current;
            if (fx == null)
                return;
            if (editing && _spawnSel >= 0)
                fx.KeepSpawnPreview(_spawnSel == 1, SpawnWorld(_spawnSel == 1));
            else
                fx.StopSpawnPreview();
        }

        Vector3 SpawnWorld(bool red)
        {
            if (_tlEdit != null && _tlEdit.hasSpawnPoints)
            {
                float y = VenueCombatFxPlayer.Current != null ? VenueCombatFxPlayer.Current.DefaultRespawnWorld(red).y : 0f;
                return new Vector3(red ? _tlEdit.redSpawnX : _tlEdit.blueSpawnX, y, red ? _tlEdit.redSpawnZ : _tlEdit.blueSpawnZ);
            }

            return VenueCombatFxPlayer.Current != null
                ? VenueCombatFxPlayer.Current.DefaultRespawnWorld(red)
                : Vector3.zero;
        }

        void DrawTargetLightContent()
        {
            VenueTargetLights host = VenueTargetLights.Current;
            GUILayout.Label("地图标定", _title);
            GUILayout.Label("靶灯位置与短编号映射（22 个固定编号）", _title);
            if (host == null || host.Layout == null)
            {
                GUILayout.Label("进入场馆画面后才能调整靶灯。", _label);
                return;
            }

            if (_tlEdit == null || _tlEdit.mapId != host.Layout.mapId)
            {
                _tlEdit = host.Layout.Clone();
                _tlSel = Mathf.Clamp(_tlSel, 0, Mathf.Max(0, _tlEdit.lights.Count - 1));
                LoadTargetLightFields();
            }

            string mapId = _tlEdit.mapId;
            GUILayout.Label("地图：" + mapId + "　　" +
                            (VenueTargetLightConfig.HasSaved(mapId) ? "当前用的是本机保存的配置" : "当前用的是代码出厂默认（未保存）"),
                            _label);
            GUILayout.Label("这里调位置，并设置每个固定编号对应的服务器短编号（默认 1→101 … 22→122，门店不同时改这里）。作用和亮灭由服务器按短编号下发。调整期间 22 个靶灯都会显示，选中的靶灯在地图上闪烁。", _label);
            GUILayout.Label("坐标是 3D 地图世界坐标：屏幕上往右 X 变小，往上 Z 变小。", _label);

            const int columns = 4;
            if (_tlEdit.lights.Count > 0)
            {
                var names = new string[_tlEdit.lights.Count];
                for (int i = 0; i < names.Length; i++)
                {
                    int no = _tlEdit.lights[i].no;
                    names[i] = no + "号  短编号 " + VenueTargetLightConfig.ShortCodeOf(_tlEdit.lights[i]) + "\n" + VenueTargetLightConfig.RoleLabel(host.RoleOf(no));
                }
                int rows = (names.Length + columns - 1) / columns;
                int sel = GUILayout.SelectionGrid(_tlSel, names, columns, _btn, GUILayout.Height(rows * 46f));
                if (sel != _tlSel)
                {
                    _tlSel = sel;
                    _spawnSel = -1;
                    LoadTargetLightFields();
                }
            }

            GUILayout.Space(8);
            if (_tlSel >= 0 && _tlSel < _tlEdit.lights.Count)
            {
                VenueTargetLightEntry e = _tlEdit.lights[_tlSel];
                GUILayout.Label("选中：" + e.no + " 号", _title);
                bool changed = false;
                bool typed = false;

                string ns = LabeledField("服务器短编号（shortCode）", _tlShort);
                if (ns != _tlShort)
                {
                    _tlShort = ns;
                    int parsed;
                    e.shortCode = int.TryParse(_tlShort, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed > 0 ? parsed : 0;
                    host.ApplyLayout(_tlEdit.Clone());
                }

                string nx = LabeledField("X", _tlX);
                string nz = LabeledField("Z", _tlZ);
                _tlStep = LabeledField("微调步长（米）", _tlStep);
                if (nx != _tlX || nz != _tlZ)
                {
                    _tlX = nx;
                    _tlZ = nz;
                    e.x = ParseFloat(_tlX, e.x);
                    e.z = ParseFloat(_tlZ, e.z);
                    typed = true;
                }

                float step = Mathf.Max(0.01f, ParseFloat(_tlStep, 0.5f));
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("← 左", _btn, GUILayout.Height(44))) { e.x += step; changed = true; }
                if (GUILayout.Button("→ 右", _btn, GUILayout.Height(44))) { e.x -= step; changed = true; }
                if (GUILayout.Button("↑ 上", _btn, GUILayout.Height(44))) { e.z -= step; changed = true; }
                if (GUILayout.Button("↓ 下", _btn, GUILayout.Height(44))) { e.z += step; changed = true; }
                GUILayout.EndHorizontal();

                // 输入框打字时不回写格式化后的数字，否则会打断输入（比如刚敲的小数点被吃掉）
                if (changed)
                    LoadTargetLightFields();
                if (changed || typed)
                    host.ApplyLayout(_tlEdit.Clone());
            }

            DrawSpawnPointEditor(host);

            GUILayout.Space(12);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("保存到本机", _btn, GUILayout.Height(48)))
            {
                _status = VenueTargetLightConfig.Save(_tlEdit.Clone())
                    ? "地图标定已保存：" + VenueTargetLightConfig.PathFor(mapId)
                    : "地图标定保存失败，见日志";
            }
            if (GUILayout.Button("恢复代码出厂默认", _btn, GUILayout.Height(48)))
            {
                VenueTargetLightConfig.DeleteSaved(mapId);
                _tlEdit = VenueTargetLightConfig.BuiltIn(mapId);
                _spawnSel = -1;
                LoadTargetLightFields();
                host.ApplyLayout(_tlEdit.Clone());
                _status = "已删除本机保存的地图标定，恢复出厂默认";
            }
            if (GUILayout.Button("复制 JSON", _btn, GUILayout.Height(48)))
            {
                GUIUtility.systemCopyBuffer = VenueTargetLightConfig.ToJson(_tlEdit);
                Debug.Log("[TargetLight] " + mapId + " 配置:\n" + GUIUtility.systemCopyBuffer);
                _status = "已复制到剪贴板并写入日志，可发给开发写进代码出厂默认";
            }
            GUILayout.EndHorizontal();
        }

        readonly List<ScoreCardPlayer> _tagRoster = new List<ScoreCardPlayer>(64);

        // 玩家名册（服务器 uwbCode）对照实时定位：一眼看出谁没绑标签、谁的标签没上线、谁的 uid 填错了
        void DrawTagBindingContent()
        {
            GUILayout.Label("标签绑定与在线状态", _title);
            UwbRuntime runtime = FindRuntime();
            VenuePlayerSync sync = VenuePlayerSync.Current;
            if (runtime == null || sync == null)
            {
                GUILayout.Label("进入场馆画面后才能查看。", _label);
                return;
            }

            _tagRoster.Clear();
            UwbRosterHooks.CollectRoster?.Invoke(_tagRoster);
            UwbTagRegistry registry = runtime.TagRegistry;

            int bound = 0;
            int online = 0;
            for (int i = 0; i < _tagRoster.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(_tagRoster[i].uwbCode))
                    continue;
                bound++;
                if (sync.TryGetUwbAge(_tagRoster[i].id, out float age) && age < 3f)
                    online++;
            }

            GUILayout.Label(
                "名册 " + _tagRoster.Count + " 人，已绑标签 " + bound + " 人，定位中 " + online + " 人",
                _label);
            GUILayout.Space(6);

            Color oldColor = GUI.contentColor;
            float colW = Mathf.Max(120f, (_windowRect.width - Pad * 2f - 50f) * 0.3f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("玩家", _label, GUILayout.Width(colW));
            GUILayout.Label("标签 uid（uwbCode）", _label, GUILayout.Width(colW));
            GUILayout.Label("状态", _label);
            GUILayout.EndHorizontal();

            if (_tagRoster.Count == 0)
                GUILayout.Label("还没有收到玩家名册（赛前或比赛中才有）。", _label);

            for (int i = 0; i < _tagRoster.Count; i++)
            {
                ScoreCardPlayer p = _tagRoster[i];
                string code = (p.uwbCode ?? "").Trim();
                string state;
                Color color;
                if (code.Length == 0)
                {
                    state = "未绑定标签（服务器没有 uwbCode）";
                    color = new Color(1f, 0.78f, 0.25f);
                }
                else if (!sync.TryGetUwbAge(p.id, out float age))
                {
                    state = "标签没有定位数据（未开机，或 uid 与 IPS 里的不一致）";
                    color = new Color(1f, 0.45f, 0.4f);
                }
                else if (age > 10f)
                {
                    state = "定位丢失 " + age.ToString("0") + " 秒";
                    color = new Color(1f, 0.45f, 0.4f);
                }
                else
                {
                    state = "定位中（" + age.ToString("0.0") + " 秒前）";
                    color = new Color(0.45f, 0.9f, 0.5f);
                }

                GUILayout.BeginHorizontal();
                GUILayout.Label((string.IsNullOrEmpty(p.customerName) ? "玩家" : p.customerName) + "  #" + p.id +
                                (p.vestId > 0 ? "（马甲 " + p.vestId + "）" : ""), _label, GUILayout.Width(colW));
                GUILayout.Label(code.Length == 0 ? "-" : code, _label, GUILayout.Width(colW));
                GUI.contentColor = color;
                GUILayout.Label(state, _label);
                GUI.contentColor = oldColor;
                GUILayout.EndHorizontal();
            }

            // 收到过定位但没有对应到玩家的标签（没绑马甲、或还没有名册时的临时编号）
            bool header = false;
            for (int i = 0; i < registry.bindings.Count; i++)
            {
                UwbTagRegistry.Binding b = registry.bindings[i];
                if (b == null || b.fromServer || !sync.TryGetUwbAge(b.playerId, out float age) || age > 30f)
                    continue;
                if (!header)
                {
                    header = true;
                    GUILayout.Space(10);
                    GUILayout.Label("有定位但没对应到玩家的标签", _title);
                }

                GUILayout.Label(b.uid + "　临时编号 " + b.playerId + "　" + age.ToString("0.0") + " 秒前", _label);
            }
        }

        void DrawSpawnPointEditor(VenueTargetLights host)
        {
            GUILayout.Space(14);
            GUILayout.Label("红蓝方出生点", _title);
            GUILayout.Label("出生或复活时，复活特效播在这里。点选一方后地图上会马上播放，再用方向键挪位置。", _label);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(_spawnSel == 1 ? "● 红方出生点" : "红方出生点", _btn, GUILayout.Height(44)))
                SelectSpawn(true);
            if (GUILayout.Button(_spawnSel == 0 ? "● 蓝方出生点" : "蓝方出生点", _btn, GUILayout.Height(44)))
                SelectSpawn(false);
            GUILayout.EndHorizontal();

            if (_spawnSel < 0)
                return;

            bool red = _spawnSel == 1;
            GUILayout.Label("选中：" + (red ? "红方出生点" : "蓝方出生点"), _title);
            bool changed = false;
            bool typed = false;
            string nx = LabeledField("X", _spawnX);
            string nz = LabeledField("Z", _spawnZ);
            _spawnStep = LabeledField("微调步长（米）", _spawnStep);
            if (nx != _spawnX || nz != _spawnZ)
            {
                _spawnX = nx;
                _spawnZ = nz;
                SetSpawnCoord(red, ParseFloat(_spawnX, red ? _tlEdit.redSpawnX : _tlEdit.blueSpawnX), ParseFloat(_spawnZ, red ? _tlEdit.redSpawnZ : _tlEdit.blueSpawnZ));
                typed = true;
            }

            float step = Mathf.Max(0.01f, ParseFloat(_spawnStep, 0.5f));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("← 左", _btn, GUILayout.Height(44))) { NudgeSpawn(red, step, 0f); changed = true; }
            if (GUILayout.Button("→ 右", _btn, GUILayout.Height(44))) { NudgeSpawn(red, -step, 0f); changed = true; }
            if (GUILayout.Button("↑ 上", _btn, GUILayout.Height(44))) { NudgeSpawn(red, 0f, -step); changed = true; }
            if (GUILayout.Button("↓ 下", _btn, GUILayout.Height(44))) { NudgeSpawn(red, 0f, step); changed = true; }
            GUILayout.EndHorizontal();

            GUILayout.Label("复活特效是正方形，角度是它在地平面上绕竖直轴转的度数，增大为顺时针。", _label);
            string nyaw = LabeledField("旋转角度（度）", _spawnYaw);
            _spawnYawStep = LabeledField("角度步长（度）", _spawnYawStep);
            if (nyaw != _spawnYaw)
            {
                _spawnYaw = nyaw;
                SetSpawnYaw(red, ParseFloat(_spawnYaw, red ? _tlEdit.redSpawnYaw : _tlEdit.blueSpawnYaw));
                typed = true;
            }

            float yawStep = Mathf.Max(0.1f, ParseFloat(_spawnYawStep, 5f));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("↺ 逆时针", _btn, GUILayout.Height(44))) { NudgeSpawnYaw(red, -yawStep); changed = true; }
            if (GUILayout.Button("↻ 顺时针", _btn, GUILayout.Height(44))) { NudgeSpawnYaw(red, yawStep); changed = true; }
            GUILayout.EndHorizontal();

            if (changed)
                LoadSpawnFields();
            if (changed || typed)
            {
                host.ApplyLayout(_tlEdit.Clone());
                VenueCombatFxPlayer fx = VenueCombatFxPlayer.Current;
                if (fx != null)
                {
                    fx.StopSpawnPreview();
                    fx.KeepSpawnPreview(red, SpawnWorld(red));
                }
            }
        }

        void SelectSpawn(bool red)
        {
            EnsureSpawnCoords();
            _spawnSel = red ? 1 : 0;
            LoadSpawnFields();
            VenueCombatFxPlayer fx = VenueCombatFxPlayer.Current;
            if (fx != null)
            {
                fx.StopSpawnPreview();
                fx.KeepSpawnPreview(red, SpawnWorld(red));
            }
        }

        void EnsureSpawnCoords()
        {
            if (_tlEdit == null || _tlEdit.hasSpawnPoints)
                return;
            VenueCombatFxPlayer fx = VenueCombatFxPlayer.Current;
            Vector3 red = fx != null ? fx.DefaultRespawnWorld(true) : Vector3.zero;
            Vector3 blue = fx != null ? fx.DefaultRespawnWorld(false) : Vector3.zero;
            _tlEdit.redSpawnX = red.x;
            _tlEdit.redSpawnZ = red.z;
            _tlEdit.blueSpawnX = blue.x;
            _tlEdit.blueSpawnZ = blue.z;
        }

        void SetSpawnCoord(bool red, float x, float z)
        {
            EnsureSpawnCoords();
            _tlEdit.hasSpawnPoints = true;
            if (red)
            {
                _tlEdit.redSpawnX = x;
                _tlEdit.redSpawnZ = z;
            }
            else
            {
                _tlEdit.blueSpawnX = x;
                _tlEdit.blueSpawnZ = z;
            }
        }

        void NudgeSpawn(bool red, float dx, float dz)
        {
            EnsureSpawnCoords();
            if (red)
                SetSpawnCoord(true, _tlEdit.redSpawnX + dx, _tlEdit.redSpawnZ + dz);
            else
                SetSpawnCoord(false, _tlEdit.blueSpawnX + dx, _tlEdit.blueSpawnZ + dz);
        }

        void SetSpawnYaw(bool red, float yaw)
        {
            EnsureSpawnCoords();
            _tlEdit.hasSpawnPoints = true;
            yaw = VenueCombatFxPlayer.WrapSpawnYaw(yaw);
            if (red)
                _tlEdit.redSpawnYaw = yaw;
            else
                _tlEdit.blueSpawnYaw = yaw;
        }

        void NudgeSpawnYaw(bool red, float delta)
        {
            EnsureSpawnCoords();
            float yaw = red ? _tlEdit.redSpawnYaw : _tlEdit.blueSpawnYaw;
            SetSpawnYaw(red, yaw + delta);
        }

        void LoadSpawnFields()
        {
            if (_tlEdit == null || _spawnSel < 0)
                return;
            EnsureSpawnCoords();
            bool red = _spawnSel == 1;
            _spawnX = (red ? _tlEdit.redSpawnX : _tlEdit.blueSpawnX).ToString("0.##", CultureInfo.InvariantCulture);
            _spawnZ = (red ? _tlEdit.redSpawnZ : _tlEdit.blueSpawnZ).ToString("0.##", CultureInfo.InvariantCulture);
            float yaw = VenueCombatFxPlayer.WrapSpawnYaw(red ? _tlEdit.redSpawnYaw : _tlEdit.blueSpawnYaw);
            if (red)
                _tlEdit.redSpawnYaw = yaw;
            else
                _tlEdit.blueSpawnYaw = yaw;
            _spawnYaw = yaw.ToString("0.##", CultureInfo.InvariantCulture);
        }

        void LoadTargetLightFields()
        {
            if (_tlEdit == null || _tlSel < 0 || _tlSel >= _tlEdit.lights.Count)
                return;
            VenueTargetLightEntry e = _tlEdit.lights[_tlSel];
            _tlShort = VenueTargetLightConfig.ShortCodeOf(e).ToString(CultureInfo.InvariantCulture);
            _tlX = e.x.ToString("0.##", CultureInfo.InvariantCulture);
            _tlZ = e.z.ToString("0.##", CultureInfo.InvariantCulture);
        }

        void DrawSystemSettingsContent()
        {
            GUILayout.Label("系统设置", _title);
            GUILayout.Label("UWB 纠偏（延迟/网格）、预注册、清除注册、帧率显示、夜间休眠/开机、退出程序。与 UWB 数据源「应用」无关。", _label);

            UwbRuntime runtime = FindRuntime();
            if (runtime != null)
            {
                GUILayout.Space(14);
                GUILayout.Label("UWB 纠偏（真机 / 仿真 / Mock 共用）", _title);
                GUILayout.Label("总延迟 = 纠偏提前看 + 播放缓冲；断档在总延迟内不卡顿。", _label);
                _delayTotal = LabeledField("总延迟秒（0.5~6，默认 2.5）", _delayTotal);
                _delayLookahead = LabeledField("纠偏提前看秒（默认 2，不超过总延迟-0.5）", _delayLookahead);
                if (GUILayout.Button("应用延迟并保存", _btn, GUILayout.Height(48)))
                {
                    runtime.SetPresentationDelay(ParseFloat(_delayTotal, 2.5f), ParseFloat(_delayLookahead, 2f));
                    UwbConfigFile.Save(runtime.ExportConfigForDisk());
                    _delayTotal = runtime.PresentationDelaySec.ToString("0.##", CultureInfo.InvariantCulture);
                    _delayLookahead = runtime.CorrectionLookaheadSec.ToString("0.##", CultureInfo.InvariantCulture);
                    _status = $"延迟已生效：总 {_delayTotal}s，其中纠偏提前看 {_delayLookahead}s";
                }

                GUILayout.Space(8);
                bool showGrid = runtime.CorrectionGridVisible;
                bool before = showGrid;
                DrawToggle("显示纠偏网格", ref showGrid);
                if (showGrid != before)
                {
                    runtime.CorrectionGridVisible = showGrid;
                    UwbConfigFile.Save(runtime.ExportConfigForDisk());
                    _status = showGrid
                        ? "已显示纠偏网格：红=不可走，绿=主可走区（已保存，下次启动仍显示）"
                        : "已隐藏纠偏网格（已保存）";
                }

                bool showRaw = runtime.RawMarkerVisible;
                before = showRaw;
                DrawToggle("显示 UWB 原始位置（黄色柱）", ref showRaw);
                if (showRaw != before)
                {
                    runtime.RawMarkerVisible = showRaw;
                    UwbConfigFile.Save(runtime.ExportConfigForDisk());
                    _status = showRaw ? "已显示 UWB 原始位置（已保存，下次启动仍显示）" : "已隐藏 UWB 原始位置（已保存）";
                }

                bool record = runtime.RecordJsonl;
                before = record;
                DrawToggle("记录 jsonl 日志（真机按日 raw + 会话日志，含仿真）", ref record);
                if (record != before)
                {
                    runtime.RecordJsonl = record;
                    UwbConfigFile.Save(runtime.ExportConfigForDisk());
                    _status = record ? "已开启 jsonl 日志记录（已保存）" : "已关闭 jsonl 日志记录（已保存，仿真也不再写日志）";
                }
            }

            DrawIpsTagParams(runtime);

            GUILayout.Space(14);
            GUILayout.Label("1~4号预注册比分牌", _title);
            GUILayout.Label(
                "跳过「开始注册」接口，直接写入本地设备缓存并进入大厅（Editor / Release 均可）。",
                _label);
            GUILayout.Space(6);

            for (int i = 0; i < ScoreCardTestDevicePresets.Count; i++)
            {
                int index = i;
                if (GUILayout.Button(ScoreCardTestDevicePresets.GetButtonLabel(index), _btn, GUILayout.Height(48)))
                    ApplyPresetRegister(index);
            }

            GUILayout.Space(18);
            GUILayout.Label("设备注册", _title);
            GUILayout.Label("清除本地注册后返回登录/注册页，可重新注册或选用上方预设。", _label);
            GUILayout.Space(6);

            if (_confirmClearRegister)
            {
                GUILayout.Label("确定要清除设备注册数据吗？清除后将返回注册页。", _label);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("确定清除", _btn, GUILayout.Height(48)))
                    ConfirmClearRegister();
                if (GUILayout.Button("取消", _btn, GUILayout.Height(48)))
                    _confirmClearRegister = false;
                GUILayout.EndHorizontal();
            }
            else if (GUILayout.Button("清除设备注册数据（返回注册页）", _btn, GUILayout.Height(48)))
            {
                _confirmClearRegister = true;
            }

            GUILayout.Space(18);
            GUILayout.Label("全部重置", _title);
            GUILayout.Label(
                "把 UWB 连接地址、对齐偏移/旋转、纠偏延迟、调试开关、显示模式、帧率显示恢复为代码出厂默认，并覆盖本机 uwb_config.json。" +
                "不会清除设备注册数据。",
                _label);
            GUILayout.Space(6);
            if (_confirmResetAll)
            {
                GUILayout.Label("确定全部重置吗？UWB 服务器地址也会恢复为出厂默认，需要的话请事后重新填写。", _label);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("确定重置", _btn, GUILayout.Height(48)))
                    ResetAllSettings(runtime);
                if (GUILayout.Button("取消", _btn, GUILayout.Height(48)))
                    _confirmResetAll = false;
                GUILayout.EndHorizontal();
            }
            else if (GUILayout.Button("全部重置为出厂默认", _btn, GUILayout.Height(48)))
            {
                _confirmResetAll = true;
            }

            GUILayout.Space(18);
            GUILayout.Label("显示模式", _title);
            GUILayout.Label(
                "固定 1920×1080：内部固定按 1080p 渲染，再等比例放大到显示器内最大的 16:9 区域，多余区域留黑边，显卡较弱时更流畅（默认）。" +
                "自适应：按显示器原生分辨率渲染并铺满窗口。",
                _label);
            GUILayout.Space(6);
            UwbDisplayFitMode fitMode = UwbDisplayFit.Mode;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("固定 1920×1080（等比例放大）",
                    fitMode == UwbDisplayFitMode.Fixed1080 ? _selectedBtn : _btn, GUILayout.Height(48)))
            {
                UwbDisplayFit.SetMode(UwbDisplayFitMode.Fixed1080);
                _status = "显示模式：固定 1920×1080（等比例放大，已保存）";
            }

            if (GUILayout.Button("自适应分辨率（原生铺满）",
                    fitMode == UwbDisplayFitMode.Adaptive ? _selectedBtn : _btn, GUILayout.Height(48)))
            {
                UwbDisplayFit.SetMode(UwbDisplayFitMode.Adaptive);
                _status = "显示模式：自适应分辨率（已保存）";
            }

            GUILayout.EndHorizontal();

            GUILayout.Space(18);
            GUILayout.Label("帧率显示", _title);
            GUILayout.Label("在屏幕左上角显示当前帧率。", _label);
            GUILayout.Space(6);
            if (GUILayout.Button(_showFps ? "帧率显示：开（点击关闭）" : "帧率显示：关（点击开启）", _btn, GUILayout.Height(48)))
                SetShowFps(!_showFps);

            DrawNightPowerSettings();

            GUILayout.Space(18);
            GUILayout.Label("程序", _title);
            GUILayout.Space(6);
            if (GUILayout.Button("退出程序", _btn, GUILayout.Height(52)))
                QuitApp();
        }

        void DrawNightPowerSettings()
        {
            GUILayout.Space(18);
            GUILayout.Label("夜间自动休眠 / 开机", _title);
            GUILayout.Label(
                "写入 Windows 计划任务：到点休眠、到点唤醒；唤醒后会启动程序并 reboot 一次重置显卡（当天仅一次）；休眠时段内意外醒来会再次休眠。默认 23:00→09:00。",
                _label);
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            GUILayout.Label("当前环境：Windows 正式包，保存后立即写入系统任务。", _label);
#else
            GUILayout.Label("当前环境：Editor / 非 Windows 包，只保存配置，不写系统任务。", _label);
#endif
            GUILayout.Space(6);

            DrawToggle("启用夜间自动休眠/开机", ref _nightPowerEnabled);
            _nightHibernateHHmm = LabeledField("休眠时间 HH:mm", _nightHibernateHHmm);
            _nightWakeHHmm = LabeledField("开机时间 HH:mm", _nightWakeHHmm);

            GUILayout.Space(6);
            if (GUILayout.Button("保存并应用到系统", _btn, GUILayout.Height(48)))
                ApplyNightPowerSettings();

            if (!string.IsNullOrEmpty(_nightPowerStatus))
                GUILayout.Label("状态：" + _nightPowerStatus, _label);
        }

        void ApplyNightPowerSettings()
        {
            bool ok = WindowsNightPowerSchedule.Apply(
                _nightPowerEnabled,
                _nightHibernateHHmm,
                _nightWakeHHmm,
                out string message);
            _nightPowerStatus = message ?? "";
            _status = message ?? "";
            if (ok)
            {
                WindowsNightPowerSchedule.Status st = WindowsNightPowerSchedule.Load();
                _nightPowerEnabled = st.enabled;
                _nightHibernateHHmm = st.hibernateHHmm;
                _nightWakeHHmm = st.wakeHHmm;
            }

            ShowAlert(ok ? "夜间电源已保存" : "夜间电源保存失败", message ?? "");
            Debug.Log("[NightPower] " + (ok ? "OK " : "FAIL ") + message);
        }

        void DrawIpsTagParams(UwbRuntime runtime)
        {
            GUILayout.Space(18);
            GUILayout.Label("IPS 标签参数批量设置", _title);
            string wsUrl = runtime != null ? runtime.ExportConfig().wsUrl : _wsUrl;
            bool hasBase = UwbIpsTagParams.TryGetApiBase(wsUrl, out string apiBase);
            GUILayout.Label("对 UWB 服务器上所有标签（含离线，上线后生效）下发以下参数。服务器: " +
                            (hasBase ? apiBase : "未配置有效的 WS 地址"), _label);

            foreach (UwbIpsTagParams.Row row in UwbIpsTagParams.Table)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(row.label, _label, GUILayout.Width(150));
                GUILayout.Label(row.value, _label, GUILayout.Width(90));
                GUILayout.Label(row.field + (string.IsNullOrEmpty(row.note) ? "" : "（" + row.note + "）"), _label);
                GUILayout.EndHorizontal();
            }

            GUILayout.Space(6);
            GUI.enabled = !_ipsBusy;
            if (GUILayout.Button(_ipsBusy ? "批量设置中…" : "一键批量设置所有标签", _btn, GUILayout.Height(48)))
            {
                if (!hasBase)
                {
                    ShowAlert("批量设置失败", "未配置有效的 UWB 服务器 WS 地址");
                }
                else
                {
                    _ipsBusy = true;
                    _status = "正在批量设置标签参数…";
                    StartCoroutine(UwbIpsTagParams.BatchApply(apiBase, OnIpsBatchDone));
                }
            }
            GUI.enabled = true;
        }

        void OnIpsBatchDone(bool ok, string message)
        {
            _ipsBusy = false;
            _status = (ok ? "批量设置成功：" : "批量设置失败：") + message;
            ShowAlert(ok ? "批量设置成功" : "批量设置失败", message);
            Debug.Log("[UwbIpsTagParams] " + _status);
        }

        void ApplyPresetRegister(int index)
        {
            if (!ScoreCardTestDevicePresets.TryApply(index, out string error))
            {
                _status = error ?? "预注册失败";
                ShowAlert("预注册失败", _status);
                return;
            }

            _status = $"已应用{index + 1}号预注册，正在进入大厅…";
            _confirmClearRegister = false;
            Close();
            ScoreCardTestDevicePresets.RequestEnterHall();
        }

        void ResetAllSettings(UwbRuntime runtime)
        {
            _confirmResetAll = false;
            UwbConfigData defaults = UwbConfigFile.CreateBuiltInDefaults();
            bool saved;
            if (runtime != null)
            {
                runtime.ApplyConfig(defaults, restart: true);
                runtime.CorrectionGridVisible = defaults.drawCorrectionGrid;
                runtime.RawMarkerVisible = defaults.showRawPositionMarker;
                runtime.RecordJsonl = defaults.recordJsonl;
                saved = UwbConfigFile.Save(runtime.ExportConfigForDisk());
            }
            else
            {
                saved = UwbConfigFile.Save(defaults);
            }

            UwbDisplayFit.SetMode(UwbDisplayFitMode.Fixed1080);
            SetShowFps(false);
            PullFromRuntimeOrFile();
            _status = saved ? "已全部重置为出厂默认并保存" : "已重置，但写入 uwb_config.json 失败，见日志";
        }

        void ConfirmClearRegister()
        {
            _confirmClearRegister = false;
            _status = "已请求清除注册数据…";
            Close();
            ScoreCardTestDevicePresets.RequestClearRegisterAndReturnToLogin();
        }

        // 标签页按宽度自动分行，返回占用的总高度
        float DrawTopTabs(Rect area)
        {
            int tabCount = _tabLabels.Length;
            float gap = 4f;
            const float minTabW = 84f;
            int perRow = Mathf.Max(1, Mathf.FloorToInt((area.width + gap) / (minTabW + gap)));
            int rows = Mathf.CeilToInt(tabCount / (float)perRow);
            perRow = Mathf.CeilToInt(tabCount / (float)rows);
            float w = (area.width - gap * (perRow - 1)) / perRow;
            for (int i = 0; i < tabCount; i++)
            {
                int row = i / perRow;
                int col = i % perRow;
                Rect r = new Rect(area.x + col * (w + gap), area.y + row * (area.height + gap), w, area.height);
                GUIStyle style = _tabIdle;
                if (i < ModeCount && i == _appliedTab)
                    style = _tabApplied;
                else if (i == _editTab)
                    style = _tabEdit;

                string text = _tabLabels[i];
                if (i < ModeCount && i == _appliedTab)
                    text = "● " + text;

                if (GUI.Button(r, text, style))
                {
                    if (_editTab == i)
                        continue;

                    _editTab = i;
                    _scroll = Vector2.zero;
                    _confirmClearRegister = false;
                    _confirmResetAll = false;
                    if (i == SystemTabIndex)
                    {
                        _status = "";
                        LoadNightPowerUi();
                    }
                    else if (i == SimTabIndex)
                    {
                        _status = "仿真：选择日志后点底部「开始」";
                        RefreshSimFileList();
                    }
                    else if (i == TargetLightTabIndex)
                    {
                        _status = "";
                        _tlEdit = null;
                        _spawnSel = -1;
                    }
                    else if (i == TagTabIndex)
                    {
                        _status = "";
                    }
                    else
                        _status = "编辑: " + _modeLabels[i] + "（尚未应用）";
                }
            }

            return rows * area.height + (rows - 1) * gap;
        }

        void DrawSimContent()
        {
            GUILayout.Label("纠偏仿真", _title);
            GUILayout.Label(
                "只回放录制里的 UWB raw → 完整纠偏链路。不开射击/比分 Mock。点开始：清场→切比赛中画面→跑一次→自动关设置页。",
                _label);
            GUILayout.Label(
                "系统设置开启「记录 jsonl 日志」时，会新建分析日志 sessions/uwb_session_*.jsonl（含 raw+纠偏 pose），便于对比优化。",
                _label);
            GUILayout.Label("目录: " + GetRecordDir() + " 及 sessions/", _label);

            _simSpeed = LabeledField("回放速度（1=实时）", _simSpeed);

            if (string.IsNullOrEmpty(_simPath) || !File.Exists(_simPath))
                GUILayout.Label("未选择文件。", _label);
            else
                GUILayout.Label("已选: " + _simPath, _label);

            if (!string.IsNullOrEmpty(_simProbe))
                GUILayout.Label(_simProbe, _label);

            GUILayout.Space(8);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("刷新文件列表", _btn, GUILayout.Height(40)))
                RefreshSimFileList();
            GUILayout.EndHorizontal();

            if (_simFiles.Count == 0)
            {
                GUILayout.Label("暂无录制/会话文件。请先用真机跑一段生成 jsonl。", _label);
                return;
            }

            GUILayout.Label("点击选中文件（按修改时间新→旧）", _label);
            _simScroll = GUILayout.BeginScrollView(_simScroll, GUILayout.Height(260));
            for (int i = 0; i < _simFiles.Count; i++)
            {
                UwbRecordFileInfo f = _simFiles[i];
                string kind = f.fileName != null &&
                              f.fileName.StartsWith("uwb_session_", System.StringComparison.OrdinalIgnoreCase)
                    ? "session"
                    : "daily";
                string label =
                    $"[{kind}] {f.fileName}  ({f.sizeBytes / 1024f:0.#} KB)  {f.lastWrite:MM-dd HH:mm:ss}";
                GUIStyle style = i == _simFileIndex ? _selectedBtn : _btn;
                if (GUILayout.Button(label, style, GUILayout.Height(38)))
                {
                    _simFileIndex = i;
                    _simPath = f.path;
                    ProbeSimFile();
                    _status = "已选仿真文件，点底部「开始仿真」";
                }
            }

            GUILayout.EndScrollView();

            UwbRuntime runtime = FindRuntime();
            if (runtime != null)
            {
                GUILayout.Space(8);
                GUILayout.Label(
                    $"运行状态: mode={runtime.ActiveMode} accepted={runtime.AcceptedCount} tags={runtime.TrackedTags}",
                    _label);
            }
            else
            {
                GUILayout.Label("当前不在场馆画面：请进入带 UwbRuntime 的场景后再开始仿真。", _label);
            }
        }

        void RefreshSimFileList()
        {
            _simFiles = UwbRecordStore.ListAllSimFiles(GetRecordDir());
            _simFileIndex = -1;
            for (int i = 0; i < _simFiles.Count; i++)
            {
                if (!string.IsNullOrEmpty(_simPath) &&
                    string.Equals(_simFiles[i].path, _simPath, System.StringComparison.OrdinalIgnoreCase))
                {
                    _simFileIndex = i;
                    ProbeSimFile();
                    break;
                }
            }
        }

        void ProbeSimFile()
        {
            _simProbe = "";
            if (string.IsNullOrEmpty(_simPath) || !File.Exists(_simPath))
                return;

            if (UwbRecordStore.TryProbeTimeRange(_simPath, out double minT, out double maxT, out int lines))
            {
                _simProbe =
                    $"raw 帧约 {lines}，时长 {UwbRecordStore.FormatDuration(maxT - minT)}（t {minT:0.##}~{maxT:0.##}）";
            }
            else if (UwbReplayTransport.TryCountRawFrames(_simPath, out int n) && n > 0)
            {
                _simProbe = $"raw 帧 {n}";
            }
            else
            {
                _simProbe = "无法解析该文件中的 UWB raw";
            }
        }

        void StartSimulationOnce()
        {
            if (string.IsNullOrEmpty(_simPath) || !File.Exists(_simPath))
            {
                _status = "请先选择录制/会话 jsonl";
                return;
            }

            UwbRuntime runtime = FindRuntime();
            if (runtime == null)
            {
                _status = "请先进入场馆画面（需要 UwbRuntime）";
                return;
            }

            float speed = Mathf.Clamp(ParseFloat(_simSpeed, 1f), 0.1f, 8f);
            if (!runtime.StartSimulationOnce(_simPath, speed, out string error))
            {
                _status = error ?? "仿真启动失败";
                ShowAlert("仿真失败", _status);
                return;
            }

            string trace = runtime.SessionTracePath;
            _status = string.IsNullOrEmpty(trace)
                ? $"仿真已开始（×{speed:0.##}）"
                : $"仿真已开始（×{speed:0.##}）日志: {Path.GetFileName(trace)}";
            // 与 S4 开赛一致：收起赛前等待叠层，切到比赛中机位/顶栏
            UwbRosterHooks.EnterFightingView?.Invoke();
            Close();
        }

        string RecordLogLabel()
        {
            UwbRuntime rt = FindRuntime();
            bool on = rt != null ? rt.RecordJsonl : UwbConfigData.DefaultRecordJsonl;
            return on
                ? "日志: " + GetRecordDir() + "/uwb_yyyyMMdd.jsonl（系统设置可关）"
                : "日志: 未记录（系统设置可开启 jsonl 日志）";
        }

        string GetRecordDir()
        {
            UwbRuntime rt = FindRuntime();
            return rt != null ? rt.RecordDirectory : UwbRecordStore.DefaultDirectory;
        }

        void EnsureWindowRect()
        {
            // 1080p 下约 670×540；宽度内容自动换行，高度超出用滚动条
            float w = Mathf.Min(Mathf.Clamp(Screen.width * 0.35f, 560f, 780f), Screen.width - 32f);
            float h = Mathf.Min(Mathf.Clamp(Screen.height * 0.5f, 420f, 700f), Screen.height - 32f);
            if (!_hasWindowPos)
            {
                _windowRect = new Rect((Screen.width - w) * 0.5f, (Screen.height - h) * 0.5f, w, h);
                _hasWindowPos = true;
                return;
            }

            _windowRect.width = w;
            _windowRect.height = h;
            _windowRect.x = Mathf.Clamp(_windowRect.x, 0f, Mathf.Max(0f, Screen.width - w));
            _windowRect.y = Mathf.Clamp(_windowRect.y, 0f, Mathf.Max(0f, Screen.height - h));
        }

        void HandleWindowDragAndClose()
        {
            Event e = Event.current;
            if (e == null)
                return;

            Rect dragRect = new Rect(_windowRect.x, _windowRect.y, _windowRect.width - CloseWidth, TitleHeight);
            if (e.type == EventType.MouseDown && e.button == 0 && dragRect.Contains(e.mousePosition))
            {
                _dragging = true;
                _dragGrab = e.mousePosition - new Vector2(_windowRect.x, _windowRect.y);
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && _dragging && e.button == 0)
            {
                _windowRect.x = e.mousePosition.x - _dragGrab.x;
                _windowRect.y = e.mousePosition.y - _dragGrab.y;
                e.Use();
            }
            else if (e.type == EventType.MouseUp && e.button == 0)
            {
                _dragging = false;
            }
        }

        void HandleTapFromInput()
        {
            if (_visible)
                return;
            if (!Input.GetMouseButtonDown(0))
                return;

            float now = Time.unscaledTime;
            if (now - _lastTapTime > TapWindowSec)
                _tapCount = 0;
            _lastTapTime = now;
            _tapCount++;
            if (_tapCount < TapNeed)
                return;
            _tapCount = 0;
            // 连接失败弹窗挡住时也允许连点打开设置（部分 Player 上 IMGUI 按钮点不到）
            if (_alertVisible)
                _alertVisible = false;
            Open();
        }

        public void Open()
        {
            PullFromRuntimeOrFile();
            // 打开时定位到当前生效模式
            _editTab = _appliedTab;
            _visible = true;
            _scroll = Vector2.zero;
            _dragging = false;
            _hasWindowPos = false;
            _confirmClearRegister = false;
            _confirmResetAll = false;
            _status = FindRuntime() == null
                ? "当前在启动/注册页：可改连接配置并退出程序；Mock 需进入场馆画面后应用"
                : "";
        }

        public void Close()
        {
            _visible = false;
            _dragging = false;
        }

        void PullFromRuntimeOrFile()
        {
            UwbConfigData data = null;
            UwbRuntime runtime = FindRuntime();
            if (runtime != null)
                data = runtime.ExportConfig();
            if (data == null)
                data = UwbConfigFile.LoadOrNull() ?? new UwbConfigData();
            ApplyDataToUi(data);
        }

        void ApplyDataToUi(UwbConfigData d)
        {
            UwbSourceMode mode = UwbConfigFile.ParseMode(d.sourceMode, UwbSourceMode.LiveWs);
            _appliedTab = ModeToIndex(mode);
            _editTab = _appliedTab;
            _wsUrl = string.IsNullOrWhiteSpace(d.wsUrl)
                ? "ws://localhost:8080/api/v1/ws"
                : d.wsUrl;
            _mqttUrl = d.mqttBrokerUrl ?? "";
            _mqttTopic = d.mqttTopic ?? "";
            _mqttClientId = d.mqttClientId ?? "";
            _udpPort = d.udpListenPort.ToString();
            _udpLocal = d.udpLocalAddress ?? "";
            _mockCount = d.mockTagCount.ToString();
            _mockRosterMode = d.mockRosterCycle ? 1 : 0;
            _mockAreaX = d.mockAreaX.ToString("0.##");
            _mockAreaY = d.mockAreaY.ToString("0.##");
            _offsetX = d.offsetX.ToString("0.###");
            _offsetY = d.offsetY.ToString("0.###");
            _offsetZ = d.offsetZ.ToString("0.###");
            _yawDegrees = d.yawDegrees.ToString("0.###");
            _delayTotal = d.presentationDelaySec.ToString("0.##", CultureInfo.InvariantCulture);
            _delayLookahead = d.correctionLookaheadSec.ToString("0.##", CultureInfo.InvariantCulture);
        }

        string _replayShooter = "0";
        string _replayVictim = "0";

        void TriggerEndMatch()
        {
            if (ScoreCardBattleMockToggle.EndMatchAction == null)
            {
                _status = "比分牌 Mock 未就绪，无法结束比赛";
                return;
            }

            int.TryParse(_replayShooter, out int shooter);
            int.TryParse(_replayVictim, out int victim);
            ScoreCardBattleMockToggle.EndMatchAction(Mathf.Max(0, shooter), Mathf.Max(0, victim));
            _status = "已请求结束比赛并回顾最后击杀；点 × 关闭设置页观看效果";
        }

        void TriggerCaptainDeath(bool red)
        {
            string team = red ? "红" : "蓝";
            if (ScoreCardBattleMockToggle.KillCaptainAction == null)
            {
                _status = "比分牌 Mock 未就绪，无法触发" + team + "队长死亡";
                return;
            }

            ScoreCardBattleMockToggle.KillCaptainAction(red);
            _status = "已请求" + team + "队长死亡（需超队长模式 + Mock 运行中）；点 × 关闭设置页观看效果";
        }

        void SyncMockBattleModeIndexFromActive()
        {
            string active = string.IsNullOrEmpty(ScoreCardBattleMockToggle.ActiveModeType)
                ? ScoreCardGameMode.Score
                : ScoreCardBattleMockToggle.ActiveModeType;
            for (int i = 0; i < _mockBattleModeTypes.Length; i++)
            {
                if (_mockBattleModeTypes[i] == active)
                {
                    _mockBattleModeIndex = i;
                    return;
                }
            }
        }

        void ApplyAndSave()
        {
            if (IsSystemTab || IsSimTab)
                return;

            var data = BuildDataFromUi();
            data.sourceMode = _modeNames[Mathf.Clamp(_editTab, 0, ModeCount - 1)];

            // 切到 Mock 前先写入所选 modeType，保证启动时就按该模式发 S1/S4
            if (_editTab == 3)
            {
                string modeType = _mockBattleModeTypes[
                    Mathf.Clamp(_mockBattleModeIndex, 0, _mockBattleModeTypes.Length - 1)];
                ScoreCardBattleMockToggle.SetActiveModeType(modeType);
            }

            UwbRuntime runtime = FindRuntime();
            if (runtime == null)
            {
                // 无 Runtime 时只落盘连接参数；模式不写成 Mock
                var disk = CloneForDisk(data);
                UwbConfigFile.Save(disk);
                _appliedTab = _editTab;
                _status = "已保存连接配置；下次启动仍自动连 WS";
                return;
            }

            bool needRestart = runtime.NeedsPipelineRestart(data, applySourceMode: true);
            runtime.ApplyConfig(data, restart: needRestart, applySourceMode: true);
            _appliedTab = _editTab;

            // 写盘：Mock 不作为开机默认
            UwbConfigFile.Save(runtime.ExportConfigForDisk());
            if (!needRestart)
                _status = "已热更新对齐并保存（未重连）";
            else if (_editTab == 3)
                _status = "已切换到 " + _modeLabels[_appliedTab] + "（仅本次运行；重启后仍自动连 WS）";
            else
                _status = "已切换并保存: " + _modeLabels[_appliedTab];
        }

        void DrawOffsetPad()
        {
            GUILayout.Space(8);
            GUILayout.Label("偏移微调（点击即时生效，不重连）", _title);
            _offsetStep = LabeledField("步进（米）", _offsetStep);
            float step = Mathf.Max(0.01f, ParseFloat(_offsetStep, 0.1f));

            float btn = 38f;
            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("上 Z+", _btn, GUILayout.Width(btn * 1.4f), GUILayout.Height(btn)))
                NudgeOffset(0f, step);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("左 X-", _btn, GUILayout.Width(btn * 1.4f), GUILayout.Height(btn)))
                NudgeOffset(-step, 0f);
            GUILayout.Space(8);
            if (GUILayout.Button("右 X+", _btn, GUILayout.Width(btn * 1.4f), GUILayout.Height(btn)))
                NudgeOffset(step, 0f);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("下 Z-", _btn, GUILayout.Width(btn * 1.4f), GUILayout.Height(btn)))
                NudgeOffset(0f, -step);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }

        void NudgeOffset(float dx, float dz)
        {
            float x = ParseFloat(_offsetX, 0f) + dx;
            float y = ParseFloat(_offsetY, 0f);
            float z = ParseFloat(_offsetZ, 0f) + dz;
            _offsetX = x.ToString("0.###", CultureInfo.InvariantCulture);
            _offsetZ = z.ToString("0.###", CultureInfo.InvariantCulture);

            UwbRuntime runtime = FindRuntime();
            if (runtime == null)
            {
                _status = $"偏移 X={_offsetX} Z={_offsetZ}（当前无 Runtime，点应用写盘）";
                return;
            }

            float yaw = ParseFloat(_yawDegrees, -90f);
            runtime.ApplyAlignmentLive(x, y, z, yaw);
            UwbConfigFile.Save(runtime.ExportConfigForDisk());
            _status = $"偏移已热更新 X={_offsetX} Z={_offsetZ}";
        }

        static UwbConfigData CloneForDisk(UwbConfigData data)
        {
            if (data == null)
                return new UwbConfigData();
            string mode = data.sourceMode;
            if (string.Equals(mode, "Mock", System.StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "Replay", System.StringComparison.OrdinalIgnoreCase))
                mode = "LiveWs";
            data.sourceMode = mode;
            return data;
        }

        void DrawAlertIfNeeded()
        {
            if (!_alertVisible)
                return;
            EnsureStyles();
            float w = Mathf.Min(560f, Screen.width - 40f);
            float h = 280f;
            Rect box = new Rect((Screen.width - w) * 0.5f, (Screen.height - h) * 0.5f, w, h);
            FillRect(new Rect(0f, 0f, Screen.width, Screen.height), new Color(0f, 0f, 0f, 0.55f));
            FillRect(box, new Color(0.1f, 0.1f, 0.12f, 0.98f));

            float pad = 20f;
            float innerX = box.x + pad;
            float innerW = box.width - pad * 2f;
            GUI.Label(new Rect(innerX, box.y + 16f, innerW, 36f), _alertTitle, _title);
            GUI.Label(new Rect(innerX, box.y + 56f, innerW, 110f), _alertBody, _label);
            GUI.Label(
                new Rect(innerX, box.y + 168f, innerW, 28f),
                "也可在任意位置连点两下打开设置",
                _label);

            float btnY = box.yMax - 64f;
            float btnH = 48f;
            float gap = 12f;
            float btnW = (innerW - gap) * 0.5f;
            Rect openRect = new Rect(innerX, btnY, btnW, btnH);
            Rect closeRect = new Rect(innerX + btnW + gap, btnY, btnW, btnH);
            FillRect(openRect, new Color(0.2f, 0.35f, 0.55f, 1f));
            FillRect(closeRect, new Color(0.25f, 0.25f, 0.28f, 1f));
            if (GUI.Button(openRect, "打开设置", _btn))
            {
                _alertVisible = false;
                Open();
                _editTab = 0;
            }

            if (GUI.Button(closeRect, "关闭", _btn))
                _alertVisible = false;
        }

        UwbConfigData BuildDataFromUi()
        {
            return new UwbConfigData
            {
                enableUwb = true,
                sourceMode = _modeNames[Mathf.Clamp(_editTab, 0, ModeCount - 1)],
                wsUrl = (_wsUrl ?? "").Trim(),
                mqttBrokerUrl = (_mqttUrl ?? "").Trim(),
                mqttTopic = (_mqttTopic ?? "").Trim(),
                mqttClientId = (_mqttClientId ?? "").Trim(),
                udpListenPort = ParseInt(_udpPort, 9000),
                udpLocalAddress = (_udpLocal ?? "").Trim(),
                mockTagCount = ParseInt(_mockCount, 20),
                mockRosterCycle = _mockRosterMode == 1,
                mockAreaX = ParseFloat(_mockAreaX, 18f),
                mockAreaY = ParseFloat(_mockAreaY, 10f),
                mockMoveSpeed = 1.2f,
                mockIntervalSec = 0.1f,
                offsetX = ParseFloat(_offsetX, 0f),
                offsetY = ParseFloat(_offsetY, 0f),
                offsetZ = ParseFloat(_offsetZ, 0f),
                yawDegrees = ParseFloat(_yawDegrees, -90f),
                scaleX = 1f,
                scaleY = 1f,
                scaleZ = 1f,
                flattenHeight = true,
                presentationDelaySec = ParseFloat(_delayTotal, 2.5f),
                correctionLookaheadSec = ParseFloat(_delayLookahead, 2f)
            };
        }

        static UwbRuntime FindRuntime()
        {
            return Object.FindObjectOfType<UwbRuntime>();
        }

        static int ModeToIndex(UwbSourceMode mode)
        {
            switch (mode)
            {
                case UwbSourceMode.LiveWs: return 0;
                case UwbSourceMode.LiveMqtt: return 1;
                case UwbSourceMode.LiveUdp: return 2;
                case UwbSourceMode.Mock: return 3;
                default: return 0;
            }
        }

        static int ParseInt(string s, int fallback)
        {
            return int.TryParse(s, out int v) ? v : fallback;
        }

        static float ParseFloat(string s, float fallback)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ||
                   float.TryParse(s, out v)
                ? v
                : fallback;
        }

        float LabelColumnWidth => Mathf.Clamp(_windowRect.width * 0.34f, 150f, 260f);

        string LabeledField(string label, string value)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _label, GUILayout.Width(LabelColumnWidth));
            string next = GUILayout.TextField(value ?? "", _field);
            GUILayout.EndHorizontal();
            return next;
        }

        void DrawToggle(string label, ref bool value)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _label, GUILayout.Width(LabelColumnWidth));
            value = GUILayout.Toggle(value, value ? "开" : "关", _btn);
            GUILayout.EndHorizontal();
        }

        void EnsureStyles()
        {
            if (_stylesReady)
                return;
            int fs = Mathf.Clamp(Mathf.RoundToInt(Screen.height / 68f), 13, 24);

            _box = new GUIStyle(GUI.skin.box);
            _titleBar = new GUIStyle(GUI.skin.box);
            _contentBox = new GUIStyle(GUI.skin.box);
            _contentBox.padding = new RectOffset(8, 8, 8, 8);

            _label = new GUIStyle(GUI.skin.label)
            {
                fontSize = fs,
                wordWrap = true,
                normal = { textColor = Color.white }
            };
            _footerLabel = new GUIStyle(_label) { wordWrap = false, alignment = TextAnchor.MiddleRight };
            _title = new GUIStyle(GUI.skin.label)
            {
                fontSize = fs + 3,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                normal = { textColor = Color.white }
            };
            _field = new GUIStyle(GUI.skin.textField) { fontSize = fs };
            ApplySolidBackground(_field, new Color(0.18f, 0.18f, 0.2f, 1f));
            _field.normal.textColor = Color.white;
            _field.focused.textColor = Color.white;

            _btn = new GUIStyle(GUI.skin.button) { fontSize = fs };
            ApplySolidBackground(_btn, new Color(0.25f, 0.25f, 0.28f, 1f));
            _btn.hover.background = MakeTex(8, 8, new Color(0.32f, 0.32f, 0.36f, 1f));
            _btn.active.background = MakeTex(8, 8, new Color(0.38f, 0.38f, 0.42f, 1f));
            _btn.normal.textColor = Color.white;

            _tabIdle = new GUIStyle(GUI.skin.button)
            {
                fontSize = fs,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleCenter
            };
            ApplySolidBackground(_tabIdle, new Color(0.22f, 0.22f, 0.25f, 1f));
            _tabIdle.hover.background = MakeTex(8, 8, new Color(0.28f, 0.28f, 0.32f, 1f));
            _tabIdle.active.background = MakeTex(8, 8, new Color(0.32f, 0.32f, 0.36f, 1f));
            _tabIdle.normal.textColor = Color.white;

            _tabEdit = new GUIStyle(_tabIdle) { fontStyle = FontStyle.Bold };
            ApplySolidBackground(_tabEdit, new Color(0.18f, 0.36f, 0.55f, 1f));
            _tabEdit.hover.background = MakeTex(8, 8, new Color(0.22f, 0.42f, 0.62f, 1f));
            _tabEdit.normal.textColor = Color.white;

            _tabApplied = new GUIStyle(_tabIdle) { fontStyle = FontStyle.Bold };
            ApplySolidBackground(_tabApplied, new Color(0.12f, 0.48f, 0.28f, 1f));
            _tabApplied.hover.background = MakeTex(8, 8, new Color(0.16f, 0.55f, 0.32f, 1f));
            _tabApplied.normal.textColor = Color.white;

            _selectedBtn = new GUIStyle(_btn) { fontSize = fs, fontStyle = FontStyle.Bold };
            _selectedBtn.normal.textColor = new Color(0.4f, 1f, 0.6f);

            _closeBtn = new GUIStyle(_btn)
            {
                fontSize = fs + 8,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };
            _stylesReady = true;
        }

        void ApplySolidBackground(GUIStyle style, Color col)
        {
            Texture2D tex = MakeTex(8, 8, col);
            style.normal.background = tex;
            style.onNormal.background = tex;
            style.hover.background = tex;
            style.active.background = tex;
            style.focused.background = tex;
        }

        static void FillRect(Rect r, Color c)
        {
            Color prev = GUI.color;
            GUI.color = new Color(c.r, c.g, c.b, c.a * prev.a);
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = prev;
        }

        Texture2D MakeTex(int w, int h, Color col)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Point;
            var pixels = new Color[w * h];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = col;
            tex.SetPixels(pixels);
            tex.Apply(false, false);
            _ownedTextures.Add(tex);
            return tex;
        }
    }
}
