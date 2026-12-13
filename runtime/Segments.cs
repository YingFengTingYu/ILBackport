using System.Collections.Generic;
using System.Reflection;

namespace System
{
    public struct Index
    {
        readonly int value;
        public Index(int i, bool fromEnd = false) { if (i < 0) throw new ArgumentOutOfRangeException(); value = fromEnd ? ~i : i; }
        public int GetOffset(int size) => value < 0 ? size + value + 1 : value;
        public static implicit operator Index(int i) => new Index(i);
    }
    public struct Range
    {
        public Index Start { get; }
        public Index End { get; }
        public Range(Index start, Index end) { Start = start; End = end; }
    }

#if !NETSTANDARD2_0
    // Preserve the IL byref indexer shape. The only storage is managed array segments.
    public struct Span<T>
    {
        internal readonly ArraySegment<T> Data;
        public Span(T[] a) { Data = a == null ? default : new ArraySegment<T>(a); }
        public Span(T[] a, int start, int length)
        {
            if (a == null && start == 0 && length == 0) Data = default;
            else Data = new ArraySegment<T>(a, start, length);
        }
        public int Length => Data.Count;
        public ref T this[int i]
        {
            get
            {
                if ((uint)i >= (uint)Length) throw new IndexOutOfRangeException();
                return ref Data.Array[Data.Offset + i];
            }
        }
        public Span<T> Slice(int start) => Slice(start, Length - start);
        public Span<T> Slice(int start, int count)
        {
            if ((uint)start > (uint)Length || (uint)count > (uint)(Length - start)) throw new ArgumentOutOfRangeException();
            return new Span<T>(Data.Array, Data.Offset + start, count);
        }
        public T[] ToArray()
        {
            var a = new T[Length];
            if (Length != 0) Array.Copy(Data.Array, Data.Offset, a, 0, Length);
            return a;
        }
        public static implicit operator ReadOnlySpan<T>(Span<T> span) => new ReadOnlySpan<T>(span);
        public static implicit operator Span<T>(T[] array) => new Span<T>(array);
    }
    public struct ReadOnlySpan<T>
    {
        Span<T> view;
        internal ReadOnlySpan(Span<T> span) { view = span; }
        public ReadOnlySpan(T[] a) { view = new Span<T>(a); }
        public int Length => view.Length;
        public ref readonly T this[int i] => ref view[i];
        public ReadOnlySpan<T> Slice(int start, int count) => view.Slice(start, count);
        public ReadOnlySpan<T> Slice(int start) => view.Slice(start);
        public T[] ToArray() => view.ToArray();
        public override string ToString() => typeof(T) == typeof(char) && Length != 0 ?
            new string((char[])(object)view.Data.Array, view.Data.Offset, Length) : string.Empty;
    }
    public struct ReadOnlyMemory<T>
    {
        readonly Span<T> data;
        public ReadOnlyMemory(T[] a) { data = new Span<T>(a); }
        public T[] ToArray() => data.ToArray();
    }
    public static class MemoryExtensions
    {
        public static Span<T> AsSpan<T>(T[] a, int start, int length) => new Span<T>(a, start, length);
        public static Span<T> AsSpan<T>(T[] a, int start) => new Span<T>(a).Slice(start);
        public static Span<T> AsSpan<T>(T[] a, Range range)
        {
            int size = a == null ? 0 : a.Length;
            int start = range.Start.GetOffset(size);
            return new Span<T>(a).Slice(start, range.End.GetOffset(size) - start);
        }
        public static ReadOnlySpan<char> AsSpan(string s, int start) => new ReadOnlySpan<char>(s.ToCharArray(start, s.Length - start));
    }
#endif
}

namespace System.Runtime.InteropServices
{
    public static class CollectionsMarshal
    {
        // The desktop 3.5 List<T> contract used here needs a live alias for writes.
        // Isolate this full-trust desktop dependency from the segment implementation.
        static class Storage<T>
        {
            internal static readonly FieldInfo Items = typeof(List<T>).GetField("_items", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new PlatformNotSupportedException("Unsupported List<T> layout.");
        }
        public static Span<T> AsSpan<T>(List<T> list) => list == null ? default :
            new Span<T>((T[])Storage<T>.Items.GetValue(list), 0, list.Count);
        public static void SetCount<T>(List<T> list, int n)
        {
            if (n < 0) throw new ArgumentOutOfRangeException();
            if (n < list.Count) list.RemoveRange(n, list.Count - n);
            while (list.Count < n) list.Add(default);
        }
    }
}
namespace System.Collections.Generic
{
    public static class CollectionExtensions
    {
        public static void AddRange<T>(List<T> target, ReadOnlySpan<T> values)
        {
            for (int i = 0; i < values.Length; i++) target.Add(values[i]);
        }
    }
}
