#if !NATIVE_SPANS && !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;

namespace ILBackport
{
    // Generated on the owner, which can read its own private fields. A null
    // destination measures the value. Both calls return the next byte offset.
    public interface IScalarSnapshot
    {
        int WriteScalar(byte[] destination, int offset);
    }

    public static partial class Library
    {
        static class ScalarCell<T> where T : struct
        {
            [ThreadStatic] internal static T[] Input;
        }

        static int Primitive<T>(byte[] destination, int offset, T value, int skip = 0) where T : struct
        {
            var cell = ScalarCell<T>.Input ?? (ScalarCell<T>.Input = new T[1]);
            int size = Buffer.ByteLength(cell);
            if ((uint)skip >= (uint)size) throw new ArgumentOutOfRangeException(nameof(skip));
            if (destination != null)
            {
                cell[0] = value;
                Buffer.BlockCopy(cell, skip, destination, offset, size - skip);
            }
            return checked(offset + (size - skip));
        }

        // Two fields already overlap in the source record. Only append bytes
        // beyond the range supplied by earlier fields in address order.
        public static int StoreScalarSuffix<T>(byte[] destination, int offset, T value, int skip) where T : struct
        {
            if (!typeof(T).IsPrimitive || typeof(T) == typeof(IntPtr) || typeof(T) == typeof(UIntPtr))
                throw new NotSupportedException(typeof(T).FullName);
            return Primitive(destination, offset, value, skip);
        }

        static int EnumBytes(byte[] destination, int offset, Type type, object value)
        {
            Type t = Enum.GetUnderlyingType(type);
            if (t == typeof(byte)) return Primitive(destination, offset, (byte)value);
            if (t == typeof(sbyte)) return Primitive(destination, offset, (sbyte)value);
            if (t == typeof(ushort)) return Primitive(destination, offset, (ushort)value);
            if (t == typeof(short)) return Primitive(destination, offset, (short)value);
            if (t == typeof(uint)) return Primitive(destination, offset, (uint)value);
            if (t == typeof(int)) return Primitive(destination, offset, (int)value);
            if (t == typeof(ulong)) return Primitive(destination, offset, (ulong)value);
            if (t == typeof(long)) return Primitive(destination, offset, (long)value);
            throw new NotSupportedException(type.FullName);
        }

        public static int StoreScalar<T>(byte[] destination, int offset, T value) where T : struct
        {
            if (typeof(T).IsPrimitive && typeof(T) != typeof(IntPtr) && typeof(T) != typeof(UIntPtr))
                return Primitive(destination, offset, value);
            if (typeof(T).BaseType == typeof(Enum)) return EnumBytes(destination, offset, typeof(T), value);
            if (value is IScalarSnapshot record) return record.WriteScalar(destination, offset);
            if (value is System.Numerics.Matrix4x4 matrix)
            {
                if (destination != null) Buffer.BlockCopy(matrix.Elements(), 0, destination, offset, 64);
                return checked(offset + 64);
            }
            if (value is System.Numerics.Vector4 v4)
            {
                offset = Primitive(destination, offset, v4.X);
                offset = Primitive(destination, offset, v4.Y);
                offset = Primitive(destination, offset, v4.Z);
                return Primitive(destination, offset, v4.W);
            }
            if (value is System.Numerics.Vector3 v3)
            {
                offset = Primitive(destination, offset, v3.X);
                offset = Primitive(destination, offset, v3.Y);
                return Primitive(destination, offset, v3.Z);
            }
            if (value is System.Numerics.Vector2 v2)
            {
                offset = Primitive(destination, offset, v2.X);
                return Primitive(destination, offset, v2.Y);
            }
            throw new NotSupportedException("No managed byte layout for " + typeof(T).FullName);
        }

        public static int CheckScalarSize(int start, int end, int size)
        {
            if (checked(end - start) != size)
                throw new NotSupportedException("Managed scalar wrote " + (end - start) + " bytes, expected " + size);
            return end;
        }

        public static ReadOnlySpan<byte> ScalarBytes<T>(T value) where T : struct
        {
            var result = new byte[StoreScalar(null, 0, value)];
            CheckScalarSize(0, StoreScalar(result, 0, value), result.Length);
            return result;
        }
    }
}
#endif
