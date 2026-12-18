using UnityEngine;

namespace LetsPiu.UI
{
    /// <summary>首杀/连杀大号特效预制体配置，连杀特效从 2 连杀起按顺序排，超出档位用最后一项。</summary>
    [CreateAssetMenu(menuName = "UWB/Highlight Config", fileName = "UwbHighlightConfig")]
    public class UwbHighlightConfig : ScriptableObject
    {
        public GameObject firstBloodVfx;
        public GameObject[] comboVfx;

        [Tooltip("底栏卡片连杀加分特效：1~4 连杀蓝色，5 连杀起红色")]
        public GameObject cardExtraScoreBlue;
        public GameObject cardExtraScoreRed;

        [Tooltip("底栏卡片连杀流光：1~4 连杀蓝色，5 连杀起红色。描边贴卡片，圆环跟随头像")]
        public GameObject cardStreakBlue;
        public GameObject cardStreakRed;

        const string ResourcePath = "UwbHighlight/UwbHighlightConfig";
        static UwbHighlightConfig s_Cached;

        public static UwbHighlightConfig Load()
        {
            if (s_Cached == null)
                s_Cached = Resources.Load<UwbHighlightConfig>(ResourcePath);
            return s_Cached;
        }
    }
}
