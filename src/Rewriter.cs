using Mono.Cecil;
using Mono.Cecil.Cil;


sealed partial class Rewriter(ModuleDefinition module, Target target, Profile profile)
{
    static string Key(TypeReference t) => t switch
    {
        GenericParameter p => "!!" + p.Position,
        ByReferenceType r => Key(r.ElementType) + "&",
        GenericInstanceType g => g.ElementType.FullName + "<" + string.Join(",", g.GenericArguments.Select(Key)) + ">",
        ArrayType a => Key(a.ElementType) + "[]",
        _ => t.FullName
    };
    public int Changes { get; private set; }
    readonly TypeDefinition library = target.Assemblies["Legacy"].MainModule.GetType("ILBackport.Library");
    public void Rewrite(MethodDefinition owner)
    {
        var body = owner.Body;
        if (!target.AllowUnsafe && !profile.Standard && TryEncodingForwarder(owner)) { Changes++; return; }
        if (target.AllowUnsafe) Changes += LowerInterop(owner);
        else Changes += BytePointers.Lower(module, target, owner);
        if (target.Owners.ContainsKey("ILBackport.StringLookup")) LowerStringLookup(owner);
        foreach (var ins in body.Instructions.ToArray())
        {
            if (!profile.Standard && ins.OpCode == OpCodes.Newobj) AdaptComparer(owner, ins);
            if (!profile.Standard && ins.OpCode == OpCodes.Box &&
                ins.Operand is GenericInstanceType range && range.ElementType.FullName == "System.ArraySegment`1" &&
                SegmentConsumer(owner, ins.Next, range.GenericArguments[0]))
            {
                var adapter = new GenericInstanceMethod(module.ImportReference(library.Methods.Single(m => m.Name == "SegmentAsList")));
                adapter.GenericArguments.Add(range.GenericArguments[0]);
                ins.OpCode = OpCodes.Call;
                ins.Operand = adapter;
                Changes++;
                continue;
            }
            // Expanded buffers can push existing branch targets beyond sbyte range.
            if (ins.OpCode.OperandType == OperandType.ShortInlineBrTarget)
                ins.OpCode = LongBranch[ins.OpCode.Code];
            // CLR 2 treats taking the address of an initonly field as a store.
            // Preserve aliasing when a readonly value-type method uses its address.
            if (ins.OpCode.Code is Code.Ldflda or Code.Ldsflda && ins.Operand is FieldReference address &&
                address.DeclaringType.GetElementType() is TypeDefinition local &&
                local.Fields.FirstOrDefault(f => f.Name == address.Name) is { IsInitOnly: true } storage &&
                (storage.IsPrivate || storage.IsAssembly) &&
                !(owner.IsConstructor && owner.DeclaringType == local))
            {
                storage.IsInitOnly = false;
                Changes++;
            }
            // Legacy verifiers reject stores to initonly backing fields from an init accessor.
            // Keep the IsExternalInit modreq on the public setter.
            if (ins.OpCode.Code == Code.Stfld && owner.IsSetter &&
                owner.ReturnType is RequiredModifierType modifier &&
                modifier.ModifierType.FullName == "System.Runtime.CompilerServices.IsExternalInit" &&
                ins.Operand is FieldReference backing && backing.DeclaringType.GetElementType() == owner.DeclaringType &&
                owner.DeclaringType.Fields.FirstOrDefault(f => f.Name == backing.Name) is { IsPrivate: true, IsInitOnly: true } field)
            {
                field.IsInitOnly = false;
                Changes++;
            }
            if (!target.AllowUnsafe && ins.OpCode.Code == Code.Localloc)
            {
                try { LowerStackBuffer(ins, owner); }
                catch (NotSupportedException) { continue; } // Report all remaining localloc sites during validation.
            }
            if (!profile.Standard && ins.OpCode == OpCodes.Ldsfld &&
                ins.Operand is FieldReference { FullName: "System.TimeSpan System.Threading.Timeout::InfiniteTimeSpan" })
            {
                ins.Operand = module.ImportReference(library.Fields.Single(f => f.Name == "InfiniteTimeSpan"));
                Changes++;
                continue;
            }
            if (ins.Operand is not MethodReference method) continue;
            if (!profile.Standard && ins.OpCode == OpCodes.Call &&
                method is GenericInstanceMethod { Name: "Read", GenericArguments.Count: 1 } readArray &&
                readArray.DeclaringType.FullName == "System.Threading.Volatile" && readArray.Parameters.Count == 1 &&
                readArray.Parameters[0].ParameterType is ByReferenceType &&
                ins.Previous is { OpCode.Code: Code.Ldelema, Operand: TypeReference itemType } addr &&
                itemType.FullName == readArray.GenericArguments[0].FullName &&
                addr.Previous.OpCode == OpCodes.Readonly && !OtherEntry(body, addr) && !OtherEntry(body, ins))
            {
                var vol = library.Module.GetType("System.Threading.Volatile");
                var readHelper = new GenericInstanceMethod(module.ImportReference(vol.Methods.Single(m => m.Name == "ReadArray")));
                readHelper.GenericArguments.Add(itemType);
                addr.Previous.OpCode = OpCodes.Nop;
                addr.OpCode = OpCodes.Nop;
                addr.Operand = null;
                ins.Operand = readHelper;
                Changes++;
                continue;
            }
            if (profile.Target == "net35" && ins.OpCode == OpCodes.Newobj &&
                method.FullName == "System.Void System.OperationCanceledException::.ctor(System.String,System.Exception,System.Threading.CancellationToken)")
            {
                ins.Operand = module.ImportReference(library.Methods.Single(m => m.Name == "CancellationError"));
                ins.OpCode = OpCodes.Call;
                Changes++;
                continue;
            }
            if (!profile.Standard && ins.OpCode == OpCodes.Newobj &&
                method.FullName == "System.Void System.ReadOnlySpan`1<System.Char>::.ctor(!0&)" &&
                ins.Next is { OpCode.Code: Code.Call, Operand: MethodReference concat } &&
                concat.FullName == "System.String System.String::Concat(System.ReadOnlySpan`1<System.Char>,System.ReadOnlySpan`1<System.Char>)" &&
                !body.Instructions.Any(b => b.Operand == ins.Next || b.Operand is Instruction[] labels && labels.Contains(ins.Next)) &&
                !body.ExceptionHandlers.Any(h => h.TryStart == ins.Next || h.HandlerStart == ins.Next || h.FilterStart == ins.Next))
            {
                ins.OpCode = OpCodes.Call;
                ins.Operand = module.ImportReference(library.Methods.Single(m => m.Name == "AppendChar"));
                ins.Next.OpCode = OpCodes.Nop;
                ins.Next.Operand = null;
                Changes++;
                continue;
            }
            // Explicitly trade unchecked object reinterpretation for a runtime
            // type check. Never apply this rule to arrays or byref overloads.
            if (profile.CheckedObjectCasts && ins.OpCode == OpCodes.Call &&
                method is GenericInstanceMethod { Name: "As", DeclaringType.FullName: "System.Runtime.CompilerServices.Unsafe",
                    GenericArguments: [var requested], Parameters: [{ ParameterType.MetadataType: MetadataType.Object }] } cast &&
                cast.ReturnType is GenericParameter { Position: 0, Type: GenericParameterType.Method } &&
                requested is TypeDefinition { IsValueType: false } or GenericParameter { HasReferenceTypeConstraint: true })
            {
                ins.OpCode = requested is GenericParameter ? OpCodes.Unbox_Any : OpCodes.Castclass;
                ins.Operand = requested;
                Changes++;
                continue;
            }
            if (!profile.Standard && ins.OpCode == OpCodes.Newobj &&
                (method.FullName == "System.Void System.IO.StreamReader::.ctor(System.IO.Stream,System.Text.Encoding,System.Boolean,System.Int32,System.Boolean)" ||
                 profile.Target == "wp7" && method.FullName == "System.Void System.IO.FileStream::.ctor(System.String,System.IO.FileMode,System.IO.FileAccess,System.IO.FileShare,System.Int32,System.Boolean)"))
            {
                var factory = method.DeclaringType.Name == "StreamReader" ? "OpenStreamReader" : "OpenFileStream";
                ins.OpCode = OpCodes.Call;
                ins.Operand = module.ImportReference(library.Methods.Single(m => m.Name == factory));
                Changes++;
                continue;
            }
            if (profile.Target == "wp7" && ins.OpCode.Code is Code.Call or Code.Callvirt && method.HasThis &&
                method.FullName == "System.String System.String::Normalize(System.Text.NormalizationForm)" &&
                ins.Previous is { OpCode.Code: Code.Ldc_I4_2 } form &&
                !body.Instructions.Any(i => i.Operand == ins || i.Operand is Instruction[] labels && labels.Contains(ins)) &&
                !body.ExceptionHandlers.Any(h => h.TryStart == ins || h.HandlerStart == ins || h.FilterStart == ins))
            {
                form.OpCode = OpCodes.Ldstr;
                form.Operand = CanonicalDecomposition.Data;
                ins.OpCode = OpCodes.Call;
                ins.Operand = module.ImportReference(library.Methods.Single(m => m.Name == "NormalizeD"));
                Changes++;
                continue;
            }
            if (method.FullName == "System.Void System.IO.FileStream::Flush(System.Boolean)" && LowerFlush(body, ins))
            {
                Changes++;
                continue;
            }
            if (!profile.Standard && ins.OpCode == OpCodes.Newobj &&
                method.FullName == "System.Void System.IO.BinaryWriter::.ctor(System.IO.Stream,System.Text.Encoding,System.Boolean)")
            {
                var writer = library.Module.GetType("ILBackport.BinaryStreamWriter");
                ins.Operand = module.ImportReference(writer.Methods.Single(m => m.IsConstructor));
                Changes++;
                continue;
            }
            // Never turn Prohibit (enum value zero) into false. CLR 2 has no
            // equivalent for Ignore. Leave other values and merged paths unbound.
            if (profile.Target == "net35" && ins.OpCode == OpCodes.Callvirt && method.HasThis &&
                method.FullName == "System.Void System.Xml.XmlReaderSettings::set_DtdProcessing(System.Xml.DtdProcessing)" &&
                ins.Previous is { OpCode.Code: Code.Ldc_I4_0 } zero &&
                !body.Instructions.Any(b => b.Operand == ins || b.Operand is Instruction[] labels && labels.Contains(ins)) &&
                !body.ExceptionHandlers.Any(h => h.HandlerStart == ins || h.FilterStart == ins || h.TryStart == ins))
            {
                zero.OpCode = OpCodes.Ldc_I4_1;
                ins.Operand = module.ImportReference(target.Assemblies["System.Xml"].MainModule
                    .GetType("System.Xml.XmlReaderSettings").Methods.Single(m => m.Name == "set_ProhibitDtd"));
                Changes++;
                continue;
            }
            if (profile.Target == "net35" && ins.OpCode == OpCodes.Newobj && method.Name == ".ctor" &&
                !method.HasParameters && method.DeclaringType is GenericInstanceType box &&
                box.ElementType.FullName == "System.Runtime.CompilerServices.StrongBox`1")
            {
                var factory = new GenericInstanceMethod(module.ImportReference(library.Methods.Single(m => m.Name == "NewStrongBox")));
                factory.GenericArguments.Add(box.GenericArguments[0]);
                ins.OpCode = OpCodes.Call;
                ins.Operand = factory;
                Changes++;
                continue;
            }
            // A single-element readonly params temporary consumed immediately.
            if (ins.OpCode == OpCodes.Newobj && method.DeclaringType is GenericInstanceType single &&
                single.ElementType.FullName == "System.ReadOnlySpan`1" && method.Parameters.Count == 1 &&
                method.Parameters[0].ParameterType.IsByReference &&
                ins.Previous.OpCode.Code is Code.Ldloca or Code.Ldloca_S &&
                ins.Next?.OpCode.Code is Code.Call or Code.Callvirt &&
                ins.Next.Operand is MethodReference { ReturnType.MetadataType: MetadataType.Void } targetCall &&
                targetCall.Parameters.Count > 0 && targetCall.Parameters[^1].ParameterType.FullName == single.FullName)
            {
                var il = body.GetILProcessor();
                var localLoad = ins.Previous;
                il.InsertBefore(localLoad, Instruction.Create(OpCodes.Ldc_I4_1));
                il.InsertBefore(localLoad, Instruction.Create(OpCodes.Newarr, single.GenericArguments[0]));
                il.InsertBefore(localLoad, Instruction.Create(OpCodes.Dup));
                il.InsertBefore(localLoad, Instruction.Create(OpCodes.Ldc_I4_0));
                localLoad.OpCode = OpCodes.Ldloc;
                il.InsertBefore(ins, Instruction.Create(OpCodes.Stelem_Any, single.GenericArguments[0]));
                ins.Operand = InlineArrays.ArrayConstructor(single);
                Changes++;
                continue;
            }
            // Only bind the exact read-only file operations opted into by the
            // profile. Other SafeFileHandle operations must fail resolution.
            string? fileAdapter = null;
            if (profile.Types.GetValueOrDefault("Microsoft.Win32.SafeHandles.SafeFileHandle") == "ILBackport.PositionedReader")
                fileAdapter = (ins.OpCode.Code, method.FullName) switch
                {
                    (Code.Callvirt or Code.Call, "Microsoft.Win32.SafeHandles.SafeFileHandle System.IO.FileStream::get_SafeFileHandle()") => "BorrowReader",
                    (Code.Call, "System.Int32 System.IO.RandomAccess::Read(Microsoft.Win32.SafeHandles.SafeFileHandle,System.Span`1<System.Byte>,System.Int64)") => "ReadAt",
                    _ => null
                };
            if (profile.Target == "wp7" && ins.OpCode == OpCodes.Newobj &&
                method.FullName == "System.Void System.IO.FileNotFoundException::.ctor(System.String,System.String)")
                fileAdapter = "MissingFile";
            if (fileAdapter != null)
            {
                ins.Operand = module.ImportReference(library.Methods.Single(m => m.Name == fileAdapter));
                ins.OpCode = OpCodes.Call;
                Changes++;
                continue;
            }
            var def = method.GetElementMethod();
            string type = def.DeclaringType.FullName;
            string name = def.Name;
            if (!profile.Standard && ins.OpCode == OpCodes.Call &&
                type == "System.Runtime.CompilerServices.RuntimeHelpers" && name == "InitializeArray" &&
                LowerEnumInitializer(owner, ins)) { Changes++; continue; }
            if (!target.AllowUnsafe && ins.OpCode.Code is Code.Newobj or Code.Call && name == ".ctor" && type == "System.ReadOnlySpan`1<System.Byte>" &&
                def.Parameters.Count == 2 && def.Parameters[0].ParameterType.IsPointer &&
                Constant(ins.Previous) is int count && count >= 0 && ins.Previous.Previous is { Operand: FieldDefinition fieldData } load &&
                load.OpCode == OpCodes.Ldsflda && fieldData.InitialValue.Length >= count)
            {
                if (ins.OpCode.Code == Code.Call)
                    body.GetILProcessor().InsertAfter(ins, Instruction.Create(OpCodes.Stobj, def.DeclaringType));
                load.OpCode = OpCodes.Ldstr;
                load.Operand = Convert.ToBase64String(fieldData.InitialValue, 0, count);
                ins.OpCode = OpCodes.Call;
                ins.Operand = module.ImportReference(library.Methods.Single(m => m.Name == "Bytes"));
                Changes++;
                continue;
            }
            if (type == "System.Runtime.CompilerServices.RuntimeHelpers" && name == "CreateSpan" &&
                method is GenericInstanceMethod create && ins.Previous.Operand is FieldDefinition data && ins.Previous.OpCode == OpCodes.Ldtoken)
            {
                var item = create.GenericArguments[0];
                if (item is TypeDefinition { IsEnum: true } enumType)
                {
                    LowerEnumSpan(owner, ins, data, enumType);
                    Changes++;
                    continue;
                }
                int width = item.MetadataType switch
                {
                    MetadataType.Byte or MetadataType.SByte => 1,
                    MetadataType.Int16 or MetadataType.UInt16 or MetadataType.Char => 2,
                    MetadataType.Int32 or MetadataType.UInt32 or MetadataType.Single => 4,
                    MetadataType.Int64 or MetadataType.UInt64 or MetadataType.Double => 8,
                    _ => 0
                };
                if (width > 0 && data.InitialValue.Length % width == 0)
                {
                    var get = new GenericInstanceMethod(module.ImportReference(library.Methods.Single(m => m.Name == "Data")));
                    get.GenericArguments.Add(item);
                    body.GetILProcessor().InsertBefore(ins, Instruction.Create(OpCodes.Ldc_I4, data.InitialValue.Length / width));
                    ins.Operand = get;
                    Changes++;
                    continue;
                }
            }
            if (ins.OpCode == OpCodes.Newobj && def.DeclaringType is GenericInstanceType dictionary &&
                dictionary.ElementType.FullName == "System.Collections.Generic.Dictionary`2" && def.Parameters.Count == 2 &&
                def.Parameters[0].ParameterType.GetElementType().FullName == "System.Collections.Generic.IEnumerable`1" &&
                def.Parameters[1].ParameterType.GetElementType().FullName == "System.Collections.Generic.IEqualityComparer`1")
            {
                var factory = new GenericInstanceMethod(module.ImportReference(library.Methods.Single(m => m.Name == "DictionaryFrom")));
                foreach (var arg in dictionary.GenericArguments) factory.GenericArguments.Add(arg);
                ins.OpCode = OpCodes.Call;
                ins.Operand = factory;
                Changes++;
                continue;
            }
            if (ins.OpCode.Code is Code.Call or Code.Callvirt && def.HasThis &&
                def.DeclaringType is GenericInstanceType container && def.ReturnType.MetadataType == MetadataType.Boolean &&
                (container.ElementType.FullName, name, def.Parameters.Count) is
                    ("System.Collections.Generic.Stack`1", "TryPeek" or "TryPop", 1) or
                    ("System.Collections.Generic.Queue`1", "TryPeek" or "TryDequeue", 1) or
                    ("System.Collections.Generic.Dictionary`2", "TryAdd", 2))
            {
                var impl = library.Methods.Single(m => m.Name == name &&
                    m.Parameters[0].ParameterType.GetElementType().FullName == container.ElementType.FullName);
                var operation = new GenericInstanceMethod(module.ImportReference(impl));
                foreach (var arg in container.GenericArguments) operation.GenericArguments.Add(arg);
                ins.OpCode = OpCodes.Call;
                ins.Operand = operation;
                Changes++;
                continue;
            }
            if (method.FullName == "System.Threading.Tasks.Task System.Threading.Tasks.Task::Delay(System.Int32)" &&
                ins.Next is { OpCode.Code: Code.Callvirt, Operand: MethodReference { FullName: "System.Void System.Threading.Tasks.Task::Wait()" } } wait &&
                target.Owners["System.Threading.Tasks.Task"].Name == "Legacy" &&
                !body.Instructions.Any(b => b.Operand == wait || b.Operand is Instruction[] labels && labels.Contains(wait)) &&
                !body.ExceptionHandlers.Any(h => h.HandlerStart == wait || h.TryStart == wait || h.FilterStart == wait))
            {
                ins.Operand = module.ImportReference(library.Methods.Single(m => m.Name == "DelayAndWait"));
                wait.OpCode = OpCodes.Nop;
                wait.Operand = null;
                Changes++;
                continue;
            }
            if (method is GenericInstanceMethod bytes && type == "System.Runtime.InteropServices.MemoryMarshal" &&
                name is "Cast" or "AsBytes" && target.Owners["System.Span`1"].Name == "Legacy")
            {
                if (!target.AllowUnsafe && ins.OpCode == OpCodes.Call && name == "Cast" &&
                    bytes.GenericArguments.Count == 2 && !bytes.HasThis && bytes.Parameters.Count == 1 &&
                    bytes.Parameters[0].ParameterType is GenericInstanceType input &&
                    input.ElementType.FullName is "System.ReadOnlySpan`1" or "System.Span`1" &&
                    input.FullName == input.ElementType.FullName + "<!!0>" &&
                    bytes.ReturnType.FullName == input.ElementType.FullName + "<!!1>" &&
                    IntegerPair(bytes.GenericArguments[0].MetadataType, bytes.GenericArguments[1].MetadataType))
                {
                    var helperName = input.ElementType.FullName == "System.Span`1" ? "IntegerView" : "ReadOnlyIntegerView";
                    var view = new GenericInstanceMethod(module.ImportReference(library.Methods.Single(m => m.Name == helperName)));
                    foreach (var arg in bytes.GenericArguments) view.GenericArguments.Add(arg);
                    ins.Operand = view;
                    Changes++;
                    continue;
                }
                string key = owner.DeclaringType.FullName + "::" + owner.Name;
                bool write = profile.WriteBackCasts.Contains(key);
                bool copy = profile.CopyCasts.Contains(key) || profile.InferredViews?.Snapshots.Contains(ins) == true;
                if (!target.AllowUnsafe && (write || copy) &&
                    PackedProjection(owner, ins, bytes, write, copy))
                {
                    Changes++;
                    continue;
                }
                if (write || copy)
                {
                    // CopyCasts selects a name, so it may also match overloads with
                    // an open element type. The float snapshot rule cannot prove
                    // that layout. Leave the call to normal target validation.
                    if (!write && bytes.GenericArguments.Any(t => t.ContainsGenericParameter))
                        continue;
                    if (!write && name == "Cast" && bytes.GenericArguments[0].FullName == "System.Numerics.Matrix4x4" &&
                        bytes.GenericArguments[1].MetadataType == MetadataType.Single &&
                        ins.Previous is { OpCode.Code: Code.Newobj, Operand: MethodReference singleMatrix } loadMatrix &&
                        singleMatrix.DeclaringType.FullName == "System.ReadOnlySpan`1<System.Numerics.Matrix4x4>" &&
                        singleMatrix.Parameters.Count == 1 && singleMatrix.Parameters[0].ParameterType.IsByReference)
                    {
                        loadMatrix.OpCode = OpCodes.Ldobj;
                        loadMatrix.Operand = bytes.GenericArguments[0];
                        ins.Operand = module.ImportReference(library.Methods.Single(m => m.Name == "MatrixValues"));
                    }
                    else if (!write && name == "AsBytes" && bytes.GenericArguments[0].MetadataType == MetadataType.Single &&
                        bytes.Parameters[0].ParameterType.GetElementType().FullName == "System.ReadOnlySpan`1")
                        ins.Operand = module.ImportReference(library.Methods.Single(m => m.Name == "FloatBytes"));
                    else if (!write && name == "AsBytes" && bytes.GenericArguments[0] is TypeDefinition record)
                        LowerFloatRecord(owner, ins, bytes, record);
                    else LowerFloatBuffer(owner, ins, bytes, write);
                    Changes++;
                    continue;
                }
            }
            if (ins.OpCode == OpCodes.Newobj && type == "System.String" && def.Parameters.Count == 1 &&
                def.Parameters[0].ParameterType.FullName == "System.ReadOnlySpan`1<System.Char>")
            {
                ins.OpCode = OpCodes.Call;
                ins.Operand = module.ImportReference(library.Methods.Single(m => m.Name == "SpanString"));
                Changes++;
                continue;
            }
            if (profile.Standard && LowerStandardCall(ins, method)) { Changes++; continue; }
            if (!profile.Standard && LowerCollectionCall(ins, method)) { Changes++; continue; }
            string? helper = (type, name) switch
            {
                ("System.RuntimeTypeHandle", "get_Value") when profile.Target == "wp7" &&
                    profile.OpaqueTypeKeys.Contains(owner.FullName) && owner.ReturnType.MetadataType == MetadataType.IntPtr &&
                    ins.Next?.OpCode == OpCodes.Ret => "OpaqueTypeKey",
                ("System.Runtime.CompilerServices.RuntimeHelpers", "AllocateTypeAssociatedMemory") when profile.Target == "net35" && target.AllowUnsafe => name,
                ("System.String", "op_Implicit") when !profile.Standard => "StringView",
                ("System.Random", "get_Shared") when !profile.Standard => "SharedRandom",
                ("System.Text.Encoding", "GetBytes") or ("System.Random", "NextInt64") when !profile.Standard => name,
                ("System.OperatingSystem", "IsIOS" or "IsBrowser") or ("System.Delegate", "EnumerateInvocationList") => name,
                ("System.OperatingSystem", "IsWindows") or ("System.IO.File", "Move") => name,
                ("System.IO.File", "WriteAllBytesAsync") or ("System.Linq.Enumerable", "DistinctBy") => name,
                ("System.IO.File", "ReadAllBytes") or ("System.Environment", "get_ProcessPath") when profile.Target == "wp7" => name,
                // Only support callers that already implement a platform fallback.
                ("System.Threading.Thread", "set_Priority") when profile.Target == "wp7" &&
                    body.ExceptionHandlers.Any(h => h.HandlerType == ExceptionHandlerType.Catch &&
                        h.CatchType?.FullName == "System.PlatformNotSupportedException" &&
                        body.Instructions.IndexOf(h.TryStart) <= body.Instructions.IndexOf(ins) &&
                        (h.TryEnd == null || body.Instructions.IndexOf(ins) < body.Instructions.IndexOf(h.TryEnd))) => "SetThreadPriority",
                ("System.Array", "get_MaxLength") => "get_MaxArrayLength",
                ("System.Enum" or "System.Version", "TryParse") when profile.Target == "net35" => name,
                ("System.Reflection.ParameterInfo", "get_HasDefaultValue" or "GetCustomAttributesData") or
                ("System.Reflection.MemberInfo" or "System.Reflection.Module", "GetCustomAttributesData") or
                ("System.Reflection.MethodInfo", "CreateDelegate") or
                ("System.Reflection.CustomAttributeData", "get_AttributeType") or
                ("System.Reflection.PropertyInfo", "get_GetMethod" or "get_SetMethod") or
                ("System.Threading.Interlocked", "MemoryBarrier") or
                ("System.Runtime.CompilerServices.RuntimeHelpers", "EnsureSufficientExecutionStack")
                    when profile.Target == "net35" => name,
                ("System.Reflection.Assembly" or "System.Reflection.ConstructorInfo" or "System.Reflection.MemberInfo" or
                    "System.Reflection.MethodInfo", "op_Equality" or "op_Inequality") when profile.Target == "net35" =>
                        name == "op_Equality" ? "ReflectionEquals" : "ReflectionNotEquals",
                ("System.Enum", "HasFlag" or "IsDefined") => name,
                ("System.Convert", "ToBase64String") => name,
                ("System.String", "Join") => name,
                ("System.String", "GetHashCode") when !def.HasThis => "HashChars",
                ("System.UInt16", "TryParse") => name,
                ("System.Math", "SinCos") => name,
                ("System.MathF", "SinCos" or "Log2" or "BitDecrement" or "CopySign") when profile.Target == "netstandard2.1" => name,
                ("System.BitConverter", "UInt16BitsToHalf") => name,
                ("System.Buffers.Binary.BinaryPrimitives", "ReadSingleLittleEndian" or "ReadDoubleLittleEndian" or
                    "ReadHalfLittleEndian" or "ReadUInt128LittleEndian" or "WriteSingleLittleEndian" or
                    "WriteDoubleLittleEndian" or "ReverseEndianness") when profile.Standard => name,
                ("System.MemoryExtensions", "Contains" or "ContainsAnyInRange" or "IndexOfAnyInRange" or "Sort")
                    when profile.Standard => name,
                ("System.Threading.Tasks.Parallel", "ForEachAsync") when profile.Standard => name,
                ("System.Net.Http.HttpContent", "ReadAsStreamAsync") or ("System.Net.Http.HttpClient", "GetByteArrayAsync")
                    when profile.Standard => name,
                ("System.DateTimeOffset", "ToUnixTimeMilliseconds") when !profile.Standard => name,
                ("System.Math", "DivRem") when profile.Target == "wp7" => name,
                ("System.IO.Path", "Combine") or ("System.IO.DirectoryInfo", "EnumerateFiles") when !profile.Standard => name,
                ("System.IO.FileSystemInfo", "get_LastWriteTimeUtc") when profile.Target == "wp7" => "LastWriteTimeUtc",
                ("System.IO.Path", "TrimEndingDirectorySeparator") or ("System.IO.Directory", "EnumerateFiles") => name,
                ("System.Threading.Tasks.ValueTask", "FromCanceled") when profile.Standard => name,
                ("System.Threading.Tasks.ValueTask", "get_CompletedTask") when profile.Standard => "get_CompletedValueTask",
                ("System.Threading.Tasks.Task", "get_IsCompletedSuccessfully") when profile.Target == "netstandard2.0" => "CompletedSuccessfully",
                ("System.IO.Stream", "WriteAsync") when profile.Target == "netstandard2.0" => "WriteBufferAsync",
                ("System.IO.Stream", "ReadAsync") when profile.Target == "netstandard2.0" => "ReadBufferAsync",
                ("System.IO.Stream", "CopyToAsync") or
                ("System.Security.Cryptography.IncrementalHash", "TryGetHashAndReset" or "AppendData") or
                ("System.Collections.Generic.CollectionExtensions", "GetValueOrDefault")
                    when profile.Target == "netstandard2.0" => name,
                ("System.IO.Stream", "WriteAsync" or "ReadAsync" or "CopyToAsync" or "FlushAsync") when !profile.Standard =>
                    ins.OpCode == OpCodes.Call ? "Base" + name : name,
                ("System.MemoryExtensions", "SequenceEqual") when profile.Standard && def.Parameters.Count == 3 => "EqualWithComparer",
                ("System.Collections.Generic.CollectionExtensions", "AddRange") when profile.Target == "netstandard2.1" => name,
                ("System.OperationCanceledException", "get_CancellationToken") when !profile.Standard => "GetCancellationToken",
                ("System.Exception", "get_HResult") when profile.Target == "net35" => "ExceptionCode",
                ("System.AppContext", "get_BaseDirectory") when profile.Target == "net35" => name,
                ("System.Environment", "get_ProcessPath") when profile.Target != "wp7" => name,
                ("System.Text.StringBuilder", "Clear") => name,
                ("System.Convert", "ToHexString" or "ToHexStringLower" or "FromHexString") => name,
                ("System.Diagnostics.Stopwatch", "GetElapsedTime") => name,
                ("System.Security.Cryptography.SHA256", "HashData") => "Sha256",
                ("System.IO.BinaryWriter", "Write") => "WriteSpan",
                ("System.Linq.Enumerable", "MinBy") => name,
                ("System.Runtime.CompilerServices.RuntimeHelpers", "GetSubArray") => name,
                ("System.Globalization.CultureInfo", "GetCultureInfo") when profile.Target == "wp7" => name,
                ("System.Globalization.CultureInfo", "get_NumberFormat") when profile.Target == "net35" => "NumberFormat",
                ("System.Array", "Clear" or "FindIndex" or "Exists") => name,
                ("System.String", "Format") => name,
                ("System.Double" or "System.Single", "Hypot") => name,
                ("System.Linq.Enumerable", "ToDictionary") => name,
                ("System.Text.Encoding", "get_ASCII") => "get_Ascii",
                ("System.Text.Encoding", "GetString") => name,
                ("System.Char", "ConvertToUtf32" or "ConvertFromUtf32") when profile.Target == "wp7" => name,
                ("System.Char", "IsAsciiDigit" or "IsAsciiLetter" or "IsAsciiLetterOrDigit" or "IsHighSurrogate" or "IsLowSurrogate") => name,
                ("System.Text.StringBuilder", "Append") when def.Parameters.Count == 1 => name,
                ("System.Text.StringBuilder", "Equals") => "BuilderEquals",
                ("System.String", "Concat") => name,
                ("System.String", "Replace") when ins.Previous.OpCode.Code is Code.Ldc_I4_4 or Code.Ldc_I4_5 => name,
                ("System.Int32" or "System.Int64" or "System.Single", "TryParse") => name,
                ("System.Linq.Enumerable", "ToHashSet" or "Order") => name,
                ("System.Linq.Enumerable", "Append") when !profile.Standard => name,
                ("System.Math", "Round") when profile.Target == "wp7" => name,
                ("System.Enum", "GetValues") => name,
                ("System.Threading.Monitor", "Enter") => name,
                ("System.String" or "System.MemoryExtensions", "EnumerateRunes") => name,
                ("System.String", "IsNullOrWhiteSpace" or "Contains" or "StartsWith" or "EndsWith" or "Trim" or "TrimEnd" or "TrimStart") => name,
                ("System.IO.Stream", "Write" or "Read" or "CopyTo") when profile.Target == "netstandard2.1" => null,
                ("System.IO.Stream", "Write" or "Read") when profile.Target == "net35" && ins.OpCode == OpCodes.Call => "Base" + name,
                ("System.IO.Stream", "Write" or "Read" or "ReadExactly" or "ValidateBufferArguments" or "ValidateCopyToArguments" or "CopyTo") => name,
                ("System.GC", "AllocateUninitializedArray") when ins.Previous.OpCode == OpCodes.Ldc_I4_0 => name,
                ("System.Linq.Enumerable", "ToList") => name,
                ("System.Single", "Lerp") => name,
                ("System.Math", "Clamp" or "BigMul" or "Truncate") => name,
                ("System.ArgumentNullException", "ThrowIfNull") => name,
                ("System.ArgumentOutOfRangeException" or "System.ObjectDisposedException" or "System.ArgumentException", _) when name.StartsWith("ThrowIf", StringComparison.Ordinal) => name,
                ("System.Single" or "System.Double", "IsFinite") => name,
                ("System.Environment", "get_CurrentManagedThreadId") => name,
                ("System.Array", "Fill" or "Empty" or "Sort" or "Reverse" or "ConvertAll") => name,
                ("System.Array", "FindAll") when profile.Target == "wp7" => name,
                ("System.BitConverter", "DoubleToUInt64Bits") => name,
                ("System.Double", "TryParse") => name,
                ("System.MemoryExtensions", "AsSpan") when def.Parameters.Count == 2 && def.Parameters[1].ParameterType.FullName == "System.Range" => name,
                ("System.Int64", "DivRem") => name,
                ("System.String", "Create" or "Split") => name,
                ("System.Int32", "Parse") when def.Parameters[0].ParameterType.Name == "ReadOnlySpan`1" => name,
                ("System.TimeSpan", "FromMinutes" or "FromSeconds" or "FromMilliseconds") => name,
                ("System.TimeSpan", "get_TotalSeconds") => "TotalSeconds",
                ("System.Xml.Linq.XElement", "Load") => name,
                ("System.Type", "op_Equality") => "TypeEquals",
                ("System.Type", "get_IsConstructedGenericType") when profile.Target == "net35" => "ConstructedGenericType",
                ("System.Type", "op_Inequality") when !profile.Standard => "TypeNotEquals",
                ("System.IntPtr", "op_Addition") when profile.Target == "net35" => "AddBytes",
                ("System.IntPtr", "op_Subtraction") when profile.Target == "net35" => "SubtractBytes",
                _ => null
            };
            if (type == "System.Runtime.CompilerServices.RuntimeHelpers" && name == "EnsureSufficientExecutionStack" &&
               owner.Name == "PrintMembers")
            {
                // Synthetic record formatting. CLR 2 has no equivalent stack probe.
                ins.OpCode = OpCodes.Nop; ins.Operand = null; Changes++;
            }
            if (helper == null || ins.Previous is { OpCode.Code: Code.Constrained }) continue;
            var signature = def.Parameters.Select(p => Key(p.ParameterType));
            if (def.HasThis) signature = signature.Prepend(type + (def.DeclaringType.IsValueType ? "&" : ""));
            var match = library.Methods.SingleOrDefault(m => m.Name == helper && m.GenericParameters.Count == def.GenericParameters.Count &&
                m.Parameters.Select(p => Key(p.ParameterType)).SequenceEqual(signature) &&
                (Key(m.ReturnType) == Key(def.ReturnType) || helper == "ToList"));
            if (match == null) continue;
            MethodReference call = module.ImportReference(match);
            if (method is GenericInstanceMethod generic)
            {
                var replacement = new GenericInstanceMethod(call);
                foreach (var arg in generic.GenericArguments) replacement.GenericArguments.Add(arg);
                call = replacement;
            }
            // A delegate constructor needs a method address, not the result
            // of invoking the helper. Instance delegates require an adapter.
            if (ins.OpCode.Code is Code.Call or Code.Callvirt) ins.OpCode = OpCodes.Call;
            else if (ins.OpCode != OpCodes.Ldftn || def.HasThis || Key(match.ReturnType) != Key(def.ReturnType)) continue;
            ins.Operand = call;
            Changes++;
        }
    }

