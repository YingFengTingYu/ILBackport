using System.Numerics;

namespace System
{
    // Two 64-bit limbs. Arithmetic wraps at 128 bits just like the unchecked operators.
    public struct UInt128 : IEquatable<UInt128>
    {
        internal readonly ulong Hi, Lo;
        internal UInt128(ulong hi, ulong lo) { Hi = hi; Lo = lo; }
        public static UInt128 MaxValue => new UInt128(ulong.MaxValue, ulong.MaxValue);
        public static UInt128 Zero => default;
        public static UInt128 One => new UInt128(0, 1);
        public static explicit operator int(UInt128 v) => unchecked((int)v.Lo);
        public static implicit operator UInt128(byte v) => new UInt128(0, v);
        public static implicit operator UInt128(ulong v) => new UInt128(0, v);
        public static explicit operator UInt128(int v) => (UInt128)(long)v;
        public static explicit operator UInt128(long v) => new UInt128(v < 0 ? ulong.MaxValue : 0, (ulong)v);
        public static explicit operator ulong(UInt128 v) => v.Lo;
        public static explicit operator uint(UInt128 v) => (uint)v.Lo;
        public static explicit operator Int128(UInt128 v) => new Int128(v);
        public static UInt128 operator +(UInt128 a, UInt128 b)
        {
            ulong lo = a.Lo + b.Lo;
            return new UInt128(a.Hi + b.Hi + (lo < a.Lo ? 1UL : 0), lo);
        }
        public static UInt128 operator ++(UInt128 a) => a + 1UL;
        public static UInt128 operator -(UInt128 a, UInt128 b) =>
            new UInt128(a.Hi - b.Hi - (a.Lo < b.Lo ? 1UL : 0), a.Lo - b.Lo);
        public static UInt128 operator &(UInt128 a, UInt128 b) => new UInt128(a.Hi & b.Hi, a.Lo & b.Lo);
        public static UInt128 operator |(UInt128 a, UInt128 b) => new UInt128(a.Hi | b.Hi, a.Lo | b.Lo);
        public static UInt128 operator <<(UInt128 a, int n)
        {
            n &= 127;
            if (n == 0) return a;
            if (n >= 64) return new UInt128(a.Lo << (n - 64), 0);
            return new UInt128((a.Hi << n) | (a.Lo >> (64 - n)), a.Lo << n);
        }
        public static UInt128 operator >>(UInt128 a, int n)
        {
            n &= 127;
            if (n == 0) return a;
            if (n >= 64) return new UInt128(0, a.Hi >> (n - 64));
            return new UInt128(a.Hi >> n, (a.Lo >> n) | (a.Hi << (64 - n)));
        }
        public static bool operator ==(UInt128 a, UInt128 b) => a.Lo == b.Lo && a.Hi == b.Hi;
        public static bool operator !=(UInt128 a, UInt128 b) => !(a == b);
        public static bool operator >(UInt128 a, UInt128 b) => a.Hi > b.Hi || a.Hi == b.Hi && a.Lo > b.Lo;
        public static bool operator <(UInt128 a, UInt128 b) => b > a;
        public static bool operator >=(UInt128 a, UInt128 b) => !(a < b);
        public static bool operator <=(UInt128 a, UInt128 b) => !(a > b);
        public override int GetHashCode() => Hi.GetHashCode() ^ Lo.GetHashCode();
        public override bool Equals(object v) => v is UInt128 x && this == x;
        public bool Equals(UInt128 v) => this == v;
        public static UInt128 operator *(UInt128 a, UInt128 b)
        {
            ulong p = (ulong)(uint)a.Lo * (uint)b.Lo;
            ulong q = (a.Lo >> 32) * (uint)b.Lo + (p >> 32);
            ulong r = (b.Lo >> 32) * (uint)a.Lo + (uint)q;
            ulong hi = (a.Lo >> 32) * (b.Lo >> 32) + (q >> 32) + (r >> 32) + a.Hi * b.Lo + b.Hi * a.Lo;
            return new UInt128(hi, (r << 32) | (uint)p);
        }
        internal int Highest => Hi == 0 ? BitOperations.Log2(Lo) : 64 + BitOperations.Log2(Hi);
        public static ValueTuple<UInt128, UInt128> DivRem(UInt128 a, UInt128 b)
        {
            if (b.Hi == 0 && a.Hi == 0)
                return new ValueTuple<UInt128, UInt128>(a.Lo / b.Lo, a.Lo % b.Lo);
            if (b == 0UL) throw new DivideByZeroException();
            if (a < b) return new ValueTuple<UInt128, UInt128>(0UL, a);
            int n = a.Highest - b.Highest;
            UInt128 d = b << n;
            ulong high = 0, low = 0, ah = a.Hi, al = a.Lo, dh = d.Hi, dl = d.Lo;
            for (; n >= 0; n--)
            {
                if (ah > dh || ah == dh && al >= dl)
                {
                    ah -= dh + (al < dl ? 1UL : 0);
                    al -= dl;
                    if (n >= 64) high |= 1UL << (n - 64);
                    else low |= 1UL << n;
                }
                dl = (dl >> 1) | (dh << 63);
                dh >>= 1;
            }
            return new ValueTuple<UInt128, UInt128>(new UInt128(high, low), new UInt128(ah, al));
        }
        public static UInt128 operator /(UInt128 a, UInt128 b) => DivRem(a, b).Item1;
        public override string ToString()
        {
            var n = this;
            string result = "";
            do
            {
                var pair = DivRem(n, 10UL);
                result = (char)('0' + (int)pair.Item2.Lo) + result;
                n = pair.Item1;
            } while (n != 0UL);
            return result;
        }
    }

