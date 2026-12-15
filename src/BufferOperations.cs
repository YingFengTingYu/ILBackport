using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class Rewriter
{
    // Preserve the set's comparer. Only the string key / character span
    // specialization has a legacy equivalent.
    void LowerStringLookup(MethodDefinition owner)
    {
        const string lookup = "System.Collections.Generic.HashSet`1/AlternateLookup`1<System.String,System.ReadOnlySpan`1<System.Char>>";
        var locals = owner.Body.Variables.Where(v => v.VariableType.FullName == lookup).ToArray();
        if (locals.Length == 0) return;
        var view = library.Module.GetType("ILBackport.StringLookup");
        foreach (var v in locals) v.VariableType = module.ImportReference(view);
        foreach (var i in owner.Body.Instructions)
        {
            if (i.Operand is not MethodReference method) continue;
            if (method is GenericInstanceMethod get && get.Name == "GetAlternateLookup" &&
                get.DeclaringType.FullName == "System.Collections.Generic.HashSet`1<System.String>" &&
                get.GenericArguments[0].FullName == "System.ReadOnlySpan`1<System.Char>")
            {
                i.OpCode = OpCodes.Call;
                i.Operand = module.ImportReference(library.Methods.Single(m => m.Name == "Lookup"));
                Changes++;
            }
            else if (method.DeclaringType.FullName == lookup && method.Name == "Contains")
            {
                i.Operand = module.ImportReference(view.Methods.Single(m => m.Name == "Contains"));
                Changes++;
            }
        }
    }

    // Roslyn emits dup / byte offset / add / value / stind for small
    // primitive initializers. Require contiguous stores and a matching Span.
    static bool PrimitiveBuffer(Instruction alloc, MethodDefinition owner)
    {
        if (alloc.Previous.OpCode != OpCodes.Conv_U || Constant(alloc.Previous.Previous) is not int bytes ||
            bytes <= 0 || bytes > 4096) return false;
        var writes = new List<(Instruction Dup, Instruction Store, Instruction Value)>();
        var cursor = alloc.Next;
        if (cursor?.OpCode == OpCodes.Dup && Constant(cursor.Next) is int fill &&
            Constant(cursor.Next.Next) == bytes && cursor.Next.Next.Next.OpCode == OpCodes.Initblk &&
            Constant(cursor.Next.Next.Next.Next) is int n && n == bytes / 4 && bytes % 4 == 0 &&
            cursor.Next.Next.Next.Next.Next is { OpCode.Code: Code.Newobj, Operand: MethodReference init } create &&
            init.DeclaringType is GenericInstanceType ints && ints.FullName == "System.Span`1<System.Int32>" &&
            init.Parameters.Count == 2 && init.Parameters[0].ParameterType.IsPointer && StraightLine(owner, alloc, create))
        {
            var countLoad = alloc.Previous.Previous;
            countLoad.OpCode = OpCodes.Ldc_I4;
            countLoad.Operand = n;
            alloc.Previous.OpCode = OpCodes.Nop;
            alloc.OpCode = OpCodes.Newarr;
            alloc.Operand = ints.GenericArguments[0];
            for (var i = cursor; i != create; i = i.Next) { i.OpCode = OpCodes.Nop; i.Operand = null; }
            var emit = owner.Body.GetILProcessor();
            for (int index = 0; index < n; index++)
            {
                emit.InsertBefore(create, Instruction.Create(OpCodes.Dup));
                emit.InsertBefore(create, Instruction.Create(OpCodes.Ldc_I4, index));
                emit.InsertBefore(create, Instruction.Create(OpCodes.Ldc_I4, unchecked((byte)fill * 0x01010101)));
                emit.InsertBefore(create, Instruction.Create(OpCodes.Stelem_I4));
            }
            create.Operand = InlineArrays.ArrayConstructor(ints);
            return true;
        }
        int stride = 0;
        while (cursor?.OpCode == OpCodes.Dup)
        {
            var dup = cursor;
            cursor = dup.Next;
            if (writes.Count != 0)
            {
                if (Constant(cursor) == stride * writes.Count && cursor.Next.OpCode == OpCodes.Add)
                    cursor = cursor.Next.Next;
                else if (Constant(cursor) == writes.Count && cursor.Next.OpCode == OpCodes.Conv_I &&
                    Constant(cursor.Next.Next) == stride && cursor.Next.Next.Next.OpCode == OpCodes.Mul &&
                    cursor.Next.Next.Next.Next.OpCode == OpCodes.Add) cursor = cursor.Next.Next.Next.Next.Next;
                else return false;
            }
            var value = cursor;
            // stackalloc char[] { c, span[index + 1] }. Retain the original
            // checked indexer and its evaluation order before the array store.
            if (cursor.OpCode.Code is Code.Ldarga or Code.Ldarga_S &&
                cursor.Operand is ParameterDefinition { ParameterType.FullName: "System.ReadOnlySpan`1<System.Char>" } &&
                cursor.Next.OpCode.Code is Code.Ldarg or Code.Ldarg_S or >= Code.Ldarg_0 and <= Code.Ldarg_3 &&
                Constant(cursor.Next.Next) == 1 && cursor.Next.Next.Next.OpCode == OpCodes.Add &&
                cursor.Next.Next.Next.Next is { OpCode.Code: Code.Call, Operand: MethodReference { Name: "get_Item",
                    DeclaringType.FullName: "System.ReadOnlySpan`1<System.Char>", HasThis: true, Parameters.Count: 1 } } item &&
                item.Next.OpCode.Code == Code.Ldind_U2 && item.Next.Next.OpCode.Code == Code.Stind_I2)
                cursor = item.Next.Next;
            else
            {
                if (cursor.OpCode.Code is not (Code.Ldarg or Code.Ldarg_S or >= Code.Ldarg_0 and <= Code.Ldarg_3 or
                    Code.Ldloc or Code.Ldloc_S or >= Code.Ldloc_0 and <= Code.Ldloc_3 or >= Code.Ldc_I4_M1 and <= Code.Ldc_R8 or
                    Code.Ldsfld)) return false;
                cursor = cursor.Next;
                while (cursor?.OpCode.Code is Code.Ldfld or Code.Ldflda or Code.Nop) cursor = cursor.Next;
                if (cursor?.OpCode == OpCodes.Ldind_U1) cursor = cursor.Next;
                if (cursor?.OpCode == OpCodes.Conv_R4) cursor = cursor.Next;
                if (cursor != null && (Constant(cursor) != null || cursor.OpCode == OpCodes.Ldc_R4) &&
                    cursor.Next.OpCode.Code is Code.Mul or Code.Div) cursor = cursor.Next.Next;
            }
            if (cursor == null || writes.Count != 0 && cursor.OpCode != writes[0].Store.OpCode) return false;
            stride = cursor.OpCode.Code switch
            {
                Code.Stind_I1 => 1, Code.Stind_I2 => 2, Code.Stind_I4 or Code.Stind_R4 => 4,
                Code.Stind_I8 or Code.Stind_R8 => 8, _ => 0
            };
            if (stride == 0) return false;
            writes.Add((dup, cursor, value));
            cursor = cursor.Next;
        }
        if (cursor == null || writes.Count * stride != bytes || Constant(cursor) != writes.Count ||
            cursor.Next is not { OpCode.Code: Code.Newobj, Operand: MethodReference ctor } ||
            ctor.DeclaringType is not GenericInstanceType span || span.ElementType.FullName != "System.Span`1" ||
            ctor.Parameters.Count != 2 || !ctor.Parameters[0].ParameterType.IsPointer) return false;
        var element = span.GenericArguments[0];
        var store = element.MetadataType switch
        {
            MetadataType.Byte or MetadataType.SByte or MetadataType.Boolean => Code.Stind_I1,
            MetadataType.Int16 or MetadataType.UInt16 or MetadataType.Char => Code.Stind_I2,
            MetadataType.Int32 or MetadataType.UInt32 => Code.Stind_I4,
            MetadataType.Int64 or MetadataType.UInt64 => Code.Stind_I8,
            MetadataType.Single => Code.Stind_R4, MetadataType.Double => Code.Stind_R8, _ => Code.Nop
        };
        if (writes[0].Store.OpCode.Code != store || !StraightLine(owner, alloc, cursor.Next)) return false;
        var count = alloc.Previous.Previous;
        count.OpCode = OpCodes.Ldc_I4;
        count.Operand = writes.Count;
        alloc.Previous.OpCode = OpCodes.Nop;
        alloc.OpCode = OpCodes.Newarr;
        alloc.Operand = element;
        var il = owner.Body.GetILProcessor();
        for (int i = 0; i < writes.Count; i++)
        {
            var (dup, write, value) = writes[i];
            if (i == 0) il.InsertAfter(dup, Instruction.Create(OpCodes.Ldc_I4_0));
            else
            {
                dup.Next.OpCode = OpCodes.Ldc_I4;
                dup.Next.Operand = i;
                for (var old = dup.Next.Next; old != value; old = old.Next) { old.OpCode = OpCodes.Nop; old.Operand = null; }
            }
            write.OpCode = OpCodes.Stelem_Any;
            write.Operand = element;
        }
        cursor.OpCode = OpCodes.Nop;
        cursor.Operand = null;
        cursor.Next.Operand = InlineArrays.ArrayConstructor(span);
        return true;
    }

    static bool StraightLine(MethodDefinition m, Instruction alloc, Instruction end)
    {
        var interior = new HashSet<Instruction>();
        for (var p = alloc.Previous; p != end.Next; p = p.Next) interior.Add(p);
        return !m.Body.Instructions.Any(i => i.Operand is Instruction label && interior.Contains(label) ||
                i.Operand is Instruction[] labels && labels.Any(interior.Contains)) &&
            !m.Body.ExceptionHandlers.Any(h => interior.Contains(h.TryStart) || interior.Contains(h.TryEnd) ||
                interior.Contains(h.HandlerStart) || interior.Contains(h.HandlerEnd) || interior.Contains(h.FilterStart));
    }
}
