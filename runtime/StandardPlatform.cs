#if NETSTANDARD2_0 || NETSTANDARD2_1
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace ILBackport
{
    public static partial class Library
    {
        public static int MaxArrayLength => 0x7fffffc7;
        public static bool IsWindows() => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        public static bool IsIOS() => RuntimeInformation.IsOSPlatform(OSPlatform.Create("IOS"));
        public static void Move(string source, string destination, bool overwrite)
        {
            if (!overwrite || !File.Exists(destination)) File.Move(source, destination);
            else File.Replace(source, destination, null);
        }

        public static bool Contains<T>(ReadOnlySpan<T> items, T item)
        {
            var equality = EqualityComparer<T>.Default;
            for (int i = 0; i < items.Length; i++)
                if (equality.Equals(items[i], item)) return true;
            return false;
        }
        public static int IndexOfAnyInRange<T>(ReadOnlySpan<T> items, T low, T high)
        {
            if (low is null || high is null) throw new ArgumentNullException();
            var comparer = Comparer<T>.Default;
            for (int i = 0; i < items.Length; i++)
                if (comparer.Compare(low, items[i]) <= 0 && comparer.Compare(high, items[i]) >= 0) return i;
            return -1;
        }
        public static bool ContainsAnyInRange<T>(ReadOnlySpan<T> items, T low, T high) =>
            IndexOfAnyInRange(items, low, high) >= 0;
        public static void Sort<T>(Span<T> items)
        {
            var copy = items.ToArray();
            Array.Sort(copy);
            copy.AsSpan().CopyTo(items);
        }
#if NETSTANDARD2_1
        public static float BitDecrement(float x) => SingleMath.BitDecrement(x);
        public static float CopySign(float x, float sign) => SingleMath.CopySign(x, sign);
        public static float Log2(float x) => SingleMath.Log2(x);
        public static (float, float) SinCos(float x) => SingleMath.SinCos(x);
#endif
        public static Half ReadHalfLittleEndian(ReadOnlySpan<byte> bytes) => new Half(BinaryPrimitives.ReadUInt16LittleEndian(bytes));
        public static float ReadSingleLittleEndian(ReadOnlySpan<byte> bytes) =>
            BitConverter.ToSingle(BitConverter.GetBytes(BinaryPrimitives.ReadInt32LittleEndian(bytes)), 0);
        public static double ReadDoubleLittleEndian(ReadOnlySpan<byte> bytes) =>
            BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(bytes));
        public static UInt128 ReadUInt128LittleEndian(ReadOnlySpan<byte> bytes) =>
            new UInt128(BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(8)), BinaryPrimitives.ReadUInt64LittleEndian(bytes));
        public static void WriteSingleLittleEndian(Span<byte> bytes, float value) =>
            BinaryPrimitives.WriteInt32LittleEndian(bytes, BitConverter.ToInt32(BitConverter.GetBytes(value), 0));
        public static void WriteDoubleLittleEndian(Span<byte> bytes, double value) =>
            BinaryPrimitives.WriteInt64LittleEndian(bytes, BitConverter.DoubleToInt64Bits(value));
        public static void ReverseEndianness(ReadOnlySpan<ushort> source, Span<ushort> destination)
        {
            source.CopyTo(destination);
            for (int i = 0; i < source.Length; i++) destination[i] = BinaryPrimitives.ReverseEndianness(destination[i]);
        }
        public static void ReverseEndianness(ReadOnlySpan<uint> source, Span<uint> destination)
        {
            source.CopyTo(destination);
            for (int i = 0; i < source.Length; i++) destination[i] = BinaryPrimitives.ReverseEndianness(destination[i]);
        }
        public static void ReverseEndianness(ReadOnlySpan<int> source, Span<int> destination)
        {
            source.CopyTo(destination);
            for (int i = 0; i < source.Length; i++) destination[i] = BinaryPrimitives.ReverseEndianness(destination[i]);
        }
        public static async Task<byte[]> GetByteArrayAsync(HttpClient client, Uri address, CancellationToken token)
        {
            using (var response = await client.GetAsync(address, token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                token.ThrowIfCancellationRequested();
                return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
        }
        public static Task<Stream> ReadAsStreamAsync(HttpContent content, CancellationToken token)
        {
            if (token.IsCancellationRequested) return Task.FromCanceled<Stream>(token);
            return WaitValue(content.ReadAsStreamAsync(), token);
        }

#if NETSTANDARD2_0
        public static V GetValueOrDefault<K,V>(IReadOnlyDictionary<K,V> dictionary, K key, V fallback)
        {
            if (dictionary == null) throw new ArgumentNullException(nameof(dictionary));
            return dictionary.TryGetValue(key, out var value) ? value : fallback;
        }
        public static bool Remove<K,V>(Dictionary<K,V> dictionary, K key, out V value) =>
            dictionary.TryGetValue(key, out value) && dictionary.Remove(key);
        public static void AddOrUpdate<K,V>(ConditionalWeakTable<K,V> table, K key, V value)
            where K : class where V : class
        {
            if (table == null) throw new NullReferenceException();
            lock (table) { table.Remove(key); table.Add(key, value); }
        }
        public static string ToBase64String(ReadOnlySpan<byte> bytes, Base64FormattingOptions options) =>
            Convert.ToBase64String(bytes.ToArray(), options);
        public static void AppendData(IncrementalHash hash, ReadOnlySpan<byte> bytes) => hash.AppendData(bytes.ToArray());
        public static bool TryGetHashAndReset(IncrementalHash hash, Span<byte> destination, out int written)
        {
            var name = hash.AlgorithmName.Name;
            if (name.StartsWith("HMAC", StringComparison.Ordinal)) name = name.Substring(4);
            int length = name switch
            {
                "SHA256" => 32, "SHA384" => 48, "SHA512" => 64, "SHA1" => 20, "MD5" => 16,
                _ => throw new NotSupportedException("Unknown digest length for " + name)
            };
            written = 0;
            if (destination.Length < length) return false;
            var result = hash.GetHashAndReset();
            result.AsSpan().CopyTo(destination);
            written = result.Length;
            return true;
        }
        public static Task CopyToAsync(Stream source, Stream destination, CancellationToken token) =>
            source.CopyToAsync(destination, 81920, token);
        public static async Task WriteAllBytesAsync(string path, byte[] data, CancellationToken token)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            token.ThrowIfCancellationRequested();
            using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 4096, true))
                await file.WriteAsync(data, 0, data.Length, token).ConfigureAwait(false);
        }
