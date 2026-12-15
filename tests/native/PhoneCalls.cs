using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

public static class PhoneCalls
{
    public static int Main()
    {
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsIOS()) return 1;
        var list = new List<int>(1) { 5 };
        var reader = list.GetEnumerator();
        if (list.EnsureCapacity(9) != 9 || list.EnsureCapacity(2) != 9 ||
            !reader.MoveNext() || reader.Current != 5 || reader.MoveNext()) return 2;
        try { list.EnsureCapacity(-1); return 3; } catch (ArgumentOutOfRangeException) { }
        list.Add(2);
        list.Add(8);
        reader = list.GetEnumerator();
        list.Sort((a, b) => b.CompareTo(a));
        try { reader.MoveNext(); return 4; } catch (InvalidOperationException) { }
        try { list.Sort((Comparison<int>)null); return 5; } catch (ArgumentNullException) { }
        var filtered = Array.FindAll(list.ToArray(), x => x > 3);
        if (filtered.Length != 2 || filtered[0] != 8 || filtered[1] != 5) return 6;
        var labels = new List<string> { "a", null, "字" };
        ReadOnlySpan<char> text = string.Join('|', labels);
        if (text.ToString() != "a||字") return 7;
        var dest = new byte[8];
        if (Encoding.UTF8.GetBytes(text.Slice(1), new Span<byte>(dest, 2, 5)) != 5 ||
            dest[1] != 0 || dest[2] != 124 || dest[4] != 0xe5 || dest[6] != 0x97 || dest[7] != 0) return 8;
        try { Encoding.UTF8.GetBytes(text, new Span<byte>(dest, 1, 3)); return 9; } catch (ArgumentException) { }
        Trace.TraceWarning("phone warning");
        Trace.TraceError("phone error");
        return 0;
    }
}
