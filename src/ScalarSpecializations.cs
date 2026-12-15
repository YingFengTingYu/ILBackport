using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

// A generic definition has only one field list. Keep it for dense uses and
// give each padded instantiation its own fixed record, including actual gaps.
sealed class ScalarSpecializations(ModuleDefinition module)
{
    readonly Dictionary<string, TypeDefinition> replacements = [];
    readonly HashSet<TypeDefinition> templates = [];
    readonly Dictionary<TypeDefinition, Dictionary<FieldDefinition, FieldDefinition>> fields = [];
    readonly Dictionary<TypeDefinition, Dictionary<MethodDefinition, MethodDefinition>> methods = [];

    public Dictionary<string, string> Apply()
    {
        if (replacements.Count == 0) return [];
        var types = module.GetTypes().ToArray();
        new ExternalTypes(module, [], this).Rebind(types, types.SelectMany(t => t.Methods));
        foreach (var t in replacements.Values)
        {
            var duplicate = t.Methods.GroupBy(m => m.FullName).FirstOrDefault(g => g.Count() > 1);
            if (duplicate != null) throw new InvalidDataException("Ambiguous specialized method " + duplicate.Key);
        }
        return replacements.ToDictionary(p => p.Key, p => p.Value.FullName);
    }

    public TypeDefinition? Find(TypeReference type, TypeDefinition? owner)
    {
        if (type is not GenericInstanceType instance || instance.ElementType is not TypeDefinition def ||
            !templates.Contains(def)) return null;
        if (instance.ContainsGenericParameter && !(owner == def && IsSelf(instance, def)))
            throw new InvalidDataException("Open use of specialized scalar " + instance + " in " + owner);
        return replacements.GetValueOrDefault(type.FullName);
    }

    public FieldDefinition Field(TypeDefinition closed, FieldReference f) =>
        f.Resolve() is { } source && fields[closed].TryGetValue(source, out var result) ? result :
        throw new InvalidDataException("Unresolved specialized field " + f);

    public MethodDefinition Method(TypeDefinition closed, MethodReference m) =>
        m.Resolve() is { } source && methods[closed].TryGetValue(source, out var result) ? result :
        throw new InvalidDataException("Unresolved specialized method " + m);

    static bool IsSelf(TypeReference t, TypeDefinition owner) => t == owner ||
        t is GenericInstanceType g && g.ElementType == owner && g.GenericArguments.SequenceEqual(owner.GenericParameters);

