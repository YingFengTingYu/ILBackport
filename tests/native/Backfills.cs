using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

public static class Backfills
{
    static IEqualityComparer<object> ByReference => ReferenceEqualityComparer.Instance;
    sealed class IgnoreCase : IEqualityComparer<object>
    {
        public new bool Equals(object a, object b) => StringComparer.OrdinalIgnoreCase.Equals((string)a, (string)b);
        public int GetHashCode(object a) => StringComparer.OrdinalIgnoreCase.GetHashCode((string)a);
    }
    static HashSet<string> MakeSet(IEqualityComparer<object> comparer) => new HashSet<string>(comparer);
    [Flags] enum Bits { None = 0, One = 1, Sign = int.MinValue }

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
    }

    static void Hash()
    {
        const string abc = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
        const string empty = "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855";
        var data = new byte[] { 0, 98, 99, 0 };
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            hash.AppendData(new byte[] { 97 });
            hash.AppendData(data.AsSpan(1, 2));
            Check(!hash.TryGetHashAndReset(data, out int n) && n == 0, "short buffer");
            Check(Convert.ToHexString(hash.GetHashAndReset()) == abc, "SHA256 abc");
            var result = new byte[34];
            Check(hash.TryGetHashAndReset(result.AsSpan(1, 32), out n) && n == 32 &&
                  Convert.ToHexString(result.AsSpan(1, 32)) == empty, "reset");
#if NATIVE
            Span<byte> stack = stackalloc byte[3];
            stack[0] = 97; stack[1] = 98; stack[2] = 99;
            hash.AppendData(stack);
            Check(Convert.ToHexString(hash.GetHashAndReset()) == abc, "stack hash");
#endif
        }
    }

    static void Values()
    {
        Bits b = Bits.Sign | Bits.One;
        Check(b.HasFlag(Bits.Sign) && b.HasFlag(Bits.None) && !Bits.One.HasFlag(Bits.Sign), "signed flags");
        Check(Enum.IsDefined(Bits.Sign) && !Enum.IsDefined(b), "enum");
        Check(ushort.TryParse("FF".AsSpan(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort v)
              && v == 255, "parse");
        Check((float)BitConverter.UInt16BitsToHalf(0x3c00) == 1f, "half");
        for (int i = 0; i <= ushort.MaxValue; i++)
        {
            float f = (float)BitConverter.UInt16BitsToHalf((ushort)i);
            float round = (float)(Half)f;
            Check(float.IsNaN(f) ? float.IsNaN(round) : f == round, "half roundtrip");
        }
        Check((float)(Half)1.00048828125f == 1f && (float)(Half)65520f == float.PositiveInfinity, "half rounding");
        Action<int> listeners = null;
        int calls = 0;
        foreach (var ignored in Delegate.EnumerateInvocationList(listeners)) calls++;
        listeners += x => calls += x;
        listeners += x => calls *= x;
        foreach (var listener in Delegate.EnumerateInvocationList(listeners)) listener(3);
        Check(calls == 9, "invocation order");
        Check(new IOException("short read", 0x1234).HResult == 0x1234, "HRESULT");
        Check(BitOperations.TrailingZeroCount(0u) == 32 && BitOperations.TrailingZeroCount(8u) == 3 &&
              BitOperations.RoundUpToPowerOf2(0x80000001u) == 0 && BitOperations.RoundUpToPowerOf2(5u) == 8, "bits");
        var bytes = new byte[16];
        bytes[0] = 5; bytes[8] = 1;
        var x = BinaryPrimitives.ReadUInt128LittleEndian(bytes);
        Check((int)x == 5 && (int)(x >> 64) == 1, "wide");
        Check(new DateTimeOffset(621355967999999999L, TimeSpan.Zero).ToUnixTimeMilliseconds() == -1L, "time");
        Check(Stopwatch.GetElapsedTime(0, Stopwatch.Frequency).TotalSeconds == 1, "elapsed");
        Check(Math.SinCos(0).Cos == 1d, "trig");
        var list = new string[] { "a", null, "b" };
        Check(string.Join("|", (IEnumerable<string>)list) == "a||b" &&
              string.Join('|', (ReadOnlySpan<string>)list) == "a||b", "join");
        Check(Convert.ToBase64String(bytes.AsSpan(0, 3)) == "BQAA", "base64");
        Check(Path.TrimEndingDirectorySeparator(Path.Combine("one", "two", "three\\")) == "one\\two\\three", "path");
        string folder = Path.GetDirectoryName(typeof(Backfills).Assembly.Location);
        Check(new List<string>(Directory.EnumerateFiles(folder, "Backfills.exe")).Count == 1 &&
              new List<FileInfo>(new DirectoryInfo(folder).EnumerateFiles("Backfills.exe")).Count == 1, "files");
    }

    static void Views()
    {
        var words = new int[] { 1, 2, 3, 4 };
        BinaryPrimitives.ReverseEndianness(words.AsSpan(0, 3), words.AsSpan(1));
        Check(words[0] == 1 && words[1] == 1 << 24 && words[2] == 2 << 24 && words[3] == 3 << 24, "overlap");
        var bytes = new byte[] { 1, 2, 1, 2 };
        Check(CryptographicOperations.FixedTimeEquals(bytes.AsSpan(0, 2), bytes.AsSpan(2)) &&
            !CryptographicOperations.FixedTimeEquals(bytes.AsSpan(0, 2), bytes.AsSpan(1, 2)), "fixed time compare");
        var array = new int[] { 9, 3, 2, 7 };
        var m = new ReadOnlyMemory<int>(array);
        Check(default(ReadOnlyMemory<int>).Equals(ReadOnlyMemory<int>.Empty) &&
              !default(ReadOnlyMemory<int>).Equals(new ReadOnlyMemory<int>(new int[0])), "empty memory");
        Check(m.Slice(1, 2).Equals(new ReadOnlyMemory<int>(array, 1, 2)) &&
              !m.Slice(0, 2).Equals(m.Slice(1, 2)) && !m.Equals(new ReadOnlyMemory<int>(new int[4])), "memory");
        array.AsSpan(1, 2).Sort();
        Check(array[0] == 9 && array[1] == 2 && array[2] == 3 && array[3] == 7, "sort");
        var comparer = ReferenceEqualityComparer.Instance;
        object a = 1, b = 1;
        Check(comparer.Equals(a, a) && !comparer.Equals(a, b), "identity");
        var keys = new Dictionary<string,int>(ByReference);
        keys.Add(new string('a', 2), 1);
        keys.Add(new string('a', 2), 2);
        Check(keys.Count == 2, "indirect reference comparer");
        var folded = MakeSet(new IgnoreCase());
        Check(folded.Add("case") && !folded.Add("CASE"), "custom comparer");
        Check(MakeSet(null).Add("standard"), "default comparer");
#if NATIVE
        ref int cell = ref Unsafe.AsRef(in array[0]);
        GC.Collect();
        cell = 12;
        Check(array[0] == 12, "asref");
#endif
    }

    static void Tasks()
    {
        double d = 0;
        long l = 0;
        Volatile.Write(ref d, 1.25);
        Volatile.Write(ref l, 1L << 60);
        Check(Volatile.Read(ref d) == 1.25 && Volatile.Read(ref l) == 1L << 60, "volatile");
        var token = new CancellationToken(true);
        var tcs = new TaskCompletionSource<int>();
        Check(tcs.TrySetCanceled() && !tcs.TrySetCanceled() && tcs.Task.IsCanceled, "cancel");
        Check(Task.FromException<int>(new Exception()).IsFaulted && Task.FromCanceled(token).IsCanceled, "status");
        Check(ValueTask.FromCanceled<int>(token).AsTask().IsCanceled && ValueTask.FromCanceled(token).AsTask().IsCanceled, "value task");
    }

    static async Task<int> Workers()
    {
        var channel = System.Threading.Channels.Channel.CreateBounded<int>(1);
        Check(channel.Writer.TryWrite(42) && !channel.Writer.TryWrite(99) && channel.Writer.TryComplete() &&
            !channel.Writer.TryComplete() && channel.Reader.TryRead(out int value) && value == 42 &&
            !channel.Reader.TryRead(out _) && !channel.Writer.TryWrite(1), "channel completion");
        int completed = 0;
        await Task.FromResult(9).ContinueWith(t => { completed = t.Result; }, CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        Check(completed == 9, "action continuation");
        using var canceled = new CancellationTokenSource();
        using var gate = new SemaphoreSlim(0, 1);
        var first = gate.WaitAsync(canceled.Token);
        var second = gate.WaitAsync();
        canceled.Cancel();
        try { await first; throw new Exception("missing cancellation"); }
        catch (OperationCanceledException) { }
        Check(gate.Release() == 0, "release to waiter");
        await second;
        Check(gate.CurrentCount == 0 && gate.Release() == 0 && gate.CurrentCount == 1, "permit count");
        var options = new ParallelOptions { MaxDegreeOfParallelism = 2 };
        var source = new int[] { 1, 2, 3, 4, 5, 6 };
        int workers = 0, total = 0;
        await Parallel.ForEachAsync(source, options, async (item, token) =>
        {
            Check(Interlocked.Increment(ref workers) <= 2, "degree");
            await Task.Yield();
            Interlocked.Add(ref total, item);
            Interlocked.Decrement(ref workers);
        });
        try
        {
            await Parallel.ForEachAsync(source, options, (item, token) => throw new InvalidDataException());
            throw new Exception("missing worker failure");
        }
        catch (InvalidDataException) { }
        options.CancellationToken = canceled.Token;
        Check(Parallel.ForEachAsync(source, options, (item, token) => default).IsCanceled, "worker cancellation");
        return total;
    }

    sealed class SourceStream : Stream
    {
        public bool Dispatched;
        readonly byte[] data = new byte[] { 1, 2, 3, 4, 5 };
        int position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override void SetLength(long length) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Write(byte[] b, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] b, int offset, int count)
        {
            int n = Math.Min(count, data.Length - position);
            Array.Copy(data, position, b, offset, n);
            position += n;
            return n;
        }
        public override Task CopyToAsync(Stream destination, int size, CancellationToken token)
        {
            Dispatched = true;
            return base.CopyToAsync(destination, size, token);
        }
    }

    static async ValueTask WriteValue(Stream stream)
    {
        await Task.Yield();
        await stream.WriteAsync(new ReadOnlyMemory<byte>(new byte[] { 0, 6, 7 }, 1, 2), default).ConfigureAwait(false);
    }

    static async ValueTask<int> AsyncStreams()
    {
        var source = new SourceStream();
        Stream input = source;
        var result = new MemoryStream();
        await input.CopyToAsync(result, 2, default).ConfigureAwait(false);
        Check(source.Dispatched, "copy override");
        await WriteValue(result).ConfigureAwait(false);
        Check(Convert.ToHexString(result.ToArray()) == "01020304050607", "async bytes");
        Stream read = new SourceStream();
        byte[] buffer = new byte[8];
        int n = await read.ReadAsync(new Memory<byte>(buffer, 1, 4), default).ConfigureAwait(false);
        Check(buffer[0] == 0 && buffer[1] == 1 && buffer[4] == 4, "async read");
        Check(read.CopyToAsync(result, 2, new CancellationToken(true)).IsCanceled, "cancel copy");
        return n;
    }

#if NATIVE
    static void Native()
    {
        var box = new StrongBox<int>();
        Check(box.Value == 0, "default StrongBox");
        int[] data = { 7, 8, 9 };
        ref int second = ref Unsafe.Add(ref data[0], 1);
        ref uint bits = ref Unsafe.As<int,uint>(ref second);
        GC.Collect();
        bits = uint.MaxValue;
        Check(data[1] == -1 && data[0] == 7 && data[2] == 9, "byref arithmetic");
        var left = new Vector<float>(2f);
        var right = new Vector<float>(3f);
        Check((left * right + right)[0] == 9f, "float vector");
        var mask = Vector.LessThan(new Vector<byte>(2), new Vector<byte>(3));
        Check(Vector.AsVectorUInt64(mask)[0] == ulong.MaxValue, "byte mask");
    }
#endif

    public static int Main()
    {
        try
        {
            Hash(); Values(); Views(); Tasks();
            var names = new List<string> { "1", "2" };
            Check(names.EnsureCapacity(17) >= 17 && names.Count == 2 && string.Join<string>('|', names) == "1|2", "list");
            string prefix = names[0];
            char last = '3';
            Check(prefix + last == "13" && int.TryParse(prefix.AsSpan(), out int number) && number == 1, "chars");
            var utf8 = new byte[5];
            Check(System.Text.Encoding.UTF8.GetBytes("汉".AsSpan(), utf8.AsSpan(1)) == 3 &&
                Convert.ToHexString(utf8) == "00E6B18900", "encode");
            Check(System.Text.Rune.ToUpperInvariant(new System.Text.Rune('z')).Value == 90, "upper");
            for (int i = 0; i < 100; i++) Check((ulong)Random.Shared.NextInt64(1L << 32) <= uint.MaxValue, "random");
            Check(Workers().Result == 21, "workers");
            Check(AsyncStreams().AsTask().Result == 4, "async value");
#if NATIVE
            Native();
#endif
            Console.WriteLine("PASS CLR {0} {1} bit, SHA256, values, views, tasks", Environment.Version, 8 * IntPtr.Size);
            return 0;
        }
        catch (Exception e) { Console.WriteLine(e); return 1; }
    }
}
