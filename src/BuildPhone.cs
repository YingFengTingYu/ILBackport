using Mono.Cecil;
using System.Text.Json;
using static BuildCache;

// One closed output per modern input. Resolve and hash the graph on every
// invocation. Convert in a fresh directory and publish the stamp last.
sealed class BuildPhone
{
    readonly string tools = AppContext.BaseDirectory;
    readonly Dictionary<string, string> inputs = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> runtime = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> projects = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> selected = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, HashSet<string>> providedTypes = new();
    readonly Dictionary<string, HashSet<(string Assembly, string Type)>> bindings = new();
    readonly HashSet<string> extra = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(string File, Profile Plan, bool Infer)> order = [];
    readonly HashSet<string> visiting = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> seen = new(StringComparer.OrdinalIgnoreCase);
    PhoneAssets assets = null!;
    string sdk = "";
    string Support => Path.GetFullPath(Path.Combine(tools, "..", "wp7"));

    void Track(string file) => inputs.TryAdd(Path.GetFullPath(file), Hash(file));

    static void CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("Invalid dependency name: " + name);
    }

    void Register(string file, bool external = false)
    {
        Track(file);
        using var module = ModuleDefinition.ReadModule(file);
        var name = module.Assembly.Name.Name;
        CheckName(name);
        if (Path.GetFileNameWithoutExtension(file) != name || !runtime.TryAdd(name, file))
            throw new InvalidDataException("Conflicting or misnamed phone dependency " + file);
        if (external) extra.Add(name);
        var types = module.Types.Where(t => t.IsPublic).ToArray();
        providedTypes[name] = types.Select(t => t.FullName).ToHashSet();
        bindings[name] = types.SelectMany(t => t.CustomAttributes)
            .Where(a => a.AttributeType.FullName is "ILBackport.PhoneTypeAttribute" or "ILBackport.PhoneOperationsAttribute")
            .Select(a => ((string)a.ConstructorArguments[0].Value, (string)a.ConstructorArguments[1].Value)).ToHashSet();
    }

    void SelectRuntime(string name)
    {
        if (!runtime.TryGetValue(name, out var file)) throw new InvalidDataException("Missing phone dependency: " + name);
        if (!selected.TryAdd(name, file)) return;
        using var module = ModuleDefinition.ReadModule(file);
        foreach (var reference in module.AssemblyReferences)
            if (runtime.ContainsKey(reference.Name)) SelectRuntime(reference.Name);
    }

    void Visit(string file, Profile plan, bool infer)
    {
        Track(file);
        using var module = ModuleDefinition.ReadModule(file);
        string name = module.Assembly.Name.Name;
        CheckName(name);
        if (name != Path.GetFileNameWithoutExtension(file) || runtime.ContainsKey(name))
            throw new InvalidDataException("Conflicting phone input " + file);
        if (plan.Target != "wp7" || plan.CompatibleOnly || plan.Include.Length != 0 ||
            plan.Exclude.Length != 0 || plan.SelectMethods || plan.UnsafeEnabled || plan.DropResources ||
            plan.OmitMembers.Count != 0 || plan.RejectBodies.Count != 0 || plan.ExternalTypes.Length != 0 ||
            plan.EmptyArrayFields.Length != 0 || plan.StaticContainers.Length != 0 || plan.PointerSubset != null)
            throw new InvalidDataException("MSBuild requires complete safe WP7 assemblies.");
        if (!visiting.Add(name)) throw new InvalidDataException("Cyclic phone dependency: " + name);
        var references = new HashSet<string>(plan.References);
        foreach (string explicitName in plan.References)
        {
            CheckName(explicitName);
            if (runtime.ContainsKey(explicitName)) SelectRuntime(explicitName);
        }
        var typeRefs = module.GetTypeReferences().Where(t => t.Scope is AssemblyNameReference)
            .ToLookup(t => t.Scope.Name, t => t.FullName);
        foreach (var reference in module.AssemblyReferences)
        {
            string id = reference.Name;
            CheckName(id);
            if (seen.TryGetValue(id, out var identity) && identity != reference.FullName)
                throw new InvalidDataException("Conflicting versions of " + id);
            var used = typeRefs[id].ToHashSet();
            bool framework = id is "mscorlib" or "System" or "netstandard" || id.StartsWith("System.", StringComparison.Ordinal);
            bool supplied = false;
            foreach (var port in runtime.Keys)
            {
                bool binds = bindings[port].Any(b => b.Assembly == id && used.Contains(b.Type));
                if (port != id && !binds && !(framework && providedTypes[port].Overlaps(used))) continue;
                SelectRuntime(port);
                if (port != "Legacy") references.Add(port);
                if (port == id || binds) supplied = true;
            }
            if (framework)
                continue; // Retargeted against the actual framework and checked after rewriting.
            if (supplied)
            {
                if (projects.ContainsKey(id))
                    throw new InvalidDataException("Conflicting project and phone provider " + id);
                if (!extra.Contains(id) || assets.Contains(id)) assets.Resolve(reference, null, Track);
                if (runtime.TryGetValue(id, out string? replacement))
                {
                    using var port = ModuleDefinition.ReadModule(replacement);
                    if (port.Assembly.Name.Version != reference.Version)
                        throw new InvalidDataException("Phone dependency version mismatch: " + reference.FullName);
                }
                continue;
            }
            references.Add(id);
            if (identity != null) continue;
            string config = Path.GetFullPath(Path.Combine(tools, "..", "profiles", id.ToLowerInvariant() + ".wp7.json"));
            bool recipe = File.Exists(config);
            var dependency = new Profile { Target = "wp7" };
            if (recipe)
            {
                Track(config);
                dependency = Profile.Load(config);
                if (dependency.PackageInput == null) throw new InvalidDataException("Missing PackageInput in " + config);
            }
            string input;
            if (projects.TryGetValue(id, out var project))
            {
                if (recipe || assets.Contains(id)) throw new InvalidDataException("Conflicting project and package " + id);
                input = project;
                using var child = ModuleDefinition.ReadModule(input);
                if (child.Assembly.Name.FullName != reference.FullName)
                    throw new InvalidDataException("Wrong project dependency " + reference.FullName);
            }
            else input = assets.Resolve(reference, dependency.PackageInput, Track);
            Visit(input, dependency, !recipe);
        }
        visiting.Remove(name);
        seen.Add(name, module.Assembly.Name.FullName);
        order.Add((file, plan with { References = references.Order().ToArray() }, infer));
    }

    // A consumer can require byte views of a record from a dependency
    // which never casts that type itself. Request the checked layout before
    // emitting the producer. Existing target libraries remain read-only.
    Dictionary<string, HashSet<string>> RecordRequests()
    {
        var requests = order.Where(p => p.Infer)
            .ToDictionary(p => Path.GetFileNameWithoutExtension(p.File), _ => new HashSet<string>());
        foreach (var item in order.Where(p => p.Infer))
        {
            using var consumer = ModuleDefinition.ReadModule(item.File);
            if (!consumer.AssemblyReferences.Any(a => requests.ContainsKey(a.Name))) continue;
            foreach (var method in consumer.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
            foreach (var instruction in method.Body.Instructions)
            {
                if (instruction.OpCode != Mono.Cecil.Cil.OpCodes.Call ||
                    instruction.Operand is not GenericInstanceMethod { Name: "AsBytes" or "Cast",
                        DeclaringType.FullName: "System.Runtime.InteropServices.MemoryMarshal" } call ||
                    call.DeclaringType.Scope != consumer.TypeSystem.Object.Scope) continue;
                foreach (var type in call.GenericArguments)
                    if (type is { IsValueType: true, IsGenericInstance: false, Scope: AssemblyNameReference source } &&
                        requests.TryGetValue(source.Name, out var records)) records.Add(type.FullName);
            }
        }
        return requests;
    }

    public static int Run(string[] args, Func<string[], Profile?, int> convert)
    {
        try { return new BuildPhone().Build(args, convert); }
        catch (Exception error)
        {
            Console.Error.WriteLine("ILBackport WP7 error: " + error.Message);
            return 1;
        }
    }

    int Build(string[] args, Func<string[], Profile?, int> convert)
    {
        if (args.Length < 6)
            throw new InvalidDataException("buildwp7 requires an input DLL, restore assets, TFM, SDK, output and profile.");
        string source = Path.GetFullPath(args[0]), fileName = Path.GetFileName(source);
        sdk = Path.GetFullPath(args[3]);
        string output = args[4] == "-" ? Output(source, "wp7") : Path.GetFullPath(args[4]);
        output = Path.TrimEndingDirectorySeparator(output);
        if (!source.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
            Path.Combine(output, fileName).Equals(source, StringComparison.OrdinalIgnoreCase) ||
            output.Equals(Path.TrimEndingDirectorySeparator(sdk), StringComparison.OrdinalIgnoreCase) ||
            output.Equals(Support, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected a separate WP7 DLL output.");
        Directory.CreateDirectory(output);
        using var guard = File.Open(Path.Combine(output, "build.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var stampFile = Path.Combine(output, "build.json");
        var failureReport = Path.Combine(output, "failed.report.json");
        var previous = Read(output);
        string? stage = null;
        try
        {
            foreach (var path in new[] { args[1], typeof(BuildPhone).Assembly.Location, typeof(ModuleDefinition).Assembly.Location,
                Path.Combine(tools, "ILBackport.runtimeconfig.json"), Path.Combine(tools, "ILBackport.deps.json"),
                Path.Combine(tools, "..", "..", "build", "ILBackport.Build.targets") }) Track(path);
            assets = new PhoneAssets(args[1], args[2]);
            foreach (var file in Directory.GetFiles(Support, "*.dll")) Register(file);
            SelectRuntime("Legacy");
            var plan = Profile.Load(args[5]);
            if (args[5] != "wp7") Track(args[5]);
            foreach (string arg in args.Skip(6))
            {
                if (arg.StartsWith("--host=", StringComparison.Ordinal))
                    plan = plan with { InternalsVisibleTo = plan.InternalsVisibleTo.Append(arg[7..]).Distinct().ToArray() };
                else if (arg.StartsWith("--support=", StringComparison.Ordinal))
                    Register(Path.GetFullPath(arg[10..]), external: true);
                else projects.Add(Path.GetFileNameWithoutExtension(arg), Path.GetFullPath(arg));
            }
            if (System.Reflection.AssemblyName.GetAssemblyName(Path.Combine(sdk, "mscorlib.dll")).Version != new Version(2,0,5,0))
                throw new InvalidDataException("Expected Windows Phone 7.1 SDK reference assemblies.");
            Visit(source, plan, true);
            foreach (var name in order.SelectMany(p => p.Plan.FrameworkReferences)
                .Concat(Directory.GetFiles(sdk, "*.dll").Select(f => Path.GetFileNameWithoutExtension(f))
                    .Where(n => n == "System.Windows" || n.StartsWith("Microsoft.Xna.Framework", StringComparison.Ordinal)))
                .Concat(["mscorlib","System","System.Core","System.Net","System.Xml","System.Xml.Linq"]).Distinct())
            {
                CheckName(name);
                Track(Path.Combine(sdk, name + ".dll"));
            }
            var notices = new[] { Path.Combine(Support, "..", "..", "LICENSE") }
                .Concat(Directory.GetFiles(Support, "*.txt")).ToArray();
            foreach (var file in notices) Track(file);
            if (inputs.Keys.Any(p => Path.GetDirectoryName(p)!.Equals(output, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Keep WP7 outputs separate from build inputs.");
            string context = JsonSerializer.Serialize(args);
            if (previous is { Inputs: not null, Outputs: not null } && previous.Source == inputs[source] &&
                previous.Tool == context && previous.Inputs.Count == inputs.Count &&
                inputs.All(p => previous.Inputs.GetValueOrDefault(p.Key) == p.Value) &&
                previous.Outputs.ContainsKey("references.txt") &&
                selected.Keys.Concat(seen.Keys).All(k => previous.Outputs.ContainsKey(k + ".dll")) &&
                Matches(previous.Outputs, output))
            {
                Console.WriteLine("ILBackport cached WP7 " + source);
                return 0;
            }
            File.Delete(stampFile);
            File.Delete(failureReport);
            stage = Directory.CreateDirectory(Path.Combine(output, ".stage-" + Guid.NewGuid().ToString("N"))).FullName;
            foreach (var dependency in selected.Values.Concat(notices))
                File.Copy(dependency, Path.Combine(stage, Path.GetFileName(dependency)));
            var names = selected.Keys.ToList();
            var requests = RecordRequests();
            foreach (var item in order)
            {
                var id = Path.GetFileNameWithoutExtension(item.File);
                var parameters = new List<string> { item.File, stage, sdk, sdk, "wp7" };
                if (item.Infer) parameters.Add("--infer-managed");
                var actual = item.Plan with
                {
                    ManagedPackedRecords = item.Plan.ManagedPackedRecords.Concat(requests.GetValueOrDefault(id) ?? [])
                        .Distinct().Order().ToArray(),
                    References = item.Plan.References.Concat(names.Where(n => n != "Legacy")).Distinct().Order().ToArray(),
                    FrameworkReferences = item.Plan.FrameworkReferences.Append("System.Net").Distinct().ToArray()
                };
                if (convert(parameters.ToArray(), actual) != 0)
                {
                    var report = Path.Combine(stage, Path.GetFileName(item.File) + ".report.json");
                    if (File.Exists(report))
                    {
                        File.Copy(report, failureReport, true);
                        Console.Error.WriteLine("See " + failureReport);
                    }
                    throw new InvalidDataException("Cannot convert " + item.File);
                }
                names.Add(id);
            }
            if (convert(["verify", stage, sdk, .. names], null) != 0 || !Matches(inputs))
                throw new InvalidDataException("Invalid phone closure or inputs changed during conversion.");
            File.WriteAllLines(Path.Combine(stage, "references.txt"), names.Order().Select(n => n + ".dll"));
            var outputs = new Dictionary<string, string>();
            foreach (var file in Directory.GetFiles(stage))
            {
                string name = Path.GetFileName(file);
                outputs[name] = Hash(file);
                File.Move(file, Path.Combine(output, name), true);
            }
            // Remove only unchanged, previously published files that have left the graph.
            if (previous?.Outputs != null)
                foreach (var (name, hash) in previous.Outputs)
                {
                    if (outputs.ContainsKey(name) || Path.GetFileName(name) != name || !name.EndsWith(".dll")) continue;
                    var path = Path.Combine(output, name);
                    if (File.Exists(path) && Hash(path) == hash) File.Delete(path);
                }
            File.WriteAllBytes(stampFile, JsonSerializer.SerializeToUtf8Bytes(new Stamp(inputs[source], context, inputs, outputs)));
            Console.WriteLine($"ILBackport converted WP7 {source} -> {output}");
            return 0;
        }
        catch
        {
            File.Delete(stampFile);
            File.Delete(Path.Combine(output, "references.txt"));
            if (previous?.Outputs?.ContainsKey(fileName) == true) File.Delete(Path.Combine(output, fileName));
            throw;
        }
        finally
        {
            if (stage != null) Directory.Delete(stage, true);
        }
    }
}
