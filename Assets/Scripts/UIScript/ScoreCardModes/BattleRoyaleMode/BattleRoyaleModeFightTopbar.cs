using System;
using System.Collections;
using System.Collections.Generic;
using DG.Tweening;
using LetsPiu.Base;
using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.Main.Common.Scripts;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LetsPiu.UI.ScoreCardCommon
{
    /// <summary>
    /// 大逃杀 S4 中央页顶栏：第一行 存活 X/N · 剩余时间 · 最高击杀；第二行时间条，黄色剩余部分从右向左缩短，游标右侧深色部分为已过时长。
    /// 玩家阵亡时，卡片先播死亡特效，随后彩色头像沿弧线飞到时间条上该玩家的阵亡时刻并缩小钉住，下方标玩家名。
    /// 页面重开或断线重连时，已阵亡玩家按 finishDeathsTime 直接钉好，不再播飞行动画。
    /// </summary>
    public class BattleRoyaleModeFightTopbar : BattleRoyaleModeWebCamPageTopbar, IUwbParticleFitExempt
    {
        const int MatchInProgress = 1;
        const int HeadVfxOrderOffset = 11;
        const int FillCanvasOrderOffset = 12;
        const int StarFlowOrderOffset = 13;
        const int LabelCanvasOrderOffset = 14;
        const int TopCanvasOrderOffset = 15;
        const int RemainTextOrderOffset = 16;
        // 飞行中的头像要压过卡片死亡特效（卡片层级 +100）与连杀加分特效（+200）
        const int PinCanvasOrderOffset = 210;

        [SerializeField] TMP_Text topKillText;
        [Tooltip("第一行底图与文字所在子 Canvas，需排在面板 Canvas 之上")]
        [SerializeField] Canvas fillCanvas;
        [Tooltip("第一行文字单独一层，压在背景星点之上")]
        [SerializeField] Canvas labelCanvas;
        [SerializeField] Canvas topCanvas;

        [Header("时间条")]
        [SerializeField] RectTransform timelineTrack;
        [Tooltip("左端锚定，表示剩余时长，从满格向左缩短")]
        [SerializeField] RectTransform timelineFill;
        [Tooltip("当前时刻游标，带常驻流光特效")]
        [SerializeField] RectTransform timelineHead;
        [SerializeField] GameObject headVfx;
        [Tooltip("第一行背景上的流光特效根节点，挂在 FillBg 下且与其原点重合；只覆盖背景左端到游标正上方的剩余段")]
        [SerializeField] Transform starFlowRoot;
        [Tooltip("向左飘的彗尾与光点，越出剩余段的粒子即时移除")]
        [SerializeField] ParticleSystem[] starFlows;
        [Tooltip("火流面片，网格轴心在左边缘：x 定在剩余段左端，x 缩放等于剩余段宽度")]
        [SerializeField] ParticleSystemRenderer flowQuad;
        [Tooltip("材质主贴图平铺值对应的面片宽度，面片变宽时按比例加大平铺，纹理不被拉伸")]
        [SerializeField] float flowTileWidth = 777f;
        [Tooltip("流光剩余段左端相对 FillBg 左边缘的内缩，避开斜边")]
        [SerializeField] float starFlowLeftInset = 110f;
        [Tooltip("剩余分秒，右对齐贴在游标左侧")]
        [SerializeField] TMP_Text remainText;
        [SerializeField] Canvas remainCanvas;
        [SerializeField] float remainTextGap = 12f;

        [Header("阵亡头像钉")]
        [Tooltip("与时间条同宽同中心，坐标按时间条换算")]
        [SerializeField] RectTransform pinRoot;
        [SerializeField] Canvas pinCanvas;
        [Tooltip("停用的模板：Avatar 下 HalfA/HalfB 为沿切口两半的遮罩，各含 Content/Mask/Head 与 Content/Ring；Avatar/Slash 为切口亮线，NameBg/NameText 为玩家名")]
        [SerializeField] RectTransform pinTemplate;
        [Tooltip("钉住后头像整体透明度")]
        [SerializeField] float pinAlpha = 0.8f;
        [Tooltip("每一半在切口处裁掉的宽度，头像内容不动，外轮廓仍是正圆")]
        [SerializeField] float splitTrim = 2.5f;
        [Tooltip("两半沿切割线方向反向错开的距离")]
        [SerializeField] float splitSlide = 2.5f;
        [Tooltip("切口方向角，与 Slash 节点旋转一致")]
        [SerializeField] float splitAngle = 147f;
        [SerializeField] float slashRestAlpha = 0.5f;
        [SerializeField] float splitDuration = 0.25f;
        [SerializeField] float pinOffsetY = -62f;
        [Tooltip("相邻阵亡标记的最小间距，不足时共用落点，显示最新头像及折叠人数")]
        [SerializeField] float pinMinGap = 104f;
        [Tooltip("卡片死亡特效先播这么久，头像再起飞")]
        [SerializeField] float flyDelay = 1.2f;
        [SerializeField] float flyDuration = 0.9f;
        [SerializeField] float flyArcHeight = 260f;

        long m_CombatStartMs;
        int m_DurationSec;
        bool m_Running;
        float m_FrozenElapsed;
        bool m_OrderApplied;
        int m_AppliedBaseOrder;
        float m_NextOrderCheck;

        sealed class DeathPin
        {
            public RectTransform view;
            public long timeMs;
            public int order;
            public Vector2 target;
            public bool flying;
        }

        readonly HashSet<int> m_SeenAlive = new HashSet<int>();
        readonly Dictionary<int, DeathPin> m_Pins = new Dictionary<int, DeathPin>();
        readonly List<DeathPin> m_PinOrder = new List<DeathPin>();
        ParticleSystem.Particle[] m_StarBuffer;
        MaterialPropertyBlock m_FlowBlock;
        Vector4 m_FlowBaseST;
        float m_HeadX;
        float m_StarMinX = float.MinValue;
        float m_StarHeadX = float.MaxValue;
        int m_ShownRemain = -1;
        // 时间条流光（彗尾、光点、火流面片）由本脚本按局部坐标换算宽度和位置，不参与顶栏粒子整体缩放
        public bool IsExempt(ParticleSystem system)
        {
            if (system == null) return false;
            if (flowQuad != null && system.GetComponent<ParticleSystemRenderer>() == flowQuad) return true;
            if (starFlows == null) return false;
            for (int i = 0; i < starFlows.Length; i++)
                if (starFlows[i] == system) return true;
            return false;
        }

        // 比赛提前结束（只剩一人等）：时间条停在结束那一刻
        public override void OnMatchEnded()
        {
            base.OnMatchEnded();
            if (!m_Running) return;
            m_FrozenElapsed = ElapsedSeconds();
            m_Running = false;
        }

        // 默认时长：赛前还没有场次数据时，时间条按 8 分钟的整条显示
        const int DefaultDurationSec = 8 * 60;

        // 回赛前等待：时间条恢复 100%，阵亡头像钉清空
        public override void OnReturnToPreMatch()
        {
            base.OnReturnToPreMatch();
            ShowPreMatchDefault();
        }

        // 赛前等待期间不让场次数据驱动时间条：重投已结束的比赛也只显示默认状态（时间条 100%、存活数全员存活、
        // 时间显示总时长），不显示阵亡头像钉和最高击杀。
        public override void ApplyMatchData(ScoreCardMatchData matchData)
        {
            if (matchData == null) return;
            if (!UwbHudData.IsPreMatchWait)
            {
                base.ApplyMatchData(matchData);
                return;
            }

            int duration = ScoreCardSurvivalUtil.ResolveMatchDurationSec(matchData);
            var players = BattleRoyaleModeUtil.ResolvePlayers(matchData);
            ResetToPreMatchDefault(duration, players.Count);
        }

        void ResetToPreMatchDefault(int durationSec, int playerCount)
        {
            ClearPins();
            m_Running = false;
            m_FrozenElapsed = 0f;
            m_CombatStartMs = 0;
            m_DurationSec = durationSec > 0 ? durationSec : DefaultDurationSec;
            m_ShownRemain = -1;
            if (timeText != null)
                timeText.text = BattleRoyaleModeUtil.FormatSeconds(m_DurationSec);
            if (aliveText != null)
                aliveText.text = string.Format(aliveFormat, playerCount, playerCount);
            if (topKillText != null)
                topKillText.text = "—";
            // 没有在走的比赛，进度 0：黄色剩余段铺满整条，游标在最右端
            UpdateTimeline();
        }

        // 冷启动后 S6-2 只切模式，不往 Hub 写场次。顶栏启用时如果还在等待页，直接铺默认满格，
        // 避免预制体预览值（1600/4000、00:00、05:23）留在画面上。
        void ShowPreMatchDefault()
        {
            int duration = 0;
            int playerCount = 0;
            var hub = LetsPiu.UI.ScoreCardRuntime.ScoreCardMatchDataHub.Current;
            if (hub != null && hub.modeType == ModeType)
            {
                duration = ScoreCardSurvivalUtil.ResolveMatchDurationSec(hub);
                playerCount = BattleRoyaleModeUtil.ResolvePlayers(hub).Count;
            }
            else if (UwbHudData.MatchDurationSeconds > 0f)
            {
                duration = Mathf.RoundToInt(UwbHudData.MatchDurationSeconds);
            }
            ResetToPreMatchDefault(duration, playerCount);
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            EventManager.Instance.AddEvent(EventMsg.OnPageCanvasOrderChanged, OnCanvasOrderChanged);
            ApplyCanvasOrder();
            if (UwbHudData.IsPreMatchWait)
                ShowPreMatchDefault();
        }

        protected override void OnDisable()
        {
            EventManager.Instance.RemoveEvent(EventMsg.OnPageCanvasOrderChanged, OnCanvasOrderChanged);
            StopAllCoroutines();
            foreach (var entry in m_PinOrder)
            {
                var pin = entry.view;
                if (pin == null) continue;
                pin.DOKill();
                entry.flying = false;
                pin.localScale = Vector3.one;
                SetPinNameAlpha(pin, 1f);
                SetSplit(pin, 1f);
            }
            LayoutPins();
            base.OnDisable();
        }

        protected override void ApplyPlayers(ScoreCardMatchData matchData, List<ScoreCardPlayer> players)
        {
            if (topKillText != null)
            {
                var top = BattleRoyaleModeUtil.ResolveTopKiller(players);
                topKillText.text = top != null ? $"{BattleRoyaleModeUtil.DisplayName(top)} ×{top.killNum}" : "—";
            }

            long startMs = ScoreCardSurvivalUtil.ResolveCombatStartTimeMs(matchData);
            if (startMs != m_CombatStartMs) ClearPins();
            m_CombatStartMs = startMs;
            int duration = ScoreCardSurvivalUtil.ResolveMatchDurationSec(matchData);
            bool pinsChanged = duration != m_DurationSec;
            m_DurationSec = duration;
            bool running = matchData.playStatus == MatchInProgress;
            if (m_Running && !running) m_FrozenElapsed = ElapsedSeconds();
            m_Running = running;

            foreach (var player in players)
            {
                if (player.IsAlive())
                {
                    m_SeenAlive.Add(player.id);
                    continue;
                }
                if (m_Pins.TryGetValue(player.id, out var entry))
                {
                    // 血量先归零、服务端阵亡时刻后到时，修正落点但不重播。
                    if (player.finishDeathsTime.HasValue && player.finishDeathsTime.Value != entry.timeMs)
                    {
                        entry.timeMs = player.finishDeathsTime.Value;
                        pinsChanged = true;
                    }
                    continue;
                }
                CreatePin(player, m_SeenAlive.Contains(player.id) && isActiveAndEnabled);
                pinsChanged = true;
            }

            if (pinsChanged)
            {
                m_PinOrder.Sort((a, b) => a.timeMs != b.timeMs ? a.timeMs.CompareTo(b.timeMs) : a.order.CompareTo(b.order));
                LayoutPins();
            }
            UpdateTimeline();
        }

        void Update()
        {
            if (m_Running) UpdateTimeline();
        }

        void LateUpdate()
        {
            ClipStarFlow();
            RecheckCanvasOrder();
        }

        // HUD 根画布（UwbHudTopBarRoot）的层级由积分条在启动后才抬高；顶栏如果更早算出了较低的基准，
        // 嵌套画布会被压在顶栏背景条之下。这里定时重算基准，变了就重排。
        void RecheckCanvasOrder()
        {
            if (Time.unscaledTime < m_NextOrderCheck) return;
            m_NextOrderCheck = Time.unscaledTime + 0.25f;
            if (m_OrderApplied && ResolveOverlaySortingOrder() == m_AppliedBaseOrder) return;
            m_OrderApplied = false;
            ApplyCanvasOrder();
        }

        void ClipStarFlow()
        {
            if (starFlows == null) return;

            foreach (var ps in starFlows)
            {
                if (ps == null || ps.particleCount == 0) continue;
                if (m_StarBuffer == null || m_StarBuffer.Length < ps.main.maxParticles)
                {
                    m_StarBuffer = new ParticleSystem.Particle[ps.main.maxParticles];
                }

                int count = ps.GetParticles(m_StarBuffer);
                bool changed = false;
                for (int i = 0; i < count; i++)
                {
                    float x = m_StarBuffer[i].position.x;
                    if (x >= m_StarMinX && x <= m_StarHeadX) continue;
                    m_StarBuffer[i].remainingLifetime = 0f;
                    changed = true;
                }
                if (changed) ps.SetParticles(m_StarBuffer, count);
            }
        }

        float ElapsedSeconds()
        {
            if (!m_Running) return m_FrozenElapsed;
            if (m_CombatStartMs <= 0) return 0f;
            return Mathf.Max(0f, (DateTimeOffset.Now.ToUnixTimeMilliseconds() - m_CombatStartMs) / 1000f);
        }

        void UpdateTimeline()
        {
            if (timelineTrack == null || m_DurationSec <= 0) return;

            float progress = Mathf.Clamp01(ElapsedSeconds() / m_DurationSec);
            var rect = timelineTrack.rect;
            if (timelineFill != null)
            {
                timelineFill.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, rect.width * (1f - progress));
            }
            m_HeadX = rect.xMax - rect.width * progress;
            if (timelineHead != null)
            {
                var pos = timelineHead.localPosition;
                pos.x = m_HeadX;
                timelineHead.localPosition = pos;
            }

            UpdateStarFlowArea(progress);

            if (remainText != null)
            {
                int remain = Mathf.Max(0, Mathf.CeilToInt(m_DurationSec - ElapsedSeconds()));
                if (remain != m_ShownRemain)
                {
                    m_ShownRemain = remain;
                    remainText.text = BattleRoyaleModeUtil.FormatSeconds(remain);
                }
                var textRt = remainText.rectTransform;
                float minX = rect.xMin + textRt.rect.width * textRt.pivot.x + remainTextGap;
                var pos = textRt.localPosition;
                pos.x = Mathf.Max(minX, m_HeadX - remainTextGap);
                pos.y = rect.center.y;
                textRt.localPosition = pos;
            }
        }

        // 剩余段：FillBg 左端（内缩）到游标正上方，坐标取流光根节点局部空间，各子特效与根节点原点重合
        void UpdateStarFlowArea(float progress)
        {
            if (starFlowRoot == null) return;

            var area = starFlowRoot.parent as RectTransform;
            if (area == null) return;
            m_StarMinX = starFlowRoot.InverseTransformPoint(area.TransformPoint(new Vector3(area.rect.xMin + starFlowLeftInset, 0f, 0f))).x;
            m_StarHeadX = starFlowRoot.InverseTransformPoint(timelineTrack.TransformPoint(new Vector3(m_HeadX, 0f, 0f))).x;

            float width = m_StarHeadX - m_StarMinX;
            bool visible = width > 1f && progress < 1f;

            if (starFlows != null)
            {
                foreach (var ps in starFlows)
                {
                    if (ps == null) continue;
                    var shape = ps.shape;
                    var pos = shape.position;
                    pos.x = (m_StarMinX + m_StarHeadX) * 0.5f;
                    shape.position = pos;
                    var scale = shape.scale;
                    scale.x = Mathf.Max(1f, width);
                    shape.scale = scale;
                    var emission = ps.emission;
                    emission.enabled = visible;
                }
            }

            if (flowQuad != null)
            {
                flowQuad.enabled = visible;
                var t = flowQuad.transform;
                var lp = t.localPosition;
                lp.x = m_StarMinX;
                t.localPosition = lp;
                var ls = t.localScale;
                ls.x = Mathf.Max(1f, width);
                t.localScale = ls;
                SetFlowTiling(width);
            }
        }

        void SetFlowTiling(float width)
        {
            if (m_FlowBlock == null)
            {
                var mat = flowQuad.sharedMaterial;
                if (mat == null) return;
                var s = mat.GetTextureScale("_MainTex");
                var o = mat.GetTextureOffset("_MainTex");
                m_FlowBaseST = new Vector4(s.x, s.y, o.x, o.y);
                m_FlowBlock = new MaterialPropertyBlock();
            }
            var st = m_FlowBaseST;
            st.x *= width / flowTileWidth;
            flowQuad.GetPropertyBlock(m_FlowBlock);
            m_FlowBlock.SetVector("_MainTex_ST", st);
            flowQuad.SetPropertyBlock(m_FlowBlock);
        }

        void CreatePin(ScoreCardPlayer player, bool animate)
        {
            if (pinRoot == null || pinTemplate == null || m_DurationSec <= 0) return;

            var pin = Instantiate(pinTemplate, pinRoot);
            pin.name = "Pin_" + player.id;
            var entry = new DeathPin
            {
                view = pin,
                timeMs = player.finishDeathsTime ?? (m_CombatStartMs + (long)(ElapsedSeconds() * 1000)),
                order = m_PinOrder.Count,
                flying = animate
            };
            m_Pins.Add(player.id, entry);
            m_PinOrder.Add(entry);

            var nameText = pin.Find("NameBg/NameText")?.GetComponent<TMP_Text>();
            if (nameText != null) nameText.text = BattleRoyaleModeUtil.DisplayName(player);
            ApplyPinHead(pin.Find("Avatar/HalfA/Content/Mask/Head")?.GetComponent<Image>(), player);
            ApplyPinHead(pin.Find("Avatar/HalfB/Content/Mask/Head")?.GetComponent<Image>(), player);

            if (animate) StartCoroutine(FlyPin(entry, player.id));
            else SetSplit(pin, 1f);
        }

        // 每组锚定最早阵亡者的时刻。只和锚点比较，连续阵亡不会一路挤向左端。
        void LayoutPins()
        {
            if (m_PinOrder.Count == 0 || pinRoot == null || m_DurationSec <= 0) return;
            var rect = pinRoot.rect;
            float inset = pinMinGap * 0.5f;
            float anchor = float.PositiveInfinity;
            DeathPin latest = null;
            int landed = 0;
            foreach (var entry in m_PinOrder)
            {
                float progress = (entry.timeMs - m_CombatStartMs) / (m_DurationSec * 1000f);
                float x = Mathf.Clamp(rect.xMax - rect.width * progress, rect.xMin + inset, rect.xMax - inset);
                if (anchor - x >= pinMinGap)
                {
                    if (latest != null) ShowCluster(latest, landed);
                    anchor = x;
                    latest = null;
                    landed = 0;
                }
                entry.target = new Vector2(anchor, pinOffsetY);
                // 飞行中只预定落点，不提前收起上一位或增加角标。
                if (entry.flying || entry.view == null) continue;
                if (latest != null) latest.view.gameObject.SetActive(false);
                latest = entry;
                landed++;
            }
            if (latest != null) ShowCluster(latest, landed);
        }

        void ShowCluster(DeathPin latest, int count)
        {
            var pin = latest.view;
            pin.localPosition = latest.target;
            pin.gameObject.SetActive(true);
            var badge = pin.Find("FoldCount") as RectTransform;
            if (count == 1)
            {
                if (badge != null) badge.gameObject.SetActive(false);
                return;
            }
            if (badge == null)
            {
                badge = Instantiate((RectTransform)pinTemplate.Find("NameBg"), pin);
                badge.name = "FoldCount";
                badge.anchoredPosition = new Vector2(27f, 23f);
                badge.sizeDelta = new Vector2(48f, 28f);
            }
            badge.gameObject.SetActive(true);
            badge.GetComponentInChildren<TMP_Text>(true).text = "+" + (count - 1);
        }

        IEnumerator FlyPin(DeathPin entry, int playerId)
        {
            yield return new WaitForSeconds(flyDelay);

            var pin = entry.view;
            var target = entry.target;
            Vector2 start = target;
            float startScale = 1f;
            var head = FindCardHead(playerId);
            var mask = pin.Find("Avatar/HalfA/Content/Mask") as RectTransform;
            if (head != null && mask != null)
            {
                var headRt = head.rectTransform;
                start = pinRoot.InverseTransformPoint(headRt.TransformPoint(headRt.rect.center));
                float headWorld = headRt.rect.width * headRt.lossyScale.x;
                float pinWorld = mask.rect.width * pinRoot.lossyScale.x;
                if (pinWorld > 0f) startScale = headWorld / pinWorld;
            }

            var control = new Vector2(Mathf.Lerp(start.x, target.x, 0.25f), target.y + flyArcHeight);
            pin.localPosition = start;
            pin.localScale = Vector3.one * startScale;
            SetPinNameAlpha(pin, 0f);
            pin.gameObject.SetActive(true);

            DOTween.To(() => 0f, t =>
                {
                    float u = 1f - t;
                    pin.localPosition = u * u * start + 2f * u * t * control + t * t * entry.target;
                    pin.localScale = Vector3.one * Mathf.Lerp(startScale, 1f, t);
                }, 1f, flyDuration)
                .SetEase(Ease.InOutCubic)
                .SetTarget(pin)
                .OnComplete(() =>
                {
                    entry.flying = false;
                    LayoutPins();
                    if (!pin.gameObject.activeSelf)
                    {
                        SetPinNameAlpha(pin, 1f);
                        SetSplit(pin, 1f);
                        return;
                    }
                    pin.DOPunchScale(Vector3.one * 0.25f, 0.3f, 6, 0.6f).SetTarget(pin);
                    var group = pin.Find("NameBg")?.GetComponent<CanvasGroup>();
                    if (group != null) group.DOFade(1f, 0.25f).SetTarget(pin);
                    DOTween.To(() => 0f, t => SetSplit(pin, t), 1f, splitDuration)
                        .SetEase(Ease.OutCubic)
                        .SetTarget(pin);
                });
        }

        // t=0 完整不透明；t=1 两半在切口各裁掉一窄条并沿切割线反向错开、整体半透明。亮线在前段闪亮，随后回落到常驻亮度。
        void SetSplit(RectTransform pin, float t)
        {
            var avatar = pin.Find("Avatar");
            if (avatar == null) return;

            float rad = splitAngle * Mathf.Deg2Rad;
            var along = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad)) * (splitSlide * t);
            var trim = new Vector2(Mathf.Sin(rad), -Mathf.Cos(rad)) * (splitTrim * t);
            SetHalf(avatar.Find("HalfA") as RectTransform, trim, along);
            SetHalf(avatar.Find("HalfB") as RectTransform, -trim, -along);

            var group = avatar.GetComponent<CanvasGroup>();
            if (group != null) group.alpha = Mathf.Lerp(1f, pinAlpha, t);

            var slash = avatar.Find("Slash")?.GetComponent<Image>();
            if (slash != null)
            {
                var color = slash.color;
                color.a = t < 0.4f ? t / 0.4f : Mathf.Lerp(1f, slashRestAlpha, (t - 0.4f) / 0.6f);
                slash.color = color;
            }
        }

        // 遮罩向远离切口方向挪 trim、内容反向挪回，等于只裁掉切口一条；整体再沿切割线错开。
        static void SetHalf(RectTransform half, Vector2 trim, Vector2 along)
        {
            if (half == null) return;
            half.anchoredPosition = trim + along;
            if (half.Find("Content") is RectTransform content) content.anchoredPosition = -trim;
        }

        // UWB 没有中央战斗页的玩家卡片，头像直接按阵亡玩家的头像地址加载，不从卡片起飞
        static Image FindCardHead(int playerId)
        {
            return null;
        }

        void ApplyPinHead(Image head, ScoreCardPlayer player)
        {
            if (head == null) return;

            var cardHead = FindCardHead(player.id);
            if (cardHead != null && cardHead.overrideSprite != null && cardHead.overrideSprite != cardHead.sprite)
            {
                head.overrideSprite = cardHead.overrideSprite;
                return;
            }

            if (string.IsNullOrEmpty(player.wxHeadImgUrl)) return;
            string url = player.wxHeadImgUrl;
            WebImageLoader.Instance.LoadSquareSprite(url, sprite =>
            {
                if (head != null && sprite != null) head.overrideSprite = sprite;
            });
        }

        static void SetPinNameAlpha(RectTransform pin, float alpha)
        {
            var group = pin.Find("NameBg")?.GetComponent<CanvasGroup>();
            if (group != null) group.alpha = alpha;
        }

        void ClearPins()
        {
            StopAllCoroutines();
            foreach (var entry in m_PinOrder)
            {
                var pin = entry.view;
                if (pin == null) continue;
                pin.DOKill();
                Destroy(pin.gameObject);
            }
            m_Pins.Clear();
            m_PinOrder.Clear();
            m_SeenAlive.Clear();
            m_FrozenElapsed = 0f;
        }

        void OnCanvasOrderChanged()
        {
            m_OrderApplied = false;
            ApplyCanvasOrder();
        }

        void ApplyCanvasOrder()
        {
            if (m_OrderApplied) return;
            int baseOrder = ResolveOverlaySortingOrder();
            if (baseOrder <= 0) return;

            m_OrderApplied = true;
            m_AppliedBaseOrder = baseOrder;
            Debug.Log($"[BattleRoyaleTopbar] 画布基准层级={baseOrder}（填充={baseOrder + FillCanvasOrderOffset} 文字={baseOrder + LabelCanvasOrderOffset} 头像钉={baseOrder + PinCanvasOrderOffset}）");
            // 嵌套 World Canvas 必须跟 HUD 的 uiCamera，粒子和网格特效才进同一路渲染
            AttachToUiCamera(fillCanvas);
            AttachToUiCamera(labelCanvas);
            AttachToUiCamera(topCanvas);
            AttachToUiCamera(remainCanvas);
            AttachToUiCamera(pinCanvas);

            if (starFlowRoot != null) EffectUtility.SetEffectOrder(starFlowRoot.gameObject, baseOrder + StarFlowOrderOffset, null, null);
            EffectUtility.SetEffectOrder(headVfx, baseOrder + HeadVfxOrderOffset);
            if (remainCanvas != null)
            {
                remainCanvas.overrideSorting = true;
                remainCanvas.sortingOrder = baseOrder + RemainTextOrderOffset;
            }
            if (fillCanvas != null) fillCanvas.sortingOrder = baseOrder + FillCanvasOrderOffset;
            if (labelCanvas != null)
            {
                labelCanvas.overrideSorting = true;
                labelCanvas.sortingOrder = baseOrder + LabelCanvasOrderOffset;
            }
            if (topCanvas != null) topCanvas.sortingOrder = baseOrder + TopCanvasOrderOffset;
            if (pinCanvas != null)
            {
                pinCanvas.overrideSorting = true;
                pinCanvas.sortingOrder = baseOrder + PinCanvasOrderOffset;
            }
            MaxEffectOrder = baseOrder + PinCanvasOrderOffset;
        }

        static void AttachToUiCamera(Canvas canvas)
        {
            if (canvas == null || UIRoot.S == null || UIRoot.S.uiCamera == null) return;
            if (canvas.renderMode == RenderMode.ScreenSpaceOverlay) return;
            canvas.overrideSorting = true;
            canvas.worldCamera = UIRoot.S.uiCamera;
        }
    }
}
