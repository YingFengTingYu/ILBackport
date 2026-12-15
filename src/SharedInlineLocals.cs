using Mono.Cecil;
using Mono.Cecil.Cil;

static partial class InlineArrays
{
    // Multiple projections of one local must see each other's mutations. The
    // struct itself may never be copied, returned, boxed or passed by ref. Run
    // the interprocedural borrow proof on the original IL before renting.
    static List<Action> PlanSharedLocals(ModuleDefinition module, Target target, Profile profile,
        MethodDefinition[] helpers, Dictionary<TypeDefinition, FieldDefinition[]> buffers)
    {
        var accessors = InlineGetters(profile, helpers, buffers).ToDictionary(x => x.Method);
        var lib = target.Assemblies["Legacy"].MainModule.GetType("ILBackport.Library");
        var pending = new List<Action>();
        foreach (var m in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody && Eligible(m)))
        {
            var body = m.Body;
            if (!body.Instructions.Any(i => i.Operand is MethodDefinition d && accessors.ContainsKey(d))) continue;
            var sites = new List<BorrowSite>();
            var buffersBySlot = new Dictionary<VariableDefinition, (TypeReference Element, int Length, Instruction[] Uses)>();
            foreach (var slot in body.Variables)
            {
                if (slot.VariableType is not TypeDefinition { IsNestedPrivate: true } owner ||
                    !buffers.TryGetValue(owner, out var fields)) continue;
                var element = fields[0].FieldType;
                var uses = body.Instructions.Where(i => Local(i) == slot.Index).ToArray();
                if (!uses.Any(i => i.Next?.Operand is MethodDefinition d && accessors.ContainsKey(d))) continue;
                var group = new List<BorrowSite>();
                bool Accept(Instruction load)
                {
                    if (load.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S) || HasOtherEntry(body, load.Next)) return false;
                    var op = load.Next;
                    if (op.OpCode == OpCodes.Initobj && op.Operand == owner) return true;
                    if (op.OpCode == OpCodes.Call && op.Operand is MethodDefinition d &&
                        d.DeclaringType == owner && accessors.TryGetValue(d, out var getter))
                    {
                        group.Add(new(m, op, op, owner, fields.Length, getter.Result));
                        return true;
                    }
                    if (Rewriter.Constant(op).HasValue && !HasOtherEntry(body, op.Next)) op = op.Next;
                    if (op.OpCode != OpCodes.Call || op.Operand is not GenericInstanceMethod spec ||
                        !helpers.Contains(spec.ElementMethod) || spec.GenericArguments.Count != 2 ||
                        spec.GenericArguments[0] != owner || spec.GenericArguments[1].FullName != element.FullName) return false;
                    if (spec.Name is "InlineArrayAsSpan" or "InlineArrayAsReadOnlySpan")
                    {
                        if (!CompilerView(spec) || Rewriter.Constant(op.Previous) != fields.Length) return false;
                        var view = new GenericInstanceType(spec.ReturnType.GetElementType());
                        view.GenericArguments.Add(element);
                        group.Add(new(m, op, op.Previous, owner, fields.Length, view));
                        return true;
                    }
                    if (spec.ReturnType is not ByReferenceType ||
                        !(spec.Name is "InlineArrayFirstElementRef" or "InlineArrayFirstElementRefReadOnly" && op == load.Next ||
                        spec.Name is "InlineArrayElementRef" or "InlineArrayElementRefReadOnly" &&
                        Rewriter.Constant(op.Previous) is int index && (uint)index < fields.Length)) return false;
                    group.Add(new(m, op, load.Next, owner, fields.Length, null!));
                    return true;
                }
                if (!uses.All(Accept) || group.Count == 0) continue;
                buffersBySlot.Add(slot, (element, fields.Length, uses));
                sites.AddRange(group);
            }
            if (sites.Count == 0) continue;
            try { new BorrowFlow(profile, new BorrowReport()).Verify(sites); }
            catch (InvalidDataException) { continue; } // Leave to the field passes or strict rejection.
            pending.Add(Rewrite);
            void Rewrite()
            {
                var rentals = new List<(VariableDefinition Slot, GenericInstanceMethod Release)>();
                var il = body.GetILProcessor();
                var entry = body.Instructions[0];
                foreach (var (slot, (element, length, uses)) in buffersBySlot)
                {
                    GenericInstanceMethod Bind(string name)
                    {
                        var result = new GenericInstanceMethod(module.ImportReference(lib.Methods.Single(m => m.Name == name)));
                        result.GenericArguments.Add(element);
                        return result;
                    }
                    slot.VariableType = new ArrayType(element);
                    rentals.Add((slot, Bind("ReturnInline")));
                    il.InsertBefore(entry, Instruction.Create(OpCodes.Ldloca, slot));
                    il.InsertBefore(entry, Instruction.Create(OpCodes.Ldc_I4, length));
                    il.InsertBefore(entry, Instruction.Create(OpCodes.Call, Bind("RentInline")));
                    foreach (var use in uses)
                    {
                        use.OpCode = OpCodes.Ldloc;
                        if (use.Next.OpCode != OpCodes.Initobj) continue;
                        use.Next.OpCode = OpCodes.Call;
                        use.Next.Operand = Bind("ClearInline");
                    }
                }
                foreach (var site in sites)
                {
                    var op = site.Call;
                    if (((MethodReference)op.Operand).ReturnType is ByReferenceType)
                    {
                        if (site.Length == op) il.InsertBefore(op, Instruction.Create(OpCodes.Ldc_I4_0));
                        op.OpCode = OpCodes.Ldelema;
                        op.Operand = buffers[site.Owner][0].FieldType;
                        continue;
                    }
                    var ctor = ArrayConstructor(site.View);
                    ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
                    ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
                    if (site.Length == op) il.InsertBefore(op, Instruction.Create(OpCodes.Ldc_I4_0));
                    else { site.Length.OpCode = OpCodes.Ldc_I4_0; site.Length.Operand = null; }
                    il.InsertBefore(op, Instruction.Create(OpCodes.Ldc_I4, site.Count));
                    op.OpCode = OpCodes.Newobj;
                    op.Operand = ctor;
                }
                ReturnRentals(m, rentals);
            }
        }
        // Adding a finally to a callee would hide its original flow from
        // later callers. Apply edits only after every proof has finished.
        return pending;
    }
}
