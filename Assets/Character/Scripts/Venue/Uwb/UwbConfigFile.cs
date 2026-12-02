using System;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// 打包后可改的运行时配置，存在 persistentDataPath/uwb_config.json。
    /// 字段默认值即出厂预制（与现场 uwb_config 对齐）；无本地文件时用这套。
    /// </summary>
    [Serializable]
    public class UwbConfigData
    {
        public bool enableUwb = true;
        public string sourceMode = "LiveWs";
        public string wsUrl = "ws://192.168.110.254:8080/api/v1/ws";
        public string mqttBrokerUrl = "mqtt://192.168.0.15:1883";
        public string mqttTopic = "ips/pos";
        public string mqttClientId = "";
        public int udpListenPort = 9000;
        public string udpLocalAddress = "";
        public int mockTagCount = 40;
        /// <summary>false=固定人数（mockTagCount）；true=每场按 10→20→40 循环。</summary>
        public bool mockRosterCycle = false;
        public float mockAreaX = 18f;
        public float mockAreaY = 10f;
        public float mockMoveSpeed = 1.2f;
        public float mockIntervalSec = 0.1f;
        public string replayFilePath = "";
        public bool replayLoop = true;
        public float replaySpeed = 1f;
        /// <summary>回放时段起点（文件内 t 秒），&lt;0 表示文件头</summary>
        public float replayRangeStart = -1f;
        /// <summary>回放时段终点（文件内 t 秒），&lt;0 表示文件尾</summary>
        public float replayRangeEnd = -1f;
        // 现场对齐预制：X 左右 / Z 前后 / Y 高度（贴地时无效）
        public float offsetX = -9.1f;
        public float offsetY = -30f;
        public float offsetZ = 5.575f;
        /// <summary>UWB→场馆水平面绕 Y 旋转（度），默认 -90。</summary>
        public float yawDegrees = -90f;
        public float scaleX = 1f;
        public float scaleY = 1f;
        public float scaleZ = 1f;
        public bool flattenHeight = true;
        /// <summary>真机/仿真总表现延迟（秒）= 纠偏提前看 + 播放缓冲。</summary>
        public float presentationDelaySec = 2.5f;
        /// <summary>纠偏提前看（秒），不超过总延迟 - 0.5。</summary>
        public float correctionLookaheadSec = 2f;
        /// <summary>地面纠偏网格显示（调试），默认关。</summary>
        public bool drawCorrectionGrid = false;
        /// <summary>场景中黄色原始定位点柱，默认开。</summary>
        public bool showRawPositionMarker = true;
        /// <summary>记录 jsonl（真机按日 raw + 会话日志）。打包默认关，Editor 默认开。</summary>
        public bool recordJsonl = DefaultRecordJsonl;

#if UNITY_EDITOR
        public const bool DefaultRecordJsonl = true;
#else
        public const bool DefaultRecordJsonl = false;
#endif
    }

    public static class UwbConfigFile
    {
        public const string FileName = "uwb_config.json";

        public static string Path =>
            System.IO.Path.Combine(Application.persistentDataPath, FileName);

        /// <summary>代码内出厂默认（与 UwbConfigData 字段默认一致）。</summary>
        public static UwbConfigData CreateBuiltInDefaults()
        {
            return new UwbConfigData();
        }

        public static UwbConfigData LoadOrNull()
        {
            try
            {
                string path = Path;
                if (!File.Exists(path))
                    return null;
                string json = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(json))
                    return null;
                UwbConfigData data = JsonConvert.DeserializeObject<UwbConfigData>(json);
                // 旧配置无 yawDegrees 时反序列化为 0，回落默认 -90
                if (data != null && json.IndexOf("yawDegrees", StringComparison.OrdinalIgnoreCase) < 0)
                    data.yawDegrees = -90f;
                return data;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[UwbConfig] load fail: " + e.Message);
                return null;
            }
        }

        /// <summary>有本地文件用本地；否则用代码预制默认。</summary>
        public static UwbConfigData LoadOrDefault()
        {
            return LoadOrNull() ?? CreateBuiltInDefaults();
        }

        public static bool Save(UwbConfigData data)
        {
            if (data == null)
                return false;
            try
            {
                string json = JsonConvert.SerializeObject(data, Formatting.Indented);
                File.WriteAllText(Path, json);
                Debug.Log("[UwbConfig] saved " + Path);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError("[UwbConfig] save fail: " + e.Message);
                return false;
            }
        }

        public static UwbSourceMode ParseMode(string name, UwbSourceMode fallback)
        {
            if (string.IsNullOrEmpty(name))
                return fallback;
            if (Enum.TryParse(name, true, out UwbSourceMode mode))
                return mode;
            return fallback;
        }
    }
}
