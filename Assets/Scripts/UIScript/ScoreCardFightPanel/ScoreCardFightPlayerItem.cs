using Cysharp.Threading.Tasks;
using DG.Tweening;
using LetsPiu.Base;
using LetsPiu.Base.Localization;
using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.UI.ScoreCardCommon;
using LetsPiu.Main.Common.Scripts;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.U2D;
using UnityEngine.UI;

namespace LetsPiu.UI
{
    public class ScoreCardFightPlayerItem : MonoBehaviour
    {
        const float FillGrowDurationSeconds = 0.5f;

        public SpriteAtlas[] m_SpritesAtlas;
        public bool m_IsCaptain = false;
        public Image headIcon;
        public Image headFrame;
        public GameObject headFrameEffect;
        public float headFrameEffectSpeed = 1;
        public TMP_Text playerNameText;
        public TMP_Text playerLevelText;
        public TMP_Text numberText;//背心编号
        public Image titleImage;//称号
        public ScoreCardTitle titles;
        public Image rankImage;//段位
        public ScoreCardRank ranks;
        public Image hpImage;
        public TMP_Text hpText;
        public RectTransform shieldMask;//护盾遮罩
        public Image armorIcon;
        public Image buffIcon_Red;
        public Image buffIcon_Blue;
        public TMP_Text killText;//击杀
        public TMP_Text deathText;//死亡
        public TMP_Text assistText;//助攻
        public TMP_Text scoreText;//积分
        public TMP_Text damageText;//伤害
        public TMP_Text KDA_Text;//击杀/死亡/助攻
        [Tooltip("连杀特效。目前每张卡只配 1 个（积分/歼灭/超级队长用 Combo_Bule，生化用 Combo_Zombie），任何连杀数都播它；配多个时按连杀档位取，档位超出数组长度取最后一个。运行时按 prefab 名从特效池加载")]
        [SerializeField] GameObject[] killstreakVfx;
        [Tooltip("连杀特效相对特效预制体原位置的偏移（UI 单位，x 向右、y 向上），用于把特效对准卡片")]
        [SerializeField] Vector2 killstreakVfxOffset;
        [Tooltip("连杀特效相对特效预制体原缩放的倍率（x、y、z 分别相乘），默认 1 表示不缩放")]
        [SerializeField] Vector3 killstreakVfxScale = Vector3.one;
        [Tooltip("死亡时的卡片底图，同时整卡去色；留空则死亡时不换底图、不去色")]
        [SerializeField] Sprite deadContentBg;
        [SerializeField] GameObject deadBg;
        [SerializeField] TMP_Text deadText;
        [SerializeField] Transform contentGrayRoot;
        [Tooltip("由存活变死亡时先播一次的爆炸特效（VFX_FightingScreen_PlayerItem_Exploom_*），播完回收，随后卡片变灰并播 deathVfx；留空则直接播 deathVfx。运行时按 prefab 名从特效池加载")]
        [SerializeField] GameObject deathExplodeVfx;
        [Tooltip("死亡/复活特效（VFX_Icon_ProfileFrame_Dead）：由存活变死亡时播 Dead，播完自动进 Loop 停住；复活时播 Resurrection，播完回收。留空则不播。运行时按 prefab 名从特效池加载")]
        [SerializeField] GameObject deathVfx;
        [Tooltip("死亡特效相对特效预制体原位置的偏移（UI 单位，x 向右、y 向上），用于把特效对准卡片")]
        [SerializeField] Vector2 deathVfxOffset;
        [Tooltip("死亡特效相对特效预制体原缩放的倍率（x、y、z 分别相乘），默认 1 表示不缩放")]
        [SerializeField] Vector3 deathVfxScale = Vector3.one;
        [Tooltip("死亡相关特效相对 Canvas 基础层级的排序偏移")]
        [SerializeField] int deathVfxSortingOffset = 100;

        const int DefaultMaxHp = 100;

        string m_HeadUrl;
        bool m_BuffIconsResolved;
        bool m_UpdateScoreText;
        bool m_UpdateBuffIcons;
        bool m_DeadStateResolved;
        bool m_HasLastIsDead;
        bool m_LastIsDead;
        int m_GrayToken;
        readonly List<Renderer> m_HiddenRenderers = new List<Renderer>();

        // 截图用：临时切换死亡/存活外观。不改血量记录，血条立即到位，不播放掉血动画。
        public void SetSnapshotDeadVisual(bool isDead)
        {
            InitHpBarRenderer();
            EnsureHpText();
            float p = isDead || m_LastMaxHp <= 0 ? 0f : Mathf.Clamp01((float)m_LastHp / m_LastMaxHp);
            if (hpImage) hpImage.DOKill();
            ApplyHpFillImmediate(p);
            if (hpText) hpText.text = $"{Mathf.RoundToInt(p * 100)}%";
            ApplyDeadState(isDead);
        }

        // 截图隔离用：卡片自身，加上运行时被提到 upperCanvas / lowerTransform 下、已不在卡片节点里的部件。
        public void CollectSnapshotParts(List<Transform> parts)
        {
            parts.Add(transform);
            if (numberText && numberText.transform.parent) parts.Add(numberText.transform.parent);
            if (hpText) parts.Add(hpText.transform);
            if (playerNameText) parts.Add(playerNameText.transform);
            if (deadBg) parts.Add(deadBg.transform);
            if (contentBgCopy) parts.Add(contentBgCopy);
            if (titles)
            {
                if (titles.blueTitleTextParent) parts.Add(titles.blueTitleTextParent);
                if (titles.purpleTitleTextParent) parts.Add(titles.purpleTitleTextParent);
                if (titles.orangeTitleTextParent) parts.Add(titles.orangeTitleTextParent);
            }
        }

        // 死亡特效自带整张卡片画面时，隐藏真实卡片。
        // 血量、名字、编号、死亡标记等被提到 upperCanvas 下，只改自身 CanvasGroup 隐藏不掉，需要逐个处理。
        public void SetHiddenByDeathEffect(bool hidden)
        {
            // 血条、头像框等是粒子或网格渲染器，CanvasGroup 管不到，单独关闭并记录，恢复时只还原被我们关掉的。
            if (hidden)
            {
                if (m_HiddenRenderers.Count == 0)
                {
                    foreach (var r in GetComponentsInChildren<Renderer>(true))
                    {
                        if (r == null || !r.enabled) continue;
                        r.enabled = false;
                        m_HiddenRenderers.Add(r);
                    }
                }
            }
            else
            {
                foreach (var r in m_HiddenRenderers)
                    if (r != null) r.enabled = true;
                m_HiddenRenderers.Clear();
            }

            float alpha = hidden ? 0f : 1f;
            SetAlpha(gameObject, alpha);
            if (hpText) SetAlpha(hpText.gameObject, alpha);
            if (playerNameText) SetAlpha(playerNameText.gameObject, alpha);
            if (numberText && numberText.transform.parent) SetAlpha(numberText.transform.parent.gameObject, alpha);
            if (deadBg) SetAlpha(deadBg, alpha);
            if (contentBgCopy) SetAlpha(contentBgCopy.gameObject, alpha);
            if (titles) titles.SyncTitleTextParentAlpha(alpha);
        }

        static void SetAlpha(GameObject go, float alpha)
        {
            var group = go.GetComponent<CanvasGroup>();
            if (group == null)
            {
                if (alpha >= 1f) return;
                group = go.AddComponent<CanvasGroup>();
            }
            group.alpha = alpha;
        }

        // 上一次已应用到 UI 的数据。S4 每条 SHOOT 都会重刷全部玩家卡片，而两条消息之间绝大多数
        // 字段并没有变化，重复赋值会白白付出字符串分配、TMP 重建文字网格、DOTween 重建、段位名
        // 字符串解析的代价，20 张卡片叠加起来在 RK3588 上很吃帧。
        int m_LastPlayerId = int.MinValue;
        int m_LastVestId = int.MinValue;
        string m_LastCustomerName;
        int m_LastLevel = int.MinValue;
        int m_LastKill = int.MinValue;
        int m_LastDeath = int.MinValue;
        int m_LastAssist = int.MinValue;
        int m_LastScore = int.MinValue;
        int m_LastDamage = int.MinValue;
        string m_LastRankTier, m_LastRankStar;
        bool m_RankApplied;

        int m_LastHp = int.MinValue;
        int m_LastMaxHp, m_LastShield;
        bool m_HpApplied;
        bool m_HpShaderWritten;

        bool m_IsSetEffectOrder = false;
        int m_LastCanvasBaseOrder = -1;

        float enableTime = 0;
        Transform numberBgAnchor, hpTextAnchor, playerNameAnchor, contentBgCopy, deadBgAnchor;

        const float KillstreakVfxHoldSeconds = 2f;
        const float KillstreakVfxFadeSeconds = 0.3f;
        // 美术把底层火焰排在 0 附近、外框光效和粒子排在 18 以上：前者压在卡片内容下，后者浮在最上层
        const int KillstreakVfxUpperAuthoredOrder = 10;
        const int KillstreakVfxUpperOrderOffset = 100;

        // 池里的实例会被反复改 sortingOrder，记下首次见到时的美术原值，复用时据此重新分层
        static readonly Dictionary<Renderer, int> s_AuthoredSortingOrders = new Dictionary<Renderer, int>();
        static readonly Dictionary<Canvas, int> s_AuthoredCanvasOrders = new Dictionary<Canvas, int>();
        // 特效池回收时按世界坐标挂回缓存根节点，实例的 localScale 会被改掉，记下首次见到时的预制体原缩放
        static readonly Dictionary<Transform, Vector3> s_AuthoredVfxScales = new Dictionary<Transform, Vector3>();
        static ParticleSystem.Particle[] s_ParticleBuffer = new ParticleSystem.Particle[64];

