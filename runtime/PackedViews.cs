#if !NATIVE_SPANS && !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;

namespace ILBackport
{
    // Caller-selected snapshots for synchronous projections. Unaligned slices
    // use the native byte order and discard a trailing incomplete element.
    public static partial class Library
    {
        public static Span<byte> WritablePrefix(Span<byte> data, int length) => data.Slice(0, length);
        public static ReadOnlySpan<byte> ReadablePrefix(ReadOnlySpan<byte> data, int length) => data.Slice(0, length);

        // Opt-in, synchronous snapshots only. Never infer offsets, padding or
        // field order from reflection, especially on a sandboxed runtime.
        public static ReadOnlySpan<byte> ScalarBytes<T>(T value) where T : struct
        {
            if (value is System.Numerics.Matrix4x4 matrix) return FloatBytes(matrix.Elements());
            if (value is System.Numerics.Vector4 v4) return FloatBytes(new float[] { v4.X, v4.Y, v4.Z, v4.W });
            if (value is System.Numerics.Vector3 v3) return FloatBytes(new float[] { v3.X, v3.Y, v3.Z });
            if (value is System.Numerics.Vector2 v2) return FloatBytes(new float[] { v2.X, v2.Y });
            if (!typeof(T).IsPrimitive || typeof(T) == typeof(IntPtr) || typeof(T) == typeof(UIntPtr))
                throw new NotSupportedException("No managed byte layout for " + typeof(T).FullName);
            T[] input = { value };
            byte[] result = new byte[Buffer.ByteLength(input)];
            Buffer.BlockCopy(input, 0, result, 0, result.Length);
            return result;
        }

        public static Span<byte> IntBytes(Span<int> data)
        {
            var bytes = new byte[checked(data.Length * 4)];
            if (bytes.Length != 0) Buffer.BlockCopy(data.Data.Array, checked(data.Data.Offset * 4), bytes, 0, bytes.Length);
            return bytes;
        }
        public static void CommitInts(Span<int> data, Span<byte> bytes)
        {
            if (data.Length != 0)
                Buffer.BlockCopy(bytes.Data.Array, bytes.Data.Offset, data.Data.Array, checked(data.Data.Offset * 4), checked(data.Length * 4));
        }
        public static ReadOnlySpan<ushort> ReadWords(ReadOnlySpan<byte> data) => Words(data.View);
        public static Span<ushort> Words(Span<byte> data)
        {
            var words = new ushort[data.Length / 2];
            if (words.Length != 0) Buffer.BlockCopy(data.Data.Array, data.Data.Offset, words, 0, words.Length * 2);
            return words;
        }
        public static void CommitWords(Span<byte> bytes, Span<ushort> words)
        {
            if (words.Length != 0)
                Buffer.BlockCopy(words.Data.Array, checked(words.Data.Offset * 2), bytes.Data.Array, bytes.Data.Offset, checked(words.Length * 2));
        }
        public static ReadOnlySpan<byte> PackedBytes<T>(ReadOnlySpan<T> source, int stride, Action<T,byte[],int> store) where T : struct
        {
            var bytes = new byte[checked(source.Length * stride)];
            for (int i = 0; i < source.Length; i++) store(source[i], bytes, i * stride);
            return bytes;
        }
        public static Span<T> PackedValues<T>(Span<byte> bytes, int stride, Func<byte[],int,T> load) where T : struct
        {
            var result = new T[bytes.Length / stride];
            for (int i = 0; i < result.Length; i++) result[i] = load(bytes.Data.Array, bytes.Data.Offset + i * stride);
            return result;
        }
        public static void CommitPacked<T>(Span<byte> bytes, Span<T> values, int stride, Action<T,byte[],int> store) where T : struct
        {
            if (values.Length > bytes.Length / stride) throw new ArgumentException(nameof(bytes));
            for (int i = 0; i < values.Length; i++) store(values[i], bytes.Data.Array, bytes.Data.Offset + i * stride);
        }
    }
}
#endif
