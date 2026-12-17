using System;
using System.Collections.Generic;
using LetsPiu.Character;
using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.UI;
using UnityEngine;

namespace LetsPiu.UI.ScoreCardRuntime
{
    /// <summary>
    /// UWB 比分牌比赛数据运行时：订阅 ScoreCardCommandEvent，维护场次快照、写入 HUD，
    /// 并向 3D 层发出战斗演出提示。不负责切屏页面（单屏观战只留战斗态）。
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public class ScoreCardMatchRuntime : MonoBehaviour
    {
        const string HostName = "ScoreCardMatchRuntime_Host";
        const int DefaultReviveCdSec = 8;
        // 没有同步到位置回放时的展示缓冲（策划建议 300ms）
        const float DefaultDisplayBufferSec = 0.3f;

        public static ScoreCardMatchRuntime Current { get; private set; }

        public static event Action<ScoreCardCombatCue> CombatCue;

        /// <summary>死亡时刻起算的可复活时间戳（ms）。用于底部卡片 Ns可复活。</summary>
        static readonly Dictionary<int, long> s_ReviveReadyAtMs = new Dictionary<int, long>(64);

        struct Pending
        {
            public double due;
            public ScoreCardCommand cmd;
        }

        // 收到的消息先排队，到展示时刻再统一处理：血量、比分、击杀数、特效在同一帧更新，且与位置回放对齐
        readonly Queue<Pending> m_Pending = new Queue<Pending>(32);
        readonly Dictionary<int, int> m_MultiKillVictims = new Dictionary<int, int>(8);

        // 战况同步中：MQTT 断开或长时间无 ScoreCard 消息 → 冻结场上人物 + 「战况同步中」遮罩；
        // 重连后 m_AwaitSnapshot，先等 S4/REFRESH_DATA/BEGIN_PLAY（或阶段重置）再恢复，暂存的旧命中整批丢弃。
        const float SyncSilenceSec = 12f;
        const int HeldCap = 256;
        readonly Queue<ScoreCardCommand> m_HeldUntilSnapshot = new Queue<ScoreCardCommand>(64);
        bool m_Syncing;
        bool m_AwaitSnapshot;
        bool m_HasScoreCardTraffic;
        float m_LastScoreCardUnscaled = -999f;
        MqttConnector.MqttConnectState m_LastMqttState = MqttConnector.MqttConnectState.NotConnect;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            LetsPiu.Character.Uwb.UwbRosterHooks.CollectRoster =
                dst => CollectRosterPlayers(ScoreCardMatchDataHub.Current, dst);
            LetsPiu.Character.Uwb.UwbRosterHooks.ForceSyncLost = () => Current?.DebugForceSyncLost();
            LetsPiu.Character.Uwb.UwbRosterHooks.ClearSyncLost = () => Current?.DebugClearSyncLost();
            LetsPiu.Character.Uwb.UwbRosterHooks.SyncStatusText = () =>
            {
                var rt = Current;
                if (rt == null)
                    return "MatchRuntime 未就绪";
                return rt.IsSyncing
                    ? $"同步中 awaitSnapshot={rt.IsAwaitingSnapshot} held={rt.HeldUntilSnapshotCount}"
                    : "正常";
            };
            if (Current != null)
                return;
            var host = new GameObject(HostName);
            DontDestroyOnLoad(host);
            host.AddComponent<ScoreCardMatchRuntime>();
        }

        void Awake()
        {
            if (Current != null && Current != this)
            {
                Destroy(gameObject);
                return;
            }

            Current = this;
        }

        void OnEnable()
        {
            EventManager.Instance.AddEvent<ScoreCardCommand>(EventMsg.ScoreCardCommandEvent, OnCommand);
            CombatCue += OnCombatCue;
        }

        void OnDisable()
        {
            m_Pending.Clear();
            m_HeldUntilSnapshot.Clear();
            EndSyncing(hideOverlay: true);
            CombatCue -= OnCombatCue;
            EventManager.Instance.RemoveEvent<ScoreCardCommand>(EventMsg.ScoreCardCommandEvent, OnCommand);
            if (Current == this)
                Current = null;
        }

        void Update()
        {
            TickSyncState();

            double now = Time.timeAsDouble;
            // 等快照期间不派发延迟队列里的旧事件（进入同步时已清空；这里再防一手）
            if (!m_AwaitSnapshot)
            {
                while (m_Pending.Count > 0 && m_Pending.Peek().due <= now)
                    Dispatch(m_Pending.Dequeue().cmd);
            }

            var match = ScoreCardMatchDataHub.Current;
            // 倒计时 / 复活秒数按时间轴每帧刷新；MQTT 事件稀疏时否则会卡住。
            TickRemainSeconds(match);
            TickPlayerStatsHud(match);

            // S4 早于 VenuePlayerSync 就绪、或空 UWB 帧误清后，周期性补齐名册占位
            if (match != null && VenuePlayerSync.Current != null)
            {
                int expected = UwbHudData.ExpectedRoster;
                if (expected <= 0 || VenuePlayerSync.Current.PlayerCount < expected)
                    SyncVenueRosterFromMatch(match);
            }
        }

        static void OnCombatCue(ScoreCardCombatCue cue)
        {
            var fx = VenueCombatFxPlayer.Current;
            if (fx != null)
                fx.HandleCue(cue.type.ToString(), cue.actorId, cue.targetId, cue.teamType);
            PlayCombatSfx(cue.type);
        }

        static void PlayCombatSfx(ScoreCardCombatCueType type)
        {
            switch (type)
            {
                case ScoreCardCombatCueType.ShootHit:
                case ScoreCardCombatCueType.ShootKill:
                    UwbSfxPlayer.PlayShootAndHit();
                    break;
                case ScoreCardCombatCueType.TowerHit:
                case ScoreCardCombatCueType.TowerKill:
                case ScoreCardCombatCueType.RangeLightHit:
                case ScoreCardCombatCueType.RangeLightKill:
                    UwbSfxPlayer.Play(UwbSfxPlayer.Id.Au04Hit);
                    break;
                case ScoreCardCombatCueType.Revive:
                    UwbSfxPlayer.PlayRevive();
                    break;
                case ScoreCardCombatCueType.BuffRed:
                case ScoreCardCombatCueType.BuffBlue:
                    UwbSfxPlayer.PlayBuff();
                    break;
                case ScoreCardCombatCueType.MultiKill:
                    UwbSfxPlayer.PlayHighlight();
                    break;
            }
        }

        /// <summary>设置页/调试：强制进入「战况同步中」，之后需快照（或点解除）才恢复。</summary>
        public void DebugForceSyncLost()
        {
            EnterSyncing("debug");
        }

