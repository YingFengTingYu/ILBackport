using System;
using System.Runtime.InteropServices;

[StructLayout(LayoutKind.Sequential, Pack = 2)]
struct Message
{
    public short Tag;
    public Header Header;
    public ushort Count;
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
        Console.WriteLine("PASS independent record owner, forwarded generic call and nested field change");
        return 0;
    }
}
