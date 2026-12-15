#if !NATIVE_SPANS && !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;

namespace ILBackport
{
    // Implemented explicitly on records with a verified numeric layout.
    // Single values use constrained calls. The boxed type descriptor is used
    // only to report the width and dispatch array transfers.
    public interface IPackedRecord
    {
        int PackedWidth();
        void LoadRecord(byte[] bytes, int offset);
        void StoreRecord(byte[] bytes, int offset);
        void TransferRecords(Array records, int index, byte[] bytes, int offset, int count, bool write);
    }
}

namespace System
{
    internal sealed class PackedArray
    {
        internal readonly Array Values;
        readonly ILBackport.IPackedRecord layout;
        [ThreadStatic] static byte[] partial;

        internal PackedArray(Array values, ILBackport.IPackedRecord layout)
        {
            Values = values;
            this.layout = layout;
        }

        // Full elements go directly between arrays. A partial first or last
        // element needs a bounded read-modify-write to keep its other fields.
        internal void Transfer(int position, byte[] bytes, int offset, int count, bool write)
        {
            int width = layout.PackedWidth();
            int index = position / width;
            int skip = position % width;
            while (count != 0)
            {
                int n = Math.Min(count, width - skip);
                if (n == width)
                {
                    int full = count / width;
                    layout.TransferRecords(Values, index, bytes, offset, full, write);
                    index += full - 1;
                    n = width * full;
                }
                else
                {
                    if (partial == null || partial.Length < width) partial = new byte[width];
                    layout.TransferRecords(Values, index, partial, 0, 1, false);
                    if (write)
                    {
                        Buffer.BlockCopy(bytes, offset, partial, skip, n);
                        layout.TransferRecords(Values, index, partial, 0, 1, true);
                    }
                    else Buffer.BlockCopy(partial, skip, bytes, offset, n);
                }
                index++;
                skip = 0;
                offset += n;
                count -= n;
            }
        }
    }

    public partial struct Span<T>
    {
        static class Primitive
        {
            [ThreadStatic] internal static T[] Cell;
            [ThreadStatic] internal static byte[] Bytes;
            internal static readonly ILBackport.IPackedRecord Layout = default(T) is ILBackport.IPackedRecord record ? record : null;
            internal static readonly int Size =
                typeof(T) == typeof(byte) || typeof(T) == typeof(sbyte) ? 1 :
                typeof(T) == typeof(short) || typeof(T) == typeof(ushort) ? 2 :
                typeof(T) == typeof(int) || typeof(T) == typeof(uint) || typeof(T) == typeof(float) ? 4 :
                typeof(T) == typeof(long) || typeof(T) == typeof(ulong) || typeof(T) == typeof(double) ? 8 :
                Layout == null ? 0 : Layout.PackedWidth();
        }

        static int Width => Primitive.Size > 0 && Primitive.Size <= 64 ? Primitive.Size :
            throw new NotSupportedException("Expected a fixed-width numeric primitive or a verified record.");
        int ByteOffset => start < 0 ? ~start : checked(start * Width);

        Span(object storage, int start, int count)
        {
            this.storage = storage;
            this.start = start;
            Length = count;
        }

        internal Span<U> Project<U>()
        {
            int width = Span<U>.Width;
            int length = checked(Length * Width) / width;
            if (storage == null) return default;
            int offset = ByteOffset;
            // Recover a real byref-capable segment on aligned round trips.
            if (Backing is U[] typed && offset % width == 0)
                return new Span<U>(typed, offset / width, length);
            object owner = start >= 0 && Primitive.Layout != null ? new PackedArray(Typed, Primitive.Layout) : storage;
            return new Span<U>(owner, ~offset, length);
        }

        internal bool Overlaps(Span<T> other, bool aligned, out int offset)
        {
            offset = 0;
            if (Length == 0 || other.Length == 0 || !ReferenceEquals(Backing, other.Backing)) return false;
            int scale = start < 0 || other.start < 0 ? Width : 1;
            int delta = scale == 1 && start >= 0 && other.start >= 0 ? other.start - start : other.ByteOffset - ByteOffset;
            if (delta >= (long)Length * scale || delta <= -(long)other.Length * scale) return false;
            if (aligned && delta % scale != 0) throw new ArgumentException("Misaligned overlap.");
            offset = delta / scale;
            return true;
        }

        void CopyProjected(Span<T> destination)
        {
            int count = checked(Length * Width);
            if (storage is Array src && destination.storage is Array dst &&
                (Primitive.Layout == null || (start < 0 && destination.start < 0)))
                Buffer.BlockCopy(src, ByteOffset, dst, destination.ByteOffset, count);
            else if (storage is PackedArray from && destination.storage is byte[] output)
                from.Transfer(ByteOffset, output, destination.ByteOffset, count, false);
            else if (destination.storage is PackedArray to && storage is byte[] input)
                to.Transfer(destination.ByteOffset, input, ByteOffset, count, true);
            else if (ReferenceEquals(Backing, destination.Backing) && ByteOffset < destination.ByteOffset)
                for (int i = Length - 1; i >= 0; i--) destination.WriteValue(i, ReadValue(i));
            else
                for (int i = 0; i < Length; i++) destination.WriteValue(i, ReadValue(i));
        }

