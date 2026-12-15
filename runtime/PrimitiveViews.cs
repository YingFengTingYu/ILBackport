#if !NATIVE_SPANS && !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;

namespace System
{
    public partial struct Span<T>
    {
        static class Primitive
        {
            [ThreadStatic] internal static T[] Cell;
            internal static readonly int Size =
                typeof(T) == typeof(byte) || typeof(T) == typeof(sbyte) ? 1 :
                typeof(T) == typeof(short) || typeof(T) == typeof(ushort) ? 2 :
                typeof(T) == typeof(int) || typeof(T) == typeof(uint) || typeof(T) == typeof(float) ? 4 :
                typeof(T) == typeof(long) || typeof(T) == typeof(ulong) || typeof(T) == typeof(double) ? 8 : 0;
        }

        static int Width => Primitive.Size != 0 ? Primitive.Size :
            throw new NotSupportedException("Expected a fixed-width numeric primitive.");
        int ByteOffset => start < 0 ? ~start : checked(start * Width);

        Span(Array array, int start, int count)
        {
            this.array = array;
            this.start = start;
            Length = count;
        }

        internal Span<U> Project<U>()
        {
            int width = Span<U>.Width;
            int length = checked(Length * Width) / width;
            if (array == null) return default;
            int offset = ByteOffset;
            // Recover a real byref-capable segment on aligned round trips.
            if (array is U[] typed && offset % width == 0)
                return new Span<U>(typed, offset / width, length);
            return new Span<U>(array, ~offset, length);
        }

        internal bool Overlaps(Span<T> other, bool aligned, out int offset)
        {
            offset = 0;
            if (Length == 0 || other.Length == 0 || !ReferenceEquals(array, other.array)) return false;
            int scale = start < 0 || other.start < 0 ? Width : 1;
            int delta = scale == 1 && start >= 0 && other.start >= 0 ? other.start - start : other.ByteOffset - ByteOffset;
            if (delta >= (long)Length * scale || delta <= -(long)other.Length * scale) return false;
            if (aligned && delta % scale != 0) throw new ArgumentException("Misaligned overlap.");
            offset = delta / scale;
            return true;
        }

        // One cell per thread and primitive, never a copy of the source.
        // There is no user callback between BlockCopy and the typed read/write.
        internal T ReadValue(int index)
        {
            if ((uint)index >= (uint)Length) throw new IndexOutOfRangeException();
            if (start >= 0) return Typed[start + index];
            var cell = Primitive.Cell ?? (Primitive.Cell = new T[1]);
            Buffer.BlockCopy(array, ByteOffset + index * Width, cell, 0, Width);
            return cell[0];
        }

        internal void WriteValue(int index, T value)
        {
            if ((uint)index >= (uint)Length) throw new IndexOutOfRangeException();
            if (start >= 0) { Typed[start + index] = value; return; }
            var cell = Primitive.Cell ?? (Primitive.Cell = new T[1]);
            cell[0] = value;
            Buffer.BlockCopy(cell, 0, array, ByteOffset + index * Width, Width);
        }
    }
}

namespace ILBackport
{
    public static partial class Library
    {
        public static Span<U> Project<T,U>(Span<T> source) => source.Project<U>();
        public static ReadOnlySpan<U> ProjectReadOnly<T,U>(ReadOnlySpan<T> source) => source.View.Project<U>();

        // Capture the evaluated address before the RHS runs, including its
        // bounds check. No managed reference to a temporary ever leaves here.
        public struct Element<T>
        {
            internal readonly Span<T> View;
            internal readonly int Index;
            internal Element(Span<T> view, int index)
            {
                if ((uint)index >= (uint)view.Length) throw new IndexOutOfRangeException();
                View = view;
                Index = index;
            }
        }
        public static Element<T> ElementAt<T>(ref Span<T> span, int index) => new Element<T>(span, index);
        public static Element<T> ReadOnlyElementAt<T>(ref ReadOnlySpan<T> span, int index) => new Element<T>(span.View, index);
        public static T ReadProjected<T>(ReadOnlySpan<T> span, int index) => span.View.ReadValue(index);
        public static T LoadElement<T>(Element<T> address) => address.View.ReadValue(address.Index);
        public static void StoreElement<T>(Element<T> address, T value) => address.View.WriteValue(address.Index, value);
    }
}
#endif
