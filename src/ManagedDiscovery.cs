using Mono.Cecil;
using Mono.Cecil.Cil;

// Discover candidates from input IL and the converted ABI. The regular
// lowering passes still prove each use, including call sites and escapes.
static partial class ManagedDiscovery
{
    public static Profile Plan(ModuleDefinition module, Target target, Profile profile)
    {
        if (profile.Target == "wp7") profile = PhoneBindings.Apply(module, target, profile);
        var buffers = new Dictionary<string, string>(profile.ArrayBuffers);
        var imports = new Dictionary<string, string>(profile.AddressImports);
        var fixedCalls = profile.FixedCalls.ToHashSet();
        var pins = profile.ReadOnlyBytePins.ToHashSet();
        var retire = profile.RetireAddressHelpers.ToHashSet();
        var pointers = new PointerLowering(module, target);
        var types = module.GetTypes().ToArray();
        foreach (var t in types)
        {
            if (t.BaseType?.FullName == "System.Buffers.MemoryManager`1<System.Byte>" && !buffers.ContainsKey(t.FullName))
                DiscoverBuffer(t, buffers, retire);
        }

        foreach (var body in types.SelectMany(t => t.Methods).Where(m => m.HasBody))
        {
            bool consumer = false;
            foreach (var i in body.Body.Instructions)
            {
                if (i.Operand is not MemberReference member || member is TypeReference ||
                    member.DeclaringType?.Scope is not AssemblyNameReference source ||
                    !profile.References.Contains(source.Name)) continue;
                var owner = member.DeclaringType;
                if (member is MethodReference method && method.Parameters.Any(p => p.ParameterType.IsPointer))
                {
                    if (fixedCalls.Contains(method.FullName)) continue;
                    if (pointers.FindFixedTarget(method) != null)
                    {
                        fixedCalls.Add(method.FullName);
                        continue;
                    }
                }
                else if (member is FieldReference { FieldType.IsPointer: true })
                {
                    while (owner.DeclaringType != null) owner = owner.DeclaringType;
                }
                else continue;
                // Only allow a different owner via an explicit adapter contract.
                if (!imports.ContainsKey(owner.FullName) &&
                    target.Assemblies[source.Name].MainModule.GetType(owner.FullName) is { IsPublic: true })
                    imports.Add(owner.FullName, owner.FullName);
                if (imports.ContainsKey(owner.FullName)) consumer = true;
            }
            if (!consumer) continue;
            foreach (var i in body.Body.Instructions)
            {
                if (i.Operand is not GenericInstanceMethod { GenericArguments: [{ MetadataType: MetadataType.Byte }],
                        ElementMethod: MethodDefinition pin } || !IsBytePin(pin)) continue;
                pins.Add(pin.DeclaringType.FullName + "::" + pin.Name);
                retire.Add(pin.FullName);
            }
        }
        return InlineArrays.InferViews(module, target, profile) with
        {
            ArrayBuffers = buffers, AddressImports = imports, FixedCalls = fixedCalls.Order().ToArray(),
            ReadOnlyBytePins = pins.Order().ToArray(), RetireAddressHelpers = retire.Order().ToArray(),
            LowerInlineIndexes = true
        };
    }

    static bool IsBytePin(MethodDefinition pin)
    {
        if (!pin.IsStatic || pin.IsSynchronized || pin.GenericParameters.Count != 1 ||
            !(pin.IsPrivate || pin.IsAssembly || pin.DeclaringType.IsNotPublic) ||
            pin.DeclaringType.Methods.Any(m => m.IsConstructor && m.IsStatic || m != pin && m.Name == pin.Name) ||
            pin.Parameters is not [{ ParameterType: GenericInstanceType { ElementType.FullName: "System.ReadOnlySpan`1" } span }] ||
            span.GenericArguments[0] != pin.GenericParameters[0] ||
            CilStack.Unmodified(pin.ReturnType) is not ByReferenceType byref || byref.ElementType != pin.GenericParameters[0] ||
            pin.Body == null || pin.Body.HasExceptionHandlers) return false;
        var il = pin.Body.Instructions;
        return il is [
            { OpCode.Code: Code.Ldarga or Code.Ldarga_S },
            { OpCode.Code: Code.Call, Operand: MethodReference { Name: "get_IsEmpty" } empty },
            { OpCode.Code: Code.Brfalse or Code.Brfalse_S },
            { OpCode.Code: Code.Call, Operand: GenericInstanceMethod { Name: "NullRef",
                DeclaringType.FullName: "System.Runtime.CompilerServices.Unsafe" } none },
            { OpCode.Code: Code.Ret }, { OpCode.Code: Code.Ldarg_0 },
            { OpCode.Code: Code.Call, Operand: GenericInstanceMethod { Name: "GetReference",
                DeclaringType.FullName: "System.Runtime.InteropServices.MemoryMarshal" } start },
            { OpCode.Code: Code.Ret }] && il[0].Operand == pin.Parameters[0] &&
            empty.DeclaringType.FullName == span.FullName && il[2].Operand == il[5] &&
            none.GenericArguments[0] == pin.GenericParameters[0] && start.GenericArguments[0] == pin.GenericParameters[0];
    }
}
