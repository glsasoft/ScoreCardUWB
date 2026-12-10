using System;
using System.Collections;
using LetsPiu.Base;
using LetsPiu.Base.Localization;
using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.Main.Common.Scripts;
using LetsPiu.UI.ScoreCardCommon;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LetsPiu.UI
{
    /// <summary>
    /// UWB 首杀 / 连杀高光：首杀横幅 + 大号数字特效，沿用 ScoreCardUnity 的预制体与规则。
    /// 特效一次只播一条，播放中到来的新事件直接丢弃；占用最长 8 秒。
    /// </summary>
    public class UwbHighlightHost : MonoBehaviour
    {
        public static UwbHighlightHost Current { get; private set; }

        const string BannerPath = "UwbHighlight/UwbFirstKillBanner";
        const string ConfigPath = "UwbHighlight/UwbHighlightConfig";
        // BUFF 横幅复用 FirstKill 壳，运行时把 KillText 换成 BuffImage（对齐 SCU BuffCaptured）

        const int TopmostSortingOrder = 10000;
        const float BusyTimeoutSeconds = 8f;
        const float AvatarLoadTimeoutSeconds = 2.5f;
        const int UiLayer = 5;

        const string VictimAvatarPath = "VFX/→/Man→";
        const string KillerAvatarPath = "VFX/←/Man←";
        const string KillerNameBoxPath = "VFX/Name←";
        const string VictimNameBoxPath = "VFX/Name→";
        static readonly int VictimMainTexId = Shader.PropertyToID("_MainTex");
        static readonly int KillerMainTexId = Shader.PropertyToID("_MT");

        [SerializeField] Vector2 bannerAnchoredPosition = new Vector2(0f, -175f);
        [SerializeField] float bannerScale = 0.37f;
        [SerializeField] float effectWorldScale = 5f;

        UwbHighlightConfig m_Config;
        ScoreCardFightFirstKillBanner m_Banner;
        ScoreCardFightBuffCapturedBanner m_BuffBanner;
        GameObject m_ActiveEffect;
        float m_BusyUntil;
        int m_Generation;

        public static UwbHighlightHost EnsureOn(Transform hudRoot)
        {
            if (Current != null)
                return Current;
            if (hudRoot == null)
                return null;

            var existing = hudRoot.GetComponentInChildren<UwbHighlightHost>(true);
            if (existing != null)
            {
                Current = existing;
                return existing;
            }

            var go = new GameObject("UwbHighlight", typeof(RectTransform));
            go.layer = hudRoot.gameObject.layer;
            go.transform.SetParent(hudRoot, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            Current = go.AddComponent<UwbHighlightHost>();
            return Current;
        }

        public static UwbHighlightHost EnsureOnHud()
        {
            if (Current != null)
                return Current;
            var hud = UnityEngine.Object.FindObjectOfType<UwbGameHudPanel>(true);
            return hud != null ? EnsureOn(hud.transform) : null;
        }

        void OnEnable()
        {
            Current = this;
        }

        void OnDisable()
        {
            CancelEffect();
            m_Banner?.Hide();
            m_BuffBanner?.Hide();
            if (Current == this)
                Current = null;
        }

        public void PlayFirstBlood(ScoreCardPlayer killer, ScoreCardPlayer victim)
        {
            if (killer == null)
                return;

            EnsureBanner();
            if (m_Banner != null)
            {
                m_BuffBanner?.Hide();
                m_Banner.transform.SetAsLastSibling();
                m_Banner.ShowFirstBlood(killer);
            }

            PlayEffect(Config != null ? Config.firstBloodVfx : null, killer, victim);
        }

        float m_LastStartBannerTime = -100f;

        public void ShowMatchStart()
        {
            // S4 与 BEGIN_PLAY 可能都会到，5 秒内只播一次
            if (Time.unscaledTime - m_LastStartBannerTime < 5f)
                return;
            m_LastStartBannerTime = Time.unscaledTime;
            ShowStatusBanner(b => b.ShowMatchStart());
        }

        public void ShowLast30s()
        {
            ShowStatusBanner(b => b.ShowLast30s());
        }

        UnityEngine.UI.Image m_Fade;

        const float FadeSeconds = 0.5f;

        public IEnumerator FadeToBlack()
        {
            EnsureFade();
            yield return FadeRoutine(0f, 1f);
        }

        public IEnumerator FadeFromBlack()
        {
            EnsureFade();
            yield return FadeRoutine(1f, 0f);
            m_Fade.gameObject.SetActive(false);
        }

        public void CancelFade()
        {
            if (m_Fade != null)
                m_Fade.gameObject.SetActive(false);
        }

        void EnsureFade()
        {
            if (m_Fade == null)
            {
                var go = new GameObject("Fade", typeof(RectTransform), typeof(UnityEngine.UI.Image));
                go.layer = gameObject.layer;
                go.transform.SetParent(transform, false);
                var rt = (RectTransform)go.transform;
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                m_Fade = go.GetComponent<UnityEngine.UI.Image>();
                m_Fade.raycastTarget = false;
            }
            m_Fade.gameObject.SetActive(true);
            m_Fade.transform.SetAsLastSibling();
        }

        IEnumerator FadeRoutine(float from, float to)
        {
            for (float t = 0f; t < FadeSeconds; t += Time.unscaledDeltaTime)
            {
                m_Fade.color = new Color(0f, 0f, 0f, Mathf.Lerp(from, to, t / FadeSeconds));
                yield return null;
            }
            m_Fade.color = new Color(0f, 0f, 0f, to);
        }

        public void ShowMatchEnd()
        {
            ShowStatusBanner(b => b.ShowMatchEnd());
        }

        public void ShowLastKill(string killerName, string victimName)
        {
            ShowStatusBanner(b => b.ShowLastKill(killerName, victimName));
        }

        public void ShowBuffCaptured(ScoreCardPlayer player, bool isRed)
        {
            if (player == null)
                return;
            EnsureBuffBanner();
            if (m_BuffBanner == null)
                return;
            m_Banner?.Hide();
            m_BuffBanner.transform.SetAsLastSibling();
            m_BuffBanner.ShowBuffCaptured(player, isRed);
        }

        public void HideBanner()
        {
            m_Banner?.Hide();
            m_BuffBanner?.Hide();
        }

        void ShowStatusBanner(Action<ScoreCardFightFirstKillBanner> show)
        {
            EnsureBanner();
            if (m_Banner == null)
                return;
            m_BuffBanner?.Hide();
            m_Banner.transform.SetAsLastSibling();
            show(m_Banner);
        }

        const string ComboTipPath = "UwbHighlight/UwbComboTip";
        const string ComboEffectPath = "ComboSlot/VFX_FightingScreen_Combo_Blue";
        const int ComboEffectOrderOffset = 40;

        [SerializeField] Vector2 comboTipAnchoredPosition = new Vector2(0f, -175f);
        [SerializeField] float comboTipScale = 0.4f;

        CanvasGroup m_ComboTip;
        TMP_Text m_ComboTipText;
        Transform m_ComboEffect;
        Coroutine m_ComboTipRoutine;
        readonly System.Collections.Generic.Dictionary<UnityEngine.Component, int> m_ComboOrders = new System.Collections.Generic.Dictionary<UnityEngine.Component, int>();

        /// <summary>竞速靶场连击提示：渐显并播放进入特效，停留后播放消失特效。连续连击时数字变化并重播进入特效。</summary>
        public void ShowComboTip(string playerName, int comboCount)
        {
            if (!EnsureComboTip())
                return;

            m_ComboTipText.text = playerName + "获得了";
            if (m_ComboTipRoutine != null)
                StopCoroutine(m_ComboTipRoutine);
            m_ComboTip.transform.SetAsLastSibling();
            m_ComboTip.gameObject.SetActive(true);
            ApplyComboEffectOrder();
            string number = comboCount.ToString();
            SetNumerical("Canvas/Numerical", number);
            SetNumerical("Canvas_Eff/Numerical", number);
            PlayComboState("Combo_Enter");
            m_ComboTipRoutine = StartCoroutine(ComboTipRoutine());
        }

        IEnumerator ComboTipRoutine()
        {
            for (float t = 0f; t < 0.3f; t += Time.unscaledDeltaTime)
            {
                m_ComboTip.alpha = t / 0.3f;
                yield return null;
            }
            m_ComboTip.alpha = 1f;
            yield return new WaitForSecondsRealtime(1.5f);
            PlayComboState("Combo_End");
            yield return new WaitForSecondsRealtime(1f);
            m_ComboTip.alpha = 0f;
            m_ComboTip.gameObject.SetActive(false);
            m_ComboTipRoutine = null;
        }

        bool EnsureComboTip()
        {
            if (m_ComboTip != null)
                return true;

            var prefab = Resources.Load<GameObject>(ComboTipPath);
            if (prefab == null)
            {
                Debug.LogWarning("[UwbHighlight] 缺少连击提示预制体 " + ComboTipPath);
                return false;
            }

            var go = Instantiate(prefab, transform, false);
            go.name = "ComboTip";
            var rt = (RectTransform)go.transform;
            rt.anchoredPosition = comboTipAnchoredPosition;
            rt.localScale = Vector3.one * comboTipScale;
            m_ComboTip = go.GetComponent<CanvasGroup>();
            m_ComboTipText = go.transform.Find("Text (TMP)")?.GetComponent<TMP_Text>();
            m_ComboEffect = go.transform.Find(ComboEffectPath);
            return m_ComboTip != null && m_ComboTipText != null;
        }

        // 特效预制体里粒子的 sortingOrder 很小，会被面板 Canvas 压住，按 HUD 层级整体抬高并保持相对前后关系
        void ApplyComboEffectOrder()
        {
            var canvas = GetComponentInParent<Canvas>();
            if (m_ComboEffect == null || canvas == null)
                return;
            int baseOrder = canvas.sortingOrder + ComboEffectOrderOffset;
            foreach (var r in m_ComboEffect.GetComponentsInChildren<Renderer>(true))
            {
                if (!m_ComboOrders.TryGetValue(r, out int original))
                    m_ComboOrders[r] = original = r.sortingOrder;
                r.sortingOrder = baseOrder + original;
            }
            foreach (var c in m_ComboEffect.GetComponentsInChildren<Canvas>(true))
            {
                if (!m_ComboOrders.TryGetValue(c, out int original))
                    m_ComboOrders[c] = original = c.sortingOrder;
                c.overrideSorting = true;
                c.sortingOrder = baseOrder + original;
            }
        }

        void SetNumerical(string path, string number)
        {
            var text = m_ComboEffect != null ? m_ComboEffect.Find(path)?.GetComponent<TMP_Text>() : null;
            if (text != null)
                text.text = number;
        }

        void PlayComboState(string state)
        {
            var animator = m_ComboEffect != null ? m_ComboEffect.GetComponent<Animator>() : null;
            if (animator == null || !animator.isActiveAndEnabled)
                return;
            animator.Play(state, 0, 0f);
            animator.Update(0f);
        }

        public void PlayCombo(int comboCount, ScoreCardPlayer killer, ScoreCardPlayer victim)
        {
            var vfx = Config != null ? Config.comboVfx : null;
            if (comboCount < 2 || vfx == null || vfx.Length == 0)
                return;
            PlayEffect(vfx[Mathf.Min(comboCount - 2, vfx.Length - 1)], killer, victim);
        }

        public void Clear()
        {
            if (m_ComboTip != null)
            {
                if (m_ComboTipRoutine != null)
                    StopCoroutine(m_ComboTipRoutine);
                m_ComboTipRoutine = null;
                m_ComboTip.alpha = 0f;
                m_ComboTip.gameObject.SetActive(false);
            }
            CancelEffect();
            m_Banner?.Hide();
            m_BuffBanner?.Hide();
        }

        UwbHighlightConfig Config
        {
            get
            {
                if (m_Config == null)
                    m_Config = Resources.Load<UwbHighlightConfig>(ConfigPath);
                return m_Config;
            }
        }

        void EnsureBanner()
        {
            if (m_Banner != null)
                return;

            var prefab = Resources.Load<GameObject>(BannerPath);
            if (prefab == null)
            {
                Debug.LogWarning("[UwbHighlight] 缺少首杀横幅预制体 " + BannerPath);
                return;
            }

            var go = Instantiate(prefab, transform, false);
            go.name = "FirstKill";
            var rt = (RectTransform)go.transform;
            rt.anchoredPosition = bannerAnchoredPosition;
            rt.localScale = Vector3.one * bannerScale;
            m_Banner = go.AddComponent<ScoreCardFightFirstKillBanner>();
            var canvas = GetComponentInParent<Canvas>();
            m_Banner.SetEffectOrder(canvas != null ? canvas.sortingOrder + 5 : 130);
        }

        void EnsureBuffBanner()
        {
            if (m_BuffBanner != null)
                return;

            var prefab = Resources.Load<GameObject>(BannerPath);
            if (prefab == null)
            {
                Debug.LogWarning("[UwbHighlight] 缺少横幅壳预制体 " + BannerPath);
                return;
            }

            var go = Instantiate(prefab, transform, false);
            go.name = "BuffCaptured";
            var rt = (RectTransform)go.transform;
            rt.anchoredPosition = bannerAnchoredPosition;
            // SCU BuffImage 本身还有 0.6 缩放；横幅整体与首杀同缩放，图略放大一点更接近观感
            rt.localScale = Vector3.one * bannerScale;

            // FirstKill 壳上的 KillText 换成 BuffImage（SCU BuffCaptured 结构；不能同物体挂两个 Graphic）
            var kill = go.transform.Find("KillText");
            if (kill != null)
            {
                int sibling = kill.GetSiblingIndex();
                UnityEngine.Object.Destroy(kill.gameObject);
                var buffGo = new GameObject("BuffImage", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                buffGo.layer = go.layer;
                buffGo.transform.SetParent(go.transform, false);
                buffGo.transform.SetSiblingIndex(sibling);
                var krt = (RectTransform)buffGo.transform;
                krt.anchorMin = krt.anchorMax = new Vector2(0.5f, 0.5f);
                krt.pivot = new Vector2(0.5f, 0.5f);
                krt.anchoredPosition = Vector2.zero;
                // 对齐 SCU：500×372，本地再缩 0.6
                krt.sizeDelta = new Vector2(500f, 372f);
                krt.localScale = Vector3.one * 0.6f;
                var img = buffGo.GetComponent<Image>();
                img.raycastTarget = false;
                img.preserveAspect = true;
                img.color = Color.white;
            }

            m_BuffBanner = go.AddComponent<ScoreCardFightBuffCapturedBanner>();
            var canvas = GetComponentInParent<Canvas>();
            m_BuffBanner.SetEffectOrder(canvas != null ? canvas.sortingOrder + 5 : 130);
        }

        void PlayEffect(GameObject prefab, ScoreCardPlayer killer, ScoreCardPlayer victim)
        {
            if (prefab == null)
                return;
            if (Time.unscaledTime < m_BusyUntil)
                return;

            int generation = ++m_Generation;
            m_BusyUntil = Time.unscaledTime + BusyTimeoutSeconds;
            StartCoroutine(PlayEffectRoutine(prefab, killer, victim, generation));
        }

        void CancelEffect()
        {
            ++m_Generation;
            m_BusyUntil = 0f;
            if (m_ActiveEffect != null)
            {
                Destroy(m_ActiveEffect);
                m_ActiveEffect = null;
            }
        }

        IEnumerator PlayEffectRoutine(GameObject prefab, ScoreCardPlayer killer, ScoreCardPlayer victim, int generation)
        {
            Texture2D killerTex = null, victimTex = null;
            int pending = 2;
            LoadAvatar(killer, t => { killerTex = t; pending--; });
            LoadAvatar(victim, t => { victimTex = t; pending--; });

            float deadline = Time.unscaledTime + AvatarLoadTimeoutSeconds;
            while (pending > 0 && Time.unscaledTime < deadline)
                yield return null;
            if (generation != m_Generation)
                yield break;

            var go = Instantiate(prefab, transform, false);
            m_ActiveEffect = go;
            SetLayerRecursive(go, UiLayer);
            PlaceEffect(go);

            ApplyAvatar(go, KillerAvatarPath, killerTex, KillerMainTexId);
            ApplyAvatar(go, VictimAvatarPath, victimTex, VictimMainTexId);
            ApplyName(go, KillerNameBoxPath, killer);
            ApplyName(go, VictimNameBoxPath, victim);

            EffectUtility.SetEffectOrder(go, TopmostSortingOrder);
            KillstreakNameLabel.BringToFront(go);

            m_BusyUntil = Time.unscaledTime + BusyTimeoutSeconds;
            yield return WaitAnimatorOnce(go);

            if (generation == m_Generation)
            {
                m_BusyUntil = 0f;
                m_ActiveEffect = null;
            }

            Destroy(go);
        }

        // 按父节点缩放换算成固定世界大小；放到屏幕正中（对齐 SCU topEffectRoot），避免与顶部横幅重叠。
        void PlaceEffect(GameObject go)
        {
            float parentScale = transform.lossyScale.x;
            go.transform.localScale = Vector3.one * (parentScale > 0.0001f ? effectWorldScale / parentScale : effectWorldScale);

            // HighlightHost 全屏铺满、pivot 居中，localPosition=0 即屏幕中央
            go.transform.localPosition = Vector3.zero;
            go.transform.SetAsLastSibling();
        }

        static void SetLayerRecursive(GameObject go, int layer)
        {
            foreach (var t in go.GetComponentsInChildren<Transform>(true))
                t.gameObject.layer = layer;
        }

        static void LoadAvatar(ScoreCardPlayer player, Action<Texture2D> done)
        {
            if (player == null || string.IsNullOrEmpty(player.wxHeadImgUrl) || WebImageLoader.Instance == null)
            {
                done(null);
                return;
            }

            WebImageLoader.Instance.LoadSquareImage(player.wxHeadImgUrl, done);
        }

        static void ApplyAvatar(GameObject root, string path, Texture2D tex, int propertyId)
        {
            if (tex == null)
                return;
            var child = root.transform.Find(path);
            var renderer = child != null ? child.GetComponent<Renderer>() : null;
            if (renderer != null)
                renderer.material.SetTexture(propertyId, tex);
        }

        static void ApplyName(GameObject root, string boxPath, ScoreCardPlayer player)
        {
            if (player == null)
                return;
            var box = root.transform.Find(boxPath);
            if (box == null)
                return;
            string playerName = string.IsNullOrEmpty(player.customerName)
                ? LocalizationManager.S.GetText("200013", player.id)
                : player.customerName;
            KillstreakNameLabel.Setup(box, playerName);
        }

        static IEnumerator WaitAnimatorOnce(GameObject root)
        {
            const float fallbackSeconds = 2.5f;
            var animator = root.GetComponentInChildren<Animator>(true);
            if (animator == null || !animator.isActiveAndEnabled)
            {
                yield return new WaitForSecondsRealtime(fallbackSeconds);
                yield break;
            }

            float clipLength = 0f;
            for (int i = 0; i < 10; i++)
            {
                yield return null;
                var info = animator.GetCurrentAnimatorStateInfo(0);
                if (info.length > 0.01f)
                {
                    clipLength = info.length / Mathf.Max(info.speed, 0.01f);
                    break;
                }
            }

            if (clipLength <= 0.01f)
                clipLength = fallbackSeconds;

            float deadline = Time.unscaledTime + clipLength + 0.25f;
            while (Time.unscaledTime < deadline)
            {
                var info = animator.GetCurrentAnimatorStateInfo(0);
                if (info.length > 0.01f && info.normalizedTime >= 1f)
                    yield break;
                yield return null;
            }
        }
    }
}
