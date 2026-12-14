using System.Text.Json;

Assets.Bake(args[0], args[1], args.Length == 3 ? args[2] : null);
static class Assets
{
    // Bake the two authored JSON tables at build time. The player has no JSON or NuGet dependencies.
    public static void Bake(string root, string output, string? icons)
    {
        using var sprites = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "sprites.json")));
        using var menus = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "menu.json")));
        using var writer = new BinaryWriter(File.Create(output));
        string dir = Path.GetDirectoryName(Path.GetFullPath(output))!;
        if (icons != null) PhoneAssets.Icons(icons, dir);
        writer.Write(icons == null ? "FLIP35/1" : "FLIP71/2");
        var images = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var sprite in sprites.RootElement.EnumerateObject())
            foreach (var frame in sprite.Value.EnumerateArray())
                images.TryAdd(frame[0].GetString()!, images.Count);
        writer.Write(images.Count);
        foreach (var path in images.Keys)
        {
            if (!path.StartsWith("images/", StringComparison.Ordinal) || path.Contains("..") || path.Contains('\\'))
                throw new InvalidDataException(path);
            if (icons != null)
            {
                PhoneAssets.Write(writer, dir, Path.Combine(root, path), images[path]);
                continue;
            }
            var bytes = File.ReadAllBytes(Path.Combine(root, path));
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
        writer.Write(sprites.RootElement.EnumerateObject().Count());
        foreach (var sprite in sprites.RootElement.EnumerateObject())
        {
            writer.Write(sprite.Name);
            writer.Write(sprite.Value.GetArrayLength());
            foreach (var frame in sprite.Value.EnumerateArray())
            {
                writer.Write(images[frame[0].GetString()!]);
                writer.Write(frame[1].GetSingle());
                writer.Write(frame[2].GetSingle());
            }
        }
        writer.Write(menus.RootElement.EnumerateObject().Count());
        foreach (var menu in menus.RootElement.EnumerateObject())
        {
            writer.Write(menu.Name);
            writer.Write(menu.Value.GetArrayLength());
            foreach (var item in menu.Value.EnumerateArray())
            {
                foreach (var key in new[] { "art", "action", "label", "key" })
                    writer.Write(item.TryGetProperty(key, out var v) ? v.GetString() ?? "" : "");
                foreach (var key in new[] { "x", "y", "labelX", "labelY", "over", "frame", "scale", "labelScale" })
                    writer.Write(item.TryGetProperty(key, out var n) ? n.GetSingle() : key is "scale" or "labelScale" ? 1f : 0f);
                bool matrix = item.TryGetProperty("matrix", out var m);
                writer.Write(matrix ? m[0].GetSingle() : 1f);
                writer.Write(matrix ? m[3].GetSingle() : 1f);
            }
        }
    }
}