        int m_KillstreakEffectId;
        int m_KillstreakToken;
        Coroutine m_KillstreakFade;

        // 连杀额外加分特效：1~4 连杀用蓝色，5 连杀及以上用红色；先播进入动画，停留后播淡出动画再回收。
        const string ExtraScoreBlueVfx = "VFX_FightingScreen_Combo_Blue";
        const string ExtraScoreRedVfx = "VFX_FightingScreen_Combo_Red";
        const int ExtraScoreBlueMaxCombo = 4;
        // 红色预制体原缩放比蓝色小，额外放大一些
        const float ExtraScoreRedScaleMultiplier = 1.3f;
        // 相对卡片正中的偏移（UI 单位，x 向右、y 向上）。不做成 SerializeField：卡片预制体里已有的实例反序列化后会是 0，改默认值不生效
        static readonly Vector2 ExtraScoreVfxOffset = new Vector2(80f, 60f);
        const string ExtraScoreEnterState = "Combo_Enter";
        const string ExtraScoreEndState = "Combo_End";
        const float ExtraScoreHoldSeconds = 1.5f;
        const float ExtraScoreEndSeconds = 1f;
        // Combo_End 片段勾了 Loop，等到整 1 秒会回到第 0 帧（数字不透明、VFX 重新激活），要在循环前停住
        const float ExtraScoreEndLoopGuard = 0.05f;
        // 压在连杀特效（卡片层级 +100）之上
        const int ExtraScoreOrderOffset = 200;

        int m_ExtraScoreEffectId;
        int m_ExtraScoreToken;
        Coroutine m_ExtraScoreRoutine;

        // S4 玩家卡片常驻底图：非生化用 Man_BG；生化按身份用 Low_Zombie / Savior / Zombie。按卡片尺寸拼 5v5/10v10/20v20。
        const string ResidentBgManPrefix = "VFX_FightingScreen_Man_BG_";
        const string ResidentBgLowZombiePrefix = "VFX_FightingScreen_Man_BG_Low_Zombie_";
        const string ResidentBgSaviorPrefix = "VFX_FightingScreen_Man_BG_Savior_";
        const string ResidentBgMotherPrefix = "VFX_FightingScreen_Man_BG_Zombie_";

        int m_ResidentBgEffectId;
        int m_ResidentBgToken;
        string m_ResidentBgResName;
        // 连杀/死亡/加分这类浮层都在卡片层级 +100 以上，找常驻底图起点时不算它们
        const int ResidentBgOverlayCeilingOffset = 50;
        // upperCanvas（名字、编号、血量百分比）比卡片基础层级高 10，常驻底图超过它就会盖住文字
        const int ResidentBgUpperCanvasOffset = 10;

        const string DeathDeadState = "VFX_Icon_ProfileFrame_Dead";
        const string DeathLoopState = "VFX_Icon_ProfileFrame_Loop";
        const string DeathResurrectionState = "VFX_Icon_ProfileFrame_Resurrection";

        // 爆炸粒子都是非循环的，正常 1~2 秒播完；超过这个时长强制收掉，避免卡住后面的变灰和死亡特效
        const float DeathExplodeMaxSeconds = 5f;
        int m_DeathExplodeEffectId;
        Coroutine m_DeathExplodeWait;
        bool m_DeathExploding;

        int m_DeathEffectId;
        int m_DeathVfxToken;
        bool m_DeathVfxResurrected;
        Coroutine m_DeathResurrectWait;
        Coroutine m_DeathCountdown;
        float m_DeathStartTime;

        const string DeathCountdownNumberName = "ResurrectionCountdown_Number";
        const string DeathCountdownTextName = "ResurrectionCountdown_Text";

        public int BoundPlayerId => m_LastPlayerId;

        Image m_ContentBgCopyImage;

        // 配了连杀特效后原 Content 底图被关掉，由副本代为显示。需要运行时换底图/开关底图的子类，
        // 改用这里返回的 Image，否则改的是已关闭的原图，画面不会变。
        protected Image ResolveContentBgImage(Image original) => m_ContentBgCopyImage != null ? m_ContentBgCopyImage : original;

        int m_FillAmountID = 0, m_MainBarFillAmountID = 0;
        protected Renderer m_FillAmountRenderer;
        MaterialPropertyBlock m_materialPropertyBlock;

        /// <summary>
        /// 超级队长 KA 预制体（旧版，S6-2/S6-3 结算对决动画仍在用）：KDA_Text 挂在名为 KAText 的节点上，仅显示 击杀/助攻。
        /// 普通 PlayerItem 的汇总节点名为 KDAText，仍显示 击杀/死亡/助攻。
        /// </summary>
        bool UseKaTextOnly => KDA_Text != null && KDA_Text.name == "KAText";

        protected virtual void Awake()
        {
            InitHpBarRenderer();
            EnsureHpText();
            if (playerNameText) m_PlayerNameColor = playerNameText.color;
            if (hpText) m_HpTextColor = hpText.color;
            if (numberText) m_NumberTextColor = numberText.color;

            if (headFrameEffect)
            {
                var animator = headFrameEffect.GetComponent<Animator>();
                if (animator)
                    animator.speed = headFrameEffectSpeed;
            }

            if (ranks) ranks.SetTweenSpeed(headFrameEffectSpeed);

            m_UpdateScoreText = scoreText != null && scoreText.gameObject.activeSelf;
            m_UpdateBuffIcons = (buffIcon_Red != null && buffIcon_Red.gameObject.activeSelf)
                             || (buffIcon_Blue != null && buffIcon_Blue.gameObject.activeSelf);
        }

        /// <summary>
        /// 显示/隐藏积分列；同步刷新是否继续写 scoreText（避免 Awake 时 activeSelf 与后续 SetActive 不一致）。
        /// </summary>
        public void SetScoreColumnVisible(bool show)
        {
            if (scoreText != null)
            {
                scoreText.gameObject.SetActive(show);
            }

            m_UpdateScoreText = show && scoreText != null;
        }

        protected virtual void OnEnable()
        {
            enableTime = Time.time;
            StartCoroutine(SetUiToUpperCanvas());

            // Topbar 启用时父节点 OnEnable 会先 Bind，此时本脚本 Awake 可能还没跑，
            // 血条 Mesh 还没拿到。这里补一次立即写入，避免一直停在预制体默认进度。
            if (m_HpApplied)
            {
                m_HpShaderWritten = false;
                UpdateHp(m_LastHp, m_LastMaxHp, m_LastShield);
            }

            // 禁用时死亡特效已被回收；重新启用后仍是死亡状态的话，要补播一次。
            if (m_DeadGrayApplied) PlayDeathVfx(true);
        }

        private IEnumerator SetUiToUpperCanvas()
        {
            yield return null;
            var fightPage = GetComponentInParent<ScoreCardFightPageBase>();
            var settlementPage = GetComponentInParent<ScoreCardSettlementPageBase>();
            if (!fightPage && !settlementPage) yield break;

            Canvas upperCanvas = null;
            if (fightPage) upperCanvas = fightPage.upperCanvas;
            if (settlementPage) upperCanvas = settlementPage.upperCanvas;
            if (!upperCanvas) yield break;

            if (fightPage is ScoreCardFightPage20v20 || fightPage is ScoreCardFightPageZombieMode20v20
                || fightPage is ScoreCardFightPageAlliance || m_IsCaptain)
            {
                if (numberText)
                {
                    var numberBg = numberText.transform.parent;
                    if (numberBgAnchor == null)
                    {
                        var obj = new GameObject("NumberBgAnchor", typeof(RectTransform));
                        numberBgAnchor = obj.transform;
                        numberBgAnchor.SetParent(numberBg.parent);
                        numberBgAnchor.localPosition = numberBg.localPosition;
                        numberBgAnchor.localRotation = Quaternion.identity;
                        numberBgAnchor.localScale = Vector3.one;
                    }
                    numberBg.SetParent(upperCanvas.transform);
                }
            }

            // 血条特效挂在 middleCanvas，血量百分比要在它之上：所有页面都把 hpText 提到 upperCanvas。
            EnsureHpText();
            if (hpText)
            {
                if (hpTextAnchor == null)
                {
                    var obj = new GameObject("HpTextAnchor", typeof(RectTransform));
                    hpTextAnchor = obj.transform;
                    hpTextAnchor.SetParent(hpText.transform.parent);
                    hpTextAnchor.localPosition = hpText.transform.localPosition;
                    hpTextAnchor.localRotation = Quaternion.identity;
                    hpTextAnchor.localScale = Vector3.one;
                }
                hpText.transform.SetParent(upperCanvas.transform);
            }

            if (!(fightPage is ScoreCardFightPage1v1))
            {
                if (playerNameText)
                {
                    if (playerNameAnchor == null)
                    {
                        var obj = new GameObject("PlayerNameAnchor", typeof(RectTransform));
                        playerNameAnchor = obj.transform;
                        playerNameAnchor.SetParent(playerNameText.transform.parent);
                        playerNameAnchor.localPosition = playerNameText.transform.localPosition;
                        playerNameAnchor.localRotation = Quaternion.identity;
                        playerNameAnchor.localScale = Vector3.one;
                    }
                    playerNameText.transform.SetParent(upperCanvas.transform);
                }
            }

            if (titles) titles.SetTitleTextParent(upperCanvas.transform);

            if (fightPage && fightPage.lowerTransform && killstreakVfx != null && killstreakVfx.Length > 0)
            {
                Transform content = this.transform.GetChild(0);
                if (content != null && contentBgCopy == null)
                {
                    var obj = new GameObject("ContentBg", typeof(RectTransform));
                    contentBgCopy = obj.transform;
                    contentBgCopy.SetParent(fightPage.lowerTransform);
                    contentBgCopy.position = content.position;
                    contentBgCopy.rotation = Quaternion.identity;
                    contentBgCopy.localScale = Vector3.one;
                    (contentBgCopy as RectTransform).sizeDelta = (content as RectTransform).sizeDelta;
                    var contentImg = content.GetComponent<Image>();
                    if (contentImg)
                    {
                        var img = obj.AddComponent<Image>();
                        img.sprite = contentImg.sprite;
                        img.enabled = contentImg.enabled;
                        img.raycastTarget = false;
                        contentImg.enabled = false;
                        m_ContentBgCopyImage = img;
                    }
                }
                if (contentBgCopy) contentBgCopy.SafeSetActive(true);
            }

            if (deadBg)
            {
                if (deadBgAnchor == null)
                {
                    var obj = new GameObject("DeadBgAnchor", typeof(RectTransform));
                    deadBgAnchor = obj.transform;
                    deadBgAnchor.SetParent(deadBg.transform.parent);
                    deadBgAnchor.localPosition = deadBg.transform.localPosition;
                    deadBgAnchor.localRotation = Quaternion.identity;
                    deadBgAnchor.localScale = Vector3.one;
                }
                deadBg.transform.SetParent(upperCanvas.transform);
            }
        }

