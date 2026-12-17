using LetsPiu.Base;
using LetsPiu.Common.Network.Model.ScoreCard;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LetsPiu.UI.ScoreCardCommon
{
        /// <summary>
        /// 超级队长模式「多打多（5v5/10v10/20v20）中央战斗页」顶部：
        /// 红蓝队长击杀数、RedInfo/BlueInfo 总淘汰、双方队长卡片、中央倒计时。无 1v1。
        /// </summary>
    public class SuperCaptainModeNvNFightTopbar : ScoreCardTopBarBase
    {
        const string RedTeamType = "0";
        const string BlueTeamType = "1";

        [SerializeField] Canvas topCanvas;
        [SerializeField] TMP_Text redCaptainKillText;
        [SerializeField] TMP_Text blueCaptainKillText;
        [SerializeField] TMP_Text redTeamKillText;
        [SerializeField] TMP_Text blueTeamKillText;
        [SerializeField] TMP_Text timeText;
        [SerializeField] ScoreCardFightPlayerItem redCaptainItem;
        [SerializeField] ScoreCardFightPlayerItem blueCaptainItem;
        [SerializeField] GameObject redCaptainBgEffect;
        [SerializeField] GameObject blueCaptainBgEffect;
        [SerializeField] GameObject redCaptainDeadEffect;
        [SerializeField] GameObject blueCaptainDeadEffect;
        [SerializeField] CaptainDeadCardSnapshot redCardSnapshot;
        [SerializeField] CaptainDeadCardSnapshot blueCardSnapshot;

        bool m_OrderApplied;
        ScoreCardPlayer m_RedCaptain;
        ScoreCardPlayer m_BlueCaptain;
        ScoreCardSettlementData m_ReviewSettlement;
        long m_MatchStartMs;
        int m_ReviewSeconds;
        bool m_ReviewQueryAtEnd;
        int m_CanvasOrder;
        int m_LastReviewRedCaptainKills = int.MinValue;
        int m_LastReviewBlueCaptainKills = int.MinValue;
        int m_LastReviewRedTeamKills = int.MinValue;
        int m_LastReviewBlueTeamKills = int.MinValue;

        bool? m_RedCaptainDead = null, m_BlueCaptainDead = null;
        bool? m_ForceRedCaptainDeadState = null, m_ForceBlueCaptainDeadState = null;
        Coroutine m_RedCaptainDeadCoroutine, m_BlueCaptainDeadCoroutine;
        bool m_RedBgEffectDefaultActive, m_BlueBgEffectDefaultActive;
        bool m_RedCardHiddenByAbsence, m_BlueCardHiddenByAbsence;

        void Awake()
        {
            redCaptainKillText ??= transform.Find("TopCanvas/KillBg/RedCaptainKillBg/Kill")?.GetComponent<TMP_Text>();
            blueCaptainKillText ??= transform.Find("TopCanvas/KillBg/BlueCaptainKillBg/Kill")?.GetComponent<TMP_Text>();
            redTeamKillText ??= transform.Find("RedInfo/KillInfo/RedKillText")?.GetComponent<TMP_Text>();
            blueTeamKillText ??= transform.Find("BlueInfo/KillInfo/BlueKillText")?.GetComponent<TMP_Text>();
            redCaptainItem ??= transform.Find("TopCanvas/SuperCaptainFightPlayerItemRed")
                ?.GetComponent<ScoreCardFightPlayerItem>();
            blueCaptainItem ??= transform.Find("TopCanvas/SuperCaptainFightPlayerItemBlue")
                ?.GetComponent<ScoreCardFightPlayerItem>();
            m_RedBgEffectDefaultActive = redCaptainBgEffect != null && redCaptainBgEffect.activeSelf;
            m_BlueBgEffectDefaultActive = blueCaptainBgEffect != null && blueCaptainBgEffect.activeSelf;
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            m_OrderApplied = false;
            EventManager.Instance.AddEvent(EventMsg.OnPageCanvasOrderChanged, OnCanvasOrderChanged);
            ApplyCanvasOrder();
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            EventManager.Instance.RemoveEvent(EventMsg.OnPageCanvasOrderChanged, OnCanvasOrderChanged);
        }

        void Start()
        {
            ApplyCanvasOrder();
        }

        void OnCanvasOrderChanged()
        {
            m_OrderApplied = false;
            ApplyCanvasOrder();
        }

        void ApplyCanvasOrder()
        {
            if (m_OrderApplied || topCanvas == null) return;

            int baseOrder = ResolveOverlaySortingOrder();
            if (baseOrder <= 0) return;

            m_OrderApplied = true;
            // 嵌套 World/Camera Canvas 必须跟 HUD 的 uiCamera，血条网格才进同一路渲染
            if (UIRoot.S != null && UIRoot.S.uiCamera != null
                && topCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
            {
                topCanvas.overrideSorting = true;
                topCanvas.worldCamera = UIRoot.S.uiCamera;
            }

            List<Renderer> renderers = new List<Renderer>();
            int order1 = EffectUtility.SetEffectOrder(redCaptainBgEffect, baseOrder, renderers);
            int order2 = EffectUtility.SetEffectOrder(blueCaptainBgEffect, baseOrder, renderers);
            baseOrder = Mathf.Max(order1, order2);
            topCanvas.sortingOrder = ++baseOrder;
            MaxEffectOrder = baseOrder;
            EffectUtility.SetEffectOrder(redCaptainDeadEffect, baseOrder + 20, renderers);
            EffectUtility.SetEffectOrder(blueCaptainDeadEffect, baseOrder + 20, renderers);
        }

        public override void ApplyMatchData(ScoreCardMatchData matchData)
        {
            if (matchData == null) return;

            matchData.SyncTeamListAliases();

            var red = ResolveTeamPlayers(matchData, RedTeamType, matchData.redTeamList);
            var blue = ResolveTeamPlayers(matchData, BlueTeamType, matchData.blueTeamList);
            var redCaptain = FindCaptain(red);
            var blueCaptain = FindCaptain(blue);

            ApplyCanvasOrder();
            m_CanvasOrder = topCanvas != null ? topCanvas.sortingOrder : 0;
            m_MatchStartMs = ScoreCardSurvivalUtil.ResolveMatchStartTimeMs(matchData);
            m_RedCaptain = redCaptain;
            m_BlueCaptain = blueCaptain;

            ApplyCaptainPresence(redCaptainItem, redCaptainBgEffect, redCaptainDeadEffect,
                redCaptain != null, m_RedBgEffectDefaultActive, ref m_RedCaptainDead,
                ref m_ForceRedCaptainDeadState, ref m_RedCardHiddenByAbsence);
            ApplyCaptainPresence(blueCaptainItem, blueCaptainBgEffect, blueCaptainDeadEffect,
                blueCaptain != null, m_BlueBgEffectDefaultActive, ref m_BlueCaptainDead,
                ref m_ForceBlueCaptainDeadState, ref m_BlueCardHiddenByAbsence);

            BindCaptainCard(redCaptainItem, redCaptain);
            BindCaptainCard(blueCaptainItem, blueCaptain);

            if (IsReviewPlayback)
            {
                m_ReviewSettlement ??= ScoreCardScreenHelper.SharedSettlementData;
                RefreshReviewPlayback();
            }
            else
            {
                if (redCaptainKillText) redCaptainKillText.text = (redCaptain?.killNum ?? 0).ToString();
                if (blueCaptainKillText) blueCaptainKillText.text = (blueCaptain?.killNum ?? 0).ToString();
                // 总淘汰取对方阵亡数，不是本队击杀数。
                if (redTeamKillText) redTeamKillText.text = ResolveTeamDeathNum(matchData, 1, blue).ToString();
                if (blueTeamKillText) blueTeamKillText.text = ResolveTeamDeathNum(matchData, 0, red).ToString();
            }

            if (timeText != null)
            {
                ScoreCardMatchCountdown.Attach(gameObject, timeText, matchData, ":");
            }
        }

        // 没有队长数据时预制体里是假数据，隐藏卡片及其背景/阵亡特效；有队长再恢复。
        // 血量、名字、编号等运行时被提到 upperCanvas 下，不能靠停用卡片节点隐藏，
        // 这里复用卡片自带的 SetHiddenByDeathEffect（逐个处理这些脱离出去的部件）。
        static void ApplyCaptainPresence(
            ScoreCardFightPlayerItem item,
            GameObject bgEffect,
            GameObject deadEffect,
            bool hasCaptain,
            bool bgEffectDefaultActive,
            ref bool? deadState,
            ref bool? forceDeadState,
            ref bool hiddenByAbsence)
        {
            if (item == null) return;

            if (hasCaptain)
            {
                if (hiddenByAbsence)
                {
                    hiddenByAbsence = false;
                    item.SetHiddenByDeathEffect(false);
                    bgEffect.SafeSetActive(bgEffectDefaultActive);
                }

                return;
            }

            item.SetHiddenByDeathEffect(true);
            hiddenByAbsence = true;
            bgEffect.SafeSetActive(false);
            deadEffect.SafeSetActive(false);
            deadState = null;
            forceDeadState = null;
        }

        static ScoreCardPlayer FindCaptain(List<ScoreCardPlayer> players)
        {
            if (players == null) return null;

            for (int i = 0; i < players.Count; i++)
            {
                var player = players[i];
                if (player != null && player.IsCaptain())
                {
                    return player;
                }
            }

            return null;
        }

        public override void ApplyTopScore(ScoreCardTopScore data)
        {
            if (IsReviewPlayback) return;

            if (redTeamKillText) redTeamKillText.text = data.redKills.ToString();
            if (blueTeamKillText) blueTeamKillText.text = data.blueKills.ToString();
        }

        public void SetReviewPlaybackData(ScoreCardSettlementData settlement)
        {
            m_ReviewQueryAtEnd = false;
            m_ReviewSettlement = settlement ?? ScoreCardScreenHelper.SharedSettlementData;
            RefreshReviewPlayback();
        }

        /// <summary>
        /// 进度走到 1 时，采样改取服务器最后一帧。顶部时钟仍用实战秒数，从 00:00 起算。
        /// </summary>
        public void SetReviewQueryAtEnd(bool atEnd)
        {
            m_ReviewQueryAtEnd = atEnd;
        }

        public override void ApplyReviewTimelineTime(int displaySeconds)
        {
            m_ReviewSeconds = displaySeconds;

            if (timeText != null)
            {
                ScoreCardMatchCountdown.Detach(gameObject);

                int min = displaySeconds / 60;
                int sec = displaySeconds % 60;
                timeText.text = $"{min:D2}:{sec:D2}";
            }

            RefreshReviewPlayback();
        }

        void BindCaptainCard(ScoreCardFightPlayerItem item, ScoreCardPlayer captain)
        {
            if (item == null || captain == null) return;

            bool review = IsReviewPlayback;

            bool? deadState = null;
            if (!review)
            {
                bool isDead = captain.IsDead();
                deadState = ApplyCaptainDeadState(item, captain, isDead);
            }

            item.Bind(
                captain,
                m_CanvasOrder,
                applyLiveDeadState: !review,
                forceDeadState: deadState,
                applyCombatStats: !review);
            // 回顾模式下的血量/击杀/死亡/伤害/积分改由 RefreshReviewPlayback（ApplyMatchData 内紧接着调用）
            // 按当前回顾秒数用 captainStatLine 覆盖；开场无采样时按 0 显示。
        }

        void RefreshReviewPlayback()
        {
            var settlement = m_ReviewSettlement ?? ScoreCardScreenHelper.SharedSettlementData;
            int sampleSecond = m_ReviewQueryAtEnd
                ? int.MaxValue
                : ScoreCardSurvivalUtil.ToServerSecond(m_ReviewSeconds);
            var captainStat = FindCaptainStatSampleAtOrBefore(settlement?.captainStatLine, sampleSecond);
            var redStat = captainStat?.redCaptain;
            var blueStat = captainStat?.blueCaptain;

            int redCaptainKills = redStat?.kills ?? CountKillsUpTo(settlement?.redCaptainKills, sampleSecond);
            int blueCaptainKills = blueStat?.kills ?? CountKillsUpTo(settlement?.blueCaptainKills, sampleSecond);
            var sample = FindSampleAtOrBefore(settlement?.settlementList, sampleSecond);
            // 总淘汰取对方阵亡数，不是本队击杀数。
            int redTeamKills = sample?.team2?.deaths ?? 0;
            int blueTeamKills = sample?.team1?.deaths ?? 0;

            SetKillText(redCaptainKillText, redCaptainKills, ref m_LastReviewRedCaptainKills);
            SetKillText(blueCaptainKillText, blueCaptainKills, ref m_LastReviewBlueCaptainKills);
            SetKillText(redTeamKillText, redTeamKills, ref m_LastReviewRedTeamKills);
            SetKillText(blueTeamKillText, blueTeamKills, ref m_LastReviewBlueTeamKills);

            bool redDead = IsCaptainDeadAt(m_RedCaptain, settlement?.blueCaptainKills, sampleSecond);
            bool blueDead = IsCaptainDeadAt(m_BlueCaptain, settlement?.redCaptainKills, sampleSecond);

            // captainStatLine 约 8 秒一条：刚阵亡时「不晚于当前秒」的最新采样还在阵亡之前，阵亡数没算上，
            // 而死亡特效会在下一帧把卡片截成定格灰图。回顾里队长阵亡后不再复活、数据不再变化，
            // 卡片改取不早于当前秒的第一条采样；之后没有采样（如末秒）时仍用原采样。
            var laterStat = redDead || blueDead
                ? FindCaptainStatSampleAtOrAfter(settlement?.captainStatLine, sampleSecond)
                : null;
            var redCardStat = redDead ? laterStat?.redCaptain ?? redStat : redStat;
            var blueCardStat = blueDead ? laterStat?.blueCaptain ?? blueStat : blueStat;
            ApplyReviewCaptainVisual(redCaptainItem, m_RedCaptain, redDead, redCardStat);
            ApplyReviewCaptainVisual(blueCaptainItem, m_BlueCaptain, blueDead, blueCardStat);
        }

        void ApplyReviewCaptainVisual(
            ScoreCardFightPlayerItem item,
            ScoreCardPlayer captain,
            bool isDead,
            ScoreCardCaptainStatEntry stat = null)
        {
            if (item == null || captain == null) return;

            isDead = ApplyCaptainDeadState(item, captain, isDead);
            item.ApplyReviewCombatVisual(captain, isDead, stat);
        }

        bool ApplyCaptainDeadState(ScoreCardFightPlayerItem item, ScoreCardPlayer captain, bool isDead)
        {
            GameObject captainBgEffect = null;
            GameObject captainDeadEffect = null;
            ref Coroutine captainDeadCoroutine = ref m_RedCaptainDeadCoroutine;
            bool? lastDead = null;
            if (captain.teamType == RedTeamType)
            {
                captainBgEffect = redCaptainBgEffect;
                captainDeadEffect = redCaptainDeadEffect;
                captainDeadCoroutine = ref m_RedCaptainDeadCoroutine;
                lastDead = m_RedCaptainDead;
                m_RedCaptainDead = isDead;
            }
            else if (captain.teamType == BlueTeamType)
            {
                captainBgEffect = blueCaptainBgEffect;
                captainDeadEffect = blueCaptainDeadEffect;
                captainDeadCoroutine = ref m_BlueCaptainDeadCoroutine;
                lastDead = m_BlueCaptainDead;
                m_BlueCaptainDead = isDead;
            }

            if (lastDead != isDead)
            {
                if (!isDead)
                {
                    SetCaptainItemVisible(item, true);
                    ShowBgEffect(true, item, captainBgEffect);
                    captainDeadEffect.SafeSetActive(false);
                    if (captain.teamType == RedTeamType) m_ForceRedCaptainDeadState = null;
                    else if (captain.teamType == BlueTeamType) m_ForceBlueCaptainDeadState = null;
                }
                if (captainDeadCoroutine != null)
                {
                    StopCoroutine(captainDeadCoroutine);
                    captainDeadCoroutine = null;
                }
            }

            if (lastDead == false && isDead == true)
            {
                if (captain.teamType == RedTeamType) m_ForceRedCaptainDeadState = false;
                else if (captain.teamType == BlueTeamType) m_ForceBlueCaptainDeadState = false;

                string teamType = captain.teamType;
                var cardSnapshot = captain.teamType == RedTeamType ? redCardSnapshot : blueCardSnapshot;
                captainDeadCoroutine = StartCoroutine(PlayCaptainDeadEffect());
                IEnumerator PlayCaptainDeadEffect()
                {
                    // 协程在 BindCaptainCard 里先于 item.Bind 启动，不等一帧的话截图时卡片上还是旧的 KDA（阵亡数少 1）。
                    yield return null;

                    // 截图前先还原成干净的存活外观：上一次的死亡特效尾部灰底、隐藏的卡片都会污染截图。
                    captainDeadEffect.SafeSetActive(false);
                    SetCaptainItemVisible(item, true);
                    ShowBgEffect(true, item, captainBgEffect);
                    bool texturesReady = ApplyDeadEffectTextures(cardSnapshot, captainDeadEffect, captainBgEffect);
                    captainDeadEffect.SafeSetActive(true);
                    if (texturesReady)
                    {
                        // 特效自带存活到死亡的完整画面：立刻隐藏真实卡片和彩色背景，之后不再切换。
                        captainBgEffect.SafeSetActive(false);
                        SetCaptainItemVisible(item, false);
                        if (teamType == RedTeamType) m_ForceRedCaptainDeadState = null;
                        else if (teamType == BlueTeamType) m_ForceBlueCaptainDeadState = null;
                        yield break;
                    }
                    yield return new WaitForSeconds(1.4f);
                    ShowBgEffect(false, item, captainBgEffect);
                    if (teamType == RedTeamType) m_ForceRedCaptainDeadState = null;
                    else if (teamType == BlueTeamType) m_ForceBlueCaptainDeadState = null;

                    // 特效结束后若回顾停在末秒，不会再触发 ApplyReviewTimelineTime，
                    // 需主动刷回死亡黑白，否则会一直卡在「强制彩色」态。
                    if (IsReviewPlayback)
                        RefreshReviewPlayback();
                    else
                        BindCaptainCard(item, captain);
                }
            }

            if (captain.teamType == RedTeamType)
            {
                if (m_ForceRedCaptainDeadState.HasValue) return m_ForceRedCaptainDeadState.Value;
            }
            else if (captain.teamType == BlueTeamType)
            {
                if (m_ForceBlueCaptainDeadState.HasValue) return m_ForceBlueCaptainDeadState.Value;
            }
            return isDead;
        }

        // 此时卡片仍是存活外观：同一帧内离屏截取存活图和死亡图，再换到死亡特效的卡片贴图上。
        // 截图失败时保持特效自带的贴图并返回 false。
        static bool ApplyDeadEffectTextures(CaptainDeadCardSnapshot snapshot, GameObject deadEffect, GameObject cardBgEffect)
        {
            if (snapshot == null || deadEffect == null) return false;
            try
            {
                snapshot.CaptureDeathSequenceNow(cardBgEffect);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[SuperCaptainTopbar] 队长卡片截图失败，改走普通死亡外观: " + e.Message);
                return false;
            }
            if (snapshot.AliveShot == null || snapshot.DeadShot == null) return false;
            CaptainDeadEffectTextureSwapper.Attach(deadEffect).Apply(snapshot.AliveShot, snapshot.DeadShot, snapshot.CardRect);
            return true;
        }

        static void SetCaptainItemVisible(ScoreCardFightPlayerItem item, bool visible)
        {
            item.SetHiddenByDeathEffect(!visible);
        }

        void ShowBgEffect(bool show, ScoreCardFightPlayerItem item, GameObject captainBgEffect)
        {
            Transform content = item.transform.Find("Content");
            if (content)
            {
                Image img = content.GetComponent<Image>();
                if (img) img.enabled = !show;
            }
            if (show) AlignBgEffectToCard(captainBgEffect, item);
            captainBgEffect.SafeSetActive(show);
        }

        // 背景特效与卡片是 TopCanvas 下各自独立摆放的兄弟节点，卡片宽度或位置变了就会错开，
        // 截图区域（卡片范围）也就和特效对不上。这里让特效按自己的 pivot 边贴齐卡片同侧的边（蓝队 pivot.x=0 贴左边、
        // 红队 pivot.x=1 贴右边），宽度按"卡片宽度 / 特效 Rect 宽度"拉伸，垂直方向对齐卡片中心。
        static void AlignBgEffectToCard(GameObject bgEffect, ScoreCardFightPlayerItem item)
        {
            var effectRect = bgEffect != null ? bgEffect.transform as RectTransform : null;
            var cardRect = item != null ? item.transform as RectTransform : null;
            if (effectRect == null || cardRect == null || effectRect.rect.width <= 0f) return;

            Rect card = cardRect.rect;
            Vector3 edge = cardRect.TransformPoint(new Vector3(Mathf.Lerp(card.xMin, card.xMax, effectRect.pivot.x), card.center.y, 0f));
            effectRect.position = new Vector3(edge.x, edge.y, effectRect.position.z);

            Vector3 scale = effectRect.localScale;
            scale.x = card.width / effectRect.rect.width;
            effectRect.localScale = scale;
        }

        /// <summary>在 captainStatLine（每约 8 秒一条）中取「不晚于当前回顾秒数」的最新一条采样。</summary>
        static ScoreCardCaptainStatSample FindCaptainStatSampleAtOrBefore(
            IList<ScoreCardCaptainStatSample> samples, int relativeSecond)
        {
            if (samples == null) return null;

            ScoreCardCaptainStatSample last = null;
            for (int i = 0; i < samples.Count; i++)
            {
                var sample = samples[i];
                if (sample == null || sample.relativeSecond > relativeSecond) continue;
                if (last == null || sample.relativeSecond >= last.relativeSecond)
                {
                    last = sample;
                }
            }

            return last;
        }

        /// <summary>在 captainStatLine 中取「不早于当前回顾秒数」的第一条采样；没有则返回 null。</summary>
        static ScoreCardCaptainStatSample FindCaptainStatSampleAtOrAfter(
            IList<ScoreCardCaptainStatSample> samples, int relativeSecond)
        {
            if (samples == null) return null;

            ScoreCardCaptainStatSample first = null;
            for (int i = 0; i < samples.Count; i++)
            {
                var sample = samples[i];
                if (sample == null || sample.relativeSecond < relativeSecond) continue;
                if (first == null || sample.relativeSecond < first.relativeSecond)
                {
                    first = sample;
                }
            }

            return first;
        }

        bool IsCaptainDeadAt(ScoreCardPlayer captain, List<ScoreCardCaptainKillEvent> opposingKills, int serverSecond)
        {
            if (captain == null) return false;
            if (ScoreCardSurvivalUtil.IsDeadAtRelativeSecond(captain, serverSecond, m_MatchStartMs))
            {
                return true;
            }

            return IsVestKilledBy(opposingKills, captain.vestId, serverSecond);
        }

        static void SetKillText(TMP_Text text, int value, ref int last)
        {
            if (text == null || last == value) return;
            last = value;
            text.text = value.ToString();
        }

        static int CountKillsUpTo(IList<ScoreCardCaptainKillEvent> kills, int relativeSecond)
        {
            if (kills == null) return 0;

            int count = 0;
            for (int i = 0; i < kills.Count; i++)
            {
                if (kills[i] != null && kills[i].relativeSecond <= relativeSecond)
                {
                    count++;
                }
            }

            return count;
        }

        static ScoreCardSettlementSample FindSampleAtOrBefore(
            IList<ScoreCardSettlementSample> samples, int relativeSecond)
        {
            if (samples == null) return null;

            ScoreCardSettlementSample last = null;
            for (int i = 0; i < samples.Count; i++)
            {
                var sample = samples[i];
                if (sample == null || sample.time > relativeSecond) continue;
                if (last == null || sample.time >= last.time)
                {
                    last = sample;
                }
            }

            return last;
        }

        static bool IsVestKilledBy(IList<ScoreCardCaptainKillEvent> kills, int vestId, int relativeSecond)
        {
            if (kills == null || vestId <= 0) return false;

            for (int i = 0; i < kills.Count; i++)
            {
                var kill = kills[i];
                if (kill != null && kill.vestId == vestId && kill.relativeSecond <= relativeSecond)
                {
                    return true;
                }
            }

            return false;
        }

        static int ResolveTeamDeathNum(ScoreCardMatchData match, int teamIndex, List<ScoreCardPlayer> team)
        {
            if (match != null
                && match.TryGetTeamCombatStats(teamIndex, out _, out _, out _, out int beKill, out _))
            {
                return beKill;
            }

            return SumTeamBeKillNum(team);
        }

        static int SumTeamBeKillNum(List<ScoreCardPlayer> team)
        {
            if (team == null) return 0;

            int sum = 0;
            for (int i = 0; i < team.Count; i++)
            {
                if (team[i] != null) sum += team[i].beKillNum;
            }

            return sum;
        }

        static List<ScoreCardPlayer> ResolveTeamPlayers(
            ScoreCardMatchData matchData, string teamType, List<ScoreCardPlayer> teamList)
        {
            if (teamList != null && teamList.Count > 0) return teamList;

            var result = new List<ScoreCardPlayer>();
            if (matchData?.playerList == null) return result;

            for (int i = 0; i < matchData.playerList.Count; i++)
            {
                var player = matchData.playerList[i];
                if (player != null && player.teamType == teamType)
                {
                    result.Add(player);
                }
            }

            return result;
        }
    }
}
