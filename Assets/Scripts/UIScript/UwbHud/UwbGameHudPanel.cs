using System.Collections.Generic;
using DG.Tweening;
using LetsPiu.Character;
using LetsPiu.Character.Uwb;
using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.UI.ScoreCardRuntime;
using LetsPiu.UIDefine;
using UnityEngine;

namespace LetsPiu.UI
{
    /// <summary>
    /// UWB 单屏比分牌「游戏中」HUD：顶栏、底部队员卡（10/20/40 档）、头顶标牌。
    /// 底栏按开局参赛人数锁档（策划 P10–12），本局不随存活人数换档。
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class UwbGameHudPanel : AbstractPanel
    {
        const float ChromeIntroDuration = 0.45f;
        const float TopIntroSlide = 90f;
        const float BottomIntroSlide = 140f;

        [SerializeField] UwbHudTopBar topBar;
        [SerializeField] RectTransform tagLayer;
        [SerializeField] UwbPlayerTagItem tagTemplate;
        [SerializeField] UwbPlayerCardItem[] redCards;
        [SerializeField] UwbPlayerCardItem[] blueCards;
        [SerializeField] GameObject bottomBar;
        [SerializeField] float chromeIntroDuration = ChromeIntroDuration;

        [Tooltip("标牌底边中点相对人物头顶挂点的偏移（画布单位，向上为正）")]
        [SerializeField] Vector2 tagOffset = new Vector2(0f, 6f);

        readonly List<VenuePlayerView> m_Views = new List<VenuePlayerView>(32);
        readonly Dictionary<int, UwbHudPlayer> m_Players = new Dictionary<int, UwbHudPlayer>();
        readonly Dictionary<int, UwbPlayerTagItem> m_Tags = new Dictionary<int, UwbPlayerTagItem>();
        readonly List<UwbHudPlayer> m_Red = new List<UwbHudPlayer>(32);
        readonly List<UwbHudPlayer> m_Blue = new List<UwbHudPlayer>(32);
        readonly List<int> m_Gone = new List<int>(8);
        readonly HashSet<int> m_Seen = new HashSet<int>();

        VenuePlayerSync m_Sync;
        Camera m_Camera;
        Canvas m_Canvas;
        bool m_TagOrderDirty;
        float m_OpenTime;

        UwbHudRosterMode m_Mode = UwbHudRosterMode.Ten;
        bool m_UnifiedActive;
        bool m_BattleRoyaleActive;
        bool m_AllianceActive;
        // 联盟对战每队上方留给「队伍 · 存活 N/M」小字的高度（画布单位），行与行之间同样拉开
        const float AllianceLabelBand = 4f;
        int m_LayoutRows = 1;
        float m_LayoutStep;
        float m_LayoutCardW;
        float m_LayoutRowStep;
        readonly List<UnifiedEntry> m_UnifiedEntries = new List<UnifiedEntry>();
        readonly UwbTeamAliveBadges m_AliveBadges = new UwbTeamAliveBadges();
        bool m_ModeLocked;
        const float CardGap = 3f;
        const float UnifiedCardGap = 9f;

        int m_PeakRoster;
        int m_SeenRosterEpoch = -1;
        bool m_BaselineReady;
        Vector2 m_RedOrigin;
        Vector2 m_BlueOrigin;
        float m_BaseCardW;
        float m_BaseCardH;
        float m_BaseStep;
        float m_RedStepSign = 1f;
        float m_BlueStepSign = 1f;
        Vector3 m_BaseScale = Vector3.one;

        RectTransform m_TopRoot;
        RectTransform m_BottomRt;
        RectTransform m_Bezel;
        CanvasGroup m_BottomGroup;
        CanvasGroup m_BezelGroup;
        Vector2 m_TopRest;
        Vector2 m_BottomRest;
        bool m_ChromeRestCaptured;
        bool m_TopBandAttached;
        bool m_WasWaiting;
        bool m_ChromeShown;
        bool m_IntroPlaying;
        Sequence m_IntroSeq;

        /// <summary>
        /// 从顶栏节点向上找到 UwbHudTopBarRoot；找不到则退回传入节点自身（或父节点）。
        /// </summary>
        public static RectTransform ResolveTopBarRoot(Transform from)
        {
            Transform t = from;
            while (t != null)
            {
                if (t.name == "UwbHudTopBarRoot")
                    return t as RectTransform;
                t = t.parent;
            }

            if (from != null && from.parent != null)
                return from.parent as RectTransform;
            return from as RectTransform;
        }

        public override void OnOpen(object[] args)
        {
            base.OnOpen(args);
            m_OpenTime = Time.time;
            m_ModeLocked = false;
            m_PeakRoster = 0;
            m_SeenRosterEpoch = UwbHudData.RosterLayoutEpoch;
            m_WasWaiting = UwbHudData.IsPreMatchWait;
            m_ChromeShown = false;
            m_IntroPlaying = false;
            KillChromeIntro();
            EnsureUiCamera();
            CaptureBaselineIfNeeded();
            EnsureKillFeed();
            EnsureChromeTargets();
            if (tagTemplate != null)
                tagTemplate.gameObject.SetActive(false);
            Refresh();
        }

        public override void OnClose()
        {
            KillChromeIntro();
            ReleaseSync();
            base.OnClose();
        }

        protected override void OnDisable()
        {
            KillChromeIntro();
            ReleaseSync();
            base.OnDisable();
        }

        public static void EnsureUiCamera()
        {
            if (UIRoot.S == null || UIRoot.S.uiCamera == null)
                return;

            Camera uiCamera = UIRoot.S.uiCamera;
            if (!uiCamera.gameObject.activeSelf)
                uiCamera.gameObject.SetActive(true);

            // 模式顶栏里的嵌套 TopCanvas（World/Camera）也要挂 uiCamera；
            // 只修 root 时，超级队长等顶栏血条网格会落到 MainCamera，被剔掉 UI 层后只剩背景轨。
            foreach (Canvas canvas in UIRoot.S.GetComponentsInChildren<Canvas>(true))
            {
                if (canvas.renderMode == RenderMode.ScreenSpaceOverlay)
                    continue;
                if (canvas.worldCamera != uiCamera)
                    canvas.worldCamera = uiCamera;
            }

            uiCamera.gameObject.tag = "Untagged";

            if (Camera.main != null)
                Camera.main.cullingMask &= ~uiCamera.cullingMask;

            LetsPiu.Base.AudioListenerGuard.EnsureSingle();
        }

        void ReleaseSync()
        {
            if (m_Sync != null)
                m_Sync.ShowWorldStatus = true;
            m_Sync = null;
        }

        void LateUpdate()
        {
            Refresh();
        }

        void Refresh()
        {
            bool waiting = UwbHudData.IsPreMatchWait;
            UpdateMatchChrome(waiting);

            if (!BindSync())
                return;

            bool hasMatch = ScoreCardRuntime.ScoreCardMatchDataHub.Current != null
                            || ScoreCardRuntime.ScoreCardModeMockHost.IsRunning;
            UwbHudData.UseMock = !hasMatch && IsMockSource();
            CollectPlayers();
            if (UwbHudData.UseMock)
                UwbHudMock.Apply(m_Players.Values, Time.time - m_OpenTime);

            if (!waiting)
            {
                RefreshCards();
                RefreshTags();
            }
        }

        /// <summary>
        /// 赛前打开：共用本面板顶栏（含 TopBand），只藏底栏/标牌。
        /// </summary>
        public static void ApplyPrematchTopChrome()
        {
            if (UIModule.S == null)
                return;
            var hud = UIModule.S.FindPanel(UIID.UwbGameHudPanel) as UwbGameHudPanel;
            if (hud != null)
                hud.ShowPrematchTopChrome();
        }

        /// <summary>
        /// 赛前收起开始：顶栏（TopBand+TopBar）先移出再移入，底栏同步移入。
        /// </summary>
        public static void NotifyMatchChromeIntro()
        {
            if (UIModule.S == null)
                return;
            var hud = UIModule.S.FindPanel(UIID.UwbGameHudPanel) as UwbGameHudPanel;
            if (hud != null)
                hud.TryPlayChromeIntroAfterPrematch();
        }

        public static void RefreshPrematchTopBar()
        {
            if (UIModule.S == null)
                return;
            var hud = UIModule.S.FindPanel(UIID.UwbGameHudPanel) as UwbGameHudPanel;
            if (hud == null || hud.topBar == null)
                return;
            hud.topBar.SetTaskBarVisible(false);
            hud.topBar.Refresh();
        }

        void TryPlayChromeIntroAfterPrematch()
        {
            if (m_IntroPlaying)
                return;
            m_WasWaiting = false;
            PlayPrematchToMatchChrome();
        }

        void UpdateMatchChrome(bool waiting)
        {
            EnsureChromeTargets();

            if (tagLayer != null && tagLayer.gameObject.activeSelf == waiting)
                tagLayer.gameObject.SetActive(!waiting);

            if (waiting)
            {
                m_WasWaiting = true;
                if (!m_IntroPlaying)
                {
                    KillChromeIntro();
                    ShowPrematchTopChrome();
                }
                return;
            }

            if (m_WasWaiting)
            {
                m_WasWaiting = false;
                if (!m_IntroPlaying)
                    PlayPrematchToMatchChrome();
            }
            else if (!m_ChromeShown && !m_IntroPlaying)
            {
                ShowMatchChromeSnap();
            }

            if (topBar != null && m_TopRoot != null && m_ChromeShown && !m_IntroPlaying)
            {
                m_TopRoot.SetAsLastSibling();
                topBar.SetTaskBarVisible(false);
                topBar.Refresh();
            }
        }

        void EnsureKillFeed()
        {
            var feed = UwbKillFeedHost.EnsureOn(transform);
            bool fighting = !UwbHudData.IsPreMatchWait;
            feed?.SetVisibleForFighting(fighting);
        }

        void EnsureChromeTargets()
        {
            if (topBar != null && m_TopRoot == null)
                m_TopRoot = ResolveTopBarRoot(topBar.transform);

            if (m_TopRoot != null && m_TopRoot.GetComponent<UwbModeTopBarHost>() == null)
                m_TopRoot.gameObject.AddComponent<UwbModeTopBarHost>();

            EnsureKillFeed();
            UwbHighlightHost.EnsureOn(transform);

            if (bottomBar != null && m_BottomRt == null)
                m_BottomRt = bottomBar.transform as RectTransform;

            if (m_Bezel == null)
            {
                Transform bezel = transform.Find("Frame/Bezel");
                if (bezel != null)
                    m_Bezel = bezel as RectTransform;
            }

            EnsureTopBandUnderTopRoot();

            // 顶栏含比分条嵌套 Canvas/粒子，不能挂 CanvasGroup，否则特效会被裁切或显示不全。
            StripCanvasGroup(m_TopRoot != null ? m_TopRoot.gameObject : null);
            if (m_BottomRt != null)
                m_BottomGroup = EnsureCanvasGroup(m_BottomRt.gameObject);
            if (m_Bezel != null)
                m_BezelGroup = EnsureCanvasGroup(m_Bezel.gameObject);

            if (m_ChromeRestCaptured)
                return;

            if (m_TopRoot != null)
                m_TopRest = m_TopRoot.anchoredPosition;
            if (m_BottomRt != null)
                m_BottomRest = m_BottomRt.anchoredPosition;
            m_ChromeRestCaptured = true;
        }

        /// <summary>
        /// TopBand 是顶栏深色底，应与 TopBarRoot 同进同出；Bezel 仍留在 Frame。
        /// </summary>
        void EnsureTopBandUnderTopRoot()
        {
            if (m_TopRoot == null || m_TopBandAttached)
                return;

            Transform frame = transform.Find("Frame");
            Transform band = frame != null ? frame.Find("TopBand") : null;
            if (band == null)
                band = transform.Find("Frame/TopBand");
            if (band == null)
                return;

            band.SetParent(m_TopRoot, true);
            band.SetAsFirstSibling();
            m_TopBandAttached = true;
        }

        void ShowPrematchTopChrome()
        {
            EnsureChromeTargets();
            KillChromeIntro();
            m_ChromeShown = true;
            m_IntroPlaying = false;

            if (m_TopRoot != null)
            {
                m_TopRoot.gameObject.SetActive(true);
                m_TopRoot.anchoredPosition = m_TopRest;
                m_TopRoot.SetAsLastSibling();
                RefreshTopBarSorting();
            }

            if (topBar != null)
            {
                topBar.SetTaskBarVisible(false);
                topBar.Refresh();
            }

            if (m_BottomRt != null)
            {
                m_BottomRt.anchoredPosition = m_BottomRest;
                if (m_BottomGroup != null)
                    m_BottomGroup.alpha = 1f;
                if (m_BottomRt.gameObject.activeSelf)
                    m_BottomRt.gameObject.SetActive(false);
            }

            SetBezelAlpha(1f);
        }

        /// <summary>
        /// 赛前→比赛：顶栏整体（含 TopBand）上移收起再下移入场，底栏同时移入；Bezel 同步淡出再淡入。
        /// </summary>
        void PlayPrematchToMatchChrome()
        {
            KillChromeIntro();
            EnsureChromeTargets();
            m_IntroPlaying = true;
            m_ChromeShown = true;

            float dur = Mathf.Max(0.05f, chromeIntroDuration);
            float half = dur * 0.5f;
            float topSlide = m_TopRoot != null
                ? Mathf.Max(TopIntroSlide, m_TopRoot.rect.height + 20f)
                : TopIntroSlide;
            Vector2 topUp = m_TopRest + new Vector2(0f, topSlide);

            if (m_TopRoot != null)
            {
                m_TopRoot.gameObject.SetActive(true);
                m_TopRoot.SetAsLastSibling();
                m_TopRoot.anchoredPosition = m_TopRest;
                RefreshTopBarSorting();
            }

            if (topBar != null)
            {
                topBar.SetTaskBarVisible(false);
                topBar.Refresh();
            }

            SetBezelAlpha(1f);

            m_IntroSeq = DOTween.Sequence().SetUpdate(true).SetLink(gameObject)
                .OnComplete(() =>
                {
                    m_IntroPlaying = false;
                    SetBezelAlpha(1f);
                    RefreshTopBarSorting();
                });

            if (m_TopRoot != null)
            {
                m_IntroSeq.Append(m_TopRoot.DOAnchorPos(topUp, half).SetEase(Ease.InCubic));
                m_IntroSeq.Append(m_TopRoot.DOAnchorPos(m_TopRest, half).SetEase(Ease.OutCubic));
            }

            if (m_BezelGroup != null)
            {
                m_IntroSeq.Insert(0f, m_BezelGroup.DOFade(0f, half).SetEase(Ease.InCubic));
                m_IntroSeq.Insert(half, m_BezelGroup.DOFade(1f, half).SetEase(Ease.OutCubic));
            }

            if (m_BottomRt != null)
            {
                float bottomSlide = Mathf.Max(BottomIntroSlide, m_BottomRt.rect.height + 20f);
                m_BottomRt.gameObject.SetActive(true);
                m_BottomRt.anchoredPosition = m_BottomRest + new Vector2(0f, -bottomSlide);
                if (m_BottomGroup != null)
                    m_BottomGroup.alpha = 0f;
                // 底栏与顶栏下半段移入对齐
                m_IntroSeq.Insert(half, m_BottomRt.DOAnchorPos(m_BottomRest, half).SetEase(Ease.OutCubic));
                if (m_BottomGroup != null)
                    m_IntroSeq.Insert(half, m_BottomGroup.DOFade(1f, half).SetEase(Ease.OutCubic));
            }
        }

        void ShowMatchChromeSnap()
        {
            KillChromeIntro();
            m_ChromeShown = true;
            m_IntroPlaying = false;

            if (m_TopRoot != null)
            {
                m_TopRoot.gameObject.SetActive(true);
                m_TopRoot.anchoredPosition = m_TopRest;
                m_TopRoot.SetAsLastSibling();
                RefreshTopBarSorting();
            }

            if (m_BottomRt != null)
            {
                m_BottomRt.gameObject.SetActive(true);
                m_BottomRt.anchoredPosition = m_BottomRest;
                if (m_BottomGroup != null)
                    m_BottomGroup.alpha = 1f;
            }

            SetBezelAlpha(1f);
        }

        void SetBezelAlpha(float alpha)
        {
            if (m_BezelGroup != null)
                m_BezelGroup.alpha = alpha;
        }

        void RefreshTopBarSorting()
        {
            if (m_TopRoot == null)
                return;
            var scoreBar = m_TopRoot.GetComponentInChildren<UwbScoreBar>(true);
            if (scoreBar != null)
                scoreBar.RefreshSorting();
        }

        void KillChromeIntro()
        {
            if (m_IntroSeq != null && m_IntroSeq.IsActive())
                m_IntroSeq.Kill();
            m_IntroSeq = null;
            m_IntroPlaying = false;
            if (m_TopRoot != null)
                m_TopRoot.DOKill();
            if (m_BottomRt != null)
                m_BottomRt.DOKill();
            if (m_BottomGroup != null)
                m_BottomGroup.DOKill();
            if (m_BezelGroup != null)
                m_BezelGroup.DOKill();
        }

        static void StripCanvasGroup(GameObject go)
        {
            if (go == null)
                return;
            var cg = go.GetComponent<CanvasGroup>();
            if (cg != null)
                Destroy(cg);
        }

        static CanvasGroup EnsureCanvasGroup(GameObject go)
        {
            var cg = go.GetComponent<CanvasGroup>();
            if (cg == null)
                cg = go.AddComponent<CanvasGroup>();
            return cg;
        }

        bool BindSync()
        {
            VenuePlayerSync sync = VenuePlayerSync.Current;
            if (sync == null)
                return false;
            if (m_Sync != sync)
            {
                if (m_Sync != null)
                    m_Sync.ShowWorldStatus = true;
                m_Sync = sync;
            }

            if (m_Sync.ShowWorldStatus)
                m_Sync.ShowWorldStatus = false;
            return true;
        }

        static bool IsMockSource()
        {
            UwbRuntime runtime = FindObjectOfType<UwbRuntime>();
            return runtime != null && runtime.ActiveMode == UwbSourceMode.Mock;
        }

        void CollectPlayers()
        {
            m_Views.Clear();
            m_Sync.CollectViews(m_Views);

            m_Seen.Clear();
            for (int i = 0; i < m_Views.Count; i++)
            {
                VenuePlayerView view = m_Views[i];
                if (!m_Players.TryGetValue(view.Id, out UwbHudPlayer player))
                {
                    player = new UwbHudPlayer { number = view.Id };
                    m_Players.Add(view.Id, player);
                    m_TagOrderDirty = true;
                }

                m_Seen.Add(view.Id);
                player.team = view.Team;
                player.name = view.DisplayName;
                player.hp = view.Hp;
                player.maxHp = view.MaxHp;
                if (ScoreCardCombatState.TryGet(view.Id, out var combat) && combat.hp > 0)
                {
                    player.armor = combat.armor;
                    player.hasRedBuff = combat.hasRedBuff;
                    player.hasBlueBuff = combat.hasBlueBuff;
                }
                else
                {
                    player.armor = 0;
                    player.hasRedBuff = false;
                    player.hasBlueBuff = false;
                }
                player.locationLost = view.LocationLost;
                player.headWorld = view.HeadWorldPosition;
                player.avatar = UwbHudData.GetAvatar(view.Id);
                if (UwbHudData.TryGetStats(view.Id, out UwbHudData.PlayerStats stats))
                {
                    player.kills = stats.kills;
                    player.deaths = stats.deaths;
                    player.reviveSeconds = stats.reviveSeconds;
                }
            }

            m_Gone.Clear();
            foreach (int id in m_Players.Keys)
            {
                if (!m_Seen.Contains(id))
                    m_Gone.Add(id);
            }

            for (int i = 0; i < m_Gone.Count; i++)
            {
                int id = m_Gone[i];
                m_Players.Remove(id);
                if (m_Tags.TryGetValue(id, out UwbPlayerTagItem tag))
                {
                    Destroy(tag.gameObject);
                    m_Tags.Remove(id);
                }
            }
        }

        void RefreshCards()
        {
            m_Red.Clear();
            m_Blue.Clear();
            foreach (UwbHudPlayer player in m_Players.Values)
                (player.IsRed ? m_Red : m_Blue).Add(player);
            m_Red.Sort(CompareByNumber);
            m_Blue.Sort(CompareByNumber);

            UpdateRosterMode(m_Players.Count);
            int slots = UwbHudRosterModeUtil.SlotsPerTeam(m_Mode);

            string modeType = ScoreCardModeRegistry.Current.modeType;
            // 大逃杀全员在红队：不分红蓝左右，所有人一整排居中（最多 40 张）
            bool battleRoyale = modeType == ScoreCardGameMode.BattleRoyale;
            bool unified = modeType == ScoreCardGameMode.Alliance || modeType == ScoreCardGameMode.SpeedShooting
                || battleRoyale;
            bool alliance = modeType == ScoreCardGameMode.Alliance;
            if (unified != m_UnifiedActive || alliance != m_AllianceActive || battleRoyale != m_BattleRoyaleActive)
            {
                m_UnifiedActive = unified;
                m_AllianceActive = alliance;
                m_BattleRoyaleActive = battleRoyale;
                ApplyAllianceBarHeight(alliance);
                if (!unified)
                {
                    ClearCardOverrides(redCards);
                    ClearCardOverrides(blueCards);
                }

                if (m_BaselineReady)
                    ApplyRosterLayout(m_Mode);
                else if (!alliance)
                    ApplyBattleRoyaleBarHeight(battleRoyale && m_Mode == UwbHudRosterMode.Forty);
            }

            if (unified)
            {
                bool range = modeType == ScoreCardGameMode.SpeedShooting;
                if (battleRoyale)
                {
                    RefreshUnifiedCards(false, slots);
                    m_AliveBadges.Hide();
                }
                else if (range)
                {
                    RefreshUnifiedCards(true, slots);
                    m_AliveBadges.Hide();
                }
                else
                {
                    RefreshAllianceColumns(slots);
                }

                return;
            }

            FillCards(redCards, m_Red, slots);
            FillCards(blueCards, m_Blue, slots);
            m_AliveBadges.Refresh(redCards, blueCards, m_Players.Values, 0, null);
        }

        sealed class UnifiedEntry
        {
            public UwbHudPlayer hud;
            public ScoreCardPlayer card;
            public int sortKey;
        }

        static void ClearCardOverrides(UwbPlayerCardItem[] cards)
        {
            if (cards == null)
                return;
            for (int i = 0; i < cards.Length; i++)
            {
                if (cards[i] != null)
                    cards[i].ClearOverride();
            }
        }

        // 竞速靶场 / 联盟对战：不分红蓝左右，所有人一整排居中（超过一行容量时多行）
        void RefreshUnifiedCards(bool range, int slots)
        {
            ScoreCardMatchData match = ScoreCardMatchDataHub.Current;
            m_UnifiedEntries.Clear();
            foreach (UwbHudPlayer hud in m_Players.Values)
            {
                ScoreCardPlayer sc = ScoreCardPlayerMergeUtil.FindPlayer(match, hud.number);
                int key = hud.number;
                if (range)
                {
                    if (sc != null && sc.seqNo > 0)
                        key = sc.seqNo;
                }
                // 非竞速（大逃杀）：全员同队，只按编号排
                m_UnifiedEntries.Add(new UnifiedEntry { hud = hud, card = sc, sortKey = key });
            }

            m_UnifiedEntries.Sort((a, b) => a.sortKey.CompareTo(b.sortKey));

            // 与 S4 页一致：有人在挑战时只有他是上场中；前一位已离场时，服务器数组顺序里第一个没结束的玩家就是准备上场的那位
            int nextUpId = 0;
            if (range && match?.playerList != null)
            {
                int firstUnfinished = 0;
                foreach (ScoreCardPlayer p in match.playerList)
                {
                    if (p == null || p.rangeStatus == 3 || p.rangeStatus == 4)
                        continue;
                    if (p.rangeStatus == 2)
                    {
                        firstUnfinished = 0;
                        nextUpId = 0;
                        break;
                    }

                    if (firstUnfinished == 0)
                        firstUnfinished = p.id;
                }

                nextUpId = firstUnfinished;
            }

            int capacity = slots * 2;
            int n = Mathf.Min(m_UnifiedEntries.Count, capacity);
            int rows = Mathf.Max(1, m_LayoutRows);
            float step = Mathf.Abs(m_LayoutStep);
            // 卡片锚点在左下角：整条底栏内容区 = 10 人档 10 列（9 个步长 + 一张卡宽），取其中点
            // 底栏背景与屏幕同宽居中：取卡片父节点的水平中心换算成卡片锚点坐标
            float centerX = 0f;
            UwbPlayerCardItem refCard = GetCard(redCards, 0);
            if (refCard != null && refCard.Rect.parent is RectTransform parentRt)
                centerX = (0.5f - refCard.Rect.anchorMin.x) * parentRt.rect.width;
            float cardVisualW = m_LayoutCardW * m_BaseScale.x;
            int perRow = Mathf.CeilToInt(n / (float)rows);

            for (int i = 0; i < capacity; i++)
            {
                // 大逃杀全员红队：整排都用红队模板的卡片；竞速靶场仍是前半红队卡、后半蓝队卡
                UwbPlayerCardItem item = !range || i < slots ? GetCard(redCards, i) : GetCard(blueCards, i - slots);
                if (item == null)
                    continue;
                if (i >= n)
                {
                    item.ClearOverride();
                    item.gameObject.SetActive(false);
                    continue;
                }

                UnifiedEntry e = m_UnifiedEntries[i];
                int row = i / perRow;
                int col = i % perRow;
                int inRow = Mathf.Min(perRow, n - row * perRow);
                RectTransform rt = item.Rect;
                rt.anchoredPosition = new Vector2(
                    centerX - ((inRow - 1) * step + cardVisualW) * 0.5f + col * step,
                    m_RedOrigin.y + (rows - 1 - row) * m_LayoutRowStep);

                item.Apply(e.hud);
                if (range)
                    ApplyRangeCard(item, e.card, nextUpId > 0 && e.hud.number == nextUpId);
                else
                {
                    // 全员红队：用积分模式同款红色圆角描边，不加底部色条
                    item.SetOverride(null, e.hud.IsDead ? 0.5f : 1f, null);
                }
            }
        }

        const float AllianceSectionGap = 16f;
        // 联盟底栏可用宽度（底栏背景约 1900，左右各留边框）与向下多用的高度
        const float AllianceUsableWidth = 1840f;
        const float AllianceExtraDown = 10f;
        // 联盟底栏背景向上加高，给两行大一点的卡片和队伍角标
        const float AllianceBarExtraUp = 44f;
        const float AllianceCardGap = 6f;
        // 大逃杀 20/40 人档按底栏整宽排，卡片接近联盟 40 人档，不再挤在半宽里
        const float BattleRoyaleUsableWidth = 1840f;
        const float BattleRoyaleCardGap = 6f;
        float m_BarBaseHeight;
        const float AllianceMinCardWidth = 60f;
        int m_AllianceLayoutKey = -1;

        /// <summary>
        /// 联盟对战底栏：每支队伍各占一栏（2~5 队平分底栏宽度），栏内按最大队伍人数决定单行或双行，
        /// 每队剩余人数固定贴在本队一栏的左上角。
        /// </summary>
        // 联盟对战底栏背景（Bg + Frame）向上加高，离开联盟时还原
        void ApplyAllianceBarHeight(bool alliance)
        {
            ApplyBottomBarExtraHeight(alliance ? AllianceBarExtraUp : 0f);
        }

        // 大逃杀 40 人两行卡片要接近联盟尺寸，底栏同样加高
        void ApplyBattleRoyaleBarHeight(bool tall)
        {
            ApplyBottomBarExtraHeight(tall ? AllianceBarExtraUp : 0f);
        }

        void ApplyBottomBarExtraHeight(float extra)
        {
            UwbPlayerCardItem card = GetCard(redCards, 0);
            Transform bar = card != null ? card.transform.parent : null;
            if (bar == null)
                return;
            foreach (string childName in new[] { "Bg", "Frame" })
            {
                var rt = bar.Find(childName) as RectTransform;
                if (rt == null)
                    continue;
                if (m_BarBaseHeight <= 0f)
                    m_BarBaseHeight = rt.sizeDelta.y;
                Vector2 size = rt.sizeDelta;
                size.y = m_BarBaseHeight + extra;
                rt.sizeDelta = size;
            }
        }

        // 20 人一排、40 人两排，都按底栏可用宽度均分；40 人档高度跟联盟两行卡片对齐
        void ApplyBattleRoyaleCardSize(UwbHudRosterMode mode, ref float cardW, ref float cardH, ref float step, ref float rowStep)
        {
            if (mode == UwbHudRosterMode.Ten)
                return;

            // 大逃杀不分红蓝，20/40 人档都是每排 20 张
            int cols = 20;
            float gap = BattleRoyaleCardGap;
            float cardVisW = (BattleRoyaleUsableWidth - (cols - 1) * gap) / cols;
            cardW = cardVisW / m_BaseScale.x;
            step = cardVisW + gap;
            if (mode == UwbHudRosterMode.Forty)
            {
                float totalVisH = m_BaseCardH * m_BaseScale.y + AllianceExtraDown + AllianceBarExtraUp - AllianceLabelBand;
                cardH = (totalVisH - gap) * 0.5f / m_BaseScale.y;
                rowStep = cardH * m_BaseScale.y + gap;
            }
        }

        void RefreshAllianceColumns(int slots)
        {
            ScoreCardMatchData match = ScoreCardMatchDataHub.Current;
            m_UnifiedEntries.Clear();
            foreach (UwbHudPlayer hud in m_Players.Values)
            {
                ScoreCardPlayer sc = ScoreCardPlayerMergeUtil.FindPlayer(match, hud.number);
                int team = 0;
                if (sc != null && int.TryParse(sc.teamType, out int t))
                    team = t;
                m_UnifiedEntries.Add(new UnifiedEntry { hud = hud, card = sc, sortKey = team * 1000 + hud.number });
            }

            m_UnifiedEntries.Sort((a, b) => a.sortKey.CompareTo(b.sortKey));
            int capacity = slots * 2;
            int n = Mathf.Min(m_UnifiedEntries.Count, capacity);
            m_AliveBadges.BeginCollect();

            // 统计队伍数与最大队伍人数
            int teamCount = 0;
            int maxTeam = 0;
            int run = 0;
            int lastTeam = int.MinValue;
            for (int i = 0; i < n; i++)
            {
                int team = m_UnifiedEntries[i].sortKey / 1000;
                if (team != lastTeam)
                {
                    teamCount++;
                    lastTeam = team;
                    run = 0;
                }

                run++;
                if (run > maxTeam)
                    maxTeam = run;
            }

            UwbPlayerCardItem refCard = GetCard(redCards, 0);
            if (n == 0 || teamCount == 0 || refCard == null)
            {
                for (int i = 0; i < capacity; i++)
                {
                    UwbPlayerCardItem it = i < slots ? GetCard(redCards, i) : GetCard(blueCards, i - slots);
                    if (it != null)
                        it.gameObject.SetActive(false);
                }

                m_AliveBadges.ApplyAlliance(null);
                return;
            }

            float scaleX = m_BaseScale.x;
            float scaleY = m_BaseScale.y;
            float usableW = AllianceUsableWidth;
            float gap = AllianceCardGap;
            float sectionW = (usableW - (teamCount - 1) * AllianceSectionGap) / teamCount;

            int rows = 1;
            int cols = maxTeam;
            float cardVisW = (sectionW - (cols - 1) * gap) / cols;
            if (cardVisW < AllianceMinCardWidth && maxTeam > 1)
            {
                rows = 2;
                cols = Mathf.CeilToInt(maxTeam / 2f);
                cardVisW = (sectionW - (cols - 1) * gap) / cols;
            }

            // 角标只在每队第一行上方，行间不用留空；整体向下多用一点高度
            float totalVisH = m_BaseCardH * scaleY + AllianceExtraDown + AllianceBarExtraUp - AllianceLabelBand;
            float cardH = (rows == 1 ? totalVisH : (totalVisH - gap) * 0.5f) / scaleY;
            float cardW = cardVisW / scaleX;
            float step = cardVisW + gap;
            float rowStep = cardH * scaleY + gap;

            int key = teamCount * 10000 + rows * 1000 + cols * 10 + (int)m_Mode;
            bool relayout = key != m_AllianceLayoutKey;
            m_AllianceLayoutKey = key;

            float centerX = 0f;
            if (refCard.Rect.parent is RectTransform parentRt)
                centerX = (0.5f - refCard.Rect.anchorMin.x) * parentRt.rect.width;
            float left = centerX - usableW * 0.5f;

            int idx = 0;
            int sectionIdx = -1;
            lastTeam = int.MinValue;
            int inTeam = 0;
            for (int i = 0; i < capacity; i++)
            {
                UwbPlayerCardItem item = i < slots ? GetCard(redCards, i) : GetCard(blueCards, i - slots);
                if (item == null)
                    continue;
                if (i >= n)
                {
                    item.ClearOverride();
                    item.gameObject.SetActive(false);
                    continue;
                }

                UnifiedEntry e = m_UnifiedEntries[i];
                int team = e.sortKey / 1000;
                if (team != lastTeam)
                {
                    lastTeam = team;
                    sectionIdx++;
                    inTeam = 0;
                }

                int row = inTeam / cols;
                int col = inTeam % cols;
                inTeam++;

                RectTransform rt = item.Rect;
                if (relayout)
                {
                    rt.localScale = m_BaseScale;
                    rt.sizeDelta = new Vector2(cardW, cardH);
                    item.ApplyRosterDensity(m_Mode, false, cardW, cardH);
                }

                rt.anchoredPosition = new Vector2(
                    left + sectionIdx * (sectionW + AllianceSectionGap) + col * step,
                    m_RedOrigin.y - AllianceExtraDown + (rows - 1 - row) * rowStep);

                item.Apply(e.hud);
                Color c = LetsPiu.UI.ScoreCardCommon.AllianceTeamUtil.TeamColor(team);
                item.SetOverride(null, e.hud.IsDead ? 0.5f : 1f, c);
                m_AliveBadges.Collect(team, e.hud.IsDead, item);
                idx++;
            }

            m_AliveBadges.ApplyAlliance(refCard.transform.parent);
        }

        static UwbPlayerCardItem GetCard(UwbPlayerCardItem[] cards, int index)
        {
            return cards != null && index < cards.Length ? cards[index] : null;
        }

        // 边框三种状态：未上场灰、上场中或准备上场金黄、已结束绿
        static readonly Color RangeBorderWaiting = new Color(0.55f, 0.6f, 0.68f);
        static readonly Color RangeBorderActive = new Color(1f, 0.8f, 0.15f);
        static readonly Color RangeBorderDone = new Color(0.3f, 0.85f, 0.45f);

        void ApplyRangeCard(UwbPlayerCardItem item, ScoreCardPlayer sc, bool nextUp)
        {
            string text = "等待上场";
            float alpha = 0.6f;
            float scale = 1f;
            Color border = RangeBorderWaiting;
            if (nextUp)
            {
                text = "准备上场";
                alpha = 1f;
                border = RangeBorderActive;
            }

            if (sc != null)
            {
                switch (sc.rangeStatus)
                {
                    case 2:
                        text = "挑战中";
                        alpha = 1f;
                        scale = 1.12f;
                        border = RangeBorderActive;
                        break;
                    case 3:
                        border = RangeBorderDone;
                        alpha = 0.9f;
                        long ms = sc.finalScoreMs ?? sc.elapsedMs ?? 0L;
                        text = sc.endReason == 1 || sc.endReason == null
                            ? (ms / 1000f).ToString("F3") + "s"
                            : (string.IsNullOrEmpty(sc.endReasonDesc) ? "未清场" : sc.endReasonDesc);
                        break;
                    case 4:
                        border = RangeBorderDone;
                        alpha = 0.5f;
                        text = "已弃权";
                        break;
                }
            }

            item.Rect.localScale = m_BaseScale * scale;
            item.SetOverride(text, alpha, border);
        }

        void UpdateRosterMode(int rosterCount)
        {
            if (UwbHudData.RosterLayoutEpoch != m_SeenRosterEpoch)
            {
                m_SeenRosterEpoch = UwbHudData.RosterLayoutEpoch;
                m_ModeLocked = false;
                m_PeakRoster = 0;
                m_OpenTime = Time.time;

                // 已知新一场人数时立刻按它选档并锁定，不用等玩家重建出来
                int expected = UwbHudData.ExpectedRoster;
                if (expected > 0)
                {
                    m_PeakRoster = expected;
                    m_ModeLocked = true;
                    UwbHudRosterMode expectedMode = UwbHudRosterModeUtil.FromCount(expected);
                    if (expectedMode != m_Mode || !m_BaselineReady)
                    {
                        m_Mode = expectedMode;
                        ApplyRosterLayout(expectedMode);
                    }

                    return;
                }
            }

            if (rosterCount > m_PeakRoster)
                m_PeakRoster = rosterCount;

            if (m_ModeLocked)
                return;

            // 人数还在涨时按峰值选档；达到该档容量或开局数秒后锁定，避免中途跳档。
            UwbHudRosterMode mode = UwbHudRosterModeUtil.FromCount(Mathf.Max(rosterCount, m_PeakRoster));
            if (mode != m_Mode || !m_BaselineReady)
            {
                m_Mode = mode;
                ApplyRosterLayout(mode);
            }

            int need = UwbHudRosterModeUtil.SlotsPerTeam(mode) * 2;
            if (m_PeakRoster >= need || (rosterCount > 0 && Time.time - m_OpenTime > 3f && m_PeakRoster >= 8))
                m_ModeLocked = true;
        }

        void CaptureBaselineIfNeeded()
        {
            if (m_BaselineReady)
                return;
            if (redCards == null || redCards.Length == 0 || redCards[0] == null)
                return;

            RectTransform r0 = redCards[0].Rect;
            m_RedOrigin = r0.anchoredPosition;
            m_BaseCardW = r0.sizeDelta.x;
            m_BaseCardH = r0.sizeDelta.y;
            m_BaseScale = r0.localScale;
            m_BaseStep = m_BaseCardW + 6f;
            m_RedStepSign = 1f;
            if (redCards.Length > 1 && redCards[1] != null)
            {
                float dx = redCards[1].Rect.anchoredPosition.x - r0.anchoredPosition.x;
                if (Mathf.Abs(dx) > 1f)
                {
                    m_BaseStep = Mathf.Abs(dx);
                    m_RedStepSign = Mathf.Sign(dx);
                }
            }

            m_BlueStepSign = -1f;
            if (blueCards != null && blueCards.Length > 0 && blueCards[0] != null)
            {
                m_BlueOrigin = blueCards[0].Rect.anchoredPosition;
                if (blueCards.Length > 1 && blueCards[1] != null)
                {
                    float bdx = blueCards[1].Rect.anchoredPosition.x - m_BlueOrigin.x;
                    if (Mathf.Abs(bdx) > 1f)
                        m_BlueStepSign = Mathf.Sign(bdx);
                }
            }
            else
                m_BlueOrigin = m_RedOrigin;

            m_BaselineReady = true;
        }

        void ApplyRosterLayout(UwbHudRosterMode mode)
        {
            CaptureBaselineIfNeeded();
            if (!m_BaselineReady)
                return;

            m_AllianceLayoutKey = -1;
            int slots = UwbHudRosterModeUtil.SlotsPerTeam(mode);
            // 大逃杀全员红队：红队模板的卡片排满 2*slots，蓝队卡片全部隐藏，卡片样式和红队一致
            int redSlots = m_BattleRoyaleActive ? slots * 2 : slots;
            int blueSlots = m_BattleRoyaleActive ? 0 : slots;
            EnsureTeamCards(ref redCards, redSlots, true);
            EnsureTeamCards(ref blueCards, blueSlots, false);

            int cols;
            int rows;
            float cardW;
            float cardH;
            float step;
            float rowStep = 0f;
            float visualW = m_BaseCardW * m_BaseScale.x;
            float visualH = m_BaseCardH * m_BaseScale.y;
            float band = m_AllianceActive ? AllianceLabelBand : 0f;
            if (mode == UwbHudRosterMode.Ten)
            {
                cols = 5;
                rows = 1;
                cardW = m_BaseCardW;
                cardH = m_BaseCardH - band / m_BaseScale.y;
                step = m_BaseStep;
            }
            else
            {
                // 在 10 人档整行宽度内排满 10 列：9 个列间距 + 一张卡宽 = 整行宽度
                cols = 10;
                rows = mode == UwbHudRosterMode.Forty ? 2 : 1;
                float totalW = m_BaseStep * 4f + visualW;
                // 联盟/竞速整排排布没有红蓝分区，间距放大一点才看得出一张张卡片
                float gap = m_UnifiedActive ? UnifiedCardGap : CardGap;
                step = (totalW + CardGap) / cols;
                cardW = (step - gap) / m_BaseScale.x;
                cardH = rows == 1
                    ? m_BaseCardH - band / m_BaseScale.y
                    : (m_BaseCardH - (gap + 2f * band) / m_BaseScale.y) * 0.5f;
                rowStep = cardH * m_BaseScale.y + gap + band;
            }

            if (m_BattleRoyaleActive)
                ApplyBattleRoyaleCardSize(mode, ref cardW, ref cardH, ref step, ref rowStep);

            m_LayoutRows = rows;
            m_LayoutCardW = cardW;
            m_LayoutStep = step;
            m_LayoutRowStep = rowStep;
            if (!m_AllianceActive)
                ApplyBattleRoyaleBarHeight(m_BattleRoyaleActive && mode == UwbHudRosterMode.Forty);
            LayoutTeam(redCards, redSlots, cols, rows, m_RedOrigin, step * m_RedStepSign, cardW, cardH, rowStep, mode);
            LayoutTeam(blueCards, blueSlots, cols, rows, m_BlueOrigin, step * m_BlueStepSign, cardW, cardH, rowStep, mode);

            foreach (UwbPlayerTagItem tag in m_Tags.Values)
                tag.ApplyRosterDensity(mode);
        }

        void EnsureTeamCards(ref UwbPlayerCardItem[] cards, int needed, bool isRed)
        {
            if (cards == null || cards.Length == 0 || cards[0] == null)
                return;

            var list = new List<UwbPlayerCardItem>(Mathf.Max(cards.Length, needed));
            for (int i = 0; i < cards.Length; i++)
            {
                if (cards[i] != null)
                    list.Add(cards[i]);
            }

            UwbPlayerCardItem template = list[0];
            Transform parent = template.transform.parent;
            while (list.Count < needed)
            {
                UwbPlayerCardItem clone = Instantiate(template, parent);
                clone.name = (isRed ? "RedCard_" : "BlueCard_") + (list.Count + 1);
                clone.gameObject.SetActive(true);
                list.Add(clone);
            }

            for (int i = 0; i < list.Count; i++)
                list[i].gameObject.SetActive(i < needed);

            cards = list.ToArray();
        }

        void LayoutTeam(
            UwbPlayerCardItem[] cards,
            int slots,
            int cols,
            int rows,
            Vector2 origin,
            float step,
            float cardW,
            float cardH,
            float rowStep,
            UwbHudRosterMode mode)
        {
            bool keepEmpty = mode == UwbHudRosterMode.Ten;
            for (int i = 0; i < cards.Length; i++)
            {
                UwbPlayerCardItem card = cards[i];
                if (card == null)
                    continue;

                if (i >= slots)
                {
                    card.gameObject.SetActive(false);
                    continue;
                }

                int row = rows <= 1 ? 0 : i / cols;
                int col = rows <= 1 ? i : i % cols;
                RectTransform rt = card.Rect;
                rt.localScale = m_BaseScale;
                rt.sizeDelta = new Vector2(cardW, cardH);
                // 锚点按 BottomCenter：y 向上增大，第一行在最上面，origin 是最下面一行
                rt.anchoredPosition = new Vector2(
                    origin.x + col * step,
                    origin.y + (rows - 1 - row) * rowStep);
                card.ApplyRosterDensity(mode, keepEmpty, cardW, cardH);
            }
        }

        static void FillCards(UwbPlayerCardItem[] cards, List<UwbHudPlayer> players, int slots)
        {
            if (cards == null)
                return;
            for (int i = 0; i < cards.Length; i++)
            {
                if (cards[i] == null)
                    continue;
                if (i < slots && i < players.Count)
                    cards[i].Apply(players[i]);
                else if (i < slots)
                    cards[i].SetEmpty();
                else
                    cards[i].gameObject.SetActive(false);
            }
        }

        /// <summary>在该玩家的底栏卡片上播连杀加分特效；找不到可见卡片返回 false。</summary>
        public bool TryPlayCardExtraScore(int playerId, int comboCount, int extraScore)
        {
            if (playerId <= 0)
                return false;
            return PlayExtraScoreOn(redCards, playerId, comboCount, extraScore)
                || PlayExtraScoreOn(blueCards, playerId, comboCount, extraScore);
        }

        static bool PlayExtraScoreOn(UwbPlayerCardItem[] cards, int playerId, int comboCount, int extraScore)
        {
            if (cards == null)
                return false;
            for (int i = 0; i < cards.Length; i++)
            {
                UwbPlayerCardItem c = cards[i];
                if (c == null || !c.gameObject.activeInHierarchy || c.PlayerNumber != playerId)
                    continue;
                c.PlayComboEffects(comboCount, extraScore);
                return true;
            }
            return false;
        }

        /// <summary>标牌旁飘「获得增伤／回复」；找不到标牌返回 false。</summary>
        public bool TryShowBuffGainTip(int playerId, bool isRed)
        {
            if (playerId <= 0)
                return false;
            if (!m_Tags.TryGetValue(playerId, out UwbPlayerTagItem tag) || tag == null)
                return false;
            tag.ShowBuffGainTip(isRed);
            return true;
        }

        void RefreshTags()
        {
            Camera cam = GetCamera();
            if (cam == null || tagLayer == null || tagTemplate == null)
                return;

            Camera uiCam = GetUiCamera();
            foreach (KeyValuePair<int, UwbHudPlayer> pair in m_Players)
            {
                UwbHudPlayer player = pair.Value;
                if (!m_Tags.TryGetValue(pair.Key, out UwbPlayerTagItem tag))
                {
                    tag = Instantiate(tagTemplate, tagLayer);
                    tag.name = "Tag_" + pair.Key;
                    tag.gameObject.SetActive(true);
                    tag.ApplyRosterDensity(m_Mode);
                    m_Tags.Add(pair.Key, tag);
                    m_TagOrderDirty = true;
                }

                tag.Apply(player);

                Vector3 screen = cam.WorldToScreenPoint(player.headWorld);
                bool visible = screen.z > 0f;
                if (tag.gameObject.activeSelf != visible)
                    tag.gameObject.SetActive(visible);
                if (!visible)
                    continue;

                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(tagLayer, screen, uiCam, out Vector2 local))
                    tag.Rect.anchoredPosition = local + tagOffset;
            }

            if (m_TagOrderDirty)
                ReorderTags();
        }

        void ReorderTags()
        {
            m_TagOrderDirty = false;
            List<UwbPlayerTagItem> list = new List<UwbPlayerTagItem>(m_Tags.Values);
            list.Sort((a, b) => b.Number.CompareTo(a.Number));
            for (int i = 0; i < list.Count; i++)
                list[i].transform.SetSiblingIndex(i + 1);
        }

        Camera GetCamera()
        {
            if (m_Camera == null || !m_Camera.isActiveAndEnabled)
                m_Camera = Camera.main;
            return m_Camera;
        }

        Camera GetUiCamera()
        {
            if (m_Canvas == null)
                m_Canvas = GetComponentInParent<Canvas>();
            Canvas root = m_Canvas != null ? m_Canvas.rootCanvas : null;
            if (root == null || root.renderMode == RenderMode.ScreenSpaceOverlay)
                return null;
            return root.worldCamera;
        }

        static int CompareByNumber(UwbHudPlayer a, UwbHudPlayer b)
        {
            return a.number.CompareTo(b.number);
        }
    }
}
