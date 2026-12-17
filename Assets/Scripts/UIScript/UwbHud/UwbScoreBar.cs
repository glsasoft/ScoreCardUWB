using System.Collections.Generic;
using Coffee.UIExtensions;
using LetsPiu.Base;
using UnityEngine;
using UnityEngine.UI;

namespace LetsPiu.UI
{
    /// <summary>
    /// 顶部红蓝对比进度条（含升降级、分割线特效），由 ScoreCardUnity 的 ScoreModeNvNFightTopbar 预制体裁出 FillBg 部分，
    /// 比分到条宽的换算与特效切换沿用 ScoreModeFightTopbarBase.ApplyTopScoreValues。
    /// 预制体内的子节点和特效都靠名字查找，见 Awake。
    /// </summary>
    public class UwbScoreBar : MonoBehaviour
    {
        const float FullWidthHalf = 2195f;

        /// <summary>ScoreCardUnity 根画布缩放：10240x1440 参考分辨率 + 透视相机，1080 高屏幕上为 72.794 / 1440。</summary>
        internal const float OriginalCanvasScale = 0.05055f;

        /// <summary>分割线特效相对原版尺寸的比例。</summary>
        const float SplitEffectRatio = 0.375f;

        [Tooltip("盖在比分条上方的 Canvas（中央计时牌、旗帜、文字所在层），由 HUD 预制体连好")]
        [SerializeField] Canvas topCanvas;

        Canvas m_FillCanvas;
        Image m_RedFill;
        Image m_BlueFill;
        GameObject m_Split;
        GameObject m_RedLvUp;
        GameObject m_BlueLvUp;
        GameObject m_RedNormal;
        GameObject m_RedHigh;
        GameObject m_BlueNormal;
        GameObject m_BlueHigh;
        GameObject m_FillEffectRoot;
        GameObject m_RedFillEffect;
        GameObject m_BlueFillEffect;

        int m_LastRed = -1;
        int m_LastBlue = -1;
        int m_AppliedPanelOrder = int.MinValue;
        Canvas m_PanelCanvas;

        void Awake()
        {
            m_FillCanvas = Find<Canvas>("FillBg");
            m_RedFill = Find<Image>("FillBg/RedFill");
            m_BlueFill = Find<Image>("FillBg/BlueFill");
            m_Split = Find("FillBg/VFX_FightingScreen_Line");
            m_RedLvUp = Find("FillBg/VFX_FightingScreen_Lvlup_Red");
            m_BlueLvUp = Find("FillBg/VFX_FightingScreen_Lvlup");
            m_FillEffectRoot = Find("FillBg/Mask/FillEffect");
            m_RedFillEffect = Find("FillBg/Mask/FillEffect/VFX_FightingScreen_Plater_Red");
            m_BlueFillEffect = Find("FillBg/Mask/FillEffect/VFX_FightingScreen_Plater_Blue");
            m_RedNormal = Find("VFX_FightingScreen_Plater_Red_Normal02");
            m_RedHigh = Find("VFX_FightingScreen_Plater_Red_High02");
            m_BlueNormal = Find("VFX_FightingScreen_Plater_Blue_Normal02");
            m_BlueHigh = Find("VFX_FightingScreen_Plater_Blue_High02");

            EnsureRootCanvas();
            AlignHudCanvases();
            RepairFillMask();
            WarmupHudShaders();
            ResolveCanvases();
            ApplyCanvasOrder(force: true);

            // 比分条整体缩放后，UIParticle 的粒子尺寸会被父节点缩放重复乘一次（实测变成缩放比例的平方），
            // 这里除回去，特效才能和缩放后的进度条等宽。
            m_Particles = GetComponentsInChildren<UIParticle>(true);
            m_ParticleBaseScales = new Vector3[m_Particles.Length];
            for (int i = 0; i < m_Particles.Length; i++)
                m_ParticleBaseScales[i] = m_Particles[i].scale3D;
            ApplyParticleScale();

            // 分割线特效的尺寸是按 ScoreCardUnity 的画布比例做的（光束长度、宽度、光晕都是绝对大小），
            // 比分条缩小后它会跟着变小，这里先放回原版的世界尺寸，再按 SplitEffectRatio 等比缩小。
            if (m_Split != null)
                m_Split.transform.localScale *= OriginalCanvasScale * SplitEffectRatio / m_Split.transform.lossyScale.x;

            // 预制体里 Wave、Lizi 这些粒子在 Default 层，UICamera 只渲染 UI 层，所以看不到，统一放到比分条所在的 UI 层。
            int uiLayer = LayerMask.NameToLayer("UI");
            foreach (Transform t in GetComponentsInChildren<Transform>(true))
                t.gameObject.layer = uiLayer;

            m_LogScreen = new Vector2Int(Screen.width, Screen.height);
            LogScaleState("Awake");
        }

