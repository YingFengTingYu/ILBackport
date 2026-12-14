using System;

public static unsafe class Caller
{
    public static int Probe(int offset)
    {
        var data = new byte[9];
        int value = 12;
        Cells.Pair(&value, &value);
        fixed (byte* all = data) Cells.Write(all + 4, value);
        int result;
        try
        {
            Span<byte> window = new Span<byte>(data, 3, 2);
            fixed (byte* p = window) result = Cells.Read(p + offset);
        }
        finally { value++; }
        return value * 100 + result;
    }
}
