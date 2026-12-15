using System.Collections.Generic;
using System.Reflection;

namespace System
{
#if !NETSTANDARD2_1
    public struct Index
    {
        readonly int value;
        public Index(int i, bool fromEnd = false) { if (i < 0) throw new ArgumentOutOfRangeException(); value = fromEnd ? ~i : i; }
        public int GetOffset(int size) => value < 0 ? size + value + 1 : value;
        public static implicit operator Index(int i) => new Index(i);
    }
    public struct Range
    {
        public static Range EndAt(Index end) => new Range(new Index(0), end);
        public Index Start { get; }
        public Index End { get; }
        public Range(Index start, Index end) { Start = start; End = end; }
    }
#endif

#if !NETSTANDARD2_0 && !NETSTANDARD2_1
#if !NATIVE_SPANS
    public partial struct Span<T>
    {
        // Keep ordinary segments at one reference and two integers. Only a
        // byte projection of a record array needs a separate storage adapter.
        readonly object storage;
        Array Backing => storage is PackedArray packed ? packed.Values : (Array)storage;
        // Ordinary segments use an element index. A projected segment keeps
        // the complement of its absolute byte offset, including unaligned casts.
        readonly int start;
        internal bool IsArray => start >= 0;
        internal ArraySegment<T> Data => storage == null ? default : new ArraySegment<T>(Typed, start, Length);
        T[] Typed => start >= 0 ? (T[])storage :
            throw new NotSupportedException("A projected span needs lowered value access, not a typed array or ref.");
        public static bool operator ==(Span<T> a, Span<T> b) =>
            ReferenceEquals(a.Backing, b.Backing) && a.Length == b.Length &&
            (a.start == b.start || ((a.start ^ b.start) < 0 && a.ByteOffset == b.ByteOffset));
        public static bool operator !=(Span<T> a, Span<T> b) => !(a == b);
        public override bool Equals(object obj) => throw new NotSupportedException();
        public override int GetHashCode() => throw new NotSupportedException();
        public Span(T[] a) { storage = a; start = 0; Length = a == null ? 0 : a.Length; }
        public Span(T[] a, int start, int length)
        {
            var segment = a == null && start == 0 && length == 0 ? default : new ArraySegment<T>(a, start, length);
            storage = segment.Array;
            this.start = segment.Offset;
            Length = segment.Count;
        }
        public static Span<T> Empty => default;
        public override string ToString() => typeof(T) != typeof(char) ?
            "System.Span<" + typeof(T).Name + ">[" + Length + "]" :
            Length == 0 ? string.Empty : new string((char[])(object)Data.Array, Data.Offset, Length);
        public bool IsEmpty => Length == 0;
        public int Length { get; }
        public void Clear()
        {
            if (start < 0) Fill(default);
            else if (Length != 0) Array.Clear(Typed, start, Length);
        }
        public void Fill(T value)
        {
            if (Length == 0) return;
            if (start >= 0)
            {
                var items = Typed;
                for (int i = 0; i < Length; i++) items[start + i] = value;
                return;
            }
            WriteValue(0, value);
            for (int n = 1; n < Length;)
            {
                int chunk = Math.Min(n, Length - n);
                Slice(0, chunk).CopyTo(Slice(n));
                n += chunk;
            }
        }
        public void CopyTo(Span<T> destination)
        {
            if (Length > destination.Length) throw new ArgumentException();
            if (Length == 0) return;
            if (start >= 0 && destination.start >= 0)
                Array.Copy(Typed, start, destination.Typed, destination.start, Length);
            else
                CopyProjected(destination);
        }
        public bool TryCopyTo(Span<T> destination)
        {
            if (Length > destination.Length) return false;
            CopyTo(destination);
            return true;
        }
        public ref T this[int i]
        {
            get
            {
                if ((uint)i >= (uint)Length) throw new IndexOutOfRangeException();
                return ref Typed[start + i];
            }
        }
        public Span<T> Slice(int start) => Slice(start, Length - start);
        public Span<T> Slice(int start, int count)
        {
            if ((uint)start > (uint)Length || (uint)count > (uint)(Length - start)) throw new ArgumentOutOfRangeException();
            return new Span<T>(storage, this.start >= 0 ? this.start + start : ~checked(ByteOffset + start * Width), count);
        }
        public T[] ToArray()
        {
            var a = new T[Length];
            CopyTo(a);
            return a;
        }
        public static implicit operator ReadOnlySpan<T>(Span<T> span) => new ReadOnlySpan<T>(span);
        public static implicit operator Span<T>(T[] array) => new Span<T>(array);
        public static implicit operator Span<T>(ArraySegment<T> segment) =>
            new Span<T>(segment.Array, segment.Offset, segment.Count);
    }
#endif
    public struct ReadOnlySpan<T>
    {
        Span<T> view;
        internal Span<T> View => view;
#if NATIVE_SPANS
        public unsafe ReadOnlySpan(void* pointer, int length) { view = new Span<T>(pointer, length); }
        public ref readonly T GetPinnableReference() => ref view.GetPinnableReference();
        public Enumerator GetEnumerator() => new Enumerator(this);
        public struct Enumerator
        {
            ReadOnlySpan<T> span;
            int index;
            internal Enumerator(ReadOnlySpan<T> span) { this.span = span; index = -1; }
            public bool MoveNext() => ++index < span.Length;
            public ref readonly T Current => ref span[index];
        }
#endif
        internal bool IsArray => view.IsArray;
        public static bool operator ==(ReadOnlySpan<T> a, ReadOnlySpan<T> b) => a.view == b.view;
        public static bool operator !=(ReadOnlySpan<T> a, ReadOnlySpan<T> b) => !(a == b);
        public override bool Equals(object obj) => throw new NotSupportedException();
        public override int GetHashCode() => throw new NotSupportedException();
        internal ReadOnlySpan(Span<T> span) { view = span; }
        public ReadOnlySpan(T[] a) { view = new Span<T>(a); }
        public ReadOnlySpan(T[] a, int start, int length) { view = new Span<T>(a, start, length); }
        public static implicit operator ReadOnlySpan<T>(T[] a) => new ReadOnlySpan<T>(a);
        public static implicit operator ReadOnlySpan<T>(ArraySegment<T> segment) =>
            new ReadOnlySpan<T>(segment.Array, segment.Offset, segment.Count);
        public static ReadOnlySpan<T> Empty => default;
        public bool IsEmpty => view.IsEmpty;
        public int Length => view.Length;
        public void CopyTo(Span<T> target) => view.CopyTo(target);
        public bool TryCopyTo(Span<T> target) => view.TryCopyTo(target);
        internal ArraySegment<T> Data => view.Data;
        public ref readonly T this[int i] => ref view[i];
        public ReadOnlySpan<T> Slice(int start, int count) => view.Slice(start, count);
        public ReadOnlySpan<T> Slice(int start) => view.Slice(start);
        public T[] ToArray() => view.ToArray();
#if NATIVE_SPANS
        public override string ToString() => view.ToString();
#else
        public override string ToString() => typeof(T) == typeof(char) && Length != 0 ?
            new string((char[])(object)view.Data.Array, view.Data.Offset, Length) : string.Empty;
#endif
    }
    public struct Memory<T>
    {
        readonly Span<T> data;
        internal readonly Buffers.MemoryManager<T> Manager;
        internal readonly int Start;
        public int Length { get; }
        public bool IsEmpty => Length == 0;
        public Memory(T[] a) : this(new Span<T>(a)) { }
        public Memory(T[] a, int start, int count) : this(new Span<T>(a, start, count)) { }
        Memory(Span<T> view, int start = 0) { data = view; Length = view.Length; Start = start; }
        internal bool SameStorage(Memory<T> other)
        {
            if (Length != other.Length || !ReferenceEquals(Manager, other.Manager)) return false;
            if (Manager != null) return Start == other.Start;
#if NATIVE_SPANS
            if (Text != null || other.Text != null) return ReferenceEquals(Text, other.Text) && Start == other.Start;
#endif
            // Avoid ldflda on a readonly field, which CLR 2's verifier rejects.
            static ArraySegment<T> Segment(Span<T> value) => value.Data;
            var left = Segment(data);
            var right = Segment(other.data);
            return ReferenceEquals(left.Array, right.Array) && left.Offset == right.Offset;
        }
        internal Memory(Buffers.MemoryManager<T> manager, int start, int count)
        {
            Manager = manager;
            Start = start;
            Length = count;
        }
#if NATIVE_SPANS
        // Preserve the original string and character index for sequence positions
        // and pinning. Span storage offsets are in bytes for a string view.
        internal string Text => data.Text;
        internal Memory(string text, int start, int count)
        {
            if (typeof(T) != typeof(char)) throw new ArgumentException();
            int size = text == null ? 0 : text.Length;
            if ((uint)start > (uint)size || (uint)count > (uint)(size - start)) throw new ArgumentOutOfRangeException();
            data = text == null ? default : new Span<T>(new StringStorage(text), checked(start * sizeof(char)), count);
            Start = start;
            Length = count;
        }
        public unsafe Buffers.MemoryHandle Pin()
        {
            if (Manager != null) return Manager.Pin(Start);
            var text = Text;
            object owner = text != null ? (object)text : data.Data.Array;
            if (owner == null) return default;
            var offset = checked((text != null ? Start : data.Data.Offset) * SpanElement<T>.Width());
            var handle = Runtime.InteropServices.GCHandle.Alloc(owner, Runtime.InteropServices.GCHandleType.Pinned);
            try { return new Buffers.MemoryHandle((byte*)handle.AddrOfPinnedObject() + offset, handle); }
            catch { handle.Free(); throw; }
        }
#endif
        public static Memory<T> Empty => default;
        // Defer access to the manager until Span is requested. A pooled owner
        // can revoke a whole generation, including slices taken before reuse.
        public Span<T> Span => Manager == null ? data : Manager.GetSpan().Slice(Start, Length);
        public Memory<T> Slice(int start) => Slice(start, Length - start);
        public Memory<T> Slice(int start, int count)
        {
            if ((uint)start > (uint)Length || (uint)count > (uint)(Length - start)) throw new ArgumentOutOfRangeException();
            if (Manager != null) return new Memory<T>(Manager, Start + start, count);
            return new Memory<T>(data.Slice(start, count), Start + start);
        }
        public static implicit operator Memory<T>(T[] a) => new Memory<T>(a);
        public static implicit operator Memory<T>(ArraySegment<T> a) => new Memory<T>(a.Array, a.Offset, a.Count);
        public bool Equals(Memory<T> other) => SameStorage(other);
        public override bool Equals(object other) => other is Memory<T> m ? Equals(m) :
            other is ReadOnlyMemory<T> ro && Equals(ro.Data);
#if NATIVE_SPANS
        public override int GetHashCode()
        {
            object owner = Manager;
            int offset = Start;
            if (owner == null) owner = Text;
            if (owner == null)
            {
                owner = data.Data.Array;
                offset = data.Data.Offset;
            }
            if (owner == null) return 0;
            return unchecked((Runtime.CompilerServices.RuntimeHelpers.GetHashCode(owner) * 31 + offset) * 31 + Length);
        }
        public override string ToString() => typeof(T) == typeof(char) ? Span.ToString() :
            "System.Memory<" + typeof(T).Name + ">[" + Length + "]";
#else
        public override int GetHashCode() => Length;
#endif
        public bool TryCopyTo(Memory<T> target) => Span.TryCopyTo(target.Span);
        public static implicit operator ReadOnlyMemory<T>(Memory<T> m) => new ReadOnlyMemory<T>(m);
        public void CopyTo(Memory<T> target) => Span.CopyTo(target.Span);
        public T[] ToArray() => Span.ToArray();
    }
    public struct ReadOnlyMemory<T>
    {
        // CLR 2 forbids ldflda on initonly even for a value-type getter.
        internal Memory<T> Data;
        public ReadOnlyMemory(T[] a) { Data = new Memory<T>(a); }
        public ReadOnlyMemory(T[] a, int start, int count) { Data = new Memory<T>(a, start, count); }
        internal ReadOnlyMemory(Memory<T> view) { Data = view; }
        public bool Equals(ReadOnlyMemory<T> other) => Data.SameStorage(other.Data);
        public override bool Equals(object other) => Data.Equals(other);
        public override int GetHashCode() => Data.GetHashCode();
#if NATIVE_SPANS
        public override string ToString() => typeof(T) == typeof(char) ? Span.ToString() :
            "System.ReadOnlyMemory<" + typeof(T).Name + ">[" + Length + "]";
#endif
#if NATIVE_SPANS
        public Buffers.MemoryHandle Pin() => Data.Pin();
#endif
        public static ReadOnlyMemory<T> Empty => default;
        public int Length => Data.Length;
        public bool IsEmpty => Data.IsEmpty;
        public ReadOnlySpan<T> Span => Data.Span;
        public ReadOnlyMemory<T> Slice(int start) => Data.Slice(start);
        public ReadOnlyMemory<T> Slice(int start, int count) => Data.Slice(start, count);
        public static implicit operator ReadOnlyMemory<T>(T[] a) => new ReadOnlyMemory<T>(a);
        public static implicit operator ReadOnlyMemory<T>(ArraySegment<T> a) => new ReadOnlyMemory<T>(a.Array, a.Offset, a.Count);
        public bool TryCopyTo(Memory<T> target) => Data.TryCopyTo(target);
        public void CopyTo(Memory<T> target) => Data.CopyTo(target);
        public T[] ToArray() => Data.ToArray();
    }
    public static partial class MemoryExtensions
    {
        public static void Sort<T>(Span<T> values)
        {
            if (values.Length <= 1) return;
            if (!values.IsArray)
            {
                var copy = values.ToArray();
                Array.Sort(copy);
                new Span<T>(copy).CopyTo(values);
                return;
            }
            var segment = values.Data;
            Array.Sort(segment.Array, segment.Offset, segment.Count);
        }
        public static Span<T> AsSpan<T>(T[] a, int start, int length) => new Span<T>(a, start, length);
        public static Span<T> AsSpan<T>(T[] a, int start) => new Span<T>(a).Slice(start);
        public static Span<T> AsSpan<T>(T[] a, Range range)
        {
            int size = a == null ? 0 : a.Length;
            int start = range.Start.GetOffset(size);
            return new Span<T>(a).Slice(start, range.End.GetOffset(size) - start);
        }
        public static Text.SpanRuneEnumerator EnumerateRunes(ReadOnlySpan<char> text) => new Text.SpanRuneEnumerator(text);
        public static ReadOnlySpan<char> Trim(ReadOnlySpan<char> text) => TrimStart(TrimEnd(text));
        public static ReadOnlySpan<char> Trim(ReadOnlySpan<char> text, char trim)
        {
            int start = 0;
            while (start < text.Length && text[start] == trim) start++;
            return TrimEnd(text.Slice(start), trim);
        }
        public static ReadOnlySpan<char> TrimEnd(ReadOnlySpan<char> text, char trim)
        {
            int end = text.Length;
            while (end > 0 && text[end - 1] == trim) end--;
            return text.Slice(0, end);
        }
        public static ReadOnlySpan<char> TrimStart(ReadOnlySpan<char> text, ReadOnlySpan<char> chars)
        {
            if (chars.IsEmpty) return TrimStart(text);
            int start = 0;
            while (start < text.Length && IndexOf(chars, text[start]) >= 0) start++;
            return text.Slice(start);
        }
        public static bool EndsWith(ReadOnlySpan<char> x, ReadOnlySpan<char> y, StringComparison mode) =>
            x.ToString().EndsWith(y.ToString(), mode);
        public static int ToUpperInvariant(ReadOnlySpan<char> text, Span<char> result)
        {
            if (Overlaps<char>(text, result)) throw new InvalidOperationException("Overlapping spans");
            if (result.Length < text.Length) return -1;
            string upper = text.ToString().ToUpperInvariant();
            if (upper.Length > result.Length) return -1;
            for (int i = 0; i < upper.Length; i++) result[i] = upper[i];
            return upper.Length;
        }
        public static ReadOnlySpan<char> TrimStart(ReadOnlySpan<char> text)
        {
            int i = 0;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            return text.Slice(i);
        }
        public static ReadOnlySpan<char> TrimEnd(ReadOnlySpan<char> text)
        {
            int end = text.Length;
            while (end > 0 && char.IsWhiteSpace(text[end - 1])) end--;
            return text.Slice(0, end);
        }
#if NATIVE_SPANS
        public static ReadOnlySpan<char> AsSpan(string s) => s == null ? default : new Span<char>(new StringStorage(s), 0, s.Length);
        public static ReadOnlySpan<char> AsSpan(string s, int start) => AsSpan(s).Slice(start);
        public static ReadOnlySpan<char> AsSpan(string s, int start, int length) => AsSpan(s).Slice(start, length);
#else
        public static ReadOnlySpan<char> AsSpan(string s) => s == null ? default : s.ToCharArray();
        public static ReadOnlySpan<char> AsSpan(string s, int start) => AsSpan(s, start, (s?.Length ?? 0) - start);
        public static ReadOnlySpan<char> AsSpan(string s, int start, int length) =>
            s == null && start == 0 && length == 0 ? default : s.Substring(start, length).ToCharArray();
#endif
        public static Span<T> AsSpan<T>(T[] array) => array;
        public static Memory<T> AsMemory<T>(T[] array) => array;
        public static Memory<T> AsMemory<T>(T[] array, int start, int count) => new Memory<T>(array, start, count);
        public static Memory<T> AsMemory<T>(T[] array, int start) => new Memory<T>(array).Slice(start);
        public static bool Equals(ReadOnlySpan<char> x, ReadOnlySpan<char> y, StringComparison mode) => string.Equals(x.ToString(), y.ToString(), mode);
        public static int IndexOf(ReadOnlySpan<char> x, ReadOnlySpan<char> y, StringComparison mode) => x.ToString().IndexOf(y.ToString(), mode);
        public static bool StartsWith(ReadOnlySpan<char> x, ReadOnlySpan<char> y, StringComparison mode) => x.ToString().StartsWith(y.ToString(), mode);
        public static int SequenceCompareTo<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b) where T : IComparable<T>
        {
            int length = Math.Min(a.Length, b.Length);
            for (int i = 0; i < length; i++)
            {
                T x = a.View.ReadValue(i), y = b.View.ReadValue(i);
                int order = x == null ? (y == null ? 0 : -1) : x.CompareTo(y);
                if (order != 0) return order;
            }
            return a.Length.CompareTo(b.Length);
        }
        public static bool SequenceEqual<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b) => SequenceEqual(a, b, null);
        public static bool SequenceEqual<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, IEqualityComparer<T> comparer)
        {
            if (a.Length != b.Length) return false;
            comparer ??= EqualityComparer<T>.Default;
            for (int i = 0; i < a.Length; i++) if (!comparer.Equals(a.View.ReadValue(i), b.View.ReadValue(i))) return false;
            return true;
        }
        public static bool StartsWith<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b) => a.Length >= b.Length && SequenceEqual(a.Slice(0, b.Length), b);
        public static bool EndsWith<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b) => a.Length >= b.Length && SequenceEqual(a.Slice(a.Length - b.Length), b);
        public static int BinarySearch<T,TComparable>(ReadOnlySpan<T> values, TComparable search) where TComparable : IComparable<T>
        {
            if (search == null) throw new ArgumentNullException(nameof(search));
            int low = 0, high = values.Length - 1;
            while (low <= high)
            {
                int mid = low + (high - low) / 2, cmp = search.CompareTo(values.View.ReadValue(mid));
                if (cmp == 0) return mid;
                if (cmp > 0) low = mid + 1; else high = mid - 1;
            }
            return ~low;
        }
        public static int IndexOfAny<T>(ReadOnlySpan<T> values, T a, T b)
        {
            var comparer = System.Collections.Generic.EqualityComparer<T>.Default;
            for (int i = 0; i < values.Length; i++)
                if (comparer.Equals(values.View.ReadValue(i), a) || comparer.Equals(values.View.ReadValue(i), b)) return i;
            return -1;
        }
        public static int IndexOfAnyInRange<T>(ReadOnlySpan<T> values, T low, T high) where T : IComparable<T>
        {
            for (int i = 0; i < values.Length; i++)
                if (low.CompareTo(values.View.ReadValue(i)) <= 0 && high.CompareTo(values.View.ReadValue(i)) >= 0) return i;
            return -1;
        }
        public static bool ContainsAnyInRange<T>(ReadOnlySpan<T> values, T low, T high) where T : IComparable<T>
        {
            for (int i = 0; i < values.Length; i++)
                if (low.CompareTo(values.View.ReadValue(i)) <= 0 && high.CompareTo(values.View.ReadValue(i)) >= 0) return true;
            return false;
        }
        public static bool Contains<T>(ReadOnlySpan<T> a, T value) => IndexOf(a, value) >= 0;
        public static int IndexOf<T>(ReadOnlySpan<T> a, T value)
        {
            for (int i = 0; i < a.Length; i++) if (EqualityComparer<T>.Default.Equals(a.View.ReadValue(i), value)) return i;
            return -1;
        }
        public static int IndexOf<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> value)
        {
            for (int i = 0; i <= a.Length - value.Length; i++)
                if (SequenceEqual(a.Slice(i, value.Length), value)) return i;
            return -1;
        }
        public static int LastIndexOf<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> value)
        {
            for (int i = a.Length - value.Length; i >= 0; i--)
                if (SequenceEqual(a.Slice(i, value.Length), value)) return i;
            return -1;
        }
        public static int LastIndexOf<T>(ReadOnlySpan<T> a, T value)
        {
            for (int i = a.Length - 1; i >= 0; i--) if (EqualityComparer<T>.Default.Equals(a.View.ReadValue(i), value)) return i;
            return -1;
        }
