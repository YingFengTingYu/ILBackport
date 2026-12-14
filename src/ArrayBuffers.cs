using Mono.Cecil;
using Mono.Cecil.Cil;

// Explicit opt-in for a byte MemoryManager owning a private SafeHandle.
// Keep the original disposal, lock, notification and generation logic.
static class ArrayBuffers
{
    public static string[] Lower(ModuleDefinition module, Target target, Profile profile, Dictionary<TypeDefinition, string> blocked, HashSet<MethodDefinition> consumers)
    {
        var removed = new List<string>();
        foreach (var (name, fieldName) in profile.ArrayBuffers)
        {
            var owner = module.GetType(name) ?? throw new InvalidDataException(name);
            var field = owner.Fields.Single(f => f.Name == fieldName && f.IsPrivate);
            if (owner.BaseType.FullName != "System.Buffers.MemoryManager`1<System.Byte>" ||
                field.FieldType is not TypeDefinition handle || handle.DeclaringType != owner ||
                handle.BaseType.FullName != "System.Runtime.InteropServices.SafeHandle" || !handle.IsNestedPrivate ||
                profile.Target == "netstandard2.0")
                throw new InvalidDataException("Unsupported storage " + field);
            var pointer = target.Assemblies["Legacy"].MainModule.GetType("ILBackport.BytePointer");
            var slots = owner.NestedTypes.Append(owner).Where(t => t.BaseType?.FullName == owner.BaseType.FullName)
                .SelectMany(t => t.Methods).Where(m => m.IsVirtual && m.Name is "Pin" or "Unpin").ToHashSet();
            var getters = new HashSet<MethodDefinition>();
            int allocations = 0, views = 0, releases = 0;
            foreach (var method in owner.Methods.Where(m => m.HasBody && !slots.Contains(m)))
            foreach (var instruction in method.Body.Instructions.Where(i => i.Operand == field).ToArray())
            {
                if (instruction.OpCode == OpCodes.Stfld && method.IsConstructor &&
                    instruction.Previous is { OpCode.Code: Code.Newobj, Operand: MethodReference ctor } alloc &&
                    ctor.DeclaringType == handle && ctor.Parameters.Count == 1 && ctor.Parameters[0].ParameterType.MetadataType == MetadataType.Int32)
                {
                    alloc.OpCode = OpCodes.Newarr;
                    alloc.Operand = module.TypeSystem.Byte;
                    allocations++;
                    continue;
                }
                if (instruction.OpCode != OpCodes.Ldfld || instruction.Next is not { Operand: MethodReference use } call ||
                    use.DeclaringType.FullName != "System.Runtime.InteropServices.SafeHandle")
                    throw new InvalidDataException("Unexpected handle access " + method);
                if (use.Name == "Dispose" && method.Name == "Dispose")
                {
                    instruction.OpCode = OpCodes.Ldnull;
                    instruction.Operand = null;
                    call.OpCode = OpCodes.Stfld;
                    call.Operand = field;
                    releases++;
                    continue;
                }
                if (use.Name != "DangerousGetHandle") throw new InvalidDataException(use.FullName);
                call.OpCode = OpCodes.Nop;
                call.Operand = null;
                if (call.Next.Next?.Next is { OpCode.Code: Code.Newobj, Operand: MethodReference span } create &&
                    span.DeclaringType.FullName == "System.Span`1<System.Byte>" && span.Parameters.Count == 2 && span.Parameters[0].ParameterType.IsPointer)
                {
                    create.OpCode = OpCodes.Call;
                    create.Operand = module.ImportReference(pointer.Methods.Single(m => m.Name == "View"));
                    views++;
                }
                else if (method.ReturnType.FullName == "System.Byte*" && !method.IsVirtual &&
                    call.Next.OpCode == OpCodes.Ldarg_1 && call.Next.Next?.OpCode == OpCodes.Add && call.Next.Next.Next.OpCode == OpCodes.Ret)
                {
                    method.ReturnType = module.ImportReference(pointer);
                    call.Next.Next.OpCode = OpCodes.Newobj;
                    call.Next.Next.Operand = module.ImportReference(pointer.Methods.Single(m => m.IsConstructor));
                    getters.Add(method);
                }
                else throw new InvalidDataException("Unexpected address conversion " + method);
            }
            if (allocations != 1 || releases != 1 || views == 0) throw new InvalidDataException("Incomplete buffer conversion " + name);
            // Do not pass a managed value to a raw-pointer consumer. A caller
            // must itself be lowered, or fail dependency selection.
            foreach (var m in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody && !slots.Contains(m)))
            foreach (var i in m.Body.Instructions)
                if (i.Operand is MethodDefinition dep && (slots.Contains(dep) || getters.Contains(dep) && !consumers.Contains(m)))
                    blocked[m.DeclaringType] = "Native address consumer " + m;
            foreach (var slot in slots)
            {
                removed.Add(slot.FullName);
                slot.DeclaringType.Methods.Remove(slot);
            }
            removed.Add(handle.FullName);
            owner.NestedTypes.Remove(handle);
            field.FieldType = new ArrayType(module.TypeSystem.Byte);
            field.IsInitOnly = false;
        }
        return removed.ToArray();
    }
}
