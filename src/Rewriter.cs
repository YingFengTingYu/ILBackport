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
            // Legacy verifiers reject stores to initonly backing fields from an init accessor.
            // Keep the IsExternalInit modreq on the public setter.
            if (ins.OpCode.Code == Code.Stfld && owner.IsSetter &&
                owner.ReturnType is RequiredModifierType modifier &&
                modifier.ModifierType.FullName == "System.Runtime.CompilerServices.IsExternalInit" &&
                ins.Operand is FieldDefinition { IsPrivate: true, IsInitOnly: true } field && field.DeclaringType == owner.DeclaringType)
            {
                field.IsInitOnly = false;
                Changes++;
            }
            if (ins.OpCode.Code == Code.Localloc) LowerStackBuffer(ins, owner);
            if (ins.Operand is not MethodReference method) continue;
            var def = method.GetElementMethod();
            string type = def.DeclaringType.FullName;
            string name = def.Name;
            string? helper = (type, name) switch
            {
                ("System.Math", "Clamp" or "BigMul") => name,
                ("System.ArgumentNullException", "ThrowIfNull") => name,
                ("System.ArgumentOutOfRangeException", "ThrowIfNegativeOrZero") => name,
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
                Key(m.ReturnType) == Key(def.ReturnType));
            if (match == null) throw new NotSupportedException(def.FullName);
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

    static int? Constant(Instruction i) => i.OpCode.Code switch
    {
        Code.Ldc_I4 or Code.Ldc_I4_S => Convert.ToInt32(i.Operand),
        >= Code.Ldc_I4_0 and <= Code.Ldc_I4_8 => i.OpCode.Code - Code.Ldc_I4_0,
        _ => null
    };

    void LowerStackBuffer(Instruction alloc, MethodDefinition owner)
    {
        // Roslyn emits byte count, conv.u, localloc, element count, newobj Span<T>(void*, int).
        // Require the complete pattern. Unknown pointer flows must fail the build.
        var size = alloc.Previous.Previous;
        var length = alloc.Next;
        var construct = length.Next;
        if (alloc.Previous.OpCode != OpCodes.Conv_U || Constant(size) == null || Constant(length) == null ||
           construct.OpCode != OpCodes.Newobj || construct.Operand is not MethodReference ctor ||
           ctor.DeclaringType is not GenericInstanceType generic || generic.ElementType.FullName != "System.Span`1" ||
           ctor.Parameters.Count != 2 || !ctor.Parameters[0].ParameterType.IsPointer)
            throw new NotSupportedException(owner.FullName + " has non-constant stack allocation");
        var element = generic.GenericArguments[0];
        int stride = element.MetadataType switch
        {
            MetadataType.Byte or MetadataType.SByte => 1,
            MetadataType.Char or MetadataType.Int16 or MetadataType.UInt16 => 2,
            MetadataType.Int32 or MetadataType.UInt32 or MetadataType.Single => 4,
            MetadataType.Int64 or MetadataType.UInt64 or MetadataType.Double => 8,
            _ => throw new NotSupportedException(element.FullName)
        };
        if (Constant(size) != checked(Constant(length) * stride)) throw new InvalidDataException(owner.FullName);
        foreach (var i in new[] { size, alloc.Previous, alloc }) { i.OpCode = OpCodes.Nop; i.Operand = null; }
        var arrayCtor = new MethodReference(".ctor", module.TypeSystem.Void, generic) { HasThis = true };
        arrayCtor.Parameters.Add(new ParameterDefinition(new ArrayType(generic.ElementType.GenericParameters[0])));
        construct.OpCode = OpCodes.Newarr; construct.Operand = element;
        owner.Body.GetILProcessor().InsertAfter(construct, Instruction.Create(OpCodes.Newobj, arrayCtor));
        Changes++;
    }
}
