using Mono.Cecil;
using Mono.Cecil.Cil;

// The compiler may introduce a short-lived InlineArray local for a collection
// expression. A user-defined inline type is still a value (including in fields).
static partial class InlineArrays
{
    static bool SimpleLoad(Instruction i) => i.OpCode.Code is Code.Ldloc or Code.Ldloc_S or
        >= Code.Ldloc_0 and <= Code.Ldloc_3 or Code.Ldarg or Code.Ldarg_S or
        >= Code.Ldarg_0 and <= Code.Ldarg_3 || Rewriter.Constant(i) != null;

    // Only accept address-of-local -> get_Item -> immediate scalar load/store.
    // No ref local, call with an unknown consumer, return of a view or saved alias.
    static bool Confined(MethodBody body, Instruction store, TypeReference element)
    {
        if (!store.OpCode.Name.StartsWith("stloc", StringComparison.Ordinal) || Local(store) < 0 ||
            body.Variables[Local(store)].VariableType is not GenericInstanceType span ||
            span.ElementType.FullName != "System.Span`1" || span.GenericArguments[0].FullName != element.FullName)
            return false;
        bool Item(Instruction i) => i.OpCode == OpCodes.Call && i.Operand is MethodReference
            { Name: "get_Item", HasThis: true, ReturnType: ByReferenceType } get &&
            get.DeclaringType.FullName == span.FullName && get.Parameters.Count == 1 &&
            get.Parameters[0].ParameterType.MetadataType == MetadataType.Int32;
        int count = 0;
        bool Read(Instruction i) => !HasOtherEntry(body, i) && i.OpCode.Code ==
            (element.MetadataType == MetadataType.Byte ? Code.Ldind_U1 : Code.Ldind_I4);
        bool Index(Instruction i) => SimpleLoad(i) && !HasOtherEntry(body, i) &&
            Item(i.Next) && !HasOtherEntry(body, i.Next);
        foreach (var load in body.Instructions.Where(i => i != store && Local(i) == Local(store)))
        {
            if (load.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S) || !Index(load.Next)) return false;
            count++;
            var p = load.Next.Next.Next;
            if (Read(p)) continue;
            // Evaluate a small scalar RHS. Do not allow dup, stloc, jumps or
            // calls that could capture the address underneath the operands.
            int depth = 0;
            for (; p != null; p = p.Next)
            {
                if (HasOtherEntry(body, p)) return false;
                if (depth == 1 && p.OpCode.Code == (element.MetadataType == MetadataType.Byte ? Code.Stind_I1 : Code.Stind_I4)) break;
                if (SimpleLoad(p)) { depth++; continue; }
                if (p.OpCode.Code is Code.Ldloca or Code.Ldloca_S &&
                    body.Variables[Local(p)].VariableType.FullName == span.FullName &&
                    Index(p.Next) && Read(p.Next.Next.Next))
                {
                    depth++;
                    p = p.Next.Next.Next;
                    continue;
                }
                if (depth > 0 && p.OpCode.Name.StartsWith("conv.", StringComparison.Ordinal)) continue;
                if (depth >= 2 && p.OpCode.Code is Code.Add or Code.Sub or Code.And or Code.Or or Code.Xor)
                { depth--; continue; }
                return false;
            }
            if (p == null) return false;
        }
        return count > 1;
    }

    static bool Eligible(MethodDefinition method) => !method.IsConstructor && method.Body.InitLocals &&
        !method.Body.HasExceptionHandlers && !method.ReturnType.IsByReference && !method.ReturnType.IsPointer &&
        !method.Body.Instructions.Any(i => i.OpCode.Code is Code.Jmp or Code.Tail);

    static void LowerLocalViews(ModuleDefinition module, Target target, MethodDefinition[] helpers,
        Dictionary<TypeDefinition, FieldDefinition[]> buffers)
    {
        foreach (var method in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody && !m.IsConstructor))
        {
            var body = method.Body;
            var calls = body.Instructions.Where(i => i.OpCode == OpCodes.Call &&
                i.Operand is GenericInstanceMethod { Name: "InlineArrayAsSpan" } spec &&
                helpers.Contains(spec.ElementMethod)).ToArray();
            if (calls.Length == 0 || !Eligible(method)) continue;
            var il = body.GetILProcessor();
            var rentals = new List<(VariableDefinition Slot, GenericInstanceMethod Release)>();
            foreach (var call in calls)
            {
                var spec = (GenericInstanceMethod)call.Operand;
                var owner = spec.GenericArguments[0];
                var element = spec.GenericArguments[1];
                var local = call.Previous.Previous;
                var definition = owner.GetElementType() as TypeDefinition ?? module.GetType(owner.GetElementType().FullName);
                if (definition == null || !definition.IsSequentialLayout || definition.HasLayoutInfo ||
                    !buffers.TryGetValue(definition, out var fields) ||
                    (owner is GenericInstanceType g
                        ? g.GenericArguments.Count != 1 || fields[0].FieldType is not GenericParameter { Position: 0, Type: GenericParameterType.Type } ||
                          g.GenericArguments[0].FullName != element.FullName
                        : fields[0].FieldType.FullName != element.FullName) ||
                    Rewriter.Constant(call.Previous) != fields.Length ||
                    local.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S) ||
                    body.Variables[Local(local)].VariableType.FullName != owner.FullName ||
                    HasOtherEntry(body, call) || HasOtherEntry(body, call.Previous) || HasOtherEntry(body, call.Next)) continue;
                GenericInstanceType? writerView = null;
                bool writer = owner is TypeDefinition && fields.Length <= 32 && PlainValue(element) &&
                    Writer(call.Next, element, out writerView);
                if (!writer && (element.MetadataType is not (MetadataType.Byte or MetadataType.Int32) ||
                    !Confined(body, call.Next, element))) continue;
                var view = writerView ?? (GenericInstanceType)body.Variables[Local(call.Next)].VariableType;
                var ctor = new MethodReference(".ctor", module.TypeSystem.Void, view) { HasThis = true };
                GenericInstanceMethod Bind(string name)
                {
                    var library = target.Assemblies["Legacy"].MainModule.GetType("ILBackport.Library");
                    var result = new GenericInstanceMethod(module.ImportReference(library.Methods.Single(m => m.Name == name)));
                    result.GenericArguments.Add(element);
                    return result;
                }
                VariableDefinition Rental()
                {
                    var slot = new VariableDefinition(new ArrayType(element));
                    body.Variables.Add(slot);
                    rentals.Add((slot, Bind("ReturnInline")));
                    ctor.Parameters.Add(new ParameterDefinition(new ArrayType(view.ElementType.GenericParameters[0])));
                    ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
                    return slot;
                }
                if (target.AllowUnsafe)
                {
                    // Only an unboxed method local can use a stack address here.
                    // A byref argument or an object field could move during GC.
                    il.InsertAfter(local, Instruction.Create(OpCodes.Conv_U));
                    ctor.Parameters.Add(new ParameterDefinition(new PointerType(module.TypeSystem.Void)));
                }
                else if (writer)
                    BorrowForWriter(body, local, call.Next, fields, Rental(), Bind("RentInline"));
                else
                {
                    // Prove that this is the entire lifetime of the source value:
                    // initobj, N consecutive literal stores, then the span conversion.
                    var uses = body.Instructions.Where(i => Local(i) == Local(local)).ToArray();
                    if (uses.Length != fields.Length + 2 || uses[^1] != local ||
                        uses.Any(i => i.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S)) ||
                        uses[0].Next.OpCode != OpCodes.Initobj || uses[0].Next.Next != uses[1]) continue;
                    var cursor = uses[0].Next;
                    while (cursor != call && !HasOtherEntry(body, cursor)) cursor = cursor.Next;
                    if (cursor != call) continue;
                    bool literal = true;
                    for (int n = 0; n < fields.Length; n++)
                    {
                        var index = uses[n + 1].Next;
                        if (Rewriter.Constant(index) != n ||
                            index.Next.Operand is not GenericInstanceMethod { Name: "InlineArrayElementRef" } item ||
                            !helpers.Contains(item.ElementMethod) || item.GenericArguments[0].FullName != owner.FullName ||
                            item.GenericArguments[1].FullName != element.FullName ||
                            Rewriter.Constant(index.Next.Next) == null ||
                            index.Next.Next.Next.OpCode.Code != (element.MetadataType == MetadataType.Byte ? Code.Stind_I1 : Code.Stind_I4) ||
                            index.Next.Next.Next.Next != uses[n + 2]) { literal = false; break; }
                    }
                    if (!literal) continue;
                    var slot = Rental();
                    uses[0].OpCode = OpCodes.Ldloca;
                    uses[0].Operand = slot;
                    uses[0].Next.OpCode = OpCodes.Call;
                    uses[0].Next.Operand = Bind("RentInline");
                    il.InsertAfter(uses[0], Instruction.Create(OpCodes.Ldc_I4, fields.Length));
                    foreach (var load in uses.Skip(1))
                    {
                        load.OpCode = OpCodes.Ldloc;
                        load.Operand = slot;
                        if (load == local) continue;
                        load.Next.Next.OpCode = OpCodes.Ldelema;
                        load.Next.Next.Operand = element;
                    }
                    il.InsertAfter(local, Instruction.Create(OpCodes.Ldc_I4_0));
                }
                ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
                call.OpCode = OpCodes.Newobj;
                call.Operand = ctor;
            }
            if (rentals.Count == 0) continue;
            ReturnRentals(method, rentals);
        }
    }

    static void ReturnRentals(MethodDefinition method, List<(VariableDefinition Slot, GenericInstanceMethod Release)> rentals)
    {
        var body = method.Body;
        var il = body.GetILProcessor();
        var first = body.Instructions[0];
        var cleanup = Instruction.Create(OpCodes.Nop);
        VariableDefinition? result = null;
        if (method.ReturnType.MetadataType != MetadataType.Void)
            body.Variables.Add(result = new VariableDefinition(method.ReturnType));
        var finish = result == null ? Instruction.Create(OpCodes.Ret) : Instruction.Create(OpCodes.Ldloc, result);
        foreach (var ret in body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToArray())
        {
            if (result == null) { ret.OpCode = OpCodes.Leave; ret.Operand = finish; }
            else
            {
                ret.OpCode = OpCodes.Stloc;
                ret.Operand = result;
                il.InsertAfter(ret, Instruction.Create(OpCodes.Leave, finish));
            }
        }
        il.Append(cleanup);
        foreach (var (slot, release) in rentals)
        {
            il.Append(Instruction.Create(OpCodes.Ldloc, slot));
            il.Append(Instruction.Create(OpCodes.Call, release));
        }
        il.Append(Instruction.Create(OpCodes.Endfinally));
        il.Append(finish);
        if (result != null) il.Emit(OpCodes.Ret);
        body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
        {
            TryStart = first, TryEnd = cleanup, HandlerStart = cleanup, HandlerEnd = finish
        });
    }
}
