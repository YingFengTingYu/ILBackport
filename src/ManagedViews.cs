using Mono.Cecil;
using Mono.Cecil.Cil;

// Approval belongs to an instruction, never to other overloads or to an
// unrelated projection in the same method.
sealed class ManagedViewPlan
{
    public HashSet<Instruction> Snapshots { get; } = [];
    public HashSet<Instruction> Projected { get; } = [];
    public Dictionary<string, int[]> SnapshotSites { get; } = [];
    public Dictionary<string, int[]> ProjectionSites { get; } = [];
}

static partial class InlineArrays
{
    public static Profile InferViews(ModuleDefinition module, Target target, Profile profile)
    {
        var methods = module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody).ToArray();
        var plan = new ManagedViewPlan();
        var packed = profile.ManagedPackedRecords.ToHashSet();
        var live = new List<(MethodDefinition Caller, Instruction Call)>();
        var groups = new List<(MethodDefinition Caller, Instruction Call)>();
        foreach (var m in methods)
        {
            string key = m.DeclaringType.FullName + "::" + m.Name;
            if (profile.CopyCasts.Contains(key) || profile.WriteBackCasts.Contains(key) ||
                profile.ManagedPrimitiveViews.Contains(m.FullName) || profile.ManagedPrimitiveViews.Contains(key)) continue;
            foreach (var i in m.Body.Instructions)
            {
                if (i.OpCode != OpCodes.Call ||
                    i.Operand is not GenericInstanceMethod { DeclaringType.FullName: "System.Runtime.InteropServices.MemoryMarshal",
                        Name: "Cast" or "AsBytes" } call || call.DeclaringType.Scope != module.TypeSystem.Object.Scope ||
                    call.GenericArguments.Any(t => t.ContainsGenericParameter)) continue;
                // A singleton view over a managed byref is checked separately
                // by ScopedStreams, before the projection pass.
                if (i.Previous?.Operand is GenericInstanceMethod { Parameters.Count: 2 } factory &&
                    factory.Parameters[0].ParameterType.IsByReference && i.Previous.Previous?.OpCode == OpCodes.Ldc_I4_1)
                    continue;
                if (call.Name == "Cast" && call.GenericArguments[1] is TypeDefinition dest &&
                    dest.CustomAttributes.Any(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.InlineArrayAttribute"))
                {
                    if (!dest.IsSequentialLayout || dest.HasLayoutInfo || !PlainValue(call.GenericArguments[0]) ||
                        dest.Fields.Where(f => !f.IsStatic).ToArray() is not [var only] ||
                        only.FieldType.FullName != call.GenericArguments[0].FullName ||
                        i.Previous is not { OpCode.Code: Code.Call, Operand: GenericInstanceMethod {
                            Name: "AsSpan", DeclaringType.FullName: "System.MemoryExtensions",
                            Parameters.Count: > 0 } array } || !array.Parameters[0].ParameterType.IsArray ||
                        array.DeclaringType.Scope is not AssemblyNameReference { Name: "System.Memory" or "System.Runtime" } ||
                        HasOtherEntry(m.Body, i))
                        throw new InvalidDataException("Unproven homogeneous group in " + m + " at " + i);
                    // A private return is safe only if every caller consumes it
                    // as a readonly group. Do not allow indirect consumers.
                    if (i.Next?.OpCode == OpCodes.Ret && m.IsPrivate && !m.HasGenericParameters && !m.DeclaringType.HasGenericParameters)
                    {
                        int count = groups.Count;
                        foreach (var caller in methods)
                        foreach (var use in caller.Body.Instructions)
                        {
                            if (use.Operand is not MethodReference r || r.GetElementMethod().FullName != m.FullName) continue;
                            if (use.OpCode != OpCodes.Call || use.Operand != m)
                                throw new InvalidDataException("Indirect grouped span caller: " + caller + " at " + use);
                            groups.Add((caller, use));
                        }
                        if (count == groups.Count) throw new InvalidDataException("No consumers for grouped span " + m);
                    }
                    else groups.Add((m, i));
                    plan.Snapshots.Add(i);
                }
                else if (call.Name == "AsBytes" && IsImmediateFloatRead(m, i, call))
                    plan.Snapshots.Add(i);
                else
                {
                    live.Add((m, i));
                    plan.Projected.Add(i);
                    foreach (var type in call.GenericArguments.OfType<TypeDefinition>())
                        packed.Add(type.FullName);
                }
            }
        }
        foreach (var (owner, site) in groups) CheckGroupInput(owner, site);
        if (groups.Count != 0) new BorrowFlow(profile, new BorrowReport(), ViewMode.ReadOnlyGroup).Verify(groups);
        if (live.Count != 0) new BorrowFlow(profile, new BorrowReport(), ViewMode.Projected, plan.Projected, target).Verify(live);
        foreach (var m in methods)
        {
            var offsets = m.Body.Instructions.Where(plan.Snapshots.Contains).Select(i => i.Offset).ToArray();
            if (offsets.Length != 0) plan.SnapshotSites.Add(m.FullName, offsets);
            offsets = m.Body.Instructions.Where(plan.Projected.Contains).Select(i => i.Offset).ToArray();
            if (offsets.Length != 0) plan.ProjectionSites.Add(m.FullName, offsets);
        }
        return profile with { InferredViews = plan, ManagedPackedRecords = packed.Order().ToArray() };
    }

    // A copied group must not observe writes to its original array. Accept
    // only a straight-line handoff without another use of the source storage.
    static void CheckGroupInput(MethodDefinition owner, Instruction site)
    {
        var called = (MethodReference)site.Operand;
        var element = called is GenericInstanceMethod cast ? cast.GenericArguments[0] :
            (called.Parameters.FirstOrDefault()?.ParameterType as ArrayType)?.ElementType;
        if (element == null) throw new InvalidDataException("Unknown grouped span input in " + owner);
        bool Storage(TypeReference? type) => type is ArrayType a && a.ElementType.FullName == element.FullName ||
            type is GenericInstanceType span && span.ElementType.FullName is SpanName or ReadName &&
            span.GenericArguments[0].FullName == element.FullName;
        foreach (var i in owner.Body.Instructions.SkipWhile(i => i != site).Skip(1))
        {
            var op = i.OpCode.Code;
            int arg = op is >= Code.Ldarg_0 and <= Code.Ldarg_3 ? op - Code.Ldarg_0 - (owner.HasThis ? 1 : 0) :
                i.Operand is ParameterDefinition parameter ? parameter.Index : -1;
            int slot = Local(i);
            if (arg >= 0 && Storage(owner.Parameters[arg].ParameterType) ||
                slot >= 0 && Storage(owner.Body.Variables[slot].VariableType) ||
                i.Operand is FieldReference field && Storage(field.FieldType) ||
                op is Code.Ldelema or >= Code.Stelem_I and <= Code.Stelem_Ref or Code.Stelem_Any ||
                i.Operand is Instruction target && target.Offset <= i.Offset || i.Operand is Instruction[])
                throw new InvalidDataException("Possible source alias after grouped span in " + owner + " at " + i);
        }
    }

    static bool IsImmediateFloatRead(MethodDefinition caller, Instruction site, GenericInstanceMethod cast)
    {
        var element = cast.GenericArguments[0];
        if (element.MetadataType != MetadataType.Single && !(element is TypeDefinition { IsValueType: true } local &&
            local.Fields.Where(f => !f.IsStatic).All(f => f.FieldType.MetadataType == MetadataType.Single))) return false;
        var next = site.Next;
        if (next is { OpCode.Code: Code.Call, Operand: MethodReference { Name: "op_Implicit",
            DeclaringType.FullName: "System.Span`1<System.Byte>" } conversion } &&
            conversion.DeclaringType.Scope == caller.Module.TypeSystem.Object.Scope && !HasOtherEntry(caller.Body, next))
            next = next.Next;
        if (next is not { OpCode.Code: Code.Call, Operand: MethodDefinition sink } || HasOtherEntry(caller.Body, next) ||
            sink.Parameters is not [{ ParameterType.FullName: "System.ReadOnlySpan`1<System.Byte>" }]) return false;
        if (ScopedStreams.ReadsOnly(sink)) return true;
        return sink.IsStatic && sink.HasBody && !sink.Body.HasExceptionHandlers && sink.Body.Instructions is [
            { OpCode.Code: Code.Ldarg_0 }, { OpCode.Code: Code.Call, Operand: MethodReference api },
            { OpCode.Code: Code.Ret }] && api.DeclaringType.Scope is AssemblyNameReference &&
            api.FullName is "System.String System.Convert::ToHexString(System.ReadOnlySpan`1<System.Byte>)" or
                "System.Byte[] System.Security.Cryptography.SHA256::HashData(System.ReadOnlySpan`1<System.Byte>)";
    }
}
