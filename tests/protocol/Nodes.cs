// Unrelated to a font or a game. Only this modern input uses unsafe IL.
public static unsafe class Nodes
{
    public struct Node
    {
        public int Value;
        public Node* Next;
    }

    static void Increment(int* value) => (*value)++;
    static void Step(Node** cursor) => *cursor = (*cursor)->Next;
    public static int Link(Node* items, int first, int last)
    {
        var a = items + first;
        Node* b = items + last;
        a->Next = b;
        Increment(&a->Next->Value);
        Step(&a);
        return a->Value;
    }

    public static int Local()
    {
        Node* cells = stackalloc Node[3];
        cells[2].Value = 41;
        return Link(cells, 0, 2);
    }

    public static long Escape(Node* pointer) => (long)pointer;
}