        void OnEnable()
        {
            EnsureRootCanvas();
            AlignHudCanvases();
            RepairFillMask();
            ApplyCanvasOrder(force: true);
            StartCoroutine(KickEffectsAfterShown());
        }

        // 比分条一出现时，默认已开着的常态流光（0:0 / 平分）有时没有真正开始模拟，只看得到分割线；
        // 等 HUD 画出来几帧后把它们关开一次，和比分一变化时的重启效果一样。
        System.Collections.IEnumerator KickEffectsAfterShown()
        {
            for (int i = 0; i < 3; i++)
                yield return null;
            RestartIfActive(m_RedNormal);
            RestartIfActive(m_BlueNormal);
            RestartIfActive(m_RedHigh);
            RestartIfActive(m_BlueHigh);
            RestartIfActive(m_FillEffectRoot);
            PlayParticles(m_RedNormal);
            PlayParticles(m_BlueNormal);
            PlayParticles(m_FillEffectRoot);
            PlayParticles(m_Split);
        }

        static void RestartIfActive(GameObject go)
        {
            if (go != null && go.activeSelf)
                Restart(go);
        }

        /// <summary>顶栏显隐/移入后强制重算特效 Canvas 层级。</summary>
        public void RefreshSorting()
        {
            EnsureRootCanvas();
            AlignHudCanvases();
            ApplyCanvasOrder(force: true);
        }

        // 排查 4K 下比分条特效异常：记录各时刻的分辨率、画布缩放、特效缩放
        Vector2Int m_LogScreen;
        float m_LogTimer;
        bool m_LogDelayed;

        void LogScaleState(string reason)
        {
            Canvas root = m_PanelCanvas != null ? m_PanelCanvas.rootCanvas : null;
            var sb = new System.Text.StringBuilder();
            sb.Append($"[UwbScoreBar] {reason} screen={Screen.width}x{Screen.height} fullscreen={Screen.fullScreen} ");
            sb.Append($"rootCanvas={(root != null ? root.name : "null")} rootScale={(root != null ? root.transform.localScale.x : 0f):0.#####} ");
            sb.Append($"rootRect={(root != null ? ((RectTransform)root.transform).rect.size.ToString() : "null")} ");
            sb.Append($"barLocal={transform.localScale.x:0.#####} barLossy={transform.lossyScale.x:0.#####} ");
            if (m_Split != null)
                sb.Append($"splitLocal={m_Split.transform.localScale.x:0.#####} splitLossy={m_Split.transform.lossyScale.x:0.#####} splitActive={m_Split.activeInHierarchy} ");
            UIParticle[] particles = GetComponentsInChildren<UIParticle>(true);
            sb.Append($"uiParticles={particles.Length}");
            int loggedActive = 0;
            for (int i = 0; i < particles.Length; i++)
            {
                if (!particles[i].gameObject.activeInHierarchy)
                    continue;
                sb.Append($" [{particles[i].name} scale3D={particles[i].scale3D.x:0.#####} active=True]");
                loggedActive++;
                if (loggedActive >= 8)
                    break;
            }

            Canvas hudCanvas = m_RootCanvas != null ? m_RootCanvas : m_FillCanvas;
            if (hudCanvas != null)
            {
                sb.Append($" gamma={hudCanvas.vertexColorAlwaysGammaSpace} channels={(int)hudCanvas.additionalShaderChannels}");
            }

            Debug.Log(sb.ToString());
        }

        GameObject Find(string path)
        {
            Transform t = transform.Find(path);
            return t != null ? t.gameObject : null;
        }

        T Find<T>(string path) where T : UnityEngine.Component
        {
            Transform t = transform.Find(path);
            return t != null ? t.GetComponent<T>() : null;
        }

        UIParticle[] m_Particles;
        Vector3[] m_ParticleBaseScales;
        float m_AppliedParticleScale;

