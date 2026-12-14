using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

public static unsafe class Probe
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
    }
    static void Collect()
    {
        for (int i = 0; i < 4096; i++) GC.KeepAlive(new byte[512]);
        GC.Collect();
    }
    static Span<int> Window(int[] a) => a.AsSpan(2, 4);
    static void Change(Span<int> view) { Collect(); view[1] = 61; }

    public static int Run(int length)
    {
        Check(Unsafe.IsNullRef(ref Unsafe.NullRef<int>()), "null byref");
        var a = new int[10];
        Span<int> w = Window(a);
        Change(w);
        Check(a[3] == 61, "moving array");
        fixed (int* p = w)
        {
            Collect();
            p[0] = 37;
            Check(a[2] == 37, "pin");
            Span<int> native = new Span<int>(p, 4);
            native.Slice(0, 3).CopyTo(native.Slice(1));
            Check(w[2] == 61 && w[1] == 37, "overlap");
            w.Slice(1).CopyTo(native);
            Check(w[1] == 61, "mixed copy");
        }
        fixed (int* empty = w.Slice(4)) Check(empty == null, "empty");
        ReadOnlySpan<int> ro = w;
        fixed (int* rp = ro) { Collect(); Check(rp[1] == 61, "readonly"); }
        var bytes = MemoryMarshal.AsBytes(w);
        var roundtrip = MemoryMarshal.Cast<byte, int>(bytes.Slice(4));
        ref int slot = ref roundtrip[0];
        Collect();
        slot = 123;
        Check(a[3] == 123 && bytes[4] == 123, "interior ref");
        fixed (byte* bp = bytes) { Collect(); bp[4] = 77; }
        Check(roundtrip[0] == 77, "cast pin");
        Span<int> stack = stackalloc int[length];
        stack.Fill(42);
        stack.Slice(1, 1).Clear();
        Check(stack[1] == 0 && stack[2] == 42, "stack");
        fixed (int* sp = stack)
        fixed (int* ptr = w)
        {
            Buffer.MemoryCopy(sp, ptr, 16L, 12L);
            Check(a[2] == 42 && a[3] == 0 && a[4] == 42, "memorycopy");
            try { Buffer.MemoryCopy(sp, ptr, 4L, 8L); throw new Exception("capacity"); }
            catch (ArgumentOutOfRangeException) { }
        }
        byte* block = (byte*)NativeMemory.AllocZeroed(6, 4);
        try
        {
            var buffer = new Span<byte>(block, 24);
            Check(buffer[17] == 0, "zeroed");
            Unsafe.WriteUnaligned<int>(block + 1, 0x1234abcd);
            Check(Unsafe.ReadUnaligned<int>(block + 1) == 0x1234abcd, "unaligned");
            buffer[5] = 99;
            block = (byte*)NativeMemory.Realloc(block, 48);
            Check(block[5] == 99, "realloc");
        }
        finally { NativeMemory.Free(block); }
        using (var pin = new Memory<int>(a, 2, 1).Pin())
        {
            Collect();
            ((int*)pin.Pointer)[0] = 39;
            Check(a[2] == 39, "memory pin");
        }
        Span<byte> io = stackalloc byte[3];
        new MemoryStream(new byte[] {65,66,67}).Read(io);
        Check(io[2] == 67, "stream");
        ReadOnlySpan<char> chars = "hello".AsSpan(1, 3);
        fixed (char* p = chars) { Collect(); Check(p[1] == 'l' && chars.ToString() == "ell", "text"); }
        try { w[4] = 0; throw new Exception("bounds"); }
        catch (IndexOutOfRangeException) { }
        Span<object> objects = new object[2];
        objects[0] = a;
        Check(ReferenceEquals(objects[0], a), "references");
        try { var bad = new Span<object>((void*)1, 1); GC.KeepAlive(bad.Length); throw new Exception("reference pointer"); }
        catch (ArgumentException) { }
        return stack[2] + (int)io[1] + Unsafe.SizeOf<int>();
    }
}
