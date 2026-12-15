using Mono.Cecil;
using Mono.Cecil.Cil;

// Explicit, closed-world library slice. Do not infer reflection roots.
// Keep the original field layout, interface slots, delegates and initializers.
sealed class MethodSlice(ModuleDefinition module, Target target)
{
    readonly Dictionary<TypeDefinition, TypeDefinition> external = [];
    readonly HashSet<TypeDefinition> types = [];
    readonly HashSet<TypeDefinition> staticOnly = [];
    readonly HashSet<MethodDefinition> methods = [];
    readonly HashSet<MethodDefinition> roots = [];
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
        if (type.IsNested && external.ContainsKey(type.DeclaringType))
            throw new InvalidDataException("Nested type needs an explicit external mapping: " + type.FullName);
        Type(type.DeclaringType);
        Type(type.BaseType);
        Attr(type);
        Generics(type);
        bool container = staticOnly.Contains(type);
        if (!container)
            foreach (var i in type.Interfaces) { Type(i.InterfaceType); Attr(i); }
        foreach (var field in type.Fields)
            if (!container || field.IsStatic) { Type(field.FieldType); Attr(field); }
        foreach (var m in type.Methods)
            if ((!container && (m.IsVirtual || m.HasOverrides)) || m.Name == ".cctor" || type.IsInterface ||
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
        if (staticOnly.Contains(method.DeclaringType) && !method.IsStatic)
            throw new InvalidDataException("Static slice requires instance method " + method.FullName);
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
                case FieldReference field:
                    if (field.DeclaringType is TypeDefinition container && staticOnly.Contains(container) && field.Resolve() is not { IsStatic: true })
                        throw new InvalidDataException("Static slice requires instance field " + field.FullName);
                    Type(field.DeclaringType); Type(field.FieldType); break;
                case TypeReference t: Type(t); break;
                case CallSite site: Signature(site); break;
            }
        }
    }

    static void CheckIntegerPattern(IEnumerable<MethodDefinition> methods)
    {
        foreach (var method in methods.Where(m => m.HasBody))
        foreach (var i in method.Body.Instructions)
        {
            if (i.Operand is not MethodReference { Name: ".ctor", DeclaringType.FullName: "System.Text.RegularExpressions.Regex" }) continue;
            if (i.OpCode.Code != Code.Newobj || i.Previous?.Operand is not MethodReference
                { FullName: "System.TimeSpan System.TimeSpan::FromMilliseconds(System.Double)" } ||
                i.Previous.Previous is not { OpCode.Code: Code.Ldc_R8, Operand: double timeout } || !(timeout > 0) ||
                i.Previous.Previous.Previous?.OpCode.Code != Code.Ldc_I4_8 ||
                i.Previous.Previous.Previous.Previous?.Operand is not @"^\s*(?:\+|\-)?[0-9]+\s*$" ||
                method.Body.Instructions.Any(x => x.Operand is Instruction a && a.Offset > i.Previous.Previous.Previous.Previous.Offset &&
                    a.Offset <= i.Offset || x.Operand is Instruction[] j && j.Any(t =>
                        t.Offset > i.Previous.Previous.Previous.Previous.Offset && t.Offset <= i.Offset)))
                throw new InvalidDataException("Unrecognized integer pattern in " + method.FullName);
        }
    }

    public string[] Apply(Profile profile)
    {
        foreach (var name in profile.ExternalTypes)
        {
            if (module.GetType(name) is not { } from || !target.Owners.TryGetValue(name, out var asm) ||
                target.Assemblies[asm.Name].MainModule.GetType(name) is not { } to ||
                from.IsValueType != to.IsValueType || from.GenericParameters.Count != to.GenericParameters.Count)
                throw new InvalidDataException("No matching external type " + name);
            external.Add(from, to);
        }
        if (!profile.SelectMethods)
        {
            if (profile.EmptyArrayFields.Length + profile.StaticContainers.Length > 0)
                throw new InvalidDataException("Additional method selection options require MethodRoots or PublicApiRoots.");
            // Internal compiler markers participate in modreq identity across
            // assemblies even when no member selection is requested.
            if (external.Count > 0)
            {
                foreach (var (from, to) in external)
                    if (from is not { IsNotPublic: true, IsAbstract: true, IsSealed: true, HasMethods: false,
                            HasFields: false, HasNestedTypes: false, HasInterfaces: false, HasGenericParameters: false,
                            BaseType.FullName: "System.Object" } || !to.IsAbstract || !to.IsSealed)
                        throw new InvalidDataException("Only empty internal static markers can be externalized without MethodRoots: " + from);
                new ExternalTypes(module, external).Rebind(module.GetTypes(), module.GetTypes().SelectMany(t => t.Methods));
                foreach (var marker in external.Keys) module.Types.Remove(marker);
            }
            if (profile.Types.GetValueOrDefault("System.Text.RegularExpressions.Regex") == "ILBackport.IntegerPattern")
                CheckIntegerPattern(module.GetTypes().SelectMany(t => t.Methods));
            return [];
        }
        if (module.EntryPoint != null || profile.CompatibleOnly || profile.Include.Length != 0 ||
            profile.Exclude.Length != 0 || profile.OmitMembers.Count != 0 || profile.PointerSubset != null)
            throw new InvalidDataException("Method selection requires a strict library conversion without other selections.");
        if (profile.PublicApiRoots && profile.StaticContainers.Length != 0)
            throw new InvalidDataException("PublicApiRoots cannot discard instance APIs with StaticContainers.");
        var all = module.GetTypes().ToArray();
        foreach (var name in profile.StaticContainers)
        {
            if (module.GetType(name) is not { IsSealed: true, HasGenericParameters: false, BaseType.FullName: "System.Object" } owner ||
                owner.Methods.Any(m => m.Name == "Finalize"))
                throw new InvalidDataException("Expected sealed static slice container " + name);
            staticOnly.Add(owner);
        }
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
        Type(module.GetType("<Module>"));
        Attr(module);
        Attr(module.Assembly);
        if (profile.PublicApiRoots)
        {
            // Include even enums and field-only structs. External ABI owners
            // provide their own nested types, never export local copies.
            bool Visible(TypeDefinition type) => !external.ContainsKey(type) &&
                (type.IsPublic || (type.IsNestedPublic || type.IsNestedFamily || type.IsNestedFamilyOrAssembly)
                    && Visible(type.DeclaringType));
            foreach (var type in all.Where(Visible))
            {
                Type(type);
                foreach (var m in type.Methods)
                    if (m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly) Keep(m);
            }
        }
        foreach (var root in profile.MethodRoots)
        {
            var matches = all.SelectMany(t => t.Methods).Where(m => m.FullName == root ||
                m.IsPublic && m.DeclaringType.FullName + "::" + m.Name == root).ToArray();
            if (matches.Length == 0) throw new InvalidDataException("Unknown method root " + root);
            foreach (var method in matches) { roots.Add(method); Keep(method); }
        }
        while (pending.TryDequeue(out var method)) Scan(method);
        if (profile.Types.GetValueOrDefault("System.Text.RegularExpressions.Regex") == "ILBackport.IntegerPattern")
            CheckIntegerPattern(methods);
        if (external.Keys.Any(t => methods.Any(m => m.DeclaringType == t)))
            throw new InvalidDataException("A root cannot be externalized.");
        if (external.Count > 0) new ExternalTypes(module, external).Rebind(types, methods);
        var removed = all.SelectMany(t => t.Methods).Where(m => !methods.Contains(m)).Select(m => m.FullName).ToList();
        foreach (var t in staticOnly)
        {
            if (!types.Contains(t)) throw new InvalidDataException("Unused static slice container " + t.FullName);
            t.Interfaces.Clear();
            t.IsAbstract = true;
            foreach (var field in t.Fields.Where(f => !f.IsStatic).ToArray())
            {
                removed.Add(field.FullName);
                t.Fields.Remove(field);
            }
        }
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
        Console.WriteLine($"Selected {methods.Count} methods in {types.Count} types for {profile.MethodRoots.Length} explicit roots" +
            (profile.PublicApiRoots ? " and the public API." : "."));
        return removed.ToArray();
    }

    // The byte-buffer pass removes a private handle and replaces calls to
    // pin helpers. Their leaf dependencies were reachable in the input IL
    // but may no longer have callers. Only prune in a closed method slice.
    public string[] RetireBufferHelpers(Profile profile)
    {
        if (profile.MethodRoots.Length == 0 || profile.PublicApiRoots ||
            profile.ArrayBuffers.Count == 0 && profile.ReadOnlyBytePins.Length == 0) return [];
        var all = module.GetTypes().SelectMany(t => t.Methods).ToArray();
        var candidates = all.Where(m => m.IsStatic && !m.IsSpecialName && !m.IsVirtual &&
            !roots.Contains(m) && methods.Contains(m) && (m.ReturnType.IsPointer ||
            m.Parameters.Any(p => p.ParameterType.IsPointer) ||
            profile.ReadOnlyBytePins.Contains(m.DeclaringType.FullName + "::" + m.Name))).ToHashSet();
        foreach (var m in all.Where(m => m.HasBody))
        foreach (var i in m.Body.Instructions)
            if (i.Operand is MethodReference reference &&
                reference.DeclaringType.GetElementType() is TypeDefinition owner && owner.Module == module)
                candidates.Remove(reference.GetElementMethod() as MethodDefinition ?? reference.Resolve());
        var removed = candidates.Select(m => m.FullName).ToArray();
        foreach (var m in candidates) m.DeclaringType.Methods.Remove(m);
        return removed;
    }
}
