using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class Rewriter
{
    // Only replace the complete pointer overload shim. A slice, byte offset,
    // changed count, writeback or extra branch must go through normal validation.
    bool TryEncodingForwarder(MethodDefinition method)
    {
        var body = method.Body;
        var code = body.Instructions;
        if (!method.IsStatic || method.HasGenericParameters || method.ReturnType.MetadataType != MetadataType.Int32 ||
            method.Parameters is not [{ ParameterType.FullName: "System.Text.Encoding" },
                { ParameterType.FullName: "System.ReadOnlySpan`1<System.Char>" },
                { ParameterType.FullName: "System.Span`1<System.Byte>" }] || body.HasExceptionHandlers ||
            body.Variables is not [{ VariableType.FullName: "System.Char*" },
                { VariableType: PinnedType { ElementType.FullName: "System.Char&" } },
                { VariableType.FullName: "System.Byte*" }, { VariableType: PinnedType { ElementType.FullName: "System.Byte&" } }] ||
            code.Count != 21 || code[0].OpCode != OpCodes.Ldarg_1 || code[6].OpCode != OpCodes.Ldarg_2 ||
            !Pin(1, "System.Char", "System.ReadOnlySpan`1", Code.Stloc_1, Code.Ldloc_1, Code.Stloc_0) ||
            !Pin(7, "System.Byte", "System.Span`1", Code.Stloc_3, Code.Ldloc_3, Code.Stloc_2) ||
            code[12].OpCode != OpCodes.Ldarg_0 || code[13].OpCode != OpCodes.Ldloc_0 || !Length(14, 1) ||
            code[16].OpCode != OpCodes.Ldloc_2 || !Length(17, 2) || code[19].OpCode != OpCodes.Callvirt ||
            code[19].Operand is not MethodReference { FullName: "System.Int32 System.Text.Encoding::GetBytes(System.Char*,System.Int32,System.Byte*,System.Int32)" } ||
            code[20].OpCode != OpCodes.Ret) return false;
        var helper = library.Methods.Single(m => m.Name == "GetBytes" && m.Parameters.Count == 3 &&
            m.Parameters[0].ParameterType.FullName == "System.Text.Encoding");
        var replacement = new MethodBody(method);
        var il = replacement.GetILProcessor();
        foreach (var p in method.Parameters) il.Emit(OpCodes.Ldarg, p);
        il.Emit(OpCodes.Call, module.ImportReference(helper));
        il.Emit(OpCodes.Ret);
        method.Body = replacement;
        return true;

        bool Length(int i, int arg) => code[i].OpCode.Code is Code.Ldarga or Code.Ldarga_S &&
            code[i].Operand == method.Parameters[arg] && code[i+1].OpCode == OpCodes.Call &&
            code[i+1].Operand is MethodReference { Name: "get_Length", Parameters.Count: 0, HasThis: true } get &&
            get.DeclaringType.FullName == method.Parameters[arg].ParameterType.FullName;
        bool Pin(int i, string type, string span, Code store, Code load, Code ptr) =>
            code[i].OpCode == OpCodes.Call && code[i].Operand is GenericInstanceMethod get &&
            get.FullName == $"!!0& System.Runtime.InteropServices.MemoryMarshal::GetReference<{type}>({span}<!!0>)" &&
            code[i+1].OpCode.Code == store && code[i+2].OpCode.Code == load &&
            code[i+3].OpCode == OpCodes.Conv_U && code[i+4].OpCode.Code == ptr;
    }
}
