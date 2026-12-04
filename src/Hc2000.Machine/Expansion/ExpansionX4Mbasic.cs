using System.Numerics;

namespace Hc2000.Machine.Expansion;

// hc2000-x4-workstation: arithmetic in MBASIC 5.2's own formats (the card's 5, single, and 6, double) as MBASIC's own code
// does it, so a program whose operations go to the card prints what it printed before. A single keeps its 24-bit mantissa
// and one extension byte, a double its 56 bits and one; whatever is shifted out below that byte is lost, and a result is
// rounded up when the extension byte's top bit is set. The quirks are MBASIC's: its single multiply sets the extension's
// bit 5 whenever bit 4 is set after a step, its double subtraction keeps the smaller operand's extension byte as it was
// instead of subtracting it, and its double divide by a number whose exponent byte is 255 gives zero.
//
// A number is MBASIC's bytes: the mantissa low first, the sign in the top mantissa byte's top bit (the hidden bit's
// place), then the exponent byte (0 is zero, whatever the other bytes hold). A zero the card returns is all zero bytes,
// where MBASIC leaves the mantissa bytes as they were: MBASIC reads a zero by its exponent byte only.
internal static partial class ExpansionX4Math
{
    private static X4NumericResult MbasicArithmetic(byte operation, int width, ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        var left = first[..width].ToArray();
        var right = second[..width].ToArray();
        if (operation == 2) right[width - 2] ^= 0x80;
        var bits = width == 4 ? 24 : 56;
        return operation switch
        {
            1 or 2 => MbAdd(left, right, bits),
            3 => MbMultiply(left, right, bits),
            _ => MbDivide(left, right, bits),
        };
    }

    private static X4NumericResult MbOk(byte[] bytes) => new(X4NumericStatus.Success, X4NumericFlags.None, bytes);

    private static X4NumericResult MbZero(int width) => new(X4NumericStatus.Success, X4NumericFlags.Underflow, new byte[width]);

    private static BigInteger MbMantissa(byte[] number)
    {
        var bytes = number[..^1];
        bytes[^1] |= 0x80;
        return new BigInteger(bytes, isUnsigned: true, isBigEndian: false);
    }

    private static bool MbNegative(byte[] number) => (number[^2] & 0x80) != 0;

    // A mantissa with its extension byte below it (bits + 8 bits, the top one set), rounded on the extension byte's top
    // bit, with the exponent and the sign: MBASIC's last steps.
    private static X4NumericResult MbRound(BigInteger value, int exponent, bool negative, int bits)
    {
        var mantissa = value >> 8;
        if (!(value & 0x80).IsZero)
        {
            mantissa += 1;
            if (mantissa == BigInteger.One << bits)
            {
                mantissa = BigInteger.One << (bits - 1);
                if (++exponent > 255) return X4NumericResult.Error(X4NumericStatus.Overflow);
            }
        }
        return MbPack(mantissa, exponent, negative, bits);
    }

    private static X4NumericResult MbPack(BigInteger mantissa, int exponent, bool negative, int bits)
    {
        var width = bits / 8 + 1;
        var result = new byte[width];
        var raw = mantissa.ToByteArray(isUnsigned: true, isBigEndian: false);
        Array.Copy(raw, result, Math.Min(raw.Length, width - 1));
        result[width - 2] = (byte)(result[width - 2] & 0x7f | (negative ? 0x80 : 0));
        result[width - 1] = (byte)exponent;
        return MbOk(result);
    }

    // Shifts left until the top bit is set and takes the shift off the exponent; nothing left, or the exponent at zero or
    // below, is zero.
    private static X4NumericResult MbNormalizeAndRound(BigInteger value, int exponent, bool negative, int bits)
    {
        if (value.IsZero) return MbZero(bits / 8 + 1);
        var top = BigInteger.One << (bits + 7);
        while (value < top)
        {
            value <<= 1;
            exponent--;
        }
        return exponent <= 0 ? MbZero(bits / 8 + 1) : MbRound(value, exponent, negative, bits);
    }

