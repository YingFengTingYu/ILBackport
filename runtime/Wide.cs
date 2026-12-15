namespace System.Numerics
{
    // Bounded positive intermediates for Q76.52 division and Newton square roots.
    // The largest operand in either path is strictly below 2^180.
    public struct Wide
    {
        UInt128 hi, lo;
        Wide(UInt128 high, UInt128 low) { hi = high; lo = low; }
        public static Wide One => new Wide(0UL, 1UL);
        public static implicit operator Wide(UInt128 n) => new Wide(0UL, n);
        public static implicit operator Wide(int n) => n < 0 ? throw new OverflowException() : new Wide(0UL, (ulong)n);
        public static explicit operator UInt128(Wide v) => v.hi == 0UL ? v.lo : throw new OverflowException();
        public static explicit operator Int128(Wide v) => (Int128)(UInt128)v;
        public bool IsEven => (lo.Lo & 1) == 0;
        public long GetBitLength() => hi != 0UL ? 129 + hi.Highest : lo != 0UL ? 1 + lo.Highest : 0;
        public static Wide operator +(Wide x, Wide y)
        {
            var sum = x.lo + y.lo;
            return new Wide(x.hi + y.hi + (sum < x.lo ? 1UL : 0UL), sum);
        }
        public static Wide operator ++(Wide x) => x + One;
        public static Wide operator -(Wide x, Wide y)
        {
            if (y > x) throw new OverflowException();
            return new Wide(x.hi - y.hi - (x.lo < y.lo ? 1UL : 0UL), x.lo - y.lo);
        }
        public static Wide operator <<(Wide x, int n)
        {
            if (n < 0 || n + x.GetBitLength() > 256) throw new OverflowException();
            if (n == 0) return x;
            if (n >= 128) return new Wide(x.lo << (n - 128), 0UL);
            return new Wide((x.hi << n) | (x.lo >> (128 - n)), x.lo << n);
        }
        public static Wide operator >>(Wide x, int n)
        {
            if (n == 0) return x;
            if (n >= 128) return new Wide(0UL, n >= 256 ? (UInt128)0UL : x.hi >> (n - 128));
            return new Wide(x.hi >> n, (x.lo >> n) | (x.hi << (128 - n)));
        }
        public static Wide operator *(Wide x, Wide y)
        {
            var a = (UInt128)x; var b = (UInt128)y;
            UInt128 ab = (UInt128)a.Lo * b.Lo;
            UInt128 l = (UInt128)a.Lo * b.Hi, r = (UInt128)a.Hi * b.Lo;
            UInt128 cross = (ab >> 64) + l.Lo + r.Lo;
            return new Wide((UInt128)a.Hi * b.Hi + (l >> 64) + (r >> 64) + (cross >> 64), (cross << 64) | ab.Lo);
        }
        public static bool operator ==(Wide x, Wide y) => x.hi == y.hi && x.lo == y.lo;
        public static bool operator !=(Wide x, Wide y) => !(x == y);
        public static bool operator >(Wide x, Wide y) => x.hi > y.hi || x.hi == y.hi && x.lo > y.lo;
        public static bool operator <(Wide x, Wide y) => y > x;
        public static bool operator >=(Wide x, Wide y) => !(x < y);
        public static bool operator <=(Wide x, Wide y) => !(x > y);
        public override bool Equals(object obj) => obj is Wide w && this == w;
        public override int GetHashCode() => hi.GetHashCode() ^ lo.GetHashCode();
        public static Wide operator /(Wide x, Wide y) => DivRem(x, y, out _);
        public static Wide DivRem(Wide x, Wide y, out Wide rem)
        {
            int bits = (int)y.GetBitLength();
            if (bits == 0) throw new DivideByZeroException();
            Wide q = default;
            int n = (int)x.GetBitLength() - bits;
            if (n >= 0)
            {
                Wide d = y << n;
                for (; n >= 0; n--, d = d >> 1)
                    if (x >= d) { x -= d; q += One << n; }
            }
            rem = x;
            return q;
        }
    }

#if !NETSTANDARD2_1 && !STANDARD_VECTORS
    public struct Matrix3x2
    {
        public float M11, M12, M21, M22, M31, M32;
#if !NETSTANDARD2_0 && !NETSTANDARD2_1
        public Matrix3x2(float a, float b, float c, float d, float x, float y)
        {
            M11 = a; M12 = b; M21 = c; M22 = d; M31 = x; M32 = y;
        }
        public bool IsIdentity => this == Identity;
        public static bool operator ==(Matrix3x2 a, Matrix3x2 b) =>
            a.M11 == b.M11 && a.M12 == b.M12 && a.M21 == b.M21 && a.M22 == b.M22 && a.M31 == b.M31 && a.M32 == b.M32;
        public static bool operator !=(Matrix3x2 a, Matrix3x2 b) => !(a == b);
        public override bool Equals(object other) => other is Matrix3x2 m && m == this;
        public override int GetHashCode() => HashCode.Combine(M11, M12, M21, M22, M31, M32);
        public static Matrix3x2 CreateTranslation(Vector2 p) => CreateTranslation(p.X, p.Y);
        public static Matrix3x2 CreateScale(float s) => CreateScale(s, s);
        public static Matrix3x2 CreateScale(Vector2 s) => CreateScale(s.X, s.Y);
        public static Matrix3x2 CreateScale(float s, Vector2 p) => CreateScale(s, s, p);
        public static Matrix3x2 CreateScale(float x, float y, Vector2 p) => Center(CreateScale(x, y), p);
        public static Matrix3x2 CreateRotation(float a, Vector2 p) => Center(CreateRotation(a), p);
        public static Matrix3x2 CreateSkew(float x, float y) => new Matrix3x2(1, (float)Math.Tan(y), (float)Math.Tan(x), 1, 0, 0);
        public static Matrix3x2 CreateSkew(float x, float y, Vector2 p) => Center(CreateSkew(x, y), p);
        static Matrix3x2 Center(Matrix3x2 m, Vector2 p) => CreateTranslation(-p) * m * CreateTranslation(p);
        public static bool Invert(Matrix3x2 m, out Matrix3x2 inverse)
        {
            float d = m.GetDeterminant();
            if (d == 0)
            {
                inverse = new Matrix3x2(float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN);
                return false;
            }
            inverse = new Matrix3x2(m.M22 / d, -m.M12 / d, -m.M21 / d, m.M11 / d,
                (m.M21 * m.M32 - m.M31 * m.M22) / d, (m.M31 * m.M12 - m.M11 * m.M32) / d);
            return true;
        }
#endif
        public static Matrix3x2 Identity => CreateScale(1, 1);
        public static Matrix3x2 CreateScale(float x, float y) => new Matrix3x2 { M11 = x, M22 = y };
        public static Matrix3x2 CreateTranslation(float x, float y) => new Matrix3x2 { M11 = 1, M22 = 1, M31 = x, M32 = y };
        public static Matrix3x2 CreateRotation(float a)
        {
            float s = (float)Math.Sin(a), c = (float)Math.Cos(a);
            return new Matrix3x2 { M11 = c, M12 = s, M21 = -s, M22 = c };
        }
        public float GetDeterminant() => M11 * M22 - M12 * M21;
        public static Matrix3x2 operator *(Matrix3x2 a, Matrix3x2 b) => new Matrix3x2
        {
            M11 = a.M11 * b.M11 + a.M12 * b.M21,
            M12 = a.M11 * b.M12 + a.M12 * b.M22,
            M21 = a.M21 * b.M11 + a.M22 * b.M21,
            M22 = a.M21 * b.M12 + a.M22 * b.M22,
            M31 = a.M31 * b.M11 + a.M32 * b.M21 + b.M31,
            M32 = a.M31 * b.M12 + a.M32 * b.M22 + b.M32
        };
    }
#endif
}
