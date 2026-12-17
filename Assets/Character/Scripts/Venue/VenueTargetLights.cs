using System.Collections.Generic;
using LetsPiu.Character.Uwb;
using LetsPiu.Common.Network.Model.ScoreCard;
using UnityEngine;

namespace LetsPiu.Character
{
    /// <summary>
    /// 按当前地图的配置摆放 22 个固定编号靶灯，赛前和比赛中都显示。
    /// 每个靶灯的作用和亮灭由服务器 TARGET_LIGHT_STATE 消息按短编号（shortCode）下发，
    /// 短编号与固定编号的对应关系在配置里（设置页「地图标定」可改）。
    /// 收到下发之前按模式用 VenueTargetLightConfig.DefaultRole 的默认分配。作用为 None 的靶灯隐藏。
    /// Mock 通过 ScoreCardTargetLightMock 发同格式的 MQTT 消息，走和真服一样的处理流程。
    /// </summary>
    public class VenueTargetLights : MonoBehaviour
    {
        const string HostName = "VenueTargetLights_Host";
        const string CatalogResourcePath = "UwbCombatFxCatalog";
        const float LightScale = 2.5f;

        public static VenueTargetLights Current { get; private set; }

        /// <summary>当前比分牌模式，由 UI 侧的模式注册表写入。</summary>
        public static string CurrentModeType;

        readonly Dictionary<int, VenueTargetLight> m_Lights = new Dictionary<int, VenueTargetLight>();
        readonly List<VenueTargetLight> m_Visible = new List<VenueTargetLight>();
        readonly Dictionary<int, int> m_LastBlood = new Dictionary<int, int>();
        readonly Dictionary<int, int> m_MaxBlood = new Dictionary<int, int>();
        UwbCombatFxCatalog m_Catalog;
        Transform m_Root;
        bool m_RangeMode;
        bool m_ServerRoles;
        int m_SelectedNo;
        bool m_ShowAll;

        public VenueTargetLightLayout Layout { get; private set; }

        public static bool IsRangeMode => CurrentModeType == ScoreCardGameMode.SpeedShooting;

        /// <summary>设置页调位置时把全部靶灯显示出来。</summary>
        public bool ShowAll
        {
            get => m_ShowAll;
            set
            {
                if (m_ShowAll == value)
                    return;
                m_ShowAll = value;
                ApplyVisibility();
            }
        }

