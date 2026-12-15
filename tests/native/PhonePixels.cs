using System;
using System.Reflection;
using WindEngine;
using WindEngine.Textures;

static class PhonePixels
{
    const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    delegate void Read(Rect region, Span<int> output);
    static readonly Assembly Engine = typeof(AssetMip).Assembly;
    static readonly Type Image = Engine.GetType("WindEngine.Textures.AssetImage", true);
    static readonly FieldInfo Reload = Image.GetField("readSource", Members);
    static int[] observing;

    public static void FailAfterWrite(Rect region, Span<byte> destination)
    {
        destination.Slice(1, 2).Fill(0x7a);
        if (observing[1] != 0x007a7a00) throw new Exception("image callback did not share storage");
        observing[1] |= 5;
        if (destination.ToArray()[0] != 5) throw new Exception("stale image callback");
        throw new FormatException();
    }

    // Bind just the CPU read side. No GPU device or window is needed for
    // AssetImage.Read, whose only instance dependency is its reload delegate.
    static Read Bind(Delegate reload)
    {
#pragma warning disable SYSLIB0050
        object image = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(Image);
#pragma warning restore SYSLIB0050
        Reload.SetValue(image, reload);
        var read = Image.GetMethod("WindEngine.Graphics.Imaging.IImagePixelSource.Read", Members);
        return (Read)Delegate.CreateDelegate(typeof(Read), image, read);
    }

    static string ReadImage(string format, byte[] bytes, int pitch)
    {
        var levels = new[] { new AssetMip(2, 2, 1L, pitch * 2, pitch) };
        var prepared = Engine.GetType("WindEngine.Textures.Upload.PreparedTexture", true);
        var data = Activator.CreateInstance(prepared, Members, null, new object[] {
            format, levels, new ReadOnlyMemory<byte>(bytes), false }, null);
        var read = Bind(Delegate.CreateDelegate(Reload.FieldType, data, prepared.GetMethod("ReadPixels", Members)));
        int[] result = { 17, 0, 0, 0, 23 };
        read(new Rect(0, 0, 2, 2), new Span<int>(result, 1, 3)); // one row + tail
        if (result[0] != 17 || result[4] != 23) throw new Exception("pixel bounds");
        byte[] raw = new byte[12];
        System.Buffer.BlockCopy(result, 4, raw, 0, 12);
        return BitConverter.ToString(raw);
    }

    static string Layout(string to, bool inPlace)
    {
        var stored = new[] { new AssetMip(3, 1, 0L, 6, 6) };
        var output = to == "bgr565" ? stored : new[] { new AssetMip(3, 1, 0L, 12, 12) };
        int length = output[0].Length;
        var plan = Activator.CreateInstance(Engine.GetType("WindEngine.Textures.Upload.TexturePlan", true),
            Members, null, new object[] { null, "rgb565", "rgb565", stored, 6, to, output, length, null, false }, null);
        var converter = Engine.GetType("WindEngine.Textures.Pixels.PixelConverter", true);
        var prepare = converter.GetMethod("PrepareLayout", BindingFlags.Static | BindingFlags.NonPublic);
        byte[] bytes = { 18, 0, 248, 224, 7, 31, 0, 0, 0, 0, 0, 0, 0, 19 };
        var memory = new Memory<byte>(bytes, 1, length);
        var result = (ReadOnlyMemory<byte>)prepare.Invoke(null, new object[] { plan,
            (ReadOnlyMemory<byte>)memory.Slice(0, 6), inPlace ? memory : default });
        if (bytes[0] != 18 || bytes[13] != 19 || result.Length != length ||
            result.Equals((ReadOnlyMemory<byte>)memory) != inPlace ||
            (!inPlace && (bytes[1] != 0 || bytes[2] != 248))) throw new Exception("layout ownership");
        return BitConverter.ToString(result.Span.ToArray());
    }

    public static string Run()
    {
        observing = new int[3];
        var fail = Bind(Delegate.CreateDelegate(Reload.FieldType, typeof(PhonePixels).GetMethod("FailAfterWrite")));
        try { fail(new Rect(0, 0, 1, 1), new Span<int>(observing, 1, 1)); throw new Exception("expected failure"); }
        catch (FormatException) { }
        if (observing[1] != 0x007a7a05) throw new Exception("lost partial writes");
        string result = "\npixels565=" + ReadImage("rgb565", new byte[] { 0,0,248,224,7,0,0,31,0,0,0,0,0 }, 6);
        result += "\npixelsBGRA=" + ReadImage("bgra8888", new byte[] { 0,1,2,3,4,5,6,7,8,0,0,9,10,11,12,13,14,15,16,0,0 }, 10);
        foreach (var to in new[] { "bgr565", "rgba8888" })
        {
            string packed = Layout(to, true);
            if (packed != Layout(to, false)) throw new Exception("in-place conversion mismatch");
            result += "\nlayout-" + to + "=" + packed;
        }
        return result;
    }
}
