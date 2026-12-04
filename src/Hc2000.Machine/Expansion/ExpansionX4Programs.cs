using System.Numerics;

namespace Hc2000.Machine.Expansion;

// hc2000-x4-workstation: arithmetic in a program's own number format as that program's own code does it, so a program
// whose operations go to the card prints what it printed before. Turbo Pascal 1.00's runtime keeps 40-bit significands
// with no guard bits: aligning an operand, a carry out of an addition and the product's and the quotient's low part are
// all chopped.
internal static partial class ExpansionX4Math
{
    private const int TurboBits = 40;

    private static X4NumericResult TurboArithmetic(byte operation, ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        var (aZero, aNegative, aExponent, aSignificand) = TurboDecode(first);
        var (bZero, bNegative, bExponent, bSignificand) = TurboDecode(second);
        var top = BigInteger.One << TurboBits;
        var half = BigInteger.One << (TurboBits - 1);
        switch (operation)
        {
            case 1:
            case 2:
            {
                if (operation == 2) bNegative = !bNegative;
                if (bZero) return TurboResult(aZero, aNegative, aExponent, aSignificand);
                if (aZero) return TurboResult(false, bNegative, bExponent, bSignificand);
                var exponent = Math.Max(aExponent, bExponent);
                var a = aSignificand >> (exponent - aExponent);
                var b = bSignificand >> (exponent - bExponent);
                BigInteger significand;
                bool negative;
                if (aNegative == bNegative)
                {
                    significand = a + b;
                    negative = aNegative;
                    if (significand >= top)
                    {
                        significand >>= 1;
                        if (++exponent > 255) return X4NumericResult.Error(X4NumericStatus.NativeRange);
                    }
                }
                else
                {
                    negative = a >= b ? aNegative : bNegative;
                    significand = BigInteger.Abs(a - b);
                    if (significand.IsZero) return TurboResult(true, false, 0, 0);
                    while (significand < half)
                    {
                        significand <<= 1;
                        if (--exponent == 0) return TurboResult(true, false, 0, 0);
                    }
                }
                return TurboResult(false, negative, exponent, significand);
            }
            case 3:
            {
                if (aZero || bZero) return TurboResult(true, false, 0, 0);
                var sum = aExponent + bExponent;
                if (sum < 128) return TurboResult(true, false, 0, 0);
                var exponent = sum - 128;
                if (exponent > 255) return X4NumericResult.Error(X4NumericStatus.NativeRange);
                var product = aSignificand * bSignificand;
                BigInteger significand;
                if (product >= BigInteger.One << (2 * TurboBits - 1)) significand = product >> TurboBits;
                else
                {
                    significand = product >> (TurboBits - 1);
                    if (exponent > 0) exponent--;
                }
                return exponent == 0 ? TurboResult(true, false, 0, 0) : TurboResult(false, aNegative != bNegative, exponent, significand);
            }
            default:
            {
                if (bZero) return X4NumericResult.Error(X4NumericStatus.DivideByZero);
                if (aZero) return TurboResult(true, false, 0, 0);
                var exponent = aExponent - bExponent + 128;
                BigInteger significand;
                if (aSignificand >= bSignificand)
                {
                    significand = (aSignificand << (TurboBits - 1)) / bSignificand;
                    exponent++;
                }
                else significand = (aSignificand << TurboBits) / bSignificand;
                if (exponent > 255) return X4NumericResult.Error(X4NumericStatus.NativeRange);
                return exponent <= 0 ? TurboResult(true, false, 0, 0) : TurboResult(false, aNegative != bNegative, exponent, significand);
            }
        }
    }

    private static (bool Zero, bool Negative, int Exponent, BigInteger Significand) TurboDecode(ReadOnlySpan<byte> bytes)
    {
        if (bytes[0] == 0) return (true, false, 0, BigInteger.Zero);
        var fraction = new byte[6];
        bytes[1..6].CopyTo(fraction);
        var negative = (fraction[4] & 0x80) != 0;
        fraction[4] &= 0x7f;
        var significand = new BigInteger(fraction, isUnsigned: true, isBigEndian: false) + (BigInteger.One << (TurboBits - 1));
        return (false, negative, bytes[0], significand);
    }

