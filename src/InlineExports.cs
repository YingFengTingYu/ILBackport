using Mono.Cecil;
using Mono.Cecil.Cil;

static partial class InlineArrays
{
    // Consumers only see the converted dependency. Record the original
    // forwarder on the exported layout after checking its complete body.
    // A literal does not change the layout or require a runtime dependency.
    static string ViewMarker(string method) => "<ILBackport.InlineView>" + method;

    static void ExportView(MethodDefinition method, GenericInstanceMethod forward, FieldDefinition[] fields)
    {
        if (!method.IsPublic || method.ReturnType is not GenericInstanceType { GenericArguments.Count: 1 } span ||
            span.ElementType.FullName != forward.ReturnType.GetElementType().FullName ||
            span.GenericArguments[0].FullName != fields[0].FieldType.FullName) return;
        var owner = method.DeclaringType;
        var key = ViewMarker(method.Name);
        if (owner.Fields.Any(f => f.Name == key)) throw new InvalidDataException("Duplicate view " + method.FullName);
        owner.Fields.Add(new FieldDefinition(key, FieldAttributes.Assembly | FieldAttributes.Static |
            FieldAttributes.Literal | FieldAttributes.HasDefault, owner.Module.TypeSystem.Int32)
        {
            Constant = forward.Name == "InlineArrayAsSpan" ? fields.Length : -fields.Length
        });
    }

    static bool ExportedLayout(TypeDefinition owner, TypeReference element, Target target, out FieldDefinition[] fields)
    {
        fields = owner.Fields.Where(f => !f.IsStatic).ToArray();
        string scope = target.Owners.GetValueOrDefault(element.FullName)?.Name ?? element.Scope.Name;
        return fields.Length is > 1 and <= 1024 && fields.Select((f, n) =>
            f.IsPublic && f.FieldType.FullName == element.FullName &&
            (f.FieldType.Scope == owner.Module ? owner.Module.Assembly.Name.Name : f.FieldType.Scope.Name) == scope &&
            (n == 0 || f.Name == "<Element>" + n)).All(match => match);
    }

    // Represent a confined view by a managed byref to its receiver. This is
    // a local, never a struct field or a saved unmanaged pointer. The GC can
    // relocate the containing object between any two accesses.
    static void ImportViews(ModuleDefinition module, Profile profile, Target target)
    {
        if (profile.Target != "net35" || profile.References.Length == 0) return;
        foreach (var method in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
        foreach (var site in method.Body.Instructions.ToArray())
        {
            if (site.OpCode != OpCodes.Call ||
                site.Operand is not MethodReference { HasThis: true, HasParameters: false, HasGenericParameters: false,
                    ReturnType: GenericInstanceType span, DeclaringType: { Scope: AssemblyNameReference source } actual } call ||
                call is GenericInstanceMethod || actual is TypeSpecification ||
                span.GenericArguments.Count != 1 || span.ElementType.FullName is not ("System.Span`1" or "System.ReadOnlySpan`1") ||
                !profile.References.Contains(source.Name) ||
                target.Assemblies[source.Name].MainModule.GetType(actual.FullName) is not
                    { IsPublic: true, IsValueType: true, HasGenericParameters: false, IsSequentialLayout: true } owner ||
                owner.Fields.FirstOrDefault(f => f.Name == ViewMarker(call.Name)) is not
                    { IsStatic: true, IsLiteral: true, FieldType.MetadataType: MetadataType.Int32, Constant: int size })
                continue;

            var element = span.GenericArguments[0];
            var body = method.Body;
            var store = site.Next;
            InvalidDataException Unsupported() => new("Unsupported exported inline view " + call.FullName + " in " + method.FullName);
            if (!ExportedLayout(owner, element, target, out var fields) ||
                size != (span.ElementType.FullName == "System.Span`1" ? fields.Length : -fields.Length) ||
                site.Previous?.OpCode.OpCodeType == OpCodeType.Prefix || store == null ||
                !store.OpCode.Name.StartsWith("stloc", StringComparison.Ordinal) || HasOtherEntry(body, store) ||
                body.Variables[Local(store)].VariableType.FullName != span.FullName) throw Unsupported();

            var slot = body.Variables[Local(store)];
            var uses = body.Instructions.Where(i => i != store && Local(i) == slot.Index).ToArray();
            if (uses.Length == 0) throw Unsupported();
            var il = body.GetILProcessor();
            foreach (var load in uses)
            {
                if (load.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S)) throw Unsupported();
                var op = load.Next;
                if (op == null || HasOtherEntry(body, op)) throw Unsupported();
                if (op.OpCode == OpCodes.Call && op.Operand is MethodReference { HasThis: true, HasParameters: false } property &&
                    property.DeclaringType.FullName == span.FullName && (property.Name, property.ReturnType.MetadataType) is
                        ("get_Length", MetadataType.Int32) or ("get_IsEmpty", MetadataType.Boolean))
                {
                    // The receiver expression has already executed at the store.
                    load.OpCode = OpCodes.Nop;
                    load.Operand = null;
                    op.OpCode = OpCodes.Ldc_I4;
                    op.Operand = property.Name == "get_Length" ? fields.Length : 0;
                    continue;
                }
                // A simple index expression has exactly one load and no other
                // entry point. Reject calls, aliases, reassignment and escape.
                var item = op.Next;
                if (!SimpleLoad(op) || item == null || HasOtherEntry(body, item) || item.OpCode != OpCodes.Call ||
                    item.Operand is not MethodReference { HasThis: true, Name: "get_Item",
                        Parameters: [{ ParameterType.MetadataType: MetadataType.Int32 }] } indexer ||
                    indexer.DeclaringType.FullName != span.FullName) throw Unsupported();
                load.OpCode = OpCodes.Ldloc;
                Address(method, item, actual, fields, false, element);
            }
            site.OpCode = OpCodes.Nop;
            site.Operand = null;
            slot.VariableType = new ByReferenceType(actual);
        }
    }
}
