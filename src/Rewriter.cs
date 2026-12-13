using Mono.Cecil;
using Mono.Cecil.Cil;


sealed class Rewriter(ModuleDefinition module, Target target)
{
    static string Key(TypeReference t) => t switch
    {
        GenericParameter p => "!!" + p.Position,
        GenericInstanceType g => g.ElementType.FullName + "<" + string.Join(",", g.GenericArguments.Select(Key)) + ">",
        ArrayType a => Key(a.ElementType) + "[]",
        _ => t.FullName
    };
    public int Changes { get; private set; }
    readonly TypeDefinition library = target.Assemblies["Legacy"].MainModule.GetType("ILBackport.Library");
    public void Rewrite(MethodDefinition owner)
    {
        var body = owner.Body;
        foreach (var ins in body.Instructions.ToArray())
        {
            // Expanded buffers can push existing branch targets beyond sbyte range.
            if (ins.OpCode.OperandType == OperandType.ShortInlineBrTarget)
                ins.OpCode = LongBranch[ins.OpCode.Code];
            // CLR 2 treats taking the address of an initonly field as a store.
            // Preserve aliasing when a readonly value-type method uses its address.
            if (ins.OpCode.Code is Code.Ldflda or Code.Ldsflda && ins.Operand is FieldReference address &&
                address.DeclaringType.GetElementType() is TypeDefinition local &&
                local.Fields.FirstOrDefault(f => f.Name == address.Name) is { IsPrivate: true, IsInitOnly: true } storage &&
                !(owner.IsConstructor && owner.DeclaringType == local))
            {
                storage.IsInitOnly = false;
                Changes++;
            }
            // Legacy verifiers reject stores to initonly backing fields from an init accessor.
            // Keep the IsExternalInit modreq on the public setter.
            if (ins.OpCode.Code == Code.Stfld && owner.IsSetter &&
                owner.ReturnType is RequiredModifierType modifier &&
                modifier.ModifierType.FullName == "System.Runtime.CompilerServices.IsExternalInit" &&
                ins.Operand is FieldReference backing && backing.DeclaringType.GetElementType() == owner.DeclaringType &&
                owner.DeclaringType.Fields.FirstOrDefault(f => f.Name == backing.Name) is { IsPrivate: true, IsInitOnly: true } field)
            {
                field.IsInitOnly = false;
                Changes++;
            }
            if (ins.OpCode.Code == Code.Localloc)
            {
                try { LowerStackBuffer(ins, owner); }
                catch (NotSupportedException) { continue; } // Report all remaining localloc sites during validation.
            }
            if (ins.Operand is not MethodReference method) continue;
            var def = method.GetElementMethod();
            string type = def.DeclaringType.FullName;
            string name = def.Name;
            if (ins.OpCode.Code is Code.Newobj or Code.Call && name == ".ctor" && type == "System.ReadOnlySpan`1<System.Byte>" &&
                def.Parameters.Count == 2 && def.Parameters[0].ParameterType.IsPointer &&
                Constant(ins.Previous) is int count && count >= 0 && ins.Previous.Previous is { Operand: FieldDefinition fieldData } load &&
                load.OpCode == OpCodes.Ldsflda && fieldData.InitialValue.Length >= count)
            {
                if (ins.OpCode.Code == Code.Call)
                    body.GetILProcessor().InsertAfter(ins, Instruction.Create(OpCodes.Stobj, def.DeclaringType));
                load.OpCode = OpCodes.Ldstr;
                load.Operand = Convert.ToBase64String(fieldData.InitialValue, 0, count);
                ins.OpCode = OpCodes.Call;
                ins.Operand = module.ImportReference(library.Methods.Single(m => m.Name == "Bytes"));
                Changes++;
                continue;
            }
            if (type == "System.Runtime.CompilerServices.RuntimeHelpers" && name == "CreateSpan" &&
                method is GenericInstanceMethod create && ins.Previous.Operand is FieldDefinition data && ins.Previous.OpCode == OpCodes.Ldtoken)
            {
                var item = create.GenericArguments[0];
                int width = item.MetadataType switch
                {
                    MetadataType.Byte or MetadataType.SByte => 1,
                    MetadataType.Int16 or MetadataType.UInt16 or MetadataType.Char => 2,
                    MetadataType.Int32 or MetadataType.UInt32 or MetadataType.Single => 4,
                    MetadataType.Int64 or MetadataType.UInt64 or MetadataType.Double => 8,
                    _ => 0
                };
                if (width > 0 && data.InitialValue.Length % width == 0)
                {
                    var get = new GenericInstanceMethod(module.ImportReference(library.Methods.Single(m => m.Name == "Data")));
                    get.GenericArguments.Add(item);
                    body.GetILProcessor().InsertBefore(ins, Instruction.Create(OpCodes.Ldc_I4, data.InitialValue.Length / width));
                    ins.Operand = get;
                    Changes++;
                    continue;
                }
            }
            if (ins.OpCode == OpCodes.Newobj && def.DeclaringType is GenericInstanceType dictionary &&
                dictionary.ElementType.FullName == "System.Collections.Generic.Dictionary`2" && def.Parameters.Count == 2 &&
                def.Parameters[0].ParameterType.GetElementType().FullName == "System.Collections.Generic.IEnumerable`1" &&
                def.Parameters[1].ParameterType.GetElementType().FullName == "System.Collections.Generic.IEqualityComparer`1")
            {
                var factory = new GenericInstanceMethod(module.ImportReference(library.Methods.Single(m => m.Name == "DictionaryFrom")));
                foreach (var arg in dictionary.GenericArguments) factory.GenericArguments.Add(arg);
                ins.OpCode = OpCodes.Call;
                ins.Operand = factory;
                Changes++;
                continue;
            }
            if (ins.OpCode.Code is Code.Call or Code.Callvirt && def.HasThis &&
                def.DeclaringType is GenericInstanceType container && def.ReturnType.MetadataType == MetadataType.Boolean &&
                (container.ElementType.FullName, name, def.Parameters.Count) is
                    ("System.Collections.Generic.Stack`1", "TryPeek" or "TryPop", 1) or
                    ("System.Collections.Generic.Queue`1", "TryPeek" or "TryDequeue", 1) or
                    ("System.Collections.Generic.Dictionary`2", "TryAdd", 2))
            {
                var impl = library.Methods.Single(m => m.Name == name &&
                    m.Parameters[0].ParameterType.GetElementType().FullName == container.ElementType.FullName);
                var operation = new GenericInstanceMethod(module.ImportReference(impl));
                foreach (var arg in container.GenericArguments) operation.GenericArguments.Add(arg);
                ins.OpCode = OpCodes.Call;
                ins.Operand = operation;
                Changes++;
                continue;
            }
            string? helper = (type, name) switch
            {
                ("System.Text.Encoding", "GetString") => name,
                ("System.String" or "System.MemoryExtensions", "EnumerateRunes") => name,
                ("System.String", "Contains" or "StartsWith" or "EndsWith" or "TrimEnd" or "TrimStart") => name,
                ("System.IO.Stream", "Write" or "Read" or "ReadExactly") => name,
                ("System.GC", "AllocateUninitializedArray") when ins.Previous.OpCode == OpCodes.Ldc_I4_0 => name,
                ("System.Linq.Enumerable", "ToList") => name,
                ("System.Single", "Lerp") => name,
                ("System.Math", "Clamp" or "BigMul" or "Truncate") => name,
                ("System.ArgumentNullException", "ThrowIfNull") => name,
                ("System.ArgumentOutOfRangeException" or "System.ObjectDisposedException" or "System.ArgumentException", _) when name.StartsWith("ThrowIf", StringComparison.Ordinal) => name,
                ("System.Single" or "System.Double", "IsFinite") => name,
                ("System.Environment", "get_CurrentManagedThreadId") => name,
                ("System.Array", "Fill" or "Empty" or "Sort") => name,
                ("System.BitConverter", "DoubleToUInt64Bits") => name,
                ("System.Double", "TryParse") => name,
                ("System.MemoryExtensions", "AsSpan") when def.Parameters.Count == 2 && def.Parameters[1].ParameterType.FullName == "System.Range" => name,
                ("System.Int64", "DivRem") => name,
                ("System.String", "Create" or "Split") => name,
                ("System.Int32", "Parse") when def.Parameters[0].ParameterType.Name == "ReadOnlySpan`1" => name,
                ("System.TimeSpan", "FromSeconds" or "FromMilliseconds") => name,
                ("System.TimeSpan", "get_TotalSeconds") => "TotalSeconds",
                ("System.Xml.Linq.XElement", "Load") => name,
                ("System.Type", "op_Equality") => "TypeEquals",
                _ => null
            };
            if (type == "System.Runtime.CompilerServices.RuntimeHelpers" && name == "EnsureSufficientExecutionStack" &&
               owner.Name == "PrintMembers")
            {
                // Synthetic record formatting. CLR 2 has no equivalent stack probe.
                ins.OpCode = OpCodes.Nop; ins.Operand = null; Changes++;
            }
            if (helper == null) continue;
            var signature = def.Parameters.Select(p => Key(p.ParameterType));
            if (def.HasThis) signature = signature.Prepend(type + (def.DeclaringType.IsValueType ? "&" : ""));
            var match = library.Methods.SingleOrDefault(m => m.Name == helper && m.GenericParameters.Count == def.GenericParameters.Count &&
                m.Parameters.Select(p => Key(p.ParameterType)).SequenceEqual(signature) &&
                (Key(m.ReturnType) == Key(def.ReturnType) || helper == "ToList"));
            if (match == null) continue;
            MethodReference call = module.ImportReference(match);
            if (method is GenericInstanceMethod generic)
            {
                var replacement = new GenericInstanceMethod(call);
                foreach (var arg in generic.GenericArguments) replacement.GenericArguments.Add(arg);
                call = replacement;
            }
            ins.OpCode = OpCodes.Call;
            ins.Operand = call;
            Changes++;
        }
    }