    // Do not change boxes consumed as object (including subsequent unboxing).
    static bool SegmentConsumer(MethodDefinition owner, Instruction? next, TypeReference element)
    {
        TypeReference? expected = next?.OpCode.Code switch
        {
            Code.Ret => owner.ReturnType,
            Code.Call or Code.Callvirt or Code.Newobj when next.Operand is MethodReference call && call.Parameters.Count > 0
                => call.Parameters[^1].ParameterType,
            Code.Stfld or Code.Stsfld when next.Operand is FieldReference f => f.FieldType,
            Code.Stloc or Code.Stloc_S when next.Operand is VariableDefinition v => v.VariableType,
            >= Code.Stloc_0 and <= Code.Stloc_3 => owner.Body.Variables[next.OpCode.Code - Code.Stloc_0].VariableType,
            _ => null
        };
        return expected is GenericInstanceType g && g.GenericArguments.Count == 1 &&
            g.GenericArguments[0].FullName == element.FullName &&
            g.ElementType.FullName is "System.Collections.Generic.IList`1" or "System.Collections.Generic.ICollection`1"
                or "System.Collections.Generic.IEnumerable`1" or "System.Collections.Generic.IReadOnlyList`1"
                or "System.Collections.Generic.IReadOnlyCollection`1";
    }

