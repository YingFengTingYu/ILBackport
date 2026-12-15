using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
#if WP7
using TcpClient = System.Net.WebSockets.PhoneConnection;
#endif

namespace System.Net.WebSockets
{
    public enum WebSocketMessageType { Text, Binary, Close }
    public struct ValueWebSocketReceiveResult
    {
        public int Count { get; private set; }
        public bool EndOfMessage { get; private set; }
        public WebSocketMessageType MessageType { get; private set; }
        internal ValueWebSocketReceiveResult(int length, WebSocketMessageType type, bool end)
        {
            Count = length;
            MessageType = type;
            EndOfMessage = end;
        }
    }

    public class WebSocketException : Exception
    {
        internal WebSocketException(string message, Exception inner = null) : base(message, inner) { }
    }

    public abstract class WebSocket : IDisposable
    {
        public abstract ValueTask SendAsync(ReadOnlyMemory<byte> data, WebSocketMessageType type, bool endOfMessage, CancellationToken token);
        public abstract ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> data, CancellationToken token);
        public abstract void Dispose();
    }

    // Opt-in adapter for bounded binary messages. No proxy, extensions,
    // compression, cookies, redirects or implicit fallback from wss to ws.
    public sealed class ClientWebSocket : WebSocket
    {
        const int Limit = 1024 * 1024;
        static readonly RandomNumberGenerator rng = new RNGCryptoServiceProvider();
        readonly object gate = new object(), output = new object();
        TcpClient tcp;
        Stream stream;
        int connecting, sending, receiving;
        bool disposed, continuation, final;
        int remaining, messageSize;
        readonly byte[] fragment = new byte[4096];

        static byte[] RandomBytes(int count)
        {
            byte[] bytes = new byte[count];
            lock (rng) rng.GetBytes(bytes);
            return bytes;
        }

        Task<T> Run<T>(Func<T> work, CancellationToken token, Action release)
        {
            var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                T value = default;
                Exception error = null;
                try
                {
                    using (token.Register(Dispose))
                    {
                        token.ThrowIfCancellationRequested();
                        value = work();
                    }
                }
                catch (Exception e)
                {
                    Dispose();
                    error = e is WebSocketException ? e : new WebSocketException("WebSocket transport failed.", e);
                }
                finally { release(); }
                if (token.IsCancellationRequested) result.TrySetCanceled(token);
                else if (error != null) result.TrySetException(error);
                else result.TrySetResult(value);
            });
            return result.Task;
        }

        public Task ConnectAsync(Uri uri, CancellationToken token)
        {
            if (uri == null) throw new ArgumentNullException("uri");
            if (!uri.IsAbsoluteUri || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
                uri.Host.Length == 0 || uri.Scheme != "ws")
                throw new WebSocketException("This transport accepts plain ws:// endpoints only.");
            if (Interlocked.Exchange(ref connecting, 1) != 0) throw new InvalidOperationException("Already started");
            return Run(() =>
            {
#if WP7
                var client = new PhoneConnection();
#else
                var client = new TcpClient(uri.HostNameType == UriHostNameType.IPv6
                    ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork);
#endif
                lock (gate)
                {
                    if (disposed) { client.Close(); throw new ObjectDisposedException("ClientWebSocket"); }
                    tcp = client;
                }
                int port = uri.Port < 0 ? 80 : uri.Port;
                client.Connect(uri.DnsSafeHost, port);
#if WP7
                Stream socket = client;
#else
                client.NoDelay = true;
                var socket = client.GetStream();
#endif
                Handshake(uri, socket);
                lock (gate)
                {
                    if (disposed) throw new ObjectDisposedException("ClientWebSocket");
                    stream = socket;
                }
                return true;
            }, token, () => { });
        }

        static void Handshake(Uri uri, Stream socket)
        {
            string key = Convert.ToBase64String(RandomBytes(16));
            string path = uri.AbsolutePath + uri.Query;
            string host = uri.Host + (uri.Port > 0 && uri.Port != 80 ? ":" + uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) : "");
            foreach (char c in host + path)
                if (c <= ' ' || c > 126) throw new WebSocketException("Expected an escaped ASCII URI.");
            string request = "GET " + (path.Length == 0 ? "/" : path) + " HTTP/1.1\r\nHost: " + host +
                "\r\nConnection: Upgrade\r\nUpgrade: websocket\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: " + key + "\r\n\r\n";
            byte[] bytes = Encoding.UTF8.GetBytes(request);
            socket.Write(bytes, 0, bytes.Length);
            var headers = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            int budget = 16384;
            string status = Line(socket, ref budget);
            if (!status.StartsWith("HTTP/1.1 101 ", StringComparison.Ordinal)) throw new WebSocketException("Upgrade rejected");
            while (true)
            {
                string line = Line(socket, ref budget);
                if (line.Length == 0) break;
                int colon = line.IndexOf(':');
                if (colon <= 0) throw new WebSocketException("Invalid HTTP header");
                string name = line.Substring(0, colon), value = line.Substring(colon + 1).Trim();
                headers[name] = headers.TryGetValue(name, out string old) ? old + "," + value : value;
            }
            string accept;
#if WP7
            using (SHA1 hash = new SHA1Managed())
#else
            using (SHA1 hash = SHA1.Create())
