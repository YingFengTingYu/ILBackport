using System.Buffers.Binary;
using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class Rewriter
{
    // CLR 2's InitializeArray rejects enum arrays even when their RVA data
    // is laid out exactly like an array of the underlying primitive type.
    static bool LowerEnumInitializer(MethodDefinition owner, Instruction call)
    {
        if (call.Previous is not { OpCode.Code: Code.Ldtoken, Operand: FieldDefinition data } token ||
            token.Previous is not { OpCode.Code: Code.Dup } dup ||
            dup.Previous is not { OpCode.Code: Code.Newarr, Operand: TypeDefinition { IsEnum: true } type } create)
            return false;
        int width = type.Fields.Single(f => !f.IsStatic).FieldType.MetadataType switch
        {
            MetadataType.SByte or MetadataType.Byte => 1,
            MetadataType.Int16 or MetadataType.UInt16 => 2,
            MetadataType.Int32 or MetadataType.UInt32 => 4,
            MetadataType.Int64 or MetadataType.UInt64 => 8,
            _ => 0
        };
        // Match a compiler-generated literal only, with no branches into it.
        bool Interior(Instruction i) => i == dup || i == token || i == call;
        if (width == 0 || Constant(create.Previous) is not int length || length < 0 ||
            (long)length * width != data.InitialValue.Length ||
            owner.Body.Instructions.Any(i => i.Operand is Instruction t && Interior(t) ||
                i.Operand is Instruction[] cases && cases.Any(Interior)) ||
            owner.Body.ExceptionHandlers.Any(e => Interior(e.TryStart) || Interior(e.TryEnd) ||
                Interior(e.HandlerStart) || Interior(e.HandlerEnd) || Interior(e.FilterStart)))
            throw new NotSupportedException("Unsupported enum array initializer in " + owner.FullName);
        var il = owner.Body.GetILProcessor();
        foreach (var i in new[] { dup, token, call }) { i.OpCode = OpCodes.Nop; i.Operand = null; }
        for (int i = 0; i < length; i++)
        {
            var bytes = data.InitialValue.AsSpan(i * width, width);
            il.InsertBefore(call, Instruction.Create(OpCodes.Dup));
            il.InsertBefore(call, Instruction.Create(OpCodes.Ldc_I4, i));
            il.InsertBefore(call, width == 8
                ? Instruction.Create(OpCodes.Ldc_I8, BinaryPrimitives.ReadInt64LittleEndian(bytes))
                : Instruction.Create(OpCodes.Ldc_I4, width switch {
                    1 => (int)bytes[0],
                    2 => BinaryPrimitives.ReadUInt16LittleEndian(bytes),
                    _ => BinaryPrimitives.ReadInt32LittleEndian(bytes)
                }));
            il.InsertBefore(call, Instruction.Create(OpCodes.Stelem_Any, type));
        }
        return true;
    }
}
