using UnityEngine;

namespace LetsPiu.UI
{
    /// <summary>首杀/连杀大号特效预制体配置，连杀特效从 2 连杀起按顺序排，超出档位用最后一项。</summary>
    [CreateAssetMenu(menuName = "UWB/Highlight Config", fileName = "UwbHighlightConfig")]
    public class UwbHighlightConfig : ScriptableObject
    {
        public GameObject firstBloodVfx;
        public GameObject[] comboVfx;
    }
}