    public struct Int128 : IComparable<Int128>, IEquatable<Int128>
    {
        UInt128 bits;
        internal Int128(UInt128 value) { bits = value; }
        long Hi => (long)bits.Hi;
        public static Int128 MaxValue => new Int128(new UInt128(long.MaxValue, ulong.MaxValue));
        public static Int128 MinValue => new Int128(new UInt128(1UL << 63, 0));
        public static implicit operator Int128(int v) => new Int128((UInt128)v);
        public static implicit operator Int128(uint v) => new Int128((ulong)v);
        public static implicit operator Int128(long v) => new Int128((UInt128)v);
        public static implicit operator Int128(ulong v) => new Int128(v);
        public static explicit operator int(Int128 v) => (int)v.bits.Lo;
        public static explicit operator uint(Int128 v) => (uint)v.bits.Lo;
        public static explicit operator long(Int128 v) => (long)v.bits.Lo;
        public static explicit operator UInt128(Int128 v) => v.bits;
        public static explicit operator double(Int128 v)
        {
            UInt128 a = v.Magnitude;
            int shift = a.Highest - 52;
            double d;
            if (shift <= 0) d = a.Lo;
            else
            {
                // Round one time, with the implicit leading bit included.
                ulong top = (a >> shift).Lo;
                UInt128 rest = a - ((UInt128)top << shift);
                UInt128 half = (UInt128)1UL << (shift - 1);
                if (rest > half || rest == half && (top & 1) != 0) top++;
                d = top * BitConverter.Int64BitsToDouble((1023L + shift) << 52);
            }
            return v.Hi < 0 ? -d : d;
        }
        UInt128 Magnitude => Hi < 0 ? (UInt128)0UL - bits : bits;
        public static Int128 Abs(Int128 x)
        {
            if (x == MinValue) throw new OverflowException();
            return new Int128(x.Magnitude);
        }
        public static Int128 operator -(Int128 a) => new Int128((UInt128)0UL - a.bits);
        public static Int128 operator ~(Int128 a) => new Int128(new UInt128(~a.bits.Hi, ~a.bits.Lo));
        public static Int128 operator ^(Int128 a, Int128 b) => new Int128(new UInt128(a.bits.Hi ^ b.bits.Hi, a.bits.Lo ^ b.bits.Lo));
        public static Int128 operator &(Int128 a, Int128 b) => new Int128(a.bits & b.bits);
        public static Int128 operator +(Int128 a, Int128 b) => new Int128(a.bits + b.bits);
        public static Int128 operator -(Int128 a, Int128 b) => new Int128(a.bits - b.bits);
        public static Int128 operator *(Int128 a, Int128 b) => new Int128(a.bits * b.bits);
        public static Int128 operator /(Int128 a, Int128 b)
        {
            if (a == MinValue && b == -1) throw new OverflowException();
            var q = new Int128(a.Magnitude / b.Magnitude);
            return (a.Hi < 0) != (b.Hi < 0) ? -q : q;
        }
        public static Int128 operator %(Int128 a, Int128 b) => a - (a / b) * b;
        public static Int128 operator <<(Int128 a, int n) => new Int128(a.bits << n);
        public static Int128 operator >>(Int128 a, int n) => a.Hi < 0 ? ~new Int128((~a).bits >> n) : new Int128(a.bits >> n);
        public static bool operator ==(Int128 a, Int128 b) => a.bits == b.bits;
        public static bool operator !=(Int128 a, Int128 b) => a.bits != b.bits;
        public static bool operator >(Int128 a, Int128 b) => a.Hi > b.Hi || a.Hi == b.Hi && a.bits.Lo > b.bits.Lo;
        public static bool operator <(Int128 a, Int128 b) => b > a;
        public static bool operator >=(Int128 a, Int128 b) => !(a < b);
        public static bool operator <=(Int128 a, Int128 b) => !(a > b);
        public int CompareTo(Int128 other) => this > other ? 1 : this == other ? 0 : -1;
        public override int GetHashCode() => bits.GetHashCode();
        public override bool Equals(object v) => v is Int128 x && this == x;
        public bool Equals(Int128 v) => this == v;
        public override string ToString() => (Hi < 0 ? "-" : "") + Magnitude.ToString();
    }
}

