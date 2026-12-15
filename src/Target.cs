using Mono.Cecil;
using Mono.Cecil.Cil;

sealed class Target(Profile? profile = null) : IAssemblyResolver
{
    public Dictionary<string, AssemblyDefinition> Assemblies { get; } = new();
    public Dictionary<string, AssemblyNameDefinition> Owners { get; } = new();

    public bool AllowUnsafe => profile?.UnsafeEnabled == true;
    public bool DesktopInterop => profile?.DesktopInterop == true;
    public bool AcceptImport(MethodDefinition m) => DesktopInterop && m.PInvokeInfo is { } pinvoke &&
        profile!.NativeImports.Contains(pinvoke.Module.Name + "!" + pinvoke.EntryPoint) &&
        (pinvoke.Attributes & PInvokeAttributes.CallConvMask) == PInvokeAttributes.CallConvStdCall;

    // Static managed function pointers on CLR 2 do not require native imports.
    // Unmanaged stdcall still needs explicit desktop interop permission.
    public bool AcceptCall(IMethodSignature call) => !call.HasThis && !call.ExplicitThis &&
        ((DesktopInterop && call.CallingConvention == MethodCallingConvention.StdCall) ||
         (AllowUnsafe && profile?.Target == "net35" && call.CallingConvention == MethodCallingConvention.Default)) &&
        (call.ReturnType.MetadataType == MetadataType.Void || NativeArgument(call.ReturnType)) &&
        call.Parameters.All(p => NativeArgument(p.ParameterType));

    static bool NativeArgument(TypeReference t) => t.IsPointer || t.MetadataType is
        MetadataType.IntPtr or MetadataType.UIntPtr or MetadataType.Int32 or MetadataType.UInt32 or
        MetadataType.Int64 or MetadataType.UInt64 or MetadataType.Single or MetadataType.Double ||
        t is TypeDefinition { IsEnum: true };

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
            if (t.Resolve() == null) yield return "Unresolved type: " + t.FullName + " in " + t.Scope;
        foreach (var r in module.GetMemberReferences())
        {
            if (r.DeclaringType.IsArray && r.Name is "Get" or "Set" or ".ctor" or "Address") continue;
            var resolved = r.Resolve();
            if (resolved == null || r.Name is ".ctor" or ".cctor" &&
                resolved.DeclaringType != r.DeclaringType.GetElementType().Resolve())
                yield return "Unresolved member: " + r.FullName;
        }
        foreach (var type in module.GetTypes())
        {
            if (type.BaseType?.Resolve() is { IsSealed: true } parent)
                yield return $"Sealed base {parent.FullName} on {type.FullName}";
            foreach (var f in type.Fields)
                if (!AllowUnsafe && HasPointer(f.FieldType)) yield return "Pointer field: " + f.FullName;
            foreach (var m in type.Methods)
            {
                if ((m.IsPInvokeImpl && !AcceptImport(m)) || !AllowUnsafe && (HasPointer(m.ReturnType) || m.Parameters.Any(p => HasPointer(p.ParameterType))))
                    yield return "Native signature: " + m.FullName;
                if (!m.HasBody) continue;
                if (!AllowUnsafe && m.Body.Variables.Any(v => v.IsPinned || HasPointer(v.VariableType))) yield return "Pointer local: " + m.FullName;
                foreach (var i in m.Body.Instructions)
                    if (i.OpCode.Code == Code.Calli ? i.Operand is not CallSite call || !AcceptCall(call) :
                        !AllowUnsafe && (i.OpCode.Code is Code.Localloc or Code.Cpblk or Code.Initblk || i.Operand is TypeReference tr && HasPointer(tr)))
                        yield return "Unsafe instruction: " + m.FullName + " " + i;
            }
        }
    }
    static bool HasPointer(TypeReference t) => t.IsPointer || t.IsFunctionPointer ||
        t is GenericInstanceType g && g.GenericArguments.Any(HasPointer) ||
        t is TypeSpecification s && HasPointer(s.ElementType);
}
