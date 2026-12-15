using Mono.Cecil;
using Mono.Cecil.Cil;

sealed partial class Rewriter
{
    MethodDefinition? flushBuffers;

    // A regular Flush() cannot provide the durability requested by Flush(true).
    // Emit a real, verifiable import only under the desktop interop policy.
    bool LowerFlush(MethodBody body, Instruction call)
    {
        if (!target.DesktopInterop || !profile.NativeImports.Contains("kernel32.dll!FlushFileBuffers") ||
            call.OpCode.Code is not (Code.Call or Code.Callvirt) ||
            call.Previous?.OpCode.OpCodeType == OpCodeType.Prefix) return false;

        if (flushBuffers == null)
        {
            var bridge = new TypeDefinition("", "<ILBackportFileIO>",
                TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed, module.TypeSystem.Object);
            if (module.GetType(bridge.FullName) != null) throw new InvalidDataException(bridge.FullName);
            module.Types.Add(bridge);
            var kernel = module.ModuleReferences.FirstOrDefault(r => r.Name == "kernel32.dll");
            if (kernel == null) module.ModuleReferences.Add(kernel = new ModuleReference("kernel32.dll"));
            flushBuffers = new MethodDefinition("FlushFileBuffers",
                MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.PInvokeImpl, module.TypeSystem.Int32)
            {
                ImplAttributes = MethodImplAttributes.PreserveSig,
                PInvokeInfo = new PInvokeInfo(PInvokeAttributes.CallConvStdCall | PInvokeAttributes.SupportsLastError |
                    PInvokeAttributes.NoMangle, "FlushFileBuffers", kernel)
            };
            flushBuffers.Parameters.Add(new ParameterDefinition(module.TypeSystem.IntPtr));
            bridge.Methods.Add(flushBuffers);
        }

        var ctor = library.Module.GetType("ILBackport.FlushHandle").Methods.Single(m => m.IsConstructor);
        var helper = library.Methods.Single(m => m.Name == "FlushFile");
        var il = body.GetILProcessor();
        call.OpCode = OpCodes.Ldnull;
        call.Operand = null;
        var address = Instruction.Create(OpCodes.Ldftn, flushBuffers);
        var create = Instruction.Create(OpCodes.Newobj, module.ImportReference(ctor));
        il.InsertAfter(call, address);
        il.InsertAfter(address, create);
        il.InsertAfter(create, Instruction.Create(OpCodes.Call, module.ImportReference(helper)));
        return true;
    }
}
