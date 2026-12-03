using System.Collections;
using DG.Tweening;
using LetsPiu.Character;
using LetsPiu.UI.ScoreCardRuntime;
using LetsPiu.UIDefine;
using UnityEngine;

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

        [SerializeField] UwbHudTopBar topBar;
        [SerializeField] RectTransform victory;
        [SerializeField] RectTransform legendBg;
        [SerializeField] float stowDuration = DefaultStowDuration;

        CanvasGroup _victoryGroup;
        CanvasGroup _legendGroup;
        Vector2 _victoryRest;
        Vector2 _legendRest;
        bool _restCaptured;
        bool _stowing;
        Sequence _stowSeq;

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
            SyncMatchDurationFromHub();
            UwbHudData.RemainSeconds = UwbHudData.MatchDurationSeconds;
            HideLocalTopBar();
            EnsureStowTargets();
            ResetStowVisual();
            UwbGameHudPanel.ApplyPrematchTopChrome();
        }

        public override void OnClose()
        {
            KillStowTween();
            _stowing = false;
            VenuePrematchLook.SetActive(false);
            UwbPrematchMapCamera.RestoreDefaultView();
            if (UwbHudData.IsPreMatchWait)
                UwbHudData.Phase = UwbHudPhase.Fighting;
            base.OnClose();
        }

        void LateUpdate()
        {
            if (!_stowing)
                UwbGameHudPanel.RefreshPrematchTopBar();
        }

        void OnDestroy()
        {
            KillStowTween();
            VenuePrematchLook.SetActive(false);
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
            UwbPrematchMapCamera.RestoreDefaultView();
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
            Transform root = topBar.transform.parent != null
                             && topBar.transform.parent.name == "UwbHudTopBarRoot"
                ? topBar.transform.parent
                : topBar.transform;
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
