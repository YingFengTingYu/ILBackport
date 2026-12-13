using System;
using System.Text;
using System.IO;
using System.Xml;
using System.Xml.Linq;
using System.Runtime.CompilerServices;

namespace System
{
#if !NETSTANDARD2_0
    public struct ValueTuple<A, B>
    {
        public A Item1; public B Item2;
        public ValueTuple(A a, B b) { Item1 = a; Item2 = b; }
    }
    public struct ValueTuple<A, B, C>
    {
        public A Item1; public B Item2; public C Item3;
        public ValueTuple(A a, B b, C c) { Item1 = a; Item2 = b; Item3 = c; }
    }
    public struct ValueTuple<A, B, C, D>
    {
        public A Item1; public B Item2; public C Item3; public D Item4;
        public ValueTuple(A a, B b, C c, D d) { Item1 = a; Item2 = b; Item3 = c; Item4 = d; }
    }
    public struct ValueTuple<A, B, C, D, E>
    {
        public A Item1; public B Item2; public C Item3; public D Item4; public E Item5;
        public ValueTuple(A a, B b, C c, D d, E e) { Item1 = a; Item2 = b; Item3 = c; Item4 = d; Item5 = e; }
    }
#endif
    public static class MathF
    {
        public static float Atan2(float y, float x) => (float)Math.Atan2(y, x);
        public static float Sqrt(float v) => (float)Math.Sqrt(v);
        public static float IEEERemainder(float a, float b) => (float)Math.IEEERemainder(a, b);
    }
}
#if !NETSTANDARD2_0
namespace System.Threading
{
    public static class Volatile
    {
        public static void Write<T>(ref T field, T value) where T : class { Interlocked.Exchange(ref field, value); }
        public static T Read<T>(ref T field) where T : class => Interlocked.CompareExchange(ref field, null, null);
    }
}
#endif
namespace System.Runtime.CompilerServices
{
    public static class IsExternalInit { }
    public struct DefaultInterpolatedStringHandler
    {
        readonly StringBuilder text;
        readonly IFormatProvider provider;
        public DefaultInterpolatedStringHandler(int n, int count) : this(n, count, null) { }
        public DefaultInterpolatedStringHandler(int n, int count, IFormatProvider p)
        {
            text = new StringBuilder(n + count * 8);
            provider = p;
        }
        public void AppendLiteral(string s) => text.Append(s);
        public void AppendFormatted(string s) => text.Append(s);
        public void AppendFormatted<T>(T t) => AppendFormatted(t, null);
        public void AppendFormatted<T>(T t, string format)
        {
            if (t is IFormattable f) text.Append(f.ToString(format, provider));
            else text.Append(t);
        }
        public void AppendFormatted(ReadOnlySpan<char> s) => text.Append(s.ToString());
        public string ToStringAndClear() { string r = text.ToString(); text.Length = 0; return r; }
    }
}
namespace ILBackport
{
    public static class Library
    {
        public static string Create(IFormatProvider provider, ref DefaultInterpolatedStringHandler handler) => handler.ToStringAndClear();
        public static void ThrowIfNegativeOrZero<T>(T x, string name) where T : IComparable<T>
        {
            if (x.CompareTo(default) <= 0) throw new ArgumentOutOfRangeException(name);
        }
        public static void ThrowIfNull(object x, string name) { if (x == null) throw new ArgumentNullException(name); }
        public static int Clamp(int x, int a, int b) => a > b ? throw new ArgumentException() : x < a ? a : x > b ? b : x;
        public static float Clamp(float x, float a, float b) => a > b ? throw new ArgumentException() : x < a ? a : x > b ? b : x;
        public static double Clamp(double x, double a, double b) => a > b ? throw new ArgumentException() : x < a ? a : x > b ? b : x;
        public static TimeSpan FromSeconds(double seconds)
        {
            double ticks = seconds * TimeSpan.TicksPerSecond;
            if (double.IsNaN(ticks)) throw new ArgumentException();
            if (ticks > long.MaxValue || ticks < long.MinValue) throw new OverflowException();
            return ticks == long.MaxValue ? TimeSpan.MaxValue : TimeSpan.FromTicks((long)ticks);
        }
        public static TimeSpan FromMilliseconds(long ms) => TimeSpan.FromTicks(checked(ms * TimeSpan.TicksPerMillisecond));
        public static double TotalSeconds(ref TimeSpan t) => (double)t.Ticks / TimeSpan.TicksPerSecond;
        public static ulong DoubleToUInt64Bits(double d) => (ulong)BitConverter.DoubleToInt64Bits(d);
        public static long BigMul(long a, long b, out long low)
        {
            var product = (UInt128)((Int128)a * b);
            low = (long)product.Lo;
            return (long)product.Hi;
        }
        public static ValueTuple<long, long> DivRem(long a, long b) => new ValueTuple<long, long>(a / b, a % b);
        static class Arrays<T> { internal static readonly T[] Zero = new T[0]; }
        public static T[] Empty<T>() => Arrays<T>.Zero;
        // CLR 2 uses quicksort even for tiny arrays. Match modern small-array ordering
        // for standings where equal gate distance can compare as -1 in both directions.
        public static void Sort<T>(T[] values, Comparison<T> compare)
        {
            if (values.Length > 16) { Array.Sort(values, compare); return; }
            if (values.Length < 2) return;
            if (values.Length <= 3)
            {
                SwapIfGreater(values, 0, 1, compare);
                if (values.Length == 3)
                {
                    SwapIfGreater(values, 0, 2, compare);
                    SwapIfGreater(values, 1, 2, compare);
                }
                return;
            }
            for (int i = 1; i < values.Length; i++)
            {
                T item = values[i];
                int j = i;
                while (j > 0 && compare(item, values[j - 1]) < 0) { values[j] = values[j - 1]; j--; }
                values[j] = item;
            }
        }
        static void SwapIfGreater<T>(T[] items, int a, int b, Comparison<T> compare)
        {
            if (compare(items[a], items[b]) > 0) { T t = items[a]; items[a] = items[b]; items[b] = t; }
        }
        public static void Fill<T>(T[] a, T value) { for (int i = 0; i < a.Length; i++) a[i] = value; }
        public static string[] Split(string s, char separator, StringSplitOptions flags)
        {
            var values = s.Split(new[] { separator });
            int len = 0;
            foreach (var item in values)
            {
                string value = ((int)flags & 2) != 0 ? item.Trim() : item;
                if (value.Length != 0 || ((int)flags & 1) == 0) values[len++] = value;
            }
            Array.Resize(ref values, len);
            return values;
        }
        public static bool TryParse(string s, IFormatProvider provider, out double result) =>
            double.TryParse(s, System.Globalization.NumberStyles.Float | System.Globalization.NumberStyles.AllowThousands, provider, out result);
        public static Span<T> AsSpan<T>(T[] values, Range range)
        {
            int n = values == null ? 0 : values.Length;
            int start = range.Start.GetOffset(n);
            return new Span<T>(values).Slice(start, range.End.GetOffset(n) - start);
        }
        public static int Parse(ReadOnlySpan<char> s, IFormatProvider p) => int.Parse(s.ToString(), p);
        public static bool TypeEquals(Type a, Type b) => object.Equals(a, b);
        public static XElement Load(Stream s)
        {
#if NETSTANDARD2_0
            using(var xml=XmlReader.Create(s,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit})) return XElement.Load(xml);
#else
            using (var xml = XmlReader.Create(s, new XmlReaderSettings { ProhibitDtd = true })) return XElement.Load(xml);
#endif
        }
    }
}
