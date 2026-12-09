using UnityEngine;

namespace LetsPiu.UI
{
    [CreateAssetMenu(fileName = "UwbOpeningCameraConfig", menuName = "UWB/Opening Camera Config")]
    public sealed class UwbOpeningCameraConfig : ScriptableObject
    {
        public AnimationClip camRed;
        public AnimationClip camBlue;
        public AnimationClip camMid;
        public GameObject countdownPrefab;
    }
}
