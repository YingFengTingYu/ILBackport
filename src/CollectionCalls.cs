using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class Rewriter
{
    bool LowerCollectionCall(Instruction instruction, MethodReference method)
    {
        if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt)) return false;
        const string prefix = "System.Collections.Generic.";
        if (method.FullName == prefix + "ReferenceEqualityComparer " + prefix + "ReferenceEqualityComparer::get_Instance()" &&
            instruction.Next is { OpCode.Code: Code.Newobj, Operand: MethodReference factory } &&
            factory.DeclaringType is GenericInstanceType set && set.GenericArguments.Count > 0 &&
            factory.Parameters.Count > 0 && factory.Parameters[^1].ParameterType.FullName == prefix + "IEqualityComparer`1<!0>" &&
            set.GenericArguments[0] is TypeDefinition { IsValueType: false } key)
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