    static readonly Dictionary<Code, OpCode> LongBranch = typeof(OpCodes).GetFields()
        .Select(f => (OpCode)f.GetValue(null)!).Where(op => op.OperandType == OperandType.InlineBrTarget)
        .ToDictionary(op => Enum.Parse<Code>(op.Code + "_S"));
    internal static int? Constant(Instruction i) => i.OpCode.Code switch
    {
        Code.Ldc_I4 or Code.Ldc_I4_S => Convert.ToInt32(i.Operand),
        >= Code.Ldc_I4_0 and <= Code.Ldc_I4_8 => i.OpCode.Code - Code.Ldc_I4_0,
        _ => null
    };

    static bool SameLength(Instruction a, Instruction b)
    {
        if (Constant(a) is int n) return n == Constant(b);
        return a.OpCode == b.OpCode && a.Operand == b.Operand &&
            a.OpCode.Code is Code.Ldloc or Code.Ldloc_S or >= Code.Ldloc_0 and <= Code.Ldloc_3 or
                Code.Ldarg or Code.Ldarg_S or >= Code.Ldarg_0 and <= Code.Ldarg_3;
    }

    void LowerStackBuffer(Instruction alloc, MethodDefinition owner)
    {
        // Roslyn emits byte count, conv.u, localloc, element count, newobj Span<T>(void*, int).
        // Require the complete pattern. Unknown pointer flows must fail the build.
        var size = alloc.Previous.Previous;
        var length = alloc.Next;
        var construct = length.Next;
        bool typed = alloc.Previous.OpCode == OpCodes.Mul_Ovf_Un && size.OpCode == OpCodes.Sizeof &&
            size.Previous.OpCode == OpCodes.Conv_U && SameLength(size.Previous.Previous, length);
        if ((!typed && (alloc.Previous.OpCode != OpCodes.Conv_U || Constant(size) == null || Constant(length) == null)) ||
           construct.OpCode != OpCodes.Newobj || construct.Operand is not MethodReference ctor ||
           ctor.DeclaringType is not GenericInstanceType generic || generic.ElementType.FullName != "System.Span`1" ||
           ctor.Parameters.Count != 2 || !ctor.Parameters[0].ParameterType.IsPointer)
            throw new NotSupportedException(owner.FullName + " has non-constant stack allocation");
        var element = generic.GenericArguments[0];
        int stride = typed ? 0 : element.MetadataType switch
        {
            MetadataType.Byte or MetadataType.SByte => 1,
            MetadataType.Char or MetadataType.Int16 or MetadataType.UInt16 => 2,
            MetadataType.Int32 or MetadataType.UInt32 or MetadataType.Single => 4,
            MetadataType.Int64 or MetadataType.UInt64 or MetadataType.Double => 8,
            _ => throw new NotSupportedException(element.FullName)
        };
        if (typed)
        {
            if (((TypeReference)size.Operand).FullName != element.FullName) throw new NotSupportedException(owner.FullName);
            foreach (var i in new[] { size.Previous.Previous, size.Previous }) { i.OpCode = OpCodes.Nop; i.Operand = null; }
        }
        else if (Constant(size) != checked(Constant(length) * stride)) throw new NotSupportedException(owner.FullName);
        foreach (var i in new[] { size, alloc.Previous, alloc }) { i.OpCode = OpCodes.Nop; i.Operand = null; }
        var arrayCtor = new MethodReference(".ctor", module.TypeSystem.Void, generic) { HasThis = true };
        arrayCtor.Parameters.Add(new ParameterDefinition(new ArrayType(generic.ElementType.GenericParameters[0])));
        construct.OpCode = OpCodes.Newarr; construct.Operand = element;
        owner.Body.GetILProcessor().InsertAfter(construct, Instruction.Create(OpCodes.Newobj, arrayCtor));
        Changes++;
    }
}
