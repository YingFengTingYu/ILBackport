using System;

class ProbeHost
{
    static int Main(string[] args)
    {
        Console.WriteLine("CLR {0} {1}-bit, probe {2}", Environment.Version, IntPtr.Size * 8, typeof(NativeProbe).Assembly.ImageRuntimeVersion);
        if (Environment.Version.Major != 2 || IntPtr.Size * 8 != int.Parse(args[0])) return 2;
        NativeProbe.Run();
        return 0;
    }
}
