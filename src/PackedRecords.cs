using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class Rewriter
{
    const string PackedContract = "ILBackport.IPackedRecord";
    const string PackedPadding = "<PackedPadding>";
    const string PackedBits = "<PackedBits>";
    sealed record PackedLayout(int Width, Dictionary<FieldDefinition, int> Offsets,
        Dictionary<FieldDefinition, FieldDefinition> Bits);
    readonly Dictionary<TypeDefinition, PackedLayout> packedRecords = new();

    static int NumericWidth(TypeReference type) => type.MetadataType switch
    {
        MetadataType.SByte or MetadataType.Byte => 1,
        MetadataType.Int16 or MetadataType.UInt16 => 2,
        MetadataType.Int32 or MetadataType.UInt32 or MetadataType.Single => 4,
        MetadataType.Int64 or MetadataType.UInt64 or MetadataType.Double => 8,
        _ => 0
    };

    bool ViewElement(TypeReference item) => Numeric(item) || PackedOwner(item) != null;

    // An imported record must already expose the generated contract. Infer
    // offsets from the converted definition, never from a stale source DLL.
    TypeDefinition? PackedOwner(TypeReference item)
    {
        if (item is TypeDefinition local) return packedRecords.ContainsKey(local) ? local : null;
        if (item is TypeSpecification || item.Scope is not AssemblyNameReference scope ||
            !profile.References.Contains(scope.Name)) return null;
        var owner = target.Assemblies[scope.Name].MainModule.GetType(item.FullName);
        if (owner == null) return null;
        if (packedRecords.ContainsKey(owner)) return owner;
        if (!owner.Interfaces.Any(i => i.InterfaceType.FullName == PackedContract &&
            i.InterfaceType.Scope.Name == "Legacy")) return null;
        packedRecords.Add(owner, PlanPacked(owner, false));
        return owner;
    }

    bool TryFieldOffset(TypeReference item, FieldReference field, out int offset)
    {
        offset = 0;
        var owner = PackedOwner(item);
        if (owner == null || PackedOwner(field.DeclaringType) != owner || !Numeric(field.FieldType)) return false;
        var resolved = field as FieldDefinition ?? owner.Fields.SingleOrDefault(f =>
            f.Name == field.Name && f.FieldType.FullName == field.FieldType.FullName);
        return resolved != null && (owner.Module == module || resolved.IsPublic) &&
            packedRecords[owner].Offsets.TryGetValue(resolved, out offset);
    }

    PackedLayout PlanPacked(TypeDefinition type, bool local)
    {
        InvalidDataException Bad(string reason) => new($"Unsupported managed packed record {type.FullName}: {reason}");
        if (!type.IsValueType || type.IsEnum || type.HasGenericParameters || type.IsAutoLayout ||
            type.CustomAttributes.Any(a => a.AttributeType.Name == "IsByRefLikeAttribute") ||
            type.Methods.Any(m => m.IsStatic && m.IsConstructor))
            throw Bad("requires a fixed, non-generic layout without static initialization");
        int pack = type.PackingSize <= 0 ? 8 : type.PackingSize;
        if ((pack & (pack - 1)) != 0 || pack > 128) throw Bad("invalid packing");
        var mirrors = type.Fields.Where(f => !f.IsStatic && f.Name.StartsWith(PackedBits, StringComparison.Ordinal)).ToList();
        if (local && mirrors.Count != 0) throw Bad("reserved bit field");
        var fields = type.Fields.Where(f => !f.IsStatic && !mirrors.Contains(f)).ToArray();
        if (fields.Length is 0 or > 64) throw Bad("requires 1 to 64 fields");
        if (type.IsExplicitLayout) fields = fields.OrderBy(f => f.Offset).ToArray();
        var offsets = new Dictionary<FieldDefinition, int>();
        var bits = new Dictionary<FieldDefinition, FieldDefinition>();
        int end = 0, alignment = 1;
        foreach (var field in fields)
        {
            int width = NumericWidth(field.FieldType);
            if (width == 0 || field.IsInitOnly || field.HasMarshalInfo || field.FieldType is TypeSpecification)
                throw Bad("expected writable fixed-width numeric fields at " + field.Name);
            int boundary = Math.Min(width, pack);
            alignment = Math.Max(alignment, boundary);
            int offset = type.IsExplicitLayout ? field.Offset : Align(end, boundary);
            if (offset < end) throw Bad("overlapping or invalid field offsets");
            if (offset > 64 - width) throw Bad("field extends beyond 64 bytes");
            Fill(offset);
            offsets.Add(field, offset);
            // The CLR 2 x86 JIT can quiet signaling NaNs even on a simple
            // floating point load/store. Transfer the original bits instead.
            if (field.FieldType.MetadataType is MetadataType.Single or MetadataType.Double)
            {
                string name = PackedBits + offset;
                var integral = width == 4 ? type.Module.TypeSystem.UInt32 : type.Module.TypeSystem.UInt64;
                if (local)
                {
                    if (type.Fields.Any(f => f.Name == name)) throw Bad("reserved bit field");
                    var mirror = new FieldDefinition(name, FieldAttributes.Private | FieldAttributes.NotSerialized, integral);
                    type.Fields.Add(mirror);
                    bits.Add(field, mirror);
                }
                else
                {
                    var mirror = mirrors.Find(f => f.Name == name);
                    if (!type.IsExplicitLayout || mirror == null || !mirror.IsPrivate || mirror.Offset != offset ||
                        mirror.IsInitOnly || mirror.HasMarshalInfo || mirror.FieldType.MetadataType != integral.MetadataType)
                        throw Bad("missing or invalid bit field in converted dependency");
                    bits.Add(field, mirror);
                    mirrors.Remove(mirror);
                }
            }
            end += width;
        }
        if (mirrors.Count != 0) throw Bad("unexpected bit field in converted dependency");
        int size = type.ClassSize > 0 ? type.ClassSize : Align(end, alignment);
        if (size < end || size > 64) throw Bad("invalid size or record larger than 64 bytes");
        Fill(size);
        if (local && (fields.Length != offsets.Count || bits.Count != 0))
        {
            // Name real holes at their source offsets. Appending bytes to a
            // sequential type would shift its layout and lose dirty padding.
            type.IsExplicitLayout = true;
            if (type.PackingSize < 0) type.PackingSize = 0;
            type.ClassSize = size;
            foreach (var (field, offset) in offsets) field.Offset = offset;
            foreach (var (field, mirror) in bits) mirror.Offset = field.Offset;
        }
        return new PackedLayout(size, offsets, bits);

        static int Align(int n, int boundary) => (n + boundary - 1) & -boundary;
        void Fill(int until)
        {
            if (!local && end != until) throw Bad("missing padding fields in converted dependency");
            while (end < until)
            {
                string name = PackedPadding + end;
                if (type.Fields.Any(f => f.Name == name)) throw Bad("reserved padding field");
                var pad = new FieldDefinition(name, FieldAttributes.Private | FieldAttributes.NotSerialized, module.TypeSystem.Byte);
                type.Fields.Add(pad);
                offsets.Add(pad, end++);
            }
        }
    }

    void BindPackedRecords()
    {
        var contract = library.Module.GetType(PackedContract);
        foreach (string name in profile.ManagedPackedRecords)
        {
            var type = module.GetType(name);
            if (type == null || type.Interfaces.Any(i => i.InterfaceType.FullName == PackedContract) ||
                type.Methods.Any(m => m.Name.StartsWith(PackedContract + ".", StringComparison.Ordinal)) ||
                packedRecords.ContainsKey(type)) throw new InvalidDataException("Expected a local packed record: " + name);
            var layout = PlanPacked(type, true);
            packedRecords.Add(type, layout);
            type.Interfaces.Add(new InterfaceImplementation(module.ImportReference(contract)));
            foreach (var slot in contract.Methods)
            {
                var implementation = new MethodDefinition(contract.FullName + "." + slot.Name,
                    MethodAttributes.Private | MethodAttributes.Virtual | MethodAttributes.Final |
                    MethodAttributes.NewSlot | MethodAttributes.HideBySig, module.ImportReference(slot.ReturnType));
                implementation.Overrides.Add(module.ImportReference(slot));
                foreach (var p in slot.Parameters)
                    implementation.Parameters.Add(new ParameterDefinition(module.ImportReference(p.ParameterType)));
                type.Methods.Add(implementation);
                var il = implementation.Body.GetILProcessor();
                if (slot.Name == "PackedWidth")
                {
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Ldc_I4, layout.Width);
                    il.Emit(OpCodes.Sizeof, type);
                    il.Emit(OpCodes.Call, module.ImportReference(library.Methods.Single(m => m.Name == "CheckScalarSize")));
                }
                else if (slot.Name == "TransferRecords")
                {
                    var transfer = new GenericInstanceMethod(module.ImportReference(
                        library.Methods.Single(m => m.Name == "TransferRecords")));
                    transfer.GenericArguments.Add(type);
                    foreach (var p in implementation.Parameters) il.Emit(OpCodes.Ldarg, p);
                    il.Emit(OpCodes.Call, transfer);
                }
                else
                    EmitRecordAccess(il, layout, slot.Name == "LoadRecord");
                il.Emit(OpCodes.Ret);
            }
        }
    }

    void EmitRecordAccess(ILProcessor il, PackedLayout layout, bool load)
    {
        foreach (var (declared, offset) in layout.Offsets)
        {
            var field = layout.Bits.GetValueOrDefault(declared, declared);
            bool singleByte = field.FieldType.MetadataType == MetadataType.Byte;
            if (load || !singleByte) il.Emit(OpCodes.Ldarg_0);
            if (!singleByte) il.Emit(OpCodes.Ldflda, field);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldc_I4, offset);
            il.Emit(OpCodes.Add);
            if (!singleByte)
            {
                var transfer = new GenericInstanceMethod(module.ImportReference(
                    library.Methods.Single(m => m.Name == "TransferField")));
                transfer.GenericArguments.Add(field.FieldType);
                il.Emit(load ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, transfer);
            }
            else if (load)
            {
                il.Emit(OpCodes.Ldelem_U1);
                il.Emit(OpCodes.Stfld, field);
            }
            else
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, field);
                il.Emit(OpCodes.Stelem_I1);
            }
        }
    }
}
