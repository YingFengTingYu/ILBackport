using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class Rewriter
{
    // CLR 2 invalidates enumerators when the current key is removed. Opt in
    // only for loops that retire current entries and do not mutate future ones.
    public void SnapshotDictionaries()
    {
        if (profile.SnapshotDictionaries.Length == 0) return;
        if (profile.Target != "net35") throw new InvalidDataException("SnapshotDictionaries requires net35");
        var helper = module.ImportReference(library.Methods.Single(m => m.Name == "SnapshotDictionary"));
        foreach (var name in profile.SnapshotDictionaries.Distinct())
        {
            var owner = module.GetTypes().SelectMany(t => t.Methods).SingleOrDefault(m => m.FullName == name);
            if (owner == null || !owner.HasBody) throw new InvalidDataException("Unknown method " + name);
            var il = owner.Body.GetILProcessor();
            int count = 0;
            foreach (var site in owner.Body.Instructions.ToArray())
            {
                if (site.OpCode != OpCodes.Callvirt || site.Operand is not MethodReference
                    { Name: "GetEnumerator", HasParameters: false, DeclaringType: GenericInstanceType
                      { ElementType.FullName: "System.Collections.Generic.Dictionary`2" } map } original) continue;
                var copy = new GenericInstanceMethod(helper);
                foreach (var arg in map.GenericArguments) copy.GenericArguments.Add(arg);
                site.OpCode = OpCodes.Call;
                site.Operand = copy;
                il.InsertAfter(site, Instruction.Create(OpCodes.Callvirt, original));
                count++;
                Changes++;
            }
            if (count == 0) throw new InvalidDataException("No dictionary enumerator in " + name);
        }
    }

    bool LowerCollectionCall(Instruction instruction, MethodReference method)
    {
        if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt)) return false;
        const string prefix = "System.Collections.Generic.";
        if (profile.Target == "net35" && method is { Name: "EnsureCapacity", HasThis: true,
            DeclaringType: GenericInstanceType { ElementType.FullName: prefix + "List`1", GenericArguments: [var item] },
            Parameters: [{ ParameterType.MetadataType: MetadataType.Int32 }], ReturnType.MetadataType: MetadataType.Int32 })
            return Adapt("EnsureListCapacity", item);
        if (method.FullName == prefix + "ReferenceEqualityComparer " + prefix + "ReferenceEqualityComparer::get_Instance()" &&
            instruction.Next is { OpCode.Code: Code.Newobj, Operand: MethodReference factory } &&
            factory.DeclaringType is GenericInstanceType set && set.GenericArguments.Count > 0 &&
            factory.Parameters.Count > 0 && factory.Parameters[^1].ParameterType.FullName == prefix + "IEqualityComparer`1<!0>" &&
            set.GenericArguments[0] is { IsValueType: false } key &&
            (key.MetadataType is MetadataType.Class or MetadataType.String or MetadataType.Object or MetadataType.Array ||
             key is GenericInstanceType or GenericParameter { HasReferenceTypeConstraint: true }))
            return Adapt("Identity", key);
        if (method.DeclaringType is not GenericInstanceType type || type.GenericArguments.Count != 2) return false;
        string? helper = (type.ElementType.FullName, method.Name) switch
        {
            (prefix + "KeyValuePair`2", "Deconstruct") when method.Parameters.Count == 2 &&
                method.Parameters.All(p => p.ParameterType.IsByReference) => "SplitPair",
            (prefix + "Dictionary`2", "Remove") when method.Parameters.Count == 2 &&
                method.Parameters[1].ParameterType.IsByReference => "Remove",
            (prefix + "IReadOnlyDictionary`2", "get_Keys") when profile.Types.GetValueOrDefault(type.ElementType.FullName) ==
                prefix + "IDictionary`2" => "DictionaryKeys",
            _ => null
        };
        return helper != null && Adapt(helper, type.GenericArguments.ToArray());

        bool Adapt(string name, params TypeReference[] types)
        {
            var replacement = new GenericInstanceMethod(module.ImportReference(library.Methods.Single(m => m.Name == name)));
            foreach (var arg in types) replacement.GenericArguments.Add(arg);
            instruction.OpCode = OpCodes.Call;
            instruction.Operand = replacement;
            return true;
        }
    }
}