        /// <summary>设置页/调试：丢弃暂存并解除同步遮罩（不模拟服务端快照）。</summary>
        public void DebugClearSyncLost()
        {
            m_HeldUntilSnapshot.Clear();
            m_AwaitSnapshot = false;
            EndSyncing(hideOverlay: true);
            m_LastScoreCardUnscaled = Time.unscaledTime;
        }

        public bool IsSyncing => m_Syncing;
        public bool IsAwaitingSnapshot => m_AwaitSnapshot;
        public int HeldUntilSnapshotCount => m_HeldUntilSnapshot.Count;

        void TickSyncState()
        {
            // Mock 数据是本机注入的，没有真实断流；只允许设置页手动触发
            var uwb = LetsPiu.Character.Uwb.UwbRuntime.Current;
            if (uwb != null && uwb.ActiveMode == LetsPiu.Character.Uwb.UwbSourceMode.Mock)
            {
                m_LastScoreCardUnscaled = Time.unscaledTime;
                return;
            }

            var mqtt = MqttConnector.Instance;
            if (mqtt != null)
            {
                var state = mqtt.GetConnectState();
                if (state != m_LastMqttState)
                {
                    if (state == MqttConnector.MqttConnectState.Disconnected
                        && m_LastMqttState == MqttConnector.MqttConnectState.Connected)
                        EnterSyncing("mqtt-disconnect");
                    // 重连成功仍保持同步中，直到快照；仅确保 Await 标志
                    if (state == MqttConnector.MqttConnectState.Connected
                        && m_Syncing)
                        m_AwaitSnapshot = true;
                    m_LastMqttState = state;
                }
            }

            if (m_Syncing || !m_HasScoreCardTraffic)
                return;

            // 比赛进行中长时间无 ScoreCard 消息：也视为数据中断（MQTT 假连、静默断流）
            if (!UwbHudData.IsPreMatchWait
                && Time.unscaledTime - m_LastScoreCardUnscaled >= SyncSilenceSec)
                EnterSyncing("silence");
        }

        void EnterSyncing(string reason)
        {
            if (!m_Syncing)
                Debug.Log($"[ScoreCardMatchRuntime] 进入战况同步中 reason={reason}");
            m_Syncing = true;
            m_AwaitSnapshot = true;
            m_Pending.Clear();
            // 已暂存的继续攒着，等快照时一并丢掉
            if (VenuePlayerSync.Current != null)
                VenuePlayerSync.Current.FreezePresentation = true;
            var overlay = UwbSyncOverlay.EnsureOnHud();
            overlay?.SetVisible(true);
        }

        void EndSyncing(bool hideOverlay)
        {
            if (m_Syncing)
                Debug.Log("[ScoreCardMatchRuntime] 解除战况同步中");
            m_Syncing = false;
            m_AwaitSnapshot = false;
            m_HeldUntilSnapshot.Clear();
            if (VenuePlayerSync.Current != null)
                VenuePlayerSync.Current.FreezePresentation = false;
            if (hideOverlay)
                UwbSyncOverlay.Current?.SetVisible(false);
        }

        static bool IsSyncResolvingSnapshot(string sub)
        {
            if (string.IsNullOrEmpty(sub))
                return false;
            if (string.Equals(sub, ScoreCardSubCode.S4, StringComparison.OrdinalIgnoreCase)
                || string.Equals(sub, ScoreCardSubCode.BeginPlay, StringComparison.OrdinalIgnoreCase)
                || string.Equals(sub, ScoreCardSubCode.RefreshData, StringComparison.OrdinalIgnoreCase)
                || string.Equals(sub, ScoreCardSubCode.EndPlay, StringComparison.OrdinalIgnoreCase)
                || string.Equals(sub, ScoreCardSubCode.S5_1, StringComparison.OrdinalIgnoreCase))
                return true;
            if (UwbPreMatchWaitPanel.IsPreMatchSubCode(sub)
                || UwbPreMatchWaitPanel.IsLeavePreMatchSubCode(sub))
                return true;
            // S5～S8 比赛结束阶段
            return sub.Length >= 2 && (sub[0] == 'S' || sub[0] == 's') && sub[1] >= '5' && sub[1] <= '8';
        }

        void OnCommand(ScoreCardCommand cmd)
        {
            if (cmd == null || string.IsNullOrEmpty(cmd.subCode))
                return;

            m_LastScoreCardUnscaled = Time.unscaledTime;
            m_HasScoreCardTraffic = true;

            // 重连后先等完整快照：期间战斗事件只暂存，拿到快照后整批丢弃（旧命中不补播）
            if (m_AwaitSnapshot)
            {
                if (IsSyncResolvingSnapshot(cmd.subCode))
                {
                    m_Pending.Clear();
                    m_HeldUntilSnapshot.Clear();
                    m_AwaitSnapshot = false;
                    // 快照尽快落地，不再叠播放延迟
                    m_Pending.Enqueue(new Pending { due = Time.timeAsDouble, cmd = cmd });
                    // 待开始页等不走本类 ApplyFullMatch 的阶段消息：立刻解除遮罩
                    if (UwbPreMatchWaitPanel.IsPreMatchSubCode(cmd.subCode)
                        || UwbPreMatchWaitPanel.IsLeavePreMatchSubCode(cmd.subCode))
                        EndSyncing(hideOverlay: true);
                }
                else
                {
                    m_HeldUntilSnapshot.Enqueue(cmd);
                    if (m_HeldUntilSnapshot.Count > HeldCap)
                        m_HeldUntilSnapshot.Dequeue();
                }
                return;
            }

            // 与位置回放用同一个延迟（含纠偏带来的额外延迟），事件和人物位置才对得上
            var sync = VenuePlayerSync.Current;
            float delay = sync != null ? sync.interpolationDelay : DefaultDisplayBufferSec;
            m_Pending.Enqueue(new Pending { due = Time.timeAsDouble + Mathf.Max(0f, delay), cmd = cmd });
        }

