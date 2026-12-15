using Mono.Cecil;
using Mono.Cecil.Cil;

static class SinglePrecision
{
    // CLR 2 x86 retains x87 intermediates. Restrict explicit rounding to
    // arithmetic whose right operand is known to be single precision.
    public static void Apply(ModuleDefinition module, Profile profile)
    {
        if (profile.RoundSingles.Length == 0) return;
        if (profile.Target != "net35") throw new InvalidDataException("RoundSingles requires net35.");
        var names = profile.RoundSingles.ToHashSet(StringComparer.Ordinal);
        foreach (var m in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody && names.Contains(m.FullName)))
        {
            var body = m.Body;
            var il = body.GetILProcessor();
            var targets = body.Instructions.SelectMany(i => i.Operand switch
            {
                Instruction item => new[] { item },
                Instruction[] table => table,
                _ => Array.Empty<Instruction>()
            }).ToHashSet();
            foreach (var op in body.Instructions.ToArray())
            {
                if (op.OpCode.Code is not (Code.Add or Code.Sub or Code.Mul or Code.Div or Code.Rem) ||
                    targets.Contains(op) || op.Previous is not { } right || op.Next?.OpCode == OpCodes.Conv_R4)
                    continue;
                bool single = right.OpCode.Code switch
                {
                    Code.Ldc_R4 or Code.Conv_R4 or Code.Ldind_R4 or Code.Ldelem_R4 => true,
                    >= Code.Ldloc_0 and <= Code.Ldloc_3 =>
                        body.Variables[right.OpCode.Code - Code.Ldloc_0].VariableType.MetadataType == MetadataType.Single,
                    Code.Ldloc or Code.Ldloc_S =>
                        ((VariableDefinition)right.Operand).VariableType.MetadataType == MetadataType.Single,
                    _ => false
                };
                if (!single) continue;
                il.InsertAfter(op, Instruction.Create(OpCodes.Conv_R4));
                names.Remove(m.FullName);
            }
        }
        if (names.Count != 0) throw new InvalidDataException("Unmatched RoundSingles: " + string.Join(", ", names));
    }
}
