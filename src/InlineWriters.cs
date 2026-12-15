using Mono.Cecil;
using Mono.Cecil.Cil;

static partial class InlineArrays
{
    // A synchronous writer can borrow a local only if every use of the span
    // ends in an element store. A void return alone says nothing about escapes.
    static bool PlainValue(TypeReference t, int depth = 0) =>
        t.IsPrimitive && t.MetadataType is not (MetadataType.IntPtr or MetadataType.UIntPtr) ||
        depth < 4 && t is TypeDefinition { IsValueType: true, IsSequentialLayout: true, HasGenericParameters: false } v &&
        v.Fields.Where(f => !f.IsStatic).All(f => PlainValue(f.FieldType, depth + 1));

    static bool Writer(Instruction invoke, TypeReference element, out GenericInstanceType? view)
    {
        view = null;
        if (invoke.OpCode.Code != Code.Call || invoke.Operand is not MethodDefinition
            { IsStatic: true, HasBody: true, HasGenericParameters: false, HasParameters: true } method ||
            method.ReturnType.MetadataType != MetadataType.Void || method.Body.HasExceptionHandlers ||
            method.CallingConvention == MethodCallingConvention.VarArg ||
            method.Parameters[^1].ParameterType is not GenericInstanceType span ||
            span.ElementType.FullName != "System.Span`1" || span.GenericArguments[0].FullName != element.FullName ||
            !method.Parameters.SkipLast(1).All(p => PlainValue(p.ParameterType))) return false;
        var body = method.Body;
        int writes = 0;
        foreach (var use in body.Instructions)
        {
            if (use.OpCode.Code is Code.Jmp or Code.Arglist) return false;
            if (use.OpCode.Code is >= Code.Ldarg_0 and <= Code.Ldarg_3 &&
                use.OpCode.Code - Code.Ldarg_0 == method.Parameters.Count - 1) return false;
            if (use.Operand != method.Parameters[^1]) continue;
            if (use.OpCode.Code is not (Code.Ldarga or Code.Ldarga_S) || !SimpleLoad(use.Next) ||
                use.Next.Next is not { OpCode.Code: Code.Call, Operand: MethodReference { Name: "get_Item" } get } ||
                get.DeclaringType.FullName != span.FullName || HasOtherEntry(body, use.Next) ||
                HasOtherEntry(body, use.Next.Next)) return false;
            int depth = 0;
            var p = use.Next.Next.Next;
            for (; p != null && !HasOtherEntry(body, p); p = p.Next)
            {
                if (depth == 1 && (p.OpCode.Code == Code.Stobj && p.Operand is TypeReference value && value.FullName == element.FullName ||
                    p.OpCode.Code == Code.Stind_I4 && element.MetadataType == MetadataType.Int32 ||
                    p.OpCode.Code == Code.Stind_I1 && element.MetadataType == MetadataType.Byte)) break;
                if (SimpleLoad(p)) { depth++; continue; }
                if (p.OpCode.Code is Code.Call or Code.Newobj && p.Operand is MethodReference make &&
                    (p.OpCode.Code == Code.Newobj || !make.HasThis && PlainValue(make.ReturnType)) &&
                    make.Parameters.Count <= depth && make.Parameters.All(a => PlainValue(a.ParameterType)))
                { depth += 1 - make.Parameters.Count; continue; }
                return false;
            }
            if (p == null || HasOtherEntry(body, p)) return false;
            writes++;
        }
        if (writes == 0) return false;
        view = span;
        return true;
    }

