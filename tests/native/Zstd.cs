using System;
using System.IO;
using ZstdSharp;
using ZstdSharp.Unsafe;

static class ZstdTest
{
    static void Check(bool ok, string operation)
    {
        if (!ok) throw new Exception(operation);
    }
    static void Equal(byte[] input, byte[] output)
    {
        Check(input.Length == output.Length, "length");
        for (int i = 0; i < input.Length; i++)
            if (input[i] != output[i]) throw new Exception("byte " + i);
    }
    static void Frame(byte[] input, byte[] dictionary, int workers, string file, bool write)
    {
        using (var c = new Compressor(3))
        using (var d = new Decompressor())
        {
            if (dictionary != null) { c.LoadDictionary(dictionary); d.LoadDictionary(dictionary); }
            if (workers > 0) c.SetParameter(ZSTD_cParameter.ZSTD_c_nbWorkers, workers);
            var result = c.Wrap(input).ToArray();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Equal(input, d.Unwrap(result, input.Length).ToArray());
            if (write) File.WriteAllBytes(file, result);
            byte[] frame = File.ReadAllBytes(file);
            Equal(input, d.Unwrap(frame, input.Length).ToArray());
            var source = new byte[input.Length + 9];
            var target = new byte[Compressor.GetCompressBound(input.Length) + 9];
            Array.Copy(input, 0, source, 3, input.Length);
            int size = c.Wrap(new ArraySegment<byte>(source, 3, input.Length),
                new ArraySegment<byte>(target, 5, target.Length - 5));
            Check(Decompressor.GetDecompressedSize(new ArraySegment<byte>(target, 5, size)) == (ulong)input.Length, "size");
            var actual = new byte[input.Length + 9];
            Check(d.Unwrap(target, 5, size, actual, 3, input.Length) == input.Length, "offset");
            Equal(source, actual);
            try { d.Unwrap(frame, 0, frame.Length - 1, actual, 3, input.Length); throw new Exception("truncation accepted"); }
            catch (ZstdException) { }
            Console.WriteLine("PASS frame " + input.Length + " -> " + result.Length);
        }
    }
    static void Stream(byte[] data)
    {
        using (var ms = new MemoryStream())
        {
            using (var s = new CompressionStream(ms, 3, 1024, true))
            {
                s.Write(data, 0, 507);
                s.Flush();
                s.Write(data, 507, data.Length - 507);
            }
            ms.Position = 0;
            using (var d = new DecompressionStream(ms, 4096, true, true))
            using (var result = new MemoryStream())
            {
                byte[] b = new byte[1137];
                int count;
                while ((count = d.Read(b, 0, b.Length)) > 0) result.Write(b, 0, count);
                Equal(data, result.ToArray());
            }
            Console.WriteLine("PASS stream");
        }
    }
    static int Main(string[] args)
    {
        try
        {
            Console.WriteLine(Environment.Version + " " + IntPtr.Size * 8 + " " + typeof(Compressor).Assembly.FullName);
            Check(Environment.Version.Major == int.Parse(args[1]), "wrong runtime");
            bool write = args[2] == "write";
            var data = new byte[5000123];
            uint state = 123456;
            for (int i = 0; i < data.Length; i++)
            {
                state = unchecked(1664525 * state + 1013904223);
                data[i] = (byte)((state >> 24) % (1 + i / 4096 % 71));
            }
            var dict = new byte[8192];
            Array.Copy(data, 0, dict, 0, dict.Length);
            Frame(new byte[0], null, 0, args[0] + ".empty", write);
            Frame(dict, dict, 0, args[0] + ".dict", write);
            Frame(data, null, 0, args[0] + ".plain", write);
            Frame(data, null, 2, args[0] + ".multi", write);
            Stream(data);
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
