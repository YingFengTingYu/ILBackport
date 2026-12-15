using Mono.Cecil;
using Mono.Cecil.Cil;

// C# fixed byte/bool buffers sometimes contain no pointer signatures or pinned
// locals. ldflda + add still performs byref arithmetic and fails verification.
// Expand value fields rather than using an array, so copying the owner remains
// a deep copy. Never accept a reference that can escape the checked indexing.
static class FixedByteBuffers
{
    public static void Lower(ModuleDefinition module, Target target)
    {
        var methods = module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody).ToArray();
        foreach (var field in module.GetTypes().SelectMany(t => t.Fields).ToArray())
        {
            var attr = field.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.FixedBufferAttribute");
            if (attr == null) continue;
            if (attr.ConstructorArguments.Count != 2 ||
                attr.ConstructorArguments[0].Value is not TypeReference { MetadataType: MetadataType.Boolean or MetadataType.Byte or MetadataType.SByte } element ||
                attr.ConstructorArguments[1].Value is not int length || length is < 1 or > 512 ||
                field.FieldType is not TypeDefinition storage || storage.DeclaringType != field.DeclaringType ||
                !storage.IsValueType || !storage.IsSequentialLayout || storage.HasGenericParameters || storage.ClassSize != length ||
                storage.Fields is not [{ Name: "FixedElementField", IsPublic: true, IsStatic: false } first] ||
                first.FieldType.FullName != element.FullName || storage.HasMethods)
                throw new InvalidDataException("Unsupported managed fixed buffer " + field.FullName);
            element = first.FieldType;
            var uses = new List<(Instruction Address, Instruction Add)>();
            foreach (var m in methods)
            foreach (var site in m.Body.Instructions)
            {
                if (site.Operand is not FieldReference f || f.FullName != first.FullName) continue;
                var add = site.Next?.Next;
                if (add?.OpCode.Code is Code.Conv_U or Code.Conv_I) add = add.Next;
                if (site.OpCode != OpCodes.Ldflda || site.Previous is not { OpCode.Code: Code.Ldflda } load ||
                    load.Operand != field || site.Next?.OpCode.Code is not (Code.Ldarg or Code.Ldarg_S or >= Code.Ldarg_0 and <= Code.Ldarg_3) ||
                    add == null || add.OpCode != OpCodes.Add ||
                    !(add.Next?.OpCode.Code is Code.Ldind_U1 or Code.Ldind_I1 ||
                        add.Next?.OpCode.Code is >= Code.Ldc_I4_0 and <= Code.Ldc_I4 or >= Code.Ldarg_0 and <= Code.Ldarg_3 &&
                        add.Next.Next?.OpCode.Code == Code.Stind_I1) || m.Body.HasExceptionHandlers ||
                    m.Body.Instructions.Any(i => i.Operand is Instruction or Instruction[]))
                    throw new InvalidDataException("Unproven fixed buffer index in " + m.FullName);
                uses.Add((site, add));
            }
            for (int n = 1; n < length; n++)
                storage.Fields.Add(new FieldDefinition("<Element>" + n, FieldAttributes.Private, element));
            var read = Accessor(false);
            var write = Accessor(true);
            MethodDefinition Accessor(bool store)
            {
                var method = new MethodDefinition(store ? "<Set>" : "<Get>", MethodAttributes.Assembly | MethodAttributes.Static,
                    store ? module.TypeSystem.Void : element);
                storage.Methods.Add(method);
                method.Parameters.Add(new ParameterDefinition(new ByReferenceType(storage)));
                method.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
                if (store) method.Parameters.Add(new ParameterDefinition(element));
                var il = method.Body.GetILProcessor();
                var labels = Enumerable.Range(0, length).Select(_ => Instruction.Create(OpCodes.Ldarg_0)).ToArray();
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Switch, labels);
                var bounds = target.Assemblies["mscorlib"].MainModule.GetType("System.IndexOutOfRangeException");
                il.Emit(OpCodes.Newobj, module.ImportReference(bounds.Methods.Single(c => c.IsConstructor && !c.IsStatic && !c.HasParameters)));
                il.Emit(OpCodes.Throw);
                for (int n = 0; n < length; n++)
                {
                    il.Append(labels[n]);
                    if (store) il.Emit(OpCodes.Ldarg_2);
                    il.Emit(store ? OpCodes.Stfld : OpCodes.Ldfld, storage.Fields[n]);
                    il.Emit(OpCodes.Ret);
                }
                return method;
            }
            foreach (var (address, add) in uses)
            {
                address.OpCode = OpCodes.Nop;
                address.Operand = null;
                if (add.Previous.OpCode.Code is Code.Conv_U or Code.Conv_I) add.Previous.OpCode = OpCodes.Nop;
                add.OpCode = OpCodes.Nop;
                bool load = add.Next.OpCode.Code is Code.Ldind_U1 or Code.Ldind_I1;
                var access = load ? add.Next : add.Next.Next;
                if (load && (access.OpCode == OpCodes.Ldind_I1) != (element.MetadataType == MetadataType.SByte))
                    throw new InvalidDataException("Unexpected signed fixed buffer load " + field);
                access.OpCode = OpCodes.Call;
                access.Operand = load ? read : write;
            }
            field.CustomAttributes.Remove(attr);
            foreach (var a in storage.CustomAttributes.Where(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.UnsafeValueTypeAttribute").ToArray())
                storage.CustomAttributes.Remove(a);
        }
    }
}
