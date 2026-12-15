using System;
using System.IO;
using System.Reflection;
using WindEngine.Textures;

public static class PhoneTextures
{
    delegate void Decode(string encoding, ReadOnlySpan<byte> data, AssetMip mip, int level, Span<byte> output);

    public static byte[] Run()
    {
        var type = typeof(AssetMip).Assembly.GetType("WindEngine.Textures.Decoding.TextureDecoder");
        var decode = (Decode)Delegate.CreateDelegate(typeof(Decode),
            type.GetMethod("Decode", BindingFlags.Static | BindingFlags.NonPublic));
        using (var capture = new MemoryStream())
        {
            // PVRTC1 uses a twiddled grid, two blocks minimum per dimension.
            Sample(decode, capture, "pvrtc1-2-rgb", 16, 8, 0, 32, true);
            Sample(decode, capture, "pvrtc1-2-rgba", 8, 4, 0, 32, false);
            Sample(decode, capture, "pvrtc1-4-rgb", 8, 8, 0, 32, true);
            Sample(decode, capture, "pvrtc1-4", 16, 8, 0, 64, false);
            Sample(decode, capture, "pvrtc2-2", 13, 7, 16, 32, false);
            Sample(decode, capture, "pvrtc2-4", 7, 5, 16, 32, false);
            // Full and clipped PixelBlock.Store, including partial rows.
            Sample(decode, capture, "bc1", 8, 8, 16, 32, false);
            Sample(decode, capture, "bc3", 7, 5, 32, 64, false);
            return capture.ToArray();
        }
    }

    static void Sample(Decode decode, MemoryStream capture, string format, int w, int h, int pitch, int length, bool opaque)
    {
        byte[] source = new byte[length + 5];
        for (int i = 0; i < source.Length; ++i) source[i] = unchecked((byte)(i * 73 + i * i * 11 + 37));
        var mip = new AssetMip(w, h, 3L, length, pitch);
        int size = w * h * 4;
        var result = new byte[size + 3];
        result[0] = result[size + 1] = result[size + 2] = 0xE3;
        decode(format, source, mip, 0, new Span<byte>(result, 1, size + 1));
        if (result[0] != 0xE3 || result[size + 1] != 0xE3 || result[size + 2] != 0xE3)
            throw new Exception(format + " bounds");
        bool nonzero = false;
        for (int i = 1; i < size; i += 4)
        {
            if (opaque && result[i + 3] != 255) throw new Exception(format + " alpha");
            nonzero |= result[i] != 0 || result[i + 1] != 0 || result[i + 2] != 0;
        }
        if (!nonzero) throw new Exception(format + " empty");
        capture.Write(result, 1, size);
    }
}
