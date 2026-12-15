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
