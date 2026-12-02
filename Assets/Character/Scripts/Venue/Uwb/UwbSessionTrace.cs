using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using UnityEngine;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// 每次 Play/启动流水线新建一个 JSONL，不覆盖旧文件。
    /// 行类型：
    /// - meta：会话头
    /// - raw：IPS 原始推送全文
    /// - pose：映射后原始点 + 纠偏后点（游戏用位置）+ 纠偏分支 mode + 与上一点之间的路点 wp
    /// - wall：角色渲染位置贴近/进入/穿过真实碰撞体的一段过程（UwbWallAudit）
    /// </summary>
    public sealed class UwbSessionTrace : IDisposable
    {
        readonly ConcurrentQueue<string> _queue = new ConcurrentQueue<string>();
        readonly string _path;
        readonly Thread _thread;
        readonly AutoResetEvent _signal = new AutoResetEvent(false);
        readonly int _maxQueue;
        volatile bool _running = true;
        long _dropped;
        int _queued;
        long _rawLines;
        long _poseLines;

        public string FilePath => _path;
        public long Dropped => Interlocked.Read(ref _dropped);
        public long RawLines => Interlocked.Read(ref _rawLines);
        public long PoseLines => Interlocked.Read(ref _poseLines);

        public UwbSessionTrace(string directory, string mode, bool correctionOn, int maxQueue = 40000)
        {
            _maxQueue = Mathf.Max(2000, maxQueue);
            if (string.IsNullOrEmpty(directory))
                directory = Path.Combine(UwbRecordStore.DefaultDirectory, "sessions");
            Directory.CreateDirectory(directory);

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            _path = Path.Combine(directory, "uwb_session_" + stamp + ".jsonl");
            // 极低概率同秒重入：加序号
            if (File.Exists(_path))
            {
                int i = 1;
                string alt;
                do
                {
                    alt = Path.Combine(directory, $"uwb_session_{stamp}_{i}.jsonl");
                    i++;
                } while (File.Exists(alt));
                _path = alt;
            }

            _thread = new Thread(WriteLoop)
            {
                IsBackground = true,
                Name = "UwbSessionTrace"
            };
            _thread.Start();

            EnqueueLine(
                "{\"kind\":\"meta\",\"ms\":" + NowMs() +
                ",\"mode\":\"" + Escape(mode ?? "") +
                "\",\"correction\":" + (correctionOn ? "true" : "false") +
                ",\"unity\":\"" + Escape(Application.unityVersion) +
                "\",\"product\":\"" + Escape(Application.productName) + "\"}");

            Debug.Log("[UwbSessionTrace] new file " + _path);
        }

        public void EnqueueRaw(string rawJson)
        {
            if (!_running || string.IsNullOrEmpty(rawJson))
                return;
            if (!TryReserve())
                return;

            string line = "{\"kind\":\"raw\",\"ms\":" + NowMs() +
                          ",\"raw\":\"" + Escape(rawJson) + "\"}";
            _queue.Enqueue(line);
            Interlocked.Increment(ref _rawLines);
            _signal.Set();
        }

        public void EnqueuePose(
            int playerId,
            string uid,
            string name,
            long deviceTimeMs,
            Vector3 rawVenue,
            Vector3 outVenue,
            bool corrected,
            string mode = null,
            System.Collections.Generic.List<Vector3> waypoints = null,
            int waypointStart = 0,
            int waypointCount = 0)
        {
            if (!_running)
                return;
            if (!TryReserve())
                return;

            var inv = CultureInfo.InvariantCulture;
            var wp = new StringBuilder();
            if (waypoints != null && waypointCount > 0)
            {
                wp.Append(",\"wp\":[");
                for (int i = 0; i < waypointCount; i++)
                {
                    Vector3 w = waypoints[waypointStart + i];
                    if (i > 0)
                        wp.Append(',');
                    wp.Append('[').Append(w.x.ToString("0.###", inv)).Append(',')
                        .Append(w.z.ToString("0.###", inv)).Append(']');
                }
                wp.Append(']');
            }

            string line =
                "{\"kind\":\"pose\",\"ms\":" + NowMs() +
                ",\"id\":" + playerId +
                ",\"uid\":\"" + Escape(uid ?? "") +
                "\",\"name\":\"" + Escape(name ?? "") +
                "\",\"deviceTime\":" + deviceTimeMs +
                ",\"corrected\":" + (corrected ? "true" : "false") +
                ",\"raw\":{\"x\":" + rawVenue.x.ToString("0.####", inv) +
                ",\"y\":" + rawVenue.y.ToString("0.####", inv) +
                ",\"z\":" + rawVenue.z.ToString("0.####", inv) + "}" +
                ",\"out\":{\"x\":" + outVenue.x.ToString("0.####", inv) +
                ",\"y\":" + outVenue.y.ToString("0.####", inv) +
                ",\"z\":" + outVenue.z.ToString("0.####", inv) + "}" +
                ",\"mode\":\"" + Escape(mode ?? "") + "\"" + wp + "}";
            _queue.Enqueue(line);
            Interlocked.Increment(ref _poseLines);
            _signal.Set();
        }

        /// <summary>写一行已拼好的 JSON（调用方保证格式）。</summary>
        public void EnqueueJsonLine(string line)
        {
            if (!_running || string.IsNullOrEmpty(line))
                return;
            EnqueueLine(line);
        }

        public void Dispose()
        {
            _running = false;
            _signal.Set();
            try
            {
                if (!_thread.Join(2500))
                    Debug.LogWarning("[UwbSessionTrace] writer join timeout");
            }
            catch
            {
                // ignore
            }

            Debug.Log(
                $"[UwbSessionTrace] finished path={_path} raw={RawLines} pose={PoseLines} dropped={Dropped}");
        }

        bool TryReserve()
        {
            if (_queued >= _maxQueue)
            {
                Interlocked.Increment(ref _dropped);
                return false;
            }

            Interlocked.Increment(ref _queued);
            return true;
        }

        void EnqueueLine(string line)
        {
            if (!TryReserve())
                return;
            _queue.Enqueue(line);
            _signal.Set();
        }

        void WriteLoop()
        {
            StreamWriter writer = null;
            try
            {
                writer = new StreamWriter(
                    new FileStream(_path, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
                    new UTF8Encoding(false),
                    64 * 1024);
                while (_running || !_queue.IsEmpty)
                {
                    if (_queue.TryDequeue(out string line))
                    {
                        Interlocked.Decrement(ref _queued);
                        writer.WriteLine(line);
                    }
                    else
                    {
                        writer.Flush();
                        _signal.WaitOne(200);
                    }
                }

                writer.Flush();
            }
            catch (Exception e)
            {
                Debug.LogError("[UwbSessionTrace] write failed: " + e.Message);
            }
            finally
            {
                try { writer?.Dispose(); } catch { /* ignore */ }
            }
        }

        static long NowMs()
        {
            return DateTimeOffset.Now.ToUnixTimeMilliseconds();
        }

        static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s))
                return "";
            var sb = new StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            sb.AppendFormat("\\u{0:x4}", (int)c);
                        else
                            sb.Append(c);
                        break;
                }
            }

            return sb.ToString();
        }
    }
}
