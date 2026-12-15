using Mono.Cecil;
using Mono.Cecil.Cil;

// A managed byref is safe across GC, but a pointer obtained from it is not.
// Fuse stream calls with pinned runtime helpers. For a scalar converted to
// bytes or a numeric view, pin in the caller after proving bounded consumption.
static class ScopedStreams
{
    static bool IsReadOnlySpan(TypeReference t) => t.GetElementType().FullName == "System.ReadOnlySpan`1";

    // Accept the receiver of a length, copy or comparison only when no
    // operand above it can capture the span on the evaluation stack.
    static bool ReadsOnly(MethodDefinition method)
    {
        if (!method.HasBody || method.IsVirtual || method.Parameters.Count != 1 ||
            method.ReturnType.MetadataType != MetadataType.Boolean || !IsReadOnlySpan(method.Parameters[0].ParameterType) ||
            method.Body.HasExceptionHandlers) return false;
        int index = method.HasThis ? 1 : 0;
        foreach (var use in method.Body.Instructions)
        {
            if (use.OpCode.Code == Code.Jmp) return false;
            if (use.Operand != method.Parameters[0] && use.OpCode.Code != Code.Ldarg_0 + index) continue;
            bool address = use.OpCode.Code is Code.Ldarga or Code.Ldarga_S;
            if (!address && use.OpCode.Code is not (Code.Ldarg or Code.Ldarg_S or Code.Ldarg_0 or Code.Ldarg_1)) return false;
            int depth = 0;
            var p = use.Next;
            for (; p != null; p = p.Next)
            {
                if (method.Body.Instructions.Any(i => i.Operand == p || i.Operand is Instruction[] targets && targets.Contains(p)))
                    return false;
                if (p.OpCode.Code == Code.Ldarg_0 && method.HasThis || Rewriter.Constant(p) != null) { depth++; continue; }
                if (p.OpCode.Code == Code.Ldfld && depth > 0) continue;
                if (p.OpCode.Code != Code.Call || p.Operand is not MethodReference m) return false;
                if (address && IsReadOnlySpan(m.DeclaringType) && m.HasThis &&
                    (depth == 0 && m.Name == "get_Length" || depth == 1 && m.Name == "CopyTo")) break;
                if (!address && depth == 1 && m.Name == "SequenceEqual" &&
                    m.DeclaringType.FullName == "System.MemoryExtensions" && m.Parameters.Count == 2) break;
                if (m.HasThis || m.Parameters.Count > depth || m.ReturnType.MetadataType == MetadataType.Void) return false;
                depth += 1 - m.Parameters.Count;
            }
            if (p == null) return false;
        }
        return true;
    }

