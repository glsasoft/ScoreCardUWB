using Newtonsoft.Json;

namespace LetsPiu.Common.Network.Model.ScoreCard
{
    /// <summary>
    /// TOWER_KILL 事件 <c>msg.data</c>：被防御靶灯击杀。
    /// 服务端 14f24b4 起附带 hitterType / hitterNo / light；旧包可能只有 victim。
    /// </summary>
    public class ScoreCardTowerKillEventData
    {
        [JsonProperty("hitterType")]
        public string hitterType;

        [JsonProperty("hitterNo")]
        public int? hitterNo;

        [JsonProperty("light")]
        public ScoreCardHitterLight light;

        [JsonProperty("victim")]
        public ScoreCardPlayerPartial victim;
    }
}
