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

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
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
            CombatCue -= OnCombatCue;
            EventManager.Instance.RemoveEvent<ScoreCardCommand>(EventMsg.ScoreCardCommandEvent, OnCommand);
            if (Current == this)
                Current = null;
        }

        void Update()
        {
            double now = Time.timeAsDouble;
            while (m_Pending.Count > 0 && m_Pending.Peek().due <= now)
                Dispatch(m_Pending.Dequeue().cmd);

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
                case ScoreCardCombatCueType.TowerKill:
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

        void OnCommand(ScoreCardCommand cmd)
        {
            if (cmd == null || string.IsNullOrEmpty(cmd.subCode))
                return;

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
                    VenueCombatFxPlayer.Current?.ClearAllBuffs();
                    UwbLastKillRecorder.Clear();
                    if (VenueTargetLights.Current != null)
                        VenueTargetLights.Current.MatchEnding = false;
                }
                ApplyFullMatch(cmd, isRefresh);
                // 竞速靶场的开始横幅跟每位玩家的 TURN_BEGIN 走
                if (!isRefresh && !IsSpeedShooting)
                    UwbHighlightHost.EnsureOnHud()?.ShowMatchStart();
                return;
            }

            if (string.Equals(sub, ScoreCardSubCode.RangeUpdate, StringComparison.OrdinalIgnoreCase)
                || string.Equals(sub, ScoreCardSubCode.TurnEnd, StringComparison.OrdinalIgnoreCase))
            {
                MergeRangeData(cmd);
                return;
            }

            if (string.Equals(sub, ScoreCardSubCode.TurnBegin, StringComparison.OrdinalIgnoreCase))
            {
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
                UwbHighlightHost.EnsureOnHud()?.ShowMatchEnd();
                if (VenueTargetLights.Current != null)
                    VenueTargetLights.Current.MatchEnding = true;
                if (m_ReturnRoutine != null)
                {
                    StopCoroutine(m_ReturnRoutine);
                    UwbLastKillReplay.Cleanup();
                }

                m_ReturnRoutine = StartCoroutine(ReturnToPreMatchRoutine());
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
                VenueTargetLights.Current?.ApplyServerState(cmd.ToTargetLightStateEventData());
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

        const float ReturnToPreMatchDelaySeconds = 3.5f;
        Coroutine m_ReturnRoutine;

        // 当前版本不做双榜和离场引导页：比赛结束横幅播完后黑场淡出，直接回待开始页
        System.Collections.IEnumerator ReturnToPreMatchRoutine()
        {
            yield return new WaitForSecondsRealtime(ReturnToPreMatchDelaySeconds);
            yield return UwbLastKillReplay.Play();
            var host = UwbHighlightHost.EnsureOnHud();
            if (host != null)
                yield return host.FadeToBlack();
            UwbLastKillReplay.Cleanup();
            UwbHighlightHost.Current?.Clear();
            VenueCombatFxPlayer.Current?.ClearAllBuffs();
            // 回等待页后允许再次显示全部 UWB 标签，直到下一次收到玩家列表
            VenuePlayerSync.Current?.ClearMatchRoster();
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

            int shooterId = shoot.shooter != null ? shoot.shooter.ResolvePlayerId() : 0;
            int victimId = shoot.victim != null ? shoot.victim.ResolvePlayerId() : 0;
            bool kill = string.Equals(shoot.type, ScoreCardShootEventType.Kill, StringComparison.OrdinalIgnoreCase)
                        || (shoot.victim != null && shoot.victim.blood.HasValue && shoot.victim.blood.Value <= 0);
            if (kill)
                UwbLastKillRecorder.RecordKill(shooterId, victimId);
            else
                UwbLastKillRecorder.RecordHit(shooterId, victimId);
            Emit(kill ? ScoreCardCombatCueType.ShootKill : ScoreCardCombatCueType.ShootHit, shooterId, victimId, TeamOf(match, shooterId));
            if (kill)
                PushKillFeed(cmd, () =>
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
            Emit(ScoreCardCombatCueType.TowerKill, 0, victimId, TeamOf(match, victimId));
            PushKillFeed(cmd, () =>
            {
                var victim = ScoreCardPlayerMergeUtil.FindPlayer(match, victimId);
                if (victim != null)
                    UwbKillFeedHost.Current?.AddOneTowerKillInfo(victim);
            });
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
            Emit(ScoreCardCombatCueType.MultiKill, id, 0, TeamOf(match, id));
            PushKillFeed(cmd, () =>
            {
                var player = ScoreCardPlayerMergeUtil.FindPlayer(match, id);
                if (player == null)
                    return;
                UwbKillFeedHost.Current?.AddOneHighlightInfo(player, multi.comboCount);
                var victim = ScoreCardPlayerMergeUtil.FindPlayer(match, multi.ResolveVictim()?.ResolvePlayerId() ?? 0);
                UwbHighlightHost.EnsureOnHud()?.PlayCombo(multi.comboCount, player, victim);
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
            PushKillFeed(cmd, () =>
            {
                var player = ScoreCardPlayerMergeUtil.FindPlayer(match, id);
                if (player == null)
                    return;
                UwbKillFeedHost.Current?.AddOneHighlightInfo(player, 1);
                var victim = ScoreCardPlayerMergeUtil.FindPlayer(match, first.ResolveVictim()?.ResolvePlayerId() ?? 0);
                UwbHighlightHost.EnsureOnHud()?.PlayFirstBlood(player, victim);
            });
        }

        static void PushKillFeed(ScoreCardCommand cmd, Action push)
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

            float presentDelay = VenuePlayerSync.Current != null
                ? VenuePlayerSync.Current.interpolationDelay
                : DefaultDisplayBufferSec;
            // 迟到 2 秒只计网络/排队真实滞后，不含 UWB 对齐用的展示延迟（常见 2.5s）
            if (feed.ShouldDropLate(cmd != null ? cmd.serverTimestamp : 0, presentDelay))
                return;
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

        static void SyncCombatFromMatch(
            ScoreCardMatchData match,
            bool playHpFx = false,
            bool clearBodyFx = false)
        {
            if (match?.playerList == null)
                return;

            int reviveCdSec = match.reviveCd > 0 ? match.reviveCd : DefaultReviveCdSec;
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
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
                s_ViewBuf[i].SetColorOverride(null);
        }

        static readonly List<VenuePlayerView> s_ViewBuf = new List<VenuePlayerView>(64);

        static void AppendRosterPlayers(List<ScoreCardPlayer> source, List<VenueRosterEntry> dst)
        {
            if (source == null)
                return;
            for (int i = 0; i < source.Count; i++)
            {
                var p = source[i];
                if (p == null || p.id <= 0)
                    continue;
                // ScoreCard teamType 0=红 → venue 1；其余默认蓝 venue 0
                int venueTeam = string.Equals(p.teamType, "0", StringComparison.Ordinal) ? 1 : 0;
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
