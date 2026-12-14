#if NATIVE_SPANS || NATIVE_ALLOC
using System;
using System.Runtime.InteropServices;

namespace System.Runtime.InteropServices
{
    // Only exchange these allocations with the matching backported Free/Realloc.
    public static unsafe class NativeMemory
    {
        static IntPtr Size(nuint bytes)
        {
            if (bytes > (nuint)(IntPtr.Size == 4 ? int.MaxValue : long.MaxValue)) throw new OutOfMemoryException();
            return bytes == 0 ? new IntPtr(1) : new IntPtr((long)bytes);
        }
        static nuint Size(nuint count, nuint width)
        {
            try { return checked(count * width); }
            catch (OverflowException) { throw new OutOfMemoryException(); }
        }
        public static void* Alloc(nuint bytes) => (void*)Marshal.AllocHGlobal(Size(bytes));
        public static void* Alloc(nuint count, nuint width) => Alloc(Size(count, width));
        public static void* AllocZeroed(nuint count, nuint width) => AllocZeroed(Size(count, width));
        public static void* AllocZeroed(nuint bytes)
        {
            void* p = Alloc(bytes);
            Clear(p, bytes);
            return p;
        }
        public static void* Realloc(void* p, nuint bytes) =>
            p == null ? Alloc(bytes) : (void*)Marshal.ReAllocHGlobal((IntPtr)p, Size(bytes));
        public static void Free(void* p) { if (p != null) Marshal.FreeHGlobal((IntPtr)p); }
        public static void Clear(void* p, nuint bytes) => Fill(p, bytes, 0);
        public static void Fill(void* p, nuint bytes, byte value)
        {
            var cursor = (byte*)p;
            for (nuint i = 0; i < bytes; i++) cursor[i] = value;
        }
        public static void Copy(void* from, void* to, nuint bytes)
        {
#if NATIVE_SPANS
            ILBackport.NativeBytes.MemoryCopyUnsigned(from, to, bytes, bytes);
#else
            Buffer.MemoryCopy(from, to, (ulong)bytes, (ulong)bytes);
#endif
        }
    }
}

#if NATIVE_SPANS
namespace System.Buffers
{
    public interface IPinnable
    {
        MemoryHandle Pin(int elementIndex);
        void Unpin();
    }

    public unsafe struct MemoryHandle : IDisposable
    {
        IPinnable owner;
        GCHandle handle;
        public void* Pointer { get; private set; }
        public MemoryHandle(void* pointer, GCHandle handle = default, IPinnable pinnable = null)
        {
            Pointer = pointer;
            this.handle = handle;
            owner = pinnable;
        }
        public void Dispose()
        {
            if (handle.IsAllocated) handle.Free();
            var release = owner;
            owner = null;
            Pointer = null;
            if (release != null) release.Unpin();
        }
    }
}
#endif
#endif
