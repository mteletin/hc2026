using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;

namespace Hc2000.Z80.Turbo;

/// <summary>
/// Compiles a sequence of contiguous Z180 instructions into a host dynamic method.
/// Preserves exact Z180 semantics: Z180 T-state timings, undocumented-opcode TRAPs,
/// MLT/TST/TSTIO/IN0/OUT0, internal I/O (00h..3Fh), all 8 flag bits (including X/Y),
/// WZ (MEMPTR), Q, R, self-modifying code detection, and block chaining.
/// </summary>
public sealed class Z180TurboCompiler
{
    private const int MaxBlockInstructions = 96;
    private const int MaxSharedTemplates = 32768;

    private const int RegA = 1 << 0;
    private const int RegB = 1 << 1;
    private const int RegC = 1 << 2;
    private const int RegD = 1 << 3;
    private const int RegE = 1 << 4;
    private const int RegH = 1 << 5;
    private const int RegL = 1 << 6;
    private const int RegSP = 1 << 7;
    private const int RegIX = 1 << 8;
    private const int RegIY = 1 << 9;
    private const int RegF = 1 << 10;
    private const int RegWZ = 1 << 11;
    private const int RegQ = 1 << 12;
    private const int RegPages = 1 << 13;
    private const int RegPorts = 1 << 14;
    private const int RegSmc = 1 << 15;
    private const int AllCoreRegs = RegA | RegB | RegC | RegD | RegE | RegH | RegL | RegSP | RegIX | RegIY | RegF | RegWZ | RegQ;

    private const byte AllFlags = 0xFF;

    private sealed class CompiledTemplate
    {
        public required ushort EntryPC;
        public required byte EndPageIndex;
        public required byte[] CodeBytes;
        public required Z180TurboBlockRunner Runner;
        public required int MaxCycles;
        public required int MaxInstructions;
        public required bool IsDynamicPc;
        public required ushort FallthroughPC;
        public required bool HasBranchTarget;
        public required ushort BranchTargetPC;
        public CompiledTemplate? Next;
    }

    private static readonly ConcurrentDictionary<ulong, CompiledTemplate> SharedTemplates = new();
    private static readonly object[] CompileLocks = Enumerable.Range(0, 64).Select(_ => new object()).ToArray();

    private static readonly MethodInfo PagesRead = typeof(PagedMemory).GetMethod(nameof(PagedMemory.Read), [typeof(ushort)])!;
    private static readonly MethodInfo PagesReadConst = typeof(PagedMemory).GetMethod(nameof(PagedMemory.ReadConst), [typeof(int), typeof(int)])!;
    private static readonly MethodInfo PagesReadWord = typeof(PagedMemory).GetMethod(nameof(PagedMemory.ReadWord), [typeof(ushort)])!;
    private static readonly MethodInfo PagesReadWordConst = typeof(PagedMemory).GetMethod(nameof(PagedMemory.ReadWordConst), [typeof(int), typeof(int)])!;
    private static readonly MethodInfo PagesWrite = typeof(PagedMemory).GetMethod(nameof(PagedMemory.Write), [typeof(ushort), typeof(byte)])!;
    private static readonly MethodInfo PagesWriteConst = typeof(PagedMemory).GetMethod(nameof(PagedMemory.WriteConst), [typeof(int), typeof(int), typeof(ushort), typeof(byte)])!;
    private static readonly MethodInfo PagesWriteWord = typeof(PagedMemory).GetMethod(nameof(PagedMemory.WriteWord), [typeof(ushort), typeof(ushort)])!;
    private static readonly MethodInfo PagesWriteWordConst = typeof(PagedMemory).GetMethod(nameof(PagedMemory.WriteWordConst), [typeof(int), typeof(int), typeof(ushort), typeof(ushort)])!;

