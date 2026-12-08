using System;
using System.Collections.Generic;
using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.UI.ScoreCardRuntime;
using UnityEngine;
using UnityEngine.UI;

namespace LetsPiu.UI
{
    /// <summary>
    /// UWB 击杀消息条：右上角单列，规则按 P26（最多 5、每条 6 秒、不显示复活、迟到 2 秒丢弃）。
    /// </summary>
    public class UwbKillFeedHost : MonoBehaviour, IScoreCardKillPage, IScoreCardKillItemHost
    {
        public static UwbKillFeedHost Current { get; private set; }

        const string RedTeamType = "0";
        const string BlueTeamType = "1";
        const string KillTemplatePath = "UwbKillFeed/KillTemplate";
        const string TowerTemplatePath = "UwbKillFeed/TargetLightKillTemplate";

        [SerializeField] int maxItems = 5;
        [SerializeField] float itemLifetimeSec = 6f;
        [SerializeField] float lateDropSec = 2f;
        [SerializeField] bool showReviveRows;
        [SerializeField] ScoreCardKillItem killTemplate;
        [SerializeField] ScoreCardKillItem towerKillTemplate;
        [SerializeField] RectTransform container;

        readonly List<ScoreCardKillItem> m_Items = new List<ScoreCardKillItem>(8);
        readonly List<ScoreCardKillItem> m_Pool = new List<ScoreCardKillItem>(8);
        int m_CanvasOrder = 120;

        public static UwbKillFeedHost EnsureOn(Transform hudRoot)
        {
            if (Current != null)
                return Current;
            if (hudRoot == null)
                return null;

            var existing = hudRoot.GetComponentInChildren<UwbKillFeedHost>(true);
            if (existing != null)
            {
                Current = existing;
                existing.EnsureReady();
                return existing;
            }

            var go = new GameObject("UwbKillFeed", typeof(RectTransform));
            go.layer = hudRoot.gameObject.layer;
            go.transform.SetParent(hudRoot, false);
            var host = go.AddComponent<UwbKillFeedHost>();
            host.BuildLayout();
            host.EnsureReady();
            Current = host;
            return host;
        }

        void OnEnable()
        {
            Current = this;
            EnsureReady();
        }

        void OnDisable()
        {
            ClearVisible();
            if (Current == this)
                Current = null;
        }

