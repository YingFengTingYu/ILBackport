using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Runtime.InteropServices;

public static class PhoneCalls
{
    static bool StackBytes(int n)
    {
        Span<byte> data = stackalloc byte[n];
        if (n == 0) return data.IsEmpty;
        data[n - 1] = 123;
        return data.Length == n && data[n - 1] == 123;
    }
    static bool IntegerViews()
    {
        int[] input = { 9, -1, -2, 10 };
        Span<int> part = input.AsSpan(1, 2);
        var write = MemoryMarshal.Cast<int, uint>(part);
        var read = MemoryMarshal.Cast<int, uint>((ReadOnlySpan<int>)part);
        if (read.Length != 2 || read[0] != uint.MaxValue) return false;
        write[1] = 0x80ffff00;
        GC.Collect();
        if (input[2] != unchecked((int)0x80ffff00) || read[1] != 0x80ffff00 || input[3] != 10) return false;
        try { write[2] = 1; return false; } catch (IndexOutOfRangeException) { }
        return MemoryMarshal.Cast<uint, int>(write) == part &&
            MemoryMarshal.Cast<byte, sbyte>(new byte[] { 255 })[0] == -1 &&
            MemoryMarshal.Cast<short, ushort>(new short[] { -1 })[0] == 65535 &&
            MemoryMarshal.Cast<long, ulong>(new long[] { -1 })[0] == ulong.MaxValue &&
            MemoryMarshal.Cast<int, uint>(default(ReadOnlySpan<int>)).IsEmpty;
    }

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
        if (!StackBytes(0) || !StackBytes(17)) return 10;
        if (!IntegerViews()) return 11;
        if (Math.DivRem(-7, 3, out int rem) != -2 || rem != -1) return 12;
        if (FormattableString.Invariant($"id={rem}") != "id=-1") return 13;
        if (Rune.ToUpperInvariant(new Rune('a')).Value != 'A') return 14;
        if (!int.TryParse("x34".AsSpan(1), out int number) || number != 34) return 15;
        return 0;
    }
}
