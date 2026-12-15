using Mono.Cecil;
using Mono.Cecil.Cil;

// Preserve value-type copy semantics, including copies nested in other structs.
// An array reference field would incorrectly alias the original after a copy.
static partial class InlineArrays
{
    static FieldDefinition[] Expand(TypeDefinition type, int length)
    {
        var field = type.Fields.Single(f => !f.IsStatic);
        field.IsAssembly = true;
        var fields = new FieldDefinition[length];
        fields[0] = field;
        for (int i = 1; i < length; i++)
        {
            fields[i] = new FieldDefinition("<Element>" + i, FieldAttributes.Assembly, field.FieldType);
            type.Fields.Add(fields[i]);
        }
        return fields;
    }

    // The managed-only path keeps the address on the caller's evaluation
    // stack, including when the target verifier disallows byref returns.
    static void Address(MethodDefinition method, Instruction call, TypeReference actual,
        FieldDefinition[] fields, bool first, TypeReference? importedElement = null)
    {
        FieldReference Ref(FieldDefinition f) => new FieldReference(f.Name, importedElement ?? f.FieldType, actual);
        // A literal subscript needs no dispatch. Only fold if every path into
        // the call executes the same literal (including after a conditional).
        if (first)
        {
            call.OpCode = OpCodes.Ldflda;
            call.Operand = Ref(fields[0]);
            return;
        }
        if (call.Previous is { } literal && Rewriter.Constant(literal) is int index &&
            (uint)index < fields.Length && !HasOtherEntry(method.Body, call))
        {
            literal.OpCode = OpCodes.Nop;
            literal.Operand = null;
            call.OpCode = OpCodes.Ldflda;
            call.Operand = Ref(fields[index]);
            return;
        }
        var il = method.Body.GetILProcessor();
        var next = call.Next;
        var cases = fields.Select(f => Instruction.Create(OpCodes.Ldflda, Ref(f))).ToArray();
        call.OpCode = OpCodes.Switch;
        call.Operand = cases;
        var module = method.Module;
        var error = new TypeReference("System", "IndexOutOfRangeException", module, module.TypeSystem.Object.Scope);
        il.InsertBefore(next, Instruction.Create(OpCodes.Pop));
        il.InsertBefore(next, Instruction.Create(OpCodes.Newobj, new MethodReference(".ctor", module.TypeSystem.Void, error) { HasThis = true }));
        il.InsertBefore(next, Instruction.Create(OpCodes.Throw));
        foreach (var branch in cases)
        {
            il.InsertBefore(next, branch);
            il.InsertBefore(next, Instruction.Create(OpCodes.Br, next));
        }
    }

    static bool HasOtherEntry(MethodBody body, Instruction target) =>
        body.Instructions.Any(i => i.Operand == target || i.Operand is Instruction[] branches && branches.Contains(target)) ||
        body.ExceptionHandlers.Any(h => h.TryStart == target || h.HandlerStart == target || h.FilterStart == target ||
            h.TryEnd == target || h.HandlerEnd == target);

    static int Local(Instruction i) => i.OpCode.Code switch
    {
        >= Code.Stloc_0 and <= Code.Stloc_3 => i.OpCode.Code - Code.Stloc_0,
        >= Code.Ldloc_0 and <= Code.Ldloc_3 => i.OpCode.Code - Code.Ldloc_0,
        _ => (i.Operand as VariableDefinition)?.Index ?? -1
    };

