using Mono.Cecil;
using Mono.Cecil.Cil;

// Preserve value-type copy semantics, including copies nested in other structs.
// An array reference field would incorrectly alias the original after a copy.
static class InlineArrays
{
    static FieldDefinition[] Expand(TypeDefinition type, int length)
    {
        var field = type.Fields.Single(f => !f.IsStatic);
        field.IsAssembly = true;
        var fields = new FieldDefinition[length];
        fields[0] = field;
        for (int i = 1; i < length; i++)
        {
            fields[i] = new FieldDefinition("<Element>" + i, FieldAttributes.Assembly, field.FieldType);
            type.Fields.Add(fields[i]);
        }
        return fields;
    }

    // CLR 2's verifier rejects returning the address of a struct field from
    // an accessor. Keep the address on the caller's evaluation stack instead.
    static void Address(MethodDefinition method, Instruction call, TypeReference actual,
        FieldDefinition[] fields, bool first)
    {
        FieldReference Ref(FieldDefinition f) => new FieldReference(f.Name, f.FieldType, actual);
        if (first)
        {
            call.OpCode = OpCodes.Ldflda;
            call.Operand = Ref(fields[0]);
            return;
        }
        var il = method.Body.GetILProcessor();
        var next = call.Next;
        var cases = fields.Select(f => Instruction.Create(OpCodes.Ldflda, Ref(f))).ToArray();
        call.OpCode = OpCodes.Switch;
        call.Operand = cases;
        var module = method.Module;
        var error = new TypeReference("System", "IndexOutOfRangeException", module, module.TypeSystem.Object.Scope);
        il.InsertBefore(next, Instruction.Create(OpCodes.Pop));
        il.InsertBefore(next, Instruction.Create(OpCodes.Newobj, new MethodReference(".ctor", module.TypeSystem.Void, error) { HasThis = true }));
        il.InsertBefore(next, Instruction.Create(OpCodes.Throw));
        foreach (var branch in cases)
        {
            il.InsertBefore(next, branch);
            il.InsertBefore(next, Instruction.Create(OpCodes.Br, next));
        }
    }

    static int Local(Instruction i) => i.OpCode.Code switch
    {
        >= Code.Stloc_0 and <= Code.Stloc_3 => i.OpCode.Code - Code.Stloc_0,
        >= Code.Ldloc_0 and <= Code.Ldloc_3 => i.OpCode.Code - Code.Ldloc_0,
        _ => (i.Operand as VariableDefinition)?.Index ?? -1
    };

    static bool FoldIndex(MethodDefinition method, Instruction create, int length, out Instruction call)
    {
        call = create;
        var store = create.Next;
        var addr = store?.Next;
        if (store == null || addr == null || !store.OpCode.Name.StartsWith("stloc", StringComparison.Ordinal) ||
            addr.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S) || Local(store) != Local(addr) ||
            Rewriter.Constant(create.Previous) != length) return false;
        // Only elide the compiler temporary when it is never read again.
        foreach (var i in method.Body.Instructions)
            if (i != store && i != addr && Local(i) == Local(store)) return false;
        int depth = 0;
        for (var i = addr.Next; i != null; i = i.Next)
        {
            if (i.OpCode.FlowControl is not (FlowControl.Next or FlowControl.Call)) return false;
            if (i.Operand is MethodReference target)
            {
                if (depth == 1 && target.Name == "get_Item" && target.HasThis &&
                    target.DeclaringType.FullName == addrType(method, addr).FullName)
                {
                    call = i;
                    foreach (var old in new[] { create.Previous, create, store, addr })
                    {
                        old.OpCode = OpCodes.Nop;
                        old.Operand = null;
                    }
                    return true;
                }
                depth -= target.Parameters.Count + (target.HasThis && i.OpCode != OpCodes.Newobj ? 1 : 0);
                if (depth < 0) return false;
                if (target.ReturnType.MetadataType != MetadataType.Void || i.OpCode == OpCodes.Newobj) depth++;
            }
            else
            {
                depth -= i.OpCode.StackBehaviourPop switch
                {
                    StackBehaviour.Pop0 => 0,
                    StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
                    StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_popi or StackBehaviour.Popref_popi or StackBehaviour.Popref_pop1 => 2,
                    _ => 10000
                };
                if (depth < 0) return false;
                depth += i.OpCode.StackBehaviourPush switch { StackBehaviour.Push0 => 0, StackBehaviour.Push1_push1 => 2, _ => 1 };
            }
        }
        return false;

        static TypeReference addrType(MethodDefinition m, Instruction i) => m.Body.Variables[Local(i)].VariableType;
    }

    public static Dictionary<TypeDefinition, string> Lower(ModuleDefinition module)
    {
        var buffers = new Dictionary<TypeDefinition, FieldDefinition[]>();
        var blocked = new Dictionary<TypeDefinition, string>();
        foreach (var type in module.GetTypes())
        {
            var attr = type.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.InlineArrayAttribute");
            if (attr == null || type.Fields.Count(f => !f.IsStatic) != 1 || !type.IsValueType) continue;
            int length = (int)attr.ConstructorArguments[0].Value;
            if (length is < 1 or > 1024) continue;
            buffers[type] = Expand(type, length);
            type.CustomAttributes.Remove(attr);
        }
        var details = module.GetType("<PrivateImplementationDetails>");
        if (details == null) return blocked;
        var helpers = details.Methods.Where(m => m.Name.StartsWith("InlineArray", StringComparison.Ordinal)).ToArray();
        foreach (var type in module.GetTypes())
        foreach (var method in type.Methods.Where(m => m.HasBody))
        foreach (var i in method.Body.Instructions.ToArray())
        {
            if (i.Operand is not GenericInstanceMethod spec || !helpers.Contains(spec.ElementMethod)) continue;
            var actual = spec.GenericArguments[0];
            var call = i;
            if (actual.GetElementType() is not TypeDefinition t || !buffers.TryGetValue(t, out var buffer) ||
                (spec.Name.Contains("Span") && !FoldIndex(method, i, buffer.Length, out call)))
            {
                blocked[type] = "Unsupported " + spec.Name + " in " + method.Name + " IL_" + i.Offset.ToString("X4");
                continue;
            }
            Address(method, call, actual, buffer, spec.Name.Contains("FirstElement"));
        }
        // Any surviving reference was recorded above as an error, so that
        // no output can contain a call to an erased helper.
        foreach (var helper in helpers)
        {
            details.Methods.Remove(helper);
            helper.DeclaringType = details; // Keep diagnostics readable for rejected callers.
        }
        return blocked;
    }
}
