using Mono.Cecil;
using Mono.Cecil.Cil;

// The legacy runtimes have no System.Runtime.Intrinsics implementation.
// Evaluate only the framework feature probes. Keep actual instructions, calls
// and exceptions on every path that could still execute.
sealed class HardwareGuards
{
    public int Probes { get; private set; }
    public int Forwarders { get; private set; }
    public int Branches { get; private set; }
    public int InstructionsRemoved { get; private set; }
    public int LocalsRemoved { get; private set; }
    public List<string> PrivateHelpersRemoved { get; } = [];
    readonly HashSet<MethodDefinition> lostCalls = [];
    readonly HashSet<MethodDefinition> wrappers = [];

    bool Forwarded(Instruction i) => i.OpCode == OpCodes.Call &&
        i.Operand is MethodDefinition m && wrappers.Contains(m);

    static bool Intrinsic(TypeReference type) =>
        type.Scope is AssemblyNameReference { Name: "System.Runtime.Intrinsics" } scope &&
        Convert.ToHexString(scope.PublicKeyToken) == "CC7B13FFCD2DDD51" &&
        type.FullName.StartsWith("System.Runtime.Intrinsics.", StringComparison.Ordinal);

    static bool Probe(Instruction i) =>
        i.OpCode == OpCodes.Call && i.Previous?.OpCode.OpCodeType != OpCodeType.Prefix &&
        i.Operand is MethodReference { HasThis: false, HasParameters: false, HasGenericParameters: false,
            ReturnType.MetadataType: MetadataType.Boolean, DeclaringType: var type } call &&
        Intrinsic(type) && (call.Name == "get_IsSupported" &&
            (type.FullName.StartsWith("System.Runtime.Intrinsics.X86.", StringComparison.Ordinal) ||
             type.FullName.StartsWith("System.Runtime.Intrinsics.Arm.", StringComparison.Ordinal)) ||
            call.Name == "get_IsHardwareAccelerated" && type.Name is "Vector64" or "Vector128" or "Vector256" or "Vector512");

    public void Apply(ModuleDefinition module, Profile profile)
    {
        if (profile.Target is not ("net35" or "wp7")) return;
        var methods = module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody).ToArray();
        foreach (var method in methods)
            if (method.IsStatic && !method.HasParameters && !method.HasGenericParameters &&
                method.ReturnType.MetadataType == MetadataType.Boolean && !method.Body.HasExceptionHandlers &&
                method.Body.Instructions is [var probe, { OpCode.Code: Code.Ret }] && Probe(probe))
                wrappers.Add(method);
        foreach (var method in methods)
            if (method.Body.Instructions.Any(i => Probe(i) || Forwarded(i))) Optimize(method.Body);
        if (!profile.PruneIntrinsicHelpers || lostCalls.Count == 0) return;

