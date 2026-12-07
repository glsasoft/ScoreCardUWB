using System.Collections;
using System.Collections.Generic;
using DG.Tweening;
using LetsPiu;
using LetsPiu.Base;
using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.UI;
using LetsPiu.UI.ScoreCardRuntime;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LetsPiu.UI.ScoreCardCommon
{
    /// <summary>
    /// 歼灭模式「中央战斗页」顶部对比条基类：红蓝「剩余x人」+ 淘汰数 + 倒计时 + 对比特效。
    /// 进度条按各队「存活人数 / 本队人数」独立填充；特效按剩余存活人数对比驱动，与积分模式完全解耦。
    /// </summary>
    public abstract class AnnihilationModeFightTopbarBase : ScoreCardTopBarBase
    {
        const float FillGrowDurationSeconds = 0.5f;

        protected const string RedTeamType = "0";
        protected const string BlueTeamType = "1";
        protected virtual string CountdownSeparator => ":";

        [Header("剩余人数（RedFill/RedRemainBg/RedTeamRemain 等）")]
        [SerializeField] protected TMP_Text redRemainText;
        [SerializeField] protected TMP_Text blueRemainText;

        [Header("淘汰数（TopCanvas/RedTeamKills 等，纯数字）")]
        [SerializeField] protected TMP_Text redKillText;
        [SerializeField] protected TMP_Text blueKillText;

        [Header("剩余人数进度条")]
        [SerializeField] protected Image redFillImage;
        [SerializeField] protected Image blueFillImage;

        [Header("顶部 Canvas 层级")]
        [SerializeField] protected Canvas fillCanvas;
        [SerializeField] protected Canvas topCanvas;

        [Header("对比特效")]
        [SerializeField] protected GameObject redScoreLvUpEffect;
        [SerializeField] protected GameObject blueScoreLvUpEffect;
        [SerializeField] protected GameObject redKillBgEffect;
        [SerializeField] protected GameObject blueKillBgEffect;
        [SerializeField] protected GameObject redFillBgEffect;
        [SerializeField] protected GameObject blueFillBgEffect;
        [SerializeField] protected GameObject redFillFlickerEffect;
        [SerializeField] protected GameObject blueFillFlickerEffect;

        [Header("Fill Renderer")]
        [SerializeField] protected Renderer redFillRenderer;
        [SerializeField] protected Renderer blueFillRenderer;

        [Header("倒计时")]
        [SerializeField] protected TMP_Text timeText;

        bool m_OrderApplied;
        int m_RedTeamSize;
        int m_BlueTeamSize;
        int m_LastRedAlive = -1;
        int m_LastBlueAlive = -1;

        MaterialPropertyBlock m_MaterialPropertyBlock;
        int m_FillPropertyID;

        protected virtual void Awake()
        {
            ResolveEffectReferences();

            m_MaterialPropertyBlock = new MaterialPropertyBlock();
            m_FillPropertyID = Shader.PropertyToID("_Mask02_ST");
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            m_OrderApplied = false;
            EventManager.Instance.AddEvent(EventMsg.OnPageCanvasOrderChanged, OnCanvasOrderChanged);
            ApplyCanvasOrder();

            Animator animator = GetComponent<Animator>();
            if (animator) animator.enabled = true;

            StartCoroutine(Delay());
            IEnumerator Delay()
            {
                yield return new WaitForSeconds(1.25f);
                redScoreLvUpEffect.SafeSetActive(false);
                redScoreLvUpEffect.SafeSetActive(true);
                blueScoreLvUpEffect.SafeSetActive(false);
                blueScoreLvUpEffect.SafeSetActive(true);
                yield return new WaitForSeconds(0.1f);
                if (animator) animator.enabled = false;
                if (redKillText) redKillText.transform.parent.GetComponent<Image>().enabled = false;
                if (blueKillText) blueKillText.transform.parent.GetComponent<Image>().enabled = false;
                if (redFillImage) redFillImage.color = Color.clear;
                if (blueFillImage) blueFillImage.color = Color.clear;
                redKillBgEffect.SafeSetActive(true);
                redFillBgEffect.SafeSetActive(true);
                blueKillBgEffect.SafeSetActive(true);
                blueFillBgEffect.SafeSetActive(true);
            }
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            EventManager.Instance.RemoveEvent(EventMsg.OnPageCanvasOrderChanged, OnCanvasOrderChanged);

            StopAllCoroutines();
            if (redKillText) redKillText.transform.parent.GetComponent<Image>().enabled = true;
            if (blueKillText) blueKillText.transform.parent.GetComponent<Image>().enabled = true;
            if (redFillImage)
            {
                redFillImage.DOKill();
                redFillImage.color = Color.white;
            }
            if (blueFillImage)
            {
                blueFillImage.DOKill();
                blueFillImage.color = Color.white;
            }
            redScoreLvUpEffect.SafeSetActive(false);
            blueScoreLvUpEffect.SafeSetActive(false);
            redKillBgEffect.SafeSetActive(false);
            redFillBgEffect.SafeSetActive(false);
            redFillFlickerEffect.SafeSetActive(false);
            blueKillBgEffect.SafeSetActive(false);
            blueFillBgEffect.SafeSetActive(false);
            blueFillFlickerEffect.SafeSetActive(false);

            m_LastRedAlive = -1;
            m_LastBlueAlive = -1;
        }

        void OnCanvasOrderChanged()
        {
            m_OrderApplied = false;
            ApplyCanvasOrder();
        }

        protected virtual void Start()
        {
            ApplyCanvasOrder();
        }

        void ApplyCanvasOrder()
        {
            if (m_OrderApplied) return;

            int baseOrder = ResolveOverlaySortingOrder();
            if (baseOrder <= 0 && ResolvePanelCanvas() == null)
                return;

            m_OrderApplied = true;
            var renderers = new List<Renderer>();
            int order1 = EffectUtility.SetEffectOrder(redKillBgEffect, baseOrder, renderers);
            int order2 = EffectUtility.SetEffectOrder(blueKillBgEffect, baseOrder, renderers);
            int order3 = EffectUtility.SetEffectOrder(redFillBgEffect, baseOrder, renderers);
            int order4 = EffectUtility.SetEffectOrder(blueFillBgEffect, baseOrder, renderers);
            baseOrder = Mathf.Max(order1, order2, order3, order4);
            if (fillCanvas != null) fillCanvas.sortingOrder = ++baseOrder;
            int order5 = EffectUtility.SetEffectOrder(redFillFlickerEffect, baseOrder, renderers);
            int order6 = EffectUtility.SetEffectOrder(blueFillFlickerEffect, baseOrder, renderers);
            baseOrder = Mathf.Max(order5, order6);
            if (topCanvas != null) topCanvas.sortingOrder = ++baseOrder;
            int order7 = EffectUtility.SetEffectOrder(redScoreLvUpEffect, baseOrder, renderers);
            int order8 = EffectUtility.SetEffectOrder(blueScoreLvUpEffect, baseOrder, renderers);
            MaxEffectOrder = Mathf.Max(order7, order8);
        }

        Canvas ResolvePanelCanvas()
        {
            var panel = GetComponentInParent<AbstractPanel>();
            if (panel != null)
            {
                return panel.GetComponent<Canvas>();
            }

            return null;
        }

        public override void ApplyMatchData(ScoreCardMatchData matchData)
        {
            if (matchData == null) return;

            matchData.SyncTeamListAliases();
            var red = ResolveTeamPlayers(matchData, RedTeamType, matchData.redTeamList);
            var blue = ResolveTeamPlayers(matchData, BlueTeamType, matchData.blueTeamList);

            m_RedTeamSize = red.Count;
            m_BlueTeamSize = blue.Count;

            // S6 回顾：只缓存满员人数供进度条比例；存活/击杀由 ApplyTopScore 从开场值推进。
            if (IsReviewPlayback) return;

            Refresh(
                ScoreCardSurvivalUtil.CountSurvivors(red),
                ScoreCardSurvivalUtil.CountSurvivors(blue),
                SumKills(red),
                SumKills(blue),
                m_RedTeamSize,
                m_BlueTeamSize);

            if (timeText != null)
            {
                ScoreCardMatchCountdown.Attach(gameObject, timeText, matchData, CountdownSeparator);
            }
        }

        public override void ApplyTopScore(ScoreCardTopScore data)
        {
            EnsureTeamSizesFromHub();
            Refresh(
                data.redTop,
                data.blueTop,
                data.redKills,
                data.blueKills,
                m_RedTeamSize,
                m_BlueTeamSize);
        }

        public override void ApplyReviewTimelineTime(int displaySeconds)
        {
            if (timeText == null) return;

            ScoreCardMatchCountdown.Detach(gameObject);

            int min = displaySeconds / 60;
            int sec = displaySeconds % 60;
            timeText.text = $"{min:D2}{CountdownSeparator}{sec:D2}";
        }

        void EnsureTeamSizesFromHub()
        {
            if (m_RedTeamSize > 0 && m_BlueTeamSize > 0) return;

            var matchData = ScoreCardMatchDataHub.Current;
            if (matchData == null) return;

            matchData.SyncTeamListAliases();
            var red = ResolveTeamPlayers(matchData, RedTeamType, matchData.redTeamList);
            var blue = ResolveTeamPlayers(matchData, BlueTeamType, matchData.blueTeamList);
            m_RedTeamSize = red.Count;
            m_BlueTeamSize = blue.Count;
        }

        protected void Refresh(
            int redAlive,
            int blueAlive,
            int redKills,
            int blueKills,
            int redTeamSize,
            int blueTeamSize)
        {
            if (redRemainText) redRemainText.text = $"剩余{redAlive}人";
            if (blueRemainText) blueRemainText.text = $"剩余{blueAlive}人";
            if (redKillText) redKillText.text = redKills.ToString();
            if (blueKillText) blueKillText.text = blueKills.ToString();

            //AnnihilationModeTopbarFillUtil.Apply(
            //    redFillImage,
            //    blueFillImage,
            //    redAlive,
            //    blueAlive,
            //    redTeamSize,
            //    blueTeamSize);

            if (redAlive != m_LastRedAlive && redFillImage)
            {
                redFillImage.DOKill();
                float redRatio = AnnihilationModeTopbarFillUtil.TeamSurvivalRatio(redAlive, redTeamSize);

                if (m_LastRedAlive != -1)
                {
                    redFillFlickerEffect.SafeSetActive(true);
                    float totalWidth = redFillImage.rectTransform.rect.width;
                    redFillImage.DOFillAmount(redRatio, FillGrowDurationSeconds).SetEase(Ease.OutQuad).OnUpdate(() =>
                    {
                        if (redFillRenderer)
                        {
                            redFillRenderer.GetPropertyBlock(m_MaterialPropertyBlock);
                            m_MaterialPropertyBlock.SetVector(m_FillPropertyID, new Vector4(100, 1, redFillImage.fillAmount * -100, 0));
                            redFillRenderer.SetPropertyBlock(m_MaterialPropertyBlock);
                        }
                        if (redFillFlickerEffect)
                        {
                            float deltaWidth = totalWidth * Mathf.Abs(redFillImage.fillAmount - redRatio);
                            redFillFlickerEffect.transform.localScale = new Vector3(deltaWidth / 130, 1, 1);
                        }
                    }).OnComplete(() => redFillFlickerEffect.SafeSetActive(false));
                }
                else
                {
                    redFillImage.fillAmount = redRatio;
                    if (redFillRenderer)
                    {
                        redFillRenderer.GetPropertyBlock(m_MaterialPropertyBlock);
                        m_MaterialPropertyBlock.SetVector(m_FillPropertyID, new Vector4(100, 1, redRatio * -100, 0));
                        redFillRenderer.SetPropertyBlock(m_MaterialPropertyBlock);
                    }
                    redFillFlickerEffect.SafeSetActive(false);
                }
            }

            if (blueAlive != m_LastBlueAlive && blueFillImage)
            {
                blueFillImage.DOKill();
                float blueRatio = AnnihilationModeTopbarFillUtil.TeamSurvivalRatio(blueAlive, blueTeamSize);

                if (m_LastBlueAlive != -1)
                {
                    blueFillFlickerEffect.SafeSetActive(true);
                    float totalWidth = blueFillImage.rectTransform.rect.width;
                    blueFillImage.DOFillAmount(blueRatio, FillGrowDurationSeconds).SetEase(Ease.OutQuad).OnUpdate(() =>
                    {
                        if (blueFillRenderer)
                        {
                            blueFillRenderer.GetPropertyBlock(m_MaterialPropertyBlock);
                            m_MaterialPropertyBlock.SetVector(m_FillPropertyID, new Vector4(100, 1, blueFillImage.fillAmount * -100, 0));
                            blueFillRenderer.SetPropertyBlock(m_MaterialPropertyBlock);
                        }
                        if (blueFillFlickerEffect)
                        {
                            float deltaWidth = totalWidth * Mathf.Abs(blueFillImage.fillAmount - blueRatio);
                            blueFillFlickerEffect.transform.localScale = new Vector3(deltaWidth / 130, 1, 1);
                        }
                    }).OnComplete(() => blueFillFlickerEffect.SafeSetActive(false));
                }
                else
                {
                    blueFillImage.fillAmount = blueRatio;
                    if (blueFillRenderer)
                    {
                        blueFillRenderer.GetPropertyBlock(m_MaterialPropertyBlock);
                        m_MaterialPropertyBlock.SetVector(m_FillPropertyID, new Vector4(100, 1, blueRatio * -100, 0));
                        blueFillRenderer.SetPropertyBlock(m_MaterialPropertyBlock);
                    }
                    blueFillFlickerEffect.SafeSetActive(false);
                }
            }

            m_LastRedAlive = redAlive;
            m_LastBlueAlive = blueAlive;
        }

        void ResolveEffectReferences()
        {
            ResolveEffectRef(ref redScoreLvUpEffect, "VFX_FightingScreen_Lvlup_Red");
            ResolveEffectRef(ref blueScoreLvUpEffect, "VFX_FightingScreen_Lvlup");
            ResolveEffectRef(ref redKillBgEffect, "VFX_RedTeamKills_01");
            ResolveEffectRef(ref redFillBgEffect, "VFX_RedFill");
            ResolveEffectRef(ref blueKillBgEffect, "VFX_BlueTeamKills_01");
            ResolveEffectRef(ref blueFillBgEffect, "VFX_BlueFill");
        }

        void ResolveEffectRef(ref GameObject field, string expectedName)
        {
            if (string.IsNullOrEmpty(expectedName)) return;
            if (field != null && field.name == expectedName) return;

            Transform found = transform.Find(expectedName);
            if (found == null) found = transform.Find("FillBg/" + expectedName);

            if (found != null)
            {
                field = found.gameObject;
            }
        }

        protected static int SumKills(List<ScoreCardPlayer> players)
        {
            if (players == null) return 0;

            int sum = 0;
            for (int i = 0; i < players.Count; i++)
            {
                if (players[i] != null) sum += players[i].killNum;
            }

            return sum;
        }

        protected static List<ScoreCardPlayer> ResolveTeamPlayers(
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
