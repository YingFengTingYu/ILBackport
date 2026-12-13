using Mono.Cecil;
using Mono.Cecil.Cil;

if (args is ["bake", var assets, var path]) { Assets.Bake(assets, path); return 0; }

bool standard = args.Length == 6 && args[5] == "netstandard2.0";
if ((!standard && args.Length != 5) || args[4] is not ("flipside" or "scheduler" or "net35"))
{
    Console.Error.WriteLine("ILBackport <input.dll> <output dir> <CLR 2.0 dir> <3.5 refs dir> <net35|scheduler|flipside> [netstandard2.0]");
    return 2;
}

var (file, output, clr, refs, profile) = (args[0], args[1], args[2], args[3], args[4]);
using var target = new Target();
if (standard)
{
    target.Load(clr, "netstandard");
    target.Load(refs, "System.Memory");
}
else
{
    target.Load(clr, "mscorlib", "System", "System.Xml");
    target.Load(refs, "System.Core", "System.Xml.Linq");
}
target.Load(output, "Legacy");
if (profile == "flipside") target.Load(output, "Levels");
using var module = ModuleDefinition.ReadModule(file);
if (module.Assembly.Name.HasPublicKey) throw new NotSupportedException("Strong-named input requires re-signing.");
var types = module.GetTypeReferences().ToList();
var originals = module.AssemblyReferences.ToArray();
var core = module.AssemblyReferences.Single(a => a.Name == "System.Runtime");
var redirect = new Rewriter(module, target);
var roots = module.Types.Where(t => profile switch
{
    "flipside" => t.FullName != "Flipside.Content.FlipsideResources",
    "scheduler" => t.FullName is "<Module>" or "WindEngine.App.FrameScheduler" or "WindEngine.App.FrameScheduleOptions",
    _ => true
}).ToArray();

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
if (profile == "scheduler")
{
    module.Resources.Clear();
    var options = module.GetType("WindEngine.App.FrameScheduleOptions");
    options.Interfaces.Clear();
    options.Properties.Remove(options.Properties.Single(p => p.Name == "EqualityContract"));
    foreach (var method in options.Methods.ToArray())
        if (!(method.IsConstructor && method.Parameters.Count == 0) &&
            !options.Properties.Any(p => p.GetMethod == method || p.SetMethod == method))
            options.Methods.Remove(method);
}
static void Filter(ICustomAttributeProvider provider)
{
    foreach (var a in provider.CustomAttributes.ToArray())
        if (a.AttributeType.Name is "RefSafetyRulesAttribute" or "IsReadOnlyAttribute" or "NullableAttribute"
            or "NullableContextAttribute" or "TupleElementNamesAttribute" or "TargetFrameworkAttribute"
            or "DebuggableAttribute" or "CompilationRelaxationsAttribute" or "RuntimeCompatibilityAttribute"
            or "AsyncStateMachineAttribute" or "NullablePublicOnlyAttribute" or "IsByRefLikeAttribute")
            provider.CustomAttributes.Remove(a);
}
var coreName = standard ? "netstandard" : "mscorlib";
var mscorlib = target.Assemblies[coreName].Name;
core.Name = mscorlib.Name; core.Version = mscorlib.Version; core.PublicKeyToken = mscorlib.PublicKeyToken;
Filter(module.Assembly);
Filter(module);
foreach (var type in module.GetTypes())
{
    Filter(type);
    foreach (var i in type.Interfaces) Filter(i);
    foreach (var p in type.GenericParameters) Filter(p);
    foreach (var field in type.Fields) Filter(field);
    foreach (var prop in type.Properties) Filter(prop);
    foreach (var evt in type.Events) Filter(evt);
    foreach (var method in type.Methods)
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
    switch (tr.FullName)
    {
        case "System.Collections.Generic.IReadOnlyList`1" when profile == "flipside" && !standard: tr.Name = "IList`1"; break;
        case "System.Numerics.BigInteger" when profile == "flipside": tr.Name = "Wide"; break;
    }
    if (!target.Owners.TryGetValue(tr.FullName, out var owner)) continue;
    if (!scopes.TryGetValue(owner.Name, out var scope))
    {
        scope = AssemblyNameReference.Parse(owner.FullName);
        scopes.Add(owner.Name, scope);
        module.AssemblyReferences.Add(scope);
    }
    tr.Scope = scope;
}
// An unsupported type could still have its source scope. Only accept references
// that resolve in the selected target, including calls on paths not executed in a smoke run.
var dest = Path.Combine(output, Path.GetFileName(file));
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
Console.WriteLine($"{check.Name} -> {check.RuntimeVersion}, {check.GetTypes().Count()} types, {check.GetTypes().Sum(t => t.Methods.Count)} methods, {redirect.Changes} rewrites");
return 0;
