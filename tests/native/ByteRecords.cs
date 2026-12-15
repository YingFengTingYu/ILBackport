using System;
using System.Runtime.InteropServices;

public static class ByteRecords
{
    // Deliberately odd size and a private field. No runtime helper dependency.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Triple
    {
        public byte A;
        byte middle;
        public byte C;
        public Triple(byte a, byte b, byte c) { A = a; middle = b; C = c; }
        public byte Middle() => middle;
    }

    static void Paint(Span<Triple> destination, byte[] source, bool alpha)
    {
        destination[0] = new Triple(1, 2, alpha ? (byte)3 : (byte)4);
        if (source[2] != 2 || source[3] != 4) throw new Exception("deferred write");
        source[1] = 7;
        destination[0].C++;
        destination[1].A = destination[0].A;
        ref byte channel = ref destination[1].C;
        source[6] = 0x90;
        channel ^= 0x53;
        throw new FormatException();
    }

    public static string Run()
    {
        byte[] raw = { 0xAA, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xBB, 0xCC };
        var data = new Span<byte>(raw, 1, 10);
        var pixels = MemoryMarshal.Cast<byte, Triple>(data);
        if (pixels.Length != 3 || MemoryMarshal.AsBytes(pixels) != data.Slice(0, 9)) throw new Exception("round trip");
        try { Paint(pixels, raw, false); throw new Exception("expected exception"); }
        catch (FormatException) { }
        if (raw[3] != 5 || raw[4] != 7 || raw[6] != 0xC3) throw new Exception("field writes");
        var saved = pixels[0];
        if (saved.Middle() != 2) throw new Exception("private field");
        pixels[2] = default;
        pixels.Slice(0, 2).CopyTo(pixels.Slice(1));
        var records = pixels.ToArray();
        var typed = new Span<Triple>(records);
        var bytes = MemoryMarshal.AsBytes(typed);
        if (MemoryMarshal.Cast<byte, Triple>(bytes) != typed) throw new Exception("record round trip");
        bytes.Slice(2, 4).Fill(0x72);
        if (records[0].C != 0x72 || records[1].Middle() != 0x72 || records[2].A != 7)
            throw new Exception("unaligned fill");
        bytes.Slice(0, 7).CopyTo(MemoryMarshal.AsBytes(typed).Slice(2));
        if (records[0].C != 7 || records[1].A != 2 || records[2].C != 7) throw new Exception("memmove");
        var words = MemoryMarshal.Cast<byte, ushort>(bytes.Slice(1));
        words[1] = 0xABCD;
        if (records[1].A != 0xCD || records[1].Middle() != 0xAB) throw new Exception("typed cast");
        var shifted = MemoryMarshal.Cast<byte, Triple>(bytes.Slice(1));
        shifted[0] = new Triple(7, 8, 9);
        if (records[0].Middle() != 7 || records[0].C != 8 || records[1].A != 9) throw new Exception("partial record");
        var input = new Span<byte>(new byte[] { 14, 15, 16, 17, 18, 19 });
        input.CopyTo(bytes.Slice(2));
        if (records[0].Middle() != 7 || records[0].C != 14 || records[1].Middle() != 16 ||
            records[2].A != 18 || records[2].Middle() != 19 || records[2].C != 7) throw new Exception("edge copy");
        typed.CopyTo(pixels);
        ReadOnlySpan<Triple> read = MemoryMarshal.Cast<byte, Triple>((ReadOnlySpan<byte>)data);
        if (read[1].C != 17 || !MemoryMarshal.AsBytes(read).SequenceEqual(bytes)) throw new Exception("readonly");
        int[] buffer = { -1, -1, -1 };
        var other = MemoryMarshal.Cast<int, Triple>(new Span<int>(buffer));
        other[1] = saved;
        if (buffer[0] != 0x07FFFFFF || buffer[1] != unchecked((int)0xffff0502)) throw new Exception("word crossing");
        if (raw[0] != 0xAA || raw[10] != 0xBB || raw[11] != 0xCC) throw new Exception("guard");
        return BitConverter.ToString(raw);
    }
}
