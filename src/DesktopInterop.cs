using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class Rewriter
{
    int LowerInterop(MethodDefinition owner)
    {
        int changed = 0;
        var key = owner.DeclaringType.FullName + "::" + owner.Name;
        var il = owner.Body.GetILProcessor();
        MethodReference Helper(string name) => module.ImportReference(target.Assemblies["ILBackport.Desktop"]
            .MainModule.GetType("ILBackport.Desktop.Transfers").Methods.Single(m => m.Name == name));
        bool commit = false;
        foreach (var i in owner.Body.Instructions.ToArray())
        {
            if (i.OpCode.Code is not (Code.Call or Code.Newobj) || i.Operand is not MethodReference call) continue;
            if (call is GenericInstanceMethod size && call.Name == "SizeOf" &&
                call.DeclaringType.FullName == "System.Runtime.CompilerServices.Unsafe" && !call.HasParameters &&
                size.GenericArguments.Count == 1 && call.ReturnType.MetadataType == MetadataType.Int32)
            {
                i.OpCode = OpCodes.Sizeof;
                i.Operand = size.GenericArguments[0];
            }
            else if (call.FullName == "System.Void System.Buffer::MemoryCopy(System.Void*,System.Void*,System.Int64,System.Int64)")
                i.Operand = Helper("MemoryCopy");
            else if (call.Name == "GetPinnableReference" && call.HasThis && !call.HasParameters &&
                call.DeclaringType is GenericInstanceType span && span.ElementType.FullName == "System.ReadOnlySpan`1")
            {
                var pin = new GenericInstanceMethod(Helper("Pin"));
                pin.GenericArguments.Add(span.GenericArguments[0]);
                i.Operand = pin;
            }
            else if (profile.SnapshotNativeBytes.Contains(key) &&
                call.FullName == "System.Void System.ReadOnlySpan`1<System.Byte>::.ctor(System.Void*,System.Int32)")
            {
                i.Operand = Helper(i.OpCode == OpCodes.Newobj ? "Snapshot" : "InitSnapshot");
                i.OpCode = OpCodes.Call;
            }
            else if (i.OpCode == OpCodes.Newobj &&
                call.FullName == "System.Void System.Span`1<System.Byte>::.ctor(System.Void*,System.Int32)" &&
                i.Next.OpCode == OpCodes.Call && i.Next.Operand is MethodReference copy &&
                copy.FullName == "System.Void System.ReadOnlySpan`1<System.Byte>::CopyTo(System.Span`1<!0>)" &&
                !owner.Body.Instructions.Any(b => b.Operand == i.Next || b.Operand is Instruction[] labels && labels.Contains(i.Next)))
            {
                i.OpCode = OpCodes.Nop;
                i.Operand = null;
                i.Next.Operand = Helper("CopyTo");
            }
            else if (profile.CommitIntBytes.Contains(key) && call is GenericInstanceMethod asBytes &&
                asBytes.Name == "AsBytes" && asBytes.DeclaringType.FullName == "System.Runtime.InteropServices.MemoryMarshal" &&
                asBytes.GenericArguments.Single().MetadataType == MetadataType.Int32 &&
                asBytes.Parameters.Single().ParameterType.GetElementType().FullName == "System.Span`1")
            {
                // A bounded scratch copy is valid only for explicitly selected methods
                // that finish writing before returning and never publish the span.
                if (commit || owner.ReturnType.MetadataType != MetadataType.Void || !owner.Body.InitLocals)
                    throw new InvalidDataException("Unsupported write-back shape: " + owner);
                commit = true;
                var project = Helper("Bytes");
                var dest = new VariableDefinition(project.Parameters[0].ParameterType);
                var temp = new VariableDefinition(project.ReturnType);
                owner.Body.Variables.Add(dest);
                owner.Body.Variables.Add(temp);
                i.OpCode = OpCodes.Dup;
                i.Operand = null;
                il.InsertAfter(i, Instruction.Create(OpCodes.Stloc, temp));
                il.InsertAfter(i, Instruction.Create(OpCodes.Dup));
                il.InsertAfter(i, Instruction.Create(OpCodes.Call, project));
                il.InsertAfter(i, Instruction.Create(OpCodes.Stloc, dest));
                foreach (var ret in owner.Body.Instructions.Where(op => op.OpCode == OpCodes.Ret).ToArray())
                {
                    ret.OpCode = OpCodes.Ldloc;
                    ret.Operand = dest;
                    il.InsertAfter(ret, Instruction.Create(OpCodes.Ret));
                    il.InsertAfter(ret, Instruction.Create(OpCodes.Call, Helper("Commit")));
                    il.InsertAfter(ret, Instruction.Create(OpCodes.Ldloc, temp));
                }
            }
            else continue;
            changed++;
        }
        return changed;
    }
}
