using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;

namespace System.Collections.Generic
{
    public sealed class ReferenceEqualityComparer : IEqualityComparer<object>
    {
        private ReferenceEqualityComparer() { }
        public static ReferenceEqualityComparer Instance { get; } = new ReferenceEqualityComparer();
        public new bool Equals(object a, object b) => ReferenceEquals(a, b);
        public int GetHashCode(object value) => RuntimeHelpers.GetHashCode(value);
    }
}

namespace ILBackport
{
    public struct InvocationListEnumerator<T> where T : Delegate
    {
        readonly Delegate[] list;
        int index;
        internal InvocationListEnumerator(T callback)
        {
            list = callback?.GetInvocationList();
            index = -1;
        }
        public InvocationListEnumerator<T> GetEnumerator() => this;
        public bool MoveNext() => list != null && ++index < list.Length;
        public T Current => (T)list[index];
    }

    public static partial class Library
    {
#if NATIVE_SPANS || NETSTANDARD2_0 && NATIVE_ALLOC
        public static unsafe int ReadScoped(Stream stream, ref byte data, int count)
        {
            if (stream == null) throw new NullReferenceException();
            fixed (byte* p = &data) return Read(stream, new Span<byte>(p, count));
        }
        public static unsafe void WriteScoped(Stream stream, ref byte data, int count)
        {
            if (stream == null) throw new NullReferenceException();
            fixed (byte* p = &data) Write(stream, new ReadOnlySpan<byte>(p, count));
        }
#endif
        public static InvocationListEnumerator<T> EnumerateInvocationList<T>(T callback) where T : Delegate =>
            new InvocationListEnumerator<T>(callback);
        public static bool IsDefined<T>(T value) where T : struct => Enum.IsDefined(typeof(T), value);
        public static string Join(char separator, ReadOnlySpan<string> values) => string.Join(separator.ToString(), values.ToArray());
        public static bool TryParse(ReadOnlySpan<char> text, NumberStyles style, IFormatProvider provider, out ushort result) =>
            ushort.TryParse(text.ToString(), style, provider, out result);
        public static int HashChars(ReadOnlySpan<char> text) => text.ToString().GetHashCode();
        public static TimeSpan GetElapsedTime(long start, long end) =>
            TimeSpan.FromTicks((long)((end - start) * ((double)TimeSpan.TicksPerSecond / Stopwatch.Frequency)));
        public static ValueTuple<double, double> SinCos(double angle) =>
            new ValueTuple<double, double>(Math.Sin(angle), Math.Cos(angle));
        public static Half UInt16BitsToHalf(ushort value) => new Half(value);
        public static IEnumerable<T> DistinctBy<T,K>(IEnumerable<T> values, Func<T,K> key)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            if (key == null) throw new ArgumentNullException(nameof(key));
            return Distinct();
            IEnumerable<T> Distinct()
            {
                var used = new HashSet<K>();
                foreach (var item in values) if (used.Add(key(item))) yield return item;
            }
        }
        public static string TrimEndingDirectorySeparator(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            char last = path[path.Length - 1];
            if (last != Path.DirectorySeparatorChar && last != Path.AltDirectorySeparatorChar) return path;
            return Path.GetPathRoot(path).Length == path.Length ? path : path.Substring(0, path.Length - 1);
        }
        public static Dictionary<K,V> ToDictionary<K,V>(IEnumerable<KeyValuePair<K,V>> source)
        {
            var result = new Dictionary<K,V>();
            foreach (var pair in source) result.Add(pair.Key, pair.Value);
            return result;
        }
        public static T[] GetSubArray<T>(T[] array, Range range)
        {
            if (array == null) throw new ArgumentNullException(nameof(array));
            int start = range.Start.GetOffset(array.Length), end = range.End.GetOffset(array.Length);
            if (start < 0 || end < start || end > array.Length) throw new ArgumentOutOfRangeException(nameof(range));
            var items = new T[end - start];
            Array.Copy(array, start, items, 0, items.Length);
            return items;
        }
        public static string Format(string format, ReadOnlySpan<object> args) => string.Format(format, args.ToArray());
        public static double Hypot(double x, double y)
        {
            x = Math.Abs(x); y = Math.Abs(y);
            if (double.IsInfinity(x) || double.IsInfinity(y)) return double.PositiveInfinity;
            double m = Math.Max(x, y);
            if (m == 0) return 0;
            double r = Math.Min(x, y) / m;
            return m * Math.Sqrt(1 + r * r);
        }
        public static float Hypot(float x, float y) => (float)Hypot((double)x, y);
    }
}

#if !NETSTANDARD2_1
namespace System.Security.Cryptography
{
    public static class CryptographicOperations
    {
        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
        public static bool FixedTimeEquals(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
        {
            if (left.Length != right.Length) return false;
            int difference = 0;
            for (int i = 0; i < left.Length; i++) difference |= left[i] ^ right[i];
            return difference == 0;
        }
    }
}
#endif
