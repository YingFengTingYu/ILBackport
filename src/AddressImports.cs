using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class PointerLowering
{
    // Opt in by ABI owner, then resolve every used member against the actual
    // converted dependency. Never infer an unmanaged call from the member name.
    internal void ImportAddresses(Profile profile, HashSet<MethodDefinition> consumers)
    {
        var imports = profile.AddressImports.ToDictionary(k => k.Key, k =>
        {
            var types = profile.References.Select(n => target.Assemblies[n].MainModule.GetType(k.Value))
                .Where(t => t is { IsPublic: true }).ToArray();
            if (types.Length != 1) throw new InvalidDataException("Unknown or ambiguous pointer ABI " + k.Value);
            return types[0]!;
        });
        var used = new HashSet<string>();
        var pins = new HashSet<string>();
        foreach (var m in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
        {
            var nodes = m.Body.Instructions.ToArray();
            foreach (var i in nodes)
            {
                if (i.Operand is not MemberReference member || member.DeclaringType == null ||
                    member is TypeReference || profile.FixedCalls.Contains(member.FullName)) continue;
                var name = member.DeclaringType.FullName;
                if (member is FieldReference { FieldType.IsPointer: true } field &&
                    imports.Keys.FirstOrDefault(k => name.StartsWith(k + "/", StringComparison.Ordinal) || name == k) is { } fieldOwner)
                {
                    var type = imports[fieldOwner].Module.GetType(imports[fieldOwner].FullName + name[fieldOwner.Length..]);
                    var matches = type?.Fields.Where(f => f.IsPublic && !f.IsStatic && f.Name == field.Name &&
                        f.FieldType.FullName == address.FullName).ToArray();
                    if (matches?.Length != 1 || i.OpCode.Code is not (Code.Ldfld or Code.Stfld))
                        throw new InvalidDataException("Invalid pointer field " + field);
                    i.Operand = field.DeclaringType.FullName == matches[0].DeclaringType.FullName
                        ? new FieldReference(field.Name, Address, field.DeclaringType)
                        : module.ImportReference(matches[0]);
                    used.Add(fieldOwner);
                }
                else if (member is MethodReference source && source.Parameters.Any(p => p.ParameterType.IsPointer) &&
                    imports.TryGetValue(name, out var type))
                {
                    if (i.OpCode != OpCodes.Call || source.HasThis || source.HasGenericParameters || source.ReturnType.IsPointer)
                        throw new InvalidDataException("Unsupported address import " + source);
                    bool Parameter(TypeReference from, TypeReference to) => from switch
                    {
                        PointerType { ElementType: PointerType nested } => !nested.ElementType.IsPointer && to.FullName == address.FullName + "&",
                        PointerType ptr => to.FullName == address.FullName ||
                            (ptr.ElementType.MetadataType is MetadataType.Byte or MetadataType.SByte && to.FullName == "System.Span`1<System.Byte>"),
                        _ => from.FullName == to.FullName
                    };
                    var matches = type.Methods.Where(t => t.IsPublic && t.IsStatic && !t.HasGenericParameters &&
                        t.Name == source.Name && t.ReturnType.FullName == source.ReturnType.FullName &&
                        t.Parameters.Count == source.Parameters.Count &&
                        t.Parameters.All(p => Parameter(source.Parameters[p.Index].ParameterType, p.ParameterType))).ToArray();
                    if (matches.Length != 1) throw new InvalidDataException("Missing unique array ABI for " + source);
                    BindCall(m, i, source, matches[0]);
                    used.Add(name);
                }
                else continue;
                consumers.Add(m);
                Changes++;
            }
            if (!consumers.Contains(m)) continue;
            var body = m.Body;
            var il = body.GetILProcessor();
            var bytePointer = target.Assemblies["Legacy"].MainModule.GetType("ILBackport.BytePointer");
            foreach (var i in nodes)
            {
                if (i.Operand is MethodDefinition getter && profile.ArrayBuffers.ContainsKey(getter.DeclaringType.FullName)
                    && getter.ReturnType.FullName == "System.Byte*" && i.OpCode.Code is Code.Call or Code.Callvirt)
                    il.InsertAfter(i, Instruction.Create(OpCodes.Call,
                        module.ImportReference(bytePointer.Methods.Single(t => t.Name == "AsAddress"))));
                if (i.Operand is MethodReference pin && i.OpCode == OpCodes.Call &&
                    i.Next != null && Slot(body, i.Next) is { VariableType: PinnedType { ElementType: ByReferenceType br } } saved &&
                    br.ElementType.MetadataType == MetadataType.Byte)
                {
                    if (pin.HasThis && pin.DeclaringType.FullName == "System.Span`1<System.Byte>" &&
                        pin.Name == "GetPinnableReference" && pin.Parameters.Count == 0)
                        i.Operand = Helper("PinBytes");
                    else if (pin is GenericInstanceMethod g && !pin.HasThis && g.GenericArguments.Count == 1 &&
                        g.GenericArguments[0].MetadataType == MetadataType.Byte && pin.Parameters.Count == 1 &&
                        pin.Parameters[0].ParameterType is GenericInstanceType span && span.ElementType.FullName == "System.ReadOnlySpan`1" &&
                        span.GenericArguments[0] is GenericParameter { Position: 0, Type: GenericParameterType.Method } &&
                        profile.ReadOnlyBytePins.Contains(pin.DeclaringType.FullName + "::" + pin.Name))
                    {
                        pins.Add(pin.DeclaringType.FullName + "::" + pin.Name);
                        i.Operand = Helper("PinReadOnlyBytes");
                    }
                    else throw new InvalidDataException("Unsupported fixed source " + pin);
                    saved.VariableType = Address;
                }
                if (i.OpCode == OpCodes.Ldelema && i.Next?.OpCode == OpCodes.Conv_U)
                {
                    var item = (TypeReference)i.Operand;
                    i.OpCode = OpCodes.Ldc_I4;
                    i.Operand = ExternalSize(item);
                    il.InsertAfter(i, Instruction.Create(OpCodes.Call, Generic("Element", item)));
                }
            }
            foreach (var v in body.Variables)
            {
                if (v.VariableType is PinnedType { ElementType: ArrayType arr }) v.VariableType = arr;
                else if (v.VariableType is PointerType p && !p.ElementType.IsPointer) v.VariableType = Address;
                else if (v.VariableType.IsPinned || v.VariableType.IsPointer)
                    throw new InvalidDataException("Unsupported address local in " + m);
            }
            LiftCells(m);
            Rewrite(m, consumer: true);
        }
        if (!used.SetEquals(imports.Keys) || !pins.SetEquals(profile.ReadOnlyBytePins))
            throw new InvalidDataException("Unused address import or byte pin.");
    }

    void BindCall(MethodDefinition method, Instruction call, MethodReference source, MethodDefinition targetMethod)
    {
        // Keep original type references for same-owner calls so regular scope
        // retargeting can replace a strong-named input with an unsigned port.
        var imported = new MethodReference(targetMethod.Name, source.ReturnType,
            source.DeclaringType.FullName == targetMethod.DeclaringType.FullName
                ? source.DeclaringType : module.ImportReference(targetMethod.DeclaringType));
        foreach (var p in source.Parameters)
            imported.Parameters.Add(new ParameterDefinition(p.ParameterType.IsPointer
                ? module.ImportReference(targetMethod.Parameters[p.Index].ParameterType) : p.ParameterType));
        bool Window(int n) => source.Parameters[n].ParameterType.IsPointer &&
            imported.Parameters[n].ParameterType.FullName == "System.Span`1<System.Byte>";
        if (!Enumerable.Range(0, source.Parameters.Count).Any(Window)) { call.Operand = imported; return; }
        // A byte-span port consumes the bounded remainder at this exact byte
        // offset. Spill arguments without moving evaluation across the call.
        var body = method.Body;
        var il = body.GetILProcessor();
        var args = imported.Parameters.Select((p, n) => new VariableDefinition(Window(n) ? Address : p.ParameterType)).ToArray();
        call.OpCode = OpCodes.Nop;
        call.Operand = null;
        void Append(Instruction i) { il.InsertAfter(call, i); call = i; }
        foreach (var v in args.Reverse()) { body.Variables.Add(v); Append(Instruction.Create(OpCodes.Stloc, v)); }
        for (int n = 0; n < args.Length; n++)
        {
            Append(Instruction.Create(OpCodes.Ldloc, args[n]));
            if (Window(n)) Append(Instruction.Create(OpCodes.Call, Helper("Window")));
        }
        Append(Instruction.Create(OpCodes.Call, imported));
    }
}
