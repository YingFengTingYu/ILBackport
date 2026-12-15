using System;
using System.Globalization;
using System.Buffers;

#if !NETSTANDARD2_0 && !NETSTANDARD2_1
namespace System.Buffers
{
    public enum OperationStatus { Done, DestinationTooSmall, NeedMoreData, InvalidData }
}
#endif
namespace System.Text
{
    public struct Rune
    {
        public int Value { get; }
        public bool IsBmp => Value < 0x10000;
        public int Utf16SequenceLength => IsBmp ? 1 : 2;
        public static Rune ReplacementChar => new Rune(0xfffd);
        public static bool IsValid(int n) => (uint)n <= 0x10ffff && (uint)(n - 0xd800) >= 0x800;
        public Rune(int value)
        {
            if (!IsValid(value)) throw new ArgumentOutOfRangeException();
            Value = value;
        }
        public Rune(char c) : this((int)c) { }
        public static Rune ToUpperInvariant(Rune rune)
        {
            string upper = rune.ToString().ToUpperInvariant();
#if WP7
            return upper.Length == 1 ? new Rune(upper[0]) :
                new Rune(((upper[0] - 0xd800) << 10) + upper[1] - 0xdc00 + 0x10000);
#else
            return new Rune(char.ConvertToUtf32(upper, 0));
#endif
        }
        public static UnicodeCategory GetUnicodeCategory(Rune r) => CharUnicodeInfo.GetUnicodeCategory(r.ToString(), 0);
        public int EncodeToUtf16(Span<char> dest)
        {
            if (dest.Length < Utf16SequenceLength) throw new ArgumentException();
            if (IsBmp) dest[0] = (char)Value;
            else
            {
                dest[0] = (char)(0xd800 + ((Value - 65536) >> 10));
                dest[1] = (char)(0xdc00 + (Value & 1023));
            }
            return Utf16SequenceLength;
        }
        public override string ToString()
        {
            var data = new char[Utf16SequenceLength];
            EncodeToUtf16(data);
            return new string(data);
        }
        public static OperationStatus DecodeFromUtf16(ReadOnlySpan<char> input, out Rune value, out int count)
        {
            value = ReplacementChar;
            count = 0;
            if (input.IsEmpty) return OperationStatus.NeedMoreData;
            char c = input[0];
            count = 1;
            if (IsValid(c)) value = new Rune(c);
            else if (c >= 0xdc00) return OperationStatus.InvalidData;
            else if (input.Length < 2) return OperationStatus.NeedMoreData;
            else if ((uint)(input[1] - 0xdc00) >= 1024) return OperationStatus.InvalidData;
            else
            {
                value = new Rune(65536 + ((c - 0xd800) << 10) + (input[1] - 0xdc00));
                count = 2;
            }
            return OperationStatus.Done;
        }
        public static OperationStatus DecodeLastFromUtf16(ReadOnlySpan<char> input, out Rune value, out int count)
        {
            int n = input.Length;
            if (n == 0) return DecodeFromUtf16(input, out value, out count);
            int start = n - 1;
            if (n > 1 && (uint)(input[n - 1] - 0xdc00) < 1024 && (uint)(input[n - 2] - 0xd800) < 1024) start--;
            return DecodeFromUtf16(input.Slice(start), out value, out count);
        }
    }
#if NETSTANDARD2_0 || NETSTANDARD2_1
    public ref struct SpanRuneEnumerator
#else
    public struct SpanRuneEnumerator : IDisposable
#endif
    {
        ReadOnlySpan<char> remaining;
        public Rune Current { get; private set; }
        public SpanRuneEnumerator(ReadOnlySpan<char> value) { remaining = value; Current = default; }
        public SpanRuneEnumerator GetEnumerator() => this;
        public void Dispose() { }
        public bool MoveNext()
        {
            if (remaining.IsEmpty) return false;
            Rune.DecodeFromUtf16(remaining, out Rune rune, out int length);
            Current = rune;
            remaining = remaining.Slice(length);
            return true;
        }
    }
    public struct StringRuneEnumerator : Collections.Generic.IEnumerable<Rune>, Collections.Generic.IEnumerator<Rune>
    {
        readonly char[] input;
        int index;
        public Rune Current { get; private set; }
        public StringRuneEnumerator(string value) { input = value.ToCharArray(); index = 0; Current = default; }
        public StringRuneEnumerator GetEnumerator() => this;
        Collections.Generic.IEnumerator<Rune> Collections.Generic.IEnumerable<Rune>.GetEnumerator() => this;
        Collections.IEnumerator Collections.IEnumerable.GetEnumerator() => this;
        object Collections.IEnumerator.Current => Current;
        void Collections.IEnumerator.Reset() { index = 0; Current = default; }
        public void Dispose() { }
        public bool MoveNext()
        {
            if (index == input.Length) return false;
            Rune.DecodeFromUtf16(new ReadOnlySpan<char>(input, index, input.Length - index), out Rune rune, out int length);
            Current = rune;
            index += length;
            return true;
        }
    }
}