    // FADD and DADD: the larger exponent's operand stays, the other is shifted to it (bits beyond the extension byte
    // lost), then added, or subtracted with the result's sign turned over when it goes below zero.
    private static X4NumericResult MbAdd(byte[] left, byte[] right, int bits)
    {
        var width = left.Length;
        // The FAC is the right operand of two singles (the left one in BCDE) and the left one of two doubles (the right one
        // in the ARG); it stays unless the other operand's exponent is larger.
        var (fac, other) = width == 4 ? (right, left) : (left, right);
        if (other[^1] == 0) return MbOk(fac);
        if (fac[^1] == 0) return MbOk(other);
        var (big, small) = other[^1] > fac[^1] ? (other, fac) : (fac, other);
        var shift = big[^1] - small[^1];
        if (shift >= bits + 1) return MbOk(big);
        var exponent = (int)big[^1];
        var negative = MbNegative(big);
        var mask = (BigInteger.One << (bits + 8)) - 1;
        var aligned = (MbMantissa(small) << 8) >> shift;
        var extension = aligned & 0xff;
        var high = aligned >> 8;
        var main = MbMantissa(big);
        if (MbNegative(small) == negative)
        {
            var sum = main + high;
            if (sum >> bits != 0)
            {
                if (++exponent > 255) return X4NumericResult.Error(X4NumericStatus.Overflow);
                return MbRound((sum << 8 | extension) >> 1, exponent, negative, bits);
            }
            return MbRound(sum << 8 | extension, exponent, negative, bits);
        }
        BigInteger difference;
        if (width == 4) difference = (main << 8) - aligned;
        else
        {
            // DADD subtracts the mantissas only; the extension byte stays the smaller operand's.
            difference = ((main - high) << 8) + extension;
            if (main < high) difference = ((main - high + (BigInteger.One << bits)) << 8 | extension) - (BigInteger.One << (bits + 8));
        }
        if (difference.Sign < 0)
        {
            difference = -difference & mask;
            negative = !negative;
        }
        return MbNormalizeAndRound(difference, exponent, negative, bits);
    }

    // FMULT and DMULT: the left operand's mantissa added in for each set bit of the right one's, low bit first, the sum
    // shifted right a bit each time and a byte at once for a zero byte.
    private static X4NumericResult MbMultiply(byte[] left, byte[] right, int bits)
    {
        var width = left.Length;
        var (fac, other) = width == 4 ? (right, left) : (left, right);
        if (fac[^1] == 0) return MbOk(fac);
        if (other[^1] == 0) return MbZero(width);
        var sum = right[^1] + left[^1];
        if (sum < 128) return MbZero(width);
        if (sum > 383) return X4NumericResult.Error(X4NumericStatus.Overflow);
        var exponent = sum - 128;
        if (exponent == 0) return MbZero(width);
        var negative = MbNegative(left) != MbNegative(right);
        // FMULT steps through the FAC (the right single) and adds BCDE (the left one); DMULT steps through the FAC (the left
        // double) and adds the ARG.
        var multiplicand = MbMantissa(width == 4 ? left : right);
        var multiplier = MbMantissa(width == 4 ? right : left);
        var product = BigInteger.Zero;
        for (var index = 0; index < width - 1; index++)
        {
            var digit = (int)(multiplier >> (index * 8) & 0xff);
            if (digit == 0)
            {
                product >>= 8;
                continue;
            }
            for (var bit = 0; bit < 8; bit++, digit >>= 1)
            {
                var high = product >> 8;
                if ((digit & 1) != 0) high += multiplicand;
                product = (high << 8 | product & 0xff) >> 1;
                if (width == 4 && !(product & 0x10).IsZero) product |= 0x20;
            }
        }
        return MbNormalizeAndRound(product, exponent, negative, bits);
    }

