using Mono.Cecil;
using Mono.Cecil.Cil;

static partial class InlineArrays
{
    // The profile vouches for synchronous consumption by the named methods
    // and their callees. Check the storage and lifetime independently. Never
    // turn an escaping wrapper into a raw pointer-returning accessor. With
    // LowerSpanReturns the proven call sites still inline, but the actual
    // method is retained for the managed ref + length lowering pass.
    static void LowerNativeBorrows(ModuleDefinition module, Profile profile, MethodDefinition[] helpers,
        Dictionary<TypeDefinition, FieldDefinition[]> buffers, List<string> removed)
    {
        var approved = profile.NativeInlineBorrows.ToHashSet(StringComparer.Ordinal);
        var used = new HashSet<string>();
        var pins = new Dictionary<ParameterDefinition, VariableDefinition>();
        var consumers = module.GetTypes().SelectMany(t => t.Methods).Where(m => approved.Contains(m.FullName)).ToArray();
        foreach (var m in consumers)
        {
            if (!m.HasBody || m.HasGenericParameters || m.Body.HasExceptionHandlers ||
                m.ReturnType.MetadataType is not (MetadataType.Void or MetadataType.Boolean) ||
                m.Body.Instructions.Any(i => i.OpCode.Code is Code.Jmp or Code.Tail or Code.Calli ||
                    i.OpCode.Code is Code.Stfld or Code.Stsfld && i.Operand is FieldReference f &&
                    f.FieldType.GetElementType().FullName is "System.Span`1" or "System.ReadOnlySpan`1"))
                throw new InvalidDataException("Unsupported native consumer " + m.FullName);
            foreach (var i in m.Body.Instructions.ToArray())
            {
                if (i.Operand is not GenericInstanceMethod forward || !helpers.Contains(forward.ElementMethod) ||
                    forward.Name is not ("InlineArrayAsSpan" or "InlineArrayAsReadOnlySpan")) continue;
                if (i.OpCode != OpCodes.Call || forward.GenericArguments[0] is not TypeDefinition owner ||
                    !owner.IsNestedPrivate || !owner.IsSequentialLayout || owner.HasLayoutInfo || owner.HasGenericParameters ||
                    !buffers.TryGetValue(owner, out var fields) || !PlainValue(fields[0].FieldType) ||
                    forward.GenericArguments[1].FullName != fields[0].FieldType.FullName ||
                    Rewriter.Constant(i.Previous) is not int count || count < 0 || count > fields.Length ||
                    HasOtherEntry(m.Body, i) || HasOtherEntry(m.Body, i.Previous))
                    throw new InvalidDataException("Unsupported native intrinsic in " + m.FullName + " at " + i);
                var view = new GenericInstanceType(forward.ReturnType.GetElementType());
                view.GenericArguments.Add(fields[0].FieldType);
                LowerBorrow(m, i.Previous, owner, count, view, pins);
                i.OpCode = OpCodes.Nop;
                i.Operand = null;
                used.Add(m.FullName);
            }
        }
        var sites = module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody)
            .SelectMany(m => m.Body.Instructions.Where(i => i.Operand is MethodReference)
                .Select(i => (Caller: m, Site: i))).ToLookup(s => ((MethodReference)s.Site.Operand).FullName);
        foreach (var (owner, fields) in buffers)
        {
            if (!owner.IsNestedPrivate || owner.HasGenericParameters || owner.HasInterfaces ||
                !owner.IsSequentialLayout || owner.HasLayoutInfo || owner.HasProperties || owner.HasEvents ||
                profile.OmitMembers.ContainsKey(owner.FullName)) continue;
            foreach (var m in owner.Methods.ToArray())
            {
                if (!m.HasBody || m.IsStatic || m.IsVirtual || m.HasParameters || m.HasGenericParameters ||
                    m.Body.Instructions is not [{ OpCode.Code: Code.Ldarg_0 }, var length,
                        { OpCode.Code: Code.Call, Operand: GenericInstanceMethod forward }, { OpCode.Code: Code.Ret }] ||
                    Rewriter.Constant(length) != fields.Length || !helpers.Contains(forward.ElementMethod) ||
                    forward.Name is not ("InlineArrayAsSpan" or "InlineArrayAsReadOnlySpan") ||
                    forward.GenericArguments[0] != owner || forward.GenericArguments[1].FullName != fields[0].FieldType.FullName ||
                    m.ReturnType is not GenericInstanceType result ||
                    result.ElementType.FullName != forward.ReturnType.GetElementType().FullName ||
                    result.GenericArguments[0].FullName != fields[0].FieldType.FullName) continue;
                var calls = sites[m.FullName];
                if (calls.Any(c => !approved.Contains(c.Caller.FullName))) continue;
                foreach (var (caller, site) in calls)
                {
                    if (!PlainValue(fields[0].FieldType) || site.Operand != m || site.OpCode != OpCodes.Call ||
                        HasOtherEntry(caller.Body, site))
                        throw new InvalidDataException("Unsupported native borrow in " + caller.FullName + " of " + m.FullName);
                    LowerBorrow(caller, site, owner, fields.Length, result, pins);
                    used.Add(caller.FullName);
                }
                if (!profile.LowerSpanReturns)
                {
                    removed.Add(m.FullName);
                    owner.Methods.Remove(m);
                }
            }
        }
        if (!approved.SetEquals(used))
            throw new InvalidDataException("Unmatched NativeInlineBorrows: " + string.Join(", ", approved.Except(used)));
    }

    static void LowerBorrow(MethodDefinition caller, Instruction site, TypeDefinition owner, int length,
        GenericInstanceType result, Dictionary<ParameterDefinition, VariableDefinition> pins)
    {
        var body = caller.Body;
        var il = body.GetILProcessor();
        var ts = caller.Module.TypeSystem;
        var address = site.Previous;
        if (address.OpCode.Code == Code.Ldflda && address.Operand is FieldDefinition field &&
            field.FieldType == owner && field.DeclaringType.IsValueType && !HasOtherEntry(body, address))
        {
            // One stable byref argument, possibly pointing into a moving heap
            // object. Pin the field until this activation exits, including loops.
            var arg = address.Previous;
            if (arg.OpCode.Code is Code.Ldloca or Code.Ldloca_S &&
                body.Variables[Local(arg)].VariableType == field.DeclaringType)
            {
                // The enclosing struct is on this frame.
            }
            else Pin(arg, field);
        }
        else if (address.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S) ||
            body.Variables[Local(address)].VariableType != owner)
            throw new InvalidDataException("Expected local or stable byref field in " + caller.FullName);
        var ctor = new MethodReference(".ctor", ts.Void, result) { HasThis = true };
        ctor.Parameters.Add(new ParameterDefinition(new PointerType(ts.Void)));
        ctor.Parameters.Add(new ParameterDefinition(ts.Int32));
        site.OpCode = OpCodes.Conv_U;
        site.Operand = null;
        il.InsertAfter(site, Instruction.Create(OpCodes.Newobj, ctor));
        il.InsertAfter(site, Instruction.Create(OpCodes.Ldc_I4, length));

        void Pin(Instruction arg, FieldDefinition field)
        {
            int index = arg.OpCode.Code is >= Code.Ldarg_0 and <= Code.Ldarg_3
                ? arg.OpCode.Code - Code.Ldarg_0 - (caller.HasThis ? 1 : 0)
                : arg.OpCode.Code is Code.Ldarg or Code.Ldarg_S ? ((ParameterDefinition)arg.Operand).Index : -1;
            if (index < 0 || caller.Parameters[index].ParameterType is not ByReferenceType r ||
                r.ElementType != field.DeclaringType || body.Instructions.Any(i => i.Operand == caller.Parameters[index] &&
                    i.OpCode.Code is not (Code.Ldarg or Code.Ldarg_S)))
                throw new InvalidDataException("Unstable reference for " + site);
            var parameter = caller.Parameters[index];
            arg.OpCode = OpCodes.Ldloc;
            if (pins.TryGetValue(parameter, out var existing))
            {
                arg.Operand = existing;
                return;
            }
            var pin = new VariableDefinition(new PinnedType(r));
            pins.Add(parameter, pin);
            arg.Operand = pin;
            body.Variables.Add(pin);
            var first = body.Instructions[0];
            il.InsertBefore(first, Instruction.Create(OpCodes.Ldarg, parameter));
            il.InsertBefore(first, Instruction.Create(OpCodes.Stloc, pin));
            foreach (var ret in body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToArray())
            {
                ret.OpCode = OpCodes.Ldc_I4_0;
                il.InsertAfter(ret, Instruction.Create(OpCodes.Ret));
                il.InsertAfter(ret, Instruction.Create(OpCodes.Stloc, pin));
                il.InsertAfter(ret, Instruction.Create(OpCodes.Conv_U));
            }
        }
    }
}
