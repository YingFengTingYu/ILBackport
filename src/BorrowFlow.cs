using Mono.Cecil;
using Mono.Cecil.Cil;

static partial class InlineArrays
{
    // A borrowed span, the address of a span variable, and an address into
    // the underlying elements have different legal uses. Track each until
    // the value is consumed. No proof relies on a callee returning void.
    enum ViewMode { Borrow, ReadOnlyGroup, Projected }

    sealed class BorrowFlow(Profile profile, BorrowReport report, ViewMode mode = ViewMode.Borrow,
        HashSet<Instruction>? projectedAccesses = null, Target? converted = null)
    {
        enum Kind : byte { Plain, View, Slot, Element }

        readonly Dictionary<MethodDefinition, HashSet<Instruction>> sources = [];
        readonly Dictionary<MethodDefinition, Kind[]> inputs = [];
        readonly Dictionary<MethodDefinition, Kind> results = [];
        readonly Dictionary<MethodDefinition, HashSet<MethodDefinition>> consumers = [];
        readonly Queue<MethodDefinition> pending = new();
        readonly HashSet<MethodDefinition> queued = [];
        readonly Dictionary<MethodDefinition, string> paths = [];
        readonly Dictionary<TypeDefinition, MethodDefinition[]> delegates = [];

        void Schedule(MethodDefinition m)
        {
            if (queued.Add(m)) pending.Enqueue(m);
        }

        public void Verify(IEnumerable<BorrowSite> sites) =>
            Verify(sites.Select(s => (s.Caller, s.Call)));

        public void Verify(IEnumerable<(MethodDefinition Caller, Instruction Call)> sites)
        {
            foreach (var group in sites.GroupBy(s => s.Caller))
            {
                var m = group.Key;
                sources.Add(m, group.Select(s => s.Call).ToHashSet());
                report.Sites.Add(m.FullName, group.Select(s => s.Call.Offset).ToArray());
                inputs.Add(m, new Kind[m.Parameters.Count + (m.HasThis ? 1 : 0)]);
                paths.Add(m, m.FullName);
                Schedule(m);
            }
            // New argument positions revisit callees. Returned aliases revisit
            // callers. Each position can become borrowed only once, including
            // in a recursive component.
            while (pending.TryDequeue(out var m))
            {
                queued.Remove(m);
                Analyze(m);
            }
            foreach (var (m, args) in inputs)
            {
                var borrowed = Enumerable.Range(0, args.Length).Where(i => args[i] != Kind.Plain).ToArray();
                if (borrowed.Length > 0) report.CheckedParameters.Add(m.FullName, borrowed);
            }
            foreach (var (m, kind) in results)
                report.ReturnedAliases.Add(m.FullName, kind.ToString());
        }

        InvalidDataException Reject(MethodDefinition m, Instruction i, string reason) =>
            new((mode == ViewMode.Borrow ? "Unproven inline borrow" : "Unproven " + mode + " view") +
                ": " + reason + " in " + paths[m] + " at " + i);

        static bool Span(TypeReference t) => t is GenericInstanceType view &&
            view.ElementType.FullName is SpanName or ReadName;

        // Only a small set of framework operations have a known non-capturing
        // contract. Slice and conversions retain the alias, an index yields an
        // element address. Ordinary library names are not intrinsic contracts.
        static Kind? SpanCall(MethodDefinition caller, MethodReference call, Kind[] args)
        {
            if (call.DeclaringType is not GenericInstanceType span || !Span(span) ||
                span.ElementType.Scope != caller.Module.TypeSystem.Object.Scope ||
                call.HasGenericParameters || call is GenericInstanceMethod ||
                args.Length == 0) return null;
            bool mutable = span.ElementType.FullName == SpanName;
            var parameters = call.Parameters.Select(p => p.ParameterType.FullName).ToArray();
            if (!call.HasThis)
                return mutable && call.Name == "op_Implicit" && args is [Kind.View] &&
                    parameters is ["System.Span`1<!0>"] && call.ReturnType.FullName == "System.ReadOnlySpan`1<!0>"
                    ? Kind.View : null;
            if (call.Name is "CopyTo" or "TryCopyTo" && parameters is ["System.Span`1<!0>"] &&
                args is [Kind.Slot or Kind.Plain, Kind.View or Kind.Plain] &&
                call.ReturnType.MetadataType == (call.Name == "CopyTo" ? MetadataType.Void : MetadataType.Boolean))
                return Kind.Plain;
            if (args[0] != Kind.Slot || args.Skip(1).Any(k => k != Kind.Plain)) return null;
            return call.Name switch
            {
                "get_Item" when parameters is ["System.Int32"] &&
                    call.ReturnType.FullName is "!0&" or "!0& modreq(System.Runtime.InteropServices.InAttribute)" => Kind.Element,
                "Slice" when parameters is ["System.Int32"] or ["System.Int32","System.Int32"] &&
                    call.ReturnType.GetElementType().FullName == span.ElementType.FullName => Kind.View,
                "get_Length" when parameters.Length == 0 && call.ReturnType.MetadataType == MetadataType.Int32 => Kind.Plain,
                "get_IsEmpty" when parameters.Length == 0 && call.ReturnType.MetadataType == MetadataType.Boolean => Kind.Plain,
                "Fill" when mutable && parameters is ["!0"] && call.ReturnType.MetadataType == MetadataType.Void => Kind.Plain,
                "Clear" when mutable && parameters.Length == 0 && call.ReturnType.MetadataType == MetadataType.Void => Kind.Plain,
                _ => null
            };
        }

        // These sinks use value access on the managed view, never a T& into
        // an array of a different element type. Keep the accepted signatures
        // and dispatch forms narrow. All target members are verified later.
        bool ProjectionSink(MethodDefinition m, Instruction site, MethodReference call, Kind[] args)
        {
            if (profile.RedirectCalls.ContainsKey(call.GetElementMethod().FullName) ||
                call.DeclaringType.Scope is not AssemblyNameReference assembly) return false;
            if (args is [Kind.Plain, Kind.View] && call.HasThis &&
                call.ReturnType.MetadataType == MetadataType.Boolean && call.Parameters.Count == 1 &&
                profile.References.Contains(assembly.Name) && converted!.Assemblies.TryGetValue(assembly.Name, out var dependency) &&
                dependency.MainModule.GetType(call.DeclaringType.FullName)?.Methods.SingleOrDefault(x => x.FullName == call.FullName)
                    is { IsPublic: true, IsStatic: false, IsVirtual: false } sink)
                return ScopedStreams.ReadsOnly(sink);
            if (assembly != m.Module.TypeSystem.Object.Scope && assembly.Name != "System.Memory") return false;
            if (site.OpCode == OpCodes.Callvirt && args is [Kind.Plain, Kind.View])
                return call.FullName is "System.Int32 System.IO.Stream::Read(System.Span`1<System.Byte>)" or
                    "System.Void System.IO.Stream::Write(System.ReadOnlySpan`1<System.Byte>)";
            if (site.OpCode != OpCodes.Call) return false;
            if (call.DeclaringType is GenericInstanceType span && Span(span))
            {
                if (args is [Kind.Slot] && call is { Name: "ToArray", HasThis: true } &&
                    call.ReturnType.FullName == "!0[]") return true;
                if (call.Name is "op_Equality" or "op_Inequality" && !call.HasThis &&
                    call.ReturnType.MetadataType == MetadataType.Boolean &&
                    args is [Kind.View or Kind.Plain, Kind.View or Kind.Plain] &&
                    call.Parameters.All(p => p.ParameterType.FullName == span.ElementType.FullName + "<!0>")) return true;
            }
            if (call is GenericInstanceMethod { DeclaringType.FullName: "System.MemoryExtensions",
                Name: "Overlaps" or "SequenceEqual", HasThis: false, GenericArguments.Count: 1,
                ReturnType.MetadataType: MetadataType.Boolean } &&
                args.Length is 2 or 3 && args[0] is Kind.Plain or Kind.View && args[1] is Kind.Plain or Kind.View &&
                call.Parameters[0].ParameterType.FullName is "System.ReadOnlySpan`1<!!0>" or "System.Span`1<!!0>" &&
                call.Parameters[1].ParameterType.FullName == "System.ReadOnlySpan`1<!!0>")
                return args.Length == 2 || call.Name == "Overlaps" && args[2] == Kind.Plain &&
                    call.Parameters[2].ParameterType.FullName == "System.Int32&";
            if (call.DeclaringType.FullName != "System.Buffers.Binary.BinaryPrimitives" || call.HasThis ||
                args is not ([Kind.View] or [Kind.View, Kind.Plain])) return false;
            bool read = args.Length == 1;
            if (!read && call.ReturnType.MetadataType != MetadataType.Void ||
                call.Parameters[0].ParameterType.FullName != (read ? ReadName : SpanName) + "<System.Byte>") return false;
            var value = read ? call.ReturnType : call.Parameters[1].ParameterType;
            if (value.FullName is not ("System.Int16" or "System.UInt16" or "System.Int32" or "System.UInt32" or
                "System.Int64" or "System.UInt64" or "System.Int128" or "System.UInt128" or
                "System.Half" or "System.Single" or "System.Double")) return false;
            string prefix = (read ? "Read" : "Write") + value.Name;
            return call.Name == prefix + "LittleEndian" || call.Name == prefix + "BigEndian";
        }

        Kind Invoke(MethodDefinition m, Instruction site, MethodReference call, Kind[] args)
        {
            if (sources.TryGetValue(m, out var sites) && sites.Contains(site))
            {
                if (args.Any(k => k != Kind.Plain) && !(mode == ViewMode.Projected && args is [Kind.View]))
                    throw Reject(m, site, "borrow through an alias");
                return call.ReturnType is ByReferenceType ? Kind.Element : Kind.View;
            }
            if (args.All(k => k == Kind.Plain)) return Kind.Plain;
            if (mode == ViewMode.Projected && ProjectionSink(m, site, call, args)) return Kind.Plain;
            if (mode == ViewMode.Projected && site.OpCode.Code == Code.Callvirt &&
                call is MethodDefinition { Name: "Invoke", ReturnType.MetadataType: MetadataType.Void,
                    DeclaringType.BaseType.FullName: "System.MulticastDelegate" } invoke && args[0] == Kind.Plain)
            {
                foreach (var handler in DelegateTargets(m, site, invoke))
                    Pass(m, site, handler, handler.HasThis ? args : args[1..]);
                return Kind.Plain;
            }
            if (site.OpCode.Code != Code.Call && !(mode != ViewMode.Borrow && site.OpCode.Code == Code.Callvirt &&
                call is MethodDefinition { IsVirtual: false }) || profile.RedirectCalls.ContainsKey(call.GetElementMethod().FullName))
                throw Reject(m, site, "indirect or redirected call");
            if (mode == ViewMode.Projected && call is GenericInstanceMethod forward && Rewriter.ReadForwarder(forward))
            {
                projectedAccesses!.Add(site);
                return Kind.Element;
            }
            if (mode == ViewMode.Projected && call is { Name: "ReverseEndianness", HasThis: false,
                    DeclaringType.FullName: "System.Buffers.Binary.BinaryPrimitives",
                    ReturnType.MetadataType: MetadataType.Void } && call.DeclaringType.Scope is AssemblyNameReference &&
                call.Parameters is [{ ParameterType: GenericInstanceType { ElementType.FullName: ReadName } source },
                    { ParameterType: GenericInstanceType { ElementType.FullName: SpanName } dest }] &&
                source.GenericArguments[0].MetadataType is MetadataType.UInt16 or MetadataType.Int32 or MetadataType.UInt32 &&
                source.GenericArguments[0].MetadataType == dest.GenericArguments[0].MetadataType)
                return Kind.Plain;
            if (SpanCall(m, call, args) is { } result)
            {
                if (mode == ViewMode.ReadOnlyGroup && (call.Name is "Fill" or "Clear" ||
                    call.Name is "CopyTo" or "TryCopyTo" && args[1] == Kind.View))
                    throw Reject(m, site, "write through grouped span");
                if (result == Kind.Element) projectedAccesses?.Add(site);
                return result;
            }
            if (mode == ViewMode.ReadOnlyGroup && args is [Kind.Element, Kind.Plain] &&
                call is GenericInstanceMethod { Name: "InlineArrayAsSpan" or "InlineArrayAsReadOnlySpan",
                    DeclaringType.Name: "<PrivateImplementationDetails>" } view && CompilerView(view))
                return Kind.View;
            if (mode == ViewMode.ReadOnlyGroup && args is [Kind.Element] or [Kind.Element, Kind.Plain] &&
                call is GenericInstanceMethod { DeclaringType.Name: "<PrivateImplementationDetails>",
                    Name: "InlineArrayElementRef" or "InlineArrayFirstElementRef" or "InlineArrayElementRefReadOnly" or
                        "InlineArrayFirstElementRefReadOnly", ElementMethod: MethodDefinition { IsStatic: true },
                    GenericArguments: [TypeDefinition group, var element] } &&
                group.CustomAttributes.Any(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.InlineArrayAttribute") &&
                group.Fields.Single(f => !f.IsStatic).FieldType.FullName == element.FullName)
                return Kind.Element;
            if (mode == ViewMode.ReadOnlyGroup && args.Contains(Kind.Element))
                throw Reject(m, site, "group element passed by reference");
            if (call.GetElementMethod() is not MethodDefinition callee || callee.Module != m.Module || !callee.HasBody ||
                callee.IsVirtual || callee.IsConstructor || callee.DeclaringType.HasGenericParameters ||
                callee.HasGenericParameters && (call is not GenericInstanceMethod generic ||
                    generic.GenericArguments.Count != callee.GenericParameters.Count ||
                    !generic.GenericArguments.All(t => PlainValue(t))))
                throw Reject(m, site, "unknown consumer");

            return Pass(m, site, callee, args);
        }

        // For a private delegate follow every construction, never guess the
        // implementation from the Invoke signature. Reject open dispatch.
        MethodDefinition[] DelegateTargets(MethodDefinition m, Instruction site, MethodDefinition invoke)
        {
            var type = invoke.DeclaringType;
            if (delegates.TryGetValue(type, out var known)) return known;
            if (type.Module != m.Module || type.HasGenericParameters || !(type.IsNotPublic || type.IsNestedPrivate))
                throw Reject(m, site, "open delegate");
            var handlers = new HashSet<MethodDefinition>();
            foreach (var caller in m.Module.GetTypes().SelectMany(t => t.Methods).Where(t => t.HasBody))
            foreach (var i in caller.Body.Instructions)
            {
                if (i.Operand is not MethodReference reference || reference.DeclaringType != type ||
                    reference.Name != ".ctor") continue;
                if (i.OpCode.Code != Code.Newobj || HasOtherEntry(caller.Body, i) ||
                    i.Previous is not { OpCode.Code: Code.Ldftn, Operand: MethodDefinition target } ||
                    !target.HasBody || target.IsVirtual || target.HasGenericParameters || target.DeclaringType.HasGenericParameters ||
                    target.ReturnType.MetadataType != MetadataType.Void ||
                    !target.Parameters.Select(p => p.ParameterType.FullName)
                        .SequenceEqual(invoke.Parameters.Select(p => p.ParameterType.FullName)))
                    throw Reject(m, site, "unknown delegate construction in " + caller);
                handlers.Add(target);
            }
            if (handlers.Count == 0) throw Reject(m, site, "no delegate targets");
            return delegates[type] = handlers.ToArray();
        }

        Kind Pass(MethodDefinition m, Instruction site, MethodDefinition callee, Kind[] args)
        {
            if (!inputs.TryGetValue(callee, out var existing))
            {
                inputs.Add(callee, existing = new Kind[args.Length]);
                paths.Add(callee, paths[m] + " -> " + callee.FullName);
            }
            for (int n = 0; n < args.Length; n++)
            {
                var k = args[n];
                if (k == Kind.Plain) continue;
                int position = n - (callee.HasThis ? 1 : 0);
                var type = position < 0 ? null : callee.Parameters[position].ParameterType;
                bool legal = k switch
                {
                    Kind.View => type != null && Span(type),
                    Kind.Element => type is ByReferenceType r && PlainValue(r.ElementType) ||
                        position < 0 && PlainValue(callee.DeclaringType),
                    _ => false
                };
                if (!legal) throw Reject(m, site, "unsupported borrowed argument " + n);
                if (existing[n] != Kind.Plain) continue;
                existing[n] = k;
                Schedule(callee);
            }
            if (!consumers.TryGetValue(callee, out var callers)) consumers.Add(callee, callers = []);
            callers.Add(m);
            return results.GetValueOrDefault(callee);
        }

        void Analyze(MethodDefinition m)
        {
            var body = m.Body;
            var code = body.Instructions;
            if (body.HasExceptionHandlers && (mode != ViewMode.Projected ||
                    body.ExceptionHandlers.Any(h => h.HandlerType is not (ExceptionHandlerType.Finally or ExceptionHandlerType.Catch))) ||
                m.CallingConvention == MethodCallingConvention.VarArg)
                throw Reject(m, code[0], "unsupported control flow or calling convention");
            var args = inputs[m];
            var locals = new Kind[body.Variables.Count];
            var uses = code.Where(i => Local(i) >= 0 && !i.OpCode.Name.StartsWith("stloc", StringComparison.Ordinal)).ToLookup(Local);
            var states = new Dictionary<Instruction, Kind[]>();
            var work = new Queue<Instruction>();
            bool Merge(ref Kind old, Kind incoming, Instruction i)
            {
                if (incoming == Kind.Plain || incoming == old) return false;
                if (old != Kind.Plain) throw Reject(m, i, "incompatible aliases");
                old = incoming;
                return true;
            }
            void Visit(Instruction i, List<Kind> stack)
            {
                if (states.TryGetValue(i, out var prior))
                {
                    if (prior.Length != stack.Count) throw Reject(m, i, "inconsistent evaluation stack");
                    bool changed = false;
                    for (int n = 0; n < prior.Length; n++) changed |= Merge(ref prior[n], stack[n], i);
                    if (!changed) return;
                }
                else states.Add(i, stack.ToArray());
                work.Enqueue(i);
            }
            Kind Address(Kind k, Instruction i) => k switch
            {
                Kind.Plain => Kind.Plain,
                Kind.View => Kind.Slot,
                _ => throw Reject(m, i, "address of a borrowed reference")
            };

            Visit(code[0], []);
            // A catch starts with its exception on the stack. The same
            // conservative local-slot analysis covers normal and exceptional edges.
            foreach (var h in body.ExceptionHandlers)
                Visit(h.HandlerStart, h.HandlerType == ExceptionHandlerType.Catch ? [Kind.Plain] : []);
            while (work.TryDequeue(out var i))
            {
                var stack = new List<Kind>(states[i]);
                Kind Pop()
                {
                    if (stack.Count == 0) throw Reject(m, i, "stack underflow");
                    var value = stack[^1];
                    stack.RemoveAt(stack.Count - 1);
                    return value;
                }
                var op = i.OpCode.Code;
                switch (op)
                {
                    case Code.Endfinally when mode == ViewMode.Projected:
                    case Code.Rethrow when mode == ViewMode.Projected:
                        if (stack.Count != 0) throw Reject(m, i, "invalid exception handler stack");
                        continue;
                    case Code.Leave or Code.Leave_S when mode == ViewMode.Projected:
                        stack.Clear();
                        break;
                    case Code.Tail or Code.Calli or Code.Jmp or Code.Arglist:
                        throw Reject(m, i, "unsupported instruction");
                    case Code.Ret:
                        if (stack.Count != (CilStack.Unmodified(m.ReturnType).MetadataType == MetadataType.Void ? 0 : 1))
                            throw Reject(m, i, "invalid return stack");
                        if (stack.Count == 0 || stack[0] == Kind.Plain) continue;
                        var returnType = CilStack.Unmodified(m.ReturnType);
                        if (sources.ContainsKey(m) ||
                            !(stack[0] == Kind.Element && returnType.IsByReference || stack[0] == Kind.View && Span(returnType)))
                            throw Reject(m, i, "returned alias");
                        if (results.TryAdd(m, stack[0]))
                            foreach (var caller in consumers[m]) Schedule(caller);
                        continue;
                    case Code.Throw:
                        if (Pop() != Kind.Plain) throw Reject(m, i, "thrown alias");
                        continue;
                    case Code.Dup: stack.Add(stack[^1]); break;
                    case Code.Pop: Pop(); break;
                    case >= Code.Ldarg_0 and <= Code.Ldarg_3:
                        stack.Add(args[op - Code.Ldarg_0]); break;
                    case Code.Ldarg or Code.Ldarg_S or Code.Ldarga or Code.Ldarga_S:
                        var arg = ((ParameterDefinition)i.Operand).Index + (m.HasThis ? 1 : 0);
                        stack.Add(op is Code.Ldarga or Code.Ldarga_S ? Address(args[arg], i) : args[arg]);
                        break;
                    case >= Code.Ldloc_0 and <= Code.Ldloc_3 or Code.Ldloc or Code.Ldloc_S:
                        stack.Add(locals[Local(i)]); break;
                    case Code.Ldloca or Code.Ldloca_S:
                        stack.Add(Address(locals[Local(i)], i)); break;
                    case >= Code.Stloc_0 and <= Code.Stloc_3 or Code.Stloc or Code.Stloc_S:
                        int slot = Local(i);
                        var value = Pop();
                        var type = body.Variables[slot].VariableType;
                        if (value == Kind.View && !Span(type) || value == Kind.Element && type is not ByReferenceType ||
                            value == Kind.Slot)
                            throw Reject(m, i, "unsupported alias local");
                        // Slots are conservative over the entire method. A new
                        // alias revisits earlier reads, even across loop edges.
                        if (Merge(ref locals[slot], value, i))
                            foreach (var read in uses[slot])
                                if (states.ContainsKey(read)) work.Enqueue(read);
                        break;
                    case Code.Call or Code.Callvirt or Code.Newobj:
                        var call = (MethodReference)i.Operand;
                        if (call.CallingConvention == MethodCallingConvention.VarArg) throw Reject(m, i, "varargs");
                        var actuals = new Kind[call.Parameters.Count + (call.HasThis && op != Code.Newobj ? 1 : 0)];
                        for (int n = actuals.Length - 1; n >= 0; n--) actuals[n] = Pop();
                        var result = Invoke(m, i, call, actuals);
                        if (op == Code.Newobj || CilStack.Unmodified(call.ReturnType).MetadataType != MetadataType.Void) stack.Add(result);
                        break;
                    case Code.Ldflda:
                        var receiver = Pop();
                        if (receiver is not (Kind.Plain or Kind.Element)) throw Reject(m, i, "span field address");
                        stack.Add(receiver);
                        break;
                    case Code.Ldobj or Code.Ldfld or >= Code.Ldind_I1 and <= Code.Ldind_R8:
                        var loaded = Pop();
                        if (loaded == Kind.Slot && op == Code.Ldobj && Span((TypeReference)i.Operand))
                            stack.Add(Kind.View);
                        else if (loaded is Kind.Plain or Kind.Element) stack.Add(Kind.Plain);
                        else throw Reject(m, i, "unsupported indirect read");
                        break;
                    case Code.Stobj or Code.Stfld or Code.Stind_I or >= Code.Stind_Ref and <= Code.Stind_R8:
                        if (Pop() != Kind.Plain || Pop() is not (Kind.Plain or Kind.Element) ||
                            mode == ViewMode.ReadOnlyGroup && states[i][^2] == Kind.Element)
                            throw Reject(m, i, "stored alias");
                        break;
                    case Code.Initobj:
                        // Zeroing a span slot cannot publish its old value.
                        // Keep tracking aliases taken before the reset.
                        var initialized = Pop();
                        if (initialized == Kind.View || initialized == Kind.Element && mode == ViewMode.ReadOnlyGroup)
                            throw Reject(m, i, "invalid initobj receiver");
                        break;
                    default:
                        int pop = CilStack.PopCount(i);
                        if (pop < 0 || i.OpCode.StackBehaviourPush is StackBehaviour.Varpush or StackBehaviour.Push1_push1)
                            throw Reject(m, i, "unknown stack effect");
                        for (int n = 0; n < pop; n++)
                            if (Pop() != Kind.Plain) throw Reject(m, i, "alias consumed by " + i.OpCode.Name);
                        if (i.OpCode.StackBehaviourPush != StackBehaviour.Push0) stack.Add(Kind.Plain);
                        break;
                }

                if (i.Operand is Instruction branch) Visit(branch, stack);
                if (i.Operand is Instruction[] labels)
                    foreach (var label in labels) Visit(label, stack);
                if (i.OpCode.FlowControl is not (FlowControl.Branch or FlowControl.Return or FlowControl.Throw) && i.Next != null)
                    Visit(i.Next, stack);
            }
            if (sources.TryGetValue(m, out var roots))
                foreach (var site in roots)
                    if (!states.ContainsKey(site)) throw Reject(m, site, "unreachable borrow");
        }
    }
}
