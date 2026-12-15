#if !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;
using System.Runtime.CompilerServices;

namespace ILBackport
{
    // A logical byte offset within one GC-owned array. No CLR
    // addresses or platform struct layouts are exposed to the converted IL.
    public struct Address
    {
        sealed class Block
        {
            internal int Start, Length, Width;
            internal Array Items;
            internal bool Released, Borrowed;
        }

        readonly Block block;
        readonly int offset;
        Address(Block block, int offset)
        {
            this.block = block;
            this.offset = offset;
        }

        public static Address Wrap<T>(T[] items, int width)
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            return new Address(new Block { Items = items, Width = width,
                Length = checked(items.Length * width), Borrowed = true }, 0);
        }
        public static Address Bytes(Span<byte> view)
        {
            var data = view.Data;
            if (data.Array == null) return default;
            return new Address(new Block { Items = data.Array, Width = 1, Start = data.Offset,
                Length = checked(data.Offset + data.Count), Borrowed = true }, data.Offset);
        }
        public static void Store<T>(T value, Address cell, int width) => At<T>(cell, width) = value;
        public static Address PinBytes(ref Span<byte> view) => view.Length == 0 ? default : Bytes(view);
        public static Address PinReadOnlyBytes(ReadOnlySpan<byte> view)
        {
            var data = view.Data;
            return data.Count == 0 ? default : Bytes(new Span<byte>(data.Array, data.Offset, data.Count));
        }
        public static Address Element<T>(T[] items, int index, int width)
        {
            if ((uint)index >= (uint)items.Length) throw new IndexOutOfRangeException();
            return Add(Wrap(items, width), checked(index * width));
        }
        public static Span<byte> Window(Address pointer)
        {
            if (pointer.block == null) return default;
            var b = Check(pointer, 0);
            if (b.Width != 1 || !(b.Items is byte[] bytes)) throw new InvalidOperationException("Expected byte storage.");
            return new Span<byte>(bytes, pointer.offset, b.Length - pointer.offset);
        }
        public static Address Single<T>(T item, int width) => Wrap(new T[] { item }, width);
        public static T Read<T>(Address p, int width) => At<T>(p, width);
        public static Address Data<T>(RuntimeFieldHandle handle, int count, int width)
        {
            var items = new T[count];
            RuntimeHelpers.InitializeArray(items, handle);
            return Wrap(items, width);
        }
        public static Address Allocate(ulong bytes) => Stack(checked((int)bytes));
        public static Address Stack(int bytes)
        {
            if (bytes < 0) throw new OverflowException();
            return new Address(new Block { Length = bytes }, 0);
        }
        public static Address Null() => default;
        public static bool HasValue(Address p) => p.block != null;
        public static bool Same(Address a, Address b) => a.offset == b.offset &&
            (a.block == b.block || a.block != null && b.block != null &&
             a.block.Borrowed && b.block.Borrowed && a.block.Items == b.block.Items);
        public static Address Add(Address p, int bytes)
        {
            if (p.block == null && bytes != 0) throw new NullReferenceException();
            // Intermediate pointer math can temporarily go outside the
            // range. Every actual access checks the complete interval.
            return new Address(p.block, checked(p.offset + bytes));
        }
        public static Address Subtract(Address p, int bytes) => Add(p, checked(-bytes));
        static Block Check(Address p, int bytes)
        {
            var b = p.block;
            if (b == null) throw new NullReferenceException();
            if (b.Released) throw new ObjectDisposedException("address");
            if (bytes < 0 || p.offset < b.Start || p.offset > b.Length - bytes)
                throw new IndexOutOfRangeException();
            return b;
        }

        // Byte instructions have value semantics. Buffer.GetByte/SetByte can
        // alias primitive arrays even though a managed ref byte cannot.
        public static byte ReadByte(Address p)
        {
            var b = Check(p, 1);
            if (b.Items == null) return 0;
            if (b.Items is byte[] bytes) return bytes[p.offset];
            return Buffer.GetByte(b.Items, p.offset);
        }
        public static void WriteByte(Address p, byte value)
        {
            var b = Check(p, 1);
            if (b.Items == null) { b.Items = new byte[b.Length]; b.Width = 1; }
            if (b.Items is byte[] bytes) bytes[p.offset] = value;
            else Buffer.SetByte(b.Items, p.offset, value);
        }
        public static int ReadWord(Address p)
        {
            var b = Check(p, 4);
            if (b.Items == null) return 0;
            if (b.Items is int[] words && (p.offset & 3) == 0) return words[p.offset / 4];
            int value = 0;
            for (int i = 0; i < 4; i++)
                value |= ReadByte(Add(p, i)) << (8 * (BitConverter.IsLittleEndian ? i : 3 - i));
            return value;
        }
        public static void WriteWord(Address p, int value)
        {
            var b = Check(p, 4);
            if ((b.Items == null || b.Items is int[]) && ((p.offset | b.Length) & 3) == 0)
            {
                At<int>(p, 4) = value;
                return;
            }
            for (int i = 0; i < 4; i++)
                WriteByte(Add(p, i), (byte)(value >> (8 * (BitConverter.IsLittleEndian ? i : 3 - i))));
        }

        public static ref T At<T>(Address p, int width)
        {
            var b = Check(p, width);
            if (width <= 0 || p.offset % width != 0 || b.Length % width != 0)
                throw new InvalidOperationException("Unaligned array access.");
            if (b.Items == null)
            {
                b.Width = width;
                b.Items = new T[b.Length / width];
            }
            if (b.Width != width || !(b.Items is T[] items))
                throw new InvalidOperationException("Reinterpreting an array is not supported.");
            return ref items[p.offset / width];
        }

        public static void Release(Address p)
        {
            if (p.block == null) return;
            var b = Check(p, 0);
            if (b.Borrowed || p.offset != 0) throw new InvalidOperationException("Not an allocation base.");
            b.Items = null;
            b.Released = true;
        }
        public static void Clear(Address p, int value, ulong bytes)
        {
            if (value != 0) throw new NotSupportedException("Only zero initialization is supported.");
            if (bytes == 0) return;
            int count = checked((int)bytes);
            var b = Check(p, count);
            if (b.Items == null) return;
            if (p.offset % b.Width != 0 || count % b.Width != 0) throw new InvalidOperationException();
            Array.Clear(b.Items, p.offset / b.Width, count / b.Width);
        }
        public static void Copy(Address to, Address from, ulong bytes)
        {
            if (bytes == 0) return;
            int count = checked((int)bytes);
            var a = Check(from, count);
            var b = Check(to, count);
            if (a.Items == null) { Clear(to, 0, bytes); return; }
            int width = a.Width;
            if (to.offset % width != 0 || from.offset % width != 0 || count % width != 0 || b.Length % width != 0)
                throw new InvalidOperationException();
            if (b.Items == null)
            {
                b.Width = width;
                b.Items = Array.CreateInstance(a.Items.GetType().GetElementType(), b.Length / width);
            }
            if (a.Items.GetType() != b.Items.GetType() || b.Width != width)
                throw new InvalidOperationException("Incompatible arrays.");
            Array.Copy(a.Items, from.offset / width, b.Items, to.offset / width, count / width);
        }
    }
}
#endif
