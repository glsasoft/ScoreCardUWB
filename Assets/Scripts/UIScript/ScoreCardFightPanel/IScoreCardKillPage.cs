using LetsPiu.Common.Network.Model.ScoreCard;

namespace LetsPiu.UI
{
    public interface IScoreCardKillPage
    {
        void AddOneKillInfo(ScoreCardPlayer killer, ScoreCardPlayer death);
        void AddOneHighlightInfo(ScoreCardPlayer killer, int comboCount);
        void AddOneReviveInfo(ScoreCardPlayer player);
        void AddOneTowerKillInfo(ScoreCardPlayer victim);
    }

    public interface IScoreCardKillItemHost
    {
        void OnItemHideStart(ScoreCardKillItem item, float duration);
        void OnItemHideEnd(ScoreCardKillItem item);
    }
}
