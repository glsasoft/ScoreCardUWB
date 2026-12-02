using System.Collections.Generic;
using UnityEngine;
using YooAsset;

namespace LetsPiu
{
    [DisallowMultipleComponent]
    public class AssetNode : MonoBehaviour, ISerializationCallbackReceiver
    {
        private static int playSession;
        private static bool playing;
        private static uint startId;
        private static AssetNodeWatcher watcher;
        private static readonly Dictionary<HandleBase, uint> handleToIdMap = new Dictionary<HandleBase, uint>();
        private static readonly Dictionary<uint, HandleBase> idToHandleMap = new Dictionary<uint, HandleBase>();
        private static readonly Dictionary<uint, int> countMap = new Dictionary<uint, int>();
        private static readonly List<Record> records = new List<Record>();

        private sealed class Record
        {
            public AssetNode node;
            public List<uint> held;
            public bool awoken;
            public bool released;
        }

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

            EnsureSession();
            EnsureWatcher();

            uint handleId;
            if (!handleToIdMap.TryGetValue(handle, out handleId))
            {
                handleId = ++startId;
                handleToIdMap[handle] = handleId;
                idToHandleMap[handleId] = handle;
            }

            AssetNode node = attachedObj.GetComponent<AssetNode>();
            if (node == null)
                node = attachedObj.AddComponent<AssetNode>();

            node.boundSession = playSession;
            node.Bind(handleId);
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

            node.ReleaseOwned();
            Object.DestroyImmediate(node);
        }

        private static void EnsureSession()
        {
            playing = true;
            if (playSession != 0)
                return;

            playSession = System.Guid.NewGuid().GetHashCode();
            if (playSession == 0)
                playSession = 1;
        }

        private static void EnsureWatcher()
        {
            if (watcher != null)
                return;

            var go = new GameObject("[AssetNodeWatcher]");
            go.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(go);
            watcher = go.AddComponent<AssetNodeWatcher>();
        }

        private static void AddCount(uint handleId)
        {
            if (countMap.TryGetValue(handleId, out int count))
                countMap[handleId] = count + 1;
            else
                countMap[handleId] = 1;
        }

        private static void ReleaseOne(uint handleId)
        {
            if (!countMap.TryGetValue(handleId, out int count))
                return;

            count--;
            if (count > 0)
            {
                countMap[handleId] = count;
                return;
            }

            countMap.Remove(handleId);
            ReleaseHandle(handleId);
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

        private static void ReleaseRecord(Record record)
        {
            if (record == null)
                return;

            if (!record.released)
            {
                record.released = true;
                List<uint> held = record.held;
                if (held != null)
                {
                    for (int i = 0; i < held.Count; i++)
                        ReleaseOne(held[i]);
                    held.Clear();
                }
            }

            records.Remove(record);
        }

        internal static void SweepDestroyed()
        {
            for (int i = records.Count - 1; i >= 0; i--)
            {
                if (i >= records.Count)
                    continue;

                Record record = records[i];
                if (record.node == null)
                    ReleaseRecord(record);
            }
        }

        internal static void ReleaseNeverAwoken()
        {
            playing = false;
            for (int i = records.Count - 1; i >= 0; i--)
            {
                if (i >= records.Count)
                    continue;

                Record record = records[i];
                if (!record.awoken)
                    ReleaseRecord(record);
            }
        }

        [HideInInspector]
        [SerializeField]
        private int boundSession;

        [HideInInspector]
        [SerializeField]
        private List<uint> handleIds = new List<uint>();

        private List<uint> held;
        private Record record;
        private bool awoken;

        public void OnBeforeSerialize()
        {
        }

        public void OnAfterDeserialize()
        {
            // 未激活的克隆体不会 Awake。反序列化时计入本次运行仍然有效的 id。
            HoldSerializedIds();
        }

        private void Awake()
        {
            hideFlags = HideFlags.NotEditable;
            awoken = true;
            if (record != null)
                record.awoken = true;
        }

        private void OnDestroy()
        {
            ReleaseOwned();
        }

        private void Bind(uint handleId)
        {
            if (handleIds == null)
                handleIds = new List<uint>();
            if (held == null)
                held = new List<uint>();

            if (!handleIds.Contains(handleId))
                handleIds.Add(handleId);

            if (!held.Contains(handleId))
            {
                held.Add(handleId);
                AddCount(handleId);
            }

            Track();
        }

        private void HoldSerializedIds()
        {
            if (!playing || playSession == 0 || boundSession != playSession)
                return;
            if (handleIds == null || handleIds.Count == 0)
                return;

            if (held == null)
                held = new List<uint>();

            for (int i = 0; i < handleIds.Count; i++)
            {
                uint id = handleIds[i];
                if (held.Contains(id))
                    continue;
                if (!idToHandleMap.ContainsKey(id))
                    continue;

                held.Add(id);
                AddCount(id);
            }

            Track();
        }

        private void Track()
        {
            if (record != null || held == null || held.Count == 0)
                return;

            record = new Record { node = this, held = held, awoken = awoken };
            records.Add(record);
        }

        private void ReleaseOwned()
        {
            if (record != null)
                ReleaseRecord(record);
        }
    }

    public sealed class AssetNodeWatcher : MonoBehaviour
    {
        private void LateUpdate()
        {
            AssetNode.SweepDestroyed();
        }

        private void OnApplicationQuit()
        {
            AssetNode.ReleaseNeverAwoken();
        }
    }
}
