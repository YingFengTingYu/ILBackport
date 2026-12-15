using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class Rewriter
{
    // Program retargets System.Runtime to mscorlib before rewriting bodies.
    // Record the original identities while the source metadata is intact.
    readonly HashSet<AssemblyNameReference> unsafeScopes = new(module.AssemblyReferences.Where(a =>
        a.Name is "System.Runtime" or "System.Runtime.CompilerServices.Unsafe" &&
        Convert.ToHexString(a.PublicKeyToken) == "B03F5F7F11D50A3A"), ReferenceEqualityComparer.Instance);

    static bool SameRefLayout(TypeReference a, TypeReference b)
    {
        static int Width(TypeReference t) => t.MetadataType switch
        {
            MetadataType.Byte or MetadataType.SByte => 1,
            MetadataType.Int16 or MetadataType.UInt16 => 2,
            MetadataType.Int32 or MetadataType.UInt32 => 4,
            MetadataType.Int64 or MetadataType.UInt64 => 8,
            _ => 0
        };
        if (Width(a) != 0 && Width(a) == Width(b)) return true;
        if (a.IsValueType && b.IsValueType && a is not TypeSpecification && b is not TypeSpecification)
        {
            // A sequential struct of primitive integer fields can be viewed
            // through a second layout with the same widths and packing.
            try
            {
                if (a.Resolve() is { IsSequentialLayout: true, HasGenericParameters: false } x &&
                    b.Resolve() is { IsSequentialLayout: true, HasGenericParameters: false } y &&
                    x.PackingSize == y.PackingSize && x.ClassSize == y.ClassSize)
                {
                    int[] Layout(TypeDefinition type) => type.Fields.Where(f => !f.IsStatic)
                        .Select(f => Width(f.FieldType)).ToArray();
                    var widths = Layout(x);
                    return widths.Length > 0 && !widths.Contains(0) && widths.SequenceEqual(Layout(y));
                }
            }
            catch (AssemblyResolutionException) { return false; }
        }
        // Generic arguments that never occur in the storage cannot change
        // the GC map or size. Do not erase casts between arbitrary structs.
        return a is GenericInstanceType left && b is GenericInstanceType right &&
            left.ElementType is TypeDefinition { IsSequentialLayout: true, IsValueType: true } def &&
            def == right.ElementType && def.Fields.All(f => f.IsStatic || !f.FieldType.ContainsGenericParameter);
    }

    // Preserve a branch to the call by replacing the instruction in place.
    // Only accept exact generic shapes. Other intrinsics must resolve normally.
    bool LowerUnsafeIntrinsic(ILProcessor il, Instruction i, GenericInstanceMethod call)
    {
        var def = call.ElementMethod;
        string result = def.ReturnType.FullName;
        var args = def.Parameters.Select(p => p.ParameterType.FullName).ToArray();
        var value = call.GenericArguments[0];
        switch (call.Name)
        {
            case "AreSame" when args is ["!!0&", "!!0&"] && result == "System.Boolean":
                i.OpCode = OpCodes.Ceq;
                i.Operand = null;
                return true;
            case "ByteOffset" when args is ["!!0&", "!!0&"] && result == "System.IntPtr":
                // Both inputs are managed references up to the subtraction.
                // Stack order is origin, target. Return target minus origin.
                i.OpCode = OpCodes.Sub;
                i.Operand = null;
                il.InsertAfter(i, Instruction.Create(OpCodes.Neg));
                return true;
            case "AsRef" when args is ["System.Void*"] && result == "!!0&":
            case "Read" when args is ["System.Void*"] && result == "!!0":
            case "Write" when args is ["System.Void*", "!!0"] && result == "System.Void":
                if (library.Module.GetType("ILBackport.NativeBytes") is not { } native) return false;
                var helper = new GenericInstanceMethod(module.ImportReference(native.Methods.Single(m => m.Name == call.Name)));
                helper.GenericArguments.Add(value);
                i.Operand = helper;
                return true;
            case "SkipInit" when args is ["!!0&"] && result == "System.Void":
                // The out address is evaluated but the original bits must survive.
                i.OpCode = OpCodes.Pop;
                i.Operand = null;
                return true;
            case "AddByteOffset" when args is ["!!0&", "System.IntPtr" or "System.UIntPtr"] && result == "!!0&":
                // Keep the managed pointer on the stack. Converting it to a
                // native integer before adding would lose GC tracking.
                i.OpCode = OpCodes.Add;
                i.Operand = null;
                return true;
            case "Add" when args is ["System.Void*", "System.Int32"] && result == "System.Void*":
            case "Add" when args is ["!!0&", "System.Int32" or "System.IntPtr" or "System.UIntPtr"] && result == "!!0&":
                i.OpCode = OpCodes.Conv_I;
                i.Operand = null;
                il.InsertAfter(i, Instruction.Create(OpCodes.Add));
                il.InsertAfter(i, Instruction.Create(OpCodes.Mul));
                il.InsertAfter(i, Instruction.Create(OpCodes.Conv_I));
                il.InsertAfter(i, Instruction.Create(OpCodes.Sizeof, value));
                return true;
            case "AsRef" when args is ["!!0&"] && result == "!!0&" && def.GenericParameters.Count == 1:
                // The in/ref distinction on this overload has no stack effect.
                // Do not treat AsRef(void*) or cross-type As<T,U> this way.
                i.OpCode = OpCodes.Nop;
                i.Operand = null;
                return true;
            case "NullRef" when args.Length == 0 && result == "!!0&":
                i.OpCode = OpCodes.Ldc_I4_0;
                i.Operand = null;
                il.InsertAfter(i, Instruction.Create(OpCodes.Conv_U));
                return true;
            case "IsNullRef" when args is ["!!0&"] && result == "System.Boolean":
                i.OpCode = OpCodes.Ldc_I4_0;
                i.Operand = null;
                il.InsertAfter(i, Instruction.Create(OpCodes.Ceq));
                il.InsertAfter(i, Instruction.Create(OpCodes.Conv_U));
                return true;
            case "AsPointer" when args is ["!!0&"] && result == "System.Void*":
                i.OpCode = OpCodes.Conv_U;
                i.Operand = null;
                return true;
            case "ReadUnaligned" when args is ["System.Void*" or "System.Byte&"] && result == "!!0":
            case "WriteUnaligned" when args is ["System.Void*" or "System.Byte&", "!!0"] && result == "System.Void":
                i.OpCode = OpCodes.Unaligned;
                i.Operand = (byte)1;
                il.InsertAfter(i, Instruction.Create(call.Name == "ReadUnaligned" ? OpCodes.Ldobj : OpCodes.Stobj, value));
                return true;
            default: return false;
        }
    }

    int LowerInterop(MethodDefinition owner)
    {
        int changed = 0;
        var key = owner.DeclaringType.FullName + "::" + owner.Name;
        var il = owner.Body.GetILProcessor();
        MethodReference Helper(string name) => module.ImportReference(target.Assemblies["ILBackport.Desktop"]
            .MainModule.GetType("ILBackport.Desktop.Transfers").Methods.Single(m => m.Name == name));
        bool commit = false;
        foreach (var i in owner.Body.Instructions.ToArray())
        {
            if (i.OpCode.Code is Code.Call or Code.Callvirt &&
                i.Operand is MethodReference { HasThis: true, HasGenericParameters: false,
                    FullName: "System.Char& modreq(System.Runtime.InteropServices.InAttribute) System.String::GetPinnableReference()" } &&
                i.Previous?.OpCode.OpCodeType != OpCodeType.Prefix &&
                library.Module.GetType("ILBackport.NativeBytes") is { } native)
            {
                i.OpCode = OpCodes.Call;
                i.Operand = module.ImportReference(native.Methods.Single(m => m.Name == "StringReference"));
                changed++;
                continue;
            }
            if (i.OpCode.Code is not (Code.Call or Code.Newobj) || i.Operand is not MethodReference call) continue;
            // A user-defined type with the same full name is ordinary code.
            if (call.DeclaringType.FullName == "System.Runtime.CompilerServices.Unsafe" &&
                (call.DeclaringType.Scope is not AssemblyNameReference scope || !unsafeScopes.Contains(scope))) continue;
            if (i.OpCode == OpCodes.Call && !call.HasThis && !call.HasGenericParameters &&
                i.Previous?.OpCode.OpCodeType != OpCodeType.Prefix &&
                call.FullName is "System.Void System.Runtime.CompilerServices.Unsafe::CopyBlock(System.Void*,System.Void*,System.UInt32)"
                              or "System.Void System.Runtime.CompilerServices.Unsafe::CopyBlock(System.Byte&,System.Byte&,System.UInt32)"
                              or "System.Void System.Runtime.CompilerServices.Unsafe::InitBlock(System.Void*,System.Byte,System.UInt32)"
                              or "System.Void System.Runtime.CompilerServices.Unsafe::InitBlock(System.Byte&,System.Byte,System.UInt32)")
            {
                i.OpCode = call.Name == "CopyBlock" ? OpCodes.Cpblk : OpCodes.Initblk;
                i.Operand = null;
                changed++;
                continue;
            }
            if (i.OpCode == OpCodes.Call && !call.HasThis && !call.HasGenericParameters &&
                i.Previous?.OpCode.OpCodeType != OpCodeType.Prefix &&
                call.FullName is "System.Void System.Runtime.CompilerServices.Unsafe::CopyBlockUnaligned(System.Void*,System.Void*,System.UInt32)"
                              or "System.Void System.Runtime.CompilerServices.Unsafe::CopyBlockUnaligned(System.Byte&,System.Byte&,System.UInt32)"
                              or "System.Void System.Runtime.CompilerServices.Unsafe::InitBlockUnaligned(System.Void*,System.Byte,System.UInt32)"
                              or "System.Void System.Runtime.CompilerServices.Unsafe::InitBlockUnaligned(System.Byte&,System.Byte,System.UInt32)")
            {
                i.OpCode = OpCodes.Unaligned;
                i.Operand = (byte)1;
                il.InsertAfter(i, Instruction.Create(call.Name == "CopyBlockUnaligned" ? OpCodes.Cpblk : OpCodes.Initblk));
                changed++;
                continue;
            }
            if (i.OpCode == OpCodes.Call && call is GenericInstanceMethod { Name: "As", HasThis: false } cast &&
                cast.DeclaringType.FullName == "System.Runtime.CompilerServices.Unsafe" &&
                cast.GenericArguments.Count == 2 && cast.Parameters is [{ ParameterType.FullName: "!!0&" }] &&
                cast.ReturnType.FullName == "!!1&" && i.Previous?.OpCode.OpCodeType != OpCodeType.Prefix)
            {
                if (SameRefLayout(cast.GenericArguments[0], cast.GenericArguments[1]))
                {
                    i.OpCode = OpCodes.Nop;
                    i.Operand = null;
                }
                else if (profile.CheckedGenericCasts && cast.GenericArguments.Any(t => t.ContainsGenericParameter) &&
                    library.Module.GetType("ILBackport.NativeBytes") is { } bytes)
                {
                    var helper = new GenericInstanceMethod(module.ImportReference(bytes.Methods.Single(m => m.Name == "Reinterpret")));
                    foreach (var arg in cast.GenericArguments) helper.GenericArguments.Add(arg);
                    i.Operand = helper;
                }
                else continue;
                changed++;
                continue;
            }
            if (i.OpCode == OpCodes.Call && call is GenericInstanceMethod intrinsic &&
                intrinsic.DeclaringType.FullName == "System.Runtime.CompilerServices.Unsafe" &&
                intrinsic.GenericArguments.Count == 1 && intrinsic.ElementMethod.GenericParameters.Count == 1 && !intrinsic.HasThis &&
                i.Previous?.OpCode.OpCodeType != OpCodeType.Prefix &&
                LowerUnsafeIntrinsic(il, i, intrinsic))
            {
                changed++;
                continue;
            }
            if (call is GenericInstanceMethod size && call.Name == "SizeOf" &&
                call.DeclaringType.FullName == "System.Runtime.CompilerServices.Unsafe" && !call.HasParameters &&
                size.GenericArguments.Count == 1 && call.ReturnType.MetadataType == MetadataType.Int32)
            {
                i.OpCode = OpCodes.Sizeof;
                i.Operand = size.GenericArguments[0];
            }
            else if (profile.Target == "net35" && call.DeclaringType.FullName == "System.Buffer" &&
                call.Name == "MemoryCopy" && library.Module.GetType("ILBackport.NativeBytes") is { } memory &&
                memory.Methods.FirstOrDefault(m => m.IsPublic && m.Parameters.Count == call.Parameters.Count &&
                    m.Parameters.All(p => p.ParameterType.FullName == call.Parameters[p.Index].ParameterType.FullName)) is { } copyBytes)
                i.Operand = module.ImportReference(copyBytes);
            else if (!target.DesktopInterop || library.Module.GetType("ILBackport.NativeBytes") != null) continue;
            else if (call.FullName == "System.Void System.Buffer::MemoryCopy(System.Void*,System.Void*,System.Int64,System.Int64)")
                i.Operand = Helper("MemoryCopy");
            else if (call.Name == "GetPinnableReference" && call.HasThis && !call.HasParameters &&
                call.DeclaringType is GenericInstanceType span && span.ElementType.FullName == "System.ReadOnlySpan`1")
            {
                var pin = new GenericInstanceMethod(Helper("Pin"));
                pin.GenericArguments.Add(span.GenericArguments[0]);
                i.Operand = pin;
            }
            else if (profile.SnapshotNativeBytes.Contains(key) &&
                call.FullName == "System.Void System.ReadOnlySpan`1<System.Byte>::.ctor(System.Void*,System.Int32)")
            {
                i.Operand = Helper(i.OpCode == OpCodes.Newobj ? "Snapshot" : "InitSnapshot");
                i.OpCode = OpCodes.Call;
            }
            else if (i.OpCode == OpCodes.Newobj &&
                call.FullName == "System.Void System.Span`1<System.Byte>::.ctor(System.Void*,System.Int32)" &&
                i.Next.OpCode == OpCodes.Call && i.Next.Operand is MethodReference copy &&
                copy.FullName == "System.Void System.ReadOnlySpan`1<System.Byte>::CopyTo(System.Span`1<!0>)" &&
                !owner.Body.Instructions.Any(b => b.Operand == i.Next || b.Operand is Instruction[] labels && labels.Contains(i.Next)))
            {
                i.OpCode = OpCodes.Nop;
                i.Operand = null;
                i.Next.Operand = Helper("CopyTo");
            }
            else if (profile.CommitIntBytes.Contains(key) && call is GenericInstanceMethod asBytes &&
                asBytes.Name == "AsBytes" && asBytes.DeclaringType.FullName == "System.Runtime.InteropServices.MemoryMarshal" &&
                asBytes.GenericArguments.Single().MetadataType == MetadataType.Int32 &&
                asBytes.Parameters.Single().ParameterType.GetElementType().FullName == "System.Span`1")
            {
                // A bounded scratch copy is valid only for explicitly selected methods
                // that finish writing before returning and never publish the span.
                if (commit || owner.ReturnType.MetadataType != MetadataType.Void || !owner.Body.InitLocals)
                    throw new InvalidDataException("Unsupported write-back shape: " + owner);
                commit = true;
                var project = Helper("Bytes");
                var dest = new VariableDefinition(project.Parameters[0].ParameterType);
                var temp = new VariableDefinition(project.ReturnType);
                owner.Body.Variables.Add(dest);
                owner.Body.Variables.Add(temp);
                i.OpCode = OpCodes.Dup;
                i.Operand = null;
                il.InsertAfter(i, Instruction.Create(OpCodes.Stloc, temp));
                il.InsertAfter(i, Instruction.Create(OpCodes.Dup));
                il.InsertAfter(i, Instruction.Create(OpCodes.Call, project));
                il.InsertAfter(i, Instruction.Create(OpCodes.Stloc, dest));
                foreach (var ret in owner.Body.Instructions.Where(op => op.OpCode == OpCodes.Ret).ToArray())
                {
                    ret.OpCode = OpCodes.Ldloc;
                    ret.Operand = dest;
                    il.InsertAfter(ret, Instruction.Create(OpCodes.Ret));
                    il.InsertAfter(ret, Instruction.Create(OpCodes.Call, Helper("Commit")));
                    il.InsertAfter(ret, Instruction.Create(OpCodes.Ldloc, temp));
                }
            }
            else continue;
            changed++;
        }
        return changed;
    }
}
