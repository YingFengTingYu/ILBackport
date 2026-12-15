#if NATIVE_SPANS
#if WP7 || NETSTANDARD
#error NativeSpans is for the desktop CLR 2 runtime only.
#endif
using System.Reflection;

// CLR 2 cannot store a managed byref in a normal struct. Keep a GC root for
// movable storage. Only stackalloc and caller-owned native memory store a pointer.
#pragma warning disable CS8500 // Unconstrained T is needed for ordinary managed array views.
namespace System
{
    internal static class SpanElement<T>
    {
        static readonly bool references = ContainsReferences(typeof(T));
        static bool ContainsReferences(Type t)
        {
            if (t.IsPointer || t.IsPrimitive || t.IsEnum) return false;
            if (!t.IsValueType) return true;
            foreach (var field in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                if (ContainsReferences(field.FieldType)) return true;
            return false;
        }
        internal static unsafe int Width()
        {
            if (references) throw new ArgumentException("Native spans cannot contain managed references.");
            return sizeof(T);
        }
    }

    // Only needed for a view that changes element type. Return an interior
    // managed reference from a short pin. No address survives in this object.
    internal interface ISpanStorage { ref U At<U>(int offset); }
    internal sealed class SpanStorage<T> : ISpanStorage
    {
        readonly T[] array;
        internal SpanStorage(T[] array) { this.array = array; }
        public unsafe ref U At<U>(int offset)
        {
            fixed (T* origin = array) return ref *(U*)((byte*)origin + offset);
        }
    }
    internal sealed class StringStorage : ISpanStorage
    {
        internal readonly string text;
        internal StringStorage(string text) { this.text = text; }
        public unsafe ref U At<U>(int offset)
        {
            fixed (char* origin = text) return ref *(U*)((byte*)origin + offset);
        }
    }

