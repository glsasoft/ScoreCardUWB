using System;
using UnityEngine;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// Nooploop pos[x,y,z] → 场馆米制（Y 朝上，水平 XZ）。
    /// 默认把官方水平 XY、高度 Z 映射为场馆 (x, z→y, y→z)。
    /// </summary>
    [Serializable]
    public class UwbCoordinateMapper
    {
        public enum Axis
        {
            PosX = 0,
            PosY = 1,
            PosZ = 2,
            NegX = 3,
            NegY = 4,
            NegZ = 5
        }

        [Tooltip("场馆 X 取自 UWB 哪一轴")]
        public Axis venueXFrom = Axis.PosX;

        [Tooltip("场馆 Y（高度）取自 UWB 哪一轴")]
        public Axis venueYFrom = Axis.PosZ;

        [Tooltip("场馆 Z 取自 UWB 哪一轴")]
        public Axis venueZFrom = Axis.PosY;

        [Tooltip("水平面绕场馆 Y 轴旋转（度）。UWB 地图相对 3D 场馆差 -90° 时填 -90；只改标签坐标，不转 3D 地图。")]
        public float yawDegrees = -90f;

        [Tooltip("映射后再加的偏移（米）")]
        public Vector3 offsetMeters;

        [Tooltip("映射后再乘的缩放")]
        public Vector3 scale = Vector3.one;

        [Tooltip("是否用地板高度强制 y=0（贴地交给 VenuePlayerSync）")]
        public bool flattenHeight = true;

        public Vector3 ToVenueMeters(float rawX, float rawY, float rawZ)
        {
            float x = Pick(venueXFrom, rawX, rawY, rawZ) * scale.x;
            float y = Pick(venueYFrom, rawX, rawY, rawZ) * scale.y;
            float z = Pick(venueZFrom, rawX, rawY, rawZ) * scale.z;
            if (Mathf.Abs(yawDegrees) > 0.0001f)
            {
                float rad = yawDegrees * Mathf.Deg2Rad;
                float cos = Mathf.Cos(rad);
                float sin = Mathf.Sin(rad);
                float rx = x * cos - z * sin;
                float rz = x * sin + z * cos;
                x = rx;
                z = rz;
            }

            x += offsetMeters.x;
            y += offsetMeters.y;
            z += offsetMeters.z;
            if (flattenHeight)
                y = 0f;
            return new Vector3(x, y, z);
        }

        /// <summary>
        /// 速度向量映射到场馆坐标（不加 offset、不压高度）。
        /// </summary>
        public Vector3 ToVenueVelocity(float velX, float velY, float velZ)
        {
            float x = Pick(venueXFrom, velX, velY, velZ) * scale.x;
            float y = Pick(venueYFrom, velX, velY, velZ) * scale.y;
            float z = Pick(venueZFrom, velX, velY, velZ) * scale.z;
            if (Mathf.Abs(yawDegrees) > 0.0001f)
            {
                float rad = yawDegrees * Mathf.Deg2Rad;
                float cos = Mathf.Cos(rad);
                float sin = Mathf.Sin(rad);
                float rx = x * cos - z * sin;
                float rz = x * sin + z * cos;
                x = rx;
                z = rz;
            }

            return new Vector3(x, y, z);
        }

        public float EstimateYawDegrees(float velX, float velY, float velZ)
        {
            Vector3 venueVel = ToVenueVelocity(velX, velY, velZ);
            venueVel.y = 0f;
            if (venueVel.sqrMagnitude < 0.01f)
                return float.NaN;
            return Mathf.Atan2(venueVel.x, venueVel.z) * Mathf.Rad2Deg;
        }

        static float Pick(Axis axis, float x, float y, float z)
        {
            switch (axis)
            {
                case Axis.PosX: return x;
                case Axis.PosY: return y;
                case Axis.PosZ: return z;
                case Axis.NegX: return -x;
                case Axis.NegY: return -y;
                case Axis.NegZ: return -z;
                default: return 0f;
            }
        }
    }
}
