using System;
using System.IO;
using System.Text;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Flipside.Game;
using System.Collections;
using System.Collections.Generic;
using WindEngine;
using WindEngine.IO;
using WindEngine.Resources;
using WindEngine.Resources.Loaders;

public class JsonTitle
{
    static void Snapshot(BinaryWriter output, object value)
    {
        output.Write(value != null);
        if (value == null) return;
        if (value is string text) { output.Write(text); return; }
        if (value is int n) { output.Write(n); return; }
        if (value is bool flag) { output.Write(flag); return; }
        if (value is float f) { output.Write(f); return; }
        if (value is byte b) { output.Write(b); return; }
        if (value is uint id) { output.Write(id); return; }
        if (value is double d) { output.Write(d); return; }
        if (value is Array array)
        {
            output.Write(array.Length);
            foreach (var item in array) Snapshot(output, item);
            return;
        }
        if (value is IDictionary entries)
        {
            var keys = new List<string>();
            foreach (string key in entries.Keys) keys.Add(key);
            keys.Sort(StringComparer.Ordinal);
            output.Write(keys.Count);
            foreach (string key in keys) { output.Write(key); Snapshot(output, entries[key]); }
            return;
        }
        var type = value.GetType();
        if (type.IsPrimitive) throw new Exception(type.FullName);
        var fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (fields.Length == 0) throw new Exception("Nothing to compare in " + type.FullName);
        output.Write(type.FullName);
        output.Write(fields.Length);
        foreach (var field in fields) { output.Write(field.Name); Snapshot(output, field.GetValue(value)); }
    }
    static IDictionary Invoke(Assembly client, string type, string method, object input)
    {
        var parser = client.GetType("Flipside.Client.Presentation." + type, true)
            .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static);
        return (IDictionary)parser.Invoke(null, new[] { input });
    }
    static void ParseAssets(ResourceManager resources, Assembly client, BinaryWriter output)
    {
        using (var layout = resources.Get<BinaryResource>(new ResourceId("flipside", "Layout")).Load())
        using (var stream = new ReadOnlyMemoryStream(layout.Value.Bytes))
        {
            var menus = Invoke(client, "ScreenLayer", "ReadLayouts", stream);
            if (!menus.Contains("title")) throw new Exception("title screen");
            Console.WriteLine("Menus {0}", menus.Count);
            Snapshot(output, menus);
        }
        using (var index = resources.Get<BinaryResource>(new ResourceId("flipside", "AssetIndex")).Load())
        using (var json = JsonDocument.Parse(index.Value.Bytes))
        {
            foreach (var key in new[] { "sprites", "sounds", "music" })
            {
                var entries = Invoke(client, "AssetBank", key == "sprites" ? "ReadSprites" : "ReadCues",
                    json.RootElement.GetProperty(key));
                Console.WriteLine("{0} {1}", key, entries.Count);
                Snapshot(output, entries);
            }
        }
    }
    static void WriteDraws(BinaryWriter output, RaceDraw[] draws)
    {
        output.Write(draws.Length);
        foreach (RaceDraw d in draws)
        {
            output.Write(d.Sprite); output.Write(d.X); output.Write(d.Y); output.Write(d.Rotation);
            output.Write(d.Opacity); output.Write(d.Additive); output.Write(d.ScaleX); output.Write(d.ScaleY);
            output.Write(d.IsLine); output.Write(d.EndX); output.Write(d.EndY); output.Write(d.Rgb);
            output.Write(d.LineWidth); output.Write(d.Text != null); if (d.Text != null) output.Write(d.Text);
            output.Write(d.White); output.Write(d.LightRadius); output.Write(d.TextLeft);
            output.Write(d.Screen); output.Write(d.Lighten);
        }
    }
    static void CheckBorrowedMemory()
    {
        var buffer = new WindEngine.Buffer();
        var data = new byte[] { 0, 10, 20, 30, 0 };
        buffer.WriteBytes(in data[1], 3);
        buffer.InnerStream.Position = 0;
        var copy = new byte[5];
        buffer.ReadBytes(ref copy[1], 3);
        if (Convert.ToHexString(copy) != "000A141E00") throw new Exception("stream offset");
        var cache = new WindEngine.Graphics.Rendering.RenderConstantCache();
        var values = new float[3];
        if (!cache.Update(in values[1]) || cache.Update(in values[1])) throw new Exception("unchanged");
        values[1] = -0.0f;
        if (!cache.Update(in values[1])) throw new Exception("negative zero");
        var finite = typeof(WindEngine.Graphics.Geometry.PerspectiveCamera3D).GetMethod("IsFinite",
            BindingFlags.Static | BindingFlags.NonPublic, null,
            new[] { typeof(System.Numerics.Matrix4x4).MakeByRefType() }, null);
        var matrix = System.Numerics.Matrix4x4.Identity;
        if (!(bool)finite.Invoke(null, new object[] { matrix })) throw new Exception("finite");
        matrix.M44 = float.NaN;
        if ((bool)finite.Invoke(null, new object[] { matrix })) throw new Exception("NaN");
        Console.WriteLine("PASS borrowed byte ranges, render constants and matrix scan");
    }
    public static int Main(string[] args)
    {
        try
        {
            if (Environment.Version.Major != int.Parse(args[1])) return 3;
            CheckBorrowedMemory();
            var client = Assembly.Load("Flipside.Client");
            var contextType = client.GetType("Flipside.Client.TitleFrameJson", true);
            var context = contextType.GetProperty("Default").GetValue(null, null);
            var info = (JsonTypeInfo<TitleRaceFrame>)contextType.GetProperty("TitleRaceFrame").GetValue(context, null);
            using var resources = new ResourceManager();
            resources.Register(new BinaryResourceLoader());
            resources.MountAssetCatalog("flipside", "Flipside.catalog");
            using var opening = resources.Get<BinaryResource>(new ResourceId("flipside", "TitleOpening")).Load();
            var frame = JsonSerializer.Deserialize(opening.Value.Bytes.Span, info);
            if (frame.LevelWidth != 1920 || frame.Original.Length == 0 || frame.World.Length == 0) return 2;
            using (var output = new BinaryWriter(File.Create(args[0]), Encoding.UTF8))
            {
                ParseAssets(resources, client, output);
                output.Write(frame.LevelWidth); output.Write(frame.TargetX); output.Write(frame.SkylineY);
                output.Write(frame.OriginalX); output.Write(frame.ForegroundStart); output.Write(frame.TrailsStart);
                output.Write(frame.TrailsCount); output.Write(frame.LevelHeight); output.Write(frame.TargetY);
                output.Write(frame.OriginalY);
                WriteDraws(output, frame.Original);
                WriteDraws(output, frame.World);
            }
            Console.WriteLine("CLR {0}, {1} bit, TitleRaceFrame {2} original + {3} world",
                new object[] { Environment.Version, IntPtr.Size * 8, frame.Original.Length, frame.World.Length });
            return 0;
        }
        catch (Exception e) { Console.WriteLine(e); return 1; }
    }
}
