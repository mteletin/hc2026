using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Hc2000.Z80.Turbo;

/// <summary>
/// Exact eZ80 flag, arithmetic, and block-transfer helpers preserving all 8 flag bits (including X/Y), Q, and R.
/// </summary>
public static class Ez80TurboHelper
{
    public const int Carry = 1, Subtract = 2, Parity = 4, X = 8, Half = 16, Y = 32, Zero = 64, Sign = 128;

    private static readonly byte[] Sz53Table = BuildSz53Table();
    private static readonly byte[] Sz53PTable = BuildSz53PTable();

    private static byte[] BuildSz53Table()
    {
        var t = new byte[256];
        for (var i = 0; i < 256; i++) t[i] = (byte)((i & (Sign | X | Y)) | (i == 0 ? Zero : 0));
        return t;
    }

    private static byte[] BuildSz53PTable()
    {
        var t = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            var p = i ^ (i >> 4);
            p ^= p >> 2;
            p ^= p >> 1;
            t[i] = (byte)((i & (Sign | X | Y)) | (i == 0 ? Zero : 0) | ((p & 1) == 0 ? Parity : 0));
        }
        return t;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte Sz53(int value) =>
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Sz53Table), (byte)value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte Sz53P(int value) =>
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Sz53PTable), (byte)value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte IncFlags(byte value, byte oldF)
    {
        var result = (byte)(value + 1);
        return (byte)((oldF & Carry) | Sz53(result) | ((value ^ result) & Half) | (value == 0x7f ? Parity : 0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte DecFlags(byte value, byte oldF)
    {
        var result = (byte)(value - 1);
        return (byte)((oldF & Carry) | Subtract | Sz53(result) | ((value ^ result) & Half) | (value == 0x80 ? Parity : 0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int AluOp(int op, int a, int value, int f)
    {
        // Returns packed (newA << 8) | newF
        var c = op is 1 or 3 ? (f & Carry) : 0;
        if (op <= 3 || op == 7)
        {
            var sub = op is 2 or 3 or 7;
            var result = sub ? a - value - c : a + value + c;
            var overflow = sub ? ((a ^ value) & (a ^ result) & 0x80) : (~(a ^ value) & (a ^ result) & 0x80);
            var nf = Sz53(result) | ((a ^ value ^ result) & Half) | (overflow != 0 ? Parity : 0)
                | ((result & 0x100) != 0 ? Carry : 0) | (sub ? Subtract : 0);
            if (op == 7)
                return (a << 8) | ((nf & ~(X | Y)) | (value & (X | Y)));
            return (((byte)result) << 8) | nf;
        }
        var res = op switch { 4 => a & value, 5 => a ^ value, _ => a | value };
        return (res << 8) | (Sz53P(res) | (op == 4 ? Half : 0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte AddPair16Flags(int left, int right, byte oldF)
    {
        var l16 = left & 0xFFFF;
        var r16 = right & 0xFFFF;
        var sum = l16 + r16;
        var half = ((l16 & 0x0FFF) + (r16 & 0x0FFF)) > 0x0FFF;
        return (byte)((oldF & (Sign | Zero | Parity)) | ((sum >> 8) & (X | Y)) | (half ? Half : 0) | (sum > 0xFFFF ? Carry : 0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte AddPair24Flags(int left, int right, byte oldF)
    {
        var l24 = left & 0xFFFFFF;
        var r24 = right & 0xFFFFFF;
        var sum = l24 + r24;
        var half = ((l24 & 0x0FFFFF) + (r24 & 0x0FFFFF)) > 0x0FFFFF;
        return (byte)((oldF & (Sign | Zero | Parity)) | ((sum >> 16) & (X | Y)) | (half ? Half : 0) | (sum > 0xFFFFFF ? Carry : 0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte AdcHl16Flags(int left, int right, byte oldF)
    {
        var carry = oldF & Carry;
        var l16 = left & 0xFFFF;
        var r16 = right & 0xFFFF;
        var sum = l16 + r16 + carry;
        var res = sum & 0xFFFF;
        var half = ((l16 & 0x0FFF) + (r16 & 0x0FFF) + carry) > 0x0FFF;
        var overflow = (~(l16 ^ r16) & (l16 ^ res) & 0x8000) != 0;
        return (byte)(((res >> 8) & (Sign | X | Y)) | (res == 0 ? Zero : 0) | (half ? Half : 0) | (overflow ? Parity : 0) | (sum > 0xFFFF ? Carry : 0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte AdcHl24Flags(int left, int right, byte oldF)
    {
        var carry = oldF & Carry;
        var l24 = left & 0xFFFFFF;
        var r24 = right & 0xFFFFFF;
        var sum = l24 + r24 + carry;
        var res = sum & 0xFFFFFF;
        var half = ((l24 & 0x0FFFFF) + (r24 & 0x0FFFFF) + carry) > 0x0FFFFF;
        var overflow = (~(l24 ^ r24) & (l24 ^ res) & 0x800000) != 0;
        return (byte)(((res >> 16) & (Sign | X | Y)) | (res == 0 ? Zero : 0) | (half ? Half : 0) | (overflow ? Parity : 0) | (sum > 0xFFFFFF ? Carry : 0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte SbcHl16Flags(int left, int right, byte oldF)
    {
        var carry = oldF & Carry;
        var l16 = left & 0xFFFF;
        var r16 = right & 0xFFFF;
        var diff = l16 - r16 - carry;
        var res = diff & 0xFFFF;
        var half = ((l16 & 0x0FFF) - (r16 & 0x0FFF) - carry) < 0;
        var overflow = ((l16 ^ r16) & (l16 ^ res) & 0x8000) != 0;
        return (byte)(Subtract | ((res >> 8) & (Sign | X | Y)) | (res == 0 ? Zero : 0) | (half ? Half : 0) | (overflow ? Parity : 0) | (diff < 0 ? Carry : 0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte SbcHl24Flags(int left, int right, byte oldF)
    {
        var carry = oldF & Carry;
        var l24 = left & 0xFFFFFF;
        var r24 = right & 0xFFFFFF;
        var diff = l24 - r24 - carry;
        var res = diff & 0xFFFFFF;
        var half = ((l24 & 0x0FFFFF) - (r24 & 0x0FFFFF) - carry) < 0;
        var overflow = ((l24 ^ r24) & (l24 ^ res) & 0x800000) != 0;
        return (byte)(Subtract | ((res >> 16) & (Sign | X | Y)) | (res == 0 ? Zero : 0) | (half ? Half : 0) | (overflow ? Parity : 0) | (diff < 0 ? Carry : 0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int RotateOp(int op, int value, int f)
    {
        // Returns packed (result << 8) | newF
        var c = f & Carry;
        var outgoing = op is 0 or 2 or 4 or 6 ? value >> 7 : value & 1;
        var res = (byte)(op switch
        {
            0 => (value << 1) | outgoing,
            1 => (value >> 1) | (outgoing << 7),
            2 => (value << 1) | c,
            3 => (value >> 1) | (c << 7),
            4 => value << 1,
            5 => (value >> 1) | (value & 0x80),
            6 => (value << 1) | 1,
            _ => value >> 1
        });
        return (res << 8) | (Sz53P(res) | outgoing);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Daa(int a, int f)
    {
        var correction = 0;
        var carry = f & Carry;
        if ((f & Half) != 0 || (a & 15) > 9) correction |= 6;
        if (carry != 0 || a > 0x99) { correction |= 0x60; carry = Carry; }
        var newA = (byte)((f & Subtract) != 0 ? a - correction : a + correction);
        var newF = (byte)((f & Subtract) | carry | ((a ^ newA) & Half) | Sz53P(newA));
        return (newA << 8) | newF;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte BitFlags(int value, int bit, int ea, bool isMem, int oldF)
    {
        var masked = value & (1 << bit);
        var xy = isMem ? (byte)(ea >> 8) : value;
        return (byte)((oldF & Carry) | Half | (masked == 0 ? (Zero | Parity) : (masked & Sign)) | (xy & (X | Y)));
    }

    /// <summary>
    /// Host loop for eZ80 LDIR/LDDR (ED B0 / ED B8) honoring ADL vs Z80 mode, MBASE, R, Q, EiDelay, and SMC invalidation.
    /// </summary>
    public static int FastBlockTransfer(Ez80TurboContext ctx, int instrPc24, int nextPc24, bool decrement, bool repeat)
    {
        var step = decrement ? -1 : 1;
        var adl = ctx.Adl;
        var hl = ctx.Hl;
        var de = ctx.De;
        var bc = ctx.Bc;
        var a = ctx.A;
        var f = ctx.F;
        var r = ctx.R;
        var ei = ctx.EiDelay;
        var mbase = ctx.Mbase;
        var instrPage = (instrPc24 & 0xFFFFFF) >> 8;

        while (true)
        {
            if (ctx.TStates + 16 >= ctx.TStatesLimit || ctx.InstructionsRan >= ctx.MaxInstructions)
            {
                if (ctx.TStates + 16 >= ctx.TStatesLimit) ctx.StopBurst = true;
                ctx.Hl = hl; ctx.De = de; ctx.Bc = bc; ctx.F = f; ctx.R = r; ctx.EiDelay = ei;
                return instrPc24;
            }

            var src = adl ? (hl & 0xFFFFFF) : ((mbase << 16) | (hl & 0xFFFF));
            var dst = adl ? (de & 0xFFFFFF) : ((mbase << 16) | (de & 0xFFFF));
            var val = ctx.ReadByte(src);
            ctx.WriteByte(dst, val);

            hl = adl ? ((hl + step) & 0xFFFFFF) : ((hl & 0xFF0000) | unchecked((ushort)(hl + step)));
            de = adl ? ((de + step) & 0xFFFFFF) : ((de & 0xFF0000) | unchecked((ushort)(de + step)));
            bc = adl ? ((bc - 1) & 0xFFFFFF) : ((bc & 0xFF0000) | unchecked((ushort)(bc - 1)));
            var rem = adl ? (bc & 0xFFFFFF) : (bc & 0xFFFF);

            var n = unchecked((byte)(a + val));
            f = (byte)((f & (Sign | Zero | Carry)) | (rem != 0 ? Parity : 0) | (n & X) | ((n & 0x02) << 4));
            ctx.Q = f;
            r = (byte)((r & 0x80) | ((r + 2) & 0x7F));
            if (ei > 0) ei--;
            ctx.InstructionsRan++;

            if (!repeat || rem == 0)
            {
                ctx.TStates += 4;
                ctx.Hl = hl; ctx.De = de; ctx.Bc = bc; ctx.F = f; ctx.R = r; ctx.EiDelay = ei;
                return nextPc24;
            }
            ctx.TStates += 5;

            if ((dst >> 8) == instrPage)
            {
                ctx.Hl = hl; ctx.De = de; ctx.Bc = bc; ctx.F = f; ctx.R = r; ctx.EiDelay = ei;
                return instrPc24;
            }
        }
    }

    /// <summary>
    /// Host loop for eZ80 CPIR/CPDR (ED B1 / ED B9) honoring ADL vs Z80 mode, MBASE, R, Q, and EiDelay.
    /// </summary>
    public static int FastBlockCompare(Ez80TurboContext ctx, int instrPc24, int nextPc24, bool decrement, bool repeat)
    {
        var step = decrement ? -1 : 1;
        var adl = ctx.Adl;
        var hl = ctx.Hl;
        var bc = ctx.Bc;
        var a = ctx.A;
        var f = ctx.F;
        var r = ctx.R;
        var ei = ctx.EiDelay;
        var mbase = ctx.Mbase;

        while (true)
        {
            if (ctx.TStates + 16 >= ctx.TStatesLimit || ctx.InstructionsRan >= ctx.MaxInstructions)
            {
                if (ctx.TStates + 16 >= ctx.TStatesLimit) ctx.StopBurst = true;
                ctx.Hl = hl; ctx.Bc = bc; ctx.F = f; ctx.R = r; ctx.EiDelay = ei;
                return instrPc24;
            }

            var src = adl ? (hl & 0xFFFFFF) : ((mbase << 16) | (hl & 0xFFFF));
            var val = ctx.ReadByte(src);
            var diff = unchecked((byte)(a - val));
            var half = ((a ^ val ^ diff) & Half) != 0;

            hl = adl ? ((hl + step) & 0xFFFFFF) : ((hl & 0xFF0000) | unchecked((ushort)(hl + step)));
            bc = adl ? ((bc - 1) & 0xFFFFFF) : ((bc & 0xFF0000) | unchecked((ushort)(bc - 1)));
            var rem = adl ? (bc & 0xFFFFFF) : (bc & 0xFFFF);

            var n = unchecked((byte)(diff - (half ? 1 : 0)));
            f = (byte)((f & Carry) | Subtract | (diff & Sign) | (diff == 0 ? Zero : 0) | (half ? Half : 0)
                | (rem != 0 ? Parity : 0) | (n & X) | ((n & 0x02) << 4));
            ctx.Q = f;
            r = (byte)((r & 0x80) | ((r + 2) & 0x7F));
            if (ei > 0) ei--;
            ctx.InstructionsRan++;

            if (!repeat || rem == 0 || diff == 0)
            {
                ctx.TStates += 4;
                ctx.Hl = hl; ctx.Bc = bc; ctx.F = f; ctx.R = r; ctx.EiDelay = ei;
                return nextPc24;
            }
            ctx.TStates += 5;
        }
    }
}
