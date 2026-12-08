using System.Collections.Generic;
using LetsPiu;
using LetsPiu.Base;
using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.U2D;

namespace LetsPiu.UI.ScoreCardCommon
{
    /// <summary>
    /// 生化模式 S4 中央战斗页顶部对比条：人类/丧尸存活数 + 拔河进度条 + 双份倒计时。
    /// 人类 teamType=0，丧尸 teamType=1；人类存活 ≤2 时切换为救世者阶段（Logo + 血条样式 + 文案）。
    /// 进度条填充逻辑与 <see cref="ScoreModeNvNFightTopbar"/> 一致，按双方存活数对比驱动。
    /// </summary>
    public class ZombieModeFightTopbar : ScoreCardTopBarBase
    {
        const string HumanTeamType = "0";
        const string ZombieTeamType = "1";
        const int SaviorThreshold = 2;
        const string HumanBarSprite = "scorebar-progress bar-human";
        const string SaviorBarSprite = "scorebar-progress bar-savior";
        const string ZombieBarSprite = "scorebar-progress bar-zombie";

        [Header("Canvas 层级")]
        [SerializeField] Canvas fillCanvas;
        [SerializeField] Canvas topCanvas;

        [Header("进度条与存活文本")]
        [SerializeField] Image redFillImage;
        [SerializeField] Image blueFillImage;
        [SerializeField] TMP_Text redRemainText;
        [SerializeField] TMP_Text blueRemainText;

        [Header("Fill Effect")]
        [SerializeField] GameObject humanFillEffect;
        [SerializeField] GameObject saviorFillEffect;
        [SerializeField] GameObject zombieFillEffect;

        [Header("Fill Renderer")]
        [SerializeField] Renderer humanFillRenderer;
        [SerializeField] Renderer saviorFillRenderer;
        [SerializeField] Renderer zombieFillRenderer;

        [Header("人类/救世者 Logo")]
        [SerializeField] GameObject humanLogo;
        [SerializeField] GameObject saviorLogo;

        [Header("倒计时（左右对称两份）")]
        [SerializeField] TMP_Text timeTextLeft;
        [SerializeField] TMP_Text timeTextRight;

        [Header("图集（可留空，运行时从父页面继承）")]
        [SerializeField] SpriteAtlas[] spritesAtlas;

        [Header("进度条图（UWB 直接引用，不走图集）")]
        [SerializeField] Sprite humanBarSprite;
        [SerializeField] Sprite saviorBarSprite;
        [SerializeField] Sprite zombieBarSprite;

        Camera m_FillCamera;
        bool m_OrderApplied;
        int m_LastHumanAlive = -1;
        int m_LastZombieAlive = -1;
        bool? m_LastSaviorPhase = null;

        MaterialPropertyBlock m_MaterialPropertyBlock;
        int m_FillPropertyID, m_RotationPropertyID;