    static bool Temporary(MethodDefinition method, Instruction create, int length)
    {
        var store = create.Next;
        var addr = store?.Next;
        if (store == null || addr == null || !store.OpCode.Name.StartsWith("stloc", StringComparison.Ordinal) ||
            addr.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S) || Local(store) != Local(addr) ||
            Rewriter.Constant(create.Previous) != length) return false;
        // Follow all successors until the next store, including backedges.
        if (HasOtherEntry(method.Body, create.Previous) || HasOtherEntry(method.Body, create) ||
            HasOtherEntry(method.Body, store) || HasOtherEntry(method.Body, addr)) return false;
        var uses = method.Body.Instructions.Where(i => Local(i) == Local(store) && i != store && i != addr).ToArray();
        if (uses.Length == 0) return true;
        if (method.Body.HasExceptionHandlers) return false;
        foreach (var i in uses)
        {
            if (i.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S)) continue;
            if (i.Next.OpCode == OpCodes.Initobj && !HasOtherEntry(method.Body, i.Next)) continue;
            if (i.Previous == null || Local(i.Previous) != Local(store) ||
                !i.Previous.OpCode.Name.StartsWith("stloc", StringComparison.Ordinal) || HasOtherEntry(method.Body, i)) return false;
        }
        var seen = new HashSet<Instruction>();
        var queue = new Queue<Instruction>();
        queue.Enqueue(addr.Next);
        while (queue.TryDequeue(out var i))
        {
            if (!seen.Add(i)) continue;
            if (Local(i) == Local(store))
            {
                if (i.OpCode.Name.StartsWith("stloc", StringComparison.Ordinal) ||
                    i.OpCode.Code is Code.Ldloca or Code.Ldloca_S && i.Next.OpCode == OpCodes.Initobj) continue;
                return false;
            }
            if (i.Operand is Instruction label) queue.Enqueue(label);
            if (i.Operand is Instruction[] labels) foreach (var target in labels) queue.Enqueue(target);
            if (i.OpCode.FlowControl is not (FlowControl.Branch or FlowControl.Return or FlowControl.Throw) &&
                i.Next != null) queue.Enqueue(i.Next);
        }
        return true;
    }

    static bool FoldFill(MethodDefinition method, Instruction create, TypeReference owner, FieldDefinition[] fields)
    {
        if (!Temporary(method, create, fields.Length) || fields[0].FieldType.MetadataType != MetadataType.Byte) return false;
        var addr = create.Next.Next;
        var op = addr.Next;
        int? constant = Rewriter.Constant(op);
        if (constant != null) op = op.Next;
        if (op.OpCode != OpCodes.Call || op.Operand is not MethodReference { HasThis: true } call ||
            call.DeclaringType.FullName != "System.Span`1<System.Byte>" ||
            call.ReturnType.MetadataType != MetadataType.Void || HasOtherEntry(method.Body, op) ||
            HasOtherEntry(method.Body, addr.Next) || (constant == null
                ? call.Name != "Clear" || call.HasParameters
                : call.Name != "Fill" || call.Parameters.Count != 1)) return false;
        for (var i = create.Previous; i != op.Next; i = i.Next) { i.OpCode = OpCodes.Nop; i.Operand = null; }
        var il = method.Body.GetILProcessor();
        foreach (var field in fields)
        {
            il.InsertBefore(op, Instruction.Create(OpCodes.Dup));
            il.InsertBefore(op, Instruction.Create(OpCodes.Ldc_I4, constant ?? 0));
            il.InsertBefore(op, Instruction.Create(OpCodes.Stfld, new FieldReference(field.Name, field.FieldType, owner)));
        }
        op.OpCode = OpCodes.Pop;
        return true;
    }

    static bool FoldIndex(MethodDefinition method, Instruction create, int length, out Instruction call)
    {
        call = create;
        if (!Temporary(method, create, length)) return false;
        var store = create.Next;
        var addr = store.Next;
        int depth = 0;
        for (var i = addr.Next; i != null; i = i.Next)
        {
            // Roslyn also emits cond ? literal : literal directly above the
            // span receiver. Both paths replace one condition with one index.
            // Keep both branches and let Address handle the common get_Item.
            if (depth == 1 && i.OpCode.Code is Code.Brtrue or Code.Brtrue_S or Code.Brfalse or Code.Brfalse_S &&
                i.Next is { } left && Rewriter.Constant(left) != null &&
                left.Next is { OpCode.Code: Code.Br or Code.Br_S } jump &&
                jump.Next is { } right && Rewriter.Constant(right) != null &&
                i.Operand == right && jump.Operand == right.Next &&
                right.Next is { OpCode.Code: Code.Call, Operand: MethodReference { Name: "get_Item" } })
            {
                i = right;
                continue;
            }
            if (i.OpCode.FlowControl is not (FlowControl.Next or FlowControl.Call)) return false;
            if (i.Operand is MethodReference target)
            {
                if (depth == 1 && target.Name == "get_Item" && target.HasThis &&
                    target.DeclaringType.FullName == addrType(method, addr).FullName)
                {
                    call = i;
                    foreach (var old in new[] { create.Previous, create, store, addr })
                    {
                        old.OpCode = OpCodes.Nop;
                        old.Operand = null;
                    }
                    return true;
                }
                depth -= target.Parameters.Count + (target.HasThis && i.OpCode != OpCodes.Newobj ? 1 : 0);
                if (depth < 0) return false;
                if (target.ReturnType.MetadataType != MetadataType.Void || i.OpCode == OpCodes.Newobj) depth++;
            }
            else
            {
                depth -= i.OpCode.StackBehaviourPop switch
                {
                    StackBehaviour.Pop0 => 0,
                    StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
                    StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_popi or StackBehaviour.Popref_popi or StackBehaviour.Popref_pop1 => 2,
                    _ => 10000
                };
                if (depth < 0) return false;
                depth += i.OpCode.StackBehaviourPush switch { StackBehaviour.Push0 => 0, StackBehaviour.Push1_push1 => 2, _ => 1 };
            }
        }
        return false;

        static TypeReference addrType(MethodDefinition m, Instruction i) => m.Body.Variables[Local(i)].VariableType;
    }

    // .NET 10 uses framework-owned InlineArrayN<T> for collection expressions.
    // Emit the same generic layout locally and bind the existing TypeRef to it.
    static void FrameworkBuffers(ModuleDefinition module, Dictionary<TypeDefinition, FieldDefinition[]> buffers)
    {
        foreach (var tr in module.GetTypeReferences().Where(t => t.Namespace == "System.Runtime.CompilerServices" &&
            t.Name.StartsWith("InlineArray", StringComparison.Ordinal) && t.Name.EndsWith("`1", StringComparison.Ordinal)))
        {
            if (!int.TryParse(tr.Name[11..^2], out int n) || n is < 1 or > 128) continue;
            var valueType = new TypeReference("System", "ValueType", module, module.TypeSystem.Object.Scope);
            var local = new TypeDefinition(tr.Namespace, tr.Name, TypeAttributes.NotPublic | TypeAttributes.SequentialLayout | TypeAttributes.Sealed, valueType);
            module.Types.Add(local);
            var parameter = new GenericParameter("T", local);
            local.GenericParameters.Add(parameter);
            local.Fields.Add(new FieldDefinition("Item0", FieldAttributes.Assembly, parameter));
            tr.Scope = module;
            buffers[local] = Expand(local, n);
        }
    }

    internal static MethodReference ArrayConstructor(GenericInstanceType view)
    {
        var ctor = new MethodReference(".ctor", view.Module.TypeSystem.Void, view) { HasThis = true };
        ctor.Parameters.Add(new ParameterDefinition(new ArrayType(view.ElementType.GenericParameters[0])));
        return ctor;
    }

    // CopyTo is a bounded write. Materialize the destination, keeping its
    // existing suffix, perform the checked copy, then commit into the original
    // struct. A call which lets a writable span escape is still rejected.
    static bool FoldCopy(MethodDefinition method, Instruction create, GenericInstanceMethod spec,
        FieldDefinition[] fields)
    {
        var owner = spec.GenericArguments[0];
        var element = spec.GenericArguments[1];
        if (Rewriter.Constant(create.Previous) is not int length || length < 0 || length > fields.Length) return false;
        var next = create.Next;
        // A prefix on a byref source can be shorter than the full inline
        // storage. Allow a snapshot only for an immediate, side-effect-free
        // destination address followed by a checked CopyTo.
        bool prefix = spec.Name == "InlineArrayAsReadOnlySpan" &&
            next.OpCode.Name.StartsWith("stloc", StringComparison.Ordinal) &&
            next.Next.OpCode.Code is Code.Ldloca or Code.Ldloca_S && Local(next) == Local(next.Next) &&
            next.Next.Next.OpCode.Code is >= Code.Ldarg_0 and <= Code.Ldarg_3 or Code.Ldarg or Code.Ldarg_S &&
            next.Next.Next.Next.OpCode.Code == Code.Ldflda && Rewriter.Constant(next.Next.Next.Next.Next) != null &&
            next.Next.Next.Next.Next.Next.Operand is GenericInstanceMethod { Name: "InlineArrayAsSpan" } &&
            next.Next.Next.Next.Next.Next.Next.Operand is MethodReference { Name: "CopyTo", HasThis: true } sink &&
            sink.DeclaringType.GetElementType().FullName == "System.ReadOnlySpan`1" &&
            sink.Parameters.Count == 1 && sink.Parameters[0].ParameterType.GetElementType().FullName == "System.Span`1";
        if (!prefix && length != fields.Length) return false;
        if (prefix) fields = fields[..length];
        bool write = spec.Name == "InlineArrayAsSpan" && next.OpCode == OpCodes.Call &&
            next.Operand is MethodReference { Name: "CopyTo", HasThis: true } copy && copy.Parameters.Count == 1 &&
            copy.DeclaringType.GetElementType().FullName is "System.ReadOnlySpan`1" or "System.Span`1" &&
            copy.Parameters[0].ParameterType.GetElementType().FullName == "System.Span`1";
        bool read = spec.Name == "InlineArrayAsReadOnlySpan" &&
            create.Previous.Previous.OpCode.Code is Code.Ldloca or Code.Ldloca_S &&
            next.OpCode.Code is Code.Call or Code.Callvirt &&
            next.Operand is MethodReference consumer && consumer.Parameters.Count > 0 &&
            consumer.Parameters[^1].ParameterType.GetElementType().FullName == "System.ReadOnlySpan`1" &&
            (consumer.ReturnType.MetadataType == MetadataType.Void ||
             consumer is { Name: "Format" or "Join", DeclaringType.FullName: "System.String", HasThis: false, ReturnType.MetadataType: MetadataType.String });
        if (!read && spec.Name == "InlineArrayAsReadOnlySpan" &&
            create.Previous.Previous.OpCode.Code is Code.Ldloca or Code.Ldloca_S)
        {
            // A trailing bool can be a direct argument or a negated captured field.
            var last = next;
            if (last.OpCode.Code is Code.Ldarg or Code.Ldarg_S or >= Code.Ldarg_0 and <= Code.Ldarg_3) last = last.Next;
            else if (last.OpCode.Code is Code.Ldloc or Code.Ldloc_S or >= Code.Ldloc_0 and <= Code.Ldloc_3 &&
                last.Next?.OpCode == OpCodes.Ldfld && last.Next.Next?.OpCode == OpCodes.Ldc_I4_0 &&
                last.Next.Next.Next?.OpCode == OpCodes.Ceq) last = last.Next.Next.Next.Next;
            read = last != next && last?.OpCode.Code is Code.Call or Code.Callvirt &&
                last.Operand is MethodReference use && use.Parameters.Count >= 2 &&
                use.Parameters[^2].ParameterType.GetElementType().FullName == "System.ReadOnlySpan`1" &&
                use.Parameters[^1].ParameterType.MetadataType == MetadataType.Boolean &&
                use.ReturnType.MetadataType == MetadataType.Boolean;
        }
        if (!write && !read && !prefix) return false;
        var span = new GenericInstanceType(spec.ElementMethod.ReturnType.GetElementType());
        span.GenericArguments.Add(element);
        var addr = new VariableDefinition(new ByReferenceType(owner));
        var data = new VariableDefinition(new ArrayType(element));
        method.Body.Variables.Add(addr);
        method.Body.Variables.Add(data);
        var il = method.Body.GetILProcessor();
        create.Previous.OpCode = OpCodes.Stloc;
        create.Previous.Operand = addr;
        create.OpCode = OpCodes.Ldc_I4;
        create.Operand = fields.Length;
        il.InsertBefore(next, Instruction.Create(OpCodes.Newarr, element));
        il.InsertBefore(next, Instruction.Create(OpCodes.Stloc, data));
        FieldReference Field(int n) => new FieldReference(fields[n].Name, fields[n].FieldType, owner);
        for (int i = 0; i < fields.Length; i++)
        {
            il.InsertBefore(next, Instruction.Create(OpCodes.Ldloc, data));
            il.InsertBefore(next, Instruction.Create(OpCodes.Ldc_I4, i));
            il.InsertBefore(next, Instruction.Create(OpCodes.Ldloc, addr));
            il.InsertBefore(next, Instruction.Create(OpCodes.Ldfld, Field(i)));
            il.InsertBefore(next, Instruction.Create(OpCodes.Stelem_Any, element));
        }
        il.InsertBefore(next, Instruction.Create(OpCodes.Ldloc, data));
        il.InsertBefore(next, Instruction.Create(OpCodes.Newobj, ArrayConstructor(span)));
        if (write)
        {
            var cursor = next;
            void Emit(Instruction i) { il.InsertAfter(cursor, i); cursor = i; }
            for (int i = 0; i < fields.Length; i++)
            {
                Emit(Instruction.Create(OpCodes.Ldloc, addr));
                Emit(Instruction.Create(OpCodes.Ldloc, data));
                Emit(Instruction.Create(OpCodes.Ldc_I4, i));
                Emit(Instruction.Create(OpCodes.Ldelem_Any, element));
                Emit(Instruction.Create(OpCodes.Stfld, Field(i)));
            }
        }
        return true;
    }

    // Opt-in only. The caller guarantees that the returned groups are read
    // as input and that no writes through the cast view have to be observed.
    static void Pack(MethodDefinition method, Instruction call, GenericInstanceMethod cast, FieldDefinition[] fields)
    {
        var destination = cast.GenericArguments[1];
        var source = cast.GenericArguments[0];
        if (fields.Any(f => f.FieldType.FullName != source.FullName) ||
            cast.ElementMethod.ReturnType.GetElementType().FullName != "System.Span`1" ||
            cast.ElementMethod.Parameters[0].ParameterType.GetElementType().FullName != "System.Span`1")
            throw new InvalidDataException("Not a homogeneous span projection: " + cast);
        var view = cast.ElementMethod.ReturnType.GetElementType();
        var input = new GenericInstanceType(view);
        var output = new GenericInstanceType(view);
        input.GenericArguments.Add(source);
        output.GenericArguments.Add(destination);
        var int32 = method.Module.TypeSystem.Int32;
        var get = new MethodReference("get_Item", new ByReferenceType(view.GenericParameters[0]), input) { HasThis = true };
        get.Parameters.Add(new ParameterDefinition(int32));
        var il = method.Body.GetILProcessor();
        var src = new VariableDefinition(input);
        var array = new VariableDefinition(new ArrayType(destination));
        var index = new VariableDefinition(int32);
        foreach (var local in new[] { src, array, index }) method.Body.Variables.Add(local);
        call.OpCode = OpCodes.Stloc;
        call.Operand = src;
        var cursor = call;
        void Emit(Instruction instruction) { il.InsertAfter(cursor, instruction); cursor = instruction; }
        Emit(Instruction.Create(OpCodes.Ldloca, src));
        Emit(Instruction.Create(OpCodes.Call, new MethodReference("get_Length", int32, input) { HasThis = true }));
        Emit(Instruction.Create(OpCodes.Ldc_I4, fields.Length));
        Emit(Instruction.Create(OpCodes.Div));
        Emit(Instruction.Create(OpCodes.Newarr, destination));
        Emit(Instruction.Create(OpCodes.Stloc, array));
        Emit(Instruction.Create(OpCodes.Ldc_I4_0));
        Emit(Instruction.Create(OpCodes.Stloc, index));
        var check = Instruction.Create(OpCodes.Ldloc, index);
        var body = Instruction.Create(OpCodes.Ldloc, array);
        Emit(Instruction.Create(OpCodes.Br, check));
        for (int k = 0; k < fields.Length; k++)
        {
            Emit(k == 0 ? body : Instruction.Create(OpCodes.Ldloc, array));
            Emit(Instruction.Create(OpCodes.Ldloc, index));
            Emit(Instruction.Create(OpCodes.Ldelema, destination));
            Emit(Instruction.Create(OpCodes.Ldloca, src));
            Emit(Instruction.Create(OpCodes.Ldloc, index));
            Emit(Instruction.Create(OpCodes.Ldc_I4, fields.Length));
            Emit(Instruction.Create(OpCodes.Mul));
            Emit(Instruction.Create(OpCodes.Ldc_I4, k));
            Emit(Instruction.Create(OpCodes.Add));
            Emit(Instruction.Create(OpCodes.Call, get));
            Emit(Instruction.Create(OpCodes.Ldobj, source));
            Emit(Instruction.Create(OpCodes.Stfld, fields[k]));
        }
        Emit(Instruction.Create(OpCodes.Ldloc, index));
        Emit(Instruction.Create(OpCodes.Ldc_I4_1));
        Emit(Instruction.Create(OpCodes.Add));
        Emit(Instruction.Create(OpCodes.Stloc, index));
        Emit(check);
        Emit(Instruction.Create(OpCodes.Ldloc, array));
        Emit(Instruction.Create(OpCodes.Ldlen));
        Emit(Instruction.Create(OpCodes.Conv_I4));
        Emit(Instruction.Create(OpCodes.Blt, body));
        Emit(Instruction.Create(OpCodes.Ldloc, array));
        Emit(Instruction.Create(OpCodes.Newobj, ArrayConstructor(output)));
    }

    public static Dictionary<TypeDefinition, string> Lower(ModuleDefinition module, Profile profile, Target target,
        List<string> privateForwarders, Dictionary<string,string> spanReturns, BorrowReport borrows)
    {
        var buffers = new Dictionary<TypeDefinition, FieldDefinition[]>();
        var blocked = new Dictionary<TypeDefinition, string>();
        foreach (var type in module.GetTypes())
        {
            var attr = type.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.InlineArrayAttribute");
            if (attr == null || type.Fields.Count(f => !f.IsStatic) != 1 || !type.IsValueType) continue;
            int length = (int)attr.ConstructorArguments[0].Value;
            if (length is < 1 or > 1024) continue;
            buffers[type] = Expand(type, length);
            type.CustomAttributes.Remove(attr);
        }
        foreach (string name in profile.ExportInlineArrays)
        {
            if (module.GetType(name) is not { IsPublic: true, HasGenericParameters: false, IsSequentialLayout: true } owner ||
                !buffers.TryGetValue(owner, out var fields))
                throw new InvalidDataException("Expected public sequential inline array " + name);
            foreach (var field in fields) field.IsPublic = true;
        }
        FrameworkBuffers(module, buffers);
        ImportViews(module, profile, target);
        var details = module.GetType("<PrivateImplementationDetails>");
        if (profile.NativeInlineBorrows.Length != 0 && details == null)
            throw new InvalidDataException("Missing compiler inline-array helpers");
        var helpers = details?.Methods.Where(m => m.Name.StartsWith("InlineArray", StringComparison.Ordinal)).ToArray() ?? [];
        if (profile.NativeInlineBorrows.Length != 0 || profile.InferNativeInlineBorrows)
            LowerNativeBorrows(module, profile, helpers, buffers, privateForwarders, borrows);
        if (target.AllowUnsafe && profile.Target is "net35" or "netstandard2.0")
            LowerSpanViews(module, target, profile, helpers, buffers, spanReturns);
        if (!target.AllowUnsafe && !profile.Standard && profile.LowerInlineIndexes)
        {
            var edits = PlanSharedLocals(module, target, profile, helpers, buffers);
            LowerOutputPair(module, profile, helpers, buffers);
            foreach (var apply in edits) apply();
        }
        if (!target.AllowUnsafe && !profile.Standard)
            LowerIndexedViews(module, target, profile, helpers, buffers, spanReturns, blocked);
        if (details == null) return blocked;
        if ((!profile.Standard || profile.Target == "netstandard2.0" && profile.InferNativeInlineBorrows) && helpers.Length != 0)
        {
            InlinePrivateWriters(module, profile, helpers, buffers, privateForwarders);
            LowerLocalViews(module, target, helpers, buffers);
        }
        // Some libraries wrap the compiler intrinsic in an instance method.
        // Inline only an explicitly omitted, exact forwarder. Every caller must
        // then pass the same index/copy checks as a direct inline-array use.
        var wrappers = new Dictionary<MethodDefinition, (int Count, GenericInstanceMethod Call)>();
        foreach (var (owner, fields) in buffers)
        {
            if (!profile.OmitMembers.TryGetValue(owner.FullName, out var omit)) continue;
            foreach (var m in owner.Methods.Where(m => m.HasBody && !m.IsStatic && !m.IsVirtual &&
                !m.HasParameters && !m.HasGenericParameters && omit.Contains(m.Name)))
            {
                var body = m.Body.Instructions;
                if (body.Count == 4 && body[0].OpCode == OpCodes.Ldarg_0 &&
                    Rewriter.Constant(body[1]) == fields.Length && body[2].OpCode == OpCodes.Call &&
                    body[2].Operand is GenericInstanceMethod wrapper && helpers.Contains(wrapper.ElementMethod) &&
                    wrapper.Name is "InlineArrayAsSpan" or "InlineArrayAsReadOnlySpan" &&
                    wrapper.GenericArguments[0] == owner && wrapper.GenericArguments[1].FullName == fields[0].FieldType.FullName &&
                    body[3].OpCode == OpCodes.Ret)
                {
                    wrappers.Add(m, (fields.Length, wrapper));
                    if (profile.Target == "net35" && profile.ExportInlineArrays.Contains(owner.FullName))
                        ExportView(m, wrapper, fields);
                }
            }
        }
        if (wrappers.Count != 0)
        foreach (var m in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
        foreach (var i in m.Body.Instructions.ToArray())
        {
            if (i.OpCode != OpCodes.Call || i.Operand is not MethodDefinition def || !wrappers.TryGetValue(def, out var w)) continue;
            i.OpCode = OpCodes.Ldc_I4;
            i.Operand = w.Count;
            m.Body.GetILProcessor().InsertAfter(i, Instruction.Create(OpCodes.Call, w.Call));
        }
        foreach (var type in module.GetTypes())
        foreach (var method in type.Methods.Where(m => m.HasBody))
        foreach (var i in method.Body.Instructions.ToArray())
        {
            if (wrappers.ContainsKey(method) || i.Operand is not GenericInstanceMethod spec) continue;
            if (spec.Name == "Cast" && spec.DeclaringType.FullName == "System.Runtime.InteropServices.MemoryMarshal" &&
                (profile.CopyCasts.Contains(type.FullName + "::" + method.Name) ||
                    profile.InferredViews?.Snapshots.Contains(i) == true) &&
                spec.GenericArguments[1] is TypeDefinition dst && buffers.TryGetValue(dst, out var fields))
            {
                Pack(method, i, spec, fields);
                continue;
            }
            if (!helpers.Contains(spec.ElementMethod)) continue;
            var actual = spec.GenericArguments[0];
            var call = i;
            // The consumer contains its own compiler intrinsic. Resolve only
            // an explicitly exported layout, never arbitrary private fields.
            if (actual.Scope is AssemblyNameReference source && profile.References.Contains(source.Name) &&
                spec.Name is "InlineArrayElementRef" or "InlineArrayFirstElementRef" or
                    "InlineArrayElementRefReadOnly" or "InlineArrayFirstElementRefReadOnly" or
                    "InlineArrayAsSpan" or "InlineArrayAsReadOnlySpan" &&
                target.Assemblies[source.Name].MainModule.GetType(actual.FullName) is
                    { IsPublic: true, IsValueType: true, HasGenericParameters: false, IsSequentialLayout: true } exported)
            {
                var element = spec.GenericArguments[1];
                if (ExportedLayout(exported, element, target, out var exportedFields))
                {
                    if (spec.Name.Contains("Span") && !FoldIndex(method, i, exportedFields.Length, out call))
                    {
                        blocked[type] = "Unsupported exported inline span in " + method.FullName;
                        continue;
                    }
                    Address(method, call, actual, exportedFields, spec.Name.Contains("FirstElement"), element);
                    continue;
                }
            }
            var t = actual.GetElementType() as TypeDefinition ?? module.GetType(actual.GetElementType().FullName);
            if (profile.Target == "netstandard2.1" && t is { IsSequentialLayout: true } &&
                buffers.TryGetValue(t, out var standard) && actual.GetElementType().Scope == module &&
                spec.Name is "InlineArrayAsSpan" or "InlineArrayAsReadOnlySpan" && CompilerView(spec) &&
                i.Previous is { } size && Rewriter.Constant(size) is int length &&
                (uint)length <= standard.Length && !HasOtherEntry(method.Body, i))
            {
                var element = standard[0].FieldType;
                if (element is GenericParameter parameter && actual is GenericInstanceType instance)
                    element = instance.GenericArguments[parameter.Position];
                if (element.FullName != spec.GenericArguments[1].FullName ||
                    element.GetElementType().Scope != spec.GenericArguments[1].GetElementType().Scope)
                    throw new InvalidDataException("Inconsistent inline element in " + method.FullName);
                // Standard 2.1 owns a managed-byref span. Retain the alias to
                // the expanded fields, including across a moving GC.
                var marshal = target.Assemblies["netstandard"].MainModule.GetType("System.Runtime.InteropServices.MemoryMarshal");
                var name = spec.Name == "InlineArrayAsSpan" ? "CreateSpan" : "CreateReadOnlySpan";
                var create = marshal.Methods.Single(m => m.Name == name && m.IsStatic &&
                    m.GenericParameters.Count == 1 && m.Parameters.Count == 2 && m.Parameters[0].ParameterType.IsByReference);
                var span = new GenericInstanceMethod(module.ImportReference(create));
                span.GenericArguments.Add(element);
                size.OpCode = OpCodes.Ldflda;
                size.Operand = actual is GenericInstanceType
                    ? new FieldReference(standard[0].Name, standard[0].FieldType, actual) : standard[0];
                method.Body.GetILProcessor().InsertBefore(i, Instruction.Create(OpCodes.Ldc_I4, length));
                i.Operand = span;
                continue;
            }
            if (t != null && buffers.TryGetValue(t, out var layout) && spec.Name.Contains("Span") && FoldCopy(method, i, spec, layout)) continue;
            if (t != null && spec.Name == "InlineArrayAsSpan" && buffers.TryGetValue(t, out var fill) && FoldFill(method, i, actual, fill)) continue;
            if (t == null || !buffers.TryGetValue(t, out var buffer) ||
                (spec.Name.Contains("Span") && !FoldIndex(method, i, buffer.Length, out call)))
            {
                blocked[type] = "Unsupported " + spec.Name + " in " + method.Name + " IL_" + i.Offset.ToString("X4");
                continue;
            }
            Address(method, call, actual, buffer, spec.Name.Contains("FirstElement"));
        }
        // Any surviving reference was recorded above as an error, so that
        // no output can contain a call to an erased helper.
        foreach (var helper in helpers)
        {
            details.Methods.Remove(helper);
            helper.DeclaringType = details; // Keep diagnostics readable for rejected callers.
        }
        return blocked;
    }
}
