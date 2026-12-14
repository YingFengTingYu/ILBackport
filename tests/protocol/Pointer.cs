public static class PointerProbe
{
    public static unsafe byte Modify(byte[] storage, int start, int delta, byte mask)
    {
        fixed (byte* origin = &storage[start])
        {
            byte* cursor = origin + delta;
            cursor[0] ^= mask;
            return *cursor;
        }
    }

    public static unsafe void Store(byte[] storage, int start, int delta, byte value)
    {
        fixed (byte* origin = &storage[start])
            *(origin - delta) = value;
    }

    public static unsafe int Sum(byte[] storage, int start, int length)
    {
        int result = 0;
        fixed (byte* p = &storage[start])
            for (int i = 0; i < length; i++) result += p[i];
        return result;
    }

    public static unsafe int Scratch(int size, int index, byte value)
    {
        byte* bytes = stackalloc byte[size];
        bytes[index] = value;
        return bytes[index];
    }

    public static unsafe int Alloc(int size, int index, byte value)
    {
        byte* bytes = (byte*)System.Runtime.InteropServices.NativeMemory.Alloc((nuint)size);
        try
        {
            bytes[index] = value;
            return bytes[index];
        }
        finally { System.Runtime.InteropServices.NativeMemory.Free(bytes); }
    }
}