#endif
                accept = Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            if (!headers.TryGetValue("Sec-WebSocket-Accept", out string actual) || actual != accept ||
                !headers.TryGetValue("Upgrade", out string upgrade) || !upgrade.Equals("websocket", StringComparison.OrdinalIgnoreCase) ||
                !headers.TryGetValue("Connection", out string conn) ||
                !HasUpgrade(conn) ||
                headers.ContainsKey("Sec-WebSocket-Protocol") || headers.ContainsKey("Sec-WebSocket-Extensions"))
                throw new WebSocketException("Invalid WebSocket handshake");
        }

        static bool HasUpgrade(string value)
        {
            foreach (var part in value.Split(','))
                if (part.Trim().Equals("Upgrade", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static string Line(Stream socket, ref int budget)
        {
            var line = new StringBuilder();
            while (--budget >= 0)
            {
                int c = Byte(socket);
                if (c == 13 && --budget >= 0 && Byte(socket) == 10) return line.ToString();
                if (c < 32 && c != 9 || c > 126) throw new WebSocketException("Invalid header character");
                line.Append((char)c);
            }
            throw new WebSocketException("Excessive handshake headers");
        }

        static int Byte(Stream socket)
        {
            int b = socket.ReadByte();
            return b < 0 ? throw new EndOfStreamException() : b;
        }

        Stream Connected()
        {
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("ClientWebSocket");
                return stream ?? throw new InvalidOperationException("Not connected");
            }
        }

        public override ValueTask SendAsync(ReadOnlyMemory<byte> data, WebSocketMessageType type, bool endOfMessage, CancellationToken token)
        {
            if (!endOfMessage || type != WebSocketMessageType.Binary || data.Length > Limit)
                throw new NotSupportedException("Send a complete binary message of at most 1 MiB.");
            if (Interlocked.Exchange(ref sending, 1) != 0) throw new InvalidOperationException("Concurrent sends");
            return new ValueTask(Run(() => { Send(2, data.Span); return true; }, token, () => Interlocked.Exchange(ref sending, 0)));
        }

        void Send(int opcode, ReadOnlySpan<byte> payload)
        {
            int size = payload.Length;
            int extra = size < 126 ? 0 : size <= 65535 ? 2 : 8;
            byte[] packet = new byte[size + extra + 6];
            packet[0] = (byte)(128 | opcode);
            packet[1] = (byte)(128 | (extra == 0 ? size : extra == 2 ? 126 : 127));
            for (int i = 0; i < extra; i++) packet[1 + extra - i] = (byte)((long)size >> (8 * i));
            byte[] mask = RandomBytes(4);
            Array.Copy(mask, 0, packet, extra + 2, 4);
            for (int i = 0; i < size; i++) packet[6 + extra + i] = (byte)(payload[i] ^ mask[i & 3]);
            lock (output) Connected().Write(packet, 0, packet.Length);
        }

        public override ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> data, CancellationToken token)
        {
            if (data.Length == 0) throw new NotSupportedException("Supply a nonempty receive buffer.");
            if (Interlocked.Exchange(ref receiving, 1) != 0) throw new InvalidOperationException("Concurrent receives");
            return new ValueTask<ValueWebSocketReceiveResult>(Run(() => Receive(data), token, () => Interlocked.Exchange(ref receiving, 0)));
        }

        ValueWebSocketReceiveResult Receive(Memory<byte> data)
        {
            var socket = Connected();
            while (remaining == 0)
            {
                int first = Byte(socket), second = Byte(socket);
                int opcode = first & 15;
                bool fin = (first & 128) != 0;
                if ((first & 112) != 0 || second >= 128) throw new WebSocketException("Invalid flags or masked server frame");
                long length = second;
                if (second >= 126)
                {
                    length = 0;
                    for (int i = 0; i < (second == 126 ? 2 : 8); i++)
                    {
                        length = length * 256 + Byte(socket);
                        if (length > Limit) throw new WebSocketException("Frame too large");
                    }
                    if (length < (second == 126 ? 126 : 65536)) throw new WebSocketException("Invalid frame length");
                }
                if (opcode >= 8)
                {
                    if (!fin || length > 125 || opcode > 10 || opcode == 8 && length == 1)
                        throw new WebSocketException("Invalid control frame");
                    byte[] payload = new byte[(int)length];
                    Read(socket, payload, payload.Length);
                    if (opcode == 9) Send(10, payload);
                    if (opcode == 8)
                    {
                        if (length >= 2)
                        {
                            int code = payload[0] * 256 + payload[1];
                            if (code < 1000 || code == 1004 || code == 1005 || code == 1006 ||
                                code > 1014 && code < 3000 || code >= 5000) throw new WebSocketException("Invalid close code");
                            new UTF8Encoding(false, true).GetString(payload, 2, payload.Length - 2);
                        }
                        Send(8, payload);
                        Dispose();
                        return new ValueWebSocketReceiveResult(0, WebSocketMessageType.Close, true);
                    }
                    continue;
                }
                if (opcode != (continuation ? 0 : 2)) throw new WebSocketException("Expected binary data or continuation");
                messageSize += (int)length;
                if (messageSize > Limit) throw new WebSocketException("Message too large");
                remaining = (int)length;
                final = fin;
                continuation = !fin;
                if (remaining == 0) break;
            }
            int count = Math.Min(data.Length, remaining);
            var target = data.Span;
            for (int done = 0; done < count;)
            {
                int n = Math.Min(count - done, fragment.Length);
                Read(socket, fragment, n);
                new ReadOnlySpan<byte>(fragment, 0, n).CopyTo(target.Slice(done, n));
                done += n;
            }
            remaining -= count;
            bool end = remaining == 0 && final;
            if (end) messageSize = 0;
            return new ValueWebSocketReceiveResult(count, WebSocketMessageType.Binary, end);
        }

        static void Read(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int n = stream.Read(buffer, offset, count - offset);
                if (n == 0) throw new EndOfStreamException();
                offset += n;
            }
        }

        public override void Dispose()
        {
            TcpClient client;
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                client = tcp;
            }
            client?.Close();
        }
    }
}
