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

    static void Write(int count, int* words)
    {
        for (int i = 0; i < count; i++) words[i] = 7;
    }
    public static int StoreWord()
    {
        int word = 0;
        Write(1, &word);
        return word;
    }

    static int* saved;
    static void Leak(int count, int* words) { if (count > 0) saved = words; }
    public static int LeakWord()
    {
        int word = 3;
        Leak(1, &word);
        return *saved;
    }

    public static long Escape(Node* pointer) => (long)pointer;
}