        void BuildLayout()
        {
            var rt = transform as RectTransform;
            rt.anchorMin = new Vector2(1f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(1f, 1f);
            rt.anchoredPosition = new Vector2(-24f, -120f);
            rt.sizeDelta = new Vector2(460f, 420f);
            rt.localScale = Vector3.one * 0.5f;

            if (container == null)
            {
                var c = new GameObject("Container", typeof(RectTransform));
                c.layer = gameObject.layer;
                c.transform.SetParent(transform, false);
                container = c.GetComponent<RectTransform>();
                container.anchorMin = Vector2.zero;
                container.anchorMax = Vector2.one;
                container.offsetMin = Vector2.zero;
                container.offsetMax = Vector2.zero;
                var layout = c.AddComponent<VerticalLayoutGroup>();
                layout.childAlignment = TextAnchor.UpperRight;
                layout.spacing = 6f;
                layout.padding = new RectOffset(0, 0, 0, 0);
                layout.childControlWidth = false;
                layout.childControlHeight = false;
                layout.childForceExpandWidth = false;
                layout.childForceExpandHeight = false;
            }
        }

        void EnsureReady()
        {
            if (container == null)
                BuildLayout();
            if (killTemplate == null)
                killTemplate = LoadTemplate(KillTemplatePath);
            if (towerKillTemplate == null)
                towerKillTemplate = LoadTemplate(TowerTemplatePath);
            if (killTemplate != null)
                killTemplate.gameObject.SetActive(false);
            if (towerKillTemplate != null)
                towerKillTemplate.gameObject.SetActive(false);

            var canvas = GetComponentInParent<Canvas>();
            if (canvas != null)
                m_CanvasOrder = canvas.sortingOrder;
        }

        static ScoreCardKillItem LoadTemplate(string resourcesPath)
        {
            var prefab = Resources.Load<ScoreCardKillItem>(resourcesPath);
            if (prefab != null)
                return prefab;
            // 兼容直接挂在场景/宿主下的模板
            return null;
        }

        /// <param name="presentationDelaySec">
        /// 比分牌事件为对齐 UWB 回放故意排队的展示延迟；不算进「迟到」窗口。
        /// </param>
        public bool ShouldDropLate(long serverTimestampMs, float presentationDelaySec = 0f)
        {
            if (serverTimestampMs <= 0 || lateDropSec <= 0f)
                return false;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long intentionalMs = (long)(Mathf.Max(0f, presentationDelaySec) * 1000f);
            long ageMs = now - serverTimestampMs - intentionalMs;
            return ageMs > (long)(lateDropSec * 1000f);
        }

        public void AddOneKillInfo(ScoreCardPlayer killer, ScoreCardPlayer death)
        {
            if (killer == null || death == null || killTemplate == null)
                return;
            PushItem(killTemplate, ScoreCardKillItem.KillItemKind.Kill,
                item => item.ShowKillInfo(killer, death, m_CanvasOrder, true, itemLifetimeSec));
        }

        public void AddOneHighlightInfo(ScoreCardPlayer killer, int comboCount)
        {
            if (killer == null || killTemplate == null)
                return;
            PushItem(killTemplate, ScoreCardKillItem.KillItemKind.Kill,
                item => item.ShowHighlightInfo(killer, comboCount, m_CanvasOrder, true, itemLifetimeSec));
        }

        public void AddOneReviveInfo(ScoreCardPlayer player)
        {
            if (!showReviveRows || player == null)
                return;
        }

        public void AddOneTowerKillInfo(ScoreCardPlayer victim)
        {
            if (victim == null)
                return;
            if (victim.teamType != RedTeamType && victim.teamType != BlueTeamType)
                return;

            bool towerIsRed = victim.teamType == BlueTeamType;
            var towerKiller = new ScoreCardPlayer
            {
                teamType = towerIsRed ? RedTeamType : BlueTeamType,
                customerName = towerIsRed ? "红方防御灯" : "蓝方防御灯",
            };

            var template = towerKillTemplate != null ? towerKillTemplate : killTemplate;
            if (template == null)
                return;
            PushItem(template, ScoreCardKillItem.KillItemKind.TowerKill,
                item => item.ShowTowerKillInfo(towerKiller, victim, m_CanvasOrder, true, itemLifetimeSec));
        }

        void PushItem(ScoreCardKillItem template, ScoreCardKillItem.KillItemKind kind, Action<ScoreCardKillItem> show)
        {
            EnsureReady();
            if (template == null || container == null)
                return;

            while (m_Items.Count >= maxItems)
            {
                m_Items[0].HideImmediately();
                if (m_Items.Count > 0 && m_Items[0].gameObject.activeSelf)
                {
                    // HideImmediately 异步退场时先强制回收，避免超过上限
                    ForceRecycle(m_Items[0]);
                }
            }

            var item = Rent(template, kind);
            item.Host = this;
            item.gameObject.SetActive(true);
            show(item);
            m_Items.Add(item);
            item.transform.SetAsFirstSibling();
        }

        ScoreCardKillItem Rent(ScoreCardKillItem template, ScoreCardKillItem.KillItemKind kind)
        {
            for (int i = m_Pool.Count - 1; i >= 0; i--)
            {
                if (m_Pool[i].Kind != kind) continue;
                var pooled = m_Pool[i];
                m_Pool.RemoveAt(i);
                pooled.transform.SetParent(container, false);
                return pooled;
            }

            var created = Instantiate(template, container);
            created.gameObject.name = template.gameObject.name;
            return created;
        }

        public void OnItemHideStart(ScoreCardKillItem item, float duration)
        {
        }

        public void OnItemHideEnd(ScoreCardKillItem item)
        {
            ForceRecycle(item);
        }

        void ForceRecycle(ScoreCardKillItem item)
        {
            if (item == null) return;
            item.StopAutoHide();
            item.Host = null;
            m_Items.Remove(item);
            item.gameObject.SetActive(false);
            if (!m_Pool.Contains(item))
                m_Pool.Add(item);
        }

        void ClearVisible()
        {
            for (int i = m_Items.Count - 1; i >= 0; i--)
                ForceRecycle(m_Items[i]);
        }

        public void SetVisibleForFighting(bool fighting)
        {
            gameObject.SetActive(fighting);
            if (!fighting)
                ClearVisible();
        }
    }
}