    // FDIV and DDIV: the right operand's mantissa taken from the left one's while it goes, a quotient bit at a time;
    // leading zero bits come off the exponent, and the bit after the last one rounds.
    private static X4NumericResult MbDivide(byte[] left, byte[] right, int bits)
    {
        var width = left.Length;
        if (right[^1] == 0) return X4NumericResult.Error(X4NumericStatus.DivideByZero);
        if (left[^1] == 0) return MbZero(width);
        var inverse = 255 - right[^1];
        if (width == 8 && inverse == 0) return MbZero(width);
        var sum = left[^1] + inverse;
        if (sum < 128) return MbZero(width);
        if (sum > 383) return X4NumericResult.Error(X4NumericStatus.Overflow);
        var exponent = sum - 128;
        if (exponent == 0) return MbZero(width);
        exponent = (exponent + 2) & 0xff;
        if (width == 8 && exponent == 0) return X4NumericResult.Error(X4NumericStatus.Overflow);
        var negative = MbNegative(left) != MbNegative(right);
        var divisor = MbMantissa(right);
        var dividend = MbMantissa(left);
        var quotient = BigInteger.Zero;
        var full = BigInteger.One << (bits - 1);
        var dividendMask = (BigInteger.One << (bits + 8)) - 1;
        var quotientMask = (BigInteger.One << bits) - 1;
        while (true)
        {
            var bit = dividend >= divisor;
            if (bit) dividend -= divisor;
            if (quotient >= full)
            {
                if (bit)
                {
                    quotient += 1;
                    if (quotient >> bits != 0)
                    {
                        quotient = full;
                        exponent = (exponent + 1) & 0xff;
                        if (exponent == 0) return X4NumericResult.Error(X4NumericStatus.Overflow);
                    }
                }
                return exponent == 0 ? MbZero(width) : MbPack(quotient, exponent, negative, bits);
            }
            quotient = (quotient << 1 | (bit ? 1 : 0)) & quotientMask;
            dividend = (dividend << 1) & dividendMask;
            if (quotient.IsZero)
            {
                exponent = (exponent - 1) & 0xff;
                if (exponent == 0) return MbZero(width);
            }
        }
    }

    // MBASIC's SQR, SIN, COS, ATN, LOG and EXP (single precision), step by step as its own code takes them: the same
    // reductions, the same polynomials with the same coefficients, each step in its own arithmetic above, so the card's
    // answer is MBASIC's to the last bit. A step MBASIC would end in an error ends the card's in one, and MBASIC's own code
    // then runs and reports it.
    private sealed class MbStop(X4NumericStatus status) : Exception
    {
        public X4NumericStatus Status { get; } = status;
    }

    private static readonly byte[] MbOne = [0x00, 0x00, 0x00, 0x81];
    private static readonly byte[] MbHalf = [0x00, 0x00, 0x00, 0x80];
    private static readonly byte[] MbQuarter = [0x00, 0x00, 0x00, 0x7F];
    private static readonly byte[] MbMinusQuarter = [0x00, 0x00, 0x80, 0x7F];
    private static readonly byte[] MbMinusHalf = [0x00, 0x00, 0x80, 0x80];
    private static readonly byte[] MbHalfPi = [0xDB, 0x0F, 0x49, 0x81];
    private static readonly byte[] MbInverseTwoPi = [0x83, 0xF9, 0x22, 0x7E];
    private static readonly byte[] MbLn2 = [0x18, 0x72, 0x31, 0x80];
    private static readonly byte[] MbInverseLn2 = [0x3B, 0xAA, 0x38, 0x81];

    // The polynomials, highest power first.
    private static ReadOnlySpan<byte> MbSinSeries =>
        [0xFB, 0xD7, 0x1E, 0x86, 0x65, 0x26, 0x99, 0x87, 0x58, 0x34, 0x23, 0x87, 0xE1, 0x5D, 0xA5, 0x86, 0xDB, 0x0F, 0x49, 0x83];

