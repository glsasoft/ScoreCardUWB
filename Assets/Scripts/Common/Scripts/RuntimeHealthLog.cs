using System;
using System.IO;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;

namespace LetsPiu
{
    /// <summary>
    /// 崩溃排查用的运行健康日志，通过 Debug.Log 写入 PIU_Log.txt（persistentDataPath）：
    /// 1. 启动时记录版本、系统与内存基线；若上次留下了 run_state.txt（没走到正常退出），记一条警告并带上上次心跳的内存；
    /// 2. 每 5 分钟一条心跳：进程工作集 / 私有内存（系统视角）、Unity 保留 / 已分配、Mono 堆（托管视角）、帧率、场景；
    /// 3. 正常退出时删除 run_state.txt。
    /// 托管未捕获异常已由 FileLogger 以 Exception 级别带堆栈写入，这里不重复记录。
    /// </summary>
    public static class RuntimeHealthLog
    {
        const string MarkerFile = "run_state.txt";
        const float BeatIntervalSec = 300f;
        const double Mb = 1024.0 * 1024.0;

        static string _markerPath;
        static DateTime _startedAt;
        static float _elapsed;
        static int _frames;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Initialize()
        {
            _markerPath = Path.Combine(Application.persistentDataPath, MarkerFile);
            _startedAt = DateTime.Now;
            _elapsed = 0f;
            _frames = 0;

            ReportPreviousUnclean();
            WriteMarker();
            Application.quitting += OnQuitting;

            Debug.Log($"[Health] start version={Application.version} unity={Application.unityVersion} " +
                      $"os={SystemInfo.operatingSystem} cpu={SystemInfo.processorType} cores={SystemInfo.processorCount} " +
                      $"sysRamMB={SystemInfo.systemMemorySize} gpu={SystemInfo.graphicsDeviceName} " +
                      $"persistent={Application.persistentDataPath} {MemoryFields()}");

            var host = new GameObject("RuntimeHealthLog");
            UnityEngine.Object.DontDestroyOnLoad(host);
            host.AddComponent<RuntimeHealthBeat>();
        }

        internal static void Tick(float unscaledDeltaTime)
        {
            _frames++;
            _elapsed += unscaledDeltaTime;
            if (_elapsed < BeatIntervalSec)
                return;

            float fps = _frames / Mathf.Max(_elapsed, 0.001f);
            _elapsed = 0f;
            _frames = 0;

            string memory = MemoryFields();
            Debug.Log($"[Health] beat uptime={Uptime()} fps={fps:0.0} scene={SceneManager.GetActiveScene().name} {memory}");
            WriteMarker(memory);
        }

        static void ReportPreviousUnclean()
        {
            if (!File.Exists(_markerPath))
                return;
            string last;
            try
            {
                last = File.ReadAllText(_markerPath).Replace("\r", "").Replace("\n", " | ");
            }
            catch (Exception e)
            {
                last = "读取失败: " + e.Message;
            }
            Debug.LogWarning("[Health] 上次运行没有正常退出（可能崩溃或被强制结束），最后一次记录: " + last);
        }

        static void WriteMarker(string memory = null)
        {
            try
            {
                string text = $"startedAt={_startedAt:yyyy-MM-dd HH:mm:ss}\n" +
                              $"lastWrite={DateTime.Now:yyyy-MM-dd HH:mm:ss}\n" +
                              (memory ?? MemoryFields());
                File.WriteAllText(_markerPath, text);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Health] 写入 run_state 失败: " + e.Message);
            }
        }

        static void OnQuitting()
        {
            Debug.Log($"[Health] normal quit uptime={Uptime()}");
            try
            {
                if (File.Exists(_markerPath))
                    File.Delete(_markerPath);
            }
            catch (Exception)
            {
                // 删不掉只会让下次启动多一条「未正常退出」提示
            }
        }

        static string Uptime()
        {
            TimeSpan span = DateTime.Now - _startedAt;
            return $"{(int)span.TotalMinutes}min";
        }

        static string MemoryFields()
        {
            double rss = 0, priv = 0;
            try
            {
                using (var p = System.Diagnostics.Process.GetCurrentProcess())
                {
                    rss = p.WorkingSet64 / Mb;
                    priv = p.PrivateMemorySize64 / Mb;
                }
            }
            catch (Exception)
            {
                // 个别平台取不到进程内存，保留 0
            }

            return $"rssMB={rss:0} privMB={priv:0} " +
                   $"unityReservedMB={Profiler.GetTotalReservedMemoryLong() / Mb:0} " +
                   $"unityAllocMB={Profiler.GetTotalAllocatedMemoryLong() / Mb:0} " +
                   $"monoUsedMB={Profiler.GetMonoUsedSizeLong() / Mb:0} " +
                   $"monoHeapMB={Profiler.GetMonoHeapSizeLong() / Mb:0}";
        }
    }

    public sealed class RuntimeHealthBeat : MonoBehaviour
    {
        void Update()
        {
            RuntimeHealthLog.Tick(Time.unscaledDeltaTime);
        }
    }
}