#if NATIVE_SPANS
#pragma warning disable CS8500
        public static unsafe bool Overlaps<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b)
        {
            if (a.IsEmpty || b.IsEmpty) return false;
            fixed (T* x = &a[0], y = &b[0]) return x < y + b.Length && y < x + a.Length;
        }
#pragma warning restore CS8500
#else
        public static bool Overlaps<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b) => a.View.Overlaps(b.View, false, out _);
        public static bool Overlaps<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, out int offset) => a.View.Overlaps(b.View, true, out offset);
        public static bool Overlaps<T>(Span<T> a, ReadOnlySpan<T> b) => a.Overlaps(b.View, false, out _);
        public static bool Overlaps<T>(Span<T> a, ReadOnlySpan<T> b, out int offset) => a.Overlaps(b.View, true, out offset);
#endif
    }
#endif
}

namespace System.Runtime.InteropServices
{
    public static class CollectionsMarshal
    {
#if WP7
        public static Span<T> AsSpan<T>(ILBackport.Sequence<T> list) => list == null ? default : list.View();
        public static void SetCount<T>(ILBackport.Sequence<T> list, int n) => list.Resize(n);
#else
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
#endif
    }
}
#if NETSTANDARD2_1
namespace ILBackport
{
    using System;
    public static partial class Library
    {
#else
namespace System.Collections.Generic
{
    public static class CollectionExtensions
    {
#endif
#if !NETSTANDARD2_0 && !NETSTANDARD2_1
        public static V GetValueOrDefault<K,V>(IDictionary<K,V> dictionary, K key) =>
            GetValueOrDefault(dictionary, key, default);
        public static V GetValueOrDefault<K,V>(IDictionary<K,V> dictionary, K key, V fallback)
        {
            if (dictionary == null) throw new ArgumentNullException(nameof(dictionary));
            return dictionary.TryGetValue(key, out V value) ? value : fallback;
        }
#elif NETSTANDARD2_0
        public static V GetValueOrDefault<K,V>(IReadOnlyDictionary<K,V> dictionary, K key) =>
            dictionary.TryGetValue(key, out V value) ? value : default;
#endif
#if WP7
        public static void AddRange<T>(ILBackport.Sequence<T> target, ReadOnlySpan<T> values)
#else
        public static void AddRange<T>(List<T> target, ReadOnlySpan<T> values)
#endif
        {
            for (int i = 0; i < values.Length; i++) target.Add(values[i]);
        }
    }
}