        void Dispatch(ScoreCardCommand cmd)
        {
            // 服务端对首杀、连杀、BUFF 夺取会先发一条给语音播报用的 NOTICE，再发带完整数据的 EVENT；
            // 数据与特效只认 EVENT，两条都处理会把同一件事触发两次
            if (string.Equals(cmd.category, ScoreCardCommandCategory.Notice, StringComparison.OrdinalIgnoreCase))
            {
                // COMBO_HIT 只有 NOTICE 一条，没有对应的 EVENT
                if (string.Equals(cmd.subCode, ScoreCardSubCode.ComboHit, StringComparison.OrdinalIgnoreCase))
                {
                    var combo = cmd.ToComboHitEventData();
                    if (combo != null)
                        UwbHighlightHost.EnsureOnHud()?.ShowComboTip(combo.mainPlayer?.ResolveDisplayName(), combo.comboCount);
                }
                else if (string.Equals(cmd.subCode, ScoreCardSubCode.MultiKill, StringComparison.OrdinalIgnoreCase))
                {
                    RememberMultiKillVictim(cmd);
                }
                // 竞速靶场开枪只有 NOTICE；和 RANGE_HIT 一样只用到 mainPlayer
                else if (IsSpeedShooting
                         && string.Equals(cmd.subCode, ScoreCardSubCode.RangeShoot, StringComparison.OrdinalIgnoreCase))
                {
                    int shooterId = cmd.ToRangeHitEventData()?.mainPlayer?.ResolvePlayerId() ?? 0;
                    var match = ScoreCardMatchDataHub.Current;
                    if (shooterId > 0)
                    {
                        VenueCombatFxPlayer.Current?.QueueRangeShot(shooterId, TeamOf(match, shooterId) == 1);
                        UwbSfxPlayer.Play(UwbSfxPlayer.Id.Au03Shoot);
                    }
                }
                return;
            }

            string sub = cmd.subCode;
            // 新一局准备或开始：取消还没执行的「离场回待开始页」
            if (m_ReturnRoutine != null
                && (UwbPreMatchWaitPanel.IsPreMatchSubCode(sub) || UwbPreMatchWaitPanel.IsLeavePreMatchSubCode(sub)))
            {
                StopCoroutine(m_ReturnRoutine);
                m_ReturnRoutine = null;
                UwbHighlightHost.Current?.CancelFade();
                UwbLastKillReplay.Cleanup();
            }

            if (string.Equals(sub, ScoreCardSubCode.S4, StringComparison.OrdinalIgnoreCase)
                || string.Equals(sub, ScoreCardSubCode.BeginPlay, StringComparison.OrdinalIgnoreCase)
                || string.Equals(sub, ScoreCardSubCode.RefreshData, StringComparison.OrdinalIgnoreCase))
            {
                // 新一局开始：上一局的持续 BUFF 特效不带过来
                bool isRefresh = string.Equals(sub, ScoreCardSubCode.RefreshData, StringComparison.OrdinalIgnoreCase);
                if (!isRefresh)
                {
                    m_MultiKillVictims.Clear();
                    StopTurnReplay();
                    VenueCombatFxPlayer.Current?.ClearAllBuffs();
                    UwbLastKillRecorder.Clear();
                    if (VenueTargetLights.Current != null)
                        VenueTargetLights.Current.MatchEnding = false;
                }
                ApplyFullMatch(cmd, isRefresh);
                // 竞速靶场的开始横幅跟每位玩家的 TURN_BEGIN 走
                if (!isRefresh && !IsSpeedShooting)
                    UwbHighlightHost.EnsureOnHud()?.ShowMatchStart();
                EndSyncing(hideOverlay: true);
                return;
            }

            if (string.Equals(sub, ScoreCardSubCode.RangeUpdate, StringComparison.OrdinalIgnoreCase)
                || string.Equals(sub, ScoreCardSubCode.TurnEnd, StringComparison.OrdinalIgnoreCase))
            {
                bool turnEnd = string.Equals(sub, ScoreCardSubCode.TurnEnd, StringComparison.OrdinalIgnoreCase);
                // TURN_END 不带 currentPlayerId，合并后会清零，所以先取出刚结束的是谁
                int endedId = turnEnd ? ScoreCardMatchDataHub.Current?.rangeCurrentPlayerId ?? 0 : 0;
                MergeRangeData(cmd);
                if (turnEnd && IsSpeedShooting)
                    StartTurnReplay(endedId);
                return;
            }

            if (string.Equals(sub, ScoreCardSubCode.TurnBegin, StringComparison.OrdinalIgnoreCase))
            {
                // 每位玩家上场时清掉上一位的回顾记录，上一位的回顾若还没播完直接结束
                StopTurnReplay();
                UwbLastKillRecorder.ClearRange();
                MergeRangeData(cmd);
                if (IsSpeedShooting)
                    UwbHighlightHost.EnsureOnHud()?.ShowMatchStart();
                return;
            }

            // S5～S8 对 UWB 都是比赛结束：仍在战斗中且还没开始收尾时才触发，已在收尾或已回待开始页就忽略
            bool isLateStage = sub.Length >= 2 && (sub[0] == 'S' || sub[0] == 's') && sub[1] >= '5' && sub[1] <= '8';
            if (string.Equals(sub, ScoreCardSubCode.EndPlay, StringComparison.OrdinalIgnoreCase)
                || string.Equals(sub, ScoreCardSubCode.S5_1, StringComparison.OrdinalIgnoreCase)
                || (isLateStage && m_ReturnRoutine == null && !UwbHudData.IsPreMatchWait))
            {
                // 竞速靶场最后一位玩家的回顾还在播时，比赛结束横幅等它播完再出
                if (m_TurnReplay == null)
                    UwbHighlightHost.EnsureOnHud()?.ShowMatchEnd();
                // 比赛不一定打满时间：玩家全灭等提前结束时，各模式顶栏倒计时也要停下
                UwbModeTopBarHost.Current?.NotifyMatchEnded();
                if (VenueTargetLights.Current != null)
                    VenueTargetLights.Current.MatchEnding = true;
                if (m_ReturnRoutine != null)
                {
                    StopCoroutine(m_ReturnRoutine);
                    UwbLastKillReplay.Cleanup();
                }

                m_ReturnRoutine = StartCoroutine(ReturnToPreMatchRoutine());
                EndSyncing(hideOverlay: true);
                return;
            }

            if (string.Equals(sub, ScoreCardSubCode.LastSeconds, StringComparison.OrdinalIgnoreCase)
                || string.Equals(sub, ScoreCardSubCode.Last30s, StringComparison.OrdinalIgnoreCase))
            {
                var last = cmd.ToLastSecondsEventData();
                int seconds = last != null && last.seconds > 0
                    ? last.seconds
                    : (string.Equals(sub, ScoreCardSubCode.Last30s, StringComparison.OrdinalIgnoreCase) ? 30 : 0);
                if (seconds == 30)
                    UwbHighlightHost.EnsureOnHud()?.ShowLast30s();
                return;
            }

            if (string.Equals(sub, ScoreCardSubCode.Shoot, StringComparison.OrdinalIgnoreCase))
            {
                ApplyShoot(cmd);
                return;
            }

            if (string.Equals(sub, ScoreCardSubCode.PlayerRevive, StringComparison.OrdinalIgnoreCase))
            {
                ApplyRevive(cmd);
                return;
            }

            if (string.Equals(sub, ScoreCardSubCode.TowerKill, StringComparison.OrdinalIgnoreCase))
            {
                ApplyTowerKill(cmd);
                return;
            }

            if (string.Equals(sub, ScoreCardSubCode.MultiKill, StringComparison.OrdinalIgnoreCase))
            {
                ApplyMultiKill(cmd);
                return;
            }

            if (string.Equals(sub, ScoreCardSubCode.FirstBlood, StringComparison.OrdinalIgnoreCase))
            {
                ApplyFirstBlood(cmd);
                return;
            }

            if (string.Equals(sub, ScoreCardSubCode.TargetLightState, StringComparison.OrdinalIgnoreCase))
            {
                var lightState = cmd.ToTargetLightStateEventData();
                var lights = VenueTargetLights.Current;
                // 竞速靶被打灭：玩家朝这盏灯开枪，子弹飞到再碎
                float flight = -1f;
                if (lights != null && lightState != null && lightState.type == ScoreCardTargetLightType.RangeTarget
                    && lightState.lightState == 0 && lights.TryGetLightPosition(lightState.shortCode, out Vector3 lightPos))
                {
                    var rangeFx = VenueCombatFxPlayer.Current;
                    // 记下最后一次打灭的靶灯，比赛结束回顾用；打灭靶灯时的射击者就是待定的开枪者
                    if (rangeFx != null)
                        UwbLastKillRecorder.RecordRangeShot(rangeFx.PendingRangeShooter, lightState.shortCode, lightPos);
                    flight = rangeFx != null ? rangeFx.ResolveRangeShot(lightPos) : -1f;
                }
                if (flight > 0f)
                    StartCoroutine(ApplyLightStateLater(lightState, flight));
                else
                    lights?.ApplyServerState(lightState);
                return;
            }

            if (string.Equals(sub, ScoreCardSubCode.RedBuffCaptured, StringComparison.OrdinalIgnoreCase))
            {
                ApplyBuffCaptured(cmd, isRed: true);
                return;
            }

            if (string.Equals(sub, ScoreCardSubCode.BlueBuffCaptured, StringComparison.OrdinalIgnoreCase))
            {
                ApplyBuffCaptured(cmd, isRed: false);
            }
        }

