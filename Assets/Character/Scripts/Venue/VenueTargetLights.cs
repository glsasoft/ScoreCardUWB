using System.Collections.Generic;
using LetsPiu.Character.Uwb;
using LetsPiu.Common.Network.Model.ScoreCard;
using UnityEngine;

namespace LetsPiu.Character
{
    /// <summary>
    /// 按当前地图的配置摆放 21 个固定编号靶灯，赛前和比赛中都显示。
    /// 每个靶灯的作用和亮灭由服务器按编号下发（消息结构未定，接入口是 SetLight / SetLit / Flash / Break）；
    /// 收到下发之前按模式用 VenueTargetLightConfig.DefaultRole 的默认分配。作用为 None 的靶灯隐藏。
    /// Mock 跑比赛时随机短闪、打碎再亮起。
    /// </summary>
    public class VenueTargetLights : MonoBehaviour
    {
        const string HostName = "VenueTargetLights_Host";
        const string CatalogResourcePath = "UwbCombatFxCatalog";
        const float LightScale = 2.5f;
        const float MockRelightSeconds = 4f;

        public static VenueTargetLights Current { get; private set; }

        /// <summary>当前比分牌模式，由 UI 侧的模式注册表写入。</summary>
        public static string CurrentModeType;

        readonly Dictionary<int, VenueTargetLight> m_Lights = new Dictionary<int, VenueTargetLight>();
        readonly List<VenueTargetLight> m_Visible = new List<VenueTargetLight>();
        readonly List<KeyValuePair<VenueTargetLight, float>> m_MockRelight = new List<KeyValuePair<VenueTargetLight, float>>();
        UwbCombatFxCatalog m_Catalog;
        Transform m_Root;
        bool m_RangeMode;
        bool m_ServerRoles;
        bool m_MockWasOn;
        float m_MockTimer;
        int m_SelectedNo;
        bool m_ShowAll;

        public VenueTargetLightLayout Layout { get; private set; }

        public static bool IsRangeMode => CurrentModeType == ScoreCardGameMode.SpeedShooting;

        /// <summary>设置页调位置时把 21 个靶灯全部显示出来。</summary>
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

        /// <summary>新一局 / 换模式时丢掉上一局下发的作用，回到默认分配，等服务器重新下发。</summary>
        public void ResetRoles()
        {
            m_ServerRoles = false;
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

            TickMock();
        }

        void Rebuild(VenueTargetLightLayout layout)
        {
            Layout = layout;
            m_Lights.Clear();
            m_MockRelight.Clear();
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

        // 服务器消息还没有，Mock 跑比赛时随机演示短闪、打碎后重新亮起
        void TickMock()
        {
            bool mockOn = ScoreCardBattleMockToggle.IsEnabled != null && ScoreCardBattleMockToggle.IsEnabled();
            if (!mockOn || m_ServerRoles)
            {
                if (m_MockWasOn)
                {
                    m_MockWasOn = false;
                    m_MockRelight.Clear();
                    foreach (var kv in m_Lights)
                        kv.Value.Lit = true;
                }
                return;
            }
            m_MockWasOn = true;

            for (int i = m_MockRelight.Count - 1; i >= 0; i--)
            {
                if (Time.time < m_MockRelight[i].Value)
                    continue;
                if (m_MockRelight[i].Key != null)
                    m_MockRelight[i].Key.Lit = true;
                m_MockRelight.RemoveAt(i);
            }

            m_MockTimer -= Time.deltaTime;
            if (m_MockTimer > 0f || m_Visible.Count == 0)
                return;
            m_MockTimer = Random.Range(1.5f, 3f);

            VenueTargetLight light = m_Visible[Random.Range(0, m_Visible.Count)];
            if (!light.Lit)
                return;
            if (Random.value < 0.6f)
            {
                light.Flash();
            }
            else
            {
                light.Break();
                m_MockRelight.Add(new KeyValuePair<VenueTargetLight, float>(light, Time.time + MockRelightSeconds));
            }
        }
    }
}