    private static X4NumericResult TurboResult(bool zero, bool negative, int exponent, BigInteger significand)
    {
        var result = new byte[6];
        if (!zero)
        {
            result[0] = (byte)exponent;
            var fraction = significand - (BigInteger.One << (TurboBits - 1));
            var raw = fraction.ToByteArray(isUnsigned: true, isBigEndian: false);
            Array.Copy(raw, 0, result, 1, Math.Min(raw.Length, 5));
            if (negative) result[5] |= 0x80;
        }
        return new(X4NumericStatus.Success, X4NumericFlags.None, result);
    }

    // Turbo Pascal 1.00's Sqrt, Sin, Cos, ArcTan, Ln and Exp, step by step as its runtime takes them: the same reductions,
    // the same series with the same coefficients, each step in the runtime's own arithmetic above, so the card's answer is
    // the runtime's to the last bit. A step the runtime would take out of range ends in an error, and the program's own
    // code then runs instead, as when the card is not there.
    private readonly record struct TpReal(byte L, byte H, byte E, byte D, byte C, byte B)
    {
        public bool Negative => (B & 0x80) != 0;
        public byte[] Bytes => [L, H, E, D, C, B];
        public static TpReal At(ReadOnlySpan<byte> bytes, int index = 0)
        {
            var at = bytes[(index * 6)..];
            return new(at[0], at[1], at[2], at[3], at[4], at[5]);
        }
        public TpReal Scaled(int delta) => this with { L = (byte)(L + delta) };
        public TpReal Abs => this with { B = (byte)(B & 0x7f) };
        public TpReal Flipped => this with { B = (byte)(B ^ 0x80) };
    }

    private sealed class TpStop(X4NumericStatus status) : Exception
    {
        public X4NumericStatus Status { get; } = status;
    }

    private static readonly TpReal TpOne = new(0x81, 0, 0, 0, 0, 0);
    private static readonly TpReal TpPi = new(0x82, 0x21, 0xA2, 0xDA, 0x0F, 0x49);
    private static readonly TpReal TpSqrt2 = new(0x81, 0xFA, 0x33, 0xF3, 0x04, 0x35);
    private static readonly TpReal TpLn2 = new(0x80, 0xD2, 0xF7, 0x17, 0x72, 0x31);
    private static readonly TpReal TpThird = new(0x7F, 0xAA, 0xAA, 0xAA, 0xAA, 0x2A);
    private static readonly TpReal TpTan15 = new(0x7E, 0x4A, 0x8E, 0xE9, 0xCF, 0x06);

    // -1/11!, 1/9!, -1/7!, 1/5!, -1/3!: the sine of a third of the argument.
    private static ReadOnlySpan<byte> TpSinSeries =>
    [
        0x67, 0xAA, 0x3F, 0x2B, 0x32, 0xD7, 0x6E, 0xB6, 0x2A, 0x1D, 0xEF, 0x38, 0x74, 0x0D, 0xD0, 0x00, 0x0D, 0xD0,
        0x7A, 0x88, 0x88, 0x88, 0x88, 0x08, 0x7E, 0xAB, 0xAA, 0xAA, 0xAA, 0xAA,
    ];

    // 1/13, 1/11, ... 1/3: twice the inverse hyperbolic tangent.
    private static ReadOnlySpan<byte> TpLnSeries =>
    [
        0x7D, 0x8A, 0x9D, 0xD8, 0x89, 0x1D, 0x7D, 0xE9, 0xA2, 0x8B, 0x2E, 0x3A, 0x7D, 0x8E, 0xE3, 0x38, 0x8E, 0x63,
        0x7E, 0x49, 0x92, 0x24, 0x49, 0x12, 0x7E, 0xCD, 0xCC, 0xCC, 0xCC, 0x4C, 0x7F, 0xAB, 0xAA, 0xAA, 0xAA, 0x2A,
    ];

