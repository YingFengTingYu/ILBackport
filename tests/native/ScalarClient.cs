using System;
using System.Runtime.InteropServices;

[StructLayout(LayoutKind.Sequential, Pack = 2)]
struct Message
{
    public short Tag;
    public Header Header;
    public ushort Count;
}

struct Packet<T> where T : unmanaged
{
    public byte Tag;
    public T Payload;
}

[StructLayout(LayoutKind.Explicit, Size = 4)]
struct Alias
{
    [FieldOffset(0)] public ushort Low;
    [FieldOffset(1)] public ushort High;
    [FieldOffset(2)] public byte Tail;
}

public static class Client
{
    public static int Main()
    {
        var header = new Header(0x01020304);
        var msg = new Message { Tag = -1, Header = header, Count = 3 };
        var test = new Checker(new byte[] { 255,255, 1,0,0,0,4,3,2,1, 3,0 });
        if (!test.Forward(in msg)) return 1;
        msg.Header = new Header(0x01020305);
        if (test.Forward(in msg)) return 2;
        if (!new Checker(new byte[] { 1,0,0,0,4,3,2,1 }).Check(in header)) return 3;
        var packet = new Packet<int> { Tag = 1, Payload = 0x01020304 };
        if (!new Checker(new byte[] { 1,0,0,0,4,3,2,1 }).Forward(in packet)) return 4;
        var small = new Packet<byte> { Tag = 7, Payload = 8 };
        if (!new Checker(new byte[] { 7,8 }).Check(in small)) return 5;
        var view = new Alias { Low = 0x1234, High = 0xABCD };
        if (view.Low != 0xCD34 || view.Tail != 0xAB || !new Checker(new byte[] { 0x34,0xCD,0xAB,0 }).Check(in view))
            return 6;
        Console.WriteLine("PASS independent owner, forwarded call, dense, padded and overlapping records");
        return 0;
    }
}
