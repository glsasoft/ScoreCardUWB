using System.Collections.Generic;
using UnityEngine;
using YooAsset;

namespace LetsPiu
{
    [DisallowMultipleComponent]
    public class AssetNode : MonoBehaviour
    {
        private static uint startId = 0;
        private static Dictionary<HandleBase, uint> handleToIdMap = new Dictionary<HandleBase, uint>();
        private static Dictionary<uint, HandleBase> idToHandleMap = new Dictionary<uint, HandleBase>();
        private static Dictionary<uint, int> countMap = new Dictionary<uint, int>();

        public static void AddHandle(HandleBase handle, GameObject attachedObj)
        {
            if (!Application.isPlaying)
                return;

            if (handle == null)
                return;

            if (attachedObj == null)
            {
                if (!handleToIdMap.ContainsKey(handle))
                {
                    // 资源句柄释放可以减少该资源的引用计数，当资源引用计数为零的时候，可以使用资源卸载方法卸载资源包。
                    handle.Dispose();
                }
                Debug.LogError(handle.GetType().Name + " Address: " + handle.GetAssetInfo().Address + " 附加的GameObject为Null");
                return;
            }

            uint handleId = 0;
            if (handleToIdMap.TryGetValue(handle, out uint existId))
            {
                handleId = existId;
            }
            else
            {
                handleId = ++startId;
            }

            handleToIdMap[handle] = handleId;
            idToHandleMap[handleId] = handle;

            AssetNode node = attachedObj.GetComponent<AssetNode>();
            if (node == null)
            {
                node = attachedObj.AddComponent<AssetNode>();
            }

            if (!node.handleIds.Contains(handleId))
            {
                node.handleIds.Add(handleId);

                if (node.m_IsAwaked)
                {
                    if (countMap.TryGetValue(handleId, out int count))
                        countMap[handleId] = count + 1;
                    else
                        countMap[handleId] = 1;
                }
            }
        }

        public static void DisposeHandle(GameObject obj)
        {
            if (!Application.isPlaying)
                return;

            if (obj == null)
                return;

            AssetNode node = obj.GetComponent<AssetNode>();
            if (node == null)
                return;

            Object.DestroyImmediate(node);
        }

        private static void ReleaseHandle(uint handleId)
        {
            if (idToHandleMap.TryGetValue(handleId, out var handle))
            {
                // 资源句柄释放可以减少该资源的引用计数，当资源引用计数为零的时候，可以使用资源卸载方法卸载资源包。
                handle.Dispose();
                handleToIdMap.Remove(handle);
                idToHandleMap.Remove(handleId);
            }
        }


        [HideInInspector]
        [SerializeField]
        private List<uint> handleIds = new List<uint>();

        private bool m_IsAwaked = false;

        private void Awake()
        {
            //this.hideFlags = HideFlags.HideInInspector;
            this.hideFlags = HideFlags.NotEditable;

            m_IsAwaked = true;

            foreach (uint id in handleIds)
            {
                if (countMap.TryGetValue(id, out int count))
                    countMap[id] = count + 1;
                else
                    countMap[id] = 1;
            }
        }

        private void OnDestroy()
        {
            foreach (uint id in handleIds)
            {
                if (countMap.TryGetValue(id, out int count))
                {
                    countMap[id] = --count;
                    if (count <= 0)
                    {
                        countMap.Remove(id);
                        ReleaseHandle(id);
                    }
                }
            }
        }

        ~AssetNode()
        {
            if (!m_IsAwaked)
            {
                foreach (uint id in handleIds)
                {
                    if (countMap.TryGetValue(id, out int count))
                    {
                        if (count <= 0)
                        {
                            countMap.Remove(id);
                            ReleaseHandle(id);
                        }
                    }
                }
            }
        }
    }
}