        // Bounded scratch only. Byte-backed records read and write the
        // original array directly, even when the record begins unaligned.
        void TransferValue(int offset, T[] cell, bool write)
        {
            var layout = Primitive.Layout;
            if (storage is Array array && layout == null)
            {
                if (write) Buffer.BlockCopy(cell, 0, array, offset, Width);
                else Buffer.BlockCopy(array, offset, cell, 0, Width);
                return;
            }
            if (storage is byte[] bytes)
            {
                layout.TransferRecords(cell, 0, bytes, offset, 1, !write);
                return;
            }
            var temp = Primitive.Bytes ?? (Primitive.Bytes = new byte[Width]);
            if (write)
            {
                if (layout == null) Buffer.BlockCopy(cell, 0, temp, 0, Width);
                else layout.TransferRecords(cell, 0, temp, 0, 1, false);
            }
            if (storage is PackedArray packed) packed.Transfer(offset, temp, 0, Width, write);
            else if (write) Buffer.BlockCopy(temp, 0, (Array)storage, offset, Width);
            else Buffer.BlockCopy((Array)storage, offset, temp, 0, Width);
            if (!write)
            {
                if (layout == null) Buffer.BlockCopy(temp, 0, cell, 0, Width);
                else layout.TransferRecords(cell, 0, temp, 0, 1, true);
            }
        }

        internal byte[] RecordBytes => start < 0 ? storage as byte[] : null;
        internal int RecordOffset(int index) => ~start + index * Width;

        internal T ReadValue(int index)
        {
            if ((uint)index >= (uint)Length) throw new IndexOutOfRangeException();
            if (start >= 0) return Typed[start + index];
            var cell = Primitive.Cell ?? (Primitive.Cell = new T[1]);
            TransferValue(ByteOffset + index * Width, cell, false);
            return cell[0];
        }

        internal void WriteValue(int index, T value)
        {
            if ((uint)index >= (uint)Length) throw new IndexOutOfRangeException();
            if (start >= 0) { Typed[start + index] = value; return; }
            var cell = Primitive.Cell ?? (Primitive.Cell = new T[1]);
            cell[0] = value;
            TransferValue(ByteOffset + index * Width, cell, true);
        }
    }
}

namespace ILBackport
{
    public static partial class Library
    {
        public static Span<U> Project<T,U>(Span<T> source) => source.Project<U>();
        public static ReadOnlySpan<U> ProjectReadOnly<T,U>(ReadOnlySpan<T> source) => source.View.Project<U>();

        // Capture the evaluated address before the RHS runs, including its
        // bounds check. No managed reference to a temporary ever leaves here.
        public struct Element<T>
        {
            internal readonly Span<T> View;
            internal readonly int Index;
            internal Element(Span<T> view, int index)
            {
                if ((uint)index >= (uint)view.Length) throw new IndexOutOfRangeException();
                View = view;
                Index = index;
            }
        }
        public static Element<T> ElementAt<T>(ref Span<T> span, int index) => new Element<T>(span, index);
        public static Element<T> ReadOnlyElementAt<T>(ref ReadOnlySpan<T> span, int index) => new Element<T>(span.View, index);
        public static T ReadProjected<T>(ReadOnlySpan<T> span, int index) => span.View.ReadValue(index);
        public static T LoadElement<T>(Element<T> address) => address.View.ReadValue(address.Index);
        public static void StoreElement<T>(Element<T> address, T value) => address.View.WriteValue(address.Index, value);
        public static void TransferRecords<T>(Array records, int index, byte[] bytes, int offset, int count, bool write)
            where T : struct, IPackedRecord
        {
            var values = (T[])records;
            int width = default(T).PackedWidth();
            if (write)
                for (int i = 0; i < count; ++i, offset += width) values[index + i].LoadRecord(bytes, offset);
            else
                for (int i = 0; i < count; ++i, offset += width) values[index + i].StoreRecord(bytes, offset);
        }
        public static T LoadPackedElement<T>(Element<T> address) where T : struct, IPackedRecord
        {
            var bytes = address.View.RecordBytes;
            if (bytes == null) return LoadElement(address);
            T value = default;
            value.LoadRecord(bytes, address.View.RecordOffset(address.Index));
            return value;
        }
        public static void StorePackedElement<T>(Element<T> address, T value) where T : struct, IPackedRecord
        {
            var bytes = address.View.RecordBytes;
            if (bytes == null) StoreElement(address, value);
            else value.StoreRecord(bytes, address.View.RecordOffset(address.Index));
        }
        public static void ClearElement<T>(Element<T> address) => StoreElement(address, default);
        public static Element<byte> FieldAddress<T>(Element<T> address, int offset) =>
            new Element<byte>(address.View.Slice(address.Index, 1).Project<byte>(), offset);
        public static byte LoadFieldByte<T>(Element<T> address, int offset) => LoadElement(FieldAddress(address, offset));
        public static void StoreFieldByte<T>(Element<T> address, byte value, int offset) =>
            StoreElement(FieldAddress(address, offset), value);
        public static Element<F> NumericFieldAddress<T, F>(Element<T> address, int offset) =>
            new Element<F>(address.View.Slice(address.Index, 1).Project<byte>().Slice(offset).Project<F>(), 0);
        public static F LoadField<T, F>(Element<T> address, int offset) => LoadElement(NumericFieldAddress<T, F>(address, offset));
        public static void StoreField<T, F>(Element<T> address, F value, int offset) =>
            StoreElement(NumericFieldAddress<T, F>(address, offset), value);

        // Only emitted for a checked primitive field. Keep numeric fields in
        // their native representation, including unaligned and private fields.
        public static void TransferField<F>(ref F field, byte[] bytes, int offset, bool load) where F : struct
        {
            var cell = ScalarCell<F>.Input ?? (ScalarCell<F>.Input = new F[1]);
            int width = Buffer.ByteLength(cell);
            if (load)
            {
                Buffer.BlockCopy(bytes, offset, cell, 0, width);
                field = cell[0];
            }
            else
            {
                cell[0] = field;
                Buffer.BlockCopy(cell, 0, bytes, offset, width);
            }
        }
    }
}
#endif
