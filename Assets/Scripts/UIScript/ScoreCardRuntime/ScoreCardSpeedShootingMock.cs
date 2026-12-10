using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using Cysharp.Threading.Tasks;
using LetsPiu.Character.Uwb;
using LetsPiu.Common.Network.Model.ScoreCard;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace LetsPiu.UI.ScoreCardRuntime
{
    /// <summary>
    /// 竞速靶场 Mock：回放 ScoreCardUnity 的 playId=8844 实测 MQTT 整场（5 位玩家依次上场、结束、END_PLAY），
    /// 回放完等一会儿再开下一局。定位同步配合：同一时刻只有当前挑战者在场内走动，
    /// 等待的玩家不发定位，结束的玩家走回出生点后停发。
    /// 时间线压缩规则与 ScoreCardUnity 的 ScoreCardSpeedShootingReplay 一致。
    /// </summary>
    public class ScoreCardSpeedShootingMock : MonoBehaviour, IScoreCardModeMock
    {
        const string LogTag = "ScoreCardSpeedShootingMock";
        const string ResourcePath = "UwbMock/SpeedShooting_8844";
        const int MockPlayerCount = 5;
        const float PreMatchWaitSec = 10f;
        const int FirstEntryDelayMs = 5000;
        const int MaxGapMs = 1500;
        const int TurnStartGapMs = 2000;
        const int TurnSwitchGapMs = 3000;
        const int AfterEndWaitMs = 12000;

        struct Entry
        {
            public long RelMs;
            public string Json;
            public string Category;
            public string SubCode;
        }

        static List<Entry> s_Entries;

        bool _running;
        CancellationTokenSource _cts;

        public string ModeType => ScoreCardGameMode.SpeedShooting;
        public string DisplayName => "竞速靶场";
        public bool IsRunning => _running;

        void OnDestroy()
        {
            StopMock();
        }

        public void StartMock()
        {
            if (_running)
                return;
            EnsureLoaded();
            if (s_Entries == null || s_Entries.Count == 0)
            {
                Debug.LogWarning($"[{LogTag}] 没有可回放的数据：Resources/{ResourcePath}");
                return;
            }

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

            UwbMockBattleHooks.SetOnlyActivePlayer?.Invoke(-1);
        }

        async UniTaskVoid RunLoop(CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await BeginMatchAsync(ct);
                    await PlayMatchAsync(ct);
                    Debug.Log($"[{LogTag}] 本局回放结束，{AfterEndWaitMs / 1000}s 后开下一局");
                    await UniTask.Delay(AfterEndWaitMs, cancellationToken: ct);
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
            // 重建定位 Mock 人数后，钩子要等新传输层启动才会重新绑定
            UwbMockBattleHooks.SetMockPlayerCount?.Invoke(MockPlayerCount);
            for (int i = 0; i < 30 && !ct.IsCancellationRequested; i++)
            {
                await UniTask.Delay(100, cancellationToken: ct);
                if (UwbMockBattleHooks.SetOnlyActivePlayer != null)
                    break;
            }

            UwbMockBattleHooks.ResetAllToTeamSpawns?.Invoke();
            UwbMockBattleHooks.SetOnlyActivePlayer?.Invoke(0);
            await UniTask.Delay(200, cancellationToken: ct);

            string beginData = FindData(ScoreCardSubCode.BeginPlay);
            if (string.IsNullOrEmpty(beginData))
                return;

            // S1 赛前等待：同一份全员未上场的快照，playStatus 置 0
            JObject pre = JObject.Parse(beginData);
            Rematerialize(pre);
            if (pre["baseData"] is JObject preBase)
                preBase["playStatus"] = 0;
            Fire(ScoreCardMockMqtt.BuildPage(ScoreCardSubCode.S1, pre.ToString(Newtonsoft.Json.Formatting.None), true));
            Debug.Log($"[{LogTag}] 赛前等待 {PreMatchWaitSec:0}s，{MockPlayerCount} 位玩家");
            await UniTask.Delay(TimeSpan.FromSeconds(PreMatchWaitSec), cancellationToken: ct);

            // S4 比赛开始：全员「等待挑战」，首位要等回放里的 TURN_BEGIN
            JObject fight = JObject.Parse(beginData);
            Rematerialize(fight);
            Fire(ScoreCardMockMqtt.BuildPage(ScoreCardSubCode.S4, fight.ToString(Newtonsoft.Json.Formatting.None), true));
        }

        async UniTask PlayMatchAsync(CancellationToken ct)
        {
            var items = new List<Entry>(s_Entries.Count);
            foreach (Entry e in s_Entries)
            {
                if (e.SubCode == ScoreCardSubCode.BeginPlay || e.Category == ScoreCardCommandCategory.Page)
                    continue;
                items.Add(e);
            }

            await UniTask.Delay(FirstEntryDelayMs, cancellationToken: ct);

            long prevRel = 0;
            string prevSub = null;
            bool first = true;
            for (int i = 0; i < items.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                Entry e = items[i];
                if (!first)
                {
                    long limit = MaxGapMs;
                    if (prevSub == ScoreCardSubCode.TurnEnd)
                        limit = TurnSwitchGapMs;
                    else if (prevSub == ScoreCardSubCode.TurnBegin)
                        limit = TurnStartGapMs;
                    long gap = Math.Min(Math.Max(0, e.RelMs - prevRel), limit);
                    if (gap > 0)
                        await UniTask.Delay((int)gap, cancellationToken: ct);
                }

                first = false;
                prevRel = e.RelMs;
                prevSub = e.SubCode;

                JObject root = JObject.Parse(e.Json);
                if (root["msg"]?["data"] is JObject data)
                    Rematerialize(data);
                Fire(root.ToString(Newtonsoft.Json.Formatting.None));

                if (e.Category == ScoreCardCommandCategory.Event)
                {
                    if (e.SubCode == ScoreCardSubCode.TurnBegin)
                    {
                        int id = root["msg"]?["data"]?["rangeData"]?.Value<int?>("currentPlayerId") ?? 0;
                        Debug.Log($"[{LogTag}] {id} 号玩家上场");
                        UwbMockBattleHooks.SetOnlyActivePlayer?.Invoke(id);
                    }
                    else if (e.SubCode == ScoreCardSubCode.TurnEnd)
                    {
                        Debug.Log($"[{LogTag}] 当前玩家结束");
                        UwbMockBattleHooks.SetOnlyActivePlayer?.Invoke(0);
                    }
                }
            }
        }

        static string FindData(string subCode)
        {
            foreach (Entry e in s_Entries)
            {
                if (e.SubCode != subCode)
                    continue;
                JObject root = JObject.Parse(e.Json);
                return root["msg"]?["data"]?.ToString(Newtonsoft.Json.Formatting.None);
            }

            return null;
        }

        // 挑战者 beginTime 按本机时钟重算（now - elapsedMs），顶栏倒计时才对得上；开局时间改成现在
        static void Rematerialize(JObject data)
        {
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (data["baseData"] is JObject baseData)
                baseData["beginTime"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            RematerializePlayers(data["rangeData"]?["players"] as JArray, nowMs);
            RematerializePlayers(data["baseData"]?["team1"]?["players"] as JArray, nowMs);
        }

        static void RematerializePlayers(JArray players, long nowMs)
        {
            if (players == null)
                return;
            foreach (JToken token in players)
            {
                if (!(token is JObject player))
                    continue;
                // 真服玩家带马甲绑定的标签 uid；Mock 标签 uid 固定为 MOCK000N，N 即映射后的玩家 id
                if (int.TryParse(player.Value<string>("id"), out int mockId) && mockId > 0)
                    player["uwbCode"] = ScoreCardScoreModeMock.MockUwbCode(mockId);
                if (player["beginTime"] == null && player["elapsedMs"] == null)
                    continue;
                long elapsed = 0;
                JToken el = player["elapsedMs"];
                if (el != null && el.Type != JTokenType.Null)
                    elapsed = Math.Max(0, el.Value<long>());
                player["beginTime"] = nowMs - elapsed;
            }
        }

        static void EnsureLoaded()
        {
            if (s_Entries != null)
                return;
            s_Entries = new List<Entry>(400);
            var asset = Resources.Load<TextAsset>(ResourcePath);
            if (asset == null)
                return;

            var raw = new List<Entry>(400);
            foreach (string line in asset.text.Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                int tab = line.IndexOf('\t');
                if (tab <= 0 || !long.TryParse(line.Substring(0, tab), out long rel))
                    continue;
                string json = line.Substring(tab + 1).TrimEnd('\r');
                try
                {
                    JToken msg = JObject.Parse(json)["msg"];
                    raw.Add(new Entry
                    {
                        RelMs = rel,
                        Json = json,
                        Category = msg?.Value<string>("category"),
                        SubCode = msg?.Value<string>("subCode"),
                    });
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[{LogTag}] 跳过解析失败的行：{e.Message}");
                }
            }

            // 录制里的玩家 id 是真服编号，按上场顺序映射成 1..N，和定位 Mock 的标签编号一致
            var order = new List<string>();
            foreach (Entry e in raw)
            {
                if (e.Category != ScoreCardCommandCategory.Event || e.SubCode != ScoreCardSubCode.TurnBegin)
                    continue;
                string id = JObject.Parse(e.Json)["msg"]?["data"]?["rangeData"]?.Value<string>("currentPlayerId");
                if (!string.IsNullOrEmpty(id) && !order.Contains(id))
                    order.Add(id);
            }

            foreach (Entry e in raw)
            {
                if (e.SubCode != ScoreCardSubCode.BeginPlay)
                    continue;
                if (JObject.Parse(e.Json)["msg"]?["data"]?["baseData"]?["team1"]?["players"] is JArray players)
                {
                    foreach (JToken p in players)
                    {
                        string id = p.Value<string>("id");
                        if (!string.IsNullOrEmpty(id) && !order.Contains(id))
                            order.Add(id);
                    }
                }
                break;
            }

            if (order.Count == 0)
            {
                s_Entries = raw;
                return;
            }

            var map = new Dictionary<string, string>();
            for (int i = 0; i < order.Count; i++)
                map[order[i]] = (i + 1).ToString();
            var regex = new Regex("(?<![0-9])(" + string.Join("|", order) + ")(?![0-9])");
            foreach (Entry e in raw)
            {
                Entry mapped = e;
                mapped.Json = regex.Replace(e.Json, m => map[m.Value]);
                s_Entries.Add(mapped);
            }

            Debug.Log($"[{LogTag}] 已载入 {s_Entries.Count} 条回放，{order.Count} 位玩家");
        }

        static void Fire(string json) => ScoreCardMockMqtt.Fire(json, LogTag);
    }
}
