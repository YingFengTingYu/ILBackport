public static class Escape
{
    public static unsafe long Address(byte[] bytes)
    {
        fixed (byte* p = &bytes[0]) return (long)p;
    }
}