namespace System.Numerics
{
    public static class BitOperations
    {
        public static int LeadingZeroCount(uint value) => value == 0 ? 32 : 31 - Log2(value);
        public static int LeadingZeroCount(ulong value) => value == 0 ? 64 : 63 - Log2(value);
        public static int TrailingZeroCount(ulong value) => value == 0 ? 64 : Log2(value & unchecked(0UL - value));
        public static uint RotateLeft(uint value, int offset) => (value << offset) | (value >> -offset);
        public static uint RotateRight(uint value, int offset) => (value >> offset) | (value << -offset);
        public static ulong RotateLeft(ulong value, int offset) => (value << offset) | (value >> -offset);
        public static ulong RotateRight(ulong value, int offset) => (value >> offset) | (value << -offset);
#if NATIVE_SPANS
        public static int LeadingZeroCount(nuint value) => IntPtr.Size == 8 ? LeadingZeroCount((ulong)value) : LeadingZeroCount((uint)value);
        public static int TrailingZeroCount(nuint value) => IntPtr.Size == 8 ? TrailingZeroCount((ulong)value) : TrailingZeroCount((uint)value);
#endif
        public static int TrailingZeroCount(uint value) => value == 0 ? 32 : Log2(value & unchecked(0u - value));
        public static uint RoundUpToPowerOf2(uint value)
        {
            if (value == 0 || value > 0x80000000u) return 0;
            return value == 1 ? 1u : 2u << Log2(value - 1);
        }
        public static bool IsPow2(int value) => value > 0 && IsPow2((uint)value);
        public static bool IsPow2(uint value) => value != 0 && (value & (value - 1)) == 0;
        public static int Log2(uint v) => Log2((ulong)v);
        public static int PopCount(uint value)
        {
            int n = 0;
            while (value != 0) { n++; value &= value - 1; }
            return n;
        }
        public static int Log2(ulong v)
        {
            int n = 0;
            if (v >> 32 != 0) { n = 32; v >>= 32; }
            if (v >> 16 != 0) { n += 16; v >>= 16; }
            if (v >> 8 != 0) { n += 8; v >>= 8; }
            if (v >> 4 != 0) { n += 4; v >>= 4; }
            if (v >> 2 != 0) { n += 2; v >>= 2; }
            return v > 1 ? n + 1 : n;
        }
    }
}
