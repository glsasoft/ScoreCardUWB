using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Cysharp.Threading.Tasks;
using LetsPiu.Character;
using LetsPiu.Character.Uwb;
using LetsPiu.Common.Network.Model.ScoreCard;
using UnityEngine;
using Random = UnityEngine.Random;

namespace LetsPiu.UI.ScoreCardRuntime
{
    /// <summary>
    /// 积分模式战斗 Mock：5 分钟一场循环；高频互打全员掉血；约每分钟 1～2 人死→回出生点→复活。
    /// </summary>
    public class ScoreCardScoreModeMock : MonoBehaviour, IScoreCardModeMock
    {
        const float HomeRadiusM = 2.2f;
        const float HomeTimeoutSec = 25f;
        const float ReviveCdSec = 8f;
        /// <summary>每场正式开打前的赛前等待秒数（叠层 UI + 地图标注）。</summary>
        const float PreMatchWaitSec = 15f;
        const int MatchDurationMin = 5;
        const int MaxHp = 100;
        const string HeadImgUrl =
            "https://qmlz-smallprograme-1305354732.cos.ap-shanghai.myqcloud.com/qmlz-customer/游客.png";
        const string LogTag = "ScoreCardScoreModeMock";

        public static ScoreCardScoreModeMock Current { get; private set; }

        public string ModeType => ScoreCardGameMode.Score;
        public string DisplayName => "积分模式";
        public bool IsRunning => _running;

        public static bool Enabled => Current != null && Current._running;

        [SerializeField] float hitIntervalSec = 0.5f;
        [SerializeField] float firstKillDelaySec = 40f;
        [SerializeField] float killIntervalSec = 50f;
        [SerializeField] int killsPerWave = 1;
        /// <summary>每隔该秒数：红、蓝防御塔各攻击一次。</summary>
        [SerializeField] float towerIntervalSec = 4f;
        /// <summary>开打后多久第一次红蓝各打一炮（不含赛前等待）。</summary>
        [SerializeField] float towerFirstDelaySec = 4f;
        [SerializeField] float buffFirstDelaySec = 15f;
        [SerializeField] float buffIntervalSec = 25f;
        [SerializeField] int buffHealPerSec = 5;
        [SerializeField] int hitDamageMin = 6;
        [SerializeField] int hitDamageMax = 14;
        /// <summary>低血量权重倍率：残血越容易被集火，避免全员均匀掉血后一起死。</summary>
        [SerializeField] float lowHpFocusPower = 2.2f;

        bool _running;
        CancellationTokenSource _cts;
        readonly List<VenuePlayerView> _views = new List<VenuePlayerView>(32);
        readonly Dictionary<int, int> _blood = new Dictionary<int, int>(32);
        readonly HashSet<int> _armor = new HashSet<int>();
        readonly Dictionary<int, int> _kills = new Dictionary<int, int>(32);
        readonly Dictionary<int, int> _deaths = new Dictionary<int, int>(32);
        readonly HashSet<int> _busy = new HashSet<int>();
        // 玩家 → 持有的 BUFF（true 红 / false 蓝），死亡与新一局清空
        readonly Dictionary<int, bool> _buffHolders = new Dictionary<int, bool>(8);
        readonly List<int> _healScratch = new List<int>(8);
        bool _firstBloodSent;
        bool _nextBuffRed = true;
        readonly List<int> _red = new List<int>(16);
        readonly List<int> _blue = new List<int>(16);
        // 大逃杀：全员同队（都在红队）。_red/_blue 只作内部对战分组，下发数据时合并成一队
        readonly List<int> _allPlayers = new List<int>(48);

        static bool BattleRoyale => ActiveModeType() == ScoreCardGameMode.BattleRoyale;
        int _redScore;
        int _blueScore;
        int _hitCursor;
        long _matchStartMs;
        CancellationTokenSource _loopCts;
        /// <summary>本局专用：开新局时取消，避免上一局未完成的击杀→复活把 PLAYER_REVIVE 打进新局。</summary>
        CancellationTokenSource _matchCts;

        void Awake()
        {
            if (Current != null && Current != this)
            {
                Destroy(this);
                return;
            }

            Current = this;
            // 覆盖场景里旧序列化的 100/12，保证验收频次
            towerIntervalSec = 4f;
            towerFirstDelaySec = 4f;
            ScoreCardBattleMockToggle.KillCaptainAction = KillCaptain;
            ScoreCardBattleMockToggle.EndMatchAction = EndMatchWithLastKill;
            UwbRosterHooks.PushMockRefreshSnapshot = PushScoreSnapshot;
        }

        void OnDestroy()
        {
            StopMock();
            if (Current == this)
            {
                Current = null;
                ScoreCardBattleMockToggle.KillCaptainAction = null;
                ScoreCardBattleMockToggle.EndMatchAction = null;
                UwbRosterHooks.PushMockRefreshSnapshot = null;
            }
        }

        public void StartMock()
        {
            if (_running)
                return;
            _running = true;
            _cts = new CancellationTokenSource();
            _loopCts = _cts;
            RunLoop(_cts.Token).Forget();
        }

