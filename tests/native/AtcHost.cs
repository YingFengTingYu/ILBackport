using System;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;

class AtcHost
{
    delegate Array Decode(byte[] source);

    // Spans cannot be boxed for MethodInfo.Invoke. Build only a typed caller
    // in the test host, without rewriting the decoder or changing its visibility.
    static Decode Bind(Assembly core, Type pixel)
    {
        var method = core.GetType("WindEngine.Textures.Decoding.AtcDecoder", true)
            .GetMethod("DecodeColor", BindingFlags.Static | BindingFlags.NonPublic);
        var args = method.GetParameters();
        var call = new DynamicMethod("InvokeAtc", typeof(Array), new[] { typeof(byte[]) }, method.Module, true);
        var il = call.GetILGenerator();
        var pixels = il.DeclareLocal(pixel.MakeArrayType());
        il.Emit(OpCodes.Ldc_I4, 16);
        il.Emit(OpCodes.Newarr, pixel);
        il.Emit(OpCodes.Stloc, pixels);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Newobj, args[0].ParameterType.GetConstructor(new[] { typeof(byte[]) }));
        il.Emit(OpCodes.Ldloc, pixels);
        il.Emit(OpCodes.Newobj, args[1].ParameterType.GetConstructor(new[] { pixels.LocalType }));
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
            var pixel = core.GetType("WindEngine.Textures.Pixels.Rgba8", true);
            var decode = Bind(core, pixel);
            var channels = new[] { pixel.GetField("Red"), pixel.GetField("Green"), pixel.GetField("Blue"), pixel.GetField("Alpha") };
            var block = new byte[8];
            uint state = 42;
            using (var stream = File.Create(args[1]))
            {
                for (int i = 0; i < 256; ++i)
                {
                    for (int j = 0; j < block.Length; ++j)
                    {
                        state = unchecked(state * 1664525u + 1013904223u);
                        block[j] = (byte)(state >> 24);
                    }
                    block[1] = (byte)((block[1] & 127) | ((i & 1) << 7));
                    block[4] = 0xe4; // use every palette entry in both modes
                    if ((i & 63) == 0) GC.Collect();
                    foreach (var value in decode(block))
                        foreach (var field in channels) stream.WriteByte((byte)field.GetValue(value));
                }
            }
            Console.WriteLine("CLR {0} {1} bit, 256 blocks, {2}", Environment.Version, 8 * IntPtr.Size, core.Location);
            return Environment.Version.Major == int.Parse(args[2]) ? 0 : 2;
        }
        catch (Exception e) { Console.WriteLine(e); return 1; }
    }
}
