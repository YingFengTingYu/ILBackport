using System;
using System.Text;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using System.Xml.Linq;
using System.Runtime.CompilerServices;

namespace System
{
#if !NETSTANDARD2_0 && !NETSTANDARD2_1
    public struct ValueTuple<A, B> : IComparable<ValueTuple<A, B>>
    {
        public int CompareTo(ValueTuple<A, B> other)
        {
            int result = Comparer<A>.Default.Compare(Item1, other.Item1);
            if (result == 0) result = Comparer<B>.Default.Compare(Item2, other.Item2);
            return result;
        }
        public A Item1; public B Item2;
        public ValueTuple(A a, B b) { Item1 = a; Item2 = b; }
        public override string ToString() => "(" + Item1 + ", " + Item2 + ")";
    }
    public struct ValueTuple<A, B, C> : IComparable<ValueTuple<A, B, C>>
    {
        public int CompareTo(ValueTuple<A, B, C> other)
        {
            int result = Comparer<A>.Default.Compare(Item1, other.Item1);
            if (result == 0) result = Comparer<B>.Default.Compare(Item2, other.Item2);
            if (result == 0) result = Comparer<C>.Default.Compare(Item3, other.Item3);
            return result;
        }
        public A Item1; public B Item2; public C Item3;
        public ValueTuple(A a, B b, C c) { Item1 = a; Item2 = b; Item3 = c; }
        public override string ToString() => "(" + Item1 + ", " + Item2 + ", " + Item3 + ")";
    }
    public struct ValueTuple<A, B, C, D> : IComparable<ValueTuple<A, B, C, D>>
    {
        public int CompareTo(ValueTuple<A, B, C, D> other)
        {
            int result = Comparer<A>.Default.Compare(Item1, other.Item1);
            if (result == 0) result = Comparer<B>.Default.Compare(Item2, other.Item2);
            if (result == 0) result = Comparer<C>.Default.Compare(Item3, other.Item3);
            if (result == 0) result = Comparer<D>.Default.Compare(Item4, other.Item4);
            return result;
        }
        public A Item1; public B Item2; public C Item3; public D Item4;
        public ValueTuple(A a, B b, C c, D d) { Item1 = a; Item2 = b; Item3 = c; Item4 = d; }
        public override string ToString() => "(" + Item1 + ", " + Item2 + ", " + Item3 + ", " + Item4 + ")";
    }
    public struct ValueTuple<A, B, C, D, E> : IComparable<ValueTuple<A,B,C,D,E>>
    {
        public int CompareTo(ValueTuple<A,B,C,D,E> other)
        {
            int c = Collections.Generic.Comparer<A>.Default.Compare(Item1, other.Item1);
            if (c == 0) c = Collections.Generic.Comparer<B>.Default.Compare(Item2, other.Item2);
            if (c == 0) c = Collections.Generic.Comparer<C>.Default.Compare(Item3, other.Item3);
            if (c == 0) c = Collections.Generic.Comparer<D>.Default.Compare(Item4, other.Item4);
            return c == 0 ? Collections.Generic.Comparer<E>.Default.Compare(Item5, other.Item5) : c;
        }
        public A Item1; public B Item2; public C Item3; public D Item4; public E Item5;
        public ValueTuple(A a, B b, C c, D d, E e) { Item1 = a; Item2 = b; Item3 = c; Item4 = d; Item5 = e; }
        public override string ToString() => "(" + Item1 + ", " + Item2 + ", " + Item3 + ", " + Item4 + ", " + Item5 + ")";
    }
    public struct ValueTuple<A, B, C, D, E, F>
    {
        public A Item1; public B Item2; public C Item3; public D Item4; public E Item5; public F Item6;
        public ValueTuple(A a, B b, C c, D d, E e, F f) { Item1 = a; Item2 = b; Item3 = c; Item4 = d; Item5 = e; Item6 = f; }
        public override string ToString() => "(" + Item1 + ", " + Item2 + ", " + Item3 + ", " + Item4 + ", " + Item5 + ", " + Item6 + ")";
    }
#endif
#if NETSTANDARD2_1
    internal static class SingleMath
#else
    public static class MathF
#endif
    {
        public static float Abs(float x) => Math.Abs(x);
        public static float Round(float x) => (float)Math.Round(x);
#if WP7
        public static float Round(float x, MidpointRounding mode)
        {
            if (mode == MidpointRounding.ToEven) return Round(x);
            if (mode != MidpointRounding.AwayFromZero) throw new ArgumentOutOfRangeException(nameof(mode));
            return (float)(x < 0 ? Math.Ceiling((double)x - .5) : Math.Floor((double)x + .5));
        }
#else
        public static float Round(float x, MidpointRounding mode) => (float)Math.Round(x, mode);
#endif
        public static float BitDecrement(float x)
        {
            if (float.IsNaN(x) || float.IsNegativeInfinity(x)) return x;
            if (x == 0) return -float.Epsilon;
            int bits = BitConverter.ToInt32(BitConverter.GetBytes(x), 0);
            return BitConverter.ToSingle(BitConverter.GetBytes(bits + (bits < 0 ? 1 : -1)), 0);
        }
        public static float Floor(float x) => (float)Math.Floor(x);
        public static float Ceiling(float x) => (float)Math.Ceiling(x);
        public static float Cos(float x) => (float)Math.Cos(x);
        public static float Sin(float x) => (float)Math.Sin(x);
        public static float Pow(float x, float y) => (float)Math.Pow(x, y);
        public static float Exp(float x) => (float)Math.Exp(x);
        public static float Cbrt(float x) => (float)(x < 0 ? -Math.Pow(-x, 1d / 3) : Math.Pow(x, 1d / 3));
        public static float Log2(float x) => (float)(Math.Log(x) / Math.Log(2));
        public static float Max(float a, float b) => Math.Max(a, b);
        public static float Min(float a, float b) => Math.Min(a, b);
        public static float CopySign(float v, float sign) => BitConverter.DoubleToInt64Bits(sign) < 0 ? -Math.Abs(v) : Math.Abs(v);
        public static ValueTuple<float,float> SinCos(float x) => new ValueTuple<float,float>(Sin(x), Cos(x));
        public static float Atan2(float y, float x) => (float)Math.Atan2(y, x);
        public static float Sqrt(float v) => (float)Math.Sqrt(v);
        public static float IEEERemainder(float a, float b) => (float)Math.IEEERemainder(a, b);
    }
}
#if !NETSTANDARD2_0 && !NETSTANDARD2_1
namespace System.Threading
{
    public static class Volatile
    {
        public static long Read(ref long field) => Interlocked.CompareExchange(ref field, 0L, 0L);
        public static void Write(ref long field, long value) => Interlocked.Exchange(ref field, value);
#if WP7
        // The phone has no double Interlocked overload. Pair all accesses to
        // this overload under the same lock so a 32-bit reader cannot tear.
        static readonly object doubleLock = new object();
        public static double Read(ref double field) { lock (doubleLock) return field; }
        public static void Write(ref double field, double value) { lock (doubleLock) field = value; }
#else
        public static double Read(ref double field) => Interlocked.CompareExchange(ref field, 0d, 0d);
        public static void Write(ref double field, double value) => Interlocked.Exchange(ref field, value);
#endif
        public static void Write(ref bool field, bool value) { Thread.MemoryBarrier(); field = value; }
        public static bool Read(ref bool field) { bool value = field; Thread.MemoryBarrier(); return value; }
        public static int Read(ref int field) => Interlocked.CompareExchange(ref field, 0, 0);
        public static void Write(ref int field, int value) => Interlocked.Exchange(ref field, value);
        public static void Write<T>(ref T field, T value) where T : class { Interlocked.Exchange(ref field, value); }
        public static T Read<T>(ref T field) where T : class => Interlocked.CompareExchange(ref field, null, null);
        public static T ReadArray<T>(T[] items, int index) where T : class
        {
            // A covariant array permits reads but not a writable T&. Acquire
            // after the reference load without taking the element's address.
            T value = items[index];
            return Interlocked.CompareExchange(ref value, null, null);
        }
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
    public interface ISpanReader { int Read(Span<byte> buffer); }
    public interface ISpanWriter { void Write(ReadOnlySpan<byte> buffer); }