        // 比分条被布局或分辨率变化重新缩放后，粒子尺寸要跟着重算，否则主流光会变得过大或过小而看不见。
        void ApplyParticleScale()
        {
            float scale = transform.localScale.x;
            if (m_Particles == null || scale < 0.0001f)
                return;
            m_AppliedParticleScale = scale;
            for (int i = 0; i < m_Particles.Length; i++)
                if (m_Particles[i] != null)
                    m_Particles[i].scale3D = m_ParticleBaseScales[i] / scale;
        }

        void LateUpdate()
        {
            if (!Mathf.Approximately(transform.localScale.x, m_AppliedParticleScale))
                ApplyParticleScale();
            ApplyCanvasOrder(force: false);

            m_LogTimer += Time.unscaledDeltaTime;
            if (!m_LogDelayed && m_LogTimer > 3f)
            {
                m_LogDelayed = true;
                LogScaleState("After3s");
            }
            if (Screen.width != m_LogScreen.x || Screen.height != m_LogScreen.y)
            {
                m_LogScreen = new Vector2Int(Screen.width, Screen.height);
                LogScaleState("ScreenChanged");
            }
        }

        // 层级自下而上：TopBarRoot → 红蓝常态/高亮 → 进度条 → 顶部文字 → 分割线/升级。
        // 必须整体高于面板 Frame（同画布下的 TopBand/Bezel）。
        void ApplyCanvasOrder(bool force)
        {
            EnsureRootCanvas();
            ResolveCanvases();
            if (m_PanelCanvas == null)
                return;

            bool buried = m_FillCanvas != null && m_FillCanvas.overrideSorting
                          && m_FillCanvas.sortingOrder <= m_PanelCanvas.sortingOrder;
            if (m_RootCanvas != null && m_RootCanvas.overrideSorting
                && m_RootCanvas.sortingOrder <= m_PanelCanvas.sortingOrder)
                buried = true;

            if (!force && !buried && m_PanelCanvas.sortingOrder == m_AppliedPanelOrder)
                return;

            m_AppliedPanelOrder = m_PanelCanvas.sortingOrder;
            int baseOrder = m_AppliedPanelOrder + 20;

            if (m_RootCanvas != null)
            {
                m_RootCanvas.overrideSorting = true;
                m_RootCanvas.sortingOrder = baseOrder;
            }

            var renderers = new List<Renderer>();
            int o1 = EffectUtility.SetEffectOrder(m_RedNormal, baseOrder, renderers);
            int o2 = EffectUtility.SetEffectOrder(m_RedHigh, baseOrder, renderers);
            int o3 = EffectUtility.SetEffectOrder(m_BlueNormal, baseOrder, renderers);
            int o4 = EffectUtility.SetEffectOrder(m_BlueHigh, baseOrder, renderers);
            baseOrder = Mathf.Max(Mathf.Max(o1, o2), Mathf.Max(o3, o4));
            if (m_FillCanvas != null)
            {
                m_FillCanvas.overrideSorting = true;
                m_FillCanvas.sortingOrder = ++baseOrder;
            }

            if (topCanvas != null)
            {
                topCanvas.overrideSorting = true;
                topCanvas.sortingOrder = ++baseOrder;
            }

            baseOrder = EffectUtility.SetEffectOrder(m_Split, baseOrder, renderers);
            EffectUtility.SetEffectOrder(m_RedLvUp, baseOrder, renderers);
            EffectUtility.SetEffectOrder(m_BlueLvUp, baseOrder, renderers);

            // 保证整棵顶栏在 Frame 之后，避免同层兄弟顺序把特效压住
            Transform topRoot = FindTopBarRoot();
            if (topRoot != null)
                topRoot.SetAsLastSibling();
        }

        Canvas m_RootCanvas;

        void EnsureRootCanvas()
        {
            Transform root = FindTopBarRoot();
            if (root == null)
            {
                m_RootCanvas = null;
                return;
            }

            m_RootCanvas = root.GetComponent<Canvas>();
            if (m_RootCanvas == null)
                m_RootCanvas = root.gameObject.AddComponent<Canvas>();
            if (root.GetComponent<UnityEngine.UI.GraphicRaycaster>() == null)
                root.gameObject.AddComponent<UnityEngine.UI.GraphicRaycaster>();
            m_RootCanvas.overrideSorting = true;
            AlignHudCanvases();
        }

