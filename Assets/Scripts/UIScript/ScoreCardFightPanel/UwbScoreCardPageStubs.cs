using System;
using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.UI.ScoreCardRuntime;
using UnityEngine;

namespace LetsPiu.Base
{
    /// <summary>UWB 没有特效对象池。队长卡上的连杀特效不从池里取，调用直接空过。</summary>
    public class EffectPoolMgr : SingletonBase<EffectPoolMgr>
    {
        public int Request(string resName, Action<int> onFinish)
        {
            onFinish?.Invoke(0);
            return 0;
        }

        public GameObject GetGameObject(int requestID) => null;

        public ParticleSystem[] GetParticleSystemList(int requestID) => System.Array.Empty<ParticleSystem>();

        public bool Release(int requestID) => true;
    }
}

namespace LetsPiu.UI
{
    /// <summary>
    /// 队长卡脚本从 ScoreCardUnity 原样迁来，里面用页面类型判断布局。
    /// UWB 没有这些战斗页，队长卡挂在顶栏上，这些类型只为能编译。
    /// </summary>
    public class ScoreCardFightPageBase : MonoBehaviour
    {
        public Canvas upperCanvas;
        public Transform lowerTransform;
    }

    public class ScoreCardSettlementPageBase : MonoBehaviour
    {
        public Canvas upperCanvas;
    }

    public class ScoreCardFightPage1v1 : ScoreCardFightPageBase { }
    public class ScoreCardFightPage20v20 : ScoreCardFightPageBase { }
    public class ScoreCardFightPageAlliance : ScoreCardFightPageBase { }
    public class ScoreCardFightPageSpeedShooting : ScoreCardFightPageBase { }
    public class ScoreCardFightPageZombieMode5v5 : ScoreCardFightPageBase { }
    public class ScoreCardFightPageZombieMode10v10 : ScoreCardFightPageBase { }
    public class ScoreCardFightPageZombieMode20v20 : ScoreCardFightPageBase { }
    public class ScoreCardReviewFightPage : ScoreCardFightPageBase { }
}

namespace LetsPiu.UI.ScoreCardCommon
{
    public static class ScoreCardScreenHelper
    {
        public static ScoreCardMatchData SharedMatchData => ScoreCardMatchDataHub.Current;
        public static ScoreCardSettlementData SharedSettlementData => null;
    }
}
