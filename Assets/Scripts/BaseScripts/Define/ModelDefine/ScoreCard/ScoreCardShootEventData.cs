using System.Collections.Generic;
using Newtonsoft.Json;

namespace LetsPiu.Common.Network.Model.ScoreCard
{
    /// <summary>
    /// SHOOT 事件 <c>msg.data</c>：玩家互击或靶灯击中玩家。
    /// 服务端 14f24b4 起：玩家击中带 <c>hitterType=PLAYER</c> + shooter；
    /// 靶灯击中带 <c>hitterType=TARGET_LIGHT</c> + light，无 shooter。
    /// </summary>
    public class ScoreCardShootEventData
    {
        /// <summary>事件类型：HIT / KILL。</summary>
        [JsonProperty("type")]
        public string type;

        /// <summary>PLAYER=玩家击中；TARGET_LIGHT=靶灯击中。</summary>
        [JsonProperty("hitterType")]
        public string hitterType;

        /// <summary>击中者马甲编号，或靶灯 shortCode。</summary>
        [JsonProperty("hitterNo")]
        public int? hitterNo;

        [JsonProperty("shooter")]
        public ScoreCardPlayerPartial shooter;

        /// <summary>靶灯击中时下发的精简靶灯结构。</summary>
        [JsonProperty("light")]
        public ScoreCardHitterLight light;

        [JsonProperty("victim")]
        public ScoreCardPlayerPartial victim;

        /// <summary>助攻玩家列表：每个元素与 shooter/victim 一样，仅合并已下发字段。</summary>
        [JsonProperty("assistList")]
        public List<ScoreCardPlayerPartial> assistList;

        public bool IsTargetLightHit =>
            string.Equals(hitterType, ScoreCardHitterType.TargetLight, System.StringComparison.OrdinalIgnoreCase);

        public bool IsDefenseLightHit =>
            IsTargetLightHit && light != null && light.type == ScoreCardTargetLightType.Defense;
    }

    public static class ScoreCardShootEventType
    {
        public const string Hit = "HIT";
        public const string Kill = "KILL";
    }

    public static class ScoreCardHitterType
    {
        public const string Player = "PLAYER";
        public const string TargetLight = "TARGET_LIGHT";
    }

    /// <summary>与服务端 TargetLightType 对齐：2=防御塔，5=竞速靶。</summary>
    public static class ScoreCardTargetLightType
    {
        public const int Defense = 2;
        public const int RangeTarget = 5;
    }

    /// <summary>SHOOT / TOWER_KILL 里的靶灯精简字段（ScoreCardSender.shootLight）。</summary>
    public class ScoreCardHitterLight
    {
        [JsonProperty("id")]
        public long id;

        [JsonProperty("shortCode")]
        public int shortCode;

        [JsonProperty("groupNo")]
        public int? groupNo;

        /// <summary>2 防御塔；5 竞速靶场靶灯。</summary>
        [JsonProperty("type")]
        public int type;

        [JsonProperty("teamType")]
        public int? teamType;
    }
}
