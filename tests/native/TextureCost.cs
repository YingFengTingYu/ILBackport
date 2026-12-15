extern alias port;
using System;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using WindEngine.Textures;
using Bytes = port::System.Span<byte>;
using Input = port::System.ReadOnlySpan<byte>;

public static class TextureCost
{
    delegate void Decode(string enc, Input payload, AssetMip mip, int level, Bytes target);

    public static void Main()
    {
        var decoder = typeof(AssetMip).Assembly.GetType("WindEngine.Textures.Decoding.TextureDecoder", true);
        var decode = (Decode)Delegate.CreateDelegate(typeof(Decode),
            decoder.GetMethod("Decode", BindingFlags.Static | BindingFlags.NonPublic));
        foreach (var encoding in new[] { "pvrtc1-4", "bc1" })
        {
            const int size = 256, count = 10;
            var src = new byte[size * size / 2];
            var dst = new byte[size * size * 4];
            for (int i = 0; i < src.Length; ++i) src[i] = unchecked((byte)(i * 73 + i * i * 11 + 37));
            var mip = new AssetMip(size, size, 0L, src.Length, encoding == "bc1" ? size * 2 : 0);
            for (int n = 0; n < 5; n++) decode(encoding, src, mip, 0, dst);
            var clock = new Stopwatch();
            for (int repeat = 0; repeat < 5; repeat++)
            {
                int g0 = GC.CollectionCount(0), g2 = GC.CollectionCount(2);
#if MODERN
                long bytes = GC.GetAllocatedBytesForCurrentThread();
#endif
                clock.Reset();
                clock.Start();
                for (int n = 0; n < count; n++) decode(encoding, src, mip, 0, dst);
                clock.Stop();
#if MODERN
                string allocation = ((GC.GetAllocatedBytesForCurrentThread() - bytes) / count).ToString();
#else
                string allocation = "";
#endif
                int collections0 = GC.CollectionCount(0) - g0, collections2 = GC.CollectionCount(2) - g2;
                using (var sha = SHA256.Create())
                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                        "{0},{1},{2},{3:F3},{4},{5},{6},{7}", Environment.Version, IntPtr.Size, encoding,
                        clock.Elapsed.TotalMilliseconds / count, allocation, collections0, collections2,
                        BitConverter.ToString(sha.ComputeHash(dst)).Replace("-", "")));
            }
        }
    }
}
