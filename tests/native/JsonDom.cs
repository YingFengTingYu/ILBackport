using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Collections.Generic;
using System.Threading;
using System.IO.Pipelines;

public class JsonDom
{
    public sealed class Player
    {
        public string Name { get; set; }
        public List<int> Times { get; set; }
    }
    static void Reflection()
    {
        var metadata = new System.Text.Json.Serialization.Metadata.JsonObjectInfoValues<Player>
        {
            ObjectCreator = () => new Player()
        };
        if (metadata.ObjectCreator() == null) throw new Exception("init-only metadata");
        var player = new Player { Name = "试跑", Times = new List<int> { 7, 13 } };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(player);
        var copy = JsonSerializer.Deserialize<Player>(bytes);
        if (copy.Name != player.Name || copy.Times[1] != 13) throw new Exception("reflection");
        Console.WriteLine(Encoding.UTF8.GetString(bytes));
        using (var first = new CancellationTokenSource())
        using (var second = new CancellationTokenSource())
        using (var link = CancellationTokenSource.CreateLinkedTokenSource(first.Token, second.Token))
        using (var ms = new MemoryStream())
        {
            if (link.Token.Equals(first.Token) || !first.Token.Equals(first.Token)) throw new Exception("token");
            JsonSerializer.SerializeAsync(ms, player, cancellationToken: link.Token).GetAwaiter().GetResult();
            ms.Position = 0;
            copy = JsonSerializer.DeserializeAsync<Player>(ms, cancellationToken: link.Token).GetAwaiter().GetResult();
            if (copy.Name != player.Name || copy.Times[0] != 7) throw new Exception("async");
            second.Cancel();
            if (!link.IsCancellationRequested || first.IsCancellationRequested) throw new Exception("cancel");
            Console.WriteLine("PASS reflection, async stream, linked cancellation");
            var pipe = new Pipe();
            JsonSerializer.SerializeAsync(pipe.Writer, player).GetAwaiter().GetResult();
            pipe.Writer.Complete();
            copy = JsonSerializer.DeserializeAsync<Player>(pipe.Reader).GetAwaiter().GetResult();
            pipe.Reader.Complete();
            if (copy.Name != player.Name || copy.Times[1] != 13) throw new Exception("pipe");
            Console.WriteLine("PASS pipe");
        }
    }
    static int count;
    static ulong hash;
    static void Add(string text)
    {
        foreach (var c in text) hash = unchecked((hash ^ c) * 1099511628211UL);
    }
    static void Visit(JsonElement value)
    {
        ++count;
        Add(value.ValueKind.ToString());
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var pair in value.EnumerateObject())
                {
                    Add(pair.Name);
                    if (!value.TryGetProperty(pair.Name, out var found) || found.ValueKind != pair.Value.ValueKind)
                        throw new Exception("property");
                    Visit(pair.Value);
                }
                break;
            case JsonValueKind.Array:
                int i = 0;
                foreach (var item in value.EnumerateArray())
                {
                    if (value[i++].ValueKind != item.ValueKind) throw new Exception("index");
                    Visit(item);
                }
                if (i != value.GetArrayLength()) throw new Exception("length");
                break;
            case JsonValueKind.String: Add(value.GetString()); break;
            case JsonValueKind.Number:
                Add(value.GetRawText());
                if (value.TryGetInt32(out int n)) hash ^= unchecked((ulong)n);
                if (!value.TryGetSingle(out float f)) throw new Exception("float");
                hash ^= BitConverter.ToUInt32(BitConverter.GetBytes(f), 0);
                hash ^= unchecked((ulong)BitConverter.DoubleToInt64Bits(value.GetDouble()));
                break;
            case JsonValueKind.True:
            case JsonValueKind.False: Add(value.GetBoolean().ToString()); break;
        }
    }
    static void Run(string folder, string name)
    {
        string path = Path.Combine(folder, name + ".json");
        count = 0; hash = 14695981039346656037UL;
        using (Stream input = File.OpenRead(path))
        using (var doc = name == "menu" ? JsonDocument.Parse(input) :
            JsonDocument.Parse(new ReadOnlyMemory<byte>(File.ReadAllBytes(path))))
        {
            var root = doc.RootElement;
            if (name == "menu" && root.GetProperty("title")[0].GetProperty("action").GetString() != "play")
                throw new Exception("menu");
            if (name == "title-opening" && root.GetProperty("LevelWidth").GetInt32() != 1920)
                throw new Exception("opening");
            Visit(root);
        }
        Console.WriteLine("{0} {1} {2:X16}", name, count, hash);
    }
    public static int Main(string[] args)
    {
        try
        {
            if (Environment.Version.Major != int.Parse(args[1])) return 3;
            MemoryApi.Run();
            Console.WriteLine(JavaScriptEncoder.Default.Encode("a中文<>&+😀"));
            Console.WriteLine(UrlEncoder.Default.Encode("hello #+你好!"));
            Run(args[0], "menu");
            Run(args[0], "asset-index");
            Run(args[0], "title-opening");
            JsonElement clone;
            using (var document = JsonDocument.Parse("{\"\\u0061\":\"\\u4e2d\\ud83d\\ude00\", \"b\":-123.5e-2}"))
                clone = document.RootElement.Clone();
            GC.Collect();
            if (clone.GetProperty("a").GetString() != "中😀" || clone.GetProperty("b").GetDouble() != -1.235)
                throw new Exception("clone");
            try { using (var invalid = JsonDocument.Parse("[1,]")) return 2; }
            catch (JsonException) { }
            Console.WriteLine("PASS clone, escapes, exponent, invalid JSON");
            Reflection();
            return 0;
        }
        catch (Exception e) { Console.WriteLine(e); return 1; }
    }
}