        // Opt-in closed world for private hardware helpers. Any surviving
        // reference (including ldftn/ldtoken), or a by-name lookup, vetoes it.
        var names = lostCalls.Select(m => m.Name).ToHashSet();
        foreach (var m in methods)
        foreach (var i in m.Body.Instructions)
        {
            if (i.Operand is MethodReference call && names.Contains(call.Name) &&
                call.DeclaringType.GetElementType().Scope == module)
                lostCalls.RemoveWhere(x => x.Name == call.Name && x.DeclaringType.FullName == call.DeclaringType.GetElementType().FullName);
            if (i.Operand is string name && names.Contains(name))
                lostCalls.RemoveWhere(x => x.Name == name);
        }
        foreach (var m in lostCalls.OrderBy(m => m.FullName))
        {
            if (!m.IsPrivate || !m.IsStatic || m.IsSpecialName || m.HasCustomAttributes || m.HasOverrides ||
                m.IsVirtual || !m.HasBody || m.HasGenericParameters || m == module.EntryPoint ||
                !m.Body.Instructions.Any(i => i.Operand is MethodReference r && Intrinsic(r.DeclaringType))) continue;
            PrivateHelpersRemoved.Add(m.FullName);
            m.DeclaringType.Methods.Remove(m);
        }
    }

    // null means unknown, absence of a frame means unreachable. At a join a
    // constant survives only if *all* predecessors agree, including back edges.
    sealed class Frame(int count)
    {
        public int?[] Locals = new int?[count];
        public List<int?> Stack = [];
        public Frame Copy() => new(0) { Locals = (int?[])Locals.Clone(), Stack = [.. Stack] };
        public int? Pop()
        {
            if (Stack.Count == 0) throw new InvalidDataException("Stack underflow during hardware guard analysis.");
            var result = Stack[^1];
            Stack.RemoveAt(Stack.Count - 1);
            return result;
        }
        public bool Merge(Frame from)
        {
            if (Stack.Count != from.Stack.Count) throw new InvalidDataException("Inconsistent stack at hardware guard join.");
            bool changed = false;
            for (int i = 0; i < Locals.Length; i++)
                if (Locals[i] != null && Locals[i] != from.Locals[i]) { Locals[i] = null; changed = true; }
            for (int i = 0; i < Stack.Count; i++)
                if (Stack[i] != null && Stack[i] != from.Stack[i]) { Stack[i] = null; changed = true; }
            return changed;
        }
    }

    static int Slot(Instruction i) => i.OpCode.Code switch
    {
        >= Code.Stloc_0 and <= Code.Stloc_3 => i.OpCode.Code - Code.Stloc_0,
        >= Code.Ldloc_0 and <= Code.Ldloc_3 => i.OpCode.Code - Code.Ldloc_0,
        _ => (i.Operand as VariableDefinition)?.Index ?? -1
    };

    static int? Eval(Code op, int? left, int? right)
    {
        if (op == Code.And && (left == 0 || right == 0)) return 0;
        if (left is not int a || right is not int b) return null;
        return op switch
        {
            Code.Ceq or Code.Beq or Code.Beq_S => a == b ? 1 : 0,
            Code.Bne_Un or Code.Bne_Un_S => a != b ? 1 : 0,
            Code.And => a & b, Code.Or => a | b, Code.Xor => a ^ b,
            Code.Add => unchecked(a + b), Code.Sub => unchecked(a - b),
            _ => null
        };
    }

    bool Transfer(Instruction i, Frame f, MetadataType[] track)
    {
        var code = i.OpCode.Code;
        if (Probe(i) || Forwarded(i)) { f.Stack.Add(0); return true; }
        if (Rewriter.Constant(i) is int value) { f.Stack.Add(value); return true; }
        switch (code)
        {
            case Code.Ldc_I4_M1: f.Stack.Add(-1); return true;
            case Code.Dup: f.Stack.Add(f.Stack[^1]); return true;
            case >= Code.Ldloc_0 and <= Code.Ldloc_3 or Code.Ldloc or Code.Ldloc_S:
                f.Stack.Add(f.Locals[Slot(i)]); return true;
            case >= Code.Stloc_0 and <= Code.Stloc_3 or Code.Stloc or Code.Stloc_S:
                var stored = f.Pop();
                f.Locals[Slot(i)] = track[Slot(i)] switch
                {
                    MetadataType.Int32 or MetadataType.UInt32 => stored,
                    MetadataType.Boolean when stored is 0 or 1 => stored,
                    _ => null
                };
                return true;
            case Code.And or Code.Or or Code.Xor or Code.Ceq or Code.Add or Code.Sub:
                var right = f.Pop();
                f.Stack.Add(Eval(code, f.Pop(), right));
                return true;
            case Code.Call or Code.Callvirt or Code.Newobj or Code.Calli:
                var call = (IMethodSignature)i.Operand;
                if (call.CallingConvention == MethodCallingConvention.VarArg) return false;
                int n = call.Parameters.Count + (call.HasThis && code != Code.Newobj ? 1 : 0) + (code == Code.Calli ? 1 : 0);
                while (n-- > 0) f.Pop();
                if (code == Code.Newobj || call.ReturnType.MetadataType != MetadataType.Void) f.Stack.Add(null);
                return true;
        }
        int pop = i.OpCode.StackBehaviourPop switch
        {
            StackBehaviour.Pop0 => 0,
            StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
            StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or
            StackBehaviour.Popi_popi8 or StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8 or
            StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi => 2,
            StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8 or
            StackBehaviour.Popref_popi_popr4 or StackBehaviour.Popref_popi_popr8 or StackBehaviour.Popref_popi_popref => 3,
            _ => -1
        };
        if (pop < 0 || i.OpCode.StackBehaviourPush == StackBehaviour.Varpush) return false;
        while (pop-- > 0) f.Pop();
        if (i.OpCode.StackBehaviourPush != StackBehaviour.Push0) f.Stack.Add(null);
        return true;
    }

    void Optimize(MethodBody body)
    {
        var code = body.Instructions;
        var track = body.Variables.Select(v => v.VariableType.MetadataType).ToArray();
        foreach (var i in code)
            if (i.OpCode.Code is Code.Ldloca or Code.Ldloca_S) track[Slot(i)] = MetadataType.Void;
        var states = new Dictionary<Instruction, Frame>();
        var pending = new Queue<Instruction>();
        var folded = new Dictionary<Instruction, (int Count, Instruction? Jump)>();
        void Visit(Instruction i, Frame f)
        {
            if (!states.TryGetValue(i, out var old)) states[i] = f.Copy();
            else if (!old.Merge(f)) return;
            pending.Enqueue(i);
        }
        Visit(code[0], new Frame(track.Length));
        foreach (var h in body.ExceptionHandlers)
        {
            var entry = new Frame(track.Length);
            if (h.HandlerType is ExceptionHandlerType.Catch or ExceptionHandlerType.Filter) entry.Stack.Add(null);
            Visit(h.HandlerStart, entry);
            if (h.FilterStart != null) Visit(h.FilterStart, entry);
        }
        while (pending.TryDequeue(out var i))
        {
            var f = states[i].Copy();
            switch (i.OpCode.FlowControl)
            {
                case FlowControl.Throw or FlowControl.Return: continue;
                case FlowControl.Branch:
                    if (i.Operand is not Instruction dest) return;
                    Visit(dest, i.OpCode.Code is Code.Leave or Code.Leave_S ? new Frame(track.Length) : f);
                    continue;
                case FlowControl.Cond_Branch:
                    folded.Remove(i);
                    var right = f.Pop();
                    if (i.Operand is Instruction[] table)
                    {
                        if (right is int key)
                        {
                            var branch = (uint)key < table.Length ? table[key] : null;
                            folded[i] = (1, branch);
                            Visit(branch ?? i.Next, f);
                            continue;
                        }
                        foreach (var label in table) Visit(label, f);
                    }
                    else
                    {
                        int count = i.OpCode.StackBehaviourPop == StackBehaviour.Popi ? 1 : 2;
                        int? take = count == 2 ? Eval(i.OpCode.Code, f.Pop(), right)
                            : right == null ? null : (right == 0) == (i.OpCode.Code is Code.Brfalse or Code.Brfalse_S) ? 1 : 0;
                        var label = (Instruction)i.Operand;
                        if (take != null)
                        {
                            folded[i] = (count, take == 1 ? label : null);
                            Visit(take == 1 ? label : i.Next, f);
                            continue;
                        }
                        Visit(label, f);
                    }
                    break;
                default:
                    if (!Transfer(i, f, track)) return;
                    break;
            }
            Visit(i.Next, f);
        }
        foreach (var h in body.ExceptionHandlers)
            if (!states.ContainsKey(h.TryStart) || h.TryEnd != null && !states.ContainsKey(h.TryEnd) ||
                h.HandlerEnd != null && !states.ContainsKey(h.HandlerEnd)) return;

        var il = body.GetILProcessor();
        var deadLocals = new HashSet<VariableDefinition>();
        foreach (var i in code.ToArray())
        {
            if (!states.ContainsKey(i))
            {
                if (Slot(i) >= 0) deadLocals.Add(body.Variables[Slot(i)]);
                if (i.Operand is MethodDefinition m && i.OpCode == OpCodes.Call) lostCalls.Add(m);
                il.Remove(i);
                InstructionsRemoved++;
            }
            // Keep the call to preserve type initialization and side effects.
            else if (Forwarded(i)) Forwarders++;
            else if (Probe(i))
            {
                i.OpCode = OpCodes.Ldc_I4_0;
                i.Operand = null;
                Probes++;
            }
            else if (folded.TryGetValue(i, out var change))
            {
                // Retain evaluation, including calls with side effects and
                // paths merging at the conditional branch itself.
                i.OpCode = OpCodes.Pop;
                i.Operand = null;
                var end = i;
                if (change.Count == 2) { il.InsertAfter(i, Instruction.Create(OpCodes.Pop)); end = i.Next; }
                if (change.Jump != null) il.InsertAfter(end, Instruction.Create(OpCodes.Br, change.Jump));
                Branches++;
            }
        }
        if (deadLocals.Count == 0) return;
        foreach (var i in code)
            if (Slot(i) >= 0) deadLocals.Remove(body.Variables[Slot(i)]);
        if (deadLocals.Count == 0) return;
        foreach (var i in code)
            if (i.Operand == null && Slot(i) >= 0)
            {
                i.Operand = body.Variables[Slot(i)];
                i.OpCode = i.OpCode.Code <= Code.Ldloc_3 ? OpCodes.Ldloc : OpCodes.Stloc;
            }
        foreach (var local in deadLocals.OrderByDescending(v => v.Index)) body.Variables.Remove(local);
        LocalsRemoved += deadLocals.Count;
    }
}
