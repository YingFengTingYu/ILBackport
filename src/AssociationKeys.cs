using Mono.Cecil;
using Mono.Cecil.Cil;

static class AssociationKeys
{
    internal const string Table = "System.Runtime.CompilerServices.ConditionalWeakTable`2";

    public static void Lower(ModuleDefinition module, Target target)
    {
        var legacy = target.Assemblies["Legacy"].MainModule;
        var contract = legacy.GetType("ILBackport.IAssociationKey");
        if (contract == null) return;
        var holder = legacy.GetType("ILBackport.Associations");
        var bindings = module.GetTypes().SelectMany(t => t.Fields.Select(f => f.FieldType)
            .Concat(t.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions)
                .Select(i => (i.Operand as MemberReference)?.DeclaringType)))
            .OfType<GenericInstanceType>()
            .Where(t => t.ElementType.FullName == Table)
            .Select(t => t.GenericArguments[0]).OfType<TypeDefinition>()
            .Where(t => t.IsClass && !t.IsValueType && !t.IsExplicitLayout && !t.HasGenericParameters).Distinct().ToArray();
        foreach (var key in bindings)
        {
            var field = new FieldDefinition("<Associations>", FieldAttributes.Private, module.ImportReference(holder));
            key.Fields.Add(field);
            key.Interfaces.Add(new InterfaceImplementation(module.ImportReference(contract)));
            var method = new MethodDefinition("ILBackport.IAssociationKey.GetAssociations", MethodAttributes.Private |
                MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot | MethodAttributes.HideBySig, field.FieldType);
            key.Methods.Add(method);
            method.Overrides.Add(module.ImportReference(contract.Methods.Single()));
            var il = method.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldflda, field);
            il.Emit(OpCodes.Call, module.ImportReference(holder.Methods.Single(m => m.IsStatic && m.Name == "Get")));
            il.Emit(OpCodes.Ret);
        }
    }
}