    public unsafe struct Span<T>
    {
        // start counts elements for T[] and bytes for reinterpreted storage.
        readonly object owner;
        readonly int start;
        readonly T* pointer;
        public int Length { get; }
        internal string Text => (owner as StringStorage)?.text;
        internal bool IsArray => owner is T[] || (owner == null && pointer == null && Length == 0);
        internal ArraySegment<T> Data => owner is T[] a ? new ArraySegment<T>(a, start, Length) :
            IsArray ? default : throw new InvalidOperationException("An array-backed span is required.");
        public Span(T[] a) : this(a, 0, a == null ? 0 : a.Length) { }
        public Span(T[] a, int start, int length)
        {
            if (a != null && !typeof(T).IsValueType && a.GetType() != typeof(T[])) throw new ArrayTypeMismatchException();
            int size = a == null ? 0 : a.Length;
            if ((uint)start > (uint)size || (uint)length > (uint)(size - start)) throw new ArgumentOutOfRangeException();
            owner = a;
            this.start = start;
            Length = length;
        }
        public Span(void* pointer, int length)
        {
            SpanElement<T>.Width();
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
            this.pointer = (T*)pointer;
            Length = length;
        }
        internal Span(ISpanStorage storage, int offset, int length)
        {
            owner = storage;
            start = offset;
            Length = length;
        }
        internal Span<U> Cast<U>()
        {
            int from = SpanElement<T>.Width(), to = SpanElement<U>.Width();
            int count = checked((int)((long)Length * from / to));
            if (owner == null) return new Span<U>(pointer, count);
            if (owner is T[] a) return new Span<U>(new SpanStorage<T>(a), checked(start * from), count);
            return new Span<U>((ISpanStorage)owner, start, count);
        }
        public static Span<T> Empty => default;
        public Enumerator GetEnumerator() => new Enumerator(this);
        public struct Enumerator
        {
            Span<T> span;
            int index;
            internal Enumerator(Span<T> span) { this.span = span; index = -1; }
            public bool MoveNext() => ++index < span.Length;
            public ref T Current => ref span[index];
        }
        public bool IsEmpty => Length == 0;
        internal T ReadValue(int index) => this[index];
        internal void WriteValue(int index, T value) => this[index] = value;
        public ref T this[int index]
        {
            get
            {
                if ((uint)index >= (uint)Length) throw new IndexOutOfRangeException();
                if (owner == null) return ref pointer[index];
                if (owner is T[] a) return ref a[start + index];
                return ref ((ISpanStorage)owner).At<T>(checked(start + index * sizeof(T)));
            }
        }
        public ref T GetPinnableReference()
        {
            if (Length == 0) return ref *(T*)null;
            return ref this[0];
        }
        internal ref T GetReference()
        {
            if (owner == null) return ref *pointer;
            if (owner is T[] array)
            {
                if (start < array.Length) return ref array[start];
                fixed (T* p = array) return ref p[start];
            }
            return ref ((ISpanStorage)owner).At<T>(start);
        }
        public static bool operator ==(Span<T> a, Span<T> b)
        {
            if (a.Length != b.Length) return false;
            fixed (T* x = &a.GetReference(), y = &b.GetReference()) return x == y;
        }
        public static bool operator !=(Span<T> a, Span<T> b) => !(a == b);
        public override bool Equals(object obj) => throw new NotSupportedException();
        public override int GetHashCode() => throw new NotSupportedException();
        public Span<T> Slice(int offset) => Slice(offset, Length - offset);
        public Span<T> Slice(int offset, int count)
        {
            if ((uint)offset > (uint)Length || (uint)count > (uint)(Length - offset)) throw new ArgumentOutOfRangeException();
            if (owner == null) return pointer == null && Length == 0 ? default : new Span<T>(pointer + offset, count);
            if (owner is T[] a) return new Span<T>(a, start + offset, count);
            return new Span<T>((ISpanStorage)owner, checked(start + offset * sizeof(T)), count);
        }
        public void Clear()
        {
            if (owner is T[] a) Array.Clear(a, start, Length);
            else Fill(default);
        }
        public void Fill(T value)
        {
            for (int i = 0; i < Length; i++) this[i] = value;
        }
        public void CopyTo(Span<T> destination)
        {
            if (!TryCopyTo(destination)) throw new ArgumentException("Destination is too short.");
        }
        public bool TryCopyTo(Span<T> destination)
        {
            if (Length > destination.Length) return false;
            if (Length == 0) return true;
            if (owner is T[] a && destination.owner is T[] b)
                Array.Copy(a, start, b, destination.start, Length);
            else
            {
                SpanElement<T>.Width();
                fixed (T* src = &this[0], dst = &destination[0])
                    ILBackport.NativeBytes.Move(src, dst, checked((long)Length * sizeof(T)));
            }
            return true;
        }
        public T[] ToArray()
        {
            T[] result = new T[Length];
            CopyTo(result);
            return result;
        }
        public static implicit operator ReadOnlySpan<T>(Span<T> span) => new ReadOnlySpan<T>(span);
        public static implicit operator Span<T>(T[] array) => new Span<T>(array);
        public static implicit operator Span<T>(ArraySegment<T> segment) =>
            new Span<T>(segment.Array, segment.Offset, segment.Count);
        public override string ToString()
        {
            if (typeof(T) != typeof(char)) return base.ToString();
            if (Length == 0) return string.Empty;
            fixed (T* source = &this[0]) return new string((char*)source, 0, Length);
        }
    }
}

#endif
#if NATIVE_SPANS || NETSTANDARD2_0 && NATIVE_ALLOC
namespace System.Runtime.CompilerServices
{
    // Also available to CLR 2 assemblies emitting ref readonly return metadata.
    public sealed class IsReadOnlyAttribute : Attribute { }
}

namespace ILBackport
{
    [System.AttributeUsage(System.AttributeTargets.Method)]
    public sealed class SpanReturnAttribute : System.Attribute
    {
        public string Original { get; }
        public SpanReturnAttribute(string original) { Original = original; }
    }

#pragma warning disable CS8500
    public static unsafe class NativeBytes
    {
        // The returned managed interior reference is tracked by the JIT.
        // Neither the view nor a raw address is stored in a heap object.
        public static ref T ViewItem<T>(ref T first, int length, int index)
        {
            if ((uint)index >= (uint)length) throw new System.IndexOutOfRangeException();
#if NETSTANDARD2_0
            // System.Memory validates that T contains no managed references.
            fixed (T* p = &first) return ref new System.Span<T>(p, length)[index];
#else
            System.SpanElement<T>.Width();
            fixed (T* p = &first) return ref p[index];
#endif
        }
        public static ref T ViewSlice<T>(ref T first, int length, int start, int count, out int size)
        {
            if ((uint)start > (uint)length || (uint)count > (uint)(length - start))
                throw new System.ArgumentOutOfRangeException();
            size = count;
            // An empty view must not keep a one-past-end interior reference.
            // Only bounds-checked operations are accepted on split views.
            if (count == 0) return ref first;
            return ref ViewItem(ref first, length, start);
        }
        public static ref T ViewTail<T>(ref T first, int length, int start, out int size) =>
            ref ViewSlice(ref first, length, start, length - start, out size);
        public static void CopyIntoView<T>(ref System.Span<T> source, ref T first, int length)
        {
            fixed (T* p = &first) source.CopyTo(new System.Span<T>(p, length));
        }
        public static void CopyReadOnlyIntoView<T>(ref System.ReadOnlySpan<T> source, ref T first, int length)
        {
            fixed (T* p = &first) source.CopyTo(new System.Span<T>(p, length));
        }

#if NATIVE_SPANS
        public static ref T AsRef<T>(void* pointer)
        {
            System.SpanElement<T>.Width();
            return ref *(T*)pointer;
        }
        public static T Read<T>(void* pointer) => AsRef<T>(pointer);
        public static void Write<T>(void* pointer, T value) => AsRef<T>(pointer) = value;
        public static ref U Reinterpret<T,U>(ref T source)
        {
            if (System.SpanElement<T>.Width() != System.SpanElement<U>.Width())
                throw new System.ArgumentException("Reinterpretation requires equal storage widths.");
            fixed (T* p = &source) return ref *(U*)p;
        }

        // Roslyn uses OffsetToStringData against CLR 2 references. Return an
        // interior byref so the caller's pinned local establishes the lifetime.
        public static ref readonly char StringReference(string text)
        {
            if (text == null) throw new System.NullReferenceException();
            fixed (char* p = text) return ref *p;
        }
        internal static void Move(void* source, void* destination, long bytes)
        {
            var s = (byte*)source;
            var d = (byte*)destination;
            if (d == s || bytes == 0) return;
            if (d > s && d - s < bytes)
                for (long i = bytes; i != 0; i--) d[i - 1] = s[i - 1];
            else
                for (long i = 0; i < bytes; i++) d[i] = s[i];
        }
        public static void MemoryCopy(void* source, void* destination, long capacity, long bytes)
        {
            if (bytes < 0 || bytes > capacity) throw new System.ArgumentOutOfRangeException(nameof(bytes));
            if (System.IntPtr.Size == 4 && bytes > uint.MaxValue) throw new System.OverflowException();
            Move(source, destination, bytes);
        }
        public static void MemoryCopyUnsigned(void* source, void* destination, ulong capacity, ulong bytes)
        {
            if (bytes > capacity) throw new System.ArgumentOutOfRangeException(nameof(bytes));
            MemoryCopy(source, destination, checked((long)bytes), (long)bytes);
        }
#endif
    }
}
#pragma warning restore CS8500
#endif
