using System;
using System.Numerics;
using System.Runtime.InteropServices;
using WindEngine.Graphics.Rendering;

// This whole caller is compiled once for .NET 10 and then converted. The host
// probes the cache from outside, without adding any reflection to phone code.
public static class ScalarCache
{
    enum Flags : ushort { All = 65535 }
    enum Signed : long { Min = long.MinValue }

    public struct Padded
    {
        public byte First;
        public int Last;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    readonly struct Packed
    {
        readonly bool enabled;
        readonly char letter;
        readonly Flags flags;
        readonly double value;
        public Packed(double v) { enabled = true; letter = '中'; flags = Flags.All; value = v; }
    }

    [StructLayout(LayoutKind.Explicit, Size = 12)]
    struct Sparse
    {
        [FieldOffset(8)] public ushort Tail;
        [FieldOffset(0)] public int Head;
    }

    [StructLayout(LayoutKind.Explicit, Size = 8)]
    struct Word
    {
        [FieldOffset(0)] public float Value;
        [FieldOffset(0)] public uint Bits;
        [FieldOffset(1)] public byte Middle;
        [FieldOffset(3)] public ushort Extra;
    }

    struct Pair<T> where T : unmanaged
    {
        public T A;
        public T B;
    }

    public struct Packet<T> where T : unmanaged
    {
        public byte Tag;
        public T Payload { get; }
        public byte End;

        public Packet(T value)
        {
            Tag = 0xA1;
            Payload = value;
            End = 0xFE;
        }

        public T Read() => Payload;
    }

    public static Packet<int> MakePacket() => new Packet<int>(0x12345678);

    struct Envelope
    {
        public byte Version;
        public Packet<int> Data;
    }

    struct Constants
    {
        public Matrix4x4 Projection;
        public Vector3 Eye;
        public Padded State;
        public Packed Options;
        public Sparse Values;
        public float Delta;
        public Signed Id;
    }

    static bool Forward<T>(RenderConstantCache cache, in T value) where T : unmanaged => cache.Update(in value);

    public static void Put<T>(RenderConstantCache cache, T value) where T : unmanaged
    {
        cache.Invalidate();
        if (!Forward(cache, in value) || Forward(cache, in value)) throw new Exception("cache hit");
    }

    public static void Run(RenderConstantCache cache, Action<string> capture)
    {
        var p = new Padded { First = 7, Last = 305419896 };
        Put(cache, p);
        capture("padded");
        var packed = new Packed(BitConverter.ToDouble(BitConverter.GetBytes(0x7ff8000000000017L), 0));
        Put(cache, packed);
        capture("packed");
        var s = new Sparse { Tail = 65520, Head = -123 };
        Put(cache, s);
        capture("explicit");
        var values = new Constants { Projection = Matrix4x4.Identity, Eye = new Vector3(-1, 2, 3),
            State = p, Options = packed, Values = s, Id = Signed.Min };
        Put(cache, values);
        capture("nested");
        values.Delta = BitConverter.ToSingle(BitConverter.GetBytes(int.MinValue), 0);
        if (!cache.Update(in values) || cache.Update(in values)) throw new Exception("negative zero");
        capture("negative-zero");
        values.Delta = BitConverter.ToSingle(BitConverter.GetBytes(0x7fc00021), 0);
        Put(cache, values);
        values.Delta = BitConverter.ToSingle(BitConverter.GetBytes(0x7fc00022), 0);
        if (!Forward(cache, in values) || Forward(cache, in values)) throw new Exception("NaN payload");
        capture("nan");
        Put(cache, new Pair<int> { A = -1, B = 42 });
        capture("pair-int");
        Put(cache, new Pair<Padded> { A = p, B = p });
        capture("pair-padded");
        Put(cache, new Pair<Pair<int>> { B = new Pair<int> { A = 5, B = -3 } });
        capture("nested-pair");
        Put(cache, Signed.Min);
        capture("enum");
        Put(cache, new Packet<byte>(0x3F));
        capture("packet-byte");
        var packets = new Packet<int>[] { MakePacket(), new Packet<int>(7) };
        if (packets[0].Read() != 0x12345678 || packets[1].Payload != 7) throw new Exception("specialized accessor");
        Put(cache, packets[0]);
        capture("packet-int");
        packets[0].Tag = 0x5B;
        if (!Forward(cache, in packets[0]) || Forward(cache, in packets[0])) throw new Exception("specialized field");
        Put(cache, new Packet<long>(0x0102030405060708L));
        capture("packet-long");
        Put(cache, new Packet<Padded>(p));
        capture("packet-padded");
        Put(cache, new Envelope { Version = 3, Data = packets[0] });
        capture("envelope");
        Put(cache, new Pair<Packet<int>> { A = packets[0], B = packets[1] });
        capture("packet-pair");
        var word = new Word { Bits = 0x7FC00017u };
        word.Middle = 0x4A;
        word.Extra = 0x557F;
        if (!float.IsNaN(word.Value)) throw new Exception("overlap alias");
        Put(cache, word);
        capture("union-nan");
        word.Extra = 0x667F;
        if (!Forward(cache, in word) || Forward(cache, in word)) throw new Exception("partial overlap");
        capture("union-suffix");
        word.Value = 0.5f;
        if (word.Bits != 0x3F000000 || !Forward(cache, in word)) throw new Exception("overlap write");
        capture("union-write");
    }
}
