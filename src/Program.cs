using Mono.Cecil;

if (args is ["build35", .. var request]) return Build35.Run(request, a => ConvertAssembly(a));
if (args is ["buildwp7", .. var phone]) return BuildPhone.Run(phone, ConvertAssembly);
return ConvertAssembly(args);

static int ConvertAssembly(string[] args, Profile? supplied = null)
{

if (args is ["verify", var directory, var framework, .. var assemblies] && assemblies.Length > 0)
{
    using var verifier = new Target();
    foreach (var fileName in Directory.EnumerateFiles(framework, "*.dll"))
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        if (name is "mscorlib" or "System" or "System.Core" or "System.Xml" or "System.Xml.Linq" or "System.Windows" or "System.Net"
            || name.StartsWith("Microsoft.Xna.Framework", StringComparison.Ordinal))
            verifier.Load(framework, name);
    }
    verifier.Load(directory, assemblies);
    var issues = assemblies.SelectMany(name => verifier.Verify(verifier.Assemblies[name].MainModule)).Distinct().ToList();
    foreach (var issue in issues) Console.Error.WriteLine(issue);
    if (issues.Count != 0) return 1;
    Console.WriteLine($"Checked {assemblies.Length} assemblies against {verifier.Assemblies["mscorlib"].Name}");
    return 0;
}

bool infer = args is [.., "--infer-managed"];
if (infer) args = args[..^1];
string? policy = null;
if (args is [_, _, _, _, _, var opt] && opt.StartsWith("--allow-unsafe=", StringComparison.Ordinal))
{
    policy = opt["--allow-unsafe=".Length..];
    args = args[..5];
}
if (args.Length != 5)
{
    Console.Error.WriteLine("ILBackport <input.dll> <output dir> <CLR dir> <refs dir> <net35|wp7|netstandard2.0|netstandard2.1|config.json> [--allow-unsafe=true|false] [--infer-managed]");
    return 2;
}
var (file, output, clr, refs) = (args[0], args[1], args[2], args[3]);
Profile profile;
try { profile = ((supplied ?? Profile.Load(args[4])) with { InferManaged = infer }).WithPolicy(policy); }
catch (Exception ex) when (ex is InvalidDataException or FormatException)
{ Console.Error.WriteLine(ex.Message); return 1; }
if (profile.Target is not ("net35" or "wp7" or "netstandard2.0" or "netstandard2.1")) throw new InvalidDataException(profile.Target);
bool standard = profile.Standard;
if (profile.Target == "wp7") profile.Types.TryAdd("System.Collections.Generic.List`1", "ILBackport.Sequence`1");
using var target = new Target(profile);
if (standard)
{
    target.Load(clr, "netstandard");
    if (target.Assemblies["netstandard"].Name.Version != (profile.Target == "netstandard2.0" ? new Version(2,0,0,0) : new Version(2,1,0,0)))
        throw new InvalidDataException("Wrong netstandard reference for " + profile.Target);
    if (profile.Target == "netstandard2.0") target.Load(refs, "System.Memory");
}
else
{
    target.Load(clr, "mscorlib", "System", "System.Xml");
    target.Load(refs, "System.Core", "System.Xml.Linq");
}
target.Load(output, "Legacy");
target.Load(output, profile.References);
foreach (string name in profile.FrameworkReferences)
    target.Load(profile.FrameworkDirectory(name, clr, refs), name);
if ((target.Assemblies.GetValueOrDefault("mscorlib")?.Name.Version == new Version(2, 0, 5, 0)) != (profile.Target == "wp7"))
    throw new InvalidDataException("Wrong mscorlib for " + profile.Target);
