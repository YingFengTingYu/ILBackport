using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

[InlineArray(4)]
public struct Lane
{
    private int slot;
    [System.Diagnostics.CodeAnalysis.UnscopedRef]
    public ReadOnlySpan<int> Values() => this;
}

sealed class Container
{
    public Lane Data;
}

class StandardApi
{
    static int sum;
    static ValueTask Add(int n, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Interlocked.Add(ref sum, n);
        return default;
    }
    static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException();
    }
    static int Read(Stream input, ref byte first, int count) => input.Read(MemoryMarshal.CreateSpan(ref first, count));
    static int AfterCollection(Container item)
    {
        ReadOnlySpan<int> view = item.Data.Values().Slice(1, 2);
        GC.Collect();
        item.Data[2] = 99;
        return view[1];
    }
    static int Main()
    {
        var item = new Container();
        item.Data[2] = 17;
        var copy = item.Data;
        item.Data[2] = 71;
        GC.Collect();
        Require(copy.Values()[2] == 17 && item.Data.Values()[2] == 71);
        try { _ = copy.Values()[4]; return 1; } catch (IndexOutOfRangeException) { }
        Require(AfterCollection(item) == 99);
        var bytes = new byte[20];
        var src = new MemoryStream(new byte[] { 5, 2, 7 });
        Require(Read(src, ref bytes[2], 5) == 3 && bytes[1] == 0 && bytes[2] == 5 && bytes[4] == 7 && bytes[5] == 0);
        Span<int> values = new int[] { 72, 91, 11 };
        values.Sort();
        BinaryPrimitives.ReverseEndianness(values, values);
        Require(values[0] == 11 << 24 && values[2] == 91 << 24);
        BinaryPrimitives.WriteSingleLittleEndian(bytes, -17.25f);
        Require(BinaryPrimitives.ReadSingleLittleEndian(bytes) == -17.25f);
        Require((float)BitConverter.UInt16BitsToHalf(0x3C00) == 1 && MathF.BitDecrement(0) == -float.Epsilon);
        Require(double.Hypot(3, 4) == 5 && "abc56".AsSpan().IndexOfAnyInRange('0', '9') == 3);
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            hash.AppendData(bytes.AsSpan());
            Require(!hash.TryGetHashAndReset(bytes, out int count) && count == 0);
            var result = new byte[32];
            Require(hash.TryGetHashAndReset(result, out count) && count == 32);
            using (var reference = SHA256.Create())
                Require(CryptographicOperations.FixedTimeEquals(result, reference.ComputeHash(bytes)));
        }
        var map = new Dictionary<int, int> { { 1, 8 } };
        Require(map.GetValueOrDefault(2, 3) == 3 && map.Remove(1, out var removed) && removed == 8);
        Parallel.ForEachAsync(new int[] { 2, 5, 2, 7 }.DistinctBy(x => x),
            new ParallelOptions { MaxDegreeOfParallelism = 2 }, Add).GetAwaiter().GetResult();
        Require(sum == 14);
        var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try
        {
            Parallel.ForEachAsync(new int[] { 1 }, new ParallelOptions { CancellationToken = cancel.Token }, Add)
                .GetAwaiter().GetResult();
            return 2;
        }
        catch (OperationCanceledException) { Require(sum == 14); }
        Console.WriteLine("PASS inline storage, stream read, endian conversion, math, digest, collection and parallel callbacks");
        return 0;
    }
}
