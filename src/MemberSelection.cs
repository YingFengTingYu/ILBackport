using Mono.Cecil;
using Mono.Cecil.Cil;

// Only drop virtual overrides for APIs that do not exist on the target.
// Exclusions are explicit in the port's profile. Close over callers only in
// those named types. Other callers must be reported as unsupported, never
// left in the output with dangling method/field references.
static class MemberSelection
{
    // Explicitly unsupported optional operations retain their signatures and
    // fail at the point of use. Never fabricate a successful result.
    public static void RejectBodies(ModuleDefinition module, Target target, Profile profile)
    {
        if (profile.RejectBodies.Count == 0) return;
        var nameOfError = profile.RejectAsPlatformUnsupported ? "System.PlatformNotSupportedException" : "System.NotSupportedException";
        var exception = target.Assemblies[target.Owners[nameOfError].Name].MainModule.GetType(nameOfError);
        var ctor = module.ImportReference(exception.Methods.Single(m => m.IsConstructor && m.Parameters.Count == 1 &&
            m.Parameters[0].ParameterType.MetadataType == MetadataType.String));
        foreach (var (name, items) in profile.RejectBodies)
        {
            var type = module.GetType(name) ?? throw new InvalidDataException("Unknown type " + name);
            foreach (var key in items)
            {
                var m = type.Methods.SingleOrDefault(m => m.FullName == key || m.Name == key);
                if (m == null || !m.HasBody || m.IsConstructor || m.IsAbstract)
                    throw new InvalidDataException("Not a concrete operation " + name + "::" + key);
                m.Body = new MethodBody(m);
                var il = m.Body.GetILProcessor();
                il.Emit(OpCodes.Ldstr, profile.Target + " does not support " + m.FullName);
                il.Emit(OpCodes.Newobj, ctor);
                il.Emit(OpCodes.Throw);
            }
        }
    }

