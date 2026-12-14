#if !NETSTANDARD2_0 && !NETSTANDARD2_1
namespace System.Numerics
{
    // Row-vector convention used by System.Numerics.
    public struct Matrix4x4 : IEquatable<Matrix4x4>
    {
        public float M11, M12, M13, M14;
        public float M21, M22, M23, M24;
        public float M31, M32, M33, M34;
        public float M41, M42, M43, M44;

        public static Matrix4x4 Identity => new Matrix4x4 { M11 = 1, M22 = 1, M33 = 1, M44 = 1 };

        public static Matrix4x4 CreateLookAt(Vector3 position, Vector3 target, Vector3 up)
        {
            var z = Vector3.Normalize(position - target);
            var x = Vector3.Normalize(Vector3.Cross(up, z));
            var y = Vector3.Cross(z, x);
            return new Matrix4x4
            {
                M11 = x.X, M12 = y.X, M13 = z.X,
                M21 = x.Y, M22 = y.Y, M23 = z.Y,
                M31 = x.Z, M32 = y.Z, M33 = z.Z,
                M41 = -Vector3.Dot(position, x), M42 = -Vector3.Dot(position, y),
                M43 = -Vector3.Dot(position, z), M44 = 1
            };
        }

        public static Matrix4x4 CreatePerspectiveFieldOfView(float fov, float aspect, float near, float far)
        {
            if (fov <= 0 || fov >= Math.PI || near <= 0 || far <= near) throw new ArgumentOutOfRangeException();
            float height = 1f / (float)Math.Tan(fov * .5f);
            float range = float.IsPositiveInfinity(far) ? -1 : far / (near - far);
            return new Matrix4x4 { M11 = height / aspect, M22 = height, M33 = range, M34 = -1, M43 = near * range };
        }

        public static Matrix4x4 Transpose(Matrix4x4 a) => new Matrix4x4
        {
            M11 = a.M11, M12 = a.M21, M13 = a.M31, M14 = a.M41,
            M21 = a.M12, M22 = a.M22, M23 = a.M32, M24 = a.M42,
            M31 = a.M13, M32 = a.M23, M33 = a.M33, M34 = a.M43,
            M41 = a.M14, M42 = a.M24, M43 = a.M34, M44 = a.M44
        };

        public static Matrix4x4 operator *(Matrix4x4 a, Matrix4x4 b) => new Matrix4x4
        {
            M11 = a.M11 * b.M11 + a.M12 * b.M21 + a.M13 * b.M31 + a.M14 * b.M41,
            M12 = a.M11 * b.M12 + a.M12 * b.M22 + a.M13 * b.M32 + a.M14 * b.M42,
            M13 = a.M11 * b.M13 + a.M12 * b.M23 + a.M13 * b.M33 + a.M14 * b.M43,
            M14 = a.M11 * b.M14 + a.M12 * b.M24 + a.M13 * b.M34 + a.M14 * b.M44,
            M21 = a.M21 * b.M11 + a.M22 * b.M21 + a.M23 * b.M31 + a.M24 * b.M41,
            M22 = a.M21 * b.M12 + a.M22 * b.M22 + a.M23 * b.M32 + a.M24 * b.M42,
            M23 = a.M21 * b.M13 + a.M22 * b.M23 + a.M23 * b.M33 + a.M24 * b.M43,
            M24 = a.M21 * b.M14 + a.M22 * b.M24 + a.M23 * b.M34 + a.M24 * b.M44,
            M31 = a.M31 * b.M11 + a.M32 * b.M21 + a.M33 * b.M31 + a.M34 * b.M41,
            M32 = a.M31 * b.M12 + a.M32 * b.M22 + a.M33 * b.M32 + a.M34 * b.M42,
            M33 = a.M31 * b.M13 + a.M32 * b.M23 + a.M33 * b.M33 + a.M34 * b.M43,
            M34 = a.M31 * b.M14 + a.M32 * b.M24 + a.M33 * b.M34 + a.M34 * b.M44,
            M41 = a.M41 * b.M11 + a.M42 * b.M21 + a.M43 * b.M31 + a.M44 * b.M41,
            M42 = a.M41 * b.M12 + a.M42 * b.M22 + a.M43 * b.M32 + a.M44 * b.M42,
            M43 = a.M41 * b.M13 + a.M42 * b.M23 + a.M43 * b.M33 + a.M44 * b.M43,
            M44 = a.M41 * b.M14 + a.M42 * b.M24 + a.M43 * b.M34 + a.M44 * b.M44
        };