    // Inline only private nested implementation details. Keep every externally
    // visible wrapper, address-taken method and unknown caller for diagnostics.
    static void InlinePrivateWriters(ModuleDefinition module, Profile profile, MethodDefinition[] helpers,
        Dictionary<TypeDefinition, FieldDefinition[]> buffers, List<string> removed)
    {
        var calls = module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody)
            .SelectMany(m => m.Body.Instructions.Where(i => i.Operand is MethodReference)
                .Select(i => (Method: m, Site: i))).ToLookup(c => ((MethodReference)c.Site.Operand).FullName);
        foreach (var (owner, fields) in buffers)
        {
            if (!owner.IsNestedPrivate || owner.HasGenericParameters || owner.HasInterfaces ||
                !owner.IsSequentialLayout || owner.HasLayoutInfo || owner.HasProperties || owner.HasEvents ||
                owner.Methods.Count == 0 || fields.Length > 32 || profile.OmitMembers.ContainsKey(owner.FullName) ||
                !PlainValue(fields[0].FieldType)) continue;
            var sites = new List<(MethodDefinition Method, Instruction Site, GenericInstanceMethod Forward)>();
            bool Match(MethodDefinition method)
            {
                if (!method.HasBody || method.IsStatic || method.IsVirtual || method.HasParameters || method.HasGenericParameters ||
                    method.Body.Instructions is not [{ OpCode.Code: Code.Ldarg_0 }, var length,
                        { OpCode.Code: Code.Call, Operand: GenericInstanceMethod forward }, { OpCode.Code: Code.Ret }] ||
                    Rewriter.Constant(length) != fields.Length || !helpers.Contains(forward.ElementMethod) ||
                    forward.Name is not ("InlineArrayAsSpan" or "InlineArrayAsReadOnlySpan") ||
                    forward.GenericArguments[0] != owner || forward.GenericArguments[1].FullName != fields[0].FieldType.FullName)
                    return false;
                foreach (var (caller, site) in calls[method.FullName])
                {
                    if (forward.Name != "InlineArrayAsSpan" || site.OpCode != OpCodes.Call || site.Operand != method ||
                        !Eligible(caller) || site.Previous.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S) ||
                        caller.Body.Variables[Local(site.Previous)].VariableType != owner ||
                        HasOtherEntry(caller.Body, site) || HasOtherEntry(caller.Body, site.Next) ||
                        !Writer(site.Next, fields[0].FieldType, out var span) || span!.FullName != method.ReturnType.FullName)
                        return false;
                    sites.Add((caller, site, forward));
                }
                return true;
            }
            if (!owner.Methods.All(Match) || sites.Count == 0) continue;
            foreach (var (caller, site, forward) in sites)
            {
                caller.Body.GetILProcessor().InsertBefore(site, Instruction.Create(OpCodes.Ldc_I4, fields.Length));
                site.Operand = forward;
            }
            removed.AddRange(owner.Methods.Select(m => m.FullName));
            owner.Methods.Clear();
        }
    }

    // Only the private array is borrowed. Copy the value back before the next
    // instruction. The caller has no catch/filter/finally observing a partial
    // result if the writer throws. No other writer parameter can alias this local.
    static void BorrowForWriter(MethodBody body, Instruction local, Instruction invoke,
        FieldDefinition[] fields, VariableDefinition slot, GenericInstanceMethod rent)
    {
        var il = body.GetILProcessor();
        var source = body.Variables[Local(local)];
        var element = fields[0].FieldType;
        local.Operand = slot;
        local.OpCode = OpCodes.Ldloca;
        var cursor = local;
        void Emit(Instruction i) { il.InsertAfter(cursor, i); cursor = i; }
        Emit(Instruction.Create(OpCodes.Ldc_I4, fields.Length));
        Emit(Instruction.Create(OpCodes.Call, rent));
        for (int i = 0; i < fields.Length; i++)
        {
            Emit(Instruction.Create(OpCodes.Ldloc, slot));
            Emit(Instruction.Create(OpCodes.Ldc_I4, i));
            Emit(Instruction.Create(OpCodes.Ldloca, source));
            Emit(Instruction.Create(OpCodes.Ldfld, fields[i]));
            Emit(Instruction.Create(OpCodes.Stelem_Any, element));
        }
        Emit(Instruction.Create(OpCodes.Ldloc, slot));
        Emit(Instruction.Create(OpCodes.Ldc_I4_0));
        cursor = invoke;
        for (int i = 0; i < fields.Length; i++)
        {
            Emit(Instruction.Create(OpCodes.Ldloca, source));
            Emit(Instruction.Create(OpCodes.Ldloc, slot));
            Emit(Instruction.Create(OpCodes.Ldc_I4, i));
            Emit(Instruction.Create(OpCodes.Ldelem_Any, element));
            Emit(Instruction.Create(OpCodes.Stfld, fields[i]));
        }
    }
}
