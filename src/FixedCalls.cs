using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class PointerLowering
{
    internal MethodDefinition? FindFixedTarget(MethodReference source)
    {
        if (source.HasThis || source.HasGenericParameters || source.ReturnType.MetadataType != MetadataType.Void ||
            source.Parameters.Count == 0 || source.Parameters[0].ParameterType is not PointerType receiver ||
            !target.Assemblies.TryGetValue(source.DeclaringType.Scope.Name, out var assembly)) return null;
        var type = assembly.MainModule.GetType(source.DeclaringType.FullName);
        var parameters = source.Parameters.Select((p, n) => n == 0 ? receiver.ElementType.FullName + "&" :
            p.ParameterType.IsPointer ? address.FullName : p.ParameterType.FullName).ToArray();
        var candidates = type?.Methods.Where(t => t.IsStatic && t.IsPublic && t.Name == source.Name &&
            !t.HasGenericParameters && t.ReturnType.MetadataType == MetadataType.Void &&
            t.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(parameters)).ToArray();
        return candidates is [var callee] ? callee : null;
    }

    // Bridge a Roslyn fixed (&owner.field) site into an independently
    // converted dependency. Only a direct ref receiver, scalar operands,
    // null pointers and one synchronous single-item in/out local are allowed.
    internal void LowerFixedCalls(string[] signatures)
    {
        var remaining = signatures.ToHashSet();
        foreach (var m in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
        foreach (var instruction in m.Body.Instructions.ToArray())
        {
            if (instruction.Operand is not MethodReference source || !signatures.Contains(source.FullName)) continue;
            remaining.Remove(source.FullName);
            if (instruction.OpCode != OpCodes.Call || FindFixedTarget(source) is not { } callee)
                throw new InvalidDataException("No unique converted signature " + source);
            LowerFixedSite(m, instruction, source, callee.Module, callee);
            Changes++;
        }
        if (remaining.Count != 0) throw new InvalidDataException("No fixed call to " + remaining.First());
    }

    void LowerFixedSite(MethodDefinition method, Instruction call, MethodReference source, ModuleDefinition dependency, MethodDefinition callee)
    {
        var body = method.Body;
        var il = body.GetILProcessor();
        InvalidDataException Error() => new("Unsupported fixed scope at " + method + " " + call);
        VariableDefinition? Load(Instruction node) => node.OpCode.Code switch
        {
            Code.Ldloc or Code.Ldloc_S => (VariableDefinition)node.Operand,
            >= Code.Ldloc_0 and <= Code.Ldloc_3 => body.Variables[node.OpCode.Code - Code.Ldloc_0],
            _ => null
        };
        VariableDefinition? Store(Instruction node) => node.OpCode.Code switch
        {
            Code.Stloc or Code.Stloc_S => (VariableDefinition)node.Operand,
            >= Code.Stloc_0 and <= Code.Stloc_3 => body.Variables[node.OpCode.Code - Code.Stloc_0],
            _ => null
        };
        static void Remove(Instruction node) { node.OpCode = OpCodes.Nop; node.Operand = null; }
        var end = call.Next;
        if (end?.OpCode != OpCodes.Ldc_I4_0 || end.Next?.OpCode != OpCodes.Conv_U || end.Next.Next == null ||
            Store(end.Next.Next) is not { VariableType: PinnedType { ElementType: ByReferenceType reference } } pin ||
            reference.ElementType.FullName != source.Parameters[0].ParameterType.GetElementType().FullName) throw Error();

        var cursor = call.Previous;
        Instruction? temporary = null;
        int width = 0;
        var nulls = new List<Instruction>();
        for (int n = source.Parameters.Count - 1; n > 0; n--)
        {
            if (cursor == null) throw Error();
            if (source.Parameters[n].ParameterType is PointerType pt)
            {
                if (cursor.OpCode != OpCodes.Conv_U || cursor.Previous == null) throw Error();
                var arg = cursor.Previous;
                if (arg.OpCode == OpCodes.Ldc_I4_0) nulls.Add(arg);
                else
                {
                    if (temporary != null || arg.OpCode.Code is not (Code.Ldloca or Code.Ldloca_S) ||
                        arg.Operand is not VariableDefinition item || item.VariableType.FullName != pt.ElementType.FullName ||
                        pt.ElementType.Scope.Name != dependency.Assembly.Name.Name ||
                        body.ExceptionHandlers.Count != 0 || cursor.Next.OpCode != OpCodes.Ldc_I4_1 ||
                        body.Instructions.Count(x => x.Operand == item && x.OpCode.Code is Code.Ldloca or Code.Ldloca_S) != 1)
                        throw Error();
                    var layout = dependency.GetType(pt.ElementType.FullName) ?? throw Error();
                    width = Layout(layout).bytes;
                    temporary = arg;
                }
                cursor = arg.Previous;
            }
            else
            {
                if (!source.Parameters[n].ParameterType.IsPrimitive ||
                    cursor.OpCode.Code is not (Code.Ldarg or Code.Ldarg_S or >= Code.Ldarg_0 and <= Code.Ldarg_3 or
                        >= Code.Ldc_I4_M1 and <= Code.Ldc_R8)) throw Error();
                cursor = cursor.Previous;
            }
        }
        if (cursor?.OpCode != OpCodes.Conv_U || cursor.Previous == null || Load(cursor.Previous) != pin ||
            cursor.Previous.Previous == null || Store(cursor.Previous.Previous) != pin ||
            cursor.Previous.Previous.Previous?.OpCode != OpCodes.Ldflda ||
            body.Instructions.Count(x => Load(x) == pin || Store(x) == pin || x.Operand == pin) != 3)
            throw Error();
        var scope = new HashSet<Instruction>();
        for (var node = cursor.Previous.Previous; node != end.Next.Next.Next; node = node.Next) scope.Add(node);
        if (body.Instructions.Any(x => x.Operand is Instruction jump && scope.Contains(jump) ||
            x.Operand is Instruction[] cases && cases.Any(scope.Contains)) ||
            body.ExceptionHandlers.Any(h => scope.Contains(h.TryStart) || scope.Contains(h.TryEnd) ||
                scope.Contains(h.HandlerStart) || scope.Contains(h.HandlerEnd))) throw Error();

        pin.VariableType = reference;
        Remove(cursor);
        Remove(end.Next.Next);
        Remove(end.Next);
        Remove(end);
        foreach (var node in nulls)
        {
            node.OpCode = OpCodes.Call;
            node.Operand = Helper("Null");
            Remove(node.Next);
        }
        if (temporary != null)
        {
            var item = (VariableDefinition)temporary.Operand;
            var saved = new VariableDefinition(Address);
            body.Variables.Add(saved);
            body.InitLocals = true;
            temporary.OpCode = OpCodes.Ldloc;
            var size = temporary.Next;
            size.OpCode = OpCodes.Ldc_I4;
            size.Operand = width;
            var init = Instruction.Create(OpCodes.Call, Generic("Single", item.VariableType));
            il.InsertAfter(size, init);
            var dup = Instruction.Create(OpCodes.Dup);
            il.InsertAfter(init, dup);
            il.InsertAfter(dup, Instruction.Create(OpCodes.Stloc, saved));
            il.InsertBefore(end, Instruction.Create(OpCodes.Ldloc, saved));
            il.InsertBefore(end, Instruction.Create(OpCodes.Ldc_I4, width));
            il.InsertBefore(end, Instruction.Create(OpCodes.Call, Generic("Read", item.VariableType)));
            il.InsertBefore(end, Instruction.Create(OpCodes.Stloc, item));
        }
        // Keep the caller's existing type references. Their assembly scopes
        // are retargeted together later (the dependency may lose a strong name).
        var mapped = new MethodReference(callee.Name, source.ReturnType, source.DeclaringType);
        foreach (var p in source.Parameters)
        {
            var type = p.ParameterType is not PointerType pt ? p.ParameterType :
                p.Index == 0 ? new ByReferenceType(pt.ElementType) : Address;
            mapped.Parameters.Add(new ParameterDefinition(type));
        }
        call.Operand = mapped;
    }
}
