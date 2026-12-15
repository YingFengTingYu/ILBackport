using Mono.Cecil;
using Mono.Cecil.Cil;

static partial class InlineArrays
{
    const string IndexMarker = "ILBackport.InlineIndexAttribute";
    sealed record IndexedView(MethodReference Method, MethodReference? Setter, GenericInstanceType Span, int Count,
        GenericInstanceMethod? Forward = null);

    // A managed target cannot advance a reference to the first field with
    // pointer arithmetic. Move the bounds check and field dispatch into the
    // producer, where all fields are accessible without exporting the layout.
    static MethodDefinition? LowerIndexedGetter(MethodDefinition method, GenericInstanceType span, FieldDefinition[] fields,
        Target target, Dictionary<string,string> report)
    {
        var module = method.Module;
        var owner = method.DeclaringType;
        var original = method.FullName;
        if (method.HasOverrides || method.IsSpecialName ||
            method.CustomAttributes.Any(a => a.AttributeType.FullName == IndexMarker) ||
            owner.Methods.Any(m => m.Name == method.Name && m.Parameters.Count is 1 or 2 &&
                m.Parameters[0].ParameterType.MetadataType == MetadataType.Int32))
            throw new InvalidDataException("Ambiguous indexed view " + original);

        var runtime = target.Assemblies["Legacy"].MainModule;
        CustomAttribute Attribute(string name)
        {
            if (runtime.GetType(name) is not { IsPublic: true } type)
                throw new InvalidDataException("Missing managed inline runtime type " + name);
            return new CustomAttribute(module.ImportReference(type.Methods.Single(m => m.IsConstructor && !m.IsStatic)));
        }
        var marker = Attribute(IndexMarker);
        marker.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, original));
        marker.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.Int32, fields.Length));
        method.CustomAttributes.Add(marker);
        var element = fields[0].FieldType;
        // Old verifiers reject ref returns even when the only instruction
        // producing the reference is ldflda. Consume it inside each accessor.
        void Emit(MethodDefinition accessor, bool write)
        {
            accessor.Parameters.Add(new ParameterDefinition("index", ParameterAttributes.None, module.TypeSystem.Int32));
            if (write) accessor.Parameters.Add(new ParameterDefinition("value", ParameterAttributes.None, element));
            accessor.Body = new MethodBody(accessor);
            var il = accessor.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            var dispatch = Instruction.Create(OpCodes.Nop);
            il.Append(dispatch);
            if (write) il.Emit(OpCodes.Ldarg_2);
            il.Emit(write ? OpCodes.Stobj : OpCodes.Ldobj, element);
            il.Emit(OpCodes.Ret);
            Address(accessor, dispatch, owner, fields, false);
        }
        method.ReturnType = element;
        Emit(method, false);
        report.Add(original, method.FullName);
        if (span.ElementType.FullName == ReadName) return null;
        var setter = new MethodDefinition(method.Name, method.Attributes, module.TypeSystem.Void);
        owner.Methods.Add(setter);
        Emit(setter, true);
        return setter;
    }

    static IndexedView? ImportedIndex(MethodReference call, Target target, Profile profile)
    {
        if (call is GenericInstanceMethod || !call.HasThis || call.HasParameters || call.HasGenericParameters ||
            call.DeclaringType is TypeSpecification || call.DeclaringType.Scope is not AssemblyNameReference scope ||
            call.ReturnType is not GenericInstanceType { GenericArguments.Count: 1 } span ||
            span.ElementType.FullName is not (SpanName or ReadName) || !profile.References.Contains(scope.Name) ||
            target.Assemblies[scope.Name].MainModule.GetType(call.DeclaringType.FullName) is not
                { IsValueType: true, IsSequentialLayout: true, HasGenericParameters: false } owner) return null;
        foreach (var m in owner.Methods.Where(m => m.Name == call.Name && m.IsPublic))
        {
            var marker = m.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == IndexMarker &&
                a.AttributeType.Scope.Name == "Legacy" && a.ConstructorArguments.Count == 2 &&
                a.ConstructorArguments[0].Value as string == call.FullName);
            if (marker == null) continue;
            var element = span.GenericArguments[0];
            string elementScope = target.Owners.GetValueOrDefault(element.FullName)?.Name ?? element.Scope.Name;
            bool Element(TypeReference type) => type.FullName == element.FullName &&
                (type.Scope == owner.Module ? scope.Name : type.Scope.Name) == elementScope;
            var fields = owner.Fields.Where(f => !f.IsStatic).ToArray();
            if (!m.HasThis || m.IsVirtual || m.HasGenericParameters || !Element(m.ReturnType) ||
                m.Parameters.Count != 1 || m.Parameters[0].ParameterType.MetadataType != MetadataType.Int32 ||
                marker.ConstructorArguments[1].Value is not int count || count is < 1 or > 1024 || count != fields.Length ||
                fields.Any(f => !Element(f.FieldType)))
                throw new InvalidDataException("Inconsistent indexed view " + m);
            var index = new MethodReference(call.Name, element, call.DeclaringType) { HasThis = true };
            index.Parameters.Add(new ParameterDefinition(call.Module.TypeSystem.Int32));
            MethodReference? setter = null;
            if (span.ElementType.FullName == SpanName)
            {
                if (owner.Methods.Count(w => w.Name == m.Name && w.HasThis && w.IsPublic && !w.IsVirtual &&
                        !w.HasGenericParameters && w.ReturnType.MetadataType == MetadataType.Void &&
                        w.Parameters.Count == 2 && w.Parameters[0].ParameterType.MetadataType == MetadataType.Int32 &&
                        Element(w.Parameters[1].ParameterType)) != 1)
                    throw new InvalidDataException("Missing indexed setter " + m);
                setter = new MethodReference(call.Name, call.Module.TypeSystem.Void, call.DeclaringType) { HasThis = true };
                setter.Parameters.Add(new ParameterDefinition(call.Module.TypeSystem.Int32));
                setter.Parameters.Add(new ParameterDefinition(element));
            }
            return new IndexedView(index, setter, span, count);
        }
        return null;
    }

    static void LowerIndexedViews(ModuleDefinition module, Target target, Profile profile, MethodDefinition[] helpers,
        Dictionary<TypeDefinition, FieldDefinition[]> buffers, Dictionary<string,string> report,
        Dictionary<TypeDefinition,string> blocked)
    {
        if (!profile.LowerInlineIndexes && profile.References.Length == 0) return;
        var views = new Dictionary<MethodDefinition, IndexedView>();
        if (profile.LowerInlineIndexes)
        foreach (var (method, span, forward, fields) in InlineGetters(profile, helpers, buffers).ToArray())
        {
            var setter = LowerIndexedGetter(method, span, fields, target, report);
            views.Add(method, new IndexedView(method, setter, span, fields.Length, forward));
        }
        foreach (var m in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
        foreach (var i in m.Body.Instructions.ToArray())
        {
            if (i.Operand is not MethodReference call) continue;
            var view = call is MethodDefinition local ? views.GetValueOrDefault(local) : ImportedIndex(call, target, profile);
            if (view == null) continue;
            try
            {
                if (i.OpCode != OpCodes.Call || i.Previous?.OpCode.OpCodeType == OpCodeType.Prefix ||
                    HasOtherEntry(m.Body, i) || i.Next == null || HasOtherEntry(m.Body, i.Next)) throw BadUse(m, i);
                if (i.Next.OpCode.Name.StartsWith("stloc", StringComparison.Ordinal))
                    ConsumeIndex(m, i, view, target);
                else if (view.Forward != null)
                {
                    // Leave immediate copies and proven writers to the ordinary
                    // inline-array passes. Unhandled intrinsics fail validation.
                    i.OpCode = OpCodes.Ldc_I4;
                    i.Operand = view.Count;
                    m.Body.GetILProcessor().InsertAfter(i, Instruction.Create(OpCodes.Call, view.Forward));
                }
                else throw BadUse(m, i);
            }
            catch (InvalidDataException error)
            {
                // Reachability is resolved later. Never emit an unproven caller,
                // but an unrelated type outside the selected roots is harmless.
                blocked.TryAdd(m.DeclaringType, error.Message);
            }
        }
    }

    static void ConsumeIndex(MethodDefinition method, Instruction site, IndexedView view, Target target)
    {
        var body = method.Body;
        var il = body.GetILProcessor();
        var module = method.Module;
        var range = target.Assemblies["Legacy"].MainModule.GetType("ILBackport.InlineRange")
            ?? throw new InvalidDataException("Missing managed inline range");
        MethodReference Member(string name, int count) => module.ImportReference(range.Methods.Single(m =>
            m.IsPublic && !m.IsStatic && m.Name == name && m.Parameters.Count == count));

        var owner = new VariableDefinition(new ByReferenceType(view.Method.DeclaringType));
        var edits = new List<Action>();
        var store = site.Next;
        var seen = new HashSet<int>();
        bool readOnly = view.Span.ElementType.FullName == ReadName;
        void Bind(Instruction save)
        {
            if (!save.OpCode.Name.StartsWith("stloc", StringComparison.Ordinal) || HasOtherEntry(body, save) ||
                !seen.Add(Local(save))) throw BadUse(method, save);
            var slot = body.Variables[Local(save)];
            if (slot.VariableType.FullName != view.Span.FullName) throw BadUse(method, save);
            edits.Add(() => slot.VariableType = module.ImportReference(range));
            foreach (var load in body.Instructions.Where(i => i != save && Local(i) == slot.Index).ToArray())
            {
                if (load.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S)) throw BadUse(method, load);
                var op = load.Next;
                int n = 0;
                while (op != null && n < 2 && SimpleLoad(op) && !HasOtherEntry(body, op)) { n++; op = op.Next; }
                if (op == null || op.OpCode != OpCodes.Call || HasOtherEntry(body, op) ||
                    op.Operand is not MethodReference { HasThis: true } call ||
                    call.DeclaringType.FullName != view.Span.FullName || call.Parameters.Count != n ||
                    call.Parameters.Any(p => p.ParameterType.MetadataType != MetadataType.Int32)) throw BadUse(method, load);
                if (n == 0 && (call.Name, call.ReturnType.MetadataType) is
                    ("get_Length", MetadataType.Int32) or ("get_IsEmpty", MetadataType.Boolean))
                    edits.Add(() => op.Operand = Member(call.Name, 0));
                else if (n == 1 && call.Name == "get_Item" &&
                    call.ReturnType.FullName == (readOnly ? "!0& modreq(System.Runtime.InteropServices.InAttribute)" : "!0&") &&
                    ItemUse(body, op, readOnly) is { } use)
                {
                    bool write = use.OpCode.Code is Code.Stobj or Code.Stind_I or >= Code.Stind_Ref and <= Code.Stind_R8;
                    if (write ? view.Setter == null || op.Next.OpCode.Code == Code.Ldflda :
                        use != op.Next || use.OpCode.Code == Code.Initobj) throw BadUse(method, use);
                    // Keep incoming branch labels on the receiver load.
                    edits.Add(() =>
                    {
                        load.OpCode = OpCodes.Ldloc;
                        load.Operand = owner;
                        il.InsertAfter(load, Instruction.Create(OpCodes.Ldloca, slot));
                        op.Operand = Member("Index", 1);
                        if (write)
                        {
                            use.OpCode = OpCodes.Call;
                            use.Operand = view.Setter;
                        }
                        else if (use.OpCode.Code == Code.Ldfld)
                            il.InsertAfter(op, Instruction.Create(OpCodes.Call, view.Method));
                        else
                        {
                            use.OpCode = OpCodes.Call;
                            use.Operand = view.Method;
                        }
                    });
                }
                else if (n is 1 or 2 && call.Name == "Slice" &&
                    call.ReturnType.GetElementType().FullName == view.Span.ElementType.FullName && op.Next != null)
                {
                    edits.Add(() => op.Operand = Member("Slice", n));
                    Bind(op.Next);
                }
                else throw BadUse(method, op);
            }
        }
        Bind(store);
        body.Variables.Add(owner);
        site.OpCode = OpCodes.Stloc;
        site.Operand = owner;
        il.InsertBefore(store, Instruction.Create(OpCodes.Ldc_I4, view.Count));
        il.InsertBefore(store, Instruction.Create(OpCodes.Newobj, Member(".ctor", 1)));
        foreach (var edit in edits) edit();
    }
}
