using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class Rewriter
{
    readonly Dictionary<TypeDefinition, FieldDefinition[]> packedRecords = new();

    bool ViewElement(TypeReference item) => Numeric(item) || item is TypeDefinition def && packedRecords.ContainsKey(def);

    void BindPackedRecords()
    {
        var contract = library.Module.GetType("ILBackport.IPackedRecord");
        foreach (string name in profile.ManagedPackedRecords)
        {
            var type = module.GetType(name);
            if (type is not { IsValueType: true, IsSequentialLayout: true, HasGenericParameters: false, IsEnum: false } ||
                type.Interfaces.Any(i => i.InterfaceType.FullName == contract.FullName) ||
                type.CustomAttributes.Any(a => a.AttributeType.Name == "IsByRefLikeAttribute") ||
                type.Methods.Any(m => m.IsStatic && m.IsConstructor) || packedRecords.ContainsKey(type))
                throw new InvalidDataException($"Expected a local sequential packed record without static initialization: {name}");
            var fields = type.Fields.Where(f => !f.IsStatic).ToArray();
            if (fields.Length is 0 or > 64 || type.ClassSize > 0 && type.ClassSize != fields.Length ||
                fields.Any(f => f.IsInitOnly || f.HasMarshalInfo || f.FieldType.MetadataType != MetadataType.Byte))
                throw new InvalidDataException($"Expected 1 to 64 consecutive writable byte fields without padding: {name}");
            packedRecords.Add(type, fields);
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
                    il.Emit(OpCodes.Ldc_I4, fields.Length);
                else if (slot.Name == "TransferRecords")
                {
                    var transfer = new GenericInstanceMethod(module.ImportReference(
                        library.Methods.Single(m => m.Name == "TransferRecords")));
                    transfer.GenericArguments.Add(type);
                    foreach (var p in implementation.Parameters) il.Emit(OpCodes.Ldarg, p);
                    il.Emit(OpCodes.Call, transfer);
                }
                else
                    EmitRecordAccess(il, fields, slot.Name == "LoadRecord");
                il.Emit(OpCodes.Ret);
            }
        }
    }

    // Private fields remain private to the record. Only the runtime's
    // constrained call needs a managed reference to an actual record.
    static void EmitRecordAccess(ILProcessor il, FieldDefinition[] fields, bool load)
    {
        for (int i = 0; i < fields.Length; ++i)
        {
            if (load) il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldc_I4, i);
            il.Emit(OpCodes.Add);
            if (load)
            {
                il.Emit(OpCodes.Ldelem_U1);
                il.Emit(OpCodes.Stfld, fields[i]);
            }
            else
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, fields[i]);
                il.Emit(OpCodes.Stelem_I1);
            }
        }
    }
}
