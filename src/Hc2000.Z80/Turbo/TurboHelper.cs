using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Hc2000.Z80.Turbo;

/// <summary>
/// Host helper routines for the turbo core: host loops for LDIR, LDDR, CPIR, and flag helpers.
/// Dropped per spec: R register, flag bits 3 and 5, MEMPTR, Q register.
/// </summary>
public static class TurboHelper
{
    public const int Carry = 1, Subtract = 2, Parity = 4, Half = 16, Zero = 64, Sign = 128;
    public const int DocumentedFlagsMask = Sign | Zero | Half | Parity | Subtract | Carry; // 0xD7

    private static readonly byte[] SzpTable = BuildSzpTable();

    private static byte[] BuildSzpTable()
    {
        var t = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            var p = i ^ (i >> 4);
            p ^= p >> 2;
            p ^= p >> 1;
            t[i] = (byte)((i & Sign) | (i == 0 ? Zero : 0) | ((p & 1) == 0 ? Parity : 0));
        }
        return t;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte Szp(int val) =>
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(SzpTable), (byte)val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte Sz(int val) => (byte)((val & Sign) | ((byte)val == 0 ? Zero : 0));

    /// <summary>
    /// Host loop for LDIR (ED B0): copies bytes from HL to DE until BC reaches 0 or horizon limit is hit.
    /// </summary>
    public static int FastLdir(TurboContext ctx, ushort instrPc, ushort nextPc)
    {
        if (ctx.TStates + 21 >= ctx.TStatesLimit) { ctx.StopBurst = true; return instrPc; }
        var pages = ctx.Pages;
        var de = ctx.DE;
        var hl = ctx.HL;
        var bc = ctx.BC;

        // Bulk SIMD fast path for fixed-slice / unrestrained execution (no undo log) when copying >= 8 bytes.
        if (!pages.LogUndo && bc >= 8)
        {
            var maxByTStates = (ctx.TStatesLimit - 1 - ctx.TStates) / 21;
            var maxByInstrs = (long)(ctx.MaxInstructions - ctx.InstructionsRan);
            var budget = Math.Min((long)bc, Math.Min(maxByTStates, maxByInstrs));
            var cache = pages.Cache;
            var codePages = cache?.codePages;
            var ram = pages.Ram;
            var bases = pages.Bases;
            var writable = pages.Writable;

            while (budget >= 8)
            {
                var srcSlot = hl >> 14;
                var dstSlot = de >> 14;
                var srcIntra = hl & 0x3fff;
                var dstIntra = de & 0x3fff;
                var chunk = (int)Math.Min(budget, Math.Min(0x4000 - srcIntra, 0x4000 - dstIntra));
                if (chunk < 8) break;

                if (!writable[dstSlot])
                {
                    // Read-only destination: writes are no-ops; advance pointers & counters in O(1).
                    hl = unchecked((ushort)(hl + chunk));
                    de = unchecked((ushort)(de + chunk));
                    bc = unchecked((ushort)(bc - chunk));
                    ctx.InstructionsRan += chunk;
                    ctx.TStates += 21L * chunk;
                    budget -= chunk;
                    if (bc == 0)
                    {
                        ctx.TStates -= 5;
                        ctx.DE = de; ctx.HL = hl; ctx.BC = 0;
                        ctx.F = (byte)(ctx.F & (Sign | Zero | Carry));
                        return nextPc;
                    }
                    continue;
                }

                // Check whether any destination 256-byte page contains compiled turbo blocks.
                var touchesCode = false;
                if (codePages is not null)
                {
                    var p0 = de >> 8;
                    var p1 = (de + chunk - 1) >> 8;
                    for (var p = p0; p <= p1; p++)
                    {
                        if ((codePages[p >> 6] & (1UL << (p & 63))) != 0) { touchesCode = true; break; }
                    }
                }
                if (touchesCode) break;

                var srcPhys = bases[srcSlot] + srcIntra;
                var dstPhys = bases[dstSlot] + dstIntra;
                if (dstPhys == srcPhys + 1)
                {
                    // Classic Z80 LDIR memset idiom (DE == HL + 1): propagate byte at HL across chunk bytes.
                    var fillByte = ram[srcPhys];
                    ram.AsSpan(dstPhys, chunk).Fill(fillByte);
                }
                else if (dstPhys <= srcPhys || dstPhys >= srcPhys + chunk)
                {
                    // Non-overlapping or backward-overlapping forward copy: identical to byte-by-byte forward copy.
                    ram.AsSpan(srcPhys, chunk).CopyTo(ram.AsSpan(dstPhys, chunk));
                }
                else
                {
                    // Overlapping forward pattern copy (srcPhys < dstPhys < srcPhys + chunk): fall back to byte loop.
                    break;
                }

                hl = unchecked((ushort)(hl + chunk));
                de = unchecked((ushort)(de + chunk));
                bc = unchecked((ushort)(bc - chunk));
                ctx.InstructionsRan += chunk;
                ctx.TStates += 21L * chunk;
                budget -= chunk;
                if (bc == 0)
                {
                    ctx.TStates -= 5;
                    ctx.DE = de; ctx.HL = hl; ctx.BC = 0;
                    ctx.F = (byte)(ctx.F & (Sign | Zero | Carry));
                    return nextPc;
                }
            }
        }

        while (ctx.TStates + 21 < ctx.TStatesLimit && ctx.InstructionsRan < ctx.MaxInstructions)
        {
            var b = pages.Read(hl);
            pages.Write(de, b);
            de++;
            hl++;
            bc--;
            ctx.InstructionsRan++;
            if (bc == 0)
            {
                ctx.TStates += 16;
                ctx.DE = de;
                ctx.HL = hl;
                ctx.BC = 0;
                // LDIR on completion leaves Parity=0, N=0, H=0, preserving S, Z, C
                ctx.F = (byte)(ctx.F & (Sign | Zero | Carry));
                return nextPc;
            }
            ctx.TStates += 21;
        }

        ctx.DE = de;
        ctx.HL = hl;
        ctx.BC = bc;
        ctx.F = (byte)((ctx.F & (Sign | Zero | Carry)) | Parity);
        if (ctx.TStates + 21 >= ctx.TStatesLimit) ctx.StopBurst = true;
        return instrPc;
    }