    // Opt-in projections only. For a writable projection the temporary must
    // be the last argument of a synchronous, non-escaping consumer.
    void LowerFloatBuffer(MethodDefinition owner, Instruction i, GenericInstanceMethod spec, bool write)
    {
        bool floats = spec.Name == "AsBytes";
        if (spec.Parameters.Count != 1 || spec.Parameters[0].ParameterType.GetElementType().FullName != "System.Span`1" ||
            spec.ReturnType.GetElementType().FullName != "System.Span`1" ||
            !(floats ? spec.GenericArguments[0].MetadataType == MetadataType.Single :
                spec.GenericArguments[0].MetadataType == MetadataType.Byte && spec.GenericArguments[1].MetadataType == MetadataType.Single))
            throw new InvalidDataException("Unsupported span projection " + spec);
        var conversion = module.ImportReference(library.Methods.Single(m => m.Name == (floats ? "ToBytes" : "ToFloats")));
        i.Operand = conversion;
        if (!write) return;
        var consume = i.Next;
        if (consume.OpCode.Code is not (Code.Call or Code.Callvirt) || consume.Operand is not MethodReference next ||
            next.Parameters.Count == 0 || next.Parameters[^1].ParameterType.FullName != conversion.ReturnType.FullName ||
            next.ReturnType.MetadataType is not (MetadataType.Void or MetadataType.Int32) ||
            owner.Body.Instructions.Any(b => b.Operand == consume || b.Operand is Instruction[] labels && labels.Contains(consume)))
            throw new InvalidDataException("Expected immediate span consumer after " + spec);
        var original = new VariableDefinition(conversion.Parameters[0].ParameterType);
        var temporary = new VariableDefinition(conversion.ReturnType);
        owner.Body.InitLocals = true;
        owner.Body.Variables.Add(original);
        owner.Body.Variables.Add(temporary);
        var il = owner.Body.GetILProcessor();
        var save = Instruction.Create(OpCodes.Stloc, original);
        var project = Instruction.Create(OpCodes.Call, conversion);
        i.OpCode = OpCodes.Dup;
        i.Operand = null;
        il.InsertAfter(i, save);
        il.InsertAfter(save, project);
        il.InsertBefore(consume, Instruction.Create(OpCodes.Dup));
        il.InsertBefore(consume, Instruction.Create(OpCodes.Stloc, temporary));
        var commit = module.ImportReference(library.Methods.Single(m => m.Name == (floats ? "WriteFloats" : "WriteBytes")));
        il.InsertAfter(consume, Instruction.Create(OpCodes.Call, commit));
        il.InsertAfter(consume, Instruction.Create(OpCodes.Ldloc, temporary));
        il.InsertAfter(consume, Instruction.Create(OpCodes.Ldloc, original));
    }

