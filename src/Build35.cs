using System.Security.Cryptography;
using System.Text.Json;
using Mono.Cecil;
using static BuildCache;

static class BuildCache
{
    internal sealed record Stamp(string Source, string Tool, Dictionary<string, string> Inputs, Dictionary<string, string> Outputs);

    internal static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    internal static string Output(string source, string target = "net35")
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(source)!);
        return Path.Combine(directory.Parent!.FullName, "ilbackport", directory.Name, target, Path.GetFileNameWithoutExtension(source));
    }

    internal static Stamp? Read(string directory)
    {
        var path = Path.Combine(directory, "build.json");
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<Stamp>(File.ReadAllBytes(path)); }
        catch (JsonException) { return null; }
    }

    internal static bool Matches(Dictionary<string, string> hashes, string? directory = null) =>
        hashes.Count > 0 && hashes.All(pair =>
        {
            if (directory != null && Path.GetFileName(pair.Key) != pair.Key) return false;
            string path = directory == null ? pair.Key : Path.Combine(directory, pair.Key);
            return File.Exists(path) && Hash(path) == pair.Value;
        });

}

// Each project publishes its own closed set. A modern project reference is
// accepted only with a successful conversion of the same bytes and toolchain.
static class Build35
{
    public static int Run(string[] args, Func<string[], int> convert)
    {
        if (args.Length < 4) return 2;
        string source = Path.GetFullPath(args[0]), name = Path.GetFileName(source);
        string profileFile = Path.GetFullPath(args[1]);
        string clr = args[2], refs = args[3];
        string output = Output(source), dll = Path.Combine(output, name), stampFile = Path.Combine(output, "build.json");
        string tools = AppContext.BaseDirectory;
        const string unsafeOption = "--allow-unsafe=";
        string? policy = args.Skip(4).FirstOrDefault(a => a.StartsWith(unsafeOption, StringComparison.Ordinal))?[unsafeOption.Length..];
        if (!name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Expected a managed DLL.");
        Directory.CreateDirectory(output);
        using var guard = File.Open(Path.Combine(output, "build.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        try
        {
            var inputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var dependencies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string Track(string path) => inputs[Path.GetFullPath(path)] = Hash(path);
            void Add(string path)
            {
                var file = Path.GetFileName(path);
                if (file.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                    (dependencies.TryGetValue(file, out var prior) && Hash(prior) != Hash(path)))
                    throw new InvalidDataException("Conflicting net35 dependency " + file);
                dependencies[file] = path;
                Track(path);
            }

            string modern = Track(source);
            Track(profileFile);
            string tool = Track(typeof(Build35).Assembly.Location);
            Track(typeof(ModuleDefinition).Assembly.Location);
            foreach (string file in new[] { "ILBackport.runtimeconfig.json", "ILBackport.deps.json" })
                Track(Path.Combine(tools, file));
            Track(Path.Combine(tools, "..", "..", "build", "ILBackport.Build.targets"));
            var profile = Profile.Load(profileFile).WithPolicy(policy);
            string support = Path.GetFullPath(Path.Combine(tools, "..", profile.UnsafeEnabled ? "net35" : "net35-safe"));
            if (profile.Target != "net35" || profile.CompatibleOnly)
                throw new InvalidDataException("MSBuild requires a strict net35 profile. Select the supported roots explicitly.");
            foreach (var file in new[] { "mscorlib", "System", "System.Xml" }) Track(Path.Combine(clr, file + ".dll"));
            foreach (var file in profile.FrameworkReferences.Prepend("System.Core").Prepend("System.Xml.Linq"))
                Track(Path.Combine(profile.FrameworkDirectory(file, clr, refs), file + ".dll"));
            Add(Path.Combine(support, "Legacy.dll"));
            foreach (string reference in args.Skip(4))
            {
                if (reference.StartsWith(unsafeOption, StringComparison.Ordinal)) continue;
                const string supportPrefix = "--support=";
                if (reference.StartsWith(supportPrefix, StringComparison.Ordinal))
                {
                    string path = Path.GetFullPath(reference[supportPrefix.Length..]);
                    string id = Path.GetFileNameWithoutExtension(path);
                    if (!path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || !profile.References.Contains(id))
                        throw new InvalidDataException("Unlisted support assembly " + path);
                    using var module = ModuleDefinition.ReadModule(path);
                    if (module.Assembly?.Name.Name != id || module.Runtime != TargetRuntime.Net_2_0 ||
                        !module.AssemblyReferences.Any(a => a.Name == "mscorlib" && a.Version == new Version(2, 0, 0, 0)))
                        throw new InvalidDataException("Expected a matching CLR 2 support assembly " + path);
                    Add(path);
                    continue;
                }
                string original = Path.GetFullPath(reference), dir = Output(original);
                string file = Path.GetFileName(original);
                if (!profile.References.Contains(Path.GetFileNameWithoutExtension(file)))
                    throw new InvalidDataException("Unlisted project dependency " + original);
                var stamp = Read(dir);
                if (stamp == null || stamp.Tool != tool || stamp.Source != Track(original) ||
                    stamp.Source != Track(Path.Combine(Path.GetDirectoryName(source)!, file)) ||
                    !stamp.Outputs.ContainsKey(file) || !Matches(stamp.Inputs) || !Matches(stamp.Outputs, dir))
                    throw new InvalidDataException("Missing or stale net35 dependency. Build the project reference first: " + original);
                Track(Path.Combine(dir, "build.json"));
                foreach (string entry in stamp.Outputs.Keys.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
                    Add(Path.Combine(dir, entry));
            }
            foreach (string file in profile.References.Select(n => n + ".dll"))
            {
                if (file != Path.GetFileName(file)) throw new InvalidDataException(file);
                if (!dependencies.ContainsKey(file))
                    throw new InvalidDataException("Missing net35 dependency " + file +
                        ". Use a converted ProjectReference or an explicit ILBackportSupport item.");
            }

            var previous = Read(output);
            if (previous != null && previous.Source == modern && previous.Tool == tool &&
                previous.Inputs.Count == inputs.Count &&
                inputs.All(kv => previous.Inputs.GetValueOrDefault(kv.Key) == kv.Value) &&
                previous.Outputs.ContainsKey(name) && previous.Outputs.ContainsKey(name + ".report.json") &&
                dependencies.Keys.All(previous.Outputs.ContainsKey) && Matches(previous.Outputs, output))
            {
                Console.WriteLine("ILBackport cached " + dll);
                return 0;
            }

            // No output from a previous run participates in target resolution.
            File.Delete(stampFile);
            File.Delete(dll);
            foreach (var pair in dependencies)
                File.Copy(pair.Value, Path.Combine(output, pair.Key), true);
            Console.WriteLine("ILBackport converting " + source + " -> " + dll);
            if (convert([source, output, clr, refs, profileFile, unsafeOption + profile.UnsafeEnabled]) != 0 || !File.Exists(dll))
                throw new InvalidDataException("Conversion failed for " + source);
            if (!Matches(inputs)) throw new IOException("Inputs changed during conversion.");
            var outputs = dependencies.Keys.Append(name).Append(name + ".report.json")
                .ToDictionary(f => f, f => Hash(Path.Combine(output, f)));
            File.WriteAllBytes(stampFile, JsonSerializer.SerializeToUtf8Bytes(new Stamp(modern, tool, inputs, outputs),
                new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception error)
        {
            File.Delete(stampFile);
            File.Delete(dll);
            Console.Error.WriteLine("ILBackport error: " + error.Message);
            return 1;
        }
    }
}