        internal float[] Elements() => new float[] {
            M11, M12, M13, M14,
            M21, M22, M23, M24,
            M31, M32, M33, M34,
            M41, M42, M43, M44
        };

        public static bool Invert(Matrix4x4 matrix, out Matrix4x4 result)
        {
            // Gauss-Jordan elimination with partial pivoting on [M | I].
            var input = matrix.Elements();
            var a = new double[32];
            for (int i = 0; i < 16; i++) a[i / 4 * 8 + i % 4] = input[i];
            for (int i = 0; i < 4; i++) a[i * 9 + 4] = 1;
            for (int col = 0; col < 4; col++)
            {
                int row = col * 8, pivot = row;
                for (int k = row + 8; k < 32; k += 8)
                    if (Math.Abs(a[k + col]) > Math.Abs(a[pivot + col])) pivot = k;
                double scale = a[pivot + col];
                if (scale == 0)
                {
                    result = new Matrix4x4 {
                        M11 = float.NaN, M12 = float.NaN, M13 = float.NaN, M14 = float.NaN,
                        M21 = float.NaN, M22 = float.NaN, M23 = float.NaN, M24 = float.NaN,
                        M31 = float.NaN, M32 = float.NaN, M33 = float.NaN, M34 = float.NaN,
                        M41 = float.NaN, M42 = float.NaN, M43 = float.NaN, M44 = float.NaN
                    };
                    return false;
                }
                for (int j = 0; j < 8; j++)
                {
                    double value = a[pivot + j];
                    a[pivot + j] = a[row + j];
                    a[row + j] = value / scale;
                }
                for (int k = 0; k < 32; k += 8)
                {
                    if (k == row) continue;
                    double factor = a[k + col];
                    for (int j = 0; j < 8; j++) a[k + j] -= factor * a[row + j];
                }
            }
            result = new Matrix4x4
            {
                M11 = (float)a[4], M12 = (float)a[5], M13 = (float)a[6], M14 = (float)a[7],
                M21 = (float)a[12], M22 = (float)a[13], M23 = (float)a[14], M24 = (float)a[15],
                M31 = (float)a[20], M32 = (float)a[21], M33 = (float)a[22], M34 = (float)a[23],
                M41 = (float)a[28], M42 = (float)a[29], M43 = (float)a[30], M44 = (float)a[31]
            };
            return true;
        }

        public bool Equals(Matrix4x4 other) =>
            M11.Equals(other.M11) && M12.Equals(other.M12) && M13.Equals(other.M13) && M14.Equals(other.M14) &&
            M21.Equals(other.M21) && M22.Equals(other.M22) && M23.Equals(other.M23) && M24.Equals(other.M24) &&
            M31.Equals(other.M31) && M32.Equals(other.M32) && M33.Equals(other.M33) && M34.Equals(other.M34) &&
            M41.Equals(other.M41) && M42.Equals(other.M42) && M43.Equals(other.M43) && M44.Equals(other.M44);
        public override bool Equals(object value) => value is Matrix4x4 other && Equals(other);
        public override int GetHashCode() => M11.GetHashCode() ^ M22.GetHashCode() ^ M33.GetHashCode() ^ M44.GetHashCode();
        public static bool operator ==(Matrix4x4 a, Matrix4x4 b) =>
            a.M11 == b.M11 && a.M12 == b.M12 && a.M13 == b.M13 && a.M14 == b.M14 &&
            a.M21 == b.M21 && a.M22 == b.M22 && a.M23 == b.M23 && a.M24 == b.M24 &&
            a.M31 == b.M31 && a.M32 == b.M32 && a.M33 == b.M33 && a.M34 == b.M34 &&
            a.M41 == b.M41 && a.M42 == b.M42 && a.M43 == b.M43 && a.M44 == b.M44;
        public static bool operator !=(Matrix4x4 a, Matrix4x4 b) => !(a == b);
    }
}
#endif
