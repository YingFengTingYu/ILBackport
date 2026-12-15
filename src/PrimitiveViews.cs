using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class Rewriter
{
    // Explicit producer and consumer scope: external methods accepting Span<T>
    // can require a real T&, which a differently typed array cannot supply.
    public void LowerPrimitiveViews()
    {
        if (profile.ManagedPrimitiveViews.Length == 0) return;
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
    static bool ReadForwarder(GenericInstanceMethod call)
    {
        if (call.GenericArguments.Count != 1 || !Numeric(call.GenericArguments[0]) ||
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
                if (projection.GenericArguments.Count != (bytes ? 1 : 2) || !projection.GenericArguments.All(Numeric) ||
                    call.HasThis || call.Parameters.Count != 1 || call.Parameters[0].ParameterType is not GenericInstanceType span ||
                    span.ElementType.FullName is not ("System.Span`1" or "System.ReadOnlySpan`1") ||
                    span.FullName != span.ElementType.FullName + "<!!0>" ||
                    call.ReturnType.FullName != span.ElementType.FullName + (bytes ? "<System.Byte>" : "<!!1>"))
                    throw Fail(i);
                edits.Add(i, Helper(span.ElementType.FullName == "System.Span`1" ? "Project" : "ProjectReadOnly",
                    projection.GenericArguments[0], bytes ? module.TypeSystem.Byte : projection.GenericArguments[1]));
            }
            else if (call.Name == "get_Item" && call.DeclaringType is GenericInstanceType container &&
                container.ElementType.FullName is "System.Span`1" or "System.ReadOnlySpan`1" && Numeric(container.GenericArguments[0]))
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
            i.OpCode = replacement == null ? OpCodes.Nop : OpCodes.Call;
            i.Operand = replacement;
        }
        Changes += edits.Count;

        // Track one evaluated address by its depth from the top of the IL
        // stack. Other addresses can coexist, e.g. a[i] = a[j] + f(a[k]).
        // No joins, unmanaged calls, ambiguous local definitions or raw refs.
        void Trace(Instruction origin, TypeReference item, bool readOnly)
        {
            var work = new Stack<(Instruction Instruction, int Above)>();
            work.Push((origin.Next, 0));
            while (work.Count != 0)
            {
                var (i, above) = work.Pop();
                for (; ; i = i.Next)
                {
                    if (i == null || OtherEntry(body, i)) throw Fail(i ?? origin);
                    var code = i.OpCode.Code;
                    if (code == Code.Dup)
                    {
                        if (above == 0) work.Push((i.Next, 0));
                        above++;
                        continue;
                    }
                    if (above == 0 && code == Code.Pop) break;
                    if (above == 0 && code is Code.Stloc or Code.Stloc_S or >= Code.Stloc_0 and <= Code.Stloc_3)
                    {
                        var local = body.Variables[LocalIndex(i)];
                        if (local.VariableType is not ByReferenceType byRef || byRef.ElementType.FullName != item.FullName)
                            throw Fail(i);
                        var type = new GenericInstanceType(module.ImportReference(library.NestedTypes.Single(t => t.Name == "Element`1")));
                        type.GenericArguments.Add(item);
                        locals.Add(local, type);
                        foreach (var use in body.Instructions.Where(x => x != i && LocalIndex(x) == local.Index))
                        {
                            if (use.OpCode.Code is not (Code.Ldloc or Code.Ldloc_S or >= Code.Ldloc_0 and <= Code.Ldloc_3))
                                throw Fail(use);
                            work.Push((use.Next, 0));
                        }
                        break;
                    }
                    if (above == 0 && Access(i, item, false)) { edits.Add(i, Helper("LoadElement", item)); break; }
                    if (above == 1 && !readOnly && Access(i, item, true)) { edits.Add(i, Helper("StoreElement", item)); break; }
                    int pop, push;
                    if (code is Code.Call or Code.Callvirt or Code.Newobj && i.Operand is MethodReference targetMethod)
                    {
                        pop = targetMethod.Parameters.Count + (code != Code.Newobj && targetMethod.HasThis ? 1 : 0);
                        push = code == Code.Newobj || CilStack.Unmodified(targetMethod.ReturnType).MetadataType != MetadataType.Void ? 1 : 0;
                    }
                    else
                    {
                        if (i.OpCode.FlowControl != FlowControl.Next || i.OpCode.StackBehaviourPush == StackBehaviour.Varpush) throw Fail(i);
                        pop = CilStack.PopCount(i);
                        push = i.OpCode.StackBehaviourPush == StackBehaviour.Push0 ? 0 : 1;
                    }
                    if (pop < 0 || pop > above) throw Fail(i);
                    above += push - pop;
                }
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
