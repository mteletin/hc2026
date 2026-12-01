namespace Hc2000.Machine.Expansion;

/// <summary>
/// The render unit's math port (hc2000-3d-engine; identity bit 18 <c>unit-math</c>; doc spec-hardware): a 16 x 16 to 32
/// multiply and a 32 / 16 divide for each compute and driver unit, as port operations its own Z80 reaches in one
/// <c>OUT (C),r</c> each: the port's low byte is <c>xxx10011</c> (0x13, 0x33 ... 0xF3; the top three bits pick the
/// register), B the operand's high byte and r its low byte. The work is the X4 math card's integer evaluator
/// (<see cref="ExpansionX4Math.EvaluateInteger"/>, its status codes and its conventions: little-endian, division toward
/// zero), so the machine keeps one math contract.
/// <list type="table">
/// <item>0x13: X low word; 0x33: X high word (both kept until changed).</item>
/// <item>0x53: Y, then MULU: R = X low x Y, unsigned. 0x73: Y, then MULS: signed.</item>
/// <item>0x93: Y, then DIVU: (X high : X low) / Y unsigned, quotient and remainder. 0xB3: Y, then DIVS: signed.</item>
/// <item>0xD3, 0xF3: reserved (a write does nothing).</item>
/// <item>IN from any of them: the last status (<see cref="X4NumericStatus"/>: 0 done, 1 division by zero, 3 a
/// quotient past 16 bits).</item>
/// </list>
/// Each operation writes its result into the unit's own memory, the result window at 0xFFF8-0xFFFF, little-endian:
/// FFF8 R >> 14 (a Q14 product; a division's quotient), FFFA the status, FFFB 0, FFFC R's low word (the product's, or
/// the quotient), FFFE R's high word (the product's, or the remainder); on an error all but the status are 0. A
/// program reads it with <c>LD HL,(0xFFFC)</c> on the next instruction: the port answers within its I/O cycle, no wait.
/// A window on a page the unit has lent, under an open exchange window, or in a slot that shows a level-store page
/// (<see cref="IsWindowPort"/>) is not written (its status says 7): the port writes where the unit's Z80 would.
/// </summary>
public sealed partial class ExpansionComputeUnit
{
    internal const ushort MathPortMatch = 0x13, MathPortMask = 0x1f, MathWindow = 0xfff8;
    private ushort mathLow, mathHigh;
    private byte mathStatus;

    internal static bool IsMathPort(ushort port) => (port & MathPortMask) == MathPortMatch;

    private byte ReadMath() => mathStatus;

    private void WriteMath(ushort port, byte value)
    {
        var register = (port >> 5) & 7;
        var operand = (ushort)((port & 0xff00) | value);
        switch (register)
        {
            case 0: mathLow = operand; return;
            case 1: mathHigh = operand; return;
            case 2: case 3: case 4: case 5:
                var (status, r14, low, high) = Compute(register, mathLow, mathHigh, operand);
                StoreMath(status, r14, low, high);
                return;
            default: return;
        }
    }

    /// <summary>An operation's result (register 2 MULU, 3 MULS, 4 DIVU, 5 DIVS; X = high:low, Y the operand) in plain
    /// 64-bit arithmetic: the X4 evaluator's results (<see cref="ComputeByX4"/>, the contract) for every operand the
    /// port can be given, without its BigInteger round trip, which made the port cost the host more per frame than the
    /// unit's own multiply loops (doc frame-rate, step 7).</summary>
    internal static (X4NumericStatus Status, ushort R14, ushort Low, ushort High) Compute(int register, ushort low, ushort high, ushort y)
    {
        switch (register)
        {
            case 2:
            {
                var product = (long)low * y;                       // < 2^32
                return (X4NumericStatus.Success, (ushort)(product >> 14), (ushort)product, (ushort)(product >> 16));
            }
            case 3:
            {
                var product = (int)(short)low * (short)y;           // |product| <= 2^30
                return (X4NumericStatus.Success, (ushort)(product >> 14), (ushort)product, (ushort)(product >> 16));
            }
            case 4:
            {
                if (y == 0) return (X4NumericStatus.DivideByZero, 0, 0, 0);
                var dividend = (uint)(high << 16 | low);
                var quotient = dividend / y;
                if (quotient > ushort.MaxValue) return (X4NumericStatus.Overflow, 0, 0, 0);
                return (X4NumericStatus.Success, (ushort)quotient, (ushort)quotient, (ushort)(dividend % y));
            }
            case 5:
            {
                if (y == 0) return (X4NumericStatus.DivideByZero, 0, 0, 0);
                var dividend = (long)(int)(high << 16 | low);
                var quotient = dividend / (short)y;                 // toward zero, as BigInteger.DivRem
                if (quotient is < short.MinValue or > short.MaxValue) return (X4NumericStatus.Overflow, 0, 0, 0);
                return (X4NumericStatus.Success, (ushort)quotient, (ushort)quotient, (ushort)(dividend % (short)y));
            }
            default: throw new ArgumentOutOfRangeException(nameof(register));
        }
    }

