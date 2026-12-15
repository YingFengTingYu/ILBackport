#if !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ILBackport
{
    public interface IStreamCopy { Task CopyToAsync(Stream destination, int size, CancellationToken token); }
    public interface IStreamRead { Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token); }
    public interface IStreamWrite { Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token); }
    public interface IStreamReadMemory { ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token); }
    public interface IStreamWriteMemory { ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token); }
    public interface IStreamFlush { Task FlushAsync(CancellationToken token); }

    public static partial class Library
    {
#if NATIVE_SPANS
        public static unsafe int ReadScoped(Stream stream, ref byte data, int count)
        {
            if (stream == null) throw new NullReferenceException();
            fixed (byte* p = &data) return Read(stream, new Span<byte>(p, count));
        }
        public static unsafe void WriteScoped(Stream stream, ref byte data, int count)
        {
            if (stream == null) throw new NullReferenceException();
            fixed (byte* p = &data) Write(stream, new ReadOnlySpan<byte>(p, count));
        }
#endif
        // CLR 2 streams have no TAP virtual slots. Preserve converted overrides
        // and run synchronous fallbacks on the pool, never on the UI thread.
        internal static Task<T> QueueIO<T>(CancellationToken token, Func<T> work)
        {
            if (token.IsCancellationRequested) return Task.FromCanceled<T>(token);
            var completion = new TaskCompletionSource<T>();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (token.IsCancellationRequested) { completion.TrySetCanceled(token); return; }
                try { completion.TrySetResult(work()); }
                catch (OperationCanceledException e) { completion.TrySetCanceled(GetCancellationToken(e)); }
                catch (Exception e) { completion.TrySetException(e); }
            });
            return completion.Task;
        }
        public static Task FlushAsync(Stream s) => FlushAsync(s, default);
        public static Task BaseFlushAsync(Stream s) => FlushAsync(s, default);
        public static Task BaseWriteAsync(Stream s, byte[] b, int offset, int count) => WriteAsync(s, b, offset, count, default);
        public static Task<int> BaseReadAsync(Stream s, byte[] b, int offset, int count) => ReadAsync(s, b, offset, count, default);
        public static Task FlushAsync(Stream s, CancellationToken token) =>
            s is IStreamFlush f ? f.FlushAsync(token) : BaseFlushAsync(s, token);
        public static Task BaseFlushAsync(Stream s, CancellationToken token) =>
            QueueIO(token, () => { s.Flush(); return 0; });

        public static Task<int> ReadAsync(Stream s, byte[] b, int offset, int count) => ReadAsync(s, b, offset, count, default);
        public static Task<int> ReadAsync(Stream s, byte[] b, int offset, int count, CancellationToken token) =>
            s is IStreamRead r ? r.ReadAsync(b, offset, count, token) : BaseReadAsync(s, b, offset, count, token);
        public static Task<int> BaseReadAsync(Stream s, byte[] b, int offset, int count, CancellationToken token)
        {
            ValidateBufferArguments(b, offset, count);
            return QueueIO(token, () => s.Read(b, offset, count));
        }
        public static ValueTask<int> ReadAsync(Stream s, Memory<byte> b, CancellationToken token) =>
            s is IStreamReadMemory r ? r.ReadAsync(b, token) : BaseReadAsync(s, b, token);
        public static ValueTask<int> BaseReadAsync(Stream s, Memory<byte> b, CancellationToken token)
        {
            if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray<byte>(b, out var a))
                return new ValueTask<int>(ReadAsync(s, a.Array, a.Offset, a.Count, token));
            return new ValueTask<int>(QueueIO(token, () => Read(s, b.Span)));
        }
        public static Task WriteAsync(Stream s, byte[] b, int offset, int count) => WriteAsync(s, b, offset, count, default);
        public static Task WriteAsync(Stream s, byte[] b, int offset, int count, CancellationToken token) =>
            s is IStreamWrite w ? w.WriteAsync(b, offset, count, token) : BaseWriteAsync(s, b, offset, count, token);
        public static Task BaseWriteAsync(Stream s, byte[] b, int offset, int count, CancellationToken token)
        {
            ValidateBufferArguments(b, offset, count);
            return QueueIO(token, () => { s.Write(b, offset, count); return 0; });
        }
        public static ValueTask WriteAsync(Stream s, ReadOnlyMemory<byte> b, CancellationToken token) =>
            s is IStreamWriteMemory w ? w.WriteAsync(b, token) : BaseWriteAsync(s, b, token);
        public static ValueTask BaseWriteAsync(Stream s, ReadOnlyMemory<byte> b, CancellationToken token)
        {
            if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(b, out var a))
                return new ValueTask(WriteAsync(s, a.Array, a.Offset, a.Count, token));
            return new ValueTask(QueueIO(token, () => { Write(s, b.Span); return 0; }));
        }
        public static Task CopyToAsync(Stream s, Stream dest) => CopyToAsync(s, dest, 81920, default);
        public static Task CopyToAsync(Stream s, Stream dest, CancellationToken token) => CopyToAsync(s, dest, 81920, token);
        public static Task CopyToAsync(Stream s, Stream dest, int size) => CopyToAsync(s, dest, size, default);
        public static Task CopyToAsync(Stream s, Stream dest, int size, CancellationToken token) =>
            s is IStreamCopy c ? c.CopyToAsync(dest, size, token) : BaseCopyToAsync(s, dest, size, token);
        public static Task BaseCopyToAsync(Stream s, Stream dest, int size, CancellationToken token)
        {
            ValidateCopyToArguments(dest, size);
            if (!s.CanRead) throw new NotSupportedException();
            return CopyLoop(s, dest, size, token);
        }
        static async Task CopyLoop(Stream s, Stream dest, int size, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(size);
            try
            {
                int count;
                while ((count = await ReadAsync(s, buffer, 0, size, token).ConfigureAwait(false)) != 0)
                    await WriteAsync(dest, buffer, 0, count, token).ConfigureAwait(false);
            }
            finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer, true); }
        }
    }
}
#endif