    /// <summary>
    /// Host loop for LDDR (ED B8): copies bytes backwards from HL to DE until BC reaches 0 or horizon limit is hit.
    /// </summary>
    public static int FastLddr(TurboContext ctx, ushort instrPc, ushort nextPc)
    {
        if (ctx.TStates + 21 >= ctx.TStatesLimit) { ctx.StopBurst = true; return instrPc; }
        var pages = ctx.Pages;
        var de = ctx.DE;
        var hl = ctx.HL;
        var bc = ctx.BC;

        while (ctx.TStates + 21 < ctx.TStatesLimit && ctx.InstructionsRan < ctx.MaxInstructions)
        {
            var b = pages.Read(hl);
            pages.Write(de, b);
            de--;
            hl--;
            bc--;
            ctx.InstructionsRan++;
            if (bc == 0)
            {
                ctx.TStates += 16;
                ctx.DE = de;
                ctx.HL = hl;
                ctx.BC = 0;
                ctx.F = (byte)(ctx.F & (Sign | Zero | Carry));
                return nextPc;
            }
            ctx.TStates += 21;
        }

        ctx.DE = de;
        ctx.HL = hl;
        ctx.BC = bc;
        ctx.F = (byte)((ctx.F & (Sign | Zero | Carry)) | Parity);
        if (ctx.TStates + 21 >= ctx.TStatesLimit) ctx.StopBurst = true;
        return instrPc;
    }

    /// <summary>
    /// Host loop for CPIR (ED B1): compares (HL) to A until match found, BC reaches 0, or horizon limit is hit.
    /// </summary>
    public static int FastCpir(TurboContext ctx, ushort instrPc, ushort nextPc)
    {
        if (ctx.TStates + 21 >= ctx.TStatesLimit) { ctx.StopBurst = true; return instrPc; }
        var pages = ctx.Pages;
        var hl = ctx.HL;
        var bc = ctx.BC;
        var a = ctx.A;

        while (ctx.TStates + 21 < ctx.TStatesLimit && ctx.InstructionsRan < ctx.MaxInstructions)
        {
            var b = pages.Read(hl);
            hl++;
            bc--;
            ctx.InstructionsRan++;

            var diff = a - b;
            var half = (a & 0x0f) < (b & 0x0f);
            var zero = (byte)diff == 0;
            ctx.F = (byte)((ctx.F & Carry) | Subtract | (diff & Sign) | (zero ? Zero : 0)
                | (half ? Half : 0) | (bc != 0 ? Parity : 0));

            if (zero || bc == 0)
            {
                ctx.TStates += 16;
                ctx.HL = hl;
                ctx.BC = bc;
                return nextPc;
            }
            ctx.TStates += 21;
        }

        ctx.HL = hl;
        ctx.BC = bc;
        if (ctx.TStates + 21 >= ctx.TStatesLimit) ctx.StopBurst = true;
        return instrPc;
    }