    /// <summary>The same operation through the X4 math card's integer evaluator: the machine's one math contract, which
    /// <see cref="Compute"/> is tested against.</summary>
    internal static (X4NumericStatus Status, ushort R14, ushort Low, ushort High) ComputeByX4(int register, ushort low, ushort high, ushort y)
    {
        var first = new byte[8]; var second = new byte[8];
        if (register is 2 or 3)
        {
            // X4 op 3 (multiply): signed 32-bit operands for MULS; 64-bit, zero-extended, for MULU so 0xFFFF x 0xFFFF fits.
            var signed = register == 3;
            if (signed)
            {
                BitConverter.TryWriteBytes(first, (int)(short)low);
                BitConverter.TryWriteBytes(second, (int)(short)y);
            }
            else
            {
                BitConverter.TryWriteBytes(first, (long)low);
                BitConverter.TryWriteBytes(second, (long)y);
            }
            var result = ExpansionX4Math.EvaluateInteger(3, signed ? (byte)1 : (byte)2, first, second);
            if (result.Status != X4NumericStatus.Success) return (result.Status, 0, 0, 0);
            var product = signed ? BitConverter.ToInt32(result.Bytes) : (long)BitConverter.ToUInt32(result.Bytes);
            var r14 = signed ? (ushort)(product >> 14) : (ushort)((ulong)product >> 14);
            return (X4NumericStatus.Success, r14, (ushort)product, (ushort)(product >> 16));
        }
        else
        {
            // X4 op 5 (quotient and remainder, toward zero): signed 32-bit for DIVS, 64-bit zero-extended for DIVU.
            var signed = register == 5;
            var dividend = (uint)(high << 16 | low);
            if (signed)
            {
                BitConverter.TryWriteBytes(first, (int)dividend);
                BitConverter.TryWriteBytes(second, (int)(short)y);
            }
            else
            {
                BitConverter.TryWriteBytes(first, (long)dividend);
                BitConverter.TryWriteBytes(second, (long)y);
            }
            var result = ExpansionX4Math.EvaluateInteger(5, signed ? (byte)1 : (byte)2, first, second);
            if (result.Status != X4NumericStatus.Success) return (result.Status, 0, 0, 0);
            var width = signed ? 4 : 8;
            long quotient = signed ? BitConverter.ToInt32(result.Bytes) : BitConverter.ToInt64(result.Bytes);
            long remainder = signed ? BitConverter.ToInt32(result.Bytes, width) : BitConverter.ToInt64(result.Bytes, width);
            // the port's quotient is 16 bits: past them it is the X4's overflow
            if (signed ? quotient is < short.MinValue or > short.MaxValue : quotient > ushort.MaxValue)
                return (X4NumericStatus.Overflow, 0, 0, 0);
            return (X4NumericStatus.Success, (ushort)quotient, (ushort)quotient, (ushort)remainder);
        }
    }

    private void StoreMath(X4NumericStatus status, ushort r14, ushort low, ushort high)
    {
        mathStatus = (byte)status;
        if (ShowsStore(MathWindow)) { mathStatus = (byte)X4NumericStatus.InternalFailure; return; }   // read-only there
        if (bus.Open)
        {
            // in a burst: 8 little-endian bytes at 0xFFF8..0xFFFF, first writes logged identically for rollback
            ulong packed = r14 | ((ulong)(byte)status << 16) | ((ulong)low << 32) | ((ulong)high << 48);
            bus.Pages.WriteMathWindow(packed);
            return;
        }
        Span<byte> window = [(byte)r14, (byte)(r14 >> 8), (byte)status, 0, (byte)low, (byte)(low >> 8), (byte)high, (byte)(high >> 8)];
        try
        {
            for (var i = 0; i < window.Length; i++) memory.Write((ushort)(MathWindow + i), window[i]);
        }
        catch (InvalidOperationException)
        {
            mathStatus = (byte)X4NumericStatus.InternalFailure;   // the window's page is lent: nothing written
        }
    }

    internal ExpansionMathState? CaptureMath() =>
        mathLow == 0 && mathHigh == 0 && mathStatus == 0 ? null : new(mathLow, mathHigh, mathStatus);

    internal void AdoptMath(ExpansionMathState? state)
    {
        mathLow = state?.Low ?? 0; mathHigh = state?.High ?? 0; mathStatus = state?.Status ?? 0;
    }

    private void ResetMath() { mathLow = 0; mathHigh = 0; mathStatus = 0; }
}

/// <summary>The math port's registers in a snapshot (additive: absent when all zero, and in documents before it).</summary>
internal sealed record ExpansionMathState(ushort Low, ushort High, byte Status);
