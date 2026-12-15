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
using WindEngine.App.Storage;
using WindEngine.Assets.Storage;
using System.Threading;
using System.Threading.Tasks;
using System.Net.Http;
using WindEngine.Assets.Delivery;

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
    static void CheckStorage(string prefix)
    {
        byte[] data = { 97, 98, 99 };
        string save = prefix + ".save";
        var fixedData = new FixedSizeUserData(save, 4096);
        var directory = new DirectoryUserData(prefix + ".folder");
        foreach (GameUserData storage in new GameUserData[] { fixedData, directory })
        {
            storage.Write("score", new byte[] { 1 });
            storage.Write("score", data);
            if (Convert.ToHexString(storage.Read("score")) != "616263") throw new Exception("save");
        }
        var broken = File.ReadAllBytes(save);
        broken[0] ^= 1;
        File.WriteAllBytes(save + ".bad", broken);
        if (new FixedSizeUserData(save + ".bad", 4096).Read("score")[0] != 1) throw new Exception("save fallback");
        var files = new LooseAssetStorage(directory.DirectoryPath);
        string archive = prefix + ".content";
        var hashes = new Dictionary<string,string>
        {
            { "score", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad" }
        };
        ContentArchive.Publish(archive, hashes, files);
        long length = new FileInfo(archive).Length;
        ContentArchive.Publish(archive, hashes, files);
        if (new FileInfo(archive).Length != length) throw new Exception("unchanged archive");
        hashes["score"] = new string('0', 64);
        try { ContentArchive.Publish(archive, hashes, files); throw new Exception("hash accepted"); }
        catch (InvalidDataException) { }
        using var previous = new ContentArchive(archive);
        using var stream = previous.OpenRead("score");
        if (stream.ReadByte() != 97 || stream.ReadByte() != 98 || stream.ReadByte() != 99 || stream.ReadByte() != -1)
            throw new Exception("archive recovery");
        Console.WriteLine("PASS save overwrite, slot recovery and archive recovery");
    }

    static void CheckTimer()
    {
        using var stopped = new ManualResetEvent(false);
        using var timer = new WindEngine.Input.GamepadVibrationTimer((id, left, right) =>
        {
            if (id == 2 && left == 0 && right == 0) stopped.Set();
            return true;
        });
        timer.SetVibration(2, TimeSpan.FromMilliseconds(20));
        if (!stopped.WaitOne(5000)) throw new Exception("timer");
    }
    static async Task<AssetDelivery> Fetch(string cache, Uri remote)
    {
        using var client = new HttpClient();
        try { await client.GetByteArrayAsync(new Uri(remote, "missing"), default); throw new Exception("404 accepted"); }
        catch (HttpRequestException) { }
        try { await client.GetByteArrayAsync(remote, new CancellationToken(true)); throw new Exception("cancel ignored"); }
        catch (OperationCanceledException) { }
        foreach (string package in new[] { "engine", "flipside" })
        {
            using var online = await AssetDelivery.OpenAsync(package, package == "engine" ? "engine.catalog" : "Flipside.catalog",
                null, cache, AssetNetworkPolicy.CheckForUpdates, client, remote);
            var bundles = new List<string>();
            foreach (var bundle in online.Catalog.Bundles) bundles.Add(bundle.Name);
            await online.PrepareAsync(bundles);
            Console.WriteLine("PASS {0} bundle count {1}", package, bundles.Count);
        }
        return await AssetDelivery.OpenAsync("flipside", "Flipside.catalog", null, cache, AssetNetworkPolicy.Offline);
    }

    public static int Main(string[] args)
    {
        try
        {
            if (Environment.Version.Major != int.Parse(args[1])) return 3;
            CheckBorrowedMemory();
            CheckStorage(args[0]);
            CheckTimer();
            var client = Assembly.Load("Flipside.Client");
            Console.WriteLine("Flipside.Client loaded {0} types", client.GetTypes().Length);
            var app = client.GetType("Flipside.Client.FlipsideApp", true);
            if (app.BaseType.FullName != "WindEngine.App.Application") throw new Exception("expected application");
            if (Environment.Version.Major == 2)
            {
                var network = Assembly.Load("Flipside.Network").GetType("Flipside.Network.LockstepClient", true);
                try
                {
                    network.GetMethod("Connect").Invoke(null, new object[] { null, null, null });
                    throw new Exception("offline connection returned");
                }
                catch (TargetInvocationException e) when (e.InnerException is PlatformNotSupportedException)
                { Console.WriteLine("PASS explicit offline boundary"); }
            }
            var contextType = client.GetType("Flipside.Client.TitleFrameJson", true);
            var context = contextType.GetProperty("Default").GetValue(null, null);
            var info = (JsonTypeInfo<TitleRaceFrame>)contextType.GetProperty("TitleRaceFrame").GetValue(context, null);
            WriteSnapshot(args[0], client, info, null);
            using var delivery = Fetch(args[0] + ".cache", new Uri(args[2])).Result;
            WriteSnapshot(args[0] + ".cached", client, info, delivery);
            return 0;
        }
        catch (Exception e) { Console.WriteLine(e); return 1; }
    }

    static void WriteSnapshot(string path, Assembly client, JsonTypeInfo<TitleRaceFrame> info, AssetDelivery delivery)
    {
        using var resources = new ResourceManager();
        resources.Register(new BinaryResourceLoader());
        resources.MountAssetCatalog("flipside", "Flipside.catalog", delivery);
        using var opening = resources.Get<BinaryResource>(new ResourceId("flipside", "TitleOpening")).Load();
        var frame = JsonSerializer.Deserialize(opening.Value.Bytes.Span, info);
        if (frame.LevelWidth != 1920 || frame.Original.Length == 0 || frame.World.Length == 0) throw new Exception("title");
        using (var output = new BinaryWriter(File.Create(path), Encoding.UTF8))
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
    }
}