    private static readonly MethodInfo FastLdirMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.FastLdir), [typeof(Z180TurboContext), typeof(ushort), typeof(ushort)])!;
    private static readonly MethodInfo FastLddrMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.FastLddr), [typeof(Z180TurboContext), typeof(ushort), typeof(ushort)])!;
    private static readonly MethodInfo FastCpirMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.FastCpir), [typeof(Z180TurboContext), typeof(ushort), typeof(ushort)])!;
    private static readonly MethodInfo FastCpdrMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.FastCpdr), [typeof(Z180TurboContext), typeof(ushort), typeof(ushort)])!;
    private static readonly MethodInfo ExecuteTrapMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.ExecuteTrap), [typeof(Z180TurboContext), typeof(ushort), typeof(bool)])!;
    private static readonly MethodInfo ReadInternalIoMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.ReadInternalIo), [typeof(Z180TurboContext), typeof(ushort), typeof(long)])!;
    private static readonly MethodInfo WriteInternalIoMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.WriteInternalIo), [typeof(Z180TurboContext), typeof(ushort), typeof(byte), typeof(long), typeof(int)])!;

    private static readonly MethodInfo IsInternalIoPortMethod = typeof(Z180State).GetMethod(nameof(Z180State.IsInternalIoPort), [typeof(ushort), typeof(bool)])!;
    private static readonly MethodInfo PortsCanAccess = typeof(IPagedPortHandler).GetMethod(nameof(IPagedPortHandler.CanAccess), [typeof(ushort), typeof(bool)])!;
    private static readonly MethodInfo PortsRead = typeof(IPagedPortHandler).GetMethod(nameof(IPagedPortHandler.Read), [typeof(ushort)])!;
    private static readonly MethodInfo PortsWrite = typeof(IPagedPortHandler).GetMethod(nameof(IPagedPortHandler.Write), [typeof(ushort), typeof(byte)])!;

    private static readonly MethodInfo IncFlagsMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.IncFlags), [typeof(byte), typeof(byte)])!;
    private static readonly MethodInfo DecFlagsMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.DecFlags), [typeof(byte), typeof(byte)])!;
    private static readonly MethodInfo AddFlagsMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.AddFlags), [typeof(byte), typeof(byte), typeof(int)])!;
    private static readonly MethodInfo SubFlagsMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.SubFlags), [typeof(byte), typeof(byte), typeof(int)])!;
    private static readonly MethodInfo CpFlagsMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.CpFlags), [typeof(byte), typeof(byte)])!;
    private static readonly MethodInfo LogicFlagsMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.LogicFlags), [typeof(byte), typeof(bool)])!;
    private static readonly MethodInfo Add16FlagsMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.Add16Flags), [typeof(ushort), typeof(ushort), typeof(byte)])!;
    private static readonly MethodInfo AdcHlFlagsMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.AdcHlFlags), [typeof(ushort), typeof(ushort), typeof(byte)])!;
    private static readonly MethodInfo SbcHlFlagsMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.SbcHlFlags), [typeof(ushort), typeof(ushort), typeof(byte)])!;
    private static readonly MethodInfo DaaMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.Daa), [typeof(byte), typeof(byte)])!;
    private static readonly MethodInfo BitFlagsMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.BitFlags), [typeof(byte), typeof(int), typeof(byte), typeof(int), typeof(bool)])!;
    private static readonly MethodInfo CpiFlagsMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.CpiFlags), [typeof(byte), typeof(byte), typeof(ushort), typeof(byte)])!;
    private static readonly MethodInfo LdiFlagsMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.LdiFlags), [typeof(byte), typeof(byte), typeof(ushort), typeof(byte)])!;
    private static readonly MethodInfo Sz53Method = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.Sz53), [typeof(int)])!;
    private static readonly MethodInfo Sz53PMethod = typeof(Z180TurboHelper).GetMethod(nameof(Z180TurboHelper.Sz53P), [typeof(int)])!;

    private static readonly FieldInfo CtxAField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.A))!;
    private static readonly FieldInfo CtxBField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.B))!;
    private static readonly FieldInfo CtxCField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.C))!;
    private static readonly FieldInfo CtxDField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.D))!;
    private static readonly FieldInfo CtxEField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.E))!;
    private static readonly FieldInfo CtxHField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.H))!;
    private static readonly FieldInfo CtxLField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.L))!;
    private static readonly FieldInfo CtxSPField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.SP))!;
    private static readonly FieldInfo CtxIXField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.IX))!;
    private static readonly FieldInfo CtxIYField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.IY))!;
    private static readonly FieldInfo CtxFField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.F))!;
    private static readonly FieldInfo CtxWZField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.WZ))!;
    private static readonly FieldInfo CtxQField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.Q))!;
    private static readonly FieldInfo CtxRField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.R))!;
    private static readonly FieldInfo CtxIField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.I))!;
    private static readonly FieldInfo CtxIMField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.IM))!;
    private static readonly FieldInfo CtxIFF1Field = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.IFF1))!;
    private static readonly FieldInfo CtxIFF2Field = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.IFF2))!;
    private static readonly FieldInfo CtxAFShadowField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.AFShadow))!;
    private static readonly FieldInfo CtxBCShadowField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.BCShadow))!;
    private static readonly FieldInfo CtxDEShadowField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.DEShadow))!;
    private static readonly FieldInfo CtxHLShadowField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.HLShadow))!;
    private static readonly FieldInfo CtxPagesField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.Pages))!;
    private static readonly FieldInfo CtxPortsField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.Ports))!;
    private static readonly FieldInfo CtxCacheField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.Cache))!;
    private static readonly FieldInfo CtxZ180Field = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.Z180))!;
    private static readonly FieldInfo CtxBlocksField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.Blocks))!;
    private static readonly FieldInfo CtxTStatesField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.TStates))!;
    private static readonly FieldInfo CtxTStatesLimitField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.TStatesLimit))!;
    private static readonly FieldInfo CtxInstructionsRanField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.InstructionsRan))!;
    private static readonly FieldInfo CtxMaxInstructionsField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.MaxInstructions))!;
    private static readonly FieldInfo CtxPcField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.PC))!;
    private static readonly FieldInfo CtxStopBurstField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.StopBurst))!;
    private static readonly FieldInfo CtxExitToEngineField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.ExitToEngine))!;
    private static readonly FieldInfo CtxEiDelayField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.EiDelay))!;
    private static readonly FieldInfo CtxSetEiInBlockField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.SetEiInBlock))!;
    private static readonly FieldInfo CtxCpuField = typeof(Z180TurboContext).GetField(nameof(Z180TurboContext.Cpu))!;

    private static readonly FieldInfo CpuTStatesField = typeof(Z80).GetField(nameof(Z80.TStates), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
    private static readonly FieldInfo CacheCodeEpochField = typeof(TurboBlockCache).GetField(nameof(TurboBlockCache.codeEpoch), BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
    private static readonly FieldInfo BlockNextField = typeof(Z180TurboBlock).GetField(nameof(Z180TurboBlock.NextBlock))!;
    private static readonly FieldInfo BlockBranchField = typeof(Z180TurboBlock).GetField(nameof(Z180TurboBlock.BranchBlock))!;

    private readonly TurboBlockCache cache;

    public Z180TurboCompiler(TurboBlockCache cache)
    {
        this.cache = cache;
    }

    private static int RegBit(int code) => code switch
    {
        0 => RegB, 1 => RegC, 2 => RegD, 3 => RegE, 4 => RegH, 5 => RegL, 6 => RegH | RegL | RegPages, _ => RegA
    };

    private static int PairBit(int p) => p switch
    {
        0 => RegB | RegC, 1 => RegD | RegE, 2 => RegH | RegL, _ => RegSP
    };

    private static bool IsInCodePages(int page, byte pageIndex, byte maxPageIndex) =>
        page == pageIndex || page == maxPageIndex;

    private static bool HasPendingTarget(ReadOnlySpan<ushort> targets, int count, ushort pc)
    {
        for (var i = 0; i < count; i++)
            if (targets[i] == pc) return true;
        return false;
    }

    private static void AddPendingTarget(Span<ushort> targets, ref int count, ushort target)
    {
        for (var i = 0; i < count; i++)
            if (targets[i] == target) return;
        if (count < targets.Length) targets[count++] = target;
    }

    private static bool RemovePendingTarget(Span<ushort> targets, ref int count, ushort pc)
    {
        for (var i = 0; i < count; i++)
        {
            if (targets[i] == pc)
            {
                targets[i] = targets[--count];
                return true;
            }
        }
        return false;
    }

    private static bool CanInlineForwardTo(ushort startPc, ushort targetPc, ushort entryPc, byte pageIndex, byte maxPageIndex, PagedMemory pages, int remainingBudget, out ushort maxGoalPc)
    {
        maxGoalPc = targetPc;
        if (targetPc <= startPc || (targetPc - startPc) > 160) return false;
        if (!IsInCodePages(targetPc >> 8, pageIndex, maxPageIndex)) return false;
        if (targetPc < entryPc || (targetPc - entryPc) > 480) return false;
        var goalPc = targetPc;
        Span<ushort> seenTargets = stackalloc ushort[16];
        var seenCount = 0;
        seenTargets[seenCount++] = targetPc;
        var p = startPc;
        var count = 0;
        while (p < goalPc && count < remainingBudget)
        {
            if (!IsInCodePages(p >> 8, pageIndex, maxPageIndex) || p < entryPc || (p - entryPc) > 480) return false;
            var op = pages.Read(p);
            int len;
            if (op == 0xCB)
            {
                var cb = pages.Read(unchecked((ushort)(p + 1)));
                if (Z180Timings.Cb[cb] == 0) return false;
                len = 2;
            }
            else if (op == 0xED)
            {
                var ed = pages.Read(unchecked((ushort)(p + 1)));
                if (Z180Timings.Ed[ed] == 0) return false;
                var x = ed >> 6;
                var y = (ed >> 3) & 7;
                var z = ed & 7;
                if (ed == 0x4C || ed == 0x5C || ed == 0x6C || ed == 0x7C) len = 2;
                else if (ed == 0x64) len = 3;
                else if (x == 0 && z == 4) len = 2;
                else if (x == 1)
                {
                    if (z == 2 || ed == 0x44 || z == 6 || (z == 7 && y is not (0 or 1))) len = 2;
                    else if (z == 3)
                    {
                        var nn = pages.ReadWord(unchecked((ushort)(p + 2)));
                        if ((y & 1) == 0 && (IsInCodePages(nn >> 8, pageIndex, maxPageIndex) || IsInCodePages(unchecked((ushort)(nn + 1)) >> 8, pageIndex, maxPageIndex)))
                            return false;
                        len = 4;
                    }
                    else return false;
                }
                else if (ed is 0xA0 or 0xA8 or 0xA1 or 0xA9) len = 2;
                else return false;
            }
            else if (op is 0xDD or 0xFD)
            {
                var op2 = pages.Read(unchecked((ushort)(p + 1)));
                if (op2 == 0xCB)
                {
                    var cbOp = pages.Read(unchecked((ushort)(p + 3)));
                    if (!Z180Timings.IndexCbLegal[cbOp]) return false;
                    len = 4;
                }
                else if (!Z180Timings.IndexLegal[op2] || op2 == 0xE9) return false;
                else if (op2 is 0x21 or 0x2A or 0x36) len = 4;
                else if (op2 == 0x22)
                {
                    var nn = pages.ReadWord(unchecked((ushort)(p + 2)));
                    if (IsInCodePages(nn >> 8, pageIndex, maxPageIndex) || IsInCodePages(unchecked((ushort)(nn + 1)) >> 8, pageIndex, maxPageIndex))
                        return false;
                    len = 4;
                }
                else if (op2 is 0x34 or 0x35 ||
                    (op2 is >= 0x40 and <= 0x7F && ((op2 & 7) == 6 || ((op2 >> 3) & 7) == 6)) ||
                    (op2 is >= 0x80 and <= 0xBF && (op2 & 7) == 6))
                    len = 3;
                else len = 2;
            }
            else if (op is 0x76 or 0xDB or 0xD3 or 0xE9 or 0x10 or 0xCD or 0xC9 or 0xFB
                || (op & 0xC7) == 0xC4 || (op & 0xC7) == 0xC0 || (op & 0xC7) == 0xC7)
            {
                return false;
            }
            else if (op is 0x20 or 0x28 or 0x30 or 0x38)
            {
                var off = (sbyte)pages.Read(unchecked((ushort)(p + 1)));
                var nextPc = unchecked((ushort)(p + 2));
                var subTarget = unchecked((ushort)(nextPc + off));
                if (off <= 0 || subTarget <= nextPc || (subTarget - startPc) > 160 ||
                    !IsInCodePages(subTarget >> 8, pageIndex, maxPageIndex) || (subTarget - entryPc) > 480)
                    return false;
                if (!HasPendingTarget(seenTargets, seenCount, subTarget))
                {
                    if (seenCount >= seenTargets.Length) return false;
                    seenTargets[seenCount++] = subTarget;
                }
                if (subTarget > goalPc) goalPc = subTarget;
                len = 2;
            }
            else if ((op & 0xC7) == 0xC2)
            {
                var nextPc = unchecked((ushort)(p + 3));
                var subTarget = pages.ReadWord(unchecked((ushort)(p + 1)));
                if (subTarget <= nextPc || (subTarget - startPc) > 160 ||
                    !IsInCodePages(subTarget >> 8, pageIndex, maxPageIndex) || (subTarget - entryPc) > 480)
                    return false;
                if (!HasPendingTarget(seenTargets, seenCount, subTarget))
                {
                    if (seenCount >= seenTargets.Length) return false;
                    seenTargets[seenCount++] = subTarget;
                }
                if (subTarget > goalPc) goalPc = subTarget;
                len = 3;
            }
            else if (op == 0x18)
            {
                var off = (sbyte)pages.Read(unchecked((ushort)(p + 1)));
                var nextPc = unchecked((ushort)(p + 2));
                var joinPc = unchecked((ushort)(nextPc + off));
                if (off <= 0 || joinPc <= nextPc || (joinPc - startPc) > 160 ||
                    !IsInCodePages(joinPc >> 8, pageIndex, maxPageIndex) || (joinPc - entryPc) > 480)
                    return false;
                if (!HasPendingTarget(seenTargets, seenCount, nextPc)) return false;
                if (!HasPendingTarget(seenTargets, seenCount, joinPc))
                {
                    if (seenCount >= seenTargets.Length) return false;
                    seenTargets[seenCount++] = joinPc;
                }
                if (joinPc > goalPc) goalPc = joinPc;
                len = 2;
            }
            else if (op == 0xC3)
            {
                var nextPc = unchecked((ushort)(p + 3));
                var joinPc = pages.ReadWord(unchecked((ushort)(p + 1)));
                if (joinPc <= nextPc || (joinPc - startPc) > 160 ||
                    !IsInCodePages(joinPc >> 8, pageIndex, maxPageIndex) || (joinPc - entryPc) > 480)
                    return false;
                if (!HasPendingTarget(seenTargets, seenCount, nextPc)) return false;
                if (!HasPendingTarget(seenTargets, seenCount, joinPc))
                {
                    if (seenCount >= seenTargets.Length) return false;
                    seenTargets[seenCount++] = joinPc;
                }
                if (joinPc > goalPc) goalPc = joinPc;
                len = 3;
            }
            else if (op is 0x32 or 0x22)
            {
                var nn = pages.ReadWord(unchecked((ushort)(p + 1)));
                if (IsInCodePages(nn >> 8, pageIndex, maxPageIndex) || (op == 0x22 && IsInCodePages(unchecked((ushort)(nn + 1)) >> 8, pageIndex, maxPageIndex)))
                    return false;
                len = 3;
            }
            else if (op is 0x01 or 0x11 or 0x21 or 0x31 or 0x3A or 0x2A)
                len = 3;
            else if (op is 0x06 or 0x0E or 0x16 or 0x1E or 0x26 or 0x2E or 0x3E or 0x36
                or 0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xEE or 0xF6 or 0xFE)
                len = 2;
            else
                len = 1;
            p = unchecked((ushort)(p + len));
            count++;
        }
        maxGoalPc = goalPc;
        return p == goalPc && count > 0;
    }

    public Z180TurboBlock Compile(ushort entryPc, PagedMemory pages, uint mmuGeneration)
    {
        var pageIndex = (byte)(entryPc >> 8);
        var slotIndex = entryPc >> 14;
        var maxPageIndex = (pageIndex + 1) <= 255 && (((pageIndex + 1) >> 6) == slotIndex) ? (byte)(pageIndex + 1) : pageIndex;
        var pageVersion = cache.GetPageVersion(entryPc);

        Span<byte> liveFlagsAfter = stackalloc byte[MaxBlockInstructions];
        var codeLen = ScanBlock(entryPc, pageIndex, maxPageIndex, pages, liveFlagsAfter,
            out var readMask, out var writeMask, out var endPageIndex, out var hasConditionalExit,
            out var loopHeaderPc, out var maxInstructions);

        var mainLen = Math.Max(1, codeLen);
        Span<byte> codeBuf = mainLen <= 1024 ? stackalloc byte[mainLen] : new byte[mainLen];
        for (var i = 0; i < mainLen; i++)
            codeBuf[i] = pages.Read(unchecked((ushort)(entryPc + i)));

        var hash = HashBlock(entryPc, codeBuf);
        if (TryFindTemplate(hash, entryPc, codeBuf, out var cached))
            return InstantiateBlock(cached, pageIndex, pageVersion, mmuGeneration);

        lock (CompileLocks[hash & 63])
        {
            if (TryFindTemplate(hash, entryPc, codeBuf, out cached))
                return InstantiateBlock(cached, pageIndex, pageVersion, mmuGeneration);

            var compiled = CompileTemplate(entryPc, pageIndex, maxPageIndex, endPageIndex, pageVersion, pages,
                liveFlagsAfter, readMask, writeMask, hasConditionalExit, loopHeaderPc, maxInstructions, codeBuf);
            if (SharedTemplates.Count < MaxSharedTemplates)
            {
                SharedTemplates.AddOrUpdate(
                    hash,
                    compiled,
                    (_, existing) =>
                    {
                        for (var cur = existing; cur is not null; cur = cur.Next)
                        {
                            if (cur.EntryPC == entryPc && cur.CodeBytes.AsSpan().SequenceEqual(compiled.CodeBytes))
                                return existing;
                        }
                        return new CompiledTemplate
                        {
                            EntryPC = compiled.EntryPC,
                            EndPageIndex = compiled.EndPageIndex,
                            CodeBytes = compiled.CodeBytes,
                            Runner = compiled.Runner,
                            MaxCycles = compiled.MaxCycles,
                            MaxInstructions = compiled.MaxInstructions,
                            IsDynamicPc = compiled.IsDynamicPc,
                            FallthroughPC = compiled.FallthroughPC,
                            HasBranchTarget = compiled.HasBranchTarget,
                            BranchTargetPC = compiled.BranchTargetPC,
                            Next = existing
                        };
                    });
            }
            return InstantiateBlock(compiled, pageIndex, pageVersion, mmuGeneration);
        }
    }

    private static ulong HashBlock(ushort entryPc, ReadOnlySpan<byte> code)
    {
        var h = 14695981039346656037UL;
        h = (h ^ (byte)entryPc) * 1099511628211UL;
        h = (h ^ (byte)(entryPc >> 8)) * 1099511628211UL;
        h = (h ^ (ulong)code.Length) * 1099511628211UL;
        for (var i = 0; i < code.Length; i++)
            h = (h ^ code[i]) * 1099511628211UL;
        return h;
    }

    private static bool TryFindTemplate(ulong hash, ushort entryPc, ReadOnlySpan<byte> code, out CompiledTemplate template)
    {
        if (SharedTemplates.TryGetValue(hash, out var head))
        {
            for (var cur = head; cur is not null; cur = cur.Next)
            {
                if (cur.EntryPC == entryPc && cur.CodeBytes.AsSpan().SequenceEqual(code))
                {
                    template = cur;
                    return true;
                }
            }
        }
        template = null!;
        return false;
    }

    private Z180TurboBlock InstantiateBlock(CompiledTemplate t, byte pageIndex, uint pageVersion, uint mmuGeneration)
    {
        var versions = cache.pageVersions;
        var block = new Z180TurboBlock
        {
            EntryPC = t.EntryPC,
            PageIndex = pageIndex,
            EndPageIndex = t.EndPageIndex,
            PageVersion = pageVersion,
            EndPageVersion = versions[t.EndPageIndex],
            MmuGeneration = mmuGeneration,
            Runner = t.Runner,
            MaxCycles = t.MaxCycles,
            MaxInstructions = t.MaxInstructions,
            IsDynamicPc = t.IsDynamicPc,
            FallthroughPC = t.FallthroughPC,
            HasBranchTarget = t.HasBranchTarget,
            BranchTargetPC = t.BranchTargetPC
        };
        if (!t.IsDynamicPc && t.FallthroughPC == t.EntryPC) block.NextBlock = block;
        if (t.HasBranchTarget && t.BranchTargetPC == t.EntryPC) block.BranchBlock = block;
        return block;
    }

    private static int ScanBlock(ushort entryPc, byte pageIndex, byte maxPageIndex, PagedMemory pages,
        Span<byte> liveFlagsAfter, out int readMask, out int writeMask, out byte endPageIndex,
        out bool hasConditionalExit, out int loopHeaderPc, out int maxInstructions)
    {
        Span<byte> read = stackalloc byte[MaxBlockInstructions];
        Span<byte> written = stackalloc byte[MaxBlockInstructions];
        Span<ushort> instrPcs = stackalloc ushort[MaxBlockInstructions];
        Span<bool> isControlBoundary = stackalloc bool[MaxBlockInstructions];
        Span<bool> inOpenForward = stackalloc bool[MaxBlockInstructions];
        Span<ushort> pendingTargets = stackalloc ushort[16];
        var pendingCount = 0;
        ushort maxPendingTarget = 0;
        var pc = entryPc;
        var count = 0;
        var stop = false;
        var maxBytes = 0;
        var forwardHops = 0;
        var condExit = false;
        int rm = 0, wm = 0;
        loopHeaderPc = -1;
        var loopHeaderIdx = -1;

        while (!stop && count < MaxBlockInstructions)
        {
            if (count > 0 && pendingCount == 0 && (!IsInCodePages(pc >> 8, pageIndex, maxPageIndex) || pc < entryPc || (pc - entryPc) > 480))
                break;
            var hitMerge = RemovePendingTarget(pendingTargets, ref pendingCount, pc);
            if (pendingCount == 0) maxPendingTarget = 0;
            instrPcs[count] = pc;
            isControlBoundary[count] = hitMerge;
            inOpenForward[count] = pendingCount > 0;
            var offset = (ushort)(pc - entryPc);
            var op = pages.Read(pc);
            if (offset + 1 > maxBytes) maxBytes = offset + 1;
            byte r = AllFlags, w = 0;

            if (op == 0xCB)
            {
                var cb = pages.Read(unchecked((ushort)(pc + 1)));
                if (offset + 2 > maxBytes) maxBytes = offset + 2;
                if (Z180Timings.Cb[cb] == 0) // SLL -> TRAP
                {
                    pc = unchecked((ushort)(pc + 2));
                    r = AllFlags; w = 0;
                    rm |= RegSP | RegPages; wm |= RegSP | RegWZ | RegQ;
                    condExit = true; stop = true;
                }
                else
                {
                    pc = unchecked((ushort)(pc + 2));
                    var x = cb >> 6;
                    var z = cb & 7;
                    var rb = RegBit(z);
                    rm |= rb;
                    if (x != 1 && z != 6) wm |= rb;
                    if (z == 6 && x != 1) { rm |= RegSmc; condExit = true; }
                    if (x == 1)
                    {
                        r = 0; w = AllFlags;
                        rm |= RegF | (z == 6 ? RegWZ : 0);
                        wm |= RegF | RegQ;
                    }
                    else if (x is 2 or 3) { r = 0; w = 0; wm |= RegQ; }
                    else { r = (byte)Z180TurboHelper.Carry; w = AllFlags; rm |= RegF; wm |= RegF | RegQ; }
                }
            }
            else if (op == 0xED)
            {
                var ed = pages.Read(unchecked((ushort)(pc + 1)));
                if (offset + 2 > maxBytes) maxBytes = offset + 2;
                if (Z180Timings.Ed[ed] == 0)
                {
                    pc = unchecked((ushort)(pc + 2));
                    r = AllFlags; w = 0;
                    rm |= RegSP | RegPages; wm |= RegSP | RegWZ | RegQ;
                    condExit = true; stop = true;
                }
                else if (ed is 0x76 or 0x83 or 0x8B or 0x93 or 0x9B or 0xA2 or 0xA3 or 0xAA or 0xAB or 0xB2 or 0xB3 or 0xBA or 0xBB)
                {
                    if (count > 0) break;
                    read[count] = AllFlags; written[count] = 0; count++;
                    condExit = true;
                    break;
                }
                else if (ed is 0xB0 or 0xB8 or 0xB1 or 0xB9)
                {
                    if (count > 0) break;
                    pc = unchecked((ushort)(pc + 2));
                    read[count] = AllFlags; written[count] = 0;
                    rm |= AllCoreRegs | RegPages; wm |= AllCoreRegs;
                    condExit = true;
                    count++;
                    maxBytes = Math.Max(maxBytes, (ushort)(pc - entryPc));
                    break;
                }
                else
                {
                    pc = unchecked((ushort)(pc + 2));
                    var x = ed >> 6;
                    var y = (ed >> 3) & 7;
                    var z = ed & 7;
                    if (x == 0)
                    {
                        if (z == 0) // IN0 r,(n)
                        {
                            pc = unchecked((ushort)(pc + 1));
                            r = AllFlags; w = AllFlags; condExit = true;
                            rm |= RegF | RegPorts; wm |= RegF | RegQ | (y == 6 ? 0 : RegBit(y));
                        }
                        else if (z == 1) // OUT0 (n),r
                        {
                            pc = unchecked((ushort)(pc + 1));
                            r = AllFlags; w = 0; condExit = true;
                            rm |= RegPorts | RegBit(y); wm |= RegQ;
                        }
                        else // TST r / TST (HL)
                        {
                            r = 0; w = AllFlags;
                            rm |= RegA | (y == 6 ? (RegH | RegL | RegPages) : RegBit(y));
                            wm |= RegF | RegQ;
                        }
                    }
                    else if (ed is 0x4C or 0x5C or 0x6C or 0x7C) // MLT
                    {
                        r = 0; w = 0;
                        var pb = PairBit((ed >> 4) & 3);
                        rm |= pb; wm |= pb | RegQ;
                    }
                    else if (ed == 0x64) // TST n
                    {
                        pc = unchecked((ushort)(pc + 1));
                        r = 0; w = AllFlags;
                        rm |= RegA; wm |= RegF | RegQ;
                    }
                    else if (ed == 0x74) // TSTIO n
                    {
                        pc = unchecked((ushort)(pc + 1));
                        r = AllFlags; w = AllFlags; condExit = true;
                        rm |= RegC | RegPorts; wm |= RegF | RegQ;
                    }
                    else if (x == 1)
                    {
                        if (z == 0) { r = AllFlags; w = AllFlags; condExit = true; rm |= RegB | RegC | RegF | RegPorts; wm |= RegF | RegQ | RegWZ | RegBit(y); }
                        else if (z == 1) { r = AllFlags; w = 0; condExit = true; rm |= RegB | RegC | RegPorts | RegBit(y); wm |= RegQ | RegWZ; }
                        else if (z == 2) { r = Z180TurboHelper.Carry; w = AllFlags; var pb = PairBit(y >> 1); rm |= RegH | RegL | pb | RegF; wm |= RegH | RegL | RegF | RegWZ | RegQ; }
                        else if (z == 3)
                        {
                            var nn = pages.ReadWord(pc);
                            pc = unchecked((ushort)(pc + 2));
                            r = 0; w = 0;
                            var pb = PairBit(y >> 1);
                            rm |= RegPages; wm |= RegWZ | RegQ;
                            if ((y & 1) == 0)
                            {
                                rm |= pb;
                                if (IsInCodePages(nn >> 8, pageIndex, maxPageIndex) || IsInCodePages(unchecked((ushort)(nn + 1)) >> 8, pageIndex, maxPageIndex))
                                    stop = true;
                            }
                            else wm |= pb;
                        }
                        else if (z == 4) { r = 0; w = AllFlags; rm |= RegA; wm |= RegA | RegF | RegQ; }
                        else if (z == 5) { r = AllFlags; w = 0; rm |= RegSP | RegPages; wm |= RegSP | RegWZ | RegQ; condExit = true; stop = true; }
                        else if (z == 6) { r = 0; w = 0; wm |= RegQ; }
                        else // z == 7
                        {
                            if (y == 0) { r = 0; w = 0; rm |= RegA; wm |= RegQ; }
                            else if (y == 1) { r = 0; w = 0; rm |= RegA; wm |= RegQ; }
                            else if (y is 2 or 3) { r = (byte)Z180TurboHelper.Carry; w = AllFlags; rm |= RegF; wm |= RegA | RegF | RegQ; }
                            else if (y is 4 or 5) { r = (byte)Z180TurboHelper.Carry; w = AllFlags; rm |= RegA | RegH | RegL | RegF | RegPages | RegSmc; wm |= RegA | RegF | RegWZ | RegQ; condExit = true; }
                        }
                    }
                    else if (ed is 0xA0 or 0xA8) // LDI / LDD
                    {
                        r = AllFlags; w = AllFlags; condExit = true;
                        rm |= RegA | RegB | RegC | RegD | RegE | RegH | RegL | RegF | RegPages | RegSmc;
                        wm |= RegB | RegC | RegD | RegE | RegH | RegL | RegF | RegQ;
                    }
                    else if (ed is 0xA1 or 0xA9) // CPI / CPD
                    {
                        r = (byte)Z180TurboHelper.Carry; w = AllFlags;
                        rm |= RegA | RegB | RegC | RegH | RegL | RegF | RegWZ | RegPages;
                        wm |= RegB | RegC | RegH | RegL | RegF | RegWZ | RegQ;
                    }
                }
            }
            else if (op is 0xDD or 0xFD)
            {
                var op2 = pages.Read(unchecked((ushort)(pc + 1)));
                if (offset + 2 > maxBytes) maxBytes = offset + 2;
                var idxBit = op == 0xDD ? RegIX : RegIY;
                if (op2 == 0xCB)
                {
                    var cbOp = pages.Read(unchecked((ushort)(pc + 3)));
                    if (offset + 4 > maxBytes) maxBytes = offset + 4;
                    pc = unchecked((ushort)(pc + 4));
                    if (!Z180Timings.IndexCbLegal[cbOp])
                    {
                        r = AllFlags; w = 0;
                        rm |= RegSP | RegPages; wm |= RegSP | RegWZ | RegQ;
                        condExit = true; stop = true;
                    }
                    else
                    {
                        var x = cbOp >> 6;
                        rm |= idxBit | RegPages; wm |= RegWZ;
                        if (x != 1) { rm |= RegSmc; condExit = true; }
                        if (x == 1) { r = 0; w = AllFlags; rm |= RegF; wm |= RegF | RegQ; }
                        else if (x is 2 or 3) { r = 0; w = 0; wm |= RegQ; }
                        else { r = (byte)Z180TurboHelper.Carry; w = AllFlags; rm |= RegF; wm |= RegF | RegQ; }
                    }
                }
                else if (!Z180Timings.IndexLegal[op2])
                {
                    pc = unchecked((ushort)(pc + 2));
                    r = AllFlags; w = 0;
                    rm |= RegSP | RegPages; wm |= RegSP | RegWZ | RegQ;
                    condExit = true; stop = true;
                }
                else
                {
                    pc = unchecked((ushort)(pc + 2));
                    if (op2 == 0x21) { pc = unchecked((ushort)(pc + 2)); r = 0; w = 0; wm |= idxBit | RegQ; }
                    else if (op2 == 0x22)
                    {
                        var nn = pages.ReadWord(pc);
                        pc = unchecked((ushort)(pc + 2)); r = 0; w = 0; rm |= idxBit | RegPages; wm |= RegWZ | RegQ;
                        if (IsInCodePages(nn >> 8, pageIndex, maxPageIndex) || IsInCodePages(unchecked((ushort)(nn + 1)) >> 8, pageIndex, maxPageIndex))
                            stop = true;
                    }
                    else if (op2 == 0x2A) { pc = unchecked((ushort)(pc + 2)); r = 0; w = 0; rm |= RegPages; wm |= idxBit | RegWZ | RegQ; }
                    else if (op2 is 0x23 or 0x2B) { r = 0; w = 0; rm |= idxBit; wm |= idxBit | RegQ; }
                    else if (op2 == 0xE5) { r = 0; w = 0; rm |= idxBit | RegSP | RegPages | RegSmc; wm |= RegSP | RegQ; condExit = true; }
                    else if (op2 == 0xE1) { r = 0; w = 0; rm |= RegSP | RegPages; wm |= idxBit | RegSP | RegQ; }
                    else if (op2 == 0xF9) { r = 0; w = 0; rm |= idxBit; wm |= RegSP | RegQ; }
                    else if (op2 == 0xE3) { r = 0; w = 0; rm |= idxBit | RegSP | RegPages | RegSmc; wm |= idxBit | RegWZ | RegQ; condExit = true; }
                    else if (op2 == 0xE9) { r = AllFlags; w = 0; rm |= idxBit; wm |= RegQ; stop = true; }
                    else if (op2 is 0x09 or 0x19 or 0x29 or 0x39)
                    {
                        r = (byte)(Z180TurboHelper.Sign | Z180TurboHelper.Zero | Z180TurboHelper.Parity);
                        w = AllFlags;
                        var p = (op2 >> 4) & 3;
                        rm |= idxBit | RegF | (p == 2 ? idxBit : PairBit(p));
                        wm |= idxBit | RegF | RegWZ | RegQ;
                    }
                    else if (op2 is >= 0x40 and <= 0x7F)
                    {
                        pc = unchecked((ushort)(pc + 1)); r = 0; w = 0;
                        var src = op2 & 7; var dst = (op2 >> 3) & 7;
                        rm |= idxBit | RegPages; wm |= RegWZ | RegQ;
                        if (src == 6) wm |= RegBit(dst); else { rm |= RegBit(src) | RegSmc; condExit = true; }
                    }
                    else if (op2 is >= 0x80 and <= 0xBF)
                    {
                        pc = unchecked((ushort)(pc + 1));
                        var alu = (op2 >> 3) & 7;
                        r = alu is 1 or 3 ? (byte)Z180TurboHelper.Carry : (byte)0;
                        w = AllFlags;
                        rm |= idxBit | RegA | RegF | RegPages;
                        wm |= (alu == 7 ? 0 : RegA) | RegF | RegWZ | RegQ;
                    }
                    else if (op2 == 0x36) { pc = unchecked((ushort)(pc + 2)); r = 0; w = 0; rm |= idxBit | RegPages | RegSmc; wm |= RegWZ | RegQ; condExit = true; }
                    else if (op2 is 0x34 or 0x35) { pc = unchecked((ushort)(pc + 1)); r = (byte)Z180TurboHelper.Carry; w = AllFlags; rm |= idxBit | RegF | RegPages | RegSmc; wm |= RegF | RegWZ | RegQ; condExit = true; }
                }
            }
            else if (op is 0x76 or 0xDB or 0xD3)
            {
                if (count > 0) break;
                read[count] = AllFlags; written[count] = 0; count++;
                condExit = true;
                break;
            }
            else
            {
                pc = unchecked((ushort)(pc + 1));
                if (op == 0xC3)
                {
                    var target = pages.ReadWord(pc);
                    pc = unchecked((ushort)(pc + 2));
                    r = 0; w = 0; wm |= RegWZ | RegQ;
                    if (pendingCount > 0 && HasPendingTarget(pendingTargets, pendingCount, pc) && target > pc && target <= maxPendingTarget)
                    {
                        AddPendingTarget(pendingTargets, ref pendingCount, target);
                        isControlBoundary[count] = true;
                        condExit = true;
                    }
                    else if (pendingCount == 0 && target >= pc && IsInCodePages(pc >> 8, pageIndex, maxPageIndex) && IsInCodePages(target >> 8, pageIndex, maxPageIndex) && (target - entryPc) <= 480 && forwardHops < 2)
                    {
                        var endBeforeJump = (ushort)(pc - entryPc);
                        if (endBeforeJump > maxBytes) maxBytes = endBeforeJump;
                        pc = target;
                        forwardHops++;
                    }
                    else
                    {
                        r = AllFlags; stop = true;
                        if (pendingCount == 0)
                        {
                            for (var k = 0; k <= count; k++)
                                if (!inOpenForward[k] && instrPcs[k] == target) { loopHeaderPc = target; loopHeaderIdx = k; condExit = true; break; }
                        }
                    }
                }
                else if (op == 0x18)
                {
                    var off = (sbyte)pages.Read(pc);
                    pc = unchecked((ushort)(pc + 1));
                    var target = unchecked((ushort)(pc + off));
                    r = 0; w = 0; wm |= RegWZ | RegQ;
                    if (pendingCount > 0 && HasPendingTarget(pendingTargets, pendingCount, pc) && off > 0 && target > pc && target <= maxPendingTarget)
                    {
                        AddPendingTarget(pendingTargets, ref pendingCount, target);
                        isControlBoundary[count] = true;
                        condExit = true;
                    }
                    else if (pendingCount == 0 && off >= 0 && target >= pc && IsInCodePages(pc >> 8, pageIndex, maxPageIndex) && IsInCodePages(target >> 8, pageIndex, maxPageIndex) && (target - entryPc) <= 480 && forwardHops < 2)
                    {
                        var endBeforeJump = (ushort)(pc - entryPc);
                        if (endBeforeJump > maxBytes) maxBytes = endBeforeJump;
                        pc = target;
                        forwardHops++;
                    }
                    else
                    {
                        r = AllFlags; stop = true;
                        if (pendingCount == 0)
                        {
                            for (var k = 0; k <= count; k++)
                                if (!inOpenForward[k] && instrPcs[k] == target) { loopHeaderPc = target; loopHeaderIdx = k; condExit = true; break; }
                        }
                    }
                }
                else if (op == 0xE9) { r = AllFlags; w = 0; rm |= RegH | RegL; wm |= RegQ; stop = true; }
                else if (op is 0x20 or 0x28 or 0x30 or 0x38)
                {
                    var off = (sbyte)pages.Read(pc);
                    pc = unchecked((ushort)(pc + 1));
                    var skipPc = unchecked((ushort)(pc + off));
                    r = AllFlags; w = 0; rm |= RegF; wm |= RegWZ | RegQ; condExit = true;
                    if (pendingCount > 0 && off > 0 && skipPc > pc && skipPc <= maxPendingTarget && pendingCount < 16)
                    {
                        AddPendingTarget(pendingTargets, ref pendingCount, skipPc);
                        isControlBoundary[count] = true;
                    }
                    else if (pendingCount == 0 && off > 0 && CanInlineForwardTo(pc, skipPc, entryPc, pageIndex, maxPageIndex, pages, MaxBlockInstructions - count - 2, out var maxGoal))
                    {
                        AddPendingTarget(pendingTargets, ref pendingCount, skipPc);
                        maxPendingTarget = maxGoal;
                        isControlBoundary[count] = true;
                    }
                    else
                    {
                        stop = true;
                        if (pendingCount == 0)
                        {
                            for (var k = 0; k <= count; k++)
                                if (!inOpenForward[k] && instrPcs[k] == skipPc) { loopHeaderPc = skipPc; loopHeaderIdx = k; break; }
                        }
                    }
                }
                else if ((op & 0xC7) == 0xC2)
                {
                    var target = pages.ReadWord(pc);
                    pc = unchecked((ushort)(pc + 2));
                    r = AllFlags; w = 0; rm |= RegF; wm |= RegWZ | RegQ; condExit = true;
                    if (pendingCount > 0 && target > pc && target <= maxPendingTarget && pendingCount < 16)
                    {
                        AddPendingTarget(pendingTargets, ref pendingCount, target);
                        isControlBoundary[count] = true;
                    }
                    else if (pendingCount == 0 && CanInlineForwardTo(pc, target, entryPc, pageIndex, maxPageIndex, pages, MaxBlockInstructions - count - 2, out var maxGoal))
                    {
                        AddPendingTarget(pendingTargets, ref pendingCount, target);
                        maxPendingTarget = maxGoal;
                        isControlBoundary[count] = true;
                    }
                    else
                    {
                        stop = true;
                        if (pendingCount == 0)
                        {
                            for (var k = 0; k <= count; k++)
                                if (!inOpenForward[k] && instrPcs[k] == target) { loopHeaderPc = target; loopHeaderIdx = k; break; }
                        }
                    }
                }
                else if (op == 0x10)
                {
                    var off = (sbyte)pages.Read(pc);
                    pc = unchecked((ushort)(pc + 1));
                    var target = unchecked((ushort)(pc + off));
                    r = AllFlags; w = 0; rm |= RegB; wm |= RegB | RegWZ | RegQ; condExit = true; stop = true;
                    if (pendingCount == 0)
                    {
                        for (var k = 0; k <= count; k++)
                            if (!inOpenForward[k] && instrPcs[k] == target) { loopHeaderPc = target; loopHeaderIdx = k; break; }
                    }
                }
                else if (op == 0xCD) { pc = unchecked((ushort)(pc + 2)); r = AllFlags; w = 0; rm |= RegSP | RegPages; wm |= RegSP | RegWZ | RegQ; stop = true; }
                else if ((op & 0xC7) == 0xC4) { pc = unchecked((ushort)(pc + 2)); r = AllFlags; w = 0; rm |= RegF | RegSP | RegPages; wm |= RegSP | RegWZ | RegQ; condExit = true; stop = true; }
                else if (op == 0xC9) { r = AllFlags; w = 0; rm |= RegSP | RegPages; wm |= RegSP | RegWZ | RegQ; stop = true; }
                else if ((op & 0xC7) == 0xC0) { r = AllFlags; w = 0; rm |= RegF | RegSP | RegPages; wm |= RegSP | RegWZ | RegQ; condExit = true; stop = true; }
                else if ((op & 0xC7) == 0xC7) { r = AllFlags; w = 0; rm |= RegSP | RegPages; wm |= RegSP | RegWZ | RegQ; stop = true; }
                else if (op == 0xFB) { r = AllFlags; w = 0; wm |= RegQ; stop = true; } // EI ends block
                else if (op is 0x00 or 0xF3) { r = 0; w = 0; wm |= RegQ; }
                else if (op is >= 0x40 and <= 0x7F)
                {
                    var src = op & 7; var dst = (op >> 3) & 7;
                    wm |= RegQ;
                    if (dst == 6) { r = AllFlags; w = 0; condExit = true; rm |= RegH | RegL | RegPages | RegBit(src) | RegSmc; }
                    else if (src == 6) { r = 0; w = 0; rm |= RegH | RegL | RegPages; wm |= RegBit(dst); }
                    else { r = 0; w = 0; rm |= RegBit(src); wm |= RegBit(dst); }
                }
                else if (op is 0x06 or 0x0E or 0x16 or 0x1E or 0x26 or 0x2E or 0x3E) { pc = unchecked((ushort)(pc + 1)); r = 0; w = 0; wm |= RegBit((op >> 3) & 7) | RegQ; }
                else if (op == 0x36) { pc = unchecked((ushort)(pc + 1)); r = AllFlags; w = 0; condExit = true; rm |= RegH | RegL | RegPages | RegSmc; wm |= RegQ; }
                else if (op == 0x02) { r = AllFlags; w = 0; condExit = true; rm |= RegA | RegB | RegC | RegPages | RegSmc; wm |= RegWZ | RegQ; }
                else if (op == 0x12) { r = AllFlags; w = 0; condExit = true; rm |= RegA | RegD | RegE | RegPages | RegSmc; wm |= RegWZ | RegQ; }
                else if (op == 0x0A) { r = 0; w = 0; rm |= RegB | RegC | RegPages; wm |= RegA | RegWZ | RegQ; }
                else if (op == 0x1A) { r = 0; w = 0; rm |= RegD | RegE | RegPages; wm |= RegA | RegWZ | RegQ; }
                else if (op is 0x01 or 0x11 or 0x21 or 0x31) { pc = unchecked((ushort)(pc + 2)); r = 0; w = 0; wm |= PairBit((op >> 4) & 3) | RegQ; }
                else if (op is 0x03 or 0x13 or 0x23 or 0x33 or 0x0B or 0x1B or 0x2B or 0x3B) { r = 0; w = 0; var pb = PairBit((op >> 4) & 3); rm |= pb; wm |= pb | RegQ; }
                else if (op == 0x3A) { pc = unchecked((ushort)(pc + 2)); r = 0; w = 0; rm |= RegPages; wm |= RegA | RegWZ | RegQ; }
                else if (op == 0x2A) { pc = unchecked((ushort)(pc + 2)); r = 0; w = 0; rm |= RegPages; wm |= RegH | RegL | RegWZ | RegQ; }
                else if (op is 0x32 or 0x22)
                {
                    var nn = pages.ReadWord(pc);
                    pc = unchecked((ushort)(pc + 2));
                    r = 0; w = 0;
                    rm |= RegPages | (op == 0x32 ? RegA : (RegH | RegL));
                    wm |= RegWZ | RegQ;
                    if (IsInCodePages(nn >> 8, pageIndex, maxPageIndex) || (op == 0x22 && IsInCodePages(unchecked((ushort)(nn + 1)) >> 8, pageIndex, maxPageIndex)))
                        stop = true;
                }
                else if (op is 0xC5 or 0xD5 or 0xE5 or 0xF5)
                {
                    var p = (op >> 4) & 3;
                    r = p == 3 ? AllFlags : (byte)0; w = 0;
                    rm |= RegSP | RegPages | RegSmc | (p == 3 ? (RegA | RegF) : PairBit(p));
                    wm |= RegSP | RegQ;
                    condExit = true;
                }
                else if (op is 0xC1 or 0xD1 or 0xE1 or 0xF1)
                {
                    var p = (op >> 4) & 3;
                    r = 0; w = p == 3 ? AllFlags : (byte)0;
                    rm |= RegSP | RegPages;
                    wm |= RegSP | RegQ | (p == 3 ? (RegA | RegF) : PairBit(p));
                }
                else if (op == 0xEB) { r = 0; w = 0; rm |= RegD | RegE | RegH | RegL; wm |= RegD | RegE | RegH | RegL | RegQ; }
                else if (op == 0xD9) { r = 0; w = 0; rm |= RegB | RegC | RegD | RegE | RegH | RegL; wm |= RegB | RegC | RegD | RegE | RegH | RegL | RegQ; }
                else if (op == 0x08) { r = AllFlags; w = 0; rm |= RegA | RegF; wm |= RegA | RegF | RegQ; }
                else if (op == 0xE3) { r = 0; w = 0; rm |= RegSP | RegH | RegL | RegPages | RegSmc; wm |= RegH | RegL | RegWZ | RegQ; condExit = true; }
                else if (op == 0xF9) { r = 0; w = 0; rm |= RegH | RegL; wm |= RegSP | RegQ; }
                else if (op is 0x34 or 0x35) { r = AllFlags; w = AllFlags; condExit = true; rm |= RegH | RegL | RegF | RegPages | RegSmc; wm |= RegF | RegQ; }
                else if (op is 0x04 or 0x0C or 0x14 or 0x1C or 0x24 or 0x2C or 0x3C
                    or 0x05 or 0x0D or 0x15 or 0x1D or 0x25 or 0x2D or 0x3D)
                {
                    r = (byte)Z180TurboHelper.Carry; w = AllFlags;
                    var rb = RegBit((op >> 3) & 7);
                    rm |= rb | RegF; wm |= rb | RegF | RegQ;
                }
                else if (op is >= 0x80 and <= 0xBF)
                {
                    var alu = (op >> 3) & 7;
                    r = alu is 1 or 3 ? (byte)Z180TurboHelper.Carry : (byte)0;
                    w = AllFlags;
                    rm |= (op == 0xAF || op == 0x97 ? 0 : RegA | RegBit(op & 7)) | (alu is 1 or 3 ? RegF : 0);
                    wm |= (alu == 7 ? 0 : RegA) | RegF | RegQ;
                }
                else if (op is 0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xEE or 0xF6 or 0xFE)
                {
                    pc = unchecked((ushort)(pc + 1));
                    var alu = (op >> 3) & 7;
                    r = alu is 1 or 3 ? (byte)Z180TurboHelper.Carry : (byte)0;
                    w = AllFlags;
                    rm |= RegA | (alu is 1 or 3 ? RegF : 0);
                    wm |= (alu == 7 ? 0 : RegA) | RegF | RegQ;
                }
                else if (op is 0x09 or 0x19 or 0x29 or 0x39)
                {
                    r = (byte)(Z180TurboHelper.Sign | Z180TurboHelper.Zero | Z180TurboHelper.Parity);
                    w = AllFlags;
                    rm |= RegH | RegL | PairBit((op >> 4) & 3) | RegF;
                    wm |= RegH | RegL | RegF | RegWZ | RegQ;
                }
                else if (op is 0x07 or 0x0F or 0x17 or 0x1F)
                {
                    r = (byte)(Z180TurboHelper.Sign | Z180TurboHelper.Zero | Z180TurboHelper.Parity | (op is 0x17 or 0x1F ? Z180TurboHelper.Carry : 0));
                    w = AllFlags;
                    rm |= RegA | RegF; wm |= RegA | RegF | RegQ;
                }
                else if (op is 0x37 or 0x3F)
                {
                    // SCF/CCF reads previous Q, A, and F!
                    r = AllFlags; w = AllFlags;
                    rm |= RegA | RegF | RegQ; wm |= RegF | RegQ;
                }
                else if (op == 0x2F)
                {
                    r = (byte)(Z180TurboHelper.Sign | Z180TurboHelper.Zero | Z180TurboHelper.Parity | Z180TurboHelper.Carry);
                    w = AllFlags;
                    rm |= RegA | RegF; wm |= RegA | RegF | RegQ;
                }
                else if (op == 0x27)
                {
                    r = AllFlags; w = AllFlags;
                    rm |= RegA | RegF; wm |= RegA | RegF | RegQ;
                }
            }

            var endOffset = (ushort)(pc - entryPc);
            if (endOffset > maxBytes) maxBytes = endOffset;
            read[count] = r;
            written[count] = w;
            count++;
        }

        byte live = AllFlags;
        for (var i = count - 1; i >= 0; i--)
        {
            if (isControlBoundary[i]) live = AllFlags;
            liveFlagsAfter[i] = live;
            live = isControlBoundary[i] ? AllFlags : (byte)((live & ~written[i]) | read[i]);
        }
        if (loopHeaderIdx >= 0 && loopHeaderIdx < count)
        {
            byte loopLive = AllFlags;
            for (var i = count - 1; i >= loopHeaderIdx; i--)
            {
                liveFlagsAfter[i] |= loopLive;
                loopLive = (byte)((loopLive & ~written[i]) | read[i]);
            }
        }

        readMask = rm;
        writeMask = wm;
        hasConditionalExit = condExit;
        maxInstructions = Math.Max(1, count);
        endPageIndex = maxBytes > 0 ? (byte)(((entryPc + maxBytes - 1) >> 8) & 0xFF) : pageIndex;
        return maxBytes;
    }

    private CompiledTemplate CompileTemplate(ushort entryPc, byte pageIndex, byte maxPageIndex, byte endPageIndex,
        uint pageVersion, PagedMemory pages, ReadOnlySpan<byte> liveFlagsAfter, int readMask, int writeMask,
        bool hasConditionalExit, int loopHeaderPc, int maxInstructions, ReadOnlySpan<byte> codeBuf)
    {
        var dm = new DynamicMethod($"Z180_TB_{entryPc:X4}_{pageVersion}", typeof(Z180TurboBlock),
            [typeof(Z180TurboContext), typeof(Z180TurboBlock)], typeof(Z180TurboCompiler).Module, skipVisibility: true)
        {
            InitLocals = false
        };
        var il = dm.GetILGenerator();

        var activeMask = readMask | writeMask;
        var loadMask = hasConditionalExit ? activeMask : readMask;
        LocalBuilder? localA = (activeMask & RegA) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localB = (activeMask & RegB) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localC = (activeMask & RegC) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localD = (activeMask & RegD) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localE = (activeMask & RegE) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localH = (activeMask & RegH) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localL = (activeMask & RegL) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localSP = (activeMask & RegSP) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localIX = (activeMask & RegIX) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localIY = (activeMask & RegIY) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localF = (activeMask & RegF) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localWZ = (activeMask & RegWZ) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localQ = (activeMask & RegQ) != 0 ? il.DeclareLocal(typeof(int)) : null;
        LocalBuilder? localPages = (activeMask & RegPages) != 0 ? il.DeclareLocal(typeof(PagedMemory)) : null;
        LocalBuilder? localPorts = (activeMask & RegPorts) != 0 ? il.DeclareLocal(typeof(IPagedPortHandler)) : null;
        LocalBuilder? localCache = (activeMask & RegSmc) != 0 ? il.DeclareLocal(typeof(TurboBlockCache)) : null;
        LocalBuilder? localExpectedEpoch = (activeMask & RegSmc) != 0 ? il.DeclareLocal(typeof(uint)) : null;

        var localR = il.DeclareLocal(typeof(int));
        var localTStates = il.DeclareLocal(typeof(long));
        var localInstrs = il.DeclareLocal(typeof(int));
        var localExitPc = il.DeclareLocal(typeof(int));
        var dynamicPcLocal = il.DeclareLocal(typeof(int));

        if ((loadMask & RegA) != 0) EmitLoadField(il, CtxAField, localA!);
        if ((loadMask & RegB) != 0) EmitLoadField(il, CtxBField, localB!);
        if ((loadMask & RegC) != 0) EmitLoadField(il, CtxCField, localC!);
        if ((loadMask & RegD) != 0) EmitLoadField(il, CtxDField, localD!);
        if ((loadMask & RegE) != 0) EmitLoadField(il, CtxEField, localE!);
        if ((loadMask & RegH) != 0) EmitLoadField(il, CtxHField, localH!);
        if ((loadMask & RegL) != 0) EmitLoadField(il, CtxLField, localL!);
        if ((loadMask & RegSP) != 0) EmitLoadField(il, CtxSPField, localSP!);
        if ((loadMask & RegIX) != 0) EmitLoadField(il, CtxIXField, localIX!);
        if ((loadMask & RegIY) != 0) EmitLoadField(il, CtxIYField, localIY!);
        if ((loadMask & RegF) != 0) EmitLoadField(il, CtxFField, localF!);
        if ((loadMask & RegWZ) != 0) EmitLoadField(il, CtxWZField, localWZ!);
        if ((loadMask & RegQ) != 0) EmitLoadField(il, CtxQField, localQ!);
        if (localPages is not null) EmitLoadField(il, CtxPagesField, localPages);
        if (localPorts is not null) EmitLoadField(il, CtxPortsField, localPorts);
        if (localCache is not null)
        {
            EmitLoadField(il, CtxCacheField, localCache);
            il.Emit(OpCodes.Ldloc, localCache);
            il.Emit(OpCodes.Ldfld, CacheCodeEpochField);
            il.Emit(OpCodes.Stloc, localExpectedEpoch!);
        }

        EmitLoadField(il, CtxRField, localR);
        EmitLoadField(il, CtxTStatesField, localTStates);
        EmitLoadField(il, CtxInstructionsRanField, localInstrs);

        var loopTopLabel = il.DefineLabel();
        il.MarkLabel(loopTopLabel);
        var loopHeaderLabel = loopHeaderPc == entryPc ? loopTopLabel : il.DefineLabel();
        var loopHeaderMarked = loopHeaderPc == entryPc;
        var preLoopMaxCycles = 0;

        var pc = entryPc;
        var cycles = 0;
        var instrCount = 0;
        var rDelta = 0;
        var scanIdx = 0;
        var forwardHops = 0;
        var accumulatedMaxCycles = 0;
        var totalInstrsEmitted = 0;
        var terminal = false;
        var isDynamicPc = false;
        var branchTakenLabel = il.DefineLabel();
        var portDeniedLabel = il.DefineLabel();
        var hasPortDenied = false;
        var ioExitLabel = il.DefineLabel();
        var hasIoExit = false;
        ushort fallthroughPc = entryPc;
        ushort branchTargetPc = 0;
        var hasBranch = false;
        var branchExtra = 0;
        var isCallBranch = false;
        var isRetBranch = false;
        var hasRepeatLoop = false;
        var samePageSmcStop = false;
        List<(Label Label, int Cycles, int Instrs, int RDelta, ushort NextPc)>? smcExits = null;
        Span<ushort> pendingTargets = stackalloc ushort[16];
        var pendingLabels = new Label[16];
        var pendingCount = 0;
        ushort maxPendingTarget = 0;

        void FlushR(int extra = 0)
        {
            var totalR = rDelta + extra;
            if (totalR == 0) return;
            EmitAdvanceRLocal(il, localR, totalR);
            rDelta = 0;
        }

        void FlushCyclesAndInstrs()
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
        }

        void EmitSmcEpochCheck(ushort nextPc)
        {
            var smcLbl = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, localCache!);
            il.Emit(OpCodes.Ldfld, CacheCodeEpochField);
            il.Emit(OpCodes.Ldloc, localExpectedEpoch!);
            il.Emit(OpCodes.Bne_Un, smcLbl);
            (smcExits ??= []).Add((smcLbl, cycles, instrCount, rDelta, nextPc));
        }

        Label GetOrAddPendingLabel(Span<ushort> targets, Label[] labels, ref int pCount, ushort target)
        {
            for (var i = 0; i < pCount; i++)
                if (targets[i] == target) return labels[i];
            var lbl = il.DefineLabel();
            targets[pCount] = target;
            labels[pCount] = lbl;
            pCount++;
            return lbl;
        }

        while (!terminal && scanIdx < MaxBlockInstructions)
        {
            if (scanIdx > 0 && pendingCount == 0 && (!IsInCodePages(pc >> 8, pageIndex, maxPageIndex) || pc < entryPc || (pc - entryPc) > 480))
                break;

            var instrPc = pc;
            for (var pi = 0; pi < pendingCount; pi++)
            {
                if (pendingTargets[pi] == instrPc)
                {
                    FlushR();
                    FlushCyclesAndInstrs();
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
                FlushR();
                if (cycles != 0)
                {
                    il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cycles); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
                }
                if (instrCount != 0)
                {
                    il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, instrCount); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs);
                }
                preLoopMaxCycles = accumulatedMaxCycles + cycles;
                accumulatedMaxCycles = 0;
                cycles = 0;
                instrCount = 0;
                il.MarkLabel(loopHeaderLabel);
                loopHeaderMarked = true;
            }

            var liveFlags = liveFlagsAfter[scanIdx];
            var opcode = pages.Read(pc);

            if (opcode == 0xCB)
            {
                var cbOp = pages.Read(unchecked((ushort)(pc + 1)));
                pc = unchecked((ushort)(pc + 2));
                var cbCycles = Z180Timings.Cb[cbOp];
                if (cbCycles == 0) // SLL -> TRAP
                {
                    instrCount++; scanIdx++; totalInstrsEmitted++;
                    FlushR(2);
                    FlushCyclesAndInstrs();
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, 13); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stfld, CtxTStatesField);
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
                    EmitSaveLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF, localWZ, localQ, localR);
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4, (int)instrPc); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Call, ExecuteTrapMethod);
                    // Reload modified state (SP, IFF1, IFF2, WZ, Q)
                    EmitLoadField(il, CtxTStatesField, localTStates);
                    EmitLoadField(il, CtxInstructionsRanField, localInstrs);
                    if (localSP is not null) EmitLoadField(il, CtxSPField, localSP);
                    if (localWZ is not null) EmitLoadField(il, CtxWZField, localWZ);
                    if (localQ is not null) EmitLoadField(il, CtxQField, localQ);
                    fallthroughPc = 0x0000;
                    samePageSmcStop = true;
                    terminal = true;
                    break;
                }
                instrCount++; scanIdx++; totalInstrsEmitted++;
                rDelta += 2;
                cycles += cbCycles;
                var writesMem = (cbOp >> 6) != 1 && (cbOp & 7) == 6;
                CompileCb(il, cbOp, localA!, localB!, localC!, localD!, localE!, localH!, localL!, localF!, localWZ!, localQ!, localPages!);
                if (writesMem) EmitSmcEpochCheck(pc);
                continue;
            }

            if (opcode == 0xED)
            {
                var edOp = pages.Read(unchecked((ushort)(pc + 1)));
                var edBaseCycles = Z180Timings.Ed[edOp];
                if (edBaseCycles == 0)
                {
                    pc = unchecked((ushort)(pc + 2));
                    instrCount++; scanIdx++; totalInstrsEmitted++;
                    FlushR(2);
                    FlushCyclesAndInstrs();
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, 13); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stfld, CtxTStatesField);
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
                    EmitSaveLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF, localWZ, localQ, localR);
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4, (int)instrPc); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Call, ExecuteTrapMethod);
                    EmitLoadField(il, CtxTStatesField, localTStates);
                    EmitLoadField(il, CtxInstructionsRanField, localInstrs);
                    if (localSP is not null) EmitLoadField(il, CtxSPField, localSP);
                    if (localWZ is not null) EmitLoadField(il, CtxWZField, localWZ);
                    if (localQ is not null) EmitLoadField(il, CtxQField, localQ);
                    fallthroughPc = 0x0000;
                    samePageSmcStop = true;
                    terminal = true;
                    break;
                }

                if (edOp is 0x76 or 0x83 or 0x8B or 0x93 or 0x9B or 0xA2 or 0xA3 or 0xAA or 0xAB or 0xB2 or 0xB3 or 0xBA or 0xBB)
                {
                    if (scanIdx > 0) { fallthroughPc = instrPc; terminal = true; break; }
                    FlushR();
                    hasPortDenied = true;
                    il.Emit(OpCodes.Ldc_I4, (int)instrPc);
                    il.Emit(OpCodes.Stloc, localExitPc);
                    il.Emit(OpCodes.Br, portDeniedLabel);
                    terminal = true;
                    break;
                }

                if (edOp is 0xB0 or 0xB8 or 0xB1 or 0xB9)
                {
                    if (scanIdx > 0) { fallthroughPc = instrPc; terminal = true; break; }
                    pc = unchecked((ushort)(pc + 2));
                    hasRepeatLoop = true;
                    FlushR();
                    // Save full state into ctx before calling FastLdir/FastLddr/FastCpir/FastCpdr
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Stfld, CtxTStatesField);
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
                    EmitSaveLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF, localWZ, localQ, localR);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldc_I4, (int)instrPc);
                    il.Emit(OpCodes.Conv_U2);
                    il.Emit(OpCodes.Ldc_I4, (int)pc);
                    il.Emit(OpCodes.Conv_U2);
                    il.Emit(OpCodes.Call, edOp == 0xB0 ? FastLdirMethod : edOp == 0xB8 ? FastLddrMethod : edOp == 0xB1 ? FastCpirMethod : FastCpdrMethod);
                    il.Emit(OpCodes.Stloc, dynamicPcLocal);
                    // Reload registers updated by helper
                    EmitLoadField(il, CtxTStatesField, localTStates);
                    EmitLoadField(il, CtxInstructionsRanField, localInstrs);
                    EmitLoadField(il, CtxRField, localR);
                    if (localB is not null) EmitLoadField(il, CtxBField, localB);
                    if (localC is not null) EmitLoadField(il, CtxCField, localC);
                    if (localD is not null) EmitLoadField(il, CtxDField, localD);
                    if (localE is not null) EmitLoadField(il, CtxEField, localE);
                    if (localH is not null) EmitLoadField(il, CtxHField, localH);
                    if (localL is not null) EmitLoadField(il, CtxLField, localL);
                    if (localF is not null) EmitLoadField(il, CtxFField, localF);
                    if (localWZ is not null) EmitLoadField(il, CtxWZField, localWZ);
                    if (localQ is not null) EmitLoadField(il, CtxQField, localQ);
                    isDynamicPc = true;
                    terminal = true;
                    break;
                }

                pc = unchecked((ushort)(pc + 2));
                instrCount++; scanIdx++; totalInstrsEmitted++;
                var edWritesMem = edOp is 0x67 or 0x6F or 0xA0 or 0xA8;
                var edCyc = CompileEd(il, edOp, instrPc, cycles, instrCount, rDelta,
                    localTStates, localInstrs, localExitPc, portDeniedLabel, ref hasPortDenied,
                    ioExitLabel, ref hasIoExit,
                    ref pc, pages,
                    localA!, localB!, localC!, localD!, localE!, localH!, localL!, localSP!, localF!, localWZ!, localQ!, localR,
                    localPages!, localPorts!, liveFlags, pageIndex, maxPageIndex,
                    ref terminal, ref fallthroughPc, ref isDynamicPc, dynamicPcLocal, out var handledR);
                cycles += edCyc;
                if (handledR) rDelta = 0;
                else rDelta += 2;
                if (terminal && !isDynamicPc) { fallthroughPc = pc; samePageSmcStop = true; }
                if (!terminal && edWritesMem) EmitSmcEpochCheck(pc);
                continue;
            }

            if (opcode is 0xDD or 0xFD)
            {
                var isIx = opcode == 0xDD;
                var idxLocal = (isIx ? localIX : localIY)!;
                var op2 = pages.Read(unchecked((ushort)(pc + 1)));
                if (op2 == 0xCB)
                {
                    var disp = (sbyte)pages.Read(unchecked((ushort)(pc + 2)));
                    var cbOp = pages.Read(unchecked((ushort)(pc + 3)));
                    pc = unchecked((ushort)(pc + 4));
                    if (!Z180Timings.IndexCbLegal[cbOp])
                    {
                        instrCount++; scanIdx++; totalInstrsEmitted++;
                        FlushR(2);
                        FlushCyclesAndInstrs();
                        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, 16); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stfld, CtxTStatesField);
                        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
                        EmitSaveLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF, localWZ, localQ, localR);
                        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4, (int)instrPc); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Call, ExecuteTrapMethod);
                        EmitLoadField(il, CtxTStatesField, localTStates);
                        EmitLoadField(il, CtxInstructionsRanField, localInstrs);
                        if (localSP is not null) EmitLoadField(il, CtxSPField, localSP);
                        if (localWZ is not null) EmitLoadField(il, CtxWZField, localWZ);
                        if (localQ is not null) EmitLoadField(il, CtxQField, localQ);
                        fallthroughPc = 0x0000;
                        samePageSmcStop = true;
                        terminal = true;
                        break;
                    }
                    instrCount++; scanIdx++; totalInstrsEmitted++;
                    rDelta += 2;
                    cycles += Z180Timings.IndexCb[cbOp];
                    var addrLocal = il.DeclareLocal(typeof(ushort));
                    il.Emit(OpCodes.Ldloc, idxLocal);
                    if (disp != 0) { il.Emit(OpCodes.Ldc_I4, (int)disp); il.Emit(OpCodes.Add); }
                    il.Emit(OpCodes.Conv_U2);
                    il.Emit(OpCodes.Stloc, addrLocal);
                    il.Emit(OpCodes.Ldloc, addrLocal); il.Emit(OpCodes.Stloc, localWZ!);
                    CompileIndexCb(il, cbOp, addrLocal, localF!, localWZ!, localQ!, localPages!);
                    if ((cbOp >> 6) != 1) EmitSmcEpochCheck(pc);
                    continue;
                }
                if (!Z180Timings.IndexLegal[op2])
                {
                    pc = unchecked((ushort)(pc + 2));
                    instrCount++; scanIdx++; totalInstrsEmitted++;
                    FlushR(2);
                    FlushCyclesAndInstrs();
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, 13); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stfld, CtxTStatesField);
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
                    EmitSaveLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF, localWZ, localQ, localR);
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4, (int)instrPc); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Call, ExecuteTrapMethod);
                    EmitLoadField(il, CtxTStatesField, localTStates);
                    EmitLoadField(il, CtxInstructionsRanField, localInstrs);
                    if (localSP is not null) EmitLoadField(il, CtxSPField, localSP);
                    if (localWZ is not null) EmitLoadField(il, CtxWZField, localWZ);
                    if (localQ is not null) EmitLoadField(il, CtxQField, localQ);
                    fallthroughPc = 0x0000;
                    samePageSmcStop = true;
                    terminal = true;
                    break;
                }

                pc = unchecked((ushort)(pc + 2));
                instrCount++; scanIdx++; totalInstrsEmitted++;
                rDelta += 2;
                cycles += Z180Timings.Index[op2];
                CompileIndex(il, op2, ref pc, pages, localA!, localB!, localC!, localD!, localE!, localH!, localL!, localSP!, idxLocal, localF!, localWZ!, localQ!, localPages!, pageIndex, maxPageIndex, ref terminal, ref fallthroughPc, ref isDynamicPc, dynamicPcLocal, liveFlags, out var idxWritesDynamicMem);
                if (terminal && !isDynamicPc) { fallthroughPc = pc; samePageSmcStop = true; }
                if (!terminal && idxWritesDynamicMem) EmitSmcEpochCheck(pc);
                continue;
            }

            if (opcode is 0x76 or 0xDB or 0xD3)
            {
                if (scanIdx > 0) { fallthroughPc = instrPc; terminal = true; break; }
                FlushR();
                hasPortDenied = true;
                il.Emit(OpCodes.Ldc_I4, (int)instrPc);
                il.Emit(OpCodes.Stloc, localExitPc);
                il.Emit(OpCodes.Br, portDeniedLabel);
                terminal = true;
                break;
            }

            pc = unchecked((ushort)(pc + 1));
            instrCount++; scanIdx++; totalInstrsEmitted++;
            rDelta += 1;

            if (opcode == 0xC3)
            {
                var target = pages.ReadWord(pc);
                pc = unchecked((ushort)(pc + 2));
                cycles += 9;
                il.Emit(OpCodes.Ldc_I4, (int)target); il.Emit(OpCodes.Stloc, localWZ!);
                EmitZeroQ(il, localQ);
                if (pendingCount > 0 && HasPendingTarget(pendingTargets, pendingCount, pc) && target > pc && target <= maxPendingTarget)
                {
                    FlushR();
                    FlushCyclesAndInstrs();
                    var joinLbl = GetOrAddPendingLabel(pendingTargets, pendingLabels, ref pendingCount, target);
                    il.Emit(OpCodes.Br, joinLbl);
                    continue;
                }
                if (pendingCount == 0 && target >= pc && IsInCodePages(pc >> 8, pageIndex, maxPageIndex) && IsInCodePages(target >> 8, pageIndex, maxPageIndex) && (target - entryPc) <= 480 && forwardHops < 2)
                {
                    pc = target;
                    forwardHops++;
                    continue;
                }
                fallthroughPc = target; terminal = true; break;
            }

            if (opcode == 0x18)
            {
                var off = (sbyte)pages.Read(pc);
                pc = unchecked((ushort)(pc + 1));
                var target = unchecked((ushort)(pc + off));
                cycles += 8;
                il.Emit(OpCodes.Ldc_I4, (int)target); il.Emit(OpCodes.Stloc, localWZ!);
                EmitZeroQ(il, localQ);
                if (pendingCount > 0 && HasPendingTarget(pendingTargets, pendingCount, pc) && off > 0 && target > pc && target <= maxPendingTarget)
                {
                    FlushR();
                    FlushCyclesAndInstrs();
                    var joinLbl = GetOrAddPendingLabel(pendingTargets, pendingLabels, ref pendingCount, target);
                    il.Emit(OpCodes.Br, joinLbl);
                    continue;
                }
                if (pendingCount == 0 && off >= 0 && target >= pc && IsInCodePages(pc >> 8, pageIndex, maxPageIndex) && IsInCodePages(target >> 8, pageIndex, maxPageIndex) && (target - entryPc) <= 480 && forwardHops < 2)
                {
                    pc = target;
                    forwardHops++;
                    continue;
                }
                fallthroughPc = target; terminal = true; break;
            }

            if (opcode == 0xE9)
            {
                cycles += 3;
                EmitZeroQ(il, localQ);
                EmitGetWord(il, localH!, localL!);
                il.Emit(OpCodes.Stloc, dynamicPcLocal);
                isDynamicPc = true; terminal = true; break;
            }

            if (opcode is 0x20 or 0x28 or 0x30 or 0x38)
            {
                var cc = (opcode >> 3) & 3;
                var off = (sbyte)pages.Read(pc);
                pc = unchecked((ushort)(pc + 1));
                var target = unchecked((ushort)(pc + off));
                EmitZeroQ(il, localQ);
                var canForward = false;
                if (pendingCount > 0 && off > 0 && target > pc && target <= maxPendingTarget && pendingCount < 16)
                    canForward = true;
                else if (pendingCount == 0 && off > 0 && CanInlineForwardTo(pc, target, entryPc, pageIndex, maxPageIndex, pages, MaxBlockInstructions - scanIdx - 1, out var maxGoal))
                {
                    maxPendingTarget = maxGoal;
                    canForward = true;
                }
                if (canForward)
                {
                    cycles += 6;
                    FlushR();
                    FlushCyclesAndInstrs();
                    accumulatedMaxCycles += 2;
                    var tgtLbl = GetOrAddPendingLabel(pendingTargets, pendingLabels, ref pendingCount, target);
                    var notTaken = il.DefineLabel();
                    EmitBranchCondition(il, cc ^ 1, localF!, notTaken);
                    il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4_2); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
                    il.Emit(OpCodes.Ldc_I4, (int)target); il.Emit(OpCodes.Stloc, localWZ!);
                    il.Emit(OpCodes.Br, tgtLbl);
                    il.MarkLabel(notTaken);
                    continue;
                }
                branchTargetPc = target;
                fallthroughPc = pc;
                hasBranch = true; branchExtra = 2; terminal = true; cycles += 6;
                FlushR();
                EmitBranchCondition(il, cc, localF!, branchTakenLabel);
                break;
            }

            if ((opcode & 0xC7) == 0xC2)
            {
                var cc = (opcode >> 3) & 7;
                var target = pages.ReadWord(pc);
                pc = unchecked((ushort)(pc + 2));
                il.Emit(OpCodes.Ldc_I4, (int)target); il.Emit(OpCodes.Stloc, localWZ!);
                EmitZeroQ(il, localQ);
                var canForward = false;
                if (pendingCount > 0 && target > pc && target <= maxPendingTarget && pendingCount < 16)
                    canForward = true;
                else if (pendingCount == 0 && CanInlineForwardTo(pc, target, entryPc, pageIndex, maxPageIndex, pages, MaxBlockInstructions - scanIdx - 1, out var maxGoal))
                {
                    maxPendingTarget = maxGoal;
                    canForward = true;
                }
                if (canForward)
                {
                    cycles += 6;
                    FlushR();
                    FlushCyclesAndInstrs();
                    accumulatedMaxCycles += 3;
                    var tgtLbl = GetOrAddPendingLabel(pendingTargets, pendingLabels, ref pendingCount, target);
                    var notTaken = il.DefineLabel();
                    EmitBranchCondition(il, cc ^ 1, localF!, notTaken);
                    il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4_3); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
                    il.Emit(OpCodes.Br, tgtLbl);
                    il.MarkLabel(notTaken);
                    continue;
                }
                branchTargetPc = target;
                fallthroughPc = pc;
                hasBranch = true; branchExtra = 3; terminal = true; cycles += 6;
                FlushR();
                EmitBranchCondition(il, cc, localF!, branchTakenLabel);
                break;
            }

            if (opcode == 0x10)
            {
                var off = (sbyte)pages.Read(pc);
                pc = unchecked((ushort)(pc + 1));
                branchTargetPc = unchecked((ushort)(pc + off));
                fallthroughPc = pc;
                hasBranch = true; branchExtra = 2; terminal = true; cycles += 7;
                EmitZeroQ(il, localQ);
                il.Emit(OpCodes.Ldloc, localB!); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Sub);
                il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, localB!);
                FlushR();
                il.Emit(OpCodes.Ldloc, localB!); il.Emit(OpCodes.Brtrue, branchTakenLabel);
                break;
            }

            if (opcode == 0xCD)
            {
                var target = pages.ReadWord(pc);
                pc = unchecked((ushort)(pc + 2));
                cycles += 16;
                il.Emit(OpCodes.Ldc_I4, (int)target); il.Emit(OpCodes.Stloc, localWZ!);
                EmitZeroQ(il, localQ);
                EmitPushWord(il, localSP!, pc, localPages!);
                fallthroughPc = target; terminal = true; break;
            }

            if ((opcode & 0xC7) == 0xC4)
            {
                var cc = (opcode >> 3) & 7;
                branchTargetPc = pages.ReadWord(pc);
                pc = unchecked((ushort)(pc + 2));
                fallthroughPc = pc;
                il.Emit(OpCodes.Ldc_I4, (int)branchTargetPc); il.Emit(OpCodes.Stloc, localWZ!);
                EmitZeroQ(il, localQ);
                hasBranch = true; branchExtra = 10; isCallBranch = true; terminal = true; cycles += 6;
                FlushR();
                EmitBranchCondition(il, cc, localF!, branchTakenLabel);
                break;
            }

            if (opcode == 0xC9)
            {
                cycles += 9;
                EmitZeroQ(il, localQ);
                EmitPopWord(il, localSP!, localPages!);
                il.Emit(OpCodes.Stloc, dynamicPcLocal);
                il.Emit(OpCodes.Ldloc, dynamicPcLocal); il.Emit(OpCodes.Stloc, localWZ!);
                isDynamicPc = true; terminal = true; break;
            }

            if ((opcode & 0xC7) == 0xC0)
            {
                var cc = (opcode >> 3) & 7;
                fallthroughPc = pc;
                EmitZeroQ(il, localQ);
                hasBranch = true; branchExtra = 5; isRetBranch = true; terminal = true; cycles += 5;
                FlushR();
                EmitBranchCondition(il, cc, localF!, branchTakenLabel);
                break;
            }

            if ((opcode & 0xC7) == 0xC7)
            {
                var target = (ushort)(opcode & 0x38);
                cycles += 11;
                il.Emit(OpCodes.Ldc_I4, (int)target); il.Emit(OpCodes.Stloc, localWZ!);
                EmitZeroQ(il, localQ);
                EmitPushWord(il, localSP!, pc, localPages!);
                fallthroughPc = target; terminal = true; break;
            }

            var baseCycles = CompileBaseOpcode(il, opcode, ref pc, pages, localA!, localB!, localC!, localD!, localE!, localH!, localL!, localSP!, localF!, localWZ!, localQ!, localPages!, liveFlags, pageIndex, maxPageIndex, ref terminal, out var baseWritesDynamicMem);
            cycles += baseCycles;
            if (terminal) { fallthroughPc = pc; samePageSmcStop = true; }
            if (!terminal && baseWritesDynamicMem) EmitSmcEpochCheck(pc);
        }

        if (!terminal) fallthroughPc = pc;
        for (var pi = 0; pi < pendingCount; pi++)
        {
            if (pendingTargets[pi] == pc)
            {
                FlushR();
                FlushCyclesAndInstrs();
                il.MarkLabel(pendingLabels[pi]);
            }
        }
        var loopMaxCycles = hasRepeatLoop ? 23 : accumulatedMaxCycles + cycles + (hasBranch && branchExtra > 0 ? branchExtra : 0);
        var maxBlockCycles = preLoopMaxCycles + loopMaxCycles;

        FlushR();
        if (cycles != 0)
        {
            il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cycles); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
        }
        if (instrCount != 0)
        {
            il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, instrCount); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs);
        }

        if (!isDynamicPc && !hasRepeatLoop && !samePageSmcStop && loopHeaderMarked && fallthroughPc == loopHeaderPc && totalInstrsEmitted > 0)
        {
            var selfExit = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, localInstrs);
            il.Emit(OpCodes.Ldc_I4, maxInstructions);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxMaxInstructionsField);
            il.Emit(OpCodes.Bgt, selfExit);
            il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, loopMaxCycles); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxTStatesLimitField);
            il.Emit(OpCodes.Blt, loopHeaderLabel);

            il.MarkLabel(selfExit);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Stfld, CtxTStatesField);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
            EmitSaveLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF, localWZ, localQ, localR);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4, (int)fallthroughPc); il.Emit(OpCodes.Stfld, CtxPcField);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ret);
        }
        else
        {
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Stfld, CtxTStatesField);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
            EmitSaveLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF, localWZ, localQ, localR);
            il.Emit(OpCodes.Ldarg_0);
            if (isDynamicPc) { il.Emit(OpCodes.Ldloc, dynamicPcLocal); il.Emit(OpCodes.Conv_U2); }
            else { il.Emit(OpCodes.Ldc_I4, (int)fallthroughPc); }
            il.Emit(OpCodes.Stfld, CtxPcField);

            if (samePageSmcStop)
            {
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Ret);
            }
            else if (isDynamicPc)
            {
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxBlocksField);
                il.Emit(OpCodes.Ldloc, dynamicPcLocal);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ret);
            }
            else
            {
                il.Emit(OpCodes.Ldarg_1); il.Emit(OpCodes.Ldfld, BlockNextField);
                il.Emit(OpCodes.Ret);
            }
        }

        if (hasBranch)
        {
            il.MarkLabel(branchTakenLabel);
            if (isCallBranch) EmitPushWord(il, localSP!, (int)fallthroughPc, localPages!);
            else if (isRetBranch)
            {
                EmitPopWord(il, localSP!, localPages!);
                il.Emit(OpCodes.Stloc, dynamicPcLocal);
                il.Emit(OpCodes.Ldloc, dynamicPcLocal); il.Emit(OpCodes.Stloc, localWZ!);
            }
            else if (!isCallBranch && branchExtra == 2) // JR cc or DJNZ taken: set WZ = branchTargetPc
            {
                il.Emit(OpCodes.Ldc_I4, (int)branchTargetPc); il.Emit(OpCodes.Stloc, localWZ!);
            }

            il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cycles + branchExtra); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
            il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, instrCount); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs);

            if (!isCallBranch && !isRetBranch && loopHeaderMarked && branchTargetPc == loopHeaderPc && totalInstrsEmitted > 0)
            {
                var bSelfExit = il.DefineLabel();
                il.Emit(OpCodes.Ldloc, localInstrs);
                il.Emit(OpCodes.Ldc_I4, maxInstructions);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxMaxInstructionsField);
                il.Emit(OpCodes.Bgt, bSelfExit);
                il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, loopMaxCycles); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxTStatesLimitField);
                il.Emit(OpCodes.Blt, loopHeaderLabel);

                il.MarkLabel(bSelfExit);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Stfld, CtxTStatesField);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
                EmitSaveLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF, localWZ, localQ, localR);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4, (int)branchTargetPc); il.Emit(OpCodes.Stfld, CtxPcField);
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Ret);
            }
            else
            {
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Stfld, CtxTStatesField);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
                EmitSaveLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF, localWZ, localQ, localR);
                il.Emit(OpCodes.Ldarg_0);
                if (isRetBranch) { il.Emit(OpCodes.Ldloc, dynamicPcLocal); il.Emit(OpCodes.Conv_U2); }
                else { il.Emit(OpCodes.Ldc_I4, (int)branchTargetPc); }
                il.Emit(OpCodes.Stfld, CtxPcField);

                if (isRetBranch)
                {
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxBlocksField);
                    il.Emit(OpCodes.Ldloc, dynamicPcLocal);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Ret);
                }
                else
                {
                    il.Emit(OpCodes.Ldarg_1); il.Emit(OpCodes.Ldfld, BlockBranchField);
                    il.Emit(OpCodes.Ret);
                }
            }
        }

        if (hasPortDenied)
        {
            il.MarkLabel(portDeniedLabel);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Stfld, CtxTStatesField);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localExitPc); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stfld, CtxPcField);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Stfld, CtxStopBurstField);
            EmitSaveLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF, localWZ, localQ, localR);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ret);
        }
        else
        {
            il.MarkLabel(portDeniedLabel);
        }

        if (hasIoExit)
        {
            il.MarkLabel(ioExitLabel);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Stfld, CtxTStatesField);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localExitPc); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stfld, CtxPcField);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Stfld, CtxExitToEngineField);
            EmitSaveLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF, localWZ, localQ, localR);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ret);
        }
        else
        {
            il.MarkLabel(ioExitLabel);
        }

        if (smcExits is not null)
        {
            var smcCommitLabel = il.DefineLabel();
            foreach (var (lbl, cyc, ins, rd, npc) in smcExits)
            {
                il.MarkLabel(lbl);
                if (rd != 0) EmitAdvanceRLocal(il, localR, rd);
                il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cyc); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
                il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, ins); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs);
                il.Emit(OpCodes.Ldc_I4, (int)npc); il.Emit(OpCodes.Stloc, localExitPc);
                il.Emit(OpCodes.Br, smcCommitLabel);
            }
            il.MarkLabel(smcCommitLabel);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Stfld, CtxTStatesField);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localExitPc); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stfld, CtxPcField);
            EmitSaveLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF, localWZ, localQ, localR);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ret);
        }

        var runner = (Z180TurboBlockRunner)dm.CreateDelegate(typeof(Z180TurboBlockRunner));
        return new CompiledTemplate
        {
            EntryPC = entryPc,
            EndPageIndex = endPageIndex,
            CodeBytes = codeBuf.ToArray(),
            Runner = runner,
            MaxCycles = Math.Max(23, maxBlockCycles),
            MaxInstructions = maxInstructions,
            IsDynamicPc = isDynamicPc,
            FallthroughPC = fallthroughPc,
            HasBranchTarget = hasBranch && !isRetBranch,
            BranchTargetPC = branchTargetPc
        };
    }

    private static void EmitAdvanceRLocal(ILGenerator il, LocalBuilder localR, int delta)
    {
        // localR = (localR & 0x80) | ((localR + delta) & 0x7f)
        var hi = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Ldloc, localR); il.Emit(OpCodes.Ldc_I4, 0x80); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, hi);
        il.Emit(OpCodes.Ldloc, localR); il.Emit(OpCodes.Ldc_I4, delta); il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Ldc_I4, 0x7f); il.Emit(OpCodes.And);
        il.Emit(OpCodes.Ldloc, hi); il.Emit(OpCodes.Or);
        il.Emit(OpCodes.Stloc, localR);
    }

    private static void EmitZeroQ(ILGenerator il, LocalBuilder? localQ)
    {
        if (localQ is null) return;
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, localQ);
    }

    private static void EmitSyncQ(ILGenerator il, LocalBuilder localF, LocalBuilder? localQ)
    {
        if (localQ is null) return;
        il.Emit(OpCodes.Ldloc, localF);
        il.Emit(OpCodes.Stloc, localQ);
    }

    private static void EmitLoadField(ILGenerator il, FieldInfo field, LocalBuilder local)
    {
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Stloc, local);
    }

    private static void EmitSaveLocals(ILGenerator il, int writeMask,
        LocalBuilder? a, LocalBuilder? b, LocalBuilder? c, LocalBuilder? d,
        LocalBuilder? e, LocalBuilder? h, LocalBuilder? l, LocalBuilder? sp,
        LocalBuilder? ix, LocalBuilder? iy, LocalBuilder? f, LocalBuilder? wz, LocalBuilder? q, LocalBuilder r)
    {
        if ((writeMask & RegA) != 0) EmitSaveByte(il, a!, CtxAField);
        if ((writeMask & RegB) != 0) EmitSaveByte(il, b!, CtxBField);
        if ((writeMask & RegC) != 0) EmitSaveByte(il, c!, CtxCField);
        if ((writeMask & RegD) != 0) EmitSaveByte(il, d!, CtxDField);
        if ((writeMask & RegE) != 0) EmitSaveByte(il, e!, CtxEField);
        if ((writeMask & RegH) != 0) EmitSaveByte(il, h!, CtxHField);
        if ((writeMask & RegL) != 0) EmitSaveByte(il, l!, CtxLField);
        if ((writeMask & RegSP) != 0) EmitSaveUShort(il, sp!, CtxSPField);
        if ((writeMask & RegIX) != 0) EmitSaveUShort(il, ix!, CtxIXField);
        if ((writeMask & RegIY) != 0) EmitSaveUShort(il, iy!, CtxIYField);
        if ((writeMask & RegF) != 0) EmitSaveByte(il, f!, CtxFField);
        if ((writeMask & RegWZ) != 0) EmitSaveUShort(il, wz!, CtxWZField);
        if ((writeMask & RegQ) != 0) EmitSaveByte(il, q!, CtxQField);
        EmitSaveByte(il, r, CtxRField);
    }

    private static void EmitSaveByte(ILGenerator il, LocalBuilder local, FieldInfo field)
    {
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, local); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stfld, field);
    }

    private static void EmitSaveUShort(ILGenerator il, LocalBuilder local, FieldInfo field)
    {
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, local); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stfld, field);
    }

    private static void EmitGetWord(ILGenerator il, LocalBuilder high, LocalBuilder low)
    {
        il.Emit(OpCodes.Ldloc, high); il.Emit(OpCodes.Ldc_I4, 8); il.Emit(OpCodes.Shl);
        il.Emit(OpCodes.Ldloc, low); il.Emit(OpCodes.Or);
    }

    private static void EmitSetWord(ILGenerator il, LocalBuilder high, LocalBuilder low)
    {
        var val = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Stloc, val);
        il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldc_I4, 8); il.Emit(OpCodes.Shr_Un);
        il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, high);
        il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, low);
    }

    private static void EmitSwapWithShadow(ILGenerator il, LocalBuilder high, LocalBuilder low, FieldInfo field)
    {
        var temp = il.DeclareLocal(typeof(ushort));
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, field); il.Emit(OpCodes.Stloc, temp);
        il.Emit(OpCodes.Ldarg_0); EmitGetWord(il, high, low); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stfld, field);
        il.Emit(OpCodes.Ldloc, temp); il.Emit(OpCodes.Ldc_I4, 8); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, high);
        il.Emit(OpCodes.Ldloc, temp); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, low);
    }

    private static void EmitReadByteConst(ILGenerator il, LocalBuilder pages, ushort addr)
    {
        il.Emit(OpCodes.Ldloc, pages);
        il.Emit(OpCodes.Ldc_I4, addr >> 14);
        il.Emit(OpCodes.Ldc_I4, addr & 0x3fff);
        il.Emit(OpCodes.Call, PagesReadConst);
    }

    private static void EmitReadByteDynamic(ILGenerator il, LocalBuilder pages)
    {
        var addr = il.DeclareLocal(typeof(ushort));
        il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stloc, addr);
        il.Emit(OpCodes.Ldloc, pages); il.Emit(OpCodes.Ldloc, addr); il.Emit(OpCodes.Call, PagesRead);
    }

    private static void EmitReadWordConst(ILGenerator il, LocalBuilder pages, ushort addr)
    {
        var intra = addr & 0x3fff;
        if (BitConverter.IsLittleEndian && intra < 0x3fff)
        {
            il.Emit(OpCodes.Ldloc, pages);
            il.Emit(OpCodes.Ldc_I4, addr >> 14);
            il.Emit(OpCodes.Ldc_I4, intra);
            il.Emit(OpCodes.Call, PagesReadWordConst);
            return;
        }
        il.Emit(OpCodes.Ldloc, pages);
        il.Emit(OpCodes.Ldc_I4, (int)addr); il.Emit(OpCodes.Conv_U2);
        il.Emit(OpCodes.Call, PagesReadWord);
    }

    private static void EmitWriteByteConst(ILGenerator il, LocalBuilder pages, ushort addr, Action emitVal)
    {
        il.Emit(OpCodes.Ldloc, pages);
        il.Emit(OpCodes.Ldc_I4, addr >> 14);
        il.Emit(OpCodes.Ldc_I4, addr & 0x3fff);
        il.Emit(OpCodes.Ldc_I4, (int)addr); il.Emit(OpCodes.Conv_U2);
        emitVal(); il.Emit(OpCodes.Conv_U1);
        il.Emit(OpCodes.Call, PagesWriteConst);
    }

    private static void EmitWriteByteDynamic(ILGenerator il, LocalBuilder pages, Action emitVal)
    {
        var addr = il.DeclareLocal(typeof(ushort));
        il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stloc, addr);
        il.Emit(OpCodes.Ldloc, pages); il.Emit(OpCodes.Ldloc, addr);
        emitVal(); il.Emit(OpCodes.Conv_U1);
        il.Emit(OpCodes.Call, PagesWrite);
    }

    private static void EmitWriteWordConst(ILGenerator il, LocalBuilder pages, ushort addr, Action emitVal)
    {
        var intra = addr & 0x3fff;
        if (BitConverter.IsLittleEndian && intra < 0x3fff && (addr & 0xff) != 0xff)
        {
            il.Emit(OpCodes.Ldloc, pages);
            il.Emit(OpCodes.Ldc_I4, addr >> 14);
            il.Emit(OpCodes.Ldc_I4, intra);
            il.Emit(OpCodes.Ldc_I4, (int)addr); il.Emit(OpCodes.Conv_U2);
            emitVal(); il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Call, PagesWriteWordConst);
            return;
        }
        il.Emit(OpCodes.Ldloc, pages);
        il.Emit(OpCodes.Ldc_I4, (int)addr); il.Emit(OpCodes.Conv_U2);
        emitVal(); il.Emit(OpCodes.Conv_U2);
        il.Emit(OpCodes.Call, PagesWriteWord);
    }

    private static void EmitPushWord(ILGenerator il, LocalBuilder sp, int val, LocalBuilder pages)
    {
        il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Ldc_I4_2); il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, sp);
        il.Emit(OpCodes.Ldloc, pages); il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Conv_U2);
        il.Emit(OpCodes.Ldc_I4, val & 0xffff); il.Emit(OpCodes.Conv_U2);
        il.Emit(OpCodes.Call, PagesWriteWord);
    }

    private static void EmitPushWordDynamic(ILGenerator il, LocalBuilder sp, LocalBuilder pages)
    {
        var val = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Stloc, val);
        il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Ldc_I4_2); il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, sp);
        il.Emit(OpCodes.Ldloc, pages); il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Conv_U2);
        il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Conv_U2);
        il.Emit(OpCodes.Call, PagesWriteWord);
    }

    private static void EmitPopWord(ILGenerator il, LocalBuilder sp, LocalBuilder pages)
    {
        il.Emit(OpCodes.Ldloc, pages); il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Conv_U2);
        il.Emit(OpCodes.Call, PagesReadWord);
        il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Ldc_I4_2); il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, sp);
    }

    private static void EmitBranchCondition(ILGenerator il, int cc, LocalBuilder localF, Label takenLabel)
    {
        il.Emit(OpCodes.Ldloc, localF);
        switch (cc)
        {
            case 0: il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Zero); il.Emit(OpCodes.And); il.Emit(OpCodes.Brfalse, takenLabel); break;
            case 1: il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Zero); il.Emit(OpCodes.And); il.Emit(OpCodes.Brtrue, takenLabel); break;
            case 2: il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Carry); il.Emit(OpCodes.And); il.Emit(OpCodes.Brfalse, takenLabel); break;
            case 3: il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Carry); il.Emit(OpCodes.And); il.Emit(OpCodes.Brtrue, takenLabel); break;
            case 4: il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Parity); il.Emit(OpCodes.And); il.Emit(OpCodes.Brfalse, takenLabel); break;
            case 5: il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Parity); il.Emit(OpCodes.And); il.Emit(OpCodes.Brtrue, takenLabel); break;
            case 6: il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Sign); il.Emit(OpCodes.And); il.Emit(OpCodes.Brfalse, takenLabel); break;
            case 7: il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Sign); il.Emit(OpCodes.And); il.Emit(OpCodes.Brtrue, takenLabel); break;
        }
    }

    private static void LoadReg(ILGenerator il, int code, LocalBuilder a, LocalBuilder b, LocalBuilder c, LocalBuilder d, LocalBuilder e, LocalBuilder h, LocalBuilder l)
    {
        switch (code)
        {
            case 0: il.Emit(OpCodes.Ldloc, b); break;
            case 1: il.Emit(OpCodes.Ldloc, c); break;
            case 2: il.Emit(OpCodes.Ldloc, d); break;
            case 3: il.Emit(OpCodes.Ldloc, e); break;
            case 4: il.Emit(OpCodes.Ldloc, h); break;
            case 5: il.Emit(OpCodes.Ldloc, l); break;
            default: il.Emit(OpCodes.Ldloc, a); break;
        }
    }

    private static void StoreReg(ILGenerator il, int code, LocalBuilder a, LocalBuilder b, LocalBuilder c, LocalBuilder d, LocalBuilder e, LocalBuilder h, LocalBuilder l)
    {
        switch (code)
        {
            case 0: il.Emit(OpCodes.Stloc, b); break;
            case 1: il.Emit(OpCodes.Stloc, c); break;
            case 2: il.Emit(OpCodes.Stloc, d); break;
            case 3: il.Emit(OpCodes.Stloc, e); break;
            case 4: il.Emit(OpCodes.Stloc, h); break;
            case 5: il.Emit(OpCodes.Stloc, l); break;
            default: il.Emit(OpCodes.Stloc, a); break;
        }
    }

    private static void EmitIncWord(ILGenerator il, LocalBuilder h, LocalBuilder l)
    {
        EmitGetWord(il, h, l); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); EmitSetWord(il, h, l);
    }

    private static void EmitDecWord(ILGenerator il, LocalBuilder h, LocalBuilder l)
    {
        EmitGetWord(il, h, l); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); EmitSetWord(il, h, l);
    }

    private static void EmitAlu(ILGenerator il, int op, LocalBuilder a, LocalBuilder f, LocalBuilder q, byte liveFlags)
    {
        var operand = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Stloc, operand);

        switch (op)
        {
            case 0: // ADD
                if (liveFlags != 0)
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Call, AddFlagsMethod);
                    il.Emit(OpCodes.Stloc, f);
                    EmitSyncQ(il, f, q);
                }
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                break;
            case 1: // ADC
                var carryIn = il.DeclareLocal(typeof(int));
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, carryIn);
                if (liveFlags != 0)
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldloc, carryIn);
                    il.Emit(OpCodes.Call, AddFlagsMethod);
                    il.Emit(OpCodes.Stloc, f);
                    EmitSyncQ(il, f, q);
                }
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldloc, carryIn); il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                break;
            case 2: // SUB
                if (liveFlags != 0)
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Call, SubFlagsMethod);
                    il.Emit(OpCodes.Stloc, f);
                    EmitSyncQ(il, f, q);
                }
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Sub);
                il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                break;
            case 3: // SBC
                var sbcCarry = il.DeclareLocal(typeof(int));
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, sbcCarry);
                if (liveFlags != 0)
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldloc, sbcCarry);
                    il.Emit(OpCodes.Call, SubFlagsMethod);
                    il.Emit(OpCodes.Stloc, f);
                    EmitSyncQ(il, f, q);
                }
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Sub); il.Emit(OpCodes.Ldloc, sbcCarry); il.Emit(OpCodes.Sub);
                il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                break;
            case 4: // AND
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                if (liveFlags != 0)
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Call, LogicFlagsMethod); il.Emit(OpCodes.Stloc, f);
                    EmitSyncQ(il, f, q);
                }
                break;
            case 5: // XOR
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Xor); il.Emit(OpCodes.Stloc, a);
                if (liveFlags != 0)
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Call, LogicFlagsMethod); il.Emit(OpCodes.Stloc, f);
                    EmitSyncQ(il, f, q);
                }
                break;
            case 6: // OR
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, a);
                if (liveFlags != 0)
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Call, LogicFlagsMethod); il.Emit(OpCodes.Stloc, f);
                    EmitSyncQ(il, f, q);
                }
                break;
            case 7: // CP
                if (liveFlags != 0)
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Call, CpFlagsMethod); il.Emit(OpCodes.Stloc, f);
                    EmitSyncQ(il, f, q);
                }
                break;
        }
    }

    private static int CompileBaseOpcode(ILGenerator il, byte opcode, ref ushort pc, PagedMemory pages,
        LocalBuilder a, LocalBuilder b, LocalBuilder c, LocalBuilder d, LocalBuilder e, LocalBuilder h, LocalBuilder l,
        LocalBuilder sp, LocalBuilder f, LocalBuilder wz, LocalBuilder q, LocalBuilder localPages,
        byte liveFlags, byte pageIndex, byte maxPageIndex, ref bool terminal, out bool writesDynamicMem)
    {
        writesDynamicMem = false;
        var timing = Z180Timings.BaseNotTaken[opcode];

        if (opcode == 0x00) { EmitZeroQ(il, q); return timing; }

        if (opcode is >= 0x40 and <= 0x7F)
        {
            EmitZeroQ(il, q);
            var src = opcode & 7;
            var dst = (opcode >> 3) & 7;
            if (src == 6)
            {
                EmitGetWord(il, h, l);
                EmitReadByteDynamic(il, localPages);
                StoreReg(il, dst, a, b, c, d, e, h, l);
                return timing;
            }
            if (dst == 6)
            {
                EmitGetWord(il, h, l);
                EmitWriteByteDynamic(il, localPages, () => LoadReg(il, src, a, b, c, d, e, h, l));
                writesDynamicMem = true;
                return timing;
            }
            LoadReg(il, src, a, b, c, d, e, h, l);
            StoreReg(il, dst, a, b, c, d, e, h, l);
            return timing;
        }

        if (opcode is 0x06 or 0x0E or 0x16 or 0x1E or 0x26 or 0x2E or 0x3E)
        {
            EmitZeroQ(il, q);
            var dst = (opcode >> 3) & 7;
            var imm = pages.Read(pc++);
            il.Emit(OpCodes.Ldc_I4, (int)imm);
            StoreReg(il, dst, a, b, c, d, e, h, l);
            return timing;
        }

        if (opcode == 0x36)
        {
            EmitZeroQ(il, q);
            var imm = pages.Read(pc++);
            EmitGetWord(il, h, l);
            EmitWriteByteDynamic(il, localPages, () => il.Emit(OpCodes.Ldc_I4, (int)imm));
            writesDynamicMem = true;
            return timing;
        }

        if (opcode is 0x01 or 0x11 or 0x21 or 0x31)
        {
            EmitZeroQ(il, q);
            var nn = pages.ReadWord(pc);
            pc = unchecked((ushort)(pc + 2));
            switch (opcode)
            {
                case 0x01: il.Emit(OpCodes.Ldc_I4, (nn >> 8) & 0xff); il.Emit(OpCodes.Stloc, b); il.Emit(OpCodes.Ldc_I4, nn & 0xff); il.Emit(OpCodes.Stloc, c); break;
                case 0x11: il.Emit(OpCodes.Ldc_I4, (nn >> 8) & 0xff); il.Emit(OpCodes.Stloc, d); il.Emit(OpCodes.Ldc_I4, nn & 0xff); il.Emit(OpCodes.Stloc, e); break;
                case 0x21: il.Emit(OpCodes.Ldc_I4, (nn >> 8) & 0xff); il.Emit(OpCodes.Stloc, h); il.Emit(OpCodes.Ldc_I4, nn & 0xff); il.Emit(OpCodes.Stloc, l); break;
                case 0x31: il.Emit(OpCodes.Ldc_I4, (int)nn); il.Emit(OpCodes.Stloc, sp); break;
            }
            return timing;
        }

        if (opcode is 0x0A or 0x1A)
        {
            EmitZeroQ(il, q);
            var addr = il.DeclareLocal(typeof(int));
            EmitGetWord(il, opcode == 0x0A ? b : d, opcode == 0x0A ? c : e);
            il.Emit(OpCodes.Stloc, addr);
            il.Emit(OpCodes.Ldloc, addr);
            EmitReadByteDynamic(il, localPages);
            il.Emit(OpCodes.Stloc, a);
            il.Emit(OpCodes.Ldloc, addr); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, wz);
            return timing;
        }
        if (opcode is 0x02 or 0x12)
        {
            EmitZeroQ(il, q);
            var addr = il.DeclareLocal(typeof(int));
            EmitGetWord(il, opcode == 0x02 ? b : d, opcode == 0x02 ? c : e);
            il.Emit(OpCodes.Stloc, addr);
            il.Emit(OpCodes.Ldloc, addr);
            EmitWriteByteDynamic(il, localPages, () => il.Emit(OpCodes.Ldloc, a));
            // WZ = (A << 8) | ((addr + 1) & 0xff)
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, 8); il.Emit(OpCodes.Shl);
            il.Emit(OpCodes.Ldloc, addr); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, wz);
            writesDynamicMem = true;
            return timing;
        }

        if (opcode == 0x3A)
        {
            EmitZeroQ(il, q);
            var nn = pages.ReadWord(pc); pc = unchecked((ushort)(pc + 2));
            EmitReadByteConst(il, localPages, nn); il.Emit(OpCodes.Stloc, a);
            il.Emit(OpCodes.Ldc_I4, (int)unchecked((ushort)(nn + 1))); il.Emit(OpCodes.Stloc, wz);
            return timing;
        }
        if (opcode == 0x32)
        {
            EmitZeroQ(il, q);
            var nn = pages.ReadWord(pc); pc = unchecked((ushort)(pc + 2));
            EmitWriteByteConst(il, localPages, nn, () => il.Emit(OpCodes.Ldloc, a));
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, 8); il.Emit(OpCodes.Shl);
            il.Emit(OpCodes.Ldc_I4, (nn + 1) & 0xff); il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, wz);
            if (IsInCodePages(nn >> 8, pageIndex, maxPageIndex)) terminal = true;
            return timing;
        }

        if (opcode == 0x2A)
        {
            EmitZeroQ(il, q);
            var nn = pages.ReadWord(pc); pc = unchecked((ushort)(pc + 2));
            EmitReadWordConst(il, localPages, nn); EmitSetWord(il, h, l);
            il.Emit(OpCodes.Ldc_I4, (int)unchecked((ushort)(nn + 1))); il.Emit(OpCodes.Stloc, wz);
            return timing;
        }
        if (opcode == 0x22)
        {
            EmitZeroQ(il, q);
            var nn = pages.ReadWord(pc); pc = unchecked((ushort)(pc + 2));
            EmitWriteWordConst(il, localPages, nn, () => EmitGetWord(il, h, l));
            il.Emit(OpCodes.Ldc_I4, (int)unchecked((ushort)(nn + 1))); il.Emit(OpCodes.Stloc, wz);
            if (IsInCodePages(nn >> 8, pageIndex, maxPageIndex) || IsInCodePages(unchecked((ushort)(nn + 1)) >> 8, pageIndex, maxPageIndex)) terminal = true;
            return timing;
        }

        if (opcode is 0x03 or 0x13 or 0x23 or 0x33)
        {
            EmitZeroQ(il, q);
            switch (opcode)
            {
                case 0x03: EmitIncWord(il, b, c); break;
                case 0x13: EmitIncWord(il, d, e); break;
                case 0x23: EmitIncWord(il, h, l); break;
                case 0x33: il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, sp); break;
            }
            return timing;
        }
        if (opcode is 0x0B or 0x1B or 0x2B or 0x3B)
        {
            EmitZeroQ(il, q);
            switch (opcode)
            {
                case 0x0B: EmitDecWord(il, b, c); break;
                case 0x1B: EmitDecWord(il, d, e); break;
                case 0x2B: EmitDecWord(il, h, l); break;
                case 0x3B: il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Sub); il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, sp); break;
            }
            return timing;
        }

        if (opcode is 0x04 or 0x0C or 0x14 or 0x1C or 0x24 or 0x2C or 0x3C)
        {
            var reg = (opcode >> 3) & 7;
            if (liveFlags != 0)
            {
                LoadReg(il, reg, a, b, c, d, e, h, l); il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Call, IncFlagsMethod); il.Emit(OpCodes.Stloc, f);
                EmitSyncQ(il, f, q);
            }
            LoadReg(il, reg, a, b, c, d, e, h, l); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); StoreReg(il, reg, a, b, c, d, e, h, l);
            return timing;
        }
        if (opcode is 0x05 or 0x0D or 0x15 or 0x1D or 0x25 or 0x2D or 0x3D)
        {
            var reg = (opcode >> 3) & 7;
            if (liveFlags != 0)
            {
                LoadReg(il, reg, a, b, c, d, e, h, l); il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Call, DecFlagsMethod); il.Emit(OpCodes.Stloc, f);
                EmitSyncQ(il, f, q);
            }
            LoadReg(il, reg, a, b, c, d, e, h, l); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); StoreReg(il, reg, a, b, c, d, e, h, l);
            return timing;
        }
        if (opcode is 0x34 or 0x35) // INC/DEC (HL)
        {
            var val = il.DeclareLocal(typeof(byte));
            il.Emit(OpCodes.Ldloc, localPages); EmitGetWord(il, h, l); il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Call, PagesRead); il.Emit(OpCodes.Stloc, val);
            il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, opcode == 0x34 ? IncFlagsMethod : DecFlagsMethod);
            il.Emit(OpCodes.Stloc, f);
            EmitSyncQ(il, f, q);
            il.Emit(OpCodes.Ldloc, localPages); EmitGetWord(il, h, l); il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(opcode == 0x34 ? OpCodes.Add : OpCodes.Sub); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);
            writesDynamicMem = true;
            return timing;
        }

        if (opcode == 0xAF) // XOR A
        {
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, a);
            if (liveFlags != 0)
            {
                il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Zero | Z180TurboHelper.Parity);
                il.Emit(OpCodes.Stloc, f);
                EmitSyncQ(il, f, q);
            }
            return timing;
        }
        if (opcode == 0x97) // SUB A
        {
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, a);
            if (liveFlags != 0)
            {
                il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Zero | Z180TurboHelper.Subtract);
                il.Emit(OpCodes.Stloc, f);
                EmitSyncQ(il, f, q);
            }
            return timing;
        }
        if (opcode == 0xB7) // OR A
        {
            if (liveFlags != 0)
            {
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, LogicFlagsMethod); il.Emit(OpCodes.Stloc, f);
                EmitSyncQ(il, f, q);
            }
            return timing;
        }
        if (opcode is >= 0x80 and <= 0xBF)
        {
            var alu = (opcode >> 3) & 7;
            var src = opcode & 7;
            if (src == 6) { EmitGetWord(il, h, l); EmitReadByteDynamic(il, localPages); }
            else LoadReg(il, src, a, b, c, d, e, h, l);
            EmitAlu(il, alu, a, f, q, liveFlags);
            return timing;
        }
        if (opcode is 0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xEE or 0xF6 or 0xFE)
        {
            var alu = (opcode >> 3) & 7;
            var imm = pages.Read(pc++);
            il.Emit(OpCodes.Ldc_I4, (int)imm);
            EmitAlu(il, alu, a, f, q, liveFlags);
            return timing;
        }

        if (opcode is 0x09 or 0x19 or 0x29 or 0x39)
        {
            var oldHl = il.DeclareLocal(typeof(int));
            var rhs = il.DeclareLocal(typeof(int));
            EmitGetWord(il, h, l); il.Emit(OpCodes.Stloc, oldHl);
            switch (opcode)
            {
                case 0x09: EmitGetWord(il, b, c); break;
                case 0x19: EmitGetWord(il, d, e); break;
                case 0x29: il.Emit(OpCodes.Ldloc, oldHl); break;
                case 0x39: il.Emit(OpCodes.Ldloc, sp); break;
            }
            il.Emit(OpCodes.Stloc, rhs);
            il.Emit(OpCodes.Ldloc, oldHl); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, wz);
            if (liveFlags != 0)
            {
                il.Emit(OpCodes.Ldloc, oldHl); il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Ldloc, rhs); il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Call, Add16FlagsMethod); il.Emit(OpCodes.Stloc, f);
                EmitSyncQ(il, f, q);
            }
            il.Emit(OpCodes.Ldloc, oldHl); il.Emit(OpCodes.Ldloc, rhs); il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); EmitSetWord(il, h, l);
            return timing;
        }

        if (opcode is 0xC5 or 0xD5 or 0xE5 or 0xF5)
        {
            EmitZeroQ(il, q);
            switch (opcode)
            {
                case 0xC5: EmitGetWord(il, b, c); break;
                case 0xD5: EmitGetWord(il, d, e); break;
                case 0xE5: EmitGetWord(il, h, l); break;
                case 0xF5: EmitGetWord(il, a, f); break;
            }
            EmitPushWordDynamic(il, sp, localPages);
            writesDynamicMem = true;
            return timing;
        }
        if (opcode is 0xC1 or 0xD1 or 0xE1 or 0xF1)
        {
            EmitZeroQ(il, q);
            EmitPopWord(il, sp, localPages);
            switch (opcode)
            {
                case 0xC1: EmitSetWord(il, b, c); break;
                case 0xD1: EmitSetWord(il, d, e); break;
                case 0xE1: EmitSetWord(il, h, l); break;
                case 0xF1: EmitSetWord(il, a, f); break;
            }
            return timing;
        }

        if (opcode == 0xEB)
        {
            EmitZeroQ(il, q);
            var temp = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, d); il.Emit(OpCodes.Stloc, temp);
            il.Emit(OpCodes.Ldloc, h); il.Emit(OpCodes.Stloc, d);
            il.Emit(OpCodes.Ldloc, temp); il.Emit(OpCodes.Stloc, h);
            il.Emit(OpCodes.Ldloc, e); il.Emit(OpCodes.Stloc, temp);
            il.Emit(OpCodes.Ldloc, l); il.Emit(OpCodes.Stloc, e);
            il.Emit(OpCodes.Ldloc, temp); il.Emit(OpCodes.Stloc, l);
            return timing;
        }
        if (opcode == 0xD9)
        {
            EmitZeroQ(il, q);
            EmitSwapWithShadow(il, b, c, CtxBCShadowField);
            EmitSwapWithShadow(il, d, e, CtxDEShadowField);
            EmitSwapWithShadow(il, h, l, CtxHLShadowField);
            return timing;
        }
        if (opcode == 0x08)
        {
            EmitZeroQ(il, q);
            EmitSwapWithShadow(il, a, f, CtxAFShadowField);
            return timing;
        }

        if (opcode == 0xE3) // EX (SP), HL
        {
            EmitZeroQ(il, q);
            var low = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Call, PagesRead); il.Emit(OpCodes.Stloc, low);
            var spPlus1 = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, spPlus1);
            var high = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, spPlus1); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Call, PagesRead); il.Emit(OpCodes.Stloc, high);
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, spPlus1); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Ldloc, h); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Call, PagesWrite);
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Ldloc, l); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Call, PagesWrite);
            il.Emit(OpCodes.Ldloc, low); il.Emit(OpCodes.Stloc, l);
            il.Emit(OpCodes.Ldloc, high); il.Emit(OpCodes.Stloc, h);
            EmitGetWord(il, h, l); il.Emit(OpCodes.Stloc, wz);
            writesDynamicMem = true;
            return timing;
        }

        if (opcode == 0xF9) { EmitZeroQ(il, q); EmitGetWord(il, h, l); il.Emit(OpCodes.Stloc, sp); return timing; }

        if (opcode == 0x07) // RLCA
        {
            var carry = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, 7); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Stloc, carry);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shl); il.Emit(OpCodes.Ldloc, carry); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Sign | Z180TurboHelper.Zero | Z180TurboHelper.Parity); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.X | Z180TurboHelper.Y); il.Emit(OpCodes.And); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Ldloc, carry); il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, f);
            EmitSyncQ(il, f, q);
            return timing;
        }
        if (opcode == 0x0F) // RRCA
        {
            var carry = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, carry);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Ldloc, carry); il.Emit(OpCodes.Ldc_I4, 7); il.Emit(OpCodes.Shl); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Stloc, a);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Sign | Z180TurboHelper.Zero | Z180TurboHelper.Parity); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.X | Z180TurboHelper.Y); il.Emit(OpCodes.And); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Ldloc, carry); il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, f);
            EmitSyncQ(il, f, q);
            return timing;
        }
        if (opcode == 0x17) // RLA
        {
            var oldC = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, oldC);
            var newC = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, 7); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Stloc, newC);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shl); il.Emit(OpCodes.Ldloc, oldC); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Sign | Z180TurboHelper.Zero | Z180TurboHelper.Parity); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.X | Z180TurboHelper.Y); il.Emit(OpCodes.And); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Ldloc, newC); il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, f);
            EmitSyncQ(il, f, q);
            return timing;
        }
        if (opcode == 0x1F) // RRA
        {
            var oldC = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, oldC);
            var newC = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, newC);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Ldloc, oldC); il.Emit(OpCodes.Ldc_I4, 7); il.Emit(OpCodes.Shl); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Stloc, a);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Sign | Z180TurboHelper.Zero | Z180TurboHelper.Parity); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.X | Z180TurboHelper.Y); il.Emit(OpCodes.And); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Ldloc, newC); il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, f);
            EmitSyncQ(il, f, q);
            return timing;
        }
        if (opcode == 0x2F) // CPL
        {
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.Xor); il.Emit(OpCodes.Stloc, a);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Sign | Z180TurboHelper.Zero | Z180TurboHelper.Parity | Z180TurboHelper.Carry); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Half | Z180TurboHelper.Subtract); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.X | Z180TurboHelper.Y); il.Emit(OpCodes.And); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Stloc, f);
            EmitSyncQ(il, f, q);
            return timing;
        }
        if (opcode is 0x37 or 0x3F) // SCF / CCF
        {
            var xy = il.DeclareLocal(typeof(int));
            var qNonZero = il.DefineLabel();
            var doneXy = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, q);
            il.Emit(OpCodes.Brtrue, qNonZero);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Br, doneXy);
            il.MarkLabel(qNonZero);
            il.Emit(OpCodes.Ldloc, a);
            il.MarkLabel(doneXy);
            il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.X | Z180TurboHelper.Y); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, xy);

            if (opcode == 0x37)
            {
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Sign | Z180TurboHelper.Zero | Z180TurboHelper.Parity); il.Emit(OpCodes.And);
                il.Emit(OpCodes.Ldloc, xy); il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Carry); il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Stloc, f);
            }
            else
            {
                var oldC = il.DeclareLocal(typeof(int));
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, oldC);
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Sign | Z180TurboHelper.Zero | Z180TurboHelper.Parity); il.Emit(OpCodes.And);
                il.Emit(OpCodes.Ldloc, xy); il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Ldloc, oldC); il.Emit(OpCodes.Ldc_I4, 4); il.Emit(OpCodes.Shl); il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Ldloc, oldC); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Xor); il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Stloc, f);
            }
            EmitSyncQ(il, f, q);
            return timing;
        }
        if (opcode == 0x27) // DAA
        {
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, DaaMethod);
            EmitSetWord(il, a, f);
            EmitSyncQ(il, f, q);
            return timing;
        }
        if (opcode == 0xF3) // DI
        {
            EmitZeroQ(il, q);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stfld, CtxIFF1Field);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stfld, CtxIFF2Field);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stfld, CtxEiDelayField);
            return timing;
        }
        if (opcode == 0xFB) // EI
        {
            EmitZeroQ(il, q);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Stfld, CtxIFF1Field);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Stfld, CtxIFF2Field);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Stfld, CtxEiDelayField);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Stfld, CtxSetEiInBlockField);
            terminal = true;
            return timing;
        }

        return timing;
    }

    private static void CompileCb(ILGenerator il, byte opcode,
        LocalBuilder a, LocalBuilder b, LocalBuilder c, LocalBuilder d, LocalBuilder e, LocalBuilder h, LocalBuilder l,
        LocalBuilder f, LocalBuilder wz, LocalBuilder q, LocalBuilder localPages)
    {
        var x = opcode >> 6;
        var y = (opcode >> 3) & 7;
        var z = opcode & 7;

        if (x == 1) // BIT
        {
            if (z == 6)
            {
                il.Emit(OpCodes.Ldloc, localPages); EmitGetWord(il, h, l); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Call, PagesRead);
            }
            else
            {
                LoadReg(il, z, a, b, c, d, e, h, l); il.Emit(OpCodes.Conv_U1);
            }
            il.Emit(OpCodes.Ldc_I4, y);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Ldloc, wz);
            il.Emit(OpCodes.Ldc_I4, z == 6 ? 1 : 0);
            il.Emit(OpCodes.Call, BitFlagsMethod);
            il.Emit(OpCodes.Stloc, f);
            EmitSyncQ(il, f, q);
            return;
        }

        if (x is 2 or 3) // RES / SET
        {
            EmitZeroQ(il, q);
            var mask = x == 2 ? (~(1 << y) & 0xff) : (1 << y);
            if (z == 6)
            {
                var addr = il.DeclareLocal(typeof(ushort));
                EmitGetWord(il, h, l); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stloc, addr);
                il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, addr);
                il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, addr); il.Emit(OpCodes.Call, PagesRead);
                il.Emit(OpCodes.Ldc_I4, mask);
                il.Emit(x == 2 ? OpCodes.And : OpCodes.Or);
                il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Call, PagesWrite);
                return;
            }
            LoadReg(il, z, a, b, c, d, e, h, l);
            il.Emit(OpCodes.Ldc_I4, mask);
            il.Emit(x == 2 ? OpCodes.And : OpCodes.Or);
            StoreReg(il, z, a, b, c, d, e, h, l);
            return;
        }

        // Shifts and rotates (SLL already filtered out to TRAP)
        if (z == 6)
        {
            var addr = il.DeclareLocal(typeof(ushort));
            EmitGetWord(il, h, l); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stloc, addr);
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, addr); il.Emit(OpCodes.Call, PagesRead);
            var res = EmitShiftRotate(il, y, f, q);
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, addr);
            il.Emit(OpCodes.Ldloc, res); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);
            return;
        }
        LoadReg(il, z, a, b, c, d, e, h, l);
        var rres = EmitShiftRotate(il, y, f, q);
        il.Emit(OpCodes.Ldloc, rres);
        StoreReg(il, z, a, b, c, d, e, h, l);
    }

    private static void CompileIndexCb(ILGenerator il, byte opcode, LocalBuilder addrLocal, LocalBuilder f, LocalBuilder wz, LocalBuilder q, LocalBuilder localPages)
    {
        var x = opcode >> 6;
        var y = (opcode >> 3) & 7;

        if (x == 1) // BIT b,(IX/IY+d)
        {
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, addrLocal); il.Emit(OpCodes.Call, PagesRead);
            il.Emit(OpCodes.Ldc_I4, y);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Ldloc, wz);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Call, BitFlagsMethod);
            il.Emit(OpCodes.Stloc, f);
            EmitSyncQ(il, f, q);
            return;
        }
        if (x is 2 or 3) // RES / SET
        {
            EmitZeroQ(il, q);
            var mask = x == 2 ? (~(1 << y) & 0xff) : (1 << y);
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, addrLocal);
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, addrLocal); il.Emit(OpCodes.Call, PagesRead);
            il.Emit(OpCodes.Ldc_I4, mask);
            il.Emit(x == 2 ? OpCodes.And : OpCodes.Or);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);
            return;
        }
        il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, addrLocal); il.Emit(OpCodes.Call, PagesRead);
        var res = EmitShiftRotate(il, y, f, q);
        il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, addrLocal);
        il.Emit(OpCodes.Ldloc, res); il.Emit(OpCodes.Conv_U1);
        il.Emit(OpCodes.Call, PagesWrite);
    }

    private static LocalBuilder EmitShiftRotate(ILGenerator il, int y, LocalBuilder f, LocalBuilder q)
    {
        var input = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Stloc, input);
        var res = il.DeclareLocal(typeof(int));
        var carryOut = il.DeclareLocal(typeof(int));

        switch (y)
        {
            case 0: // RLC
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4, 7); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Stloc, carryOut);
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shl); il.Emit(OpCodes.Ldloc, carryOut); il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, res);
                break;
            case 1: // RRC
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, carryOut);
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Ldloc, carryOut); il.Emit(OpCodes.Ldc_I4, 7); il.Emit(OpCodes.Shl); il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Stloc, res);
                break;
            case 2: // RL
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4, 7); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Stloc, carryOut);
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shl);
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, res);
                break;
            case 3: // RR
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, carryOut);
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shr_Un);
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Ldc_I4, 7); il.Emit(OpCodes.Shl); il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Stloc, res);
                break;
            case 4: // SLA
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4, 7); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Stloc, carryOut);
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shl); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, res);
                break;
            case 5: // SRA
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, carryOut);
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shr_Un);
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4, 0x80); il.Emit(OpCodes.And); il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Stloc, res);
                break;
            default: // SRL (7)
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, carryOut);
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Stloc, res);
                break;
        }

        il.Emit(OpCodes.Ldloc, res);
        il.Emit(OpCodes.Call, Sz53PMethod);
        il.Emit(OpCodes.Ldloc, carryOut);
        il.Emit(OpCodes.Or);
        il.Emit(OpCodes.Stloc, f);
        EmitSyncQ(il, f, q);
        return res;
    }

    private static void CompileIndex(ILGenerator il, byte op2, ref ushort pc, PagedMemory pages,
        LocalBuilder a, LocalBuilder b, LocalBuilder c, LocalBuilder d, LocalBuilder e, LocalBuilder h, LocalBuilder l,
        LocalBuilder sp, LocalBuilder idx, LocalBuilder f, LocalBuilder wz, LocalBuilder q, LocalBuilder localPages,
        byte pageIndex, byte maxPageIndex, ref bool terminal, ref ushort fallthroughPc, ref bool isDynamicPc,
        LocalBuilder dynamicPcLocal, byte liveFlags, out bool writesDynamicMem)
    {
        writesDynamicMem = false;

        if (op2 == 0x21)
        {
            EmitZeroQ(il, q);
            var nn = pages.ReadWord(pc); pc = unchecked((ushort)(pc + 2));
            il.Emit(OpCodes.Ldc_I4, (int)nn); il.Emit(OpCodes.Stloc, idx);
            return;
        }
        if (op2 == 0x22)
        {
            EmitZeroQ(il, q);
            var nn = pages.ReadWord(pc); pc = unchecked((ushort)(pc + 2));
            EmitWriteWordConst(il, localPages, nn, () => il.Emit(OpCodes.Ldloc, idx));
            il.Emit(OpCodes.Ldc_I4, (int)unchecked((ushort)(nn + 1))); il.Emit(OpCodes.Stloc, wz);
            if (IsInCodePages(nn >> 8, pageIndex, maxPageIndex) || IsInCodePages(unchecked((ushort)(nn + 1)) >> 8, pageIndex, maxPageIndex)) terminal = true;
            return;
        }
        if (op2 == 0x2A)
        {
            EmitZeroQ(il, q);
            var nn = pages.ReadWord(pc); pc = unchecked((ushort)(pc + 2));
            EmitReadWordConst(il, localPages, nn); il.Emit(OpCodes.Stloc, idx);
            il.Emit(OpCodes.Ldc_I4, (int)unchecked((ushort)(nn + 1))); il.Emit(OpCodes.Stloc, wz);
            return;
        }
        if (op2 is 0x23 or 0x2B)
        {
            EmitZeroQ(il, q);
            il.Emit(OpCodes.Ldloc, idx); il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(op2 == 0x23 ? OpCodes.Add : OpCodes.Sub);
            il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, idx);
            return;
        }
        if (op2 == 0xE5) { EmitZeroQ(il, q); il.Emit(OpCodes.Ldloc, idx); EmitPushWordDynamic(il, sp, localPages); writesDynamicMem = true; return; }
        if (op2 == 0xE1) { EmitZeroQ(il, q); EmitPopWord(il, sp, localPages); il.Emit(OpCodes.Stloc, idx); return; }
        if (op2 == 0xF9) { EmitZeroQ(il, q); il.Emit(OpCodes.Ldloc, idx); il.Emit(OpCodes.Stloc, sp); return; }
        if (op2 == 0xE3)
        {
            EmitZeroQ(il, q);
            var lo = il.DeclareLocal(typeof(int));
            var hi = il.DeclareLocal(typeof(int));
            var hiAddr = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Call, PagesRead); il.Emit(OpCodes.Stloc, lo);
            il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, hiAddr);
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, hiAddr); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Call, PagesRead); il.Emit(OpCodes.Stloc, hi);
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, hiAddr); il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Ldloc, idx); il.Emit(OpCodes.Ldc_I4, 8); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Call, PagesWrite);
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Ldloc, idx); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Call, PagesWrite);
            il.Emit(OpCodes.Ldloc, hi); il.Emit(OpCodes.Ldc_I4, 8); il.Emit(OpCodes.Shl); il.Emit(OpCodes.Ldloc, lo); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Stloc, idx);
            il.Emit(OpCodes.Ldloc, idx); il.Emit(OpCodes.Stloc, wz);
            writesDynamicMem = true;
            return;
        }
        if (op2 == 0xE9) { EmitZeroQ(il, q); il.Emit(OpCodes.Ldloc, idx); il.Emit(OpCodes.Stloc, dynamicPcLocal); isDynamicPc = true; terminal = true; return; }

        if (op2 is 0x09 or 0x19 or 0x29 or 0x39)
        {
            var oldIdx = il.DeclareLocal(typeof(int));
            var rhs = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, idx); il.Emit(OpCodes.Stloc, oldIdx);
            switch (op2)
            {
                case 0x09: EmitGetWord(il, b, c); break;
                case 0x19: EmitGetWord(il, d, e); break;
                case 0x29: il.Emit(OpCodes.Ldloc, oldIdx); break;
                case 0x39: il.Emit(OpCodes.Ldloc, sp); break;
            }
            il.Emit(OpCodes.Stloc, rhs);
            il.Emit(OpCodes.Ldloc, oldIdx); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, wz);
            if (liveFlags != 0)
            {
                il.Emit(OpCodes.Ldloc, oldIdx); il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Ldloc, rhs); il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Call, Add16FlagsMethod); il.Emit(OpCodes.Stloc, f);
                EmitSyncQ(il, f, q);
            }
            il.Emit(OpCodes.Ldloc, oldIdx); il.Emit(OpCodes.Ldloc, rhs); il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, idx);
            return;
        }

        // All remaining legal op2 take signed 8-bit displacement d
        var disp = (sbyte)pages.Read(pc++);
        var addr = il.DeclareLocal(typeof(ushort));
        il.Emit(OpCodes.Ldloc, idx);
        if (disp != 0) { il.Emit(OpCodes.Ldc_I4, (int)disp); il.Emit(OpCodes.Add); }
        il.Emit(OpCodes.Conv_U2);
        il.Emit(OpCodes.Stloc, addr);
        il.Emit(OpCodes.Ldloc, addr); il.Emit(OpCodes.Stloc, wz);

        if (op2 is >= 0x40 and <= 0x7F)
        {
            EmitZeroQ(il, q);
            var src = op2 & 7;
            var dst = (op2 >> 3) & 7;
            if (src == 6)
            {
                il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, addr); il.Emit(OpCodes.Call, PagesRead);
                StoreReg(il, dst, a, b, c, d, e, h, l);
            }
            else
            {
                il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, addr);
                LoadReg(il, src, a, b, c, d, e, h, l); il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Call, PagesWrite);
                writesDynamicMem = true;
            }
            return;
        }

        if (op2 is >= 0x80 and <= 0xBF)
        {
            var alu = (op2 >> 3) & 7;
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, addr); il.Emit(OpCodes.Call, PagesRead);
            EmitAlu(il, alu, a, f, q, liveFlags);
            return;
        }

        if (op2 == 0x36)
        {
            EmitZeroQ(il, q);
            var imm = pages.Read(pc++);
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, addr);
            il.Emit(OpCodes.Ldc_I4, (int)imm); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);
            writesDynamicMem = true;
            return;
        }

        if (op2 is 0x34 or 0x35)
        {
            var val = il.DeclareLocal(typeof(byte));
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, addr); il.Emit(OpCodes.Call, PagesRead); il.Emit(OpCodes.Stloc, val);
            il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, op2 == 0x34 ? IncFlagsMethod : DecFlagsMethod);
            il.Emit(OpCodes.Stloc, f);
            EmitSyncQ(il, f, q);
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, addr);
            il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(op2 == 0x34 ? OpCodes.Add : OpCodes.Sub); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);
            writesDynamicMem = true;
            return;
        }
    }

    private int CompileEd(ILGenerator il, byte opcode, ushort instrPc, int cycles, int instrCount, int rDelta,
        LocalBuilder localTStates, LocalBuilder localInstrs, LocalBuilder localExitPc,
        Label portDeniedLabel, ref bool hasPortDenied,
        Label ioExitLabel, ref bool hasIoExit,
        ref ushort pc, PagedMemory pages,
        LocalBuilder a, LocalBuilder b, LocalBuilder c, LocalBuilder d, LocalBuilder e, LocalBuilder h, LocalBuilder l,
        LocalBuilder sp, LocalBuilder f, LocalBuilder wz, LocalBuilder q, LocalBuilder localR,
        LocalBuilder localPages, LocalBuilder localPorts, byte liveFlags, byte pageIndex, byte maxPageIndex,
        ref bool terminal, ref ushort fallthroughPc, ref bool isDynamicPc, LocalBuilder dynamicPcLocal, out bool handledR)
    {
        handledR = false;
        int timing = Z180Timings.Ed[opcode];
        var x = opcode >> 6;
        var y = (opcode >> 3) & 7;
        var z = opcode & 7;

        void EmitPortBail()
        {
            if (rDelta != 0) EmitAdvanceRLocal(il, localR, rDelta);
            if (cycles != 0)
            {
                il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cycles); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
            }
            if (instrCount - 1 != 0)
            {
                il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, instrCount - 1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs);
            }
            il.Emit(OpCodes.Ldc_I4, (int)instrPc); il.Emit(OpCodes.Stloc, localExitPc);
            il.Emit(OpCodes.Br, portDeniedLabel);
        }

        void EmitPendingTStatesOnStack()
        {
            il.Emit(OpCodes.Ldloc, localTStates);
            if (cycles != 0) { il.Emit(OpCodes.Ldc_I4, cycles); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); }
        }

        if (x == 0)
        {
            if (z == 0) // IN0 r,(n)
            {
                var port = (ushort)pages.Read(pc++);
                var isInternalLbl = il.DefineLabel();
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxZ180Field);
                il.Emit(OpCodes.Ldc_I4, (int)port); il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, IsInternalIoPortMethod);
                il.Emit(OpCodes.Brtrue, isInternalLbl);
                hasPortDenied = true;
                EmitPortBail();

                il.MarkLabel(isInternalLbl);
                var val = il.DeclareLocal(typeof(byte));
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldc_I4, (int)port); il.Emit(OpCodes.Conv_U2);
                EmitPendingTStatesOnStack();
                il.Emit(OpCodes.Call, ReadInternalIoMethod);
                il.Emit(OpCodes.Stloc, val);
                if (y != 6) { il.Emit(OpCodes.Ldloc, val); StoreReg(il, y, a, b, c, d, e, h, l); }
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Carry); il.Emit(OpCodes.And);
                il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Call, Sz53PMethod); il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Stloc, f);
                EmitSyncQ(il, f, q);
                return timing;
            }
            if (z == 1) // OUT0 (n),r
            {
                var port = (ushort)pages.Read(pc++);
                var isInternalLbl = il.DefineLabel();
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxZ180Field);
                il.Emit(OpCodes.Ldc_I4, (int)port); il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, IsInternalIoPortMethod);
                il.Emit(OpCodes.Brtrue, isInternalLbl);
                hasPortDenied = true;
                EmitPortBail();

                il.MarkLabel(isInternalLbl);
                EmitZeroQ(il, q);
                hasIoExit = true;
                var doneWriteLbl = il.DefineLabel();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldc_I4, (int)port); il.Emit(OpCodes.Conv_U2);
                LoadReg(il, y, a, b, c, d, e, h, l); il.Emit(OpCodes.Conv_U1);
                EmitPendingTStatesOnStack();
                il.Emit(OpCodes.Ldc_I4, timing);
                il.Emit(OpCodes.Call, WriteInternalIoMethod);
                il.Emit(OpCodes.Brfalse, doneWriteLbl);

                // Mode/MMU/PRT/DMA changed: exit block cleanly at pc (after this instruction).
                EmitAdvanceRLocal(il, localR, rDelta + 2);
                il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cycles + timing); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
                il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, instrCount); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs);
                il.Emit(OpCodes.Ldc_I4, (int)pc); il.Emit(OpCodes.Stloc, localExitPc);
                il.Emit(OpCodes.Br, ioExitLabel);

                il.MarkLabel(doneWriteLbl);
                return timing;
            }
            // TST r / TST (HL)
            if (y == 6) { EmitGetWord(il, h, l); EmitReadByteDynamic(il, localPages); }
            else LoadReg(il, y, a, b, c, d, e, h, l);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.And); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Call, Sz53PMethod);
            il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Half); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Stloc, f);
            EmitSyncQ(il, f, q);
            return timing;
        }

        switch (opcode)
        {
            case 0x4C:
                EmitZeroQ(il, q);
                il.Emit(OpCodes.Ldloc, b); il.Emit(OpCodes.Ldloc, c); il.Emit(OpCodes.Mul); EmitSetWord(il, b, c);
                return timing;
            case 0x5C:
                EmitZeroQ(il, q);
                il.Emit(OpCodes.Ldloc, d); il.Emit(OpCodes.Ldloc, e); il.Emit(OpCodes.Mul); EmitSetWord(il, d, e);
                return timing;
            case 0x6C:
                EmitZeroQ(il, q);
                il.Emit(OpCodes.Ldloc, h); il.Emit(OpCodes.Ldloc, l); il.Emit(OpCodes.Mul); EmitSetWord(il, h, l);
                return timing;
            case 0x7C:
            {
                EmitZeroQ(il, q);
                var hi = il.DeclareLocal(typeof(int));
                il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Ldc_I4, 8); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Stloc, hi);
                il.Emit(OpCodes.Ldloc, hi);
                il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And);
                il.Emit(OpCodes.Mul); il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, sp);
                return timing;
            }
            case 0x64: // TST n
            {
                var n = pages.Read(pc++);
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, (int)n); il.Emit(OpCodes.And);
                il.Emit(OpCodes.Call, Sz53PMethod);
                il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Half); il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Stloc, f);
                EmitSyncQ(il, f, q);
                return timing;
            }
            case 0x74: // TSTIO n
            {
                var n = pages.Read(pc++);
                var isInternalLbl = il.DefineLabel();
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxZ180Field);
                il.Emit(OpCodes.Ldloc, c); il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, IsInternalIoPortMethod);
                il.Emit(OpCodes.Brtrue, isInternalLbl);
                hasPortDenied = true;
                EmitPortBail();

                il.MarkLabel(isInternalLbl);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldloc, c); il.Emit(OpCodes.Conv_U2);
                EmitPendingTStatesOnStack();
                il.Emit(OpCodes.Call, ReadInternalIoMethod);
                il.Emit(OpCodes.Ldc_I4, (int)n); il.Emit(OpCodes.And);
                il.Emit(OpCodes.Call, Sz53PMethod);
                il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Half); il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Stloc, f);
                EmitSyncQ(il, f, q);
                return timing;
            }
        }

        if (x == 1)
        {
            if (z == 0) // IN r,(C)
            {
                var port = il.DeclareLocal(typeof(ushort));
                EmitGetWord(il, b, c); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stloc, port);
                var val = il.DeclareLocal(typeof(byte));
                var gotVal = il.DefineLabel();
                var checkExternal = il.DefineLabel();

                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxZ180Field);
                il.Emit(OpCodes.Ldloc, port); il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, IsInternalIoPortMethod);
                il.Emit(OpCodes.Brfalse, checkExternal);

                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, port);
                EmitPendingTStatesOnStack();
                il.Emit(OpCodes.Call, ReadInternalIoMethod);
                il.Emit(OpCodes.Stloc, val);
                il.Emit(OpCodes.Br, gotVal);

                il.MarkLabel(checkExternal);
                var allowed = il.DefineLabel();
                il.Emit(OpCodes.Ldloc, localPorts); il.Emit(OpCodes.Ldloc, port); il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Callvirt, PortsCanAccess);
                il.Emit(OpCodes.Brtrue, allowed);
                hasPortDenied = true;
                EmitPortBail();

                il.MarkLabel(allowed);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxCpuField);
                il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cycles + timing); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stfld, CpuTStatesField);
                il.Emit(OpCodes.Ldloc, localPorts); il.Emit(OpCodes.Ldloc, port);
                il.Emit(OpCodes.Callvirt, PortsRead);
                il.Emit(OpCodes.Stloc, val);

                il.MarkLabel(gotVal);
                il.Emit(OpCodes.Ldloc, val); StoreReg(il, y, a, b, c, d, e, h, l);
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Carry); il.Emit(OpCodes.And);
                il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Call, Sz53PMethod); il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Stloc, f);
                EmitSyncQ(il, f, q);
                il.Emit(OpCodes.Ldloc, port); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, wz);
                return timing;
            }
            if (z == 1) // OUT (C),r
            {
                var port = il.DeclareLocal(typeof(ushort));
                EmitGetWord(il, b, c); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stloc, port);
                EmitZeroQ(il, q);
                hasIoExit = true;
                var doneOut = il.DefineLabel();
                var checkExternal = il.DefineLabel();

                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxZ180Field);
                il.Emit(OpCodes.Ldloc, port); il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, IsInternalIoPortMethod);
                il.Emit(OpCodes.Brfalse, checkExternal);

                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, port);
                LoadReg(il, y, a, b, c, d, e, h, l); il.Emit(OpCodes.Conv_U1);
                EmitPendingTStatesOnStack();
                il.Emit(OpCodes.Ldc_I4, timing);
                il.Emit(OpCodes.Call, WriteInternalIoMethod);
                il.Emit(OpCodes.Brfalse, doneOut);

                il.Emit(OpCodes.Ldloc, port); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, wz);
                EmitAdvanceRLocal(il, localR, rDelta + 2);
                il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cycles + timing); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
                il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, instrCount); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs);
                il.Emit(OpCodes.Ldc_I4, (int)pc); il.Emit(OpCodes.Stloc, localExitPc);
                il.Emit(OpCodes.Br, ioExitLabel);

                il.MarkLabel(checkExternal);
                var allowed = il.DefineLabel();
                il.Emit(OpCodes.Ldloc, localPorts); il.Emit(OpCodes.Ldloc, port); il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Callvirt, PortsCanAccess);
                il.Emit(OpCodes.Brtrue, allowed);
                hasPortDenied = true;
                EmitPortBail();

                il.MarkLabel(allowed);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxCpuField);
                il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cycles + timing); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stfld, CpuTStatesField);
                il.Emit(OpCodes.Ldloc, localPorts); il.Emit(OpCodes.Ldloc, port);
                LoadReg(il, y, a, b, c, d, e, h, l); il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Callvirt, PortsWrite);

                il.MarkLabel(doneOut);
                il.Emit(OpCodes.Ldloc, port); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, wz);
                return timing;
            }
            if (z == 2) // SBC/ADC HL,ss
            {
                var p = y >> 1;
                var isAdc = (y & 1) != 0;
                var oldHl = il.DeclareLocal(typeof(int));
                var rhs = il.DeclareLocal(typeof(int));
                var oldC = il.DeclareLocal(typeof(int));
                EmitGetWord(il, h, l); il.Emit(OpCodes.Stloc, oldHl);
                switch (p)
                {
                    case 0: EmitGetWord(il, b, c); break;
                    case 1: EmitGetWord(il, d, e); break;
                    case 2: il.Emit(OpCodes.Ldloc, oldHl); break;
                    case 3: il.Emit(OpCodes.Ldloc, sp); break;
                }
                il.Emit(OpCodes.Stloc, rhs);
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, oldC);
                il.Emit(OpCodes.Ldloc, oldHl); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, wz);

                if (liveFlags != 0)
                {
                    il.Emit(OpCodes.Ldloc, oldHl); il.Emit(OpCodes.Conv_U2);
                    il.Emit(OpCodes.Ldloc, rhs); il.Emit(OpCodes.Conv_U2);
                    il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Call, isAdc ? AdcHlFlagsMethod : SbcHlFlagsMethod);
                    il.Emit(OpCodes.Stloc, f);
                    EmitSyncQ(il, f, q);
                }

                il.Emit(OpCodes.Ldloc, oldHl);
                il.Emit(OpCodes.Ldloc, rhs);
                il.Emit(isAdc ? OpCodes.Add : OpCodes.Sub);
                il.Emit(OpCodes.Ldloc, oldC);
                il.Emit(isAdc ? OpCodes.Add : OpCodes.Sub);
                il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And);
                EmitSetWord(il, h, l);
                return timing;
            }
            if (z == 3) // LD (nn),dd / LD dd,(nn)
            {
                EmitZeroQ(il, q);
                var p = y >> 1;
                var isLoad = (y & 1) != 0;
                var nn = pages.ReadWord(pc); pc = unchecked((ushort)(pc + 2));
                if (isLoad)
                {
                    EmitReadWordConst(il, localPages, nn);
                    switch (p)
                    {
                        case 0: EmitSetWord(il, b, c); break;
                        case 1: EmitSetWord(il, d, e); break;
                        case 2: EmitSetWord(il, h, l); break;
                        case 3: il.Emit(OpCodes.Stloc, sp); break;
                    }
                }
                else
                {
                    EmitWriteWordConst(il, localPages, nn, () =>
                    {
                        switch (p)
                        {
                            case 0: EmitGetWord(il, b, c); break;
                            case 1: EmitGetWord(il, d, e); break;
                            case 2: EmitGetWord(il, h, l); break;
                            case 3: il.Emit(OpCodes.Ldloc, sp); break;
                        }
                    });
                    if (IsInCodePages(nn >> 8, pageIndex, maxPageIndex) || IsInCodePages(unchecked((ushort)(nn + 1)) >> 8, pageIndex, maxPageIndex))
                        terminal = true;
                }
                il.Emit(OpCodes.Ldc_I4, (int)unchecked((ushort)(nn + 1))); il.Emit(OpCodes.Stloc, wz);
                return timing;
            }
            if (z == 4) // NEG
            {
                if (liveFlags != 0)
                {
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Call, SubFlagsMethod);
                    il.Emit(OpCodes.Stloc, f);
                    EmitSyncQ(il, f, q);
                }
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Sub); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                return timing;
            }
            if (z == 5) // RETN / RETI
            {
                EmitZeroQ(il, q);
                EmitPopWord(il, sp, localPages);
                il.Emit(OpCodes.Stloc, dynamicPcLocal);
                il.Emit(OpCodes.Ldloc, dynamicPcLocal); il.Emit(OpCodes.Stloc, wz);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxIFF2Field); il.Emit(OpCodes.Stfld, CtxIFF1Field);
                isDynamicPc = true; terminal = true;
                return timing;
            }
            if (z == 6) // IM 0/1/2
            {
                EmitZeroQ(il, q);
                var im = opcode == 0x56 ? 1 : opcode == 0x5E ? 2 : 0;
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4, im); il.Emit(OpCodes.Stfld, CtxIMField);
                return timing;
            }
            // z == 7
            if (y == 0) { EmitZeroQ(il, q); il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stfld, CtxIField); return timing; }
            if (y == 1)
            {
                handledR = true;
                EmitZeroQ(il, q);
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Stloc, localR);
                return timing;
            }
            if (y is 2 or 3)
            {
                if (y == 3)
                {
                    handledR = true;
                    EmitAdvanceRLocal(il, localR, rDelta + 2);
                    il.Emit(OpCodes.Ldloc, localR); il.Emit(OpCodes.Stloc, a);
                }
                else
                {
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxIField); il.Emit(OpCodes.Stloc, a);
                }
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Carry); il.Emit(OpCodes.And);
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Call, Sz53Method); il.Emit(OpCodes.Or);
                var noIff2 = il.DefineLabel();
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxIFF2Field); il.Emit(OpCodes.Brfalse, noIff2);
                il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Parity); il.Emit(OpCodes.Or);
                il.MarkLabel(noIff2);
                il.Emit(OpCodes.Stloc, f);
                EmitSyncQ(il, f, q);
                return timing;
            }
            if (y is 4 or 5) // RRD / RLD
            {
                var hl = il.DeclareLocal(typeof(ushort));
                var val = il.DeclareLocal(typeof(byte));
                var res = il.DeclareLocal(typeof(byte));
                EmitGetWord(il, h, l); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stloc, hl);
                il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, hl); il.Emit(OpCodes.Call, PagesRead); il.Emit(OpCodes.Stloc, val);
                if (y == 4) // RRD
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, 4); il.Emit(OpCodes.Shl);
                    il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldc_I4, 4); il.Emit(OpCodes.Shr_Un);
                    il.Emit(OpCodes.Or); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stloc, res);
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, 0xf0); il.Emit(OpCodes.And);
                    il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldc_I4, 15); il.Emit(OpCodes.And);
                    il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, a);
                }
                else // RLD
                {
                    il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldc_I4, 4); il.Emit(OpCodes.Shl);
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, 15); il.Emit(OpCodes.And);
                    il.Emit(OpCodes.Or); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stloc, res);
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, 0xf0); il.Emit(OpCodes.And);
                    il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldc_I4, 4); il.Emit(OpCodes.Shr_Un);
                    il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, a);
                }
                il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, hl); il.Emit(OpCodes.Ldloc, res); il.Emit(OpCodes.Call, PagesWrite);
                il.Emit(OpCodes.Ldloc, hl); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, wz);
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, Z180TurboHelper.Carry); il.Emit(OpCodes.And);
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Call, Sz53PMethod); il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, f);
                EmitSyncQ(il, f, q);
                return timing;
            }
        }

        if (opcode is 0xA0 or 0xA8) // LDI / LDD
        {
            var inc = opcode == 0xA0;
            var moved = il.DeclareLocal(typeof(byte));
            il.Emit(OpCodes.Ldloc, localPages); EmitGetWord(il, h, l); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Call, PagesRead); il.Emit(OpCodes.Stloc, moved);
            il.Emit(OpCodes.Ldloc, localPages); EmitGetWord(il, d, e); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Ldloc, moved); il.Emit(OpCodes.Call, PagesWrite);
            if (inc) { EmitIncWord(il, h, l); EmitIncWord(il, d, e); }
            else { EmitDecWord(il, h, l); EmitDecWord(il, d, e); }
            EmitDecWord(il, b, c);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Ldloc, moved);
            EmitGetWord(il, b, c); il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, LdiFlagsMethod); il.Emit(OpCodes.Stloc, f);
            EmitSyncQ(il, f, q);
            return timing;
        }

        if (opcode is 0xA1 or 0xA9) // CPI / CPD
        {
            var inc = opcode == 0xA1;
            var val = il.DeclareLocal(typeof(byte));
            il.Emit(OpCodes.Ldloc, localPages); EmitGetWord(il, h, l); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Call, PagesRead); il.Emit(OpCodes.Stloc, val);
            if (inc) EmitIncWord(il, h, l); else EmitDecWord(il, h, l);
            EmitDecWord(il, b, c);
            il.Emit(OpCodes.Ldloc, wz); il.Emit(OpCodes.Ldc_I4_1); il.Emit(inc ? OpCodes.Add : OpCodes.Sub); il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, wz);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Ldloc, val);
            EmitGetWord(il, b, c); il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, CpiFlagsMethod); il.Emit(OpCodes.Stloc, f);
            EmitSyncQ(il, f, q);
            return timing;
        }

        return timing;
    }
}
