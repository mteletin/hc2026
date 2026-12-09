using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Hc2000.Z80.Turbo;

/// <summary>
/// Execution state carried across Z180 turbo core blocks.
/// Tracks the complete Z180 register file (including R, WZ, Q, and all 8 flag bits) so the
/// Z180 Turbo JIT agrees bit-for-bit with the Z180 interpreter and paged path.
/// </summary>
public sealed class Z180TurboContext
{
    public byte A, F, B, C, D, E, H, L;
    public byte I, R, IM, Q;
    public ushort SP, PC, IX, IY, WZ;
    public ushort AFShadow, BCShadow, DEShadow, HLShadow;
    public bool IFF1, IFF2;

    public long TStates;
    public long TStatesLimit;
    public long FrcSyncTStates;
    public bool Halted;
    public bool StopBurst;
    public bool ExitToEngine;
    public int InstructionsRan;
    public int MaxInstructions;
    public int EiDelay;
    public bool SetEiInBlock;
    public uint ExpectedMmuGeneration;

    public Z80 Cpu = null!;
    public Z180State Z180 = null!;
    public PagedMemory Pages = null!;
    public IPagedPortHandler Ports = null!;
    public TurboBlockCache Cache = null!;
    public Z180TurboBlock?[] Blocks = null!;

    public ushort BC
    {
        get => (ushort)((B << 8) | C);
        set { B = (byte)(value >> 8); C = (byte)value; }
    }

    public ushort DE
    {
        get => (ushort)((D << 8) | E);
        set { D = (byte)(value >> 8); E = (byte)value; }
    }

    public ushort HL
    {
        get => (ushort)((H << 8) | L);
        set { H = (byte)(value >> 8); L = (byte)value; }
    }

    public void LoadFrom(Z80 cpu, Z180State state, PagedMemory pages, IPagedPortHandler ports, TurboBlockCache cache, Z180TurboBlock?[] blocks, long tStatesLimit, int maxInstructions)
    {
        var r = cpu.R;
        A = (byte)(r.AF >> 8);
        F = (byte)r.AF;
        B = (byte)(r.BC >> 8);
        C = (byte)r.BC;
        D = (byte)(r.DE >> 8);
        E = (byte)r.DE;
        H = (byte)(r.HL >> 8);
        L = (byte)r.HL;
        SP = r.SP;
        PC = r.PC;
        IX = r.IX;
        IY = r.IY;
        WZ = r.WZ;
        AFShadow = r.AFShadow;
        BCShadow = r.BCShadow;
        DEShadow = r.DEShadow;
        HLShadow = r.HLShadow;
        I = r.I;
        IM = r.IM;
        R = r.R;
        Q = r.Q;
        IFF1 = r.IFF1;
        IFF2 = r.IFF2;

        TStates = cpu.TStates;
        TStatesLimit = tStatesLimit;
        FrcSyncTStates = cpu.TStates;
        Halted = cpu.Halted;
        StopBurst = false;
        ExitToEngine = false;
        InstructionsRan = 0;
        MaxInstructions = maxInstructions;
        EiDelay = cpu.EiDelayRaw;
        SetEiInBlock = false;
        ExpectedMmuGeneration = state.MmuGeneration;

        Cpu = cpu;
        Z180 = state;
        Pages = pages;
        Ports = ports;
        Cache = cache;
        Blocks = blocks;
    }

    public void SaveTo(Z80 cpu)
    {
        ref var r = ref cpu.R;
        r.AF = (ushort)((A << 8) | F);
        r.BC = (ushort)((B << 8) | C);
        r.DE = (ushort)((D << 8) | E);
        r.HL = (ushort)((H << 8) | L);
        r.SP = SP;
        r.PC = PC;
        r.IX = IX;
        r.IY = IY;
        r.WZ = WZ;
        r.AFShadow = AFShadow;
        r.BCShadow = BCShadow;
        r.DEShadow = DEShadow;
        r.HLShadow = HLShadow;
        r.I = I;
        r.IM = IM;
        r.R = R;
        r.Q = Q;
        r.IFF1 = IFF1;
        r.IFF2 = IFF2;

        cpu.TStates = TStates;
        cpu.Halted = Halted;
        cpu.EiDelayRaw = EiDelay;
        if (InstructionsRan > 0)
            cpu.LdAirPending = false;
    }
}

