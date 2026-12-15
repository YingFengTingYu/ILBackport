using System;
using System.IO;
using System.Reflection;

static class PeerRunner
{
    static int Main(string[] args)
    {
        try
        {
            Console.WriteLine("CLR {0}, {1} bit", Environment.Version, IntPtr.Size * 8);
            if (Environment.Version.Major != 2) return 2;
            var entry = Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Flipside.Peer.Checks.dll")).EntryPoint;
            if (entry == null) throw new Exception("Lost peer entry point");
            entry.Invoke(null, new object[] {args});
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
