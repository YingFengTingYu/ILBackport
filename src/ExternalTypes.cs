using Mono.Cecil;

// A package can contain both API definitions supplied by Legacy and other
// implementations we need. Rebind the retained IL to a single type identity.
sealed class ExternalTypes(ModuleDefinition module, Dictionary<TypeDefinition, TypeDefinition> map,
    ScalarSpecializations? records = null)
{
    TypeDefinition? owner;

    TypeReference Bind(TypeReference t)
    {
        if (t is TypeDefinition d && map.TryGetValue(d, out var to)) return module.ImportReference(to);
        if (t is not TypeSpecification s) return t;
        if (s is FunctionPointerType) throw new InvalidDataException("Function pointers cannot be externalized.");
        var item = Bind(s.ElementType);
        if (s is GenericInstanceType g)
        {
            if (records?.Find(g, owner) is { } closed) return closed;
            var result = new GenericInstanceType(item);
            foreach (var arg in g.GenericArguments) result.GenericArguments.Add(Bind(arg));
            if (records != null && item == g.ElementType && result.GenericArguments.SequenceEqual(g.GenericArguments))
                return g;
            return result;
        }
        if (item == s.ElementType && s is not IModifierType) return t;
        return s switch
        {
            ByReferenceType => new ByReferenceType(item),
            PointerType => new PointerType(item),
            ArrayType { IsVector: true } => new ArrayType(item),
            PinnedType => new PinnedType(item),
            RequiredModifierType req => new RequiredModifierType(Bind(req.ModifierType), item),
            OptionalModifierType opt => new OptionalModifierType(Bind(opt.ModifierType), item),
            _ => throw new InvalidDataException("Unsupported external signature " + t)
        };
    }

    MethodReference BindMethod(MethodReference m)
    {
        if (m is GenericInstanceMethod call)
        {
            var result = new GenericInstanceMethod(BindMethod(call.ElementMethod));
            foreach (var arg in call.GenericArguments) result.GenericArguments.Add(Bind(arg));
            return result;
        }
        if (m is MethodDefinition def)
        {
            if (!map.TryGetValue(def.DeclaringType, out var to)) return def;
            var resolved = to.Methods.SingleOrDefault(x => x.IsPublic && x.FullName == def.FullName);
            if (resolved == null) throw new InvalidDataException("Missing external method " + def.FullName);
            return module.ImportReference(resolved);
        }
        if (records?.Find(m.DeclaringType, owner) is { } closed) return records.Method(closed, m);
        m.DeclaringType = Bind(m.DeclaringType);
        m.ReturnType = Bind(m.ReturnType);
        foreach (var p in m.Parameters) p.ParameterType = Bind(p.ParameterType);
        return m;
    }

    public void Rebind(IEnumerable<TypeDefinition> types, IEnumerable<MethodDefinition> methods)
    {
        foreach (var t in types)
        {
            owner = t;
            if (records != null)
            {
                foreach (var p in t.Properties)
                    foreach (var a in p.Parameters) a.ParameterType = Bind(a.ParameterType);
                Constraints(t);
            }
            if (t.BaseType != null) t.BaseType = Bind(t.BaseType);
            foreach (var i in t.Interfaces) i.InterfaceType = Bind(i.InterfaceType);
            foreach (var f in t.Fields) f.FieldType = Bind(f.FieldType);
            foreach (var p in t.Properties) p.PropertyType = Bind(p.PropertyType);
            foreach (var e in t.Events) e.EventType = Bind(e.EventType);
        }
        foreach (var m in methods)
        {
            owner = m.DeclaringType;
            if (records != null) Constraints(m);
            m.ReturnType = Bind(m.ReturnType);
            foreach (var p in m.Parameters) p.ParameterType = Bind(p.ParameterType);
            for (int i = 0; i < m.Overrides.Count; i++) m.Overrides[i] = BindMethod(m.Overrides[i]);
            if (!m.HasBody) continue;
            foreach (var v in m.Body.Variables) v.VariableType = Bind(v.VariableType);
            foreach (var h in m.Body.ExceptionHandlers)
                if (h.CatchType != null) h.CatchType = Bind(h.CatchType);
            foreach (var ins in m.Body.Instructions)
            {
                switch (ins.Operand)
                {
                    case TypeReference t: ins.Operand = Bind(t); break;
                    case MethodReference call: ins.Operand = BindMethod(call); break;
                    case FieldDefinition f when map.ContainsKey(f.DeclaringType):
                        throw new InvalidDataException("Cannot redirect field " + f);
                    case FieldReference f when f is not FieldDefinition:
                        if (records?.Find(f.DeclaringType, owner) is { } closed)
                        {
                            ins.Operand = records.Field(closed, f);
                            break;
                        }
                        f.DeclaringType = Bind(f.DeclaringType);
                        f.FieldType = Bind(f.FieldType);
                        break;
                }
            }
        }
        void Constraints(IGenericParameterProvider provider)
        {
            foreach (var p in provider.GenericParameters)
            foreach (var constraint in p.Constraints) constraint.ConstraintType = Bind(constraint.ConstraintType);
        }
    }
}