        protected virtual void Update()
        {
            //在启用后的3秒内有DoTween动画或Animator动画，期间同步UI位置
            if (Time.time - enableTime < 3f)
            {
                if (numberBgAnchor) numberText.transform.parent.position = numberBgAnchor.position;
                if (hpTextAnchor) hpText.transform.position = hpTextAnchor.position;
                if (playerNameAnchor) playerNameText.transform.position = playerNameAnchor.position;

                if (titles) titles.SyncTitleTextParentPosition();

                if (contentBgCopy) contentBgCopy.position = transform.GetChild(0).position;

                if (deadBgAnchor) deadBg.transform.position = deadBgAnchor.position;
            }
        }

        protected virtual void OnDisable()
        {
            if (numberBgAnchor) numberText.transform.parent.SetParent(numberBgAnchor.parent);
            if (hpTextAnchor) hpText.transform.SetParent(hpTextAnchor.parent);
            if (playerNameAnchor) playerNameText.transform.SetParent(playerNameAnchor.parent);

            if (titles) titles.RevertTitleTextParent();

            if (contentBgCopy) contentBgCopy.SafeSetActive(false);

            if (deadBgAnchor) deadBg.transform.SetParent(deadBgAnchor.parent);

            if (hpImage) hpImage.DOKill();

            // DOKill 会把血条停在动画中途，重新启用后即使血量没变也得重刷一次才能回到正确进度。
            m_HpApplied = false;
            m_HpShaderWritten = false;

            StopKillstreakVfx(true);
            StopExtraScoreVfx(true);
            StopResidentBgVfx(true);
            StopDeathVfx(true);

            if (m_HasLastIsDead && m_LastIsDead)
            {
                m_HasLastIsDead = false;
                ApplyDeadState(false);
            }
            else
            {
                m_HasLastIsDead = false;
            }
        }

        /// <summary>
        /// 用 MQTT 场次玩家数据填充头像、名称、编号及 KDA / 积分等文本。
        /// </summary>
        /// <param name="applyCombatStats">
        /// false 时跳过击杀/死亡/助攻/伤害/积分/护甲/buff（S6 回顾开场应由
        /// <see cref="ApplyReviewCombatVisual"/> 从 0 起随时间推进，避免先闪终局值）。
        /// </param>
        public void Bind(
            ScoreCardPlayer player,
            int canvasBaseOrder,
            bool applyLiveDeadState = true,
            bool? forceDeadState = null,
            bool applyCombatStats = true)
        {
            EnsureBuffIconsResolved();
            SetEffectOrder(canvasBaseOrder);

            if (player == null) return;

            // 下面每个字段都先比对上次的值再决定要不要写，跳过时连拼字符串都省掉。
            bool idChanged = m_LastPlayerId != player.id;
            int prevPlayerId = m_LastPlayerId;
            m_LastPlayerId = player.id;

            // 同一张卡换绑成另一位玩家：上一位的死亡特效直接收掉，免得下面取消变灰时误播复活动画；仍是死亡状态则补一个 Loop。
            if (idChanged && prevPlayerId != int.MinValue && m_DeathEffectId > 0)
            {
                StopDeathVfx();
                if (m_DeadGrayApplied) PlayDeathVfx(true);
            }

            if (playerNameText != null && (idChanged || m_LastCustomerName != player.customerName))
            {
                m_LastCustomerName = player.customerName;
                playerNameText.text = string.IsNullOrEmpty(player.customerName)
                    ? LocalizationManager.S.GetText("200013", player.id)
                    : player.customerName;
            }

            if (numberText != null && (idChanged || m_LastVestId != player.vestId))
            {
                m_LastVestId = player.vestId;
                numberText.text = player.vestId > 0 ? player.vestId.ToString() : player.id.ToString();
            }

            if (playerLevelText != null && m_LastLevel != player.level)
            {
                m_LastLevel = player.level;
                playerLevelText.text = $"LV.  {player.level}";
            }

            if (applyCombatStats)
            {
                bool kdaChanged = UseKaTextOnly
                    ? m_LastKill != player.killNum || m_LastAssist != player.assistNum
                    : m_LastKill != player.killNum
                      || m_LastDeath != player.beKillNum
                      || m_LastAssist != player.assistNum;

                if (KDA_Text != null && kdaChanged)
                {
                    KDA_Text.text = UseKaTextOnly
                        ? $"{player.killNum}/{player.assistNum}"
                        : $"{player.killNum}/{player.beKillNum}/{player.assistNum}";
                    if (m_LastKill != int.MinValue)
                        DOTween.Restart(KDA_Text.gameObject);
                }

                if (killText != null && m_LastKill != player.killNum)
                {
                    killText.text = player.killNum.ToString();
                    if (m_LastKill != int.MinValue)
                        DOTween.Restart(killText.gameObject);
                }
                if (deathText != null && m_LastDeath != player.beKillNum)
                {
                    deathText.text = player.beKillNum.ToString();
                    if (m_LastDeath != int.MinValue)
                        DOTween.Restart(deathText.gameObject);
                }
                if (assistText != null && m_LastAssist != player.assistNum)
                {
                    assistText.text = player.assistNum.ToString();
                    if (m_LastAssist != int.MinValue)
                        DOTween.Restart(assistText.gameObject);
                }

                m_LastKill = player.killNum;
                m_LastDeath = player.beKillNum;
                m_LastAssist = player.assistNum;

                if (m_UpdateScoreText && scoreText != null && m_LastScore != player.matchScore)
                {
                    if (m_LastScore != int.MinValue)
                        DOTween.Restart(scoreText.gameObject);
                    m_LastScore = player.matchScore;
                    scoreText.text = player.matchScore.ToString();
                }

                if (damageText != null && m_LastDamage != player.outputDamage)
                {
                    if (m_LastDamage != int.MinValue)
                        DOTween.Restart(damageText.gameObject);
                    m_LastDamage = player.outputDamage;
                    damageText.text = player.outputDamage.ToString();
                }
            }
            else
            {
                m_LastKill = int.MinValue;
                m_LastDeath = int.MinValue;
                m_LastAssist = int.MinValue;
                m_LastScore = int.MinValue;
                m_LastDamage = int.MinValue;
            }

            int maxHp = player.initBlood > 0 ? player.initBlood : DefaultMaxHp;
            if (applyLiveDeadState)
            {
                UpdateHp(player.blood, maxHp, player.shield);
                bool isDead = forceDeadState ?? player.IsDead();
                ApplyDeadState(isDead);
                ApplyDeadContentBg(isDead);
            }

            if (applyCombatStats)
            {
                ApplyArmor(player.armor);
                ApplyBuffList(player.buffList);
            }

            // 头像 url 与已应用的一致时整段跳过：S4 每条 SHOOT 都会重刷全部玩家卡片，
            // 而重新赋值 overrideSprite 会把 Image 标脏触发 Canvas 重建，Find 也要走一次字符串查找，
            // 这些在一局里的结果完全相同，白白吃掉 RK3588 本就不宽裕的帧时间。
            string headUrl = string.IsNullOrEmpty(player.wxHeadImgUrl) ? null : player.wxHeadImgUrl;
            if (headIcon != null && headUrl != m_HeadUrl)
            {
                m_HeadUrl = headUrl;
                if (headUrl != null)
                {
                    WebImageLoader.Instance.LoadSquareSprite(headUrl, sprite =>
                    {
                        if (headIcon == null || sprite == null || m_HeadUrl != headUrl) return;
                        headIcon.overrideSprite = sprite;
                        headIcon.transform.parent.Find("HeadIconDefault").SafeSetActive(false);
                    });
                }
                else
                {
                    headIcon.overrideSprite = null;
                    headIcon.transform.parent.Find("HeadIconDefault").SafeSetActive(true);
                }
            }

            if (headFrameEffect)
                headFrameEffect.transform.GetChild(0).SafeSetActive(!string.IsNullOrEmpty(player.customerId));

            if (titles)
                titles.SetPlayerInfo(player);

            // ShowRank 每次都要把 tier/star 字符串解析成枚举再拼预制体名，段位一局内不会变，只在变化时走。
            if (ranks)
            {
                string rankTier = player.rank?.tier;
                string rankStar = player.rank?.star;
                if (!m_RankApplied || m_LastRankTier != rankTier || m_LastRankStar != rankStar)
                {
                    m_RankApplied = true;
                    m_LastRankTier = rankTier;
                    m_LastRankStar = rankStar;
                    rankImage.enabled = !ranks.ShowRank(player.rank);
                }
            }

            RefreshResidentBgAfterBind();
        }

