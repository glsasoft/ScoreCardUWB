using System;
using System.Text;
using System.Threading;
using Cysharp.Threading.Tasks;
using LetsPiu.Character.Uwb;
using LetsPiu.Common.Network.Model.ScoreCard;
using UnityEngine;
using Random = UnityEngine.Random;

namespace LetsPiu.UI.ScoreCardRuntime
{
    /// <summary>
    /// 联盟对战 Mock：5 队（红蓝绿紫黄）每队 8 人共 40 人，队伍按 teamType 0~4 下发。
    /// 编号 1~40 按队连号（红 1~8、蓝 9~16 …）。比赛中随机掉血、死亡、复活，用快照推送。
    /// </summary>
    public class ScoreCardAllianceMock : MonoBehaviour, IScoreCardModeMock
    {
        const string LogTag = "ScoreCardAllianceMock";
        /// <summary>调试用：改队伍数（2~5）看底栏分栏；总人数约 40，每队平分。</summary>
        public static int DebugTeamCount = 5;
        static int TeamCount => Mathf.Clamp(DebugTeamCount, 2, 5);
        static int PerTeam => 40 / TeamCount;
        static int Roster => TeamCount * PerTeam;
        const int MaxHp = 100;
        const int MatchDurationMin = 5;
        const float PreMatchWaitSec = 15f;
        const float ReviveSec = 8f;
        const string HeadImgUrl =
            "https://qmlz-smallprograme-1305354732.cos.ap-shanghai.myqcloud.com/qmlz-customer/游客.png";

        static readonly string[] TeamNames = { "红队", "蓝队", "绿队", "紫队", "黄队" };

        bool _running;
        CancellationTokenSource _cts;
        long _matchStartMs;
        readonly int[] _blood = new int[41];
        readonly int[] _kills = new int[41];
        readonly int[] _deaths = new int[41];
        readonly float[] _reviveAt = new float[41];
        readonly int[] _teamScore = new int[8];

        public string ModeType => ScoreCardGameMode.Alliance;
        public string DisplayName => "联盟对战";
        public bool IsRunning => _running;

        void OnDestroy()
        {
            StopMock();
        }

        public void StartMock()
        {
            if (_running)
                return;
            _running = true;
            _cts = new CancellationTokenSource();
            RunLoop(_cts.Token).Forget();
        }

        public void StopMock()
        {
            _running = false;
            if (_cts != null)
            {
                _cts.Cancel();
                _cts.Dispose();
                _cts = null;
            }
        }

        async UniTaskVoid RunLoop(CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await BeginMatchAsync(ct);
                    float t = 0f;
                    float nextPush = 0f;
                    while (!ct.IsCancellationRequested)
                    {
                        await UniTask.Delay(500, cancellationToken: ct);
                        t += 0.5f;
                        Tick(t);
                        if (t >= nextPush)
                        {
                            Fire(ScoreCardMockMqtt.BuildEvent(
                                ScoreCardSubCode.RefreshData, BuildBaseData(false, 1)));
                            nextPush = t + 1.5f;
                        }

                        long elapsed = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - _matchStartMs;
                        if (elapsed >= MatchDurationMin * 60L * 1000L)
                            break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[{LogTag}] " + e);
            }
        }

        async UniTask BeginMatchAsync(CancellationToken ct)
        {
            UwbHudData.NotifyNewMatchRoster(Roster);
            UwbMockBattleHooks.SetMockPlayerCount?.Invoke(Roster);
            await UniTask.Delay(1500, cancellationToken: ct);
            UwbMockBattleHooks.ResetAllToTeamSpawns?.Invoke();
            await UniTask.Delay(150, cancellationToken: ct);

            for (int i = 1; i <= Roster; i++)
            {
                _blood[i] = MaxHp;
                _kills[i] = 0;
                _deaths[i] = 0;
                _reviveAt[i] = 0f;
            }

            Array.Clear(_teamScore, 0, _teamScore.Length);
            UwbHudData.MatchDurationSeconds = MatchDurationMin * 60f;
            UwbHudData.RemainSeconds = UwbHudData.MatchDurationSeconds;

            _matchStartMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Fire(ScoreCardMockMqtt.BuildPage(
                ScoreCardSubCode.S1, BuildBaseData(true, 0), withServerTimestamp: true));
            Debug.Log($"[{LogTag}] 赛前等待 {PreMatchWaitSec:0}s，{TeamCount} 队 × {PerTeam} 人");
            await UniTask.Delay(TimeSpan.FromSeconds(PreMatchWaitSec), cancellationToken: ct);

            _matchStartMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Fire(ScoreCardMockMqtt.BuildPage(
                ScoreCardSubCode.S4, BuildBaseData(true, 1), withServerTimestamp: true));
        }

