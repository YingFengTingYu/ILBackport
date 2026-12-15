#if NATIVE_SPANS
using System.Collections.Generic;

namespace System
{
    // Shared CLR 2 span overloads. Keep mutable and read-only searches on the
    // same implementation, including empty sequences and overlapping slices.
    public static partial class MemoryExtensions
    {
        public static Span<T> AsSpan<T>(ArraySegment<T> a, int start) => AsSpan(a).Slice(start);
        public static Span<T> AsSpan<T>(ArraySegment<T> a, int start, int count) => AsSpan(a).Slice(start, count);
        public static Memory<T> AsMemory<T>(ArraySegment<T> a, int start) => AsMemory(a).Slice(start);
        public static Memory<T> AsMemory<T>(ArraySegment<T> a, int start, int count) => AsMemory(a).Slice(start, count);
        public static void CopyTo<T>(T[] source, Memory<T> target) => new Span<T>(source).CopyTo(target.Span);
        public static int IndexOf<T>(Span<T> a, ReadOnlySpan<T> value) => IndexOf((ReadOnlySpan<T>)a, value);
        public static int LastIndexOf<T>(Span<T> a, T value) => LastIndexOf((ReadOnlySpan<T>)a, value);
        public static int LastIndexOf<T>(Span<T> a, ReadOnlySpan<T> value) => LastIndexOf((ReadOnlySpan<T>)a, value);
        public static bool EndsWith<T>(Span<T> a, ReadOnlySpan<T> value) => EndsWith((ReadOnlySpan<T>)a, value);
        public static int SequenceCompareTo<T>(Span<T> a, ReadOnlySpan<T> b) where T : IComparable<T> =>
            SequenceCompareTo((ReadOnlySpan<T>)a, b);
        public static int IndexOfAny<T>(Span<T> s, T a, T b) => IndexOfAny((ReadOnlySpan<T>)s, a, b);
        public static int IndexOfAny<T>(Span<T> s, T a, T b, T c) => IndexOfAny((ReadOnlySpan<T>)s, a, b, c);
        public static int IndexOfAny<T>(Span<T> s, ReadOnlySpan<T> values) => IndexOfAny((ReadOnlySpan<T>)s, values);
        public static int LastIndexOfAny<T>(Span<T> s, T a, T b) => LastIndexOfAny((ReadOnlySpan<T>)s, a, b);
        public static int LastIndexOfAny<T>(Span<T> s, T a, T b, T c) => LastIndexOfAny((ReadOnlySpan<T>)s, a, b, c);
        public static int LastIndexOfAny<T>(Span<T> s, ReadOnlySpan<T> values) => LastIndexOfAny((ReadOnlySpan<T>)s, values);
        public static int LastIndexOfAny<T>(ReadOnlySpan<T> s, T a, T b)
        {
            var eq = EqualityComparer<T>.Default;
            for (int i = s.Length - 1; i >= 0; --i)
                if (eq.Equals(s[i], a) || eq.Equals(s[i], b)) return i;
            return -1;
        }
        public static int LastIndexOfAny<T>(ReadOnlySpan<T> s, T a, T b, T c)
        {
            var eq = EqualityComparer<T>.Default;
            for (int i = s.Length - 1; i >= 0; --i)
                if (eq.Equals(s[i], a) || eq.Equals(s[i], b) || eq.Equals(s[i], c)) return i;
            return -1;
        }
        public static int LastIndexOfAny<T>(ReadOnlySpan<T> s, ReadOnlySpan<T> values)
        {
            for (int i = s.Length - 1; i >= 0; --i)
                if (IndexOf(values, s[i]) >= 0) return i;
            return -1;
        }
        public static void Reverse<T>(Span<T> span)
        {
            for (int i = 0, j = span.Length - 1; i < j; ++i, --j)
            {
                T temp = span[i];
                span[i] = span[j];
                span[j] = temp;
            }
        }
        public static bool Overlaps<T>(Span<T> a, ReadOnlySpan<T> b) => Overlaps((ReadOnlySpan<T>)a, b);
        public static bool Overlaps<T>(Span<T> a, ReadOnlySpan<T> b, out int offset) =>
            Overlaps((ReadOnlySpan<T>)a, b, out offset);
#pragma warning disable CS8500
        public static unsafe bool Overlaps<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, out int offset)
        {
            offset = 0;
            if (a.IsEmpty || b.IsEmpty) return false;
            fixed (T* x = &a[0], y = &b[0])
            {
                if (x >= y + b.Length || y >= x + a.Length) return false;
                long bytes = (byte*)y - (byte*)x;
                if (bytes % sizeof(T) != 0) throw new ArgumentException("Misaligned overlap.");
                offset = checked((int)(bytes / sizeof(T)));
                return true;
            }
        }
#pragma warning restore CS8500
        public static int BinarySearch<T>(Span<T> values, IComparable<T> search) =>
            BinarySearch<T,IComparable<T>>(values, search);
        public static int BinarySearch<T>(ReadOnlySpan<T> values, IComparable<T> search) =>
            BinarySearch<T,IComparable<T>>(values, search);
        public static int BinarySearch<T,TComparable>(Span<T> values, TComparable search) where TComparable : IComparable<T> =>
            BinarySearch((ReadOnlySpan<T>)values, search);
        public static int BinarySearch<T,TComparer>(Span<T> values, T item, TComparer comparer) where TComparer : IComparer<T> =>
            BinarySearch((ReadOnlySpan<T>)values, item, comparer);
        public static int BinarySearch<T,TComparer>(ReadOnlySpan<T> values, T item, TComparer comparer) where TComparer : IComparer<T>
        {
            if (comparer == null) throw new ArgumentNullException(nameof(comparer));
            int low = 0, high = values.Length - 1;
            while (low <= high)
            {
                int mid = low + (high - low) / 2, order = comparer.Compare(item, values[mid]);
                if (order == 0) return mid;
                if (order > 0) low = mid + 1; else high = mid - 1;
            }
            return ~low;
        }
        public static ReadOnlySpan<char> TrimStart(ReadOnlySpan<char> text, char c)
        {
            int start = 0;
            while (start < text.Length && text[start] == c) ++start;
            return text.Slice(start);
        }
        public static ReadOnlySpan<char> TrimEnd(ReadOnlySpan<char> text, ReadOnlySpan<char> chars)
        {
            if (chars.IsEmpty) return TrimEnd(text);
            int end = text.Length;
            while (end > 0 && IndexOf(chars, text[end - 1]) >= 0) --end;
            return text.Slice(0, end);
        }
        public static ReadOnlySpan<char> Trim(ReadOnlySpan<char> text, ReadOnlySpan<char> chars) =>
            TrimEnd(TrimStart(text, chars), chars);
        public static bool IsWhiteSpace(ReadOnlySpan<char> text) => TrimStart(text).IsEmpty;
        public static bool Contains(ReadOnlySpan<char> text, ReadOnlySpan<char> value, StringComparison mode) =>
            IndexOf(text, value, mode) >= 0;
        public static int CompareTo(ReadOnlySpan<char> a, ReadOnlySpan<char> b, StringComparison mode) =>
            string.Compare(a.ToString(), b.ToString(), mode);
        public static int ToLowerInvariant(ReadOnlySpan<char> text, Span<char> target)
        {
            if (Overlaps<char>(text, target)) throw new InvalidOperationException("Overlapping spans");
            return CopyCase(text.ToString().ToLowerInvariant(), target);
        }
    }
}
#endif