        public void UpdateHp(int hp, int maxHp, int shield)
        {
            InitHpBarRenderer();
            EnsureHpText();
            if (maxHp <= 0) maxHp = DefaultMaxHp;

            // 血量/护盾都没变时直接返回。这里原本是无条件执行的，除了白跑一遍还有个副作用：
            // DOKill 会打断上一条消息刚起步的 0.5s 掉血动画，随后又按"血量未变"把进度瞬间拉满，
            // 击杀密集时血条基本看不到过渡。
            // 首次 Bind 可能发生在 Awake 之前，当时 renderer 还没拿到，血量没变也必须再写一次 shader。
            if (m_HpApplied && m_HpShaderWritten && hp == m_LastHp && maxHp == m_LastMaxHp && shield == m_LastShield)
                return;

            bool snap = !m_HpApplied || !m_HpShaderWritten;
            m_HpApplied = true;
            m_LastMaxHp = maxHp;
            m_LastShield = shield;

            float p = Mathf.Clamp01((float)hp / maxHp);
            if (hpImage) hpImage.DOKill();
            if (hpText) hpText.text = $"{Mathf.RoundToInt(p * 100)}%";

            if (shield <= 0)
            {
                if (shieldMask) shieldMask.sizeDelta = new Vector2(0, shieldMask.sizeDelta.y);

                if (m_FillAmountRenderer)
                {
                    if (!snap && m_LastHp != hp)
                    {
                        hpImage.DOFillAmount(p, FillGrowDurationSeconds).SetEase(Ease.OutQuad).OnUpdate(() =>
                        {
                            m_FillAmountRenderer.GetPropertyBlock(m_materialPropertyBlock);
                            m_materialPropertyBlock.SetFloat(m_FillAmountID, hpImage.fillAmount);
                            m_FillAmountRenderer.SetPropertyBlock(m_materialPropertyBlock);
                        });
                        m_FillAmountRenderer.GetPropertyBlock(m_materialPropertyBlock);
                        m_materialPropertyBlock.SetFloat(m_MainBarFillAmountID, p);
                        m_FillAmountRenderer.SetPropertyBlock(m_materialPropertyBlock);
                        m_HpShaderWritten = true;
                    }
                    else
                    {
                        ApplyHpFillImmediate(p);
                    }
                }
                else
                {
                    if (hpImage) hpImage.fillAmount = p;
                }
            }
            else if (hpImage)
            {
                float hpWidth = hpImage.rectTransform.sizeDelta.x;
                if (shield + hp < maxHp)
                {
                    float f = (float)(shield + hp) / maxHp;
                    if (shieldMask) shieldMask.sizeDelta = new Vector2(hpWidth * f, shieldMask.sizeDelta.y);
                }
                else
                {
                    if (shieldMask) shieldMask.sizeDelta = new Vector2(hpWidth, shieldMask.sizeDelta.y);
                    p = Mathf.Clamp01((float)(maxHp - shield) / maxHp);
                }

                ApplyHpFillImmediate(p);
            }

            m_LastHp = hp;
        }

        // 预制体把百分比放在 Hp/HpText。层级有 Player/Content/Hp，也有 Content/Hp。未在 Inspector 赋值时按这两处查找。
        void EnsureHpText()
        {
            if (hpText != null) return;

            var hp = transform.Find("Player/Content/Hp");
            if (hp == null) hp = transform.Find("Content/Hp");
            if (hp == null) return;

            var textNode = hp.Find("HpText");
            if (textNode != null) hpText = textNode.GetComponent<TMP_Text>();
        }

        void InitHpBarRenderer()
        {
            if (m_FillAmountID == 0)
                m_FillAmountID = Shader.PropertyToID("_Fill_Amount");
            if (m_MainBarFillAmountID == 0)
                m_MainBarFillAmountID = Shader.PropertyToID("_Main_Bar_Fill_Amount");
            if (m_FillAmountRenderer == null && hpImage != null)
                m_FillAmountRenderer = hpImage.GetComponentInChildren<Renderer>(true);
            if (m_FillAmountRenderer != null && m_materialPropertyBlock == null)
                m_materialPropertyBlock = new MaterialPropertyBlock();

            EnsureUwbHudHpForeground();
        }

        /// <summary>
        /// UWB 单屏 HUD 没有 SCU FightPage 的 middle/upper 画布栈：
        /// 血条前景本是 VFX 网格，但网格子物体常在 Default 层，只进 MainCamera；
        /// Main 又被剔掉 UI 层后，顶栏上就只剩外层背景 Image。
        /// 这里把网格拉到与血条 UI 同层，并打开预制体里关掉的 Filled Image 做可靠前景。
        /// </summary>
        void EnsureUwbHudHpForeground()
        {
            if (hpImage == null)
                return;
            if (GetComponentInParent<ScoreCardFightPageBase>() != null)
                return;

            if (m_FillAmountRenderer != null)
            {
                int uiLayer = hpImage.gameObject.layer;
                if (m_FillAmountRenderer.gameObject.layer != uiLayer)
                    m_FillAmountRenderer.gameObject.layer = uiLayer;
            }

            if (!hpImage.enabled)
                hpImage.enabled = true;
        }

        void ApplyHpFillImmediate(float p)
        {
            if (hpImage)
                hpImage.fillAmount = p;
            if (m_FillAmountRenderer == null || m_materialPropertyBlock == null) return;

            m_FillAmountRenderer.GetPropertyBlock(m_materialPropertyBlock);
            m_materialPropertyBlock.SetFloat(m_FillAmountID, p);
            m_materialPropertyBlock.SetFloat(m_MainBarFillAmountID, p);
            m_FillAmountRenderer.SetPropertyBlock(m_materialPropertyBlock);
            m_HpShaderWritten = true;
        }

        void EnsureDeadStateResolved()
        {
            if (m_DeadStateResolved) return;
            m_DeadStateResolved = true;

            if (deadBg == null)
            {
                var bg = transform.Find("Content/DeadBg");
                if (bg != null)
                    deadBg = bg.gameObject;
            }

            if (deadText == null && deadBg != null)
            {
                deadText = deadBg.transform.Find("Dead")?.GetComponent<TMP_Text>();
            }
            else if (deadText == null)
            {
                var dead = transform.Find("Content/Dead");
                if (dead != null)
                    deadText = dead.GetComponent<TMP_Text>();
            }

            if (contentGrayRoot == null)
                contentGrayRoot = transform.Find("Content");
        }

        void ApplyDeadState(bool isDead)
        {
            EnsureDeadStateResolved();
            // 仅超级队长预制体配置了 DeadBg / Dead 节点；未配置时完全跳过，不影响原有对战页 PlayerItem。
            if (deadBg == null && deadText == null) return;
            if (m_HasLastIsDead && m_LastIsDead == isDead) return;

            m_HasLastIsDead = true;
            m_LastIsDead = isDead;

            if (deadBg != null)
                deadBg.SetActive(isDead);
            else if (deadText != null)
                deadText.gameObject.SetActive(isDead);

            if (isDead && deadText != null)
                deadText.color = Color.white;

            if (contentGrayRoot != null)
                ApplyContentGrayAsync(contentGrayRoot, isDead).Forget();
        }

        static readonly ScoreCardCaptainStatEntry ReviewZeroStat = new ScoreCardCaptainStatEntry();

        /// <summary>
        /// 回顾播放：按当前回顾秒数应用血量/存活态与战绩文本。
        /// <paramref name="stat"/> 为空（尚未到第一条 captainStatLine）时按开场零值处理，
        /// 避免继续显示 <see cref="Bind"/> 写入的终局击杀/助攻等。
        /// </summary>
        public void ApplyReviewCombatVisual(ScoreCardPlayer player, bool isDead, ScoreCardCaptainStatEntry stat = null)
        {
            if (player == null) return;

            var effective = stat ?? ReviewZeroStat;
            int maxHp = player.initBlood > 0 ? player.initBlood : DefaultMaxHp;
            int shield = isDead ? 0 : effective.shield;
            int blood = isDead ? 0 : Mathf.Clamp(maxHp - effective.damageTaken, 0, maxHp);
            UpdateHp(blood, maxHp, shield);
            ApplyDeadState(isDead);

            ApplyArmor(effective.armor);
            ApplyBuffList(effective.buffList);
            ApplyReviewCaptainStatTexts(effective);
        }

        void ApplyReviewCaptainStatTexts(ScoreCardCaptainStatEntry stat)
        {
            bool kdaChanged = m_LastKill != stat.kills || m_LastDeath != stat.deaths || m_LastAssist != stat.assists;
            if (KDA_Text != null && kdaChanged)
            {
                KDA_Text.text = UseKaTextOnly
                    ? $"{stat.kills}/{stat.assists}"
                    : $"{stat.kills}/{stat.deaths}/{stat.assists}";
            }

            if (killText != null && m_LastKill != stat.kills)
            {
                killText.text = stat.kills.ToString();
            }
            m_LastKill = stat.kills;

            if (deathText != null && m_LastDeath != stat.deaths)
            {
                deathText.text = stat.deaths.ToString();
            }
            m_LastDeath = stat.deaths;

            if (assistText != null && m_LastAssist != stat.assists)
            {
                assistText.text = stat.assists.ToString();
            }
            m_LastAssist = stat.assists;

            if (m_UpdateScoreText && scoreText != null && m_LastScore != stat.score)
            {
                scoreText.text = stat.score.ToString();
            }
            m_LastScore = stat.score;

            if (damageText != null && m_LastDamage != stat.damage)
            {
                damageText.text = stat.damage.ToString();
            }
            m_LastDamage = stat.damage;
        }

        Sprite m_AliveContentBg;
        bool m_HasDeadContentBgState, m_DeadContentBgState;

