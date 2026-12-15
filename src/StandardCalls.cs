using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class Rewriter
{
    bool LowerStandardCall(Instruction instruction, MethodReference method)
    {
        if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt)) return false;
        const string token = "System.Threading.CancellationToken";
        const string reg = "System.Threading.CancellationTokenRegistration";
        const string task = "System.Threading.Tasks.Task";
        if (profile.Types.GetValueOrDefault(reg) == "ILBackport.Registration" &&
            method.FullName == reg + " " + token + "::UnsafeRegister(System.Action`1<System.Object>,System.Object)")
            return Adapt("UnsafeRegister");
        if (profile.Types.GetValueOrDefault(reg) == "ILBackport.Registration" &&
            method.FullName == reg + " " + token + "::Register(System.Action)")
            return Adapt("RegisterCallback");
        if (method.Name == "WaitAsync" && method.HasThis && method.Parameters.Count == 1 &&
            method.Parameters[0].ParameterType.FullName == token)
        {
            if (method.DeclaringType.FullName == task && method.ReturnType.FullName == task) return Adapt("Wait");
            if (method.DeclaringType is GenericInstanceType generic && generic.ElementType.FullName == task + "`1" &&
                method.ReturnType.FullName == task + "`1<!0>") return Adapt("WaitValue", generic.GenericArguments[0]);
        }
        if (method.DeclaringType is not GenericInstanceType type || type.GenericArguments.Count != 2) return false;
        if (profile.Target == "netstandard2.0" && method.HasThis && method.Parameters.Count == 2 &&
            method.Parameters[0].ParameterType.FullName == "!0")
        {
            if (type.ElementType.FullName == "System.Collections.Generic.Dictionary`2" && method.Name == "Remove" &&
                method.Parameters[1].ParameterType.FullName == "!1&" && method.ReturnType.MetadataType == MetadataType.Boolean)
                return Adapt("Remove", type.GenericArguments.ToArray());
            if (type.ElementType.FullName == "System.Runtime.CompilerServices.ConditionalWeakTable`2" &&
                method.Name == "AddOrUpdate" && method.Parameters[1].ParameterType.FullName == "!1" &&
                method.ReturnType.MetadataType == MetadataType.Void)
                return Adapt("AddOrUpdate", type.GenericArguments.ToArray());
        }
        if (type.ElementType.FullName == "System.Collections.ObjectModel.ReadOnlyDictionary`2" &&
            method.Name == "get_Empty" && !method.HasThis && !method.HasParameters)
            return Adapt("EmptyDictionary", type.GenericArguments.ToArray());
        if (profile.Target == "netstandard2.0" && type.ElementType.FullName == "System.Collections.Generic.KeyValuePair`2" &&
            method.Name == "Deconstruct" && method.HasThis && method.Parameters.Count == 2 &&
            method.Parameters[0].ParameterType.FullName == "!0&" && method.Parameters[1].ParameterType.FullName == "!1&")
            return Adapt("SplitPair", type.GenericArguments.ToArray());
        return false;

        bool Adapt(string name, params TypeReference[] types)
        {
            MethodReference replacement = module.ImportReference(library.Methods.Single(m => m.Name == name));
            if (types.Length > 0)
            {
                var call = new GenericInstanceMethod(replacement);
                foreach (var arg in types) call.GenericArguments.Add(arg);
                replacement = call;
            }
            instruction.OpCode = OpCodes.Call;
            instruction.Operand = replacement;
            return true;
        }
    }
}