        System.Collections.IEnumerator ApplyLightStateLater(ScoreCardTargetLightStateEventData d, float delay)
        {
            yield return new WaitForSeconds(delay);
            UwbSfxPlayer.Play(UwbSfxPlayer.Id.Au04Hit);
            VenueTargetLights.Current?.ApplyServerState(d);
        }

        // 竞速靶场每位玩家结束后的回顾：打灭最后一盏靶灯，或被靶灯击杀
        const float TurnReplayDelaySeconds = 1f;
        Coroutine m_TurnReplay;

        void StartTurnReplay(int endedId)
        {
            var match = ScoreCardMatchDataHub.Current;
            var player = endedId > 0 ? ScoreCardPlayerMergeUtil.FindPlayer(match, endedId) : null;
            if (player == null)
                return;
            // 结束原因：1 清场成功 2 超时 3 阵亡 4 弹尽 5 主动退出 6 弃权
            int reason = player.endReason ?? 0;
            int kind = reason == 3 ? 2 : (reason == 1 || reason == 2 || reason == 4 ? 1 : 0);
            if (kind == 0)
                return;
            StopTurnReplay();
            m_TurnReplay = StartCoroutine(TurnReplayRoutine(kind));
        }

        System.Collections.IEnumerator TurnReplayRoutine(int kind)
        {
            // 让最后一次命中或倒地的演出先播完，再切运镜
            yield return new WaitForSecondsRealtime(TurnReplayDelaySeconds);
            yield return kind == 2 ? UwbLastKillReplay.PlayLightKill() : UwbLastKillReplay.PlayRangeHit();
            UwbLastKillReplay.Cleanup();
            m_TurnReplay = null;
        }

        void StopTurnReplay()
        {
            if (m_TurnReplay == null)
                return;
            StopCoroutine(m_TurnReplay);
            m_TurnReplay = null;
            UwbLastKillReplay.Cleanup();
        }

        const float ReturnToPreMatchDelaySeconds = 3.5f;
        Coroutine m_ReturnRoutine;

        // 当前版本不做双榜和离场引导页：比赛结束横幅播完后黑场淡出，直接回待开始页
        System.Collections.IEnumerator ReturnToPreMatchRoutine()
        {
            if (m_TurnReplay != null)
            {
                while (m_TurnReplay != null)
                    yield return null;
                UwbHighlightHost.EnsureOnHud()?.ShowMatchEnd();
            }

            yield return new WaitForSecondsRealtime(ReturnToPreMatchDelaySeconds);
            // 竞速靶场每位玩家结束时都已播过自己的回顾，场次结束不再播
            if (!IsSpeedShooting)
                yield return UwbLastKillReplay.Play();
            // 有最后击杀时这段声音原来在回顾结尾；竞速靶场没有玩家互击，回顾不会播，切回等待页仍要有声音
            UwbSfxPlayer.PlayReplayEnd();
            var host = UwbHighlightHost.EnsureOnHud();
            if (host != null)
                yield return host.FadeToBlack();
            UwbLastKillReplay.Cleanup();
            UwbHighlightHost.Current?.Clear();
            VenueCombatFxPlayer.Current?.ClearAllBuffs();
            // 回等待页后允许再次显示全部 UWB 标签，直到下一次收到玩家列表
            VenuePlayerSync.Current?.ClearMatchRoster();
            // 回到赛前等待：顶栏倒计时恢复默认（显示本场总时长）
            UwbModeTopBarHost.Current?.NotifyReturnToPreMatch();
            UwbPreMatchWaitPanel.OpenIfNeeded();
            if (host != null)
                yield return host.FadeFromBlack();
            m_ReturnRoutine = null;
        }

        // 竞速靶场回合数据（RANGE_UPDATE / TURN_BEGIN / TURN_END）：合并进场次快照，顶栏据此显示挑战中玩家与计时
        static void MergeRangeData(ScoreCardCommand cmd)
        {
            var match = ScoreCardMatchDataHub.Current;
            if (match == null)
                return;
            var rangeData = cmd.ToTurnEventData()?.rangeData
                ?? ScoreCardDataNormalizer.ParseCommandData(cmd.data)?.rangeData;
            if (rangeData == null || !ScoreCardDataNormalizer.MergeRangeData(match, rangeData))
                return;
            ScoreCardMatchDataHub.Publish(match);
        }