    private static ReadOnlySpan<byte> MbAtnSeries =>
    [
        0x4A, 0xD7, 0x3B, 0x78, 0x02, 0x6E, 0x84, 0x7B, 0xFE, 0xC1, 0x2F, 0x7C, 0x74, 0x31, 0x9A, 0x7D, 0x84, 0x3D, 0x5A, 0x7D,
        0xC8, 0x7F, 0x91, 0x7E, 0xE4, 0xBB, 0x4C, 0x7E, 0x6C, 0xAA, 0xAA, 0x7F, 0x00, 0x00, 0x00, 0x81,
    ];

    private static ReadOnlySpan<byte> MbExpSeries =>
    [
        0x7C, 0x88, 0x59, 0x74, 0xE0, 0x97, 0x26, 0x77, 0xC4, 0x1D, 0x1E, 0x7A, 0x5E, 0x50, 0x63, 0x7C, 0x1A, 0xFE, 0x75, 0x7E,
        0x18, 0x72, 0x31, 0x80, 0x00, 0x00, 0x00, 0x81,
    ];

    private static ReadOnlySpan<byte> MbLogNumerator =>
        [0x9A, 0xF7, 0x19, 0x83, 0x24, 0x63, 0x43, 0x83, 0x75, 0xCD, 0x8D, 0x84, 0xA9, 0x7F, 0x83, 0x82];

    private static ReadOnlySpan<byte> MbLogDenominator =>
        [0x00, 0x00, 0x00, 0x81, 0xE2, 0xB0, 0x4D, 0x83, 0x0A, 0x72, 0x11, 0x83, 0xF4, 0x04, 0x35, 0x7F];

    private static X4NumericResult MbasicFunction(byte operation, ReadOnlySpan<byte> operand)
    {
        var x = operand[..4].ToArray();
        try
        {
            var result = operation switch
            {
                6 => MbSqr(x),
                8 => MbSin(x),
                9 => MbSin(MbStep(1, MbHalfPi, x)),
                10 => MbAtn(x),
                11 => MbLog(x),
                _ => MbExp(x),
            };
            return result[3] == 0 ? MbZero(4) : MbOk(result);
        }
        catch (MbStop stop)
        {
            return X4NumericResult.Error(stop.Status);
        }
    }

    // A single step: the left operand is MBASIC's BCDE, the right one its FAC.
    private static byte[] MbStep(byte operation, byte[] left, byte[] right)
    {
        var result = MbasicArithmetic(operation, 4, left, right);
        return result.Status == X4NumericStatus.Success ? result.Bytes : throw new MbStop(result.Status);
    }

    private static byte[] MbNegated(byte[] value) => [value[0], value[1], (byte)(value[2] ^ 0x80), value[3]];

    private static double MbValue(byte[] value) =>
        value[3] == 0 ? 0 : (MbNegative(value) ? -1 : 1) * Math.ScaleB((double)MbMantissa(value), value[3] - 152);

    private static byte[] MbAt(ReadOnlySpan<byte> table, int index) => table.Slice(index * 4, 4).ToArray();

    // 37D4h: c0, then times x plus the next coefficient, to the last.
    private static byte[] MbPolynomial(byte[] x, ReadOnlySpan<byte> table)
    {
        var sum = MbAt(table, 0);
        for (var k = 1; k < table.Length / 4; k++) sum = MbStep(1, MbAt(table, k), MbStep(3, x, sum));
        return sum;
    }

    // 37C5h: x times the polynomial in x squared.
    private static byte[] MbOddPolynomial(byte[] x, ReadOnlySpan<byte> table) => MbStep(3, x, MbPolynomial(MbStep(3, x, x), table));

    // INT: the whole number at or below, exact (all whole numbers under 2^24 are), and its low byte.
    private static (byte[] Value, byte Low) MbInt(byte[] x)
    {
        if (x[3] >= 0x98) return (x, x[0]);
        var shift = 0x98 - x[3];
        var mantissa = (long)MbMantissa(x);
        long whole = x[3] == 0 ? 0 : MbNegative(x) ? -(((mantissa - 1) >> Math.Min(shift, 62)) + 1) : mantissa >> Math.Min(shift, 62);
        return (MbFromInteger(whole), (byte)whole);
    }