    static readonly Dictionary<Code, OpCode> LongBranch = typeof(OpCodes).GetFields()
        .Select(f => (OpCode)f.GetValue(null)!).Where(op => op.OperandType == OperandType.InlineBrTarget)
        .ToDictionary(op => Enum.Parse<Code>(op.Code + "_S"));
    internal static int? Constant(Instruction i) => i.OpCode.Code switch
    {
        Code.Ldc_I4 or Code.Ldc_I4_S => Convert.ToInt32(i.Operand),
        >= Code.Ldc_I4_0 and <= Code.Ldc_I4_8 => i.OpCode.Code - Code.Ldc_I4_0,
        _ => null
    };

    static bool IntegerPair(MetadataType a, MetadataType b) => a != b && (a, b) is
        (MetadataType.Byte or MetadataType.SByte, MetadataType.Byte or MetadataType.SByte) or
        (MetadataType.Int16 or MetadataType.UInt16, MetadataType.Int16 or MetadataType.UInt16) or
        (MetadataType.Int32 or MetadataType.UInt32, MetadataType.Int32 or MetadataType.UInt32) or
        (MetadataType.Int64 or MetadataType.UInt64, MetadataType.Int64 or MetadataType.UInt64);

    static bool SameLength(Instruction a, Instruction b)
    {
        if (Constant(a) is int n) return n == Constant(b);
        return a.OpCode == b.OpCode && a.Operand == b.Operand &&
            a.OpCode.Code is Code.Ldloc or Code.Ldloc_S or >= Code.Ldloc_0 and <= Code.Ldloc_3 or
                Code.Ldarg or Code.Ldarg_S or >= Code.Ldarg_0 and <= Code.Ldarg_3;
    }

