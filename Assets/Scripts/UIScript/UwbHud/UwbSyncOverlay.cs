using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LetsPiu.UI
{
    /// <summary>
    /// 全场数据中断时的「战况同步中」遮罩：半透明黑底 + 居中文字。无设计图，自拟样式。
    /// </summary>
    public class UwbSyncOverlay : MonoBehaviour
    {
        public static UwbSyncOverlay Current { get; private set; }

        CanvasGroup m_Group;
        TMP_Text m_Text;

        public static UwbSyncOverlay EnsureOnHud()
        {
            if (Current != null)
                return Current;
            var hud = Object.FindObjectOfType<UwbGameHudPanel>(true);
            if (hud == null)
                return null;
            return EnsureOn(hud.transform);
        }

        public static UwbSyncOverlay EnsureOn(Transform hudRoot)
        {
            if (Current != null)
                return Current;
            if (hudRoot == null)
                return null;
            var existing = hudRoot.GetComponentInChildren<UwbSyncOverlay>(true);
            if (existing != null)
            {
                Current = existing;
                return existing;
            }

            var go = new GameObject("UwbSyncOverlay", typeof(RectTransform));
            go.layer = hudRoot.gameObject.layer;
            go.transform.SetParent(hudRoot, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            Current = go.AddComponent<UwbSyncOverlay>();
            Current.Build();
            Current.SetVisible(false);
            return Current;
        }

        void OnEnable() => Current = this;

        void OnDisable()
        {
            if (Current == this)
                Current = null;
        }

        void Build()
        {
            m_Group = gameObject.AddComponent<CanvasGroup>();
            m_Group.blocksRaycasts = false;
            m_Group.interactable = false;

            var bg = gameObject.AddComponent<Image>();
            bg.color = new Color(0f, 0f, 0f, 0.55f);
            bg.raycastTarget = false;

            var textGo = new GameObject("Text", typeof(RectTransform));
            textGo.layer = gameObject.layer;
            textGo.transform.SetParent(transform, false);
            var trt = (RectTransform)textGo.transform;
            trt.anchorMin = trt.anchorMax = new Vector2(0.5f, 0.5f);
            trt.pivot = new Vector2(0.5f, 0.5f);
            trt.sizeDelta = new Vector2(800f, 120f);
            m_Text = textGo.AddComponent<TextMeshProUGUI>();
            m_Text.alignment = TextAlignmentOptions.Center;
            m_Text.fontSize = 54f;
            m_Text.fontStyle = FontStyles.Bold;
            m_Text.color = Color.white;
            m_Text.text = "战况同步中";
            m_Text.raycastTarget = false;
            m_Text.enableWordWrapping = false;
            // 尽量沿用标牌字体
            var tag = Object.FindObjectOfType<UwbPlayerTagItem>(true);
            if (tag != null)
            {
                var src = tag.GetComponentInChildren<TMP_Text>(true);
                if (src != null && src.font != null)
                {
                    m_Text.font = src.font;
                    m_Text.fontSharedMaterial = src.fontSharedMaterial;
                }
            }
        }

        public void SetVisible(bool visible)
        {
            if (m_Group == null)
                Build();
            gameObject.SetActive(visible);
            if (visible)
                transform.SetAsLastSibling();
        }
    }
}
