using System.Collections;
using DG.Tweening;
using LetsPiu;
using LetsPiu.Base;
using LetsPiu.Base.Localization;
using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.Main.Common.Scripts;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LetsPiu.UI
{
    /// <summary>
    /// S4 顶部 FirstKill 横幅：首杀 / 游戏开始 / 最后30秒 / 游戏结束。
    /// 挂载在 ScoreCardFightPanel/FirstKill。
    /// </summary>
    public class ScoreCardFightFirstKillBanner : MonoBehaviour
    {
        const string TextFirstBlood = "完成了首杀";
        const string TextMatchStart = "游戏开始";
        const string TextLast30s = "最后30秒";
        const string TextMatchEnd = "游戏结束";
        const float FadeInSeconds = 0.4f;
        const float FadeOutSeconds = 0.5f;
        const float HoldFirstBloodSeconds = 2.5f;
        const float HoldMatchStartSeconds = 2f;
        const float HoldLast30sSeconds = 2f;
        const float HoldMatchEndSeconds = 2f;
        const float HoldLastKillSeconds = 3f;

        [SerializeField] GameObject headRoot;
        [SerializeField] GameObject playerNameRoot;
        [SerializeField] TMP_Text playerNameText;
        [SerializeField] TMP_Text killText;
        [SerializeField] Image headIcon;
        [SerializeField] GameObject headFrameEffect;

        CanvasGroup m_CanvasGroup;
        Coroutine m_SequenceCoroutine;
        MonoBehaviour m_SequenceHost;
        string m_HeadUrl;

        void Awake()
        {
            EnsureCanvasGroup();
            ResolveRefsIfNeeded();
            ResetHiddenImmediate();
        }

        void OnDisable()
        {
            StopSequence();
        }

        void ResolveRefsIfNeeded()
        {
            if (headRoot == null)
            {
                headRoot = transform.Find("Head")?.gameObject;
            }

            if (playerNameRoot == null)
            {
                playerNameRoot = transform.Find("PlayerName")?.gameObject;
            }

            if (playerNameText == null)
            {
                playerNameText = transform.Find("PlayerName")?.GetComponent<TMP_Text>();
            }

            if (killText == null)
            {
                killText = transform.Find("KillText")?.GetComponent<TMP_Text>();
            }

            if (headIcon == null)
            {
                headIcon = transform.Find("Head/HeadFrame/HeadIcon")?.GetComponent<Image>();
            }

            if (headFrameEffect == null)
            {
                headFrameEffect = transform.Find("Head/VFX_Icon_ProfileFrame_02")?.gameObject;
            }
        }

        public void SetEffectOrder(int baseOrder)
        {
            EffectUtility.SetEffectOrder(headFrameEffect, baseOrder, null, null);
        }

        public void ShowFirstBlood(ScoreCardPlayer player)
        {
            ShowPlayerBanner(player, TextFirstBlood, HoldFirstBloodSeconds);
        }

        public void Hide()
        {
            ResetHiddenImmediate();
        }

        void ShowPlayerBanner(ScoreCardPlayer player, string bannerText, float holdSeconds)
        {
            if (player == null)
            {
                return;
            }

            ResolveRefsIfNeeded();
            SetPlayerInfoVisible(true);

            if (playerNameText)
            {
                playerNameText.text = string.IsNullOrEmpty(player.customerName)
                    ? LocalizationManager.S.GetText("200013", player.id)
                    : player.customerName;
            }

            if (killText)
            {
                killText.text = bannerText;
            }

            BindHeadIcon(player);
            PlayBannerSequence(holdSeconds);

            if (headFrameEffect)
                headFrameEffect.transform.GetChild(0).SafeSetActive(!string.IsNullOrEmpty(player.customerId));
        }

        public void ShowMatchStart()
        {
            ResolveRefsIfNeeded();
            SetPlayerInfoVisible(false);

            if (killText)
            {
                killText.text = TextMatchStart;
            }

            PlayBannerSequence(HoldMatchStartSeconds);
        }

        public void ShowMatchEnd()
        {
            ResolveRefsIfNeeded();
            SetPlayerInfoVisible(false);

            if (killText)
            {
                killText.text = TextMatchEnd;
            }

            PlayBannerSequence(HoldMatchEndSeconds);
        }

        public void ShowLast30s()
        {
            ResolveRefsIfNeeded();
            SetPlayerInfoVisible(false);

            if (killText)
            {
                killText.text = TextLast30s;
            }

            PlayBannerSequence(HoldLast30sSeconds);
        }

        /// <summary>最后击杀回顾标题：与「游戏开始」同款背景条，整句「最后击杀 A 击杀 B」。</summary>
        public void ShowLastKill(string killerName, string victimName)
        {
            ResolveRefsIfNeeded();
            SetPlayerInfoVisible(false);

            string a = string.IsNullOrEmpty(killerName) ? "?" : killerName;
            string b = string.IsNullOrEmpty(victimName) ? "?" : victimName;
            if (killText)
                killText.text = $"最后击杀 {a} 击杀 {b}";

            PlayBannerSequence(HoldLastKillSeconds);
        }


        void SetPlayerInfoVisible(bool visible)
        {
            headRoot.SafeSetActive(visible);
            playerNameRoot.SafeSetActive(visible);

            var space = transform.Find("Space");
            if (space != null)
            {
                space.gameObject.SetActive(visible);
            }

            var space1 = transform.Find("Space (1)");
            if (space1 != null)
            {
                space1.gameObject.SetActive(visible);
            }
        }

        void BindHeadIcon(ScoreCardPlayer player)
        {
            if (headIcon == null || string.IsNullOrEmpty(player.wxHeadImgUrl))
            {
                m_HeadUrl = null;
                if (headIcon)
                {
                    headIcon.overrideSprite = null;
                    headIcon.transform.parent.Find("HeadIconDefault").SafeSetActive(true);
                }
                return;
            }

            m_HeadUrl = player.wxHeadImgUrl;
            WebImageLoader.Instance.LoadSquareSprite(m_HeadUrl, sprite =>
            {
                if (headIcon == null || sprite == null || m_HeadUrl != player.wxHeadImgUrl)
                {
                    return;
                }

                headIcon.overrideSprite = sprite;
                headIcon.transform.parent.Find("HeadIconDefault").SafeSetActive(false);
            });
        }

        void PlayBannerSequence(float holdSeconds)
        {
            StopSequence();
            EnsureCanvasGroup();
            gameObject.SetActive(true);

            // FirstKill 平时是 inactive；若父节点当帧尚未激活，在本对象上 StartCoroutine 会失败。
            // 改由已激活的 Panel 宿主启动协程，保证开场/首杀横幅一定能播。
            var host = ResolveCoroutineHost();
            if (host == null)
            {
                Debug.LogWarning("[ScoreCardFightFirstKillBanner] 宿主未激活，跳过横幅播放");
                return;
            }

            m_SequenceHost = host;
            m_SequenceCoroutine = host.StartCoroutine(PlayBannerSequenceCoroutine(holdSeconds));
        }

        MonoBehaviour ResolveCoroutineHost()
        {
            if (isActiveAndEnabled)
            {
                return this;
            }

            var panel = GetComponentInParent<AbstractPanel>(true);
            if (panel != null && panel.isActiveAndEnabled)
            {
                return panel;
            }

            return null;
        }

        void EnsureCanvasGroup()
        {
            if (m_CanvasGroup != null)
            {
                return;
            }

            m_CanvasGroup = GetComponent<CanvasGroup>();
            if (m_CanvasGroup == null)
            {
                m_CanvasGroup = gameObject.AddComponent<CanvasGroup>();
            }
        }

        IEnumerator PlayBannerSequenceCoroutine(float holdSeconds)
        {
            // 若本对象刚被激活，等一帧确保 activeInHierarchy 稳定后再播动画。
            if (!gameObject.activeInHierarchy)
            {
                gameObject.SetActive(true);
                yield return null;
            }

            if (!gameObject.activeInHierarchy)
            {
                m_SequenceCoroutine = null;
                m_SequenceHost = null;
                yield break;
            }

            m_CanvasGroup.DOKill();
            m_CanvasGroup.alpha = 0f;

            if (headFrameEffect)
            {
                var animator = headFrameEffect.GetComponent<Animator>();
                animator.Play("VFX_Icon_ProfileFrame_02_Start");
            }
            yield return m_CanvasGroup
                .DOFade(1f, FadeInSeconds)
                .SetEase(Ease.OutQuad)
                .WaitForCompletion();

            yield return new WaitForSecondsRealtime(holdSeconds);

            if (headFrameEffect)
            {
                var animator = headFrameEffect.GetComponent<Animator>();
                animator.Play("VFX_Icon_ProfileFrame_02_Start_FadeOut");
            }
            yield return m_CanvasGroup
                .DOFade(0f, FadeOutSeconds)
                .SetEase(Ease.InQuad)
                .WaitForCompletion();

            m_SequenceCoroutine = null;
            m_SequenceHost = null;
            ResetHiddenImmediate();
        }

        void StopSequence()
        {
            if (m_SequenceCoroutine != null)
            {
                var host = m_SequenceHost != null ? m_SequenceHost : this;
                if (host != null)
                {
                    host.StopCoroutine(m_SequenceCoroutine);
                }

                m_SequenceCoroutine = null;
                m_SequenceHost = null;
            }

            if (m_CanvasGroup != null)
            {
                m_CanvasGroup.DOKill();
            }
        }

        void ResetHiddenImmediate()
        {
            StopSequence();
            if (m_CanvasGroup != null)
            {
                m_CanvasGroup.alpha = 0f;
            }

            gameObject.SetActive(false);
        }
    }
}
