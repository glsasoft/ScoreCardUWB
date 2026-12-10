using Newtonsoft.Json;

namespace LetsPiu.Common.Network.Model.ScoreCard
{
    /// <summary>
    /// TARGET_LIGHT_STATE 靶灯状态变化 <c>msg.data</c>（服务端 ScoreCardSender.sendTargetLightState）。
    /// <para>shortCode：靶灯短编号（如 101～122），客户端按设置页的映射对应到固定编号槽位。</para>
    /// <para>type：0 开启挑战按钮 1 复活 2 防御 3 红BUFF 4 蓝BUFF 5 竞速靶。</para>
    /// <para>lightState：0 关 1 常亮 2 慢闪 3 快闪 4 呼吸亮 5 呼吸灭 6 白灯呼吸。</para>
    /// <para>color：0 白 1 红 2 绿 3 蓝 4 黄 5 紫 6 冰蓝 7 粉。blood：BUFF 灯当前血量，无运行态时为空。</para>
    /// </summary>
    public class ScoreCardTargetLightStateEventData
    {
        [JsonProperty("id")] public long id;
        [JsonProperty("shortCode")] public int shortCode;
        [JsonProperty("groupNo")] public int? groupNo;
        [JsonProperty("type")] public int type;
        [JsonProperty("teamType")] public int? teamType;
        [JsonProperty("lightState")] public int lightState;
        [JsonProperty("color")] public int color;
        [JsonProperty("blood")] public int? blood;
    }
}
