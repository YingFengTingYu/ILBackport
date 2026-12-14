using System;
using System.Threading.Tasks;

public interface IDefault
{
    int Value => 36;
    int Plus(int n) => Value + n;
}
public interface IGenericDefault<T> { T Echo(T value) => value; }
public sealed class Default : IDefault, IGenericDefault<int> { }
public sealed class Custom : IDefault { public int Value => 8; }
[System.Runtime.CompilerServices.InlineArray(6)]
public struct Inline<T> { private T first; }

// Neither type needs a port profile entry. In particular the array overloads
// must not recursively redispatch through ILBackport.Library.Read/Write.
public interface IFactory<T> where T : class
{
    T Identity(T value) => value;
}

public sealed class ForwardingStream : System.IO.Stream, IFactory<string>
{
    byte saved;
    public override int Read(byte[] bytes, int offset, int size) => Read(bytes.AsSpan(offset, size));
    public override int Read(Span<byte> destination)
    {
        if (destination.IsEmpty) return 0;
        destination[0] = saved;
        return 1;
    }
    public override void Write(byte[] bytes, int offset, int size) => Write(bytes.AsSpan(offset, size));
    public override void Write(ReadOnlySpan<byte> bytes) { if (!bytes.IsEmpty) saved = bytes[0]; }
    public override void Flush() { }
    public override long Length => 1;
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Position { get => 0; set => throw new NotSupportedException(); }
    public override long Seek(long offset, System.IO.SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

public static class Probe
{
    public static bool Forward()
    {
        using System.IO.Stream stream = new ForwardingStream();
        var data = new byte[] { 0, 42, 0 };
        stream.Write(data, 1, 1);
        if (stream.Read(data, 2, 1) != 1 || data[2] != 42) return false;
        stream.Write(data.AsSpan(0, 1));
        return stream.Read(data.AsSpan(1, 1)) == 1 && data[1] == 0 &&
               ((IFactory<string>)stream).Identity("ok") == "ok";
    }
    // Redirect exactly one overload. The caller must use the replacement
    // while direct calls to the original method retain its implementation.
    public static int Pick(int x, int low, int high) => x;
    public static int Pick(int x) => x + 1;
    public static int Redirected() => Pick(9, 0, 4) + Pick(1);
    public static int Excluded() => 1;

    public static async Task<int> SumAsync(Task<int> first, Task<int> second)
    {
        int sum = await first;
        await Task.Yield();
        return sum + await second;
    }

    public static async Task FaultAsync()
    {
        await Task.Yield();
        throw new FormatException("after yield");
    }

    public static System.Collections.Generic.IList<int> Boxed(int[] source) => new ArraySegment<int>(source, 1, 2);

    public static object AsObject(int[] source) => new ArraySegment<int>(source, 1, 2);

    enum Status : short { Zero, Low = -27, High = 32767 }
    enum Wide : ulong { First = 1, Last = ulong.MaxValue }
    static readonly Status[] Table = { Status.Low, Status.Zero, Status.High, Status.High, Status.Low };
    static readonly Wide[] Large = { Wide.First, Wide.Last, Wide.First, Wide.Last };
    public static int InlineChoice(bool last)
    {
        Inline<int> values = default;
        values[1] = 19;
        values[5] = 23;
        // The subscript has two incoming paths even though a constant
        // immediately precedes the call in the release IL.
        return values[last ? 5 : 1];
    }

    public static int Lowered(int index)
    {
        if (Table[0] != Status.Low || Table[2] != Status.High || Large[3] != Wide.Last)
            throw new Exception("Enum literal initialization failed");
        Inline<int> values = default;
        IDefault source = new Default();
        values[index] = source.Plus(6);
        Inline<int> copy = values;
        values[index] = -1;
        IGenericDefault<int> generic = (IGenericDefault<int>)source;
        IDefault custom = new Custom();
        if (custom.Plus(1) != 9) throw new Exception();
        return generic.Echo(copy[index]);
    }
    public struct Pair { public int X, Y; }

    public static int Buffer(int size)
    {
        Span<Pair> span = stackalloc Pair[size];
        span[0].X = 40;
        span[size - 1].Y = 2;
        ReadOnlySpan<byte> stamp = "IL"u8;
        if (stamp[0] != 73 || stamp[1] != 76) throw new Exception();
        return span[0].X + span[size - 1].Y;
    }

    public static int Segment(int[] values)
    {
        Span<int> view = values.AsSpan(1, 3).Slice(1, 1);
        view[0] = 42;
        try { return view[1]; }
        catch (IndexOutOfRangeException) { return values[2]; }
    }
}
