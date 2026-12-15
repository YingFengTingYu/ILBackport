using Mono.Cecil;
using Mono.Cecil.Cil;

// Only adapt a complete, implicitly implemented read-only list. Preserve the
// original enumeration and indexer. Unsupported shapes stay in the report.
static class ReadOnlyLists
{
    public static void Lower(TypeDefinition type, Target target, HashSet<TypeReference> mapped)
    {
        const string prefix = "System.Collections.Generic.";
        if (!type.IsClass || type.IsValueType || type.BaseType?.FullName != "System.Object") return;
        if (!type.IsSealed && (!type.IsNestedPrivate ||
            type.Module.GetTypes().Any(t => t.BaseType?.GetElementType().FullName == type.FullName))) return;
        var module = type.Module;
        var ts = module.TypeSystem;
        var slots = type.Interfaces.Where(i => mapped.Contains(i.InterfaceType.GetElementType())).ToArray();
        if (slots.Length != 2) return;
        var list = slots.FirstOrDefault(i => i.InterfaceType.GetElementType().FullName == prefix + "IList`1");
        var collection = slots.FirstOrDefault(i => i.InterfaceType.GetElementType().FullName == prefix + "ICollection`1");
        if (list?.InterfaceType is not GenericInstanceType l || collection?.InterfaceType is not GenericInstanceType c ||
            l.GenericArguments[0].FullName != c.GenericArguments[0].FullName) return;
        var element = l.GenericArguments[0];
        if (!type.Methods.Any(m => m.Name == "get_Count" && m.IsVirtual && m.IsPublic && m.HasThis &&
                m.Parameters.Count == 0 && m.ReturnType.MetadataType == MetadataType.Int32) ||
            !type.Methods.Any(m => m.Name == "get_Item" && m.IsVirtual && m.IsPublic && m.HasThis &&
                m.Parameters.Count == 1 && m.Parameters[0].ParameterType.MetadataType == MetadataType.Int32 &&
                m.ReturnType.FullName == element.FullName)) return;

        var library = target.Assemblies["Legacy"].MainModule.GetType("ILBackport.Library");
        var exception = target.Assemblies[target.Owners["System.NotSupportedException"].Name]
            .MainModule.GetType("System.NotSupportedException").Methods.Single(m => m.IsConstructor && !m.IsStatic && !m.HasParameters);
        foreach (var slot in slots)
        {
            var generic = (GenericInstanceType)slot.InterfaceType;
            var contract = new GenericInstanceType(module.ImportReference(target.Assemblies[target.Owners[generic.ElementType.FullName].Name]
                .MainModule.GetType(generic.ElementType.FullName)));
            contract.GenericArguments.Add(element);
            slot.InterfaceType = contract;
        }
        Add("get_IsReadOnly", ts.Boolean, null);
        Add("set_Item", ts.Void, null, ts.Int32, element);
        Add("Add", ts.Void, null, element);
        Add("Insert", ts.Void, null, ts.Int32, element);
        Add("Clear", ts.Void, null);
        Add("Remove", ts.Boolean, null, element);
        Add("RemoveAt", ts.Void, null, ts.Int32);
        Add("Contains", ts.Boolean, "ListContains", element);
        Add("IndexOf", ts.Int32, "ListIndexOf", element);
        Add("CopyTo", ts.Void, "ListCopyTo", new ArrayType(element), ts.Int32);

        void Add(string name, TypeReference result, string? helper, params TypeReference[] args)
        {
            var contract = (GenericInstanceType)(name is "IndexOf" or "Insert" or "RemoveAt" or "set_Item"
                ? list.InterfaceType : collection.InterfaceType);
            var definition = target.Assemblies[target.Owners[contract.ElementType.FullName].Name]
                .MainModule.GetType(contract.ElementType.FullName).Methods.Single(m => m.Name == name);
            var slot = module.ImportReference(definition);
            slot.DeclaringType = contract;
            var method = new MethodDefinition(contract.FullName + "." + name, MethodAttributes.Private | MethodAttributes.Final |
                MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.HideBySig, result);
            method.Overrides.Add(slot);
            type.Methods.Add(method);
            foreach (var arg in args) method.Parameters.Add(new ParameterDefinition(arg));
            var il = method.Body.GetILProcessor();
            if (helper != null)
            {
                il.Emit(OpCodes.Ldarg_0);
                foreach (var p in method.Parameters) il.Emit(OpCodes.Ldarg, p);
                var call = new GenericInstanceMethod(module.ImportReference(library.Methods.Single(m => m.Name == helper)));
                call.GenericArguments.Add(element);
                il.Emit(OpCodes.Call, call);
            }
            else if (name == "get_IsReadOnly") il.Emit(OpCodes.Ldc_I4_1);
            else
            {
                il.Emit(OpCodes.Newobj, module.ImportReference(exception));
                il.Emit(OpCodes.Throw);
                return;
            }
            il.Emit(OpCodes.Ret);
        }
    }
}
