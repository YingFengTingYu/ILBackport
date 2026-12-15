using System;
using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;

// No selection by type, field or method names.
public sealed unsafe class Region : MemoryManager<byte>
{
    sealed class Allocation : SafeHandle
    {
        public Allocation(int count) : base(IntPtr.Zero, true)
        {
            SetHandle((IntPtr)NativeMemory.Alloc((nuint)count));
        }
        public override bool IsInvalid => handle == IntPtr.Zero;
        protected override bool ReleaseHandle()
        {
#if SIDE_EFFECT
            Console.WriteLine("A native cleanup must not be removed");
#endif
            NativeMemory.Free((void*)handle);
            return true;
        }
    }

    readonly Allocation storage;
    readonly int size;
    bool disposed;
    public Region(int count)
    {
        if (count <= 0) throw new ArgumentOutOfRangeException();
        size = count;
        storage = new Allocation(count);
    }

    public override Span<byte> GetSpan()
    {
        if (disposed) throw new ObjectDisposedException("closed");
        return new Span<byte>((void*)storage.DangerousGetHandle(), size);
    }

    public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
    public override void Unpin() { }
    protected override void Dispose(bool disposing)
    {
        if (disposed) return;
        disposed = true;
        storage.Dispose();
    }
}

public sealed class Packet
{
    readonly Stream destination;
    public Packet(Stream destination) { this.destination = destination; }
    public void Fill(ref byte start, int count) => destination.Read(MemoryMarshal.CreateSpan(ref start, count));
    public void Send(ref byte start, int count) => destination.Write(MemoryMarshal.CreateReadOnlySpan(in start, count));
#if ESCAPE
    public Span<byte> Expose(ref byte start, int count) => MemoryMarshal.CreateSpan(ref start, count);
#endif
}

public static class StorageProbe
{
    public static int Main()
    {
        var memory = new Region(9);
        var part = memory.GetSpan().Slice(3, 4);
        part[1] = 61;
        if (memory.GetSpan()[4] != 61) return 1;
        ((IDisposable)memory).Dispose();
        try { memory.GetSpan(); return 2; }
        catch (ObjectDisposedException) { }
        var checker = new Checker(new byte[] { 4, 3, 2, 1 });
        if (!checker.Forward(0x01020304) || checker.Forward(7)) return 3;
        if (DetectedViews.Check() != 0) return 4;
        Console.WriteLine("PASS array aliasing, disposal, scalar reads, grouped reads and projected writes");
        return 0;
    }
}