    public static partial class Library
    {
#if WP7
        public static Sequence<T> ToList<T>(System.Collections.Generic.IEnumerable<T> items) => new Sequence<T>(items);
#endif
#if !NETSTANDARD2_0 && !NETSTANDARD2_1
        public static IList<T> SegmentAsList<T>(ArraySegment<T> segment) => new SegmentList<T>(segment);
#endif
        public static string Create(IFormatProvider provider, ref DefaultInterpolatedStringHandler handler) => handler.ToStringAndClear();
        public static void ThrowIfNegativeOrZero<T>(T x, string name) where T : IComparable<T>
        {
            if (x.CompareTo(default) <= 0) throw new ArgumentOutOfRangeException(name);
        }
        public static bool TryAdd<K,V>(Dictionary<K,V> items, K key, V value)
        {
            if (items.ContainsKey(key)) return false;
            items.Add(key, value);
            return true;
        }
        public static bool TryPeek<T>(Stack<T> items, out T value)
        {
            if (items.Count == 0) { value = default; return false; }
            value = items.Peek();
            return true;
        }
        public static bool TryPop<T>(Stack<T> items, out T value)
        {
            if (items.Count == 0) { value = default; return false; }
            value = items.Pop();
            return true;
        }
        public static bool TryPeek<T>(Queue<T> items, out T value)
        {
            if (items.Count == 0) { value = default; return false; }
            value = items.Peek();
            return true;
        }
        public static bool TryDequeue<T>(Queue<T> items, out T value)
        {
            if (items.Count == 0) { value = default; return false; }
            value = items.Dequeue();
            return true;
        }
        public static string GetString(Encoding encoding, ReadOnlySpan<byte> bytes)
        {
#if NETSTANDARD2_0 || NETSTANDARD2_1
            return encoding.GetString(bytes.ToArray());
#else
            if (!bytes.IsArray) return encoding.GetString(bytes.ToArray(), 0, bytes.Length);
            return encoding.GetString(bytes.Data.Array ?? Empty<byte>(), bytes.Data.Offset, bytes.Length);
#endif
        }
        public static StringRuneEnumerator EnumerateRunes(string text) => new StringRuneEnumerator(text);
        public static SpanRuneEnumerator EnumerateRunes(ReadOnlySpan<char> text) => new SpanRuneEnumerator(text);
        public static System.Collections.Generic.Dictionary<K,V> DictionaryFrom<K,V>(
            System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<K,V>> source,
            System.Collections.Generic.IEqualityComparer<K> comparer)
        {
            if (source == null) throw new ArgumentNullException();
            var result = new System.Collections.Generic.Dictionary<K,V>(comparer);
            foreach (var kv in source) result.Add(kv.Key, kv.Value);
            return result;
        }
        public static ReadOnlySpan<byte> Bytes(string encoded, int size)
        {
            byte[] bytes = Convert.FromBase64String(encoded);
            return new ReadOnlySpan<byte>(bytes, 0, size);
        }
        public static ReadOnlySpan<T> Data<T>(RuntimeFieldHandle handle, int length)
        {
            T[] items = new T[length];
            RuntimeHelpers.InitializeArray(items, handle);
            return new ReadOnlySpan<T>(items);
        }
        public static T[] AllocateUninitializedArray<T>(int n, bool pinned)
        {
            if (pinned) throw new NotSupportedException("Pinned arrays are unavailable.");
            return new T[n];
        }
        public static bool IsNullOrWhiteSpace(string s)
        {
            if (s != null) foreach (char ch in s) if (!char.IsWhiteSpace(ch)) return false;
            return true;
        }
        public static bool Contains(string s, char c) => s.IndexOf(c) >= 0;
        public static bool Contains(string s, string c, StringComparison comparison) => s.IndexOf(c, comparison) >= 0;
        public static bool StartsWith(string s, char c) => s.Length != 0 && s[0] == c;
        public static bool EndsWith(string s, char c) => s.Length != 0 && s[s.Length - 1] == c;
#if !NETSTANDARD2_0 && !NETSTANDARD2_1
        public static ReadOnlySpan<float> MatrixValues(System.Numerics.Matrix4x4 matrix) => matrix.Elements();
        public static ReadOnlySpan<byte> FloatBytes(ReadOnlySpan<float> source)
        {
            var bytes = new byte[checked(source.Length * 4)];
#if NATIVE_SPANS
            source.View.Cast<byte>().CopyTo(bytes);
#else
            if (bytes.Length > 0) Buffer.BlockCopy(source.Data.Array, checked(source.Data.Offset * 4), bytes, 0, bytes.Length);
#endif
            return bytes;
        }
        public static Span<byte> ToBytes(Span<float> source)
        {
            var bytes = new byte[checked(source.Length * 4)];
            WriteBytes(bytes, source);
            return bytes;
        }
        public static Span<float> ToFloats(Span<byte> source)
        {
            var values = new float[source.Length / 4];
            WriteFloats(values, source);
            return values;
        }
        public static void WriteFloats(Span<float> dest, Span<byte> source)
        {
            if (dest.Length == 0) return;
#if NATIVE_SPANS
            source.Cast<float>().Slice(0, dest.Length).CopyTo(dest);
#else
            Buffer.BlockCopy(source.Data.Array, source.Data.Offset, dest.Data.Array, checked(dest.Data.Offset * 4), checked(dest.Length * 4));
#endif
        }
        public static void WriteBytes(Span<byte> dest, Span<float> source)
        {
            if (source.Length == 0) return;
#if NATIVE_SPANS
            source.Cast<byte>().CopyTo(dest);
#else
            Buffer.BlockCopy(source.Data.Array, checked(source.Data.Offset * 4), dest.Data.Array, dest.Data.Offset, checked(source.Length * 4));
#endif
        }
#endif
        public static void Enter(object gate, ref bool taken)
        {
            if (taken) throw new ArgumentException(nameof(taken));
            System.Threading.Monitor.Enter(gate);
            taken = true;
        }
        public static void DelayAndWait(int milliseconds) => System.Threading.Thread.Sleep(milliseconds);
        public static string Trim(string s, char c) => s.Trim(new[] { c });
        public static string TrimEnd(string s, char c) => s.TrimEnd(new[] { c });
        public static string TrimStart(string s, char c) => s.TrimStart(new[] { c });
        public static void ValidateBufferArguments(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0 || count > buffer.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
        }
        public static void ValidateCopyToArguments(Stream destination, int bufferSize)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (bufferSize < 1) throw new ArgumentOutOfRangeException(nameof(bufferSize));
            if (!destination.CanWrite) throw new NotSupportedException();
        }
        public static void CopyTo(Stream source, Stream destination, int bufferSize)
        {
            ValidateCopyToArguments(destination, bufferSize);
            byte[] buffer = new byte[bufferSize];
            int n;
            while ((n = source.Read(buffer, 0, buffer.Length)) != 0) destination.Write(buffer, 0, n);
        }
        public static void Write(Stream s, ReadOnlySpan<byte> bytes)
        {
            if (s is ISpanWriter writer) { writer.Write(bytes); return; }
            BaseWrite(s, bytes);
        }
        public static void BaseWrite(Stream s, ReadOnlySpan<byte> bytes)
        {
#if NETSTANDARD2_1
            s.Write(bytes);
#elif NETSTANDARD2_0
            var b = bytes.ToArray();
            s.Write(b, 0, b.Length);
#else
            if (!bytes.IsArray) { s.Write(bytes.ToArray(), 0, bytes.Length); return; }
            s.Write(bytes.Data.Array ?? Empty<byte>(), bytes.Data.Offset, bytes.Length);
#endif
        }
        public static int Read(Stream s, Span<byte> bytes)
        {
            if (s is ISpanReader reader) return reader.Read(bytes);
            return BaseRead(s, bytes);
        }
        public static int BaseRead(Stream s, Span<byte> bytes)
        {
#if NETSTANDARD2_1
            return s.Read(bytes);
#elif NETSTANDARD2_0
            var b = new byte[bytes.Length];
            int n = s.Read(b, 0, b.Length);
            new Span<byte>(b, 0, n).CopyTo(bytes);
            return n;
#else
            if (!bytes.IsArray)
            {
                var temp = new byte[bytes.Length];
                int read = s.Read(temp, 0, temp.Length);
                new Span<byte>(temp, 0, read).CopyTo(bytes);
                return read;
            }
            return s.Read(bytes.Data.Array ?? Empty<byte>(), bytes.Data.Offset, bytes.Length);
#endif
        }
        public static void ReadExactly(Stream s, byte[] bytes, int offset, int count) => ReadExactly(s, new Span<byte>(bytes, offset, count));
        public static void ReadExactly(Stream s, Span<byte> bytes)
        {
            while (!bytes.IsEmpty)
            {
                int n = Read(s, bytes);
                if (n == 0) throw new EndOfStreamException();
                bytes = bytes.Slice(n);
            }
        }
        public static double Truncate(double x) => x < 0 ? Math.Ceiling(x) : Math.Floor(x);
        public static float Lerp(float a, float b, float amount) => a * (1 - amount) + b * amount;
        public static bool IsFinite(float x) => !float.IsNaN(x) && !float.IsInfinity(x);
        public static bool IsFinite(double x) => !double.IsNaN(x) && !double.IsInfinity(x);
        public static int get_CurrentManagedThreadId() => System.Threading.Thread.CurrentThread.ManagedThreadId;
        public static void ThrowIf(bool condition, object target)
        {
            if (condition) throw new ObjectDisposedException(target == null ? null : target.GetType().FullName);
        }
        public static void ThrowIfNullOrEmpty(string s, string name)
        {
            ThrowIfNull(s, name);
            if (s.Length == 0) throw new ArgumentException("Empty string", name);
        }
        public static void ThrowIfNullOrWhiteSpace(string s, string name)
        {
            ThrowIfNull(s, name);
            if (s.Trim().Length == 0) throw new ArgumentException("Blank string", name);
        }
        public static void ThrowIfNegative<T>(T value, string name) where T : IComparable<T>
        {
            if (value.CompareTo(default) < 0) throw new ArgumentOutOfRangeException(name);
        }
        public static void ThrowIfZero<T>(T value, string name) where T : IComparable<T>
        {
            if (value.CompareTo(default) == 0) throw new ArgumentOutOfRangeException(name);
        }
        public static void ThrowIfLessThan<T>(T value, T limit, string name) where T : IComparable<T>
        {
            if (value.CompareTo(limit) < 0) throw new ArgumentOutOfRangeException(name);
        }
        public static void ThrowIfGreaterThan<T>(T value, T limit, string name) where T : IComparable<T>
        {
            if (value.CompareTo(limit) > 0) throw new ArgumentOutOfRangeException(name);
        }
        public static void ThrowIfGreaterThanOrEqual<T>(T value, T limit, string name) where T : IComparable<T>
        {
            if (value.CompareTo(limit) >= 0) throw new ArgumentOutOfRangeException(name);
        }
        public static void ThrowIfNull(object x, string name) { if (x == null) throw new ArgumentNullException(name); }
        public static int Clamp(int x, int a, int b) => a > b ? throw new ArgumentException() : x < a ? a : x > b ? b : x;
        public static float Clamp(float x, float a, float b) => a > b ? throw new ArgumentException() : x < a ? a : x > b ? b : x;
        public static double Clamp(double x, double a, double b) => a > b ? throw new ArgumentException() : x < a ? a : x > b ? b : x;
        public static TimeSpan FromMinutes(long minutes) => TimeSpan.FromTicks(checked(minutes*TimeSpan.TicksPerMinute));
        public static TimeSpan FromSeconds(long seconds) => TimeSpan.FromTicks(checked(seconds*TimeSpan.TicksPerSecond));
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
#if NETSTANDARD2_0 || NETSTANDARD2_1 || WP7
            using(var xml=XmlReader.Create(s,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit})) return XElement.Load(xml);
#else
            using (var xml = XmlReader.Create(s, new XmlReaderSettings { ProhibitDtd = true })) return XElement.Load(xml);
#endif
        }
    }
}