#if STANDARD_TASKS
        public static async ValueTask<int> ReadBufferAsync(Stream stream, Memory<byte> buffer, CancellationToken token)
        {
            if (MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)buffer, out ArraySegment<byte> segment))
                return await stream.ReadAsync(segment.Array, segment.Offset, segment.Count, token).ConfigureAwait(false);
            var bytes = new byte[buffer.Length];
            int count = await stream.ReadAsync(bytes, 0, bytes.Length, token).ConfigureAwait(false);
            bytes.AsMemory(0, count).CopyTo(buffer);
            return count;
        }
#endif
#endif

#if STANDARD_TASKS || NETSTANDARD2_1
        public static Task ForEachAsync<T>(IEnumerable<T> items, ParallelOptions options,
            Func<T, CancellationToken, ValueTask> body)
        {
            if (items == null || options == null || body == null) throw new ArgumentNullException();
            return Run();

            async Task Run()
            {
                var outer = options.CancellationToken;
                outer.ThrowIfCancellationRequested();
                var scheduler = options.TaskScheduler ?? TaskScheduler.Current;
                int degree = options.MaxDegreeOfParallelism;
                if (degree == -1) degree = Environment.ProcessorCount;
                if (scheduler.MaximumConcurrencyLevel > 0)
                    degree = Math.Min(degree, scheduler.MaximumConcurrencyLevel);
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(outer))
                using (var iterator = items.GetEnumerator())
                {
                    var gate = new object();
                    var workers = new List<Task>();
                    Exception first = null;
                    bool complete = false;
                    async Task Worker()
                    {
                        try
                        {
                            while (!stop.IsCancellationRequested)
                            {
                                T item;
                                lock (gate)
                                {
                                    if (complete || stop.IsCancellationRequested) break;
                                    if (!iterator.MoveNext()) { complete = true; break; }
                                    item = iterator.Current;
                                }
                                await body(item, stop.Token);
                            }
                        }
                        catch (Exception e)
                        {
                            if (Interlocked.CompareExchange(ref first, e, null) == null) stop.Cancel();
                        }
                    }
                    for (int i = 0; i < degree && !stop.IsCancellationRequested; i++)
                    {
                        lock (gate) if (complete) break;
                        workers.Add(Task.Factory.StartNew(Worker, CancellationToken.None,
                            TaskCreationOptions.DenyChildAttach, scheduler).Unwrap());
                    }
                    await Task.WhenAll(workers).ConfigureAwait(false);
                    outer.ThrowIfCancellationRequested();
                    if (first != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
                }
            }
        }
#endif
    }
}
#endif