    // ln2^8/8! ... ln2: two to a fraction.
    private static ReadOnlySpan<byte> TpExpSeries =>
    [
        0x6D, 0x2E, 0x1D, 0x11, 0x60, 0x31, 0x70, 0x46, 0x2C, 0xFE, 0xE5, 0x7F, 0x74, 0x36, 0x7C, 0x89, 0x84, 0x21,
        0x77, 0x53, 0x3C, 0xFF, 0xC3, 0x2E, 0x7A, 0xD2, 0x7D, 0x5B, 0x95, 0x1D, 0x7C, 0x25, 0xB8, 0x46, 0x58, 0x63,
        0x7E, 0x16, 0xFC, 0xEF, 0xFD, 0x75, 0x80, 0xD2, 0xF7, 0x17, 0x72, 0x31,
    ];

    // The arc tangent's three segments: below tan 22.5 about tan 15 and 15 degrees, below tan 37.5 about tan 30 and 30
    // degrees, above about 1 and 45 degrees.
    private static ReadOnlySpan<byte> TpArcTanSegments =>
    [
        0x7F, 0xE7, 0xCF, 0xCC, 0x13, 0x54, 0x7F, 0xF6, 0xF4, 0xA2, 0x30, 0x09, 0x7F, 0x6A, 0xC1, 0x91, 0x0A, 0x06,
        0x80, 0xB5, 0x9E, 0x8A, 0x6F, 0x44, 0x80, 0x82, 0x2C, 0x3A, 0xCD, 0x13, 0x80, 0x6A, 0xC1, 0x91, 0x0A, 0x06,
        0x81, 0x00, 0x00, 0x00, 0x00, 0x00, 0x80, 0x21, 0xA2, 0xDA, 0x0F, 0x49,
    ];

    // -1/11, 1/9, -1/7, 1/5, -1/3.
    private static ReadOnlySpan<byte> TpArcTanSeries =>
    [
        0x7D, 0xE8, 0xA2, 0x8B, 0x2E, 0xBA, 0x7D, 0x8E, 0xE3, 0x38, 0x8E, 0x63, 0x7E, 0x49, 0x92, 0x24, 0x49, 0x92,
        0x7E, 0xCD, 0xCC, 0xCC, 0xCC, 0x4C, 0x7F, 0xAB, 0xAA, 0xAA, 0xAA, 0xAA,
    ];

    private static X4NumericResult TurboFunction(byte operation, ReadOnlySpan<byte> operand)
    {
        var x = TpReal.At(operand);
        try
        {
            var result = operation switch
            {
                6 => TpSqrt(x),
                8 => TpSin(x),
                9 => TpSin(TpSub(TpPi.Scaled(-1), x)),
                10 => TpArcTan(x),
                11 => TpLn(x),
                _ => TpExp(x),
            };
            return new(X4NumericStatus.Success, X4NumericFlags.None, result.Bytes);
        }
        catch (TpStop stop)
        {
            return X4NumericResult.Error(stop.Status);
        }
    }

    // The runtime's operations on its registers: a zero is any real whose exponent byte is zero, and the runtime passes one
    // through as it stands.
    private static TpReal TpStep(byte operation, TpReal left, TpReal right)
    {
        var result = TurboArithmetic(operation, left.Bytes, right.Bytes);
        return result.Status == X4NumericStatus.Success ? TpReal.At(result.Bytes) : throw new TpStop(X4NumericStatus.NativeRange);
    }

    private static TpReal TpAdd(TpReal left, TpReal right) => right.L == 0 ? left : left.L == 0 ? right : TpStep(1, left, right);

    private static TpReal TpSub(TpReal left, TpReal right) => right.L == 0 ? left : left.L == 0 ? right.Flipped : TpStep(2, left, right);

    private static TpReal TpMul(TpReal left, TpReal right) => right.L == 0 ? default : left.L == 0 ? left : TpStep(3, left, right);

    private static TpReal TpDiv(TpReal left, TpReal right) =>
        left.L == 0 ? left : right.L == 0 ? throw new TpStop(X4NumericStatus.DivideByZero) : TpStep(4, left, right);

