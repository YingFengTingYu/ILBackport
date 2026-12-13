using System;
using System.IO;
using WindEngine.Assets;
using WindEngine.Assets.Storage;

// Binary level adapter for TrackContent.LoadInstalled. The build extracts loose XML from the source asset tree.
namespace WindEngine.Assets.Storage { public interface IAssetStorage { byte[] Read(string name); } }
namespace WindEngine.Assets
{
    public sealed class AssetPackage : IAssetStorage
    {
        public byte[] Read(string name)
        {
            int track;
            if (!name.StartsWith("Level", StringComparison.Ordinal) || !int.TryParse(name.Substring(5), out track) || track < 0 || track > 15)
                throw new InvalidDataException(name);
#if WP7
            using (var file = Microsoft.Xna.Framework.TitleContainer.OpenStream("levels/" + track.ToString("D2") + ".xml"))
            using (var data = new MemoryStream())
            {
                byte[] block = new byte[4096];
                int n;
                while ((n = file.Read(block, 0, block.Length)) != 0) data.Write(block, 0, n);
                return data.ToArray();
            }
#else
            return File.ReadAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "levels\\" + track.ToString("D2") + ".xml"));
#endif
        }
    }
}
namespace WindEngine.Resources
{
    public struct ResourceId
    {
        public readonly string Package, Name;
        public ResourceId(string package, string name) { Package = package; Name = name; }
    }
    public interface IResourceLoader<T> { T Decode(byte[] bytes); }
    public sealed class BinaryResource
    {
        public ReadOnlyMemory<byte> Bytes { get; }
        public BinaryResource(byte[] bytes) { Bytes = new ReadOnlyMemory<byte>(bytes); }
    }
    namespace Loaders
    {
        public sealed class BinaryResourceLoader : IResourceLoader<BinaryResource>
        {
            public BinaryResource Decode(byte[] bytes) => new BinaryResource(bytes);
        }
    }
    public sealed class ResourceLease<T> : IDisposable
    {
        public T Value { get; private set; }
        public ResourceLease(T value) { Value = value; }
        public void Dispose() { Value = default; }
    }
    public sealed class ResourceRef<T>
    {
        readonly Func<T> load;
        public ResourceRef(Func<T> load) { this.load = load; }
        public ResourceLease<T> Load() => new ResourceLease<T>(load());
    }
    public sealed class ResourceManager : IDisposable
    {
        object loader;
        IAssetStorage store;
        string package;
        public void Register<T>(IResourceLoader<T> value) { loader = value; }
        public AssetPackage MountAssetCatalog(string packageName, string catalog, IAssetStorage source)
        {
            if (catalog != "Flipside.catalog") throw new NotSupportedException(catalog);
            package = packageName;
            var mounted = new AssetPackage();
            store = source ?? mounted;
            return mounted;
        }
        public ResourceRef<T> Get<T>(ResourceId id)
        {
            if (id.Package != package) throw new InvalidDataException(id.Package);
            return new ResourceRef<T>(() => ((IResourceLoader<T>)loader).Decode(store.Read(id.Name)));
        }
        public void Dispose() { store = null; loader = null; }
    }
}
