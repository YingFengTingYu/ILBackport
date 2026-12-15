using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class Rewriter
{
    // Explicit producer and consumer scope: external methods accepting Span<T>
    // can require a real T&, which a differently typed array cannot supply.
    public void LowerPrimitiveViews()
    {
        if (profile.ManagedPrimitiveViews.Length == 0) return;
        BindPackedRecords();
        var pending = profile.ManagedPrimitiveViews.ToHashSet(StringComparer.Ordinal);
        foreach (var method in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
        {
            string key = method.DeclaringType.FullName + "::" + method.Name;
            if (!profile.ManagedPrimitiveViews.Contains(key) && !profile.ManagedPrimitiveViews.Contains(method.FullName))
                continue;
            int before = Changes;
            LowerPrimitiveViews(method);
            if (Changes == before) continue;
            pending.Remove(key);
            pending.Remove(method.FullName);
        }
        if (pending.Count != 0) throw new InvalidDataException("Unmatched ManagedPrimitiveViews: " + string.Join(", ", pending));
    }

    static bool Numeric(TypeReference type) => type.MetadataType is
        MetadataType.SByte or MetadataType.Byte or MetadataType.Int16 or MetadataType.UInt16 or
        MetadataType.Int32 or MetadataType.UInt32 or MetadataType.Int64 or MetadataType.UInt64 or
        MetadataType.Single or MetadataType.Double;

    // A verifiable four-instruction wrapper over the readonly indexer. Do
    // not bypass arbitrary user code, static initialization or virtual calls.
    bool ReadForwarder(GenericInstanceMethod call)
    {
        if (call.GenericArguments.Count != 1 || !ViewElement(call.GenericArguments[0]) ||
            call.ElementMethod is not MethodDefinition { IsStatic: true, HasBody: true } method ||
            method.DeclaringType.HasGenericParameters || method.DeclaringType.Methods.Any(m => m.IsConstructor && m.IsStatic) ||
            method.IsSynchronized || method.Body.HasExceptionHandlers || method.Parameters.Count != 2 ||
            method.GenericParameters.Count != 1 || method.Parameters[0].ParameterType is not GenericInstanceType input ||
            input.ElementType.FullName != "System.ReadOnlySpan`1" || input.GenericArguments[0] != method.GenericParameters[0] ||
            CilStack.Unmodified(method.ReturnType) is not ByReferenceType result || result.ElementType != method.GenericParameters[0] ||
            method.Parameters[1].ParameterType.MetadataType != MetadataType.Int32) return false;
        var ops = method.Body.Instructions;
        return ops.Count == 4 && ops[0].OpCode.Code is Code.Ldarga or Code.Ldarga_S &&
            ops[0].Operand == method.Parameters[0] && ops[1].OpCode.Code == Code.Ldarg_1 &&
            ops[2].OpCode.Code == Code.Call && ops[2].Operand is MethodReference { Name: "get_Item" } getter &&
            getter.DeclaringType.FullName == method.Parameters[0].ParameterType.FullName &&
            ops[3].OpCode.Code == Code.Ret;
    }

    void LowerPrimitiveViews(MethodDefinition method)
    {
        var body = method.Body;
        var edits = new Dictionary<Instruction, MethodReference?>();
        var fields = new Dictionary<Instruction, int>();
        var predecessors = new Dictionary<Instruction, HashSet<Instruction>>();
        var boundaries = new HashSet<Instruction?>();
        foreach (var handler in body.ExceptionHandlers)
            boundaries.UnionWith([handler.FilterStart, handler.TryStart, handler.TryEnd, handler.HandlerStart, handler.HandlerEnd]);
        foreach (var i in body.Instructions)
        {
            if (i.Operand is Instruction target) Edge(i, target);
            if (i.Operand is Instruction[] targets) foreach (var label in targets) Edge(i, label);
            if (i.Next != null && i.OpCode.FlowControl is not (FlowControl.Branch or FlowControl.Return or FlowControl.Throw))
                Edge(i, i.Next);
        }
        void Edge(Instruction from, Instruction to)
        {
            if (!predecessors.TryGetValue(to, out var inputs)) predecessors[to] = inputs = [];
            inputs.Add(from);
        }
        var locals = new Dictionary<VariableDefinition, TypeReference>();
        InvalidDataException Fail(Instruction i) =>
            new($"Unsupported managed primitive view or escaping reference in {method.FullName} at {i}");
        GenericInstanceMethod Helper(string name, params TypeReference[] arguments)
        {
            var call = new GenericInstanceMethod(module.ImportReference(library.Methods.Single(m => m.Name == name)));
            foreach (var arg in arguments) call.GenericArguments.Add(arg);
            return call;
        }
        foreach (var i in body.Instructions)
        {
            if (i.OpCode.Code != Code.Call || i.Operand is not MethodReference call) continue;
            if (call is GenericInstanceMethod projection && call.Name is "AsBytes" or "Cast" &&
                call.DeclaringType.FullName == "System.Runtime.InteropServices.MemoryMarshal")
            {
                bool bytes = call.Name == "AsBytes";
                if (projection.GenericArguments.Count != (bytes ? 1 : 2) || !projection.GenericArguments.All(ViewElement) ||
                    call.HasThis || call.Parameters.Count != 1 || call.Parameters[0].ParameterType is not GenericInstanceType span ||
                    span.ElementType.FullName is not ("System.Span`1" or "System.ReadOnlySpan`1") ||
                    span.FullName != span.ElementType.FullName + "<!!0>" ||
                    call.ReturnType.FullName != span.ElementType.FullName + (bytes ? "<System.Byte>" : "<!!1>"))
                    throw Fail(i);
                edits.Add(i, Helper(span.ElementType.FullName == "System.Span`1" ? "Project" : "ProjectReadOnly",
                    projection.GenericArguments[0], bytes ? module.TypeSystem.Byte : projection.GenericArguments[1]));
            }
            else if (call.Name == "get_Item" && call.DeclaringType is GenericInstanceType container &&
                container.ElementType.FullName is "System.Span`1" or "System.ReadOnlySpan`1" && ViewElement(container.GenericArguments[0]))
            {
                var item = container.GenericArguments[0];
                bool readOnly = container.ElementType.FullName == "System.ReadOnlySpan`1";
                if (!call.HasThis || call.Parameters.Count != 1 || call.Parameters[0].ParameterType.MetadataType != MetadataType.Int32 ||
                    !CilStack.Unmodified(call.ReturnType).IsByReference) throw Fail(i);
                edits.Add(i, Helper(readOnly ? "ReadOnlyElementAt" : "ElementAt", item));
                Trace(i, item, readOnly);
            }
            else if (call is GenericInstanceMethod forward && ReadForwarder(forward))
            {
                var item = forward.GenericArguments[0];
                if (!Access(i.Next, item, false) || OtherEntry(body, i.Next)) throw Fail(i);
                edits.Add(i, Helper("ReadProjected", item));
                edits.Add(i.Next, null);
            }
        }
        foreach (var (variable, type) in locals) variable.VariableType = type;
        foreach (var (i, replacement) in edits)
        {
            if (fields.TryGetValue(i, out int offset))
            {
                i.OpCode = OpCodes.Ldc_I4;
                i.Operand = offset;
                body.GetILProcessor().InsertAfter(i, Instruction.Create(OpCodes.Call, replacement!));
                continue;
            }
            i.OpCode = replacement == null ? OpCodes.Nop : OpCodes.Call;
            i.Operand = replacement;
        }
        Changes += edits.Count;

        // A branch on the RHS may leave the evaluated address live. Every
        // incoming edge at a join must carry this same address at the same
        // depth. An alternate producer, loop or exception boundary is rejected.
        void Trace(Instruction origin, TypeReference item, bool readOnly)
        {
            var roots = new Stack<Instruction>();
            roots.Push(origin);
            while (roots.Count != 0)
            {
                var root = roots.Pop();
                var seen = new Dictionary<Instruction, (int Above, int Inputs)>();
                var paths = new Stack<(Instruction From, Instruction To, int Above)>();
                paths.Push((root, root.Next, 0));
                while (paths.Count != 0)
                {
                    var (from, i, above) = paths.Pop();
                    if (i == null || boundaries.Contains(i)) throw Fail(i ?? from);
                    if (seen.TryGetValue(i, out var previous))
                    {
                        if (previous.Above != above) throw Fail(i);
                        seen[i] = (above, previous.Inputs + 1);
                        continue;
                    }
                    seen.Add(i, (above, 1));
                    var code = i.OpCode.Code;
                    if (code == Code.Dup)
                    {
                        if (above == 0) roots.Push(i);
                        paths.Push((i, i.Next, above + 1));
                        continue;
                    }
                    if (above == 0 && code == Code.Pop) continue;
                    if (above == 0 && code is Code.Stloc or Code.Stloc_S or >= Code.Stloc_0 and <= Code.Stloc_3)
                    {
                        var local = body.Variables[LocalIndex(i)];
                        if (local.VariableType is not ByReferenceType byRef || byRef.ElementType.FullName != item.FullName)
                            throw Fail(i);
                        var type = new GenericInstanceType(module.ImportReference(library.NestedTypes.Single(t => t.Name == "Element`1")));
                        type.GenericArguments.Add(item);
                        if (!locals.TryAdd(local, type)) throw Fail(i);
                        foreach (var use in body.Instructions.Where(x => x != i && LocalIndex(x) == local.Index))
                        {
                            if (use.OpCode.Code is not (Code.Ldloc or Code.Ldloc_S or >= Code.Ldloc_0 and <= Code.Ldloc_3))
                                throw Fail(use);
                            roots.Push(use);
                        }
                        continue;
                    }
                    if (above == 0 && Access(i, item, false))
                    {
                        edits.Add(i, Helper(Numeric(item) ? "LoadElement" : "LoadPackedElement", item));
                        continue;
                    }
                    if (above == 1 && !readOnly && Access(i, item, true))
                    {
                        edits.Add(i, Helper(Numeric(item) ? "StoreElement" : "StorePackedElement", item));
                        continue;
                    }
                    if (above == 0 && !readOnly && code == Code.Initobj && i.Operand == item)
                    {
                        edits.Add(i, Helper("ClearElement", item));
                        continue;
                    }
                    if ((above == 0 && code is Code.Ldfld or Code.Ldflda || above == 1 && !readOnly && code == Code.Stfld) &&
                        item is TypeDefinition record && packedRecords.TryGetValue(record, out var members) &&
                        i.Operand is FieldDefinition field && Array.IndexOf(members, field) is int index && index >= 0)
                    {
                        fields.Add(i, index);
                        edits.Add(i, Helper(code == Code.Ldflda ? "FieldAddress" :
                            code == Code.Ldfld ? "LoadFieldByte" : "StoreFieldByte", item));
                        if (code == Code.Ldflda) Trace(i, module.TypeSystem.Byte, readOnly);
                        continue;
                    }
                    int pop, push;
                    if (code is Code.Call or Code.Callvirt or Code.Newobj && i.Operand is MethodReference targetMethod)
                    {
                        pop = targetMethod.Parameters.Count + (code != Code.Newobj && targetMethod.HasThis ? 1 : 0);
                        push = code == Code.Newobj || CilStack.Unmodified(targetMethod.ReturnType).MetadataType != MetadataType.Void ? 1 : 0;
                    }
                    else
                    {
                        if (i.OpCode.FlowControl is not (FlowControl.Next or FlowControl.Branch or FlowControl.Cond_Branch) ||
                            i.OpCode.StackBehaviourPush == StackBehaviour.Varpush) throw Fail(i);
                        pop = CilStack.PopCount(i);
                        push = i.OpCode.StackBehaviourPush == StackBehaviour.Push0 ? 0 : 1;
                    }
                    if (pop < 0 || pop > above) throw Fail(i);
                    above += push - pop;
                    if (i.OpCode.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch)
                    {
                        if (i.Operand is not Instruction target || target.Offset <= i.Offset || target == i.Next ||
                            code is Code.Leave or Code.Leave_S) throw Fail(i);
                        paths.Push((i, target, above));
                        if (i.OpCode.FlowControl == FlowControl.Branch) continue;
                    }
                    paths.Push((i, i.Next, above));
                }
                foreach (var (step, state) in seen)
                    if (predecessors[step].Count != state.Inputs) throw Fail(step);
            }
        }

        static int LocalIndex(Instruction i) => i.OpCode.Code switch
        {
            >= Code.Stloc_0 and <= Code.Stloc_3 => i.OpCode.Code - Code.Stloc_0,
            >= Code.Ldloc_0 and <= Code.Ldloc_3 => i.OpCode.Code - Code.Ldloc_0,
            _ => (i.Operand as VariableDefinition)?.Index ?? -1
        };

        static bool Access(Instruction i, TypeReference item, bool write)
        {
            if (i.OpCode.Code == (write ? Code.Stobj : Code.Ldobj))
                return i.Operand is TypeReference operand && operand.FullName == item.FullName;
            return (item.MetadataType, write) switch
            {
                (MetadataType.Byte, false) => i.OpCode.Code == Code.Ldind_U1,
                (MetadataType.SByte, false) => i.OpCode.Code == Code.Ldind_I1,
                (MetadataType.Byte or MetadataType.SByte, true) => i.OpCode.Code == Code.Stind_I1,
                (MetadataType.UInt16, false) => i.OpCode.Code == Code.Ldind_U2,
                (MetadataType.Int16, false) => i.OpCode.Code == Code.Ldind_I2,
                (MetadataType.UInt16 or MetadataType.Int16, true) => i.OpCode.Code == Code.Stind_I2,
                (MetadataType.Int32 or MetadataType.UInt32, _) => i.OpCode.Code == (write ? Code.Stind_I4 : Code.Ldind_I4) ||
                    !write && i.OpCode.Code == Code.Ldind_U4,
                (MetadataType.Int64 or MetadataType.UInt64, _) => i.OpCode.Code == (write ? Code.Stind_I8 : Code.Ldind_I8),
                (MetadataType.Single, _) => i.OpCode.Code == (write ? Code.Stind_R4 : Code.Ldind_R4),
                (MetadataType.Double, _) => i.OpCode.Code == (write ? Code.Stind_R8 : Code.Ldind_R8),
                _ => false
            };
        }
    }
}
