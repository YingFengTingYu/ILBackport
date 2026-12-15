using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Text.Json;

// Each top-level type and its nested types form a unit. A unit is usable only
// if all signatures, bodies and the entire dependency closure are usable.
sealed class Compatibility(ModuleDefinition module, Target target, HashSet<TypeReference> mapped, Dictionary<TypeDefinition, string> unsupported)
{
    readonly MetadataResolver resolver = new(target);
    readonly HashSet<string> errors = [];
    readonly HashSet<string> requires = [];
    readonly HashSet<TypeReference> seen = [];

    static TypeReference Root(TypeReference t)
    {
        while (t.DeclaringType != null) t = t.DeclaringType.GetElementType();
        return t;
    }

    void Use(TypeReference? t)
    {
        if (t == null || t is GenericParameter || !seen.Add(t)) return;
        if (t is FunctionPointerType pointer && target.AllowUnsafe)
        {
            Signature(pointer);
            return;
        }
        if (!target.AllowUnsafe && (t.IsPointer || t.IsFunctionPointer || t.IsPinned))
        {
            errors.Add("Unsafe type " + t.FullName);
            return;
        }
        if (t is GenericInstanceType g)
        {
            if (g.ElementType.FullName == AssociationKeys.Table && g.ElementType.Scope.Name == "Legacy" &&
                (g.GenericArguments[0] is not TypeDefinition key ||
                 !key.Interfaces.Any(i => i.InterfaceType.FullName == "ILBackport.IAssociationKey")))
                errors.Add("Unsupported weak key " + g.GenericArguments[0]);
            foreach (var arg in g.GenericArguments) Use(arg);
        }
        if (t is IModifierType mod) Use(mod.ModifierType);
        if (t is TypeSpecification spec) { Use(spec.ElementType); return; }
        if (t.Scope == module)
        {
            requires.Add(Root(t).FullName);
            return;
        }
        try { if (resolver.Resolve(t) != null) return; }
        catch (AssemblyResolutionException) { }
        errors.Add(t.FullName);
    }

    void Signature(IMethodSignature site)
    {
        if (!target.AcceptCall(site)) errors.Add("Unsupported indirect call " + site);
        Use(site.ReturnType);
        foreach (var p in site.Parameters) Use(p.ParameterType);
    }

    void Member(MemberReference member)
    {
        if (member is TypeReference t) { Use(t); return; }
        Use(member.DeclaringType);
        if (member is GenericInstanceMethod generic)
            foreach (var arg in generic.GenericArguments) Use(arg);
        if (member is MethodReference method)
        {
            Use(method.ReturnType);
            foreach (var p in method.Parameters) Use(p.ParameterType);
        }
        if (member is FieldReference field) Use(field.FieldType);
        if (member.DeclaringType.Scope == module || member.DeclaringType.IsArray) return;
        try
        {
            if (member is MethodReference m && resolver.Resolve(m) != null) return;
            if (member is FieldReference f && resolver.Resolve(f) != null) return;
        }
        catch (AssemblyResolutionException) { }
        errors.Add(member.FullName);
    }
    void Attributes(ICustomAttributeProvider p)
    {
        foreach (var a in p.CustomAttributes) Member(a.Constructor);
    }
    void Generics(IGenericParameterProvider p)
    {
        foreach (var arg in p.GenericParameters)
        {
            Attributes(arg);
            foreach (var c in arg.Constraints) { Use(c.ConstraintType); Attributes(c); }
        }
    }
    void Visit(TypeDefinition type)
    {
        if (unsupported.TryGetValue(type, out var reason)) errors.Add(reason);
        Use(type.BaseType);
        Generics(type);
        Attributes(type);
        foreach (var item in type.Interfaces) {
            Use(item.InterfaceType);
            Attributes(item);
            if (mapped.Contains(item.InterfaceType.GetElementType())) errors.Add("Requires implementation of mapped interface " + item.InterfaceType);
        }
        foreach (var f in type.Fields) { Use(f.FieldType); Attributes(f); }
        foreach (var p in type.Properties) { Use(p.PropertyType); Attributes(p); }
        foreach (var e in type.Events) { Use(e.EventType); Attributes(e); }
        foreach (var m in type.Methods)
        {
            Use(m.ReturnType);
            Attributes(m);
            Attributes(m.MethodReturnType);
            Generics(m);
            foreach (var p in m.Parameters) { Use(p.ParameterType); Attributes(p); }
            foreach (var o in m.Overrides) Member(o);
            if (m.IsPInvokeImpl && !target.AcceptImport(m)) errors.Add("Native " + m.Name);
            if (type.IsInterface && (m.HasBody || m.IsStatic)) errors.Add("Interface implementation " + m.Name);
            if (!m.HasBody) continue;
            foreach (var local in m.Body.Variables) Use(local.VariableType);
            foreach (var handler in m.Body.ExceptionHandlers) Use(handler.CatchType);
            foreach (var i in m.Body.Instructions)
            {
                if (i.Operand is CallSite call && target.AcceptCall(call)) Signature(call);
                else if (i.OpCode.Code == Code.Calli || !target.AllowUnsafe && i.OpCode.Code is Code.Localloc or Code.Cpblk or Code.Initblk)
                    errors.Add(i.OpCode.Name + " in " + m.Name);
                if (i.Operand is MemberReference member) Member(member);
            }
        }
        foreach (var nested in type.NestedTypes) Visit(nested);
    }