    private static byte[] MbFromInteger(long value)
    {
        if (value == 0) return new byte[4];
        var magnitude = Math.Abs(value);
        var exponent = 0x98;
        while (magnitude >= 1 << 24) { magnitude >>= 1; exponent++; }
        while (magnitude < 1 << 23) { magnitude <<= 1; exponent--; }
        return [(byte)magnitude, (byte)(magnitude >> 8), (byte)((int)(magnitude >> 16 & 0x7f) | (value < 0 ? 0x80 : 0)), (byte)exponent];
    }

    // sin(2 pi t) for t the argument over 2 pi less its whole turns, brought to [-1/4, 1/4] by a reflection.
    private static byte[] MbSin(byte[] x)
    {
        if (x[3] < 0x77) return x;
        var turns = MbStep(3, MbInverseTwoPi, x);
        var t = MbStep(2, turns, MbInt(turns).Value);
        if (!(MbValue(t) < MbValue(MbQuarter)))
        {
            t = MbStep(1, MbMinusHalf, MbStep(1, MbMinusQuarter, t));
            if (MbValue(t) >= 0) t = MbNegated(t);
            t = MbNegated(MbStep(1, MbQuarter, t));
        }
        var negative = MbNegative(t);
        if (negative) t = MbNegated(t);
        var result = MbOddPolynomial(t, MbSinSeries);
        return negative ? MbNegated(result) : result;
    }

    // Arguments of one or more by their inverse: pi/2 less the angle; the sign back at the end.
    private static byte[] MbAtn(byte[] x)
    {
        var negative = x[3] != 0 && MbNegative(x);
        if (negative) x = MbNegated(x);
        var inverse = x[3] >= 0x81;
        if (inverse) x = MbStep(4, MbOne, x);
        var result = MbOddPolynomial(x, MbAtnSeries);
        if (inverse) result = MbStep(2, MbHalfPi, result);
        return negative ? MbNegated(result) : result;
    }

    // ln x = ln 2 (e + P(m) / Q(m)) for x = m 2^e, m in [1/2, 1).
    private static byte[] MbLog(byte[] x)
    {
        if (x[3] == 0 || MbNegative(x)) throw new MbStop(X4NumericStatus.Domain);
        var m = new[] { x[0], x[1], x[2], (byte)0x80 };
        var exponent = (sbyte)(x[3] ^ 0x80);
        var ratio = MbStep(4, MbPolynomial(m, MbLogNumerator), MbPolynomial(m, MbLogDenominator));
        return MbStep(3, MbLn2, MbStep(1, ratio, MbFromInteger(exponent)));
    }

    // e^x = 2^y for y = x / ln 2: two to its whole part, times the polynomial in what is left.
    private static byte[] MbExp(byte[] x)
    {
        var y = MbStep(3, MbInverseLn2, x);
        if (y[3] >= 0x88)
        {
            if (y[3] != 0 && MbNegative(y)) return new byte[4];
            throw new MbStop(X4NumericStatus.Overflow);
        }
        if (y[3] < 0x68) return MbOne;
        var (whole, low) = MbInt(y);
        var exponent = (byte)(low + 0x81);
        if (exponent == 0) throw new MbStop(X4NumericStatus.Overflow);
        var power = MbPolynomial(MbStep(2, y, whole), MbExpSeries);
        return MbStep(3, [0, 0, 0, exponent], power);
    }

    // SQR is MBASIC's x^.5: EXP(.5 * LOG(x)), zero for zero.
    private static byte[] MbSqr(byte[] x) => x[3] == 0 ? new byte[4] : MbExp(MbStep(3, MbHalf, MbLog(x)));
}
