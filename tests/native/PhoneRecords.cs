using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using System.IO;
using System.Text.Json.Serialization;
using System.Threading;

[JsonSerializable(typeof(Report))]
internal partial class TestContext : JsonSerializerContext { }
public record Report(string Caption, Item[] Items, int? Code);
public record Item(int Index, float Weight);

public static class PhoneRecords
{
    [InlineArray(6)]
    struct Six
    {
        int first;
        [UnscopedRef] public Span<int> Edit() => this;
        [UnscopedRef] public readonly ReadOnlySpan<int> Read() => this;
    }
    struct Pair { public Six First, Second; }

    static void Write(Span<int> slot, int value) { slot[3] = value; }
    static int Observe(ReadOnlySpan<int> slot) => slot[3];
    static int Nested(int n)
    {
        Six value = default;
        Write(value.Edit(), n);
        var seen = value.Read();
        Write(value.Edit(), n + 1);
        if (n > 0) Nested(n - 1);
        GC.Collect();
        return Observe(seen);
    }
    static void WritePair(bool fail, Span<int> a, Span<int> b)
    {
        a[0] = 3;
        b[2] = 7;
        if (fail) throw new ArgumentException();
    }
    static void Project(bool fail, out Pair target)
    {
        target = default;
        var a = target.First.Edit();
        var b = target.Second.Edit();
        WritePair(fail, a, b);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Quad { public byte X, Y, Z, W; }

    static void Paint(Span<Quad> colors) { colors[1].Y = 71; }
    static void Pixels(Span<byte> data) => Paint(MemoryMarshal.Cast<byte, Quad>(data));
    static byte[] Bytes(ReadOnlySpan<Quad> colors) => MemoryMarshal.AsBytes(colors).ToArray();
    static void Operate(Span<ushort> words) { words[0] = 0x4567; }
    static void Reorder(Span<byte> data) => Operate(MemoryMarshal.Cast<byte,ushort>(data));
    static int Arithmetic(int x)
    {
        Span<int> a = stackalloc int[] { x * 13, x * 11, x * 9, x };
        Span<int> b = stackalloc int[] { -1, -1, -1 };
        return a[2] + b[2];
    }
    static int CheckJson()
    {
        var info = TestContext.Default.Report;
        var doc = new Report("字 \n \"& \U0001F3C1", new[] { new Item(7, 1.5f) }, null);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(doc, info);
        var copy = JsonSerializer.Deserialize(bytes, info);
        if (copy.Caption != doc.Caption || copy.Items[0].Weight != 1.5f || copy.Code != null) return 10;
        using var parsed = JsonDocument.Parse(bytes);
        IEnumerable<JsonElement> rows = parsed.RootElement.GetProperty("Items").EnumerateArray();
        if (rows.Single().GetProperty("Index").GetInt32() != 7) return 11;
        foreach (var invalid in new[] { "01", "[1,]", "\"\\q\"", "{\"a\":2,}", "true false" })
        {
            try { using var bad = JsonDocument.Parse(invalid); return 12; } catch (JsonException) { }
        }
        try { JsonSerializer.Deserialize("{\"Items\":false}", info); return 13; } catch (JsonException) { }
        return 0;
    }

    static int CheckNodes()
    {
        var values = new JsonObject { ["name"] = "测试", ["enabled"] = true, ["number"] = 12, ["scale"] = 1.25 };
        if (!values.TryGetPropertyValue("name", out var original)) return 20;
        values["name"] = "next";
        values["name"] = original;
        values["nullable"] = null;
        if (!values.Remove("nullable") || values.Remove("missing")) return 21;
        var items = new JsonArray();
        items.Add((JsonNode)new JsonObject { ["time"] = long.MaxValue, ["payload"] = (string)null });
        values["items"] = items;
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer)) values.WriteTo(writer);
        var parsed = (JsonObject)JsonNode.Parse(buffer.ToArray());
        if (!(parsed["number"] is JsonValue number) || !number.TryGetValue(out int n) || n != 12 ||
            !number.TryGetValue(out double d) || d != 12 || number.TryGetValue(out string _) ||
            !((JsonValue)parsed["scale"]).TryGetValue(out double scale) || scale != 1.25 ||
            !((JsonValue)parsed["enabled"]).TryGetValue(out bool enabled) || !enabled ||
            !((JsonValue)parsed["name"]).TryGetValue(out string text) || text != "测试") return 22;
        if (parsed["items"].ToJsonString() != "[{\"time\":9223372036854775807,\"payload\":null}]") return 23;
        try { parsed["cycle"] = parsed; return 24; } catch (InvalidOperationException) { }
        return 0;
    }
    static int CheckFiles()
    {
        string decomposed = "é한a\u0301\u0327\u0345\U0001F3C1".Normalize(NormalizationForm.FormD);
        if (decomposed != "e\u0301\u1112\u1161\u11aba\u0327\u0301\u0345\U0001F3C1") return 37;
        char[] chars = { 'a', 'b', 'c' };
        if (chars.AsSpan(1, 1).ToString() != "b") return 38;
        bool unavailable = false;
        try { new Thread(() => { }).Priority = ThreadPriority.Normal; }
        catch (PlatformNotSupportedException) { unavailable = true; }
        if (unavailable != (Environment.Version.Major == 2)) return 36;
        var bytes = new byte[116];
        if (Convert.ToBase64String(bytes.AsSpan(1, 114), Base64FormattingOptions.InsertLineBreaks) !=
            new string('A',76) + "\r\n" + new string('A',76)) return 30;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("字"));
        using (var reader = new StreamReader(input, Encoding.UTF8, true, 128, true))
            if (reader.ReadToEnd() != "字" || reader.BaseStream != input) return 31;
        if (!input.CanRead) return 32;
        string path = Path.Combine(Path.GetTempPath(), "backport-" + Guid.NewGuid().ToString("N"));
        try
        {
            bytes[100] = 9;
            File.WriteAllBytesAsync(path, bytes).GetAwaiter().GetResult();
            if (File.ReadAllBytes(path)[100] != 9) return 33;
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
            if (f.Length != bytes.Length) return 34;
            f.Position = 7;
            var handle = f.SafeFileHandle;
            var slice = new byte[] { 3, 0, 0, 0, 4 };
            if (RandomAccess.Read(handle, slice.AsSpan(1, 3), 99) != 3 ||
                slice[0] != 3 || slice[2] != 9 || slice[4] != 4 || f.Position != 7) return 41;
            if (RandomAccess.Read(handle, slice.AsSpan(), bytes.Length - 1) != 1 ||
                RandomAccess.Read(handle, slice.AsSpan(), bytes.Length) != 0 || f.Position != 7) return 42;
            try { RandomAccess.Read(handle, slice.AsSpan(), -1); return 43; }
            catch (ArgumentOutOfRangeException) { }
            if (f.Position != 7 || f.ReadByte() != 0) return 44;
        }
        finally { if (File.Exists(path)) File.Delete(path); }
        if (new[] { 1, 2, 3 }.DistinctBy(x => x % 2).Count() != 2) return 35;
        return 0;
    }
    public static int Main()
    {
        int error = CheckNodes();
        if (error != 0) return error;
        error = CheckFiles();
        if (error != 0) return error;
        if (Nested(5) != 6 || Arithmetic(9) != 80) return 1;
        Project(false, out Pair pair);
        if (pair.First[0] != 3 || pair.Second[2] != 7) return 2;
        pair = default;
        try { Project(true, out pair); return 3; } catch (ArgumentException) { }
        if (pair.First[0] != 3 || pair.Second[2] != 7) return 4;
        object[] refs = new string[] { "v" };
        if (!object.Equals(Volatile.Read(ref refs[0]), "v")) return 5;
        var data = new byte[] { 23, 1, 2, 3, 4, 5, 6, 7, 8, 10, 19 };
        Pixels(data.AsSpan(1, 9));
        if (data[0] != 23 || data[5] != 5 || data[6] != 71 || data[8] != 8 || data[9] != 10) return 6;
        Reorder(data.AsSpan(1, 3));
        if (data[1] != 0x67 || data[2] != 0x45 || data[3] != 3) return 7;
        var bytes = Bytes(new[] {new Quad { X=4, W=28 }});
        if (bytes[0] != 4 || bytes[3] != 28 || bytes.Length != 4) return 8;
        return CheckJson();
    }
}
