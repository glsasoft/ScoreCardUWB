using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// IPS Tool 标签参数批量设置（见 Docs/UWB对接文档/IPS标签参数接口.md）。
    /// 对全库 type=5 标签（含离线）一次下发 TagParam 与 TagDeviceParam。
    /// </summary>
    public static class UwbIpsTagParams
    {
        public struct Row
        {
            public string label;
            public string field;
            public string value;
            public string note;
        }

        public static readonly Row[] Table =
        {
            new Row { label = "发射功率", field = "TagParam.txPower", value = "66", note = "最高档（0–66）" },
            new Row { label = "运动到静止状态延迟", field = "TagDeviceParam.quietSleepDelay", value = "7", note = "600s" },
            new Row { label = "动态定位频率", field = "TagParam.frequency", value = "50", note = "Hz" },
            new Row { label = "静态定位周期", field = "TagParam.staticFrequency", value = "1", note = "秒" },
            new Row { label = "高速模式·最大加速度", field = "TagParam.maxAcceleration", value = "[3, 3, 0.1]", note = "" },
            new Row { label = "高速模式·滤波时长", field = "TagParam.filterDuration", value = "0", note = "低延迟" },
        };

        const int TimeoutSec = 15;
        const int PageSize = 100;
        const int MaxPages = 50;
        const int TagType = 5;

        static JObject TagParamFields() => new JObject
        {
            ["txPower"] = 66,
            ["frequency"] = 50,
            ["staticFrequency"] = 1,
            ["maxAcceleration"] = new JArray(3, 3, 0.1),
            ["filterDuration"] = 0
        };

        static JObject TagDeviceParamFields() => new JObject { ["quietSleepDelay"] = 7 };

        /// <summary>ws://host:port/api/v1/ws → http://host:port/api/v1</summary>
        public static bool TryGetApiBase(string wsUrl, out string apiBase)
        {
            apiBase = null;
            if (string.IsNullOrWhiteSpace(wsUrl) || !Uri.TryCreate(wsUrl.Trim(), UriKind.Absolute, out Uri uri))
                return false;
            string scheme = uri.Scheme == "wss" || uri.Scheme == "https" ? "https" : "http";
            apiBase = $"{scheme}://{uri.Host}:{uri.Port}/api/v1";
            return true;
        }

        /// <summary>列出全部标签并批量下发；两项批量接口都返回 code=0 才算成功。</summary>
        public static IEnumerator BatchApply(string apiBase, Action<bool, string> done)
        {
            var uids = new List<string>();
            int total = -1;
            for (int page = 1; page <= MaxPages; page++)
            {
                string url = $"{apiBase}/devices?deviceType={TagType}&page={page}&pageSize={PageSize}";
                using (UnityWebRequest req = UnityWebRequest.Get(url))
                {
                    req.timeout = TimeoutSec;
                    yield return req.SendWebRequest();
                    if (!TryReadData(req, out JToken data, out string err))
                    {
                        done(false, "读取标签列表失败：" + err);
                        yield break;
                    }

                    var records = data["records"] as JArray;
                    if (data["total"] != null)
                        total = data.Value<int>("total");
                    if (records != null)
                    {
                        foreach (JToken d in records)
                        {
                            string uid = d.Value<string>("uid");
                            if (d.Value<int?>("type") == TagType && !string.IsNullOrEmpty(uid) && !uids.Contains(uid))
                                uids.Add(uid);
                        }
                    }

                    bool lastPage = records == null || records.Count < PageSize ||
                                    (total >= 0 && page * PageSize >= total);
                    if (lastPage)
                        break;
                }
            }

            if (uids.Count == 0)
            {
                done(false, "服务器上没有找到任何标签");
                yield break;
            }

            bool ok = false;
            string error = null;
            yield return Put(apiBase + "/params/TagParam/batch", BatchBody(uids, TagParamFields()),
                (s, e) => { ok = s; error = e; });
            if (!ok)
            {
                done(false, "TagParam 批量设置失败：" + error);
                yield break;
            }

            yield return Put(apiBase + "/shadows/TagDeviceParam/batch", BatchBody(uids, TagDeviceParamFields()),
                (s, e) => { ok = s; error = e; });
            if (!ok)
            {
                done(false, "TagDeviceParam 批量设置失败：" + error);
                yield break;
            }

            done(true, $"已设置 {uids.Count} 个标签");
        }

        static string BatchBody(List<string> uids, JObject fields)
        {
            var body = new JObject
            {
                ["uids"] = new JArray(uids),
                ["fields"] = fields,
                ["emptyAsAll"] = false,
                ["deviceType"] = "tag"
            };
            return body.ToString(Formatting.None);
        }

        static IEnumerator Put(string url, string json, Action<bool, string> done)
        {
            using (var req = new UnityWebRequest(url, "PUT"))
            {
                req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.timeout = TimeoutSec;
                yield return req.SendWebRequest();
                bool ok = TryReadData(req, out _, out string err);
                done(ok, err);
            }
        }

        static bool TryReadData(UnityWebRequest req, out JToken data, out string error)
        {
            data = null;
            if (req.result != UnityWebRequest.Result.Success)
            {
                error = $"{req.error}（HTTP {req.responseCode}）";
                return false;
            }

            try
            {
                JObject root = JObject.Parse(req.downloadHandler.text);
                int code = root.Value<int?>("code") ?? -1;
                if (code != 0)
                {
                    error = $"code={code} {root.Value<string>("message")}";
                    return false;
                }

                data = root["data"] ?? new JObject();
                error = null;
                return true;
            }
            catch (Exception e)
            {
                error = "响应解析失败：" + e.Message;
                return false;
            }
        }
    }
}