        // Player 走 Offline AB，嵌套 Canvas 的通道和遮罩路径会和 Editor Simulate 不一致。
        // TopBar / TopBarRoot 默认 shader channel 为 0，Panda 流光依赖的 TEXCOORD1 在包里会被丢掉。
        void AlignHudCanvases()
        {
            Canvas root = null;
            Canvas any = GetComponentInParent<Canvas>();
            if (any != null)
                root = any.rootCanvas;

            bool gamma = root == null || root.vertexColorAlwaysGammaSpace;
            AdditionalCanvasShaderChannels channels =
                AdditionalCanvasShaderChannels.TexCoord1
                | AdditionalCanvasShaderChannels.TexCoord2
                | AdditionalCanvasShaderChannels.TexCoord3
                | AdditionalCanvasShaderChannels.Normal
                | AdditionalCanvasShaderChannels.Tangent;

            AlignCanvas(m_RootCanvas, gamma, channels);
            AlignCanvas(m_FillCanvas, gamma, channels);
            AlignCanvas(topCanvas, gamma, channels);
            Canvas self = GetComponent<Canvas>();
            AlignCanvas(self, gamma, channels);
        }

        static void AlignCanvas(Canvas canvas, bool gamma, AdditionalCanvasShaderChannels channels)
        {
            if (canvas == null)
                return;
            canvas.vertexColorAlwaysGammaSpace = gamma;
            canvas.additionalShaderChannels |= channels;
        }

        // SoftMask 在 Metal + Screen Space Camera 的 Player 上会把遮罩内粒子乘成全透明。
        // 进度条 Mask 本身是矩形，改走 RectMask2D，粒子继续用原来的特效 Shader。
        void RepairFillMask()
        {
            Transform mask = transform.Find("FillBg/Mask");
            if (mask == null)
                return;

            Behaviour softMask = mask.GetComponent("SoftMask") as Behaviour;
            if (softMask != null)
                softMask.enabled = false;

            // Mask 节点自带的倒梯形 Image 只是 SoftMask 的遮罩形状（4740x500，比进度条高得多），
            // SoftMask 关掉后它会被当成普通图片画出来，所以一并关掉。
            Graphic maskShape = mask.GetComponent<Graphic>();
            if (maskShape != null)
                maskShape.enabled = false;

            if (mask.GetComponent<RectMask2D>() == null)
                mask.gameObject.AddComponent<RectMask2D>();

            MaskableGraphic[] graphics = mask.GetComponentsInChildren<MaskableGraphic>(true);
            for (int i = 0; i < graphics.Length; i++)
            {
                if (graphics[i] != null)
                    graphics[i].maskable = true;
            }
        }

        static void WarmupHudShaders()
        {
            Shader.Find("Hidden/UI/SoftMask");
            Shader.Find("Hidden/UI/TerminalMaskingShape");
            Shader.Find("Hidden/UI/Default (SoftMaskable)");
            Shader.Find("Effects/NBShader(Legacy)");
            Shader.Find("VFX/PandaShaderSampleURPV1.0");
            Shader.Find("URP/Test/HP");
        }

        static void PlayParticles(GameObject go)
        {
            if (go == null || !go.activeInHierarchy)
                return;
            ParticleSystem[] systems = go.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < systems.Length; i++)
            {
                if (systems[i] != null && !systems[i].isPlaying)
                    systems[i].Play(true);
            }
        }

        static Transform FindTopBarRoot(Transform from)
        {
            Transform t = from;
            while (t != null)
            {
                if (t.name == "UwbHudTopBarRoot")
                    return t;
                t = t.parent;
            }
            return null;
        }

        Transform FindTopBarRoot()
        {
            return FindTopBarRoot(transform);
        }

