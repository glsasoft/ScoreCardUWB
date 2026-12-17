using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LetsPiu.Character
{
    /// <summary>靶灯当前的作用，由服务器按编号下发，同一个靶灯在不同模式可以不同。</summary>
    public enum VenueTargetLightRole
    {
        /// <summary>本场不用，隐藏</summary>
        None,
        ReviveRed,
        ReviveBlue,
        DefenseRed,
        DefenseBlue,
        BuffRed,
        BuffBlue,
        /// <summary>竞速靶场的靶灯</summary>
        Range,
    }

    [Serializable]
    public class VenueTargetLightEntry
    {
        /// <summary>靶灯固定编号（1～22），界面和设置里用。</summary>
        public int no;
        /// <summary>服务器下发的靶灯短编号，不同门店可能不同；0 表示用默认 100 + 编号（1→101）。</summary>
        public int shortCode;
        /// <summary>3D 地图世界坐标 X、Z（地面高度固定为 0）。</summary>
        public float x;
        public float z;
    }

    [Serializable]
    public class VenueTargetLightLayout
    {
        /// <summary>地图标识，现在用 3D 场景名；以后按门店下发时换成门店 id。</summary>
        public string mapId;
        public List<VenueTargetLightEntry> lights = new List<VenueTargetLightEntry>();
        /// <summary>已标定红蓝出生点。未标定时复活特效仍按大炮位置加默认偏移。</summary>
        public bool hasSpawnPoints;
        public float redSpawnX;
        public float redSpawnZ;
        /// <summary>红方复活特效在地平面上的旋转角，单位度，绕竖直轴。</summary>
        public float redSpawnYaw;
        public float blueSpawnX;
        public float blueSpawnZ;
        /// <summary>蓝方复活特效在地平面上的旋转角，单位度，绕竖直轴。</summary>
        public float blueSpawnYaw;

        public VenueTargetLightLayout Clone()
        {
            var copy = new VenueTargetLightLayout
            {
                mapId = mapId,
                hasSpawnPoints = hasSpawnPoints,
                redSpawnX = redSpawnX,
                redSpawnZ = redSpawnZ,
                redSpawnYaw = redSpawnYaw,
                blueSpawnX = blueSpawnX,
                blueSpawnZ = blueSpawnZ,
                blueSpawnYaw = blueSpawnYaw,
            };
            for (int i = 0; i < lights.Count; i++)
                copy.lights.Add(new VenueTargetLightEntry { no = lights[i].no, shortCode = lights[i].shortCode, x = lights[i].x, z = lights[i].z });
            return copy;
        }
    }

    /// <summary>
    /// 各地图 22 个固定靶灯的位置（门店开业前设好）。优先读本机保存的 persistentDataPath/target_lights_{地图}.json
    /// （设置页调好后保存，覆盖安装不丢）；没有就用代码里的出厂默认。以后可改为按门店 id 从 COS 下载同样格式的 JSON。
    /// </summary>
    public static class VenueTargetLightConfig
    {
        public const int LightCount = 22;
        public const int DefaultShortCodeBase = 100;

        public static int ShortCodeOf(VenueTargetLightEntry e)
        {
            return e.shortCode > 0 ? e.shortCode : DefaultShortCodeBase + e.no;
        }

        public static string CurrentMapId => SceneManager.GetActiveScene().name;

        public static string PathFor(string mapId)
        {
            return System.IO.Path.Combine(Application.persistentDataPath, "target_lights_" + mapId + ".json");
        }

        public static bool HasSaved(string mapId)
        {
            return File.Exists(PathFor(mapId));
        }

        public static VenueTargetLightLayout Load(string mapId)
        {
            VenueTargetLightLayout layout = LoadSaved(mapId);
            if (layout == null)
                return BuiltIn(mapId);
            PadMissing(layout);
            return layout;
        }

        static VenueTargetLightLayout LoadSaved(string mapId)
        {
            try
            {
                string path = PathFor(mapId);
                if (!File.Exists(path))
                    return null;
                var layout = JsonConvert.DeserializeObject<VenueTargetLightLayout>(File.ReadAllText(path));
                if (layout == null || layout.lights == null)
                    return null;
                layout.mapId = mapId;
                return layout;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[TargetLight] 读取本机配置失败，改用出厂默认: " + e.Message);
                return null;
            }
        }

        // 旧版本保存的配置只有 21 个，补齐到 LightCount 个，缺的用出厂默认位置
        static void PadMissing(VenueTargetLightLayout layout)
        {
            VenueTargetLightLayout builtIn = null;
            for (int no = 1; no <= LightCount; no++)
            {
                if (layout.lights.Exists(e => e.no == no))
                    continue;
                if (builtIn == null)
                    builtIn = BuiltIn(layout.mapId);
                layout.lights.Add(builtIn.lights.Find(e => e.no == no));
            }
            layout.lights.Sort((a, b) => a.no.CompareTo(b.no));
        }

        public static bool Save(VenueTargetLightLayout layout)
        {
            try
            {
                File.WriteAllText(PathFor(layout.mapId), ToJson(layout));
                Debug.Log("[TargetLight] 已保存 " + PathFor(layout.mapId));
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError("[TargetLight] 保存失败: " + e.Message);
                return false;
            }
        }

        public static void DeleteSaved(string mapId)
        {
            string path = PathFor(mapId);
            if (File.Exists(path))
                File.Delete(path);
        }

        public static string ToJson(VenueTargetLightLayout layout)
        {
            return JsonConvert.SerializeObject(layout, Formatting.Indented);
        }

        /// <summary>代码里的出厂默认。现在只有 FootBall2 一家门店，位置是临时摆放的，部署时在设置页调好再保存。</summary>
        public static VenueTargetLightLayout BuiltIn(string mapId)
        {
            // 世界坐标：红方在 +X +Z（屏幕左下），蓝方在 -X -Z（屏幕右上）
            float[,] xz =
            {
                { 19f, 14f }, { -15f, -15f }, { 17f, 6f }, { -13f, -7f }, { 9f, -7f }, { -7f, 8f },
                { -12f, 4f }, { -4f, -6f }, { 4f, 6f }, { 12f, -2f }, { -8f, 12f },
                { 2f, -12f }, { 14f, 8f }, { -14f, -4f }, { 6f, 14f }, { -2f, 10f },
                { 8f, 2f }, { -10f, -12f }, { 16f, -8f }, { 0f, -4f }, { 10f, 10f }, { -6f, -2f },
            };
            var layout = new VenueTargetLightLayout { mapId = mapId };
            for (int i = 0; i < xz.GetLength(0); i++)
                layout.lights.Add(new VenueTargetLightEntry { no = i + 1, x = xz[i, 0], z = xz[i, 1] });
            return layout;
        }

        /// <summary>
        /// 服务器还没下发作用时的默认分配：非竞速模式 1～6 号依次为红/蓝复活、红/蓝防御、红/蓝 BUFF；
        /// 竞速靶场用 7～21 号。
        /// </summary>
        public static VenueTargetLightRole DefaultRole(int no, bool rangeMode)
        {
            if (rangeMode)
                return no >= 7 && no <= 21 ? VenueTargetLightRole.Range : VenueTargetLightRole.None;
            switch (no)
            {
                case 1: return VenueTargetLightRole.ReviveRed;
                case 2: return VenueTargetLightRole.ReviveBlue;
                case 3: return VenueTargetLightRole.DefenseRed;
                case 4: return VenueTargetLightRole.DefenseBlue;
                case 5: return VenueTargetLightRole.BuffRed;
                case 6: return VenueTargetLightRole.BuffBlue;
                default: return VenueTargetLightRole.None;
            }
        }

        public static bool IsRed(VenueTargetLightRole role)
        {
            return role == VenueTargetLightRole.ReviveRed || role == VenueTargetLightRole.DefenseRed
                   || role == VenueTargetLightRole.BuffRed || role == VenueTargetLightRole.Range;
        }

        public static string RoleLabel(VenueTargetLightRole role)
        {
            switch (role)
            {
                case VenueTargetLightRole.ReviveRed: return "红复活";
                case VenueTargetLightRole.ReviveBlue: return "蓝复活";
                case VenueTargetLightRole.DefenseRed: return "红防御";
                case VenueTargetLightRole.DefenseBlue: return "蓝防御";
                case VenueTargetLightRole.BuffRed: return "红BUFF";
                case VenueTargetLightRole.BuffBlue: return "蓝BUFF";
                case VenueTargetLightRole.Range: return "竞速";
                default: return "未用";
            }
        }
    }
}