        void ApplyDeadContentBg(bool isDead)
        {
            if (deadContentBg == null || contentGrayRoot == null) return;
            if (m_HasDeadContentBgState && m_DeadContentBgState == isDead) return;
            m_HasDeadContentBgState = true;
            m_DeadContentBgState = isDead;

            var bg = ResolveContentBgImage(contentGrayRoot.GetComponent<Image>());
            if (bg != null)
            {
                if (m_AliveContentBg == null) m_AliveContentBg = bg.sprite;
                ApplyDeadVisual(isDead, () =>
                {
                    if (bg != null) bg.sprite = isDead ? deadContentBg : m_AliveContentBg;
                });
            }

            SetDeadGray(contentGrayRoot, isDead);
        }

        // 没配爆炸特效时，玩家死亡后延迟多少秒再把卡片变灰（去色、换成死亡底图），用来让死亡特效先遮挡一下；0 表示立即。
        const float DeadGrayDelaySeconds = 1f;
        // 配了爆炸特效时，爆炸开始后多少秒变灰。爆炸拖尾约 3.35 秒，在爆炸还没结束时就去色；爆炸提前结束则随之变灰
        const float DeathExplodeGrayDelaySeconds = 1.5f;

        /// <summary>
        /// 变灰相关的外观改动统一走这里：复活时立即执行；死亡时在爆炸开始 <see cref="DeathExplodeGrayDelaySeconds"/> 秒后执行，
        /// 没有爆炸特效则延迟 <see cref="DeadGrayDelaySeconds"/> 秒。
        /// </summary>
        protected void ApplyDeadVisual(bool isDead, System.Action apply)
        {
            if (!isDead || (deathExplodeVfx == null && DeadGrayDelaySeconds <= 0f))
            {
                apply();
                return;
            }

            ApplyDeadVisualDelayedAsync(apply).Forget();
        }

        async UniTaskVoid ApplyDeadVisualDelayedAsync(System.Action apply)
        {
            // ApplyDeadContentBg 先于 SetDeadGray（开始播爆炸）调用，等一帧再看爆炸是否在播
            await UniTask.Yield();
            if (this == null) return;

            if (m_DeathExploding)
                await UniTask.WaitUntil(() => this == null || !m_DeathExploding
                                              || Time.time - m_DeathStartTime >= DeathExplodeGrayDelaySeconds);
            else if (DeadGrayDelaySeconds > 0f)
                await UniTask.Delay(Mathf.RoundToInt(DeadGrayDelaySeconds * 1000f));

            if (this == null || !m_DeadGrayApplied) return;
            apply();
        }

        bool m_DeadGrayApplied;
        Color m_PlayerNameColor = Color.white, m_HpTextColor = Color.white, m_NumberTextColor = Color.white;

        // 死亡整卡去色：grayRoot 下的头像、编号、图标、文字、特效统一置灰；
        // 名字、血量、编号（20v20）文字运行时会被挪到 upperCanvas，不在 grayRoot 下，单独改色。
        protected void SetDeadGray(Transform grayRoot, bool isGray)
        {
            if (m_DeadGrayApplied == isGray) return;
            m_DeadGrayApplied = isGray;

            if (isGray) PlayDeathVfx(false);
            else PlayResurrectionVfx();

            ApplyDeadVisual(isGray, () =>
            {
                if (grayRoot != null) ApplyContentGrayAsync(grayRoot, isGray).Forget();
                if (playerNameText) playerNameText.color = isGray ? Color.gray : m_PlayerNameColor;
                if (hpText) hpText.color = isGray ? Color.gray : m_HpTextColor;
                if (numberText) numberText.color = isGray ? Color.gray : m_NumberTextColor;
            });
        }

        async UniTaskVoid ApplyContentGrayAsync(Transform grayRoot, bool isDead)
        {
            int token = ++m_GrayToken;
            var uiGray = grayRoot.GetComponent<UIGrayEffect>();
            if (uiGray == null)
                uiGray = grayRoot.gameObject.AddComponent<UIGrayEffect>();

            // 圆形头像可能是玩家真人照片，死亡后保持彩色；头像框、卡片其余部分照常变灰。
            if (headIcon != null)
                uiGray.SetKeepColor(headIcon.transform, headIcon.transform.parent.Find("HeadIconDefault"));

            if (deadBg != null)
                uiGray.SetExclude(deadBg.transform);
            else if (deadText != null)
                uiGray.SetExclude(deadText.transform);

            await uiGray.SetUIGray(isDead);
            if (token != m_GrayToken) return;

            if (isDead && deadText != null)
                deadText.color = Color.white;
        }

        void ApplyArmor(int armor)
        {
            ResolveArmorIcon();
            armorIcon.SafeSetActive(armor > 0);
        }

        void ApplyBuffList(IList<string> buffList)
        {
            if (!m_UpdateBuffIcons) return;

            EnsureBuffIconsResolved();

            bool hasRed  = ScoreCardPlayerBuffType.HasRed(buffList);
            bool hasBlue = ScoreCardPlayerBuffType.HasBlue(buffList);

            buffIcon_Red.SafeSetActive(hasRed);
            buffIcon_Blue.SafeSetActive(hasBlue);
        }

        void EnsureBuffIconsResolved()
        {
            if (m_BuffIconsResolved) return;
            m_BuffIconsResolved = true;

            if (buffIcon_Red != null && buffIcon_Blue != null) return;

            var content = transform.Find("Content");
            if (content != null)
            {
                if (buffIcon_Red == null)
                {
                    buffIcon_Red = content.Find("BuffIcon_Red")?.GetComponent<Image>();
                }

                if (buffIcon_Blue == null)
                {
                    buffIcon_Blue = content.Find("BuffIcon_Blue")?.GetComponent<Image>();
                }
            }

            if (buffIcon_Red != null && buffIcon_Blue != null) return;

            // 1v1 等布局：BuffIcon 挂在 PlayerName 等子节点下，无 Content 层级
            var playerName = transform.Find("PlayerName");
            if (playerName != null)
            {
                if (buffIcon_Red == null)
                {
                    buffIcon_Red = playerName.Find("BuffIcon_Red")?.GetComponent<Image>();
                }

                if (buffIcon_Blue == null)
                {
                    buffIcon_Blue = playerName.Find("BuffIcon_Blue")?.GetComponent<Image>();
                }
            }
        }

        void ResolveArmorIcon()
        {
            if (armorIcon != null) return;

            var hpNode = transform.Find("Content/Hp");
            if (hpNode != null)
            {
                armorIcon = hpNode.Find("ArmorIcon")?.GetComponent<Image>();
            }

            if (armorIcon != null) return;

            // 1v1 等布局：ArmorIcon 挂在 HpBg 等子节点下，无 Content/Hp 层级
            var hpBg = transform.Find("HpBg");
            if (hpBg != null)
            {
                armorIcon = hpBg.Find("ArmorIcon")?.GetComponent<Image>();
            }
        }

        void SetEffectOrder(int baseOrder)
        {
            if (baseOrder < 0) return;

            if (m_IsSetEffectOrder && baseOrder == m_LastCanvasBaseOrder) return;

            if (armorIcon) armorIcon.enabled = false;
            if(buffIcon_Red) buffIcon_Red.enabled = false;
            if(buffIcon_Blue) buffIcon_Blue.enabled = false;

            List<Renderer> renderers = new List<Renderer>();
            if (armorIcon) EffectUtility.SetEffectOrder(armorIcon.gameObject, baseOrder, renderers);
            if (buffIcon_Red) EffectUtility.SetEffectOrder(buffIcon_Red.gameObject, baseOrder, renderers);
            if (buffIcon_Blue) EffectUtility.SetEffectOrder(buffIcon_Blue.gameObject, baseOrder, renderers);
            EffectUtility.SetEffectOrder(headFrameEffect, baseOrder, renderers, null);
            EffectUtility.SetEffectOrder(hpImage.gameObject, baseOrder, renderers, null);
            if (titles) EffectUtility.SetEffectOrder(titles.gameObject, baseOrder, renderers);
            if (ranks) ranks.SetEffectOrder(baseOrder);

            OnSetEffectOrder(baseOrder);

            m_IsSetEffectOrder = true;
            m_LastCanvasBaseOrder = baseOrder;

            var killstreakGo = m_KillstreakEffectId > 0 ? EffectPoolMgr.S.GetGameObject(m_KillstreakEffectId) : null;
            if (killstreakGo) ApplyKillstreakVfxOrder(killstreakGo);

            if (m_ExtraScoreEffectId > 0) ApplyVfxOrder(EffectPoolMgr.S.GetGameObject(m_ExtraScoreEffectId), ExtraScoreOrderOffset);

            if (m_DeathExplodeEffectId > 0) ApplyDeathVfxOrder(EffectPoolMgr.S.GetGameObject(m_DeathExplodeEffectId));
            if (m_DeathEffectId > 0) ApplyDeathVfxOrder(EffectPoolMgr.S.GetGameObject(m_DeathEffectId));

            if (m_ResidentBgEffectId > 0) ApplyResidentBgOrder(EffectPoolMgr.S.GetGameObject(m_ResidentBgEffectId));
        }

        protected virtual void OnSetEffectOrder(int baseOrder) { }

        /// <summary>播放连杀特效：已在播的立即替换，显示 2 秒后淡出。comboCount 为 1 表示首杀。</summary>
        public void PlayKillstreakVfx(int comboCount)
        {
            if (killstreakVfx == null || killstreakVfx.Length == 0 || comboCount <= 0) return;

            // 档位：1 首杀 → 0，2~3 → 1，4~5 → 2，6~7 → 3，8~9 → 4，10 → 5，11 及以上 → 6
            int tier = comboCount >= 11 ? 6 : comboCount / 2;
            var prefab = killstreakVfx[Mathf.Min(tier, killstreakVfx.Length - 1)];
            if (prefab == null) return;

            StopKillstreakVfx();
            int token = m_KillstreakToken;
            var authored = prefab.transform;
            m_KillstreakEffectId = EffectPoolMgr.S.Request(prefab.name, id => OnKillstreakVfxLoaded(id, token, authored));
        }

