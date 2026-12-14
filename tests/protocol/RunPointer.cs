using System;
static class RunPointer
{
    static void Bounds(Action run)
    {
        try { run(); throw new Exception("Missing pointer bounds check"); }
        catch (IndexOutOfRangeException) { }
    }

    static void Half(int bits, float expected)
    {
        byte[] data = { (byte)bits, (byte)(bits >> 8) };
        float actual = (float)System.Buffers.Binary.BinaryPrimitives.ReadHalfLittleEndian(data);
        if (!actual.Equals(expected)) throw new Exception("Half " + bits);
    }

    static void Main()
    {
        Half(0x0000, 0);
        Half(0x3c00, 1);
        Half(0xbc00, -1);
        Half(0x0001, 1f / 16777216);
        Half(0x7bff, 65504);
        Half(0xfc00, float.NegativeInfinity);
        Half(0x7e00, float.NaN);
        var bytes = new byte[] { 10, 20, 30, 40 };
        if (PointerProbe.Modify(bytes, 1, 2, 15) != 39 || bytes[3] != 39)
            throw new Exception("Offset read/write");
        PointerProbe.Store(bytes, 2, 1, 100);
        if (bytes[0] != 10 || bytes[1] != 100 || bytes[2] != 30 || bytes[3] != 39)
            throw new Exception("Pointer subtraction");
        if (PointerProbe.Sum(bytes, 1, 3) != 169 || PointerProbe.Scratch(12, 9, 47) != 47 ||
            PointerProbe.Alloc(12, 10, 147) != 147) throw new Exception("Pointer loop or allocation");
        Bounds(() => PointerProbe.Alloc(2, 2, 1));
        Bounds(() => PointerProbe.Scratch(2, -1, 1));
        Bounds(() => PointerProbe.Modify(bytes, 4, -1, 0));
        Bounds(() => PointerProbe.Modify(bytes, 1, 3, 0));
        Bounds(() => PointerProbe.Store(bytes, 0, 1, 0));
        Console.WriteLine("PASS array pointer aliasing, offsets and bounds");
    }
}
