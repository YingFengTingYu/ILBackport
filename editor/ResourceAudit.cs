using System;
using System.Security.Cryptography;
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

    public static void Check(Editor editor)
    {
        // Observe the UI's loads before opening any payloads for comparison.
        foreach (var id in new[] { "Latin", "Arabic", "Body" }) RequireLoad(editor, "editor", id, true);
        foreach (var id in new[] { "NotoSansCjk", "NotoColorEmoji" }) RequireLoad(editor, "engine", id, true);
        RequireLoad(editor, "editor", "Sample", false);
        RequireLoad(editor, "engine", "Unicode18", false);
        RequireLoad(editor, "engine", "OpenTypeLanguages", false);
        int engine = 0, demo = 0, compressed = 0, fonts = 0;
        Inspect(editor, editor.EnginePackage, ref engine, ref compressed, ref fonts);
        Inspect(editor, editor.EditorPackage, ref demo, ref compressed, ref fonts);
        if (compressed < 20 || fonts < 6 || engine < 65 || demo < 4) throw new InvalidOperationException("Missing compressed font assets");
        Console.WriteLine("Catalog SHA256 OK engine={0} editor={1} zstd={2} fonts={3}", engine, demo, compressed, fonts);
    }
}
