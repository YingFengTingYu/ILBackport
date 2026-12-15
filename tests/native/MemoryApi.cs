using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Runtime.InteropServices;

static class MemoryApi
{
    sealed class Part : ReadOnlySequenceSegment<char>
    {
        internal Part(ReadOnlyMemory<char> memory) { Memory = memory; }
        internal Part Append(ReadOnlyMemory<char> memory)
        {
            var part = new Part(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = part;
            return part;
        }
    }

    public static unsafe void Run()
    {
        string text = new string("..A汉BçCD!".ToCharArray());
        var view = text.AsMemory(1, 7).Slice(2, 4);
        GC.Collect();
        if (!MemoryMarshal.TryGetString(view, out var owner, out int start, out int size) ||
            !ReferenceEquals(owner, text) || start != 3 || size != 4 || !view.Equals(text.AsMemory(3, 4)) ||
            MemoryMarshal.TryGetArray(view, out _) || MemoryMarshal.TryGetString(default, out _, out _, out _))
            throw new Exception("string owner");
        using (var pin = view.Pin())
        {
            GC.Collect();
            fixed (char* p = text)
                if (pin.Pointer != p + 3 || *(char*)pin.Pointer != '汉') throw new Exception("pin");
        }
        var seq = new ReadOnlySequence<char>(view);
        var sub = seq.Slice(seq.GetPosition(1), 2);
        if (!SequenceMarshal.TryGetReadOnlyMemory(sub, out var slice) ||
            !MemoryMarshal.TryGetString(slice, out owner, out start, out size) ||
            !ReferenceEquals(owner, text) || start != 4 || size != 2 || slice.Span.ToString() != "Bç")
            throw new Exception("string sequence");
        var a = text.ToCharArray();
        var other = new ReadOnlySequence<char>(a.AsMemory(1, 6)).Slice(2);
        if (!SequenceMarshal.TryGetArray(other, out var segment) ||
            !ReferenceEquals(segment.Array, a) || segment.Offset != 3 || segment.Count != 4 ||
            MemoryMarshal.TryGetString(other.First, out _, out _, out _)) throw new Exception("array");
        var first = new Part(view);
        var last = first.Append(other.First);
        var pair = new ReadOnlySequence<char>(first, 1, last, 3);
        var found = pair.PositionOf('汉');
        if (!found.HasValue || pair.Slice(found.Value).Length != 3 || new string(pair.ToArray()) != "BçC汉Bç")
            throw new Exception("multi segment");
        var bytes = new byte[12];
        var mid = bytes.AsSpan(2, 4);
        if (!BinaryPrimitives.TryWriteUInt32BigEndian(mid, 0xABCDEF01) ||
            !BinaryPrimitives.TryReadUInt32LittleEndian(mid, out uint bits) || bits != 0x01EFCDAB ||
            BinaryPrimitives.TryWriteInt64LittleEndian(mid, -7) ||
            BinaryPrimitives.TryReadInt64BigEndian(mid, out long wide) || wide != 0 || bytes[2] != 0xAB)
            throw new Exception("binary");
        if (Base64.EncodeToUtf8InPlace(bytes, 6, out int n) != OperationStatus.Done || n != 8 ||
            Base64.DecodeFromUtf8InPlace(bytes.AsSpan(0, n), out n) != OperationStatus.Done ||
            n != 6 || bytes[2] != 0xab || bytes[5] != 1) throw new Exception("base64");
        Console.WriteLine("PASS string owner, pin, sequences, endian and in-place base64");
    }
}
