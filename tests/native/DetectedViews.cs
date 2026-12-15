using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[InlineArray(2)]
public struct Pair
{
    private int item;
}

public struct Texel
{
    public byte R, G, B, A;
}

public static class DetectedViews
{
    static Span<Pair> AsPairs(int[] items) => MemoryMarshal.Cast<int, Pair>(items.AsSpan());

    static int Read(Span<Pair> items)
    {
#if WRITTEN
        items[0][1] = 42;
#endif
        return items[0][1];
    }

#if RETURNED
    public static Span<Pair> Expose(int[] items) => AsPairs(items);
#endif
#if MUTATE
    public static int Mutate(int[] items)
    {
        var groups = AsPairs(items);
        items[1] = 33;
        return Read(groups);
    }
#endif

#if INDIRECT
    public delegate void Paint(Span<Texel> target);
    public static void Draw(byte[] data, Paint paint) => paint(MemoryMarshal.Cast<byte, Texel>(data.AsSpan()));
#else
    private delegate void Paint(Span<Texel> target);
#endif

    static void Update(Span<Texel> target)
    {
        try { target[1].B = 79; }
        finally { target[0].A = 99; }
    }

    public static int Check()
    {
        int[] items = { 9, 74, 1, 5 };
        if (Read(AsPairs(items)) != 74) return 1;
        byte[] data = new byte[12];
        var middle = data.AsSpan(2, 8);
        Paint callback = Update;
        callback(MemoryMarshal.Cast<byte, Texel>(middle));
        if (data[5] != 99 || data[8] != 79) return 2;
        var words = MemoryMarshal.Cast<byte, ushort>(middle);
        var bytes = MemoryMarshal.AsBytes(words);
        words[1] = 254;
        if (bytes[2] != 254 || data[4] != 254) return 3;
        return 0;
    }
}
