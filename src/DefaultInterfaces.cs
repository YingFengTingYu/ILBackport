using Mono.Cecil;
using Mono.Cecil.Cil;

static class DefaultInterfaces
{
    static TypeReference Bind(TypeReference t, TypeReference contract)
    {
        if (contract is not GenericInstanceType g) return t;
        if (t is GenericParameter p && p.Type == GenericParameterType.Type) return g.GenericArguments[p.Position];
        if (t is ByReferenceType r) return new ByReferenceType(Bind(r.ElementType, contract));
        if (t is ArrayType a && a.IsVector) return new ArrayType(Bind(a.ElementType, contract));
        if (t is GenericInstanceType instance)
        {
            var result = new GenericInstanceType(instance.ElementType);
            foreach (var arg in instance.GenericArguments) result.GenericArguments.Add(Bind(arg, contract));
            return result;
        }
        return t;
    }

    static GenericInstanceType Close(TypeDefinition t, IEnumerable<TypeReference> args)
    {
        var result = new GenericInstanceType(t);
        foreach (var arg in args) result.GenericArguments.Add(arg);
        return result;
    }

    static MethodReference On(MethodDefinition method, TypeReference owner)
    {
        var result = new MethodReference(method.Name, method.ReturnType, owner) { HasThis = method.HasThis };
        foreach (var p in method.Parameters) result.Parameters.Add(new ParameterDefinition(p.ParameterType));
        return result;
    }

    static bool Implemented(TypeDefinition type, TypeReference contract, MethodDefinition slot)
    {
        for (TypeDefinition? t = type; t != null; t = t.BaseType?.GetElementType() as TypeDefinition)
        foreach (var m in t.Methods)
        {
            if (m.Overrides.Any(o => o.Name == slot.Name && o.DeclaringType.FullName == contract.FullName &&
                o.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(slot.Parameters.Select(p => p.ParameterType.FullName)))) return true;
            if (!m.IsStatic && m.IsPublic && m.Name == slot.Name &&
                m.ReturnType.FullName == Bind(slot.ReturnType, contract).FullName &&
                m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(slot.Parameters.Select(p => Bind(p.ParameterType, contract).FullName))) return true;
        }
        return false;
    }

    // Separate projects consume contracts from an already lowered dependency.
    // Reuse its default bodies, adding missing explicit slots to the consumer.
    public static int LowerReferences(ModuleDefinition module, Target target, Profile profile)
    {
        int count = 0;
        foreach (var type in module.GetTypes().Where(t => !t.IsInterface))
        foreach (var item in type.Interfaces)
        {
            var iface = item.InterfaceType;
            if (iface is TypeSpecification || !profile.References.Contains(iface.Scope.Name)) continue;
            var contract = target.Assemblies[iface.Scope.Name].MainModule.GetType(iface.FullName);
            var helpers = contract?.NestedTypes.SingleOrDefault(t => t.Name == "<DefaultMethods>" && t.IsNestedPublic);
            if (helpers == null || contract == null || !contract.IsInterface || contract.HasGenericParameters) continue;
            foreach (var slot in contract.Methods.Where(m => m.IsVirtual && m.IsAbstract && !m.HasGenericParameters))
            {
                if (Implemented(type, iface, slot)) continue;
                var helper = helpers.Methods.SingleOrDefault(m => m.IsPublic && m.IsStatic && !m.HasGenericParameters &&
                    m.Name == slot.Name && m.ReturnType.FullName == slot.ReturnType.FullName &&
                    m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(
                        slot.Parameters.Select(p => p.ParameterType.FullName).Prepend(contract.FullName)));
                if (helper == null) continue;
                var forward = new MethodDefinition(iface.FullName + "." + slot.Name, MethodAttributes.Private |
                    MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot | MethodAttributes.HideBySig,
                    module.ImportReference(slot.ReturnType));
                foreach (var p in slot.Parameters) forward.Parameters.Add(new ParameterDefinition(module.ImportReference(p.ParameterType)));
                type.Methods.Add(forward);
                forward.Overrides.Add(module.ImportReference(slot));
                var il = forward.Body.GetILProcessor();
                il.Emit(OpCodes.Ldarg_0);
                if (type.IsValueType)
                {
                    TypeReference self = type.HasGenericParameters ? Close(type, type.GenericParameters) : type;
                    il.Emit(OpCodes.Ldobj, self);
                    il.Emit(OpCodes.Box, self);
                }
                foreach (var p in forward.Parameters) il.Emit(OpCodes.Ldarg, p);
                il.Emit(OpCodes.Call, module.ImportReference(helper));
                il.Emit(OpCodes.Ret);
                count++;
            }
        }
        return count;
    }

