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
namespace ILBackport
{
    public static partial class Library
    {
        // CLR 2 types live until their AppDomain unloads. Hold each block
        // through ordinary collections and let SafeHandle clean up on unload.
        sealed class TypeMemory : SafeHandle
        {
            internal TypeMemory(int size) : base(IntPtr.Zero, true)
            {
                SetHandle(Marshal.AllocHGlobal(Math.Max(1, size)));
                unsafe { NativeMemory.Clear(handle.ToPointer(), (nuint)size); }
            }
            public override bool IsInvalid => handle == IntPtr.Zero;
            protected override bool ReleaseHandle() { Marshal.FreeHGlobal(handle); return true; }
        }

        static class TypeBlocks
        {
            internal static readonly System.Collections.Generic.List<TypeMemory> All =
                new System.Collections.Generic.List<TypeMemory>();
        }
        public static IntPtr AllocateTypeAssociatedMemory(Type type, int size)
        {
            if (type == null) throw new ArgumentNullException(nameof(type));
            if (type.GetType() != typeof(object).GetType()) throw new ArgumentException("Expected a runtime type.", nameof(type));
            if (size < 0) throw new ArgumentOutOfRangeException(nameof(size));
            var block = new TypeMemory(size);
            lock (TypeBlocks.All) TypeBlocks.All.Add(block);
            return block.DangerousGetHandle();
        }
    }
}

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
