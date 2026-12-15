using System;
using System.IO;
using System.Collections;
using System.Reflection;
using System.Numerics;
using WindEngine.App.Storage;
using WindEngine.Graphics.Rendering;

static class PhoneCore
{
#if PHONE
    struct Custom { public byte First; public int Last; }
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
#endif
    }

    static ArrayList Inspect(Type type, string name, object owner)
    {
        var list = new ArrayList();
        foreach (var item in (IEnumerable)type.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(owner)) list.Add(item);
        return list;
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
            Buffers();
            string result = Markdown();
            File.WriteAllBytes(args[0], System.Text.Encoding.UTF8.GetBytes(result));
            Console.WriteLine(result);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 2; }
    }
}