    static bool ReadLoop(MethodBody body, Instruction store)
    {
        if (!store.OpCode.Name.StartsWith("stloc", StringComparison.Ordinal)) return false;
        int Slot(Instruction i) => i.OpCode.Code is >= Code.Stloc_0 and <= Code.Stloc_3 ?
            i.OpCode.Code - Code.Stloc_0 : i.OpCode.Code is >= Code.Ldloc_0 and <= Code.Ldloc_3 ?
                i.OpCode.Code - Code.Ldloc_0 : (i.Operand as VariableDefinition)?.Index ?? -1;
        int index = Slot(store);
        if (index < 0 || !IsReadOnlySpan(body.Variables[index].VariableType)) return false;
        foreach (var i in body.Instructions.Where(i => i != store && Slot(i) == index))
        {
            if (i.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S)) return false;
            if (i.Next is { OpCode.Code: Code.Call, Operand: MethodReference { Name: "get_Length" } length } &&
                IsReadOnlySpan(length.DeclaringType)) continue;
            if (i.Next?.OpCode.Code is not (Code.Ldloc or Code.Ldloc_S or >= Code.Ldloc_0 and <= Code.Ldloc_3) ||
                i.Next.Next is not { OpCode.Code: Code.Call, Operand: MethodReference { Name: "get_Item" } item } ||
                !IsReadOnlySpan(item.DeclaringType) || i.Next.Next.Next.OpCode.Code is not (>= Code.Ldind_I1 and <= Code.Ldind_R8))
                return false;
        }
        return true;
    }

    static bool PinScalar(ModuleDefinition module, MethodDefinition method, Instruction site, GenericInstanceMethod factory)
    {
        if (method.ReturnType.MetadataType != MetadataType.Boolean || method.Body.HasExceptionHandlers ||
            site.Previous?.OpCode != OpCodes.Ldc_I4_1 || site.Next is not { OpCode.Code: Code.Call,
                Operand: GenericInstanceMethod { Name: "AsBytes" or "Cast", DeclaringType.FullName: "System.Runtime.InteropServices.MemoryMarshal" } cast } ||
            !IsReadOnlySpan(cast.ReturnType) || cast.GenericArguments[0].FullName != factory.GenericArguments[0].FullName ||
            method.Body.Instructions.Any(i => i.Operand == site || i.Operand == site.Previous || i.Operand is Instruction[] ||
                i.OpCode.Code is Code.Jmp or Code.Tail)) return false;
        var consume = site.Next.Next;
        if (consume is { OpCode.Code: Code.Call, Operand: GenericInstanceMethod { ElementMethod: MethodDefinition pass } } &&
            pass.IsStatic && pass.HasBody && pass.Body.Instructions is [{ OpCode.Code: Code.Ldarg_0 }, { OpCode.Code: Code.Ret }] &&
            pass.Parameters.Count == 1 && IsReadOnlySpan(pass.ReturnType)) consume = consume.Next;
        if (consume == null || method.Body.Instructions.Any(i => i.Operand == site.Next || i.Operand == site.Next.Next ||
            i.Operand == consume)) return false;
        if (!(consume is { OpCode.Code: Code.Call, Operand: MethodDefinition target } && ReadsOnly(target)) &&
            !ReadLoop(method.Body, consume)) return false;

        var element = factory.GenericArguments[0];
        var type = new GenericInstanceType(factory.ReturnType.GetElementType());
        type.GenericArguments.Add(element);
        var ctor = new MethodReference(".ctor", module.TypeSystem.Void, type) { HasThis = true };
        ctor.Parameters.Add(new ParameterDefinition(new PointerType(module.TypeSystem.Void)));
        ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
        var pin = new VariableDefinition(new PinnedType(new ByReferenceType(element)));
        var body = method.Body;
        body.Variables.Add(pin);
        var il = body.GetILProcessor();
        il.InsertBefore(site.Previous, Instruction.Create(OpCodes.Stloc, pin));
        il.InsertBefore(site.Previous, Instruction.Create(OpCodes.Ldloc, pin));
        il.InsertBefore(site.Previous, Instruction.Create(OpCodes.Conv_U));
        site.OpCode = OpCodes.Newobj;
        site.Operand = ctor;
        foreach (var ret in body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToArray())
        {
            ret.OpCode = OpCodes.Ldc_I4_0;
            il.InsertAfter(ret, Instruction.Create(OpCodes.Ret));
            il.InsertAfter(ret, Instruction.Create(OpCodes.Stloc, pin));
            il.InsertAfter(ret, Instruction.Create(OpCodes.Conv_U));
        }
        return true;
    }

    public static string[] Lower(ModuleDefinition module, Target target, Profile profile, Dictionary<string,string> spanReturns)
    {
        if (!target.AllowUnsafe || profile.Target != "net35") return [];
        const string marshal = "System.Runtime.InteropServices.MemoryMarshal";
        const string read = "System.Int32 System.IO.Stream::Read(System.Span`1<System.Byte>)";
        const string write = "System.Void System.IO.Stream::Write(System.ReadOnlySpan`1<System.Byte>)";
        var wrappers = new Dictionary<MethodDefinition,bool>();
        foreach (var t in module.GetTypes().Where(t => !t.HasGenericParameters && !profile.OmitMembers.ContainsKey(t.FullName)))
        foreach (var m in t.Methods)
        {
            if (!m.IsStatic || !m.HasBody || m.GenericParameters.Count != 1 ||
                !((t.IsNotPublic || t.IsNestedPrivate) || m.IsPrivate || m.IsAssembly) ||
                m.Parameters is not [{ ParameterType: ByReferenceType byref }, { ParameterType.MetadataType: MetadataType.Int32 }] ||
                byref.ElementType != m.GenericParameters[0] ||
                m.ReturnType is not GenericInstanceType { ElementType.FullName: "System.ReadOnlySpan`1" } result ||
                result.GenericArguments[0] != m.GenericParameters[0] || m.Body.HasExceptionHandlers ||
                m.Body.Instructions is not [{ OpCode.Code: Code.Ldarg_0 },
                    { OpCode.Code: Code.Call, Operand: GenericInstanceMethod { Name: "AsRef", DeclaringType.FullName: "System.Runtime.CompilerServices.Unsafe" } same },
                    { OpCode.Code: Code.Ldarg_1 },
                    { OpCode.Code: Code.Call, Operand: GenericInstanceMethod { Name: "CreateReadOnlySpan", DeclaringType.FullName: marshal } create },
                    { OpCode.Code: Code.Ret }] ||
                same.GenericArguments[0] != m.GenericParameters[0] || create.GenericArguments[0] != m.GenericParameters[0]) continue;
            wrappers.Add(m, false);
        }
        var library = target.Assemblies["Legacy"].MainModule.GetType("ILBackport.Library");
        var retained = new HashSet<MethodDefinition>();
        foreach (var owner in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
        foreach (var i in owner.Body.Instructions.ToArray())
        {
            if (i.Operand is not MethodReference method) continue;
            var wrapper = method.GetElementMethod() as MethodDefinition;
            bool forward = wrapper != null && wrappers.ContainsKey(wrapper);
            if (!forward && (method.DeclaringType.FullName != marshal ||
                method.Name is not ("CreateSpan" or "CreateReadOnlySpan"))) continue;
            bool mutable = method.Name == "CreateSpan";
            if (!mutable && i.OpCode.Code == Code.Call && method is GenericInstanceMethod factory &&
                PinScalar(module, owner, i, factory))
            {
                if (forward) wrappers[wrapper!] = true;
                continue;
            }
            if (i.OpCode.Code != Code.Call || method is not GenericInstanceMethod { GenericArguments: [{ MetadataType: MetadataType.Byte }] } ||
                i.Previous?.OpCode.OpCodeType == OpCodeType.Prefix ||
                i.Next is not { OpCode.Code: Code.Callvirt, Operand: MethodReference consumer } ||
                consumer.FullName != (mutable ? read : write) ||
                owner.Body.Instructions.Any(b => b.Operand == i.Next || b.Operand is Instruction[] labels && labels.Contains(i.Next)) ||
                owner.Body.ExceptionHandlers.Any(h => h.HandlerStart == i.Next || h.TryStart == i.Next || h.FilterStart == i.Next))
            {
                if (forward) retained.Add(wrapper!);
                continue;
            }
            var helper = library.Methods.SingleOrDefault(m => m.Name == (mutable ? "ReadScoped" : "WriteScoped"));
            if (helper == null)
            {
                if (forward) retained.Add(wrapper!);
                continue;
            }
            i.OpCode = OpCodes.Call;
            i.Operand = module.ImportReference(helper);
            i.Next.OpCode = OpCodes.Nop;
            i.Next.Operand = null;
            if (forward) wrappers[wrapper!] = true;
        }
        var removed = new List<string>();
        foreach (var (method, called) in wrappers)
        {
            if (retained.Contains(method) || !called && !profile.LowerSpanReturns) continue;
            if (profile.LowerSpanReturns)
                InlineArrays.LowerScalarView(method, target, spanReturns);
            else
            {
                removed.Add(method.FullName);
                method.DeclaringType.Methods.Remove(method);
            }
        }
        return removed.ToArray();
    }
}
