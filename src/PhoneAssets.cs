using System.Text.Json;
using Mono.Cecil;

// Select only runtime DLLs from the active restore target. A compatibility
// profile may require another TFM from the very same restored package.
sealed class PhoneAssets
{
    sealed record Asset(string Library, string Directory, string Runtime, HashSet<string> Files);
    readonly Dictionary<string, List<Asset>> assets = new(StringComparer.OrdinalIgnoreCase);
    readonly string[] folders;

    public PhoneAssets(string file, string framework)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
        var root = doc.RootElement;
        folders = root.GetProperty("packageFolders").EnumerateObject().Select(p => p.Name).ToArray();
        var libraries = root.GetProperty("libraries");
        if (!root.GetProperty("targets").TryGetProperty(framework, out var target))
            throw new InvalidDataException($"Missing {framework} restore target in {file}");
        foreach (var package in target.EnumerateObject())
        {
            if (package.Value.GetProperty("type").GetString() != "package" ||
                !package.Value.TryGetProperty("runtime", out var runtime)) continue;
            var library = libraries.GetProperty(package.Name);
            var directory = library.GetProperty("path").GetString()!;
            var files = library.GetProperty("files").EnumerateArray().Select(f => f.GetString()!).ToHashSet();
            foreach (var asset in runtime.EnumerateObject())
            {
                if (!asset.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                string name = Path.GetFileNameWithoutExtension(asset.Name);
                if (!assets.TryGetValue(name, out var list)) assets.Add(name, list = []);
                list.Add(new Asset(package.Name, directory, asset.Name, files));
            }
        }
    }

    public bool Contains(string assembly) => assets.ContainsKey(assembly);

    public string Resolve(AssemblyNameReference assembly, PackageAsset? expected, Action<string> track)
    {
        if (!assets.TryGetValue(assembly.Name, out var candidates) || candidates is not [var asset])
            throw new InvalidDataException("Missing or ambiguous WP7 input in restore: " + assembly.FullName);
        if (expected != null && !asset.Library.Equals(expected.Id + "/" + expected.Version, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unsupported {asset.Library}, the phone profile requires {expected.Id}/{expected.Version}");
        string ResolveFile(string relative)
        {
            if (!asset.Files.Contains(relative) || Path.IsPathRooted(relative) ||
                Path.GetFileNameWithoutExtension(relative) != assembly.Name)
                throw new InvalidDataException("Missing package input " + asset.Library + "/" + relative);
            foreach (var folder in folders)
            {
                string file = Path.GetFullPath(Path.Combine(folder, asset.Directory, relative));
                if (Path.GetRelativePath(folder, file).StartsWith("..", StringComparison.Ordinal) || !File.Exists(file)) continue;
                track(file);
                using var input = ModuleDefinition.ReadModule(file);
                if (input.Assembly.Name.FullName != assembly.FullName)
                    throw new InvalidDataException("Wrong dependency identity for " + assembly.FullName + " in " + file);
                return file;
            }
            throw new FileNotFoundException("Missing restored package file " + asset.Library + "/" + relative);
        }
        string current = ResolveFile(asset.Runtime);
        return expected == null || expected.Asset == asset.Runtime ? current : ResolveFile(expected.Asset);
    }
}
