using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

public static class Probe
{
    [InlineArray(4)]
    private struct Block
    {
        private int first;
        [UnscopedRef] public Span<int> Edit() => this;
        [UnscopedRef] public readonly ReadOnlySpan<int> Inspect() => this;
    }

#if ACCEPT || UNSTABLE || RETURN
    private struct Packet { internal Block Values; }
#endif
#if ACCEPT
    private sealed class Holder { internal Packet Packet; }
    private struct Result { internal int Value { get; init; } }
#endif
    private static Span<int> Slice(Span<int> view) => view.Slice(1, 2);
    private static ref T Cell<T>(Span<T> view, int index) => ref view[index];
    private static ref int First(Span<int> view) => ref Cell(Slice(view), 0);

#if ACCEPT
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Change(ref int value)
    {
        for (int i = 0; i < 128; ++i) GC.KeepAlive(new byte[2048]);
        GC.Collect();
        value += 7;
    }

    private static void Step(Span<int> view, int count)
    {
        if (count == 0) Change(ref First(view));
        else Relay(view, count - 1);
    }

    private static void Relay(Span<int> view, int count) => Step(view, count);

    private static int Apply(ref Packet packet, bool early)
    {
        var view = packet.Values.Edit();
        var read = packet.Values.Inspect();
        view[1] = 10;
        if (early) return read[1];
        for (int i = 0; i < 3; ++i) Step(view, i);
        return read[1];
    }

    private static Result Stack(bool flag)
    {
        Block block = default;
        Span<int> view = block;
        view[1] = 2;
        var copy = block;
        var chosen = flag ? view : copy.Edit();
        Change(ref First(chosen));
        return flag || chosen.Length == 4
            ? new Result { Value = view[1] * 10 + copy.Inspect()[1] }
            : default;
    }

    public static int Main(string[] args)
    {
        var holder = new Holder();
        if (Environment.Version.Major != int.Parse(args[0])) return 1;
        if (Apply(ref holder.Packet, true) != 10 || Apply(ref holder.Packet, false) != 31) return 2;
        GC.Collect();
        if (holder.Packet.Values[1] != 31 || Stack(true).Value != 92 || Stack(false).Value != 29) return 3;
        Console.WriteLine("PASS heap=31 stack=92/29 CLR=" + Environment.Version.ToString() + " bytes=" + IntPtr.Size.ToString());
        return 0;
    }
#elif RETURN
    private static ref int Escape(ref Packet packet) => ref First(packet.Values.Edit());
#elif UNSTABLE
    private static int Rebind(ref Packet packet, ref Packet other)
    {
        var first = packet.Values.Edit();
        packet = ref other;
        return first[0] + packet.Values.Inspect()[0];
    }
#else
    public delegate void Sink(Span<int> view);
    public static IntPtr Lost;
    private ref struct Slot { public Span<int> Value; }
    private static void Store(ref Slot slot, Span<int> view) => slot.Value = view;
    private static void Forward(Sink sink, Span<int> view) => sink(Slice(view));
    private static void Later(Span<int> view)
    {
        try { view[0] = 5; }
        finally { GC.Collect(); }
    }

    public static unsafe void Bad(Sink sink, bool condition)
    {
        Block block = default;
#if LOOP
        scoped Span<int> current = new int[4];
        for (int i = 0; i < 2; i++)
        {
            sink(current);
            current = block.Edit();
        }
#elif POINTER
        Lost = (IntPtr)Unsafe.AsPointer(ref First(block.Edit()));
#elif FIELD
        scoped Slot slot = default;
        Store(ref slot, block.Edit());
#elif RESET
        var value = block.Edit();
        var alias = value;
        value = default;
        if (value.Length == 0) sink(alias);
#elif BRANCH
        Span<int> other = new int[4];
        Forward(sink, condition ? other : block.Edit());
#elif HANDLER
        Later(block.Edit());
#else
#error Missing fixture
#endif
    }
#endif
}
