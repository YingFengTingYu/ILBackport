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

    sealed class Owner : MemoryManager<int>
    {
        internal readonly int[] Values = { -1, 1, 3, 5, 7, 9, -1 };
        public override Span<int> GetSpan() => Values.AsSpan(1, 5);
        public override Memory<int> Memory => CreateMemory(5);
        public override MemoryHandle Pin(int index) => Values.AsMemory(1 + index).Pin();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
        protected override bool TryGetArray(out ArraySegment<int> segment)
        {
            segment = new ArraySegment<int>(Values, 1, 5);
            return true;
        }
    }

    static unsafe void ManagedViews()
    {
        using (IMemoryOwner<int> owner = new Owner())
        {
            ReadOnlyMemory<int> slice = owner.Memory.Slice(1).Slice(1, 2);
            if (!MemoryMarshal.TryGetMemoryManager<int, Owner>(slice, out var manager, out int offset, out int length) ||
                !ReferenceEquals(manager, owner) || offset != 2 || length != 2 ||
                !MemoryMarshal.TryGetArray(slice, out var a) || a.Offset != 3 || a.Count != length ||
                !ReferenceEquals(a.Array, manager.Values)) throw new Exception("owner offset");
            var sequence = new ReadOnlySequence<int>(slice);
            if (!sequence.First.Equals(slice) || sequence.First.Span[1] != 7) throw new Exception("manager segment");
            using (var handle = slice.Pin())
            {
                GC.Collect();
                if (*(int*)handle.Pointer != 5) throw new Exception("pin owner");
            }
            var span = owner.Memory.Span;
            if (span.BinarySearch(5, System.Collections.Generic.Comparer<int>.Default) != 2 ||
                span.BinarySearch(2) != ~1 || span.LastIndexOfAny(1, 3, 5) != 2 ||
                !span.Slice(2).Overlaps(span.Slice(1), out offset) || offset != -1 ||
                span.Slice(0, 2).Overlaps(span.Slice(2), out offset) || offset != 0)
                throw new Exception("search, overlap");
            foreach (ref int item in span) { GC.Collect(); item *= 2; }
            span.Reverse();
            int code = 0;
            foreach (ref readonly int item in slice.Span) code = code * 100 + item;
            if (code != 1006 || manager.Values[1] != 18 || manager.Values[5] != 2)
                throw new Exception("span enumeration");
        }
        var raw = new byte[11];
        var x = MemoryMarshal.Cast<byte, int>(raw.AsSpan(0, 8));
        var y = MemoryMarshal.Cast<byte, int>(raw.AsSpan(1, 8));
        if (!x.Overlaps(y)) throw new Exception("byte overlap");
        try { x.Overlaps(y, out _); throw new Exception("unaligned offset"); }
        catch (ArgumentException) { }
        Console.WriteLine("PASS memory owner, ref enumeration, search and misaligned overlap");
    }

    public static unsafe void Run()
    {
        ManagedViews();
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
