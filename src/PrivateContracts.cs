using Mono.Cecil;
using Mono.Cecil.Cil;

static class PrivateContracts
{
    // Some private types implement read-only interfaces but no mutable list
    // or dictionary. Preserve their slots instead of mapping them to IList.
    public static void Lower(ModuleDefinition module, Target target, Profile profile)
    {
        if (profile.PrivateReadOnlyContracts.Length != 0 && profile.Target != "net35")
            throw new InvalidDataException("Private read-only contracts require net35.");
        if (profile.Target != "net35") return;
        var legacy = target.Assemblies["Legacy"].MainModule;
        foreach (var name in profile.PrivateReadOnlyContracts)
        {
            if (module.GetType(name) is not { IsNotPublic: true, IsSealed: true } owner ||
                owner.Methods.Any(m => m.HasOverrides && m.Overrides.Any(o => ReadOnly(o.DeclaringType))))
                throw new InvalidDataException("Expected internal sealed type with implicit implementations: " + name);
            var slots = owner.Interfaces.Where(i => ReadOnly(i.InterfaceType)).ToArray();
            if (slots.Length == 0) throw new InvalidDataException("No read-only contracts on " + name);
            foreach (var slot in slots)
            {
                var contract = (GenericInstanceType)slot.InterfaceType;
                var view = new GenericInstanceType(module.ImportReference(legacy.GetType("ILBackport." + contract.Name)));
                foreach (var arg in contract.GenericArguments) view.GenericArguments.Add(arg);
                slot.InterfaceType = view;
            }
        }
        static bool ReadOnly(TypeReference t) => t is GenericInstanceType g && g.ElementType.FullName is
            "System.Collections.Generic.IReadOnlyList`1" or "System.Collections.Generic.IReadOnlyCollection`1" or
            "System.Collections.Generic.IReadOnlyDictionary`2";

        // CLR 2 has no Monitor.IsEntered. Instrument a private lock only if
        // every access is known, from allocation to matching Enter/Exit.
        var candidates = new HashSet<FieldDefinition>();
        var uses = new Dictionary<FieldDefinition, List<(MethodDefinition, Instruction)>>();
        foreach (var m in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
        foreach (var i in m.Body.Instructions)
        {
            if (i.Operand is not FieldReference r || r.DeclaringType.Scope != module ||
                r.FieldType.MetadataType != MetadataType.Object) continue;
            if (r.Resolve() is not { IsPrivate: true, IsInitOnly: true, IsStatic: false } field ||
                field.DeclaringType.HasGenericParameters) continue;
            if (!uses.TryGetValue(field, out var list)) uses.Add(field, list = []);
            list.Add((m, i));
            if (i.Next?.Operand is MethodReference { FullName: "System.Boolean System.Threading.Monitor::IsEntered(System.Object)" })
                candidates.Add(field);
        }
        foreach (var field in candidates)
        {
            var list = uses[field];
            if (list.Count(x => x.Item2.OpCode == OpCodes.Stfld) != 1 || !list.All(x => Valid(x.Item1, x.Item2))) continue;
            var gate = legacy.GetType("ILBackport.OwnedMonitor");
            foreach (var (_, i) in list)
            {
                if (i.OpCode == OpCodes.Stfld)
                    i.Previous.Operand = module.ImportReference(gate.Methods.Single(m => m.IsConstructor));
                else
                {
                    var call = (MethodReference)i.Next.Operand;
                    i.Next.Operand = module.ImportReference(gate.Methods.Single(m => m.Name == call.Name));
                }
            }
        }

        static bool Valid(MethodDefinition owner, Instruction i)
        {
            if (i.OpCode == OpCodes.Stfld)
                return owner.IsConstructor && i.Previous is { OpCode.Code: Code.Newobj,
                    Operand: MethodReference { FullName: "System.Void System.Object::.ctor()" } } && !JumpInto(owner, i);
            return i.OpCode == OpCodes.Ldfld && i.Next is { OpCode.Code: Code.Call, Operand: MethodReference call } &&
                (call.FullName is "System.Void System.Threading.Monitor::Enter(System.Object)" or
                    "System.Void System.Threading.Monitor::Exit(System.Object)" or
                    "System.Boolean System.Threading.Monitor::IsEntered(System.Object)") && !JumpInto(owner, i.Next);
        }
        static bool JumpInto(MethodDefinition m, Instruction site) => m.Body.Instructions.Any(b =>
            b.Operand == site || b.Operand is Instruction[] targets && targets.Contains(site));
    }
}
