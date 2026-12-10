using System;
using System.IO;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// Nooploop IPS Tool WebSocket 实时推送（/api/v1/ws，明文 JSON，name=Pos）。
    /// 注意：服务端要求握手带 Referer（与浏览器一致），否则只下发 Ping 不下发 Pos。
    /// 收包必须在独立线程同步读取：Unity 的 await 默认回到主线程，多 await/帧会导致
    /// 读速 &lt; 推送速，TCP 积压后 deviceAge 永远落后数十秒（网页/Python 无此问题）。
    /// </summary>
    public sealed class UwbWsTransport : IUwbTransport
    {
        const int ConnectTimeoutMs = 5000;

        readonly Uri _uri;
        CancellationTokenSource _cts;
        ClientWebSocket _socket;
        NetworkStream _manualStream;
        TcpClient _manualTcp;
        int _started;
        int _stopping;
        int _failNotified;
        int _posCount;
        int _catchUpDropped;

        // TcpClient.Connected 在一次读超时后会变成 false（实际连接还在），不能用来判断是否已断开；
        // 握手成功置 true，关闭或读到错误时置 false
        volatile bool _manualConnected;

        public bool IsRunning =>
            (_socket != null && _socket.State == WebSocketState.Open) ||
            (_manualStream != null && _manualConnected);

        public bool HasConnectedOnce { get; private set; }
        public string LastError { get; private set; }
        public int PosReceivedCount => _posCount;
        public int CatchUpDropped => _catchUpDropped;
        public event Action<string> RawMessageReceived;
        public event Action Connected;
        public event Action<string> ConnectFailed;

        public UwbWsTransport(string url)
        {
            if (!TryParseUrl(url, out Uri uri))
                throw new ArgumentException("invalid ws url: " + url);
            _uri = uri;
        }

        public static bool TryParseUrl(string url, out Uri uri)
        {
            uri = null;
            if (string.IsNullOrWhiteSpace(url))
                return false;
            string s = url.Trim();
            if (!s.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) &&
                !s.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) &&
                !s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                s = "ws://" + s;

            if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                s = "ws://" + s.Substring("http://".Length);
            else if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                s = "wss://" + s.Substring("https://".Length);

            if (!Uri.TryCreate(s, UriKind.Absolute, out uri))
                return false;
            if (uri.Scheme != "ws" && uri.Scheme != "wss")
                return false;
            if (string.IsNullOrEmpty(uri.AbsolutePath) || uri.AbsolutePath == "/")
                uri = new Uri(uri, "/api/v1/ws");
            return true;
        }

        public void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) == 1)
                return;
            Interlocked.Exchange(ref _stopping, 0);
            _cts = new CancellationTokenSource();
            // LongRunning：独立线程同步读，不走 Unity SynchronizationContext
            _ = Task.Factory.StartNew(
                () => ConnectLoop(_cts.Token),
                _cts.Token,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }

        public void Stop()
        {
            Interlocked.Exchange(ref _stopping, 1);
            try { _cts?.Cancel(); } catch { /* ignore */ }
            CloseSocketQuiet();
            _started = 0;
        }

        public void Tick(float deltaTime)
        {
        }

        public void Dispose()
        {
            Stop();
            try { _cts?.Dispose(); } catch { /* ignore */ }
            _cts = null;
        }

        void ConnectLoop(CancellationToken token)
        {
            while (_stopping == 0 && !token.IsCancellationRequested)
            {
                try
                {
                    ConnectAndReceiveManual(token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception e)
                {
                    if (_stopping != 0 || token.IsCancellationRequested)
                        break;
                    LastError = e.Message;
                    Debug.LogWarning("[UwbWs] connect fail: " + e.Message);
                    if (Interlocked.Exchange(ref _failNotified, 1) == 0)
                    {
                        try { ConnectFailed?.Invoke(e.Message); } catch { /* ignore */ }
                    }
                }

                CloseSocketQuiet();
                if (_stopping != 0 || token.IsCancellationRequested)
                    break;
                try { token.WaitHandle.WaitOne(2000); } catch { break; }
            }
        }

        void ConnectAndReceiveManual(CancellationToken token)
        {
            CloseSocketQuiet();
            if (string.Equals(_uri.Scheme, "wss", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("wss 请改用 ws:// 或后续再加 TLS");

            string origin = BuildHttpOrigin(_uri);
            string path = string.IsNullOrEmpty(_uri.PathAndQuery) ? "/api/v1/ws" : _uri.PathAndQuery;
            string key = Convert.ToBase64String(Guid.NewGuid().ToByteArray());
            var req = new StringBuilder();
            req.Append("GET ").Append(path).Append(" HTTP/1.1\r\n");
            req.Append("Host: ").Append(_uri.Authority).Append("\r\n");
            req.Append("Upgrade: websocket\r\n");
            req.Append("Connection: Upgrade\r\n");
            req.Append("Sec-WebSocket-Key: ").Append(key).Append("\r\n");
            req.Append("Sec-WebSocket-Version: 13\r\n");
            req.Append("Origin: ").Append(origin).Append("\r\n");
            req.Append("Referer: ").Append(origin.TrimEnd('/')).Append("/\r\n");
            req.Append("\r\n");

            Debug.Log("[UwbWs] connecting(manual/thread) " + _uri + " referer=" + origin + "/");
            var tcp = new TcpClient();
            tcp.NoDelay = true;
            // 小接收缓冲，避免内核里囤积几十秒旧 Pos
            try { tcp.ReceiveBufferSize = 64 * 1024; } catch { /* ignore */ }
            ConnectTcp(tcp, _uri.Host, _uri.Port, token);
            if (_stopping != 0 || token.IsCancellationRequested)
                throw new OperationCanceledException(token);

            _manualTcp = tcp;
            _manualStream = tcp.GetStream();
            byte[] reqBytes = Encoding.ASCII.GetBytes(req.ToString());
            _manualStream.Write(reqBytes, 0, reqBytes.Length);
            _manualStream.Flush();

            string response = ReadHttpHeaders(_manualStream, token);
            if (response.IndexOf("101", StringComparison.Ordinal) < 0)
                throw new IOException("ws handshake failed: " + Truncate(response, 180));

            _manualConnected = true;
            HasConnectedOnce = true;
            LastError = null;
            _posCount = 0;
            _catchUpDropped = 0;
            Interlocked.Exchange(ref _failNotified, 0);
            try { Connected?.Invoke(); } catch { /* ignore */ }
            Debug.Log("[UwbWs] connected(manual/thread)");

            var buffer = new byte[64 * 1024];
            using var ms = new MemoryStream(8 * 1024);
            // 连接后先快读追赶到实时尖（丢掉积压的旧 Pos）
            CatchUpToLive(buffer, ms, token);

            while (!token.IsCancellationRequested && _manualStream != null && _manualConnected)
            {
                token.ThrowIfCancellationRequested();
                ms.SetLength(0);
                bool fin;
                int opcode;
                do
                {
                    FrameMeta meta = ReadFrame(_manualStream, buffer, token);
                    fin = meta.Fin;
                    opcode = meta.Opcode;
                    if (opcode == 8)
                        return;
                    if (meta.PayloadLength > 0)
                        ms.Write(buffer, 0, meta.PayloadLength);
                } while (!fin);

                if (opcode != 1 || ms.Length <= 0)
                    continue;

                string text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                DispatchPayload(text);
            }
        }

        void CatchUpToLive(byte[] buffer, MemoryStream ms, CancellationToken token)
        {
            // 短超时快读：抽干握手后已到缓冲的旧帧，跳到实时尖
            int oldTimeout = 0;
            try { oldTimeout = _manualTcp.ReceiveTimeout; } catch { /* ignore */ }
            try { _manualTcp.ReceiveTimeout = 2; } catch { /* ignore */ }
            int dropped = 0;
            string lastPos = null;
            try
            {
                for (int i = 0; i < 4000; i++)
                {
                    if (token.IsCancellationRequested)
                        break;
                    if (_manualTcp == null || !_manualConnected)
                        break;
                    if (_manualTcp.Available <= 0 && dropped > 0)
                        break;

                    ms.SetLength(0);
                    bool fin;
                    int opcode;
                    try
                    {
                        do
                        {
                            FrameMeta meta = ReadFrame(_manualStream, buffer, token);
                            fin = meta.Fin;
                            opcode = meta.Opcode;
                            if (opcode == 8)
                                return;
                            if (meta.PayloadLength > 0)
                                ms.Write(buffer, 0, meta.PayloadLength);
                        } while (!fin);
                    }
                    catch (IOException)
                    {
                        break;
                    }

                    if (opcode != 1 || ms.Length <= 0)
                        continue;
                    string text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                    if (text.IndexOf("\"Pos\"", StringComparison.Ordinal) >= 0)
                    {
                        dropped++;
                        lastPos = text;
                    }
                }
            }
            finally
            {
                try { _manualTcp.ReceiveTimeout = oldTimeout; } catch { /* ignore */ }
            }

            if (dropped > 0)
            {
                Interlocked.Add(ref _catchUpDropped, dropped);
                Debug.LogWarning("[UwbWs] catch-up dropped " + dropped + " buffered Pos, jump to live tip");
            }

            if (!string.IsNullOrEmpty(lastPos))
                DispatchPayload(lastPos);
        }

        void DispatchPayload(string text)
        {
            if (text.IndexOf("\"Pos\"", StringComparison.Ordinal) >= 0)
            {
                int n = Interlocked.Increment(ref _posCount);
                if (n == 1 || n % 50 == 0)
                    Debug.Log("[UwbWs] Pos received count=" + n);
            }

            try { RawMessageReceived?.Invoke(text); }
            catch (Exception e) { Debug.LogWarning("[UwbWs] payload: " + e.Message); }
        }

        struct FrameMeta
        {
            public bool Fin;
            public int Opcode;
            public int PayloadLength;
        }

        static FrameMeta ReadFrame(NetworkStream stream, byte[] buffer, CancellationToken token)
        {
            byte[] header = new byte[2];
            ReadExact(stream, header, 0, 2, token);
            bool fin = (header[0] & 0x80) != 0;
            int opcode = header[0] & 0x0f;
            bool masked = (header[1] & 0x80) != 0;
            int len = header[1] & 0x7f;
            if (len == 126)
            {
                byte[] ext = new byte[2];
                ReadExact(stream, ext, 0, 2, token);
                len = (ext[0] << 8) | ext[1];
            }
            else if (len == 127)
            {
                byte[] ext = new byte[8];
                ReadExact(stream, ext, 0, 8, token);
                len = (ext[4] << 24) | (ext[5] << 16) | (ext[6] << 8) | (ext[7]);
            }

            byte[] mask = null;
            if (masked)
            {
                mask = new byte[4];
                ReadExact(stream, mask, 0, 4, token);
            }

            if (len > buffer.Length)
                throw new IOException("ws frame too large: " + len);
            if (len > 0)
                ReadExact(stream, buffer, 0, len, token);
            if (masked && len > 0)
            {
                for (int i = 0; i < len; i++)
                    buffer[i] = (byte)(buffer[i] ^ mask[i % 4]);
            }

            return new FrameMeta { Fin = fin, Opcode = opcode, PayloadLength = len };
        }

        static void ReadExact(NetworkStream stream, byte[] buffer, int offset, int count, CancellationToken token)
        {
            int readTotal = 0;
            while (readTotal < count)
            {
                token.ThrowIfCancellationRequested();
                int n;
                try
                {
                    n = stream.Read(buffer, offset + readTotal, count - readTotal);
                }
                catch (IOException) when (!stream.DataAvailable)
                {
                    // 非阻塞追赶时可能读不到
                    throw;
                }

                if (n <= 0)
                    throw new EndOfStreamException("ws stream closed");
                readTotal += n;
            }
        }

        static string ReadHttpHeaders(NetworkStream stream, CancellationToken token)
        {
            var ms = new MemoryStream(512);
            byte[] b = new byte[1];
            int matched = 0;
            while (matched < 4)
            {
                token.ThrowIfCancellationRequested();
                int n = stream.Read(b, 0, 1);
                if (n <= 0)
                    break;
                ms.WriteByte(b[0]);
                if (b[0] == (matched % 2 == 0 ? (byte)'\r' : (byte)'\n'))
                    matched++;
                else
                    matched = b[0] == '\r' ? 1 : 0;
                if (ms.Length > 8192)
                    break;
            }

            return Encoding.ASCII.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        }

        static string BuildHttpOrigin(Uri wsUri)
        {
            string scheme = string.Equals(wsUri.Scheme, "wss", StringComparison.OrdinalIgnoreCase)
                ? "https"
                : "http";
            if (wsUri.IsDefaultPort)
                return scheme + "://" + wsUri.Host;
            return scheme + "://" + wsUri.Host + ":" + wsUri.Port;
        }

        static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max)
                return s;
            return s.Substring(0, max);
        }

        static void ConnectTcp(TcpClient tcp, string host, int port, CancellationToken token)
        {
            IAsyncResult ar = tcp.BeginConnect(host, port, null, null);
            int idx = WaitHandle.WaitAny(new[] { ar.AsyncWaitHandle, token.WaitHandle }, ConnectTimeoutMs);
            if (idx != 0)
            {
                try { tcp.Close(); } catch { /* ignore */ }
                token.ThrowIfCancellationRequested();
                throw new TimeoutException("ws tcp connect timeout " + ConnectTimeoutMs + "ms");
            }

            tcp.EndConnect(ar);
        }

        void CloseSocketQuiet()
        {
            try
            {
                if (_socket != null)
                {
                    try { _socket.Abort(); } catch { /* ignore */ }
                    try { _socket.Dispose(); } catch { /* ignore */ }
                }
            }
            catch { /* ignore */ }

            _socket = null;
            _manualConnected = false;
            try { _manualStream?.Close(); } catch { /* ignore */ }
            try { _manualTcp?.Close(); } catch { /* ignore */ }
            _manualStream = null;
            _manualTcp = null;
        }
    }
}
