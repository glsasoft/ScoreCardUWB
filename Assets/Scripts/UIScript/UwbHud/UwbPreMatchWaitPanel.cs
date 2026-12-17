using System.Collections;
using DG.Tweening;
using LetsPiu.Character;
using LetsPiu.UI.ScoreCardCommon;
using LetsPiu.UI.ScoreCardRuntime;
using LetsPiu.UIDefine;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LetsPiu.UI
{
    /// <summary>
    /// UWB 赛前等待独立面板（胜利条件、机制条、地图标注）。
    /// 顶栏与 TopBand 复用 UwbGameHudPanel 内实例，本面板只负责提示/教学收起。
    /// </summary>
    [RequireComponent(typeof(Canvas))]
    public class UwbPreMatchWaitPanel : AbstractPanel
    {
        const float DefaultStowDuration = 0.45f;
        const float VictorySlideUp = 90f;
        const float LegendSlideDown = 140f;
        const float PsdToUi = 0.5f;

        [SerializeField] UwbHudTopBar topBar;
        [SerializeField] RectTransform victory;
        [SerializeField] RectTransform legendBg;
        [SerializeField] Sprite victoryFill;
        [SerializeField] Sprite victoryStroke;
        [SerializeField] Sprite redSpawnFill;
        [SerializeField] Sprite redSpawnStroke;
        [SerializeField] Sprite redSpawnLine;
        [SerializeField] Sprite redSpawnMark;
        [SerializeField] Sprite blueSpawnFill;
        [SerializeField] Sprite blueSpawnStroke;
        [SerializeField] Sprite blueSpawnLine;
        [SerializeField] Sprite blueSpawnMark;
        [SerializeField] Sprite allianceTipsBg;
        [SerializeField] Sprite allianceTagPoint;
        [SerializeField] float stowDuration = DefaultStowDuration;

        CanvasGroup _victoryGroup;
        CanvasGroup _legendGroup;
        Vector2 _victoryRest;
        Vector2 _legendRest;
        bool _restCaptured;
        float _victoryBaseHeight;
        bool _stowing;
        Sequence _stowSeq;
        TMP_Text _victoryTitle;
        TMP_Text _victoryMode;
        TMP_Text _victoryBody;
        TMP_Text _redSpawnTitle;
        TMP_Text _redSpawnSub;
        TMP_Text _blueSpawnTitle;
        TMP_Text _blueSpawnSub;
        GameObject _allianceRoot;
        GameObject _allianceLeftLabel;
        GameObject _allianceRightLabel;
        readonly GameObject[] _allianceLines = new GameObject[5];
        string _shownMode;
        int _shownTeamCount = -2;
        RectTransform _redRespawn;
        RectTransform _blueRespawn;
        RectTransform _redZone;
        RectTransform _blueZone;
        Vector2 _redRespawnRest;
        Vector2 _blueRespawnRest;
        Vector2 _redZoneRest;
        Vector2 _blueZoneRest;
        bool _respawnRestCaptured;

        // Content 顶中锚点：标签在地图左右外侧，连线落到场内。
        static readonly Color AllianceLineColor = new Color(0f, 0f, 0f, 0.902f);
        static readonly Color AllianceLineOutline = new Color(0.886f, 0.443f, 0.051f, 1f);
        const float AllianceLineWidth = 1.5f;
        const float AllianceOutlineWidth = 3f;
        static readonly Vector2 AllianceLabelSize = new Vector2(216.5f, 85.5f);
        static readonly Vector2 AllianceLeftLabelPos = new Vector2(-660f, -720f);
        static readonly Vector2 AllianceRightLabelPos = new Vector2(660f, -460f);
        // 接到底板右侧/左侧中线；Y 略低于几何中心，避免连线看起来偏上。
        static readonly Vector2 AllianceLeftAttach =
            new Vector2(-AllianceLabelSize.x * 0.5f + 276f * PsdToUi, -8f);
        static readonly Vector2 AllianceRightAttach =
            new Vector2(-AllianceLabelSize.x * 0.5f, -8f);
        // 0~1 左侧线，2~4 右侧线。
        static readonly Vector2[] AllianceLineTo =
        {
            new Vector2(-180f, -800f),
            new Vector2(-100f, -620f),
            new Vector2(140f, -520f),
            new Vector2(170f, -700f),
            new Vector2(40f, -860f),
        };

        public override void OnOpen(object[] args)
        {
            base.OnOpen(args);
            _stowing = false;
            KillStowTween();
            UwbGameHudPanel.EnsureUiCamera();
            UwbPrematchMapCamera.ApplyFlatMapView();
            VenuePrematchLook.SetActive(true);
            UwbHudData.Phase = UwbHudPhase.PreMatchWait;
            UwbHudData.RedScore = 0;
            UwbHudData.BlueScore = 0;
            UwbHudData.RedEliminated = 0;
            UwbHudData.BlueEliminated = 0;
            // 模式名 / 任务文案已由 HomePageLogic 在开面板前按消息 modeType 同步
            ScoreCardModeSync.ApplyHudFromCurrent();
            SyncMatchDurationFromHub();
            UwbHudData.RemainSeconds = UwbHudData.MatchDurationSeconds;
            HideLocalTopBar();
            EnsureStowTargets();
            ResetStowVisual();
            ApplyVictoryCopy();
            ApplySpawnPointLabels();
            PlaceRespawnMarkers();
            UwbGameHudPanel.ApplyPrematchTopChrome();
        }

        public override void OnClose()
        {
            KillStowTween();
            _stowing = false;
            VenuePrematchLook.SetActive(false);
            // 开赛运镜进行中时不要打断；其它关闭路径才回比赛机位
            if (!UwbOpeningCamera.IsPlaying)
                UwbPrematchMapCamera.RestoreDefaultView();
            if (UwbHudData.IsPreMatchWait)
                UwbHudData.Phase = UwbHudPhase.Fighting;
            base.OnClose();
        }

        void LateUpdate()
        {
            if (_stowing)
                return;
            UwbGameHudPanel.RefreshPrematchTopBar();
            int teamCount = CurrentAllianceTeamCount();
            if (ScoreCardModeRegistry.Current.modeType != _shownMode || teamCount != _shownTeamCount)
            {
                ApplyVictoryCopy();
                ApplySpawnPointLabels();
            }

            PlaceRespawnMarkers();
        }

        void OnDestroy()
        {
            KillStowTween();
            VenuePrematchLook.SetActive(false);
            if (!UwbOpeningCamera.IsPlaying)
                UwbPrematchMapCamera.RestoreDefaultView();
        }

        /// <summary>S1 / 历史 S1-1、S1-2 / 任意 S2-x。</summary>
        public static bool IsPreMatchSubCode(string subCode)
        {
            if (string.IsNullOrEmpty(subCode))
                return false;
            if (string.Equals(subCode, Common.Network.Model.ScoreCard.ScoreCardSubCode.S1,
                    System.StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(subCode, "S1-1", System.StringComparison.OrdinalIgnoreCase)
                || string.Equals(subCode, "S1-2", System.StringComparison.OrdinalIgnoreCase))
                return true;
            return subCode.StartsWith("S2", System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>进入倒计时或正式比分时关掉赛前面板。</summary>
        public static bool IsLeavePreMatchSubCode(string subCode)
        {
            if (string.IsNullOrEmpty(subCode))
                return false;
            return Common.Network.Model.ScoreCard.ScoreCardCommand.IsS3EntrySubCode(subCode)
                   || string.Equals(subCode, Common.Network.Model.ScoreCard.ScoreCardSubCode.S4,
                       System.StringComparison.OrdinalIgnoreCase);
        }

        public static void OpenIfNeeded()
        {
            if (UIModule.S == null)
                return;
            UIModule.S.OpenPanel(UIID.UwbPreMatchWaitPanel);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.AfterSceneLoad)]
        static void RegisterFightingViewHook()
        {
            LetsPiu.Character.Uwb.UwbRosterHooks.EnterFightingView = CloseIfOpen;
        }

        /// <summary>收到关闭信号：先播一次收起动画，再关面板。</summary>
        public static void CloseIfOpen()
        {
            if (UIModule.S == null)
            {
                VenuePrematchLook.SetActive(false);
                UwbPrematchMapCamera.RestoreDefaultView();
                return;
            }

            var panel = UIModule.S.FindPanel(UIID.UwbPreMatchWaitPanel) as UwbPreMatchWaitPanel;
            if (panel != null)
            {
                panel.PlayStowThenClose();
                return;
            }

            VenuePrematchLook.SetActive(false);
            UwbPrematchMapCamera.RestoreDefaultView();
        }

        void PlayStowThenClose()
        {
            if (_stowing)
                return;
            _stowing = true;
            EnsureStowTargets();
            VenuePrematchLook.SetActive(false);
            UwbPrematchMapCamera.PlayOpeningThenMatch();
            if (UwbHudData.IsPreMatchWait)
                UwbHudData.Phase = UwbHudPhase.Fighting;
            // 顶栏（含 TopBand）由 GameHud 统一收起再移入；本面板只收提示/教学
            UwbGameHudPanel.NotifyMatchChromeIntro();
            StartCoroutine(StowThenCloseRoutine());
        }

        IEnumerator StowThenCloseRoutine()
        {
            yield return PlayStowAnimation();
            if (UIModule.S != null)
                UIModule.S.ClosePanel(UIID.UwbPreMatchWaitPanel);
            else
            {
                VenuePrematchLook.SetActive(false);
                UwbPrematchMapCamera.RestoreDefaultView();
            }
        }

        IEnumerator PlayStowAnimation()
        {
            KillStowTween();
            float dur = Mathf.Max(0.05f, stowDuration);
            _stowSeq = DOTween.Sequence().SetUpdate(true).SetLink(gameObject);

            if (victory != null && _victoryGroup != null)
            {
                _stowSeq.Join(victory.DOAnchorPos(_victoryRest + new Vector2(0f, VictorySlideUp), dur)
                    .SetEase(Ease.InCubic));
                _stowSeq.Join(_victoryGroup.DOFade(0f, dur).SetEase(Ease.InCubic));
            }

            if (legendBg != null && _legendGroup != null)
            {
                _stowSeq.Join(legendBg.DOAnchorPos(_legendRest + new Vector2(0f, -LegendSlideDown), dur)
                    .SetEase(Ease.InCubic));
                _stowSeq.Join(_legendGroup.DOFade(0f, dur).SetEase(Ease.InCubic));
            }

            if (!_stowSeq.IsActive() || _stowSeq.Duration() <= 0f)
                yield break;

            yield return _stowSeq.WaitForCompletion();
        }

        void HideLocalTopBar()
        {
            if (topBar == null)
                return;
            Transform root = UwbGameHudPanel.ResolveTopBarRoot(topBar.transform);
            if (root == null)
                root = topBar.transform;
            if (root.gameObject.activeSelf)
                root.gameObject.SetActive(false);
        }

        void EnsureStowTargets()
        {
            if (victory == null)
            {
                Transform t = transform.Find("Content/Victory");
                if (t != null)
                    victory = t as RectTransform;
            }

            if (legendBg == null)
            {
                Transform t = transform.Find("Content/LegendBg");
                if (t != null)
                    legendBg = t as RectTransform;
            }

            if (victory != null)
                _victoryGroup = EnsureCanvasGroup(victory.gameObject);
            if (legendBg != null)
                _legendGroup = EnsureCanvasGroup(legendBg.gameObject);

            if (_restCaptured)
                return;

            if (victory != null)
                _victoryRest = victory.anchoredPosition;
            if (legendBg != null)
                _legendRest = legendBg.anchoredPosition;
            _restCaptured = true;
        }

        void ResetStowVisual()
        {
            EnsureStowTargets();

            if (victory != null)
            {
                victory.anchoredPosition = _victoryRest;
                if (_victoryGroup != null)
                    _victoryGroup.alpha = 1f;
            }

            if (legendBg != null)
            {
                legendBg.anchoredPosition = _legendRest;
                if (_legendGroup != null)
                    _legendGroup.alpha = 1f;
            }
        }

        void KillStowTween()
        {
            if (_stowSeq != null && _stowSeq.IsActive())
                _stowSeq.Kill();
            _stowSeq = null;
            if (victory != null)
                victory.DOKill();
            if (legendBg != null)
                legendBg.DOKill();
            if (_victoryGroup != null)
                _victoryGroup.DOKill();
            if (_legendGroup != null)
                _legendGroup.DOKill();
        }

        void ApplyVictoryCopy()
        {
            EnsureStowTargets();
            EnsureVictoryTexts();
            if (_victoryTitle == null || _victoryMode == null || _victoryBody == null)
                return;

            var profile = ScoreCardModeRegistry.Current;
            _shownMode = profile.modeType;
            _victoryTitle.text = "胜利条件";
            _victoryMode.text = "·" + profile.modeDisplayName;
            _victoryBody.text = profile.victoryCondition;
            FitVictoryFrame();
        }

        // 正文较长（如生化模式）时向下扩展底框，顶边位置保持不变。
        void FitVictoryFrame()
        {
            if (victory == null)
                return;
            if (_victoryBaseHeight <= 0f)
                _victoryBaseHeight = victory.sizeDelta.y;

            const float bodyTop = 178f * PsdToUi;
            const float bottomPadding = 22f;
            float bodyWidth = _victoryBody.rectTransform.sizeDelta.x;
            float bodyHeight = _victoryBody.GetPreferredValues(_victoryBody.text, bodyWidth, 0f).y;
            float targetHeight = Mathf.Max(_victoryBaseHeight, bodyTop + bodyHeight + bottomPadding);

            float delta = targetHeight - victory.sizeDelta.y;
            if (Mathf.Abs(delta) < 0.01f)
                return;

            float topShift = (1f - victory.pivot.y) * delta;
            victory.sizeDelta = new Vector2(victory.sizeDelta.x, targetHeight);
            victory.anchoredPosition -= new Vector2(0f, topShift);
            _victoryRest -= new Vector2(0f, topShift);

            var bodyRt = _victoryBody.rectTransform;
            bodyRt.sizeDelta = new Vector2(bodyRt.sizeDelta.x, bodyHeight);
        }

        // wait_legend 原图 2752x130，四项内容在原图上的横向范围；项间距 285px
        static readonly int[] LegendItemX = { 0, 750, 1530, 2300 };
        static readonly int[] LegendItemW = { 520, 550, 480, 452 };
        const float LegendSourceWidth = 2752f;
        const float LegendItemGap = 285f;
        const float LegendTexToUi = 0.5f;
        Sprite[] _legendPieces;

        void ApplyLegendItems(Transform legendBg, bool item0, bool item1, bool item2, bool item3)
        {
            var legend = legendBg.Find("Legend") as RectTransform;
            var legendImage = legend != null ? legend.GetComponent<Image>() : null;
            if (legendImage == null || legendImage.sprite == null)
            {
                legendBg.gameObject.SetActive(item0 || item1 || item2 || item3);
                return;
            }

            bool any = item0 || item1 || item2 || item3;
            legendBg.gameObject.SetActive(any);
            if (!any)
                return;

            const string PiecePrefix = "LegendItem_";
            bool all = item0 && item1 && item2 && item3;
            legendImage.enabled = all;
            for (int i = 0; i < 4; i++)
            {
                var old = legend.Find(PiecePrefix + i);
                if (old != null)
                    old.gameObject.SetActive(false);
            }

            if (all)
                return;

            if (_legendPieces == null)
            {
                Sprite src = legendImage.sprite;
                _legendPieces = new Sprite[4];
                // 运行时贴图可能被压缩到 2048 宽，按实际宽度缩放原图坐标
                float k = src.textureRect.width / LegendSourceWidth;
                for (int i = 0; i < 4; i++)
                {
                    var rect = new Rect(src.textureRect.x + LegendItemX[i] * k, src.textureRect.y,
                        LegendItemW[i] * k, src.textureRect.height);
                    _legendPieces[i] = Sprite.Create(src.texture, rect, new Vector2(0.5f, 0.5f), src.pixelsPerUnit);
                }
            }

            bool[] shown = { item0, item1, item2, item3 };
            float total = 0f;
            int count = 0;
            for (int i = 0; i < 4; i++)
            {
                if (!shown[i])
                    continue;
                total += LegendItemW[i] * LegendTexToUi;
                count++;
            }

            total += (count - 1) * LegendItemGap * LegendTexToUi;
            float x = -total * 0.5f;
            for (int i = 0; i < 4; i++)
            {
                if (!shown[i])
                    continue;
                float w = LegendItemW[i] * LegendTexToUi;
                var tf = legend.Find(PiecePrefix + i) as RectTransform;
                if (tf == null)
                {
                    var go = new GameObject(PiecePrefix + i, typeof(RectTransform), typeof(Image));
                    go.layer = legend.gameObject.layer;
                    tf = (RectTransform)go.transform;
                    tf.SetParent(legend, false);
                    var img = go.GetComponent<Image>();
                    img.sprite = _legendPieces[i];
                    img.raycastTarget = false;
                }

                tf.gameObject.SetActive(true);
                tf.anchorMin = tf.anchorMax = new Vector2(0.5f, 0.5f);
                tf.pivot = new Vector2(0.5f, 0.5f);
                tf.sizeDelta = new Vector2(w, legend.sizeDelta.y);
                tf.anchoredPosition = new Vector2(x + w * 0.5f, 0f);
                x += w + LegendItemGap * LegendTexToUi;
            }
        }

        static bool ModeHasRespawn(string modeType)
        {
            return modeType == LetsPiu.Common.Network.Model.ScoreCard.ScoreCardGameMode.Score
                   || modeType == LetsPiu.Common.Network.Model.ScoreCard.ScoreCardGameMode.Defense;
        }

        void ApplySpawnPointLabels()
        {
            EnsureSpawnPointLabels();
            var red = transform.Find("Content/RedRespawn");
            var blue = transform.Find("Content/BlueRespawn");
            var redBase = transform.Find("Content/RedBase");
            var blueBase = transform.Find("Content/BlueBase");
            var redZone = transform.Find("Content/RedZone");
            var blueZone = transform.Find("Content/BlueZone");
            var redBuff = transform.Find("Content/RedBuff");
            var blueBuff = transform.Find("Content/BlueBuff");
            bool alliance = ScoreCardModeRegistry.Current.modeType
                == LetsPiu.Common.Network.Model.ScoreCard.ScoreCardGameMode.Alliance;
            int teamCount = alliance ? CurrentAllianceTeamCount() : -1;
            _shownTeamCount = teamCount;

            bool soloMode = ScoreCardModeRegistry.Current.modeType
                == LetsPiu.Common.Network.Model.ScoreCard.ScoreCardGameMode.SpeedShooting;
            // 大逃杀全员混战（都在红队）：没有红蓝双方，基地、BUFF、出发点、复活点一律不显示
            bool battleRoyale = ScoreCardModeRegistry.Current.modeType
                == LetsPiu.Common.Network.Model.ScoreCard.ScoreCardGameMode.BattleRoyale;
            bool showSides = !alliance && !soloMode && !battleRoyale;
            // 与 ScoreCardUnity 一致：生化、竞速靶场不显示复活点（文字框、指示线、地图上的红蓝半透明区）
            string modeType = ScoreCardModeRegistry.Current.modeType;
            bool showRespawn = !alliance && !battleRoyale
                && modeType != LetsPiu.Common.Network.Model.ScoreCard.ScoreCardGameMode.Zombie
                && modeType != LetsPiu.Common.Network.Model.ScoreCard.ScoreCardGameMode.SpeedShooting;

            if (red != null)
                red.gameObject.SetActive(showRespawn);
            if (blue != null)
                blue.gameObject.SetActive(showRespawn);
            if (redBase != null)
                redBase.gameObject.SetActive(showSides);
            if (blueBase != null)
                blueBase.gameObject.SetActive(showSides);
            if (redZone != null)
                redZone.gameObject.SetActive(showRespawn);
            if (blueZone != null)
                blueZone.gameObject.SetActive(showRespawn);
            if (redBuff != null)
                redBuff.gameObject.SetActive(showSides);
            if (blueBuff != null)
                blueBuff.gameObject.SetActive(showSides);

            // 底部图例是一整张图（红BUFF、蓝BUFF、复活点、基地防御），按各项是否存在切成 4 段重新居中排列
            var legendBg = transform.Find("Content/LegendBg");
            if (legendBg != null)
                ApplyLegendItems(legendBg, showSides, showSides, showRespawn, showSides);

            if (!alliance)
            {
                if (_allianceRoot != null)
                    _allianceRoot.SetActive(false);
                SetAllianceLinesActive(0);
                if (_redSpawnTitle == null || _blueSpawnTitle == null)
                    return;
                bool respawn = ModeHasRespawn(ScoreCardModeRegistry.Current.modeType);
                _redSpawnTitle.text = respawn ? "红方复活点" : "红方出发点";
                _blueSpawnTitle.text = respawn ? "蓝方复活点" : "蓝方出发点";
                if (_redSpawnSub != null)
                    _redSpawnSub.text = respawn ? "RED RESPAWN" : "RED START";
                if (_blueSpawnSub != null)
                    _blueSpawnSub.text = respawn ? "BLUE RESPAWN" : "BLUE START";
                return;
            }

            EnsureAllianceOverlay();
            if (_allianceRoot != null)
            {
                _allianceRoot.SetActive(true);
                PlaceAllianceBehindVictory();
            }
            SetAllianceLinesActive(teamCount);
        }

        static int CurrentAllianceTeamCount()
        {
            if (ScoreCardModeRegistry.Current.modeType
                != LetsPiu.Common.Network.Model.ScoreCard.ScoreCardGameMode.Alliance)
                return -1;
            var match = ScoreCardMatchDataHub.Current;
            if (match == null)
                return 0;

            int withPlayers = AllianceTeamUtil.CollectPlayersByTeamType(match).Count;
            if (withPlayers > 0)
                return withPlayers;

            int configured = 0;
            for (int i = 0; i < 5; i++)
            {
                if (match.TryGetTeamScore(i, out _))
                    configured++;
            }
            return configured;
        }

        void EnsureAllianceOverlay()
        {
            if (_allianceRoot != null && _allianceRoot.transform.Find("SideSplitV3") == null)
            {
                Destroy(_allianceRoot);
                _allianceRoot = null;
                _allianceLeftLabel = null;
                _allianceRightLabel = null;
                for (int i = 0; i < _allianceLines.Length; i++)
                    _allianceLines[i] = null;
            }
            if (_allianceRoot != null)
                return;
            var content = transform.Find("Content") as RectTransform;
            if (content == null)
                return;

            var font = Resources.Load<TMP_FontAsset>("Fonts & Materials/Fonts/AlibabaPuHuiTi-3-75-SemiBold SDF");
            if (font == null)
                font = Resources.Load<TMP_FontAsset>("Fonts & Materials/Fonts/AlibabaPuHuiTi-3-115-Black SDF");

            _allianceRoot = new GameObject("AllianceStartPoints", typeof(RectTransform));
            _allianceRoot.layer = content.gameObject.layer;
            _allianceRoot.transform.SetParent(content, false);
            var rootRt = _allianceRoot.GetComponent<RectTransform>();
            rootRt.anchorMin = new Vector2(0.5f, 1f);
            rootRt.anchorMax = new Vector2(0.5f, 1f);
            rootRt.pivot = new Vector2(0.5f, 1f);
            rootRt.anchoredPosition = Vector2.zero;
            rootRt.sizeDelta = Vector2.zero;
            new GameObject("SideSplitV3", typeof(RectTransform)).transform.SetParent(_allianceRoot.transform, false);

            Vector2 leftFrom = AllianceLeftLabelPos + AllianceLeftAttach;
            Vector2 rightFrom = AllianceRightLabelPos + AllianceRightAttach;
            for (int i = 0; i < _allianceLines.Length; i++)
            {
                var line = new GameObject("Line" + (i + 1), typeof(RectTransform));
                line.layer = _allianceRoot.layer;
                line.transform.SetParent(_allianceRoot.transform, false);
                Vector2 from = i < 2 ? leftFrom : rightFrom;
                AddAllianceStroke(line.transform, from, AllianceLineTo[i], AllianceLineOutline, AllianceOutlineWidth);
                AddAllianceStroke(line.transform, from, AllianceLineTo[i], AllianceLineColor, AllianceLineWidth);
                _allianceLines[i] = line;
            }

            _allianceLeftLabel = CreateAllianceSpawnLabel(_allianceRoot.transform, "LabelLeft", AllianceLeftLabelPos, font,
                redSpawnFill, redSpawnStroke).gameObject;
            _allianceRightLabel = CreateAllianceSpawnLabel(_allianceRoot.transform, "LabelRight", AllianceRightLabelPos, font,
                blueSpawnFill, blueSpawnStroke).gameObject;
            PlaceAllianceBehindVictory();
        }

        void PlaceAllianceBehindVictory()
        {
            if (_allianceRoot == null)
                return;
            var victoryTf = transform.Find("Content/Victory");
            if (victoryTf == null)
            {
                _allianceRoot.transform.SetAsFirstSibling();
                return;
            }
            int victoryIndex = victoryTf.GetSiblingIndex();
            int allianceIndex = _allianceRoot.transform.GetSiblingIndex();
            if (allianceIndex > victoryIndex)
                _allianceRoot.transform.SetSiblingIndex(victoryIndex);
        }

        RectTransform CreateAllianceSpawnLabel(
            Transform parent, string name, Vector2 pos, TMP_FontAsset font,
            Sprite fill, Sprite stroke)
        {
            var label = new GameObject(name, typeof(RectTransform));
            label.layer = parent.gameObject.layer;
            label.transform.SetParent(parent, false);
            var labelRt = label.GetComponent<RectTransform>();
            labelRt.anchorMin = new Vector2(0.5f, 1f);
            labelRt.anchorMax = new Vector2(0.5f, 1f);
            labelRt.pivot = new Vector2(0.5f, 0.5f);
            labelRt.anchoredPosition = pos;
            labelRt.sizeDelta = AllianceLabelSize;

            // 底板/描边/字体与红蓝出发点一致；指向场地内部的连线单独绘制，不复用单点 Line/Mark。
            var title = BuildSpawnLabel(labelRt, font, fill, stroke, null, null,
                3f, 3f, 270f, 139f, 0f, 0f, 276f, 145f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f,
                25f, 38f, 225f, 45f, 40f, 95f, 180f, 18f, out var subtitle);
            if (title != null)
                title.text = "队伍出发点";
            if (subtitle != null)
                subtitle.text = "TEAM START";
            return labelRt;
        }

        // 2 队左右各 1；3 队左 2 右 1；4 队左右各 2；5 队左 2 右 3。
        static int AllianceLeftLineCount(int teamCount)
        {
            if (teamCount <= 0)
                return 0;
            if (teamCount == 1)
                return 1;
            if (teamCount == 2)
                return 1;
            return 2;
        }

        void SetAllianceLinesActive(int teamCount)
        {
            int leftCount = AllianceLeftLineCount(teamCount);
            int rightCount = Mathf.Max(0, teamCount - leftCount);
            for (int i = 0; i < 2; i++)
            {
                if (_allianceLines[i] != null)
                    _allianceLines[i].SetActive(i < leftCount);
            }
            for (int i = 0; i < 3; i++)
            {
                if (_allianceLines[2 + i] != null)
                    _allianceLines[2 + i].SetActive(i < rightCount);
            }
            if (_allianceLeftLabel != null)
                _allianceLeftLabel.SetActive(leftCount > 0);
            if (_allianceRightLabel != null)
                _allianceRightLabel.SetActive(rightCount > 0);
        }

        static void AddAllianceStroke(Transform parent, Vector2 from, Vector2 to, Color color, float thickness)
        {
            var go = new GameObject("Stroke", typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            go.transform.SetParent(parent, false);
            var image = go.AddComponent<Image>();
            image.sprite = WhiteSprite();
            image.type = Image.Type.Simple;
            image.color = color;
            image.raycastTarget = false;
            var rt = image.rectTransform;
            Vector2 delta = to - from;
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.anchoredPosition = from;
            rt.sizeDelta = new Vector2(delta.magnitude, thickness);
            rt.localEulerAngles = new Vector3(0f, 0f, Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg);
        }

        static Sprite _white;

        static Sprite WhiteSprite()
        {
            if (_white != null)
                return _white;
            var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            var pixels = new Color32[16];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = new Color32(255, 255, 255, 255);
            tex.SetPixels32(pixels);
            tex.Apply();
            _white = Sprite.Create(tex, new Rect(0f, 0f, 4f, 4f), new Vector2(0.5f, 0.5f), 100f);
            return _white;
        }

        // 标签、连线和地面蒙版保持预制体里的相对位置，整体跟着复活特效的世界坐标走
        void PlaceRespawnMarkers()
        {
            CaptureRespawnRest();
            VenueCombatFxPlayer fx = VenueCombatFxPlayer.Current;
            Camera mapCam = UwbPrematchMapCamera.MapCamera;
            RectTransform content = transform.Find("Content") as RectTransform;
            if (fx == null || mapCam == null || content == null)
                return;

            Canvas canvas = GetComponent<Canvas>();
            Camera uiCam = canvas != null ? canvas.worldCamera : null;
            PlaceRespawnSide(true, fx, mapCam, uiCam, content);
            PlaceRespawnSide(false, fx, mapCam, uiCam, content);
        }

        void CaptureRespawnRest()
        {
            if (_respawnRestCaptured)
                return;
            _redRespawn = transform.Find("Content/RedRespawn") as RectTransform;
            _blueRespawn = transform.Find("Content/BlueRespawn") as RectTransform;
            _redZone = transform.Find("Content/RedZone") as RectTransform;
            _blueZone = transform.Find("Content/BlueZone") as RectTransform;
            if (_redRespawn != null)
                _redRespawnRest = _redRespawn.anchoredPosition;
            if (_blueRespawn != null)
                _blueRespawnRest = _blueRespawn.anchoredPosition;
            if (_redZone != null)
                _redZoneRest = _redZone.anchoredPosition;
            if (_blueZone != null)
                _blueZoneRest = _blueZone.anchoredPosition;
            _respawnRestCaptured = _redRespawn != null || _blueRespawn != null;
        }

        void PlaceRespawnSide(bool red, VenueCombatFxPlayer fx, Camera mapCam, Camera uiCam, RectTransform content)
        {
            if (!TryScreenDelta(mapCam, uiCam, content, fx.DefaultRespawnWorld(red), fx.RespawnWorld(red), out Vector2 delta))
                return;
            RectTransform label = red ? _redRespawn : _blueRespawn;
            RectTransform zone = red ? _redZone : _blueZone;
            if (label != null)
                label.anchoredPosition = (red ? _redRespawnRest : _blueRespawnRest) + delta;
            if (zone != null)
                zone.anchoredPosition = (red ? _redZoneRest : _blueZoneRest) + delta;
        }

        static bool TryScreenDelta(Camera mapCam, Camera uiCam, RectTransform content, Vector3 from, Vector3 to, out Vector2 delta)
        {
            delta = Vector2.zero;
            Vector3 screenFrom = mapCam.WorldToScreenPoint(from);
            Vector3 screenTo = mapCam.WorldToScreenPoint(to);
            if (screenFrom.z <= 0f || screenTo.z <= 0f)
                return false;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(content, screenFrom, uiCam, out Vector2 localFrom))
                return false;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(content, screenTo, uiCam, out Vector2 localTo))
                return false;
            delta = localTo - localFrom;
            return true;
        }

        void EnsureSpawnPointLabels()
        {
            if (_redSpawnTitle != null)
                return;

            var font = Resources.Load<TMP_FontAsset>("Fonts & Materials/Fonts/AlibabaPuHuiTi-3-75-SemiBold SDF");
            if (font == null)
                font = Resources.Load<TMP_FontAsset>("Fonts & Materials/Fonts/AlibabaPuHuiTi-3-115-Black SDF");

            var red = transform.Find("Content/RedRespawn") as RectTransform;
            var blue = transform.Find("Content/BlueRespawn") as RectTransform;
            _redSpawnTitle = BuildSpawnLabel(red, font, redSpawnFill, redSpawnStroke, redSpawnLine, redSpawnMark,
                3f, 3f, 270f, 139f, 0f, 0f, 276f, 145f, 269f, 68f, 148f, 84f, 394f, 132f, 39f, 39f,
                25f, 38f, 225f, 45f, 59f, 95f, 158f, 18f, out _redSpawnSub);
            _blueSpawnTitle = BuildSpawnLabel(blue, font, blueSpawnFill, blueSpawnStroke, blueSpawnLine, blueSpawnMark,
                2f, 2f, 271f, 140f, 0f, 0f, 276f, 145f, 269f, 68f, 148f, 84f, 394f, 132f, 38f, 38f,
                25f, 38f, 225f, 45f, 52f, 94f, 171f, 18f, out _blueSpawnSub);
        }

        TMP_Text BuildSpawnLabel(
            RectTransform root, TMP_FontAsset font,
            Sprite fill, Sprite stroke, Sprite line, Sprite mark,
            float fillX, float fillY, float fillW, float fillH,
            float strokeX, float strokeY, float strokeW, float strokeH,
            float lineX, float lineY, float lineW, float lineH,
            float markX, float markY, float markW, float markH,
            float titleX, float titleY, float titleW, float titleH,
            float subX, float subY, float subW, float subH,
            out TMP_Text subtitle)
        {
            subtitle = null;
            if (root == null)
                return null;

            var baked = root.GetComponent<Image>();
            if (baked != null)
                baked.enabled = false;

            AddSpawnSprite(root, "Fill", fill, fillX, fillY, fillW, fillH, 0.8f);
            AddSpawnSprite(root, "Stroke", stroke, strokeX, strokeY, strokeW, strokeH, 1f);
            AddSpawnSprite(root, "Line", line, lineX, lineY, lineW, lineH, 1f);
            AddSpawnSprite(root, "Mark", mark, markX, markY, markW, markH, 1f);

            var title = CreateSpawnText(root, "Title", font, 46.7f * PsdToUi, FontStyles.Bold);
            PlaceFromPsd(title.rectTransform, titleX, titleY, titleW, titleH);
            subtitle = CreateSpawnText(root, "Sub", font, 32.9f * PsdToUi, FontStyles.Normal);
            PlaceFromPsd(subtitle.rectTransform, subX, subY, subW, subH);
            return title;
        }

        static void AddSpawnSprite(RectTransform root, string name, Sprite sprite, float x, float y, float w, float h, float alpha)
        {
            if (sprite == null)
                return;
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = root.gameObject.layer;
            go.transform.SetParent(root, false);
            var image = go.AddComponent<Image>();
            image.sprite = sprite;
            image.type = Image.Type.Simple;
            image.preserveAspect = false;
            image.color = new Color(1f, 1f, 1f, alpha);
            image.raycastTarget = false;
            PlaceFromPsd(image.rectTransform, x, y, w, h);
        }

        static TMP_Text CreateSpawnText(RectTransform root, string name, TMP_FontAsset font, float size, FontStyles style)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = root.gameObject.layer;
            go.transform.SetParent(root, false);
            var text = go.AddComponent<TextMeshProUGUI>();
            text.font = font;
            text.fontSize = size;
            text.fontStyle = style;
            text.alignment = TextAlignmentOptions.Center;
            text.color = Color.white;
            text.enableWordWrapping = false;
            text.overflowMode = TextOverflowModes.Overflow;
            text.raycastTarget = false;
            text.richText = false;
            text.text = "";
            return text;
        }

        void EnsureVictoryTexts()
        {
            if (victory == null || _victoryTitle != null)
                return;

            var canvas = GetComponent<Canvas>();
            if (canvas != null)
            {
                canvas.additionalShaderChannels |= AdditionalCanvasShaderChannels.TexCoord1
                    | AdditionalCanvasShaderChannels.Normal
                    | AdditionalCanvasShaderChannels.Tangent;
            }

            var image = victory.GetComponent<Image>();
            if (image != null && victoryFill != null)
            {
                image.sprite = victoryFill;
                image.type = Image.Type.Simple;
                image.preserveAspect = false;
                image.color = new Color(1f, 1f, 1f, 0.8f);
                var outline = image.GetComponent<Outline>();
                if (outline != null)
                    Destroy(outline);
            }

            if (victoryStroke != null && victory.Find("Stroke") == null)
            {
                var strokeGo = new GameObject("Stroke", typeof(RectTransform));
                strokeGo.layer = victory.gameObject.layer;
                strokeGo.transform.SetParent(victory, false);
                var strokeRt = strokeGo.GetComponent<RectTransform>();
                strokeRt.anchorMin = Vector2.zero;
                strokeRt.anchorMax = Vector2.one;
                strokeRt.offsetMin = Vector2.zero;
                strokeRt.offsetMax = Vector2.zero;
                var strokeImage = strokeGo.AddComponent<Image>();
                strokeImage.sprite = victoryStroke;
                strokeImage.type = Image.Type.Simple;
                strokeImage.preserveAspect = false;
                strokeImage.color = Color.white;
                strokeImage.raycastTarget = false;
            }

            var font = Resources.Load<TMP_FontAsset>("Fonts & Materials/Fonts/AlibabaPuHuiTi-3-115-Black SDF");
            if (font == null)
                font = Resources.Load<TMP_FontAsset>("Fonts & Materials/Fonts/AlibabaPuHuiTi-3-75-SemiBold SDF");

            _victoryTitle = CreateVictoryText("Title", font, 66.7f * PsdToUi, false);
            _victoryMode = CreateVictoryText("Mode", font, 66.7f * PsdToUi, false);
            _victoryBody = CreateVictoryText("Body", font, 48f * PsdToUi, true);

            PlaceFromPsd(_victoryTitle.rectTransform, 67f, 71f, 261f, 64f);
            PlaceFromPsd(_victoryMode.rectTransform, 358f, 71f, 480f, 64f);
            PlaceFromPsd(_victoryBody.rectTransform, 67f, 178f, 1148f, 140f);
        }

        static void PlaceFromPsd(RectTransform rt, float x, float y, float w, float h)
        {
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x * PsdToUi, -y * PsdToUi);
            rt.sizeDelta = new Vector2(w * PsdToUi, h * PsdToUi);
        }

        TMP_Text CreateVictoryText(string name, TMP_FontAsset font, float size, bool wrap)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = victory.gameObject.layer;
            go.transform.SetParent(victory, false);
            var text = go.AddComponent<TextMeshProUGUI>();
            text.font = font;
            text.fontSize = size;
            text.fontStyle = FontStyles.Normal;
            text.alignment = TextAlignmentOptions.TopLeft;
            text.color = Color.white;
            text.enableWordWrapping = wrap;
            text.overflowMode = TextOverflowModes.Overflow;
            text.raycastTarget = false;
            text.characterSpacing = 0f;
            text.richText = false;
            text.text = "";
            return text;
        }

        static CanvasGroup EnsureCanvasGroup(GameObject go)
        {
            var cg = go.GetComponent<CanvasGroup>();
            if (cg == null)
                cg = go.AddComponent<CanvasGroup>();
            return cg;
        }

        static void SyncMatchDurationFromHub()
        {
            var match = ScoreCardMatchDataHub.Current;
            if (match == null)
                return;
            int durationMin = match.matchDuration > 0 ? match.matchDuration : match.time;
            if (durationMin > 0)
                UwbHudData.MatchDurationSeconds = durationMin * 60f;
        }
    }
}
