using System.Collections;
using System.Collections.Generic;
using DG.Tweening;
using LetsPiu.Base;
using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.Main.Common.Scripts;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LetsPiu.UI
{
    public class ScoreCardKillItem : MonoBehaviour
    {
        public Image blueKillBg;
        public Image redKillBg;
        public Image blueHighlightBg;
        public Image redHighlightBg;
        public Image killerHeadIcon;
        public Image killerHeadFrame;
        public GameObject killerHeadFrameEffect;
        public TMP_Text killerNameText;
        public Image deathHeadIcon;
        public Image deathHeadFrame;
        public GameObject deathHeadFrameEffect;
        public TMP_Text deathNameText;
        public TMP_Text highlightText;
        public GameObject iconObj;
        public GameObject deathObj;
        public DOTweenAnimation tween;

        public IScoreCardKillItemHost Host { get; set; }
        public ScoreCardPlayer m_Killer { get; private set; }
        public KillItemKind Kind { get; private set; }

        public enum KillItemKind
        {
            Kill,
            Revive,
            TowerKill,
        }

        const string RedTeamType = "0";
        const string BlueTeamType = "1";

        string m_KillerHeadUrl;
        string m_DeathHeadUrl;
        Coroutine hideCoroutine;
        bool executeHide;
        bool m_IsSetEffectOrder;
        int m_LastCanvasBaseOrder = -1;
        float m_AutoHideDelay = 3f;

        public void ShowKillInfo(ScoreCardPlayer killer, ScoreCardPlayer death, int canvasBaseOrder, bool autoHide = true, float autoHideDelay = 3f)
        {
            SetEffectOrder(canvasBaseOrder);
            m_Killer = killer;
            Kind = KillItemKind.Kill;
            m_AutoHideDelay = autoHideDelay;
            if (killer == null || death == null) return;

            blueKillBg.SafeSetActive(killer.teamType == BlueTeamType);
            redKillBg.SafeSetActive(killer.teamType == RedTeamType);
            blueHighlightBg.SafeSetActive(false);
            redHighlightBg.SafeSetActive(false);
            highlightText.SafeSetActive(false);
            iconObj.SafeSetActive(true);
            deathObj.SafeSetActive(true);
            if (killerNameText)
                killerNameText.text = string.IsNullOrEmpty(killer.customerName) ? $"玩家{killer.id}" : killer.customerName;

            ApplyKillerHead(killer);
            ApplyDeathInfo(death);

            if (killerHeadFrameEffect)
                killerHeadFrameEffect.transform.GetChild(0).SafeSetActive(!string.IsNullOrEmpty(killer.customerId));

            PlayEntryAnimation();
            StopAutoHide();
            if (autoHide)
                hideCoroutine = StartCoroutine(DelayHide());
        }

        public void ShowTowerKillInfo(ScoreCardPlayer towerKiller, ScoreCardPlayer death, int canvasBaseOrder, bool autoHide = true, float autoHideDelay = 3f)
        {
            SetEffectOrder(canvasBaseOrder);
            m_Killer = towerKiller;
            Kind = KillItemKind.TowerKill;
            m_AutoHideDelay = autoHideDelay;
            if (towerKiller == null || death == null) return;

            blueKillBg.SafeSetActive(towerKiller.teamType == BlueTeamType);
            redKillBg.SafeSetActive(towerKiller.teamType == RedTeamType);
            blueHighlightBg.SafeSetActive(false);
            redHighlightBg.SafeSetActive(false);
            highlightText.SafeSetActive(false);
            iconObj.SafeSetActive(true);
            deathObj.SafeSetActive(true);
            if (killerNameText) killerNameText.text = towerKiller.customerName;

            ApplyDeathInfo(death);
            PlayEntryAnimation();
            StopAutoHide();
            if (autoHide)
                hideCoroutine = StartCoroutine(DelayHide());
        }

        public void ShowHighlightInfo(ScoreCardPlayer killer, int comboCount, int canvasBaseOrder, bool autoHide = true, float autoHideDelay = 3f)
        {
            SetEffectOrder(canvasBaseOrder);
            m_Killer = killer;
            Kind = KillItemKind.Kill;
            m_AutoHideDelay = autoHideDelay;
            if (killer == null) return;

            blueKillBg.SafeSetActive(false);
            redKillBg.SafeSetActive(false);
            blueHighlightBg.SafeSetActive(killer.teamType == BlueTeamType);
            redHighlightBg.SafeSetActive(killer.teamType == RedTeamType);
            highlightText.SafeSetActive(true);
            iconObj.SafeSetActive(false);
            deathObj.SafeSetActive(false);
            if (killerNameText)
                killerNameText.text = string.IsNullOrEmpty(killer.customerName) ? $"玩家{killer.id}" : killer.customerName;
            if (highlightText) highlightText.text = $"完成  {GetKillChineseName(comboCount)}";

            ApplyKillerHead(killer);
            if (killerHeadFrameEffect)
                killerHeadFrameEffect.transform.GetChild(0).SafeSetActive(!string.IsNullOrEmpty(killer.customerId));

            PlayEntryAnimation();
            StopAutoHide();
            if (autoHide)
                hideCoroutine = StartCoroutine(DelayHide());
        }

        public void ShowReviveInfo(ScoreCardPlayer player, int canvasBaseOrder, bool autoHide = true, float autoHideDelay = 3f)
        {
            SetEffectOrder(canvasBaseOrder);
            m_Killer = player;
            Kind = KillItemKind.Revive;
            m_AutoHideDelay = autoHideDelay;
            if (player == null) return;

            blueKillBg.SafeSetActive(player.teamType == BlueTeamType);
            redKillBg.SafeSetActive(player.teamType == RedTeamType);
            if (killerNameText)
                killerNameText.text = string.IsNullOrEmpty(player.customerName) ? $"玩家{player.id}" : player.customerName;

            ApplyKillerHead(player);
            if (killerHeadFrameEffect)
                killerHeadFrameEffect.transform.GetChild(0).SafeSetActive(!string.IsNullOrEmpty(player.customerId));

            PlayEntryAnimation();
            StopAutoHide();
            if (autoHide)
                hideCoroutine = StartCoroutine(DelayHide());
        }

        void ApplyKillerHead(ScoreCardPlayer killer)
        {
            if (killerHeadIcon && !string.IsNullOrEmpty(killer.wxHeadImgUrl))
            {
                m_KillerHeadUrl = killer.wxHeadImgUrl;
                WebImageLoader.Instance.LoadSquareSprite(killer.wxHeadImgUrl, sprite =>
                {
                    if (sprite == null || m_KillerHeadUrl != killer.wxHeadImgUrl) return;
                    killerHeadIcon.overrideSprite = sprite;
                    var def = killerHeadIcon.transform.parent != null
                        ? killerHeadIcon.transform.parent.Find("KillerHeadIconDefault")
                        : null;
                    def.SafeSetActive(false);
                });
            }
            else
            {
                m_KillerHeadUrl = null;
                if (killerHeadIcon)
                {
                    killerHeadIcon.overrideSprite = null;
                    var def = killerHeadIcon.transform.parent != null
                        ? killerHeadIcon.transform.parent.Find("KillerHeadIconDefault")
                        : null;
                    def.SafeSetActive(true);
                }
            }
        }

        void ApplyDeathInfo(ScoreCardPlayer death)
        {
            if (deathNameText)
                deathNameText.text = string.IsNullOrEmpty(death.customerName) ? $"玩家{death.id}" : death.customerName;

            if (deathHeadIcon && !string.IsNullOrEmpty(death.wxHeadImgUrl))
            {
                m_DeathHeadUrl = death.wxHeadImgUrl;
                WebImageLoader.Instance.LoadSquareSprite(death.wxHeadImgUrl, sprite =>
                {
                    if (sprite == null || m_DeathHeadUrl != death.wxHeadImgUrl) return;
                    deathHeadIcon.overrideSprite = sprite;
                    var def = deathHeadIcon.transform.parent != null
                        ? deathHeadIcon.transform.parent.Find("DeathHeadIconDefault")
                        : null;
                    def.SafeSetActive(false);
                });
            }
            else
            {
                m_DeathHeadUrl = null;
                if (deathHeadIcon)
                {
                    deathHeadIcon.overrideSprite = null;
                    var def = deathHeadIcon.transform.parent != null
                        ? deathHeadIcon.transform.parent.Find("DeathHeadIconDefault")
                        : null;
                    def.SafeSetActive(true);
                }
            }

            if (deathHeadFrameEffect)
                deathHeadFrameEffect.transform.GetChild(0).SafeSetActive(!string.IsNullOrEmpty(death.customerId));
        }

        public void StopAutoHide()
        {
            if (hideCoroutine != null)
            {
                StopCoroutine(hideCoroutine);
                hideCoroutine = null;
            }
        }

        static string GetKillChineseName(int num)
        {
            switch (num)
            {
                case 1: return "首杀";
                case 2: return "二连杀";
                case 3: return "三连杀";
                case 4: return "四连杀";
                case 5: return "五连杀";
                case 6: return "六连杀";
                case 7: return "七连杀";
                case 8: return "八连杀";
                case 9: return "九连杀";
                case 10: return "十连杀";
                default:
                    return num >= 11 ? "超神连杀" : $"{num}连杀";
            }
        }

        IEnumerator DelayHide()
        {
            executeHide = false;
            yield return new WaitForSeconds(m_AutoHideDelay);
            executeHide = true;
            if (tween != null)
                tween.DORestart();
            PlayHeadFrameEffectAnimation(false);
            hideCoroutine = null;
            if (Host != null && tween != null)
                Host.OnItemHideStart(this, tween.duration);
        }

        void PlayEntryAnimation()
        {
            executeHide = false;
            if (tween != null)
            {
                tween.DOComplete();
                tween.DOPlayBackwards();
            }
            PlayHeadFrameEffectAnimation(true);
        }

        void PlayHeadFrameEffectAnimation(bool playForward, float normalizedTime = 0)
        {
            PlayFrameAnim(killerHeadFrameEffect, playForward, normalizedTime);
            PlayFrameAnim(deathHeadFrameEffect, playForward, normalizedTime);
        }

        static void PlayFrameAnim(GameObject effect, bool playForward, float normalizedTime)
        {
            if (effect == null || !effect.activeInHierarchy) return;
            var animator = effect.GetComponent<Animator>();
            if (animator == null) return;
            if (playForward)
                animator.Play("VFX_Icon_ProfileFrame_02_Start", -1, normalizedTime);
            else
                animator.Play("VFX_Icon_ProfileFrame_02_Start_FadeOut", -1, normalizedTime);
        }

        public void HideImmediately()
        {
            if (!executeHide)
            {
                StopAutoHide();
                executeHide = true;
                if (tween != null)
                    tween.DORestart();
                PlayHeadFrameEffectAnimation(false);
                if (Host != null && tween != null)
                    Host.OnItemHideStart(this, tween.duration);
                else if (Host != null)
                    Host.OnItemHideEnd(this);
            }
            else if (tween != null && tween.tween != null)
            {
                PlayHeadFrameEffectAnimation(false, (float)(tween.tween.position / tween.duration));
            }
        }

        public void OnTweenComplete()
        {
            if (Host != null && executeHide)
                Host.OnItemHideEnd(this);
        }

        void OnDisable()
        {
            StopAutoHide();
        }

        void SetEffectOrder(int baseOrder)
        {
            if (baseOrder < 0) return;
            if (m_IsSetEffectOrder && baseOrder == m_LastCanvasBaseOrder) return;

            var renderers = new List<Renderer>();
            EffectUtility.SetEffectOrder(killerHeadFrameEffect, baseOrder, renderers, null);
            EffectUtility.SetEffectOrder(deathHeadFrameEffect, baseOrder, renderers, null);
            m_IsSetEffectOrder = true;
            m_LastCanvasBaseOrder = baseOrder;
        }
    }
}
