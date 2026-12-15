using Mono.Cecil;
using Mono.Cecil.Cil;

static partial class ManagedDiscovery
{
    const string SafeHandle = "System.Runtime.InteropServices.SafeHandle";
    const string NativeMemory = "System.Runtime.InteropServices.NativeMemory";

    // A SafeHandle might own a file, a GPU resource or an allocation with
    // arbitrary side effects. Only substitute a proven byte allocation pair.
    static void DiscoverBuffer(TypeDefinition owner, Dictionary<string, string> buffers, HashSet<string> retire)
    {
        foreach (var field in owner.Fields)
        {
            if (!field.IsPrivate || field.IsStatic || field.FieldType is not TypeDefinition
                { IsNestedPrivate: true, BaseType.FullName: SafeHandle } handle || handle.DeclaringType != owner) continue;
            InvalidDataException Bad(string reason) => new($"Unproven native byte storage {field.FullName}: {reason}");
            if (!owner.IsSealed || owner.HasGenericParameters || !handle.IsSealed || handle.HasGenericParameters ||
                handle.HasNestedTypes || handle.Methods.Count != 3 ||
                handle.Fields.Count > 1 ||
                handle.Methods.Any(m => !m.HasBody || m.Body.HasExceptionHandlers || m.IsSynchronized))
                throw Bad("expected a sealed byte allocation");

            var ctor = handle.Methods.SingleOrDefault(m => m.IsConstructor && !m.IsStatic);
            var release = handle.Methods.SingleOrDefault(m => m.Name == "ReleaseHandle" && m.IsVirtual);
            var invalid = handle.Methods.SingleOrDefault(m => m.Name == "get_IsInvalid" && m.IsVirtual);
            if (ctor == null || release == null || invalid == null ||
                ctor.Parameters is not [{ ParameterType.MetadataType: MetadataType.Int32 }] ||
                invalid.Body.Instructions is not [
                    { OpCode.Code: Code.Ldarg_0 }, { OpCode.Code: Code.Ldfld, Operand: FieldReference { Name: "handle", DeclaringType.FullName: SafeHandle } },
                    { OpCode.Code: Code.Ldsfld, Operand: FieldReference { Name: "Zero", DeclaringType.FullName: "System.IntPtr" } },
                    { OpCode.Code: Code.Ceq }, { OpCode.Code: Code.Ret }]) throw Bad("unexpected handle contract");

            bool Allocator(object? operand, string signature)
            {
                if (operand is not MethodReference call) return false;
                if (call is MethodDefinition wrapper)
                {
                    if (!wrapper.IsStatic || wrapper.IsSynchronized || wrapper.DeclaringType.Methods.Any(m => m.IsConstructor && m.IsStatic) ||
                        wrapper.Body == null || wrapper.Body.HasExceptionHandlers || wrapper.Body.Instructions is not [
                            { OpCode.Code: Code.Ldarg_0 }, { OpCode.Code: Code.Call, Operand: MethodReference forwarded },
                            { OpCode.Code: Code.Ret }]) return false;
                    retire.Add(wrapper.FullName);
                    call = forwarded;
                }
                return call.DeclaringType.Scope is AssemblyNameReference && call.FullName == signature;
            }

            var init = ctor.Body.Instructions;
            var free = release.Body.Instructions;
            // Simple allocation without GC pressure accounting.
            if (handle.Fields.Count == 0)
            {
                if (init is not [
                    { OpCode.Code: Code.Ldarg_0 }, { OpCode.Code: Code.Ldsfld, Operand: FieldReference { Name: "Zero", DeclaringType.FullName: "System.IntPtr" } },
                    { OpCode.Code: Code.Ldc_I4_1 }, { OpCode.Code: Code.Call, Operand: MethodReference { Name: ".ctor", DeclaringType.FullName: SafeHandle } },
                    { OpCode.Code: Code.Ldarg_0 }, { OpCode.Code: Code.Ldarg_1 }, { OpCode.Code: Code.Conv_I or Code.Conv_U },
                    { OpCode.Code: Code.Call }, { OpCode.Code: Code.Call, Operand: MethodReference { Name: "SetHandle", DeclaringType.FullName: SafeHandle } },
                    { OpCode.Code: Code.Ret }] || !Allocator(init[7].Operand, "System.Void* " + NativeMemory + "::Alloc(System.UIntPtr)"))
                    throw Bad("allocation size or side effects");
                if (free is not [
                    { OpCode.Code: Code.Ldarg_0 }, { OpCode.Code: Code.Ldfld, Operand: FieldReference { Name: "handle", DeclaringType.FullName: SafeHandle } },
                    { OpCode.Code: Code.Call }, { OpCode.Code: Code.Ldc_I4_1 }, { OpCode.Code: Code.Ret }] ||
                    !Allocator(free[2].Operand, "System.Void " + NativeMemory + "::Free(System.Void*)"))
                    throw Bad("release or side effects");
                if (!buffers.TryAdd(owner.FullName, field.Name)) throw Bad("multiple native handles");
                continue;
            }
            if (handle.Fields[0] is not { IsStatic: false, FieldType.MetadataType: MetadataType.Int32 } length)
                throw Bad("expected an integer length");
            if (init is not [
                { OpCode.Code: Code.Ldarg_0 }, { OpCode.Code: Code.Ldsfld, Operand: FieldReference { Name: "Zero", DeclaringType.FullName: "System.IntPtr" } },
                { OpCode.Code: Code.Ldc_I4_1 }, { OpCode.Code: Code.Call, Operand: MethodReference { Name: ".ctor", DeclaringType.FullName: SafeHandle } },
                { OpCode.Code: Code.Ldarg_0 }, { OpCode.Code: Code.Ldarg_1 }, { OpCode.Code: Code.Stfld },
                { OpCode.Code: Code.Ldarg_0 }, { OpCode.Code: Code.Ldc_I4_1 }, { OpCode.Code: Code.Ldarg_1 },
                { OpCode.Code: Code.Call, Operand: MethodReference { FullName: "System.Int32 System.Math::Max(System.Int32,System.Int32)" } },
                { OpCode.Code: Code.Conv_I or Code.Conv_U }, { OpCode.Code: Code.Call },
                { OpCode.Code: Code.Call, Operand: MethodReference { Name: "SetHandle", DeclaringType.FullName: SafeHandle } },
                { OpCode.Code: Code.Ldarg_1 }, { OpCode.Code: Code.Ldc_I4_0 }, { OpCode.Code: Code.Ble or Code.Ble_S },
                { OpCode.Code: Code.Ldarg_1 }, { OpCode.Code: Code.Conv_I8 },
                { OpCode.Code: Code.Call, Operand: MethodReference { FullName: "System.Void System.GC::AddMemoryPressure(System.Int64)" } },
                { OpCode.Code: Code.Ret }] || init[6].Operand != length || init[16].Operand != init[^1] ||
                !Allocator(init[12].Operand, "System.Void* " + NativeMemory + "::Alloc(System.UIntPtr)"))
                throw Bad("allocation size or side effects");

            if (free is not [
                { OpCode.Code: Code.Ldarg_0 }, { OpCode.Code: Code.Ldfld, Operand: FieldReference { Name: "handle", DeclaringType.FullName: SafeHandle } },
                { OpCode.Code: Code.Call }, { OpCode.Code: Code.Ldarg_0 }, { OpCode.Code: Code.Ldfld },
                { OpCode.Code: Code.Ldc_I4_0 }, { OpCode.Code: Code.Ble or Code.Ble_S },
                { OpCode.Code: Code.Ldarg_0 }, { OpCode.Code: Code.Ldfld }, { OpCode.Code: Code.Conv_I8 },
                { OpCode.Code: Code.Call, Operand: MethodReference { FullName: "System.Void System.GC::RemoveMemoryPressure(System.Int64)" } },
                { OpCode.Code: Code.Ldc_I4_1 }, { OpCode.Code: Code.Ret }] ||
                free[4].Operand != length || free[8].Operand != length || free[6].Operand != free[^2] ||
                !Allocator(free[2].Operand, "System.Void " + NativeMemory + "::Free(System.Void*)"))
                throw Bad("release or side effects");
            if (!buffers.TryAdd(owner.FullName, field.Name)) throw Bad("multiple native handles");
        }
    }
}