        void StopKillstreakVfx(bool deferRelease = false)
        {
            ++m_KillstreakToken;
            if (m_KillstreakFade != null)
            {
                StopCoroutine(m_KillstreakFade);
                m_KillstreakFade = null;
            }

            if (m_KillstreakEffectId > 0)
            {
                int id = m_KillstreakEffectId;
                m_KillstreakEffectId = 0;
                ReleaseEffect(id, deferRelease);
            }
        }

        /// <summary>
        /// 连杀额外加分特效：extraScore 为服务端下发的额外加分，大于 0 才播。已在播的立即替换。
        /// 显示在卡片正中：先播进入动画，停留 <see cref="ExtraScoreHoldSeconds"/> 秒后播淡出动画，播完回收。
        /// </summary>
        public void PlayExtraScoreVfx(int comboCount, int extraScore)
        {
            if (comboCount <= 0 || extraScore <= 0) return;

            StopExtraScoreVfx();
            int token = m_ExtraScoreToken;
            string resName = comboCount > ExtraScoreBlueMaxCombo ? ExtraScoreRedVfx : ExtraScoreBlueVfx;
            m_ExtraScoreEffectId = EffectPoolMgr.S.Request(resName, id => OnExtraScoreVfxLoaded(id, token, comboCount, extraScore));
        }

        void StopExtraScoreVfx(bool deferRelease = false)
        {
            ++m_ExtraScoreToken;
            if (m_ExtraScoreRoutine != null)
            {
                StopCoroutine(m_ExtraScoreRoutine);
                m_ExtraScoreRoutine = null;
            }

            if (m_ExtraScoreEffectId > 0)
            {
                int id = m_ExtraScoreEffectId;
                m_ExtraScoreEffectId = 0;
                ReleaseEffect(id, deferRelease);
            }
        }

        void OnExtraScoreVfxLoaded(int id, int token, int comboCount, int extraScore)
        {
            if (id <= 0) return;

            var go = EffectPoolMgr.S.GetGameObject(id);
            if (this == null || token != m_ExtraScoreToken || !isActiveAndEnabled || go == null)
            {
                if (this != null && m_ExtraScoreEffectId == id) m_ExtraScoreEffectId = 0;
                EffectPoolMgr.S.Release(id);
                return;
            }

            go.SetActive(false);
            var t = go.transform;
            if (!s_AuthoredVfxScales.TryGetValue(t, out var authoredScale))
            {
                authoredScale = t.localScale;
                s_AuthoredVfxScales[t] = authoredScale;
            }

            t.SetParent(transform, false);
            t.localRotation = Quaternion.identity;
            float colorScale = comboCount > ExtraScoreBlueMaxCombo ? ExtraScoreRedScaleMultiplier : 1f;
            t.localScale = authoredScale * colorScale;
            Vector2 center = ResolveCardCenter() + ExtraScoreVfxOffset;
            t.localPosition = new Vector3(center.x, center.y, 0f);
            ResetNestedCanvasRects(go);

            // 数字在特效里两处：Canvas/Numerical（常驻）和 Canvas_Eff/Numerical（进入时闪一下的光效层）
            string number = extraScore.ToString();
            SetExtraScoreNumber(t, "Canvas/Numerical", number);
            SetExtraScoreNumber(t, "Canvas_Eff/Numerical", number);

            ApplyVfxOrder(go, ExtraScoreOrderOffset);
            var animator = go.GetComponent<Animator>();
            if (animator != null) animator.enabled = true;
            go.SetActive(true);
            PlayExtraScoreState(go, ExtraScoreEnterState);

            m_ExtraScoreRoutine = StartCoroutine(RunExtraScoreVfx(go));
        }

        IEnumerator RunExtraScoreVfx(GameObject go)
        {
            yield return new WaitForSeconds(ExtraScoreHoldSeconds);
            PlayExtraScoreState(go, ExtraScoreEndState);
            yield return new WaitForSeconds(Mathf.Max(0f, ExtraScoreEndSeconds - ExtraScoreEndLoopGuard));
            StopExtraScoreVisual(go);

            m_ExtraScoreRoutine = null;
            StopExtraScoreVfx();
        }

        static void StopExtraScoreVisual(GameObject go)
        {
            if (go == null) return;

            var animator = go.GetComponent<Animator>();
            if (animator != null) animator.enabled = false;

            foreach (var ps in go.GetComponentsInChildren<ParticleSystem>(true))
            {
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }

            go.SetActive(false);
        }

        // 特效池把实例放在 UI 之外的缓存根节点下，特效里的 Canvas 在那里是根 Canvas（Overlay），
        // RectTransform 会被改成屏幕中心/屏幕尺寸；挂到卡片下后这些值还留着，文字会偏到屏幕外，要还原成预制体里的居中原值。
        static void ResetNestedCanvasRects(GameObject go)
        {
            foreach (var canvas in go.GetComponentsInChildren<Canvas>(true))
            {
                if (canvas.transform == go.transform || !(canvas.transform is RectTransform rt)) continue;

                rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition3D = Vector3.zero;
                rt.localRotation = Quaternion.identity;
                rt.localScale = Vector3.one;
            }
        }

        static void SetExtraScoreNumber(Transform root, string path, string number)
        {
            var text = root.Find(path)?.GetComponent<TMP_Text>();
            if (text != null) text.text = number;
        }

        static void PlayExtraScoreState(GameObject go, string state)
        {
            var animator = go.GetComponent<Animator>();
            if (animator == null || !animator.isActiveAndEnabled) return;

            animator.Play(state, 0, 0f);
            animator.Update(0f);
        }

        // 卡片正中（卡片本地坐标）。卡片根节点由 GridLayoutGroup 排布时刚实例化那帧尺寸为 0，此时改用 Content 子节点。
        Vector2 ResolveCardCenter()
        {
            var card = (RectTransform)transform;
            Rect rect = card.rect;
            Vector2 center = rect.center;
            if (rect.width <= 1f || rect.height <= 1f)
            {
                if (transform.Find("Content") is RectTransform content)
                {
                    center = (Vector2)content.localPosition + Vector2.Scale(content.rect.center, content.localScale);
                }
            }

            return center;
        }

        void RefreshResidentBgAfterBind()
        {
            if (IsZombieFightPage()) return;
            if (!IsS4FightCardPage())
            {
                StopResidentBgVfx();
                return;
            }

            string suffix = ResolveCardLayoutSuffix();
            RefreshResidentBgVfx(suffix != null ? ResidentBgManPrefix + suffix : null);
        }

        protected void RefreshResidentBgForZombieRole(ZombieModePlayerRole role)
        {
            if (!IsS4FightCardPage())
            {
                StopResidentBgVfx();
                return;
            }

            string suffix = ResolveCardLayoutSuffix();
            if (suffix == null)
            {
                StopResidentBgVfx();
                return;
            }

            string resName = role switch
            {
                ZombieModePlayerRole.SubZombie => ResidentBgLowZombiePrefix + suffix,
                ZombieModePlayerRole.Savior => ResidentBgSaviorPrefix + suffix,
                ZombieModePlayerRole.MotherZombie => ResidentBgMotherPrefix + suffix,
                _ => null,
            };
            RefreshResidentBgVfx(resName);
        }

        void RefreshResidentBgVfx(string resName)
        {
            if (string.IsNullOrEmpty(resName))
            {
                StopResidentBgVfx();
                return;
            }

            if (m_ResidentBgEffectId > 0 && m_ResidentBgResName == resName) return;

            StopResidentBgVfx();
            m_ResidentBgResName = resName;
            int token = ++m_ResidentBgToken;
            m_ResidentBgEffectId = EffectPoolMgr.S.Request(resName, id => OnResidentBgVfxLoaded(id, token));
        }

        void StopResidentBgVfx(bool deferRelease = false)
        {
            ++m_ResidentBgToken;
            m_ResidentBgResName = null;
            if (m_ResidentBgEffectId <= 0) return;

            int id = m_ResidentBgEffectId;
            m_ResidentBgEffectId = 0;
            ReleaseEffect(id, deferRelease);
        }

        void OnResidentBgVfxLoaded(int id, int token)
        {
            if (id <= 0) return;

            var go = EffectPoolMgr.S.GetGameObject(id);
            if (this == null || token != m_ResidentBgToken || !isActiveAndEnabled || go == null)
            {
                if (this != null && m_ResidentBgEffectId == id) m_ResidentBgEffectId = 0;
                EffectPoolMgr.S.Release(id);
                return;
            }

            go.SetActive(false);
            var t = go.transform;
            t.SetParent(transform, false);
            t.localRotation = Quaternion.identity;
            t.localScale = Vector3.one;
            t.localPosition = Vector3.zero;
            if (t is RectTransform rt) rt.anchoredPosition = Vector2.zero;
            ApplyResidentBgOrder(go);
            go.SetActive(true);
        }

        bool IsS4FightCardPage()
        {
            var page = GetComponentInParent<ScoreCardFightPageBase>();
            if (page == null) return false;
            if (page is ScoreCardReviewFightPage) return false;
            if (page is ScoreCardFightPage1v1) return false;
            if (page is ScoreCardFightPageSpeedShooting) return false;
            return true;
        }

        bool IsZombieFightPage()
        {
            var page = GetComponentInParent<ScoreCardFightPageBase>();
            return page is ScoreCardFightPageZombieMode5v5
                || page is ScoreCardFightPageZombieMode10v10
                || page is ScoreCardFightPageZombieMode20v20;
        }

