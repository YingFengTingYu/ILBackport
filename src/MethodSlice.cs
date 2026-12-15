using Mono.Cecil;
using Mono.Cecil.Cil;

// Explicit, closed-world library slice. Do not infer reflection roots.
// Keep the original field layout, interface slots, delegates and initializers.
sealed class MethodSlice(ModuleDefinition module, Target target)
{
    readonly Dictionary<TypeDefinition, TypeDefinition> external = [];
    readonly HashSet<MethodDefinition> unused = [];
    readonly HashSet<TypeDefinition> types = [];
    readonly HashSet<MethodDefinition> methods = [];
    readonly Queue<MethodDefinition> pending = new();

    void Type(TypeReference? reference)
    {
        if (reference == null || reference.IsGenericParameter) return;
        if (reference is GenericInstanceType generic)
            foreach (var a in generic.GenericArguments) Type(a);
        if (reference is IModifierType modifier) Type(modifier.ModifierType);
        if (reference is FunctionPointerType pointer) { Signature(pointer); return; }
        if (reference is TypeSpecification spec) { Type(spec.ElementType); return; }
        if (reference.Scope != module) return;
        var type = reference as TypeDefinition ?? reference.Resolve() ??
            throw new InvalidDataException("Unresolved local type " + reference);
        if (external.ContainsKey(type) || !types.Add(type)) return;
        Type(type.DeclaringType);
        Type(type.BaseType);
        Attr(type);
        Generics(type);
        foreach (var i in type.Interfaces) { Type(i.InterfaceType); Attr(i); }
        foreach (var field in type.Fields) { Type(field.FieldType); Attr(field); }
        foreach (var m in type.Methods)
            if (m.IsVirtual || m.HasOverrides || m.Name == ".cctor" && !unused.Contains(m) || type.IsInterface ||
                type.BaseType?.FullName == "System.MulticastDelegate") Keep(m);
    }

    void Generics(IGenericParameterProvider p)
    {
        foreach (var t in p.GenericParameters)
        {
            Attr(t);
            foreach (var c in t.Constraints) { Type(c.ConstraintType); Attr(c); }
        }
    }

    void Attr(ICustomAttributeProvider p)
    {
        foreach (var a in p.CustomAttributes)
        {
            Method(a.Constructor);
            // Named attribute values are set through reflection on load.
            if (a.AttributeType is TypeDefinition local)
                foreach (var m in local.Methods.Where(m => m.IsSetter || m.IsGetter)) Keep(m);
        }
    }

    void Signature(IMethodSignature site)
    {
        Type(site.ReturnType);
        foreach (var p in site.Parameters) Type(p.ParameterType);
    }

    void Method(MethodReference call)
    {
        Type(call.DeclaringType);
        if (call is GenericInstanceMethod generic)
            foreach (var a in generic.GenericArguments) Type(a);
        Signature(call);
        if (call.DeclaringType.IsArray || call.DeclaringType.GetElementType() is not TypeDefinition owner ||
            owner.Module != module || external.ContainsKey(owner)) return;
        Keep(call as MethodDefinition ?? call.Resolve() ??
            throw new InvalidDataException("Unresolved method in slice: " + call.FullName));
    }

    void Keep(MethodDefinition method)
    {
        if (method.Module == module && methods.Add(method)) pending.Enqueue(method);
    }

    void Scan(MethodDefinition m)
    {
        Type(m.DeclaringType);
        Signature(m);
        Attr(m);
        Attr(m.MethodReturnType);
        Generics(m);
        foreach (var p in m.Parameters) Attr(p);
        foreach (var slot in m.Overrides) Method(slot);
        foreach (var p in m.DeclaringType.Properties)
            if (p.GetMethod == m || p.SetMethod == m) { Type(p.PropertyType); Attr(p); }
        foreach (var e in m.DeclaringType.Events)
            if (e.AddMethod == m || e.RemoveMethod == m || e.InvokeMethod == m)
            {
                Attr(e); Type(e.EventType);
                if (e.AddMethod != null) Keep(e.AddMethod);
                if (e.RemoveMethod != null) Keep(e.RemoveMethod);
                if (e.InvokeMethod != null) Keep(e.InvokeMethod);
            }
        if (!m.HasBody) return;
        foreach (var v in m.Body.Variables) Type(v.VariableType);
        foreach (var h in m.Body.ExceptionHandlers) Type(h.CatchType);
        foreach (var i in m.Body.Instructions)
        {
            switch (i.Operand)
            {
                case MethodReference call: Method(call); break;
                case FieldReference field: Type(field.DeclaringType); Type(field.FieldType); break;
                case TypeReference t: Type(t); break;
                case CallSite site: Signature(site); break;
            }
        }
    }

