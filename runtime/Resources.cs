using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

#if !NETSTANDARD2_0 && !NETSTANDARD2_1
namespace System.Runtime.ExceptionServices
{
    // CLR 2 can preserve the error object. Throwing it starts a new stack trace.
    public sealed class ExceptionDispatchInfo
    {
        readonly Exception error;
        ExceptionDispatchInfo(Exception e) => error = e ?? throw new ArgumentNullException("e");
        public static ExceptionDispatchInfo Capture(Exception e) => new ExceptionDispatchInfo(e);
        public Exception SourceException => error;
        public void Throw() { throw error; }
    }
}

namespace System.Threading.Tasks
{
    public enum TaskContinuationOptions { ExecuteSynchronously = 0x80000 }
    public sealed class TaskScheduler
    {
        TaskScheduler() { }
        public static TaskScheduler Default { get; } = new TaskScheduler();
        public static TaskScheduler Current => Default;
    }
}

#endif
namespace ILBackport
{
    // An opt-in read-only projection for an exclusively owned seekable file.
    // No OS handle escapes and the stream's sequential cursor is preserved.
#if WP7
    [PhoneType("System.Runtime", "Microsoft.Win32.SafeHandles.SafeFileHandle")]
#endif
    public sealed class PositionedReader
    {
        internal readonly Stream Source;
        internal PositionedReader(Stream source) { Source = source; }
    }
    public static partial class Library
    {
#if WP7
        public static FileNotFoundException MissingFile(string message, string name) =>
            new FileNotFoundException(message + " " + name);
#endif
        public static PositionedReader BorrowReader(FileStream source)
        {
            if (source == null) throw new NullReferenceException();
            if (!source.CanSeek || !source.CanRead) throw new NotSupportedException("A seekable input file is required.");
            return new PositionedReader(source);
        }
        public static int ReadAt(PositionedReader reader, Span<byte> target, long offset)
        {
            if (reader == null) throw new ArgumentNullException("reader");
            if (offset < 0) throw new ArgumentOutOfRangeException("offset");
            var file = reader.Source;
            lock (file)
            {
                long position = file.Position;
                try { file.Position = offset; return Read(file, target); }
                finally { file.Position = position; }
            }
        }
#if !WP7
        public static string BaseDirectory => AppDomain.CurrentDomain.BaseDirectory;
        public static string ProcessPath
        {
            get { using (var process = Process.GetCurrentProcess()) return process.MainModule.FileName; }
        }
#else
        public static System.Globalization.CultureInfo GetCultureInfo(string name) =>
            System.Globalization.CultureInfo.ReadOnly(new System.Globalization.CultureInfo(name));
        public static bool Exists<T>(T[] values, Predicate<T> predicate)
        {
            if (values == null || predicate == null) throw new ArgumentNullException();
            foreach (T value in values) if (predicate(value)) return true;
            return false;
        }
#endif
#if !NETSTANDARD2_0 && !NETSTANDARD2_1
        public static Span<byte> RecordBytes<T>(Span<T> values, int stride, Action<T, float[], int> write)
        {
            var buffer = new float[checked(values.Length * stride)];
            for (int i = 0; i < values.Length; i++) write(values[i], buffer, i * stride);
            return ToBytes(buffer);
        }
#endif
        public static TimeSpan GetElapsedTime(long start) =>
            TimeSpan.FromTicks((long)((Stopwatch.GetTimestamp() - start) * ((double)TimeSpan.TicksPerSecond / Stopwatch.Frequency)));
        public static StringBuilder Clear(StringBuilder value) { value.Length = 0; return value; }
        public static void CopyTo(Stream source, Stream destination) => CopyTo(source, destination, 81920);
        public static void WriteSpan(BinaryWriter writer, ReadOnlySpan<byte> data)
        {
#if NETSTANDARD2_0 || NETSTANDARD2_1
            var a = new ArraySegment<byte>(data.ToArray());
#elif NATIVE_SPANS
            var a = data.IsArray ? data.Data : new ArraySegment<byte>(data.ToArray());
#else
            var a = data.Data;
#endif
            writer.Write(a.Array ?? new byte[0], a.Offset, a.Count);
        }
        public static byte[] Sha256(ReadOnlySpan<byte> data)
        {
#if NETSTANDARD2_0 || NETSTANDARD2_1
            var a = new ArraySegment<byte>(data.ToArray());
#elif NATIVE_SPANS
            var a = data.IsArray ? data.Data : new ArraySegment<byte>(data.ToArray());
#else
            var a = data.Data;
#endif
            using (var h = new SHA256Managed()) return h.ComputeHash(a.Array ?? new byte[0], a.Offset, a.Count);
        }
        public static int Sha256(ReadOnlySpan<byte> data, Span<byte> target)
        {
            if (target.Length < 32) throw new ArgumentException("SHA-256 requires 32 bytes");
            new ReadOnlySpan<byte>(Sha256(data)).CopyTo(target);
            return 32;
        }
        static string Hex(ReadOnlySpan<byte> data, string alphabet)
        {
            var text = new char[checked(data.Length * 2)];
            for (int i = 0; i < data.Length; i++)
            {
                text[i*2] = alphabet[data[i] >> 4];
                text[i*2+1] = alphabet[data[i] & 15];
            }
            return new string(text);
        }
        public static string ToHexStringLower(ReadOnlySpan<byte> data) => Hex(data, "0123456789abcdef");
        public static string ToHexString(ReadOnlySpan<byte> data) => Hex(data, "0123456789ABCDEF");
        public static string ToHexString(byte[] data) => ToHexString(new ReadOnlySpan<byte>(data ?? throw new ArgumentNullException("data")));
        static int Digit(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            int n = (c | 32) - 'a';
            if ((uint)n < 6) return n + 10;
            throw new FormatException();
        }
        public static byte[] FromHexString(string value)
        {
            if (value == null) throw new ArgumentNullException("value");
            if (value.Length % 2 != 0) throw new FormatException();
            var bytes = new byte[value.Length / 2];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)(Digit(value[i*2])*16 + Digit(value[i*2+1]));
            return bytes;
        }
        public static T MinBy<T,K>(IEnumerable<T> source, Func<T,K> selector)
        {
            if (source == null || selector == null) throw new ArgumentNullException();
            using (var items = source.GetEnumerator())
            {
                if (!items.MoveNext())
                {
                    if ((object)default(T) == null) return default(T);
                    throw new InvalidOperationException("Sequence contains no elements");
                }
                T best = items.Current;
                K key = selector(best);
                while (items.MoveNext())
                {
                    K candidate = selector(items.Current);
                    if ((object)candidate == null || ((object)key != null && Comparer<K>.Default.Compare(candidate, key) >= 0)) continue;
                    best = items.Current;
                    key = candidate;
                }
                return best;
            }
        }
    }
}