        static bool IsSpeedShooting =>
            ScoreCardModeRegistry.Current.modeType == ScoreCardGameMode.SpeedShooting;

        void ApplyFullMatch(ScoreCardCommand cmd, bool isRefresh)
        {
            var match = cmd.ToMatchData();
            if (match == null)
                return;

            match.SyncTeamListAliases();
            ScoreCardMatchDataHub.Publish(match);
            // 回血只靠 REFRESH_DATA 里血量比本地上一次高来判断；S4/BEGIN_PLAY 是新一局重置，只同步不播。
            // 复活（血量从 0 回升）仍只认 PLAYER_REVIVE，NotifyHp 会排除
            SyncCombatFromMatch(match, playHpFx: isRefresh, clearBodyFx: true);
            SyncHudFromMatch(match);
        }

        void ApplyShoot(ScoreCardCommand cmd)
        {
            var match = ScoreCardMatchDataHub.Current;
            if (match == null)
                return;

            var shoot = cmd.ToShootEventData();
            if (shoot == null || !ScoreCardPlayerMergeUtil.ApplyShootEvent(match, shoot))
                return;

            ScoreCardMatchDataHub.Publish(match);
            SyncCombatFromMatch(match, playHpFx: false);
            SyncHudFromMatch(match);

            int victimId = shoot.victim != null ? shoot.victim.ResolvePlayerId() : 0;
            bool kill = string.Equals(shoot.type, ScoreCardShootEventType.Kill, StringComparison.OrdinalIgnoreCase)
                        || (shoot.victim != null && shoot.victim.blood.HasValue && shoot.victim.blood.Value <= 0);

            // 防御靶灯击中：只发 TowerHit（大炮转向+开火）；致死时服务端还会再发 TOWER_KILL 负责倒地与击杀条
            if (shoot.IsTargetLightHit)
            {
                if (shoot.IsDefenseLightHit && victimId > 0)
                {
                    // PlayTowerShot 按「受害者队伍」反推对侧炮：优先用 light.teamType 推断受害者队，避免名册缺 teamType
                    // light 0=红防御 → 打蓝(venue0)；light 1=蓝防御 → 打红(venue1)
                    int victimVenue = TeamOf(match, victimId);
                    if (shoot.light != null && shoot.light.teamType.HasValue)
                        victimVenue = shoot.light.teamType.Value == 0 ? 0 : 1;
                    Emit(ScoreCardCombatCueType.TowerHit, 0, victimId, victimVenue);
                }
                else if (shoot.light?.type == ScoreCardTargetLightType.RangeTarget && victimId > 0)
                {
                    // 被靶灯击杀：记下这盏灯和玩家倒下的位置，这位玩家结束时回顾用
                    if (kill && VenueTargetLights.Current != null
                        && VenueTargetLights.Current.TryGetLightPosition(shoot.light.shortCode, out Vector3 killerLightPos))
                        UwbLastKillRecorder.RecordLightKill(shoot.light.shortCode, killerLightPos, victimId);
                    // 倒地、变灰跟血量走，SyncCombatFromMatch 已同步；这里补受击与死亡特效
                    Emit(kill ? ScoreCardCombatCueType.RangeLightKill : ScoreCardCombatCueType.RangeLightHit,
                        shoot.light.shortCode, victimId, TeamOf(match, victimId));
                }

                return;
            }

            int shooterId = shoot.shooter != null ? shoot.shooter.ResolvePlayerId() : 0;
            if (kill)
                UwbLastKillRecorder.RecordKill(shooterId, victimId);
            else
                UwbLastKillRecorder.RecordHit(shooterId, victimId);
            Emit(kill ? ScoreCardCombatCueType.ShootKill : ScoreCardCombatCueType.ShootHit, shooterId, victimId, TeamOf(match, shooterId));
            if (kill)
                PushKillFeed(() =>
                {
                    var killer = ScoreCardPlayerMergeUtil.FindPlayer(match, shooterId);
                    var death = ScoreCardPlayerMergeUtil.FindPlayer(match, victimId);
                    if (killer != null && death != null)
                        UwbKillFeedHost.Current?.AddOneKillInfo(killer, death);
                });
        }

        void ApplyRevive(ScoreCardCommand cmd)
        {
            var match = ScoreCardMatchDataHub.Current;
            if (match == null)
                return;

            var revive = cmd.ToReviveEventData();
            if (revive == null || !ScoreCardPlayerMergeUtil.ApplyReviveEvent(match, revive))
                return;

            ScoreCardMatchDataHub.Publish(match);
            // 血量同步不播回血；复活演出只走下面的 Revive cue
            SyncCombatFromMatch(match, playHpFx: false);
            SyncHudFromMatch(match);

            int id = revive.player != null ? revive.player.ResolvePlayerId() : 0;
            Emit(ScoreCardCombatCueType.Revive, id, 0, TeamOf(match, id));
        }

        void ApplyTowerKill(ScoreCardCommand cmd)
        {
            var match = ScoreCardMatchDataHub.Current;
            if (match == null)
                return;

            var tower = cmd.ToTowerKillEventData();
            if (tower == null || !ScoreCardPlayerMergeUtil.ApplyTowerKillEvent(match, tower))
                return;

            ScoreCardMatchDataHub.Publish(match);
            SyncCombatFromMatch(match, playHpFx: false);
            SyncHudFromMatch(match);

            int victimId = tower.victim != null ? tower.victim.ResolvePlayerId() : 0;
            int victimVenue = TeamOf(match, victimId);
            if (tower.light != null && tower.light.teamType.HasValue)
                victimVenue = tower.light.teamType.Value == 0 ? 0 : 1;
            Emit(ScoreCardCombatCueType.TowerKill, 0, victimId, victimVenue);
            PushKillFeed(() =>
            {
                var victim = ScoreCardPlayerMergeUtil.FindPlayer(match, victimId);
                if (victim != null)
                    UwbKillFeedHost.Current?.AddOneTowerKillInfo(victim);
            });
        }

        void RememberMultiKillVictim(ScoreCardCommand cmd)
        {
            var notice = cmd.ToMultiKillEventData();
            int shooterId = notice?.ResolveShooter()?.ResolvePlayerId() ?? 0;
            int victimId = notice?.ResolveVictim()?.ResolvePlayerId() ?? 0;
            if (shooterId > 0 && victimId > 0)
                m_MultiKillVictims[shooterId] = victimId;
        }

