#if WP7
using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;

namespace System.Net.WebSockets
{
    // The framing layer already runs on workers. Each direction has its own
    // completion state, and Close interrupts outstanding socket operations.
    internal sealed class PhoneConnection : Stream
    {
        readonly object gate = new object();
        Socket socket;
        bool closed;

        static int Complete(SocketAsyncEventArgs args, Func<SocketAsyncEventArgs, bool> start)
        {
            object signal = new object();
            bool done = false;
            args.Completed += (sender, result) =>
            {
                lock (signal)
                {
                    done = true;
                    Monitor.Pulse(signal);
                }
            };
            if (start(args))
                lock (signal) while (!done) Monitor.Wait(signal);
            if (args.SocketError != SocketError.Success)
                throw new IOException("Socket operation failed: " + args.SocketError);
            return args.BytesTransferred;
        }

        internal void Connect(string host, int port)
        {
            Socket connection;
            lock (gate)
            {
                if (closed) throw new ObjectDisposedException("PhoneConnection");
                connection = socket = new Socket(host.IndexOf(':') >= 0 ? AddressFamily.InterNetworkV6 :
                    AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            }
            using (var args = new SocketAsyncEventArgs())
            {
                args.RemoteEndPoint = Endpoint(host, port);
                Complete(args, connection.ConnectAsync);
            }
            connection.NoDelay = true;
        }

        static EndPoint Endpoint(string host, int port)
        {
            if (IPAddress.TryParse(host, out var address)) return new IPEndPoint(address, port);
            return Resolve(host, port);
        }
        static EndPoint Resolve(string host, int port) => new DnsEndPoint(host, port);

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0) return 0;
            using (var args = new SocketAsyncEventArgs())
            {
                args.SetBuffer(buffer, offset, count);
                return Complete(args, socket.ReceiveAsync);
            }
        }
        public override void Write(byte[] buffer, int offset, int count)
        {
            while (count > 0)
            {
                using (var args = new SocketAsyncEventArgs())
                {
                    args.SetBuffer(buffer, offset, count);
                    int sent = Complete(args, socket.SendAsync);
                    if (sent <= 0) throw new EndOfStreamException();
                    offset += sent;
                    count -= sent;
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Socket connection;
                lock (gate)
                {
                    if (closed) return;
                    closed = true;
                    connection = socket;
                }
                connection?.Close();
            }
            base.Dispose(disposing);
        }
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override void Flush() { }
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
#endif
