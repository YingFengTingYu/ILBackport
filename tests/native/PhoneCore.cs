using System;
using System.IO;
using System.Collections;
using System.Reflection;
using System.Numerics;
using WindEngine.App.Storage;
using WindEngine.Graphics.Rendering;
using WindEngine.Assets.Storage;
using WindEngine.Resources;

static class PhoneCore
{
    static void Archive(string directory)
    {
        var data = new byte[513];
        for (int i = 0; i < data.Length; ++i) data[i] = (byte)(i * 17 + 3);
        // The packaged stream callback must work without a host directory.
        using (var resources = new ResourceManager(path =>
        {
            if (path != "wind-assets/probe.bin") throw new Exception(path);
            return new MemoryStream(data, false);
        }))
        using (var stream = resources.InstalledAssets.OpenRead("probe.bin"))
            if (stream.ReadByte() != data[0]) throw new Exception("stream provider");
        var path = Path.Combine(directory, "Game.content");
#if PHONE
        try { using (var missing = new ResourceManager()) { } throw new Exception("unexpected directory"); }
        catch (PlatformNotSupportedException) { }
        ILBackport.PhonePaths.BaseDirectory = directory;
        var manager = new ResourceManager();
        var archive = (ContentArchive)manager.InstalledAssets;
#else
        var hashes = new System.Collections.Generic.Dictionary<string, string>();
        hashes.Add("probe.bin", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data)));
        ContentArchive.Publish(path, hashes, new LooseAssetStorage(_ => new MemoryStream(data, false)));
        var archive = new ContentArchive(path);
#endif
        using (var a = archive.OpenRead("probe.bin"))
        using (var b = archive.OpenRead("probe.bin"))
        {
#if PHONE
            manager.Dispose();
#else
            archive.Dispose();
#endif
            a.Seek(119, SeekOrigin.Begin);
            b.Seek(-2, SeekOrigin.End);
            if (a.ReadByte() != data[119] || b.ReadByte() != data[511] || a.ReadByte() != data[120] ||
                b.ReadByte() != data[512] || b.ReadByte() != -1) throw new Exception("archive cursor");
            a.Position = 0;
            for (int i = 0; i < data.Length; ++i)
                if (a.ReadByte() != data[i]) throw new Exception("archive byte " + i);
        }
        Console.WriteLine("PASS stream provider and shared Game.content, 513 bytes");
    }

#if PHONE
    struct Custom { public byte First; public int Last; }
    // A consumer compiled directly against the old DLLs can supply its own
    // byte contract, even when the converter never sees this type.
    struct External : ILBackport.IScalarSnapshot
    {
        public int Value;
        public int WriteScalar(byte[] data, int offset) => ILBackport.Library.StoreScalar(data, offset, Value);
    }
#endif
    sealed class Saves : GameUserData
    {
        public byte[] Data;
        public bool Fail;
        public override byte[] Read(string key) => Data;
        public override void Write(string key, ReadOnlySpan<byte> bytes)
        {
            if (Fail) throw new IOException();
            Data = bytes.ToArray();
        }
    }
    static void Settings()
    {
        var store = new Saves();
        var user = new UserDataRegistry(store);
        user.SetString("language", "简体中文");
        user.SetBool("active", true);
        user.SetInt("count", -12345);
        user.SetDouble("rate", 1.25);
        user = new UserDataRegistry(store);
        store.Fail = true;
        try { user.SetString("language", "lost"); throw new Exception("write should fail"); }
        catch (IOException) { }
        if (user.GetString("language") != "简体中文" || user.GetBool("active") != true ||
            user.GetInt("count") != -12345 || user.GetDouble("rate") != 1.25 ||
            user.GetString("missing") != null) throw new Exception("settings round trip");
    }

    static void Buffers()
    {
        var buffer = new WindEngine.Buffer();
        byte[] source = { 4, 3, 2, 1 };
        byte[] dest = { 5, 5, 5, 5 };
#if PHONE
        buffer.WriteBytes(new ReadOnlySpan<byte>(source, 1, 2), 2);
        buffer.InnerStream.Position = 0;
        buffer.ReadBytes(new Span<byte>(dest, 1, 2), 2);
        try { buffer.ReadBytes(new Span<byte>(dest, 1, 1), 2); throw new Exception("bounds"); }
        catch (ArgumentOutOfRangeException) { }
#else
        buffer.WriteBytes(in source[1], 2);
        buffer.InnerStream.Position = 0;
        buffer.ReadBytes(ref dest[1], 2);
#endif
        if (dest[0] != 5 || dest[1] != 3 || dest[2] != 2 || dest[3] != 5) throw new Exception("buffer");
        var cache = new RenderConstantCache();
        float plus = 0, minus = BitConverter.ToSingle(BitConverter.GetBytes(int.MinValue), 0);
#if PHONE
        bool Changed<T>(ref T item) where T : unmanaged => cache.Update(ref item);
#else
        bool Changed<T>(ref T item) where T : unmanaged => cache.Update(in item);
#endif
        if (!Changed(ref plus) || Changed(ref plus) || !Changed(ref minus)) throw new Exception("numeric bits");
        var matrix = Matrix4x4.Identity;
        if (!Changed(ref matrix) || Changed(ref matrix)) throw new Exception("matrix bits");
        var camera = typeof(RenderConstantCache).Assembly.GetType("WindEngine.Graphics.Geometry.PerspectiveCamera3D", true);
        var finite = camera.GetMethod("IsFinite", BindingFlags.Static | BindingFlags.NonPublic, null,
            new[] { typeof(Matrix4x4).MakeByRefType() }, null);
        if (!(bool)finite.Invoke(null, new object[] { matrix })) throw new Exception("identity");
        matrix.M43 = float.NaN;
        if ((bool)finite.Invoke(null, new object[] { matrix })) throw new Exception("NaN");
#if PHONE
        var record = new Custom { First = 7, Last = 10 };
        try { Changed(ref record); throw new Exception("unexpected custom layout"); }
        catch (NotSupportedException) { }
        var external = new External { Value = 42 };
        int same = external.Value;
        if (!Changed(ref external) || Changed(ref same)) throw new Exception("external writer");
#endif
    }

    static ArrayList Inspect(Type type, string name, object owner)
    {
        var list = new ArrayList();
        foreach (var item in (IEnumerable)type.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(owner)) list.Add(item);
        return list;
    }

    static string CacheBytes()
    {
        var cache = new RenderConstantCache();
        var output = new System.Text.StringBuilder();
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        void Capture(string name)
        {
            var data = (byte[])typeof(RenderConstantCache).GetField("bytes", flags).GetValue(cache);
            var size = (int)typeof(RenderConstantCache).GetField("length", flags).GetValue(cache);
            output.AppendLine(name + "=" + BitConverter.ToString(data, 0, size));
        }
        ScalarCache.Run(cache, Capture);
        var item = new ScalarCache.Padded { First = 1, Last = 123 };
        ScalarCache.Put(cache, item);
#if PHONE
        // Set a real padding byte on the rebound CLR. Normal application code
        // does not need, and on the phone cannot assume, private reflection.
        object box = item;
        typeof(ScalarCache.Padded).GetField("<ScalarPadding>2", flags).SetValue(box, (byte)0xED);
        item = (ScalarCache.Padded)box;
        if (!cache.Update(ref item) || cache.Update(ref item)) throw new Exception("padding");
#else
        System.Runtime.InteropServices.MemoryMarshal.AsBytes(
            System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref item, 1))[2] = 0xED;
        if (!cache.Update(in item) || cache.Update(in item)) throw new Exception("padding");
