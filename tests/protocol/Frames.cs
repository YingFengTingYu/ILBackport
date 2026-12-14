using System;
using System.IO;
using System.Security.Cryptography;
using WindEngine.Assets.Catalog;
using ILBackport.Compression;

class Frames
{
    static void Reject(Decompressor decoder, byte[] frame, int capacity)
    {
        try { decoder.Unwrap(frame, new byte[capacity]); }
        catch (InvalidDataException) { return; }
        throw new Exception("Invalid frame accepted");
    }

    static void CheckFrames()
    {
        using var decoder = new Decompressor();
        var random = new Random(470);
        foreach (int level in new[]{ 1, 3, 9 })
        {
            using var compressor = new ZstdSharp.Compressor(level);
            compressor.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_checksumFlag, 1);
            foreach (int size in new[] { 0, 1, 15, 37, 255, 256, 64000, 131071, 131072, 131073, 524288 })
            {
                var data = new byte[size];
                foreach (int range in new[]{ 256, 19, 1 })
                {
                    random.NextBytes(data);
                    if (range < 256) for (int i = 0; i < size; i++) data[i] %= (byte)range;
                    var frame = compressor.Wrap(data).ToArray();
                    if (!decoder.Unwrap(frame, size).SequenceEqual(data)) throw new Exception("Checksum frame mismatch");
                    if (size > 0) Reject(decoder, frame, size - 1);
                    Reject(decoder, frame[..^1], size);
                    frame[frame.Length-1] ^= 1;
                    Reject(decoder, frame, size);
                }
            }
        }
        Console.WriteLine("PASS 99 checksum frames and malformed or oversized inputs");
    }

    static int Main(string[] args)
    {
        CheckFrames();
        int checkedFrames = 0, metrics = 0;
        using var decoder = new Decompressor();
        using var reference = new ZstdSharp.Decompressor();
        foreach (var path in Directory.GetFiles(args[0], "*.catalog"))
        {
            using var file = File.OpenRead(path);
            var catalog = AssetMetadata.ReadCatalog(file);
            foreach (var item in catalog.Resources)
            {
                var blob = item.Location ?? throw new Exception("Missing location " + item.Id);
                var bundle = Array.Find(catalog.Bundles, b => b.Name == item.BlobBundle);
                using var packed = File.OpenRead(Path.Combine(args[0], bundle.Hash + ".bundle"));
                packed.Position = blob.Offset;
                byte[] data = new byte[blob.StoredLength];
                packed.ReadExactly(data);
                byte[] decoded = data;
                if (blob.Zstd)
                {
                    decoded = new byte[blob.Length];
                    if (decoder.Unwrap(data, decoded) != decoded.Length || !reference.Unwrap(data).SequenceEqual(decoded))
                        throw new Exception("Frame mismatch " + item.Id);
                    if (item.Type == "wind.font") Console.WriteLine("{0} {1} -> {2}", item.Id, data.Length, decoded.Length);
                    checkedFrames++;
                }
                if (Convert.ToHexStringLower(SHA256.HashData(decoded)) != blob.Hash) throw new Exception("Hash mismatch " + item.Id);
                if (item.Properties != null && item.Properties.TryGetValue("layout_metrics", out var text))
                {
                    var frame = Convert.FromBase64String(text);
                    if (!decoder.Unwrap(frame, 1 << 26).SequenceEqual(reference.Unwrap(frame))) throw new Exception("Layout metrics");
                    metrics++;
                }
            }
        }
        if (checkedFrames == 0 || metrics == 0) throw new Exception("Expected compressed data");
        Console.WriteLine("PASS Zstd frames {0}, layout metrics {1}", checkedFrames, metrics);
        return 0;
    }
}
