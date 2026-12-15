using Mono.Cecil;
using Mono.Cecil.Cil;

// The snapshot site can live in a library and the first concrete T in a
// different assembly. Follow generic method arguments back through forwarding
// calls, then generate writers only on the types that actually reach the site.
sealed class ScalarRecords(ModuleDefinition module, TypeDefinition contract)
{
    const string Contract = "ILBackport.IScalarSnapshot";
    const string Writer = Contract + ".WriteScalar";
    const string Padding = "<ScalarPadding>";
    readonly TypeDefinition library = contract.Module.GetType("ILBackport.Library");
    readonly Dictionary<string, Layout> layouts = [];
    readonly HashSet<string> visiting = [];
    readonly HashSet<TypeDefinition> emitted = [];
    readonly ScalarSpecializations closedRecords = new(module);

    public static string[] Report(ModuleDefinition module) => module.GetTypes()
        .Where(t => t.Methods.Any(m => m.Name == Writer)).Select(t => t.FullName).Order().ToArray();

    public static Dictionary<string, string> Lower(ModuleDefinition module, Target target, Profile profile)
    {
        var legacy = target.Assemblies["Legacy"].MainModule;
        var contract = legacy.GetType(Contract);
        if (contract == null)
        {
            if (profile.ManagedScalarRecords.Length != 0 || profile.ManagedScalarSnapshots.Length != 0)
                throw new InvalidDataException("Managed scalar snapshots require the matching Legacy runtime.");
            return [];
        }
        var pass = new ScalarRecords(module, contract);
        foreach (var name in profile.ManagedScalarRecords)
        {
            var type = module.GetType(name);
            if (type == null || type.IsEnum || type.HasGenericParameters)
                throw new InvalidDataException("Expected a local scalar record: " + name);
            pass.Plan(type);
        }
        if (profile.ManagedScalarSnapshots.Length == 0 && profile.References.Length == 0)
            return pass.closedRecords.Apply();
        var helper = pass.library.Methods.Single(m => m.Name == "ScalarBytes");
        var callers = new Dictionary<MethodDefinition, List<(MethodDefinition Owner, GenericInstanceMethod Call)>>();
        var modules = profile.References.Select(n => target.Assemblies[n].MainModule).Prepend(module);
        foreach (var source in modules)
        foreach (var owner in source.GetTypes().SelectMany(t => t.Methods))
        {
            if (!owner.HasBody || source != module && !owner.HasGenericParameters) continue;
            foreach (var i in owner.Body.Instructions)
            {
                if (i.Operand is not GenericInstanceMethod call) continue;
                var scope = call.DeclaringType.Scope;
                if (scope != source && scope.Name != "Legacy" && !profile.References.Contains(scope.Name)) continue;
                MethodDefinition? m;
                try { m = call.Resolve(); }
                catch (AssemblyResolutionException) { continue; } // compatibility checks the reference separately
                if (m == null) continue;
                if (!callers.TryGetValue(m, out var list)) callers.Add(m, list = []);
                list.Add((owner, call));
            }
        }
        var seen = new HashSet<(MethodDefinition, int)>();
        var work = new Stack<(MethodDefinition, int)>();
        work.Push((helper, 0));
        while (work.TryPop(out var key))
        {
            if (!seen.Add(key) || !callers.TryGetValue(key.Item1, out var list)) continue;
            foreach (var (owner, call) in list)
            {
                var arg = call.GenericArguments[key.Item2];
                if (arg is GenericParameter p && p.Owner == owner) work.Push((owner, p.Position));
                else if (owner.Module == module)
                {
                    try { pass.Plan(arg); }
                    catch (InvalidDataException ex) { throw new InvalidDataException(ex.Message + " at " + owner.FullName); }
                }
            }
        }
        return pass.closedRecords.Apply();
    }

    readonly record struct Layout(int Size, int Alignment);
    static InvalidDataException Bad(TypeReference type, string reason) =>
        new("Unsupported managed scalar layout " + type.FullName + ": " + reason);

