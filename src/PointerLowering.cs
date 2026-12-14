using Mono.Cecil;
using Mono.Cecil.Cil;

// A standalone, opt-in ABI for collections of cooperating static methods.
// Select reachable definitions before rewriting their signatures together.
// No method selection, memory primitive or borrow contract is inferred from
// a package name. Unknown flows reject the whole subset.
sealed partial class PointerLowering(ModuleDefinition module, Target target)
{
    internal int Changes { get; private set; }
    readonly TypeDefinition address = target.Assemblies["Legacy"].MainModule.GetType("ILBackport.Address");
    TypeReference Address => module.ImportReference(address);
    MethodReference Helper(string name) => module.ImportReference(address.Methods.Single(m => m.Name == name));
    MethodReference Generic(string name, TypeReference item)
    {
        var result = new GenericInstanceMethod(Helper(name));
        result.GenericArguments.Add(item);
        return result;
    }

    public void Run(PointerSubset plan)
    {
        var all = module.GetTypes().ToArray();
        var methods = all.SelectMany(t => t.Methods).ToArray();
        MethodDefinition Select(string key)
        {
            var matches = methods.Where(m => m.FullName == key || m.DeclaringType.FullName + "::" + m.Name == key).ToArray();
            return matches.Length == 1 ? matches[0] : throw new InvalidDataException("Unknown or ambiguous pointer method " + key);
        }
        var borrow = plan.Borrow.ToDictionary(kv => Select(kv.Key), kv => kv.Value);
        var intrinsics = plan.Intrinsics.ToDictionary(kv => Select(kv.Key), kv => kv.Value);
        var redirects = plan.Redirect.ToDictionary(kv => Select(kv.Key), kv => Select(kv.Value));
        foreach (var (a, b) in redirects)
            if (!a.IsStatic || !b.IsStatic || a.HasGenericParameters || b.HasGenericParameters ||
                a.ReturnType.FullName != b.ReturnType.FullName ||
                !a.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(b.Parameters.Select(p => p.ParameterType.FullName)))
                throw new InvalidDataException("Incompatible pointer redirect " + a);

        var live = new HashSet<MethodDefinition>();
        var types = new HashSet<TypeDefinition>();
        var fields = new HashSet<FieldDefinition>();
        var replaced = new HashSet<MethodDefinition>();
        void Type(TypeReference? t)
        {
            if (t is GenericInstanceType g) foreach (var arg in g.GenericArguments) Type(arg);
            if (t?.GetElementType() is not TypeDefinition d || !types.Add(d)) return;
            Type(d.DeclaringType);
            Type(d.BaseType);
            foreach (var f in d.Fields.Where(f => !f.IsStatic)) Field(f);
            foreach (var m in d.Methods.Where(m => m.IsConstructor && m.IsStatic || m.IsVirtual)) Visit(m);
        }
        void Field(FieldDefinition f)
        {
            if (!fields.Add(f)) return;
            Type(f.DeclaringType);
            Type(f.FieldType);
            _ = f.InitialValue;
        }
        void Visit(MethodDefinition m)
        {
            if (!live.Add(m)) return;
            if (!m.HasBody || m.HasGenericParameters || m.DeclaringType.HasGenericParameters)
                throw new InvalidDataException("Unsupported pointer method " + m);
            Type(m.DeclaringType);
            Type(m.ReturnType);
            foreach (var p in m.Parameters) Type(p.ParameterType);
            if (intrinsics.ContainsKey(m)) return;
            foreach (var v in m.Body.Variables) Type(v.VariableType);
            foreach (var i in m.Body.Instructions)
            {
                switch (i.Operand)
                {
                    case TypeReference t: Type(t); break;
                    case FieldDefinition f: Field(f); break;
                    case MethodDefinition callee:
                        if (redirects.TryGetValue(callee, out var replacement))
                        {
                            if (i.OpCode.Code != Code.Call) throw new InvalidDataException("Expected a static call " + callee);
                            replaced.Add(callee);
                            i.Operand = callee = replacement;
                        }
                        Visit(callee);
                        break;
                    case MemberReference r when r.DeclaringType?.GetElementType() is TypeDefinition:
                        throw new InvalidDataException("Unresolved internal reference " + r);
                }
            }
        }
        Type(module.Types.Single(t => t.Name == "<Module>"));
        foreach (var root in plan.Roots) Visit(Select(root));
        var cells = plan.AddressLocals.Select(Select).ToHashSet();
        if (!cells.IsSubsetOf(live)) throw new InvalidDataException("Unreachable AddressLocals rule.");
        if (plan.Roots.Length == 0 || borrow.Keys.Concat(intrinsics.Keys).Any(m => !live.Contains(m)) || replaced.Count != redirects.Count)
            throw new InvalidDataException("Empty subset or unused pointer rule.");
        foreach (var t in all)
        {
            foreach (var m in t.Methods.Where(m => !live.Contains(m)).ToArray()) t.Methods.Remove(m);
            foreach (var f in t.Fields.Where(f => !fields.Contains(f)).ToArray()) t.Fields.Remove(f);
            foreach (var n in t.NestedTypes.Where(n => !types.Contains(n)).ToArray()) t.NestedTypes.Remove(n);
            t.Properties.Clear();
            t.Events.Clear();
        }
        foreach (var t in module.Types.Where(t => !types.Contains(t)).ToArray()) module.Types.Remove(t);

        // Compute source sizes while fields still have their original pointer types.
        foreach (var t in types.Where(t => t.IsValueType && !t.IsEnum && t.Fields.Any(f => !f.IsStatic)))
            Layout(t);
        // Prove the lifetime before losing the source pointer element type.
        foreach (var m in live)
            if (OnlyStoresWords(m)) wordOutputs.Add(m);
        foreach (var f in fields)
        {
            if (f.FieldType is PointerType { ElementType: PointerType }) throw new InvalidDataException("Pointer-to-pointer field " + f);
            if (f.FieldType.IsPointer) f.FieldType = Address;
        }
        foreach (var m in live)
        {
            if (m.ReturnType is PointerType { ElementType: PointerType }) throw new InvalidDataException("Escaping reference " + m);
            if (m.ReturnType.IsPointer) m.ReturnType = Address;
            int[] slots = borrow.GetValueOrDefault(m) ?? [];
            if (slots.Any(i => (uint)i >= m.Parameters.Count || !m.Parameters[i].ParameterType.IsPointer))
                throw new InvalidDataException("Invalid borrow slot " + m);
            foreach (var p in m.Parameters)
                if (p.ParameterType is PointerType pt)
                    p.ParameterType = Map(pt, slots.Contains(p.Index));
            var locals = m.Body.Variables;
            foreach (var i in m.Body.Instructions)
            {
                if (i.OpCode.Code is not (Code.Stloc or Code.Stloc_S or >= Code.Stloc_0 and <= Code.Stloc_3) ||
                    i.Previous?.OpCode != OpCodes.Conv_U || i.Previous.Previous?.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S)) continue;
                var local = i.Operand as VariableDefinition ?? locals[i.OpCode.Code - Code.Stloc_0];
                var source = (VariableDefinition)i.Previous.Previous.Operand;
                if (local.VariableType is PointerType pt && pt.ElementType.FullName == source.VariableType.FullName)
                    local.VariableType = Map(pt, true);
            }
            foreach (var v in locals)
                if (v.VariableType is PointerType pt) v.VariableType = Map(pt, false);
        }
        foreach (var m in live)
        {
            if (intrinsics.TryGetValue(m, out var definition)) Intrinsic(m, definition);
            else if (m.Body.ExceptionHandlers.Count != 0)
            {
                // Leave ordinary finalizers intact, never skip the proof for
                // an address-bearing method with an exceptional control edge.
                if (Classify(m.ReturnType) != Kind.Value || m.Parameters.Any(p => Classify(p.ParameterType) != Kind.Value) ||
                    m.Body.Variables.Any(v => Classify(v.VariableType) != Kind.Value) ||
                    m.Body.Instructions.Any(i => i.OpCode.Code is Code.Conv_U or Code.Conv_I or Code.Localloc or Code.Cpblk or Code.Initblk ||
                        i.Operand is FieldReference f && Classify(f.FieldType) != Kind.Value ||
                        i.Operand is MethodReference r && (Classify(r.ReturnType) != Kind.Value ||
                            r.Parameters.Any(p => Classify(p.ParameterType) != Kind.Value))))
                    throw new InvalidDataException("Exceptional pointer flow " + m);
            }
            else
            {
                if (cells.Contains(m)) LiftCells(m);
                Rewrite(m);
            }
        }
        Changes += intrinsics.Count + replaced.Count;
        Console.WriteLine($"Managed pointer subset: {live.Count} methods, {intrinsics.Count} memory contracts, {replaced.Count} redirects.");
    }

    TypeReference Map(PointerType t, bool borrow)
    {
        if (t.ElementType is PointerType nested)
        {
            if (nested.ElementType.IsPointer) throw new InvalidDataException("Pointer depth " + t);
            return new ByReferenceType(Address);
        }
        if (borrow && t.ElementType.MetadataType == MetadataType.Void) throw new InvalidDataException("Cannot borrow void");
        return borrow ? new ByReferenceType(t.ElementType) : Address;
    }

    void Intrinsic(MethodDefinition m, string spec)
    {
        string[] pieces = spec.Split(':');
        if (!m.IsStatic) throw new InvalidDataException("Instance intrinsic " + m);
        var helper = pieces[0] switch
        {
            "allocate" => Helper("Allocate"), "free" => Helper("Release"),
            "copy" => Helper("Copy"), "clear" => Helper("Clear"),
            "arena-end" => null, _ => throw new InvalidDataException("Unknown memory contract " + spec)
        };
        if ((helper?.ReturnType.FullName ?? "System.Void") != m.ReturnType.FullName ||
            pieces.Length != 1 + (helper?.Parameters.Count ?? 0))
            throw new InvalidDataException("Incompatible intrinsic " + m);
        m.Body = new MethodBody(m);
        var il = m.Body.GetILProcessor();
        for (int n = 1; n < pieces.Length; n++)
        {
            if (!int.TryParse(pieces[n], out int index) || (uint)index >= m.Parameters.Count ||
                m.Parameters[index].ParameterType.FullName != helper!.Parameters[n - 1].ParameterType.FullName)
                throw new InvalidDataException("Intrinsic parameter " + spec + " in " + m);
            il.Emit(OpCodes.Ldarg, m.Parameters[index]);
        }
        if (helper != null) il.Emit(OpCodes.Call, helper);
        il.Emit(OpCodes.Ret);
    }

    readonly Dictionary<string, (int bytes, int alignment)> layouts = new();
    (int bytes, int alignment) Layout(TypeReference t)
    {
        if (layouts.TryGetValue(t.FullName, out var known)) return known;
        if (t.FullName == address.FullName) return (4, 4);
        int bytes = t.MetadataType switch
        {
            MetadataType.Byte or MetadataType.SByte => 1,
            MetadataType.Char or MetadataType.Int16 or MetadataType.UInt16 => 2,
            MetadataType.Int32 or MetadataType.UInt32 or MetadataType.Single or MetadataType.Pointer => 4,
            MetadataType.Int64 or MetadataType.UInt64 or MetadataType.Double => 8,
            _ => 0
        };
        if (bytes > 0) return (bytes, bytes);
        if (t is not TypeDefinition { IsSequentialLayout: true, IsValueType: true } d || d.PackingSize > 0 || d.ClassSize > 0)
            throw new InvalidDataException("Unknown element layout " + t);
        int alignment = 1;
        foreach (var field in d.Fields.Where(f => !f.IsStatic))
        {
            var (size, align) = Layout(field.FieldType);
            bytes = checked((bytes + align - 1) / align * align + size);
            alignment = Math.Max(alignment, align);
        }
        if (bytes == 0) throw new InvalidDataException("Empty element layout " + t);
        return layouts[t.FullName] = (checked((bytes + alignment - 1) / alignment * alignment), alignment);
    }
}
