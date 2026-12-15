using System;
using WindEngine.Graphics.Geometry;

public static class InlineClient
{
#if ESCAPE
    public static Span<TriVertex> Escape(ref TriangleVertices owner) => owner.AsSpan();
#else
    sealed class Holder { public TriangleVertices Vertices; }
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