    Layout Plan(TypeReference type)
    {
        int size = type.MetadataType switch
        {
            MetadataType.Boolean or MetadataType.Byte or MetadataType.SByte => 1,
            MetadataType.Char or MetadataType.Int16 or MetadataType.UInt16 => 2,
            MetadataType.Single or MetadataType.Int32 or MetadataType.UInt32 => 4,
            MetadataType.Double or MetadataType.Int64 or MetadataType.UInt64 => 8,
            _ => 0
        };
        if (size > 0) return new(size, size);
        if (type.Scope.Name == "Legacy")
        {
            int width = type.FullName switch
            {
                "System.Numerics.Vector2" => 8, "System.Numerics.Vector3" => 12,
                "System.Numerics.Vector4" => 16, "System.Numerics.Matrix4x4" => 64, _ => 0
            };
            if (width != 0) return new(width, 4);
        }
        if (type.ContainsGenericParameter || type is TypeSpecification and not GenericInstanceType ||
            type.MetadataType is MetadataType.IntPtr or MetadataType.UIntPtr)
            throw Bad(type, "requires a closed, fixed-width value type");
        TypeDefinition? def;
        try { def = type.Resolve(); }
        catch (AssemblyResolutionException) { throw Bad(type, "unresolved owner"); }
        if (def == null || !def.IsValueType || def.IsAutoLayout && !def.IsEnum)
            throw Bad(type, "expected a sequential or explicit value type");
        if (def.IsEnum) return Plan(def.Fields.Single(f => !f.IsStatic).FieldType);
        if (def.Module != module && !def.Interfaces.Any(i => i.InterfaceType.FullName == Contract && i.InterfaceType.Scope.Name == "Legacy"))
            throw Bad(type, "convert its defining assembly with ManagedScalarRecords");
        string key = type.Scope.Name + ":" + type.FullName;
        if (layouts.TryGetValue(key, out var known)) return known;
        if (visiting.Count >= 64 || !visiting.Add(key)) throw Bad(type, "recursive or deeply nested value");
        var layout = Generate(type, def);
        visiting.Remove(key);
        layouts.Add(key, layout);
        return layout;
    }

    Layout Generate(TypeReference type, TypeDefinition def)
    {
        int pack = def.PackingSize <= 0 ? 8 : def.PackingSize;
        if ((pack & (pack - 1)) != 0 || pack > 128) throw Bad(type, "invalid packing");
        bool generic = def.HasGenericParameters;
        bool local = def.Module == module;
        if (generic && (def.IsExplicitLayout || type is not GenericInstanceType ||
            def.GenericParameters.Any(p => !p.HasNotNullableValueTypeConstraint)))
            throw Bad(type, "generic record requires sequential layout and value constraints");
        var fields = def.Fields.Where(f => !f.IsStatic).ToArray();
        if (fields.Length > 1024) throw Bad(type, "too many fields");
        // Prefer an integral view to loading a NaN through a floating-point
        // register. Never add aliases, only use existing explicit fields.
        if (def.IsExplicitLayout) fields = fields.OrderBy(f => f.Offset)
            .ThenBy(f => f.FieldType.MetadataType is MetadataType.Single or MetadataType.Double).ToArray();
        int end = 0, align = 1, protectedEnd = 0;
        bool padded = false;
        var ordered = new List<(FieldDefinition Field, int Skip)>();
        foreach (var field in fields)
        {
            var part = Plan(Bind(field.FieldType));
            int alignment = Math.Min(pack, part.Alignment);
            align = Math.Max(align, alignment);
            int offset = def.IsExplicitLayout ? field.Offset : Align(end, alignment);
            if (offset < 0 || offset > 65535 - part.Size) throw Bad(type, "invalid field extent");
            bool numeric = field.FieldType.MetadataType is MetadataType.Byte or MetadataType.SByte or
                MetadataType.Int16 or MetadataType.UInt16 or MetadataType.Int32 or MetadataType.UInt32 or
                MetadataType.Int64 or MetadataType.UInt64 or MetadataType.Single or MetadataType.Double;
            if (offset < end)
            {
                if (!numeric || offset < protectedEnd) throw Bad(type, "overlapping fields must be numeric primitives");
                if (offset + part.Size <= end) continue;
            }
            else Fill(offset);
            if (!numeric) protectedEnd = offset + part.Size;
            if (local && !generic) field.Offset = offset;
            ordered.Add((field, Math.Max(0, end - offset)));
            end = offset + part.Size;
        }
        int size = def.ClassSize > 0 ? def.ClassSize : Math.Max(1, Align(end, align));
        if (size < end || size > 65535) throw Bad(type, "invalid class size");
        Fill(size);
        if (padded)
        {
            // A generic definition has one field list. Putting the padding of
            // Packet<int> there would also move the fields of Packet<byte>.
            var closed = closedRecords.Create((GenericInstanceType)type, def, Bind, emitted.Contains(def));
            var actual = Plan(closed);
            if (actual != new Layout(size, align)) throw Bad(type, "specialized layout mismatch");
            return actual;
        }
        if (local && emitted.Add(def))
        {
            if (def.Methods.Any(m => m.Name == Writer) || def.Interfaces.Any(i => i.InterfaceType.FullName == Contract))
                throw Bad(type, "reserved writer");
            // CLR 2 can align a nested value differently on x86 and x64,
            // even with sequential layout. Pin the proven source offsets
            // without adding aliases. Generic types cannot use explicit layout.
            if (!generic)
            {
                def.IsExplicitLayout = true;
                if (def.PackingSize < 0) def.PackingSize = 0;
                def.ClassSize = size;
            }
            Emit(def, ordered);
        }
        return new(size, align);

        static int Align(int n, int boundary) => (n + boundary - 1) & -boundary;

        TypeReference Bind(TypeReference field)
        {
            if (type is not GenericInstanceType closed || !field.ContainsGenericParameter) return field;
            if (field is GenericParameter p && p.Owner == def) return closed.GenericArguments[p.Position];
            if (field is not GenericInstanceType instance) throw Bad(type, "unsupported generic field " + field);
            var bound = new GenericInstanceType(instance.ElementType);
            foreach (var arg in instance.GenericArguments) bound.GenericArguments.Add(Bind(arg));
            return bound;
        }

        // Name the actual padding bytes. Inventing zero bytes changes a bitwise
        // comparison. A closed generic with holes gets its own fixed record.
        void Fill(int until)
        {
            if (end == until) return;
            if (!local) throw Bad(type, "padding requires a local owner");
            if (generic) { padded = true; return; }
            if (until - end > 256 || ordered.Count + until - end > 1024) throw Bad(type, "excessive padding");
            while (end < until)
            {
                string name = Padding + end;
                if (def.Fields.Any(f => f.Name == name)) throw Bad(type, "reserved padding field");
                var pad = new FieldDefinition(name, FieldAttributes.Private | FieldAttributes.NotSerialized, module.TypeSystem.Byte);
                pad.Offset = end;
                def.Fields.Add(pad);
                ordered.Add((pad, 0));
                end++;
            }
        }
    }

