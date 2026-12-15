using System;

#if PRODUCER
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
[InlineArray(4)]
public struct Pixels
{
    private int first;
    [UnscopedRef] public Span<int> Edit() => this;
    [UnscopedRef] public readonly ReadOnlySpan<int> Inspect() => this;

#if CONFLICT
    public int Edit(int index) => index;
#endif
}
public sealed class Frame { public Pixels Data; }
#elif DIRECT
public static class Direct
{
    public static int Check()
    {
        var frame = new Frame();
        frame.Data.Edit(3, 41);
        GC.Collect();
#if INVALID
        frame.Data.Inspect(1, 42);
#endif
        try { frame.Data.Edit(4, 1); return 1; }
        catch (IndexOutOfRangeException) { }
        try { frame.Data.Inspect(-1); return 2; }
        catch (IndexOutOfRangeException) { }
        return frame.Data.Inspect(3) == 41 ? 0 : 3;
    }
}
#elif LEAK
public static class Leak
{
    public static Span<int> Escape(Frame frame) => frame.Data.Edit();
}
#elif INDIRECT
public static class Leak
{
    public delegate void Sink(Span<int> arg);
    public static void Escape(Frame frame, Sink sink)
    {
        var span = frame.Data.Edit();
        sink(span.Slice(1));
    }
}
#elif OPEN
public static class Projection
{
    public static ReadOnlySpan<byte> Convert(ReadOnlySpan<float> input) =>
        System.Runtime.InteropServices.MemoryMarshal.AsBytes(input);
    public static ReadOnlySpan<byte> Convert<T>(ReadOnlySpan<T> input) where T : unmanaged =>
        System.Runtime.InteropServices.MemoryMarshal.AsBytes(input);
}
#else
public static class Client
{
    static int Test(Frame frame, int start, int count, int index)
    {
        var whole = frame.Data.Edit();
        var slice = whole.Slice(start, count);
        var tail = slice.Slice(1);
        var copy = frame.Data;
        var other = copy.Edit();
        other[2] = 12;
        GC.Collect();
        tail[index] = 83;
        var read = frame.Data.Inspect();
        if (tail.Length != 2 || tail.IsEmpty || whole.Length != 4 || other[2] != 12) return -1;
        return read[2];
    }

    public static int Check()
    {
        var frame = new Frame();
        if (Test(frame, 1, 3, 0) != 83) return 1;
        try { Test(frame, 1, 3, -1); return 2; } catch (IndexOutOfRangeException) { }
        try { Test(frame, 1, 2, 1); return 3; } catch (IndexOutOfRangeException) { }
        try { Test(frame, -1, 2, 0); return 4; } catch (ArgumentOutOfRangeException) { }
        try { Test(frame, 2, int.MaxValue, 0); return 5; } catch (ArgumentOutOfRangeException) { }
        var view = frame.Data.Inspect();
        var empty = view.Slice(4);
        return empty.IsEmpty && empty.Length == 0 && view[2] == 83 ? 0 : 6;
    }
#if MODERN
    public static int Main() => Environment.Version.Major == 10 ? Check() : 7;
#endif
}
#endif
