using System;
using System.Runtime.CompilerServices;

public static unsafe class GenericRefs
{
    struct Cell { public int Bits; }
    struct WithReference { public string Value; }
    sealed class Holder { public Cell Cell; }

    static ref U Alias<T,U>(ref T value) => ref Unsafe.As<T,U>(ref value);
    static long Distance<T>(ref T a, ref T b) => Unsafe.ByteOffset(ref a, ref b).ToInt64();
    static bool Same<T>(ref T a, ref T b) => Unsafe.AreSame(ref a, ref b);
    static void* Step<T>(void* p, int count) => Unsafe.Add<T>(p, count);
    static void Write<T>(void* p, T value) => Unsafe.Write(p, value);
    static T Read<T>(void* p) => Unsafe.Read<T>(p);
    static ref T Reference<T>(void* p) => ref Unsafe.AsRef<T>(p);
    static void Collect()
    {
        for (int i = 0; i < 4096; ++i) GC.KeepAlive(new byte[512]);
        GC.Collect();
    }
    static void Reject(Action action)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        throw new Exception("unguarded generic cast");
    }
    public static int Main()
    {
        var h = new Holder { Cell = new Cell { Bits = 123 } };
        ref float f = ref Alias<Cell,float>(ref h.Cell);
        Collect();
        f = 1;
        if (h.Cell.Bits != 0x3f800000) throw new Exception("moved field");
        var a = new int[7];
        ref uint bits = ref Alias<int,uint>(ref a[4]);
        Collect();
        bits = 123u;
        if (a[4] != 123 || Distance(ref a[0], ref a[4]) != 16 ||
            Distance(ref a[4], ref a[0]) != -16 || !Same(ref a[4], ref Alias<uint,int>(ref bits)))
            throw new Exception("array alias");
        var objects = new string[3];
        if (Same(ref objects[0], ref objects[1]) || !Same(ref objects[2], ref objects[2]) ||
            Distance(ref objects[2], ref objects[0]) != -2 * IntPtr.Size)
            throw new Exception("reference array");
        int* p = stackalloc int[4];
        Unsafe.InitBlock(p, 0, 16);
        Write(Step<int>(p, 2), 91);
        Unsafe.CopyBlock(p, p + 2, 4);
        ref int value = ref Reference<int>(Step<int>(p + 3, -2));
        value = 15;
        if (Read<int>(p) != 91 || p[1] != 15 || p[2] != 91 || p[3] != 0)
            throw new Exception("native");
        if (Environment.Version.Major == 2)
        {
            // Never execute invalid casts on a runtime without these guards.
            var r = new WithReference { Value = "keep" };
            IntPtr n = IntPtr.Zero;
            Reject(() => Alias<WithReference,IntPtr>(ref r));
            Reject(() => Alias<IntPtr,WithReference>(ref n));
            Reject(() => Alias<int,long>(ref a[1]));
            Reject(() => Reference<WithReference>(null));
            Reject(() => Read<string>(null));
            Reject(() => Write<string>(null, "bad"));
            if (r.Value != "keep") throw new Exception("managed storage");
        }
        Console.WriteLine("PASS field and array aliases after GC, signed offsets, reference equality and aligned blocks");
        return 0;
    }
}
