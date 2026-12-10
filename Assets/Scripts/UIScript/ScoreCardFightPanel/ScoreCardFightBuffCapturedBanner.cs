using System.Collections;
using DG.Tweening;
using LetsPiu.Base;
using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.Main.Common.Scripts;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LetsPiu.UI
{
    /// <summary>
    /// BUFF 夺取横幅：沿用 ScoreCardUnity 的 BuffCaptured 结构与表现。
    /// UWB 侧从图集资源 <c>Resources/UwbHighlight/red_buff</c>、<c>blue_buff</c> 取图，不依赖 FightPanel 图集。
    /// </summary>
    public class ScoreCardFightBuffCapturedBanner : MonoBehaviour
    {
        const string SpritePathRed = "UwbHighlight/red_buff";
        const string SpritePathBlue = "UwbHighlight/blue_buff";

        const float FadeInSeconds = 0.4f;
        const float FadeOutSeconds = 0.5f;
        const float HoldBuffCapturedSeconds = 2.5f;

        [SerializeField] GameObject headRoot;
        [SerializeField] GameObject playerNameRoot;
        [SerializeField] TMP_Text playerNameText;
        [SerializeField] Image buffImage;
        [SerializeField] Image headIcon;
        [SerializeField] GameObject headFrameEffect;

        CanvasGroup m_CanvasGroup;
        Coroutine m_SequenceCoroutine;
        MonoBehaviour m_SequenceHost;
        string m_HeadUrl;
        static Sprite s_RedSprite;
        static Sprite s_BlueSprite;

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
                headRoot = transform.Find("Head")?.gameObject;
            if (playerNameRoot == null)
                playerNameRoot = transform.Find("PlayerName")?.gameObject;
            if (playerNameText == null)
                playerNameText = transform.Find("PlayerName")?.GetComponent<TMP_Text>();
            if (buffImage == null)
                buffImage = transform.Find("BuffImage")?.GetComponent<Image>();
            if (headIcon == null)
                headIcon = transform.Find("Head/HeadFrame/HeadIcon")?.GetComponent<Image>();
            if (headFrameEffect == null)
                headFrameEffect = transform.Find("Head/VFX_Icon_ProfileFrame_02")?.gameObject;
        }

        public void SetEffectOrder(int baseOrder)
        {
            EffectUtility.SetEffectOrder(headFrameEffect, baseOrder, null, null);
        }

        public void Hide()
        {
            ResetHiddenImmediate();
        }

        public void ShowBuffCaptured(ScoreCardPlayer player, bool isRed)
        {
            if (player == null)
                return;

            ResolveRefsIfNeeded();
            SetPlayerInfoVisible(true);

            if (playerNameText)
            {
                int displayId = player.vestId > 0 ? player.vestId : player.id;
                playerNameText.text = displayId.ToString();
            }

            ApplyBuffSprite(isRed);
            BindHeadIcon(player);
            PlayBannerSequence(HoldBuffCapturedSeconds);

            if (headFrameEffect && headFrameEffect.transform.childCount > 0)
                headFrameEffect.transform.GetChild(0).SafeSetActive(!string.IsNullOrEmpty(player.customerId));
        }

        void ApplyBuffSprite(bool isRed)
        {
            if (buffImage == null)
                return;

            Sprite sprite = isRed ? LoadRed() : LoadBlue();
            if (sprite == null)
            {
                Debug.LogWarning("[ScoreCardFightBuffCapturedBanner] 缺少 BUFF 图 "
                                 + (isRed ? SpritePathRed : SpritePathBlue));
                return;
            }

            buffImage.sprite = sprite;
            buffImage.preserveAspect = true;
            buffImage.enabled = true;
        }

        static Sprite LoadRed()
        {
            if (s_RedSprite == null)
                s_RedSprite = Resources.Load<Sprite>(SpritePathRed);
            return s_RedSprite;
        }

        static Sprite LoadBlue()
        {
            if (s_BlueSprite == null)
                s_BlueSprite = Resources.Load<Sprite>(SpritePathBlue);
            return s_BlueSprite;
        }

        void SetPlayerInfoVisible(bool visible)
        {
            headRoot.SafeSetActive(visible);
            playerNameRoot.SafeSetActive(visible);

            var space = transform.Find("Space");
            if (space != null)
                space.gameObject.SetActive(visible);

            var space1 = transform.Find("Space (1)");
            if (space1 != null)
                space1.gameObject.SetActive(visible);

            if (buffImage != null)
                buffImage.gameObject.SetActive(visible);
        }

        void BindHeadIcon(ScoreCardPlayer player)
        {
            if (headIcon == null || string.IsNullOrEmpty(player.wxHeadImgUrl))
            {
                m_HeadUrl = null;
                if (headIcon)
                {
                    headIcon.overrideSprite = null;
                    var def = headIcon.transform.parent.Find("HeadIconDefault");
                    def.SafeSetActive(true);
                }
                return;
            }

            m_HeadUrl = player.wxHeadImgUrl;
            WebImageLoader.Instance.LoadSquareSprite(m_HeadUrl, sprite =>
            {
                if (headIcon == null || sprite == null || m_HeadUrl != player.wxHeadImgUrl)
                    return;

                headIcon.overrideSprite = sprite;
                headIcon.transform.parent.Find("HeadIconDefault").SafeSetActive(false);
            });
        }

        void PlayBannerSequence(float holdSeconds)
        {
            StopSequence();
            EnsureCanvasGroup();
            gameObject.SetActive(true);

            var host = ResolveCoroutineHost();
            if (host == null)
            {
                Debug.LogWarning("[ScoreCardFightBuffCapturedBanner] 宿主未激活，跳过横幅播放");
                return;
            }

            m_SequenceHost = host;
            m_SequenceCoroutine = host.StartCoroutine(PlayBannerSequenceCoroutine(holdSeconds));
        }

        MonoBehaviour ResolveCoroutineHost()
        {
            if (isActiveAndEnabled)
                return this;

            var panel = GetComponentInParent<AbstractPanel>(true);
            if (panel != null && panel.isActiveAndEnabled)
                return panel;

            // UWB HighlightHost 本身即可驱动协程
            var host = GetComponentInParent<UwbHighlightHost>(true);
            if (host != null && host.isActiveAndEnabled)
                return host;

            return null;
        }

        void EnsureCanvasGroup()
        {
            if (m_CanvasGroup != null)
                return;
            m_CanvasGroup = GetComponent<CanvasGroup>();
            if (m_CanvasGroup == null)
                m_CanvasGroup = gameObject.AddComponent<CanvasGroup>();
        }

        IEnumerator PlayBannerSequenceCoroutine(float holdSeconds)
        {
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
                if (animator != null)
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
                if (animator != null)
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
                    host.StopCoroutine(m_SequenceCoroutine);
                m_SequenceCoroutine = null;
                m_SequenceHost = null;
            }

            if (m_CanvasGroup != null)
                m_CanvasGroup.DOKill();
        }

        void ResetHiddenImmediate()
        {
            StopSequence();
            if (m_CanvasGroup != null)
                m_CanvasGroup.alpha = 0f;
            gameObject.SetActive(false);
        }
    }
}