    public string[] Apply(Profile profile)
    {
        if (profile.MethodRoots.Length == 0)
        {
            if (profile.ExternalTypes.Length + profile.UnusedInitializers.Length + profile.EmptyArrayFields.Length > 0)
                throw new InvalidDataException("ExternalTypes and UnusedInitializers require explicit MethodRoots.");
            return [];
        }
        if (module.EntryPoint != null || profile.CompatibleOnly || profile.Include.Length != 0 ||
            profile.Exclude.Length != 0 || profile.OmitMembers.Count != 0 || profile.PointerSubset != null)
            throw new InvalidDataException("MethodRoots requires a strict library conversion without other selections.");
        var all = module.GetTypes().ToArray();
        foreach (var name in profile.EmptyArrayFields)
        {
            var field = all.SelectMany(t => t.Fields).SingleOrDefault(f => f.DeclaringType.FullName + "::" + f.Name == name);
            if (field is not { IsStatic: true, IsInitOnly: true, FieldType: ArrayType { IsVector: true,
                ElementType: GenericParameter { Position: 0, Type: GenericParameterType.Type } } } ||
                field.DeclaringType.GenericParameters.Count != 1)
                throw new InvalidDataException("Expected a static readonly T[] field " + name);
            int stores = 0, loads = 0;
            var empty = module.ImportReference(target.Assemblies["Legacy"].MainModule.GetType("ILBackport.Library")
                .Methods.Single(m => m.Name == "Empty" && m.GenericParameters.Count == 1));
            foreach (var m in all.SelectMany(t => t.Methods).Where(m => m.HasBody))
            foreach (var i in m.Body.Instructions)
            {
                if (i.Operand is not FieldReference f || f.Name != field.Name ||
                    f.DeclaringType.GetElementType() != field.DeclaringType) continue;
                if (i.OpCode == OpCodes.Stsfld && m.Name == ".cctor" && m.DeclaringType == field.DeclaringType &&
                    i.Previous.OpCode == OpCodes.Newarr && i.Previous.Operand == field.DeclaringType.GenericParameters[0] &&
                    Rewriter.Constant(i.Previous.Previous) == 0) { stores++; continue; }
                if (i.OpCode != OpCodes.Ldsfld || f.DeclaringType is not GenericInstanceType g)
                    throw new InvalidDataException("Unexpected use of " + name);
                var get = new GenericInstanceMethod(empty);
                get.GenericArguments.Add(g.GenericArguments[0]);
                i.OpCode = OpCodes.Call;
                i.Operand = get;
                loads++;
            }
            if (stores != 1 || loads == 0) throw new InvalidDataException("Bad empty array initialization " + name);
        }
        foreach (var name in profile.ExternalTypes)
        {
            if (module.GetType(name) is not { } from || !target.Owners.TryGetValue(name, out var asm) ||
                target.Assemblies[asm.Name].MainModule.GetType(name) is not { } to ||
                from.IsValueType != to.IsValueType || from.GenericParameters.Count != to.GenericParameters.Count)
                throw new InvalidDataException("No matching external type " + name);
            external.Add(from, to);
        }
        foreach (var name in profile.UnusedInitializers)
        {
            // Explicit opt-in only. The cctor may initialize one private or
            // internal field with a factory. Check every use before omitting.
            var init = module.GetType(name)?.Methods.SingleOrDefault(m => m.Name == ".cctor");
            if (init?.Body?.Instructions is not [{ OpCode.Code: Code.Call, Operand: MethodDefinition { IsStatic: true, HasParameters: false } },
                { OpCode.Code: Code.Stsfld, Operand: FieldDefinition f }, { OpCode.Code: Code.Ret }] ||
                f.DeclaringType != init.DeclaringType || !f.IsInitOnly ||
                !(f.IsPrivate || f.IsAssembly || f.DeclaringType.IsNotPublic))
                throw new InvalidDataException("Unsupported initializer " + name);
            unused.Add(init);
        }
        Type(module.GetType("<Module>"));
        Attr(module);
        Attr(module.Assembly);
        foreach (var root in profile.MethodRoots)
        {
            var matches = all.SelectMany(t => t.Methods).Where(m => m.FullName == root ||
                m.IsPublic && m.DeclaringType.FullName + "::" + m.Name == root).ToArray();
            if (matches.Length == 0) throw new InvalidDataException("Unknown method root " + root);
            foreach (var method in matches) Keep(method);
        }
        while (pending.TryDequeue(out var method)) Scan(method);
        foreach (var init in unused)
        {
            var field = (FieldReference)init.Body.Instructions[1].Operand;
            if (!types.Contains(init.DeclaringType) || methods.Contains(init) ||
                methods.Any(m => m.HasBody && m.Body.Instructions.Any(i => i.Operand is FieldReference f &&
                    f.DeclaringType.GetElementType() == field.DeclaringType && f.Name == field.Name)))
                throw new InvalidDataException("Initializer cannot be removed: " + init.FullName);
            init.DeclaringType.Fields.Remove((FieldDefinition)field);
        }
        if (external.Keys.Any(t => methods.Any(m => m.DeclaringType == t)))
            throw new InvalidDataException("A root cannot be externalized.");
        if (external.Count > 0) new ExternalTypes(module, external).Rebind(types, methods);
        var removed = all.SelectMany(t => t.Methods).Where(m => !methods.Contains(m)).Select(m => m.FullName).ToArray();
        foreach (var t in all.Reverse())
        {
            if (!types.Contains(t))
            {
                if (t.IsNested) t.DeclaringType.NestedTypes.Remove(t);
                else module.Types.Remove(t);
                continue;
            }
            foreach (var p in t.Properties.ToArray())
            {
                if (p.GetMethod != null && !methods.Contains(p.GetMethod)) p.GetMethod = null;
                if (p.SetMethod != null && !methods.Contains(p.SetMethod)) p.SetMethod = null;
                if (p.GetMethod == null && p.SetMethod == null) t.Properties.Remove(p);
            }
            foreach (var e in t.Events.ToArray())
                if (!methods.Contains(e.AddMethod) && !methods.Contains(e.RemoveMethod) && !methods.Contains(e.InvokeMethod))
                    t.Events.Remove(e);
            foreach (var m in t.Methods.Where(m => !methods.Contains(m)).ToArray()) t.Methods.Remove(m);
        }
        Console.WriteLine($"Selected {methods.Count} methods in {types.Count} types for {profile.MethodRoots.Length} roots.");
        return removed;
    }
}
