using System;
using ILBackport;

public static class RunNodes
{
    static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T));
    }

    static int Main()
    {
        try
        {
            var array = new Nodes.Node[5];
            array[3].Value = 41;
            var start = Address.Wrap(array, 8);
            var slice = Address.Add(start, 8);
            if (Nodes.StoreWord() != 7 || Nodes.Local() != 42 || Nodes.Link(slice, -1, 2) != 42 ||
                array[3].Value != 42 || !Address.Same(array[0].Next, Address.Add(start, 24)))
                throw new Exception("Pointer writeback");
            Throws<IndexOutOfRangeException>(() => Nodes.Link(slice, 0, 4));
            Throws<InvalidOperationException>(() => Nodes.Link(Address.Add(start, 1), 0, 2));
            Throws<InvalidOperationException>(() => Address.Release(start));
            var heap = Address.Allocate(32);
            var alias = Address.Add(heap, 8);
            Nodes.Link(heap, 1, 2);
            Address.Release(heap);
            Throws<ObjectDisposedException>(() => Nodes.Link(alias, 0, 1));
            Console.WriteLine("PASS structure array alias, borrowed fields, pointer chain, stack allocation and lifetime");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
