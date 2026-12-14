using System;
using WindEngine.IO;

class Resident
{
    static unsafe int Main()
    {
        try
        {
            var owner = new NativeResidentBuffer(32);
            using (owner)
            {
                var memory = owner.Memory.Slice(5, 4);
                memory.Span.Fill(18);
                using (var pin = memory.Pin())
                {
                    var p = (byte*)pin.Pointer;
                    if (p[2] != 18) throw new Exception("Native fill");
                    p[2] = 73;
                    if (owner.GetSpan()[7] != 73) throw new Exception("Native slice alias");
                    ((IDisposable)owner).Dispose();
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    if (p[2] != 73) throw new Exception("Premature native release");
                    try
                    {
                        GC.KeepAlive(memory.Span.Length);
                        throw new Exception("Expired memory was readable");
                    }
                    catch (ObjectDisposedException) { }
                }
            }
            Console.WriteLine("PASS native owner, sliced pin and disposal on CLR {0}, {1} bit", Environment.Version, IntPtr.Size * 8);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
