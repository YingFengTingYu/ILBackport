using System;
using System.Runtime.InteropServices;

// Separate desktop-only support library. No unmanaged bridge is installed.
namespace ILBackport.Desktop
{
    public static class SystemLibrary
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern IntPtr LoadLibraryW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        static extern IntPtr GetProcAddress(IntPtr module, string symbol);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern bool FreeLibrary(IntPtr module);

        public static bool TryLoad(string name, out IntPtr module)
        {
            if (name != "d3d9.dll") throw new NotSupportedException(name);
            module = LoadLibraryW(System.IO.Path.Combine(Environment.SystemDirectory, name));
            return module != IntPtr.Zero;
        }

        public static bool TryGetExport(IntPtr module, string name, out IntPtr address)
        {
            address = GetProcAddress(module, name);
            return address != IntPtr.Zero;
        }

        public static void Free(IntPtr module) { FreeLibrary(module); }
    }

    public static unsafe class Transfers
    {
        public static ref readonly T Pin<T>(ref ReadOnlySpan<T> source) where T : unmanaged
        {
            if (source.Length == 0) return ref *(T*)0;
            return ref source[0];
        }

        public static void MemoryCopy(void* from, void* to, long capacity, long bytes)
        {
            if (bytes < 0 || bytes > capacity || (IntPtr.Size == 4 && bytes > int.MaxValue))
                throw new ArgumentOutOfRangeException("bytes");
            byte* src = (byte*)from;
            byte* dst = (byte*)to;
            if (src < dst && src + bytes > dst)
                for (long i = bytes; i > 0;) { --i; dst[i] = src[i]; }
            else
                for (long i = 0; i < bytes; i++) dst[i] = src[i];
        }

        public static void CopyTo(ref ReadOnlySpan<byte> source, void* target, int length)
        {
            if (length < source.Length) throw new ArgumentException("Destination too short.");
            if (source.Length > 0)
            {
                fixed (byte* p = &source[0]) MemoryCopy(p, target, length, source.Length);
            }
        }

        public static ReadOnlySpan<byte> Snapshot(void* pointer, int length)
        {
            byte[] bytes = new byte[length];
            if (length != 0) Marshal.Copy((IntPtr)pointer, bytes, 0, length);
            return bytes;
        }

        public static void InitSnapshot(out ReadOnlySpan<byte> result, void* pointer, int length)
        {
            result = Snapshot(pointer, length);
        }

        public static Span<byte> Bytes(Span<int> source)
        {
            var buffer = new byte[checked(source.Length * 4)];
            for (int i = 0; i < source.Length; i++)
            {
                int value = source[i];
                buffer[i*4] = (byte)value;
                buffer[i*4+1] = (byte)(value >> 8);
                buffer[i*4+2] = (byte)(value >> 16);
                buffer[i*4+3] = (byte)(value >> 24);
            }
            return buffer;
        }

        public static void Commit(Span<int> target, Span<byte> bytes)
        {
            for (int i = 0; i < target.Length; i++)
                target[i] = bytes[4*i] | bytes[4*i+1] << 8 | bytes[4*i+2] << 16 | bytes[4*i+3] << 24;
        }

        // Locked 32-bit D3D9 surfaces, with per-row driver padding.
        public static void DecodePitched(string encoding, ReadOnlySpan<byte> source, int width, int height,
            int pitch, Span<byte> destination)
        {
            if (encoding != "rgba8888" && encoding != "bgra8888") throw new NotSupportedException(encoding);
            int row = checked(width * 4);
            if (width <= 0 || height <= 0 || pitch < row || checked((height - 1) * pitch + row) > source.Length ||
                checked(row * height) > destination.Length) throw new ArgumentException("Texture layout");
            int swap = encoding == "rgba8888" ? 0 : 2;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < row; x += 4)
            {
                int s = y * pitch + x, d = y * row + x;
                destination[d] = source[s+swap];
                destination[d+1] = source[s+1];
                destination[d+2] = source[s+2-swap];
                destination[d+3] = source[s+3];
            }
        }
    }
}
