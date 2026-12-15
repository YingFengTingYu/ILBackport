using System;
using WindEngine.Graphics.Geometry;

public static class InlineClient
{
#if ESCAPE
    public static Span<TriVertex> Escape(ref TriangleVertices owner) => owner.AsSpan();
#elif LOCAL_ESCAPE
    // Unsafe defeats the source compiler's lifetime checks. The converter
    // must still refuse a view of a departing stack frame.
    public static Span<TriVertex> Escape()
    {
        TriangleVertices local = default;
        return System.Runtime.CompilerServices.Unsafe.AsRef(in local).AsSpan();
    }
#elif CAPTURE
    static void Unknown(Span<TriVertex> value) { GC.KeepAlive(value.Length); }
    public static void Invoke(ref TriangleVertices owner) => Unknown(owner.AsSpan());
#else
    sealed class Holder { public TriangleVertices Vertices; }
    static Span<TriVertex> Borrow(Holder holder) => holder.Vertices.AsSpan();
    static Span<TriVertex> BorrowAt(TriangleVertices[] data, int index) => data[index].AsSpan();
    static ReadOnlySpan<TriVertex> Read(ref TriangleVertices vertices) => vertices.AsReadOnlySpan();
    static ReadOnlySpan<TriVertex> Forward(ref TriangleVertices vertices) => Read(ref vertices);
    static void MoveHeap()
    {
        for (int i = 0; i < 200; i++) GC.KeepAlive(new byte[4096]);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
    static float Direct(ref TriangleVertices vertices, int index) => vertices.AsReadOnlySpan()[index].X;
    public static int Main(string[] args)
    {
        try
        {
            if (Environment.Version.Major != int.Parse(args[0])) throw new Exception("runtime");
            var holder = new Holder();
            var first = holder.Vertices.AsSpan();
            var read = holder.Vertices.AsReadOnlySpan();
            if (first.Length != 3 || read.Length != 3 || read.IsEmpty) throw new Exception("length");
            for (int i = 0; i < first.Length; i++) first[i].X = i + 1;
            TriangleVertices copy = holder.Vertices;
            MoveHeap();
            first[2].X = 17;
            if (read[2].X != 17 || Direct(ref holder.Vertices, 2) != 17 || Direct(ref copy, 2) != 3)
                throw new Exception("alias or copy");
            var stored = new[] { copy, holder.Vertices };
            var field = Borrow(holder);
            var part = field.Slice(1, 2);
            var array = BorrowAt(stored, 1);
            var tail = array.Slice(2);
            var returned = Forward(ref stored[1]);
            MoveHeap();
            part[1].X = 23;
            tail[0].X = 44;
            if (part.Length != 2 || tail.Length != 1 || read[2].X != 23 ||
                returned[2].X != 44 || Direct(ref stored[0], 2) != 3) throw new Exception("returned views");
            var empty = returned.Slice(3);
            if (!empty.IsEmpty) throw new Exception("empty tail");
            try { GC.KeepAlive(empty[0].X); throw new Exception("empty index"); }
            catch (IndexOutOfRangeException) { }
            try { var invalid = field.Slice(2, 2); GC.KeepAlive(invalid.Length); throw new Exception("bad slice"); }
            catch (ArgumentOutOfRangeException) { }
            try { Direct(ref copy, -1); throw new Exception("negative index"); }
            catch (IndexOutOfRangeException) { }
            try { Direct(ref copy, 3); throw new Exception("past end"); }
            catch (IndexOutOfRangeException) { }
            Console.WriteLine("PASS inline alias, copy, GC, bounds CLR " + Environment.Version + " " + IntPtr.Size * 8);
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
#endif
}
