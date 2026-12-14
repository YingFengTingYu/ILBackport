extern alias desktop;
using System;
using System.Collections.Generic;
using Stopwatch = desktop::System.Diagnostics.Stopwatch;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using WindEngine;
using WindEngine.Assets;
using WindEngine.Fonts;
using WindEngine.Graphics.Rendering;
using WindEngine.Resources;
using WindEngine.Resources.Loaders;
using WindEditor;

// Separate CLR 2 test process only. Do not include these collections,
// reflection walks or forced collections in timing runs or the application.
static class MemoryProbe
{
    static void Snapshot(string stage)
    {
        long before = GC.GetTotalMemory(false);
        long live = GC.GetTotalMemory(true);
        Console.WriteLine("heap {0} before={1} retained={2}", stage, before, live);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void FontBytes(ResourceManager manager, string package, string name)
    {
        using (var lease = manager.Load<FontAsset>(package, name))
        {
            Console.WriteLine("decoded {0} bytes={1}", name, lease.Value.Bytes.Length);
            Snapshot(name);
            GC.KeepAlive(lease);
        }
    }

    // Isolate transient input and the uncompressed payload before constructing
    // any font faces. Use the installed pack, never a fixture or unpacked file.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Stages()
    {
#if CONTENT
        using (var resources = Assets.OpenResources())
#else
        using (var resources = new ResourceManager(name => File.OpenRead(name)))
#endif
        {
#if !CONTENT
            resources.Register(new BinaryResourceLoader());
            resources.Register(new FontAssetLoader());
#endif
            resources.MountAssetCatalog("engine", "engine.catalog");
            resources.MountAssetCatalog("editor", "editor.catalog");
            Snapshot("catalogs");
            using (var driver = new ArrayGraphicsDriver(800,480))
            {
                Snapshot("backbuffer");
                using (var fonts = new FontCatalog(driver.Context, resources))
                {
                    Snapshot("unicode-languages");
                    FontBytes(resources, "editor", "Latin");
                    FontBytes(resources, "editor", "Arabic");
                    FontBytes(resources, "engine", "NotoSansCjk");
                    FontBytes(resources, "engine", "NotoColorEmoji");
                    Snapshot("released-fonts");
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference Session(int pass, bool inspect)
    {
        using (var editor = Assets.Create())
        {
            Snapshot("open-" + pass);
            editor.Update(TimeSpan.FromMilliseconds(16));
            editor.Draw();
            Console.WriteLine("atlas bytes={0}", editor.AtlasBytes);
            Snapshot("draw-" + pass);
            editor.Type('文');
            editor.Draw();
            Snapshot("edit-" + pass);
            if (editor.Text.IndexOf('文') < 0) throw new Exception("Edit failed");
            Console.WriteLine("glyphs " + editor.CheckFallbacks());
            if (inspect) new ArrayInventory().Inspect(editor);
            return new WeakReference(editor);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Timed(int pass)
    {
        var watch = Stopwatch.StartNew();
        using (var editor = Assets.Create())
        {
            long open = watch.ElapsedMilliseconds;
            editor.Update(TimeSpan.FromMilliseconds(16));
            editor.Draw();
            long draw = watch.ElapsedMilliseconds;
            Console.WriteLine("time pass={0} open_ms={1} draw_ms={2} total_ms={3}", pass, open, draw-open, draw);
            if (pass == 1)
            {
                long managed = GC.GetTotalMemory(false);
                using (var process = desktop::System.Diagnostics.Process.GetCurrentProcess())
                    Console.WriteLine("sample managed={0} private={1} peak_working_set={2}", managed,
                        process.PrivateMemorySize64, process.PeakWorkingSet64);
            }
        }
    }

    static int Main(string[] args)
    {
        try
        {
            if (Environment.Version.Major != 2) throw new Exception("Expected CLR 2");
            if (args[0] == "time") { Timed(1); Timed(2); return 0; }
            Snapshot("start");
            if (args[0] == "assets")
            {
                Stages();
                Snapshot("closed");
                return 0;
            }
            bool inspect = args[0] == "inventory";
            for (int i = 1; i <= (inspect ? 1 : 3); i++)
            {
                WeakReference reference = Session(i, inspect);
                Snapshot("closed-" + i);
                if (reference.IsAlive) throw new Exception("Disposed editor remains reachable");
            }
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}

// A lower bound, not a heap dump. Count distinct large primitive arrays
// under the live editor and the package pools. Match byte[] to catalog
// hashes, including allocations that are separate but contain equal data.
sealed class ArrayInventory : IEqualityComparer<object>
{
    public new bool Equals(object x, object y) => ReferenceEquals(x,y);
    public int GetHashCode(object value) => RuntimeHelpers.GetHashCode(value);
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    readonly Dictionary<string,string> assets = new Dictionary<string,string>();
    readonly Dictionary<Type,bool> references = new Dictionary<Type,bool>();
    readonly Queue<KeyValuePair<object,string>> work = new Queue<KeyValuePair<object,string>>();
    readonly Dictionary<object,byte> seen;
    long sum, surfaces;
    int count;
    public ArrayInventory() { seen = new Dictionary<object,byte>(this); }

    bool ContainsReferences(Type type)
    {
        if (type.IsPrimitive || type.IsEnum || type.IsPointer || type == typeof(string)) return false;
        if (!type.IsValueType) return true;
        bool result;
        if (references.TryGetValue(type, out result)) return result;
        foreach (FieldInfo f in type.GetFields(Instance))
            if (ContainsReferences(f.FieldType)) { result = true; break; }
        references[type] = result;
        return result;
    }

    void Add(object obj, string path)
    {
        if (obj == null || obj is string || obj is Type || obj is MemberInfo || obj is Assembly || obj is Stream ||
            obj is WeakReference || seen.ContainsKey(obj)) return;
        seen.Add(obj, 0);
        if (obj is Delegate callback) { Add(callback.Target, path + ".target"); return; }
        work.Enqueue(new KeyValuePair<object,string>(obj, path));
    }

    void ArrayData(Array data, string path)
    {
        Type item = data.GetType().GetElementType();
        if (item.IsPrimitive)
        {
            int length = Buffer.ByteLength(data);
            if (length < 65536) return;
            string name = "-";
            if (data is byte[] bytes)
            {
                using (var sha = SHA256.Create())
                {
                    string hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
                    if (assets.ContainsKey(hash)) name = assets[hash];
                }
            }
            if (path.Contains("Surface.Pixels")) surfaces += length;
            Console.WriteLine("array {0} {1} bytes={2} asset={3} via={4}", ++count, item.Name, length, name, path);
            sum += length;
        }
        else if (ContainsReferences(item))
        {
            int index = 0;
            foreach (object value in data) Add(value, path + "[" + (index++) + "]");
        }
    }

    public void Inspect(Editor editor)
    {
        foreach (var package in new[] { editor.EnginePackage, editor.EditorPackage })
            foreach (var row in package.Catalog.Resources)
                assets[row.Location.Hash] = row.Id;
        Add(editor, "editor");
        Type buffers = typeof(AssetPackage).Assembly.GetType("WindEngine.Assets.Storage.AssetDecodeBuffers",true);
        foreach (var field in buffers.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
            Add(field.GetValue(null), "AssetDecodeBuffers." + field.Name);
        while (work.Count > 0)
        {
            var pair = work.Dequeue();
            var current = pair.Key;
            if (current is Array data) { ArrayData(data, pair.Value); continue; }
            for (var type = current.GetType(); type != typeof(object) && type != null; type = type.BaseType)
            {
                foreach (var f in type.GetFields(Instance))
                {
                    if (!ContainsReferences(f.FieldType)) continue;
                    string name = f.Name.Replace("k__BackingField", "").Trim('<','>');
                    string prefix = type.Name == "Surface" || type.Name == "NativeResidentBuffer" || type.Name == "FontAsset"
                        ? type.Name + "." : "";
                    Add(f.GetValue(current), pair.Value + "." + prefix + name);
                }
            }
        }
        if (surfaces != editor.AtlasBytes) throw new Exception("Atlas bytes do not match the array inventory");
        Console.WriteLine("unique large arrays={0} bytes={1} surfaces={2} atlas={3}", count, sum, surfaces, editor.AtlasBytes);
    }
}
