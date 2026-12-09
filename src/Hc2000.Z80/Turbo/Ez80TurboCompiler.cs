using System.Reflection;
using System.Reflection.Emit;

namespace Hc2000.Z80.Turbo;

/// <summary>
/// Compiles contiguous eZ80 basic blocks (both Z80 ADL=0 and 24-bit ADL=1 modes) into host dynamic methods,
/// keeping 24-bit registers and flags in host locals, supporting self-loops, block chaining, and SMC invalidation.
/// </summary>
public sealed class Ez80TurboCompiler
{
    private const int MaxBlockInstructions = 96;

    private const int RegA = 1 << 0;
    private const int RegF = 1 << 1;
    private const int RegBC = 1 << 2;
    private const int RegDE = 1 << 3;
    private const int RegHL = 1 << 4;
    private const int RegIX = 1 << 5;
    private const int RegIY = 1 << 6;
    private const int RegSP = 1 << 7;
    private const int RegMbase = 1 << 8;

    private static readonly FieldInfo CtxAField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.A))!;
    private static readonly FieldInfo CtxFField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.F))!;
    private static readonly FieldInfo CtxQField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.Q))!;
    private static readonly FieldInfo CtxBcField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.Bc))!;
    private static readonly FieldInfo CtxDeField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.De))!;
    private static readonly FieldInfo CtxHlField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.Hl))!;
    private static readonly FieldInfo CtxIxField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.Ix))!;
    private static readonly FieldInfo CtxIyField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.Iy))!;
    private static readonly FieldInfo CtxSpsField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.Sps))!;
    private static readonly FieldInfo CtxSplField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.Spl))!;
    private static readonly FieldInfo CtxPcField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.Pc))!;
    private static readonly FieldInfo CtxMbaseField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.Mbase))!;
    private static readonly FieldInfo CtxRField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.R))!;
    private static readonly FieldInfo CtxAfShadowField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.AfShadow))!;
    private static readonly FieldInfo CtxBcShadowField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.BcShadow))!;
    private static readonly FieldInfo CtxDeShadowField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.DeShadow))!;
    private static readonly FieldInfo CtxHlShadowField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.HlShadow))!;
    private static readonly FieldInfo CtxIFF1Field = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.IFF1))!;
    private static readonly FieldInfo CtxIFF2Field = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.IFF2))!;
    private static readonly FieldInfo CtxEiDelayField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.EiDelay))!;
    private static readonly FieldInfo CtxTStatesField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.TStates))!;
    private static readonly FieldInfo CtxTStatesLimitField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.TStatesLimit))!;
    private static readonly FieldInfo CtxInstructionsRanField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.InstructionsRan))!;
    private static readonly FieldInfo CtxMaxInstructionsField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.MaxInstructions))!;
    private static readonly FieldInfo CtxCacheField = typeof(Ez80TurboContext).GetField(nameof(Ez80TurboContext.Cache))!;
    private static readonly FieldInfo CacheEpochField = typeof(Ez80TurboBlockCache).GetField(nameof(Ez80TurboBlockCache.codeEpoch), BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
    private static readonly FieldInfo BlockEpochField = typeof(Ez80TurboBlock).GetField(nameof(Ez80TurboBlock.CodeEpoch))!;
    private static readonly FieldInfo BlockNextField = typeof(Ez80TurboBlock).GetField(nameof(Ez80TurboBlock.NextBlock))!;
    private static readonly FieldInfo BlockBranchField = typeof(Ez80TurboBlock).GetField(nameof(Ez80TurboBlock.BranchBlock))!;

    private static readonly MethodInfo CtxReadByte = typeof(Ez80TurboContext).GetMethod(nameof(Ez80TurboContext.ReadByte))!;
    private static readonly MethodInfo CtxWriteByte = typeof(Ez80TurboContext).GetMethod(nameof(Ez80TurboContext.WriteByte))!;
    private static readonly MethodInfo CtxReadMulti = typeof(Ez80TurboContext).GetMethod(nameof(Ez80TurboContext.ReadMulti))!;
    private static readonly MethodInfo CtxWriteMulti = typeof(Ez80TurboContext).GetMethod(nameof(Ez80TurboContext.WriteMulti))!;
    private static readonly MethodInfo CtxPush = typeof(Ez80TurboContext).GetMethod(nameof(Ez80TurboContext.Push))!;
    private static readonly MethodInfo CtxPop = typeof(Ez80TurboContext).GetMethod(nameof(Ez80TurboContext.Pop))!;
    private static readonly MethodInfo CtxLookupNextBlock = typeof(Ez80TurboContext).GetMethod(nameof(Ez80TurboContext.LookupNextBlock))!;

    private static readonly MethodInfo HelperIncFlags = typeof(Ez80TurboHelper).GetMethod(nameof(Ez80TurboHelper.IncFlags))!;
    private static readonly MethodInfo HelperDecFlags = typeof(Ez80TurboHelper).GetMethod(nameof(Ez80TurboHelper.DecFlags))!;
    private static readonly MethodInfo HelperAluOp = typeof(Ez80TurboHelper).GetMethod(nameof(Ez80TurboHelper.AluOp))!;
    private static readonly MethodInfo HelperAddPair16Flags = typeof(Ez80TurboHelper).GetMethod(nameof(Ez80TurboHelper.AddPair16Flags))!;
    private static readonly MethodInfo HelperAddPair24Flags = typeof(Ez80TurboHelper).GetMethod(nameof(Ez80TurboHelper.AddPair24Flags))!;
    private static readonly MethodInfo HelperAdcHl16Flags = typeof(Ez80TurboHelper).GetMethod(nameof(Ez80TurboHelper.AdcHl16Flags))!;
    private static readonly MethodInfo HelperAdcHl24Flags = typeof(Ez80TurboHelper).GetMethod(nameof(Ez80TurboHelper.AdcHl24Flags))!;
    private static readonly MethodInfo HelperSbcHl16Flags = typeof(Ez80TurboHelper).GetMethod(nameof(Ez80TurboHelper.SbcHl16Flags))!;
    private static readonly MethodInfo HelperSbcHl24Flags = typeof(Ez80TurboHelper).GetMethod(nameof(Ez80TurboHelper.SbcHl24Flags))!;
    private static readonly MethodInfo HelperRotateOp = typeof(Ez80TurboHelper).GetMethod(nameof(Ez80TurboHelper.RotateOp))!;
    private static readonly MethodInfo HelperDaa = typeof(Ez80TurboHelper).GetMethod(nameof(Ez80TurboHelper.Daa))!;
    private static readonly MethodInfo HelperBitFlags = typeof(Ez80TurboHelper).GetMethod(nameof(Ez80TurboHelper.BitFlags))!;
    private static readonly MethodInfo HelperSz53P = typeof(Ez80TurboHelper).GetMethod(nameof(Ez80TurboHelper.Sz53P))!;
    private static readonly MethodInfo HelperFastBlockTransfer = typeof(Ez80TurboHelper).GetMethod(nameof(Ez80TurboHelper.FastBlockTransfer))!;
    private static readonly MethodInfo HelperFastBlockCompare = typeof(Ez80TurboHelper).GetMethod(nameof(Ez80TurboHelper.FastBlockCompare))!;

    private readonly Ez80TurboBlockCache cache;

    public Ez80TurboCompiler(Ez80TurboBlockCache cache)
    {
        this.cache = cache;
    }

    private static int AdvancePc(int pc24, int delta, bool adl) =>
        adl ? ((pc24 + delta) & 0xFFFFFF) : ((pc24 & 0xFF0000) | ((pc24 + delta) & 0xFFFF));

    private static int BranchTargetRel(int nextPc24, sbyte disp, bool adl) =>
        adl ? ((nextPc24 + disp) & 0xFFFFFF) : ((nextPc24 & 0xFF0000) | ((nextPc24 + disp) & 0xFFFF));

    private static int ReadImmAddr(Ez80TurboContext ctx, ref int pc24, bool adl)
    {
        var b0 = ctx.ReadByte(pc24); pc24 = AdvancePc(pc24, 1, adl);
        var b1 = ctx.ReadByte(pc24); pc24 = AdvancePc(pc24, 1, adl);
        if (!adl) return b0 | (b1 << 8);
        var b2 = ctx.ReadByte(pc24); pc24 = AdvancePc(pc24, 1, adl);
        return b0 | (b1 << 8) | (b2 << 16);
    }

    private static int RegMask8(int code) => code switch
    {
        0 or 1 => RegBC,
        2 or 3 => RegDE,
        4 or 5 => RegHL,
        6 => RegHL,
        _ => RegA
    };

    private static int PairMask(int p, int indexMode = 0) => p switch
    {
        0 => RegBC,
        1 => RegDE,
        2 => indexMode switch { 1 => RegIX, 2 => RegIY, _ => RegHL },
        _ => RegSP
    };

    private static bool IsCompiledEdOp(byte ed)
    {
        return ed is 0x02 or 0x12 or 0x22 or 0x32 or 0x54
            or 0x03 or 0x13 or 0x23 or 0x33 or 0x55
            or 0x65 or 0x66
            or 0x07 or 0x17 or 0x27 or 0x37 or 0x31
            or 0x0F or 0x1F or 0x2F or 0x3F or 0x3E
            or 0x6D or 0x6E
            or 0x4C or 0x5C or 0x6C or 0x7C
            or 0x04 or 0x0C or 0x14 or 0x1C or 0x24 or 0x2C or 0x34 or 0x3C or 0x64
            or 0x42 or 0x4A or 0x52 or 0x5A or 0x62 or 0x6A or 0x72 or 0x7A
            or 0x43 or 0x4B or 0x53 or 0x5B or 0x63 or 0x6B or 0x73 or 0x7B
            or 0x44
            or 0xA0 or 0xA8 or 0xB0 or 0xB8
            or 0xA1 or 0xA9 or 0xB1 or 0xB9;
    }

    private static bool IsCompiledIndexOp2(byte op2)
    {
        if (op2 is 0x40 or 0x49 or 0x52 or 0x5B or 0xDD or 0xFD or 0xED or 0x76 or 0xDB or 0xD3)
            return false;
        if (op2 is 0x07 or 0x17 or 0x27 or 0x37 or 0x31 or 0x0F or 0x1F or 0x2F or 0x3F or 0x3E)
            return true;
        if (op2 is 0xCB or 0x21 or 0x22 or 0x2A or 0x23 or 0x2B or 0x09 or 0x19 or 0x29 or 0x39
            or 0x34 or 0x35 or 0x36 or 0xE5 or 0xE1 or 0xE3 or 0xE9 or 0xF9)
            return true;
        if (op2 is >= 0x40 and <= 0xBF) return true;
        if (op2 is 0x04 or 0x0C or 0x14 or 0x1C or 0x24 or 0x2C or 0x3C
            or 0x05 or 0x0D or 0x15 or 0x1D or 0x25 or 0x2D or 0x3D
            or 0x06 or 0x0E or 0x16 or 0x1E or 0x26 or 0x2E or 0x3E
            or 0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xEE or 0xF6 or 0xFE)
            return true;
        return false;
    }

    public Ez80TurboBlock? TryCompile(int entryPc24, bool adl, Ez80TurboContext ctx)
    {
        Span<int> instrPcs = stackalloc int[MaxBlockInstructions];
        Span<bool> inOpenForward = stackalloc bool[MaxBlockInstructions];
        Span<bool> isControlBoundary = stackalloc bool[MaxBlockInstructions];
        Span<int> pendingTargets = stackalloc int[16];
        var pendingCount = 0;
        var maxPendingTarget = 0;

        var pc = entryPc24;
        var count = 0;
        var maxEndPc = entryPc24;
        var rm = 0;
        var wm = 0;
        var condExit = false;
        var stop = false;
        var loopHeaderPc = -1;
        var forwardHops = 0;
        var hasDynamicWrite = false;
        var hasScfOrCcf = false;

        if (!adl) rm |= RegMbase;

        while (!stop && count < MaxBlockInstructions)
        {
            if (count > 0 && pendingCount == 0 && (pc < entryPc24 || (pc - entryPc24) > 480))
                break;

            var hitMerge = false;
            for (var pi = 0; pi < pendingCount; pi++)
            {
                if (pendingTargets[pi] == pc)
                {
                    hitMerge = true;
                    pendingTargets[pi] = pendingTargets[--pendingCount];
                    if (pendingCount == 0) maxPendingTarget = 0;
                    break;
                }
            }

            instrPcs[count] = pc;
            isControlBoundary[count] = hitMerge;
            inOpenForward[count] = pendingCount > 0;

            var op = ctx.ReadByte(pc);
            if (op is 0x40 or 0x49 or 0x52 or 0x5B or 0x76 or 0xDB or 0xD3)
            {
                if (count == 0) return null;
                break;
            }

            if (op == 0xCB)
            {
                var nextPc = AdvancePc(pc, 2, adl);
                if (nextPc < pc) { if (count == 0) return null; break; }
                var cb = ctx.ReadByte(AdvancePc(pc, 1, adl));
                var x = cb >> 6;
                var z = cb & 7;
                rm |= RegMask8(z);
                if (z == 6 && x != 1) hasDynamicWrite = true;
                if (x != 1 && z != 6) wm |= RegMask8(z);
                if (x == 0 || x == 1) { rm |= RegF; wm |= RegF; }
                pc = nextPc;
                if (pc > maxEndPc) maxEndPc = pc;
                count++;
                continue;
            }

            if (op == 0xED)
            {
                var ed = ctx.ReadByte(AdvancePc(pc, 1, adl));
                if (!IsCompiledEdOp(ed))
                {
                    if (count == 0) return null;
                    break;
                }
                if (ed is 0xA0 or 0xA8 or 0xB0 or 0xB8 or 0xA1 or 0xA9 or 0xB1 or 0xB9)
                {
                    if (count > 0) break;
                    rm |= RegA | RegF | RegBC | RegHL | (ed is 0xA0 or 0xA8 or 0xB0 or 0xB8 ? RegDE : 0);
                    wm |= RegF | RegBC | RegHL | (ed is 0xA0 or 0xA8 or 0xB0 or 0xB8 ? RegDE : 0);
                    var nextPc = AdvancePc(pc, 2, adl);
                    if (nextPc < pc) return null;
                    pc = nextPc;
                    if (pc > maxEndPc) maxEndPc = pc;
                    count++;
                    stop = true;
                    continue;
                }
                var adv = 2;
                if (ed is 0x02 or 0x12 or 0x22 or 0x32 or 0x54 or 0x03 or 0x13 or 0x23 or 0x33 or 0x55 or 0x65 or 0x66 or 0x64) adv = 3;
                else if ((ed & 0xC7) == 0x43) adv = adl ? 5 : 4;
                var nextEdPc = AdvancePc(pc, adv, adl);
                if (nextEdPc < pc) { if (count == 0) return null; break; }

                if (ed is 0x02 or 0x12 or 0x22 or 0x32 or 0x54)
                {
                    rm |= RegIX;
                    wm |= ed switch { 0x02 => RegBC, 0x12 => RegDE, 0x22 => RegHL, 0x32 => RegIX, _ => RegIY };
                }
                else if (ed is 0x03 or 0x13 or 0x23 or 0x33 or 0x55)
                {
                    rm |= RegIY;
                    wm |= ed switch { 0x03 => RegBC, 0x13 => RegDE, 0x23 => RegHL, 0x33 => RegIY, _ => RegIX };
                }
                else if (ed is 0x65 or 0x66)
                {
                    rm |= (ed == 0x65 ? RegIX : RegIY) | RegSP; wm |= RegSP; hasDynamicWrite = true;
                }
                else if (ed is 0x07 or 0x17 or 0x27 or 0x37 or 0x31)
                {
                    rm |= RegHL;
                    wm |= ed switch { 0x07 => RegBC, 0x17 => RegDE, 0x27 => RegHL, 0x37 => RegIX, _ => RegIY };
                }
                else if (ed is 0x0F or 0x1F or 0x2F or 0x3F or 0x3E)
                {
                    rm |= RegHL | ed switch { 0x0F => RegBC, 0x1F => RegDE, 0x2F => RegHL, 0x3F => RegIX, _ => RegIY };
                    hasDynamicWrite = true;
                }
                else if (ed == 0x6D) { rm |= RegA; if (adl) wm |= RegMbase; }
                else if (ed == 0x6E) { rm |= RegMbase; wm |= RegA; }
                else if (ed is 0x4C or 0x5C or 0x6C or 0x7C)
                {
                    var pm = ed switch { 0x4C => RegBC, 0x5C => RegDE, 0x6C => RegHL, _ => RegSP };
                    rm |= pm; wm |= pm;
                }
                else if (ed == 0x64) { rm |= RegA; wm |= RegF; }
                else if ((ed & 0xC7) == 0x04) { var reg = (ed >> 3) & 7; rm |= RegA | RegMask8(reg); wm |= RegF; }
                else if ((ed & 0xC7) == 0x42) { var p = (ed >> 4) & 3; rm |= RegHL | PairMask(p) | RegF; wm |= RegHL | RegF; }
                else if ((ed & 0xC7) == 0x43)
                {
                    var p = (ed >> 4) & 3;
                    var q = (ed >> 3) & 1;
                    if (q == 0) { rm |= PairMask(p); hasDynamicWrite = true; }
                    else wm |= PairMask(p);
                }
                else if (ed == 0x44) { rm |= RegA; wm |= RegA | RegF; }

                pc = nextEdPc;
                if (pc > maxEndPc) maxEndPc = pc;
                count++;
                continue;
            }

            if (op is 0xDD or 0xFD)
            {
                var op2 = ctx.ReadByte(AdvancePc(pc, 1, adl));
                if (!IsCompiledIndexOp2(op2))
                {
                    if (count == 0) return null;
                    break;
                }
                var idxBit = op == 0xDD ? RegIX : RegIY;
                var otherIdxBit = op == 0xDD ? RegIY : RegIX;
                int len;
                if (op2 is 0x21 or 0x22 or 0x2A) len = adl ? 5 : 4;
                else if (op2 is 0x36 or 0xCB) len = 4;
                else if (op2 is 0x07 or 0x17 or 0x27 or 0x37 or 0x31 or 0x0F or 0x1F or 0x2F or 0x3F or 0x3E or 0x34 or 0x35) len = 3;
                else if ((op2 is >= 0x40 and <= 0x7F && ((op2 & 7) == 6 || ((op2 >> 3) & 7) == 6))
                    || (op2 is >= 0x80 and <= 0xBF && (op2 & 7) == 6)) len = 3;
                else if (op2 is 0x06 or 0x0E or 0x16 or 0x1E or 0x26 or 0x2E or 0x3E or 0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xEE or 0xF6 or 0xFE) len = 3;
                else len = 2;

                var nextIdxPc = AdvancePc(pc, len, adl);
                if (nextIdxPc < pc) { if (count == 0) return null; break; }

                if (op2 is 0x07 or 0x17 or 0x27 or 0x37 or 0x31)
                {
                    rm |= idxBit;
                    wm |= op2 switch { 0x07 => RegBC, 0x17 => RegDE, 0x27 => RegHL, 0x37 => idxBit, _ => otherIdxBit };
                }
                else if (op2 is 0x0F or 0x1F or 0x2F or 0x3F or 0x3E)
                {
                    rm |= idxBit | op2 switch { 0x0F => RegBC, 0x1F => RegDE, 0x2F => RegHL, 0x3F => idxBit, _ => otherIdxBit };
                    hasDynamicWrite = true;
                }
                else if (op2 == 0x21) wm |= idxBit;
                else if (op2 == 0x22) { rm |= idxBit; hasDynamicWrite = true; }
                else if (op2 == 0x2A) wm |= idxBit;
                else if (op2 is 0x23 or 0x2B) { rm |= idxBit; wm |= idxBit; }
                else if (op2 == 0xE5) { rm |= idxBit | RegSP; wm |= RegSP; hasDynamicWrite = true; }
                else if (op2 == 0xE1) { rm |= RegSP; wm |= idxBit | RegSP; }
                else if (op2 == 0xF9) { rm |= idxBit; wm |= RegSP; }
                else if (op2 == 0xE3) { rm |= idxBit | RegSP; wm |= idxBit; hasDynamicWrite = true; }
                else if (op2 == 0xE9) { rm |= idxBit; stop = true; }
                else if (op2 is 0x09 or 0x19 or 0x29 or 0x39)
                {
                    var p = (op2 >> 4) & 3;
                    rm |= idxBit | RegF | (p == 2 ? idxBit : PairMask(p));
                    wm |= idxBit | RegF;
                }
                else if (op2 == 0x36) { rm |= idxBit; hasDynamicWrite = true; }
                else if (op2 is 0x34 or 0x35) { rm |= idxBit | RegF; wm |= RegF; hasDynamicWrite = true; }
                else if (op2 == 0xCB)
                {
                    var bitOp = ctx.ReadByte(AdvancePc(pc, 3, adl));
                    var x = bitOp >> 6;
                    var z = bitOp & 7;
                    rm |= idxBit;
                    if (x != 1) hasDynamicWrite = true;
                    if (x != 1 && z != 6) wm |= RegMask8(z);
                    if (x is 0 or 1) { rm |= RegF; wm |= RegF; }
                }
                else if (op2 is >= 0x40 and <= 0x7F)
                {
                    var src = op2 & 7;
                    var dst = (op2 >> 3) & 7;
                    var touchesMem = src == 6 || dst == 6;
                    if (touchesMem)
                    {
                        rm |= idxBit;
                        if (dst == 6) { rm |= RegMask8(src); hasDynamicWrite = true; }
                        else wm |= RegMask8(dst);
                    }
                    else
                    {
                        rm |= src is 4 or 5 ? idxBit : RegMask8(src);
                        wm |= dst is 4 or 5 ? idxBit : RegMask8(dst);
                    }
                }
                else if (op2 is >= 0x80 and <= 0xBF)
                {
                    var src = op2 & 7;
                    var alu = (op2 >> 3) & 7;
                    rm |= RegA | (alu is 1 or 3 ? RegF : 0) | (src == 6 ? idxBit : (src is 4 or 5 ? idxBit : RegMask8(src)));
                    wm |= (alu == 7 ? 0 : RegA) | RegF;
                }
                else if (op2 is 0x04 or 0x0C or 0x14 or 0x1C or 0x24 or 0x2C or 0x3C
                    or 0x05 or 0x0D or 0x15 or 0x1D or 0x25 or 0x2D or 0x3D)
                {
                    var r = (op2 >> 3) & 7;
                    var m = r is 4 or 5 ? idxBit : RegMask8(r);
                    rm |= m | RegF; wm |= m | RegF;
                }
                else if (op2 is 0x06 or 0x0E or 0x16 or 0x1E or 0x26 or 0x2E or 0x3E)
                {
                    var r = (op2 >> 3) & 7;
                    wm |= r is 4 or 5 ? idxBit : RegMask8(r);
                }
                else
                {
                    var alu = (op2 >> 3) & 7;
                    rm |= RegA | (alu is 1 or 3 ? RegF : 0);
                    wm |= (alu == 7 ? 0 : RegA) | RegF;
                }

                pc = nextIdxPc;
                if (pc > maxEndPc) maxEndPc = pc;
                count++;
                continue;
            }

            // Base opcodes
            var opLen = 1;
            if (op is 0x06 or 0x0E or 0x10 or 0x16 or 0x18 or 0x1E or 0x20 or 0x26 or 0x28 or 0x2E or 0x30 or 0x36 or 0x38 or 0x3E
                or 0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xEE or 0xF6 or 0xFE)
                opLen = 2;
            else if (op is 0x01 or 0x11 or 0x21 or 0x31 or 0x22 or 0x2A or 0x32 or 0x3A or 0xC3 or 0xCD
                || (op & 0xC7) == 0xC2 || (op & 0xC7) == 0xC4)
                opLen = adl ? 4 : 3;

            var nextBasePc = AdvancePc(pc, opLen, adl);
            if (nextBasePc < pc) { if (count == 0) return null; break; }

            if (op == 0xC3)
            {
                var immPc = AdvancePc(pc, 1, adl);
                var rawTarget = ReadImmAddr(ctx, ref immPc, adl);
                var target = adl ? rawTarget : ((entryPc24 & 0xFF0000) | (rawTarget & 0xFFFF));
                if (nextBasePc > maxEndPc) maxEndPc = nextBasePc;
                if (pendingCount == 0 && target >= nextBasePc && (target - entryPc24) <= 480 && forwardHops < 2)
                {
                    pc = target;
                    forwardHops++;
                    count++;
                    continue;
                }
                for (var k = 0; k <= count; k++)
                    if (!inOpenForward[k] && instrPcs[k] == target) { loopHeaderPc = target; condExit = true; break; }
                stop = true;
                pc = nextBasePc;
                count++;
                continue;
            }
            if (op == 0x18)
            {
                var off = (sbyte)ctx.ReadByte(AdvancePc(pc, 1, adl));
                var target = BranchTargetRel(nextBasePc, off, adl);
                if (nextBasePc > maxEndPc) maxEndPc = nextBasePc;
                if (pendingCount == 0 && off >= 0 && target >= nextBasePc && (target - entryPc24) <= 480 && forwardHops < 2)
                {
                    pc = target;
                    forwardHops++;
                    count++;
                    continue;
                }
                for (var k = 0; k <= count; k++)
                    if (!inOpenForward[k] && instrPcs[k] == target) { loopHeaderPc = target; condExit = true; break; }
                stop = true;
                pc = nextBasePc;
                count++;
                continue;
            }
            if (op is 0x20 or 0x28 or 0x30 or 0x38)
            {
                rm |= RegF;
                var off = (sbyte)ctx.ReadByte(AdvancePc(pc, 1, adl));
                var target = BranchTargetRel(nextBasePc, off, adl);
                condExit = true;
                if (pendingCount == 0 && off > 0 && target > nextBasePc && (target - entryPc24) <= 400
                    && CanInlineForwardTo(nextBasePc, target, entryPc24, adl, ctx, MaxBlockInstructions - count - 2, out var maxGoal))
                {
                    pendingTargets[pendingCount++] = target;
                    maxPendingTarget = maxGoal;
                    isControlBoundary[count] = true;
                }
                else if (pendingCount > 0 && off > 0 && target > nextBasePc && target <= maxPendingTarget && pendingCount < 16)
                {
                    var exists = false;
                    for (var pi = 0; pi < pendingCount; pi++) if (pendingTargets[pi] == target) { exists = true; break; }
                    if (!exists) pendingTargets[pendingCount++] = target;
                    isControlBoundary[count] = true;
                }
                else
                {
                    if (pendingCount == 0)
                        for (var k = 0; k <= count; k++)
                            if (!inOpenForward[k] && instrPcs[k] == target) { loopHeaderPc = target; break; }
                    stop = true;
                }
                pc = nextBasePc;
                if (pc > maxEndPc) maxEndPc = pc;
                count++;
                continue;
            }
            if ((op & 0xC7) == 0xC2)
            {
                rm |= RegF;
                var immPc = AdvancePc(pc, 1, adl);
                var rawTarget = ReadImmAddr(ctx, ref immPc, adl);
                var target = adl ? rawTarget : ((entryPc24 & 0xFF0000) | (rawTarget & 0xFFFF));
                condExit = true;
                if (pendingCount == 0 && target > nextBasePc && (target - entryPc24) <= 400
                    && CanInlineForwardTo(nextBasePc, target, entryPc24, adl, ctx, MaxBlockInstructions - count - 2, out var maxGoal))
                {
                    pendingTargets[pendingCount++] = target;
                    maxPendingTarget = maxGoal;
                    isControlBoundary[count] = true;
                }
                else if (pendingCount > 0 && target > nextBasePc && target <= maxPendingTarget && pendingCount < 16)
                {
                    var exists = false;
                    for (var pi = 0; pi < pendingCount; pi++) if (pendingTargets[pi] == target) { exists = true; break; }
                    if (!exists) pendingTargets[pendingCount++] = target;
                    isControlBoundary[count] = true;
                }
                else
                {
                    if (pendingCount == 0)
                        for (var k = 0; k <= count; k++)
                            if (!inOpenForward[k] && instrPcs[k] == target) { loopHeaderPc = target; break; }
                    stop = true;
                }
                pc = nextBasePc;
                if (pc > maxEndPc) maxEndPc = pc;
                count++;
                continue;
            }
            if (op == 0x10)
            {
                rm |= RegBC; wm |= RegBC;
                var off = (sbyte)ctx.ReadByte(AdvancePc(pc, 1, adl));
                var target = BranchTargetRel(nextBasePc, off, adl);
                condExit = true;
                if (pendingCount == 0)
                    for (var k = 0; k <= count; k++)
                        if (!inOpenForward[k] && instrPcs[k] == target) { loopHeaderPc = target; break; }
                stop = true;
                pc = nextBasePc;
                if (pc > maxEndPc) maxEndPc = pc;
                count++;
                continue;
            }
            if (op is 0xE9 or 0xC9)
            {
                if (op == 0xE9) rm |= RegHL; else { rm |= RegSP; wm |= RegSP; }
                stop = true;
            }
            else if ((op & 0xC7) == 0xC0) { rm |= RegF | RegSP; wm |= RegSP; condExit = true; stop = true; }
            else if (op == 0xCD || (op & 0xC7) == 0xC7) { rm |= RegSP; wm |= RegSP; hasDynamicWrite = true; stop = true; }
            else if ((op & 0xC7) == 0xC4) { rm |= RegF | RegSP; wm |= RegSP; hasDynamicWrite = true; condExit = true; stop = true; }
            else if (op == 0xFB) { stop = true; }
            else if (op is >= 0x40 and <= 0x7F)
            {
                var src = op & 7; var dst = (op >> 3) & 7;
                if (dst == 6) { rm |= RegHL | RegMask8(src); hasDynamicWrite = true; }
                else if (src == 6) { rm |= RegHL; wm |= RegMask8(dst); }
                else { rm |= RegMask8(src); wm |= RegMask8(dst); }
            }
            else if (op is 0x06 or 0x0E or 0x16 or 0x1E or 0x26 or 0x2E or 0x3E) wm |= RegMask8((op >> 3) & 7);
            else if (op == 0x36) { rm |= RegHL; hasDynamicWrite = true; }
            else if (op == 0x0A) { rm |= RegBC; wm |= RegA; }
            else if (op == 0x1A) { rm |= RegDE; wm |= RegA; }
            else if (op == 0x02) { rm |= RegBC | RegA; hasDynamicWrite = true; }
            else if (op == 0x12) { rm |= RegDE | RegA; hasDynamicWrite = true; }
            else if (op == 0x3A) wm |= RegA;
            else if (op == 0x32) { rm |= RegA; hasDynamicWrite = true; }
            else if (op == 0x2A) wm |= RegHL;
            else if (op == 0x22) { rm |= RegHL; hasDynamicWrite = true; }
            else if (op is 0x01 or 0x11 or 0x21 or 0x31) wm |= PairMask((op >> 4) & 3);
            else if (op is 0x03 or 0x13 or 0x23 or 0x33 or 0x0B or 0x1B or 0x2B or 0x3B) { var pm = PairMask((op >> 4) & 3); rm |= pm; wm |= pm; }
            else if (op is 0x09 or 0x19 or 0x29 or 0x39) { rm |= RegHL | PairMask((op >> 4) & 3) | RegF; wm |= RegHL | RegF; }
            else if (op is 0xC5 or 0xD5 or 0xE5 or 0xF5)
            {
                var p = (op >> 4) & 3;
                rm |= RegSP | (p == 3 ? (RegA | RegF) : PairMask(p));
                wm |= RegSP;
                hasDynamicWrite = true;
            }
            else if (op is 0xC1 or 0xD1 or 0xE1 or 0xF1)
            {
                var p = (op >> 4) & 3;
                rm |= RegSP;
                wm |= RegSP | (p == 3 ? (RegA | RegF) : PairMask(p));
            }
            else if (op == 0xEB) { rm |= RegDE | RegHL; wm |= RegDE | RegHL; }
            else if (op == 0xD9) { rm |= RegBC | RegDE | RegHL; wm |= RegBC | RegDE | RegHL; }
            else if (op == 0x08) { rm |= RegA | RegF; wm |= RegA | RegF; }
            else if (op == 0xE3) { rm |= RegSP | RegHL; wm |= RegHL; hasDynamicWrite = true; }
            else if (op == 0xF9) { rm |= RegHL; wm |= RegSP; }
            else if (op is 0x34 or 0x35) { rm |= RegHL | RegF; wm |= RegF; hasDynamicWrite = true; }
            else if (op is 0x04 or 0x0C or 0x14 or 0x1C or 0x24 or 0x2C or 0x3C
                or 0x05 or 0x0D or 0x15 or 0x1D or 0x25 or 0x2D or 0x3D)
            {
                var rb = RegMask8((op >> 3) & 7);
                rm |= rb | RegF; wm |= rb | RegF;
            }
            else if (op is >= 0x80 and <= 0xBF)
            {
                var alu = (op >> 3) & 7;
                rm |= RegA | RegMask8(op & 7) | (alu is 1 or 3 ? RegF : 0);
                wm |= (alu == 7 ? 0 : RegA) | RegF;
            }
            else if (op is 0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xEE or 0xF6 or 0xFE)
            {
                var alu = (op >> 3) & 7;
                rm |= RegA | (alu is 1 or 3 ? RegF : 0);
                wm |= (alu == 7 ? 0 : RegA) | RegF;
            }
            else if (op is 0x07 or 0x0F or 0x17 or 0x1F or 0x2F or 0x27)
            {
                rm |= RegA | RegF; wm |= RegA | RegF;
            }
            else if (op is 0x37 or 0x3F)
            {
                hasScfOrCcf = true;
                rm |= RegA | RegF; wm |= RegF;
            }

            pc = nextBasePc;
            if (pc > maxEndPc) maxEndPc = pc;
            count++;
        }

        if (count == 0) return null;

        var startPage24 = (entryPc24 >> 8) & 0xFFFF;
        var endPage24 = maxEndPc > entryPc24 ? (((maxEndPc - 1) >> 8) & 0xFFFF) : startPage24;
        var spanPages = Math.Max(1, endPage24 - startPage24 + 1);
        var pageVersions = new uint[spanPages];
        for (var i = 0; i < spanPages; i++)
            pageVersions[i] = cache.GetPageVersion(startPage24 + i);

        return CompileDynamicMethod(entryPc24, adl, startPage24, endPage24, pageVersions, rm, wm, condExit, hasDynamicWrite, hasScfOrCcf, loopHeaderPc, ctx);
    }

    private static bool CanInlineForwardTo(int startPc, int targetPc, int entryPc, bool adl, Ez80TurboContext ctx, int budget, out int maxGoalPc)
    {
        maxGoalPc = targetPc;
        if (targetPc <= startPc || (targetPc - startPc) > 160 || (targetPc - entryPc) > 400) return false;
        var goalPc = targetPc;
        Span<int> seen = stackalloc int[16];
        var seenCount = 0;
        seen[seenCount++] = targetPc;
        var p = startPc;
        var steps = 0;
        while (p < goalPc && steps < budget)
        {
            if (p < entryPc || (p - entryPc) > 400) return false;
            var op = ctx.ReadByte(p);
            int len;
            if (op is 0x40 or 0x49 or 0x52 or 0x5B or 0x76 or 0xDB or 0xD3 or 0xE9 or 0x10 or 0xCD or 0xC9 or 0xFB
                || (op & 0xC7) == 0xC4 || (op & 0xC7) == 0xC0 || (op & 0xC7) == 0xC7)
                return false;
            if (op == 0xCB) len = 2;
            else if (op == 0xED)
            {
                var ed = ctx.ReadByte(AdvancePc(p, 1, adl));
                if (!IsCompiledEdOp(ed) || ed is 0xA0 or 0xA8 or 0xB0 or 0xB8 or 0xA1 or 0xA9 or 0xB1 or 0xB9)
                    return false;
                if (ed is 0x02 or 0x12 or 0x22 or 0x32 or 0x54 or 0x03 or 0x13 or 0x23 or 0x33 or 0x55 or 0x65 or 0x66 or 0x64) len = 3;
                else if ((ed & 0xC7) == 0x43) len = adl ? 5 : 4;
                else len = 2;
            }
            else if (op is 0xDD or 0xFD)
            {
                var op2 = ctx.ReadByte(AdvancePc(p, 1, adl));
                if (!IsCompiledIndexOp2(op2) || op2 == 0xE9) return false;
                if (op2 is 0x21 or 0x22 or 0x2A) len = adl ? 5 : 4;
                else if (op2 is 0x36 or 0xCB) len = 4;
                else if (op2 is 0x07 or 0x17 or 0x27 or 0x37 or 0x31 or 0x0F or 0x1F or 0x2F or 0x3F or 0x3E or 0x34 or 0x35) len = 3;
                else if ((op2 is >= 0x40 and <= 0x7F && ((op2 & 7) == 6 || ((op2 >> 3) & 7) == 6))
                    || (op2 is >= 0x80 and <= 0xBF && (op2 & 7) == 6)) len = 3;
                else if (op2 is 0x06 or 0x0E or 0x16 or 0x1E or 0x26 or 0x2E or 0x3E or 0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xEE or 0xF6 or 0xFE) len = 3;
                else len = 2;
            }
            else if (op is 0x20 or 0x28 or 0x30 or 0x38)
            {
                var off = (sbyte)ctx.ReadByte(AdvancePc(p, 1, adl));
                var nextP = AdvancePc(p, 2, adl);
                var subTarget = BranchTargetRel(nextP, off, adl);
                if (off <= 0 || subTarget <= nextP || (subTarget - startPc) > 160 || (subTarget - entryPc) > 400) return false;
                var found = false;
                for (var i = 0; i < seenCount; i++) if (seen[i] == subTarget) { found = true; break; }
                if (!found) { if (seenCount >= seen.Length) return false; seen[seenCount++] = subTarget; }
                if (subTarget > goalPc) goalPc = subTarget;
                len = 2;
            }
            else if ((op & 0xC7) == 0xC2)
            {
                var immP = AdvancePc(p, 1, adl);
                var raw = ReadImmAddr(ctx, ref immP, adl);
                var nextP = AdvancePc(p, adl ? 4 : 3, adl);
                var subTarget = adl ? raw : ((entryPc & 0xFF0000) | (raw & 0xFFFF));
                if (subTarget <= nextP || (subTarget - startPc) > 160 || (subTarget - entryPc) > 400) return false;
                var found = false;
                for (var i = 0; i < seenCount; i++) if (seen[i] == subTarget) { found = true; break; }
                if (!found) { if (seenCount >= seen.Length) return false; seen[seenCount++] = subTarget; }
                if (subTarget > goalPc) goalPc = subTarget;
                len = adl ? 4 : 3;
            }
            else if (op == 0x18)
            {
                var off = (sbyte)ctx.ReadByte(AdvancePc(p, 1, adl));
                var nextP = AdvancePc(p, 2, adl);
                var joinP = BranchTargetRel(nextP, off, adl);
                if (off <= 0 || joinP <= nextP || (joinP - startPc) > 160 || (joinP - entryPc) > 400) return false;
                var hasNext = false;
                for (var i = 0; i < seenCount; i++) if (seen[i] == nextP) { hasNext = true; break; }
                if (!hasNext) return false;
                var found = false;
                for (var i = 0; i < seenCount; i++) if (seen[i] == joinP) { found = true; break; }
                if (!found) { if (seenCount >= seen.Length) return false; seen[seenCount++] = joinP; }
                if (joinP > goalPc) goalPc = joinP;
                len = 2;
            }
            else if (op == 0xC3)
            {
                var immP = AdvancePc(p, 1, adl);
                var raw = ReadImmAddr(ctx, ref immP, adl);
                var nextP = AdvancePc(p, adl ? 4 : 3, adl);
                var joinP = adl ? raw : ((entryPc & 0xFF0000) | (raw & 0xFFFF));
                if (joinP <= nextP || (joinP - startPc) > 160 || (joinP - entryPc) > 400) return false;
                var hasNext = false;
                for (var i = 0; i < seenCount; i++) if (seen[i] == nextP) { hasNext = true; break; }
                if (!hasNext) return false;
                var found = false;
                for (var i = 0; i < seenCount; i++) if (seen[i] == joinP) { found = true; break; }
                if (!found) { if (seenCount >= seen.Length) return false; seen[seenCount++] = joinP; }
                if (joinP > goalPc) goalPc = joinP;
                len = adl ? 4 : 3;
            }
            else if (op is 0x06 or 0x0E or 0x16 or 0x1E or 0x26 or 0x2E or 0x3E or 0x36
                or 0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xEE or 0xF6 or 0xFE) len = 2;
            else if (op is 0x01 or 0x11 or 0x21 or 0x31 or 0x22 or 0x2A or 0x32 or 0x3A) len = adl ? 4 : 3;
            else len = 1;

            var np = AdvancePc(p, len, adl);
            if (np < p) return false;
            p = np;
            steps++;
        }
        maxGoalPc = goalPc;
        return p == goalPc && steps > 0;
    }

    private Ez80TurboBlock CompileDynamicMethod(int entryPc24, bool adl, int startPage24, int endPage24, uint[] pageVersions,
        int readMask, int writeMask, bool hasConditionalExit, bool hasDynamicWrite, bool hasScfOrCcf, int loopHeaderPc, Ez80TurboContext ctx)
    {
        var dm = new DynamicMethod($"EZTB_{entryPc24:X6}_{(adl ? 1 : 0)}_{pageVersions[0]}", typeof(Ez80TurboBlock),
            [typeof(Ez80TurboContext), typeof(Ez80TurboBlock)], typeof(Ez80TurboCompiler).Module, skipVisibility: true)
        {
            InitLocals = false
        };
        var il = dm.GetILGenerator();

        var activeMask = readMask | writeMask;
        var loadMask = (hasConditionalExit || hasDynamicWrite) ? activeMask : readMask;
        var saveMask = writeMask;

        LocalBuilder? localA = (activeMask & RegA) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localF = (activeMask & RegF) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localBC = (activeMask & RegBC) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localDE = (activeMask & RegDE) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localHL = (activeMask & RegHL) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localIX = (activeMask & RegIX) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localIY = (activeMask & RegIY) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localSP = (activeMask & RegSP) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localMbase = (!adl && (activeMask & RegMbase) != 0) ? il.DeclareLocal(typeof(int)) : null;

        var localQ = il.DeclareLocal(typeof(int));
        var localTStates = il.DeclareLocal(typeof(long));
        var localInstrs = il.DeclareLocal(typeof(int));
        var localM1 = il.DeclareLocal(typeof(int));
        var localDynPc = il.DeclareLocal(typeof(int));
        var localTmp = il.DeclareLocal(typeof(int));

        if ((loadMask & RegA) != 0) EmitLoadField(il, CtxAField, localA!);
        if ((loadMask & RegF) != 0) EmitLoadField(il, CtxFField, localF!);
        if ((loadMask & RegBC) != 0) EmitLoadField(il, CtxBcField, localBC!);
        if ((loadMask & RegDE) != 0) EmitLoadField(il, CtxDeField, localDE!);
        if ((loadMask & RegHL) != 0) EmitLoadField(il, CtxHlField, localHL!);
        if ((loadMask & RegIX) != 0) EmitLoadField(il, CtxIxField, localIX!);
        if ((loadMask & RegIY) != 0) EmitLoadField(il, CtxIyField, localIY!);
        if ((loadMask & RegSP) != 0) EmitLoadField(il, adl ? CtxSplField : CtxSpsField, localSP!);
        if (localMbase is not null) EmitLoadField(il, CtxMbaseField, localMbase);
        EmitLoadField(il, CtxQField, localQ);
        EmitLoadField(il, CtxTStatesField, localTStates);
        EmitLoadField(il, CtxInstructionsRanField, localInstrs);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, localM1);

        var loopTopLabel = il.DefineLabel();
        il.MarkLabel(loopTopLabel);
        var loopHeaderLabel = loopHeaderPc == entryPc24 ? loopTopLabel : il.DefineLabel();
        var loopHeaderMarked = loopHeaderPc == entryPc24;
        var preLoopMaxCycles = 0;

        var pc = entryPc24;
        var cycles = 0;
        var instrCount = 0;
        var m1Count = 0;
        var forwardHops = 0;
        var accumulatedMaxCycles = 0;
        var totalInstrsEmitted = 0;
        var terminal = false;
        var isDynamicPc = false;
        var hasRepeatLoop = false;
        var hasBranch = false;
        var branchExtra = 0;
        var isCallBranch = false;
        var isRetBranch = false;
        var branchTakenLabel = il.DefineLabel();
        var fallthroughPc = entryPc24;
        var branchTargetPc = 0;
        var stepBudget = 0;

        Span<int> pendingTargets = stackalloc int[16];
        var pendingLabels = new Label[16];
        var pendingCount = 0;
        var maxPendingTarget = 0;
        List<(Label Label, int Cycles, int Instrs, int M1, int NextPc)>? smcExits = null;

        Label GetOrAddPendingLabel(Span<int> targets, Label[] labels, ref int pCount, int target)
        {
            for (var i = 0; i < pCount; i++)
                if (targets[i] == target) return labels[i];
            var lbl = il.DefineLabel();
            targets[pCount] = target;
            labels[pCount] = lbl;
            pCount++;
            return lbl;
        }

        void FlushCounters()
        {
            if (cycles != 0)
            {
                il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cycles); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
                accumulatedMaxCycles += cycles;
                cycles = 0;
            }
            if (instrCount != 0)
            {
                il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, instrCount); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs);
                instrCount = 0;
            }
            if (m1Count != 0)
            {
                il.Emit(OpCodes.Ldloc, localM1); il.Emit(OpCodes.Ldc_I4, m1Count); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localM1);
                m1Count = 0;
            }
        }

        void EmitCheckSmc(int nextPc24)
        {
            var smcLbl = il.DefineLabel();
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldfld, BlockEpochField);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, CtxCacheField);
            il.Emit(OpCodes.Ldfld, CacheEpochField);
            il.Emit(OpCodes.Bne_Un, smcLbl);
            (smcExits ??= []).Add((smcLbl, cycles, instrCount, m1Count, nextPc24));
        }

        while (!terminal && stepBudget < MaxBlockInstructions)
        {
            if (stepBudget > 0 && pendingCount == 0 && (pc < entryPc24 || (pc - entryPc24) > 480))
                break;

            var instrPc = pc;
            for (var pi = 0; pi < pendingCount; pi++)
            {
                if (pendingTargets[pi] == instrPc)
                {
                    FlushCounters();
                    il.MarkLabel(pendingLabels[pi]);
                    pendingCount--;
                    pendingTargets[pi] = pendingTargets[pendingCount];
                    pendingLabels[pi] = pendingLabels[pendingCount];
                    if (pendingCount == 0) maxPendingTarget = 0;
                    break;
                }
            }

            if (!loopHeaderMarked && loopHeaderPc >= 0 && instrPc == loopHeaderPc)
            {
                FlushCounters();
                preLoopMaxCycles = accumulatedMaxCycles;
                accumulatedMaxCycles = 0;
                il.MarkLabel(loopHeaderLabel);
                loopHeaderMarked = true;
            }

            var op = ctx.ReadByte(pc);
            if (op is 0x40 or 0x49 or 0x52 or 0x5B or 0x76 or 0xDB or 0xD3)
                break;

            if (op == 0xCB)
            {
                var nextPc = AdvancePc(pc, 2, adl);
                if (nextPc < pc) break;
                var cb = ctx.ReadByte(AdvancePc(pc, 1, adl));
                pc = nextPc;
                instrCount++; totalInstrsEmitted++; stepBudget++; m1Count += 2;
                cycles += EmitCb(il, cb, adl, localA!, localBC!, localDE!, localHL!, localMbase, localF!, localQ, localTmp, out var wroteMem);
                if (wroteMem) EmitCheckSmc(pc);
                continue;
            }

            if (op == 0xED)
            {
                var ed = ctx.ReadByte(AdvancePc(pc, 1, adl));
                if (!IsCompiledEdOp(ed)) break;

                if (ed is 0xA0 or 0xA8 or 0xB0 or 0xB8 or 0xA1 or 0xA9 or 0xB1 or 0xB9)
                {
                    if (stepBudget > 0) break;
                    var nextPc = AdvancePc(pc, 2, adl);
                    if (nextPc < pc) break;
                    pc = nextPc;
                    hasRepeatLoop = true;
                    var isComp = (ed & 1) != 0;
                    var isDec = (ed & 8) != 0;
                    var isRep = (ed & 16) != 0;
                    EmitSaveMaskedLocals(il, activeMask, adl, localA, localF, localQ, localBC, localDE, localHL, localIX, localIY, localSP, localMbase);
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Stfld, CtxTStatesField);
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4, instrPc);
                    il.Emit(OpCodes.Ldc_I4, pc);
                    il.Emit(isDec ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                    il.Emit(isRep ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Call, isComp ? HelperFastBlockCompare : HelperFastBlockTransfer);
                    il.Emit(OpCodes.Stloc, localDynPc);
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localDynPc); il.Emit(OpCodes.Stfld, CtxPcField);
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Call, CtxLookupNextBlock);
                    il.Emit(OpCodes.Ret);
                    // Emit dummy unreachable block tail bypassed above; return template cleanly
                    isDynamicPc = true; terminal = true;
                    break;
                }

                var edAdv = 2;
                if (ed is 0x02 or 0x12 or 0x22 or 0x32 or 0x54 or 0x03 or 0x13 or 0x23 or 0x33 or 0x55 or 0x65 or 0x66 or 0x64) edAdv = 3;
                else if ((ed & 0xC7) == 0x43) edAdv = adl ? 5 : 4;
                if (AdvancePc(pc, edAdv, adl) < pc) break;

                pc = AdvancePc(pc, 2, adl);
                instrCount++; totalInstrsEmitted++; stepBudget++; m1Count += 2;
                cycles += EmitEd(il, ed, ref pc, adl, ctx, localA!, localF!, localQ, localBC!, localDE!, localHL!, localIX!, localIY!, localSP!, localMbase, localTmp, out var wroteMem);
                if (wroteMem) EmitCheckSmc(pc);
                continue;
            }

            if (op is 0xDD or 0xFD)
            {
                var isIx = op == 0xDD;
                var op2 = ctx.ReadByte(AdvancePc(pc, 1, adl));
                if (!IsCompiledIndexOp2(op2)) break;

                var idxLen = (op2 is 0x21 or 0x22 or 0x2A) ? (adl ? 5 : 4)
                    : (op2 is 0x36 or 0xCB) ? 4
                    : (op2 is 0x07 or 0x17 or 0x27 or 0x37 or 0x31 or 0x0F or 0x1F or 0x2F or 0x3F or 0x3E or 0x34 or 0x35
                        or 0x06 or 0x0E or 0x16 or 0x1E or 0x26 or 0x2E or 0x3E or 0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xEE or 0xF6 or 0xFE) ? 3
                    : ((op2 is >= 0x40 and <= 0x7F && ((op2 & 7) == 6 || ((op2 >> 3) & 7) == 6))
                        || (op2 is >= 0x80 and <= 0xBF && (op2 & 7) == 6)) ? 3 : 2;
                if (AdvancePc(pc, idxLen, adl) < pc) break;

                pc = AdvancePc(pc, 2, adl);
                instrCount++; totalInstrsEmitted++; stepBudget++; m1Count += 2;
                cycles += EmitIndex(il, isIx, op2, ref pc, adl, ctx, localA!, localF!, localQ, localBC!, localDE!, localHL!, localIX!, localIY!, localSP!, localMbase, localTmp, ref terminal, ref isDynamicPc, localDynPc, out var wroteMem);
                if (wroteMem) EmitCheckSmc(pc);
                continue;
            }

            // Base opcodes
            var baseLen = 1;
            if (op is 0x06 or 0x0E or 0x10 or 0x16 or 0x18 or 0x1E or 0x20 or 0x26 or 0x28 or 0x2E or 0x30 or 0x36 or 0x38 or 0x3E
                or 0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xEE or 0xF6 or 0xFE)
                baseLen = 2;
            else if (op is 0x01 or 0x11 or 0x21 or 0x31 or 0x22 or 0x2A or 0x32 or 0x3A or 0xC3 or 0xCD
                || (op & 0xC7) == 0xC2 || (op & 0xC7) == 0xC4)
                baseLen = adl ? 4 : 3;
            if (AdvancePc(pc, baseLen, adl) < pc) break;

            pc = AdvancePc(pc, 1, adl);
            instrCount++; totalInstrsEmitted++; stepBudget++; m1Count++;

            if (op == 0xC3) // JP Mmn
            {
                var raw = ReadImmAddr(ctx, ref pc, adl);
                var target = adl ? raw : ((entryPc24 & 0xFF0000) | (raw & 0xFFFF));
                cycles += adl ? 5 : 4;
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, localQ);
                if (pendingCount == 0 && target >= pc && (target - entryPc24) <= 480 && forwardHops < 2)
                {
                    pc = target;
                    forwardHops++;
                    continue;
                }
                fallthroughPc = target; terminal = true; break;
            }
            if (op == 0x18) // JR e
            {
                var off = (sbyte)ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
                var target = BranchTargetRel(pc, off, adl);
                cycles += 3;
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, localQ);
                if (pendingCount == 0 && off >= 0 && target >= pc && (target - entryPc24) <= 480 && forwardHops < 2)
                {
                    pc = target;
                    forwardHops++;
                    continue;
                }
                fallthroughPc = target; terminal = true; break;
            }
            if (op == 0xE9) // JP (HL)
            {
                cycles += 3;
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, localQ);
                EmitExpandPair(il, localHL!, adl, localMbase);
                il.Emit(OpCodes.Stloc, localDynPc);
                isDynamicPc = true; terminal = true; break;
            }
            if (op is 0x20 or 0x28 or 0x30 or 0x38) // JR cc, e
            {
                var cc = (op >> 3) & 3;
                var off = (sbyte)ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
                var target = BranchTargetRel(pc, off, adl);
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, localQ);
                var canForward = false;
                if (pendingCount > 0 && off > 0 && target > pc && target <= maxPendingTarget && pendingCount < 16)
                    canForward = true;
                else if (pendingCount == 0 && off > 0 && CanInlineForwardTo(pc, target, entryPc24, adl, ctx, MaxBlockInstructions - stepBudget, out var maxGoal))
                { maxPendingTarget = maxGoal; canForward = true; }
                if (canForward)
                {
                    cycles += 2;
                    FlushCounters();
                    accumulatedMaxCycles += 1;
                    var tgtLbl = GetOrAddPendingLabel(pendingTargets, pendingLabels, ref pendingCount, target);
                    var notTaken = il.DefineLabel();
                    EmitBranchCondition(il, cc ^ 1, localF!, notTaken);
                    il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
                    il.Emit(OpCodes.Br, tgtLbl);
                    il.MarkLabel(notTaken);
                    continue;
                }
                branchTargetPc = target; fallthroughPc = pc;
                hasBranch = true; branchExtra = 1; terminal = true; cycles += 2;
                EmitBranchCondition(il, cc, localF!, branchTakenLabel);
                break;
            }
            if ((op & 0xC7) == 0xC2) // JP cc, Mmn
            {
                var cc = (op >> 3) & 7;
                var raw = ReadImmAddr(ctx, ref pc, adl);
                var target = adl ? raw : ((entryPc24 & 0xFF0000) | (raw & 0xFFFF));
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, localQ);
                var canForward = false;
                if (pendingCount > 0 && target > pc && target <= maxPendingTarget && pendingCount < 16)
                    canForward = true;
                else if (pendingCount == 0 && CanInlineForwardTo(pc, target, entryPc24, adl, ctx, MaxBlockInstructions - stepBudget, out var maxGoal))
                { maxPendingTarget = maxGoal; canForward = true; }
                if (canForward)
                {
                    cycles += adl ? 5 : 4;
                    FlushCounters();
                    var tgtLbl = GetOrAddPendingLabel(pendingTargets, pendingLabels, ref pendingCount, target);
                    EmitBranchCondition(il, cc, localF!, tgtLbl);
                    continue;
                }
                branchTargetPc = target; fallthroughPc = pc;
                hasBranch = true; branchExtra = 0; terminal = true; cycles += adl ? 5 : 4;
                EmitBranchCondition(il, cc, localF!, branchTakenLabel);
                break;
            }
            if (op == 0x10) // DJNZ e
            {
                var off = (sbyte)ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
                branchTargetPc = BranchTargetRel(pc, off, adl);
                fallthroughPc = pc;
                hasBranch = true; branchExtra = 1; terminal = true; cycles += 3;
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, localQ);
                EmitGetHighByte(il, localBC!);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Sub);
                il.Emit(OpCodes.Ldc_I4, 0xFF);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Stloc, localTmp);
                EmitSetHighByte(il, localBC!, localTmp);
                il.Emit(OpCodes.Ldloc, localTmp);
                il.Emit(OpCodes.Brtrue, branchTakenLabel);
                break;
            }
            if (op == 0xCD) // CALL Mmn
            {
                var raw = ReadImmAddr(ctx, ref pc, adl);
                var target = adl ? raw : ((entryPc24 & 0xFF0000) | (raw & 0xFFFF));
                cycles += adl ? 7 : 6;
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, localQ);
                EmitCtxPushConst(il, adl ? pc : (pc & 0xFFFF), adl, localSP!, localMbase);
                EmitCheckSmc(target);
                fallthroughPc = target; terminal = true; break;
            }
            if ((op & 0xC7) == 0xC4) // CALL cc, Mmn
            {
                var cc = (op >> 3) & 7;
                var raw = ReadImmAddr(ctx, ref pc, adl);
                branchTargetPc = adl ? raw : ((entryPc24 & 0xFF0000) | (raw & 0xFFFF));
                fallthroughPc = pc;
                hasBranch = true; branchExtra = 2; isCallBranch = true; terminal = true; cycles += adl ? 5 : 4;
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, localQ);
                EmitBranchCondition(il, cc, localF!, branchTakenLabel);
                break;
            }
            if (op == 0xC9) // RET
            {
                cycles += adl ? 5 : 4;
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, localQ);
                EmitCtxPopToPc(il, adl, localSP!, localMbase);
                il.Emit(OpCodes.Stloc, localDynPc);
                isDynamicPc = true; terminal = true; break;
            }
            if ((op & 0xC7) == 0xC0) // RET cc
            {
                var cc = (op >> 3) & 7;
                fallthroughPc = pc;
                hasBranch = true; branchExtra = adl ? 3 : 2; isRetBranch = true; terminal = true; cycles += 2;
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, localQ);
                EmitBranchCondition(il, cc, localF!, branchTakenLabel);
                break;
            }
            if ((op & 0xC7) == 0xC7) // RST p
            {
                var vec = op & 0x38;
                var target = adl ? vec : ((entryPc24 & 0xFF0000) | vec);
                cycles += adl ? 6 : 5;
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, localQ);
                EmitCtxPushConst(il, adl ? pc : (pc & 0xFFFF), adl, localSP!, localMbase);
                EmitCheckSmc(target);
                fallthroughPc = target; terminal = true; break;
            }
            if (op == 0xFB) // EI
            {
                cycles += 1;
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, localQ);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Stfld, CtxIFF1Field);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Stfld, CtxIFF2Field);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Stfld, CtxEiDelayField);
                fallthroughPc = pc; terminal = true; break;
            }
            if (op == 0xF3) // DI
            {
                cycles += 1;
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, localQ);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stfld, CtxIFF1Field);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stfld, CtxIFF2Field);
                continue;
            }

            cycles += EmitBase(il, op, ref pc, adl, ctx, localA!, localF!, localQ, localBC!, localDE!, localHL!, localSP!, localMbase, localTmp, out var baseWroteMem);
            if (baseWroteMem) EmitCheckSmc(pc);
        }

        if (hasRepeatLoop)
        {
            // FastBlockTransfer/Compare already returned directly above, just finish valid IL method body.
            return new Ez80TurboBlock
            {
                EntryPc24 = entryPc24,
                Adl = adl,
                StartPage24 = startPage24,
                EndPage24 = endPage24,
                PageVersions = pageVersions,
                MaxCycles = 16,
                IsDynamicPc = true,
                FallthroughPc24 = entryPc24,
                FallthroughAdl = adl,
                Runner = (Ez80TurboBlockRunner)dm.CreateDelegate(typeof(Ez80TurboBlockRunner))
            };
        }

        if (!terminal) fallthroughPc = pc;
        for (var pi = 0; pi < pendingCount; pi++)
        {
            if (pendingTargets[pi] == pc)
            {
                FlushCounters();
                il.MarkLabel(pendingLabels[pi]);
            }
        }

        var tailCycles = cycles;
        var tailInstrCount = instrCount;
        var tailM1Count = m1Count;
        var loopMaxCycles = accumulatedMaxCycles + tailCycles + (hasBranch && branchExtra > 0 ? branchExtra : 0);
        var maxBlockCycles = preLoopMaxCycles + loopMaxCycles;

        FlushCounters();

        if (!isDynamicPc && loopHeaderMarked && fallthroughPc == loopHeaderPc && totalInstrsEmitted > 0)
        {
            var selfExit = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, localInstrs);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxMaxInstructionsField);
            il.Emit(OpCodes.Bge, selfExit);
            il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, Math.Max(1, loopMaxCycles)); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxTStatesLimitField);
            il.Emit(OpCodes.Blt, loopHeaderLabel);

            il.MarkLabel(selfExit);
            EmitExitBlock(il, saveMask, adl, localA, localF, localQ, localBC, localDE, localHL, localIX, localIY, localSP, localMbase, localTStates, localInstrs, localM1, fallthroughPc, null);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ret);
        }
        else
        {
            EmitExitBlock(il, saveMask, adl, localA, localF, localQ, localBC, localDE, localHL, localIX, localIY, localSP, localMbase, localTStates, localInstrs, localM1, fallthroughPc, isDynamicPc ? localDynPc : null);
            if (isDynamicPc)
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, CtxLookupNextBlock);
                il.Emit(OpCodes.Ret);
            }
            else
            {
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldfld, BlockNextField);
                il.Emit(OpCodes.Ret);
            }
        }

        if (hasBranch)
        {
            il.MarkLabel(branchTakenLabel);
            if (isCallBranch)
                EmitCtxPushConst(il, adl ? fallthroughPc : (fallthroughPc & 0xFFFF), adl, localSP!, localMbase);
            else if (isRetBranch)
            {
                EmitCtxPopToPc(il, adl, localSP!, localMbase);
                il.Emit(OpCodes.Stloc, localDynPc);
            }

            il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, tailCycles + branchExtra); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
            il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, tailInstrCount); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs);
            il.Emit(OpCodes.Ldloc, localM1); il.Emit(OpCodes.Ldc_I4, tailM1Count); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localM1);

            if (isCallBranch)
                EmitCheckSmc(branchTargetPc);

            if (!isCallBranch && !isRetBranch && loopHeaderMarked && branchTargetPc == loopHeaderPc && totalInstrsEmitted > 0)
            {
                var bSelfExit = il.DefineLabel();
                il.Emit(OpCodes.Ldloc, localInstrs);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxMaxInstructionsField);
                il.Emit(OpCodes.Bge, bSelfExit);
                il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, Math.Max(1, loopMaxCycles)); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxTStatesLimitField);
                il.Emit(OpCodes.Blt, loopHeaderLabel);

                il.MarkLabel(bSelfExit);
                EmitExitBlock(il, saveMask, adl, localA, localF, localQ, localBC, localDE, localHL, localIX, localIY, localSP, localMbase, localTStates, localInstrs, localM1, branchTargetPc, null);
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Ret);
            }
            else
            {
                EmitExitBlock(il, saveMask, adl, localA, localF, localQ, localBC, localDE, localHL, localIX, localIY, localSP, localMbase, localTStates, localInstrs, localM1, branchTargetPc, isRetBranch ? localDynPc : null);
                if (isRetBranch)
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Call, CtxLookupNextBlock);
                    il.Emit(OpCodes.Ret);
                }
                else
                {
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldfld, BlockBranchField);
                    il.Emit(OpCodes.Ret);
                }
            }
        }

        if (smcExits is not null)
        {
            var smcCommit = il.DefineLabel();
            foreach (var (lbl, cyc, ins, m1, npc) in smcExits)
            {
                il.MarkLabel(lbl);
                if (cyc != 0) { il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cyc); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates); }
                if (ins != 0) { il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, ins); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs); }
                if (m1 != 0) { il.Emit(OpCodes.Ldloc, localM1); il.Emit(OpCodes.Ldc_I4, m1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localM1); }
                il.Emit(OpCodes.Ldc_I4, npc); il.Emit(OpCodes.Stloc, localDynPc);
                il.Emit(OpCodes.Br, smcCommit);
            }
            il.MarkLabel(smcCommit);
            EmitExitBlock(il, saveMask, adl, localA, localF, localQ, localBC, localDE, localHL, localIX, localIY, localSP, localMbase, localTStates, localInstrs, localM1, 0, localDynPc);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ret);
        }

        return new Ez80TurboBlock
        {
            EntryPc24 = entryPc24,
            Adl = adl,
            StartPage24 = startPage24,
            EndPage24 = endPage24,
            PageVersions = pageVersions,
            MaxCycles = Math.Max(16, maxBlockCycles),
            IsDynamicPc = isDynamicPc,
            FallthroughPc24 = fallthroughPc,
            FallthroughAdl = adl,
            HasBranchTarget = hasBranch && !isRetBranch,
            BranchTargetPc24 = branchTargetPc,
            BranchTargetAdl = adl,
            Runner = (Ez80TurboBlockRunner)dm.CreateDelegate(typeof(Ez80TurboBlockRunner))
        };
    }

    private static void EmitExitBlock(ILGenerator il, int saveMask, bool adl,
        LocalBuilder? a, LocalBuilder? f, LocalBuilder q, LocalBuilder? bc, LocalBuilder? de, LocalBuilder? hl,
        LocalBuilder? ix, LocalBuilder? iy, LocalBuilder? sp, LocalBuilder? mbase,
        LocalBuilder tstates, LocalBuilder instrs, LocalBuilder m1, int constPc24, LocalBuilder? dynPc)
    {
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, tstates); il.Emit(OpCodes.Stfld, CtxTStatesField);
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, instrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
        // R = (R & 0x80) | ((R + localM1) & 0x7F)
        var oldR = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxRField); il.Emit(OpCodes.Stloc, oldR);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, oldR); il.Emit(OpCodes.Ldc_I4, 0x80); il.Emit(OpCodes.And);
        il.Emit(OpCodes.Ldloc, oldR); il.Emit(OpCodes.Ldloc, m1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldc_I4, 0x7F); il.Emit(OpCodes.And);
        il.Emit(OpCodes.Or); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stfld, CtxRField);

        EmitSaveMaskedLocals(il, saveMask, adl, a, f, q, bc, de, hl, ix, iy, sp, mbase);
        il.Emit(OpCodes.Ldarg_0);
        if (dynPc is not null) il.Emit(OpCodes.Ldloc, dynPc);
        else il.Emit(OpCodes.Ldc_I4, constPc24);
        il.Emit(OpCodes.Stfld, CtxPcField);
    }

    private static void EmitSaveMaskedLocals(ILGenerator il, int mask, bool adl,
        LocalBuilder? a, LocalBuilder? f, LocalBuilder q, LocalBuilder? bc, LocalBuilder? de, LocalBuilder? hl,
        LocalBuilder? ix, LocalBuilder? iy, LocalBuilder? sp, LocalBuilder? mbase)
    {
        if ((mask & RegA) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, a!); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stfld, CtxAField); }
        if ((mask & RegF) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, f!); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stfld, CtxFField); }
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, q); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stfld, CtxQField);
        if ((mask & RegBC) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, bc!); il.Emit(OpCodes.Stfld, CtxBcField); }
        if ((mask & RegDE) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, de!); il.Emit(OpCodes.Stfld, CtxDeField); }
        if ((mask & RegHL) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, hl!); il.Emit(OpCodes.Stfld, CtxHlField); }
        if ((mask & RegIX) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, ix!); il.Emit(OpCodes.Stfld, CtxIxField); }
        if ((mask & RegIY) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, iy!); il.Emit(OpCodes.Stfld, CtxIyField); }
        if ((mask & RegSP) != 0)
        {
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, sp!);
            if (adl) il.Emit(OpCodes.Stfld, CtxSplField);
            else { il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stfld, CtxSpsField); }
        }
        if (mbase is not null && (mask & RegMbase) != 0)
        { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, mbase); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stfld, CtxMbaseField); }
    }

    private static void EmitLoadField(ILGenerator il, FieldInfo field, LocalBuilder local)
    {
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Stloc, local);
    }

    // -------------------------------------------------------------------------
    // Register & memory primitives
    // -------------------------------------------------------------------------

    private static void EmitGetHighByte(ILGenerator il, LocalBuilder reg24)
    {
        il.Emit(OpCodes.Ldloc, reg24); il.Emit(OpCodes.Ldc_I4_8); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And);
    }

    private static void EmitGetLowByte(ILGenerator il, LocalBuilder reg24)
    {
        il.Emit(OpCodes.Ldloc, reg24); il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And);
    }

    private static void EmitSetHighByte(ILGenerator il, LocalBuilder reg24, LocalBuilder val)
    {
        il.Emit(OpCodes.Ldloc, reg24); il.Emit(OpCodes.Ldc_I4, 0xFF00FF); il.Emit(OpCodes.And);
        il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And); il.Emit(OpCodes.Ldc_I4_8); il.Emit(OpCodes.Shl);
        il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, reg24);
    }

    private static void EmitSetLowByte(ILGenerator il, LocalBuilder reg24, LocalBuilder val)
    {
        il.Emit(OpCodes.Ldloc, reg24); il.Emit(OpCodes.Ldc_I4, 0xFFFF00); il.Emit(OpCodes.And);
        il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And);
        il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, reg24);
    }

    private static void EmitGetPair(ILGenerator il, LocalBuilder reg24, bool adl)
    {
        il.Emit(OpCodes.Ldloc, reg24);
        il.Emit(OpCodes.Ldc_I4, adl ? 0xFFFFFF : 0xFFFF);
        il.Emit(OpCodes.And);
    }

    private static void EmitSetPairFromStack(ILGenerator il, LocalBuilder reg24, bool adl, LocalBuilder tmp)
    {
        if (adl)
        {
            il.Emit(OpCodes.Ldc_I4, 0xFFFFFF); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, reg24);
        }
        else
        {
            il.Emit(OpCodes.Ldc_I4, 0xFFFF); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, tmp);
            il.Emit(OpCodes.Ldloc, reg24); il.Emit(OpCodes.Ldc_I4, 0xFF0000); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, reg24);
        }
    }

    private static void EmitExpandPair(ILGenerator il, LocalBuilder reg24, bool adl, LocalBuilder? mbase)
    {
        if (adl)
        {
            il.Emit(OpCodes.Ldloc, reg24); il.Emit(OpCodes.Ldc_I4, 0xFFFFFF); il.Emit(OpCodes.And);
        }
        else
        {
            il.Emit(OpCodes.Ldloc, mbase!); il.Emit(OpCodes.Ldc_I4, 16); il.Emit(OpCodes.Shl);
            il.Emit(OpCodes.Ldloc, reg24); il.Emit(OpCodes.Ldc_I4, 0xFFFF); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Or);
        }
    }

    private static void EmitExpandIndexed(ILGenerator il, LocalBuilder idx, sbyte disp, bool adl, LocalBuilder? mbase)
    {
        if (adl)
        {
            il.Emit(OpCodes.Ldloc, idx);
            if (disp != 0) { il.Emit(OpCodes.Ldc_I4, (int)disp); il.Emit(OpCodes.Add); }
            il.Emit(OpCodes.Ldc_I4, 0xFFFFFF); il.Emit(OpCodes.And);
        }
        else
        {
            il.Emit(OpCodes.Ldloc, mbase!); il.Emit(OpCodes.Ldc_I4, 16); il.Emit(OpCodes.Shl);
            il.Emit(OpCodes.Ldloc, idx);
            if (disp != 0) { il.Emit(OpCodes.Ldc_I4, (int)disp); il.Emit(OpCodes.Add); }
            il.Emit(OpCodes.Ldc_I4, 0xFFFF); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Or);
        }
    }

    private static void EmitLoadReg8(ILGenerator il, int code, LocalBuilder a, LocalBuilder bc, LocalBuilder de, LocalBuilder hl, LocalBuilder? idx = null)
    {
        switch (code)
        {
            case 0: EmitGetHighByte(il, bc); break;
            case 1: EmitGetLowByte(il, bc); break;
            case 2: EmitGetHighByte(il, de); break;
            case 3: EmitGetLowByte(il, de); break;
            case 4: EmitGetHighByte(il, idx ?? hl); break;
            case 5: EmitGetLowByte(il, idx ?? hl); break;
            default: il.Emit(OpCodes.Ldloc, a); break;
        }
    }

    private static void EmitStoreReg8(ILGenerator il, int code, LocalBuilder a, LocalBuilder bc, LocalBuilder de, LocalBuilder hl, LocalBuilder tmp, LocalBuilder? idx = null)
    {
        if (code == 7) { il.Emit(OpCodes.Stloc, a); return; }
        il.Emit(OpCodes.Stloc, tmp);
        switch (code)
        {
            case 0: EmitSetHighByte(il, bc, tmp); break;
            case 1: EmitSetLowByte(il, bc, tmp); break;
            case 2: EmitSetHighByte(il, de, tmp); break;
            case 3: EmitSetLowByte(il, de, tmp); break;
            case 4: EmitSetHighByte(il, idx ?? hl, tmp); break;
            case 5: EmitSetLowByte(il, idx ?? hl, tmp); break;
        }
    }

    private static void EmitReadByteAddrOnStack(ILGenerator il, LocalBuilder tmp)
    {
        il.Emit(OpCodes.Stloc, tmp);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, tmp);
        il.Emit(OpCodes.Call, CtxReadByte);
    }

    private static void EmitWriteByteAddrOnStack(ILGenerator il, Action emitVal, LocalBuilder tmp)
    {
        il.Emit(OpCodes.Stloc, tmp);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, tmp);
        emitVal();
        il.Emit(OpCodes.Conv_U1);
        il.Emit(OpCodes.Call, CtxWriteByte);
    }

    private static void EmitCtxPushFromStack(ILGenerator il, bool adl, LocalBuilder sp, LocalBuilder? mbase, LocalBuilder tmp)
    {
        il.Emit(OpCodes.Stloc, tmp);
        if (adl)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, sp);
            il.Emit(OpCodes.Ldc_I4_3);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Ldc_I4, 0xFFFFFF);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Stloc, sp);
            il.Emit(OpCodes.Ldloc, sp);
            il.Emit(OpCodes.Ldloc, tmp);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Call, CtxWriteMulti);
        }
        else
        {
            il.Emit(OpCodes.Ldloc, sp);
            il.Emit(OpCodes.Ldc_I4_2);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Ldc_I4, 0xFFFF);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Stloc, sp);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, mbase!);
            il.Emit(OpCodes.Stfld, CtxMbaseField);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, sp);
            il.Emit(OpCodes.Ldloc, tmp);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, CtxWriteMulti);
        }
    }

    private static void EmitCtxPushConst(ILGenerator il, int val, bool adl, LocalBuilder sp, LocalBuilder? mbase)
    {
        var tmp = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Ldc_I4, val);
        EmitCtxPushFromStack(il, adl, sp, mbase, tmp);
    }

    private static void EmitCtxPopToStack(ILGenerator il, bool adl, LocalBuilder sp, LocalBuilder? mbase)
    {
        if (adl)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, sp);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Call, CtxReadMulti);
            il.Emit(OpCodes.Ldloc, sp);
            il.Emit(OpCodes.Ldc_I4_3);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldc_I4, 0xFFFFFF);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Stloc, sp);
        }
        else
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, mbase!);
            il.Emit(OpCodes.Stfld, CtxMbaseField);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, sp);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, CtxReadMulti);
            il.Emit(OpCodes.Ldloc, sp);
            il.Emit(OpCodes.Ldc_I4_2);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldc_I4, 0xFFFF);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Stloc, sp);
        }
    }

    private static void EmitCtxPopToPc(ILGenerator il, bool adl, LocalBuilder sp, LocalBuilder? mbase)
    {
        EmitCtxPopToStack(il, adl, sp, mbase);
        if (!adl)
        {
            il.Emit(OpCodes.Ldloc, mbase!);
            il.Emit(OpCodes.Ldc_I4, 16);
            il.Emit(OpCodes.Shl);
            il.Emit(OpCodes.Or);
        }
    }

    private static void EmitBranchCondition(ILGenerator il, int cc, LocalBuilder localF, Label takenLabel)
    {
        il.Emit(OpCodes.Ldloc, localF);
        switch (cc)
        {
            case 0: il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Zero); il.Emit(OpCodes.And); il.Emit(OpCodes.Brfalse, takenLabel); break;
            case 1: il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Zero); il.Emit(OpCodes.And); il.Emit(OpCodes.Brtrue, takenLabel); break;
            case 2: il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Carry); il.Emit(OpCodes.And); il.Emit(OpCodes.Brfalse, takenLabel); break;
            case 3: il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Carry); il.Emit(OpCodes.And); il.Emit(OpCodes.Brtrue, takenLabel); break;
            case 4: il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Parity); il.Emit(OpCodes.And); il.Emit(OpCodes.Brfalse, takenLabel); break;
            case 5: il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Parity); il.Emit(OpCodes.And); il.Emit(OpCodes.Brtrue, takenLabel); break;
            case 6: il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Sign); il.Emit(OpCodes.And); il.Emit(OpCodes.Brfalse, takenLabel); break;
            case 7: il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Sign); il.Emit(OpCodes.And); il.Emit(OpCodes.Brtrue, takenLabel); break;
        }
    }

    private static void EmitAluFromStack(ILGenerator il, int aluOp, LocalBuilder a, LocalBuilder f, LocalBuilder q, LocalBuilder tmp)
    {
        il.Emit(OpCodes.Stloc, tmp);
        il.Emit(OpCodes.Ldc_I4, aluOp);
        il.Emit(OpCodes.Ldloc, a);
        il.Emit(OpCodes.Ldloc, tmp);
        il.Emit(OpCodes.Ldloc, f);
        il.Emit(OpCodes.Call, HelperAluOp);
        il.Emit(OpCodes.Stloc, tmp);
        if (aluOp != 7)
        {
            il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Ldc_I4_8); il.Emit(OpCodes.Shr_Un);
            il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
        }
        il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And);
        il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);
    }

    private static void EmitSwapShadow24(ILGenerator il, LocalBuilder reg24, FieldInfo shadowField, LocalBuilder tmp)
    {
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, shadowField); il.Emit(OpCodes.Stloc, tmp);
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, reg24); il.Emit(OpCodes.Stfld, shadowField);
        il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Stloc, reg24);
    }

    // -------------------------------------------------------------------------
    // Instruction emitters
    // -------------------------------------------------------------------------

    private static int EmitBase(ILGenerator il, byte op, ref int pc, bool adl, Ez80TurboContext ctx,
        LocalBuilder a, LocalBuilder f, LocalBuilder q, LocalBuilder bc, LocalBuilder de, LocalBuilder hl,
        LocalBuilder sp, LocalBuilder? mbase, LocalBuilder tmp, out bool wroteMem)
    {
        wroteMem = false;
        if (op == 0x00)
        {
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            return 1;
        }

        // LD r, r' (0x40..0x7F, excluding 0x76)
        if (op is >= 0x40 and <= 0x7F)
        {
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            var dst = (op >> 3) & 7;
            var src = op & 7;
            if (src == 6)
            {
                EmitExpandPair(il, hl, adl, mbase);
                EmitReadByteAddrOnStack(il, tmp);
                EmitStoreReg8(il, dst, a, bc, de, hl, tmp);
                return 2;
            }
            if (dst == 6)
            {
                EmitExpandPair(il, hl, adl, mbase);
                EmitWriteByteAddrOnStack(il, () => EmitLoadReg8(il, src, a, bc, de, hl), tmp);
                wroteMem = true;
                return 2;
            }
            EmitLoadReg8(il, src, a, bc, de, hl);
            EmitStoreReg8(il, dst, a, bc, de, hl, tmp);
            return 1;
        }

        // LD r, n
        if (op is 0x06 or 0x0E or 0x16 or 0x1E or 0x26 or 0x2E or 0x3E)
        {
            var imm = ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            il.Emit(OpCodes.Ldc_I4, (int)imm);
            EmitStoreReg8(il, (op >> 3) & 7, a, bc, de, hl, tmp);
            return 2;
        }

        // LD (HL), n
        if (op == 0x36)
        {
            var imm = ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            EmitExpandPair(il, hl, adl, mbase);
            EmitWriteByteAddrOnStack(il, () => il.Emit(OpCodes.Ldc_I4, (int)imm), tmp);
            wroteMem = true;
            return 3;
        }

        // LD rr, Mmn
        if (op is 0x01 or 0x11 or 0x21 or 0x31)
        {
            var imm = ReadImmAddr(ctx, ref pc, adl);
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            il.Emit(OpCodes.Ldc_I4, imm);
            switch (op)
            {
                case 0x01: EmitSetPairFromStack(il, bc, adl, tmp); break;
                case 0x11: EmitSetPairFromStack(il, de, adl, tmp); break;
                case 0x21: EmitSetPairFromStack(il, hl, adl, tmp); break;
                case 0x31:
                    if (!adl) { il.Emit(OpCodes.Ldc_I4, 0xFFFF); il.Emit(OpCodes.And); }
                    il.Emit(OpCodes.Stloc, sp);
                    break;
            }
            return adl ? 4 : 3;
        }

        // LD (BC)/(DE), A / LD A, (BC)/(DE)
        if (op == 0x0A) { il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q); EmitExpandPair(il, bc, adl, mbase); EmitReadByteAddrOnStack(il, tmp); il.Emit(OpCodes.Stloc, a); return 2; }
        if (op == 0x1A) { il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q); EmitExpandPair(il, de, adl, mbase); EmitReadByteAddrOnStack(il, tmp); il.Emit(OpCodes.Stloc, a); return 2; }
        if (op == 0x02) { il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q); EmitExpandPair(il, bc, adl, mbase); EmitWriteByteAddrOnStack(il, () => il.Emit(OpCodes.Ldloc, a), tmp); wroteMem = true; return 2; }
        if (op == 0x12) { il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q); EmitExpandPair(il, de, adl, mbase); EmitWriteByteAddrOnStack(il, () => il.Emit(OpCodes.Ldloc, a), tmp); wroteMem = true; return 2; }

        // LD A, (Mmn) / LD (Mmn), A
        if (op == 0x3A)
        {
            var addr = ReadImmAddr(ctx, ref pc, adl);
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            if (adl) { il.Emit(OpCodes.Ldc_I4, addr); }
            else { il.Emit(OpCodes.Ldloc, mbase!); il.Emit(OpCodes.Ldc_I4, 16); il.Emit(OpCodes.Shl); il.Emit(OpCodes.Ldc_I4, addr); il.Emit(OpCodes.Or); }
            EmitReadByteAddrOnStack(il, tmp);
            il.Emit(OpCodes.Stloc, a);
            return adl ? 5 : 4;
        }
        if (op == 0x32)
        {
            var addr = ReadImmAddr(ctx, ref pc, adl);
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            if (adl) { il.Emit(OpCodes.Ldc_I4, addr); }
            else { il.Emit(OpCodes.Ldloc, mbase!); il.Emit(OpCodes.Ldc_I4, 16); il.Emit(OpCodes.Shl); il.Emit(OpCodes.Ldc_I4, addr); il.Emit(OpCodes.Or); }
            EmitWriteByteAddrOnStack(il, () => il.Emit(OpCodes.Ldloc, a), tmp);
            wroteMem = true;
            return adl ? 5 : 4;
        }

        // LD HL, (Mmn) / LD (Mmn), HL
        if (op == 0x2A)
        {
            var addr = ReadImmAddr(ctx, ref pc, adl);
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            if (!adl) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, mbase!); il.Emit(OpCodes.Stfld, CtxMbaseField); }
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, addr);
            il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, CtxReadMulti);
            EmitSetPairFromStack(il, hl, adl, tmp);
            return adl ? 7 : 5;
        }
        if (op == 0x22)
        {
            var addr = ReadImmAddr(ctx, ref pc, adl);
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            if (!adl) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, mbase!); il.Emit(OpCodes.Stfld, CtxMbaseField); }
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, addr);
            EmitGetPair(il, hl, adl);
            il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, CtxWriteMulti);
            wroteMem = true;
            return adl ? 7 : 5;
        }

        // INC / DEC rr
        if (op is 0x03 or 0x13 or 0x23 or 0x33 or 0x0B or 0x1B or 0x2B or 0x3B)
        {
            var dec = (op & 8) != 0;
            var p = (op >> 4) & 3;
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            var targetReg = p switch { 0 => bc, 1 => de, 2 => hl, _ => sp };
            il.Emit(OpCodes.Ldloc, targetReg);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(dec ? OpCodes.Sub : OpCodes.Add);
            if (p == 3)
            {
                il.Emit(OpCodes.Ldc_I4, adl ? 0xFFFFFF : 0xFFFF); il.Emit(OpCodes.And);
                il.Emit(OpCodes.Stloc, sp);
            }
            else
            {
                EmitSetPairFromStack(il, targetReg, adl, tmp);
            }
            return 1;
        }

        // INC / DEC r
        if (op is 0x04 or 0x0C or 0x14 or 0x1C or 0x24 or 0x2C or 0x3C
            or 0x05 or 0x0D or 0x15 or 0x1D or 0x25 or 0x2D or 0x3D)
        {
            var dec = (op & 1) != 0;
            var reg = (op >> 3) & 7;
            var oldV = il.DeclareLocal(typeof(int));
            EmitLoadReg8(il, reg, a, bc, de, hl);
            il.Emit(OpCodes.Stloc, oldV);

            il.Emit(OpCodes.Ldloc, oldV); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, dec ? HelperDecFlags : HelperIncFlags);
            il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);

            il.Emit(OpCodes.Ldloc, oldV); il.Emit(OpCodes.Ldc_I4_1); il.Emit(dec ? OpCodes.Sub : OpCodes.Add);
            il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And);
            EmitStoreReg8(il, reg, a, bc, de, hl, tmp);
            return 1;
        }

        // INC / DEC (HL)
        if (op is 0x34 or 0x35)
        {
            var dec = op == 0x35;
            var ea = il.DeclareLocal(typeof(int));
            var oldV = il.DeclareLocal(typeof(int));
            EmitExpandPair(il, hl, adl, mbase);
            il.Emit(OpCodes.Stloc, ea);

            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, ea); il.Emit(OpCodes.Call, CtxReadByte);
            il.Emit(OpCodes.Stloc, oldV);

            il.Emit(OpCodes.Ldloc, oldV); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, dec ? HelperDecFlags : HelperIncFlags);
            il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);

            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, ea);
            il.Emit(OpCodes.Ldloc, oldV); il.Emit(OpCodes.Ldc_I4_1); il.Emit(dec ? OpCodes.Sub : OpCodes.Add);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, CtxWriteByte);
            wroteMem = true;
            return 3;
        }

        // ALU A, r / (HL)
        if (op is >= 0x80 and <= 0xBF)
        {
            var alu = (op >> 3) & 7;
            var src = op & 7;
            if (src == 6)
            {
                EmitExpandPair(il, hl, adl, mbase);
                EmitReadByteAddrOnStack(il, tmp);
                EmitAluFromStack(il, alu, a, f, q, tmp);
                return 2;
            }
            EmitLoadReg8(il, src, a, bc, de, hl);
            EmitAluFromStack(il, alu, a, f, q, tmp);
            return 1;
        }

        // ALU A, n
        if (op is 0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xEE or 0xF6 or 0xFE)
        {
            var alu = (op >> 3) & 7;
            var imm = ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
            il.Emit(OpCodes.Ldc_I4, (int)imm);
            EmitAluFromStack(il, alu, a, f, q, tmp);
            return 2;
        }

        // ADD HL, rr
        if (op is 0x09 or 0x19 or 0x29 or 0x39)
        {
            var p = (op >> 4) & 3;
            var rightReg = p switch { 0 => bc, 1 => de, 2 => hl, _ => sp };
            var leftVal = il.DeclareLocal(typeof(int));
            var rightVal = il.DeclareLocal(typeof(int));
            EmitGetPair(il, hl, adl); il.Emit(OpCodes.Stloc, leftVal);
            EmitGetPair(il, rightReg, adl); il.Emit(OpCodes.Stloc, rightVal);

            il.Emit(OpCodes.Ldloc, leftVal);
            il.Emit(OpCodes.Ldloc, rightVal);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, adl ? HelperAddPair24Flags : HelperAddPair16Flags);
            il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);

            il.Emit(OpCodes.Ldloc, leftVal);
            il.Emit(OpCodes.Ldloc, rightVal);
            il.Emit(OpCodes.Add);
            EmitSetPairFromStack(il, hl, adl, tmp);
            return 1;
        }

        // PUSH / POP
        if (op is 0xC5 or 0xD5 or 0xE5 or 0xF5)
        {
            var p = (op >> 4) & 3;
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            if (p == 3)
            {
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4_8); il.Emit(OpCodes.Shl);
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Or);
            }
            else
            {
                EmitGetPair(il, p switch { 0 => bc, 1 => de, _ => hl }, adl);
            }
            EmitCtxPushFromStack(il, adl, sp, mbase, tmp);
            wroteMem = true;
            return adl ? 4 : 3;
        }
        if (op is 0xC1 or 0xD1 or 0xE1 or 0xF1)
        {
            var p = (op >> 4) & 3;
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            EmitCtxPopToStack(il, adl, sp, mbase);
            if (p == 3)
            {
                il.Emit(OpCodes.Stloc, tmp);
                il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Ldc_I4_8); il.Emit(OpCodes.Shr_Un);
                il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, f);
            }
            else
            {
                EmitSetPairFromStack(il, p switch { 0 => bc, 1 => de, _ => hl }, adl, tmp);
            }
            return adl ? 4 : 3;
        }

        // EX DE, HL
        if (op == 0xEB)
        {
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            if (adl)
            {
                il.Emit(OpCodes.Ldloc, de); il.Emit(OpCodes.Stloc, tmp);
                il.Emit(OpCodes.Ldloc, hl); il.Emit(OpCodes.Stloc, de);
                il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Stloc, hl);
            }
            else
            {
                var d16 = il.DeclareLocal(typeof(int));
                il.Emit(OpCodes.Ldloc, de); il.Emit(OpCodes.Ldc_I4, 0xFFFF); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, d16);
                EmitGetPair(il, hl, false); EmitSetPairFromStack(il, de, false, tmp);
                il.Emit(OpCodes.Ldloc, d16); EmitSetPairFromStack(il, hl, false, tmp);
            }
            return 1;
        }

        // EXX
        if (op == 0xD9)
        {
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            EmitSwapShadow24(il, bc, CtxBcShadowField, tmp);
            EmitSwapShadow24(il, de, CtxDeShadowField, tmp);
            EmitSwapShadow24(il, hl, CtxHlShadowField, tmp);
            return 1;
        }

        // EX AF, AF'
        if (op == 0x08)
        {
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxAfShadowField); il.Emit(OpCodes.Stloc, tmp);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4_8); il.Emit(OpCodes.Shl);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stfld, CtxAfShadowField);
            il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Ldc_I4_8); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
            il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, f);
            return 1;
        }

        // EX (SP), HL
        if (op == 0xE3)
        {
            var memVal = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            if (!adl) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, mbase!); il.Emit(OpCodes.Stfld, CtxMbaseField); }
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, sp);
            il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0); il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, CtxReadMulti); il.Emit(OpCodes.Stloc, memVal);

            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, sp);
            EmitGetPair(il, hl, adl);
            il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0); il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, CtxWriteMulti);

            il.Emit(OpCodes.Ldloc, memVal);
            EmitSetPairFromStack(il, hl, adl, tmp);
            wroteMem = true;
            return adl ? 7 : 5;
        }

        // LD SP, HL
        if (op == 0xF9)
        {
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            EmitGetPair(il, hl, adl);
            il.Emit(OpCodes.Stloc, sp);
            return 1;
        }

        // RLCA / RRCA / RLA / RRA
        if (op is 0x07 or 0x0F or 0x17 or 0x1F)
        {
            var y = (op >> 3) & 7;
            var outBit = il.DeclareLocal(typeof(int));
            if ((y & 1) == 0)
            {
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, 7); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Stloc, outBit);
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shl);
                if (y == 0) il.Emit(OpCodes.Ldloc, outBit);
                else { il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); }
            }
            else
            {
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, outBit);
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shr_Un);
                if (y == 1) il.Emit(OpCodes.Ldloc, outBit);
                else { il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); }
                il.Emit(OpCodes.Ldc_I4, 7); il.Emit(OpCodes.Shl);
            }
            il.Emit(OpCodes.Or); il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);

            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Sign | Ez80TurboHelper.Zero | Ez80TurboHelper.Parity); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.X | Ez80TurboHelper.Y); il.Emit(OpCodes.And); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Ldloc, outBit); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);
            return 1;
        }

        // DAA
        if (op == 0x27)
        {
            il.Emit(OpCodes.Ldloc, a);
            il.Emit(OpCodes.Ldloc, f);
            il.Emit(OpCodes.Call, HelperDaa);
            il.Emit(OpCodes.Stloc, tmp);
            il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Ldc_I4_8); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
            il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);
            return 1;
        }

        // CPL
        if (op == 0x2F)
        {
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.Xor); il.Emit(OpCodes.Stloc, a);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Sign | Ez80TurboHelper.Zero | Ez80TurboHelper.Parity | Ez80TurboHelper.Carry); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Half | Ez80TurboHelper.Subtract); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.X | Ez80TurboHelper.Y); il.Emit(OpCodes.And); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);
            return 1;
        }

        // SCF / CCF: xy = (A | (previousQ == 0 ? f : 0)) & (X | Y)
        if (op is 0x37 or 0x3F)
        {
            var qZeroLbl = il.DefineLabel();
            var xyDoneLbl = il.DefineLabel();
            var xy = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, q);
            il.Emit(OpCodes.Brfalse, qZeroLbl);
            il.Emit(OpCodes.Ldloc, a);
            il.Emit(OpCodes.Br, xyDoneLbl);
            il.MarkLabel(qZeroLbl);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Or);
            il.MarkLabel(xyDoneLbl);
            il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.X | Ez80TurboHelper.Y); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, xy);

            if (op == 0x37) // SCF
            {
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Sign | Ez80TurboHelper.Zero | Ez80TurboHelper.Parity); il.Emit(OpCodes.And);
                il.Emit(OpCodes.Ldloc, xy); il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Carry); il.Emit(OpCodes.Or);
            }
            else // CCF
            {
                var oldCZero = il.DefineLabel();
                var ccfDone = il.DefineLabel();
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Carry); il.Emit(OpCodes.And);
                il.Emit(OpCodes.Brfalse, oldCZero);
                il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Half);
                il.Emit(OpCodes.Br, ccfDone);
                il.MarkLabel(oldCZero);
                il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Carry);
                il.MarkLabel(ccfDone);
                il.Emit(OpCodes.Stloc, tmp);

                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Sign | Ez80TurboHelper.Zero | Ez80TurboHelper.Parity); il.Emit(OpCodes.And);
                il.Emit(OpCodes.Ldloc, xy); il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Or);
            }
            il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);
            return 1;
        }

        return 1;
    }

    private static int EmitCb(ILGenerator il, byte cb, bool adl,
        LocalBuilder a, LocalBuilder bc, LocalBuilder de, LocalBuilder hl, LocalBuilder? mbase,
        LocalBuilder f, LocalBuilder q, LocalBuilder tmp, out bool wroteMem)
    {
        wroteMem = false;
        var x = cb >> 6;
        var y = (cb >> 3) & 7;
        var z = cb & 7;
        var isMem = z == 6;

        var ea = isMem ? il.DeclareLocal(typeof(int)) : null;
        var val = il.DeclareLocal(typeof(int));
        if (isMem)
        {
            EmitExpandPair(il, hl, adl, mbase);
            il.Emit(OpCodes.Stloc, ea!);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, ea!); il.Emit(OpCodes.Call, CtxReadByte);
        }
        else
        {
            EmitLoadReg8(il, z, a, bc, de, hl);
        }
        il.Emit(OpCodes.Stloc, val);

        if (x == 0)
        {
            il.Emit(OpCodes.Ldc_I4, y);
            il.Emit(OpCodes.Ldloc, val);
            il.Emit(OpCodes.Ldloc, f);
            il.Emit(OpCodes.Call, HelperRotateOp);
            il.Emit(OpCodes.Stloc, tmp);
            il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);

            il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Ldc_I4_8); il.Emit(OpCodes.Shr_Un);
            il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And);
            if (isMem)
            {
                il.Emit(OpCodes.Stloc, tmp);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, ea!); il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Call, CtxWriteByte);
                wroteMem = true;
                return 4;
            }
            EmitStoreReg8(il, z, a, bc, de, hl, tmp);
            return 2;
        }
        if (x == 1)
        {
            il.Emit(OpCodes.Ldloc, val);
            il.Emit(OpCodes.Ldc_I4, y);
            if (isMem) il.Emit(OpCodes.Ldloc, ea!); else il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(isMem ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ldloc, f);
            il.Emit(OpCodes.Call, HelperBitFlags);
            il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);
            return isMem ? 3 : 2;
        }

        // RES / SET
        il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
        il.Emit(OpCodes.Ldloc, val);
        if (x == 2) { il.Emit(OpCodes.Ldc_I4, ~(1 << y) & 0xFF); il.Emit(OpCodes.And); }
        else { il.Emit(OpCodes.Ldc_I4, 1 << y); il.Emit(OpCodes.Or); }
        if (isMem)
        {
            il.Emit(OpCodes.Stloc, tmp);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, ea!); il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, CtxWriteByte);
            wroteMem = true;
            return 4;
        }
        EmitStoreReg8(il, z, a, bc, de, hl, tmp);
        return 2;
    }

    private static int EmitEd(ILGenerator il, byte ed, ref int pc, bool adl, Ez80TurboContext ctx,
        LocalBuilder a, LocalBuilder f, LocalBuilder q, LocalBuilder bc, LocalBuilder de, LocalBuilder hl,
        LocalBuilder ix, LocalBuilder iy, LocalBuilder sp, LocalBuilder? mbase, LocalBuilder tmp, out bool wroteMem)
    {
        wroteMem = false;
        switch (ed)
        {
            case 0x02: case 0x12: case 0x22: case 0x32: case 0x54:
            case 0x03: case 0x13: case 0x23: case 0x33: case 0x55:
            {
                var d = (sbyte)ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
                var fromIx = ed is 0x02 or 0x12 or 0x22 or 0x32 or 0x54;
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
                il.Emit(OpCodes.Ldloc, fromIx ? ix : iy);
                if (d != 0) { il.Emit(OpCodes.Ldc_I4, (int)d); il.Emit(OpCodes.Add); }
                var dst = ed switch
                {
                    0x02 or 0x03 => bc,
                    0x12 or 0x13 => de,
                    0x22 or 0x23 => hl,
                    0x32 or 0x55 => ix,
                    _ => iy
                };
                EmitSetPairFromStack(il, dst, adl, tmp);
                return 3;
            }
            case 0x65: case 0x66:
            {
                var d = (sbyte)ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
                il.Emit(OpCodes.Ldloc, ed == 0x65 ? ix : iy);
                if (d != 0) { il.Emit(OpCodes.Ldc_I4, (int)d); il.Emit(OpCodes.Add); }
                il.Emit(OpCodes.Ldc_I4, adl ? 0xFFFFFF : 0xFFFF); il.Emit(OpCodes.And);
                EmitCtxPushFromStack(il, adl, sp, mbase, tmp);
                wroteMem = true;
                return adl ? 6 : 5;
            }
            case 0x07: case 0x17: case 0x27: case 0x37: case 0x31:
            {
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
                if (!adl) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, mbase!); il.Emit(OpCodes.Stfld, CtxMbaseField); }
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldloc, hl); il.Emit(OpCodes.Ldc_I4, adl ? 0xFFFFFF : 0xFFFF); il.Emit(OpCodes.And);
                il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0); il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, CtxReadMulti);
                var dst = ed switch { 0x07 => bc, 0x17 => de, 0x27 => hl, 0x37 => ix, _ => iy };
                EmitSetPairFromStack(il, dst, adl, tmp);
                return adl ? 5 : 4;
            }
            case 0x0F: case 0x1F: case 0x2F: case 0x3F: case 0x3E:
            {
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
                if (!adl) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, mbase!); il.Emit(OpCodes.Stfld, CtxMbaseField); }
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldloc, hl); il.Emit(OpCodes.Ldc_I4, adl ? 0xFFFFFF : 0xFFFF); il.Emit(OpCodes.And);
                var src = ed switch { 0x0F => bc, 0x1F => de, 0x2F => hl, 0x3F => ix, _ => iy };
                il.Emit(OpCodes.Ldloc, src);
                il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0); il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, CtxWriteMulti);
                wroteMem = true;
                return adl ? 5 : 4;
            }
            case 0x6D: // LD MB, A
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
                if (adl) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stfld, CtxMbaseField); }
                return 2;
            case 0x6E: // LD A, MB
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
                if (!adl) il.Emit(OpCodes.Ldloc, mbase!);
                else { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxMbaseField); }
                il.Emit(OpCodes.Stloc, a);
                return 2;
            case 0x4C: case 0x5C: case 0x6C: case 0x7C: // MLT rr
            {
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
                var rr = ed switch { 0x4C => bc, 0x5C => de, 0x6C => hl, _ => sp };
                EmitGetHighByte(il, rr);
                EmitGetLowByte(il, rr);
                il.Emit(OpCodes.Mul);
                if (ed == 0x7C && !adl)
                { il.Emit(OpCodes.Ldc_I4, 0xFFFF); il.Emit(OpCodes.And); }
                il.Emit(OpCodes.Stloc, rr); // MLT zeroes upper byte [23:16] per UM0077!
                return 6;
            }
            case 0x04: case 0x0C: case 0x14: case 0x1C: case 0x24: case 0x2C: case 0x34: case 0x3C:
            {
                var reg = (ed >> 3) & 7;
                if (reg == 6)
                {
                    EmitExpandPair(il, hl, adl, mbase);
                    EmitReadByteAddrOnStack(il, tmp);
                }
                else
                {
                    EmitLoadReg8(il, reg, a, bc, de, hl);
                }
                il.Emit(OpCodes.Ldloc, a);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Call, HelperSz53P);
                il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Half);
                il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);
                return reg == 6 ? 3 : 2;
            }
            case 0x64:
            {
                var n = ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
                il.Emit(OpCodes.Ldloc, a);
                il.Emit(OpCodes.Ldc_I4, (int)n);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Call, HelperSz53P);
                il.Emit(OpCodes.Ldc_I4, Ez80TurboHelper.Half);
                il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);
                return 3;
            }
            case 0x44: // NEG
            {
                var oldA = il.DeclareLocal(typeof(int));
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Stloc, oldA);
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, a);
                il.Emit(OpCodes.Ldloc, oldA);
                EmitAluFromStack(il, 2, a, f, q, tmp);
                return 2;
            }
        }

        // ADC / SBC HL, rr
        if ((ed & 0xC7) == 0x42)
        {
            var p = (ed >> 4) & 3;
            var isAdc = ((ed >> 3) & 1) != 0;
            var rightReg = p switch { 0 => bc, 1 => de, 2 => hl, _ => sp };
            var leftVal = il.DeclareLocal(typeof(int));
            var rightVal = il.DeclareLocal(typeof(int));
            var carry = il.DeclareLocal(typeof(int));
            EmitGetPair(il, hl, adl); il.Emit(OpCodes.Stloc, leftVal);
            EmitGetPair(il, rightReg, adl); il.Emit(OpCodes.Stloc, rightVal);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, carry);

            il.Emit(OpCodes.Ldloc, leftVal);
            il.Emit(OpCodes.Ldloc, rightVal);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, isAdc
                ? (adl ? HelperAdcHl24Flags : HelperAdcHl16Flags)
                : (adl ? HelperSbcHl24Flags : HelperSbcHl16Flags));
            il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);

            il.Emit(OpCodes.Ldloc, leftVal);
            il.Emit(OpCodes.Ldloc, rightVal);
            if (isAdc) { il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldloc, carry); il.Emit(OpCodes.Add); }
            else { il.Emit(OpCodes.Sub); il.Emit(OpCodes.Ldloc, carry); il.Emit(OpCodes.Sub); }
            EmitSetPairFromStack(il, hl, adl, tmp);
            return 2;
        }

        // LD (Mmn), rr / LD rr, (Mmn)
        if ((ed & 0xC7) == 0x43)
        {
            var p = (ed >> 4) & 3;
            var isLoad = ((ed >> 3) & 1) != 0;
            var addr = ReadImmAddr(ctx, ref pc, adl);
            var reg = p switch { 0 => bc, 1 => de, 2 => hl, _ => sp };
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            if (!adl) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, mbase!); il.Emit(OpCodes.Stfld, CtxMbaseField); }
            if (isLoad)
            {
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4, addr);
                il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0); il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, CtxReadMulti);
                if (p == 3)
                {
                    if (!adl) { il.Emit(OpCodes.Ldc_I4, 0xFFFF); il.Emit(OpCodes.And); }
                    il.Emit(OpCodes.Stloc, sp);
                }
                else
                {
                    EmitSetPairFromStack(il, reg, adl, tmp);
                }
            }
            else
            {
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4, addr);
                EmitGetPair(il, reg, adl);
                il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0); il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, CtxWriteMulti);
                wroteMem = true;
            }
            return adl ? 7 : 5;
        }

        return 2;
    }

    private static int EmitIndex(ILGenerator il, bool isIx, byte op2, ref int pc, bool adl, Ez80TurboContext ctx,
        LocalBuilder a, LocalBuilder f, LocalBuilder q, LocalBuilder bc, LocalBuilder de, LocalBuilder hl,
        LocalBuilder ix, LocalBuilder iy, LocalBuilder sp, LocalBuilder? mbase, LocalBuilder tmp,
        ref bool terminal, ref bool isDynamicPc, LocalBuilder dynPc, out bool wroteMem)
    {
        wroteMem = false;
        var idx = isIx ? ix : iy;
        var otherIdx = isIx ? iy : ix;

        // Multi-byte LD rr, (IX/IY+d) / LD (IX/IY+d), rr
        if (op2 is 0x07 or 0x17 or 0x27 or 0x37 or 0x31 or 0x0F or 0x1F or 0x2F or 0x3F or 0x3E)
        {
            var disp = (sbyte)ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            if (!adl) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, mbase!); il.Emit(OpCodes.Stfld, CtxMbaseField); }
            var ea = il.DeclareLocal(typeof(int));
            EmitExpandIndexed(il, idx, disp, adl, mbase);
            il.Emit(OpCodes.Stloc, ea);

            if (op2 is 0x07 or 0x17 or 0x27 or 0x37 or 0x31)
            {
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, ea);
                il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0); il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, CtxReadMulti);
                var dst = op2 switch { 0x07 => bc, 0x17 => de, 0x27 => hl, 0x37 => idx, _ => otherIdx };
                EmitSetPairFromStack(il, dst, adl, tmp);
            }
            else
            {
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, ea);
                var src = op2 switch { 0x0F => bc, 0x1F => de, 0x2F => hl, 0x3F => idx, _ => otherIdx };
                EmitGetPair(il, src, adl);
                il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0); il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, CtxWriteMulti);
                wroteMem = true;
            }
            return (adl ? 6 : 5) + 1;
        }

        if (op2 == 0x21)
        {
            var imm = ReadImmAddr(ctx, ref pc, adl);
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            il.Emit(OpCodes.Ldc_I4, imm);
            EmitSetPairFromStack(il, idx, adl, tmp);
            return (adl ? 4 : 3) + 1;
        }
        if (op2 == 0x2A)
        {
            var addr = ReadImmAddr(ctx, ref pc, adl);
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            if (!adl) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, mbase!); il.Emit(OpCodes.Stfld, CtxMbaseField); }
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4, addr);
            il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0); il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, CtxReadMulti);
            EmitSetPairFromStack(il, idx, adl, tmp);
            return (adl ? 7 : 5) + 1;
        }
        if (op2 == 0x22)
        {
            var addr = ReadImmAddr(ctx, ref pc, adl);
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            if (!adl) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, mbase!); il.Emit(OpCodes.Stfld, CtxMbaseField); }
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4, addr);
            EmitGetPair(il, idx, adl);
            il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0); il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, CtxWriteMulti);
            wroteMem = true;
            return (adl ? 7 : 5) + 1;
        }
        if (op2 is 0x23 or 0x2B)
        {
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            il.Emit(OpCodes.Ldloc, idx); il.Emit(OpCodes.Ldc_I4_1); il.Emit(op2 == 0x23 ? OpCodes.Add : OpCodes.Sub);
            EmitSetPairFromStack(il, idx, adl, tmp);
            return 2;
        }
        if (op2 == 0xE5)
        {
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            EmitGetPair(il, idx, adl);
            EmitCtxPushFromStack(il, adl, sp, mbase, tmp);
            wroteMem = true;
            return (adl ? 4 : 3) + 1;
        }
        if (op2 == 0xE1)
        {
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            EmitCtxPopToStack(il, adl, sp, mbase);
            EmitSetPairFromStack(il, idx, adl, tmp);
            return (adl ? 4 : 3) + 1;
        }
        if (op2 == 0xF9)
        {
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            EmitGetPair(il, idx, adl); il.Emit(OpCodes.Stloc, sp);
            return 2;
        }
        if (op2 == 0xE3)
        {
            var memVal = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            if (!adl) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, mbase!); il.Emit(OpCodes.Stfld, CtxMbaseField); }
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, sp);
            il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0); il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, CtxReadMulti); il.Emit(OpCodes.Stloc, memVal);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, sp);
            EmitGetPair(il, idx, adl);
            il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0); il.Emit(adl ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, CtxWriteMulti);
            il.Emit(OpCodes.Ldloc, memVal);
            EmitSetPairFromStack(il, idx, adl, tmp);
            wroteMem = true;
            return (adl ? 7 : 5) + 1;
        }
        if (op2 == 0xE9)
        {
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            EmitExpandPair(il, idx, adl, mbase);
            il.Emit(OpCodes.Stloc, dynPc);
            isDynamicPc = true; terminal = true;
            return 4;
        }
        if (op2 is 0x09 or 0x19 or 0x29 or 0x39)
        {
            var p = (op2 >> 4) & 3;
            var rightReg = p switch { 0 => bc, 1 => de, 2 => idx, _ => sp };
            var leftVal = il.DeclareLocal(typeof(int));
            var rightVal = il.DeclareLocal(typeof(int));
            EmitGetPair(il, idx, adl); il.Emit(OpCodes.Stloc, leftVal);
            EmitGetPair(il, rightReg, adl); il.Emit(OpCodes.Stloc, rightVal);

            il.Emit(OpCodes.Ldloc, leftVal); il.Emit(OpCodes.Ldloc, rightVal);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, adl ? HelperAddPair24Flags : HelperAddPair16Flags);
            il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);

            il.Emit(OpCodes.Ldloc, leftVal); il.Emit(OpCodes.Ldloc, rightVal); il.Emit(OpCodes.Add);
            EmitSetPairFromStack(il, idx, adl, tmp);
            return 2;
        }
        if (op2 == 0x36)
        {
            var disp = (sbyte)ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
            var imm = ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            EmitExpandIndexed(il, idx, disp, adl, mbase);
            EmitWriteByteAddrOnStack(il, () => il.Emit(OpCodes.Ldc_I4, (int)imm), tmp);
            wroteMem = true;
            return 5;
        }
        if (op2 is 0x34 or 0x35)
        {
            var dec = op2 == 0x35;
            var disp = (sbyte)ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
            var ea = il.DeclareLocal(typeof(int));
            var oldV = il.DeclareLocal(typeof(int));
            EmitExpandIndexed(il, idx, disp, adl, mbase);
            il.Emit(OpCodes.Stloc, ea);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, ea); il.Emit(OpCodes.Call, CtxReadByte); il.Emit(OpCodes.Stloc, oldV);

            il.Emit(OpCodes.Ldloc, oldV); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, dec ? HelperDecFlags : HelperIncFlags);
            il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);

            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, ea);
            il.Emit(OpCodes.Ldloc, oldV); il.Emit(OpCodes.Ldc_I4_1); il.Emit(dec ? OpCodes.Sub : OpCodes.Add);
            il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Call, CtxWriteByte);
            wroteMem = true;
            return 5;
        }
        if (op2 == 0xCB)
        {
            var disp = (sbyte)ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
            var cb = ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
            var x = cb >> 6;
            var y = (cb >> 3) & 7;
            var z = cb & 7;
            var ea = il.DeclareLocal(typeof(int));
            var val = il.DeclareLocal(typeof(int));
            EmitExpandIndexed(il, idx, disp, adl, mbase);
            il.Emit(OpCodes.Stloc, ea);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, ea); il.Emit(OpCodes.Call, CtxReadByte); il.Emit(OpCodes.Stloc, val);

            if (x == 1)
            {
                il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldc_I4, y);
                il.Emit(OpCodes.Ldloc, ea); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Ldloc, f);
                il.Emit(OpCodes.Call, HelperBitFlags);
                il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);
                return 6;
            }
            var res = il.DeclareLocal(typeof(int));
            if (x == 0)
            {
                il.Emit(OpCodes.Ldc_I4, y); il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldloc, f);
                il.Emit(OpCodes.Call, HelperRotateOp); il.Emit(OpCodes.Stloc, tmp);
                il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And);
                il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);
                il.Emit(OpCodes.Ldloc, tmp); il.Emit(OpCodes.Ldc_I4_8); il.Emit(OpCodes.Shr_Un);
                il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, res);
            }
            else
            {
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
                il.Emit(OpCodes.Ldloc, val);
                if (x == 2) { il.Emit(OpCodes.Ldc_I4, ~(1 << y) & 0xFF); il.Emit(OpCodes.And); }
                else { il.Emit(OpCodes.Ldc_I4, 1 << y); il.Emit(OpCodes.Or); }
                il.Emit(OpCodes.Stloc, res);
            }
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, ea); il.Emit(OpCodes.Ldloc, res); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, CtxWriteByte);
            if (z != 6) { il.Emit(OpCodes.Ldloc, res); EmitStoreReg8(il, z, a, bc, de, hl, tmp); }
            wroteMem = true;
            return 7;
        }

        // LD r, (IX/IY+d) / LD (IX/IY+d), r / LD rx, ry (with IXH/IXL/IYH/IYL)
        if (op2 is >= 0x40 and <= 0x7F)
        {
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            var dst = (op2 >> 3) & 7;
            var src = op2 & 7;
            if (src == 6)
            {
                var disp = (sbyte)ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
                EmitExpandIndexed(il, idx, disp, adl, mbase);
                EmitReadByteAddrOnStack(il, tmp);
                EmitStoreReg8(il, dst, a, bc, de, hl, tmp);
                return 4;
            }
            if (dst == 6)
            {
                var disp = (sbyte)ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
                EmitExpandIndexed(il, idx, disp, adl, mbase);
                EmitWriteByteAddrOnStack(il, () => EmitLoadReg8(il, src, a, bc, de, hl), tmp);
                wroteMem = true;
                return 4;
            }
            EmitLoadReg8(il, src, a, bc, de, hl, idx);
            EmitStoreReg8(il, dst, a, bc, de, hl, tmp, idx);
            return 2;
        }

        // ALU A, (IX/IY+d) / ALU A, IXH/IXL
        if (op2 is >= 0x80 and <= 0xBF)
        {
            var alu = (op2 >> 3) & 7;
            var src = op2 & 7;
            if (src == 6)
            {
                var disp = (sbyte)ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
                EmitExpandIndexed(il, idx, disp, adl, mbase);
                EmitReadByteAddrOnStack(il, tmp);
                EmitAluFromStack(il, alu, a, f, q, tmp);
                return 4;
            }
            EmitLoadReg8(il, src, a, bc, de, hl, idx);
            EmitAluFromStack(il, alu, a, f, q, tmp);
            return 2;
        }

        // INC/DEC IXH/IXL
        if (op2 is 0x04 or 0x0C or 0x14 or 0x1C or 0x24 or 0x2C or 0x3C
            or 0x05 or 0x0D or 0x15 or 0x1D or 0x25 or 0x2D or 0x3D)
        {
            var dec = (op2 & 1) != 0;
            var reg = (op2 >> 3) & 7;
            var oldV = il.DeclareLocal(typeof(int));
            EmitLoadReg8(il, reg, a, bc, de, hl, idx);
            il.Emit(OpCodes.Stloc, oldV);
            il.Emit(OpCodes.Ldloc, oldV); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, dec ? HelperDecFlags : HelperIncFlags);
            il.Emit(OpCodes.Dup); il.Emit(OpCodes.Stloc, f); il.Emit(OpCodes.Stloc, q);
            il.Emit(OpCodes.Ldloc, oldV); il.Emit(OpCodes.Ldc_I4_1); il.Emit(dec ? OpCodes.Sub : OpCodes.Add);
            il.Emit(OpCodes.Ldc_I4, 0xFF); il.Emit(OpCodes.And);
            EmitStoreReg8(il, reg, a, bc, de, hl, tmp, idx);
            return 2;
        }

        // LD IXH/IXL, n
        if (op2 is 0x06 or 0x0E or 0x16 or 0x1E or 0x26 or 0x2E or 0x3E)
        {
            var imm = ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, q);
            il.Emit(OpCodes.Ldc_I4, (int)imm);
            EmitStoreReg8(il, (op2 >> 3) & 7, a, bc, de, hl, tmp, idx);
            return 3;
        }

        // ALU A, n (with unused DD/FD prefix)
        var aluImm = (op2 >> 3) & 7;
        var immVal = ctx.ReadByte(pc); pc = AdvancePc(pc, 1, adl);
        il.Emit(OpCodes.Ldc_I4, (int)immVal);
        EmitAluFromStack(il, aluImm, a, f, q, tmp);
        return 3;
    }
}
