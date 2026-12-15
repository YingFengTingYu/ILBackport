using Mono.Cecil;
using Mono.Cecil.Cil;

// A partial library can explicitly omit the operation which attaches a host.
// Keep the loop's null checks, exception filters and disposal paths intact.
// External users of the removed accessors still go through MemberSelection.
static class DetachedDisposal
{
    public static void Lower(MethodDefinition getter, HashSet<MemberReference> omitted)
    {
        var owner = getter.DeclaringType;
        var methods = owner.Methods.Where(m => m.HasBody && !omitted.Contains(m)).ToArray();
        // An older implementation can already store an interface and have no
        // internal callers of the typed getter. Ordinary omission suffices.
        if (!methods.Any(m => m.Body.Instructions.Any(i => i.Operand == getter))) return;
        InvalidDataException Bad(string reason) => new($"Cannot detach {getter}: {reason}");
        var property = owner.Properties.SingleOrDefault(p => p.GetMethod == getter);
        if (property == null || !owner.IsSealed || owner.IsValueType || owner.HasGenericParameters || getter.HasParameters ||
            getter.ReturnType is not TypeDefinition { IsValueType: false, HasGenericParameters: false } host ||
            property.SetMethod is not { IsPrivate: true, IsStatic: false, IsVirtual: false } setter ||
            getter.IsSynchronized || setter.IsSynchronized || getter.Body?.HasExceptionHandlers != false ||
            setter.Body?.HasExceptionHandlers != false ||
            getter.Body?.Instructions is not [{ OpCode.Code: Code.Ldarg_0 },
                { OpCode.Code: Code.Ldfld, Operand: FieldDefinition { IsPrivate: true, IsStatic: false } field },
                { OpCode.Code: Code.Ret }] || field.DeclaringType != owner || field.FieldType != host ||
            !field.CustomAttributes.Any(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.CompilerGeneratedAttribute") ||
            setter.Body?.Instructions is not [{ OpCode.Code: Code.Ldarg_0 }, { OpCode.Code: Code.Ldarg_1 },
                { OpCode.Code: Code.Stfld, Operand: FieldDefinition stored }, { OpCode.Code: Code.Ret }] || stored != field)
            throw Bad("expected an auto-property with a private setter on a sealed class");

        var contract = host.Interfaces.SingleOrDefault(i => i.InterfaceType.FullName == "System.IDisposable")?.InterfaceType;
        if (contract == null || contract.Scope != owner.Module.TypeSystem.Object.Scope)
            throw Bad("expected a direct IDisposable contract");
        var dispose = new MethodReference("Dispose", owner.Module.TypeSystem.Void, contract) { HasThis = true };
        var slot = new FieldDefinition($"<{property.Name}>__disposal", FieldAttributes.Private, contract);
        if (owner.Fields.Any(f => f.Name == slot.Name)) throw Bad("duplicate disposal field");
        foreach (var method in methods.Where(m => m != setter))
        foreach (var i in method.Body.Instructions)
        {
            if (i.Operand == field) throw Bad("direct field access in " + method);
            if (i.Operand != getter && i.Operand != setter) continue;
            bool Linear(Instruction? next) => next != null && !Rewriter.OtherEntry(method.Body, next);
            if (i.OpCode != OpCodes.Call || !Linear(i)) throw Bad("indirect accessor use in " + method);
            if (i.Operand == setter)
            {
                if (i.Previous?.OpCode != OpCodes.Ldnull)
                    throw Bad("retained assignment in " + method);
                i.OpCode = OpCodes.Stfld;
            }
            else
            {
                var use = i.Next;
                if (!Linear(use)) throw Bad("ambiguous getter use in " + method);
                bool nullTest = use.OpCode.Code is Code.Brfalse or Code.Brfalse_S or Code.Brtrue or Code.Brtrue_S ||
                    use.OpCode == OpCodes.Ldnull && Linear(use.Next) && use.Next.OpCode.Code is Code.Cgt_Un or Code.Ceq;
                if (!nullTest)
                {
                    var callback = use.OpCode == OpCodes.Dup;
                    var call = callback ? use.Next : use;
                    if (!Linear(call) || call.OpCode != (callback ? OpCodes.Ldvirtftn : OpCodes.Callvirt) ||
                        call.Operand is not MethodDefinition { Name: "Dispose", IsPublic: true, IsFinal: true,
                            IsVirtual: true, HasParameters: false, HasGenericParameters: false,
                            ReturnType.MetadataType: MetadataType.Void } target || target.DeclaringType != host ||
                        callback && (!Linear(call.Next) || call.Next.OpCode != OpCodes.Newobj ||
                            call.Next.Operand is not MethodReference { Name: ".ctor", DeclaringType.FullName: "System.Action" } ctor ||
                            ctor.DeclaringType.Scope != contract.Scope))
                        throw Bad("reference escapes or has an unsupported use in " + method);
                    call.Operand = dispose;
                }
                i.OpCode = OpCodes.Ldfld;
            }
            i.Operand = slot;
        }
        omitted.Add(field);
        omitted.Add(setter);
        owner.Fields.Add(slot);
    }
}
