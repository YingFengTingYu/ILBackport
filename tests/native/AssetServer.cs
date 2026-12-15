using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

// Runs in the PowerShell test process. Only serve the fresh build's catalogs
// and hash-named bundles, on an ephemeral loopback port.
public sealed class AssetServer : IDisposable
{
    readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
    readonly Dictionary<string, string> paths = new Dictionary<string, string>(StringComparer.Ordinal);
    readonly Task loop;
    volatile bool done;
    public string Address { get; }
    public AssetServer(string root)
    {
        foreach (string file in Directory.GetFiles(root))
        {
            if (file.EndsWith(".catalog") || file.EndsWith(".bundle"))
                paths.Add("/" + Path.GetFileName(file), file);
        }
        listener.Start();
        Address = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/";
        loop = Task.Run(Serve);
    }
    void Serve()
    {
        while (!done)
        {
            try
            {
                using var client = listener.AcceptTcpClient();
                using var output = client.GetStream();
                output.ReadTimeout = output.WriteTimeout = 15000;
                using var input = new StreamReader(output, Encoding.ASCII);
                var request = input.ReadLine()?.Split(' ');
                while (!string.IsNullOrEmpty(input.ReadLine())) { }
                if (request == null || request.Length != 3 || request[0] != "GET" || !paths.TryGetValue(request[1], out string file))
                {
                    output.Write(Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                    continue;
                }
                using var data = File.OpenRead(file);
                output.Write(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: " + data.Length + "\r\nConnection: close\r\n\r\n"));
                data.CopyTo(output);
            }
            catch (SocketException) when (done) { }
            catch (ObjectDisposedException) when (done) { }
            catch (IOException) { /* client canceled */ }
        }
    }
    public void Dispose()
    {
        done = true;
        listener.Stop();
        loop.GetAwaiter().GetResult();
    }
}