        /// <summary>设置页里正在调的编号，地图上会闪烁；0 表示没有。</summary>
        public int SelectedNo
        {
            get => m_SelectedNo;
            set
            {
                m_SelectedNo = value;
                foreach (var kv in m_Lights)
                    kv.Value.Highlight = kv.Key == value;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (Current != null)
                return;
            var host = new GameObject(HostName);
            DontDestroyOnLoad(host);
            host.AddComponent<VenueTargetLights>();
        }

        void Awake()
        {
            if (Current != null && Current != this)
            {
                Destroy(gameObject);
                return;
            }
            Current = this;
        }

        void OnDestroy()
        {
            if (Current == this)
                Current = null;
        }

        public VenueTargetLightRole RoleOf(int no)
        {
            return m_Lights.TryGetValue(no, out VenueTargetLight light) ? light.Role : VenueTargetLightRole.None;
        }

        /// <summary>服务器下发：某号靶灯当前的作用与亮灭。</summary>
        public void SetLight(int no, VenueTargetLightRole role, bool lit)
        {
            m_ServerRoles = true;
            if (!m_Lights.TryGetValue(no, out VenueTargetLight light))
                return;
            light.SetRole(role);
            light.Lit = lit;
            ApplyVisibility();
        }

        public void SetLit(int no, bool lit)
        {
            if (m_Lights.TryGetValue(no, out VenueTargetLight light))
                light.Lit = lit;
        }

        public bool IsLit(int no)
        {
            return m_Lights.TryGetValue(no, out VenueTargetLight light) && light.Lit;
        }

        public void Flash(int no)
        {
            if (m_Lights.TryGetValue(no, out VenueTargetLight light))
                light.Flash();
        }

        public void Break(int no)
        {
            if (m_Lights.TryGetValue(no, out VenueTargetLight light))
                light.Break();
        }

        /// <summary>本局已进入收尾：靶灯熄灭不再播破散特效。</summary>
        public bool MatchEnding { get; set; }

        /// <summary>按服务器短编号找固定编号；没有配置返回 0。</summary>
        public int NoOfShortCode(int shortCode)
        {
            if (Layout == null)
                return 0;
            foreach (VenueTargetLightEntry e in Layout.lights)
            {
                if (VenueTargetLightConfig.ShortCodeOf(e) == shortCode)
                    return e.no;
            }
            return 0;
        }

        /// <summary>靶灯灯头的世界位置（子弹和结束运镜的目标）：脚下是灯杆根部，灯在上端，取包围盒顶往下一点。</summary>
        public bool TryGetLightPosition(int shortCode, out Vector3 pos)
        {
            pos = Vector3.zero;
            if (!m_Lights.TryGetValue(NoOfShortCode(shortCode), out VenueTargetLight light))
                return false;
            Vector3 root = light.transform.position;
            Renderer r = light.GetComponentInChildren<Renderer>();
            float top = r != null ? r.bounds.max.y : root.y + 2.5f;
            pos = new Vector3(root.x, Mathf.Max(root.y + 0.8f, top - 0.4f), root.z);
            return true;
        }

        /// <summary>
        /// 处理服务器下发的靶灯状态：type/teamType 定作用，lightState 定亮灭，
        /// 亮着时血量下降视为被击中短闪，BUFF/竞速靶由亮变灭视为被打碎。
        /// </summary>
        public void ApplyServerState(ScoreCardTargetLightStateEventData d)
        {
            if (d == null)
                return;
            int no = NoOfShortCode(d.shortCode);
            if (no == 0 || !m_Lights.TryGetValue(no, out VenueTargetLight light))
            {
                Debug.LogWarning("[TargetLight] 短编号 " + d.shortCode + " 没有对应的固定编号，请在设置「靶灯」里配置");
                return;
            }

            VenueTargetLightRole role = RoleOfServerType(d.type, d.teamType ?? 0);
            if (role == VenueTargetLightRole.None)
                return;

            // 第一条服务器消息到达：丢掉默认分配，只显示服务器说用到的靶灯
            if (!m_ServerRoles)
            {
                m_ServerRoles = true;
                foreach (var kv in m_Lights)
                    kv.Value.SetRole(VenueTargetLightRole.None);
            }

            bool wasLit = light.Lit && light.Role != VenueTargetLightRole.None;
            light.SetRole(role);
            bool lit = d.lightState != 0;
            light.SetServerColor(d.color, lit);
            bool breakable = role == VenueTargetLightRole.BuffRed || role == VenueTargetLightRole.BuffBlue
                             || role == VenueTargetLightRole.Range;
            if (!lit && wasLit && breakable && !MatchEnding)
            {
                light.Break();
            }
            else
            {
                light.Lit = lit;
                bool hit = d.blood.HasValue && m_LastBlood.TryGetValue(no, out int prev) && d.blood.Value < prev;
                if (lit && (hit || d.lightState == 2 || d.lightState == 3))
                    light.Flash();
                // 服务器不带"谁在打"，BUFF 灯血量下降时用最近且朝向靶灯的玩家推断，枪口到靶灯画一条队色短线
                if (lit && hit && (role == VenueTargetLightRole.BuffRed || role == VenueTargetLightRole.BuffBlue))
                    DrawInteractLine(light);
            }

            bool buff = role == VenueTargetLightRole.BuffRed || role == VenueTargetLightRole.BuffBlue;
            if (d.blood.HasValue)
            {
                bool regen = lit && m_LastBlood.TryGetValue(no, out int before) && d.blood.Value > before;
                m_LastBlood[no] = d.blood.Value;
                // 满血值服务端没单独下发，取见过的最大血量
                m_MaxBlood.TryGetValue(no, out int max);
                if (d.blood.Value > max)
                    m_MaxBlood[no] = max = d.blood.Value;
                light.SetStructure(buff ? d.blood.Value : 0, buff ? max : 0);
                if (buff && regen)
                    light.Breathe();
            }
            else
            {
                m_LastBlood.Remove(no);
                light.SetStructure(0, 0);
            }
            ApplyVisibility();
        }

        const float InteractMaxDistance = 14f;
        const float InteractFacingDot = 0.5f;
        static readonly System.Collections.Generic.List<VenuePlayerView> s_ViewScratch =
            new System.Collections.Generic.List<VenuePlayerView>(48);

        /// <summary>枪口 → 靶灯 F 交互短线。找不到合适的玩家就不画。</summary>
        void DrawInteractLine(VenueTargetLight light)
        {
            VenuePlayerSync sync = VenuePlayerSync.Current;
            if (sync == null)
                return;
            s_ViewScratch.Clear();
            sync.CollectViews(s_ViewScratch);

            Vector3 target = light.transform.position + Vector3.up * 0.8f;
            VenuePlayerView best = null;
            float bestDist = float.MaxValue;
            for (int i = 0; i < s_ViewScratch.Count; i++)
            {
                VenuePlayerView v = s_ViewScratch[i];
                if (v == null || v.Hp <= 0 || v.LocationLost || !v.gameObject.activeInHierarchy)
                    continue;
                Vector3 to = target - v.transform.position;
                to.y = 0f;
                float dist = to.magnitude;
                if (dist > InteractMaxDistance || dist < 0.3f)
                    continue;
                Vector3 fwd = v.transform.forward;
                fwd.y = 0f;
                if (Vector3.Dot(fwd.normalized, to / dist) < InteractFacingDot)
                    continue;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = v;
                }
            }

            if (best == null)
                return;

            best.AimAt(target);
            VenueBulletTracer.Instance.Fire(best.MuzzleWorldPosition, target, best.Team == 1);
        }

