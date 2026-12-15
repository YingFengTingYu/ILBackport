using System;
using System.Runtime.CompilerServices;
#if PRODUCER
using System.Diagnostics.CodeAnalysis;

[InlineArray(4)]
public struct Values
{
    int first;
    [UnscopedRef] public Span<int> Edit() => this;
    [UnscopedRef] public readonly ReadOnlySpan<int> Inspect() => this;
}
#elif BRIDGE
public static class Bridge
{
    public static Span<int> Edit(ref Values data) => data.Edit();
    public static ReadOnlySpan<int> Inspect(ref Values data) => data.Inspect();
}
#elif RAW
public static class Escape
{
    public static unsafe void* Address(ref Values data) => Unsafe.AsPointer(ref data.Edit()[0]);
}
#elif DIRECT
public static class Direct
{
    public static int Main()
    {
        var values = new Values[3];
        ref int write = ref values[2].Edit(out var length);
        ref readonly int read = ref Bridge.Inspect(ref values[2], out var count);
#if INVALID
        Bridge.Inspect(ref values[2], out _) = 1;
#endif
        GC.Collect();
        write = 93;
        return Environment.Version.Major == 2 && read == 93 && length == 4 && count == 4 ? 0 : 1;
    }
}
#else
public static class Check
{
    sealed class Holder { public Values Data; }

    static void Collect()
    {
        for (int i = 0; i < 2048; ++i) GC.KeepAlive(new byte[4096]);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    public static int Main(string[] args)
    {
        if (Environment.Version.Major != int.Parse(args[0])) return 1;
        var h = new Holder();
        var write = Bridge.Edit(ref h.Data);
        var read = Bridge.Inspect(ref h.Data);
        var tail = write.Slice(1);
        var pair = tail.Slice(1, 2);
        for (int i = 0; i < write.Length; ++i) write[i] = i + 1;
        var copy = h.Data;
        Collect();
        pair[0] = 123;
        pair[1] = 49;
        var before = copy.Inspect();
        if (read.Length != 4 || read[2] != 123 || read[3] != 49 || before[2] != 3) return 2;
        try { GC.KeepAlive(tail[-1]); return 3; } catch (IndexOutOfRangeException) { }
        try { GC.KeepAlive(pair[2]); return 4; } catch (IndexOutOfRangeException) { }
        try { var bad = pair.Slice(1, int.MaxValue); GC.KeepAlive(bad.Length); return 5; }
        catch (ArgumentOutOfRangeException) { }
        Console.WriteLine("PASS producer, bridge and consumer under " + Environment.Version);
        return 0;
    }
}
#endif