    /// <summary>
    /// Host loop for CPDR (ED B9): compares (HL) to A backwards until match found, BC reaches 0, or horizon limit is hit.
    /// </summary>
    public static int FastCpdr(TurboContext ctx, ushort instrPc, ushort nextPc)
    {
        if (ctx.TStates + 21 >= ctx.TStatesLimit) { ctx.StopBurst = true; return instrPc; }
        var pages = ctx.Pages;
        var hl = ctx.HL;
        var bc = ctx.BC;
        var a = ctx.A;

        while (ctx.TStates + 21 < ctx.TStatesLimit && ctx.InstructionsRan < ctx.MaxInstructions)
        {
            var b = pages.Read(hl);
            hl--;
            bc--;
            ctx.InstructionsRan++;

            var diff = a - b;
            var half = (a & 0x0f) < (b & 0x0f);
            var zero = (byte)diff == 0;
            ctx.F = (byte)((ctx.F & Carry) | Subtract | (diff & Sign) | (zero ? Zero : 0)
                | (half ? Half : 0) | (bc != 0 ? Parity : 0));

            if (zero || bc == 0)
            {
                ctx.TStates += 16;
                ctx.HL = hl;
                ctx.BC = bc;
                return nextPc;
            }
            ctx.TStates += 21;
        }

        ctx.HL = hl;
        ctx.BC = bc;
        if (ctx.TStates + 21 >= ctx.TStatesLimit) ctx.StopBurst = true;
        return instrPc;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte IncFlags(byte val, byte oldF)
    {
        var res = (byte)(val + 1);
        var half = ((val & 0x0f) + 1) > 0x0f ? Half : 0;
        var ov = val == 0x7f ? Parity : 0;
        return (byte)((oldF & Carry) | Sz(res) | half | ov);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte DecFlags(byte val, byte oldF)
    {
        var res = (byte)(val - 1);
        var half = (val & 0x0f) == 0 ? Half : 0;
        var ov = val == 0x80 ? Parity : 0;
        return (byte)((oldF & Carry) | Subtract | Sz(res) | half | ov);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte AddFlags(byte a, byte b, int carryIn)
    {
        var res = a + b + carryIn;
        var half = ((a & 0x0f) + (b & 0x0f) + carryIn) > 0x0f ? Half : 0;
        var ov = (~(a ^ b) & (a ^ res) & 0x80) != 0 ? Parity : 0;
        var c = res > 0xff ? Carry : 0;
        return (byte)(Sz((byte)res) | half | ov | c);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte SubFlags(byte a, byte b, int carryIn)
    {
        var res = a - b - carryIn;
        var half = ((a & 0x0f) - (b & 0x0f) - carryIn) < 0 ? Half : 0;
        var ov = ((a ^ b) & (a ^ res) & 0x80) != 0 ? Parity : 0;
        var c = res < 0 ? Carry : 0;
        return (byte)(Subtract | Sz((byte)res) | half | ov | c);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte LogicFlags(byte res, bool isAnd) =>
        (byte)(Szp(res) | (isAnd ? Half : 0));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte AddHlFlags(ushort hl, ushort val, byte oldF)
    {
        var res = hl + val;
        var half = ((hl & 0x0fff) + (val & 0x0fff)) > 0x0fff ? Half : 0;
        var c = res > 0xffff ? Carry : 0;
        return (byte)((oldF & (Sign | Zero | Parity)) | half | c);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte AdcHlFlags(ushort hl, ushort val, byte oldF)
    {
        var carryIn = oldF & Carry;
        var res = hl + val + carryIn;
        var half = ((hl & 0x0fff) + (val & 0x0fff) + carryIn) > 0x0fff ? Half : 0;
        var ov = (~(hl ^ val) & (hl ^ res) & 0x8000) != 0 ? Parity : 0;
        var c = res > 0xffff ? Carry : 0;
        return (byte)(((res >> 8) & Sign) | ((ushort)res == 0 ? Zero : 0) | half | ov | c);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte SbcHlFlags(ushort hl, ushort val, byte oldF)
    {
        var carryIn = oldF & Carry;
        var res = hl - val - carryIn;
        var half = ((hl & 0x0fff) - (val & 0x0fff) - carryIn) < 0 ? Half : 0;
        var ov = ((hl ^ val) & (hl ^ res) & 0x8000) != 0 ? Parity : 0;
        var c = res < 0 ? Carry : 0;
        return (byte)(Subtract | ((res >> 8) & Sign) | ((ushort)res == 0 ? Zero : 0) | half | ov | c);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort Daa(byte a, byte f)
    {
        var correction = 0;
        var carry = f & Carry;
        if ((f & Half) != 0 || (a & 15) > 9) correction |= 6;
        if (carry != 0 || a > 0x99) { correction |= 0x60; carry = Carry; }
        var newA = (byte)((f & Subtract) != 0 ? a - correction : a + correction);
        var newF = (byte)((f & Subtract) | carry | ((a ^ newA) & Half) | Szp(newA));
        return (ushort)((newA << 8) | newF);
    }
}
