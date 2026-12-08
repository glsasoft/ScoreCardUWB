using TMPro;
using UnityEngine;

namespace LetsPiu.UI.ScoreCardCommon
{
    /// <summary>
    /// 连杀特效里"名字底框"（VFX/Name←、VFX/Name→）上方的玩家名字文本。
    /// 底框是被非等比缩放的 Quad，文本不能挂在它下面，所以作为底框的兄弟节点（同在 VFX 下）创建，
    /// 位置和大小按底框推算；底框只在动画里做透明度淡入，文本跟着动画时间同步淡入。
    /// </summary>
    public class KillstreakNameLabel : MonoBehaviour
    {
        public const string ObjectName = "PlayerNameLabel";

        // 与 Killnumber 动画里底框 _AlphaAll 淡入（0.283s → 0.467s）一致
        const float FadeInStart = 0.283f;
        const float FadeInEnd = 0.467f;

        // 文字占底框的比例，留出边缘
        const float WidthRatio = 0.85f;
        const float HeightRatio = 0.8f;

        // TMP 3D 文本 1 号字约 0.1 个本地单位高：字号上限取底框高度的约 5 倍，保证字高约占底框 55%
        const float MaxFontSizePerBoxHeight = 5f;
        const float MinFontSizeRatio = 0.4f;

        TextMeshPro m_Text;
        Animator m_Animator;
        float m_LastAlpha = -1f;

        /// <summary>在 <paramref name="box"/> 同级创建（或复用）名字文本并设置内容，返回该文本。</summary>
        public static KillstreakNameLabel Setup(Transform box, string playerName)
        {
            if (box == null || box.parent == null) return null;

            Transform existing = box.parent.Find(ObjectName + box.name);
            KillstreakNameLabel label;
            if (existing != null)
            {
                label = existing.GetComponent<KillstreakNameLabel>();
            }
            else
            {
                var go = new GameObject(ObjectName + box.name, typeof(RectTransform), typeof(TextMeshPro), typeof(KillstreakNameLabel));
                go.layer = box.gameObject.layer;
                go.transform.SetParent(box.parent, false);
                label = go.GetComponent<KillstreakNameLabel>();
                label.Init(box);
            }

            label.m_Text.text = playerName;
            return label;
        }

        void Init(Transform box)
        {
            m_Text = GetComponent<TextMeshPro>();
            m_Text.alignment = TextAlignmentOptions.Center;
            m_Text.color = Color.white;
            m_Text.enableWordWrapping = false;
            m_Text.overflowMode = TextOverflowModes.Ellipsis;
            m_Text.raycastTarget = false;

            Vector3 boxScale = box.localScale;
            float maxFontSize = boxScale.y * MaxFontSizePerBoxHeight;
            m_Text.enableAutoSizing = true;
            m_Text.fontSizeMax = maxFontSize;
            m_Text.fontSizeMin = maxFontSize * MinFontSizeRatio;
            m_Text.fontSize = maxFontSize;

            var rect = (RectTransform)transform;
            rect.localPosition = box.localPosition;
            rect.localRotation = box.localRotation;
            rect.localScale = Vector3.one;
            rect.sizeDelta = new Vector2(boxScale.x * WidthRatio, boxScale.y * HeightRatio);
        }

        /// <summary>把所有名字文本的排序提到整条特效最上层，盖在底框和其余特效之上。需在 SetEffectOrder 之后调用。</summary>
        public static void BringToFront(GameObject effectRoot)
        {
            var labels = effectRoot.GetComponentsInChildren<KillstreakNameLabel>(true);
            if (labels.Length == 0) return;

            int maxOrder = int.MinValue;
            foreach (var r in effectRoot.GetComponentsInChildren<Renderer>(true))
            {
                if (r.GetComponent<KillstreakNameLabel>() != null) continue;
                if (r.sortingOrder > maxOrder) maxOrder = r.sortingOrder;
            }

            foreach (var label in labels)
            {
                var r = label.GetComponent<Renderer>();
                if (r != null) r.sortingOrder = maxOrder + 1;
            }
        }

        void OnEnable()
        {
            if (m_Animator == null) m_Animator = GetComponentInParent<Animator>();
            m_LastAlpha = -1f;
            ApplyAlpha(0f);
        }

        void LateUpdate()
        {
            ApplyAlpha(ResolveAlpha());
        }

        float ResolveAlpha()
        {
            if (m_Animator == null || !m_Animator.isActiveAndEnabled) return 1f;

            AnimatorStateInfo info = m_Animator.GetCurrentAnimatorStateInfo(0);
            float clipTime = info.normalizedTime * info.length;
            return Mathf.InverseLerp(FadeInStart, FadeInEnd, clipTime);
        }

        void ApplyAlpha(float alpha)
        {
            if (m_Text == null || Mathf.Approximately(alpha, m_LastAlpha)) return;
            m_LastAlpha = alpha;
            m_Text.alpha = alpha;
        }
    }
}
