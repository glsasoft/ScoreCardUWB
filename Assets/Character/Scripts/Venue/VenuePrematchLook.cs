using System.Collections.Generic;
using LetsPiu.Graphics;
using UnityEngine;

namespace LetsPiu.Character
{
    /// <summary>
    /// 赛前等待：3D 角色灰模 + 红/蓝队色边缘光。
    /// 复用 NiloToon 已有 _PerCharEffectDesaturate / _PerCharEffectRim*，不另做材质。
    /// </summary>
    public static class VenuePrematchLook
    {
        static readonly Color RimBlue = new Color(0.25f, 0.75f, 2.2f, 1f);
        static readonly Color RimRed = new Color(2.2f, 0.2f, 0.12f, 1f);
        static readonly List<VenuePlayerView> s_Buffer = new List<VenuePlayerView>(32);

        static bool s_Active;

        public static bool Active => s_Active;

        public static void SetActive(bool active)
        {
            if (s_Active == active)
                return;
            s_Active = active;
            RefreshAll();
        }

        public static void RefreshAll()
        {
            s_Buffer.Clear();
            if (VenuePlayerSync.Current != null)
                VenuePlayerSync.Current.CollectViews(s_Buffer);
            for (int i = 0; i < s_Buffer.Count; i++)
                ApplyTo(s_Buffer[i]);
        }

        public static void ApplyTo(VenuePlayerView view)
        {
            if (view == null)
                return;

            RoleMaterialController ctrl = view.GetComponentInChildren<RoleMaterialController>(true);
            if (ctrl == null)
                return;

            if (!s_Active)
            {
                ctrl.SetPrematchTeamLook(false, Color.black);
                return;
            }

            // Venue：0=蓝，1=红
            Color rim = view.Team == 1 ? RimRed : RimBlue;
            if (view.ColorOverride.HasValue)
            {
                Color c = view.ColorOverride.Value;
                rim = new Color(c.r * 2f, c.g * 2f, c.b * 2f, 1f);
            }

            ctrl.SetPrematchTeamLook(true, rim);
        }
    }
}