        void ApplyMultiKill(ScoreCardCommand cmd)
        {
            var match = ScoreCardMatchDataHub.Current;
            if (match == null)
                return;

            var multi = cmd.ToMultiKillEventData();
            if (multi == null || !ScoreCardPlayerMergeUtil.ApplyMultiKillEvent(match, multi))
                return;

            ScoreCardMatchDataHub.Publish(match);
            SyncHudFromMatch(match);

            var shooter = multi.ResolveShooter();
            int id = shooter != null ? shooter.ResolvePlayerId() : 0;
            // EVENT 只带连杀者，被击杀者在前一条 NOTICE 的 subPlayer 里，取之前记下的
            int victimId = multi.ResolveVictim()?.ResolvePlayerId() ?? 0;
            if (victimId <= 0 && m_MultiKillVictims.TryGetValue(id, out int noticeVictimId))
                victimId = noticeVictimId;
            m_MultiKillVictims.Remove(id);
            Emit(ScoreCardCombatCueType.MultiKill, id, 0, TeamOf(match, id));
            PushKillFeed(() =>
            {
                var player = ScoreCardPlayerMergeUtil.FindPlayer(match, id);
                if (player == null)
                    return;
                UwbKillFeedHost.Current?.AddOneHighlightInfo(player, multi.comboCount);
                var victim = ScoreCardPlayerMergeUtil.FindPlayer(match, victimId);
                UwbHighlightHost.EnsureOnHud()?.PlayCombo(multi.comboCount, player, victim);
                UnityEngine.Object.FindObjectOfType<UwbGameHudPanel>(true)
                    ?.TryPlayCardExtraScore(id, multi.comboCount, multi.extraScore);
            });
        }

        void ApplyFirstBlood(ScoreCardCommand cmd)
        {
            var match = ScoreCardMatchDataHub.Current;
            if (match == null)
                return;

            var first = cmd.ToFirstBloodEventData();
            if (first == null)
                return;

            ScoreCardPlayerMergeUtil.ApplyFirstBloodEvent(match, first);
            ScoreCardMatchDataHub.Publish(match);
            SyncHudFromMatch(match);

            var killer = first.ResolveKiller();
            int id = killer != null ? killer.ResolvePlayerId() : 0;
            Emit(ScoreCardCombatCueType.MultiKill, id, 0, TeamOf(match, id));
            PushKillFeed(() =>
            {
                var player = ScoreCardPlayerMergeUtil.FindPlayer(match, id);
                if (player == null)
                    return;
                UwbKillFeedHost.Current?.AddOneHighlightInfo(player, 1);
                var victim = ScoreCardPlayerMergeUtil.FindPlayer(match, first.ResolveVictim()?.ResolvePlayerId() ?? 0);
                UwbHighlightHost.EnsureOnHud()?.PlayFirstBlood(player, victim);
            });
        }

        static void PushKillFeed(Action push)
        {
            if (push == null)
                return;

            // 赛前可能把击杀条 SetActive(false) 清掉了 Current；开战推条前再确保一次
            var feed = UwbKillFeedHost.Current;
            if (feed == null)
            {
                var hud = UnityEngine.Object.FindObjectOfType<UwbGameHudPanel>(true);
                if (hud != null)
                    feed = UwbKillFeedHost.EnsureOn(hud.transform);
            }

            if (feed == null)
                return;

            if (!feed.gameObject.activeSelf)
                feed.SetVisibleForFighting(true);

            // 击杀条按消息到达顺序展示，不做「迟到丢弃」（历史击杀也要按序补上）
            push();
        }

        void ApplyBuffCaptured(ScoreCardCommand cmd, bool isRed)
        {
            var match = ScoreCardMatchDataHub.Current;
            if (match == null)
                return;

            var buff = cmd.ToBuffCapturedEventData();
            if (buff == null || !ScoreCardPlayerMergeUtil.ApplyBuffCapturedEvent(match, buff))
                return;

            var capturer = buff.ResolveCapturer();
            int id = capturer != null ? capturer.ResolvePlayerId() : 0;
            // 事件里可能没有带 buffList，本地补上以便标牌与重连恢复
            EnsurePlayerBuffList(match, id, isRed);

            ScoreCardMatchDataHub.Publish(match);
            SyncCombatFromMatch(match, playHpFx: false);
            SyncHudFromMatch(match);

            // venueTeam：1=红 0=蓝
            Emit(isRed ? ScoreCardCombatCueType.BuffRed : ScoreCardCombatCueType.BuffBlue, id, 0, isRed ? 1 : 0);

            // 全屏横幅（与首杀同款）+ 标牌旁局部飘字
            var displayPlayer = ScoreCardPlayerMergeUtil.FindPlayer(match, id);
            if (displayPlayer != null)
                UwbHighlightHost.EnsureOnHud()?.ShowBuffCaptured(displayPlayer, isRed);
            var hud = UnityEngine.Object.FindObjectOfType<UwbGameHudPanel>(true);
            hud?.TryShowBuffGainTip(id, isRed);
        }