    public TypeDefinition Create(GenericInstanceType type, TypeDefinition source, Func<TypeReference, TypeReference> bind,
        bool hasWriter)
    {
        InvalidDataException Bad(string reason) => new("Cannot specialize managed scalar " + type + ": " + reason);
        if (source.Module != module || source.DeclaringType?.HasGenericParameters == true ||
            source.HasNestedTypes || source.HasEvents || source.HasSecurityDeclarations ||
            source.Interfaces.Count != (hasWriter ? 1 : 0) || source.Fields.Any(f => f.IsStatic || f.HasMarshalInfo))
            throw Bad("requires a local data record without static fields, events, nested types or interfaces");

        string suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(type.FullName)), 0, 8);
        string name = source.Name.Split('`')[0] + "__Scalar_" + suffix;
        var siblings = source.DeclaringType?.NestedTypes ?? module.Types;
        if (siblings.Any(t => t.Namespace == source.Namespace && t.Name == name)) throw Bad("type name collision");
        var record = new TypeDefinition(source.Namespace, name, source.Attributes, source.BaseType);
        if (source.HasLayoutInfo) { record.PackingSize = source.PackingSize; record.ClassSize = source.ClassSize; }
        siblings.Add(record);
        templates.Add(source);
        replacements.Add(type.FullName, record);
        var fieldMap = fields[record] = [];
        var methodMap = methods[record] = [];
        CopyAttributes(source, record);
        foreach (var field in source.Fields)
        {
            var copy = new FieldDefinition(field.Name, field.Attributes, bind(field.FieldType));
            record.Fields.Add(copy);
            fieldMap.Add(field, copy);
            CopyAttributes(field, copy);
        }
        foreach (var method in source.Methods)
        {
            if (hasWriter && method.Name == "ILBackport.IScalarSnapshot.WriteScalar") continue;
            if (!method.HasBody || method.IsStatic || method.HasGenericParameters || method.IsVirtual ||
                method.HasOverrides || method.HasSecurityDeclarations || method.Body.HasExceptionHandlers)
                throw Bad("unsupported record method " + method);
            var copy = new MethodDefinition(method.Name, method.Attributes, Bound(method.ReturnType))
                { ImplAttributes = method.ImplAttributes };
            record.Methods.Add(copy);
            methodMap.Add(method, copy);
            CopyAttributes(method, copy);
            CopyAttributes(method.MethodReturnType, copy.MethodReturnType);
            foreach (var p in method.Parameters)
            {
                if (p.HasMarshalInfo) throw Bad("marshaled parameter in " + method);
                var arg = new ParameterDefinition(p.Name, p.Attributes, Bound(p.ParameterType));
                if (p.HasConstant) arg.Constant = p.Constant;
                copy.Parameters.Add(arg);
                CopyAttributes(p, arg);
            }
        }
        foreach (var property in source.Properties)
        {
            if (property.HasParameters || property.HasOtherMethods) throw Bad("unsupported property " + property);
            var copy = new PropertyDefinition(property.Name, property.Attributes, Bound(property.PropertyType));
            if (property.GetMethod != null) copy.GetMethod = methodMap[property.GetMethod];
            if (property.SetMethod != null) copy.SetMethod = methodMap[property.SetMethod];
            record.Properties.Add(copy);
            CopyAttributes(property, copy);
        }
        foreach (var (method, copy) in methodMap)
        {
            copy.Body.InitLocals = method.Body.InitLocals;
            foreach (var v in method.Body.Variables) copy.Body.Variables.Add(new VariableDefinition(Bound(v.VariableType)));
            var instructions = method.Body.Instructions.ToDictionary(i => i, _ => Instruction.Create(OpCodes.Nop));
            foreach (var i in method.Body.Instructions)
            {
                var cloned = instructions[i];
                cloned.OpCode = i.OpCode;
                cloned.Operand = i.Operand switch
                {
                    ParameterDefinition p => p.Index < 0 ? copy.Body.ThisParameter : copy.Parameters[p.Index],
                    VariableDefinition v => copy.Body.Variables[v.Index],
                    Instruction label => instructions[label],
                    Instruction[] labels => labels.Select(l => instructions[l]).ToArray(),
                    TypeReference t => Bound(t),
                    FieldReference f when IsSelf(f.DeclaringType, source) => Field(record, f),
                    MethodReference m when IsSelf(m.DeclaringType, source) => Method(record, m),
                    MemberReference member when member.ContainsGenericParameter => throw Bad("open operand " + member),
                    CallSite => throw Bad("indirect call"),
                    _ => i.Operand
                };
                copy.Body.Instructions.Add(cloned);
            }
        }
        return record;

        TypeReference Bound(TypeReference t)
        {
            if (IsSelf(t, source)) return record;
            if (t is ByReferenceType r) return new ByReferenceType(Bound(r.ElementType));
            if (t is ArrayType { IsVector: true } a) return new ArrayType(Bound(a.ElementType));
            return bind(t);
        }

        void CopyAttributes(ICustomAttributeProvider from, ICustomAttributeProvider to)
        {
            foreach (var attr in from.CustomAttributes)
            {
                if (attr.AttributeType.ContainsGenericParameter) throw Bad("open attribute " + attr.AttributeType);
                to.CustomAttributes.Add(attr);
            }
        }
    }
}
