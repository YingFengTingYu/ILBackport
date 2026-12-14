using System;
class Host
{
    static int Main()
    {
        try
        {
            int result = Probe.Run(12);
            Console.WriteLine("CLR {0} x{1} native spans = {2}", Environment.Version, IntPtr.Size * 8, result);
            return result == 112 ? 0 : 1;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