    public static string[] Apply(ModuleDefinition module, Profile profile, Target target, Dictionary<TypeDefinition, string> blocked)
    {
        // A Stream subclass can forward its array overload to the virtual span
        // overload even when the profile does not omit a single member.
        // Lower this dispatch independently or the CLR 2 adapter calls itself.
        BridgeStreams(module, target, profile);
        if (profile.OmitMembers.Count == 0) return [];
        var omitted = new HashSet<MemberReference>();
        var selected = new HashSet<TypeDefinition>();
        var explicitConstructors = new HashSet<MethodDefinition>();
        var detached = new HashSet<MethodDefinition>();
        foreach (var (name, exclusions) in profile.OmitMembers)
        {
            var t = module.GetType(name) ?? throw new InvalidDataException("Missing type " + name);
            selected.Add(t);
            foreach (var exclusion in exclusions)
            {
                const string prefix = "disposal-only:";
                if (exclusion.StartsWith(prefix, StringComparison.Ordinal))
                {
                    var getter = t.Methods.SingleOrDefault(m => m.IsGetter && m.Name == exclusion[prefix.Length..]);
                    if (getter == null || getter.IsVirtual || getter.IsStatic || !(getter.IsPrivate || getter.IsAssembly))
                        throw new InvalidDataException($"Expected non-public instance getter {name}::{exclusion}");
                    detached.Add(getter);
                    omitted.Add(getter);
                    continue;
                }
                var found = t.Methods.Where(m => exclusion == m.Name || exclusion == m.FullName ||
                    (exclusion == "static:*" && m.IsStatic && !m.IsConstructor)).Cast<MemberReference>()
                    .Concat(t.Fields.Where(f => f.Name == exclusion)).ToArray();
                if (found.Length == 0) throw new InvalidDataException($"Missing {name}::{exclusion}");
                foreach (var member in found)
                {
                    // Only exact, explicit overload exclusions. Never remove
                    // the sole instance constructor or infer constructor removal
                    // from another excluded member.
                    if (member is MethodDefinition { IsConstructor: true, IsStatic: false } ctor &&
                        exclusion == ctor.FullName && t.Methods.Any(m => m.IsConstructor && !m.IsStatic &&
                            m != ctor && !exclusions.Contains(m.FullName) && !exclusions.Contains(m.Name)))
                        explicitConstructors.Add(ctor);
                    omitted.Add(member);
                }
            }
        }
        foreach (var getter in detached) DetachedDisposal.Lower(getter, omitted);
        var callers = new Dictionary<MemberReference,List<MethodDefinition>>();
        foreach (var method in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
        foreach (var i in method.Body.Instructions)
        {
            if (i.Operand is not MemberReference r || r is TypeReference || r.DeclaringType.Scope != module ||
                r.DeclaringType.GetElementType() is not TypeDefinition owner || !selected.Contains(owner)) continue;
            MemberReference? def = r switch
            {
                MethodDefinition or FieldDefinition => r,
                MethodReference mr => mr.Resolve(),
                FieldReference fr => fr.Resolve(),
                _ => null
            };
            if (def == null) throw new InvalidDataException("Cannot identify member " + r);
            if (!callers.TryGetValue(def, out var uses)) callers[def] = uses = [];
            uses.Add(method);
        }
        var queue = new Queue<MemberReference>(omitted);
        while (queue.TryDequeue(out var member))
        {
            if (member is MethodDefinition m && (m.IsVirtual || m.IsConstructor && !explicitConstructors.Contains(m)))
                throw new InvalidDataException("Cannot omit a constructor or virtual slot: " + member);
            if (!callers.TryGetValue(member, out var uses)) continue;
            foreach (var caller in uses)
            {
                if (!selected.Contains(caller.DeclaringType))
                    blocked[caller.DeclaringType] = "Uses omitted member " + member;
                else if (omitted.Add(caller)) queue.Enqueue(caller);
            }
        }
        string[] removed = omitted.Select(m => m.FullName).Order().ToArray();
        foreach (var type in selected)
        {
            foreach (var prop in type.Properties.ToArray())
            {
                if (prop.GetMethod != null && omitted.Contains(prop.GetMethod)) prop.GetMethod = null;
                if (prop.SetMethod != null && omitted.Contains(prop.SetMethod)) prop.SetMethod = null;
                if (prop.GetMethod == null && prop.SetMethod == null) type.Properties.Remove(prop);
            }
            foreach (var e in type.Events)
                if (omitted.Contains(e.AddMethod) || omitted.Contains(e.RemoveMethod))
                    throw new InvalidDataException("Cannot remove an event accessor: " + e);
            foreach (var m in type.Methods.Where(omitted.Contains).ToArray())
            {
                type.Methods.Remove(m);
                m.DeclaringType = type;
            }
            foreach (var f in type.Fields.Where(omitted.Contains).ToArray())
            {
                type.Fields.Remove(f);
                f.DeclaringType = type;
            }
        }
        return removed;
    }

    static void BridgeStreams(ModuleDefinition module, Target target, Profile profile)
    {
        var stream = target.Assemblies[target.Owners["System.IO.Stream"].Name].MainModule.GetType("System.IO.Stream");
        foreach (var type in module.GetTypes().Where(t => (t.IsSealed || profile.Target == "net35") &&
            t.BaseType?.FullName == "System.IO.Stream"))
        foreach (var method in type.Methods.Where(m => m.IsVirtual && !m.IsNewSlot && !m.HasOverrides))
        {
            if (stream.Methods.Any(m => m.Name == method.Name &&
                m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(method.Parameters.Select(p => p.ParameterType.FullName))))
                continue;
            string? contract = method.Name switch
            {
                "ReadAsync" or "WriteAsync" or "CopyToAsync" or "FlushAsync" when !profile.Standard &&
                    !(profile.OmitMembers.TryGetValue(type.FullName, out var omitted) &&
                      (omitted.Contains(method.Name) || omitted.Contains(method.FullName))) =>
                    target.Assemblies["Legacy"].MainModule.Types.FirstOrDefault(t =>
                        t.IsInterface && t.Namespace == "ILBackport" && t.Name.StartsWith("IStream", StringComparison.Ordinal) &&
                        t.Methods.Any(m => m.Name == method.Name && m.ReturnType.FullName == method.ReturnType.FullName &&
                            m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(method.Parameters.Select(p => p.ParameterType.FullName))))?.FullName,
                "Read" when method.ReturnType.MetadataType == MetadataType.Int32 &&
                    method.Parameters is [{ ParameterType.FullName: "System.Span`1<System.Byte>" }] => "ILBackport.ISpanReader",
                "Write" when method.ReturnType.MetadataType == MetadataType.Void &&
                    method.Parameters is [{ ParameterType.FullName: "System.ReadOnlySpan`1<System.Byte>" }] => "ILBackport.ISpanWriter",
                _ => null
            };
            if (contract != null && method.IsPublic && method.HasBody)
            {
                var api = target.Assemblies["Legacy"].MainModule.GetType(contract);
                type.Interfaces.Add(new InterfaceImplementation(module.ImportReference(api)));
                method.IsNewSlot = true;
                // Derived overrides must still participate in interface dispatch.
                if (type.IsSealed) method.IsFinal = true;
            }
            else if (profile.OmitMembers.ContainsKey(type.FullName))
            {
                method.IsVirtual = false;
                method.IsFinal = false;
            }
        }
    }
}
