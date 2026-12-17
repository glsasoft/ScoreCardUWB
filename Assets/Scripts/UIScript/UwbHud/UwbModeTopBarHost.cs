using System.Collections.Generic;
using LetsPiu.Common.Network.Model.ScoreCard;
using LetsPiu.UI.ScoreCardCommon;
using LetsPiu.UI.ScoreCardRuntime;
using UnityEngine;

namespace LetsPiu.UI
{
    /// <summary>
    /// 挂在 UwbHudTopBarRoot 上：积分顶栏包一层 + 按需加载各模式顶栏，按 modeType 显隐。
    /// </summary>
    public class UwbModeTopBarHost : MonoBehaviour
    {
        const string ScoreRootName = "ScoreModeTopBar";

        static readonly string[] ScoreChildNames = { "UwbScoreBar", "TopBar" };

        static readonly (string modeType, string resourceName)[] ModePrefabs =
        {
            (ScoreCardGameMode.Annihilation, "UwbModeTopBars/AnnihilationModeFightTopbar_02"),
            (ScoreCardGameMode.SuperCaptain, "UwbModeTopBars/SuperCaptainModeNvNFightTopbar"),
            (ScoreCardGameMode.Alliance, "UwbModeTopBars/AllianceModeFightTopbar"),
            (ScoreCardGameMode.Zombie, "UwbModeTopBars/ZombieModeFightTopbar"),
            (ScoreCardGameMode.BattleRoyale, "UwbModeTopBars/BattleRoyaleModeFightTopbar"),
            (ScoreCardGameMode.SpeedShooting, "UwbModeTopBars/SpeedShootingFightTopbar"),
        };

        public static UwbModeTopBarHost Current { get; private set; }

        readonly List<ScoreCardTopBarBase> m_Bars = new List<ScoreCardTopBarBase>(8);
        string m_AppliedMode;

        void OnDestroy()
        {
            if (Current == this)
                Current = null;
        }

        /// <summary>比赛结束（含玩家全灭等提前结束）：所有模式顶栏停止倒计时。</summary>
        public void NotifyMatchEnded()
        {
            for (int i = 0; i < m_Bars.Count; i++)
            {
                if (m_Bars[i] != null)
                    m_Bars[i].OnMatchEnded();
            }
        }

        /// <summary>回到赛前等待：所有模式顶栏的倒计时恢复默认。</summary>
        public void NotifyReturnToPreMatch()
        {
            for (int i = 0; i < m_Bars.Count; i++)
            {
                if (m_Bars[i] != null)
                    m_Bars[i].OnReturnToPreMatch();
            }
        }

        void Awake()
        {
            Current = this;
            EnsureScoreRoot();
            EnsureModeBars();
            CollectBars();
            DropTaskBar();
            ApplyCurrentMode(force: true);
        }

        const float TaskBarDrop = 50f;

        /// <summary>任务说明条在各模式顶栏下方，统一下移避免和模式条重叠。</summary>
        void DropTaskBar()
        {
            var task = transform.Find("TaskBar") as RectTransform;
            if (task == null)
                return;
            var pos = task.anchoredPosition;
            if (pos.y <= -TaskBarDrop + 0.5f)
                return;
            pos.y -= TaskBarDrop;
            task.anchoredPosition = pos;
        }

        void OnEnable()
        {
            EventManager.Instance.AddEvent<ScoreCardMatchData>(EventMsg.ScoreCardMatchDataEvent, OnMatchData);
            ApplyCurrentMode(force: true);
        }

        void OnDisable()
        {
            EventManager.Instance.RemoveEvent<ScoreCardMatchData>(EventMsg.ScoreCardMatchDataEvent, OnMatchData);
        }

        void LateUpdate()
        {
            if (m_AppliedMode != ScoreCardModeRegistry.Current.modeType)
                ApplyCurrentMode(force: true);
        }

        void OnMatchData(ScoreCardMatchData _)
        {
            ApplyCurrentMode(force: false);
        }

        public void ApplyCurrentMode(bool force)
        {
            string mode = ScoreCardModeRegistry.Current.modeType;
            if (!force && mode == m_AppliedMode)
                return;
            m_AppliedMode = mode;
            if (m_Bars.Count == 0)
                CollectBars();
            ScoreCardTopBarSwitcher.ApplyForCurrentMode(m_Bars.ToArray());
        }

