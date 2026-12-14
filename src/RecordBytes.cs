using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class Rewriter
{
    // An opt-in snapshot of sequential records made entirely of consecutive
    // floats. Generate the field reader inside its owner (private fields).
    void LowerFloatRecord(MethodDefinition caller, Instruction site, GenericInstanceMethod call, TypeDefinition record)
    {
        var fields = record.Fields.Where(f => !f.IsStatic).ToArray();
        if (!record.IsValueType || !record.IsSequentialLayout || record.HasGenericParameters ||
            fields.Length == 0 || fields.Any(f => f.FieldType.MetadataType != MetadataType.Single) ||
            record.ClassSize > 0 && record.ClassSize != 4 * fields.Length ||
            call.Parameters.Count != 1 || call.Parameters[0].ParameterType.GetElementType().FullName != "System.Span`1" ||
            call.ReturnType.FullName != "System.Span`1<System.Byte>" ||
            site.Next?.Operand is not MethodReference { Name: "op_Implicit" } read ||
            read.ReturnType.GetElementType().FullName != "System.ReadOnlySpan`1")
            throw new InvalidDataException("Unsupported record byte projection " + call);

        var ts = module.TypeSystem;
        var write = new MethodDefinition("<StoreFloats>" + record.Methods.Count,
            MethodAttributes.Static | MethodAttributes.Assembly | MethodAttributes.HideBySig, ts.Void);
        record.Methods.Add(write);
        var array = new ArrayType(ts.Single);
        foreach (var type in new TypeReference[] { record, array, ts.Int32 })
            write.Parameters.Add(new ParameterDefinition(type));
        var il = write.Body.GetILProcessor();
        for (int i = 0; i < fields.Length; i++)
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldc_I4, i);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldarga, write.Parameters[0]);
            il.Emit(OpCodes.Ldfld, fields[i]);
            il.Emit(OpCodes.Stelem_R4);
        }
        il.Emit(OpCodes.Ret);
        var helper = new GenericInstanceMethod(module.ImportReference(library.Methods.Single(m => m.Name == "RecordBytes")));
        helper.GenericArguments.Add(record);
        var action = new GenericInstanceType(helper.Parameters[2].ParameterType.GetElementType());
        foreach (var p in write.Parameters) action.GenericArguments.Add(p.ParameterType);
        var ctor = new MethodReference(".ctor", ts.Void, action) { HasThis = true };
        ctor.Parameters.Add(new ParameterDefinition(ts.Object));
        ctor.Parameters.Add(new ParameterDefinition(ts.IntPtr));
        var next = site.Next;
        il = caller.Body.GetILProcessor();
        site.OpCode = OpCodes.Ldc_I4;
        site.Operand = fields.Length;
        il.InsertBefore(next, Instruction.Create(OpCodes.Ldnull));
        il.InsertBefore(next, Instruction.Create(OpCodes.Ldftn, write));
        il.InsertBefore(next, Instruction.Create(OpCodes.Newobj, ctor));
        il.InsertBefore(next, Instruction.Create(OpCodes.Call, helper));
    }
}