using var module = ModuleDefinition.ReadModule(file, new ReaderParameters { AssemblyResolver = target });
if (module.Assembly.Name.HasPublicKey)
{
    if (!profile.UnsignedCopy || Path.GetFullPath(file).Equals(Path.GetFullPath(Path.Combine(output, Path.GetFileName(file))), StringComparison.OrdinalIgnoreCase))
        throw new NotSupportedException("Strong-named input requires re-signing or an explicit, separate UnsignedCopy.");
    Console.WriteLine($"Producing an unsigned port of {module.Assembly.Name.FullName}");
    module.Assembly.Name.PublicKey = [];
    module.Assembly.Name.PublicKeyToken = [];
    module.Assembly.Name.HasPublicKey = false;
    module.Attributes &= ~ModuleAttributes.StrongNameSigned;
}
// Retain references to internal types only in their original assembly, and
// only when that assembly already grants access to the unsigned output.
var friends = profile.References.Select(name => target.Assemblies[name])
    .Where(a => a.CustomAttributes.Any(attr =>
        attr.AttributeType.FullName == "System.Runtime.CompilerServices.InternalsVisibleToAttribute" &&
        attr.ConstructorArguments.Count == 1 && attr.ConstructorArguments[0].Value is string friend &&
        string.Equals(friend.Trim(), module.Assembly.Name.Name, StringComparison.OrdinalIgnoreCase)))
    .ToDictionary(a => a.Name.Name);
var originals = module.AssemblyReferences.ToArray();
var core = module.AssemblyReferences.Single(a => a.Name is "System.Runtime" or "mscorlib" or "netstandard");
int pointerChanges = 0;
if (profile.PointerSubset != null)
{
    if (standard || profile.CompatibleOnly || profile.Include.Length + profile.Exclude.Length != 0)
        throw new InvalidDataException("PointerSubset requires a strict net35/wp7 standalone conversion.");
    try
    {
        var pointers = new PointerLowering(module, target);
        pointers.Run(profile.PointerSubset);
        pointerChanges += pointers.Changes;
    }
    catch (InvalidDataException error) { Console.Error.WriteLine(error.Message); return 1; }
}
if (profile.InferManaged)
{
    try { profile = ManagedDiscovery.Plan(module, target, profile).WithPolicy(policy); }
    catch (InvalidDataException error) { Console.Error.WriteLine(error.Message); return 1; }
}
var types = module.GetTypeReferences().ToList();
var mapped = types.Where(t => profile.Types.ContainsKey(t.FullName)).ToHashSet();
var redirect = new Rewriter(module, target, profile);
var roots = module.Types.Where(t => t.Name == "<Module>" ||
    !profile.Exclude.Contains(t.FullName)).ToArray();
foreach (var name in profile.Include.Concat(profile.Exclude))
    if (!module.Types.Any(t => t.FullName == name) || (profile.Exclude.Contains(name) && profile.Include.Contains(name))) throw new InvalidDataException("Unknown type " + name);

