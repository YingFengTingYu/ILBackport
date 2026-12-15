#if !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;
using System.Collections.Generic;
using System.Globalization;

namespace System
{
    public static class AppContext
    {
        static readonly Dictionary<string,bool> switches = new Dictionary<string,bool>();
        public static bool TryGetSwitch(string name, out bool enabled)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            if (name.Length == 0) throw new ArgumentException(nameof(name));
            lock (switches) return switches.TryGetValue(name, out enabled);
        }
        public static void SetSwitch(string name, bool enabled)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            if (name.Length == 0) throw new ArgumentException(nameof(name));
            lock (switches) switches[name] = enabled;
        }
    }

    public abstract class FormattableString : IFormattable
    {
        public abstract string Format { get; }
        public abstract int ArgumentCount { get; }
        public abstract object GetArgument(int index);
        public abstract object[] GetArguments();
        public abstract string ToString(IFormatProvider provider);
        public override string ToString() => ToString(CultureInfo.CurrentCulture);
        string IFormattable.ToString(string format, IFormatProvider provider) => ToString(provider);
        public static string Invariant(FormattableString value) =>
            (value ?? throw new ArgumentNullException(nameof(value))).ToString(CultureInfo.InvariantCulture);
    }

    public static partial class MemoryExtensions
    {
        public static int ToUpper(ReadOnlySpan<char> input, Span<char> output, CultureInfo culture) =>
            CopyCase(input.ToString().ToUpper(culture ?? CultureInfo.CurrentCulture), output);
        public static int ToLower(ReadOnlySpan<char> input, Span<char> output, CultureInfo culture) =>
            CopyCase(input.ToString().ToLower(culture ?? CultureInfo.CurrentCulture), output);
        static int CopyCase(string text, Span<char> output)
        {
            if (output.Length < text.Length) return -1;
            for (int i = 0; i < text.Length; i++) output[i] = text[i];
            return text.Length;
        }
        public static Span<T> AsSpan<T>(ArraySegment<T> a) => new Span<T>(a.Array, a.Offset, a.Count);
        public static Memory<T> AsMemory<T>(ArraySegment<T> a) => new Memory<T>(a.Array, a.Offset, a.Count);
        public static ReadOnlyMemory<char> AsMemory(string text) => AsMemory(text, 0, text?.Length ?? 0);
        public static ReadOnlyMemory<char> AsMemory(string text, int start) => AsMemory(text, start, (text?.Length ?? 0) - start);
        public static ReadOnlyMemory<char> AsMemory(string text, int start, int length) =>
#if NATIVE_SPANS
            new Memory<char>(text, start, length);
#else
            new ReadOnlyMemory<char>(text?.ToCharArray(), start, length);
#endif
        public static void CopyTo<T>(T[] a, Span<T> b) => new Span<T>(a).CopyTo(b);
        public static bool SequenceEqual<T>(Span<T> a, ReadOnlySpan<T> b) => SequenceEqual((ReadOnlySpan<T>)a, b);
        public static bool StartsWith<T>(Span<T> a, ReadOnlySpan<T> b) => StartsWith((ReadOnlySpan<T>)a, b);
        public static int IndexOf<T>(Span<T> a, T item) => IndexOf((ReadOnlySpan<T>)a, item);
        public static int IndexOfAny<T>(ReadOnlySpan<T> input, T a, T b, T c)
        {
            var eq = EqualityComparer<T>.Default;
            for (int i = 0; i < input.Length; i++)
                if (eq.Equals(input[i], a) || eq.Equals(input[i], b) || eq.Equals(input[i], c)) return i;
            return -1;
        }
        public static int IndexOfAny<T>(ReadOnlySpan<T> input, ReadOnlySpan<T> values)
        {
            for (int i = 0; i < input.Length; i++)
                if (IndexOf(values, input[i]) >= 0) return i;
            return -1;
        }
    }
}

namespace System.Runtime.CompilerServices
{
    public static class FormattableStringFactory
    {
        sealed class Value(string format, object[] args) : FormattableString
        {
            public override string Format => format;
            public override int ArgumentCount => args.Length;
            public override object[] GetArguments() => args;
            public override object GetArgument(int index) => args[index];
            public override string ToString(IFormatProvider provider) => string.Format(provider, format, args);
        }
        public static FormattableString Create(string format, params object[] args) =>
            new Value(format ?? throw new ArgumentNullException(nameof(format)), args ?? throw new ArgumentNullException(nameof(args)));
    }
}

namespace ILBackport
{
    public static partial class Library
    {
#if !WP7
        public static System.Runtime.CompilerServices.StrongBox<T> NewStrongBox<T>() =>
            new System.Runtime.CompilerServices.StrongBox<T>(default);
        public static IntPtr AddBytes(IntPtr p, int count) =>
            IntPtr.Size == 4 ? new IntPtr(unchecked(p.ToInt32() + count)) : new IntPtr(unchecked(p.ToInt64() + count));
        public static IntPtr SubtractBytes(IntPtr p, int count) =>
            IntPtr.Size == 4 ? new IntPtr(unchecked(p.ToInt32() - count)) : new IntPtr(unchecked(p.ToInt64() - count));
#if NATIVE_SPANS
        public static unsafe string GetString(System.Text.Encoding encoding, byte* bytes, int count)
        {
            if (encoding == null) throw new NullReferenceException();
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            if (count == 0) return string.Empty;
            int length = encoding.GetCharCount(bytes, count);
            if (length == 0) return string.Empty;
            char[] chars = new char[length];
            fixed (char* output = chars)
                return new string(chars, 0, encoding.GetChars(bytes, count, output, length));
        }
#endif
#endif
        public static bool TypeNotEquals(Type a, Type b) => !object.Equals(a, b);
        public static string Format(IFormatProvider provider, string format, object a) => string.Format(provider, format, new[] { a });
        public static string Format(IFormatProvider provider, string format, object a, object b) => string.Format(provider, format, new[] { a, b });
        public static string Format(IFormatProvider provider, string format, object a, object b, object c) => string.Format(provider, format, new[] { a, b, c });
        public static string Join(string separator, object[] items)
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            var strings = new string[items.Length];
            for (int i = 0; i < items.Length; i++) strings[i] = items[i]?.ToString();
            return string.Join(separator, strings);
        }
    }
}
#endif