    public static int Lower(ModuleDefinition module)
    {
        int count = 0;
        var types = module.GetTypes().ToArray();
        foreach (var contract in types.Where(t => t.IsInterface))
        {
            var methods = contract.Methods.Where(m => m.HasBody && m.IsPublic && m.IsVirtual &&
                !m.IsStatic && !m.HasGenericParameters && !m.HasOverrides).ToArray();
            if (methods.Length == 0 || contract.GenericParameters.Any(p => p.HasConstraints)) continue;
            var helpers = new TypeDefinition("", "<DefaultMethods>", TypeAttributes.NestedPublic |
                TypeAttributes.Sealed | TypeAttributes.Abstract, module.TypeSystem.Object);
            foreach (var p in contract.GenericParameters) helpers.GenericParameters.Add(
                new GenericParameter(p.Name, helpers) { Attributes = p.Attributes & GenericParameterAttributes.SpecialConstraintMask });
            contract.NestedTypes.Add(helpers);
            foreach (var slot in methods)
            {
                // Retain the interface token for callvirt. Its old body is now static,
                // with an explicit receiver in argument zero, preserving ldarg indices.
                TypeReference receiver = contract.HasGenericParameters ? Close(contract, helpers.GenericParameters) : contract;
                var helper = new MethodDefinition(slot.Name, MethodAttributes.Public | MethodAttributes.Static,
                    Bind(slot.ReturnType, receiver));
                helpers.Methods.Add(helper);
                helper.Parameters.Add(new ParameterDefinition(receiver));
                foreach (var p in slot.Parameters) helper.Parameters.Add(new ParameterDefinition(Bind(p.ParameterType, receiver)));
                var source = slot.Body!;
                var body = helper.Body;
                body.InitLocals = source.InitLocals;
                foreach (var v in source.Variables) body.Variables.Add(v);
                foreach (var i in source.Instructions)
                {
                    if (i.Operand is ParameterDefinition p) i.Operand = helper.Parameters[p.Index + 1];
                    body.Instructions.Add(i);
                }
                foreach (var eh in source.ExceptionHandlers) body.ExceptionHandlers.Add(eh);
                slot.Body = null;
                slot.IsAbstract = true;
                foreach (var type in types.Where(t => !t.IsInterface))
                foreach (var item in type.Interfaces.Where(i => i.InterfaceType.GetElementType() == contract))
                {
                    var iface = item.InterfaceType;
                    if (Implemented(type, iface, slot)) continue;
                    var forward = new MethodDefinition(iface.FullName + "." + slot.Name, MethodAttributes.Private |
                        MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot | MethodAttributes.HideBySig,
                        Bind(slot.ReturnType, iface));
                    foreach (var p in slot.Parameters) forward.Parameters.Add(new ParameterDefinition(Bind(p.ParameterType, iface)));
                    type.Methods.Add(forward);
                    forward.Overrides.Add(iface == contract ? slot : On(slot, iface));
                    var il = forward.Body.GetILProcessor();
                    il.Emit(OpCodes.Ldarg_0);
                    if (type.IsValueType)
                    {
                        TypeReference self = type.HasGenericParameters ? Close(type, type.GenericParameters) : type;
                        il.Emit(OpCodes.Ldobj, self);
                        il.Emit(OpCodes.Box, self);
                    }
                    foreach (var p in forward.Parameters) il.Emit(OpCodes.Ldarg, p);
                    il.Emit(OpCodes.Call, iface is GenericInstanceType g ? On(helper, Close(helpers, g.GenericArguments)) : helper);
                    il.Emit(OpCodes.Ret);
                }
                count++;
            }
        }
        return count;
    }
}