        string ResolveCardLayoutSuffix()
        {
            string name = gameObject.name;
            if (killstreakVfx != null && killstreakVfx.Length > 0 && killstreakVfx[0] != null)
                name += killstreakVfx[0].name;
            if (name.Contains("20v20")) return "20v20";
            if (name.Contains("10v10")) return "10v10";
            if (name.Contains("5v5")) return "5v5";
            return null;
        }

        /// <summary>
        /// 死亡特效：先播一次爆炸（配了 <see cref="deathExplodeVfx"/> 时），爆炸播完回收，卡片同时变灰，紧接着播 Dead 动画，
        /// 播完由 Animator 自动进入 Loop 并停住，直到复活或卡片被禁用。重复调用会从头重播。
        /// skipDeadAnim 为 true（卡片重新启用而玩家仍是死亡状态）时不播爆炸，直接进 Loop。
        /// </summary>
        void PlayDeathVfx(bool skipDeadAnim)
        {
            StopDeathVfx();
            if (!skipDeadAnim) m_DeathStartTime = Time.time;

            if (!skipDeadAnim && deathExplodeVfx != null)
            {
                PlayDeathExplodeVfx();
                return;
            }

            RequestDeathVfx(skipDeadAnim);
        }

        void RequestDeathVfx(bool skipDeadAnim)
        {
            if (deathVfx == null) return;

            Debug.Log($"[PlayerItem] 播放死亡特效 playerId={m_LastPlayerId} skipDeadAnim={skipDeadAnim} cardRect={(transform as RectTransform).rect.size}");
            int token = m_DeathVfxToken;
            var authored = deathVfx.transform;
            m_DeathEffectId = EffectPoolMgr.S.Request(deathVfx.name, id => OnDeathVfxLoaded(id, token, authored, skipDeadAnim));
        }

        void PlayDeathExplodeVfx()
        {
            m_DeathExploding = true;
            int token = m_DeathVfxToken;
            var authored = deathExplodeVfx.transform;
            m_DeathExplodeEffectId = EffectPoolMgr.S.Request(deathExplodeVfx.name, id => OnDeathExplodeVfxLoaded(id, token, authored));
        }

        void OnDeathExplodeVfxLoaded(int id, int token, Transform authored)
        {
            if (this == null) return;
            if (token != m_DeathVfxToken)
            {
                if (id > 0) EffectPoolMgr.S.Release(id);
                return;
            }

            var go = id > 0 ? EffectPoolMgr.S.GetGameObject(id) : null;
            if (go == null)
            {
                if (id > 0) EffectPoolMgr.S.Release(id);
                m_DeathExplodeEffectId = 0;
                FinishDeathExplode();
                return;
            }

            // 爆炸特效按各尺寸卡片单独做好，直接用预制体里的位置和缩放
            var t = go.transform;
            t.SetParent(transform, false);
            t.localPosition = authored.localPosition;
            t.localRotation = authored.localRotation;
            t.localScale = authored.localScale;
            if (t is RectTransform rt && authored is RectTransform authoredRt)
                rt.anchoredPosition = authoredRt.anchoredPosition;
            ApplyDeathVfxOrder(go);
            go.SetActive(true);

            m_DeathExplodeWait = StartCoroutine(WaitDeathExplodeThenPlayDeath(id, token));
        }

        IEnumerator WaitDeathExplodeThenPlayDeath(int id, int token)
        {
            var systems = EffectPoolMgr.S.GetParticleSystemList(id);
            float timeout = DeathExplodeMaxSeconds;
            yield return null;
            while (timeout > 0f && AnyParticleAlive(systems))
            {
                timeout -= Time.deltaTime;
                yield return null;
            }

            m_DeathExplodeWait = null;
            if (token != m_DeathVfxToken) yield break;

            ReleaseDeathExplodeEffect();
            FinishDeathExplode();
        }

        static bool AnyParticleAlive(ParticleSystem[] systems)
        {
            if (systems == null) return false;
            foreach (var ps in systems)
                if (ps && ps.IsAlive(false)) return true;
            return false;
        }

        // 爆炸结束：死亡特效开始播；变灰通常已在爆炸中途执行过
        void FinishDeathExplode()
        {
            m_DeathExploding = false;
            RequestDeathVfx(false);
        }

        void ReleaseDeathExplodeEffect(bool defer = false)
        {
            if (m_DeathExplodeEffectId <= 0) return;
            int id = m_DeathExplodeEffectId;
            m_DeathExplodeEffectId = 0;
            ReleaseEffect(id, defer);
        }

        /// <summary>复活：死亡特效播 Resurrection 动画，播完回收。特效还没加载好或已不在时直接回收。</summary>
        void PlayResurrectionVfx()
        {
            var go = m_DeathEffectId > 0 ? EffectPoolMgr.S.GetGameObject(m_DeathEffectId) : null;
            var animator = go != null && go.activeInHierarchy ? go.GetComponent<Animator>() : null;
            if (animator == null || !isActiveAndEnabled)
            {
                StopDeathVfx();
                return;
            }

            if (m_DeathResurrectWait != null) return;

            m_DeathVfxResurrected = true;
            StopDeathCountdown();
            PlayDeathState(animator, DeathResurrectionState);
            float length = Mathf.Max(animator.GetCurrentAnimatorStateInfo(0).length, 0.1f);
            m_DeathResurrectWait = StartCoroutine(WaitResurrectionThenRelease(length, m_DeathVfxToken));
        }

        IEnumerator WaitResurrectionThenRelease(float seconds, int token)
        {
            yield return new WaitForSeconds(seconds);
            m_DeathResurrectWait = null;
            if (token != m_DeathVfxToken) yield break;

            ReleaseDeathEffect();
        }

        // deferRelease：在 OnDisable 里调用时置 true。特效挂在卡片下，卡片停用过程中 Unity 禁止给子物体 SetParent，
        // 而特效池回收时要把特效挂回缓存根节点，所以推迟到下一帧再回收。
        void StopDeathVfx(bool deferRelease = false)
        {
            ++m_DeathVfxToken;
            StopDeathCountdown();
            if (m_DeathResurrectWait != null)
            {
                StopCoroutine(m_DeathResurrectWait);
                m_DeathResurrectWait = null;
            }

            if (m_DeathExplodeWait != null)
            {
                StopCoroutine(m_DeathExplodeWait);
                m_DeathExplodeWait = null;
            }

            m_DeathExploding = false;
            ReleaseDeathExplodeEffect(deferRelease);
            ReleaseDeathEffect(deferRelease);
        }

        void ReleaseDeathEffect(bool defer = false)
        {
            if (m_DeathEffectId <= 0) return;
            int id = m_DeathEffectId;
            m_DeathEffectId = 0;

            // Resurrection 动画会改光晕的颜色和位置，而 Dead 动画不会还原，播过复活的实例不放回池里复用，直接销毁。
            if (m_DeathVfxResurrected)
            {
                m_DeathVfxResurrected = false;
                var go = EffectPoolMgr.S.GetGameObject(id);
                if (go != null) Destroy(go);
                defer = true;
            }

            ReleaseEffect(id, defer);
        }

        static void ReleaseEffect(int id, bool defer)
        {
            if (!defer)
            {
                EffectPoolMgr.S.Release(id);
                return;
            }

            var go = EffectPoolMgr.S.GetGameObject(id);
            if (go != null) go.SetActive(false);
            ReleaseEffectNextFrame(id).Forget();
        }

        static async UniTaskVoid ReleaseEffectNextFrame(int id)
        {
            await UniTask.NextFrame();
            if (EffectPoolMgr.S != null) EffectPoolMgr.S.Release(id);
        }

        void OnDeathVfxLoaded(int id, int token, Transform authored, bool skipDeadAnim)
        {
            if (this == null) return;
            if (id <= 0) return;

            var go = EffectPoolMgr.S.GetGameObject(id);
            if (token != m_DeathVfxToken || !isActiveAndEnabled || go == null)
            {
                if (m_DeathEffectId == id) m_DeathEffectId = 0;
                EffectPoolMgr.S.Release(id);
                return;
            }

            PlaceDeathVfx(go, authored);
            SetupResurrectionCountdown(go, token);

            var animator = go.GetComponent<Animator>();
            if (animator != null) PlayDeathState(animator, skipDeadAnim ? DeathLoopState : DeathDeadState);
        }

        static void PlayDeathState(Animator animator, string state)
        {
            animator.Play(state, 0, 0f);
            animator.Update(0f);
        }

        // 复活倒计时只在荣耀积分/攻防积分显示，时长取场次数据 reviveCd，从死亡那一刻起算；其他模式或没有 reviveCd 时隐藏。
        void SetupResurrectionCountdown(GameObject go, int token)
        {
            float reviveCd = ResolveReviveCd();
            bool show = reviveCd > 0f;
            Debug.Log($"[PlayerItem] 复活倒计时 playerId={m_LastPlayerId} mode={ScoreCardRuntime.ScoreCardModeRegistry.Current.modeType} " +
                      $"reviveCd={reviveCd} 显示={show}");

            var numberTf = go.transform.Find(DeathCountdownNumberName);
            var textTf = go.transform.Find(DeathCountdownTextName);
            if (numberTf != null) numberTf.gameObject.SetActive(show);
            if (textTf != null) textTf.gameObject.SetActive(show);
            if (!show || numberTf == null) return;

            var number = numberTf.GetComponent<TMP_Text>();
            if (number == null) return;

            m_DeathCountdown = StartCoroutine(RunDeathCountdown(number, reviveCd, token));
        }

        static float ResolveReviveCd()
        {
            string mode = ScoreCardRuntime.ScoreCardModeRegistry.Current.modeType;
            if (mode != ScoreCardGameMode.Score && mode != ScoreCardGameMode.Defense) return 0f;

            var match = ScoreCardCommon.ScoreCardScreenHelper.SharedMatchData;
            return match != null ? match.reviveCd : 0f;
        }

