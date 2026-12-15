#if !NATIVE_SPANS && !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;

namespace ILBackport
{
    public static partial class Library
    {
        // CLI primitive arrays with equal reduced integer types share storage.
        // Only emitted for a closed, same-width signed/unsigned primitive pair.
        public static Span<U> IntegerView<T, U>(Span<T> source) where T : struct where U : struct
        {
            if (!source.IsArray) return source.Project<U>();
            var data = source.Data;
            return data.Array == null ? default : new Span<U>((U[])(object)data.Array, data.Offset, data.Count);
        }

        public static ReadOnlySpan<U> ReadOnlyIntegerView<T, U>(ReadOnlySpan<T> source)
            where T : struct where U : struct => IntegerView<T, U>(source.View);
    }
}
#endif
