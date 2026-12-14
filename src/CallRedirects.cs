using Mono.Cecil;
using Mono.Cecil.Cil;

// Resolve after type retargeting, so imported methods are checked against
// the exact assemblies and type identities that will be written to disk.
static class CallRedirects
{
    internal static void Apply(ModuleDefinition module, Target target, Profile profile)
    {
        if (profile.RedirectCalls.Count == 0) return;
        var destinations = profile.References.Append("Legacy").Distinct().SelectMany(name => target.Assemblies[name].MainModule.Types)
            .Where(t => t.IsPublic && !t.HasGenericParameters)
            .SelectMany(t => t.Methods)
            .Where(m => m.IsPublic && m.IsStatic && !m.IsConstructor)
            .ToLookup(m => m.FullName);
        var applied = new HashSet<string>();
        foreach (var method in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
        foreach (var ins in method.Body.Instructions)
        {
            if (ins.Operand is not MethodReference call) continue;
            var source = call.GetElementMethod();
            if (!profile.RedirectCalls.TryGetValue(source.FullName, out var name)) continue;
            var matches = destinations[name].ToArray();
            if (ins.OpCode.Code != Code.Call || source.HasThis || matches.Length != 1 ||
                source.CallingConvention != matches[0].CallingConvention ||
                source.GenericParameters.Count != matches[0].GenericParameters.Count ||
                matches[0].GenericParameters.Any(p => p.HasConstraints || p.Attributes != GenericParameterAttributes.NonVariant) ||
                !Signature(source).SequenceEqual(Signature(matches[0])))
                throw new InvalidDataException($"Invalid static redirection {source} -> {name} at {method}");
            MethodReference destination = module.ImportReference(matches[0]);
            if (call is GenericInstanceMethod instance)
            {
                var bound = new GenericInstanceMethod(destination);
                foreach (var argument in instance.GenericArguments) bound.GenericArguments.Add(argument);
                destination = bound;
            }
            ins.Operand = destination;
            applied.Add(source.FullName);
        }
        foreach (var name in profile.RedirectCalls.Keys.Except(applied))
            throw new InvalidDataException("No call to redirect: " + name);
    }

    static IEnumerable<(string Name, string Scope)> Signature(MethodReference method)
    {
        foreach (var type in method.Parameters.Select(p => p.ParameterType).Prepend(method.ReturnType))
        foreach (var part in Identities(type))
            yield return part;
    }

    static IEnumerable<(string Name, string Scope)> Identities(TypeReference type)
    {
        if (type is GenericParameter { Type: GenericParameterType.Method } slot)
        {
            yield return ("!!" + slot.Position, "");
            yield break;
        }
        if (type is GenericParameter || type.IsFunctionPointer || type.IsPointer || type is IModifierType)
            throw new InvalidDataException("Unsupported redirection signature " + type);
        yield return (type.FullName, type.Scope is AssemblyNameReference a ? a.FullName : type.Module.Assembly.Name.FullName);
        if (type is GenericInstanceType instance)
        {
            foreach (var arg in instance.GenericArguments)
            foreach (var id in Identities(arg)) yield return id;
        }
        else if (type is TypeSpecification spec)
            foreach (var id in Identities(spec.ElementType)) yield return id;
    }
}