    private static bool TpLess(TpReal left, TpReal right)
    {
        if (((left.B ^ right.B) & 0x80) != 0) return left.Negative;
        int order;
        if (left.L != right.L) order = left.L.CompareTo(right.L);
        else if (left.L == 0) order = 0;
        else
        {
            order = left.B.CompareTo(right.B);
            if (order == 0) order = left.C.CompareTo(right.C);
            if (order == 0) order = left.D.CompareTo(right.D);
            if (order == 0) order = left.E.CompareTo(right.E);
            if (order == 0) order = left.H.CompareTo(right.H);
        }
        return left.Negative ? order > 0 : order < 0;
    }

    private static ulong TpField(TpReal value) =>
        (ulong)value.B << 32 | (ulong)value.C << 24 | (ulong)value.D << 16 | (ulong)value.E << 8 | value.H;

    private static TpReal TpTrunc(TpReal value)
    {
        if (value.L < 0x81) return default;
        var bits = value.L - 0x80;
        if (bits >= TurboBits) return value;
        var field = TpField(value) & (~0UL << (TurboBits - bits)) & ((1UL << TurboBits) - 1);
        return new(value.L, (byte)field, (byte)(field >> 8), (byte)(field >> 16), (byte)(field >> 24), (byte)(field >> 32));
    }

    private static TpReal TpFrac(TpReal value) => TpSub(value, TpTrunc(value));

    private static TpReal TpFromInteger(int value)
    {
        var word = value & 0xffff;
        if (word == 0) return default;
        var negative = (word & 0x8000) != 0;
        if (negative) word = -word & 0xffff;
        if (word == 0x8000) throw new TpStop(X4NumericStatus.NativeRange);
        var exponent = 0x90;
        do { word = word << 1 & 0xffff; exponent--; } while ((word & 0x8000) == 0);
        var high = (byte)(word >> 8);
        return new((byte)exponent, 0, 0, 0, (byte)word, negative ? high : (byte)(high & 0x7f));
    }

    // Rounds half away from zero, as the runtime's Round.
    private static int TpRound(TpReal value)
    {
        var sum = TpAdd(new TpReal(0x80, 0, 0, 0, 0, (byte)(value.Negative ? 0x80 : 0)), value);
        if ((sum.L & 0x80) == 0) return 0;
        if (sum.L > 0x8F) throw new TpStop(X4NumericStatus.NativeRange);
        var magnitude = (int)((TpField(sum) | 1UL << 39) >> (0xA8 - sum.L));
        return sum.Negative ? -magnitude & 0xffff : magnitude;
    }

    // 1 + c0 u^n + ... : the runtime's series in u.
    private static TpReal TpSeries(TpReal u, ReadOnlySpan<byte> table)
    {
        var count = table.Length / 6;
        var sum = TpMul(TpReal.At(table), u);
        for (var k = 1; k < count; k++) sum = TpMul(TpAdd(TpReal.At(table, k), sum), u);
        return TpAdd(TpOne, sum);
    }

    // t times the series in t squared.
    private static TpReal TpOddSeries(TpReal t, ReadOnlySpan<byte> table) => TpMul(t, TpSeries(TpMul(t, t), table));

    private static TpReal TpSqrt(TpReal x)
    {
        if (x.L == 0) return x;
        if (x.Negative) throw new TpStop(X4NumericStatus.Domain);
        var guess = (byte)(((sbyte)(byte)(x.L + 0x80) >> 1) + 0x80);
        var y = x with { L = guess };
        var close = guess - 0x14;
        for (var steps = 0; steps < 256; steps++)
        {
            var next = TpAdd(TpDiv(x, y), y).Scaled(-1);
            var change = TpSub(next, y);
            y = next;
            if (change.L < close) return y;
        }
        throw new TpStop(X4NumericStatus.InternalFailure);
    }

