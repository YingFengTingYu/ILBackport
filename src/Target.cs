using Mono.Cecil;
using Mono.Cecil.Cil;

sealed class Target : IAssemblyResolver
{
    public Dictionary<string, AssemblyDefinition> Assemblies { get; } = new();
    public Dictionary<string, AssemblyNameDefinition> Owners { get; } = new();

    public void Load(string dir, params string[] names)
    {
        foreach (var name in names)
        {
            var a = AssemblyDefinition.ReadAssembly(Path.Combine(dir, name + ".dll"), new ReaderParameters { AssemblyResolver = this });
            Assemblies.Add(name, a);
            foreach (var t in a.MainModule.Types.Where(t => t.IsPublic)) Owners.TryAdd(t.FullName, a.Name);
        }
    }
    public AssemblyDefinition Resolve(AssemblyNameReference name)
    {
        if (!Assemblies.TryGetValue(name.Name, out var a) || a.Name.FullName != name.FullName)
            throw new AssemblyResolutionException(name);
        return a;
    }
    public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters) => Resolve(name);
    public void Dispose() { foreach (var a in Assemblies.Values) a.Dispose(); }

    public IEnumerable<string> Verify(ModuleDefinition module)
    {
        foreach (var a in module.AssemblyReferences) Resolve(a);
        foreach (var t in module.GetTypeReferences())
            if (t.Resolve() == null) yield return "Unresolved type: " + t.FullName;
        foreach (var r in module.GetMemberReferences())
        {
            if (r.DeclaringType.IsArray && r.Name is "Get" or "Set" or ".ctor" or "Address") continue;
            if (r.Resolve() == null) yield return "Unresolved member: " + r.FullName;
        }
        foreach (var type in module.GetTypes())
        {
            foreach (var f in type.Fields)
                if (HasPointer(f.FieldType)) yield return "Pointer field: " + f.FullName;
            foreach (var m in type.Methods)
            {
                if (m.IsPInvokeImpl || HasPointer(m.ReturnType) || m.Parameters.Any(p => HasPointer(p.ParameterType)))
                    yield return "Native signature: " + m.FullName;
                if (!m.HasBody) continue;
                if (m.Body.Variables.Any(v => v.IsPinned || HasPointer(v.VariableType))) yield return "Pointer local: " + m.FullName;
                foreach (var i in m.Body.Instructions)
                    if (i.OpCode.Code is Code.Calli or Code.Localloc or Code.Cpblk or Code.Initblk || i.Operand is TypeReference tr && HasPointer(tr))
                        yield return "Unsafe instruction: " + m.FullName + " " + i;
            }
        }
    }
    static bool HasPointer(TypeReference t) => t.IsPointer || t.IsFunctionPointer ||
        t is GenericInstanceType g && g.GenericArguments.Any(HasPointer) ||
        t is TypeSpecification s && HasPointer(s.ElementType);
}
