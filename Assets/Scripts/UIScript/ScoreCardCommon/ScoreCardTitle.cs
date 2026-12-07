using LetsPiu.Base;
using LetsPiu.Common.Network.Model.ScoreCard;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.U2D;
using UnityEngine.UI;

namespace LetsPiu.UI
{
    public class ScoreCardTitle : MonoBehaviour
    {
        public SpriteAtlas[] atlas;

        public GameObject blueTitleEffect;
        public GameObject purpleTitleEffect;
        public GameObject orangeTitleEffect;

        public Transform blueTitleTextParent;
        public Transform purpleTitleTextParent;
        public Transform orangeTitleTextParent;

        public Image titleText_CSHX; //初上火线
        public Image titleText_QFCL; //枪法淬炼
        public Image titleText_ZJPD; //最佳拍档
        public Image titleText_DWXF; //弹无虚发
        public Image titleText_JZDS; //节奏大师
        public Image titleText_JFRC; //积分热忱
        public Image titleText_FMCX; //锋芒初现
        public Image titleText_JMGK; //歼灭诡客
        public Image titleText_BTSN; //兵团枢脑
        public Image titleText_ZMLS; //致命猎手
        public Image titleText_DFWP; //夺分王牌
        public Image titleText_JDHZ; //绝地火种

        public Image titleEmpty;

        private Transform blueTextOriginParent, purpleTextOriginParent, orangeTextOriginParent;
        Transform m_LiftedParent;
        private CanvasGroup blueTextCanvasGroup, purpleTextCanvasGroup, orangeTextCanvasGroup;
        private float enableTime = 0f;

        private Animator[] titleAnimators;
        private TweenEffectAlpha[] titleTweens;

        private void Awake()
        {
            if (blueTextOriginParent) return;

            blueTextOriginParent = blueTitleTextParent.parent;
            purpleTextOriginParent = purpleTitleTextParent.parent;
            orangeTextOriginParent = orangeTitleTextParent.parent;

            blueTextCanvasGroup = blueTitleTextParent.GetComponent<CanvasGroup>();
            purpleTextCanvasGroup = purpleTitleTextParent.GetComponent<CanvasGroup>();
            orangeTextCanvasGroup = orangeTitleTextParent.GetComponent<CanvasGroup>();
        }

        private void OnEnable()
        {
            enableTime = Time.time;

            blueTitleTextParent.SafeSetActive(true);
            purpleTitleTextParent.SafeSetActive(true);
            orangeTitleTextParent.SafeSetActive(true);
        }

        private void Update()
        {
            //同步Animator动画缩放
            if (Time.time - enableTime < 1)
            {
                var originScale = blueTextOriginParent.lossyScale;
                var parentScale = blueTitleTextParent.parent.lossyScale;
                var localScale = new Vector3(originScale.x / parentScale.x, originScale.y / parentScale.y, originScale.z / parentScale.z);
                if (float.IsNaN(localScale.x)) localScale.x = 1;
                if (float.IsNaN(localScale.y)) localScale.y = 1;
                if (float.IsNaN(localScale.z)) localScale.z = 1;
                blueTitleTextParent.localScale = localScale;

                originScale = purpleTextOriginParent.lossyScale;
                parentScale = purpleTitleTextParent.parent.lossyScale;
                localScale = new Vector3(originScale.x / parentScale.x, originScale.y / parentScale.y, originScale.z / parentScale.z);
                if (float.IsNaN(localScale.x)) localScale.x = 1;
                if (float.IsNaN(localScale.y)) localScale.y = 1;
                if (float.IsNaN(localScale.z)) localScale.z = 1;
                purpleTitleTextParent.localScale = localScale;

                originScale = orangeTextOriginParent.lossyScale;
                parentScale = orangeTitleTextParent.parent.lossyScale;
                localScale = new Vector3(originScale.x / parentScale.x, originScale.y / parentScale.y, originScale.z / parentScale.z);
                if (float.IsNaN(localScale.x)) localScale.x = 1;
                if (float.IsNaN(localScale.y)) localScale.y = 1;
                if (float.IsNaN(localScale.z)) localScale.z = 1;
                orangeTitleTextParent.localScale = localScale;
            }
        }

        private void OnDisable()
        {
            blueTitleTextParent.SafeSetActive(false);
            purpleTitleTextParent.SafeSetActive(false);
            orangeTitleTextParent.SafeSetActive(false);
        }

