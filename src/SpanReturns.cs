using Mono.Cecil;
using Mono.Cecil.Cil;

// CLR 2 has no byref fields. For an explicitly opted-in producer split the
// span across a managed ref return and an out length. A reference travelling
// between stack frames stays a GC root, including across assembly boundaries.
static partial class InlineArrays
{
    const string ReturnMarker = "ILBackport.SpanReturnAttribute";
    const string SpanName = "System.Span`1";
    const string ReadName = "System.ReadOnlySpan`1";

    sealed record SplitView(MethodReference Method, GenericInstanceType Span)
    {
        public TypeReference Element => Span.GenericArguments[0];
        public bool ReadOnly => Span.ElementType.FullName == ReadName;
    }

    static TypeReference RefResult(ModuleDefinition module, TypeReference element, bool readOnly)
    {
        var byref = new ByReferenceType(element);
        if (!readOnly) return byref;
        return new RequiredModifierType(new TypeReference("System.Runtime.InteropServices", "InAttribute",
            module, module.TypeSystem.Object.Scope), byref);
    }

    static ParameterDefinition SplitReturn(MethodDefinition method, Target target, Dictionary<string,string> report)
    {
        string origin = method.FullName;
        var module = method.Module;
        var legacy = target.Assemblies["Legacy"].MainModule;
        var span = (GenericInstanceType)method.ReturnType;
        var view = new SplitView(method, span);
        if (method.IsVirtual || method.HasOverrides || method.HasGenericParameters && method.HasThis ||
            method.DeclaringType.HasGenericParameters || method.IsSpecialName ||
            method.CustomAttributes.Any(a => a.AttributeType.FullName == ReturnMarker) ||
            method.DeclaringType.Methods.Any(m => m.Name == method.Name && m.Parameters.Count == method.Parameters.Count + 1 &&
                m.Parameters[^1].ParameterType.FullName == "System.Int32&" &&
                m.Parameters.SkipLast(1).Select(p => p.ParameterType.FullName).SequenceEqual(method.Parameters.Select(p => p.ParameterType.FullName))))
            throw new InvalidDataException("Ambiguous or virtual span return " + origin);

        CustomAttribute Attribute(string name)
        {
            var type = legacy.GetType(name);
            if (type is not { IsPublic: true }) throw new InvalidDataException("Missing native span runtime type " + name);
            return new CustomAttribute(module.ImportReference(type.Methods.Single(m => m.IsConstructor && !m.IsStatic)));
        }
        var marker = Attribute(ReturnMarker);
        marker.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, origin));
        method.CustomAttributes.Add(marker);
        var size = new ParameterDefinition("viewLength", ParameterAttributes.Out, new ByReferenceType(module.TypeSystem.Int32));
        method.Parameters.Add(size);
        method.ReturnType = RefResult(module, view.Element, view.ReadOnly);
        if (view.ReadOnly)
            method.MethodReturnType.CustomAttributes.Add(Attribute("System.Runtime.CompilerServices.IsReadOnlyAttribute"));
        if (method.HasThis && method.CustomAttributes.Any(a => a.AttributeType.Name == "IsReadOnlyAttribute"))
            method.CustomAttributes.Add(Attribute("System.Runtime.CompilerServices.IsReadOnlyAttribute"));
        report.Add(origin, method.FullName);
        return size;
    }

    public static void LowerScalarView(MethodDefinition method, Target target, Dictionary<string,string> report)
    {
        // ScopedStreams has proved every original call and fused the bounded
        // consumers. Keep the generic ref + runtime length entry point as well.
        var length = SplitReturn(method, target, report);
        var module = method.Module;
        method.Body = new MethodBody(method);
        var il = method.Body.GetILProcessor();
        var valid = Instruction.Create(OpCodes.Ldarg, length);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Bge, valid);
        var error = new TypeReference("System", "ArgumentOutOfRangeException", module, module.TypeSystem.Object.Scope);
        il.Emit(OpCodes.Newobj, new MethodReference(".ctor", module.TypeSystem.Void, error) { HasThis = true });
        il.Emit(OpCodes.Throw);
        il.Append(valid);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Stind_I4);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ret);
    }

    static void LowerInlineGetter(MethodDefinition method, FieldDefinition[] fields, Target target, Dictionary<string,string> report)
    {
        var length = SplitReturn(method, target, report);
        method.Body = new MethodBody(method);
        var il = method.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg, length);
        il.Emit(OpCodes.Ldc_I4, fields.Length);
        il.Emit(OpCodes.Stind_I4);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldflda, fields[0]);
        il.Emit(OpCodes.Ret);
    }

    // Verify the complete transformed signature against the actual dependency.
    // A public member of the same name alone does not declare a view contract.
    static SplitView? ImportedView(MethodReference original, Target target, Profile profile)
    {
        if (original is GenericInstanceMethod || original.HasGenericParameters ||
            original.ReturnType is not GenericInstanceType { GenericArguments.Count: 1 } span ||
            span.ElementType.FullName is not (SpanName or ReadName) ||
            original.DeclaringType is TypeSpecification ||
            original.DeclaringType.Scope is not AssemblyNameReference scope ||
            !profile.References.Contains(scope.Name) ||
            target.Assemblies[scope.Name].MainModule.GetType(original.DeclaringType.FullName) is not { } owner) return null;

        foreach (var m in owner.Methods.Where(m => m.Name == original.Name && m.IsPublic))
        {
            if (!m.CustomAttributes.Any(a => a.AttributeType.FullName == ReturnMarker && a.AttributeType.Scope.Name == "Legacy" &&
                a.ConstructorArguments.Count == 1 && a.ConstructorArguments[0].Value as string == original.FullName)) continue;
            var result = RefResult(original.Module, span.GenericArguments[0], span.ElementType.FullName == ReadName);
            if (m.HasThis != original.HasThis || m.IsVirtual || m.HasGenericParameters ||
                m.ReturnType.FullName != result.FullName || m.Parameters.Count != original.Parameters.Count + 1 ||
                !m.Parameters[^1].IsOut || m.Parameters[^1].ParameterType.FullName != "System.Int32&" ||
                !m.Parameters.SkipLast(1).Select(p => p.ParameterType.FullName).SequenceEqual(original.Parameters.Select(p => p.ParameterType.FullName)))
                throw new InvalidDataException("Inconsistent span return " + m);
            var call = new MethodReference(m.Name, result, original.DeclaringType) { HasThis = m.HasThis };
            foreach (var p in original.Parameters) call.Parameters.Add(new ParameterDefinition(p.ParameterType));
            call.Parameters.Add(new ParameterDefinition(new ByReferenceType(original.Module.TypeSystem.Int32)));
            return new SplitView(call, span);
        }
        return null;
    }

    static IEnumerable<(MethodDefinition Method, GenericInstanceType Result, GenericInstanceMethod Forward, FieldDefinition[] Fields)>
        InlineGetters(Profile profile, MethodDefinition[] helpers, Dictionary<TypeDefinition,FieldDefinition[]> buffers)
    {
        foreach (var (owner, fields) in buffers)
        {
            if (owner.HasGenericParameters || !owner.IsSequentialLayout || owner.HasLayoutInfo ||
                !PlainValue(fields[0].FieldType) || profile.OmitMembers.ContainsKey(owner.FullName)) continue;
            foreach (var m in owner.Methods)
            {
                if (!m.HasBody || m.IsStatic || m.IsVirtual || m.HasParameters || m.HasGenericParameters ||
                    m.Body.HasExceptionHandlers || m.ReturnType is not GenericInstanceType { GenericArguments.Count: 1 } result ||
                    m.Body.Instructions is not [{ OpCode.Code: Code.Ldarg_0 }, var length,
                        { OpCode.Code: Code.Call, Operand: GenericInstanceMethod forward }, { OpCode.Code: Code.Ret }] ||
                    Rewriter.Constant(length) != fields.Length || !helpers.Contains(forward.ElementMethod) ||
                    forward.Name is not ("InlineArrayAsSpan" or "InlineArrayAsReadOnlySpan") ||
                    forward.GenericArguments.Count != 2 || forward.GenericArguments[0] != owner ||
                    forward.GenericArguments[1].FullName != fields[0].FieldType.FullName ||
                    result.ElementType.FullName != (forward.Name == "InlineArrayAsSpan" ? SpanName : ReadName) ||
                    result.ElementType.FullName != forward.ReturnType.GetElementType().FullName ||
                    result.GenericArguments[0].FullName != fields[0].FieldType.FullName) continue;
                if (!CompilerView(forward))
                    throw new InvalidDataException("Unexpected inline array intrinsic in " + m);
                yield return (m, result, forward, fields);
            }
        }
    }

    static void LowerSpanViews(ModuleDefinition module, Target target, Profile profile, MethodDefinition[] helpers,
        Dictionary<TypeDefinition,FieldDefinition[]> buffers, Dictionary<string,string> report)
    {
        if (!profile.LowerSpanReturns && profile.References.Length == 0) return;
        var views = new Dictionary<MethodDefinition, SplitView>();
        if (profile.LowerSpanReturns)
        foreach (var (m, result, _, fields) in InlineGetters(profile, helpers, buffers))
        {
            views.Add(m, new SplitView(m, result));
            LowerInlineGetter(m, fields, target, report);
        }

        var callers = new Dictionary<MethodDefinition,List<(MethodDefinition,Instruction)>>();
        var work = new Queue<(MethodDefinition,Instruction,SplitView)>();
        foreach (var m in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
        foreach (var i in m.Body.Instructions)
        {
            if (i.Operand is not MethodReference call) continue;
            if (call.GetElementMethod() is MethodDefinition local)
            {
                if (!callers.TryGetValue(local, out var sites)) callers.Add(local, sites = []);
                sites.Add((m, i));
                if (views.TryGetValue(local, out var view)) work.Enqueue((m, i, view));
            }
            else if (ImportedView(call, target, profile) is { } imported) work.Enqueue((m, i, imported));
        }
        while (work.TryDequeue(out var item))
        {
            var (caller, site, view) = item;
            if (site.OpCode != OpCodes.Call || site.Previous?.OpCode.OpCodeType == OpCodeType.Prefix ||
                HasOtherEntry(caller.Body, site)) throw BadUse(caller, site);
            if (profile.LowerSpanReturns && CanForward(caller, site, view))
            {
                var next = new SplitView(caller, (GenericInstanceType)caller.ReturnType);
                var length = SplitReturn(caller, target, report);
                site.OpCode = OpCodes.Ldarg;
                site.Operand = length;
                caller.Body.GetILProcessor().InsertAfter(site, Instruction.Create(OpCodes.Call, view.Method));
                if (callers.TryGetValue(caller, out var sites))
                    foreach (var (owner, use) in sites) work.Enqueue((owner, use, next));
                continue;
            }
            ConsumeView(caller, site, view, target);
        }
    }

    static InvalidDataException BadUse(MethodDefinition caller, Instruction site) =>
        new("Unsupported exported inline view in " + caller.FullName + " at " + site);

    // Do not infer that a helper is a pure projection from its name alone.
    static bool CompilerView(GenericInstanceMethod forward)
    {
        if (forward.ElementMethod is not MethodDefinition { HasBody: true, IsStatic: true, GenericParameters.Count: 2 } m ||
            m.Body.HasExceptionHandlers) return false;
        var code = m.Body.Instructions;
        bool read = forward.Name == "InlineArrayAsReadOnlySpan";
        int start = code.Count >= 3 && code[0].OpCode == OpCodes.Ldarg_0 && code[1].OpCode == OpCodes.Ldind_U1 &&
            code[2].OpCode == OpCodes.Pop ? 3 : 0;
        if (code.Count != start + (read ? 6 : 5) || code[start++].OpCode != OpCodes.Ldarg_0) return false;
        bool Match(string signature, params int[] arguments) =>
            code[start++] is { OpCode.Code: Code.Call, Operand: GenericInstanceMethod call } &&
            call.ElementMethod.FullName == signature && !call.HasThis && call.DeclaringType.Scope == m.Module.TypeSystem.Object.Scope &&
            call.GenericArguments.SequenceEqual(arguments.Select(i => m.GenericParameters[i]));
        if (read && !Match("!!0& System.Runtime.CompilerServices.Unsafe::AsRef(!!0&)", 0)) return false;
        return Match("!!1& System.Runtime.CompilerServices.Unsafe::As(!!0&)", 0, 1) &&
            code[start++].OpCode == OpCodes.Ldarg_1 &&
            Match((read ? ReadName : SpanName) + "<!!0> System.Runtime.InteropServices.MemoryMarshal::" +
                (read ? "CreateReadOnlySpan" : "CreateSpan") + "(!!0&,System.Int32)", 1) &&
            code[start].OpCode == OpCodes.Ret;
    }

    // Only a stable byref argument, static storage, an array element or a field
    // rooted in a class argument can outlive this frame. Never infer this from
    // return type alone. In particular ldloca, ldarga and temporary copies fail.
    static bool CanForward(MethodDefinition caller, Instruction site, SplitView view)
    {
        var body = caller.Body;
        if (caller.IsVirtual || caller.IsConstructor || caller.HasGenericParameters || caller.DeclaringType.HasGenericParameters ||
            caller.ReturnType.FullName != view.Span.FullName || body.HasExceptionHandlers ||
            site.Next is not { OpCode.Code: Code.Ret, Next: null } || view.Method.Parameters.Count != (view.Method.HasThis ? 1 : 2))
            return false;
        var expected = view.Method.HasThis ? view.Method.DeclaringType : (view.Method.Parameters[0].ParameterType as ByReferenceType)?.ElementType;
        if (expected == null) return false;
        var first = body.Instructions[0];
        if (first.Next == site && first.OpCode.Code == Code.Ldsflda && first.Operand is FieldReference global)
            return global.FieldType.FullName == expected.FullName;
        int arg = first.OpCode.Code switch
        {
            >= Code.Ldarg_0 and <= Code.Ldarg_3 => first.OpCode.Code - Code.Ldarg_0 - (caller.HasThis ? 1 : 0),
            Code.Ldarg or Code.Ldarg_S => ((ParameterDefinition)first.Operand).Index,
            _ => -2
        };
        if (arg == -2 || arg == -1 && caller.DeclaringType.IsValueType) return false;
        if (arg >= 0 && caller.Parameters[arg].CustomAttributes.Any(a =>
            a.AttributeType.FullName == "System.Runtime.CompilerServices.ScopedRefAttribute")) return false;
        var type = arg == -1 ? caller.DeclaringType : caller.Parameters[arg].ParameterType;
        if (first.Next == site)
            return type is ByReferenceType byref && byref.ElementType.FullName == expected.FullName;
        if (type is ArrayType array && first.Next.Next == site.Previous && SimpleLoad(first.Next) &&
            site.Previous.OpCode.Code == Code.Ldelema)
            return array.ElementType.FullName == expected.FullName;
        if (type.IsValueType || type is TypeSpecification || type.IsGenericParameter) return false;
        for (var i = first.Next; i != site; i = i.Next)
        {
            if (i.OpCode.Code != Code.Ldflda || i.Operand is not FieldReference f ||
                f.DeclaringType.FullName != type.FullName || !f.FieldType.IsValueType) return false;
            type = f.FieldType;
        }
        return type.FullName == expected.FullName;
    }

    // Follow an item address until the final read or write. Do not let a
    // stack-backed element escape through a ref return, pointer, or callee.
    static bool ConsumesItem(MethodBody body, Instruction item, bool readOnly)
        // Discarding a byref still performs the indexer's bounds check.
        => item.Next?.OpCode == OpCodes.Pop && !HasOtherEntry(body, item.Next) ||
           ItemUse(body, item, readOnly) != null;

    static Instruction? ItemUse(MethodBody body, Instruction item, bool readOnly)
    {
        int above = 0;
        for (var i = item.Next; i != null && !HasOtherEntry(body, i); i = i.Next)
        {
            var code = i.OpCode.Code;
            if (above == 0)
            {
                if (code is Code.Ldfld or Code.Ldobj or >= Code.Ldind_I1 and <= Code.Ldind_Ref) return i;
                if (code == Code.Ldflda) continue;
                if (code == Code.Initobj) return readOnly ? null : i;
            }
            if (above == 1 && code is Code.Stfld or Code.Stobj or Code.Stind_I or >= Code.Stind_Ref and <= Code.Stind_R8)
                return readOnly ? null : i;
            if (SimpleLoad(i) || code is Code.Ldc_R4 or Code.Ldc_R8 or Code.Ldc_I8) { above++; continue; }
            if (above > 0 && i.OpCode.Name.StartsWith("conv.", StringComparison.Ordinal)) continue;
            if (above >= 2 && code is Code.Add or Code.Sub or Code.Mul or Code.And or Code.Or or Code.Xor)
            { above--; continue; }
            return null;
        }
        return null;
    }

    // Decompose a local span into two locals. All uses must be recognized
    // before the containing assembly can be emitted. No get-reference, boxing,
    // field storage, arbitrary call, delegate or unmanaged address escape.
    static void ConsumeView(MethodDefinition m, Instruction site, SplitView view, Target target)
    {
        var body = m.Body;
        var il = body.GetILProcessor();
        var ts = m.Module.TypeSystem;
        var runtime = target.Assemblies["Legacy"].MainModule.GetType("ILBackport.NativeBytes");
        GenericInstanceMethod Helper(string name)
        {
            if (runtime?.Methods.SingleOrDefault(x => x.Name == name) is not { } helper)
                throw new InvalidDataException("Missing native span helper " + name);
            var call = new GenericInstanceMethod(m.Module.ImportReference(helper));
            call.GenericArguments.Add(view.Element);
            return call;
        }
        VariableDefinition Size()
        {
            var count = new VariableDefinition(ts.Int32);
            body.Variables.Add(count);
            return count;
        }
        var next = site.Next;
        if (next == null || HasOtherEntry(body, next)) throw BadUse(m, site);
        var size = Size();
        site.OpCode = OpCodes.Ldloca;
        site.Operand = size;
        il.InsertAfter(site, Instruction.Create(OpCodes.Call, view.Method));

        if (!view.ReadOnly && next.OpCode == OpCodes.Call &&
            next.Operand is MethodReference { Name: "CopyTo", HasThis: true,
                DeclaringType: GenericInstanceType from, ReturnType.MetadataType: MetadataType.Void,
                Parameters: [{ ParameterType: GenericInstanceType to }] } &&
            from.ElementType.FullName is SpanName or ReadName && from.GenericArguments[0].FullName == view.Element.FullName &&
            to.ElementType.FullName == SpanName && to.GenericArguments[0] is GenericParameter { Position: 0 })
        {
            il.InsertBefore(next, Instruction.Create(OpCodes.Ldloc, size));
            next.Operand = Helper(from.ElementType.FullName == SpanName ? "CopyIntoView" : "CopyReadOnlyIntoView");
            return;
        }
        if (!view.ReadOnly && site.Previous.OpCode.Code is Code.Ldloca or Code.Ldloca_S &&
            body.Variables[Local(site.Previous)].VariableType == view.Method.DeclaringType &&
            Writer(next, view.Element, out var span) && span!.FullName == view.Span.FullName)
        {
            // Address of a stack local passed immediately to a proven writer.
            var ctor = new MethodReference(".ctor", ts.Void, span) { HasThis = true };
            ctor.Parameters.Add(new ParameterDefinition(new PointerType(ts.Void)));
            ctor.Parameters.Add(new ParameterDefinition(ts.Int32));
            il.InsertBefore(next, Instruction.Create(OpCodes.Conv_U));
            il.InsertBefore(next, Instruction.Create(OpCodes.Ldloc, size));
            il.InsertBefore(next, Instruction.Create(OpCodes.Newobj, ctor));
            return;
        }
        var seen = new HashSet<int>();
        void Store(Instruction store, VariableDefinition length)
        {
            if (!store.OpCode.Name.StartsWith("stloc", StringComparison.Ordinal) || HasOtherEntry(body, store) ||
                !seen.Add(Local(store))) throw BadUse(m, store);
            var slot = body.Variables[Local(store)];
            if (slot.VariableType.FullName != view.Span.FullName) throw BadUse(m, store);
            var uses = body.Instructions.Where(i => i != store && Local(i) == slot.Index).ToArray();
            slot.VariableType = new ByReferenceType(view.Element);
            foreach (var load in uses)
            {
                if (load.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S)) throw BadUse(m, load);
                var op = load.Next;
                int args = 0;
                while (op != null && args < 2 && (SimpleLoad(op) || op.OpCode == OpCodes.Ldc_I4_M1) && !HasOtherEntry(body, op))
                {
                    args++;
                    op = op.Next;
                }
                if (op == null || op.OpCode.Code != Code.Call || HasOtherEntry(body, op) ||
                    op.Operand is not MethodReference { HasThis: true } call ||
                    call.DeclaringType.FullName != view.Span.FullName || args != call.Parameters.Count ||
                    call.Parameters.Any(p => p.ParameterType.MetadataType != MetadataType.Int32)) throw BadUse(m, load);
                load.OpCode = OpCodes.Ldloc;
                if (args == 0 && (call.Name, call.ReturnType.MetadataType) is
                    ("get_Length", MetadataType.Int32) or ("get_IsEmpty", MetadataType.Boolean))
                {
                    load.Operand = length;
                    op.OpCode = call.Name == "get_Length" ? OpCodes.Nop : OpCodes.Ldc_I4_0;
                    op.Operand = null;
                    if (call.Name == "get_IsEmpty") il.InsertAfter(op, Instruction.Create(OpCodes.Ceq));
                    continue;
                }
                il.InsertAfter(load, Instruction.Create(OpCodes.Ldloc, length));
                if (args == 1 && call.Name == "get_Item")
                {
                    if (!ConsumesItem(body, op, view.ReadOnly)) throw BadUse(m, op);
                    op.Operand = Helper("ViewItem");
                    continue;
                }
                if (args is 1 or 2 && call.Name == "Slice" && call.ReturnType.GetElementType().FullName == view.Span.ElementType.FullName)
                {
                    var slice = Size();
                    il.InsertBefore(op, Instruction.Create(OpCodes.Ldloca, slice));
                    op.Operand = Helper(args == 1 ? "ViewTail" : "ViewSlice");
                    Store(op.Next, slice);
                    continue;
                }
                throw BadUse(m, op);
            }
        }
        Store(next, size);
    }
}