// Read bodies, constants, semantics and generic signatures while the source metadata tables are intact.
foreach (var t in module.GetTypes())
{
    foreach (var p in t.Properties) { _ = p.GetMethod; _ = p.SetMethod; }
    foreach (var f in t.Fields) { _ = f.InitialValue; _ = f.Constant; }
    foreach (var method in t.Methods)
    {
        _ = method.Body;
        foreach (var p in method.Parameters) _ = p.Constant;
        _ = method.Overrides;
    }
}
foreach (var type in module.Types.Except(roots).ToArray()) module.Types.Remove(type);
// Importing a target API before retargeting the core reference can introduce
// a second mscorlib entry whose token aliases another scope after writing.
var coreName = standard ? "netstandard" : "mscorlib";
var mscorlib = target.Assemblies[coreName].Name;
core.Name = mscorlib.Name; core.Version = mscorlib.Version; core.PublicKeyToken = mscorlib.PublicKeyToken;
string[] unselected;
var guards = new HardwareGuards();
var slice = new MethodSlice(module, target);
try
{
    guards.Apply(module, profile);
    foreach (string key in profile.OpaqueTypeKeys)
        if (profile.Target != "wp7" || !module.GetTypes().SelectMany(t => t.Methods)
            .Any(m => m.FullName == key && m.HasBody && m.Body.Instructions.Any(i =>
                i.Operand is MethodReference { FullName: "System.IntPtr System.RuntimeTypeHandle::get_Value()" })))
            throw new InvalidDataException("Expected a WP7 opaque type key producer: " + key);
    // Apply explicit rejections before walking the selected API closure.
    if (profile.SelectMethods) MemberSelection.RejectBodies(module, target, profile);
    unselected = slice.Apply(profile);
    if (profile.LowerFixedByteBuffers) FixedByteBuffers.Lower(module, target);
}
catch (InvalidDataException error) { Console.Error.WriteLine(error.Message); return 1; }
if (profile.DropResources) module.Resources.Clear();
void Filter(ICustomAttributeProvider provider)
{
    foreach (var a in provider.CustomAttributes.ToArray())
        if (profile.DropAttributes.Contains(a.AttributeType.FullName) ||
            a.AttributeType.Name == "IsReadOnlyAttribute" && a.AttributeType.Scope.Name != "Legacy" ||
            a.AttributeType.Name is "RefSafetyRulesAttribute" or "NullableAttribute"
            or "NullableContextAttribute" or "TupleElementNamesAttribute" or "TargetFrameworkAttribute"
            or "AssemblyMetadataAttribute" or "SkipLocalsInitAttribute" or "DebuggableAttribute" or "CompilationRelaxationsAttribute" or "RuntimeCompatibilityAttribute"
            or "IteratorStateMachineAttribute" or "CompilerFeatureRequiredAttribute" or "RequiredMemberAttribute"
            or "SetsRequiredMembersAttribute" or "NativeIntegerAttribute"
            or "ScopedRefAttribute" or "InterpolatedStringHandlerArgumentAttribute" or "RequiresLocationAttribute"
            or "MemberNotNullWhenAttribute" or "NotNullWhenAttribute" or "NotNullAttribute" or "MaybeNullWhenAttribute"
            or "MaybeNullAttribute" or "DoesNotReturnAttribute" or "UnscopedRefAttribute" or "ParamCollectionAttribute"
            or "AsyncStateMachineAttribute" or "NullablePublicOnlyAttribute" ||
            a.AttributeType.Name == "IsUnmanagedAttribute" && profile.Target != "wp7" ||
            !standard && a.AttributeType.Name == "IsByRefLikeAttribute")
            provider.CustomAttributes.Remove(a);
}
if (!profile.SelectMethods) MemberSelection.RejectBodies(module, target, profile);
var privateForwarders = new List<string>();
var spanReturns = new Dictionary<string, string>();
var inlineBorrows = new InlineArrays.BorrowReport();
Dictionary<TypeDefinition, string> unsupported;
try
{
    SinglePrecision.Apply(module, profile);
    // A CLR 2 JIT workaround belongs to a specific method, never to all
    // pointer code. Fail on a stale signature rather than silently ignoring it.
    foreach (var name in profile.NoOptimization)
    {
        var matches = module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody && m.FullName == name).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("Expected one NoOptimization body: " + name);
        matches[0].NoOptimization = true;
    }
    redirect.SnapshotDictionaries();
    unsupported = InlineArrays.Lower(module, profile, target, privateForwarders, spanReturns, inlineBorrows);
}
catch (InvalidDataException error) { Console.Error.WriteLine(error.Message); return 1; }
var consumers = new HashSet<MethodDefinition>();
if (profile.AddressImports.Count != 0)
{
    if (standard || profile.PointerSubset != null) throw new InvalidDataException("AddressImports requires net35/wp7 consumers.");
    try
    {
        var pointers = new PointerLowering(module, target);
        pointers.ImportAddresses(profile, consumers);
        pointerChanges += pointers.Changes;
    }
    catch (InvalidDataException error) { Console.Error.WriteLine(error.Message); return 1; }
}
string[] arrayRemoved;
try
{
    arrayRemoved = ArrayBuffers.Lower(module, target, profile, unsupported, consumers);
    privateForwarders.AddRange(ScopedStreams.Lower(module, target, ref profile, spanReturns));
}
catch (InvalidDataException error) { Console.Error.WriteLine(error.Message); return 1; }
string[] removed;
try
{
    removed = arrayRemoved
        .Concat(slice.RetireBufferHelpers(profile))
        .Concat(guards.PrivateHelpersRemoved)
        .Concat(privateForwarders)
        .Concat(unselected)
        .Concat(MemberSelection.Apply(module, profile, target, unsupported)).Order().ToArray();
}
catch (InvalidDataException error) { Console.Error.WriteLine(error.Message); return 1; }
AssociationKeys.Lower(module, target);
if (profile.FixedCalls.Length != 0)
{
    if (standard) throw new InvalidDataException("FixedCalls requires net35/wp7.");
    try
    {
        var pointers = new PointerLowering(module, target);
        pointers.LowerFixedCalls(profile.FixedCalls);
        pointerChanges += pointers.Changes;
    }
    catch (InvalidDataException error) { Console.Error.WriteLine(error.Message); return 1; }
}
int defaults = DefaultInterfaces.Lower(module);
PrivateContracts.Lower(module, target, profile);
if (target.Owners.ContainsKey("ILBackport.InvocationListEnumerator`1"))
{
    foreach (var t in types.Where(t => t.FullName == "System.Delegate/InvocationListEnumerator`1"))
    {
        t.DeclaringType = null;
        t.Namespace = "ILBackport";
    }
}
try { redirect.LowerPrimitiveViews(); }
catch (InvalidDataException error) { Console.Error.WriteLine(error.Message); return 1; }
Filter(module.Assembly);
Filter(module);
foreach (var type in module.GetTypes().ToArray())
{
    Filter(type);
    foreach (var i in type.Interfaces) Filter(i);
    foreach (var p in type.GenericParameters) Filter(p);
    foreach (var field in type.Fields) Filter(field);
    foreach (var prop in type.Properties) Filter(prop);
    foreach (var evt in type.Events) Filter(evt);
    foreach (var method in type.Methods.ToArray())
    {
        Filter(method);
        Filter(method.MethodReturnType);
        foreach (var p in method.Parameters) Filter(p);
        foreach (var p in method.GenericParameters) Filter(p);
        method.ImplAttributes &= ~(MethodImplAttributes.AggressiveInlining | (MethodImplAttributes)512);
        if (method.HasBody) redirect.Rewrite(method);
    }
}

