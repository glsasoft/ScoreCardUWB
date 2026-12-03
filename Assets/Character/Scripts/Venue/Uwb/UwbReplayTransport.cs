using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// 回放 jsonl 原始 UWB 推送。支持：
    /// - 按日录制：{"t", "ms", "raw"}
    /// - 会话 trace：{"kind":"raw","ms","raw"}（忽略 meta/pose）
    /// </summary>
    public sealed class UwbReplayTransport : IUwbTransport
    {
        struct Frame
        {
            public double t;
            public string raw;
        }

        readonly string _path;
        readonly bool _loop;
        readonly float _speed;
        readonly double _rangeStart;
        readonly double _rangeEnd;
        readonly List<Frame> _frames = new List<Frame>(4096);
        int _index;
        double _playTime;
        bool _running;
        double _clipStart;
        double _clipEnd;

        public bool IsRunning => _running;
        public event Action<string> RawMessageReceived;
        public int FrameCount => _frames.Count;
        public double ClipStart => _clipStart;
        public double ClipEnd => _clipEnd;

        public UwbReplayTransport(string path, bool loop = true, float speed = 1f,
            double rangeStart = -1, double rangeEnd = -1)
        {
            _path = path;
            _loop = loop;
            _speed = Mathf.Max(0.01f, speed);
            _rangeStart = rangeStart;
            _rangeEnd = rangeEnd;
        }

        public void Start()
        {
            _frames.Clear();
            _index = 0;
            _running = false;
            if (string.IsNullOrEmpty(_path) || !File.Exists(_path))
            {
                Debug.LogWarning("[UwbReplay] 无日志文件，跳过回放: " + _path);
                return;
            }

            if (!TryLoadFrames(_path, _frames, out string err))
            {
                Debug.LogWarning("[UwbReplay] " + err);
                return;
            }

            double fileMin = _frames[0].t;
            double fileMax = _frames[_frames.Count - 1].t;
            _clipStart = _rangeStart >= 0 ? _rangeStart : fileMin;
            _clipEnd = _rangeEnd > _clipStart ? _rangeEnd : fileMax;

            if (_clipStart > fileMin || _clipEnd < fileMax)
            {
                var clipped = new List<Frame>(_frames.Count);
                for (int i = 0; i < _frames.Count; i++)
                {
                    Frame f = _frames[i];
                    if (f.t < _clipStart || f.t > _clipEnd)
                        continue;
                    clipped.Add(f);
                }

                _frames.Clear();
                _frames.AddRange(clipped);
            }

            if (_frames.Count == 0)
            {
                Debug.LogWarning(
                    $"[UwbReplay] 时段内无帧 range=[{_clipStart:0.##},{_clipEnd:0.##}] file={_path}");
                return;
            }

            _playTime = _frames[0].t;
            _index = 0;
            _running = true;
            Debug.Log(
                $"[UwbReplay] frames={_frames.Count} " +
                $"range=[{_clipStart:0.##},{_clipEnd:0.##}] loop={_loop} file={_path}");
        }

        static bool TryLoadFrames(string path, List<Frame> into, out string error)
        {
            error = null;
            into.Clear();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                error = "文件不存在: " + path;
                return false;
            }

            long firstMs = 0;
            bool haveFirstMs = false;
            try
            {
                foreach (string line in File.ReadLines(path, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line))
                        continue;
                    try
                    {
                        JObject obj = JObject.Parse(line);
                        string kind = obj.Value<string>("kind");
                        if (string.Equals(kind, "meta", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(kind, "pose", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string raw = obj.Value<string>("raw");
                        if (string.IsNullOrEmpty(raw))
                            continue;

                        double t;
                        double? tField = obj.Value<double?>("t");
                        if (tField.HasValue)
                        {
                            t = tField.Value;
                        }
                        else
                        {
                            long? ms = obj.Value<long?>("ms");
                            if (!ms.HasValue)
                                continue;
                            if (!haveFirstMs)
                            {
                                firstMs = ms.Value;
                                haveFirstMs = true;
                            }

                            t = (ms.Value - firstMs) / 1000.0;
                        }

                        into.Add(new Frame { t = t, raw = raw });
                    }
                    catch
                    {
                        // skip
                    }
                }
            }
            catch (Exception e)
            {
                error = "读取失败: " + e.Message;
                return false;
            }

            if (into.Count == 0)
            {
                error = "文件无有效 raw 帧: " + path;
                return false;
            }

            into.Sort((a, b) => a.t.CompareTo(b.t));
            return true;
        }

        public static bool TryCountRawFrames(string path, out int count)
        {
            count = 0;
            var tmp = new List<Frame>(256);
            if (!TryLoadFrames(path, tmp, out _))
                return false;
            count = tmp.Count;
            return true;
        }

        public void Stop()
        {
            _running = false;
        }

        public void Tick(float deltaTime)
        {
            if (!_running || _frames.Count == 0)
                return;

            _playTime += deltaTime * _speed;
            while (_index < _frames.Count && _frames[_index].t <= _playTime)
            {
                RawMessageReceived?.Invoke(_frames[_index].raw);
                _index++;
            }

            if (_index < _frames.Count)
                return;

            if (_loop)
            {
                _index = 0;
                _playTime = _frames[0].t;
            }
            else
            {
                _running = false;
                Debug.Log("[UwbReplay] finished (once)");
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
