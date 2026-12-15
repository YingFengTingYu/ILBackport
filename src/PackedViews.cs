using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class Rewriter
{
    // These rules require opt-in to the same synchronous snapshot contract as
    // float projections. A record must have a completely known byte layout.
    bool PackedProjection(MethodDefinition owner, Instruction site, GenericInstanceMethod cast, bool write, bool copy)
    {
        if (cast.Parameters.Count != 1 || cast.Parameters[0].ParameterType is not GenericInstanceType input ||
            input.ElementType.FullName is not ("System.Span`1" or "System.ReadOnlySpan`1") ||
            cast.ReturnType.GetElementType().FullName != input.ElementType.FullName) return false;
        var src = cast.GenericArguments[0];
        bool reverse = cast.Name == "AsBytes";
        if (!reverse && src.MetadataType != MetadataType.Byte) return false;
        var item = reverse ? src : cast.GenericArguments[1];
        bool mutable = input.ElementType.FullName == "System.Span`1";
        if (mutable ? !write : !copy) return false;
        var il = owner.Body.GetILProcessor();
        MethodReference Helper(string name) => module.ImportReference(library.Methods.Single(m => m.Name == name));
        if (!reverse && item.MetadataType == MetadataType.UInt16 && !mutable)
        {
            site.Operand = Helper("ReadWords");
            return true;
        }
        bool words = !reverse && item.MetadataType == MetadataType.UInt16;
        bool ints = reverse && item.MetadataType == MetadataType.Int32;
        var record = item as TypeDefinition;
        var fields = record?.Fields.Where(f => !f.IsStatic).ToArray() ?? [];
        if (!words && !ints && (reverse == mutable || record is not { IsValueType: true, IsSequentialLayout: true, HasGenericParameters: false } ||
            fields.Length is 0 or > 64 || record.ClassSize > 0 && record.ClassSize != fields.Length ||
            fields.Any(f => f.FieldType.MetadataType != MetadataType.Byte || f.IsInitOnly))) return false;
        if (!mutable && (words || ints)) return false;
        var ts = module.TypeSystem;
        var bytes = new GenericInstanceType(input.ElementType);
        bytes.GenericArguments.Add(ts.Byte);
        var values = new GenericInstanceType(input.ElementType);
        values.GenericArguments.Add(item);
        var projected = reverse ? bytes : values;
        if (!mutable)
        {
            site.OpCode = OpCodes.Nop;
            site.Operand = null;
            Transfer(site.Next, "PackedBytes", false);
            return true;
        }
        var source = new VariableDefinition(reverse ? values : bytes);
        var temp = new VariableDefinition(projected);
        owner.Body.Variables.Add(source);
        owner.Body.Variables.Add(temp);
        var use = site.Next;
        site.OpCode = OpCodes.Dup;
        site.Operand = null;
        il.InsertBefore(use, Instruction.Create(OpCodes.Stloc, source));
        Transfer(use, words ? "Words" : "IntBytes", true);
        il.InsertBefore(use, Instruction.Create(OpCodes.Dup));
        il.InsertBefore(use, Instruction.Create(OpCodes.Stloc, temp));
        if (words && use.OpCode.Name.StartsWith("stloc", StringComparison.Ordinal))
        {
            CommitLocalWords(owner, use, source, temp, Helper("CommitWords"));
            return true;
        }
        if (use.OpCode.Code is not (Code.Call or Code.Callvirt) || use.Operand is not MethodReference sink ||
            !sink.HasParameters || sink.Parameters[^1].ParameterType.FullName != projected.FullName ||
            sink.ReturnType.MetadataType != MetadataType.Void || OtherEntry(owner.Body, use))
            throw new InvalidDataException("Expected an immediate packed output consumer in " + owner);
        var next = use.Next;
        il.InsertBefore(next, Instruction.Create(OpCodes.Ldloc, source));
        il.InsertBefore(next, Instruction.Create(OpCodes.Ldloc, temp));
        Transfer(next, words ? "CommitWords" : "CommitInts", false);
        return true;

        void Transfer(Instruction before, string name, bool load)
        {
            if (ints || words)
            {
                il.InsertBefore(before, Instruction.Create(OpCodes.Call, Helper(name)));
                return;
            }
            var transfer = new GenericInstanceMethod(Helper(load ? "PackedValues" : mutable ? "CommitPacked" : "PackedBytes"));
            transfer.GenericArguments.Add(item);
            var action = new GenericInstanceType(transfer.Parameters[^1].ParameterType.GetElementType());
            var method = new MethodDefinition("<Packed>" + record!.Methods.Count,
                MethodAttributes.Static | MethodAttributes.Assembly | MethodAttributes.HideBySig, load ? item : ts.Void);
            record.Methods.Add(method);
            var array = new ArrayType(ts.Byte);
            foreach (var p in load ? new TypeReference[] { array, ts.Int32 } : [item, array, ts.Int32])
            {
                action.GenericArguments.Add(p);
                method.Parameters.Add(new ParameterDefinition(p));
            }
            if (load) action.GenericArguments.Add(item);
            var emit = method.Body.GetILProcessor();
            var result = new VariableDefinition(item);
            if (load) { method.Body.InitLocals = true; method.Body.Variables.Add(result); }
            for (int i = 0; i < fields.Length; i++)
            {
                if (load) emit.Emit(OpCodes.Ldloca, result);
                emit.Emit(load ? OpCodes.Ldarg_0 : OpCodes.Ldarg_1);
                emit.Emit(load ? OpCodes.Ldarg_1 : OpCodes.Ldarg_2);
                emit.Emit(OpCodes.Ldc_I4, i);
                emit.Emit(OpCodes.Add);
                if (load)
                {
                    emit.Emit(OpCodes.Ldelem_U1);
                    emit.Emit(OpCodes.Stfld, fields[i]);
                }
                else
                {
                    emit.Emit(OpCodes.Ldarga, method.Parameters[0]);
                    emit.Emit(OpCodes.Ldfld, fields[i]);
                    emit.Emit(OpCodes.Stelem_I1);
                }
            }
            if (load) emit.Emit(OpCodes.Ldloc, result);
            emit.Emit(OpCodes.Ret);
            var ctor = new MethodReference(".ctor", ts.Void, action) { HasThis = true };
            ctor.Parameters.Add(new ParameterDefinition(ts.Object));
            ctor.Parameters.Add(new ParameterDefinition(ts.IntPtr));
            il.InsertBefore(before, Instruction.Create(OpCodes.Ldc_I4, fields.Length));
            il.InsertBefore(before, Instruction.Create(OpCodes.Ldnull));
            il.InsertBefore(before, Instruction.Create(OpCodes.Ldftn, method));
            il.InsertBefore(before, Instruction.Create(OpCodes.Newobj, ctor));
            il.InsertBefore(before, Instruction.Create(OpCodes.Call, transfer));
        }
    }

    internal static bool OtherEntry(MethodBody body, Instruction use) =>
        body.Instructions.Any(i => i.Operand == use || i.Operand is Instruction[] labels && labels.Contains(use)) ||
        body.ExceptionHandlers.Any(h => h.TryStart == use || h.TryEnd == use || h.HandlerStart == use ||
            h.HandlerEnd == use || h.FilterStart == use);

    // Straight-line synchronous calls, optionally guarded by a forward branch
    // over a call (e.g. endian correction). No returns, backedges, byref locals
    // or stores to another location. Commit on all normal exits of the region.
    static void CommitLocalWords(MethodDefinition m, Instruction save, VariableDefinition source,
        VariableDefinition temp, MethodReference commit)
    {
        InvalidDataException Bad() => new("Unproven packed word projection in " + m);
        if (save.Operand is not VariableDefinition slot || OtherEntry(m.Body, save)) throw Bad();
        var accesses = m.Body.Instructions.Where(i => i.Operand == slot).ToArray();
        if (accesses.Length < 2 || accesses[0] != save ||
            accesses.Skip(1).Any(i => i.OpCode.Code is not (Code.Ldloc or Code.Ldloc_S))) throw Bad();
        var region = new HashSet<Instruction>();
        int depth = 0;
        var cursor = save.Next;
        var branches = new List<Instruction>();
        for (;; cursor = cursor.Next)
        {
            if (cursor == null || !region.Add(cursor)) throw Bad();
            switch (cursor.OpCode.Code)
            {
                case Code.Ldsfld when cursor.Operand is FieldReference { FullName: "System.Boolean System.BitConverter::IsLittleEndian" }:
                case Code.Ldloc or Code.Ldloc_S or >= Code.Ldloc_0 and <= Code.Ldloc_3:
                    depth++; break;
                case Code.Brtrue or Code.Brtrue_S or Code.Brfalse or Code.Brfalse_S:
                    if (--depth != 0 || ((Instruction)cursor.Operand).Offset <= cursor.Offset) throw Bad();
                    branches.Add(cursor);
                    break;
                case Code.Call when cursor.Operand is MethodReference { HasThis: false } call:
                    if (call.Parameters.Count > depth) throw Bad();
                    depth -= call.Parameters.Count;
                    if (call.Name == "op_Implicit" && call.DeclaringType.FullName == slot.VariableType.FullName) depth++;
                    else if (call is not MethodDefinition || call.ReturnType.MetadataType != MetadataType.Void ||
                        !call.Parameters.Any(p => p.ParameterType.FullName == slot.VariableType.FullName)) throw Bad();
                    else if (depth == 0 && region.Contains(accesses[^1])) goto Complete;
                    break;
                default: throw Bad();
            }
        }
    Complete:
        var exit = cursor.Next;
        if (branches.Any(i => i.Operand != exit && !region.Contains((Instruction)i.Operand)) ||
            m.Body.Instructions.Except(region).Any(i => i.Operand is Instruction label && region.Contains(label) ||
                i.Operand is Instruction[] labels && labels.Any(region.Contains)) ||
            m.Body.ExceptionHandlers.Any(h => region.Contains(h.HandlerStart) || region.Contains(h.FilterStart) ||
                region.Contains(h.TryStart) || region.Contains(h.TryEnd) || region.Contains(h.HandlerEnd))) throw Bad();
        var il = m.Body.GetILProcessor();
        var begin = Instruction.Create(OpCodes.Ldloc, source);
        il.InsertBefore(exit, begin);
        il.InsertBefore(exit, Instruction.Create(OpCodes.Ldloc, temp));
        il.InsertBefore(exit, Instruction.Create(OpCodes.Call, commit));
        foreach (var branch in branches.Where(i => i.Operand == exit)) branch.Operand = begin;
    }
}
