using System;
using System.Security.Cryptography;
using System.IO;
using WindEngine.Assets.Storage;
using WindEngine.Assets;
using WindEditor;

static class ResourceAudit
{
    static void RequireLoad(Editor editor, string package, string name, bool leased)
    {
        foreach (var row in editor.Resources.CaptureResidency(package))
            if (row.Id.Name == name && row.LastLoadOrder > 0 &&
                (leased ? row.IsLoaded && row.LeaseCount > 0 : row.LeaseCount == 0))
                return;
        throw new InvalidOperationException("Missing load or unexpected lease for " + package + "/" + name);
    }

    static void Inspect(Editor editor, AssetPackage package, ref int count, ref int compressed, ref int fonts)
    {
        foreach (var row in editor.Resources.CaptureResidency(package.Name))
            if (row.LastLoadOrder != 0)
                Console.WriteLine("{0}/{1} loaded={2} leases={3}", package.Name, row.Id.Name, row.IsLoaded, row.LeaseCount);

        using (var sha = SHA256.Create())
        {
            foreach (var item in package.Descriptors)
            {
                var record = package.Catalog.Resources[count++];
                var location = record.Location;
                using (var payload = package.Acquire(item))
                {
                    byte[] bytes = payload.Bytes.ToArray();
                    var hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
                    if (item.Id.Name != record.Id || location.Hash != hash || bytes.Length != location.Length)
                        throw new InvalidOperationException("Payload mismatch " + item.Id);
                    if (location.Zstd) compressed++;
                    if (item.Type == "wind.font" && location.Zstd) fonts++;
                }
            }
        }
    }

    static void VerifyArchive(ContentArchive archive)
    {
        using (var sha = SHA256.Create())
        {
            foreach (var name in archive.Names)
            using (var file = archive.OpenRead(name))
                Console.WriteLine("archive {0} {1}", name, BitConverter.ToString(sha.ComputeHash(file)).Replace("-", ""));
        }
        // Simulate a second, interrupted publish beyond the first search
        // window. Use a private in-memory copy, never alter the deployed file.
        byte[] data = File.ReadAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Game.content"));
        var copy = new MemoryStream();
        copy.Write(data, 0, data.Length);
        copy.Write(new byte[70000], 0, 70000);
        data[data.Length - 40] ^= 1; // directory SHA-256 in the commit footer
        copy.Write(data, data.Length - 56, 56);
        using (var recovered = new ContentArchive(copy))
        using (var a = recovered.OpenRead("editor.catalog"))
        using (var b = recovered.OpenRead("editor.catalog"))
        {
            recovered.Dispose();
            if (a.ReadByte() != 'W' || a.ReadByte() != 'i' || b.ReadByte() != 'W' || !copy.CanRead)
                throw new Exception("Archive cursor isolation failed");
        }
        if (copy.CanRead) throw new Exception("Archive source retained after closing the last view");
        try
        {
            using (var bad = new ContentArchive(new MemoryStream(data))) throw new Exception("Broken index accepted");
        }
        catch (Exception failure)
        {
            if (failure.GetType().Name != "InvalidDataException") throw;
        }
        Console.WriteLine("PASS portable archive recovery, invalid digest and cursor ownership");
    }

    public static void Check(Editor editor)
    {
        // Observe the UI's loads before opening any payloads for comparison.
        foreach (var id in new[] { "Latin", "Arabic", "Body" }) RequireLoad(editor, "editor", id, true);
        foreach (var id in new[] { "NotoSansCjk", "NotoColorEmoji" }) RequireLoad(editor, "engine", id, true);
        RequireLoad(editor, "editor", "Sample", false);
        RequireLoad(editor, "engine", "Unicode18", false);
        RequireLoad(editor, "engine", "OpenTypeLanguages", false);
        if (editor.Resources.InstalledAssets is ContentArchive archive) VerifyArchive(archive);
        int engine = 0, demo = 0, compressed = 0, fonts = 0;
        Inspect(editor, editor.EnginePackage, ref engine, ref compressed, ref fonts);
        Inspect(editor, editor.EditorPackage, ref demo, ref compressed, ref fonts);
        if (compressed < 20 || fonts < 6 || engine < 65 || demo < 4) throw new InvalidOperationException("Missing compressed font assets");
        Console.WriteLine("Catalog SHA256 OK engine={0} editor={1} zstd={2} fonts={3}", engine, demo, compressed, fonts);
    }
}
