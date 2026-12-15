using System;
using System.Reflection;
using System.Reflection.Emit;

// Independent CLR 2 consumer. Build the same caller for private codec buffers
// and the public vertex type, without modifying the DLL under test.
class CheckSpanReturns
{
    static void Move()
    {
        for (int i = 0; i < 1024; ++i) GC.KeepAlive(new byte[1024]);
        GC.Collect();
    }

    static void Verify(MethodInfo method, FieldInfo[] fields, MethodInfo item, bool scalar)
    {
        Type owner = scalar ? typeof(byte) : method.DeclaringType;
        Type element = method.ReturnType.GetElementType();
        if (!method.ReturnType.IsByRef || element == null || !method.GetParameters()[method.GetParameters().Length - 1].IsOut)
            throw new Exception("byref contract " + method);
        bool read = method.Name == "AsReadOnlySpan";
        if ((Array.IndexOf(method.ReturnParameter.GetRequiredCustomModifiers(),
                typeof(System.Runtime.InteropServices.InAttribute)) >= 0) != read)
            throw new Exception("readonly metadata " + method);
        var invoke = new DynamicMethod("VerifyView", typeof(bool), Type.EmptyTypes, typeof(CheckSpanReturns).Module, true);
        var il = invoke.GetILGenerator();
        var storage = il.DeclareLocal(owner.MakeArrayType());
        var length = il.DeclareLocal(typeof(int));
        var first = il.DeclareLocal(method.ReturnType);
        var failure = il.DefineLabel();
        int n = scalar ? 7 : fields.Length;
        il.Emit(OpCodes.Ldc_I4, scalar ? n + 2 : 2);
        il.Emit(OpCodes.Newarr, owner);
        il.Emit(OpCodes.Stloc, storage);
        il.Emit(OpCodes.Ldloc, storage);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ldelema, owner);
        if (scalar) il.Emit(OpCodes.Ldc_I4, n);
        il.Emit(OpCodes.Ldloca, length);
        il.Emit(OpCodes.Call, method);
        il.Emit(OpCodes.Stloc, first);
        il.Emit(OpCodes.Call, typeof(CheckSpanReturns).GetMethod("Move", BindingFlags.Static | BindingFlags.NonPublic));
        il.Emit(OpCodes.Ldloc, length);
        il.Emit(OpCodes.Ldc_I4, n);
        il.Emit(OpCodes.Bne_Un, failure);
        for (int index = 0; index < n; index++)
        {
            il.Emit(OpCodes.Ldloc, first);
            il.Emit(OpCodes.Ldloc, length);
            il.Emit(OpCodes.Ldc_I4, index);
            il.Emit(OpCodes.Call, item.MakeGenericMethod(element));
            il.Emit(OpCodes.Ldloc, storage);
            il.Emit(OpCodes.Ldc_I4, scalar ? index + 1 : 1);
            il.Emit(OpCodes.Ldelema, owner);
            if (!scalar) il.Emit(OpCodes.Ldflda, fields[index]);
            il.Emit(OpCodes.Ceq);
            il.Emit(OpCodes.Brfalse, failure);
        }
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);
        il.MarkLabel(failure);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        if (!((Run)invoke.CreateDelegate(typeof(Run)))()) throw new Exception("address mismatch " + method);
    }

    delegate bool Run();
    public static void Main(string[] args)
    {
        if (Environment.Version.Major != 2) throw new Exception("Expected CLR 2");
        Assembly core = Assembly.LoadFrom(args[0]);
        var item = Assembly.Load("Legacy").GetType("ILBackport.NativeBytes", true).GetMethod("ViewItem");
        int views = 0, scalar = 0, slots = 0;
        foreach (var type in core.GetTypes())
        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance |
            BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
        {
            if (!method.ReturnType.IsByRef || (method.Name != "AsSpan" && method.Name != "AsReadOnlySpan")) continue;
            if (method.IsGenericMethodDefinition)
            {
                Verify(method.MakeGenericMethod(typeof(byte)), null, item, true);
                scalar++;
            }
            else
            {
                var fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                Array.Sort(fields, (a,b) => a.MetadataToken.CompareTo(b.MetadataToken));
                Verify(method, fields, item, false);
                views++;
                slots += fields.Length;
            }
        }
        if (views != 56 || scalar != 1) throw new Exception("Expected 56 inline views and one generic return");
        Console.WriteLine("PASS CLR " + Environment.Version + " x" + (IntPtr.Size * 8) +
            " GC-tracked inline returns " + views + ", addresses " + slots + ", generic " + scalar);
    }
}