        void EnsureScoreRoot()
        {
            if (GetComponentInChildren<UwbScoreModeTopBarAdapter>(true) != null)
                return;

            Transform scoreRootTf = transform.Find(ScoreRootName);
            RectTransform scoreRt;
            if (scoreRootTf == null)
            {
                var scoreRoot = new GameObject(ScoreRootName, typeof(RectTransform));
                scoreRt = scoreRoot.GetComponent<RectTransform>();
                scoreRt.SetParent(transform, false);
                scoreRt.anchorMin = Vector2.zero;
                scoreRt.anchorMax = Vector2.one;
                scoreRt.offsetMin = Vector2.zero;
                scoreRt.offsetMax = Vector2.zero;
                scoreRt.localScale = Vector3.one;
                scoreRt.SetAsFirstSibling();

                // 任务说明条跨模式共用，先从 TopBar 挪到 Host 根，避免切非积分模式时被关掉
                Transform topBarTf = transform.Find("TopBar");
                Transform taskBar = topBarTf != null ? topBarTf.Find("TaskBar") : null;
                if (taskBar != null)
                    taskBar.SetParent(transform, true);

                for (int i = 0; i < ScoreChildNames.Length; i++)
                {
                    Transform child = transform.Find(ScoreChildNames[i]);
                    if (child != null)
                        child.SetParent(scoreRt, true);
                }
            }
            else
            {
                scoreRt = scoreRootTf as RectTransform;
            }

            var adapter = scoreRt.GetComponent<UwbScoreModeTopBarAdapter>();
            if (adapter == null)
                adapter = scoreRt.gameObject.AddComponent<UwbScoreModeTopBarAdapter>();
            SetModeType(adapter, ScoreCardGameMode.Score);
        }

        void EnsureModeBars()
        {
            for (int i = 0; i < ModePrefabs.Length; i++)
            {
                string modeType = ModePrefabs[i].modeType;
                if (HasBarForMode(modeType))
                    continue;

                var prefab = Resources.Load<GameObject>(ModePrefabs[i].resourceName);
                if (prefab == null)
                {
                    Debug.LogWarning("[UwbModeTopBarHost] 缺少 Resources 预制体：" + ModePrefabs[i].resourceName);
                    continue;
                }

                var go = Instantiate(prefab, transform, false);
                go.name = prefab.name;
                RemoveStrayComponents(go);
                AlignToScoreBar(go.transform as RectTransform);
                FitParticles(go);

                var bar = go.GetComponent<ScoreCardTopBarBase>();
                if (bar == null)
                    bar = go.GetComponentInChildren<ScoreCardTopBarBase>(true);
                if (bar != null)
                    SetModeType(bar, modeType);
                go.SetActive(false);
            }
        }

        /// <summary>
        /// SCU 顶栏预制体按 4390 宽设计；UWB 积分条已按 PSD 缩放，专属顶栏沿用同一套锚点/缩放/位置。
        /// </summary>
        void AlignToScoreBar(RectTransform rt)
        {
            if (rt == null)
                return;

            var scoreBar = GetComponentInChildren<UwbScoreBar>(true);
            var src = scoreBar != null ? scoreBar.transform as RectTransform : null;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            if (src != null)
            {
                rt.anchoredPosition = src.anchoredPosition;
                rt.localScale = src.localScale;
            }
            else
            {
                rt.anchoredPosition = Vector2.zero;
                rt.localScale = Vector3.one * 0.36f;
            }
        }

        /// <summary>顶栏缩小后，Local 缩放模式的普通粒子要跟着按比例缩小，见 UwbTopBarParticleFit。</summary>
        static void FitParticles(GameObject go)
        {
            var fit = go.GetComponent<UwbTopBarParticleFit>();
            if (fit == null)
                fit = go.AddComponent<UwbTopBarParticleFit>();
            fit.Fit();
        }

        static void RemoveStrayComponents(GameObject go)
        {
            var lights = go.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++)
                Destroy(lights[i].gameObject);
        }

        bool HasBarForMode(string modeType)
        {
            var bars = GetComponentsInChildren<ScoreCardTopBarBase>(true);
            for (int i = 0; i < bars.Length; i++)
            {
                if (bars[i] != null && bars[i].ModeType == modeType)
                    return true;
            }
            return false;
        }

        void CollectBars()
        {
            m_Bars.Clear();
            var bars = GetComponentsInChildren<ScoreCardTopBarBase>(true);
            for (int i = 0; i < bars.Length; i++)
            {
                if (bars[i] != null)
                    m_Bars.Add(bars[i]);
            }
        }

        static void SetModeType(ScoreCardTopBarBase bar, string modeType)
        {
            if (bar == null)
                return;
            var field = typeof(ScoreCardTopBarBase).GetField(
                "modeType",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (field != null)
                field.SetValue(bar, modeType);
        }
    }
}