public delegate Z180TurboBlock? Z180TurboBlockRunner(Z180TurboContext ctx, Z180TurboBlock currentBlock);

/// <summary>
/// A translated basic block of Z180 instructions with direct chaining and MMU generation tagging.
/// </summary>
public sealed class Z180TurboBlock
{
    public ushort EntryPC;
    public byte PageIndex;
    public byte EndPageIndex;
    public bool HasExtraPages;
    public byte ExtraPage0;
    public byte ExtraPage1;
    public uint PageVersion;
    public uint EndPageVersion;
    public uint ExtraPage0Version;
    public uint ExtraPage1Version;
    public uint CodeEpoch;
    public uint MmuGeneration;
    public int MaxCycles;
    public int MaxInstructions;
    public ushort FallthroughPC;
    public ushort BranchTargetPC;
    public bool HasBranchTarget;
    public bool IsDynamicPc;
    public Z180TurboBlockRunner Runner = null!;
    public Z180TurboBlock? NextBlock;
    public Z180TurboBlock? BranchBlock;
}

/// <summary>
/// Exact Z180 flag, TRAP, internal I/O, and block-instruction host helpers for the Z180 Turbo JIT.
/// </summary>
public static class Z180TurboHelper
{
    public const int Carry = 1, Subtract = 2, Parity = 4, X = 8, Half = 16, Y = 32, Zero = 64, Sign = 128;

    private static readonly byte[] Sz53Table = BuildSz53Table();
    private static readonly byte[] Sz53PTable = BuildSz53PTable();

