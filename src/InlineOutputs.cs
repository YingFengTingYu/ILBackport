using Mono.Cecil;
using Mono.Cecil.Cil;

static partial class InlineArrays
{
    // Two separate fields of one out struct, projected to consecutive
    // temporaries, then passed as the final arguments of one static writer.
    // Copy all values back even on an exceptional exit from the writer.
    static void LowerOutputPair(ModuleDefinition module, Profile profile, MethodDefinition[] helpers,
        Dictionary<TypeDefinition, FieldDefinition[]> buffers)
    {
        var accessors = InlineGetters(profile, helpers, buffers).Where(x => x.Result.ElementType.FullName == SpanName)
            .ToDictionary(x => x.Method);
        foreach (var m in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody && m.IsStatic && Eligible(m)))
        {
            var body = m.Body;
            var code = body.Instructions;
            var calls = code.Where(i => i.OpCode == OpCodes.Call && i.Operand is MethodDefinition d &&
                accessors.ContainsKey(d) && i.Previous?.OpCode == OpCodes.Ldflda &&
                i.Next.OpCode.Name.StartsWith("stloc", StringComparison.Ordinal)).ToArray();
            if (calls.Length != 2 || calls[0].Next.Next.Next?.Next != calls[1]) continue;
            var start = calls[0].Previous.Previous;
            if (start.OpCode.Code is not (>= Code.Ldarg_0 and <= Code.Ldarg_3) ||
                calls[1].Previous.Previous.OpCode != start.OpCode) continue;
            int arg = start.OpCode.Code - Code.Ldarg_0;
            if (arg >= m.Parameters.Count || !m.Parameters[arg].IsOut ||
                m.Parameters[arg].ParameterType is not ByReferenceType { ElementType: TypeDefinition
                    { IsSequentialLayout: true, IsValueType: true, HasGenericParameters: false } parent } ||
                calls[0].Previous.Operand == calls[1].Previous.Operand || calls.Any(i =>
                    i.Previous.Operand is not FieldDefinition f || f.DeclaringType != parent || f.IsInitOnly ||
                    f.FieldType != ((MethodDefinition)i.Operand).DeclaringType)) continue;
            var entry = calls[1].Next.Next;
            var sink = entry;
            int depth = 0;
            for (; sink != null && sink.OpCode != OpCodes.Call; sink = sink.Next)
            {
                if (sink.OpCode.Code == Code.Ldfld && depth > 0 && sink.Operand is FieldDefinition member &&
                    member.DeclaringType == parent && member.FieldType.IsPrimitive) continue;
                if (sink.OpCode.Code is not (>= Code.Ldarg_0 and <= Code.Ldloc_3 or Code.Ldloc or Code.Ldloc_S or
                        Code.Ldloca or Code.Ldloca_S or >= Code.Ldc_I4_M1 and <= Code.Ldc_I4)) break;
                if (sink.OpCode == start.OpCode && sink.Next.OpCode != OpCodes.Ldfld) break;
                depth++;
            }
            if (sink?.OpCode != OpCodes.Call || sink.Operand is not MethodDefinition
                { IsStatic: true, HasBody: true, ReturnType.MetadataType: MetadataType.Void } writer ||
                depth != writer.Parameters.Count || depth < 2 ||
                writer.Parameters.Take(depth - 2).Any(p => p.ParameterType.GetElementType() == parent) ||
                code.Skip(code.IndexOf(start) + 1).Take(code.IndexOf(sink) - code.IndexOf(start))
                    .Any(i => HasOtherEntry(body, i))) continue;
            bool Uses(int n, Instruction load)
            {
                var store = calls[n].Next;
                return Local(store) == Local(load) && load.OpCode.Name.StartsWith("ldloc", StringComparison.Ordinal) &&
                    writer.Parameters[depth - 2 + n].ParameterType.FullName == ((MethodReference)calls[n].Operand).ReturnType.FullName &&
                    code.Count(i => Local(i) == Local(store)) == 2;
            }
            if (!Uses(0, sink.Previous.Previous) || !Uses(1, sink.Previous)) continue;
            var sites = calls.Select(i =>
            {
                var a = accessors[(MethodDefinition)i.Operand];
                return new BorrowSite(m, i, i, a.Method.DeclaringType, a.Fields.Length, a.Result);
            }).ToArray();
            new BorrowFlow(profile, new BorrowReport()).Verify(sites);
            var il = body.GetILProcessor();
            var exit = sink.Next;
            var cleanup = Instruction.Create(OpCodes.Nop);
            il.InsertBefore(exit, Instruction.Create(OpCodes.Leave, exit));
            il.InsertBefore(exit, cleanup);
            foreach (var site in sites)
            {
                var fields = buffers[site.Owner];
                var array = new VariableDefinition(new ArrayType(fields[0].FieldType));
                var addr = new VariableDefinition(new ByReferenceType(site.Owner));
                body.Variables.Add(array);
                body.Variables.Add(addr);
                site.Call.OpCode = OpCodes.Stloc;
                site.Call.Operand = addr;
                var next = site.Call.Next;
                il.InsertBefore(next, Instruction.Create(OpCodes.Ldc_I4, fields.Length));
                il.InsertBefore(next, Instruction.Create(OpCodes.Newarr, fields[0].FieldType));
                il.InsertBefore(next, Instruction.Create(OpCodes.Stloc, array));
                for (int n = 0; n < fields.Length; n++)
                {
                    il.InsertBefore(next, Instruction.Create(OpCodes.Ldloc, array));
                    il.InsertBefore(next, Instruction.Create(OpCodes.Ldc_I4, n));
                    il.InsertBefore(next, Instruction.Create(OpCodes.Ldloc, addr));
                    il.InsertBefore(next, Instruction.Create(OpCodes.Ldfld, fields[n]));
                    il.InsertBefore(next, Instruction.Create(OpCodes.Stelem_Any, fields[n].FieldType));
                    il.InsertBefore(exit, Instruction.Create(OpCodes.Ldloc, addr));
                    il.InsertBefore(exit, Instruction.Create(OpCodes.Ldloc, array));
                    il.InsertBefore(exit, Instruction.Create(OpCodes.Ldc_I4, n));
                    il.InsertBefore(exit, Instruction.Create(OpCodes.Ldelem_Any, fields[n].FieldType));
                    il.InsertBefore(exit, Instruction.Create(OpCodes.Stfld, fields[n]));
                }
                il.InsertBefore(next, Instruction.Create(OpCodes.Ldloc, array));
                il.InsertBefore(next, Instruction.Create(OpCodes.Newobj, ArrayConstructor(site.View)));
            }
            il.InsertBefore(exit, Instruction.Create(OpCodes.Endfinally));
            body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
            {
                TryStart = entry, TryEnd = cleanup, HandlerStart = cleanup, HandlerEnd = exit
            });
        }
    }
}