#endif
        Capture("dirty-padding");
        var packet = ScalarCache.MakePacket();
        ScalarCache.Put(cache, packet);
#if PHONE
        void Dirty<T>(ref T value) where T : struct
        {
            object obj = value;
            typeof(T).GetField("<ScalarPadding>1", flags).SetValue(obj, (byte)0x55);
            typeof(T).GetField("<ScalarPadding>11", flags).SetValue(obj, (byte)0xAB);
            value = (T)obj;
        }
        Dirty(ref packet);
        if (!cache.Update(ref packet) || cache.Update(ref packet)) throw new Exception("generic padding");
#else
        var raw = System.Runtime.InteropServices.MemoryMarshal.AsBytes(
            System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref packet, 1));
        raw[1] = 0x55;
        raw[11] = 0xAB;
        if (!cache.Update(in packet) || cache.Update(in packet)) throw new Exception("generic padding");
#endif
        Capture("dirty-generic-padding");
        return output.ToString();
    }

    static string Markdown()
    {
        var type = typeof(UserDataRegistry).Assembly.GetType("WindEngine.UI.Controls.UiMarkdownDocument", true);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        string text = "# A Test Café 中文\n\n**强调** [示例](https://example.com) &amp; \u0060code\u0060\n\n" +
             "| L | R |\n| :--- | ---: |\n| 左 | 右 |\n\n- one\n- two\n\n> quote";
        var doc = type.GetConstructor(flags, null, new[] { typeof(string) }, null).Invoke(new object[] { text });
        string plain = (string)type.GetProperty("PlainText", flags).GetValue(doc, null);
        var links = Inspect(type, "Links", doc);
        var paragraphs = Inspect(type, "Paragraphs", doc);
        var first = paragraphs[0];
        var heading = first.GetType().GetField("HeadingId", flags).GetValue(first);
        if (links.Count != 1 || paragraphs.Count < 3 || heading == null || !plain.Contains("左\t右"))
            throw new Exception("Markdown structure " + plain);
        string html = Markdig.Markdown.ToHtml("[x](https://例子.测试/💡) [y](https://bücher.de/中)");
        if (!html.Contains("xn--fsqu00a.xn--0zwm56d") || !html.Contains("xn--bcher-kva.de") || !html.Contains("%F0%9F%92%A1"))
            throw new Exception(html);
        return plain + "\n" + heading + "\n" + paragraphs.Count + "\n" + html;
    }

    static int Main(string[] args)
    {
        try
        {
            Console.WriteLine("Runtime " + Environment.Version + ", bytes per pointer " + IntPtr.Size);
            if (Environment.Version.Major != int.Parse(args[1])) return 1;
#if PHONE
            Console.WriteLine("Loaded Core {0} and Markdig {1} types", typeof(UserDataRegistry).Assembly.GetTypes().Length,
                typeof(Markdig.Markdown).Assembly.GetTypes().Length);
#endif
            Settings();
            Archive(Path.GetDirectoryName(args[0]));
            Buffers();
            string result = CacheBytes() + Markdown() + "\nprimitive=" + PrimitiveViews.Run() + PhonePixels.Run();
            result += "\nrecords=" + ByteRecords.Run();
            result += "\nmixed=" + MixedRecords.Run() + "\nvertices=" + VertexViews.Run();
            File.WriteAllBytes(args[0] + ".rgba", PhoneTextures.Run());
            File.WriteAllBytes(args[0], System.Text.Encoding.UTF8.GetBytes(result));
            Console.WriteLine(result);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 2; }
    }
}