        public void StopMock()
        {
            _running = false;
            CancelMatchTasks();
            if (_cts != null)
            {
                _cts.Cancel();
                _cts.Dispose();
                _cts = null;
            }
            _loopCts = null;
        }

        CancellationToken MatchToken =>
            _matchCts != null ? _matchCts.Token
            : (_loopCts != null ? _loopCts.Token : CancellationToken.None);

        void BeginMatchToken(CancellationToken parent)
        {
            CancelMatchTasks();
            _matchCts = CancellationTokenSource.CreateLinkedTokenSource(parent);
        }

        void CancelMatchTasks()
        {
            if (_matchCts == null)
                return;
            try
            {
                _matchCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            _matchCts.Dispose();
            _matchCts = null;
        }

        async UniTaskVoid RunLoop(CancellationToken ct)
        {
            try
            {
                await BeginMatchAsync(ct);
                float nextHit = 0f;
                // 先让人走出出生点进场，再开始击杀波
                float nextKill = firstKillDelaySec;
                float nextTower = towerFirstDelaySec;
                float nextScorePush = 1.5f;
                float nextBuff = buffFirstDelaySec;
                float nextHeal = 1f;
                float t = 0f;

                while (!ct.IsCancellationRequested)
                {
                    float dt = 0.05f;
                    await UniTask.Delay(TimeSpan.FromSeconds(dt), cancellationToken: ct);
                    t += dt;

                    CollectLiveTeams();
                    if (_red.Count == 0 || _blue.Count == 0)
                        continue;

                    long elapsedMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - _matchStartMs;
                    if (elapsedMs >= MatchDurationMin * 60L * 1000L)
                    {
                        await BeginMatchAsync(ct);
                        t = 0f;
                        nextHit = 0f;
                        nextKill = firstKillDelaySec;
                        nextTower = towerFirstDelaySec;
                        nextScorePush = 1.5f;
                        nextBuff = buffFirstDelaySec;
                        nextHeal = 1f;
                        continue;
                    }

                    if (t >= nextHit)
                    {
                        FireScatteredHits();
                        nextHit = t + hitIntervalSec;
                    }

                    if (t >= nextKill)
                    {
                        int n = killsPerWave;
                        // 约每分钟 1 人，偶尔 2 人
                        if (Random.value < 0.25f)
                            n = 2;
                        for (int i = 0; i < n; i++)
                            TryStartKillWave(MatchToken);
                        nextKill = t + killIntervalSec;
                    }

                    if (t >= nextTower)
                    {
                        // 红防御打蓝队、蓝防御打红队，各一次
                        TryDefenseAttack(victimIsRed: false, MatchToken);
                        TryDefenseAttack(victimIsRed: true, MatchToken);
                        nextTower = t + towerIntervalSec;
                    }

                    if (t >= nextBuff)
                    {
                        TryCaptureBuff();
                        nextBuff = t + buffIntervalSec;
                    }

                    if (t >= nextHeal)
                    {
                        HealBlueBuffHolders();
                        nextHeal = t + 1f;
                    }

                    // HIT 不改 match 总分，需定期 RefreshData 才能驱动顶栏/比分条
                    if (t >= nextScorePush)
                    {
                        PushScoreSnapshot();
                        nextScorePush = t + 1.5f;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[{LogTag}] " + e.Message);
            }
        }

        async UniTask BeginMatchAsync(CancellationToken ct)
        {
            // 先掐断上一局还在跑的击杀/炮杀→复活，再清状态开新局
            BeginMatchToken(ct);

            // 人数由设置面板决定：固定手填，或 10→20→40 循环
            int roster = UwbMockBattleHooks.TakeMatchPlayerCount != null
                ? UwbMockBattleHooks.TakeMatchPlayerCount()
                : 20;
            // 人数一确定就让 HUD 切到对应档位，不等定位 Mock 重建玩家
            UwbHudData.NotifyNewMatchRoster(roster);
            UwbMockBattleHooks.SetMockPlayerCount?.Invoke(roster);
            // 人数未变时 SetMockPlayerCount 只均分队别、不重建；再等一帧让 CollectViews 读到新 team
            await UniTask.Yield(cancellationToken: ct);

            // 等定位 Mock 重建出双方真人（CollectLiveTeams 在空场时会灌假名单并返回 false）
            for (int i = 0; i < 50 && !ct.IsCancellationRequested; i++)
            {
                if (CollectLiveTeams()
                    && Mathf.Abs(_red.Count + _blue.Count - roster) <= 2
                    && Mathf.Abs(_red.Count - _blue.Count) <= 2)
                    break;
                // 仍一边倒：再均分一次（联盟刚切过来、名册同步又写脏了）
                if (i == 10 || i == 25)
                    UwbRuntime.Current?.NormalizeMockTagTeamsEven();
                await UniTask.Delay(100, cancellationToken: ct);
            }

            UwbMockBattleHooks.ResetAllToTeamSpawns?.Invoke();
            await UniTask.Delay(150, cancellationToken: ct);

            _redScore = 0;
            _blueScore = 0;
            _blood.Clear();
            _armor.Clear();
            _kills.Clear();
            _deaths.Clear();
            _busy.Clear();
            _buffHolders.Clear();
            _firstBloodSent = false;
            CollectLiveTeams();
            for (int i = 0; i < _red.Count; i++)
                _blood[_red[i]] = MaxHp;
            for (int i = 0; i < _blue.Count; i++)
                _blood[_blue[i]] = MaxHp;
            // 每隔两人给一层护甲，挨第一下命中时先扣护甲、不扣血
            foreach (int id in _blood.Keys)
            {
                if (id % 3 == 0)
                    _armor.Add(id);
            }

            // 赛前等待：走独立面板（与真实 S1～S2 投屏一致）
            UwbHudData.RedScore = 0;
            UwbHudData.BlueScore = 0;
            UwbHudData.RedEliminated = 0;
            UwbHudData.BlueEliminated = 0;
            UwbHudData.MatchDurationSeconds = MatchDurationMin * 60f;
            UwbHudData.RemainSeconds = UwbHudData.MatchDurationSeconds;
            // S1 也带 modeType，与真服投屏一致，赛前就能切到对应模式顶栏
            _matchStartMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Fire(ScoreCardMockMqtt.BuildPage(
                ScoreCardSubCode.S1, BuildBaseData(aliveAll: true, playStatus: 0), withServerTimestamp: true));
            Debug.Log(
                $"[{LogTag}] pre-match wait {PreMatchWaitSec:0}s roster={roster} mode={ActiveModeType()}");
            await UniTask.Delay(System.TimeSpan.FromSeconds(PreMatchWaitSec), cancellationToken: ct);

            _matchStartMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Fire(ScoreCardMockMqtt.BuildPage(
                ScoreCardSubCode.S4, BuildBaseData(aliveAll: true, playStatus: 1), withServerTimestamp: true));
            Debug.Log(
                $"[{LogTag}] match begin {MatchDurationMin}min roster={roster} " +
                $"players={_red.Count}+{_blue.Count} score=0/0 mode={ActiveModeType()}");
        }

        void PushScoreSnapshot()
        {
            // REFRESH_DATA 在 ScoreCardUnity 里是 EVENT（非切屏），只有 S4 是 PAGE
            Fire(ScoreCardMockMqtt.BuildEvent(
                ScoreCardSubCode.RefreshData, BuildBaseData(aliveAll: false, playStatus: 1)));
        }

        void AddTeamScore(bool redTeam, int delta)
        {
            if (delta == 0)
                return;
            if (redTeam)
                _redScore = Mathf.Max(0, _redScore + delta);
            else
                _blueScore = Mathf.Max(0, _blueScore + delta);
        }

        void FireScatteredHits()
        {
            // 仅敌对互打；优先集火残血，少数先死，避免全员平均掉血后一起倒。
            int pairs = Mathf.Clamp(1 + (_red.Count + _blue.Count) / 12, 1, 3);
            var ct = MatchToken;
            for (int p = 0; p < pairs; p++)
            {
                if (!TryPickFightPair(out int shooter, out int victim, out bool shooterIsRed))
                    return;

                if (_busy.Contains(victim) || BloodOf(victim) <= 0)
                    continue;

                if (_armor.Remove(victim))
                {
                    Fire(ScoreCardMockMqtt.BuildEvent(
                        ScoreCardSubCode.Shoot,
                        BuildShoot("HIT", shooter, victim, BloodOf(victim), victimArmor: 0)));
                    _hitCursor++;
                    continue;
                }

                int dmg = Random.Range(hitDamageMin, hitDamageMax + 1);
                // 残血再挨打时略增伤，更容易被补死
                if (BloodOf(victim) <= 40)
                    dmg += Random.Range(2, 6);

                int next = BloodOf(victim) - dmg;
                if (next <= 0)
                {
                    if (_busy.Add(victim))
                        KillThenReviveAsync(shooter, victim, shooterIsRed, ct).Forget();
                    _hitCursor++;
                    continue;
                }

                SetBlood(victim, next);
                Fire(ScoreCardMockMqtt.BuildEvent(
                    ScoreCardSubCode.Shoot,
                    BuildShoot("HIT", shooter, victim, next)));

                AddTeamScore(shooterIsRed, 2);
                _hitCursor++;
            }
        }

        void TryStartKillWave(CancellationToken ct)
        {
            if (!TryPickKillVictim(out int victim, out int killer, out bool killerIsRed))
                return;
            if (!_busy.Add(victim))
                return;

            KillThenReviveAsync(killer, victim, killerIsRed, ct).Forget();
        }

        /// <summary>
        /// 一侧防御塔打对侧一人。victimIsRed=true → 蓝防御(104)打红；false → 红防御(103)打蓝。
        /// </summary>
        void TryDefenseAttack(bool victimIsRed, CancellationToken ct)
        {
            if (BattleRoyale)
                return;
            var list = victimIsRed ? _red : _blue;
            int victim = PickWeightedAlive(list);
            if (victim <= 0)
                return;

            int lightTeam = victimIsRed ? 1 : 0;
            int shortCode = lightTeam == 0 ? 103 : 104;
            // 约 1/4 致死，其余 HIT，方便常看开火动画
            if (Random.value < 0.75f || !_busy.Add(victim))
            {
                int hp = BloodOf(victim);
                int next = Mathf.Max(1, hp - Random.Range(18, 36));
                SetBlood(victim, next);
                Fire(ScoreCardMockMqtt.BuildEvent(
                    ScoreCardSubCode.Shoot,
                    BuildLightShoot("HIT", shortCode, lightTeam, victim, next)));
                Debug.Log(
                    $"[{LogTag}] defense HIT light={(lightTeam == 0 ? "红" : "蓝")} " +
                    $"#{shortCode} victim={victim} → {(lightTeam == 0 ? "Cannon_Red" : "Cannon_Blue")}");
                return;
            }

            TowerKillThenReviveAsync(victim, ct).Forget();
        }

        // 夺取者随机取一方的存活玩家，红蓝 BUFF 交替出现
        void TryCaptureBuff()
        {
            if (BattleRoyale)
                return;
            var list = Random.value < 0.5f ? _red : _blue;
            int id = PickAlive(list);
            if (id <= 0)
                return;

            bool red = _nextBuffRed;
            _nextBuffRed = !_nextBuffRed;
            // 同色只保留一个持有者
            _healScratch.Clear();
            foreach (var pair in _buffHolders)
            {
                if (pair.Value == red)
                    _healScratch.Add(pair.Key);
            }
            for (int i = 0; i < _healScratch.Count; i++)
                _buffHolders.Remove(_healScratch[i]);
            _buffHolders[id] = red;
            string sub = red ? ScoreCardSubCode.RedBuffCaptured : ScoreCardSubCode.BlueBuffCaptured;
            Fire(ScoreCardMockMqtt.BuildNotice(sub, "{\"level\":1,\"mainPlayer\":" + BuildNoticePlayer(id) + "}"));
            Fire(ScoreCardMockMqtt.BuildEvent(sub, "{\"level\":1,\"killer\":" + BuildPlayerPartial(id, BloodOf(id)) + "}"));
        }

        // 蓝 BUFF（回复）持有者每秒回血，下一次快照里血量上涨
        void HealBlueBuffHolders()
        {
            _healScratch.Clear();
            foreach (var pair in _buffHolders)
            {
                if (!pair.Value)
                    _healScratch.Add(pair.Key);
            }

            for (int i = 0; i < _healScratch.Count; i++)
            {
                int id = _healScratch[i];
                int hp = BloodOf(id);
                if (hp > 0 && hp < MaxHp)
                    SetBlood(id, hp + buffHealPerSec);
            }
        }

        async UniTaskVoid KillThenReviveAsync(int killerId, int victimId, bool killerIsRed, CancellationToken ct)
        {
            try
            {
                SetBlood(victimId, 0);
                _buffHolders.Remove(victimId);
                int killerKills = IncStat(_kills, killerId);
                int victimDeaths = IncStat(_deaths, victimId);
                Fire(ScoreCardMockMqtt.BuildEvent(
                    ScoreCardSubCode.Shoot,
                    BuildShoot(
                        ScoreCardShootEventType.Kill,
                        killerId,
                        victimId,
                        0,
                        killerKills,
                        victimDeaths)));
                AddTeamScore(killerIsRed, 15);
                PushScoreSnapshot();
                if (!_firstBloodSent)
                {
                    _firstBloodSent = true;
                    Fire(ScoreCardMockMqtt.BuildNotice(
                        ScoreCardSubCode.FirstBlood,
                        "{\"level\":1,\"mainPlayer\":" + BuildNoticePlayer(killerId) +
                        ",\"subPlayer\":" + BuildNoticePlayer(victimId) + "}"));
                    Fire(ScoreCardMockMqtt.BuildEvent(
                        ScoreCardSubCode.FirstBlood,
                        "{\"level\":1,\"killer\":" + BuildNoticePlayer(killerId) +
                        ",\"victim\":" + BuildNoticePlayer(victimId) + "}"));
                }
                await UniTask.Delay(TimeSpan.FromSeconds(0.25f), cancellationToken: ct);
                if (Random.value < 0.4f)
                {
                    int combo = Random.Range(2, 5);
                    Fire(ScoreCardMockMqtt.BuildNotice(
                        ScoreCardSubCode.MultiKill, BuildMultiKillNotice(killerId, victimId, combo)));
                    Fire(ScoreCardMockMqtt.BuildEvent(
                        ScoreCardSubCode.MultiKill, BuildMultiKillEvent(killerId, combo)));
                }

                await WaitHomeThenReviveAsync(victimId, ct);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                _busy.Remove(victimId);
            }
        }

        async UniTaskVoid TowerKillThenReviveAsync(int victimId, CancellationToken ct)
        {
            try
            {
                SetBlood(victimId, 0);
                _buffHolders.Remove(victimId);
                // 炮杀：受害者对侧得分；对齐服务端 14f24b4：先 SHOOT(TARGET_LIGHT) 再 TOWER_KILL
                bool victimIsRed = _red.Contains(victimId);
                AddTeamScore(!victimIsRed, 12);
                IncStat(_deaths, victimId);
                // 防御灯所属队 = 受害者对侧：ScoreCard teamType 0红 1蓝
                int lightTeam = victimIsRed ? 1 : 0;
                int shortCode = lightTeam == 0 ? 103 : 104;
                Fire(ScoreCardMockMqtt.BuildEvent(
                    ScoreCardSubCode.Shoot,
                    BuildLightShoot("KILL", shortCode, lightTeam, victimId, 0)));
                Fire(ScoreCardMockMqtt.BuildEvent(
                    ScoreCardSubCode.TowerKill,
                    BuildTowerKill(shortCode, lightTeam, victimId)));
                Debug.Log(
                    $"[{LogTag}] defense KILL lightTeam={(lightTeam == 0 ? "红" : "蓝")} " +
                    $"shortCode={shortCode} victim={victimId} → cannon={(lightTeam == 0 ? "Cannon_Red" : "Cannon_Blue")}");
                PushScoreSnapshot();
                await WaitHomeThenReviveAsync(victimId, ct);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                _busy.Remove(victimId);
            }
        }

        async UniTask WaitHomeThenReviveAsync(int victimId, CancellationToken ct)
        {
            // 底部卡片按 reviveCd=8s 倒计时；到点且靠近出生点（或超时）再发 REVIVE。
            float waited = 0f;
            while (waited < HomeTimeoutSec && !ct.IsCancellationRequested)
            {
                bool near = UwbMockBattleHooks.IsNearHome != null &&
                            UwbMockBattleHooks.IsNearHome(victimId, HomeRadiusM);
                bool cdDone = waited >= ReviveCdSec;
                if (near && cdDone)
                    break;
                await UniTask.Delay(200, cancellationToken: ct);
                waited += 0.2f;
            }

            SetBlood(victimId, MaxHp);
            Fire(ScoreCardMockMqtt.BuildEvent(
                ScoreCardSubCode.PlayerRevive,
                "{\"player\":" + BuildPlayerPartial(victimId, MaxHp) + "}"));
            await UniTask.Delay(TimeSpan.FromSeconds(0.6f), cancellationToken: ct);
        }

        bool TryPickFightPair(out int shooter, out int victim, out bool shooterIsRed)
        {
            shooter = victim = 0;
            shooterIsRed = false;
            if (_red.Count == 0 || _blue.Count == 0)
                return false;

            shooterIsRed = Random.value < 0.5f;
            var shooters = shooterIsRed ? _red : _blue;
            var victims = shooterIsRed ? _blue : _red;
            shooter = PickAlive(shooters);
            // 受害者按残血加权，血越少被打到的概率越高
            victim = PickWeightedAlive(victims);
            return shooter > 0 && victim > 0;
        }

        bool TryPickKillVictim(out int victim, out int killer, out bool killerIsRed)
        {
            victim = killer = 0;
            killerIsRed = Random.value < 0.5f;
            var victims = killerIsRed ? _blue : _red;
            var killers = killerIsRed ? _red : _blue;
            victim = PickWeightedAlive(victims);
            killer = PickAlive(killers);
            return victim > 0 && killer > 0 && victim != killer;
        }

        int PickAlive(List<int> ids)
        {
            if (ids == null || ids.Count == 0)
                return 0;
            int start = Random.Range(0, ids.Count);
            for (int i = 0; i < ids.Count; i++)
            {
                int id = ids[(start + i) % ids.Count];
                if (id > 0 && !_busy.Contains(id) && BloodOf(id) > 0)
                    return id;
            }

            return 0;
        }

        /// <summary>血量越低权重越高（约满血 1×，空血附近数倍），形成集火少数目标。</summary>
        int PickWeightedAlive(List<int> ids)
        {
            if (ids == null || ids.Count == 0)
                return 0;

            float total = 0f;
            for (int i = 0; i < ids.Count; i++)
            {
                int id = ids[i];
                if (id <= 0 || _busy.Contains(id) || BloodOf(id) <= 0)
                    continue;
                total += VictimFocusWeight(id);
            }

            if (total <= 0.0001f)
                return PickAlive(ids);

            float r = Random.value * total;
            float acc = 0f;
            for (int i = 0; i < ids.Count; i++)
            {
                int id = ids[i];
                if (id <= 0 || _busy.Contains(id) || BloodOf(id) <= 0)
                    continue;
                acc += VictimFocusWeight(id);
                if (r <= acc)
                    return id;
            }

            return PickAlive(ids);
        }

        float VictimFocusWeight(int id)
        {
            int hp = BloodOf(id);
            float missing = 1f - Mathf.Clamp01(hp / (float)MaxHp);
            // missing^power：残血权重陡增，满血仍有基础机会被点到
            return 1f + Mathf.Pow(missing, lowHpFocusPower) * 10f;
        }

        int BloodOf(int id) => _blood.TryGetValue(id, out int b) ? b : MaxHp;

        void SetBlood(int id, int hp) => _blood[id] = Mathf.Clamp(hp, 0, MaxHp);

        static int IncStat(Dictionary<int, int> map, int id)
        {
            int v = map.TryGetValue(id, out int cur) ? cur + 1 : 1;
            map[id] = v;
            return v;
        }

        bool CollectLiveTeams()
        {
            _red.Clear();
            _blue.Clear();
            _views.Clear();
            var sync = VenuePlayerSync.Current;
            if (sync != null)
                sync.CollectViews(_views);

            for (int i = 0; i < _views.Count; i++)
            {
                var v = _views[i];
                if (v == null)
                    continue;
                // 大逃杀场上小人全是红队，内部对战分组按编号奇偶拆开
                bool toBlue = BattleRoyale ? v.Id % 2 != 0 : v.Team == 0;
                if (toBlue)
                    _blue.Add(v.Id);
                else
                    _red.Add(v.Id);
            }

            if (_red.Count == 0 || _blue.Count == 0)
            {
                for (int i = 1; i <= 5; i++)
                    _red.Add(i * 2);
                for (int i = 0; i < 5; i++)
                    _blue.Add(i * 2 + 1);
                return false;
            }

            return true;
        }

        // 字段集合对齐 ScoreCardUnity 的 ScoreCardMatchMockBuilder.BuildBaseDataJson / BuildPlayerJson。
        // 刻意保留 beginTime：Normalizer 只认 beginTime 字符串，缺了倒计时一直 --:--。
        // 开始时间必须固定为本场开局时刻，每次快照取 Now 会让倒计时被反复重置回 5:00
        string BuildBaseData(bool aliveAll, int playStatus = 1)
        {
            string begin = DateTimeOffset.FromUnixTimeMilliseconds(_matchStartMs).LocalDateTime
                .ToString("yyyy-MM-dd HH:mm:ss");
            var sb = new StringBuilder(4096);
            string modeType = ActiveModeType();
            var profile = ScoreCardModeRegistry.Get(modeType);
            sb.Append("{\"baseData\":{");
            sb.Append("\"storeName\":\"6s测试门店\",");
            sb.Append("\"modeType\":\"").Append(modeType).Append("\",");
            sb.Append("\"modeName\":\"").Append(profile.modeDisplayName).Append("\",");
            sb.Append("\"reviveCd\":8,");
            sb.Append("\"playId\":\"UWB_MODE_MOCK\",");
            sb.Append("\"placeCode\":\"1\",");
            sb.Append("\"playName\":\"UWB").Append(profile.modeDisplayName).Append("Mock\",");
            sb.Append("\"playStatus\":").Append(playStatus).Append(',');
            sb.Append("\"beginTime\":\"").Append(begin).Append("\",");
            sb.Append("\"matchDuration\":").Append(MatchDurationMin).Append(',');
            if (BattleRoyale)
            {
                // 全员混战只有一个队伍：所有人都在 team1（红队），team2 为空
                _allPlayers.Clear();
                _allPlayers.AddRange(_red);
                _allPlayers.AddRange(_blue);
                _allPlayers.Sort();
                sb.Append("\"team1\":{\"teamType\":0,\"name\":\"混战\",\"score\":").Append(_redScore + _blueScore)
                  .Append(",\"resultStatus\":0,\"players\":[");
                AppendPlayers(sb, _allPlayers, "0", aliveAll);
                sb.Append("]},\"team2\":{\"teamType\":1,\"name\":\"蓝队\",\"score\":0")
                  .Append(",\"resultStatus\":0,\"players\":[]}}}");
                return sb.ToString();
            }

            sb.Append("\"team1\":{\"teamType\":0,\"name\":\"红队\",\"score\":").Append(_redScore)
              .Append(",\"resultStatus\":0,\"players\":[");
            AppendPlayers(sb, _red, "0", aliveAll);
            sb.Append("]},\"team2\":{\"teamType\":1,\"name\":\"蓝队\",\"score\":").Append(_blueScore)
              .Append(",\"resultStatus\":0,\"players\":[");
            AppendPlayers(sb, _blue, "1", aliveAll);
            sb.Append("]}}}");
            return sb.ToString();
        }

        static string ActiveModeType()
        {
            return string.IsNullOrEmpty(ScoreCardModeMockHost.ActiveModeType)
                ? ScoreCardGameMode.Score
                : ScoreCardModeMockHost.ActiveModeType;
        }

        // 超级队长模式：每队编号最小的玩家当队长（type=1），其余普通
        static int CaptainIdOf(List<int> ids)
        {
            int min = 0;
            for (int i = 0; i < ids.Count; i++)
            {
                if (ids[i] > 0 && (min == 0 || ids[i] < min))
                    min = ids[i];
            }

            return min;
        }

        /// <summary>设置面板调用：让红/蓝队长被对方击杀一次（用于测队长死亡爆炸特效），随后走正常复活流程。</summary>
        public void KillCaptain(bool red)
        {
            if (!_running)
            {
                Debug.LogWarning($"[{LogTag}] Mock 未运行，无法触发队长死亡");
                return;
            }

            if (ActiveModeType() != ScoreCardGameMode.SuperCaptain)
            {
                Debug.LogWarning($"[{LogTag}] 当前不是超级队长模式，无队长可杀");
                return;
            }

            int victim = CaptainIdOf(red ? _red : _blue);
            int killer = PickAlive(red ? _blue : _red);
            if (victim <= 0 || killer <= 0 || BloodOf(victim) <= 0 || !_busy.Add(victim))
            {
                Debug.LogWarning($"[{LogTag}] 队长当前已死亡/处理中，稍后再试 victim={victim}");
                return;
            }

            KillThenReviveAsync(killer, victim, !red, MatchToken).Forget();
            Debug.Log($"[{LogTag}] 手动触发{(red ? "红" : "蓝")}队长死亡 victim={victim} killer={killer}");
        }

        /// <summary>
        /// 设置面板调用：打一次击杀并立刻结束比赛，用来看「最后击杀回顾」。
        /// 编号填 0 自动挑：场上距离最合适的一对敌对玩家；只填一边则另一边取离它最近的敌人。
        /// 回顾和回待开始页走完后，Mock 自动重开一局。
        /// </summary>
        public void EndMatchWithLastKill(int shooterId, int victimId)
        {
            if (!_running)
            {
                Debug.LogWarning($"[{LogTag}] Mock 未运行，无法结束比赛");
                return;
            }

            CollectLiveTeams();
            if (!TryResolveEndPair(ref shooterId, ref victimId))
            {
                Debug.LogWarning($"[{LogTag}] 没找到可用的敌对玩家对 shooter={shooterId} victim={victimId}");
                return;
            }

            StopMock();
            EndMatchAsync(shooterId, victimId).Forget();
        }

        bool TryResolveEndPair(ref int shooterId, ref int victimId)
        {
            const float PreferredGap = 6f;
            VenuePlayerView bestA = null, bestB = null;
            float bestScore = float.MaxValue;
            for (int i = 0; i < _views.Count; i++)
            {
                VenuePlayerView a = _views[i];
                if (a == null || (shooterId > 0 && a.Id != shooterId))
                    continue;
                for (int j = 0; j < _views.Count; j++)
                {
                    VenuePlayerView b = _views[j];
                    if (b == null || b.Team == a.Team || (victimId > 0 && b.Id != victimId))
                        continue;
                    float score = Mathf.Abs(Vector3.Distance(a.transform.position, b.transform.position) - PreferredGap);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestA = a;
                        bestB = b;
                    }
                }
            }

            if (bestA == null)
                return false;
            shooterId = bestA.Id;
            victimId = bestB.Id;
            return true;
        }

        async UniTaskVoid EndMatchAsync(int shooterId, int victimId)
        {
            var ct = this.GetCancellationTokenOnDestroy();
            try
            {
                SetBlood(victimId, 0);
                int kills = IncStat(_kills, shooterId);
                int deaths = IncStat(_deaths, victimId);
                Fire(ScoreCardMockMqtt.BuildEvent(
                    ScoreCardSubCode.Shoot,
                    BuildShoot(ScoreCardShootEventType.Kill, shooterId, victimId, 0, kills, deaths)));
                Debug.Log($"[{LogTag}] 结束比赛并回顾最后击杀 shooter={shooterId} victim={victimId}");
                await UniTask.Delay(TimeSpan.FromSeconds(0.3f), cancellationToken: ct);
                Fire(ScoreCardMockMqtt.BuildEvent(ScoreCardSubCode.EndPlay, BuildBaseData(aliveAll: false, playStatus: 2)));
                // 横幅 3.5s + 回顾 6.5s + 黑场往返约 1s，之后重开一局
                await UniTask.Delay(TimeSpan.FromSeconds(13f), cancellationToken: ct);
                StartMock();
            }
            catch (OperationCanceledException)
            {
            }
        }

        void AppendPlayers(StringBuilder sb, List<int> ids, string teamType, bool aliveAll)
        {
            int captainId = ActiveModeType() == ScoreCardGameMode.SuperCaptain ? CaptainIdOf(ids) : 0;
            for (int i = 0; i < ids.Count; i++)
            {
                if (i > 0) sb.Append(',');
                int id = ids[i];
                int blood = aliveAll ? MaxHp : BloodOf(id);
                int kills = StatOf(_kills, id);
                int deaths = StatOf(_deaths, id);
                sb.Append('{');
                sb.Append("\"id\":").Append(id).Append(',');
                sb.Append("\"customerName\":\"P").Append(id).Append("\",");
                sb.Append("\"vestId\":").Append(id).Append(',');
                sb.Append("\"uwbCode\":\"").Append(MockUwbCode(id)).Append("\",");
                sb.Append("\"killNum\":").Append(kills).Append(',');
                sb.Append("\"hitNum\":0,");
                sb.Append("\"beKillNum\":").Append(deaths).Append(',');
                sb.Append("\"assistNum\":0,");
                sb.Append("\"topKillNum\":").Append(kills).Append(',');
                sb.Append("\"initBullet\":15,");
                sb.Append("\"type\":\"").Append(id == captainId ? "1" : "0").Append("\",");
                sb.Append("\"blood\":").Append(blood).Append(',');
                sb.Append("\"armor\":").Append(_armor.Contains(id) ? 1 : 0).Append(',');
                if (_buffHolders.TryGetValue(id, out bool holdRed))
                    sb.Append("\"buffList\":[\"").Append(holdRed ? "RED_BUFF" : "BLUE_BUFF").Append("\"],");
                else
                    sb.Append("\"buffList\":[],");
                sb.Append("\"matchScore\":").Append(kills * 10).Append(',');
                sb.Append("\"killFriendNum\":0,");
                sb.Append("\"teamType\":\"").Append(teamType).Append("\",");
                sb.Append("\"bullet\":15,");
                sb.Append("\"mvpType\":0,");
                sb.Append("\"gmtCreate\":\"").Append(JoinTimeOf(id)).Append("\",");
                sb.Append("\"wxHeadImgUrl\":\"").Append(HeadImgUrl).Append("\"");
                sb.Append('}');
            }
        }

        /// <summary>真服里 uwbCode 是马甲绑定的标签 uid；Mock 标签的 uid 固定为 MOCK000N。</summary>
        public static string MockUwbCode(int id) => "MOCK" + id.ToString("D4");

        static string JoinTimeOf(int id)
        {
            return new DateTime(2026, 5, 20, 12, 0, 0).AddSeconds(id).ToString("yyyy-MM-dd HH:mm:ss");
        }

        static int StatOf(Dictionary<int, int> map, int id) => map.TryGetValue(id, out int v) ? v : 0;

        // TOWER_KILL.victim / PLAYER_REVIVE.player / BUFF_CAPTURED.killer：字段与 ScoreCardUnity 的 BuildReviveVictimJson（对齐真服）一致，真服用 name 而不是 customerName
        string BuildPlayerPartial(int id, int blood)
        {
            int kills = StatOf(_kills, id);
            string buff = "";
            if (blood > 0 && _buffHolders.TryGetValue(id, out bool holdRed))
                buff = ",\"buffList\":[\"" + (holdRed ? "RED_BUFF" : "BLUE_BUFF") + "\"]";
            return "{\"matchScore\":" + kills * 10 + ",\"killNum\":" + kills + ",\"assistNum\":0" +
                   ",\"name\":\"P" + id + "\",\"beKillNum\":" + StatOf(_deaths, id) +
                   ",\"vestId\":" + id + ",\"uwbCode\":\"" + MockUwbCode(id) + "\",\"id\":" + id + ",\"blood\":" + blood + buff + "}";
        }

        // NOTICE 里的玩家只带 name / vestId / id（见 ScoreCardBuffCapturedEventData 的注释）
        static string BuildNoticePlayer(int id)
        {
            return "{\"name\":\"P" + id + "\",\"vestId\":" + id + ",\"id\":" + id + "}";
        }

        internal static string BuildShoot(
            string type,
            int shooterId,
            int victimId,
            int victimBlood,
            int shooterKillNum = -1,
            int victimBeKillNum = -1,
            int victimArmor = -1)
        {
            var sb = new StringBuilder(160);
            sb.Append("{\"type\":\"").Append(type).Append("\",");
            sb.Append("\"hitterType\":\"PLAYER\",\"hitterNo\":").Append(shooterId).Append(',');
            sb.Append("\"shooter\":{\"id\":").Append(shooterId);
            if (shooterKillNum >= 0)
                sb.Append(",\"killNum\":").Append(shooterKillNum);
            sb.Append("},\"victim\":{\"id\":").Append(victimId);
            sb.Append(",\"blood\":").Append(victimBlood);
            if (victimArmor >= 0)
                sb.Append(",\"armor\":").Append(victimArmor);
            if (victimBeKillNum >= 0)
                sb.Append(",\"beKillNum\":").Append(victimBeKillNum);
            sb.Append("}}");
            return sb.ToString();
        }

        /// <summary>对齐 ScoreCardSender.sendLightShoot：防御灯 type=2。</summary>
        static string BuildLightShoot(string type, int shortCode, int lightTeamType, int victimId, int victimBlood)
        {
            return "{\"type\":\"" + type +
                   "\",\"hitterType\":\"TARGET_LIGHT\",\"hitterNo\":" + shortCode +
                   ",\"light\":{\"id\":" + shortCode + ",\"shortCode\":" + shortCode +
                   ",\"groupNo\":1,\"type\":2,\"teamType\":" + lightTeamType +
                   "},\"victim\":{\"id\":" + victimId + ",\"blood\":" + victimBlood +
                   "},\"assistList\":[]}";
        }

        string BuildTowerKill(int shortCode, int lightTeamType, int victimId)
        {
            return "{\"hitterType\":\"TARGET_LIGHT\",\"hitterNo\":" + shortCode +
                   ",\"light\":{\"id\":" + shortCode + ",\"shortCode\":" + shortCode +
                   ",\"groupNo\":1,\"type\":2,\"teamType\":" + lightTeamType +
                   "},\"victim\":" + BuildPlayerPartial(victimId, 0) + "}";
        }

        // 额外加分数值取 ScoreCardUnity 按服务端实测写的：2 连 3 分、3 连 5 分、4 连 7 分、5 连及以上 10 分
        static int ExtraScoreOf(int combo) => combo >= 5 ? 10 : combo * 2 - 1;

        static string BuildMultiKillNotice(int shooterId, int victimId, int combo)
        {
            return "{\"comboCount\":" + combo + ",\"extraScore\":" + ExtraScoreOf(combo) +
                   ",\"mainPlayer\":" + BuildNoticePlayer(shooterId) +
                   ",\"subPlayer\":" + BuildNoticePlayer(victimId) + "}";
        }

        static string BuildMultiKillEvent(int shooterId, int combo)
        {
            return "{\"comboCount\":" + combo + ",\"extraScore\":" + ExtraScoreOf(combo) +
                   ",\"shooter\":" + BuildNoticePlayer(shooterId) + "}";
        }

        static void Fire(string json) => ScoreCardMockMqtt.Fire(json, LogTag);
    }
}