module.Runtime = standard ? TargetRuntime.Net_4_0 : TargetRuntime.Net_2_0;
module.Mvid = Guid.NewGuid();
foreach (var a in originals) if (a != core) module.AssemblyReferences.Remove(a);
var scopes = module.AssemblyReferences.Where(a => a != core).ToDictionary(a => a.Name);
if (!scopes.ContainsKey(coreName)) scopes.Add(coreName, core);
else module.AssemblyReferences.Remove(core);
foreach (var tr in types.Where(t => t.DeclaringType == null))
{
    if (profile.Types.TryGetValue(tr.FullName, out var replacement))
    {
        int separator = replacement.LastIndexOf('.');
        tr.Namespace = separator < 0 ? "" : replacement[..separator];
        tr.Name = replacement[(separator + 1)..];
    }
    AssemblyNameDefinition? owner;
    if (tr.Scope is AssemblyNameReference origin && friends.TryGetValue(origin.Name, out var friend) &&
        friend.MainModule.GetType(tr.FullName) is { IsNotPublic: true })
        owner = friend.Name;
    else if (!target.Owners.TryGetValue(tr.FullName, out owner)) continue;
    if (!scopes.TryGetValue(owner.Name, out var scope))
    {
        scope = AssemblyNameReference.Parse(owner.FullName);
        scopes.Add(owner.Name, scope);
        module.AssemblyReferences.Add(scope);
    }
    tr.Scope = scope;
}
// ExportedType rows are separate from the TypeRef table. A forwarder must
// point at the same target assembly as its users after retargeting.
foreach (var forward in module.ExportedTypes.Where(t => t.IsForwarder && t.DeclaringType == null))
{
    if (!target.Owners.TryGetValue(forward.FullName, out var owner))
    {
        Console.Error.WriteLine("Unresolved type forwarder " + forward.FullName);
        return 1;
    }
    if (!scopes.TryGetValue(owner.Name, out var scope))
    {
        scope = AssemblyNameReference.Parse(owner.FullName);
        scopes.Add(owner.Name, scope);
        module.AssemblyReferences.Add(scope);
    }
    forward.Scope = scope;
}
// Nested type names cache the original declaring type in Cecil.
foreach (var nested in types.Where(t => t.DeclaringType != null)) nested.Name = nested.Name;
// A compiler-generated collection can implement both read-only and mutable
// contracts. If redirection makes them identical, prefer the original slot.
foreach (var type in module.GetTypes())
{
    foreach (var item in type.Interfaces.Where(i => mapped.Contains(i.InterfaceType.GetElementType())).ToArray())
    {
        if (!type.Interfaces.Any(i => !mapped.Contains(i.InterfaceType.GetElementType()) &&
            i.InterfaceType.FullName == item.InterfaceType.FullName)) continue;
        type.Interfaces.Remove(item);
        foreach (var method in type.Methods)
        foreach (var slot in method.Overrides.Where(o => mapped.Contains(o.DeclaringType.GetElementType()) && o.DeclaringType.FullName == item.InterfaceType.FullName).ToArray())
            method.Overrides.Remove(slot);
    }
    if (!standard) ReadOnlyLists.Lower(type, target, mapped);
}
Dictionary<string, string> scalarSpecializations = [];
try
{
    defaults += DefaultInterfaces.LowerReferences(module, target, profile);
    CallRedirects.Apply(module, target, profile);
    // Only the separate, unsigned output grants access to the named platform
    // assemblies. Never infer friends from the dependency list.
    if (profile.InternalsVisibleTo.Length != 0)
    {
        if (standard || module.Assembly.Name.HasPublicKey || profile.CompatibleOnly)
            throw new InvalidDataException("InternalsVisibleTo requires strict unsigned net35/wp7 output.");
        const string name = "System.Runtime.CompilerServices.InternalsVisibleToAttribute";
        var type = target.Assemblies["mscorlib"].MainModule.GetType(name);
        var ctor = type?.Methods.SingleOrDefault(m => m.IsConstructor && m.IsPublic && !m.IsStatic &&
            m.Parameters.Count == 1 && m.Parameters[0].ParameterType.MetadataType == MetadataType.String)
            ?? throw new InvalidDataException("Missing target " + name);
        var existing = module.Assembly.CustomAttributes.Where(a => a.AttributeType.FullName == name)
            .Select(a => ((string)a.ConstructorArguments[0].Value).Split(',')[0].Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        existing.Add(module.Assembly.Name.Name);
        foreach (string friend in profile.InternalsVisibleTo)
        {
            if (string.IsNullOrEmpty(friend) || friend.Split('.').Any(s => s.Length == 0) ||
                friend.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) ||
                !existing.Add(friend))
                throw new InvalidDataException("Invalid or duplicate InternalsVisibleTo name: " + friend);
            var attr = new CustomAttribute(module.ImportReference(ctor));
            attr.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, friend));
            module.Assembly.CustomAttributes.Add(attr);
        }
    }
    if (!standard && !target.AllowUnsafe) scalarSpecializations = ScalarRecords.Lower(module, target, profile);
}
catch (InvalidDataException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
// An unsupported type could still have its source scope. Only accept references
// that resolve in the selected target, including calls on paths not executed in a smoke run.
var dest = Path.Combine(output, Path.GetFileName(file));
if (!Compatibility.Check(module, target, dest + ".report.json", profile, mapped, unsupported, removed, guards, spanReturns, inlineBorrows, scalarSpecializations)) return 1;
using var buffer = new MemoryStream();
module.Write(buffer);
buffer.Position = 0;
using var check = ModuleDefinition.ReadModule(buffer, new ReaderParameters { AssemblyResolver = target });
var errors = target.Verify(check).Distinct().ToArray();
if (errors.Length > 0)
{
    foreach (string err in errors) Console.Error.WriteLine(err);
    return 1;
}
File.WriteAllBytes(dest, buffer.ToArray());
if (profile.InferManaged && (removed.Length != 0 || spanReturns.Count != 0))
    Console.WriteLine($"{check.Name} managed ABI changes: {removed.Length} retired declarations, {spanReturns.Count} rewritten span returns. See OmittedMembers and SpanReturns in {Path.GetFileName(dest)}.report.json");
Console.WriteLine($"{check.Name} -> {check.RuntimeVersion}, {check.GetTypes().Count()} types, {check.GetTypes().Sum(t => t.Methods.Count)} methods, {redirect.Changes + pointerChanges} rewrites, {defaults} default methods lowered");
return 0;
}
