using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

public class GuardTest
{
    static int calls;
    static bool Enabled => Sse2.IsSupported;
    static bool Effect() { calls++; return true; }
    static int Simd(int n) => Sse2.MoveMask(Vector128.Create((byte)n));
#if ESCAPE
    public static int Unguarded(int x) => Simd(x);
#elif MERGE
    public static int Choice(bool fromCaller)
    {
        bool enabled = Sse2.IsSupported;
        if (fromCaller) enabled = true;
        return enabled ? Simd(128) : -1;
    }
#elif ADDRESS
    static void Set(ref bool value) => value = true;
    public static int Address()
    {
        bool enabled = Sse2.IsSupported;
        Set(ref enabled);
        return enabled ? Simd(128) : -1;
    }
#elif LOOP
    public static int BackEdge(int count)
    {
        bool enabled = Sse2.IsSupported;
        for (int i = 0; i < count; i++)
        {
            if (enabled) return Simd(i);
            enabled = true;
        }
        return -1;
    }
#else
    static int Guard(bool input)
    {
        bool supported = Sse2.IsSupported;
        int result = 0;
        try
        {
            if (Effect() & supported) return Simd(128);
            if (input && Enabled) return Simd(128);
            for (int i = 0; i < 4; i++) result += supported ? Simd(i) : i;
            if (!input) throw new InvalidOperationException();
        }
        catch (InvalidOperationException) { result += 2; }
        finally { calls++; }
        return result;
    }

    class Source : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override int Read(byte[] b, int offset, int count) { b[offset] = 4; return 1; }
        public override int Read(Span<byte> buffer) { int n = base.Read(buffer); buffer[0]++; return n; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] b, int offset, int count) => throw new NotSupportedException();
    }
    sealed class Child : Source
    {
        public override int Read(Span<byte> buffer) { int n = base.Read(buffer); buffer[0]++; return n; }
    }
    public static unsafe int Main(string[] args)
    {
        if (Environment.Version.Major != 2) return 1;
        if (Guard(true) != 6 || Guard(false) != 8 || calls != 4) return 2;
        var bytes = new byte[2];
        using (Stream stream = new Child())
            if (stream.Read(bytes.AsSpan(1)) != 1 || bytes[1] != 6) return 3;
        byte* p = (byte*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(GuardTest), 17);
        for (int i = 0; i < 17; i++) if (p[i] != 0) return 4;
        p[16] = 27;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        if (p[16] != 27) return 5;
        Console.WriteLine("PASS guards, loop, side effects, catch/finally, stream overrides and type memory");
        return 0;
    }
#endif
}
