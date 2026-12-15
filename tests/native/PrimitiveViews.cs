using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

public static class PrimitiveViews
{
    static int effects;
    static byte SideEffect() { effects++; return 43; }

    static void Edit(Span<byte> bytes, int[] source)
    {
        bytes[0] = 99;
        if (source[1] != 0x11223363) throw new Exception("delayed store");
        source[1] ^= 0x7700;
        if (bytes[1] != 0x44) throw new Exception("stale read");
        (bytes[2], bytes[3]) = (bytes[3], bytes[2]);
        bytes[0]++;
        throw new FormatException();
    }

    public static string Run()
    {
        int[] source = { -1, 0x11223344, 0, 0, -2 };
        var ints = new Span<int>(source, 1, 3);
        var bytes = MemoryMarshal.AsBytes(ints);
        try { Edit(bytes, source); throw new Exception("expected throw"); }
        catch (FormatException) { }
        if (source[1] != 0x22114464) throw new Exception("exception write");
        effects = 0;
        try { bytes[bytes.Length] = SideEffect(); throw new Exception("expected bounds"); }
        catch (IndexOutOfRangeException) { }
        if (effects != 0) throw new Exception("RHS ran early");
        var words = MemoryMarshal.Cast<byte, ushort>(bytes.Slice(1));
        if (words.Length != 5) throw new Exception("incomplete element");
        var odd = MemoryMarshal.Cast<byte, ushort>(bytes);
        if (!words.Overlaps(odd)) throw new Exception("overlap");
        try { words.Overlaps(odd, out int ignored); throw new Exception("expected alignment error"); }
        catch (ArgumentException) { }
        if (!words.Slice(1).Overlaps(words, out int delta) || delta != -1) throw new Exception("element distance");
        words[1] = (ushort)(words[0] ^ 0xFFFF);
        ref ushort item = ref words[2];
        GC.Collect();
        item = words[1];
        if (bytes[5] != 0xbb || bytes[6] != 0xee) throw new Exception("unaligned store");
        ReadOnlySpan<byte> before = MemoryMarshal.AsBytes((ReadOnlySpan<int>)ints);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.Slice(2), 0xFEDCBA98);
        if (BinaryPrimitives.ReadUInt32LittleEndian(before.Slice(2)) != 0xFEDCBA98) throw new Exception("binary");
        words.Slice(3).Fill(0x1234);
        if (bytes[10] != 0x12) throw new Exception("fill");
        bytes.Slice(10).Clear();
        bytes.Slice(0, 9).CopyTo(bytes.Slice(2));
        bytes.Slice(3, 8).CopyTo(bytes.Slice(1));
        if (bytes.TryCopyTo(bytes.Slice(1))) throw new Exception("short copy");
        using (var stream = new System.IO.MemoryStream())
        {
            stream.Write(before.Slice(2, 5));
            stream.Position = 0;
            bytes.Slice(7).Clear();
            if (stream.Read(bytes.Slice(7)) != 5 || !before.Slice(7).SequenceEqual(before.Slice(2, 5)))
                throw new Exception("stream window");
        }
        Span<float> f = MemoryMarshal.Cast<byte, float>(bytes.Slice(4));
        f[1] = -1.5f;
        if (source[3] != unchecked((int)0xbfc00000) || f[1] != -1.5f) throw new Exception("float bits");
        Span<int> roundTrip = MemoryMarshal.Cast<byte, int>(bytes);
        if (roundTrip != ints || MemoryMarshal.AsBytes(default(Span<int>)).Length != 0) throw new Exception("round trip");
        if (source[0] != -1 || source[4] != -2) throw new Exception("guard");
        return BitConverter.ToString(before.ToArray());
    }
}
