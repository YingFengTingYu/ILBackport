using System;
using System.Runtime.InteropServices;

// Build with modern Roslyn against net10.0. The CLR 2 host only references Run.
public static unsafe class NativeProbe
{
    [DllImport("d3d9.dll", ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    static extern void* Direct3DCreate9(uint sdk);

    public static void Run()
    {
        void* api = Direct3DCreate9(32);
        if (api == null) throw new InvalidOperationException("Direct3DCreate9");
        void** vtable = *(void***)api;
        try
        {
            var mode = (delegate* unmanaged[Stdcall]<void*, uint, uint*, int>)vtable[8];
            uint* values = stackalloc uint[4];
            for (int i = 0; i < 256; i++)
            {
                int hr = mode(api, 0, values);
                if (hr != 0 || values[0] == 0 || values[1] == 0)
                    throw new InvalidOperationException("GetAdapterDisplayMode " + hr);
            }
            Console.WriteLine("GetAdapterDisplayMode x256 adapter 0 {0}x{1} format {2}", values[0], values[1], values[3]);
        }
        finally
        {
            var release = (delegate* unmanaged[Stdcall]<void*, uint>)vtable[2];
            Console.WriteLine("Release {0}", release(api));
        }
    }
}