        static void EnsurePlayerBuffList(ScoreCardMatchData match, int playerId, bool isRed)
        {
            if (match?.playerList == null)
                return;
            string keep = isRed ? ScoreCardPlayerBuffType.RedBuff : ScoreCardPlayerBuffType.BlueBuff;
            for (int i = 0; i < match.playerList.Count; i++)
            {
                var p = match.playerList[i];
                if (p == null)
                    continue;
                if (p.id == playerId && p.blood > 0)
                {
                    if (p.buffList == null)
                        p.buffList = new List<string>(1);
                    else
                        p.buffList.Clear();
                    p.buffList.Add(keep);
                    continue;
                }

                if (p.buffList == null || p.buffList.Count == 0)
                    continue;
                // 同色互斥：其他人丢掉同色；异色保留（红蓝可并存于不同人）
                for (int j = p.buffList.Count - 1; j >= 0; j--)
                {
                    if (string.Equals(p.buffList[j], keep, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(p.buffList[j], isRed ? ScoreCardPlayerBuffType.Red : ScoreCardPlayerBuffType.Blue, StringComparison.OrdinalIgnoreCase))
                        p.buffList.RemoveAt(j);
                }
            }
        }

        static float s_NextCombatSampleLog;

        // 排查血条不跟着变：每 2 秒打一次前 3 个玩家的血量、初始血量，以及场上小人实际显示的血量
        static void LogCombatSyncSample(ScoreCardMatchData match)
        {
            if (Time.unscaledTime < s_NextCombatSampleLog)
                return;
            s_NextCombatSampleLog = Time.unscaledTime + 2f;

            var sb = new System.Text.StringBuilder("[CombatSync] mode=").Append(ScoreCardModeRegistry.Current.modeType);
            int shown = 0;
            for (int i = 0; i < match.playerList.Count && shown < 3; i++)
            {
                var p = match.playerList[i];
                if (p == null || p.id <= 0)
                    continue;
                shown++;
                sb.Append($" | id={p.id} blood={p.blood} initBlood={p.initBlood}");
                bool has = ScoreCardCombatState.TryGet(p.id, out var prev);
                sb.Append($" state={(has ? prev.hp + "/" + prev.maxHp : "none")}");
                var sync = VenuePlayerSync.Current;
                if (sync != null)
                {
                    var views = new List<VenuePlayerView>(4);
                    sync.CollectViews(views);
                    for (int v = 0; v < views.Count; v++)
                    {
                        if (views[v] != null && views[v].Id == p.id)
                        {
                            sb.Append($" view={views[v].Hp}/{views[v].MaxHp}");
                            break;
                        }
                    }
                }
            }

            Debug.Log(sb.ToString());
        }

        static void SyncCombatFromMatch(
            ScoreCardMatchData match,
            bool playHpFx = false,
            bool clearBodyFx = false)
        {
            if (match?.playerList == null)
                return;

            int reviveCdSec = match.reviveCd > 0 ? match.reviveCd : DefaultReviveCdSec;
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            LogCombatSyncSample(match);
            var fx = VenueCombatFxPlayer.Current;
            for (int i = 0; i < match.playerList.Count; i++)
            {
                var p = match.playerList[i];
                if (p == null || p.id <= 0)
                    continue;
                int maxHp = p.initBlood > 0 ? p.initBlood : 100;
                bool wasDead = ScoreCardCombatState.TryGet(p.id, out var prev) && prev.hp <= 0;
                if (playHpFx)
                    fx?.NotifyHp(p.id, p.blood);
                else
                    fx?.SeedHp(p.id, p.blood);
                if (clearBodyFx && p.blood > 0)
                    fx?.ClearBodyCombatFx(p.id);
                if (p.blood <= 0 && p.buffList != null && p.buffList.Count > 0)
                    p.buffList.Clear();
                bool hasRed = p.blood > 0 && ScoreCardPlayerBuffType.HasRed(p.buffList);
                bool hasBlue = p.blood > 0 && ScoreCardPlayerBuffType.HasBlue(p.buffList);
                if (p.blood <= 0 || (!hasRed && !hasBlue))
                    fx?.ClearBuff(p.id);
                else if (hasRed)
                    fx?.RestoreBuff(p.id, true);
                else
                    fx?.RestoreBuff(p.id, false);
                ScoreCardCombatState.Set(p.id, p.blood, maxHp, p.armor, hasRed, hasBlue);

                if (p.blood <= 0)
                {
                    // 新死亡：按 reviveCd 起算底部「Ns可复活」
                    if (!wasDead || !s_ReviveReadyAtMs.ContainsKey(p.id))
                        s_ReviveReadyAtMs[p.id] = nowMs + reviveCdSec * 1000L;
                }
                else
                {
                    s_ReviveReadyAtMs.Remove(p.id);
                }
            }
        }

        static void SyncHudFromMatch(ScoreCardMatchData match)
        {
            if (match == null)
                return;

            UwbHudData.UseMock = false;
            ScoreCardModeSync.TryApplyFromMatch(match);

            var redList = match.team1List ?? match.redTeamList;
            var blueList = match.team2List ?? match.blueTeamList;
            UwbHudData.RedEliminated = CountDead(redList);
            UwbHudData.BlueEliminated = CountDead(blueList);

            // 歼灭 / 生化等顶栏口径是存活人数，先用同一套数字槽位显示
            if (ScoreCardModeRegistry.Current.topMetric == ScoreCardTopMetric.Survive)
            {
                UwbHudData.RedScore = CountAlive(redList);
                UwbHudData.BlueScore = CountAlive(blueList);
            }
            else
            {
                UwbHudData.RedScore = match.TryGetTeamScore(0, out int redScore) ? redScore : 0;
                UwbHudData.BlueScore = match.TryGetTeamScore(1, out int blueScore) ? blueScore : 0;
            }

            TickRemainSeconds(match);
            TickPlayerStatsHud(match);
            SyncVenueRosterFromMatch(match);
        }

        static readonly List<VenueRosterEntry> s_RosterBuf = new List<VenueRosterEntry>(64);

        /// <summary>
        /// 无 UWB 定位时也按名册在出生点生成/保留小人，底栏卡片才有数据源。
        /// 名册为空时放开全部标签；名册非空时只保留名单内小人。
        /// </summary>
        static void SyncVenueRosterFromMatch(ScoreCardMatchData match)
        {
            var sync = VenuePlayerSync.Current;
            if (sync == null)
                return;
            if (match == null)
            {
                sync.ClearMatchRoster();
                return;
            }

            match.SyncTeamListAliases();
            s_RosterBuf.Clear();
            AppendRosterPlayers(match.playerList, s_RosterBuf);
            if (s_RosterBuf.Count == 0)
            {
                AppendRosterPlayers(match.team1List ?? match.redTeamList, s_RosterBuf);
                AppendRosterPlayers(match.team2List ?? match.blueTeamList, s_RosterBuf);
                AppendRosterPlayers(match.team3List ?? match.greenTeamList, s_RosterBuf);
                AppendRosterPlayers(match.team4List ?? match.yellowTeamList, s_RosterBuf);
                AppendRosterPlayers(match.team5List ?? match.purpleTeamList, s_RosterBuf);
            }

            if (s_RosterBuf.Count == 0)
            {
                sync.ClearMatchRoster();
                return;
            }

            if (UwbHudData.ExpectedRoster != s_RosterBuf.Count)
                UwbHudData.NotifyNewMatchRoster(s_RosterBuf.Count);

            sync.SyncRosterPlayers(s_RosterBuf);
            ApplyAllianceTeamColors(sync, match);
        }

        /// <summary>S1/S2 等路径：按 Hub 里当前场次同步名册（无玩家则放开全部标签）。</summary>
        public static void SyncVenueRosterFromHub()
        {
            SyncVenueRosterFromMatch(ScoreCardMatchDataHub.Current);
        }

        static bool s_AllianceTinted;

        // 联盟对战：3D 小人按 teamType 显示 5 队颜色；离开联盟后清掉
        static void ApplyAllianceTeamColors(VenuePlayerSync sync, ScoreCardMatchData match)
        {
            bool alliance = ScoreCardModeRegistry.Current.modeType == ScoreCardGameMode.Alliance;
            if (alliance)
            {
                s_AllianceTinted = true;
                for (int i = 0; i < s_RosterBuf.Count; i++)
                {
                    int id = s_RosterBuf[i].id;
                    var p = ScoreCardPlayerMergeUtil.FindPlayer(match, id);
                    if (p == null || !int.TryParse(p.teamType, out int team))
                        continue;
                    sync.SetPlayerColorOverride(id, ScoreCardCommon.AllianceTeamUtil.TeamColor(team));
                }

                return;
            }

            if (!s_AllianceTinted)
                return;
            s_AllianceTinted = false;
            s_ViewBuf.Clear();
            sync.CollectViews(s_ViewBuf);
            for (int i = 0; i < s_ViewBuf.Count; i++)
            {
                VenuePlayerView view = s_ViewBuf[i];
                if (view == null)
                    continue;
                view.SetColorOverride(null);
                // 离开联盟时按编号均分二元队别，避免底栏仍按「红8/蓝32」排布
                view.SetIdentity(view.DisplayName, view.Id % 2);
            }

            LetsPiu.Character.Uwb.UwbRuntime.Current?.NormalizeMockTagTeamsEven();
        }

        static readonly List<VenuePlayerView> s_ViewBuf = new List<VenuePlayerView>(64);

        /// <summary>当前场次名册里的全部玩家（playerList，没有则按各队列表合并），设置页的标签绑定表用。</summary>
        public static void CollectRosterPlayers(ScoreCardMatchData match, List<ScoreCardPlayer> dst)
        {
            dst.Clear();
            if (match == null)
                return;
            match.SyncTeamListAliases();
            AddPlayers(match.playerList, dst);
            if (dst.Count > 0)
                return;
            AddPlayers(match.team1List ?? match.redTeamList, dst);
            AddPlayers(match.team2List ?? match.blueTeamList, dst);
            AddPlayers(match.team3List ?? match.greenTeamList, dst);
            AddPlayers(match.team4List ?? match.yellowTeamList, dst);
            AddPlayers(match.team5List ?? match.purpleTeamList, dst);
        }

        static void AddPlayers(List<ScoreCardPlayer> source, List<ScoreCardPlayer> dst)
        {
            if (source == null)
                return;
            for (int i = 0; i < source.Count; i++)
            {
                if (source[i] != null && source[i].id > 0)
                    dst.Add(source[i]);
            }
        }

        static void AppendRosterPlayers(List<ScoreCardPlayer> source, List<VenueRosterEntry> dst)
        {
            if (source == null)
                return;
            bool alliance = ScoreCardModeRegistry.Current.modeType == ScoreCardGameMode.Alliance;
            for (int i = 0; i < source.Count; i++)
            {
                var p = source[i];
                if (p == null || p.id <= 0)
                    continue;
                // 两队模式：ScoreCard teamType 0=红 → venue 1，1=蓝 → venue 0。
                // 联盟 2~5 队：绝不能把 teamType≠0 全打成蓝（否则红 8 / 蓝 32），
                // 场馆二元队别按编号均分；多队颜色交给 ApplyAllianceTeamColors。
                int venueTeam = alliance
                    ? (p.id % 2)
                    : (string.Equals(p.teamType, "0", StringComparison.Ordinal) ? 1 : 0);
                // 大逃杀全员混战都算红队，不管服务端 teamType 给的是几
                if (ScoreCardModeRegistry.Current.modeType == ScoreCardGameMode.BattleRoyale)
                    venueTeam = 1;
                if (!string.IsNullOrWhiteSpace(p.uwbCode))
                    LetsPiu.Character.Uwb.UwbRuntime.Current?.TagRegistry.Bind(p.uwbCode, p.id, venueTeam, p.customerName);
                dst.Add(new VenueRosterEntry
                {
                    id = p.id,
                    name = p.customerName,
                    venueTeam = venueTeam,
                    hp = p.blood,
                    maxHp = p.initBlood > 0 ? p.initBlood : 100,
                });
            }
        }

        static void TickRemainSeconds(ScoreCardMatchData match)
        {
            if (match == null)
                return;

            int durationMin = match.matchDuration > 0 ? match.matchDuration : match.time;
            if (durationMin > 0)
                UwbHudData.MatchDurationSeconds = durationMin * 60f;

            // 赛前只展示总时长，不开倒计时
            if (UwbHudData.IsPreMatchWait)
            {
                if (durationMin > 0)
                    UwbHudData.RemainSeconds = UwbHudData.MatchDurationSeconds;
                return;
            }

            if (durationMin <= 0 || match.startTime <= 0)
                return;

            long endMs = match.startTime + durationMin * 60L * 1000L;
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            UwbHudData.RemainSeconds = Mathf.Max(0f, (endMs - nowMs) / 1000f);
        }

        static void TickPlayerStatsHud(ScoreCardMatchData match)
        {
            if (match?.playerList == null)
                return;

            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            for (int i = 0; i < match.playerList.Count; i++)
            {
                var p = match.playerList[i];
                if (p == null || p.id <= 0)
                    continue;

                int reviveSec = -1;
                if (p.blood <= 0 && s_ReviveReadyAtMs.TryGetValue(p.id, out long readyAt))
                    reviveSec = Mathf.Max(0, (int)Math.Ceiling((readyAt - nowMs) / 1000.0));

                UwbHudData.SetStats(p.id, p.killNum, p.beKillNum, reviveSec);
            }
        }

        static int CountDead(System.Collections.Generic.List<ScoreCardPlayer> list)
        {
            if (list == null)
                return 0;
            int n = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && list[i].blood <= 0)
                    n++;
            }

            return n;
        }

        static int CountAlive(System.Collections.Generic.List<ScoreCardPlayer> list)
        {
            if (list == null)
                return 0;
            int n = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && list[i].blood > 0)
                    n++;
            }

            return n;
        }

        /// <summary>返回场馆队色：0=蓝，1=红（ScoreCard teamType 0=红 1=蓝，需反转）。</summary>
        static int TeamOf(ScoreCardMatchData match, int playerId)
        {
            if (ScoreCardModeRegistry.Current.modeType == ScoreCardGameMode.BattleRoyale)
                return 1;
            var p = ScoreCardPlayerMergeUtil.FindPlayer(match, playerId);
            if (p == null)
                return 0;
            return string.Equals(p.teamType, "0", StringComparison.Ordinal) ? 1 : 0;
        }

        static void Emit(ScoreCardCombatCueType type, int actorId, int targetId, int teamType)
        {
            CombatCue?.Invoke(new ScoreCardCombatCue(type, actorId, targetId, teamType));
        }
    }
}