    // Roslyn's initialized stackalloc writes each value to base + i * sizeof(T).
    // Match the entire initializer before changing anything. The rewritten
    // stack holds T[]/index instead of a native address.
    static bool InitializedBuffer(Instruction alloc, MethodDefinition owner)
    {
        var size = alloc.Previous.Previous;
        if (alloc.Previous.OpCode != OpCodes.Mul_Ovf_Un || size.OpCode != OpCodes.Sizeof ||
            size.Operand is not TypeReference element || size.Previous.OpCode != OpCodes.Conv_U ||
            Constant(size.Previous.Previous) is not int n || n is < 1 or > 1024) return false;
        var cursor = alloc.Next;
        var writes = new List<(Instruction Dup, Instruction End, Instruction Store)>();
        bool SizeOf(Instruction i) => i?.OpCode == OpCodes.Sizeof && i.Operand is TypeReference t && t.FullName == element.FullName;
        for (int index = 0; index < n; index++)
        {
            if (cursor?.OpCode != OpCodes.Dup) return false;
            var dup = cursor;
            cursor = cursor.Next;
            if (index > 0)
            {
                if (index == 1)
                {
                    if (!SizeOf(cursor)) return false;
                    cursor = cursor.Next;
                }
                else
                {
                    if (Constant(cursor) != index || cursor.Next.OpCode != OpCodes.Conv_I || !SizeOf(cursor.Next.Next) ||
                        cursor.Next.Next.Next.OpCode != OpCodes.Mul) return false;
                    cursor = cursor.Next.Next.Next.Next;
                }
                if (cursor.OpCode != OpCodes.Add) return false;
                cursor = cursor.Next;
            }
            var end = cursor;
            while (cursor != null && cursor.OpCode != OpCodes.Stobj)
            {
                if (cursor.OpCode.FlowControl != FlowControl.Next && cursor.OpCode != OpCodes.Newobj) return false;
                cursor = cursor.Next;
            }
            if (cursor?.Operand is not TypeReference value || value.FullName != element.FullName) return false;
            writes.Add((dup, end, cursor));
            cursor = cursor.Next;
        }
        if (Constant(cursor) != n || cursor.Next.OpCode != OpCodes.Newobj || cursor.Next.Operand is not MethodReference ctor ||
            ctor.DeclaringType is not GenericInstanceType span || span.ElementType.FullName != "System.Span`1" ||
            span.GenericArguments[0].FullName != element.FullName || ctor.Parameters.Count != 2 || !ctor.Parameters[0].ParameterType.IsPointer)
            return false;
        static void Erase(Instruction i) { i.OpCode = OpCodes.Nop; i.Operand = null; }
        foreach (var i in new[] { size.Previous, size, alloc.Previous, cursor }) Erase(i);
        alloc.OpCode = OpCodes.Newarr;
        alloc.Operand = element;
        var il = owner.Body.GetILProcessor();
        for (int i = 0; i < writes.Count; i++)
        {
            var (dup, end, store) = writes[i];
            for (var old = dup.Next; old != end; old = old.Next) Erase(old);
            il.InsertAfter(dup, Instruction.Create(OpCodes.Ldc_I4, i));
            store.OpCode = OpCodes.Stelem_Any;
        }
        cursor.Next.Operand = InlineArrays.ArrayConstructor(span);
        return true;
    }

