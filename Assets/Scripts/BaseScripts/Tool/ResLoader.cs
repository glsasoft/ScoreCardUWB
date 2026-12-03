using UnityEngine;
using System;
using System.Collections.Generic;
using YooAsset;
using Cysharp.Threading.Tasks;
using UnityEngine.U2D;
using System.Threading;
using LetsPiu.Base.BaseScripts.Define;

namespace LetsPiu
{
    public class ResLoader
    {
        List<string> m_LoadList = new();
        List<string> m_WaitingList = new();
        List<string> m_LoadingList = new();

        Dictionary<string, Action<string>> m_ResCallBacks;
        Dictionary<string, HandleBase> m_HandleMap = new();

        ResourcePackage m_DefaultPackage;

        CancellationTokenSource m_CancelToken;
        int m_Version;
        bool m_Releasing;

        public AssetHandle GetAsset(string path)
        {
            if (string.IsNullOrEmpty(path) || m_Releasing)
                return null;

            if (m_HandleMap.TryGetValue(path, out var existing))
            {
                if (existing != null && existing.IsValid && existing.Status == EOperationStatus.Succeed)
                    return existing as AssetHandle;

                m_HandleMap.Remove(path);
                ReleaseHandle(existing);
            }
            return null;
        }

        public ResLoader()
        {
            HandleWatch.Register(this);
            try
            {
                m_DefaultPackage = YooAssets.GetPackage(Constants.DEFAULT_PACKAGE);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }

        // 加载进度
        public float progress
        {
            get
            {
                if (m_LoadList.Count <= 0)
                {
                    return 1;
                }
                else
                {
                    return (float)m_LoadList.Count / (m_WaitingList.Count + m_LoadingList.Count + m_LoadList.Count);
                }
            }
        }

        // 是否加载完成
        public bool isFinish { get { return (m_WaitingList.Count + m_LoadingList.Count) <= 0; } }

        public void AddRes(string resName, ResType resType)
        {
            if (string.IsNullOrEmpty(resName))
            {
                Debug.LogWarning("[ResLoader:AddRes]can't add res with name empty.");
                return;
            }

            var key = GetResKey(resName, resType);

            // 已经在加载或者已经加载
            if (FindInList(m_LoadList, key) >= 0 || FindInList(m_LoadingList, key) >= 0)
            {
                return;
            } 

            if (FindInList(m_WaitingList, key) < 0)
            {
                m_WaitingList.Add(key);
            }
        }

        public void AddRes(string resName, ResType resType, Action<string> callBack)
        {
            var key = GetResKey(resName, resType);

            if (callBack != null)
            {
                // 资源已经加载完成，直接回调
                if (FindInList(m_LoadList, key) >= 0)
                {
                    try
                    {
                        callBack(resName);
                    }
                    catch (System.Exception ex)
                    {
                        Debug.LogException(ex);
                    }
                }
                else
                {
                    if (m_ResCallBacks == null)
                    {
                        m_ResCallBacks = new Dictionary<string, Action<string>>();
                    }

                    m_ResCallBacks[key] = callBack;
                }
            }

            AddRes(resName, resType);
        }

        public async UniTask StartLoad(Action callBack = null)
        {
            if (this.isFinish)
            {
                InvokeCallBack(callBack);
                return;
            }

            var pending = new List<string>(m_WaitingList);
            m_WaitingList.Clear();
            for (int i = 0; i < pending.Count; i++)
            {
                if (string.IsNullOrEmpty(pending[i]))
                    continue;
                LoadAsync(pending[i]).Forget();
            }

            var token = EnsureCancelToken();
            try
            {
                await UniTask.WaitUntil(() => m_LoadingList.Count <= 0, cancellationToken: token);
                if (token.IsCancellationRequested)
                    return;
                InvokeCallBack(callBack);
            }
            catch (OperationCanceledException)
            {
            }
        }

        void InvokeCallBack(Action callBack)
        {
            try
            {
                callBack?.Invoke();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }

        public void ReleaseAll()
        {
            if (m_Releasing)
                return;

            m_Releasing = true;
            m_Version++;
            m_WaitingList.Clear();
            m_LoadingList.Clear();
            m_LoadList.Clear();
            if (m_ResCallBacks != null)
                m_ResCallBacks.Clear();

            HandleWatch.UntrackAll(this);
            foreach (var pair in m_HandleMap)
            {
                var handle = pair.Value;
                if (handle != null && handle.IsValid)
                    handle.Release();
            }
            m_HandleMap.Clear();

            var tokenSource = m_CancelToken;
            m_CancelToken = null;
            if (tokenSource != null && !tokenSource.IsCancellationRequested)
                tokenSource.Cancel();

            m_Releasing = false;
        }

        int FindInList(List<string> fullNameList, string resKey)
        {
            for (int i = 0; i < fullNameList.Count; ++i)
            {
                if (fullNameList[i] == resKey)
                    return i;
            }
            return -1;
        }

        async UniTask LoadAsync(string addressKey)
        {
            if (m_Releasing || m_LoadingList.Contains(addressKey))
                return;

            int version = m_Version;
            m_LoadingList.Add(addressKey);
            HandleBase handle = null;
            try
            {
                (string address, ResType type) = GetAddressAndType(addressKey);
                if (m_HandleMap.TryGetValue(address, out var cached)
                    && cached != null && cached.IsValid && cached.Status == EOperationStatus.Succeed)
                {
                    InvokeResCallback(addressKey, address);
                    CommitLoaded(addressKey, version);
                    return;
                }

                if (m_DefaultPackage == null)
                {
                    Debug.LogError("[ResLoader] package is null. ResName: " + address);
                    DropCallback(addressKey);
                    return;
                }

                bool locationValid;
                try
                {
                    locationValid = m_DefaultPackage.CheckLocationValid(address);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                    DropCallback(addressKey);
                    return;
                }

                if (!locationValid)
                {
                    DropCallback(addressKey);
                    Debug.LogError($"[ResLoader] has no valid Res. ResName: {address}");
                    return;
                }

                handle = CreateHandle(address, type);
                if (handle == null)
                {
                    InvokeResCallback(addressKey, address);
                    CommitLoaded(addressKey, version);
                    return;
                }

                var token = EnsureCancelToken();
                await UniTask.WaitUntil(() => !handle.IsValid || handle.IsDone, cancellationToken: token);

                if (version != m_Version || !m_LoadingList.Contains(addressKey))
                {
                    ReleaseHandle(handle);
                    return;
                }

                if (!handle.IsValid || handle.Status != EOperationStatus.Succeed)
                {
                    string error = handle.IsValid ? handle.LastError : string.Empty;
                    Debug.LogError($"[ResLoader] load failed. ResName: {address} {error}");
                    ReleaseHandle(handle);
                    DropCallback(addressKey);
                    return;
                }

                m_HandleMap[address] = handle;
                HandleWatch.Track(this, handle);
                InvokeResCallback(addressKey, address);
                CommitLoaded(addressKey, version);
            }
            catch (OperationCanceledException)
            {
                ReleaseHandle(handle);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                ReleaseHandle(handle);
                DropCallback(addressKey);
            }
            finally
            {
                m_LoadingList.Remove(addressKey);
            }
        }

        HandleBase CreateHandle(string address, ResType type)
        {
            switch (type)
            {
                case ResType.UIAltas:
                    return m_DefaultPackage.LoadAssetAsync<SpriteAtlas>(address);
                case ResType.Texture:
                    return m_DefaultPackage.LoadAssetAsync<Texture>(address);
                case ResType.Scene:
                    return m_DefaultPackage.LoadSceneAsync(address);
                case ResType.Prefab:
                    return m_DefaultPackage.LoadAssetAsync<GameObject>(address);
                case ResType.AudioClip:
                    return m_DefaultPackage.LoadAssetAsync<AudioClip>(address);
                default:
                    return null;
            }
        }

        CancellationToken EnsureCancelToken()
        {
            if (m_CancelToken == null || m_CancelToken.IsCancellationRequested)
                m_CancelToken = new CancellationTokenSource();
            return m_CancelToken.Token;
        }

        void CommitLoaded(string addressKey, int version)
        {
            if (version != m_Version || !m_LoadingList.Contains(addressKey))
                return;
            if (FindInList(m_LoadList, addressKey) < 0)
                m_LoadList.Add(addressKey);
        }

        void InvokeResCallback(string addressKey, string address)
        {
            if (m_ResCallBacks == null || !m_ResCallBacks.TryGetValue(addressKey, out var action))
                return;

            try
            {
                action?.Invoke(address);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }

            m_ResCallBacks.Remove(addressKey);
        }

        void DropCallback(string addressKey)
        {
            if (m_ResCallBacks != null)
                m_ResCallBacks.Remove(addressKey);
        }

        void ReleaseHandle(HandleBase handle)
        {
            if (handle == null)
                return;

            HandleWatch.Untrack(this, handle);
            string mappedAddress = null;
            foreach (var pair in m_HandleMap)
            {
                if (pair.Value == handle)
                {
                    mappedAddress = pair.Key;
                    break;
                }
            }
            if (mappedAddress != null)
                m_HandleMap.Remove(mappedAddress);

            if (handle.IsValid)
                handle.Release();
        }

        string GetResKey(string address, ResType type)
        {
            return string.Format("{0}_{1}", (int)type, address);
        }

        (string, ResType) GetAddressAndType(string addressKey)
        {
            int index = addressKey.IndexOf('_');
            return (addressKey.Substring(index + 1), (ResType)int.Parse(addressKey.Substring(0, index)));
        }

        // 加载器被回收且没有调用 ReleaseAll 时，下一帧在主线程释放仍有效的句柄
        static class HandleWatch
        {
            class Slot
            {
                public WeakReference<ResLoader> Owner;
                public List<HandleBase> Handles = new();
            }

            static readonly List<Slot> s_Slots = new();
            static bool s_Hooked;

            sealed class LoopItem : IPlayerLoopItem
            {
                public static readonly LoopItem Instance = new();

                public bool MoveNext()
                {
                    try
                    {
                        Tick();
                    }
                    catch (Exception ex)
                    {
                        Debug.LogException(ex);
                    }
                    return true;
                }
            }

            [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
            static void ResetHook()
            {
                s_Hooked = false;
            }

            [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
            static void HookOnPlay()
            {
                EnsureHook();
            }

            public static void Register(ResLoader owner)
            {
                if (owner == null || Find(owner) != null)
                    return;
                EnsureHook();
                s_Slots.Add(new Slot { Owner = new WeakReference<ResLoader>(owner) });
            }

            public static void Track(ResLoader owner, HandleBase handle)
            {
                if (owner == null || handle == null)
                    return;
                EnsureHook();
                var slot = Find(owner);
                if (slot == null)
                {
                    Register(owner);
                    slot = Find(owner);
                    if (slot == null)
                        return;
                }

                var handles = slot.Handles;
                for (int i = 0; i < handles.Count; i++)
                {
                    if (handles[i] == handle)
                        return;
                }
                handles.Add(handle);
            }

            public static void Untrack(ResLoader owner, HandleBase handle)
            {
                var slot = Find(owner);
                if (slot == null || handle == null)
                    return;
                var handles = slot.Handles;
                for (int i = handles.Count - 1; i >= 0; i--)
                {
                    if (handles[i] == handle)
                        handles.RemoveAt(i);
                }
            }

            public static void UntrackAll(ResLoader owner)
            {
                var slot = Find(owner);
                if (slot != null)
                    slot.Handles.Clear();
            }

            static void EnsureHook()
            {
                if (s_Hooked)
                    return;
                try
                {
                    PlayerLoopHelper.AddAction(PlayerLoopTiming.Update, LoopItem.Instance);
                    s_Hooked = true;
                }
                catch (InvalidOperationException)
                {
                }
            }

            static void Tick()
            {
                for (int i = s_Slots.Count - 1; i >= 0; i--)
                {
                    var slot = s_Slots[i];
                    if (slot.Owner.TryGetTarget(out _))
                        continue;

                    var handles = slot.Handles;
                    for (int h = 0; h < handles.Count; h++)
                    {
                        var handle = handles[h];
                        if (handle == null || !handle.IsValid)
                            continue;
                        try
                        {
                            handle.Release();
                        }
                        catch (Exception ex)
                        {
                            Debug.LogException(ex);
                        }
                    }
                    s_Slots.RemoveAt(i);
                }
            }

            static Slot Find(ResLoader owner)
            {
                for (int i = 0; i < s_Slots.Count; i++)
                {
                    if (s_Slots[i].Owner.TryGetTarget(out var target) && ReferenceEquals(target, owner))
                        return s_Slots[i];
                }
                return null;
            }
        }
    }
}