        void ResolveCanvases()
        {
            if (topCanvas == null && transform.parent != null)
            {
                Transform top = transform.parent.Find("TopBar");
                if (top != null)
                    topCanvas = top.GetComponent<Canvas>();
            }

            // 基准必须是 HUD 面板自己的 Canvas（UIModule 会给它 overrideSorting，例如 ord=100）。
            // 不能跳过 override 去找更外层 root（ord=0），否则顶栏会被抬到 20 反而压在 Frame(100) 下面。
            Canvas panel = null;
            Transform t = transform.parent;
            while (t != null)
            {
                Canvas c = t.GetComponent<Canvas>();
                if (c != null)
                {
                    string n = t.name;
                    bool isLocalOverlay = n == "FillBg" || n == "TopBar" || n == "UwbHudTopBarRoot"
                                          || n == "UwbScoreBar" || n == "ScoreModeTopBar";
                    if (!isLocalOverlay)
                    {
                        panel = c;
                        break;
                    }
                }

                t = t.parent;
            }

            if (panel == null)
            {
                Canvas any = GetComponentInParent<Canvas>();
                if (any != null)
                    panel = any.rootCanvas;
            }

            m_PanelCanvas = panel;
        }

        public void Apply(int redScore, int blueScore)
        {
            if (redScore == m_LastRed && blueScore == m_LastBlue)
                return;

            // 0:0 与平分同样显示：左右各一半，主流光和分割线一开始就在
            SetActive(m_Split, true);
            SetActive(m_FillEffectRoot, true);

            int total = redScore + blueScore;
            float redPercent = total > 0 ? (float)redScore / total : 0.5f;
            float bluePercent = total > 0 ? (float)blueScore / total : 0.5f;
            float totalWidth = m_RedFill != null ? m_RedFill.rectTransform.sizeDelta.x : 0f;
            float splitX = (redPercent - 0.5f) * totalWidth;

            if (redScore == blueScore)
            {
                SetActive(m_RedNormal, true);
                SetActive(m_RedHigh, false);
                SetActive(m_BlueNormal, true);
                SetActive(m_BlueHigh, false);
                SetLocalX(m_Split, 0f);
                SetLocalX(m_FillEffectRoot, 0f);
                SetFlip(false);
                SetFill(m_RedFill, 45f, 0.5f);
                SetFill(m_BlueFill, -45f, 0.5f);
            }
            else if (redScore > blueScore)
            {
                if (m_LastRed <= m_LastBlue)
                    Restart(m_RedLvUp);

                SetActive(m_RedNormal, false);
                SetActive(m_RedHigh, true);
                SetActive(m_BlueNormal, false);
                SetActive(m_BlueHigh, false);
                if (bluePercent < 0.01f)
                    SetActive(m_Split, false);
                SetLocalX(m_Split, splitX);
                SetLocalX(m_FillEffectRoot, bluePercent < 0.01f ? FullWidthHalf : splitX);
                SetFlip(false);
                SetFill(m_RedFill, 45f, redPercent);
                SetFill(m_BlueFill, -45f, bluePercent);
            }
            else
            {
                if (m_LastRed >= m_LastBlue)
                    Restart(m_BlueLvUp);

                SetActive(m_RedNormal, false);
                SetActive(m_RedHigh, false);
                SetActive(m_BlueNormal, false);
                SetActive(m_BlueHigh, true);
                if (redPercent < 0.01f)
                    SetActive(m_Split, false);
                SetLocalX(m_Split, splitX);
                SetLocalX(m_FillEffectRoot, redPercent < 0.01f ? -FullWidthHalf : splitX);
                SetFlip(true);
                SetFill(m_RedFill, -45f, redPercent);
                SetFill(m_BlueFill, 45f, bluePercent);
            }

            m_LastRed = redScore;
            m_LastBlue = blueScore;
        }

        void SetFlip(bool flip)
        {
            Vector3 angle = flip ? new Vector3(180f, 0f, 0f) : Vector3.zero;
            if (m_RedFillEffect != null) m_RedFillEffect.transform.localEulerAngles = angle;
            if (m_BlueFillEffect != null) m_BlueFillEffect.transform.localEulerAngles = angle;
        }

        static void SetActive(GameObject go, bool active)
        {
            if (go != null && go.activeSelf != active)
                go.SetActive(active);
        }

        static void Restart(GameObject go)
        {
            if (go == null)
                return;
            go.SetActive(false);
            go.SetActive(true);
        }

        static void SetLocalX(GameObject go, float x)
        {
            if (go == null)
                return;
            go.transform.localPosition = new Vector3(x, 0f, 0f);
        }

        static void SetFill(Image image, float slantAngle, float fillAmount)
        {
            if (image == null)
                return;
            if (image is ISlantedFillImage slanted)
                slanted.SlantAngle = slantAngle;
            image.fillAmount = fillAmount;
        }
    }
}