    public static bool Check(ModuleDefinition module, Target target, string report, Profile profile, HashSet<TypeReference> mapped,
        Dictionary<TypeDefinition, string> unsupported, string[] removed, HardwareGuards guards,
        Dictionary<string,string> spanReturns, InlineArrays.BorrowReport inlineBorrows, Dictionary<string,string> scalarSpecializations)
    {
        var reasons = new SortedDictionary<string, string[]>();
        var edges = new Dictionary<string, HashSet<string>>();
        foreach (var type in module.Types)
        {
            var scan = new Compatibility(module, target, mapped, unsupported);
            scan.Visit(type);
            edges.Add(type.FullName, scan.requires);
            if (scan.errors.Count != 0) reasons.Add(type.FullName, scan.errors.Order().ToArray());
        }
        if (profile.Include.Length > 0)
        {
            var reachable = new HashSet<string>();
            var pending = new Stack<string>(profile.Include.Append("<Module>"));
            while (pending.TryPop(out var current))
            {
                if (!reachable.Add(current) || !edges.TryGetValue(current, out var next)) continue;
                foreach (var dep in next) pending.Push(dep);
            }
            if (module.EntryPoint != null && !reachable.Contains(Root(module.EntryPoint.DeclaringType).FullName))
                throw new InvalidDataException("Selected roots omit the executable entry point");
            foreach (var type in module.Types.Where(t => !reachable.Contains(t.FullName)).ToArray())
            {
                module.Types.Remove(type);
                reasons.Remove(type.FullName);
                edges.Remove(type.FullName);
            }
        }
        int direct = reasons.Count;
        int before;
        do
        {
            before = reasons.Count;
            foreach (var (name, deps) in edges)
            {
                if (reasons.ContainsKey(name)) continue;
                var missing = deps.Where(d => reasons.ContainsKey(d) || !edges.ContainsKey(d)).Order().ToArray();
                if (missing.Length > 0) reasons.Add(name, missing.Select(d => "Requires " + d).ToArray());
            }
        } while (before != reasons.Count);
        var kept = edges.Keys.Except(reasons.Keys).Order().ToArray();
        if (profile.LowerInlineIndexes)
        {
            // Root selection runs after view lowering. Report only the indexed
            // methods in the surviving closure, never unrelated decoders.
            var included = module.GetTypes().Where(t => !reasons.ContainsKey(Root(t).FullName))
                .SelectMany(t => t.Methods).Select(m => m.FullName).ToHashSet(StringComparer.Ordinal);
            spanReturns = spanReturns.Where(pair => included.Contains(pair.Value)).ToDictionary();
        }
        File.WriteAllText(report, JsonSerializer.Serialize(new { Total = edges.Count, Direct = direct,
            Transitive = reasons.Count - direct, Compatible = kept, Blocked = reasons, OmittedMembers = removed, profile.RedirectCalls, profile.RejectBodies, profile.PointerSubset, profile.FixedCalls, profile.AddressImports, profile.ReadOnlyBytePins,
            AllowUnsafe = target.AllowUnsafe, profile.DesktopInterop, profile.NativeImports, profile.CheckedObjectCasts, profile.RejectAsPlatformUnsupported,
            profile.PrivateReadOnlyContracts, profile.NativeInlineBorrows, profile.ExportInlineArrays, profile.InternalsVisibleTo,
            profile.SnapshotDictionaries, profile.RoundSingles, profile.NoOptimization, profile.MethodRoots,
            profile.PublicApiRoots, profile.CheckedGenericCasts, profile.ExternalTypes, profile.EmptyArrayFields, profile.StaticContainers,
            profile.LowerSpanReturns, profile.LowerInlineIndexes, SpanReturns = spanReturns,
            profile.InferNativeInlineBorrows, InlineBorrows = inlineBorrows,
            profile.PruneIntrinsicHelpers, HardwareGuards = guards,
            profile.InferManaged, profile.Types, profile.References, profile.FrameworkReferences,
            profile.ArrayBuffers, profile.CopyCasts, profile.ManagedPrimitiveViews, profile.ManagedPackedRecords,
            SnapshotSites = profile.InferredViews?.SnapshotSites, ProjectionSites = profile.InferredViews?.ProjectionSites,
            profile.ManagedStreamWindows, profile.ManagedScalarSnapshots, profile.RetireAddressHelpers, profile.OpaqueTypeKeys, profile.LowerFixedByteBuffers,
            profile.ManagedScalarRecords, GeneratedScalarRecords = ScalarRecords.Report(module),
            ScalarSpecializations = scalarSpecializations,
            Dependencies = edges.ToDictionary(e => e.Key, e => e.Value.Where(v => v != e.Key).Order().ToArray()) }, new JsonSerializerOptions { WriteIndented = true }));
        if (reasons.Count == 0) return true;
        Console.Error.WriteLine($"Compatible families {kept.Length}/{edges.Count}. {direct} blocked directly. Details in {report}");
        if (!profile.CompatibleOnly || profile.Include.Any(reasons.ContainsKey) || reasons.ContainsKey("<Module>") || kept.Length <= 1 ||
            module.EntryPoint != null && reasons.ContainsKey(Root(module.EntryPoint.DeclaringType).FullName)) return false;
        foreach (var t in module.Types.Where(t => reasons.ContainsKey(t.FullName)).ToArray()) module.Types.Remove(t);
        return true;
    }
}
