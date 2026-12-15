using System;
#if MODERN
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
#endif

public static class Views
{
    public static int Probe()
    {
        var words = new int[4];
        if (((object)words as byte[]) != null) throw new Exception("Unexpected array cast");
        var copy = new byte[16];
        Buffer.BlockCopy(words, 0, copy, 0, copy.Length);
        copy[1] = 1;
        if (words[0] != 0) throw new Exception("Unexpected alias");
        Buffer.SetByte(words, 1, 1);
        if (Buffer.ByteLength(words) != 16 || Buffer.GetByte(words, 1) != 1 || words[0] != 256)
            throw new Exception("Expected a little-endian shared byte view");
#if MODERN
        words[0] = 0;
        var bytes = MemoryMarshal.AsBytes(words.AsSpan());
        bytes[1] = 1;
        if (bytes.Length != 16 || words[0] != 256) throw new Exception("AsBytes");
        words[0] = 0;
        MemoryMarshal.Cast<int, byte>(words.AsSpan())[1] = 1;
        if (words[0] != 256) throw new Exception("Cast");
        // Check identity and the array header only. Unsafe.As does not create
        // a byte array or rescale the length. Never index this false type.
        var retyped = Unsafe.As<byte[]>(words);
        if (!ReferenceEquals(retyped, words) || retyped.Length != words.Length ||
            ((object)retyped).GetType() != typeof(int[])) throw new Exception("Array header");
        words[0] = 0;
        Unsafe.As<int, byte>(ref words[0]) = 5;
        if (words[0] != 5) throw new Exception("As");
        words[0] = 256;
#endif
        return words[0];
    }

#if !PHONE
    public static int Main()
    {
        int result = Probe();
        Console.WriteLine("CLR {0} as byte[] = null, BlockCopy = copy, SetByte = {1}", Environment.Version, result);
#if MODERN
        Console.WriteLine("MemoryMarshal.AsBytes, Cast and Unsafe.As compiled with /unsafe- and shared storage");
        Console.WriteLine("Unsafe.As<byte[]>(int[4]) still has runtime type Int32[] and Length 4. AsBytes length 16.");
#endif
        return result == 256 ? 0 : 1;
    }
#endif
}
