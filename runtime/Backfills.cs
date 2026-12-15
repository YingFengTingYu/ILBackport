#if !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace ILBackport
{
    public static partial class Library
    {
        public static bool IsDefined<T>(T value) where T : struct => Enum.IsDefined(typeof(T), value);

        public static bool HasFlag(Enum value, Enum flag)
        {
            if (value == null) throw new NullReferenceException();
            if (flag == null) throw new ArgumentNullException(nameof(flag));
            if (value.GetType() != flag.GetType()) throw new ArgumentException("Flag must be of the same enum type.");
            ulong Bits(Enum e)
            {
                try { return Convert.ToUInt64(e); }
                catch (OverflowException) { return unchecked((ulong)Convert.ToInt64(e)); }
            }
            ulong mask = Bits(flag);
            return (Bits(value) & mask) == mask;
        }
        public static string Join(string separator, IEnumerable<string> values) =>
            string.Join(separator, new List<string>(values ?? throw new ArgumentNullException(nameof(values))).ToArray());
        public static string Join(char separator, ReadOnlySpan<string> values) => string.Join(separator.ToString(), values.ToArray());
        public static bool TryParse(ReadOnlySpan<char> text, NumberStyles style, IFormatProvider provider, out ushort result) =>
            ushort.TryParse(text.ToString(), style, provider, out result);
        public static int HashChars(ReadOnlySpan<char> text) => text.ToString().GetHashCode();
        public static TimeSpan GetElapsedTime(long start, long end) =>
            TimeSpan.FromTicks((long)((end - start) * ((double)TimeSpan.TicksPerSecond / Stopwatch.Frequency)));
        public static ValueTuple<double, double> SinCos(double angle) =>
            new ValueTuple<double, double>(Math.Sin(angle), Math.Cos(angle));
        public static Half UInt16BitsToHalf(ushort value) => new Half(value);
        public static string Join<T>(char separator, IEnumerable<T> values)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            var text = new System.Text.StringBuilder();
            bool first = true;
            foreach (var value in values)
            {
                if (!first) text.Append(separator);
                text.Append(value);
                first = false;
            }
            return text.ToString();
        }
        public static ReadOnlySpan<char> StringView(string value) => MemoryExtensions.AsSpan(value);
        public static bool IsIOS() => false;
        public static bool IsBrowser() => false;
        public static bool TryParse(ReadOnlySpan<char> text, out int value) => int.TryParse(text.ToString(), out value);
        public static string AppendChar(ReadOnlySpan<char> prefix, ref char last) => prefix.ToString() + last;
#if WP7
        public static int DivRem(int dividend, int divisor, out int remainder)
        {
            int quotient = dividend / divisor;
            remainder = dividend % divisor;
            return quotient;
        }
#endif
#if !WP7
        public static NumberFormatInfo NumberFormat(CultureInfo culture)
        {
            try { return culture.NumberFormat; }
            catch (NotSupportedException) when (culture.IsNeutralCulture)
            {
                var specific = CultureInfo.CreateSpecificCulture(culture.Name).NumberFormat;
                return culture.IsReadOnly ? NumberFormatInfo.ReadOnly(specific) : specific;
            }
        }
#endif
        public static int GetBytes(System.Text.Encoding encoding, ReadOnlySpan<char> source, Span<byte> destination)
        {
            var data = encoding.GetBytes(source.ToString());
            new Span<byte>(data).CopyTo(destination);
            return data.Length;
        }
#if !WP7
        public static int EnsureListCapacity<T>(List<T> list, int capacity)
        {
            if (list == null) throw new NullReferenceException();
            if (capacity < 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            if (list.Capacity < capacity)
            {
                int size = list.Capacity == 0 ? 4 : (int)Math.Min(MaxArrayLength, (long)list.Capacity * 2);
                list.Capacity = Math.Max(size, capacity);
            }
            return list.Capacity;
        }
#endif
        public static Dictionary<K,V> SnapshotDictionary<K,V>(Dictionary<K,V> source) =>
            source.Count == 0 ? source : new Dictionary<K,V>(source, source.Comparer);
        sealed class LockedRandom : Random
        {
            readonly object gate = new object();
            public override int Next() { lock (gate) return base.Next(); }
            public override int Next(int maxValue) { lock (gate) return base.Next(maxValue); }
            public override int Next(int minValue, int maxValue) { lock (gate) return base.Next(minValue, maxValue); }
            public override double NextDouble() { lock (gate) return base.NextDouble(); }
            public override void NextBytes(byte[] bytes) { lock (gate) base.NextBytes(bytes); }
        }
        static class RandomHolder { internal static readonly Random Instance = new LockedRandom(); }
        public static Random SharedRandom() => RandomHolder.Instance;
        public static long NextInt64(Random random, long maximum)
        {
            if (random == null) throw new NullReferenceException();
            if (maximum < 0) throw new ArgumentOutOfRangeException(nameof(maximum));
            if (maximum <= 1) return 0;
            // Random.Next() excludes int.MaxValue. Discard an incomplete
            // bucket before combining samples, then reject the final tail.
            long Bits(int bits)
            {
                int mask = (1 << bits) - 1, sample;
                do { sample = random.Next(); } while (sample >= (int.MaxValue & ~mask));
                return sample & mask;
            }
            ulong n = (ulong)maximum, range = 1UL << 63, limit = range - range % n;
            ulong value;
            do { value = (ulong)((Bits(21) << 42) | (Bits(21) << 21) | Bits(21)); } while (value >= limit);
            return (long)(value % n);
        }
#if !WP7
        public static bool IsWindows() => Environment.OSVersion.Platform == PlatformID.Win32NT;
#else
        public static bool IsWindows() => false; // No Win32 desktop APIs on Windows Phone.
        public static DateTime LastWriteTimeUtc(FileSystemInfo file) => file.LastWriteTime.ToUniversalTime();
#endif
        public static int MaxArrayLength => 0x7fffffc7;
        public static void Move(string source, string destination, bool overwrite)
        {
            if (!overwrite) { File.Move(source, destination); return; }
            if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
            { File.Move(source, destination); return; }
            try { File.Move(source, destination); }
            catch (IOException)
            {
                if (!File.Exists(destination)) throw;
#if WP7
                // File.Replace is absent. Keep a recoverable copy until the
                // rename succeeds. The pair of renames is not crash-atomic.
                if (!File.Exists(source)) throw;
                var backup = destination + "." + Guid.NewGuid().ToString("N");
                File.Move(destination, backup);
                try { File.Move(source, destination); }
                catch { File.Move(backup, destination); throw; }
                File.Delete(backup);
#else
                File.Replace(source, destination, null);
#endif
            }
        }
#if !WP7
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
        public static string ToBase64String(ReadOnlySpan<byte> value, Base64FormattingOptions options) =>
            Convert.ToBase64String(value.ToArray(), options);
#endif
        public static long ToUnixTimeMilliseconds(ref DateTimeOffset value) =>
            value.UtcDateTime.Ticks / TimeSpan.TicksPerMillisecond - 62135596800000L;
        public static string Combine(string a, string b, string c) => Path.Combine(Path.Combine(a, b), c);
        public static IEnumerable<FileInfo> EnumerateFiles(DirectoryInfo root, string pattern)
        {
            if (root == null) throw new NullReferenceException();
            if (pattern == null) throw new ArgumentNullException(nameof(pattern));
            return Files();
            IEnumerable<FileInfo> Files()
            {
                foreach (var file in root.GetFiles(pattern)) yield return file;
            }
        }
#if !WP7
        public static IEnumerable<string> EnumerateFiles(string path, string pattern)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            if (pattern == null) throw new ArgumentNullException(nameof(pattern));
            return Files();
            IEnumerable<string> Files()
            {
                foreach (var file in Directory.GetFiles(path, pattern)) yield return file;
            }
        }
        public static string TrimEndingDirectorySeparator(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            char last = path[path.Length - 1];
            if (last != Path.DirectorySeparatorChar && last != Path.AltDirectorySeparatorChar) return path;
            return Path.GetPathRoot(path).Length == path.Length ? path : path.Substring(0, path.Length - 1);
        }
#endif
    }
}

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
    public struct HashAlgorithmName
    {
        public string Name { get; }
        public HashAlgorithmName(string name) { Name = name; }
        public static HashAlgorithmName SHA256 => new HashAlgorithmName("SHA256");
    }

    public sealed class IncrementalHash : IDisposable
    {
        static readonly byte[] Empty = new byte[0];
        SHA256 hash;
        IncrementalHash(SHA256 algorithm) { hash = algorithm; }
        SHA256 Active => hash ?? throw new ObjectDisposedException(nameof(IncrementalHash));
        public static IncrementalHash CreateHash(HashAlgorithmName algorithm)
        {
            if (algorithm.Name != "SHA256") throw new CryptographicException("Only SHA256 is supported.");
            return new IncrementalHash(new SHA256Managed());
        }
        public void AppendData(byte[] bytes) => AppendData(bytes, 0, bytes?.Length ?? 0);
        public void AppendData(byte[] bytes, int offset, int count)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            Active.TransformBlock(bytes, offset, count, bytes, offset);
        }
        public void AppendData(ReadOnlySpan<byte> data)
        {
            var current = Active;
            if (data.Length == 0) return;
#if NATIVE_SPANS
            if (!data.IsArray)
            {
                byte[] chunk = System.Buffers.ArrayPool<byte>.Shared.Rent(Math.Min(8192, data.Length));
                try
                {
                    while (data.Length > 0)
                    {
                        int n = Math.Min(data.Length, chunk.Length);
                        data.Slice(0, n).CopyTo(chunk);
                        AppendData(chunk, 0, n);
                        data = data.Slice(n);
                    }
                }
                finally { System.Buffers.ArrayPool<byte>.Shared.Return(chunk, true); }
                return;
            }
#endif
            var a = data.Data;
            current.TransformBlock(a.Array, a.Offset, a.Count, a.Array, a.Offset);
        }
        public byte[] GetHashAndReset()
        {
            var current = Active;
            current.TransformFinalBlock(Empty, 0, 0);
            var result = current.Hash;
            current.Initialize();
            return result;
        }
        public bool TryGetHashAndReset(Span<byte> destination, out int written)
        {
            written = 0;
            if (destination.Length < Active.HashSize / 8) return false;
            var bytes = GetHashAndReset();
            new ReadOnlySpan<byte>(bytes).CopyTo(destination);
            written = bytes.Length;
            return true;
        }
        public void Dispose() { hash?.Clear(); hash = null; }
    }
}
#endif
