using UnityEngine;
using UnityEngine.SceneManagement;

namespace LetsPiu.Base
{
    /// <summary>
    /// 登录 Main Camera 带 DontDestory 进大厅后，会与 FootBall2 的 Main Camera 各挂一个 AudioListener，
    /// Unity 每帧刷「There are 2 audio listeners」。全场只保留一个启用的监听器。
    /// </summary>
    public static class AudioListenerGuard
    {
        static Runner s_Runner;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void HookSceneLoaded()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            EnsureSingle();
            ArmWatch();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            EnsureSingle();
            ArmWatch();
        }

        static void ArmWatch()
        {
            if (s_Runner == null)
            {
                var go = new GameObject("AudioListenerGuard");
                Object.DontDestroyOnLoad(go);
                s_Runner = go.AddComponent<Runner>();
            }
            s_Runner.Arm(5f);
        }

        public static void EnsureSingle()
        {
            var listeners = Object.FindObjectsOfType<AudioListener>(true);
            if (listeners == null || listeners.Length <= 1)
                return;

            AudioListener keep = PickKeep(listeners);
            for (int i = 0; i < listeners.Length; i++)
            {
                var listener = listeners[i];
                if (listener == null)
                    continue;
                bool enable = listener == keep;
                if (listener.enabled != enable)
                    listener.enabled = enable;
            }
        }

        static AudioListener PickKeep(AudioListener[] listeners)
        {
            AudioListener activeSceneMain = null;
            AudioListener activeSceneAny = null;
            AudioListener anyActive = null;
            AudioListener anyMain = null;

            for (int i = 0; i < listeners.Length; i++)
            {
                var listener = listeners[i];
                if (listener == null)
                    continue;

                bool inDontDestroy = listener.gameObject.scene.name == "DontDestroyOnLoad";
                bool isMain = listener.CompareTag("MainCamera");
                bool active = listener.gameObject.activeInHierarchy;

                if (active && !inDontDestroy && isMain && activeSceneMain == null)
                    activeSceneMain = listener;
                if (active && !inDontDestroy && activeSceneAny == null)
                    activeSceneAny = listener;
                if (active && anyActive == null)
                    anyActive = listener;
                if (isMain && anyMain == null)
                    anyMain = listener;
            }

            if (activeSceneMain != null)
                return activeSceneMain;
            if (activeSceneAny != null)
                return activeSceneAny;
            if (anyActive != null)
                return anyActive;
            if (anyMain != null)
                return anyMain;
            return listeners[0];
        }

        class Runner : MonoBehaviour
        {
            float m_Until;
            int m_LastActiveCount = -1;

            public void Arm(float seconds)
            {
                m_Until = Time.realtimeSinceStartup + seconds;
                enabled = true;
            }

            void Update()
            {
                var listeners = Object.FindObjectsOfType<AudioListener>(true);
                int activeCount = 0;
                for (int i = 0; i < listeners.Length; i++)
                {
                    if (listeners[i] != null
                        && listeners[i].enabled
                        && listeners[i].gameObject.activeInHierarchy)
                        activeCount++;
                }

                if (activeCount != m_LastActiveCount || activeCount > 1)
                {
                    m_LastActiveCount = activeCount;
                    if (activeCount > 1)
                        EnsureSingle();
                }

                if (Time.realtimeSinceStartup > m_Until && activeCount <= 1)
                    enabled = false;
            }
        }
    }
}
