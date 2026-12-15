using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class PointerLowering
{
    readonly HashSet<MethodDefinition> wordOutputs = [];

    // A one-element caller temporary is safe only if every use of the last
    // parameter ends directly in a word store. Reject aliases, forwarding,
    // reads of the pointer value, and branches while the address is live.
    static bool OnlyStoresWords(MethodDefinition method)
    {
        if (!method.IsStatic || !method.HasBody || method.Parameters.Count < 2 ||
            method.ReturnType.MetadataType != MetadataType.Void ||
            method.Parameters[^2].ParameterType.MetadataType != MetadataType.Int32 ||
            method.Parameters[^1].ParameterType is not PointerType { ElementType.MetadataType: MetadataType.Int32 or MetadataType.UInt32 })
            return false;
        var output = method.Parameters[^1];
        bool found = false;
        foreach (var i in method.Body.Instructions)
        {
            if (i.Operand != output && !(i.OpCode.Code is >= Code.Ldarg_0 and <= Code.Ldarg_3 &&
                i.OpCode.Code - Code.Ldarg_0 == output.Index)) continue;
            if (i.OpCode.Code is not (Code.Ldarg or Code.Ldarg_S or >= Code.Ldarg_0 and <= Code.Ldarg_3))
                return false;
            found = true;
            int above = 0;
            for (var step = i.Next; ; step = step.Next)
            {
                if (step == null) return false;
                if (step.OpCode == OpCodes.Stind_I4 && above == 1) break;
                if (step.OpCode == OpCodes.Add && above == 1) { above = 0; continue; }
                if (step.OpCode == OpCodes.Call && step.Operand is MethodReference { HasThis: false } call &&
                    call.ReturnType.MetadataType is MetadataType.Int32 or MetadataType.UInt32 && above >= call.Parameters.Count)
                {
                    above += 1 - call.Parameters.Count;
                    continue;
                }
                if (step.OpCode.FlowControl != FlowControl.Next) return false;
                int pop = step.OpCode.StackBehaviourPop switch
                {
                    StackBehaviour.Pop0 => 0,
                    StackBehaviour.Pop1 or StackBehaviour.Popi => 1,
                    StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_popi => 2,
                    _ => -1
                };
                if (pop < 0 || pop > above || step.OpCode.StackBehaviourPush is not (StackBehaviour.Push1 or StackBehaviour.Pushi))
                    return false;
                above += 1 - pop;
            }
        }
        return found;
    }

    enum Kind { Value, Address, Reference }
    static Kind Classify(TypeReference t) => t.FullName == "ILBackport.Address" ? Kind.Address :
        t.IsByReference ? Kind.Reference : Kind.Value;

    // Each instruction is interpreted once. All paths into a join must agree
    // about the stack, including the distinction between an array address and
    // a borrowed local/field. Preserve branch targets by editing nodes in place.
    void Rewrite(MethodDefinition method, bool consumer = false)
    {
        var body = method.Body;
        if (!consumer && body.ExceptionHandlers.Count != 0) throw new InvalidDataException("Pointer exceptions " + method);
        body.InitLocals = true;
        var il = body.GetILProcessor();
        var nodes = body.Instructions.ToArray();
        DataInitializers(nodes);
        var states = new Dictionary<Instruction, Kind[]>();
        var pending = new Queue<Instruction>();
        var edits = new Dictionary<Instruction, Instruction[]>();
        var ts = module.TypeSystem;
        void Merge(Instruction i, Kind[] state)
        {
            if (states.TryGetValue(i, out var previous))
            {
                if (!previous.SequenceEqual(state)) throw new InvalidDataException($"Pointer stack mismatch {method} at {i}");
                return;
            }
            states.Add(i, state);
            pending.Enqueue(i);
        }
        Merge(nodes[0], []);
        foreach (var h in body.ExceptionHandlers)
        {
            if (h.HandlerType is not (ExceptionHandlerType.Catch or ExceptionHandlerType.Finally))
                throw new InvalidDataException("Unsupported pointer handler in " + method);
            Merge(h.HandlerStart, h.HandlerType == ExceptionHandlerType.Catch ? [Kind.Value] : []);
        }
        while (pending.TryDequeue(out var i))
        {
            var stack = new Stack<Kind>(states[i]);
            var code = i.OpCode.Code;
            var original = Instruction.Create(OpCodes.Nop);
            original.OpCode = i.OpCode;
            original.Operand = i.Operand;
            InvalidDataException Error(string reason) => new($"{reason} at {method} {i}");
            Kind Pop() => stack.TryPop(out var k) ? k : throw Error("Stack underflow");
            void Require(Kind wanted)
            {
                var k = Pop();
                if (k != wanted) throw Error($"Expected {wanted}, found {k}");
            }
            void Emit(params Instruction[] replacement) => edits.Add(i, replacement);
            Instruction Call(string name) => Instruction.Create(OpCodes.Call, Helper(name));
            void Dereference(TypeReference element, TypeReference? stored = null)
            {
                if (stored != null) Require(Classify(stored));
                var receiver = Pop();
                if (receiver == Kind.Reference) return;
                if (receiver == Kind.Value && code is Code.Ldfld or Code.Ldflda or Code.Stfld) return;
                if (receiver != Kind.Address) throw Error("Not a managed address");
                switch (code)
                {
                    case Code.Ldind_U1: Emit(Call("ReadByte")); return;
                    case Code.Ldind_I1: Emit(Call("ReadByte"), Instruction.Create(OpCodes.Conv_I1)); return;
                    case Code.Stind_I1: Emit(Instruction.Create(OpCodes.Conv_U1), Call("WriteByte")); return;
                    case Code.Ldind_I4: case Code.Ldind_U4: Emit(Call("ReadWord")); return;
                    case Code.Stind_I4: Emit(Call("WriteWord")); return;
                }
                var size = Instruction.Create(OpCodes.Ldc_I4, Layout(element).bytes);
                var at = Instruction.Create(OpCodes.Call, Generic("At", element));
                if (stored == null) Emit(size, at, original);
                else
                {
                    var temp = new VariableDefinition(stored);
                    body.Variables.Add(temp);
                    Emit(Instruction.Create(OpCodes.Stloc, temp), size, at, Instruction.Create(OpCodes.Ldloc, temp), original);
                }
            }
            TypeReference IndirectType() => code switch
            {
                Code.Ldind_I1 or Code.Ldind_U1 or Code.Stind_I1 => ts.Byte,
                Code.Ldind_I2 or Code.Ldind_U2 or Code.Stind_I2 => ts.Int16,
                Code.Ldind_I4 or Code.Ldind_U4 or Code.Stind_I4 => ts.Int32,
                Code.Ldind_I8 or Code.Stind_I8 => ts.Int64,
                Code.Ldind_R4 or Code.Stind_R4 => ts.Single,
                Code.Ldind_R8 or Code.Stind_R8 => ts.Double,
                _ => throw Error("Unsupported memory operation")
            };
            switch (code)
            {
                case Code.Endfinally: case Code.Rethrow:
                    if (stack.Count != 0) throw Error("Non-empty exception edge");
                    continue;
                case Code.Leave: case Code.Leave_S:
                    if (stack.Count != 0) throw Error("Non-empty leave");
                    Merge((Instruction)i.Operand, []);
                    continue;
                case Code.Volatile: break;
                case Code.Ldftn: stack.Push(Kind.Value); break;
                case Code.Ldlen: case Code.Newarr: Require(Kind.Value); stack.Push(Kind.Value); break;
                case Code.Ldelem_U1: Require(Kind.Value); Require(Kind.Value); stack.Push(Kind.Value); break;
                case Code.Nop: case Code.Br: case Code.Br_S: break;
                case Code.Ldarg: case Code.Ldarg_S: case >= Code.Ldarg_0 and <= Code.Ldarg_3:
                {
                    int arg = i.Operand is ParameterDefinition p ? p.Index : code - Code.Ldarg_0 - (method.HasThis ? 1 : 0);
                    stack.Push(arg < 0 ? Kind.Value : Classify(method.Parameters[arg].ParameterType));
                    break;
                }
                case Code.Starg: case Code.Starg_S: Require(Classify(((ParameterDefinition)i.Operand).ParameterType)); break;
                case Code.Ldloc: case Code.Ldloc_S: case >= Code.Ldloc_0 and <= Code.Ldloc_3:
                    stack.Push(Classify((i.Operand as VariableDefinition ?? body.Variables[code - Code.Ldloc_0]).VariableType));
                    break;
                case Code.Stloc: case Code.Stloc_S: case >= Code.Stloc_0 and <= Code.Stloc_3:
                    Require(Classify((i.Operand as VariableDefinition ?? body.Variables[code - Code.Stloc_0]).VariableType));
                    break;
                case Code.Ldloca: case Code.Ldloca_S: case Code.Ldarga: case Code.Ldarga_S:
                    stack.Push(Kind.Reference); break;
                case Code.Dup: stack.Push(stack.Peek()); break;
                case Code.Pop: Pop(); break;
                case Code.Ldnull: case Code.Ldstr: case Code.Ldtoken:
                case >= Code.Ldc_I4_M1 and <= Code.Ldc_R8: stack.Push(Kind.Value); break;
                case Code.Sizeof:
                    Emit(Instruction.Create(OpCodes.Ldc_I4, Layout((TypeReference)i.Operand).bytes));
                    stack.Push(Kind.Value);
                    break;
                case Code.Localloc:
                    Require(Kind.Value);
                    Emit(Call("Stack")); stack.Push(Kind.Address);
                    break;
                case Code.Conv_U: case Code.Conv_I:
                    if (stack.Peek() == Kind.Reference) Emit(Instruction.Create(OpCodes.Nop));
                    else if (stack.Peek() == Kind.Address) Emit(Instruction.Create(OpCodes.Nop));
                    else if (i.Previous.OpCode == OpCodes.Ldc_I4_0 && code == Code.Conv_U && i.Next.OpCode != OpCodes.Localloc)
                    {
                        Pop();
                        Emit(Instruction.Create(OpCodes.Pop), Call("Null"));
                        stack.Push(Kind.Address);
                    }
                    else Emit(Instruction.Create(OpCodes.Conv_I4));
                    break;
                case Code.Add: case Code.Sub:
                    Require(Kind.Value);
                    if (stack.Peek() == Kind.Address) Emit(Call(code == Code.Add ? "Add" : "Subtract"));
                    else if (stack.Peek() != Kind.Value) throw Error("Arithmetic on borrowed memory");
                    break;
                case Code.Brfalse: case Code.Brfalse_S: case Code.Brtrue: case Code.Brtrue_S:
                    if (Pop() == Kind.Address) Emit(Call("HasValue"), original);
                    break;
                case Code.Beq: case Code.Beq_S: case Code.Bne_Un: case Code.Bne_Un_S: case Code.Ceq:
                {
                    var right = Pop();
                    Require(right);
                    if (right == Kind.Address)
                    {
                        if (code == Code.Ceq) Emit(Call("Same"));
                        else Emit(Call("Same"), Instruction.Create(code is Code.Beq or Code.Beq_S ? OpCodes.Brtrue : OpCodes.Brfalse, (Instruction)i.Operand));
                    }
                    if (code == Code.Ceq) stack.Push(Kind.Value);
                    break;
                }
                case Code.Ldind_I:
                    Require(Kind.Reference); Emit(Instruction.Create(OpCodes.Ldobj, Address)); stack.Push(Kind.Address); break;
                case Code.Stind_I:
                    Require(Kind.Address); Require(Kind.Reference); Emit(Instruction.Create(OpCodes.Stobj, Address)); break;
                case >= Code.Ldind_I1 and <= Code.Ldind_R8:
                    Dereference(IndirectType()); stack.Push(Kind.Value); break;
                case >= Code.Stind_I1 and <= Code.Stind_R8:
                    Dereference(IndirectType(), IndirectType()); break;
                case Code.Initobj: Dereference((TypeReference)i.Operand); break;
                case Code.Ldobj:
                    Dereference((TypeReference)i.Operand); stack.Push(Classify((TypeReference)i.Operand)); break;
                case Code.Stobj: Dereference((TypeReference)i.Operand, (TypeReference)i.Operand); break;
                case Code.Ldfld: case Code.Ldflda: case Code.Stfld:
                {
                    var field = (FieldReference)i.Operand;
                    Dereference(field.DeclaringType, code == Code.Stfld ? field.FieldType : null);
                    if (code != Code.Stfld) stack.Push(code == Code.Ldflda ? Kind.Reference : Classify(field.FieldType));
                    break;
                }
                case Code.Stsfld: Require(Classify(((FieldReference)i.Operand).FieldType)); break;
                case Code.Ldsfld: stack.Push(Classify(((FieldReference)i.Operand).FieldType)); break;
                case Code.Call: case Code.Callvirt: case Code.Newobj:
                {
                    var callee = (MethodReference)i.Operand;
                    // A counted output buffer of length one may point to an
                    // independent local instead of an allocated array. Project
                    // the value for this synchronous call and write it back.
                    if (code == Code.Call && callee is MethodDefinition local && wordOutputs.Contains(local) &&
                        Classify(callee.Parameters[^1].ParameterType) == Kind.Address &&
                        callee.Parameters[^2].ParameterType.MetadataType == MetadataType.Int32 &&
                        i.Previous?.OpCode == OpCodes.Conv_U && i.Previous.Previous is
                            { OpCode.Code: Code.Ldloca or Code.Ldloca_S, Operand: VariableDefinition output } argRef &&
                        argRef.Previous?.OpCode == OpCodes.Ldc_I4_1 &&
                        output.VariableType.MetadataType is MetadataType.UInt32 or MetadataType.Int32)
                    {
                        Require(Kind.Reference);
                        stack.Push(Kind.Address);
                        var cell = new VariableDefinition(Address);
                        body.Variables.Add(cell);
                        Emit(Instruction.Create(OpCodes.Ldind_I4), Instruction.Create(OpCodes.Ldc_I4_4),
                            Instruction.Create(OpCodes.Call, Generic("Single", ts.Int32)), Instruction.Create(OpCodes.Dup),
                            Instruction.Create(OpCodes.Stloc, cell), original, Instruction.Create(OpCodes.Ldloc, cell),
                            Instruction.Create(OpCodes.Ldc_I4_4), Instruction.Create(OpCodes.Call, Generic("Read", ts.Int32)),
                            Instruction.Create(OpCodes.Stloc, output));
                    }
                    foreach (var arg in callee.Parameters.Reverse()) Require(Classify(arg.ParameterType));
                    if (code != Code.Newobj && callee.HasThis && Pop() == Kind.Address) throw Error("Address receiver");
                    if (code == Code.Newobj) stack.Push(Kind.Value);
                    else if (callee.ReturnType.MetadataType != MetadataType.Void)
                        stack.Push(callee.ReturnType is RequiredModifierType { ElementType.IsByReference: true }
                            ? Kind.Reference : Classify(callee.ReturnType));
                    break;
                }
                case Code.Throw: Require(Kind.Value); continue;
                case Code.Ret:
                    if (method.ReturnType.MetadataType != MetadataType.Void) Require(Classify(method.ReturnType));
                    if (stack.Count != 0) throw Error("Nonempty return stack");
                    continue;
                default:
                    if (code is Code.Conv_Ovf_I4_Un or Code.Conv_I8 or Code.Conv_I4 or Code.Conv_I2 or Code.Conv_I1 or Code.Conv_U8 or Code.Conv_U4
                        or Code.Conv_U2 or Code.Conv_U1 or Code.Conv_R4 or Code.Conv_R8 or Code.Conv_R_Un or Code.Neg or Code.Not)
                    {
                        Require(Kind.Value); stack.Push(Kind.Value);
                    }
                    else if (code is Code.Mul or Code.Mul_Ovf_Un or Code.Div or Code.Div_Un or Code.Rem or Code.Rem_Un or
                        Code.Shl or Code.Shr or Code.Shr_Un or Code.Or or Code.And or Code.Xor or Code.Clt or Code.Clt_Un or Code.Cgt or Code.Cgt_Un)
                    {
                        Require(Kind.Value); Require(Kind.Value); stack.Push(Kind.Value);
                    }
                    else if (i.OpCode.FlowControl == FlowControl.Cond_Branch)
                    {
                        Require(Kind.Value); if (code != Code.Switch) Require(Kind.Value);
                    }
                    else throw Error("Unsupported pointer IL");
                    break;
            }
            var after = stack.Reverse().ToArray();
            if (i.Operand is Instruction branch) Merge(branch, after);
            if (i.Operand is Instruction[] cases) foreach (var entry in cases) Merge(entry, after);
            if (i.OpCode.FlowControl != FlowControl.Branch) Merge(i.Next ?? throw Error("Unexpected end"), after);
        }
        if (states.Count != nodes.Length) throw new InvalidDataException("Unreachable pointer instructions " + method);
        Changes += edits.Count;
        foreach (var (i, sequence) in edits)
        {
            i.OpCode = sequence[0].OpCode;
            i.Operand = sequence[0].Operand;
            var cursor = i;
            foreach (var op in sequence.Skip(1)) { il.InsertAfter(cursor, op); cursor = op; }
        }
    }

    // Roslyn initializes a primitive stack buffer from an RVA field via a
    // ReadOnlySpan and cpblk. Require exactly the same byte count throughout.
    void DataInitializers(Instruction[] nodes)
    {
        static int Constant(Instruction i) => i.OpCode.Code switch
        {
            Code.Ldc_I4 => (int)i.Operand, Code.Ldc_I4_S => (sbyte)i.Operand,
            >= Code.Ldc_I4_0 and <= Code.Ldc_I4_8 => i.OpCode.Code - Code.Ldc_I4_0,
            _ => -1
        };
        for (int n = 0; n + 13 < nodes.Length; n++)
        {
            var s = nodes.AsSpan(n, 14);
            int count = Constant(s[0]);
            if (count <= 0 || s[1].OpCode != OpCodes.Conv_U || s[2].OpCode != OpCodes.Localloc ||
                s[3].OpCode != OpCodes.Dup || s[4].OpCode != OpCodes.Ldtoken || s[4].Operand is not FieldDefinition data ||
                data.InitialValue.Length != count || s[5].Operand is not GenericInstanceMethod create ||
                create.Name != "CreateSpan" || create.DeclaringType.FullName != "System.Runtime.CompilerServices.RuntimeHelpers" ||
                s[6].OpCode.Code is not (Code.Stloc or Code.Stloc_S) || s[7].OpCode.Code is not (Code.Ldloca or Code.Ldloca_S) ||
                s[6].Operand != s[7].Operand || Constant(s[8]) != 0 || s[9].Operand is not MethodReference getter ||
                getter.Name != "get_Item" || getter.DeclaringType.GetElementType().FullName != "System.ReadOnlySpan`1" ||
                Constant(s[10]) != count || s[11].OpCode != OpCodes.Unaligned || s[12].OpCode != OpCodes.Cpblk) continue;
            var item = create.GenericArguments.Single();
            int width = Layout(item).bytes;
            if (count % width != 0 || !item.IsPrimitive || s[5].OpCode != OpCodes.Call || s[9].OpCode != OpCodes.Call ||
                getter.DeclaringType is not GenericInstanceType span || span.GenericArguments[0].FullName != item.FullName)
                continue;
            var temporary = (VariableDefinition)s[6].Operand;
            var interior = nodes.Skip(n + 1).Take(12).ToHashSet();
            if (nodes.Any(x => x.Operand is Instruction jump && interior.Contains(jump) ||
                x.Operand is Instruction[] jumps && jumps.Any(interior.Contains) ||
                !interior.Contains(x) && (x.Operand == temporary ||
                    x.OpCode.Code is >= Code.Ldloc_0 and <= Code.Ldloc_3 && x.OpCode.Code - Code.Ldloc_0 == temporary.Index ||
                    x.OpCode.Code is >= Code.Stloc_0 and <= Code.Stloc_3 && x.OpCode.Code - Code.Stloc_0 == temporary.Index))) continue;
            for (int k = 0; k < 13; k++) { s[k].OpCode = OpCodes.Nop; s[k].Operand = null; }
            s[0].OpCode = OpCodes.Ldtoken; s[0].Operand = data;
            s[1].OpCode = OpCodes.Ldc_I4; s[1].Operand = count / width;
            s[2].OpCode = OpCodes.Ldc_I4; s[2].Operand = width;
            s[3].OpCode = OpCodes.Call; s[3].Operand = Generic("Data", item);
        }
    }
}