        public void SetPlayerInfo(ScoreCardPlayer player)
        {
            bool lastBlueActive = blueTitleEffect.activeSelf;
            bool lastPurpleActive = purpleTitleEffect.activeSelf;
            bool lastOrangeActive = orangeTitleEffect.activeSelf;

            // 未绑定微信小程序（无 customerId）→ 显示「未注册用户」；
            // 已绑定 → 显示默认蓝色称号。后续完善称号系统后再按 titleLevel 分级。
            bool registered = player != null && player.IsRegisteredUser();
            blueTitleEffect.SafeSetActive(registered);
            titleEmpty.SafeSetActive(!registered);

            purpleTitleEffect.SafeSetActive(false);
            orangeTitleEffect.SafeSetActive(false);

            bool changed = lastBlueActive != blueTitleEffect.activeSelf || lastPurpleActive != purpleTitleEffect.activeSelf || lastOrangeActive != orangeTitleEffect.activeSelf;
            if (!changed || m_LiftedParent == null) return;

            enableTime = Time.time;
            SetTitleTextParent(m_LiftedParent);
        }

        public void SetTitleTextParent(Transform parent)
        {
            if (!blueTextOriginParent) Awake();
            
            RevertTitleTextParent();

            m_LiftedParent = parent;

            // SetParent 默认 worldPositionStays=true，只是"保留改父节点前的世界坐标"；若该坐标
            // 本身是上一轮残留的错误值（同 ScoreCardRoomPlayerItem.LevelBg 的问题），显式对齐到
            // OriginParent（跟随列表一起走 tween 的普通子物体）能避免依赖 Update() 才能纠正回来。
            if (blueTitleEffect.activeSelf)
            {
                blueTitleTextParent.SetParent(parent);
                blueTitleTextParent.position = blueTextOriginParent.position;
            }
            if (purpleTitleEffect.activeSelf)
            {
                purpleTitleTextParent.SetParent(parent);
                purpleTitleTextParent.position = purpleTextOriginParent.position;
            }
            if (orangeTitleEffect.activeSelf)
            {
                orangeTitleTextParent.SetParent(parent);
                orangeTitleTextParent.position = orangeTextOriginParent.position;
            }
        }

        public void SyncTitleTextParentPosition()
        {
            if (blueTextOriginParent) blueTitleTextParent.position = blueTextOriginParent.position;
            if (purpleTextOriginParent) purpleTitleTextParent.position = purpleTextOriginParent.position;
            if (orangeTextOriginParent) orangeTitleTextParent.position = orangeTextOriginParent.position;
        }

        public void SyncTitleTextParentAlpha(float alpha)
        {
            if (blueTextCanvasGroup) blueTextCanvasGroup.alpha = alpha;
            if (purpleTextCanvasGroup) purpleTextCanvasGroup.alpha = alpha;
            if (orangeTextCanvasGroup) orangeTextCanvasGroup.alpha = alpha;
        }

        public void RevertTitleTextParent()
        {
            m_LiftedParent = null;

            if (blueTextOriginParent)
            {
                blueTitleTextParent.SetParent(blueTextOriginParent);
                blueTitleTextParent.position = blueTextOriginParent.position;
            }
            if (purpleTextOriginParent)
            {
                purpleTitleTextParent.SetParent(purpleTextOriginParent);
                purpleTitleTextParent.position = purpleTextOriginParent.position;
            }
            if (orangeTextOriginParent)
            {
                orangeTitleTextParent.SetParent(orangeTextOriginParent);
                orangeTitleTextParent.position = orangeTextOriginParent.position;
            }

            SyncTitleTextParentAlpha(1);
        }

        public void SetAnimatorEnable(bool enable)
        {
            if (titleAnimators == null)
                titleAnimators = GetComponentsInChildren<Animator>(true);
            if (titleTweens == null)
                titleTweens = GetComponentsInChildren<TweenEffectAlpha>(true);

            foreach (var animator in titleAnimators)
            {
                if (animator) animator.enabled = enable;
            }

            foreach (var tween in titleTweens)
            {
                if (tween) tween.enabled = enable;
            }
        }

        public GameObject GetCurrentTitleObject()
        {
            if (blueTitleEffect.activeSelf) return blueTitleEffect;
            if (purpleTitleEffect.activeSelf) return purpleTitleEffect;
            if (orangeTitleEffect.activeSelf) return orangeTitleEffect;
            return null;
        }
    }
}