        IEnumerator RunDeathCountdown(TMP_Text number, float reviveCd, int token)
        {
            while (number != null && token == m_DeathVfxToken)
            {
                float remaining = Mathf.Max(0f, reviveCd - (Time.time - m_DeathStartTime));
                number.text = remaining.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "s";
                if (remaining <= 0f) break;
                yield return null;
            }

            m_DeathCountdown = null;
        }

        void StopDeathCountdown()
        {
            if (m_DeathCountdown == null) return;
            StopCoroutine(m_DeathCountdown);
            m_DeathCountdown = null;
        }

        void PlaceDeathVfx(GameObject go, Transform authored)
        {
            var t = go.transform;
            t.SetParent(transform, false);
            t.localPosition = authored.localPosition;
            t.localRotation = authored.localRotation;

            var scale = authored.localScale;
            Vector2 anchored = authored is RectTransform authoredRt ? authoredRt.anchoredPosition : Vector2.zero;
            bool fitted = TryFitDeathVfxToCard(authored, ref scale, ref anchored);

            t.localScale = Vector3.Scale(scale, deathVfxScale);
            if (t is RectTransform rt)
                rt.anchoredPosition = anchored + deathVfxOffset;
            Debug.Log($"[PlayerItem] 死亡特效摆放 playerId={m_LastPlayerId} 适配={(fitted ? "成功" : "失败(用预制体原值)")} " +
                      $"scale={t.localScale} anchored={(t as RectTransform)?.anchoredPosition} cardRect={(transform as RectTransform).rect.size}");
            ApplyDeathVfxOrder(go);
            go.SetActive(true);
        }

        // 死亡特效是按一张卡的尺寸做的：以特效里的 Cyber 面片（1 单位的 Quad，缩放即尺寸，中心即卡片中心）作为卡片参照，
        // 把整个特效拉伸并平移到当前卡片大小、中心对齐。5v5 / 10v10 / 20v20 卡片宽度不同，共用一个特效预制体靠这里适配。
        // 卡片根节点由 GridLayoutGroup 排布时，刚实例化的那一帧尺寸还是 0，这时改用 Content 子节点（固定尺寸）作为卡片范围。
        // 找不到 Cyber 或卡片尺寸都算不出来时保持预制体原值。
        bool TryFitDeathVfxToCard(Transform authored, ref Vector3 scale, ref Vector2 anchored)
        {
            var reference = authored.Find("Cyber") as RectTransform;
            var card = transform as RectTransform;
            if (reference == null || card == null) return false;

            Vector2 refSize = reference.localScale;
            Vector2 refCenter = reference.anchoredPosition;
            if (refSize.x <= 0f || refSize.y <= 0f) return false;

            Rect rect = card.rect;
            Vector2 center = rect.center;
            if (rect.width <= 1f || rect.height <= 1f)
            {
                var content = transform.Find("Content") as RectTransform;
                if (content == null) return false;

                rect = content.rect;
                if (rect.width <= 1f || rect.height <= 1f) return false;
                center = (Vector2)content.localPosition + Vector2.Scale(rect.center, content.localScale);
                rect.size = Vector2.Scale(rect.size, content.localScale);
            }

            float sx = rect.width / refSize.x;
            float sy = rect.height / refSize.y;
            scale = new Vector3(sx, sy, Mathf.Min(sx, sy));
            anchored = center - new Vector2(refCenter.x * sx, refCenter.y * sy);
            return true;
        }

        // 粒子/网格 Renderer 和特效根 Canvas 都按「卡片基础层级 + 偏移 + 预制体原始层级」设置，保持预制体里的相对前后关系。
        void ApplyDeathVfxOrder(GameObject go) => ApplyVfxOrder(go, deathVfxSortingOffset);

        void ApplyVfxOrder(GameObject go, int sortingOffset)
        {
            if (go == null || m_LastCanvasBaseOrder < 0) return;

            int baseOrder = m_LastCanvasBaseOrder + sortingOffset;
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
            {
                if (!s_AuthoredSortingOrders.TryGetValue(r, out int authored))
                {
                    authored = r.sortingOrder;
                    s_AuthoredSortingOrders[r] = authored;
                }

                r.sortingOrder = baseOrder + authored;
            }

            foreach (var canvas in go.GetComponentsInChildren<Canvas>(true))
            {
                if (!s_AuthoredCanvasOrders.TryGetValue(canvas, out int authored))
                {
                    authored = canvas.sortingOrder;
                    s_AuthoredCanvasOrders[canvas] = authored;
                }

                canvas.overrideSorting = true;
                canvas.sortingOrder = baseOrder + authored;
            }
        }

        void OnKillstreakVfxLoaded(int id, int token, Transform authored)
        {
            if (id <= 0) return;

            var go = EffectPoolMgr.S.GetGameObject(id);
            if (this == null || token != m_KillstreakToken || !isActiveAndEnabled || go == null)
            {
                if (this != null && m_KillstreakEffectId == id) m_KillstreakEffectId = 0;
                EffectPoolMgr.S.Release(id);
                return;
            }

            var t = go.transform;
            t.SetParent(transform, false);
            t.localPosition = authored.localPosition;
            t.localRotation = authored.localRotation;
            t.localScale = Vector3.Scale(authored.localScale, killstreakVfxScale);
            if (t is RectTransform rt && authored is RectTransform authoredRt)
                rt.anchoredPosition = authoredRt.anchoredPosition + killstreakVfxOffset;
            ApplyKillstreakVfxOrder(go);
            go.SetActive(true);

            m_KillstreakFade = StartCoroutine(FadeOutKillstreakVfx(id));
        }

        // 常驻底图压在卡片自带的身份切换特效（生化）、血条、护甲/buff 等之上：
        // 取卡片里其余渲染器（不含 +100 以上的浮层）的最高层级，从它之上按预制体里的相对顺序递增排。关闭的渲染器不占层级。
        void ApplyResidentBgOrder(GameObject go)
        {
            if (go == null || m_LastCanvasBaseOrder < 0) return;

            var own = new HashSet<Renderer>(go.GetComponentsInChildren<Renderer>(true));
            int ceiling = m_LastCanvasBaseOrder + ResidentBgOverlayCeilingOffset;
            int floor = m_LastCanvasBaseOrder;
            foreach (var r in GetComponentsInChildren<Renderer>(true))
            {
                if (own.Contains(r) || r.sortingOrder >= ceiling) continue;
                floor = Mathf.Max(floor, r.sortingOrder);
            }

            var visible = new List<Renderer>();
            foreach (var r in own)
            {
                if (!s_AuthoredSortingOrders.TryGetValue(r, out int authored))
                {
                    authored = r.sortingOrder;
                    s_AuthoredSortingOrders[r] = authored;
                }

                r.sortingOrder = authored;
                if (r.enabled) visible.Add(r);
            }

            int top = EffectUtility.SetEffectOrderByRendererList(floor, visible, true);
            if (top >= m_LastCanvasBaseOrder + ResidentBgUpperCanvasOffset)
                Debug.LogWarning($"[PlayerItem] 常驻底图 {go.name} 层级到了 {top}，不低于 upperCanvas（{m_LastCanvasBaseOrder + ResidentBgUpperCanvasOffset}），会盖住卡片名字/编号");
        }

        void ApplyKillstreakVfxOrder(GameObject go)
        {
            if (m_LastCanvasBaseOrder < 0) return;

            var lower = new List<Renderer>();
            var upper = new List<Renderer>();
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
            {
                if (!s_AuthoredSortingOrders.TryGetValue(r, out int authored))
                {
                    authored = r.sortingOrder;
                    s_AuthoredSortingOrders[r] = authored;
                }

                r.sortingOrder = authored;
                (authored >= KillstreakVfxUpperAuthoredOrder ? upper : lower).Add(r);
            }

            EffectUtility.SetEffectOrderByRendererList(m_LastCanvasBaseOrder, lower, false);
            EffectUtility.SetEffectOrderByRendererList(m_LastCanvasBaseOrder + KillstreakVfxUpperOrderOffset, upper, true);
        }

        // 特效材质的 Animator 一直在写材质参数，所以淡出改粒子顶点色的 alpha
        IEnumerator FadeOutKillstreakVfx(int id)
        {
            yield return new WaitForSeconds(KillstreakVfxHoldSeconds);

            var systems = EffectPoolMgr.S.GetParticleSystemList(id);
            if (systems != null)
            {
                foreach (var ps in systems)
                    if (ps) ps.Stop(false, ParticleSystemStopBehavior.StopEmitting);

                float prev = 1f;
                for (float t = 0f; t < KillstreakVfxFadeSeconds; )
                {
                    yield return null;
                    t += Time.deltaTime;
                    float k = 1f - Mathf.Clamp01(t / KillstreakVfxFadeSeconds);
                    ScaleParticleAlpha(systems, k / prev);
                    prev = Mathf.Max(k, 0.0001f);
                }
            }

            m_KillstreakFade = null;
            StopKillstreakVfx();
        }

        static void ScaleParticleAlpha(ParticleSystem[] systems, float ratio)
        {
            foreach (var ps in systems)
            {
                if (!ps || ps.particleCount == 0) continue;

                if (s_ParticleBuffer.Length < ps.particleCount)
                    s_ParticleBuffer = new ParticleSystem.Particle[ps.particleCount];

                int count = ps.GetParticles(s_ParticleBuffer);
                for (int i = 0; i < count; i++)
                {
                    Color32 c = s_ParticleBuffer[i].startColor;
                    c.a = (byte)Mathf.Clamp(Mathf.RoundToInt(c.a * ratio), 0, 255);
                    s_ParticleBuffer[i].startColor = c;
                }
                ps.SetParticles(s_ParticleBuffer, count);
            }
        }
    }
}