    // The argument comes down to [0, pi/2] by whole turns, a half turn (the sign) and a reflection; the sine of a third of
    // it then gives the sine by sin 3a = 3 sin a - 4 sin^3 a.
    private static TpReal TpSin(TpReal y)
    {
        if (y.L < 0x6C) return y;
        var turn = TpPi.Scaled(1);
        if (!TpLess(y.Abs, turn)) y = TpMul(TpFrac(TpDiv(y, turn)), turn);
        if (y.Negative) y = TpAdd(y, turn);
        var upper = !TpLess(y, TpPi);
        if (upper) y = TpSub(y, TpPi);
        if (!TpLess(y, TpPi.Scaled(-1))) y = TpSub(TpPi, y);
        if (y.L >= 0x6C)
        {
            var s = TpOddSeries(TpMul(TpThird, y), TpSinSeries);
            var cube = TpMul(TpMul(s, s), s);
            y = TpSub(TpAdd(s.Scaled(-1), s.Scaled(-2)), cube).Scaled(2);
        }
        return y.L == 0 || !upper ? y : y.Flipped;
    }

    // ln x = ln(m / sqrt 2) + ln 2 / 2 + e ln 2 for x = m 2^e, m in [1, 2); ln of a number near 1 by its inverse hyperbolic
    // tangent series.
    private static TpReal TpLn(TpReal x)
    {
        if (x.L == 0 || x.Negative) throw new TpStop(X4NumericStatus.Domain);
        var exponent = x.L - 0x81;
        var a = TpSub(TpDiv(x with { L = 0x81 }, TpSqrt2), TpOne);
        var t = TpDiv(a, TpAdd(TpOne.Scaled(1), a));
        var mantissa = TpAdd(TpOddSeries(t, TpLnSeries).Scaled(1), TpLn2.Scaled(-1));
        var result = TpAdd(mantissa, TpMul(TpLn2, TpFromInteger(exponent)));
        return result.L < 0x67 ? default : result;
    }

    // e^x = 2^(x / ln 2): whole halves of the power (a power of two, and sqrt 2 for an odd one) and two to the rest by its
    // series; a negative argument gives the inverse.
    private static TpReal TpExp(TpReal x)
    {
        var negative = x.Negative;
        var y = TpDiv(x.Abs, TpLn2);
        if (y.L >= 0x88) throw new TpStop(X4NumericStatus.Overflow);
        var halves = TpRound(y.Scaled(1));
        var whole = TpFromInteger(halves);
        if (whole.L != 0) whole = whole.Scaled(-1);
        var power = TpSeries(TpSub(y, whole), TpExpSeries);
        if ((halves & 1) != 0) power = TpMul(power, TpSqrt2);
        var exponent = (halves >> 1 & 0xff) + power.L;
        if (exponent > 0xff) throw new TpStop(X4NumericStatus.Overflow);
        power = power with { L = (byte)exponent };
        return negative ? TpDiv(TpOne, power) : power;
    }

    // Arguments of one or more by their inverse (pi/2 less the angle); the rest about the nearest of 0, 15, 30 and 45
    // degrees by arctan z = a + arctan((z - tan a) / (1 + z tan a)), then the arc tangent's series.
    private static TpReal TpArcTan(TpReal x)
    {
        if (x.L == 0) return x;
        var negative = x.Negative;
        var z = x.Abs;
        var inverse = !TpLess(z, TpOne);
        if (inverse) z = TpDiv(TpOne, z);
        TpReal angle;
        if (TpLess(z, TpTan15)) angle = TpOddSeries(z, TpArcTanSeries);
        else
        {
            var segment = TpLess(z, TpReal.At(TpArcTanSegments, 0)) ? 0 : TpLess(z, TpReal.At(TpArcTanSegments, 3)) ? 3 : 5;
            var tangent = TpReal.At(TpArcTanSegments, segment + 1);
            var difference = TpAdd(tangent with { B = (byte)(tangent.B | 0x80) }, z);
            var reduced = TpDiv(difference, TpAdd(TpOne, TpMul(tangent, z)));
            angle = TpAdd(TpReal.At(TpArcTanSegments, segment + 2), TpOddSeries(reduced, TpArcTanSeries));
        }
        if (inverse) angle = TpSub(TpPi.Scaled(-1), angle);
        return negative ? angle with { B = (byte)(angle.B | 0x80) } : angle;
    }
}
