namespace System
{
    public struct Half
    {
        readonly ushort bits;
        internal Half(ushort bits) { this.bits = bits; }

        // Round once to the nearest representable binary16, ties to even.
        public static explicit operator Half(float value)
        {
            int raw = BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
            int sign = (raw >> 16) & 0x8000, exp = ((raw >> 23) & 255) - 127;
            int significand = raw & 0x7fffff;
            if (exp == 128 && significand != 0)
                return new Half((ushort)(sign | 0x7e00 | (significand >> 13)));
            if (exp > 15) return new Half((ushort)(sign | 0x7c00));
            if (exp < -25) return new Half((ushort)sign);
            int shift = 13 + Math.Max(-14 - exp, 0);
            if (exp < -14) significand |= 0x800000;
            int halfway = 1 << (shift - 1);
            int rounded = (significand + halfway - 1 + ((significand >> shift) & 1)) >> shift;
            return new Half((ushort)(sign | ((Math.Max(0, exp + 15) << 10) + rounded)));
        }

        public static explicit operator float(Half value)
        {
            int bits = value.bits;
            int sign = (bits & 0x8000) << 16;
            int exponent = bits >> 10 & 31;
            int fraction = bits & 1023;
            if (exponent == 0 && fraction != 0)
            {
                exponent = 1;
                while ((fraction & 1024) == 0) { fraction <<= 1; exponent--; }
                fraction &= 1023;
                exponent += 112;
            }
            else if (exponent != 0) exponent = exponent == 31 ? 255 : exponent + 112;
            return BitConverter.ToSingle(BitConverter.GetBytes(sign | (exponent << 23) | (fraction << 13)), 0);
        }
    }
}
#if !NETSTANDARD2_0 && !NETSTANDARD2_1
namespace System.Buffers.Binary
{
    public static class BinaryPrimitives
    {
        public static void ReverseEndianness(ReadOnlySpan<ushort> source, Span<ushort> destination)
        {
            source.CopyTo(destination);
            for (int i = 0; i < source.Length; ++i) destination.WriteValue(i, ReverseEndianness(destination.ReadValue(i)));
        }
        public static void ReverseEndianness(ReadOnlySpan<int> source, Span<int> destination)
        {
            source.CopyTo(destination);
            for (int i = 0; i < source.Length; ++i) destination.WriteValue(i, ReverseEndianness(destination.ReadValue(i)));
        }
        public static void ReverseEndianness(ReadOnlySpan<uint> source, Span<uint> destination)
        {
            source.CopyTo(destination);
            for (int i = 0; i < source.Length; ++i) destination.WriteValue(i, ReverseEndianness(destination.ReadValue(i)));
        }
        public static UInt128 ReadUInt128LittleEndian(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length < 16) throw new ArgumentOutOfRangeException(nameof(bytes));
            return new UInt128(ReadUInt64LittleEndian(bytes.Slice(8)), ReadUInt64LittleEndian(bytes));
        }
        static ulong Read(ReadOnlySpan<byte> bytes, int width, bool big)
        {
            if (bytes.Length < width) throw new ArgumentOutOfRangeException();
            ulong value = 0;
            for (int i = 0; i < width; i++) value = (value << 8) | bytes.View.ReadValue(big ? i : width - 1 - i);
            return value;
        }
        static void Write(Span<byte> bytes, ulong value, int width, bool big)
        {
            if (bytes.Length < width) throw new ArgumentOutOfRangeException();
            for (int i = 0; i < width; i++)
            {
                bytes.WriteValue(big ? width - 1 - i : i, (byte)value);
                value >>= 8;
            }
        }
        public static double ReadDoubleLittleEndian(ReadOnlySpan<byte> bytes) => BitConverter.Int64BitsToDouble(ReadInt64LittleEndian(bytes));
        public static float ReadSingleLittleEndian(ReadOnlySpan<byte> bytes) => BitConverter.ToSingle(BitConverter.GetBytes(ReadInt32LittleEndian(bytes)), 0);
        public static void WriteDoubleLittleEndian(Span<byte> bytes, double value) => WriteInt64LittleEndian(bytes, BitConverter.DoubleToInt64Bits(value));
        public static void WriteSingleLittleEndian(Span<byte> bytes, float value) => WriteInt32LittleEndian(bytes, BitConverter.ToInt32(BitConverter.GetBytes(value), 0));
        public static Int16 ReadInt16LittleEndian(ReadOnlySpan<byte> bytes) => (Int16)Read(bytes, 2, false);
        public static void WriteInt16LittleEndian(Span<byte> bytes, Int16 value) => Write(bytes, (ulong)value, 2, false);
        public static Int16 ReadInt16BigEndian(ReadOnlySpan<byte> bytes) => (Int16)Read(bytes, 2, true);
        public static void WriteInt16BigEndian(Span<byte> bytes, Int16 value) => Write(bytes, (ulong)value, 2, true);
        public static Int16 ReverseEndianness(Int16 value)
        {
            ulong x = (ulong)value, y = 0;
            for (int i = 0; i < 2; i++) { y = (y << 8) | (x & 255); x >>= 8; }
            return (Int16)y;
        }
        public static Half ReadHalfLittleEndian(ReadOnlySpan<byte> bytes) => new Half(ReadUInt16LittleEndian(bytes));
        public static UInt16 ReadUInt16LittleEndian(ReadOnlySpan<byte> bytes) => (UInt16)Read(bytes, 2, false);
        public static void WriteUInt16LittleEndian(Span<byte> bytes, UInt16 value) => Write(bytes, (ulong)value, 2, false);
        public static UInt16 ReadUInt16BigEndian(ReadOnlySpan<byte> bytes) => (UInt16)Read(bytes, 2, true);
        public static void WriteUInt16BigEndian(Span<byte> bytes, UInt16 value) => Write(bytes, (ulong)value, 2, true);
        public static UInt16 ReverseEndianness(UInt16 value)
        {
            ulong x = (ulong)value, y = 0;
            for (int i = 0; i < 2; i++) { y = (y << 8) | (x & 255); x >>= 8; }
            return (UInt16)y;
        }
        public static Int32 ReadInt32LittleEndian(ReadOnlySpan<byte> bytes) => (Int32)Read(bytes, 4, false);
        public static void WriteInt32LittleEndian(Span<byte> bytes, Int32 value) => Write(bytes, (ulong)value, 4, false);
        public static Int32 ReadInt32BigEndian(ReadOnlySpan<byte> bytes) => (Int32)Read(bytes, 4, true);
        public static void WriteInt32BigEndian(Span<byte> bytes, Int32 value) => Write(bytes, (ulong)value, 4, true);
        public static Int32 ReverseEndianness(Int32 value)
        {
            ulong x = (ulong)value, y = 0;
            for (int i = 0; i < 4; i++) { y = (y << 8) | (x & 255); x >>= 8; }
            return (Int32)y;
        }
        public static UInt32 ReadUInt32LittleEndian(ReadOnlySpan<byte> bytes) => (UInt32)Read(bytes, 4, false);
        public static void WriteUInt32LittleEndian(Span<byte> bytes, UInt32 value) => Write(bytes, (ulong)value, 4, false);
        public static UInt32 ReadUInt32BigEndian(ReadOnlySpan<byte> bytes) => (UInt32)Read(bytes, 4, true);
        public static void WriteUInt32BigEndian(Span<byte> bytes, UInt32 value) => Write(bytes, (ulong)value, 4, true);
        public static UInt32 ReverseEndianness(UInt32 value)
        {
            ulong x = (ulong)value, y = 0;
            for (int i = 0; i < 4; i++) { y = (y << 8) | (x & 255); x >>= 8; }
            return (UInt32)y;
        }
        public static Int64 ReadInt64LittleEndian(ReadOnlySpan<byte> bytes) => (Int64)Read(bytes, 8, false);
        public static void WriteInt64LittleEndian(Span<byte> bytes, Int64 value) => Write(bytes, (ulong)value, 8, false);
        public static Int64 ReadInt64BigEndian(ReadOnlySpan<byte> bytes) => (Int64)Read(bytes, 8, true);
        public static void WriteInt64BigEndian(Span<byte> bytes, Int64 value) => Write(bytes, (ulong)value, 8, true);
        public static Int64 ReverseEndianness(Int64 value)
        {
            ulong x = (ulong)value, y = 0;
            for (int i = 0; i < 8; i++) { y = (y << 8) | (x & 255); x >>= 8; }
            return (Int64)y;
        }
        public static UInt64 ReadUInt64LittleEndian(ReadOnlySpan<byte> bytes) => (UInt64)Read(bytes, 8, false);
        public static void WriteUInt64LittleEndian(Span<byte> bytes, UInt64 value) => Write(bytes, (ulong)value, 8, false);
        public static byte ReverseEndianness(byte value) => value;
        public static sbyte ReverseEndianness(sbyte value) => value;
        static bool TryWrite(Span<byte> bytes, ulong value, int width, bool big)
        {
            if (bytes.Length < width) return false;
            Write(bytes, value, width, big);
            return true;
        }
        static bool TryRead(ReadOnlySpan<byte> bytes, int width, bool big, out ulong value)
        {
            value = bytes.Length < width ? 0 : Read(bytes, width, big);
            return bytes.Length >= width;
        }
        public static bool TryReadInt16BigEndian(ReadOnlySpan<byte> bytes, out Int16 value)
        {
            bool ok = TryRead(bytes, 2, true, out ulong bits);
            value = unchecked((Int16)bits);
            return ok;
        }
        public static bool TryWriteInt16BigEndian(Span<byte> bytes, Int16 value) =>
            TryWrite(bytes, unchecked((ulong)value), 2, true);
        public static bool TryReadInt16LittleEndian(ReadOnlySpan<byte> bytes, out Int16 value)
        {
            bool ok = TryRead(bytes, 2, false, out ulong bits);
            value = unchecked((Int16)bits);
            return ok;
        }
        public static bool TryWriteInt16LittleEndian(Span<byte> bytes, Int16 value) =>
            TryWrite(bytes, unchecked((ulong)value), 2, false);
        public static bool TryReadUInt16BigEndian(ReadOnlySpan<byte> bytes, out UInt16 value)
        {
            bool ok = TryRead(bytes, 2, true, out ulong bits);
            value = unchecked((UInt16)bits);
            return ok;
        }
        public static bool TryWriteUInt16BigEndian(Span<byte> bytes, UInt16 value) =>
            TryWrite(bytes, unchecked((ulong)value), 2, true);
        public static bool TryReadUInt16LittleEndian(ReadOnlySpan<byte> bytes, out UInt16 value)
        {
            bool ok = TryRead(bytes, 2, false, out ulong bits);
            value = unchecked((UInt16)bits);
            return ok;
        }
        public static bool TryWriteUInt16LittleEndian(Span<byte> bytes, UInt16 value) =>
            TryWrite(bytes, unchecked((ulong)value), 2, false);
        public static bool TryReadInt32BigEndian(ReadOnlySpan<byte> bytes, out Int32 value)
        {
            bool ok = TryRead(bytes, 4, true, out ulong bits);
            value = unchecked((Int32)bits);
            return ok;
        }
        public static bool TryWriteInt32BigEndian(Span<byte> bytes, Int32 value) =>
            TryWrite(bytes, unchecked((ulong)value), 4, true);
        public static bool TryReadInt32LittleEndian(ReadOnlySpan<byte> bytes, out Int32 value)
        {
            bool ok = TryRead(bytes, 4, false, out ulong bits);
            value = unchecked((Int32)bits);
            return ok;
        }
        public static bool TryWriteInt32LittleEndian(Span<byte> bytes, Int32 value) =>
            TryWrite(bytes, unchecked((ulong)value), 4, false);
        public static bool TryReadUInt32BigEndian(ReadOnlySpan<byte> bytes, out UInt32 value)
        {
            bool ok = TryRead(bytes, 4, true, out ulong bits);
            value = unchecked((UInt32)bits);
            return ok;
        }
        public static bool TryWriteUInt32BigEndian(Span<byte> bytes, UInt32 value) =>
            TryWrite(bytes, unchecked((ulong)value), 4, true);
        public static bool TryReadUInt32LittleEndian(ReadOnlySpan<byte> bytes, out UInt32 value)
        {
            bool ok = TryRead(bytes, 4, false, out ulong bits);
            value = unchecked((UInt32)bits);
            return ok;
        }
        public static bool TryWriteUInt32LittleEndian(Span<byte> bytes, UInt32 value) =>
            TryWrite(bytes, unchecked((ulong)value), 4, false);
        public static bool TryReadInt64BigEndian(ReadOnlySpan<byte> bytes, out Int64 value)
        {
            bool ok = TryRead(bytes, 8, true, out ulong bits);
            value = unchecked((Int64)bits);
            return ok;
        }
        public static bool TryWriteInt64BigEndian(Span<byte> bytes, Int64 value) =>
            TryWrite(bytes, unchecked((ulong)value), 8, true);
        public static bool TryReadInt64LittleEndian(ReadOnlySpan<byte> bytes, out Int64 value)
        {
            bool ok = TryRead(bytes, 8, false, out ulong bits);
            value = unchecked((Int64)bits);
            return ok;
        }
        public static bool TryWriteInt64LittleEndian(Span<byte> bytes, Int64 value) =>
            TryWrite(bytes, unchecked((ulong)value), 8, false);
        public static bool TryReadUInt64BigEndian(ReadOnlySpan<byte> bytes, out UInt64 value)
        {
            bool ok = TryRead(bytes, 8, true, out ulong bits);
            value = unchecked((UInt64)bits);
            return ok;
        }
        public static bool TryWriteUInt64BigEndian(Span<byte> bytes, UInt64 value) =>
            TryWrite(bytes, unchecked((ulong)value), 8, true);
        public static bool TryReadUInt64LittleEndian(ReadOnlySpan<byte> bytes, out UInt64 value)
        {
            bool ok = TryRead(bytes, 8, false, out ulong bits);
            value = unchecked((UInt64)bits);
            return ok;
        }
        public static bool TryWriteUInt64LittleEndian(Span<byte> bytes, UInt64 value) =>
            TryWrite(bytes, unchecked((ulong)value), 8, false);
        public static UInt64 ReadUInt64BigEndian(ReadOnlySpan<byte> bytes) => (UInt64)Read(bytes, 8, true);
        public static void WriteUInt64BigEndian(Span<byte> bytes, UInt64 value) => Write(bytes, (ulong)value, 8, true);
#if NATIVE_SPANS
        public static nuint ReverseEndianness(nuint value) => IntPtr.Size == 8 ?
            (nuint)ReverseEndianness((ulong)value) : ReverseEndianness((uint)value);
#endif
        public static UInt64 ReverseEndianness(UInt64 value)
        {
            ulong x = (ulong)value, y = 0;
            for (int i = 0; i < 8; i++) { y = (y << 8) | (x & 255); x >>= 8; }
            return (UInt64)y;
        }
    }
}
#endif