        void Tick(float t)
        {
            for (int i = 1; i <= Roster; i++)
            {
                if (_blood[i] <= 0 && t >= _reviveAt[i])
                    _blood[i] = MaxHp;
            }

            // 每 0.5 秒随机一人挨打，其他队的人为击杀者
            int victim = Random.Range(1, Roster + 1);
            if (_blood[victim] <= 0)
                return;
            int victimTeam = TeamOf(victim);
            int killer = Random.Range(1, Roster + 1);
            if (TeamOf(killer) == victimTeam || _blood[killer] <= 0)
                return;

            _blood[victim] -= Random.Range(12, 35);
            _teamScore[TeamOf(killer)] += 2;
            if (_blood[victim] <= 0)
            {
                _blood[victim] = 0;
                _reviveAt[victim] = t + ReviveSec;
                _deaths[victim]++;
                _kills[killer]++;
                _teamScore[TeamOf(killer)] += 15;
                // 开枪、击中、倒地的动画与音效都由 SHOOT 事件驱动，只推快照不会触发
                Fire(ScoreCardMockMqtt.BuildEvent(
                    ScoreCardSubCode.Shoot,
                    ScoreCardScoreModeMock.BuildShoot(
                        ScoreCardShootEventType.Kill, killer, victim, 0, _kills[killer], _deaths[victim])));
                return;
            }

            Fire(ScoreCardMockMqtt.BuildEvent(
                ScoreCardSubCode.Shoot,
                ScoreCardScoreModeMock.BuildShoot("HIT", killer, victim, _blood[victim])));
        }

        static int TeamOf(int id) => (id - 1) / PerTeam;

        string BuildBaseData(bool aliveAll, int playStatus)
        {
            string begin = DateTimeOffset.FromUnixTimeMilliseconds(_matchStartMs).LocalDateTime
                .ToString("yyyy-MM-dd HH:mm:ss");
            var profile = ScoreCardModeRegistry.Get(ScoreCardGameMode.Alliance);
            var sb = new StringBuilder(16384);
            sb.Append("{\"baseData\":{");
            sb.Append("\"storeName\":\"6s测试门店\",");
            sb.Append("\"modeType\":\"").Append(ScoreCardGameMode.Alliance).Append("\",");
            sb.Append("\"modeName\":\"").Append(profile.modeDisplayName).Append("\",");
            sb.Append("\"reviveCd\":8,");
            sb.Append("\"playId\":\"UWB_MODE_MOCK\",");
            sb.Append("\"placeCode\":\"1\",");
            sb.Append("\"playName\":\"UWB").Append(profile.modeDisplayName).Append("Mock\",");
            sb.Append("\"playStatus\":").Append(playStatus).Append(',');
            sb.Append("\"beginTime\":\"").Append(begin).Append("\",");
            sb.Append("\"matchDuration\":").Append(MatchDurationMin);
            for (int team = 0; team < TeamCount; team++)
            {
                sb.Append(",\"team").Append(team + 1).Append("\":{\"teamType\":").Append(team)
                  .Append(",\"name\":\"").Append(TeamNames[team]).Append("\",\"score\":").Append(_teamScore[team])
                  .Append(",\"resultStatus\":0,\"players\":[");
                for (int k = 0; k < PerTeam; k++)
                {
                    if (k > 0)
                        sb.Append(',');
                    AppendPlayer(sb, team * PerTeam + k + 1, team, aliveAll);
                }

                sb.Append("]}");
            }

            sb.Append("}}");
            return sb.ToString();
        }

        void AppendPlayer(StringBuilder sb, int id, int team, bool aliveAll)
        {
            int blood = aliveAll ? MaxHp : _blood[id];
            sb.Append('{');
            sb.Append("\"id\":").Append(id).Append(',');
            sb.Append("\"customerName\":\"P").Append(id).Append("\",");
            sb.Append("\"vestId\":").Append(id).Append(',');
            sb.Append("\"uwbCode\":\"").Append(ScoreCardScoreModeMock.MockUwbCode(id)).Append("\",");
            sb.Append("\"killNum\":").Append(_kills[id]).Append(',');
            sb.Append("\"hitNum\":0,");
            sb.Append("\"beKillNum\":").Append(_deaths[id]).Append(',');
            sb.Append("\"assistNum\":0,");
            sb.Append("\"topKillNum\":").Append(_kills[id]).Append(',');
            sb.Append("\"initBullet\":15,");
            sb.Append("\"type\":\"0\",");
            sb.Append("\"blood\":").Append(blood).Append(',');
            sb.Append("\"matchScore\":").Append(_kills[id] * 10).Append(',');
            sb.Append("\"killFriendNum\":0,");
            sb.Append("\"teamType\":\"").Append(team).Append("\",");
            sb.Append("\"bullet\":15,");
            sb.Append("\"mvpType\":0,");
            sb.Append("\"gmtCreate\":\"")
              .Append(new DateTime(2026, 5, 20, 12, 0, 0).AddSeconds(id).ToString("yyyy-MM-dd HH:mm:ss"))
              .Append("\",");
            sb.Append("\"wxHeadImgUrl\":\"").Append(HeadImgUrl).Append("\"");
            sb.Append('}');
        }

        static void Fire(string json) => ScoreCardMockMqtt.Fire(json, LogTag);
    }
}
