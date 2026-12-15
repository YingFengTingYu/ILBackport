using System;
using System.Reflection;
class InlineHost
{
    static T[][] Slots<T>()
    {
        var lib = Assembly.Load("Legacy").GetType("ILBackport.Library");
        var cell = lib.GetNestedType("BuffersForInline`1", BindingFlags.NonPublic).MakeGenericType(typeof(T));
        var pool = cell.GetField("Pool", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        return (T[][])pool.GetType().GetField("slots", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pool);
    }

    static int Main(string[] args)
    {
        if (Environment.Version.Major != 2 || LocalViews.ValueCopy() != 913 || LocalViews.Run(-1) != 77) return 1;
        var slots = args[0] == "safe" ? Slots<byte>() : null;
        if (slots != null && slots[2] != null) return 2;
        if (LocalViews.Run(9) != 1) return 3;
        byte[] first = slots == null ? null : slots[2];
        if (slots != null && (first == null || first[0] != 0 || first[1] != 0)) return 4;
        if (LocalViews.Run(9) != 1 || slots != null && first != slots[2]) return 5;
        if (LocalViews.Run(1) != 25 || LocalViews.Run(2) != 35) return 6;
        if (slots != null) slots[2] = null;
        try { LocalViews.Run(3); return 7; }
        catch (IndexOutOfRangeException) { }
        if (slots != null && (slots[2] == null || slots[2][1] != 0)) return 8;
        if (LocalViews.Literals(1) != 30 || LocalViews.Loop(1000) != 507500) return 9;
        var ints = slots == null ? null : Slots<int>();
        var previous = ints == null ? null : ints[2];
        if (ints != null && previous == null) return 10;
        try { LocalViews.Loop(-1); return 11; }
        catch (ArgumentException) { }
        if (ints != null && (ints[2] != previous || previous[0] != 0 || previous[1] != 0)) return 12;
        Console.WriteLine("PASS {0} CLR {1}, {2} bit, value copy, GC, nested lifetimes, loop, writer, early return and exception", args[0], Environment.Version, 8 * IntPtr.Size);
        return 0;
    }
}