    void Emit(TypeDefinition def, List<(FieldDefinition Field, int Skip)> fields)
    {
        var ts = module.TypeSystem;
        TypeReference self = def;
        if (def.HasGenericParameters)
        {
            var instance = new GenericInstanceType(def);
            foreach (var p in def.GenericParameters) instance.GenericArguments.Add(p);
            self = instance;
        }
        def.Interfaces.Add(new InterfaceImplementation(module.ImportReference(contract)));
        var method = new MethodDefinition(Writer, MethodAttributes.Private | MethodAttributes.Virtual |
            MethodAttributes.Final | MethodAttributes.NewSlot | MethodAttributes.HideBySig, ts.Int32);
        def.Methods.Add(method);
        method.Overrides.Add(module.ImportReference(contract.Methods.Single()));
        method.Parameters.Add(new ParameterDefinition(new ArrayType(ts.Byte)));
        method.Parameters.Add(new ParameterDefinition(ts.Int32));
        var il = method.Body.GetILProcessor();
        var start = Instruction.Create(OpCodes.Ldarg_2);
        var offset = new VariableDefinition(ts.Int32);
        method.Body.Variables.Add(offset);
        method.Body.InitLocals = true;
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Brtrue, start);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Sizeof, self);
        il.Emit(OpCodes.Add_Ovf);
        il.Emit(OpCodes.Ret);
        il.Append(start);
        il.Emit(OpCodes.Stloc, offset);
        var store = module.ImportReference(library.Methods.Single(m => m.Name == "StoreScalar"));
        foreach (var (field, skip) in fields)
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloc, offset);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, self == def ? field : new FieldReference(field.Name, field.FieldType, self));
            MethodReference helper = store;
            if (skip > 0)
            {
                il.Emit(OpCodes.Ldc_I4, skip);
                helper = module.ImportReference(library.Methods.SingleOrDefault(m => m.Name == "StoreScalarSuffix")
                    ?? throw Bad(def, "partial overlaps require an updated Legacy runtime"));
            }
            var call = new GenericInstanceMethod(helper);
            call.GenericArguments.Add(field.FieldType);
            il.Emit(OpCodes.Call, call);
            il.Emit(OpCodes.Stloc, offset);
        }
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldloc, offset);
        il.Emit(OpCodes.Sizeof, self);
        il.Emit(OpCodes.Call, module.ImportReference(library.Methods.Single(m => m.Name == "CheckScalarSize")));
        il.Emit(OpCodes.Ret);
    }
}