    void LowerStackBuffer(Instruction alloc, MethodDefinition owner)
    {
        if (alloc.Next.OpCode == OpCodes.Dup && (InitializedBuffer(alloc, owner) || PrimitiveBuffer(alloc, owner))) { Changes++; return; }
        // Roslyn emits byte count, conv.u, localloc, element count, newobj Span<T>(void*, int).
        // Require the complete pattern. Unknown pointer flows must fail the build.
        var size = alloc.Previous.Previous;
        var length = alloc.Next;
        var construct = length.Next;
        bool typed = alloc.Previous.OpCode == OpCodes.Mul_Ovf_Un && (size.OpCode == OpCodes.Sizeof || Constant(size) > 0) &&
            size.Previous.OpCode == OpCodes.Conv_U && SameLength(size.Previous.Previous, length);
        bool dynamicBytes = !typed && alloc.Previous.OpCode == OpCodes.Conv_U &&
            Constant(size) == null && SameLength(size, length);
        if ((!typed && !dynamicBytes && (alloc.Previous.OpCode != OpCodes.Conv_U || Constant(size) == null || Constant(length) == null)) ||
           construct.OpCode != OpCodes.Newobj || construct.Operand is not MethodReference ctor ||
           ctor.DeclaringType is not GenericInstanceType generic || generic.ElementType.FullName != "System.Span`1" ||
           ctor.Parameters.Count != 2 || !ctor.Parameters[0].ParameterType.IsPointer)
            throw new NotSupportedException(owner.FullName + " has non-constant stack allocation");
        var element = generic.GenericArguments[0];
        int stride = typed && size.OpCode == OpCodes.Sizeof ? 0 : element.MetadataType switch
        {
            MetadataType.Byte or MetadataType.SByte or MetadataType.Boolean => 1,
            MetadataType.Char or MetadataType.Int16 or MetadataType.UInt16 => 2,
            MetadataType.Int32 or MetadataType.UInt32 or MetadataType.Single => 4,
            MetadataType.Int64 or MetadataType.UInt64 or MetadataType.Double => 8,
            _ => throw new NotSupportedException(element.FullName)
        };
        if (typed)
        {
            if (size.OpCode == OpCodes.Sizeof ? ((TypeReference)size.Operand).FullName != element.FullName : Constant(size) != stride)
                throw new NotSupportedException(owner.FullName);
            foreach (var i in new[] { size.Previous.Previous, size.Previous }) { i.OpCode = OpCodes.Nop; i.Operand = null; }
        }
        else if (dynamicBytes)
        {
            if (stride != 1 || owner.Body.Instructions.Any(i => i.Operand is Instruction label && Interior(label) ||
                i.Operand is Instruction[] labels && labels.Any(Interior)) ||
                owner.Body.ExceptionHandlers.Any(h => Interior(h.TryStart) || Interior(h.TryEnd) ||
                    Interior(h.HandlerStart) || Interior(h.HandlerEnd) || Interior(h.FilterStart)))
                throw new NotSupportedException(owner.FullName);
            bool Interior(Instruction? i) => i == alloc.Previous || i == alloc || i == length || i == construct;
        }
        else if (Constant(size) != checked(Constant(length) * stride)) throw new NotSupportedException(owner.FullName);
        foreach (var i in new[] { size, alloc.Previous, alloc }) { i.OpCode = OpCodes.Nop; i.Operand = null; }
        var arrayCtor = new MethodReference(".ctor", module.TypeSystem.Void, generic) { HasThis = true };
        arrayCtor.Parameters.Add(new ParameterDefinition(new ArrayType(generic.ElementType.GenericParameters[0])));
        construct.OpCode = OpCodes.Newarr; construct.Operand = element;
        owner.Body.GetILProcessor().InsertAfter(construct, Instruction.Create(OpCodes.Newobj, arrayCtor));
        Changes++;
    }
}
