#if NATIVE_SPANS
using System.Collections.Generic;

namespace System.Numerics
{
    // Fixed 128-bit storage. Programs that check IsHardwareAccelerated use
    // their own scalar loops. Direct byte comparisons still produce bit masks.
    public static class Vector
    {
        public static bool IsHardwareAccelerated => false;
        public static Vector<ulong> AsVectorUInt64<T>(Vector<T> value) where T : struct =>
            new Vector<ulong>(value.low, value.high);
        public static Vector<T> BitwiseOr<T>(Vector<T> a, Vector<T> b) where T : struct =>
            new Vector<T>(a.low | b.low, a.high | b.high);
        public static Vector<T> LessThan<T>(Vector<T> a, Vector<T> b) where T : struct => Vector<T>.Compare(a, b, false);
        public static Vector<T> Equals<T>(Vector<T> a, Vector<T> b) where T : struct => Vector<T>.Compare(a, b, true);
    }

#pragma warning disable CS8500 // Only primitive numeric elements are permitted.
    public unsafe struct Vector<T> where T : struct
    {
        internal ulong low, high;
        internal Vector(ulong a, ulong b) { low = a; high = b; }
        public static int Count
        {
            get
            {
                if (!typeof(T).IsPrimitive || typeof(T) == typeof(bool) || typeof(T) == typeof(char))
                    throw new NotSupportedException("Numeric elements required.");
                return 16 / sizeof(T);
            }
        }
        public static Vector<T> Zero => default;
        public Vector(T item)
        {
            Vector<T> result = default;
            for (int i = 0; i < Count; i++) ((T*)&result)[i] = item;
            this = result;
        }
        public Vector(T[] array, int index)
        {
            if (array == null) throw new ArgumentNullException(nameof(array));
            if (index < 0 || array.Length - index < Count) throw new ArgumentOutOfRangeException(nameof(index));
            Vector<T> result = default;
            for (int i = 0; i < Count; i++) ((T*)&result)[i] = array[i + index];
            this = result;
        }
        public void CopyTo(T[] array, int index)
        {
            if (array == null) throw new ArgumentNullException(nameof(array));
            if (index < 0 || array.Length - index < Count) throw new ArgumentOutOfRangeException(nameof(index));
            for (int i = 0; i < Count; i++) array[index + i] = this[i];
        }
        public T this[int i]
        {
            get
            {
                if ((uint)i >= (uint)Count) throw new IndexOutOfRangeException();
                var copy = this;
                return ((T*)&copy)[i];
            }
        }
        public bool Equals(Vector<T> other)
        {
            for (int i = 0; i < Count; i++)
                if (!EqualityComparer<T>.Default.Equals(this[i], other[i])) return false;
            return true;
        }
        internal static Vector<T> Compare(Vector<T> a, Vector<T> b, bool equal)
        {
            Vector<T> result = default;
            for (int i = 0; i < Count; i++)
            {
                T x = a[i], y = b[i];
                if (typeof(T) == typeof(float) && (float.IsNaN((float)(object)x) || float.IsNaN((float)(object)y)) ||
                    typeof(T) == typeof(double) && (double.IsNaN((double)(object)x) || double.IsNaN((double)(object)y))) continue;
                if (equal ? EqualityComparer<T>.Default.Equals(x, y) : Comparer<T>.Default.Compare(x, y) < 0)
                    for (int j = 0; j < sizeof(T); j++) ((byte*)&result)[i * sizeof(T) + j] = 255;
            }
            return result;
        }
        public static Vector<T> operator +(Vector<T> a, Vector<T> b) => Calculate(a, b, false);
        public static Vector<T> operator *(Vector<T> a, Vector<T> b) => Calculate(a, b, true);
        static Vector<T> Calculate(Vector<T> a, Vector<T> b, bool multiply)
        {
            Vector<T> result = default;
            for (int i = 0; i < Count; i++)
            {
                if (typeof(T) == typeof(float))
                {
                    float x = ((float*)&a)[i], y = ((float*)&b)[i];
                    ((float*)&result)[i] = multiply ? x * y : x + y;
                }
                else if (typeof(T) == typeof(double))
                {
                    double x = ((double*)&a)[i], y = ((double*)&b)[i];
                    ((double*)&result)[i] = multiply ? x * y : x + y;
                }
                else
                {
                    int offset = i * sizeof(T);
                    ulong x = 0, y = 0;
                    for (int j = 0; j < sizeof(T); ++j)
                    {
                        int n = offset + (BitConverter.IsLittleEndian ? sizeof(T) - j - 1 : j);
                        x = (x << 8) | ((byte*)&a)[n]; y = (y << 8) | ((byte*)&b)[n];
                    }
                    ulong bits = unchecked(multiply ? x * y : x + y);
                    for (int j = 0; j < sizeof(T); ++j)
                        ((byte*)&result)[offset + (BitConverter.IsLittleEndian ? j : sizeof(T) - j - 1)] = (byte)(bits >> (j * 8));
                }
            }
            return result;
        }
    }
#pragma warning restore CS8500
}
#endif