        static VenueTargetLightRole RoleOfServerType(int type, int teamType)
        {
            bool red = teamType == 0;
            switch (type)
            {
                case 1: return red ? VenueTargetLightRole.ReviveRed : VenueTargetLightRole.ReviveBlue;
                case 2: return red ? VenueTargetLightRole.DefenseRed : VenueTargetLightRole.DefenseBlue;
                case 3: return VenueTargetLightRole.BuffRed;
                case 4: return VenueTargetLightRole.BuffBlue;
                case 5: return VenueTargetLightRole.Range;
                default: return VenueTargetLightRole.None;
            }
        }

        /// <summary>新一局 / 换模式时丢掉上一局下发的作用，回到默认分配，等服务器重新下发。</summary>
        public void ResetRoles()
        {
            m_ServerRoles = false;
            m_LastBlood.Clear();
            m_MaxBlood.Clear();
            ApplyDefaultRoles();
        }

        /// <summary>设置页改完位置后立刻生效（未保存）。</summary>
        public void ApplyLayout(VenueTargetLightLayout layout)
        {
            Layout = layout;
            foreach (VenueTargetLightEntry e in layout.lights)
            {
                if (m_Lights.TryGetValue(e.no, out VenueTargetLight light))
                    light.transform.position = new Vector3(e.x, 0f, e.z);
            }
        }

        void Update()
        {
            // 只在有 3D 场馆的场景里摆放；换场景时根节点随场景销毁，回来后重建
            if (VenuePlayerSync.Current == null)
                return;
            if (m_Root == null)
                Rebuild(VenueTargetLightConfig.Load(VenueTargetLightConfig.CurrentMapId));

            if (IsRangeMode != m_RangeMode)
            {
                m_RangeMode = IsRangeMode;
                ResetRoles();
            }
        }

        void Rebuild(VenueTargetLightLayout layout)
        {
            Layout = layout;
            m_Lights.Clear();
            m_LastBlood.Clear();
            m_MaxBlood.Clear();
            m_Root = new GameObject("TargetLights").transform;
            if (m_Catalog == null)
                m_Catalog = Resources.Load<UwbCombatFxCatalog>(CatalogResourcePath);
            if (m_Catalog == null || m_Catalog.targetLightModel == null || layout == null)
            {
                Debug.LogError("[TargetLight] UwbCombatFxCatalog 未绑定靶灯模型，或没有靶灯配置");
                return;
            }

            foreach (VenueTargetLightEntry e in layout.lights)
            {
                if (e.no <= 0 || m_Lights.ContainsKey(e.no))
                    continue;
                GameObject go = Instantiate(m_Catalog.targetLightModel, m_Root);
                go.name = "TargetLight_" + e.no;
                go.transform.position = new Vector3(e.x, 0f, e.z);
                go.transform.localScale = Vector3.one * LightScale;
                var light = go.AddComponent<VenueTargetLight>();
                light.Init(e.no, m_Catalog);
                light.Highlight = e.no == m_SelectedNo;
                m_Lights[e.no] = light;
            }

            m_RangeMode = IsRangeMode;
            ResetRoles();
        }

        void ApplyDefaultRoles()
        {
            foreach (var kv in m_Lights)
            {
                kv.Value.ClearServerColor();
                kv.Value.SetRole(VenueTargetLightConfig.DefaultRole(kv.Key, m_RangeMode));
                kv.Value.Lit = true;
            }
            ApplyVisibility();
        }

        void ApplyVisibility()
        {
            m_Visible.Clear();
            foreach (var kv in m_Lights)
            {
                bool used = kv.Value.Role != VenueTargetLightRole.None;
                kv.Value.gameObject.SetActive(m_ShowAll || used);
                if (used)
                    m_Visible.Add(kv.Value);
            }
        }
    }
}
