using System;
using System.Collections.Generic;
using System.Text;
using System.Linq;
using System.IO;

namespace ILBackport
{
    public static partial class Library
    {
        public static T ReadEmbedded<T>(string name, Func<ReadOnlyMemory<byte>, T> parse)
        {
            using var stream = typeof(Library).Assembly.GetManifestResourceStream("ILBackport.Resources." + name);
            if (stream == null) throw new FileNotFoundException(name);
            byte[] data = new byte[checked((int)stream.Length)];
            int read = 0;
            while (read < data.Length)
            {
                int n = stream.Read(data, read, data.Length - read);
                if (n <= 0) throw new EndOfStreamException();
                read += n;
            }
            return parse(data);
        }

        public static long Clamp(long value, long min, long max) =>
            min > max ? throw new ArgumentException() : value < min ? min : value > max ? max : value;
        public static decimal Clamp(decimal value, decimal min, decimal max) =>
            min > max ? throw new ArgumentException() : value < min ? min : value > max ? max : value;
        public static bool IsAsciiDigit(char c) => (uint)(c - '0') <= 9;
        public static bool IsAsciiLetter(char c) => (uint)((c | 32) - 'a') <= 25;
        public static bool IsAsciiLetterOrDigit(char c) => IsAsciiDigit(c) || IsAsciiLetter(c);
        public static bool IsHighSurrogate(char c) => (uint)(c - 0xd800) < 1024;
        public static bool IsLowSurrogate(char c) => (uint)(c - 0xdc00) < 1024;
#if WP7
        public static int ConvertToUtf32(char high, char low)
        {
            if (!IsHighSurrogate(high)) throw new ArgumentOutOfRangeException("highSurrogate");
            if (!IsLowSurrogate(low)) throw new ArgumentOutOfRangeException("lowSurrogate");
            return 0x10000 + ((high - 0xd800) << 10) + (low - 0xdc00);
        }
        public static int ConvertToUtf32(string s, int index)
        {
            if (s == null) throw new ArgumentNullException("s");
            if ((uint)index >= (uint)s.Length) throw new ArgumentOutOfRangeException("index");
            char c = s[index];
            if (IsLowSurrogate(c)) throw new ArgumentException("Unexpected low surrogate.", "s");
            if (!IsHighSurrogate(c)) return c;
            if (index + 1 == s.Length || !IsLowSurrogate(s[index + 1]))
                throw new ArgumentException("Unpaired high surrogate.", "s");
            return ConvertToUtf32(c, s[index + 1]);
        }
#endif
        public static string Concat(ReadOnlySpan<char> a, ReadOnlySpan<char> b) => a.ToString() + b.ToString();
        public static string Concat(ReadOnlySpan<char> a, ReadOnlySpan<char> b, ReadOnlySpan<char> c) =>
            a.ToString() + b.ToString() + c.ToString();
        public static string SpanString(ReadOnlySpan<char> text) => text.ToString();
        public static StringBuilder Append(StringBuilder builder, ReadOnlySpan<char> text) => builder.Append(text.ToString());
        public static bool BuilderEquals(StringBuilder builder, ReadOnlySpan<char> text)
        {
            if (builder.Length != text.Length) return false;
            for (int i = 0; i < text.Length; i++) if (builder[i] != text[i]) return false;
            return true;
        }
        public static ReadOnlySpan<T> LiteralSpan<T>(T[] items) => new ReadOnlySpan<T>(items);
        public static bool TryParse(ReadOnlySpan<char> text, System.Globalization.NumberStyles style, IFormatProvider provider, out long result)
            => long.TryParse(text.ToString(), style, provider, out result);
        public static bool TryParse(ReadOnlySpan<char> text, System.Globalization.NumberStyles style, IFormatProvider provider, out float result)
            => float.TryParse(text.ToString(), style, provider, out result);
        public static bool TryParse(ReadOnlySpan<char> text, System.Globalization.NumberStyles style, IFormatProvider provider, out double result)
            => double.TryParse(text.ToString(), style, provider, out result);

        public static IEnumerable<T> Append<T>(IEnumerable<T> sequence, T element)
        {
            if (sequence == null) throw new ArgumentNullException(nameof(sequence));
            return AppendIterator(sequence, element);
        }
        static IEnumerable<T> AppendIterator<T>(IEnumerable<T> sequence, T element)
        {
            foreach (T item in sequence) yield return item;
            yield return element;
        }

