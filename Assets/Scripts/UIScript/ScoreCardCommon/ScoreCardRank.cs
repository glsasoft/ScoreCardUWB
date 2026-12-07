using Cysharp.Threading.Tasks;
using DG.Tweening;
using LetsPiu.Base;
using LetsPiu.Common.Network.Model.ScoreCard;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace LetsPiu.UI
{
    public class ScoreCardRank : MonoBehaviour
    {
        ResLoader resLoader = null;
        Dictionary<string, GameObject> alreadyLoaded = new Dictionary<string, GameObject>();

        int m_baseOrder = 0;
        float m_lastSpeed = 1;

        private void Awake()
        {
            if (resLoader == null)
                resLoader = new ResLoader();
        }

        private void OnDestroy()
        {
            resLoader.ReleaseAll();
        }

        public bool ShowRank(ScoreCardPlayerRank rank)
        {
            if (resLoader == null) resLoader = new ResLoader();

            string prefabName = GetPrefabName(rank);
            if (string.IsNullOrEmpty(prefabName)) return false;

            foreach (var pair in alreadyLoaded)
            {
                pair.Value.SafeSetActive(pair.Key == prefabName);
            }
            if (alreadyLoaded.ContainsKey(prefabName)) return true;

            resLoader.AddRes(prefabName, ResType.Prefab, resName =>
            {
                var handle = resLoader.GetAsset(resName);
                var obj = handle.AssetObject as GameObject;
                if (obj != null)
                {
                    var go = Instantiate(obj, transform);
                    alreadyLoaded.Add(prefabName, go);
                    EffectUtility.SetEffectOrder(go, m_baseOrder, null, null);
                    if (!Mathf.Approximately(m_lastSpeed, 1)) ChangeTweenSpeed(go);
                }
                handle.Release();
            });
            resLoader.StartLoad().Forget();

            return true;
        }

        public void SetEffectOrder(int baseOrder)
        {
            m_baseOrder = baseOrder;

            List<Renderer> renderers = new List<Renderer>();
            foreach (var obj in alreadyLoaded.Values)
            {
                EffectUtility.SetEffectOrder(obj, m_baseOrder, renderers, null);
            }
        }

        public void SetTweenSpeed(float speed)
        {
            if (speed < 0) return;
            if (Mathf.Approximately(speed, m_lastSpeed)) return;

            m_lastSpeed = speed;

            foreach (var obj in alreadyLoaded.Values)
            {
                ChangeTweenSpeed(obj);
            }
        }

        void ChangeTweenSpeed(GameObject go)
        {
            var tweenAlpha = go.GetComponent<TweenEffectAlpha>();
            if (tweenAlpha && tweenAlpha.tween != null)
            {
                if (tweenAlpha.tween.active) tweenAlpha.tween.Kill();
                tweenAlpha.duration /= m_lastSpeed;

                if (go.activeInHierarchy && tweenAlpha.enabled)
                {
                    tweenAlpha.enabled = false;
                    tweenAlpha.enabled = true;
                }
            }
        }

        public GameObject GetCurrentRankObject()
        {
            foreach (var obj in alreadyLoaded.Values)
            {
                if (obj.activeSelf)
                    return obj;
            }
            return null;
        }

        private string GetPrefabName(ScoreCardPlayerRank rank)
        {
            if (rank == null) return null;

            switch (rank.TierEnum)
            {
                case ScoreCardRankTier.Bronze:
                    return rank.StarEnum switch
                    {
                        ScoreCardRankStar.One => "VFX_Icon_Medals_Bronze01",
                        ScoreCardRankStar.Two => "VFX_Icon_Medals_Bronze02",
                        ScoreCardRankStar.Three => "VFX_Icon_Medals_Bronze03",
                        ScoreCardRankStar.Four => "VFX_Icon_Medals_Bronze04",
                        ScoreCardRankStar.Five => "VFX_Icon_Medals_Bronze05",
                        _ => null,
                    };
                case ScoreCardRankTier.Silver:
                    return rank.StarEnum switch
                    {
                        ScoreCardRankStar.One => "VFX_Icon_Medals_Silver01",
                        ScoreCardRankStar.Two => "VFX_Icon_Medals_Silver02",
                        ScoreCardRankStar.Three => "VFX_Icon_Medals_Silver03",
                        ScoreCardRankStar.Four => "VFX_Icon_Medals_Silver04",
                        ScoreCardRankStar.Five => "VFX_Icon_Medals_Silver05",
                        _ => null,
                    };
                case ScoreCardRankTier.Gold:
                    return rank.StarEnum switch
                    {
                        ScoreCardRankStar.One => "VFX_Icon_Medals_Gold01",
                        ScoreCardRankStar.Two => "VFX_Icon_Medals_Gold02",
                        ScoreCardRankStar.Three => "VFX_Icon_Medals_Gold03",
                        ScoreCardRankStar.Four => "VFX_Icon_Medals_Gold04",
                        ScoreCardRankStar.Five => "VFX_Icon_Medals_Gold05",
                        _ => null,
                    };
                case ScoreCardRankTier.Platinum:
                    return rank.StarEnum switch
                    {
                        ScoreCardRankStar.One => "VFX_Icon_Medals_Platinum01",
                        ScoreCardRankStar.Two => "VFX_Icon_Medals_Platinum02",
                        ScoreCardRankStar.Three => "VFX_Icon_Medals_Platinum03",
                        ScoreCardRankStar.Four => "VFX_Icon_Medals_Platinum04",
                        ScoreCardRankStar.Five => "VFX_Icon_Medals_Platinum05",
                        _ => null,
                    };
                case ScoreCardRankTier.Diamond:
                    return rank.StarEnum switch
                    {
                        ScoreCardRankStar.One => "VFX_Icon_Medals_Diamond01",
                        ScoreCardRankStar.Two => "VFX_Icon_Medals_Diamond02",
                        ScoreCardRankStar.Three => "VFX_Icon_Medals_Diamond03",
                        ScoreCardRankStar.Four => "VFX_Icon_Medals_Diamond04",
                        ScoreCardRankStar.Five => "VFX_Icon_Medals_Diamond05",
                        _ => null,
                    };
                case ScoreCardRankTier.Grandmaster:
                    return rank.StarEnum switch
                    {
                        ScoreCardRankStar.One => "VFX_Icon_Medals_Master01",
                        ScoreCardRankStar.Two => "VFX_Icon_Medals_Master02",
                        ScoreCardRankStar.Three => "VFX_Icon_Medals_Master03",
                        ScoreCardRankStar.Four => "VFX_Icon_Medals_Master04",
                        ScoreCardRankStar.Five => "VFX_Icon_Medals_Master05",
                        _ => null,
                    };
                case ScoreCardRankTier.King:
                    return "VFX_Icon_Medals_Champion";
                default:
                    return null;
            }
        }
    }
}
