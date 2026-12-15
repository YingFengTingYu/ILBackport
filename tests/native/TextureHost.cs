using System;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;

static class TextureHost
{
    delegate Array Decode(byte[] source, bool flag);

    // Bind the real internal entry point. Reflection cannot box a span.
    static Decode Bind(MethodInfo method, Type element)
    {
        var args = method.GetParameters();
        var call = new DynamicMethod("InvokeTexture", typeof(Array), new[] { typeof(byte[]), typeof(bool) }, method.Module, true);
        var il = call.GetILGenerator();
        var pixels = il.DeclareLocal(element.MakeArrayType());
        il.Emit(OpCodes.Ldc_I4, 16);
        il.Emit(OpCodes.Newarr, element);
        il.Emit(OpCodes.Stloc, pixels);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Newobj, args[0].ParameterType.GetConstructor(new[] { typeof(byte[]) }));
        for (int i = 1; i < args.Length - 1; i++)
            if (args[i].ParameterType == typeof(int)) il.Emit(OpCodes.Ldc_I4_4);
            else if (args[i].ParameterType == typeof(bool)) il.Emit(OpCodes.Ldarg_1);
            else throw new NotSupportedException(method.Name);
        il.Emit(OpCodes.Ldloc, pixels);
        il.Emit(OpCodes.Newobj, args[args.Length - 1].ParameterType.GetConstructor(new[] { pixels.LocalType }));
        il.Emit(OpCodes.Call, method);
        il.Emit(OpCodes.Ldloc, pixels);
        il.Emit(OpCodes.Ret);
        return (Decode)call.CreateDelegate(typeof(Decode));
    }
    static int Main(string[] args)
    {
        try
        {
            var core = Assembly.LoadFrom(args[0]);
            Console.WriteLine("CLR {0} {1} bit, loaded {2} types", Environment.Version, 8 * IntPtr.Size, core.GetTypes().Length);
            var pixel = core.GetType("WindEngine.Textures.Pixels.Rgba8", true);
            var channels = new[] { pixel.GetField("Red"), pixel.GetField("Green"), pixel.GetField("Blue"), pixel.GetField("Alpha") };
            var block = new byte[16];
            using (var stream = File.Create(args[1]))
            foreach (var entry in new[] { "Decoding.AstcDecoder:DecodeBlock", "Decoding.BptcDecoder:DecodeBc6HBlock",
                "Decoding.BptcDecoder:DecodeBc7Block", "Decoding.EtcDecoder:DecodeEtc2",
                "Basis.Uastc.UastcBlock:DecodeBlock", "Basis.Uastc.UastcBlock:TranscodeBlockToBc7" })
            {
                string[] names = entry.Split(':');
                var method = core.GetType("WindEngine.Textures." + names[0], true)
                    .GetMethod(names[1], BindingFlags.Static | BindingFlags.NonPublic);
                bool bytes = names[1] == "TranscodeBlockToBc7";
                var decode = Bind(method, bytes ? typeof(byte) : pixel);
                int success = 0;
                uint state = 42;
                for (int i = 0; i < 512; ++i)
                {
                    for (int j = 0; j < block.Length; ++j)
                    {
                        state = unchecked(state * 1664525u + 1013904223u);
                        block[j] = (byte)(state >> 24);
                    }
                    if ((i & 127) == 0) GC.Collect();
                    Array output;
                    try { output = decode(block, (i & 1) != 0); }
                    catch (InvalidDataException) { stream.WriteByte(0); continue; }
                    stream.WriteByte(1);
                    success++;
                    if (bytes) stream.Write((byte[])output, 0, output.Length);
                    else foreach (var value in output)
                        foreach (var field in channels) stream.WriteByte((byte)field.GetValue(value));
                }
                Console.WriteLine("{0} returned {1}/512", entry, success);
                if (success < 128) throw new Exception("Too few results");
            }
            return Environment.Version.Major == int.Parse(args[2]) ? 0 : 2;
        }
        catch (ReflectionTypeLoadException e)
        {
            int shown = 0;
            foreach (var error in e.LoaderExceptions) if (shown++ < 8) Console.WriteLine(error);
            return 1;
        }
        catch (Exception e) { Console.WriteLine(e); return 1; }
    }
}
