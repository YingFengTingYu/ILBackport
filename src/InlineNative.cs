using Mono.Cecil;
using Mono.Cecil.Cil;

static partial class InlineArrays
{
    public sealed class BorrowReport
    {
        public Dictionary<string, int[]> Sites { get; } = [];
        public Dictionary<string, int[]> CheckedParameters { get; } = [];
        public Dictionary<string, string> ReturnedAliases { get; } = [];
        public int StackSites { get; set; }
        public int PinnedSites { get; set; }
        public int PinLocals { get; set; }
    }

    sealed record BorrowSite(MethodDefinition Caller, Instruction Call, Instruction Length,
        TypeDefinition Owner, int Count, GenericInstanceType View);

    // Collect all borrow sites before changing the IL. Prove the lifetime on
    // the original call graph, including callees shared by multiple borrowers.
    static void LowerNativeBorrows(ModuleDefinition module, Profile profile, MethodDefinition[] helpers,
        Dictionary<TypeDefinition, FieldDefinition[]> buffers, List<string> removed, BorrowReport report)
    {
        var requested = profile.NativeInlineBorrows.ToHashSet(StringComparer.Ordinal);
        var sites = new List<BorrowSite>();
        var accessors = new Dictionary<MethodDefinition, FieldDefinition[]>();
        var retained = new HashSet<MethodDefinition>();
        bool Layout(TypeDefinition owner, FieldDefinition[] fields) =>
            owner.IsNestedPrivate && owner.IsSequentialLayout && !owner.HasLayoutInfo && !owner.HasGenericParameters &&
            !profile.OmitMembers.ContainsKey(owner.FullName) && PlainValue(fields[0].FieldType);

        bool Projection(GenericInstanceMethod call, TypeDefinition owner, FieldDefinition[] fields) =>
            call.Name is "InlineArrayAsSpan" or "InlineArrayAsReadOnlySpan" && helpers.Contains(call.ElementMethod) &&
            call.GenericArguments.Count == 2 && call.GenericArguments[0] == owner &&
            call.GenericArguments[1].FullName == fields[0].FieldType.FullName && CompilerView(call);

        foreach (var (owner, fields) in buffers)
        {
            if (!Layout(owner, fields) || owner.HasInterfaces || owner.HasProperties || owner.HasEvents) continue;
            foreach (var m in owner.Methods)
            {
                if (!m.HasBody || m.IsStatic || m.IsVirtual || m.HasParameters || m.HasGenericParameters || m.Body.HasExceptionHandlers ||
                    m.Body.Instructions is not [{ OpCode.Code: Code.Ldarg_0 }, var length,
                        { OpCode.Code: Code.Call, Operand: GenericInstanceMethod forward }, { OpCode.Code: Code.Ret }] ||
                    Rewriter.Constant(length) != fields.Length || !Projection(forward, owner, fields) ||
                    m.ReturnType is not GenericInstanceType result ||
                    result.ElementType.FullName != forward.ReturnType.GetElementType().FullName ||
                    result.GenericArguments[0].FullName != fields[0].FieldType.FullName) continue;
                accessors.Add(m, fields);
            }
        }

        foreach (var m in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
        {
            bool required = requested.Contains(m.FullName);
            // Returned views belong to the managed ref + length pass. Other
            // return types are fine if the actual value carries no alias.
            bool candidate = (required || profile.InferNativeInlineBorrows) && !m.IsConstructor &&
                !m.HasGenericParameters && !m.Body.HasExceptionHandlers &&
                m.ReturnType.GetElementType().FullName is not (SpanName or ReadName);
            foreach (var i in m.Body.Instructions)
            {
                if (i.Operand is not MethodReference reference) continue;
                BorrowSite site;
                MethodDefinition? getter = null;
                if (reference is MethodDefinition wrapper && accessors.TryGetValue(wrapper, out var layout))
                {
                    getter = wrapper;
                    site = new(m, i, i, wrapper.DeclaringType, layout.Length, (GenericInstanceType)wrapper.ReturnType);
                }
                else if (candidate && reference is GenericInstanceMethod forward &&
                    forward.GenericArguments.Count == 2 && forward.GenericArguments[0] is TypeDefinition owner &&
                    buffers.TryGetValue(owner, out var fields) && Layout(owner, fields) && Projection(forward, owner, fields))
                {
                    if (Rewriter.Constant(i.Previous) is not int count || count < 0 || count > fields.Length)
                        throw new InvalidDataException("Invalid inline length in " + m + " at " + i);
                    var view = new GenericInstanceType(forward.ReturnType.GetElementType());
                    view.GenericArguments.Add(fields[0].FieldType);
                    site = new(m, i, i.Previous, owner, count, view);
                }
                else continue;

                // Direct byref arguments and other receiver shapes remain
                // eligible for managed field/index lowering, never a raw view.
                if (!candidate || i.OpCode != OpCodes.Call ||
                    site.Length.Previous?.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S or Code.Ldflda))
                {
                    if (getter != null) retained.Add(getter);
                    if (required) throw new InvalidDataException("Unsupported native borrow in " + m + " at " + i);
                    continue;
                }
                if (HasOtherEntry(m.Body, i) || HasOtherEntry(m.Body, site.Length))
                    throw new InvalidDataException("Ambiguous borrow entry in " + m + " at " + i);
                sites.Add(site);
            }
        }
        var missing = requested.Except(sites.Select(s => s.Caller.FullName)).ToArray();
        if (missing.Length != 0) throw new InvalidDataException("Unmatched NativeInlineBorrows: " + string.Join(", ", missing));

        new BorrowFlow(profile, report).Verify(sites);
        var pins = new Dictionary<ParameterDefinition, VariableDefinition>();
        foreach (var site in sites)
        {
            var address = site.Length.Previous;
            if (address.OpCode == OpCodes.Ldflda && address.Previous.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S))
                report.PinnedSites++;
            else report.StackSites++;
            LowerBorrow(site.Caller, site.Length, site.Owner, site.Count, site.View, pins);
            if (site.Call == site.Length) continue;
            site.Call.OpCode = OpCodes.Nop;
            site.Call.Operand = null;
        }
        report.PinLocals = pins.Count;
        if (profile.LowerSpanReturns) return;
        foreach (var m in accessors.Keys.Except(retained))
        {
            removed.Add(m.FullName);
            m.DeclaringType.Methods.Remove(m);
        }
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
