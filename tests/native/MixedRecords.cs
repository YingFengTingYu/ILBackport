using System;
using System.Runtime.InteropServices;

public static class MixedRecords
{
    struct Padded
    {
        public byte Tag;
        public int Code;
        public float Weight;
        public ushort Flags;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Tight
    {
        public sbyte Tag;
        public short Key;
        public uint Color;
        public long Time;
        public ulong Index;
        public double Scale;
    }

    [StructLayout(LayoutKind.Explicit, Size = 11)]
    struct Sparse
    {
        [FieldOffset(7)] public short Key;
        [FieldOffset(1)] public int Value;
    }

    [StructLayout(LayoutKind.Sequential, Size = 4)]
    struct Tail { public byte A; }

    public static string Run()
    {
        var list = new Padded[4];
        list[1].Tag = 0x99;
        var typed = new Span<Padded>(list, 1, 2);
        var bytes = MemoryMarshal.AsBytes(typed);
        if (bytes.Length != 32) throw new Exception("padded size");
        var seed = new byte[35];
        for (int i = 0; i < seed.Length; ++i) seed[i] = (byte)(i + 1);
        // A signaling NaN must survive transfers without any FP arithmetic.
        Buffer.BlockCopy(BitConverter.GetBytes(0x7fa12345), 0, seed, 9, 4);
        var source = new Span<byte>(seed, 1, 33);
        source.Slice(0, 32).CopyTo(bytes);
        bytes[0] = 2;
        if (!bytes.SequenceEqual(source.Slice(0, 32)) || list[1].Code != 0x09080706 ||
            list[2].Flags != 0x1f1e) throw new Exception("dirty padding or float payload " + BitConverter.ToString(bytes.ToArray()));
        var projected = MemoryMarshal.Cast<byte, Padded>(source);
        if (projected.Length != 2) throw new Exception("trailing byte");
        ref int alias = ref projected[1].Code;
        seed[21] = 0xff;
        alias++;
        projected[1].Weight = -0f;
        projected[0].Flags ^= 0x43f1;
        if (seed[21] != 0 || seed[22] != 24 || seed[28] != 128) throw new Exception("live fields");
        projected.CopyTo(typed);
        list[2].Code = -2;
        if (bytes[20] != 254) throw new Exception("typed edit");
        projected[1] = typed[1];
        var copy = projected.ToArray();
        var raw = MemoryMarshal.AsBytes(new Span<Padded>(copy));
        if (!raw.SequenceEqual(bytes) || !raw.SequenceEqual(source.Slice(0, 32)))
            throw new Exception("whole record");
        var words = MemoryMarshal.Cast<byte, ushort>(bytes.Slice(1));
        words[7] = 0xabcd;
        if (list[2].Tag != 0xab || bytes[15] != 0xcd || seed[0] != 1 || seed[33] != 34 ||
            list[0].Code != 0 || list[3].Tag != 0) throw new Exception("edge write");

        var tight = new Tight[1];
        var packed = MemoryMarshal.AsBytes(new Span<Tight>(tight));
        if (packed.Length != 31) throw new Exception("tight size");
        source.Slice(0, 31).CopyTo(packed);
        var tightView = MemoryMarshal.Cast<byte, Tight>(source);
        tightView[0].Tag = -3;
        tightView[0].Key = -0x3456;
        tightView[0].Time = long.MinValue + 7;
        tightView[0].Index = ulong.MaxValue;
        tightView[0].Color ^= 0xabcdef12;
        Buffer.BlockCopy(BitConverter.GetBytes(0x7ff123456789abcdL), 0, seed, 24, 8);
        source.Slice(0, 31).CopyTo(packed);
        packed[0] = 0xfd;
        if (!packed.SequenceEqual(source.Slice(0, 31)) || tight[0].Key != -0x3456 ||
            tight[0].Index != ulong.MaxValue || tight[0].Time != long.MinValue + 7)
            throw new Exception("unaligned fields");

        var sparse = new Sparse[2];
        var holes = MemoryMarshal.AsBytes(new Span<Sparse>(sparse));
        holes.Fill(0xd3);
        sparse[0].Value = 9;
        sparse[1].Key = -2;
        var tails = MemoryMarshal.Cast<byte, Tail>(holes);
        tails[3].A = 0x82;
        if (holes.Length != 22 || tails.Length != 5 || sparse[1].Value != unchecked((int)0xd3d3d382))
            throw new Exception("explicit offsets");
        return BitConverter.ToString(bytes.ToArray()) + "/" + BitConverter.ToString(packed.ToArray()) +
            "/" + BitConverter.ToString(holes.ToArray());
    }
}