        protected virtual void Awake()
        {
            ResolveRefs();
            LiftRemainTextsAboveFill();
            TrySetBarSprite(blueFillImage, ZombieBarSprite);

            m_MaterialPropertyBlock = new MaterialPropertyBlock();
            m_FillPropertyID = Shader.PropertyToID("_BoundClipValue");
            m_RotationPropertyID = Shader.PropertyToID("_BoundRotation");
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

        protected virtual System.Collections.IEnumerator Start()
        {
            ApplyCanvasOrder();
            yield return null;
            while (m_FillCamera == null)
            {
                m_FillCamera = fillCanvas != null && fillCanvas.worldCamera != null ? fillCanvas.worldCamera : Camera.main;
                if (m_FillCamera == null) yield return null;
            }
            PushFillMeshBehindCanvas(humanFillEffect);
            PushFillMeshBehindCanvas(saviorFillEffect);
            PushFillMeshBehindCanvas(zombieFillEffect);

            //SetFillEffectPosition(humanFillEffect, redFillImage);
            //SetFillEffectPosition(saviorFillEffect, redFillImage);
            //SetFillEffectPosition(zombieFillEffect, blueFillImage);
        }

        void OnCanvasOrderChanged()
        {
            m_OrderApplied = false;
            ApplyCanvasOrder();
        }

        // 存活文字放到 TopCanvas，网格光效排在 UI 之前，避免光效盖住文字。
        void LiftRemainTextsAboveFill()
        {
            if (topCanvas != null)
            {
                if (redRemainText != null) redRemainText.transform.SetParent(topCanvas.transform, true);
                if (blueRemainText != null) blueRemainText.transform.SetParent(topCanvas.transform, true);
            }

            if (redFillImage != null) redFillImage.enabled = false;
            if (blueFillImage != null) blueFillImage.enabled = false;
        }

        const float FillMeshPushScale = 1.3f;

        // 进度条是带厚度的 3D 网格：保持原始厚度（还原圆角/边缘渐变），
        // 沿相机视线整体放大并推到 UI 平面之后，屏幕大小不变且不遮挡文字与图标。
        void PushFillMeshBehindCanvas(GameObject effect)
        {
            if (effect == null || m_FillCamera == null) return;
            Transform root = effect.transform;
            Vector3 camPos = m_FillCamera.transform.position;
            Vector3 s = root.localScale;
            root.localScale = new Vector3(s.x * FillMeshPushScale, s.y * FillMeshPushScale, s.x * FillMeshPushScale);
            root.position = camPos + (root.position - camPos) * FillMeshPushScale;
        }

        void SetFillEffectPosition(GameObject target, Image referenceImage)
        {
            if (target == null || referenceImage == null) return;
            Transform camTransform = Camera.main.transform;
            Vector3 distance = target.transform.position - camTransform.position;
            Vector3 direction = (referenceImage.transform.position - camTransform.position).normalized;
            Plane plane = new Plane(camTransform.forward, camTransform.position + new Vector3(0, 0, distance.z));
            Ray ray = new Ray(camTransform.position, direction);
            if (plane.Raycast(ray, out float enter))
            {
                target.transform.position = ray.GetPoint(enter);
                target.transform.forward = direction;
            }
        }

        void ResolveRefs()
        {
            fillCanvas ??= transform.Find("FillBg")?.GetComponent<Canvas>();
            topCanvas ??= transform.Find("TopCanvas")?.GetComponent<Canvas>();
            redFillImage ??= transform.Find("FillBg/RedFill")?.GetComponent<Image>();
            blueFillImage ??= transform.Find("FillBg/BlueFill")?.GetComponent<Image>();
            redRemainText ??= transform.Find("FillBg/RedFill/RedRemainText")?.GetComponent<TMP_Text>();
            blueRemainText ??= transform.Find("FillBg/BlueFill/BlueRemainText")?.GetComponent<TMP_Text>();
            humanLogo ??= transform.Find("TopCanvas/HumanLogo")?.gameObject;
            saviorLogo ??= transform.Find("TopCanvas/SaviorLogo")?.gameObject;
            timeTextLeft ??= transform.Find("TopCanvas/TimeBarLeft/TimeBg/TimeText")?.GetComponent<TMP_Text>();
            timeTextRight ??= transform.Find("TopCanvas/TimeBarRight/TimeBg/TimeText")?.GetComponent<TMP_Text>();

            if (spritesAtlas == null || spritesAtlas.Length == 0)
            {
                var page = GetComponentInParent<AbstractPage>();
                if (page != null)
                {
                    spritesAtlas = page.spritesAtlas;
                }
            }
        }

        void ApplyCanvasOrder()
        {
            if (m_OrderApplied) return;

            int baseOrder = ResolveOverlaySortingOrder();
            if (baseOrder <= 0)
                return;

            m_OrderApplied = true;
            List<Renderer> renderers = new List<Renderer>();
            int order1 = EffectUtility.SetEffectOrder(humanFillEffect, baseOrder, renderers);
            int order2 = EffectUtility.SetEffectOrder(saviorFillEffect, baseOrder, renderers);
            int order3 = EffectUtility.SetEffectOrder(zombieFillEffect, baseOrder, renderers);
            baseOrder = Mathf.Max(order1, order2, order3);
            if (fillCanvas != null) fillCanvas.sortingOrder = ++baseOrder;
            if (topCanvas != null) topCanvas.sortingOrder = ++baseOrder;
            MaxEffectOrder = baseOrder;
        }

        public override void ApplyMatchData(ScoreCardMatchData matchData)
        {
            if (matchData == null) return;

            // S6 回顾：勿用 baseData 终局存活数盖 UI，由 ApplyTopScore / 采样帧从开场值推进。
            if (IsReviewPlayback) return;

            matchData.SyncTeamListAliases();
            var humans = ResolveTeamPlayers(matchData, HumanTeamType, matchData.redTeamList);
            var zombies = ResolveTeamPlayers(matchData, ZombieTeamType, matchData.blueTeamList);

            Refresh(
                ScoreCardSurvivalUtil.CountSurvivors(humans),
                ScoreCardSurvivalUtil.CountSurvivors(zombies));

            AttachCountdown(matchData);
        }

        public override void ApplyTopScore(ScoreCardTopScore data)
        {
            Refresh(data.redTop, data.blueTop);
        }

        public override void ApplyReviewTimelineTime(int displaySeconds)
        {
            ScoreCardMatchCountdown.Detach(gameObject);

            int min = displaySeconds / 60;
            int sec = displaySeconds % 60;
            string formatted = $"{min:D2}:{sec:D2}";
            if (timeTextLeft) timeTextLeft.text = formatted;
            if (timeTextRight) timeTextRight.text = formatted;
        }

        void AttachCountdown(ScoreCardMatchData matchData)
        {
            if (timeTextLeft == null) return;

            TMP_Text[] mirrors = timeTextRight != null ? new[] { timeTextRight } : null;
            ScoreCardMatchCountdown.Attach(gameObject, timeTextLeft, matchData, ":", mirrors);
        }

        void Refresh(int humanAlive, int zombieAlive)
        {
            bool saviorPhase = humanAlive <= SaviorThreshold;
            ApplySaviorPhaseVisuals(saviorPhase);

            if (redRemainText)
            {
                string redLabel = saviorPhase ? "救世者存活" : "人类存活";
                redRemainText.text = $"{redLabel}：{humanAlive}";
            }

            if (blueRemainText)
            {
                blueRemainText.text = $"丧尸存活：{zombieAlive}";
            }

            UpdateFills(humanAlive, zombieAlive, saviorPhase);

            m_LastHumanAlive = humanAlive;
            m_LastZombieAlive = zombieAlive;
            m_LastSaviorPhase = saviorPhase;
        }

        void ApplySaviorPhaseVisuals(bool saviorPhase)
        {
            humanLogo.SafeSetActive(!saviorPhase);
            saviorLogo.SafeSetActive(saviorPhase);
            TrySetBarSprite(redFillImage, saviorPhase ? SaviorBarSprite : HumanBarSprite);
            humanFillEffect.SafeSetActive(!saviorPhase);
            saviorFillEffect.SafeSetActive(saviorPhase);
        }

        void UpdateFills(int humanAlive, int zombieAlive, bool saviorPhase)
        {
            if (humanAlive == m_LastHumanAlive && zombieAlive == m_LastZombieAlive && saviorPhase == m_LastSaviorPhase) return;

            Renderer _humanFillRenderer = saviorPhase ? saviorFillRenderer : humanFillRenderer;

            // 两侧都是 0（含服务端负值被收成 0）时也各占一半，避免血条缩没露出底图
            if (humanAlive + zombieAlive <= 0 || humanAlive == zombieAlive)
            {
                SetSlantedFill(redFillImage, 0, 0.5f);
                SetSlantedFill(blueFillImage, 0, 0.5f);

                SetRendererFill(_humanFillRenderer, 90, 0.5f);
                SetRendererFill(zombieFillRenderer, 90, 0.5f);
                return;
            }

            float humanPercent = (float)humanAlive / (humanAlive + zombieAlive);
            float zombiePercent = 1f - humanPercent;
            if (humanAlive > zombieAlive)
            {
                SetSlantedFill(redFillImage, 45, humanPercent);
                SetSlantedFill(blueFillImage, -45, zombiePercent);

                SetRendererFill(_humanFillRenderer, 150, humanPercent);
                SetRendererFill(zombieFillRenderer, 30, zombiePercent);
            }
            else
            {
                SetSlantedFill(redFillImage, -45, humanPercent);
                SetSlantedFill(blueFillImage, 45, zombiePercent);

                SetRendererFill(_humanFillRenderer, 30, humanPercent);
                SetRendererFill(zombieFillRenderer, 150, zombiePercent);
            }
        }

        void TrySetBarSprite(Image image, string spriteName)
        {
            if (image == null || string.IsNullOrEmpty(spriteName)) return;

            // UWB 无 AbstractPage 图集，直接用预制体上序列化的三张进度条图
            Sprite direct = spriteName == HumanBarSprite ? humanBarSprite
                : spriteName == SaviorBarSprite ? saviorBarSprite
                : spriteName == ZombieBarSprite ? zombieBarSprite
                : null;
            if (direct != null)
            {
                image.sprite = direct;
                return;
            }

            SpritesHandler.SetSprite(spritesAtlas, image, spriteName);
        }

        void SetSlantedFill(Image image, float slantAngle, float fillAmount)
        {
            if (image == null) return;
            if (image is ISlantedFillImage slanted) slanted.SlantAngle = slantAngle;
            image.fillAmount = fillAmount;
        }

        void SetRendererFill(Renderer renderer, float rotation, float fillAmount)
        {
            if (renderer == null) return;
            renderer.GetPropertyBlock(m_MaterialPropertyBlock);
            m_MaterialPropertyBlock.SetFloat(m_FillPropertyID, fillAmount);
            m_MaterialPropertyBlock.SetFloat(m_RotationPropertyID, rotation);
            renderer.SetPropertyBlock(m_MaterialPropertyBlock);
        }

        List<ScoreCardPlayer> ResolveTeamPlayers(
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
