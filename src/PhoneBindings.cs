using Mono.Cecil;
using Mono.Cecil.Cil;

// Providers declare a source type, not a list of consumers. Discover only
// operations used by this module, then let CallRedirects check retargeted
// signatures and assembly identity. A supplied override takes precedence.
static class PhoneBindings
{
    internal static Profile Apply(ModuleDefinition module, Target target, Profile profile)
    {
        var providers = new Dictionary<(string Assembly, string Name, bool Static), TypeDefinition>();
        foreach (string name in profile.References.Prepend("Legacy"))
        {
            if (name != "Legacy" && !name.StartsWith("ILBackport.", StringComparison.Ordinal)) continue;
            foreach (var type in target.Assemblies[name].MainModule.Types.Where(t => t.IsPublic))
            foreach (var attr in type.CustomAttributes)
            {
                if (attr.AttributeType.FullName is not ("ILBackport.PhoneTypeAttribute" or "ILBackport.PhoneOperationsAttribute"))
                    continue;
                if (attr.AttributeType.Scope != type.Module ||
                    attr.ConstructorArguments is not [{ Value: string assembly }, { Value: string source }] ||
                    !providers.TryAdd((assembly, source, attr.AttributeType.Name == "PhoneOperationsAttribute"), type))
                    throw new InvalidDataException("Invalid or ambiguous phone provider: " + type.FullName);
            }
        }
        var types = new Dictionary<string, string>(profile.Types);
        var calls = new Dictionary<string, string>(profile.RedirectCalls);
        var imports = new Dictionary<string, string>(profile.AddressImports);
        var refs = module.GetTypeReferences().ToLookup(t => t.FullName);
        foreach (var group in refs)
        {
            if (types.ContainsKey(group.Key) || target.Owners.ContainsKey(group.Key)) continue;
            var scopes = group.Select(t => t.Scope.Name).Distinct().ToArray();
            if (scopes.Length != 1) continue;
            if (providers.TryGetValue((scopes[0], group.Key, false), out var provider))
                types.Add(group.Key, provider.FullName);
            else if (scopes[0] is "System.Runtime" or "System.Collections" or "netstandard" or "mscorlib")
            {
                // WP7's built-in collections implement only the earlier slots.
                // The verifier rejects user implementations missing those slots.
                const string collections = "System.Collections.Generic.";
                var replacement = group.Key switch
                {
                    collections + "IReadOnlyList`1" or collections + "IReadOnlyCollection`1" or
                        collections + "IReadOnlyDictionary`2" => group.Key.Replace("IReadOnly", "I"),
                    "System.Globalization.CultureNotFoundException" => "System.ArgumentException",
                    _ => null
                };
                if (replacement != null && target.Owners.ContainsKey(replacement)) types.Add(group.Key, replacement);
            }
        }
        foreach (var method in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
        foreach (var i in method.Body.Instructions)
        {
            if (i.OpCode != OpCodes.Call || i.Operand is not MethodReference { HasThis: false } reference ||
                reference.DeclaringType.Scope is not AssemblyNameReference source ||
                !providers.TryGetValue((source.Name, reference.DeclaringType.FullName, true), out var provider)) continue;
            if (reference.Parameters.Any(p => p.ParameterType.IsPointer))
            {
                imports.TryAdd(reference.DeclaringType.FullName, provider.FullName);
                continue;
            }
            var original = reference.GetElementMethod().FullName;
            string destination = original.Replace(" " + reference.DeclaringType.FullName + "::",
                " " + provider.FullName + "::", StringComparison.Ordinal);
            if (provider.Methods.Any(m => m.IsPublic && m.IsStatic && m.FullName == destination))
                calls.TryAdd(original, destination);
        }
        return profile with { Types = types, RedirectCalls = calls, AddressImports = imports };
    }
}
