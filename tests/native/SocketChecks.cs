using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

static class SocketChecks
{
    static void Check(bool pass) { if (!pass) throw new Exception("Transport check failed"); }

    static void Finish(Task task)
    {
        int start = Environment.TickCount;
        while (!task.IsCompleted && unchecked((uint)(Environment.TickCount - start)) < 4000) Thread.Sleep(1);
        Check(task.IsCompleted);
    }

    static void Waiters()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        stop.CancelAfter(-1);
        var pipe = Channel.CreateBounded<int>(1);
        var read = pipe.Reader.WaitToReadAsync(stop.Token).AsTask();
        var next = pipe.Reader.WaitToReadAsync(stop.Token).AsTask();
        Check(!read.IsCompleted && pipe.Writer.TryWrite(12) && !pipe.Writer.TryWrite(13));
        Check(read.Result && next.Result && pipe.Reader.TryRead(out int value) && value == 12);
        var cancel = pipe.Reader.WaitToReadAsync(stop.Token).AsTask();
        stop.CancelAfter(TimeSpan.FromMilliseconds(30));
        Finish(cancel);
        Check(cancel.IsCanceled);
        var end = pipe.Reader.WaitToReadAsync().AsTask();
        Check(pipe.Writer.TryComplete() && !end.Result && !pipe.Writer.TryWrite(0));
        var failed = Channel.CreateBounded<int>(1);
        var fault = failed.Reader.WaitToReadAsync().AsTask();
        Check(failed.Writer.TryComplete(new IOException()) && fault.IsFaulted);
        using var zero = new CancellationTokenSource(TimeSpan.Zero);
        Check(zero.IsCancellationRequested);
        using var delay = new CancellationTokenSource(10);
        delay.CancelAfter(-1);
        Thread.Sleep(40);
        Check(!delay.IsCancellationRequested);
    }

    static void Write(Stream stream, byte[] bytes) => stream.Write(bytes, 0, bytes.Length);

    static void RoundTrip(int test)
    {
        var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        try
        {
            using var client = new ClientWebSocket();
            using var timeout = new CancellationTokenSource(4000);
            var connect = client.ConnectAsync(new Uri("ws://" + server.LocalEndpoint + "/binary?q=123"), timeout.Token);
            for (int i = 0; i < 500 && !server.Pending(); i++) Thread.Sleep(5);
            Check(server.Pending());
            using var peer = server.AcceptTcpClient();
            peer.ReceiveTimeout = 4000;
            using var stream = peer.GetStream();
            var lines = new StreamReader(stream);
            Check(lines.ReadLine() == "GET /binary?q=123 HTTP/1.1");
            string key = null;
            for (string s; !string.IsNullOrEmpty(s = lines.ReadLine()); )
                if (s.StartsWith("Sec-WebSocket-Key: ")) key = s.Substring(19);
            Check(key != null && Convert.FromBase64String(key).Length == 16);
            using var sha = SHA1.Create();
            string expected = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            Write(stream, Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nConnection: keep-alive, Upgrade\r\nUpgrade: websocket\r\nSec-WebSocket-Accept: " +
                (test == 1 ? "wrong" : expected) + "\r\n\r\n"));
            Finish(connect);
            if (test == 1) { Check(connect.IsFaulted); return; }
            connect.GetAwaiter().GetResult();
            byte[] data = new byte[9];
            Task<ValueWebSocketReceiveResult> Receive(int offset, int length) =>
                client.ReceiveAsync(new Memory<byte>(data, offset, length), timeout.Token).AsTask();
            var read = Receive(1, 2);
            if (test == 2) { timeout.CancelAfter(30); Finish(read); Check(read.IsCanceled); return; }
            if (test == 3) { Write(stream, new byte[] {130, 128}); Finish(read); Check(read.IsFaulted); return; }
            if (test == 4) { peer.Close(); Finish(read); Check(read.IsFaulted); return; }
            Write(stream, new byte[] {2, 3, 1, 2, 3, 137, 1, 42, 128, 2, 4, 5});
            Finish(read);
            Check(read.Result.Count == 2 && !read.Result.EndOfMessage);
            read = Receive(3, 4); Finish(read);
            Check(read.Result.Count == 1 && !read.Result.EndOfMessage);
            read = Receive(4, 3); Finish(read);
            Check(read.Result.Count == 2 && read.Result.EndOfMessage && data[0] == 0 && data[5] == 5 && data[6] == 0);
            Check(stream.ReadByte() == 138 && stream.ReadByte() == 129);
            int mask = stream.ReadByte();
            for (int i = 0; i < 3; i++) Check(stream.ReadByte() >= 0);
            Check((stream.ReadByte() ^ mask) == 42);
            Write(stream, new byte[] {136, 2, 3, 232});
            read = Receive(0, 1); Finish(read);
            Check(read.Result.MessageType == WebSocketMessageType.Close);
        }
        finally { server.Stop(); }
    }

    static int Main()
    {
        try
        {
            Check(Environment.Version.Major == 2);
            Waiters();
            for (int test = 0; test < 5; test++) RoundTrip(test);
            Console.WriteLine("PASS {0}-bit waits, deadlines, fragmentation, control frames, cancellation, invalid replies and EOF", IntPtr.Size * 8);
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
