using LetsPiu.UI;
using UnityEngine;
using UnityEngine.UI;

namespace LetsPiu.UI.ScoreCardCommon
{
    /// <summary>
    /// 歼灭模式 Top 进度条：各队 fill = 存活人数 / 本队人数（非积分模式红蓝拔河算法）。
    /// 红条右缘固定、蓝条左缘固定，随淘汰向中间收缩。
    /// </summary>
    static class AnnihilationModeTopbarFillUtil
    {
        public static void Apply(
            Image redFillImage,
            Image blueFillImage,
            int redAlive,
            int blueAlive,
            int redTeamSize,
            int blueTeamSize)
        {
            if (redAlive == 0 && blueAlive == 0)
            {
                SetFill(redFillImage, 0, 0f);
                SetFill(blueFillImage, 0, 0f);
                return;
            }

            float redRatio = TeamSurvivalRatio(redAlive, redTeamSize);
            float blueRatio = TeamSurvivalRatio(blueAlive, blueTeamSize);
            SetFill(redFillImage, 0, redRatio);
            SetFill(blueFillImage, 0, blueRatio);
        }

        public static float TeamSurvivalRatio(int alive, int teamSize)
        {
            if (teamSize <= 0)
            {
                return alive > 0 ? 1f : 0f;
            }

            return Mathf.Clamp01((float)alive / teamSize);
        }

        static void SetFill(Image image, float slantAngle, float fillAmount)
        {
            if (image == null) return;
            if (image is ISlantedFillImage slanted) slanted.SlantAngle = slantAngle;
            image.fillAmount = fillAmount;
        }
    }
}
