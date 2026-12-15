public static unsafe class Cells
{
    public static void Pair(int* a, int* b)
    {
        *a = *a + 2;
        *b = *a + 3;
    }

    public static int Read(byte* p) => *p;
    public static void Write(byte* p, int value) => *p = (byte)value;
    public static int Mixed(int* p)
    {
        *p = 0;
        ((byte*)p)[1] = 1;
        return *p;
    }
    public static void Word(byte* p) => *(int*)p = 0x12345678;
}
