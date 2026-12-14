using Mono.Cecil;
using Mono.Cecil.Cil;

// Simulate the evaluation stack before committing any edits. Deliberately
// restricted to byte indexing with empty stacks at control flow joins. A pointer escaping to an unknown
// call, comparison or conversion leaves the original pinned local for rejection.
static class BytePointers
{
    enum Kind { Array, Index, Pointer }
    public static int Lower(ModuleDefinition module, Target target, MethodDefinition method)
    {
        var body = method.Body;
        const string allocate = "System.Void* System.Runtime.InteropServices.NativeMemory::Alloc(System.UIntPtr)";
        const string free = "System.Void System.Runtime.InteropServices.NativeMemory::Free(System.Void*)";
        if (!body.Variables.Any(v => v.IsPinned || v.VariableType.IsPointer) &&
            !body.Instructions.Any(i => i.OpCode.Code == Code.Localloc || i.Operand is MethodReference { FullName: allocate })) return 0;
        if (body.ExceptionHandlers.Any(h => h.HandlerType != ExceptionHandlerType.Finally) ||
            body.Variables.Any(v => v.VariableType is not (PinnedType { ElementType.FullName: "System.Byte&" }
                or PointerType { ElementType.MetadataType: MetadataType.Byte } or { MetadataType: MetadataType.Int32 }))) return 0;
        var joins = body.Instructions.Select(i => i.Operand).OfType<Instruction>()
            .Concat(body.ExceptionHandlers.SelectMany(h => new[] { h.TryStart, h.HandlerStart })).ToHashSet();
        Kind Local(int index) => body.Variables[index].VariableType.MetadataType == MetadataType.Int32 ? Kind.Index : Kind.Pointer;
        var pointer = target.Assemblies["Legacy"].MainModule.GetType("ILBackport.BytePointer");
        var edits = new List<Action>();
        var stack = new Stack<Kind>();
        bool Take(Kind expected) => stack.TryPop(out var k) && k == expected;
        void Call(Instruction i, string name) => edits.Add(() =>
        {
            i.OpCode = OpCodes.Call;
            i.Operand = module.ImportReference(pointer.Methods.Single(m => m.Name == name));
        });
        void Nop(Instruction i) => edits.Add(() => { i.OpCode = OpCodes.Nop; i.Operand = null; });
        var assigned = new HashSet<int>();
        foreach (var i in body.Instructions)
        {
            if (joins.Contains(i) && stack.Count != 0) return 0;
            var code = i.OpCode.Code;
            switch (code)
            {
                case >= Code.Ldarg_0 and <= Code.Ldarg_3:
                case Code.Ldarg: case Code.Ldarg_S:
                    int index = i.Operand is ParameterDefinition p ? p.Index : code - Code.Ldarg_0 - (method.HasThis ? 1 : 0);
                    if (index < 0) return 0;
                    var type = method.Parameters[index].ParameterType;
                    if (type.FullName == "System.Byte[]") stack.Push(Kind.Array);
                    else if (type.MetadataType is MetadataType.Byte or MetadataType.Int32) stack.Push(Kind.Index);
                    else return 0;
                    break;
                case >= Code.Ldc_I4_M1 and <= Code.Ldc_I4:
                    stack.Push(Kind.Index);
                    break;
                case Code.Ldelema when i.Operand is TypeReference { MetadataType: MetadataType.Byte }:
                    if (!Take(Kind.Index) || !Take(Kind.Array)) return 0;
                    Call(i, "Address");
                    stack.Push(Kind.Pointer);
                    break;
                case >= Code.Stloc_0 and <= Code.Stloc_3:
                case Code.Stloc: case Code.Stloc_S:
                    int slot = i.Operand is VariableDefinition local ? local.Index : code - Code.Stloc_0;
                    if (i.Previous.OpCode == OpCodes.Conv_U && i.Previous.Previous.OpCode == OpCodes.Ldc_I4_0)
                    {
                        if (!Take(Kind.Index) || !body.Variables[slot].IsPinned) return 0;
                        Nop(i.Previous.Previous);
                        Nop(i);
                        assigned.Remove(slot);
                        break;
                    }
                    if (!Take(Local(slot))) return 0;
                    assigned.Add(slot);
                    break;
                case >= Code.Ldloc_0 and <= Code.Ldloc_3:
                case Code.Ldloc: case Code.Ldloc_S:
                    int id = i.Operand is VariableDefinition load ? load.Index : code - Code.Ldloc_0;
                    if (!assigned.Contains(id)) return 0;
                    stack.Push(Local(id));
                    break;
                case Code.Conv_U: case Code.Conv_I:
                    if (!stack.TryPeek(out var from) || (from != Kind.Pointer &&
                        !(from == Kind.Index && (i.Previous.OpCode == OpCodes.Ldc_I4_0 ||
                            i.Next?.OpCode.Code == Code.Localloc || i.Next?.Operand is MethodReference { FullName: allocate })))) return 0;
                    Nop(i);
                    break;
                case Code.Localloc:
                case Code.Call when i.Operand is MethodReference { FullName: allocate }:
                    if (!Take(Kind.Index) || stack.Count != 0) return 0;
                    Call(i, "Allocate");
                    stack.Push(Kind.Pointer);
                    break;
                case Code.Call when i.Operand is MethodReference { FullName: free }:
                    if (!Take(Kind.Pointer)) return 0;
                    // No native resource remains. The array is collected after its last alias dies.
                    edits.Add(() => { i.OpCode = OpCodes.Pop; i.Operand = null; });
                    break;
                case Code.Blt_S: case Code.Blt: case Code.Bge: case Code.Bge_S:
                    if (!Take(Kind.Index) || !Take(Kind.Index) || stack.Count != 0) return 0;
                    break;
                case Code.Br_S: case Code.Br: case Code.Leave: case Code.Leave_S: case Code.Endfinally:
                    if (stack.Count != 0) return 0;
                    break;
                case Code.Dup:
                    if (!stack.TryPeek(out var duplicate)) return 0;
                    stack.Push(duplicate);
                    break;
                case Code.Add: case Code.Sub: case Code.And: case Code.Or: case Code.Xor:
                    if (!Take(Kind.Index) || !stack.TryPeek(out var left)) return 0;
                    if (left == Kind.Pointer && code is Code.Add or Code.Sub) Call(i, code == Code.Add ? "Add" : "Subtract");
                    else if (left != Kind.Index) return 0;
                    break;
                case Code.Conv_U1:
                    if (!Take(Kind.Index)) return 0;
                    stack.Push(Kind.Index);
                    break;
                case Code.Ldind_U1:
                    if (!Take(Kind.Pointer)) return 0;
                    Call(i, "Read");
                    stack.Push(Kind.Index);
                    break;
                case Code.Stind_I1:
                    if (!Take(Kind.Index) || !Take(Kind.Pointer)) return 0;
                    Call(i, "Write");
                    break;
                case Code.Ret:
                    if (i.Next != null || method.ReturnType.MetadataType != MetadataType.Void &&
                        (method.ReturnType.MetadataType is not (MetadataType.Byte or MetadataType.Int32) || !Take(Kind.Index))) return 0;
                    if (stack.Count != 0) return 0;
                    break;
                default: return 0;
            }
        }
        foreach (var edit in edits) edit();
        foreach (var v in body.Variables)
            if (v.IsPinned || v.VariableType.IsPointer) v.VariableType = module.ImportReference(pointer);
        return edits.Count;
    }
}
