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

    public static int Main()
    {
        try
        {
            Hash(); Values(); Views(); Tasks();
            Console.WriteLine("PASS CLR {0} {1} bit, SHA256, values, views, tasks", Environment.Version, 8 * IntPtr.Size);
            return 0;
        }
        catch (Exception e) { Console.WriteLine(e); return 1; }
    }
}
