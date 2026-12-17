using System.Collections.Generic;
using Coffee.UIExtensions;
using UnityEngine;

namespace LetsPiu.UI
{
    /// <summary>顶栏自己用脚本按局部坐标摆放、改缩放的粒子（如大逃杀时间条流光），不能再被整体缩放，实现它即可排除。</summary>
    public interface IUwbParticleFitExempt
    {
        bool IsExempt(ParticleSystem system);
    }

    /// <summary>
    /// 模式顶栏里的普通 ParticleSystem（Scaling Mode = Local）尺寸不跟父节点缩放，
    /// 是按 ScoreCardUnity 根画布缩放 OriginalCanvasScale 做的绝对大小；UWB 把顶栏整体缩小后 UI 变小、粒子没变，
    /// 相对卡片就偏大。这里按「当前顶栏世界缩放 / 原版画布缩放」把这些粒子自己的缩放同比例缩小。
    /// UIParticle 下的粒子由 UIParticle 自己处理，不在这里改。
    /// </summary>
    public class UwbTopBarParticleFit : MonoBehaviour
    {
        readonly List<ParticleSystem> m_Systems = new List<ParticleSystem>(32);
        readonly List<Transform> m_Followers = new List<Transform>(32);
        float m_AppliedFactor = 1f;
        bool m_Collected;

        /// <summary>按当前顶栏缩放校正粒子；宿主在实例化并对齐缩放之后调用一次，之后缩放变化时自动重算。</summary>
        public void Fit()
        {
            Collect();
            float factor = transform.lossyScale.x / UwbScoreBar.OriginalCanvasScale;
            if (factor < 0.0001f || Mathf.Approximately(factor, m_AppliedFactor))
                return;

            float ratio = factor / m_AppliedFactor;
            m_AppliedFactor = factor;

            // 粒子自身缩放变了，挂在它下面的子节点世界位置也会被带着缩放，先记下世界位置，改完再放回去。
            var worldPositions = new Vector3[m_Followers.Count];
            for (int i = 0; i < m_Followers.Count; i++)
                worldPositions[i] = m_Followers[i].position;

            for (int i = 0; i < m_Systems.Count; i++)
                m_Systems[i].transform.localScale *= ratio;

            for (int i = 0; i < m_Followers.Count; i++)
                m_Followers[i].position = worldPositions[i];
        }

        void OnEnable()
        {
            Fit();
        }

        void LateUpdate()
        {
            Fit();
        }

        void Collect()
        {
            if (m_Collected)
                return;
            m_Collected = true;

            var all = GetComponentsInChildren<ParticleSystem>(true);
            var exempt = GetComponentInChildren<IUwbParticleFitExempt>(true);
            for (int i = 0; i < all.Length; i++)
            {
                ParticleSystem ps = all[i];
                if (ps.main.scalingMode != ParticleSystemScalingMode.Local)
                    continue;
                if (ps.GetComponentInParent<UIParticle>(true) != null)
                    continue;
                if (exempt != null && exempt.IsExempt(ps))
                    continue;
                m_Systems.Add(ps);
            }

            // 只有粒子节点下面的子节点会被带着缩放，其余节点不受影响。
            for (int i = 0; i < m_Systems.Count; i++)
            {
                Transform root = m_Systems[i].transform;
                for (int c = 0; c < root.childCount; c++)
                    AddFollowers(root.GetChild(c));
            }
        }

        void AddFollowers(Transform t)
        {
            if (!m_Followers.Contains(t))
                m_Followers.Add(t);
            for (int i = 0; i < t.childCount; i++)
                AddFollowers(t.GetChild(i));
        }
    }
}
