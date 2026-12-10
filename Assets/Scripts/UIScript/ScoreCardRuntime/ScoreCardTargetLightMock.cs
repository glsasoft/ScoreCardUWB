using System.Collections.Generic;
using System.Text;
using LetsPiu.Character;
using LetsPiu.Character.Uwb;
using UnityEngine;

namespace LetsPiu.UI.ScoreCardRuntime
{
    /// <summary>
    /// 靶灯 Mock：战斗 Mock 运行期间按服务端 TARGET_LIGHT_STATE 的格式发 MQTT 消息，
    /// 走和真服一样的接收、延迟、短编号映射流程。
    /// 开始时按当前模式的默认分配发每个靶灯的初始状态；之后 BUFF 灯被击中扣血、打空后熄灭并在冷却后恢复，
    /// 其余靶灯随机快闪或熄灭后恢复。
    /// </summary>
    public class ScoreCardTargetLightMock : MonoBehaviour
    {
        const string LogTag = "ScoreCardTargetLightMock";
        const int BuffMaxBlood = 3;
        const float StartDelaySec = 1f;
        const float RefreshDelaySec = 5f;

        class LightState
        {
            public int no;
            public int shortCode;
            public VenueTargetLightRole role;
            public int blood;
            public float restoreAt = -1f;
        }

        readonly List<LightState> m_Lights = new List<LightState>(22);
        bool m_WasOn;
        float m_StartAt;
        float m_NextAction;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            var host = new GameObject("ScoreCardTargetLightMock");
            DontDestroyOnLoad(host);
            host.AddComponent<ScoreCardTargetLightMock>();
        }

        void Update()
        {
            bool on = ScoreCardBattleMockToggle.IsEnabled != null && ScoreCardBattleMockToggle.IsEnabled();
            if (on != m_WasOn)
            {
                m_WasOn = on;
                if (on)
                {
                    m_StartAt = Time.time + StartDelaySec;
                    m_Lights.Clear();
                }
                else
                {
                    m_Lights.Clear();
                    VenueTargetLights.Current?.ResetRoles();
                }
            }

            if (!on)
                return;
            if (m_Lights.Count == 0)
            {
                if (Time.time >= m_StartAt)
                    SendInitialStates();
                return;
            }

            TickRestore();
            if (Time.time < m_NextAction)
                return;
            m_NextAction = Time.time + Random.Range(1.5f, 3f);
            RandomAction();
        }

        void SendInitialStates()
        {
            VenueTargetLights lights = VenueTargetLights.Current;
            if (lights == null || lights.Layout == null)
                return;
            bool range = VenueTargetLights.IsRangeMode;
            foreach (VenueTargetLightEntry e in lights.Layout.lights)
            {
                VenueTargetLightRole role = VenueTargetLightConfig.DefaultRole(e.no, range);
                if (role == VenueTargetLightRole.None)
                    continue;
                var state = new LightState
                {
                    no = e.no,
                    shortCode = VenueTargetLightConfig.ShortCodeOf(e),
                    role = role,
                    blood = IsBuff(role) ? BuffMaxBlood : 0,
                };
                m_Lights.Add(state);
                Fire(state, 1);
            }
            m_NextAction = Time.time + 2f;
        }

        void TickRestore()
        {
            foreach (LightState s in m_Lights)
            {
                if (s.restoreAt < 0f || Time.time < s.restoreAt)
                    continue;
                s.restoreAt = -1f;
                if (IsBuff(s.role))
                    s.blood = BuffMaxBlood;
                Fire(s, 1);
            }
        }

        void RandomAction()
        {
            LightState s = m_Lights[Random.Range(0, m_Lights.Count)];
            if (s.restoreAt >= 0f)
                return;

            if (IsBuff(s.role))
            {
                // 击中扣血（服务端重发常亮并带新血量），打空后熄灭，冷却后刷新
                s.blood--;
                if (s.blood > 0)
                {
                    Fire(s, 1);
                }
                else
                {
                    Fire(s, 0);
                    s.restoreAt = Time.time + RefreshDelaySec;
                }
            }
            else if (s.role == VenueTargetLightRole.Range)
            {
                Fire(s, 0);
                s.restoreAt = Time.time + 4f;
            }
            else
            {
                Fire(s, 3);
                s.restoreAt = Time.time + 1f;
            }
        }

        static bool IsBuff(VenueTargetLightRole role)
        {
            return role == VenueTargetLightRole.BuffRed || role == VenueTargetLightRole.BuffBlue;
        }

        static void Fire(LightState s, int lightState)
        {
            int type;
            int team;
            int color;
            switch (s.role)
            {
                case VenueTargetLightRole.ReviveRed: type = 1; team = 0; color = 1; break;
                case VenueTargetLightRole.ReviveBlue: type = 1; team = 1; color = 3; break;
                case VenueTargetLightRole.DefenseRed: type = 2; team = 0; color = 1; break;
                case VenueTargetLightRole.DefenseBlue: type = 2; team = 1; color = 3; break;
                case VenueTargetLightRole.BuffRed: type = 3; team = 0; color = 1; break;
                case VenueTargetLightRole.BuffBlue: type = 4; team = 1; color = 3; break;
                default: type = 5; team = 0; color = 1; break;
            }

            var sb = new StringBuilder(160);
            sb.Append("{\"id\":").Append(1000 + s.no);
            sb.Append(",\"shortCode\":").Append(s.shortCode);
            sb.Append(",\"groupNo\":0,\"type\":").Append(type);
            sb.Append(",\"teamType\":").Append(team);
            sb.Append(",\"lightState\":").Append(lightState);
            sb.Append(",\"color\":").Append(color);
            sb.Append(",\"blood\":").Append(IsBuff(s.role) ? s.blood.ToString() : "null");
            sb.Append('}');
            ScoreCardMockMqtt.Fire(ScoreCardMockMqtt.BuildEvent("TARGET_LIGHT_STATE", sb.ToString()), LogTag);
        }
    }
}
