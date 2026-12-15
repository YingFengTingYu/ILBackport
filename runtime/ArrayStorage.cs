using System;

#if !NETSTANDARD2_0 && !NETSTANDARD2_1
namespace System.Buffers
{
    public interface IMemoryOwner<T> : IDisposable
    {
        Memory<T> Memory { get; }
    }

    public abstract class MemoryManager<T> : IMemoryOwner<T>, IDisposable
#if NATIVE_SPANS
        , IPinnable
#endif
    {
#if NATIVE_SPANS
        public abstract MemoryHandle Pin(int elementIndex = 0);
        public abstract void Unpin();
#endif
        public virtual Memory<T> Memory => new Memory<T>(this, 0, GetSpan().Length);
        protected Memory<T> CreateMemory(int length) => CreateMemory(0, length);
        protected Memory<T> CreateMemory(int start, int length)
        {
            if (start < 0 || length < 0) throw new ArgumentOutOfRangeException();
            return new Memory<T>(this, start, length);
        }
        protected internal virtual bool TryGetArray(out ArraySegment<T> segment)
        {
            segment = default;
            return false;
        }
        public abstract Span<T> GetSpan();
        protected abstract void Dispose(bool disposing);
        void IDisposable.Dispose() { Dispose(true); }
    }
}

namespace System.Runtime.InteropServices
{
    public static class MemoryMarshal
    {
#if NATIVE_SPANS
#pragma warning disable CS8500 // Width rejects managed references before taking the address.
        public static unsafe T Read<T>(ReadOnlySpan<byte> source) where T : struct
        {
            int width = SpanElement<T>.Width();
            if (source.Length < width) throw new ArgumentOutOfRangeException(nameof(source));
            T value = default;
            source.Slice(0, width).CopyTo(new Span<byte>(&value, width));
            return value;
        }
        public static bool TryRead<T>(ReadOnlySpan<byte> source, out T value) where T : struct
        {
            if (source.Length < SpanElement<T>.Width()) { value = default; return false; }
            value = Read<T>(source);
            return true;
        }
        // A caller-owned pin still works with Memory.Pin taking an independent
        // handle. Never infer ownership of or release the caller's handle.
        public static Memory<T> CreateFromPinnedArray<T>(T[] array, int start, int length) =>
            new Memory<T>(array, start, length);
        public static Memory<T> AsMemory<T>(ReadOnlyMemory<T> memory) => memory.Data;
        public static Collections.Generic.IEnumerable<T> ToEnumerable<T>(ReadOnlyMemory<T> memory)
        {
            for (int i = 0; i < memory.Length; i++) yield return memory.Span[i];
        }
        public static unsafe void Write<T>(Span<byte> destination, ref T value) where T : struct
        {
            int width = SpanElement<T>.Width();
            if (destination.Length < width) throw new ArgumentOutOfRangeException(nameof(destination));
            T copy = value;
            new ReadOnlySpan<byte>(&copy, width).CopyTo(destination);
        }
        public static bool TryWrite<T>(Span<byte> destination, ref T value) where T : struct
        {
            if (destination.Length < SpanElement<T>.Width()) return false;
            Write(destination, ref value);
            return true;
        }
#pragma warning restore CS8500
        public static bool TryGetString(ReadOnlyMemory<char> memory, out string text, out int start, out int length)
        {
            text = memory.Data.Text;
            start = text == null ? 0 : memory.Data.Start;
            length = text == null ? 0 : memory.Length;
            return text != null;
        }
        public static ref T GetReference<T>(Span<T> span) => ref span.GetReference();
        public static ref T GetReference<T>(ReadOnlySpan<T> span) => ref span.View.GetReference();
        public static Span<byte> AsBytes<T>(Span<T> span) where T : struct => span.Cast<byte>();
        public static ReadOnlySpan<byte> AsBytes<T>(ReadOnlySpan<T> span) where T : struct => span.View.Cast<byte>();
        public static Span<TTo> Cast<TFrom,TTo>(Span<TFrom> span) where TFrom : struct where TTo : struct => span.Cast<TTo>();
        public static ReadOnlySpan<TTo> Cast<TFrom,TTo>(ReadOnlySpan<TFrom> span) where TFrom : struct where TTo : struct => span.View.Cast<TTo>();
#endif
        public static bool TryGetArray<T>(ReadOnlyMemory<T> memory, out ArraySegment<T> segment)
        {
            // Only a manager explicitly exposing its array permits this.
            if (memory.Data.Manager != null)
            {
                if (memory.Data.Manager.TryGetArray(out var whole))
                {
                    segment = new ArraySegment<T>(whole.Array, checked(whole.Offset + memory.Data.Start), memory.Length);
                    return true;
                }
            }
#if NATIVE_SPANS
            else if (memory.Data.Text == null)
#else
            else
#endif
            {
                segment = memory.Span.Data;
                if (segment.Array != null) return true;
            }
            if (memory.IsEmpty)
            {
                segment = new ArraySegment<T>(new T[0]);
                return true;
            }
            segment = default;
            return false;
        }

        public static bool TryGetMemoryManager<T, TManager>(ReadOnlyMemory<T> memory, out TManager manager)
            where TManager : Buffers.MemoryManager<T> => TryGetMemoryManager(memory, out manager, out _, out _);
        public static bool TryGetMemoryManager<T, TManager>(ReadOnlyMemory<T> memory,
            out TManager manager, out int start, out int length) where TManager : Buffers.MemoryManager<T>
        {
            manager = memory.Data.Manager as TManager;
            start = manager == null ? 0 : memory.Data.Start;
            length = manager == null ? 0 : memory.Length;
            return manager != null;
        }
    }
}
#endif

namespace ILBackport
{
    // One-past-end is valid for arithmetic but cannot be dereferenced.
    public struct BytePointer
    {
        readonly byte[] array;
        readonly int index;
        public BytePointer(byte[] storage, int offset)
        {
            if (storage == null) throw new NullReferenceException();
            if ((uint)offset > (uint)storage.Length) throw new IndexOutOfRangeException();
            array = storage;
            index = offset;
        }
#if !NETSTANDARD2_0 && !NETSTANDARD2_1
        public static Address AsAddress(BytePointer p) =>
            ILBackport.Address.Add(ILBackport.Address.Wrap(p.array, 1), p.index);
#endif
        public static BytePointer Allocate(int length) => new BytePointer(new byte[length], 0);
        public static BytePointer Address(byte[] storage, int offset)
        {
            if ((uint)offset >= (uint)storage.Length) throw new IndexOutOfRangeException();
            return new BytePointer(storage, offset);
        }
        public static BytePointer Add(BytePointer pointer, int delta) =>
            new BytePointer(pointer.array, checked(pointer.index + delta));
        public static BytePointer Subtract(BytePointer pointer, int delta) =>
            new BytePointer(pointer.array, checked(pointer.index - delta));
        public static byte Read(BytePointer pointer) => pointer.array[pointer.index];
        public static void Write(BytePointer pointer, byte value) { pointer.array[pointer.index] = value; }
        public static Span<byte> View(byte[] storage, int length) => new Span<byte>(storage, 0, length);
    }
}
