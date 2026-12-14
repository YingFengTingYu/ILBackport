using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class PointerLowering
{
    static VariableDefinition? Slot(MethodBody body, Instruction i) => i.OpCode.Code switch
    {
        >= Code.Ldloc_0 and <= Code.Ldloc_3 => body.Variables[i.OpCode.Code - Code.Ldloc_0],
        >= Code.Stloc_0 and <= Code.Stloc_3 => body.Variables[i.OpCode.Code - Code.Stloc_0],
        _ => i.Operand as VariableDefinition
    };

    // A local whose address is passed to the array ABI must have ONE storage
    // location, even for aliased arguments, branches or exceptional exits.
    // Leave ref Address (T**) as a managed byref, never box it as a T*.
    void LiftCells(MethodDefinition method)
    {
        var body = method.Body;
        var il = body.GetILProcessor();
        var nodes = body.Instructions.ToArray();
        var locals = nodes.Where(i => i.OpCode.Code is Code.Ldloca or Code.Ldloca_S && i.Next?.OpCode == OpCodes.Conv_U)
            .Select(i => (VariableDefinition)i.Operand).Distinct().ToArray();
        foreach (var slot in locals)
        {
            var item = slot.VariableType;
            if (item.FullName == address.FullName || item.IsPointer || item.IsByReference) continue;
            int width = ExternalSize(item);
            var cell = new VariableDefinition(Address);
            body.Variables.Add(cell);
            il.InsertBefore(nodes[0], Instruction.Create(OpCodes.Ldc_I4, width));
            il.InsertBefore(nodes[0], Instruction.Create(OpCodes.Call, Helper("Stack")));
            il.InsertBefore(nodes[0], Instruction.Create(OpCodes.Stloc, cell));
            foreach (var i in nodes.Where(i => Slot(body, i) == slot))
            {
                bool byref = i.OpCode.Code is Code.Ldloca or Code.Ldloca_S;
                bool write = i.OpCode.Code is Code.Stloc or Code.Stloc_S or >= Code.Stloc_0 and <= Code.Stloc_3;
                i.OpCode = OpCodes.Ldloc;
                i.Operand = cell;
                if (byref && i.Next.OpCode == OpCodes.Conv_U) continue;
                var size = Instruction.Create(OpCodes.Ldc_I4, width);
                il.InsertAfter(i, size);
                il.InsertAfter(size, Instruction.Create(OpCodes.Call, Generic(byref ? "At" : write ? "Store" : "Read", item)));
            }
            Changes++;
        }
    }

    int ExternalSize(TypeReference type)
    {
        if (type is not TypeDefinition && type.MetadataType == MetadataType.ValueType &&
            target.Assemblies.TryGetValue(type.Scope.Name, out var dep) && dep.MainModule.GetType(type.FullName) is { } definition)
            type = definition;
        return Layout(type).bytes;
    }
}