        // Only ordinal comparisons have a fixed-width match on all target runtimes.
        public static string Replace(string text, string oldValue, string newValue, StringComparison comparison)
        {
            if (text == null) throw new NullReferenceException();
            if (oldValue == null) throw new ArgumentNullException(nameof(oldValue));
            if (oldValue.Length == 0) throw new ArgumentException("Empty search string.");
            if (comparison == StringComparison.Ordinal) return text.Replace(oldValue, newValue ?? "");
            if (comparison != StringComparison.OrdinalIgnoreCase) throw new NotSupportedException("Culture-sensitive Replace");
            int at = text.IndexOf(oldValue, 0, comparison);
            if (at < 0) return text;
            var result = new StringBuilder(text.Length);
            int pos = 0;
            do
            {
                result.Append(text, pos, at - pos);
                result.Append(newValue);
                pos = at + oldValue.Length;
                at = text.IndexOf(oldValue, pos, comparison);
            } while (at >= 0);
            return result.Append(text, pos, text.Length - pos).ToString();
        }

#if WP7
        public static double Round(double value, MidpointRounding mode)
        {
            if (mode == MidpointRounding.ToEven) return Math.Round(value);
            if (mode != MidpointRounding.AwayFromZero) throw new ArgumentOutOfRangeException(nameof(mode));
            if (value == 0 || Math.Abs(value) >= 4503599627370496d || double.IsNaN(value)) return value;
            double abs = Math.Abs(value), whole = Math.Floor(abs);
            if (abs - whole >= .5) whole++;
            return value < 0 ? -whole : whole;
        }
        public static string ConvertFromUtf32(int value)
        {
            if (value < 0 || value > 0x10ffff || value >= 0xd800 && value <= 0xdfff)
                throw new ArgumentOutOfRangeException(nameof(value));
            if (value < 0x10000) return new string((char)value, 1);
            value -= 0x10000;
            return new string(new[] { (char)(0xd800 + (value >> 10)), (char)(0xdc00 + (value & 1023)) });
        }
#endif
        public static bool TryParse(ReadOnlySpan<char> text, System.Globalization.NumberStyles style, IFormatProvider provider, out int result)
            => int.TryParse(text.ToString(), style, provider, out result);
        public static void Fill<T>(T[] array, T value, int start, int count)
        {
            if (array == null) throw new ArgumentNullException(nameof(array));
            if ((uint)start > (uint)array.Length || (uint)count > (uint)(array.Length - start))
                throw new ArgumentOutOfRangeException();
            for (int i = start; i < start + count; i++) array[i] = value;
        }
        public static HashSet<T> ToHashSet<T>(IEnumerable<T> source) => new HashSet<T>(source);
        public static IOrderedEnumerable<T> Order<T>(IEnumerable<T> source) => source.OrderBy(item => item);
        public static T[] GetValues<T>() where T : struct, Enum
        {
#if WP7
            var fields = typeof(T).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            var values = new T[fields.Length];
            var keys = new ulong[fields.Length];
            Type underlying = Enum.GetUnderlyingType(typeof(T));
            bool signed = underlying == typeof(sbyte) || underlying == typeof(short) || underlying == typeof(int) || underlying == typeof(long);
            for (int i = 0; i < fields.Length; i++)
            {
                object value = fields[i].GetValue(null);
                ulong key = signed ? unchecked((ulong)Convert.ToInt64(value)) : Convert.ToUInt64(value);
                int j = i;
                while (j > 0 && keys[j - 1] > key)
                {
                    keys[j] = keys[j - 1];
                    values[j] = values[j - 1];
                    j--;
                }
                keys[j] = key;
                values[j] = (T)value;
            }
            return values;
#else
            return (T[])Enum.GetValues(typeof(T));
#endif
        }

        public static void Reverse<T>(T[] items, int start, int count) => Array.Reverse((Array)items, start, count);
#if WP7
        public static TOut[] ConvertAll<T, TOut>(T[] items, Converter<T,TOut> convert)
        {
            if (items == null || convert == null) throw new ArgumentNullException();
            var result = new TOut[items.Length];
            for (int i = 0; i < result.Length; i++) result[i] = convert(items[i]);
            return result;
        }

        public static Encoding Ascii { get; } = new AsciiCodec();
        sealed class AsciiCodec : Encoding
        {
            static int Check(Array data, int start, int count)
            {
                if (data == null) throw new ArgumentNullException();
                if ((uint)start > (uint)data.Length || (uint)count > (uint)(data.Length - start))
                    throw new ArgumentOutOfRangeException();
                return count;
            }
            public override int GetMaxByteCount(int count) => count < 0 ? throw new ArgumentOutOfRangeException() : checked(count + 1);
            public override int GetMaxCharCount(int count) => count < 0 ? throw new ArgumentOutOfRangeException() : count;
            public override int GetCharCount(byte[] data, int start, int count) => Check(data, start, count);
            public override int GetByteCount(char[] data, int start, int count) => Check(data, start, count);
            public override int GetChars(byte[] data, int start, int count, char[] result, int at)
            {
                Check(data, start, count);
                Check(result, at, count);
                for (int i = 0; i < count; i++) result[at + i] = data[start + i] < 128 ? (char)data[start + i] : '?';
                return count;
            }
            public override int GetBytes(char[] data, int start, int count, byte[] result, int at)
            {
                Check(data, start, count);
                Check(result, at, count);
                for (int i = 0; i < count; i++) result[at + i] = (byte)(data[start + i] < 128 ? data[start + i] : '?');
                return count;
            }
        }
#endif
    }
}
