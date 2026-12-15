using System;
using System.Runtime.CompilerServices;

[InlineArray(3)]
public struct Triple
{
    int first;
}

public class Holder
{
    public Triple Values;
#if ESCAPE
    public Span<int> Escape() => Values;
#endif
}

public static class LocalViews
{
    [InlineArray(3)]
    private struct Scratch
    {
        int first;
        [System.Diagnostics.CodeAnalysis.UnscopedRef]
        public Span<int> Borrow() => this;
    }

    static void Write(int i, Span<int> view)
    {
        view[1] = i;
        if (i < 0) throw new ArgumentException();
#if UNKNOWN
        Observe(view);
#endif
    }

#if UNKNOWN
    static void Observe(Span<int> span) { GC.Collect(); }
#endif

    public static int Loop(int count)
    {
        var buffer = new Scratch();
        buffer[0] = 8;
        int sum = 0;
        for (int i = 0; i < count; ++i)
        {
            Write(i, buffer.Borrow());
            sum += buffer[0] + buffer[1];
        }
        if (count < 0) Write(count, buffer.Borrow());
        return sum;
    }

    public static int Literals(int index)
    {
        Span<int> values = [23, -9, 42];
        values[1] = values[0] + 7;
        return values[index];
    }

    public static int Run(int index)
    {
        if (index < 0) return 77;
        Span<byte> first = [16, 17, 18];
        first[0] = 1;
        if (index == 9) return first[0];
        Span<byte> second = [5, 6, 7, 8];
        second[2] = first[1];
        GC.Collect();
        first[1] = second[3];
        return first[index] + second[2];
    }

    public static int ValueCopy()
    {
        var box = new Holder();
        box.Values[0] = 9;
        var copy = box.Values;
        box.Values[0] = 13;
        GC.Collect();
        return copy[0] * 100 + box.Values[0];
    }
}