    private static byte[] BuildSz53Table()
    {
        var t = new byte[256];
        for (var i = 0; i < 256; i++)
            t[i] = (byte)((i & (Sign | X | Y)) | (i == 0 ? Zero : 0));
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
    public static byte Sz53(int val) =>
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Sz53Table), (byte)val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte Sz53P(int val) =>
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Sz53PTable), (byte)val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte IncFlags(byte val, byte oldF)
    {
        var res = (byte)(val + 1);
        return (byte)((oldF & Carry) | Sz53(res) | ((val ^ res) & Half) | (val == 0x7f ? Parity : 0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte DecFlags(byte val, byte oldF)
    {
        var res = (byte)(val - 1);
        return (byte)((oldF & Carry) | Subtract | Sz53(res) | ((val ^ res) & Half) | (val == 0x80 ? Parity : 0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte AddFlags(byte a, byte b, int carryIn)
    {
        var res = a + b + carryIn;
        var ov = (~(a ^ b) & (a ^ res) & 0x80) != 0 ? Parity : 0;
        var c = res > 0xff ? Carry : 0;
        return (byte)(Sz53(res) | ((a ^ b ^ res) & Half) | ov | c);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte SubFlags(byte a, byte b, int carryIn)
    {
        var res = a - b - carryIn;
        var ov = ((a ^ b) & (a ^ res) & 0x80) != 0 ? Parity : 0;
        var c = res < 0 ? Carry : 0;
        return (byte)(Subtract | Sz53(res) | ((a ^ b ^ res) & Half) | ov | c);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte CpFlags(byte a, byte b)
    {
        var res = a - b;
        var ov = ((a ^ b) & (a ^ res) & 0x80) != 0 ? Parity : 0;
        var c = res < 0 ? Carry : 0;
        var f = Subtract | Sz53(res) | ((a ^ b ^ res) & Half) | ov | c;
        return (byte)((f & ~(X | Y)) | (b & (X | Y)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte LogicFlags(byte res, bool isAnd) =>
        (byte)(Sz53P(res) | (isAnd ? Half : 0));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte Add16Flags(ushort a, ushort b, byte oldF)
    {
        var res = a + b;
        return (byte)((oldF & (Sign | Zero | Parity)) | ((res >> 8) & (X | Y)) | (((a ^ b ^ res) >> 8) & Half) | (res > 65535 ? Carry : 0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte AdcHlFlags(ushort a, ushort b, byte oldF)
    {
        var carryIn = oldF & Carry;
        var res = a + b + carryIn;
        var ov = (~(a ^ b) & (a ^ res) & 0x8000) != 0 ? Parity : 0;
        return (byte)(((res >> 8) & (Sign | X | Y)) | ((ushort)res == 0 ? Zero : 0) | (((a ^ b ^ res) >> 8) & Half) | ov | (res > 65535 ? Carry : 0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte SbcHlFlags(ushort a, ushort b, byte oldF)
    {
        var carryIn = oldF & Carry;
        var res = a - b - carryIn;
        var ov = ((a ^ b) & (a ^ res) & 0x8000) != 0 ? Parity : 0;
        return (byte)(Subtract | ((res >> 8) & (Sign | X | Y)) | ((ushort)res == 0 ? Zero : 0) | (((a ^ b ^ res) >> 8) & Half) | ov | (res < 0 ? Carry : 0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort Daa(byte a, byte f)
    {
        var correction = 0;
        var carry = f & Carry;
        if ((f & Half) != 0 || (a & 15) > 9) correction |= 6;
        if (carry != 0 || a > 0x99) { correction |= 0x60; carry = Carry; }
        var newA = (byte)((f & Subtract) != 0 ? a - correction : a + correction);
        var newF = (byte)((f & Subtract) | carry | ((a ^ newA) & Half) | Sz53P(newA));
        return (ushort)((newA << 8) | newF);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte BitFlags(byte value, int bit, byte oldF, int wzOrReg, bool isMem)
    {
        var tested = value & (1 << bit);
        var xy = isMem ? (wzOrReg >> 8) : value;
        return (byte)((oldF & Carry) | Half | (tested == 0 ? Zero | Parity : tested & Sign) | (xy & (X | Y)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte CpiFlags(byte a, byte val, ushort bcAfter, byte oldF)
    {
        var diff = a - val;
        var halfBorrow = (a & 15) < (val & 15);
        var adjusted = diff - (halfBorrow ? 1 : 0);
        return (byte)((oldF & Carry) | Subtract | (diff & Sign) | ((byte)diff == 0 ? Zero : 0)
            | (halfBorrow ? Half : 0) | (bcAfter != 0 ? Parity : 0) | (adjusted & X) | ((adjusted & 2) << 4));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte LdiFlags(byte a, byte transferred, ushort bcAfter, byte oldF)
    {
        var sum = a + transferred;
        return (byte)((oldF & (Sign | Zero | Carry)) | (bcAfter != 0 ? Parity : 0) | (sum & X) | ((sum & 2) << 4));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte ReadInternalIo(Z180TurboContext ctx, ushort port, long pendingTStates)
    {
        var state = ctx.Z180;
        var delta = pendingTStates - ctx.FrcSyncTStates;
        if (delta > 0)
        {
            state.TickFrcOnly(delta);
            ctx.FrcSyncTStates = pendingTStates;
        }
        return state.ReadInternal(port);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool WriteInternalIo(Z180TurboContext ctx, ushort port, byte value, long pendingTStates, int instrCycles)
    {
        var state = ctx.Z180;
        var delta = pendingTStates - ctx.FrcSyncTStates;
        if (delta > 0)
        {
            state.TickFrcOnly(delta);
            ctx.FrcSyncTStates = pendingTStates;
        }

        var offset = (byte)(port & 0x3F);
        var oldMmu = state.MmuGeneration;
        var mightTriggerDma = offset == Z180State.RegDstat;
        state.WriteInternal(port, value, ctx.Cpu.InternalBus);

        if (mightTriggerDma)
        {
            // Burst DMA0/DMA1 may have written directly into pages.Ram, so clear cached blocks safely.
            ctx.Cache.Clear();
            ctx.ExitToEngine = true;
        }

        if ((state.Tcr & 0x03) != 0)
        {
            // Advance PRT/FRC for this instruction immediately before handing off to paged step loop.
            state.TickTimers(instrCycles);
            ctx.FrcSyncTStates = pendingTStates + instrCycles;
            ctx.ExitToEngine = true;
        }

        if (state.MmuGeneration != oldMmu ||
            ((state.Dstat & 0x41) == 0x41 && (state.Dmode & 0x02) == 0) ||
            (state.Dcntl & 0xF0) != 0 ||
            state.IoStopped)
        {
            ctx.ExitToEngine = true;
        }

        return ctx.ExitToEngine;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ExecuteTrap(Z180TurboContext ctx, ushort instrPc, bool ufo)
    {
        ctx.Z180.LatchTrap(ufo);
        var sp = unchecked((ushort)(ctx.SP - 1));
        ctx.Pages.Write(sp, (byte)(instrPc >> 8));
        sp = unchecked((ushort)(sp - 1));
        ctx.Pages.Write(sp, (byte)instrPc);
        ctx.SP = sp;
        ctx.IFF2 = ctx.IFF1;
        ctx.IFF1 = false;
        ctx.PC = 0x0000;
        ctx.WZ = 0x0000;
        ctx.Q = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte AdvanceR(byte r, int steps) =>
        (byte)((r & 0x80) | ((r + steps) & 0x7F));

    /// <summary>
    /// Host loop for Z180 LDIR (ED B0): 14 T-states per repeating step, 12 on completion,
    /// exact R (+2 per step), WZ, F (incl. X/Y), and Q.
    /// </summary>
    public static int FastLdir(Z180TurboContext ctx, ushort instrPc, ushort nextPc)
    {
        // Match RunPagedZ180's LongestPlain (23) boundary check so limits stop identically.
        if (ctx.TStates + 23 >= ctx.TStatesLimit || ctx.InstructionsRan >= ctx.MaxInstructions)
        {
            if (ctx.TStates + 23 >= ctx.TStatesLimit) ctx.StopBurst = true;
            return instrPc;
        }

        var pages = ctx.Pages;
        var de = ctx.DE;
        var hl = ctx.HL;
        var bc = ctx.BC;
        var a = ctx.A;
        var f = ctx.F;
        var wz = ctx.WZ;
        var r = ctx.R;

        // Bulk SIMD fast path when undo logging is off and >= 8 bytes remain within limits.
        if (!pages.LogUndo && bc >= 8)
        {
            var maxByTStates = (ctx.TStatesLimit - 24 - ctx.TStates) / 14 + 1;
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
                    var lastByte = ram[bases[srcSlot] + srcIntra + chunk - 1];
                    hl = unchecked((ushort)(hl + chunk));
                    de = unchecked((ushort)(de + chunk));
                    bc = unchecked((ushort)(bc - chunk));
                    ctx.InstructionsRan += chunk;
                    ctx.TStates += 14L * chunk;
                    r = AdvanceR(r, chunk * 2);
                    budget -= chunk;
                    if (bc == 0)
                    {
                        ctx.TStates -= 2; // Final iteration is 12 instead of 14.
                        ctx.DE = de; ctx.HL = hl; ctx.BC = 0; ctx.R = r;
                        ctx.WZ = unchecked((ushort)(instrPc + 1));
                        ctx.F = ctx.Q = LdiFlags(a, lastByte, 0, f);
                        return nextPc;
                    }
                    wz = unchecked((ushort)(instrPc + 1));
                    f = (byte)((LdiFlags(a, lastByte, bc, f) & ~(X | Y)) | ((instrPc >> 8) & (X | Y)));
                    continue;
                }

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
                byte tailByte;
                if (dstPhys == srcPhys + 1)
                {
                    tailByte = ram[srcPhys];
                    ram.AsSpan(dstPhys, chunk).Fill(tailByte);
                }
                else if (dstPhys <= srcPhys || dstPhys >= srcPhys + chunk)
                {
                    tailByte = ram[srcPhys + chunk - 1];
                    ram.AsSpan(srcPhys, chunk).CopyTo(ram.AsSpan(dstPhys, chunk));
                }
                else
                {
                    break;
                }

                hl = unchecked((ushort)(hl + chunk));
                de = unchecked((ushort)(de + chunk));
                bc = unchecked((ushort)(bc - chunk));
                ctx.InstructionsRan += chunk;
                ctx.TStates += 14L * chunk;
                r = AdvanceR(r, chunk * 2);
                budget -= chunk;
                if (bc == 0)
                {
                    ctx.TStates -= 2;
                    ctx.DE = de; ctx.HL = hl; ctx.BC = 0; ctx.R = r;
                    ctx.WZ = unchecked((ushort)(instrPc + 1));
                    ctx.F = ctx.Q = LdiFlags(a, tailByte, 0, f);
                    return nextPc;
                }
                wz = unchecked((ushort)(instrPc + 1));
                f = (byte)((LdiFlags(a, tailByte, bc, f) & ~(X | Y)) | ((instrPc >> 8) & (X | Y)));
            }
        }

        while (ctx.TStates + 23 < ctx.TStatesLimit && ctx.InstructionsRan < ctx.MaxInstructions)
        {
            var b = pages.Read(hl);
            pages.Write(de, b);
            de++;
            hl++;
            bc--;
            r = AdvanceR(r, 2);
            ctx.InstructionsRan++;
            var baseFlags = LdiFlags(a, b, bc, f);
            if (bc == 0)
            {
                ctx.TStates += 12;
                ctx.DE = de;
                ctx.HL = hl;
                ctx.BC = 0;
                ctx.WZ = wz;
                ctx.R = r;
                ctx.F = ctx.Q = baseFlags;
                return nextPc;
            }
            ctx.TStates += 14;
            wz = unchecked((ushort)(instrPc + 1));
            f = (byte)((baseFlags & ~(X | Y)) | ((instrPc >> 8) & (X | Y)));
        }

        ctx.DE = de;
        ctx.HL = hl;
        ctx.BC = bc;
        ctx.R = r;
        ctx.WZ = unchecked((ushort)(instrPc + 1));
        ctx.F = ctx.Q = f;
        if (ctx.TStates + 23 >= ctx.TStatesLimit) ctx.StopBurst = true;
        return instrPc;
    }

    /// <summary>
    /// Host loop for Z180 LDDR (ED B8): 14 T-states per repeating step, 12 on completion.
    /// </summary>
    public static int FastLddr(Z180TurboContext ctx, ushort instrPc, ushort nextPc)
    {
        if (ctx.TStates + 23 >= ctx.TStatesLimit || ctx.InstructionsRan >= ctx.MaxInstructions)
        {
            if (ctx.TStates + 23 >= ctx.TStatesLimit) ctx.StopBurst = true;
            return instrPc;
        }

        var pages = ctx.Pages;
        var de = ctx.DE;
        var hl = ctx.HL;
        var bc = ctx.BC;
        var a = ctx.A;
        var f = ctx.F;
        var wz = ctx.WZ;
        var r = ctx.R;

        while (ctx.TStates + 23 < ctx.TStatesLimit && ctx.InstructionsRan < ctx.MaxInstructions)
        {
            var b = pages.Read(hl);
            pages.Write(de, b);
            de--;
            hl--;
            bc--;
            r = AdvanceR(r, 2);
            ctx.InstructionsRan++;
            var baseFlags = LdiFlags(a, b, bc, f);
            if (bc == 0)
            {
                ctx.TStates += 12;
                ctx.DE = de;
                ctx.HL = hl;
                ctx.BC = 0;
                ctx.WZ = wz;
                ctx.R = r;
                ctx.F = ctx.Q = baseFlags;
                return nextPc;
            }
            ctx.TStates += 14;
            wz = unchecked((ushort)(instrPc + 1));
            f = (byte)((baseFlags & ~(X | Y)) | ((instrPc >> 8) & (X | Y)));
        }

        ctx.DE = de;
        ctx.HL = hl;
        ctx.BC = bc;
        ctx.R = r;
        ctx.WZ = unchecked((ushort)(instrPc + 1));
        ctx.F = ctx.Q = f;
        if (ctx.TStates + 23 >= ctx.TStatesLimit) ctx.StopBurst = true;
        return instrPc;
    }

    /// <summary>
    /// Host loop for Z180 CPIR (ED B1): 14 T-states per repeating step, 12 on completion.
    /// </summary>
    public static int FastCpir(Z180TurboContext ctx, ushort instrPc, ushort nextPc)
    {
        if (ctx.TStates + 23 >= ctx.TStatesLimit || ctx.InstructionsRan >= ctx.MaxInstructions)
        {
            if (ctx.TStates + 23 >= ctx.TStatesLimit) ctx.StopBurst = true;
            return instrPc;
        }

        var pages = ctx.Pages;
        var hl = ctx.HL;
        var bc = ctx.BC;
        var a = ctx.A;
        var f = ctx.F;
        var wz = ctx.WZ;
        var r = ctx.R;

        while (ctx.TStates + 23 < ctx.TStatesLimit && ctx.InstructionsRan < ctx.MaxInstructions)
        {
            var b = pages.Read(hl);
            hl++;
            bc--;
            wz++;
            r = AdvanceR(r, 2);
            ctx.InstructionsRan++;
            f = CpiFlags(a, b, bc, f);

            if ((f & Zero) != 0 || bc == 0)
            {
                ctx.TStates += 12;
                ctx.HL = hl;
                ctx.BC = bc;
                ctx.WZ = wz;
                ctx.R = r;
                ctx.F = ctx.Q = f;
                return nextPc;
            }
            ctx.TStates += 14;
            wz = unchecked((ushort)(instrPc + 1));
            f = (byte)((f & ~(X | Y)) | ((instrPc >> 8) & (X | Y)));
        }

        ctx.HL = hl;
        ctx.BC = bc;
        ctx.WZ = wz;
        ctx.R = r;
        ctx.F = ctx.Q = f;
        if (ctx.TStates + 23 >= ctx.TStatesLimit) ctx.StopBurst = true;
        return instrPc;
    }

    /// <summary>
    /// Host loop for Z180 CPDR (ED B9): 14 T-states per repeating step, 12 on completion.
    /// </summary>
    public static int FastCpdr(Z180TurboContext ctx, ushort instrPc, ushort nextPc)
    {
        if (ctx.TStates + 23 >= ctx.TStatesLimit || ctx.InstructionsRan >= ctx.MaxInstructions)
        {
            if (ctx.TStates + 23 >= ctx.TStatesLimit) ctx.StopBurst = true;
            return instrPc;
        }

        var pages = ctx.Pages;
        var hl = ctx.HL;
        var bc = ctx.BC;
        var a = ctx.A;
        var f = ctx.F;
        var wz = ctx.WZ;
        var r = ctx.R;

        while (ctx.TStates + 23 < ctx.TStatesLimit && ctx.InstructionsRan < ctx.MaxInstructions)
        {
            var b = pages.Read(hl);
            hl--;
            bc--;
            wz--;
            r = AdvanceR(r, 2);
            ctx.InstructionsRan++;
            f = CpiFlags(a, b, bc, f);

            if ((f & Zero) != 0 || bc == 0)
            {
                ctx.TStates += 12;
                ctx.HL = hl;
                ctx.BC = bc;
                ctx.WZ = wz;
                ctx.R = r;
                ctx.F = ctx.Q = f;
                return nextPc;
            }
            ctx.TStates += 14;
            wz = unchecked((ushort)(instrPc + 1));
            f = (byte)((f & ~(X | Y)) | ((instrPc >> 8) & (X | Y)));
        }

        ctx.HL = hl;
        ctx.BC = bc;
        ctx.WZ = wz;
        ctx.R = r;
        ctx.F = ctx.Q = f;
        if (ctx.TStates + 23 >= ctx.TStatesLimit) ctx.StopBurst = true;
        return instrPc;
    }
}
