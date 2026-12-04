using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;

namespace Hc2000.Z80.Turbo;

/// <summary>
/// Compiles a sequence of contiguous Z80 instructions into a host dynamic method.
/// Registers are kept in host locals through the block, flags are calculated lazily or skipped when dead,
/// cycles are added as a single block total, and static branches directly chain blocks.
/// </summary>
public sealed class TurboCompiler
{
    private const int MaxBlockInstructions = 64;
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
    private const int RegPages = 1 << 11;
    private const int RegPorts = 1 << 12;
    private const int AllCoreRegs = RegA | RegB | RegC | RegD | RegE | RegH | RegL | RegSP | RegIX | RegIY | RegF;

    private sealed class CompiledTemplate
    {
        public required ushort EntryPC;
        public required byte EndPageIndex;
        public required byte[] CodeBytes;
        public required TurboBlockRunner Runner;
        public required int MaxCycles;
        public required bool IsDynamicPc;
        public required ushort FallthroughPC;
        public required bool HasBranchTarget;
        public required ushort BranchTargetPC;
        public CompiledTemplate? Next;
    }

    private static readonly ConcurrentDictionary<ulong, CompiledTemplate> SharedTemplates = new();
    private static readonly object[] CompileLocks = Enumerable.Range(0, 64).Select(_ => new object()).ToArray();

    private static readonly MethodInfo PagesRead = typeof(PagedMemory).GetMethod(nameof(PagedMemory.Read), [typeof(ushort)])!;
    private static readonly MethodInfo PagesReadWord = typeof(PagedMemory).GetMethod(nameof(PagedMemory.ReadWord), [typeof(ushort)])!;
    private static readonly MethodInfo PagesWrite = typeof(PagedMemory).GetMethod(nameof(PagedMemory.Write), [typeof(ushort), typeof(byte)])!;
    private static readonly MethodInfo PagesWriteWord = typeof(PagedMemory).GetMethod(nameof(PagedMemory.WriteWord), [typeof(ushort), typeof(ushort)])!;
    private static readonly MethodInfo FastLdirMethod = typeof(TurboHelper).GetMethod(nameof(TurboHelper.FastLdir), [typeof(TurboContext), typeof(ushort), typeof(ushort)])!;
    private static readonly MethodInfo FastLddrMethod = typeof(TurboHelper).GetMethod(nameof(TurboHelper.FastLddr), [typeof(TurboContext), typeof(ushort), typeof(ushort)])!;
    private static readonly MethodInfo FastCpirMethod = typeof(TurboHelper).GetMethod(nameof(TurboHelper.FastCpir), [typeof(TurboContext), typeof(ushort), typeof(ushort)])!;
    private static readonly MethodInfo FastCpdrMethod = typeof(TurboHelper).GetMethod(nameof(TurboHelper.FastCpdr), [typeof(TurboContext), typeof(ushort), typeof(ushort)])!;
    private static readonly MethodInfo PortsCanAccess = typeof(IPagedPortHandler).GetMethod(nameof(IPagedPortHandler.CanAccess), [typeof(ushort), typeof(bool)])!;
    private static readonly MethodInfo PortsRead = typeof(IPagedPortHandler).GetMethod(nameof(IPagedPortHandler.Read), [typeof(ushort)])!;
    private static readonly MethodInfo PortsWrite = typeof(IPagedPortHandler).GetMethod(nameof(IPagedPortHandler.Write), [typeof(ushort), typeof(byte)])!;

    private static readonly MethodInfo IncFlagsMethod = typeof(TurboHelper).GetMethod(nameof(TurboHelper.IncFlags), [typeof(byte), typeof(byte)])!;
    private static readonly MethodInfo DecFlagsMethod = typeof(TurboHelper).GetMethod(nameof(TurboHelper.DecFlags), [typeof(byte), typeof(byte)])!;
    private static readonly MethodInfo AddFlagsMethod = typeof(TurboHelper).GetMethod(nameof(TurboHelper.AddFlags), [typeof(byte), typeof(byte), typeof(int)])!;
    private static readonly MethodInfo SubFlagsMethod = typeof(TurboHelper).GetMethod(nameof(TurboHelper.SubFlags), [typeof(byte), typeof(byte), typeof(int)])!;
    private static readonly MethodInfo LogicFlagsMethod = typeof(TurboHelper).GetMethod(nameof(TurboHelper.LogicFlags), [typeof(byte), typeof(bool)])!;
    private static readonly MethodInfo AddHlFlagsMethod = typeof(TurboHelper).GetMethod(nameof(TurboHelper.AddHlFlags), [typeof(ushort), typeof(ushort), typeof(byte)])!;
    private static readonly MethodInfo AdcHlFlagsMethod = typeof(TurboHelper).GetMethod(nameof(TurboHelper.AdcHlFlags), [typeof(ushort), typeof(ushort), typeof(byte)])!;
    private static readonly MethodInfo SbcHlFlagsMethod = typeof(TurboHelper).GetMethod(nameof(TurboHelper.SbcHlFlags), [typeof(ushort), typeof(ushort), typeof(byte)])!;
    private static readonly MethodInfo DaaMethod = typeof(TurboHelper).GetMethod(nameof(TurboHelper.Daa), [typeof(byte), typeof(byte)])!;

    private static readonly FieldInfo CtxAField = typeof(TurboContext).GetField(nameof(TurboContext.A))!;
    private static readonly FieldInfo CtxBField = typeof(TurboContext).GetField(nameof(TurboContext.B))!;
    private static readonly FieldInfo CtxCField = typeof(TurboContext).GetField(nameof(TurboContext.C))!;
    private static readonly FieldInfo CtxDField = typeof(TurboContext).GetField(nameof(TurboContext.D))!;
    private static readonly FieldInfo CtxEField = typeof(TurboContext).GetField(nameof(TurboContext.E))!;
    private static readonly FieldInfo CtxHField = typeof(TurboContext).GetField(nameof(TurboContext.H))!;
    private static readonly FieldInfo CtxLField = typeof(TurboContext).GetField(nameof(TurboContext.L))!;
    private static readonly FieldInfo CtxSPField = typeof(TurboContext).GetField(nameof(TurboContext.SP))!;
    private static readonly FieldInfo CtxIXField = typeof(TurboContext).GetField(nameof(TurboContext.IX))!;
    private static readonly FieldInfo CtxIYField = typeof(TurboContext).GetField(nameof(TurboContext.IY))!;
    private static readonly FieldInfo CtxFField = typeof(TurboContext).GetField(nameof(TurboContext.F))!;
    private static readonly FieldInfo CtxPagesField = typeof(TurboContext).GetField(nameof(TurboContext.Pages))!;
    private static readonly FieldInfo CtxPortsField = typeof(TurboContext).GetField(nameof(TurboContext.Ports))!;
    private static readonly FieldInfo CtxTStatesField = typeof(TurboContext).GetField(nameof(TurboContext.TStates))!;
    private static readonly FieldInfo CtxTStatesLimitField = typeof(TurboContext).GetField(nameof(TurboContext.TStatesLimit))!;
    private static readonly FieldInfo CtxInstructionsRanField = typeof(TurboContext).GetField(nameof(TurboContext.InstructionsRan))!;
    private static readonly FieldInfo CtxMaxInstructionsField = typeof(TurboContext).GetField(nameof(TurboContext.MaxInstructions))!;
    private static readonly FieldInfo CtxPcField = typeof(TurboContext).GetField(nameof(TurboContext.PC))!;
    private static readonly FieldInfo CtxStopBurstField = typeof(TurboContext).GetField(nameof(TurboContext.StopBurst))!;
    private static readonly FieldInfo CtxCpuField = typeof(TurboContext).GetField(nameof(TurboContext.Cpu))!;
    private static readonly FieldInfo CtxIFF1Field = typeof(TurboContext).GetField(nameof(TurboContext.IFF1))!;
    private static readonly FieldInfo CtxIFF2Field = typeof(TurboContext).GetField(nameof(TurboContext.IFF2))!;
    private static readonly FieldInfo CtxIMField = typeof(TurboContext).GetField(nameof(TurboContext.IM))!;
    private static readonly FieldInfo CtxIField = typeof(TurboContext).GetField(nameof(TurboContext.I))!;
    private static readonly FieldInfo CtxRField = typeof(TurboContext).GetField(nameof(TurboContext.R))!;
    private static readonly FieldInfo CpuTStatesField = typeof(Z80).GetField(nameof(Z80.TStates), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
    private static readonly MethodInfo SzpMethod = typeof(TurboHelper).GetMethod(nameof(TurboHelper.Szp), [typeof(int)])!;
    private static readonly MethodInfo SzMethod = typeof(TurboHelper).GetMethod(nameof(TurboHelper.Sz), [typeof(int)])!;
    private static readonly FieldInfo BlockNextField = typeof(TurboBlock).GetField(nameof(TurboBlock.NextBlock))!;
    private static readonly FieldInfo BlockBranchField = typeof(TurboBlock).GetField(nameof(TurboBlock.BranchBlock))!;

    private readonly TurboBlockCache cache;

    public TurboCompiler(TurboBlockCache cache)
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

    private static bool CanInlineSkipBody(ushort startPc, ushort skipPc, byte pageIndex, byte maxPageIndex, PagedMemory pages, int remainingSlots)
    {
        if (skipPc <= startPc || (skipPc - startPc) > 24) return false;
        if (!IsInCodePages(skipPc >> 8, pageIndex, maxPageIndex)) return false;
        var p = startPc;
        var count = 0;
        while (p < skipPc && count < remainingSlots)
        {
            var op = pages.Read(p);
            int len;
            if (op == 0xCB)
            {
                var cb = pages.Read(unchecked((ushort)(p + 1)));
                if ((cb & 7) == 6) return false;
                len = 2;
            }
            else if (op == 0xED)
            {
                var ed = pages.Read(unchecked((ushort)(p + 1)));
                if (ed is 0x42 or 0x52 or 0x62 or 0x72 or 0x4A or 0x5A or 0x6A or 0x7A or 0x44)
                    len = 2;
                else
                    return false;
            }
            else if (op is 0x00 or 0x0A or 0x1A or 0x03 or 0x13 or 0x23 or 0x33 or 0x0B or 0x1B or 0x2B or 0x3B
                or 0xEB or 0xD9 or 0x08 or 0xF9 or 0x09 or 0x19 or 0x29 or 0x39
                or 0x07 or 0x0F or 0x17 or 0x1F or 0x27 or 0x2F or 0x37 or 0x3F
                or 0xC1 or 0xD1 or 0xE1 or 0xF1 or 0xC5 or 0xD5 or 0xE5 or 0xF5
                or 0x04 or 0x0C or 0x14 or 0x1C or 0x24 or 0x2C or 0x3C
                or 0x05 or 0x0D or 0x15 or 0x1D or 0x25 or 0x2D or 0x3D
                or (>= 0x80 and <= 0xBF)
                or (>= 0x40 and <= 0x6F) or (>= 0x78 and <= 0x7F))
            {
                len = 1;
            }
            else if (op is 0x06 or 0x0E or 0x16 or 0x1E or 0x26 or 0x2E or 0x3E
                or 0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xEE or 0xF6 or 0xFE)
            {
                len = 2;
            }
            else if (op is 0x01 or 0x11 or 0x21 or 0x31 or 0x3A or 0x2A)
            {
                len = 3;
            }
            else
            {
                return false;
            }
            p = unchecked((ushort)(p + len));
            count++;
        }
        return p == skipPc && count > 0;
    }

    public TurboBlock Compile(ushort entryPc, PagedMemory pages)
    {
        var pageIndex = (byte)(entryPc >> 8);
        var slotIndex = entryPc >> 14;
        var maxPageIndex = (pageIndex + 1) <= 255 && (((pageIndex + 1) >> 6) == slotIndex) ? (byte)(pageIndex + 1) : pageIndex;
        var pageVersion = cache.GetPageVersion(entryPc);

        Span<byte> liveFlagsAfter = stackalloc byte[MaxBlockInstructions];
        var codeLen = ScanBlock(entryPc, pageIndex, maxPageIndex, pages, liveFlagsAfter, out var readMask, out var writeMask, out var endPageIndex, out var hasConditionalExit);
        Span<byte> codeBuf = stackalloc byte[Math.Max(1, codeLen)];
        for (var i = 0; i < codeBuf.Length; i++)
            codeBuf[i] = pages.Read(unchecked((ushort)(entryPc + i)));

        var hash = HashBlock(entryPc, codeBuf);
        if (TryFindTemplate(hash, entryPc, codeBuf, out var cached))
            return InstantiateBlock(cached, pageIndex, pageVersion);

        lock (CompileLocks[hash & 63])
        {
            if (TryFindTemplate(hash, entryPc, codeBuf, out cached))
                return InstantiateBlock(cached, pageIndex, pageVersion);

            var compiled = CompileTemplate(entryPc, pageIndex, maxPageIndex, endPageIndex, pageVersion, pages, liveFlagsAfter, readMask, writeMask, hasConditionalExit, codeBuf);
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
                            IsDynamicPc = compiled.IsDynamicPc,
                            FallthroughPC = compiled.FallthroughPC,
                            HasBranchTarget = compiled.HasBranchTarget,
                            BranchTargetPC = compiled.BranchTargetPC,
                            Next = existing
                        };
                    });
            }
            return InstantiateBlock(compiled, pageIndex, pageVersion);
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

    private static TurboBlock InstantiateBlock(CompiledTemplate t, byte pageIndex, uint pageVersion)
    {
        var block = new TurboBlock
        {
            EntryPC = t.EntryPC,
            PageIndex = pageIndex,
            EndPageIndex = t.EndPageIndex,
            PageVersion = pageVersion,
            Runner = t.Runner,
            MaxCycles = t.MaxCycles,
            IsDynamicPc = t.IsDynamicPc,
            FallthroughPC = t.FallthroughPC,
            HasBranchTarget = t.HasBranchTarget,
            BranchTargetPC = t.BranchTargetPC
        };
        if (!t.IsDynamicPc && t.FallthroughPC == t.EntryPC) block.NextBlock = block;
        if (t.HasBranchTarget && t.BranchTargetPC == t.EntryPC) block.BranchBlock = block;
        return block;
    }

    private static int ScanBlock(ushort entryPc, byte pageIndex, byte maxPageIndex, PagedMemory pages, Span<byte> liveFlagsAfter, out int readMask, out int writeMask, out byte endPageIndex, out bool hasConditionalExit)
    {
        Span<byte> read = stackalloc byte[MaxBlockInstructions];
        Span<byte> written = stackalloc byte[MaxBlockInstructions];
        var pc = entryPc;
        var count = 0;
        var stop = false;
        var maxBytes = 0;
        var forwardHops = 0;
        var condExit = false;
        int rm = 0, wm = 0;

        while (!stop && count < MaxBlockInstructions)
        {
            if (count > 0 && (!IsInCodePages(pc >> 8, pageIndex, maxPageIndex) || pc < entryPc || (pc - entryPc) > 480)) break;
            var offset = (ushort)(pc - entryPc);
            var op = pages.Read(pc);
            if (offset + 1 > maxBytes) maxBytes = offset + 1;
            byte r = AllDocFlags, w = 0;

            if (op == 0xCB)
            {
                var cb = pages.Read(unchecked((ushort)(pc + 1)));
                pc = unchecked((ushort)(pc + 2));
                var x = cb >> 6;
                var y = (cb >> 3) & 7;
                var z = cb & 7;
                var rb = RegBit(z);
                rm |= rb;
                if (x != 1 && z != 6) wm |= rb;
                if (x == 1) { r = 0; w = NoCarryFlags; rm |= RegF; wm |= RegF; }
                else if (x is 2 or 3) { r = 0; w = 0; }
                else { r = y is 2 or 3 ? (byte)TurboHelper.Carry : (byte)0; w = AllDocFlags; rm |= RegF; wm |= RegF; }
            }
            else if (op == 0xED)
            {
                var ed = pages.Read(unchecked((ushort)(pc + 1)));
                if (offset + 2 > maxBytes) maxBytes = offset + 2;
                if (ed is 0xA2 or 0xA3 or 0xAA or 0xAB or 0xB2 or 0xB3 or 0xBA or 0xBB or 0xB0 or 0xB8 or 0xB1 or 0xB9)
                {
                    if (count > 0) break;
                    read[count] = AllDocFlags; written[count] = 0; count++;
                    break;
                }
                pc = unchecked((ushort)(pc + 2));
                var x = ed >> 6;
                var y = (ed >> 3) & 7;
                var z = ed & 7;
                if (x == 1)
                {
                    if (z == 0) { r = AllDocFlags; w = 0; condExit = true; rm |= RegB | RegC | RegF | RegPorts; wm |= RegF | (y == 6 ? 0 : RegBit(y)); }
                    else if (z == 1) { r = AllDocFlags; w = 0; condExit = true; rm |= RegB | RegC | RegPorts | (y == 6 ? 0 : RegBit(y)); }
                    else if (z == 2) { r = TurboHelper.Carry; w = AllDocFlags; var pb = PairBit(y >> 1); rm |= RegH | RegL | pb | RegF; wm |= RegH | RegL | RegF; }
                    else if (z == 3)
                    {
                        var nn = pages.ReadWord(pc);
                        pc = unchecked((ushort)(pc + 2)); r = 0; w = 0;
                        var pb = PairBit(y >> 1);
                        rm |= RegPages;
                        if ((y & 1) == 0)
                        {
                            rm |= pb;
                            if (IsInCodePages(nn >> 8, pageIndex, maxPageIndex) || IsInCodePages(unchecked((ushort)(nn + 1)) >> 8, pageIndex, maxPageIndex))
                                stop = true;
                        }
                        else wm |= pb;
                    }
                    else if (z == 4) { r = 0; w = AllDocFlags; rm |= RegA; wm |= RegA | RegF; }
                    else if (z == 5) { r = AllDocFlags; w = 0; rm |= RegSP | RegPages; wm |= RegSP; stop = true; }
                    else if (z == 6) { r = 0; w = 0; }
                    else if (z == 7)
                    {
                        if (y is 0 or 1) { r = 0; w = 0; rm |= RegA; }
                        else if (y is 2 or 3) { r = 0; w = NoCarryFlags; rm |= RegF; wm |= RegA | RegF; }
                        else if (y is 4 or 5) { r = 0; w = NoCarryFlags; rm |= RegA | RegH | RegL | RegF | RegPages; wm |= RegA | RegF; }
                        else { r = 0; w = 0; }
                    }
                }
                else if (ed is 0xA0 or 0xA8) { r = 0; w = TurboHelper.Half | TurboHelper.Subtract | TurboHelper.Parity; rm |= RegB | RegC | RegD | RegE | RegH | RegL | RegF | RegPages; wm |= RegB | RegC | RegD | RegE | RegH | RegL | RegF; }
                else if (ed is 0xA1 or 0xA9) { r = 0; w = NoCarryFlags; rm |= RegA | RegB | RegC | RegH | RegL | RegF | RegPages; wm |= RegB | RegC | RegH | RegL | RegF; }
                else { r = 0; w = 0; }
            }
            else if (op is 0xDD or 0xFD)
            {
                var op2 = pages.Read(unchecked((ushort)(pc + 1)));
                if (offset + 2 > maxBytes) maxBytes = offset + 2;
                if (!IsSupportedIndexOp2(op2))
                {
                    if (count > 0) break;
                    read[count] = AllDocFlags; written[count] = 0; count++;
                    break;
                }
                pc = unchecked((ushort)(pc + 2));
                var idxBit = op == 0xDD ? RegIX : RegIY;
                if (op2 == 0x21) { pc = unchecked((ushort)(pc + 2)); r = 0; w = 0; wm |= idxBit; }
                else if (op2 == 0x22)
                {
                    var nn = pages.ReadWord(pc);
                    pc = unchecked((ushort)(pc + 2)); r = 0; w = 0; rm |= idxBit | RegPages;
                    if (IsInCodePages(nn >> 8, pageIndex, maxPageIndex) || IsInCodePages(unchecked((ushort)(nn + 1)) >> 8, pageIndex, maxPageIndex))
                        stop = true;
                }
                else if (op2 == 0x2A) { pc = unchecked((ushort)(pc + 2)); r = 0; w = 0; rm |= RegPages; wm |= idxBit; }
                else if (op2 is 0x23 or 0x2B) { r = 0; w = 0; rm |= idxBit; wm |= idxBit; }
                else if (op2 == 0xE5) { r = 0; w = 0; rm |= idxBit | RegSP | RegPages; wm |= RegSP; }
                else if (op2 == 0xE1) { r = 0; w = 0; rm |= RegSP | RegPages; wm |= idxBit | RegSP; }
                else if (op2 == 0xF9) { r = 0; w = 0; rm |= idxBit; wm |= RegSP; }
                else if (op2 == 0xE3) { r = 0; w = 0; rm |= idxBit | RegSP | RegPages; wm |= idxBit; }
                else if (op2 == 0xE9) { r = AllDocFlags; w = 0; rm |= idxBit; stop = true; }
                else if (op2 is 0x09 or 0x19 or 0x29 or 0x39)
                {
                    r = 0; w = HncFlags;
                    var p = (op2 >> 4) & 3;
                    rm |= idxBit | RegF | (p == 2 ? idxBit : PairBit(p));
                    wm |= idxBit | RegF;
                }
                else if (op2 is >= 0x40 and <= 0x7F && ((op2 & 7) == 6 || ((op2 >> 3) & 7) == 6))
                {
                    pc = unchecked((ushort)(pc + 1)); r = 0; w = 0;
                    var src = op2 & 7; var dst = (op2 >> 3) & 7;
                    rm |= idxBit | RegPages;
                    if (src == 6) wm |= RegBit(dst); else rm |= RegBit(src);
                }
                else if (op2 is >= 0x80 and <= 0xBF && (op2 & 7) == 6)
                {
                    pc = unchecked((ushort)(pc + 1));
                    var alu = (op2 >> 3) & 7;
                    r = alu is 1 or 3 ? (byte)TurboHelper.Carry : (byte)0;
                    w = AllDocFlags;
                    rm |= idxBit | RegA | RegF | RegPages;
                    wm |= (alu == 7 ? 0 : RegA) | RegF;
                }
                else if (op2 == 0x36) { pc = unchecked((ushort)(pc + 2)); r = 0; w = 0; rm |= idxBit | RegPages; }
                else if (op2 is 0x34 or 0x35) { pc = unchecked((ushort)(pc + 1)); r = 0; w = NoCarryFlags; rm |= idxBit | RegF | RegPages; wm |= RegF; }
                else if (op2 == 0xCB)
                {
                    var bitOp = pages.Read(unchecked((ushort)(pc + 1)));
                    pc = unchecked((ushort)(pc + 2));
                    var x = bitOp >> 6;
                    var y = (bitOp >> 3) & 7;
                    var z = bitOp & 7;
                    rm |= idxBit | RegPages;
                    if (x != 1 && z != 6) wm |= RegBit(z);
                    if (x == 1) { r = 0; w = NoCarryFlags; rm |= RegF; wm |= RegF; }
                    else if (x is 2 or 3) { r = 0; w = 0; }
                    else { r = y is 2 or 3 ? (byte)TurboHelper.Carry : (byte)0; w = AllDocFlags; rm |= RegF; wm |= RegF; }
                }
                else { r = AllDocFlags; w = 0; rm |= AllCoreRegs | RegPages; wm |= AllCoreRegs; }
            }
            else if (op is 0x76 or 0xDB or 0xD3)
            {
                if (count > 0) break;
                read[count] = AllDocFlags; written[count] = 0; count++;
                break;
            }
            else
            {
                pc = unchecked((ushort)(pc + 1));
                if (op == 0xC3)
                {
                    var target = pages.ReadWord(pc);
                    pc = unchecked((ushort)(pc + 2));
                    r = 0; w = 0;
                    if (target >= pc && IsInCodePages(pc >> 8, pageIndex, maxPageIndex) && IsInCodePages(target >> 8, pageIndex, maxPageIndex) && (target - entryPc) <= 480 && forwardHops < 2)
                    {
                        var endBeforeJump = (ushort)(pc - entryPc);
                        if (endBeforeJump > maxBytes) maxBytes = endBeforeJump;
                        pc = target;
                        forwardHops++;
                    }
                    else { r = AllDocFlags; stop = true; }
                }
                else if (op == 0x18)
                {
                    var off = (sbyte)pages.Read(pc);
                    pc = unchecked((ushort)(pc + 1));
                    var target = unchecked((ushort)(pc + off));
                    r = 0; w = 0;
                    if (off >= 0 && target >= pc && IsInCodePages(pc >> 8, pageIndex, maxPageIndex) && IsInCodePages(target >> 8, pageIndex, maxPageIndex) && (target - entryPc) <= 480 && forwardHops < 2)
                    {
                        var endBeforeJump = (ushort)(pc - entryPc);
                        if (endBeforeJump > maxBytes) maxBytes = endBeforeJump;
                        pc = target;
                        forwardHops++;
                    }
                    else { r = AllDocFlags; stop = true; }
                }
                else if (op == 0xE9) { r = AllDocFlags; w = 0; rm |= RegH | RegL; stop = true; }
                else if (op is 0x20 or 0x28 or 0x30 or 0x38)
                {
                    var off = (sbyte)pages.Read(pc);
                    pc = unchecked((ushort)(pc + 1));
                    var skipPc = unchecked((ushort)(pc + off));
                    r = AllDocFlags; w = 0; rm |= RegF;
                    if (off is > 0 and <= 24 && CanInlineSkipBody(pc, skipPc, pageIndex, maxPageIndex, pages, MaxBlockInstructions - count - 1))
                    {
                        condExit = true;
                    }
                    else
                    {
                        stop = true;
                    }
                }
                else if ((op & 0xC7) == 0xC2)
                {
                    var target = pages.ReadWord(pc);
                    pc = unchecked((ushort)(pc + 2));
                    r = AllDocFlags; w = 0; rm |= RegF;
                    if (target > pc && (target - pc) <= 24 && CanInlineSkipBody(pc, target, pageIndex, maxPageIndex, pages, MaxBlockInstructions - count - 1))
                    {
                        condExit = true;
                    }
                    else
                    {
                        stop = true;
                    }
                }
                else if (op == 0x10) { pc = unchecked((ushort)(pc + 1)); r = AllDocFlags; w = 0; rm |= RegB; wm |= RegB; stop = true; }
                else if (op == 0xCD) { pc = unchecked((ushort)(pc + 2)); r = AllDocFlags; w = 0; rm |= RegSP | RegPages; wm |= RegSP; stop = true; }
                else if ((op & 0xC7) == 0xC4) { pc = unchecked((ushort)(pc + 2)); r = AllDocFlags; w = 0; rm |= RegF | RegSP | RegPages; wm |= RegSP; stop = true; }
                else if (op == 0xC9) { r = AllDocFlags; w = 0; rm |= RegSP | RegPages; wm |= RegSP; stop = true; }
                else if ((op & 0xC7) == 0xC0) { r = AllDocFlags; w = 0; rm |= RegF | RegSP | RegPages; wm |= RegSP; stop = true; }
                else if ((op & 0xC7) == 0xC7) { r = AllDocFlags; w = 0; rm |= RegSP | RegPages; wm |= RegSP; stop = true; }
                else if (op == 0x00 || op is 0xF3 or 0xFB) { r = 0; w = 0; }
                else if (op is >= 0x40 and <= 0x7F)
                {
                    var src = op & 7; var dst = (op >> 3) & 7;
                    if (dst == 6) { r = AllDocFlags; w = 0; condExit = true; rm |= RegH | RegL | RegPages | RegBit(src); }
                    else if (src == 6) { r = 0; w = 0; rm |= RegH | RegL | RegPages; wm |= RegBit(dst); }
                    else { r = 0; w = 0; rm |= RegBit(src); wm |= RegBit(dst); }
                }
                else if (op is 0x06 or 0x0E or 0x16 or 0x1E or 0x26 or 0x2E or 0x3E) { pc = unchecked((ushort)(pc + 1)); r = 0; w = 0; wm |= RegBit((op >> 3) & 7); }
                else if (op == 0x36) { pc = unchecked((ushort)(pc + 1)); r = AllDocFlags; w = 0; condExit = true; rm |= RegH | RegL | RegPages; }
                else if (op == 0x02) { r = AllDocFlags; w = 0; condExit = true; rm |= RegA | RegB | RegC | RegPages; }
                else if (op == 0x12) { r = AllDocFlags; w = 0; condExit = true; rm |= RegA | RegD | RegE | RegPages; }
                else if (op == 0x0A) { r = 0; w = 0; rm |= RegB | RegC | RegPages; wm |= RegA; }
                else if (op == 0x1A) { r = 0; w = 0; rm |= RegD | RegE | RegPages; wm |= RegA; }
                else if (op is 0x01 or 0x11 or 0x21 or 0x31) { pc = unchecked((ushort)(pc + 2)); r = 0; w = 0; wm |= PairBit((op >> 4) & 3); }
                else if (op is 0x03 or 0x13 or 0x23 or 0x33 or 0x0B or 0x1B or 0x2B or 0x3B) { r = 0; w = 0; var pb = PairBit((op >> 4) & 3); rm |= pb; wm |= pb; }
                else if (op == 0x3A) { pc = unchecked((ushort)(pc + 2)); r = 0; w = 0; rm |= RegPages; wm |= RegA; }
                else if (op == 0x2A) { pc = unchecked((ushort)(pc + 2)); r = 0; w = 0; rm |= RegPages; wm |= RegH | RegL; }
                else if (op is 0x32 or 0x22)
                {
                    var nn = pages.ReadWord(pc);
                    pc = unchecked((ushort)(pc + 2));
                    r = 0; w = 0;
                    rm |= RegPages | (op == 0x32 ? RegA : (RegH | RegL));
                    if (IsInCodePages(nn >> 8, pageIndex, maxPageIndex) || (op == 0x22 && IsInCodePages(unchecked((ushort)(nn + 1)) >> 8, pageIndex, maxPageIndex)))
                        stop = true;
                }
                else if (op is 0xC5 or 0xD5 or 0xE5 or 0xF5)
                {
                    var p = (op >> 4) & 3;
                    r = p == 3 ? AllDocFlags : (byte)0; w = 0;
                    rm |= RegSP | RegPages | (p == 3 ? (RegA | RegF) : PairBit(p));
                    wm |= RegSP;
                }
                else if (op is 0xC1 or 0xD1 or 0xE1 or 0xF1)
                {
                    var p = (op >> 4) & 3;
                    r = 0; w = p == 3 ? AllDocFlags : (byte)0;
                    rm |= RegSP | RegPages;
                    wm |= RegSP | (p == 3 ? (RegA | RegF) : PairBit(p));
                }
                else if (op == 0xEB) { r = 0; w = 0; rm |= RegD | RegE | RegH | RegL; wm |= RegD | RegE | RegH | RegL; }
                else if (op == 0xD9) { r = 0; w = 0; rm |= RegB | RegC | RegD | RegE | RegH | RegL; wm |= RegB | RegC | RegD | RegE | RegH | RegL; }
                else if (op == 0x08) { r = AllDocFlags; w = 0; rm |= RegA | RegF; wm |= RegA | RegF; }
                else if (op == 0xE3) { r = 0; w = 0; rm |= RegSP | RegH | RegL | RegPages; wm |= RegH | RegL; }
                else if (op == 0xF9) { r = 0; w = 0; rm |= RegH | RegL; wm |= RegSP; }
                else if (op is 0x34 or 0x35) { r = AllDocFlags; w = NoCarryFlags; condExit = true; rm |= RegH | RegL | RegF | RegPages; wm |= RegF; }
                else if (op is 0x04 or 0x0C or 0x14 or 0x1C or 0x24 or 0x2C or 0x3C
                    or 0x05 or 0x0D or 0x15 or 0x1D or 0x25 or 0x2D or 0x3D)
                {
                    r = 0; w = NoCarryFlags;
                    var rb = RegBit((op >> 3) & 7);
                    rm |= rb | RegF; wm |= rb | RegF;
                }
                else if (op is >= 0x80 and <= 0xBF)
                {
                    var alu = (op >> 3) & 7;
                    r = alu is 1 or 3 ? (byte)TurboHelper.Carry : (byte)0;
                    w = AllDocFlags;
                    rm |= (op == 0xAF || op == 0x97 ? 0 : RegA | RegBit(op & 7)) | (alu is 1 or 3 ? RegF : 0);
                    wm |= (alu == 7 ? 0 : RegA) | RegF;
                }
                else if (op is 0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xEE or 0xF6 or 0xFE)
                {
                    pc = unchecked((ushort)(pc + 1));
                    var alu = (op >> 3) & 7;
                    r = alu is 1 or 3 ? (byte)TurboHelper.Carry : (byte)0;
                    w = AllDocFlags;
                    rm |= RegA | (alu is 1 or 3 ? RegF : 0);
                    wm |= (alu == 7 ? 0 : RegA) | RegF;
                }
                else if (op is 0x09 or 0x19 or 0x29 or 0x39)
                {
                    r = 0; w = HncFlags;
                    rm |= RegH | RegL | PairBit((op >> 4) & 3) | RegF;
                    wm |= RegH | RegL | RegF;
                }
                else if (op is 0x07 or 0x0F or 0x17 or 0x1F) { r = op is 0x17 or 0x1F ? (byte)TurboHelper.Carry : (byte)0; w = HncFlags; rm |= RegA | RegF; wm |= RegA | RegF; }
                else if (op is 0x37 or 0x3F) { r = op == 0x3F ? (byte)TurboHelper.Carry : (byte)0; w = HncFlags; rm |= RegF; wm |= RegF; }
                else if (op == 0x2F) { r = 0; w = TurboHelper.Half | TurboHelper.Subtract; rm |= RegA | RegF; wm |= RegA | RegF; }
                else if (op == 0x27) { r = HncFlags; w = AllDocFlags & ~TurboHelper.Subtract; rm |= RegA | RegF; wm |= RegA | RegF; }
                else { rm |= AllCoreRegs | RegPages; wm |= AllCoreRegs; }
            }

            var endOffset = (ushort)(pc - entryPc);
            if (endOffset > maxBytes) maxBytes = endOffset;
            read[count] = r;
            written[count] = w;
            count++;
        }

        byte live = AllDocFlags;
        for (var i = count - 1; i >= 0; i--)
        {
            liveFlagsAfter[i] = live;
            live = (byte)((live & ~written[i]) | read[i]);
        }

        readMask = rm;
        writeMask = wm;
        hasConditionalExit = condExit;
        endPageIndex = maxBytes > 0 ? (byte)(((entryPc + maxBytes - 1) >> 8) & 0xFF) : pageIndex;
        return maxBytes;
    }

    private CompiledTemplate CompileTemplate(ushort entryPc, byte pageIndex, byte maxPageIndex, byte endPageIndex, uint pageVersion, PagedMemory pages, ReadOnlySpan<byte> liveFlagsAfter, int readMask, int writeMask, bool hasConditionalExit, ReadOnlySpan<byte> codeBuf)
    {
        var dm = new DynamicMethod($"TB_{entryPc:X4}_{pageVersion}", typeof(TurboBlock), [typeof(TurboContext), typeof(TurboBlock)], typeof(TurboCompiler).Module, skipVisibility: true)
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
        LocalBuilder? localPages = (activeMask & RegPages) != 0 ? il.DeclareLocal(typeof(PagedMemory)) : null;
        LocalBuilder? localPorts = (activeMask & RegPorts) != 0 ? il.DeclareLocal(typeof(IPagedPortHandler)) : null;

        var localTStates = il.DeclareLocal(typeof(long));
        var localInstrs = il.DeclareLocal(typeof(int));
        var localExitPc = il.DeclareLocal(typeof(int));
        var dynamicPcLocal = il.DeclareLocal(typeof(int));

        // Load only the registers needed at entry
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
        if (localPages is not null) EmitLoadField(il, CtxPagesField, localPages);
        if (localPorts is not null) EmitLoadField(il, CtxPortsField, localPorts);
        EmitLoadField(il, CtxTStatesField, localTStates);
        EmitLoadField(il, CtxInstructionsRanField, localInstrs);

        var loopTopLabel = il.DefineLabel();
        il.MarkLabel(loopTopLabel);

        var pc = entryPc;
        var cycles = 0;
        var instrCount = 0;
        var scanIdx = 0;
        var forwardHops = 0;
        var accumulatedMaxCycles = 0;
        var totalInstrsEmitted = 0;
        var terminal = false;
        var isDynamicPc = false;
        var branchTakenLabel = il.DefineLabel();
        var portDeniedLabel = il.DefineLabel();
        var hasPortDenied = false;
        ushort fallthroughPc = entryPc;
        ushort branchTargetPc = 0;
        var hasBranch = false;
        var branchExtra = 5;
        var isCallBranch = false;
        var isRetBranch = false;
        var hasRepeatLoop = false;
        var samePageSmcStop = false;
        List<(Label Label, int Cycles, int Instrs, ushort NextPc)>? smcExits = null;

        while (!terminal && scanIdx < MaxBlockInstructions)
        {
            var instrPc = pc;
            if (scanIdx > 0 && (!IsInCodePages(pc >> 8, pageIndex, maxPageIndex) || pc < entryPc || (pc - entryPc) > 480))
            {
                fallthroughPc = pc;
                break;
            }

            var liveFlags = liveFlagsAfter[scanIdx];
            var opcode = pages.Read(pc);

            if (opcode == 0xCB)
            {
                var cbOp = pages.Read(unchecked((ushort)(pc + 1)));
                pc = unchecked((ushort)(pc + 2));
                instrCount++; scanIdx++; totalInstrsEmitted++;
                cycles += CompileCb(il, cbOp, localA!, localB!, localC!, localD!, localE!, localH!, localL!, localF!, localPages!);
                continue;
            }

            if (opcode == 0xED)
            {
                var edOp = pages.Read(unchecked((ushort)(pc + 1)));

                if (edOp is 0xA2 or 0xA3 or 0xAA or 0xAB or 0xB2 or 0xB3 or 0xBA or 0xBB)
                {
                    if (scanIdx > 0) { fallthroughPc = instrPc; terminal = true; break; }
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
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldc_I4, (int)instrPc);
                    il.Emit(OpCodes.Conv_U2);
                    il.Emit(OpCodes.Ldc_I4, (int)pc);
                    il.Emit(OpCodes.Conv_U2);
                    il.Emit(OpCodes.Call, edOp == 0xB0 ? FastLdirMethod : edOp == 0xB8 ? FastLddrMethod : edOp == 0xB1 ? FastCpirMethod : FastCpdrMethod);
                    il.Emit(OpCodes.Stloc, dynamicPcLocal);
                    EmitLoadField(il, CtxTStatesField, localTStates);
                    EmitLoadField(il, CtxInstructionsRanField, localInstrs);
                    isDynamicPc = true;
                    terminal = true;
                    break;
                }

                pc = unchecked((ushort)(pc + 2));
                instrCount++; scanIdx++; totalInstrsEmitted++;
                cycles += CompileEd(il, edOp, instrPc, cycles, instrCount, localTStates, localInstrs, localExitPc, portDeniedLabel, ref hasPortDenied, ref pc, pages, localA!, localB!, localC!, localD!, localE!, localH!, localL!, localSP!, localF!, localPages!, localPorts!, liveFlags, pageIndex, maxPageIndex, ref terminal, ref fallthroughPc, ref isDynamicPc, dynamicPcLocal);
                if (terminal && !isDynamicPc) { fallthroughPc = pc; samePageSmcStop = true; }
                continue;
            }

            if (opcode == 0xDD || opcode == 0xFD)
            {
                var isIx = opcode == 0xDD;
                var op2 = pages.Read(unchecked((ushort)(pc + 1)));
                if (!IsSupportedIndexOp2(op2))
                {
                    if (scanIdx > 0) { fallthroughPc = instrPc; terminal = true; break; }
                    hasPortDenied = true;
                    il.Emit(OpCodes.Ldc_I4, (int)instrPc);
                    il.Emit(OpCodes.Stloc, localExitPc);
                    il.Emit(OpCodes.Br, portDeniedLabel);
                    terminal = true;
                    break;
                }
                pc = unchecked((ushort)(pc + 2));
                instrCount++; scanIdx++; totalInstrsEmitted++;
                cycles += CompileIndex(il, isIx, op2, ref pc, pages, localA!, localB!, localC!, localD!, localE!, localH!, localL!, localSP!, (isIx ? localIX : localIY)!, localF!, localPages!, pageIndex, maxPageIndex, ref terminal, ref fallthroughPc, ref isDynamicPc, dynamicPcLocal, liveFlags);
                if (terminal && !isDynamicPc) { fallthroughPc = pc; samePageSmcStop = true; }
                continue;
            }

            if (opcode is 0x76 or 0xDB or 0xD3)
            {
                if (scanIdx > 0) { fallthroughPc = instrPc; terminal = true; break; }
                hasPortDenied = true;
                il.Emit(OpCodes.Ldc_I4, (int)instrPc);
                il.Emit(OpCodes.Stloc, localExitPc);
                il.Emit(OpCodes.Br, portDeniedLabel);
                terminal = true;
                break;
            }

            pc = unchecked((ushort)(pc + 1));
            instrCount++; scanIdx++; totalInstrsEmitted++;

            if (opcode == 0xC3)
            {
                var target = pages.ReadWord(pc);
                pc = unchecked((ushort)(pc + 2));
                cycles += 10;
                if (target >= pc && IsInCodePages(pc >> 8, pageIndex, maxPageIndex) && IsInCodePages(target >> 8, pageIndex, maxPageIndex) && (target - entryPc) <= 480 && forwardHops < 2)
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
                cycles += 12;
                if (off >= 0 && target >= pc && IsInCodePages(pc >> 8, pageIndex, maxPageIndex) && IsInCodePages(target >> 8, pageIndex, maxPageIndex) && (target - entryPc) <= 480 && forwardHops < 2)
                {
                    pc = target;
                    forwardHops++;
                    continue;
                }
                fallthroughPc = target; terminal = true; break;
            }
            if (opcode == 0xE9) { cycles += 4; EmitGetWord(il, localH!, localL!); il.Emit(OpCodes.Stloc, dynamicPcLocal); isDynamicPc = true; terminal = true; break; }
            if (opcode is 0x20 or 0x28 or 0x30 or 0x38)
            {
                var cc = (opcode >> 3) & 3;
                var off = (sbyte)pages.Read(pc);
                pc = unchecked((ushort)(pc + 1));
                var target = unchecked((ushort)(pc + off));
                if (off is > 0 and <= 24 && CanInlineSkipBody(pc, target, pageIndex, maxPageIndex, pages, MaxBlockInstructions - scanIdx))
                {
                    cycles += 7;
                    var skipLabel = il.DefineLabel();
                    var joinLabel = il.DefineLabel();
                    EmitBranchCondition(il, cc, localF!, skipLabel);

                    var bodyCycles = 0;
                    var bodyInstrs = 0;
                    var bodyDummyTerm = false;
                    while (pc < target)
                    {
                        var bop = pages.Read(pc++);
                        if (bop == 0xCB)
                        {
                            var cbOp = pages.Read(pc++);
                            bodyCycles += CompileCb(il, cbOp, localA!, localB!, localC!, localD!, localE!, localH!, localL!, localF!, localPages!);
                        }
                        else if (bop == 0xED)
                        {
                            var edOp = pages.Read(pc++);
                            bodyCycles += CompileSkipEd(il, edOp, localA!, localB!, localC!, localD!, localE!, localH!, localL!, localSP!, localF!);
                        }
                        else
                        {
                            bodyCycles += CompileBaseOpcode(il, bop, ref pc, pages, localA!, localB!, localC!, localD!, localE!, localH!, localL!, localSP!, localF!, localPages!, AllDocFlags, pageIndex, maxPageIndex, ref bodyDummyTerm, out _);
                        }
                        bodyInstrs++; scanIdx++; totalInstrsEmitted++;
                    }
                    il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cycles + bodyCycles); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
                    il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, instrCount + bodyInstrs); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs);
                    il.Emit(OpCodes.Br, joinLabel);

                    il.MarkLabel(skipLabel);
                    il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cycles + 5); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
                    il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, instrCount); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs);

                    il.MarkLabel(joinLabel);
                    accumulatedMaxCycles += Math.Max(cycles + 5, cycles + bodyCycles);
                    cycles = 0;
                    instrCount = 0;
                    continue;
                }
                branchTargetPc = target;
                fallthroughPc = pc;
                hasBranch = true; branchExtra = 5; terminal = true; cycles += 7;
                EmitBranchCondition(il, cc, localF!, branchTakenLabel);
                break;
            }
            if ((opcode & 0xC7) == 0xC2)
            {
                var cc = (opcode >> 3) & 7;
                var target = pages.ReadWord(pc);
                pc = unchecked((ushort)(pc + 2));
                if (target > pc && (target - pc) <= 24 && CanInlineSkipBody(pc, target, pageIndex, maxPageIndex, pages, MaxBlockInstructions - scanIdx))
                {
                    cycles += 10;
                    var skipLabel = il.DefineLabel();
                    var joinLabel = il.DefineLabel();
                    EmitBranchCondition(il, cc, localF!, skipLabel);

                    var bodyCycles = 0;
                    var bodyInstrs = 0;
                    var bodyDummyTerm = false;
                    while (pc < target)
                    {
                        var bop = pages.Read(pc++);
                        if (bop == 0xCB)
                        {
                            var cbOp = pages.Read(pc++);
                            bodyCycles += CompileCb(il, cbOp, localA!, localB!, localC!, localD!, localE!, localH!, localL!, localF!, localPages!);
                        }
                        else if (bop == 0xED)
                        {
                            var edOp = pages.Read(pc++);
                            bodyCycles += CompileSkipEd(il, edOp, localA!, localB!, localC!, localD!, localE!, localH!, localL!, localSP!, localF!);
                        }
                        else
                        {
                            bodyCycles += CompileBaseOpcode(il, bop, ref pc, pages, localA!, localB!, localC!, localD!, localE!, localH!, localL!, localSP!, localF!, localPages!, AllDocFlags, pageIndex, maxPageIndex, ref bodyDummyTerm, out _);
                        }
                        bodyInstrs++; scanIdx++; totalInstrsEmitted++;
                    }
                    il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cycles + bodyCycles); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
                    il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, instrCount + bodyInstrs); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs);
                    il.Emit(OpCodes.Br, joinLabel);

                    il.MarkLabel(skipLabel);
                    il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cycles); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
                    il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, instrCount); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs);

                    il.MarkLabel(joinLabel);
                    accumulatedMaxCycles += cycles + bodyCycles;
                    cycles = 0;
                    instrCount = 0;
                    continue;
                }
                branchTargetPc = target;
                fallthroughPc = pc;
                hasBranch = true; branchExtra = 0; terminal = true; cycles += 10;
                EmitBranchCondition(il, cc, localF!, branchTakenLabel);
                break;
            }
            if (opcode == 0x10)
            {
                var off = (sbyte)pages.Read(pc);
                pc = unchecked((ushort)(pc + 1));
                branchTargetPc = unchecked((ushort)(pc + off));
                fallthroughPc = pc;
                hasBranch = true; branchExtra = 5; terminal = true; cycles += 8;
                il.Emit(OpCodes.Ldloc, localB!); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Sub);
                il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, localB!);
                il.Emit(OpCodes.Ldloc, localB!); il.Emit(OpCodes.Brtrue, branchTakenLabel);
                break;
            }
            if (opcode == 0xCD)
            {
                var target = pages.ReadWord(pc);
                pc = unchecked((ushort)(pc + 2));
                cycles += 17;
                EmitPushWord(il, localSP!, pc, localPages!);
                fallthroughPc = target; terminal = true; break;
            }
            if ((opcode & 0xC7) == 0xC4)
            {
                var cc = (opcode >> 3) & 7;
                branchTargetPc = pages.ReadWord(pc);
                pc = unchecked((ushort)(pc + 2));
                fallthroughPc = pc;
                hasBranch = true; branchExtra = 7; isCallBranch = true; terminal = true; cycles += 10;
                EmitBranchCondition(il, cc, localF!, branchTakenLabel);
                break;
            }
            if (opcode == 0xC9)
            {
                cycles += 10;
                EmitPopWord(il, localSP!, localPages!);
                il.Emit(OpCodes.Stloc, dynamicPcLocal);
                isDynamicPc = true; terminal = true; break;
            }
            if ((opcode & 0xC7) == 0xC0)
            {
                var cc = (opcode >> 3) & 7;
                fallthroughPc = pc;
                hasBranch = true; branchExtra = 6; isRetBranch = true; terminal = true; cycles += 5;
                EmitBranchCondition(il, cc, localF!, branchTakenLabel);
                break;
            }
            if ((opcode & 0xC7) == 0xC7)
            {
                var target = (ushort)(opcode & 0x38);
                cycles += 11;
                EmitPushWord(il, localSP!, pc, localPages!);
                fallthroughPc = target; terminal = true; break;
            }

            var baseCycles = CompileBaseOpcode(il, opcode, ref pc, pages, localA!, localB!, localC!, localD!, localE!, localH!, localL!, localSP!, localF!, localPages!, liveFlags, pageIndex, maxPageIndex, ref terminal, out var smcCheckReg);
            cycles += baseCycles;
            if (terminal) { fallthroughPc = pc; samePageSmcStop = true; }
            if (smcCheckReg is not null)
            {
                var smcLbl = il.DefineLabel();
                il.Emit(OpCodes.Ldloc, smcCheckReg);
                il.Emit(OpCodes.Ldc_I4, (int)pageIndex);
                il.Emit(OpCodes.Beq, smcLbl);
                if (endPageIndex != pageIndex)
                {
                    il.Emit(OpCodes.Ldloc, smcCheckReg);
                    il.Emit(OpCodes.Ldc_I4, (int)endPageIndex);
                    il.Emit(OpCodes.Beq, smcLbl);
                }
                (smcExits ??= []).Add((smcLbl, cycles, instrCount, pc));
            }
        }

        if (!terminal) fallthroughPc = pc;
        var maxBlockCycles = hasRepeatLoop ? 21 : accumulatedMaxCycles + cycles + (hasBranch && branchExtra > 0 ? branchExtra : 0);

        // Fallthrough epilogue
        if (cycles != 0)
        {
            il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cycles); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
        }
        if (instrCount != 0)
        {
            il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, instrCount); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs);
        }

        if (!isDynamicPc && !hasRepeatLoop && !hasPortDenied && !samePageSmcStop && fallthroughPc == entryPc && totalInstrsEmitted > 0)
        {
            var selfExit = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, localInstrs);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxMaxInstructionsField);
            il.Emit(OpCodes.Bge, selfExit);
            il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, maxBlockCycles); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxTStatesLimitField);
            il.Emit(OpCodes.Blt, loopTopLabel);

            il.MarkLabel(selfExit);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Stfld, CtxTStatesField);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
            EmitSaveMaskedLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4, (int)fallthroughPc); il.Emit(OpCodes.Stfld, CtxPcField);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ret);
        }
        else
        {
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Stfld, CtxTStatesField);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
            EmitSaveMaskedLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF);
            il.Emit(OpCodes.Ldarg_0);
            if (isDynamicPc) { il.Emit(OpCodes.Ldloc, dynamicPcLocal); il.Emit(OpCodes.Conv_U2); }
            else { il.Emit(OpCodes.Ldc_I4, (int)fallthroughPc); }
            il.Emit(OpCodes.Stfld, CtxPcField);

            if (isDynamicPc || samePageSmcStop)
            {
                il.Emit(OpCodes.Ldnull);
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
            else if (isRetBranch) { EmitPopWord(il, localSP!, localPages!); il.Emit(OpCodes.Stloc, dynamicPcLocal); }

            il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cycles + branchExtra); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
            il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, instrCount); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs);

            if (!isCallBranch && !isRetBranch && !hasPortDenied && branchTargetPc == entryPc && totalInstrsEmitted > 0)
            {
                var bSelfExit = il.DefineLabel();
                il.Emit(OpCodes.Ldloc, localInstrs);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxMaxInstructionsField);
                il.Emit(OpCodes.Bge, bSelfExit);
                il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, maxBlockCycles); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, CtxTStatesLimitField);
                il.Emit(OpCodes.Blt, loopTopLabel);

                il.MarkLabel(bSelfExit);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Stfld, CtxTStatesField);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
                EmitSaveMaskedLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4, (int)branchTargetPc); il.Emit(OpCodes.Stfld, CtxPcField);
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Ret);
            }
            else
            {
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Stfld, CtxTStatesField);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
                EmitSaveMaskedLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF);
                il.Emit(OpCodes.Ldarg_0);
                if (isRetBranch) { il.Emit(OpCodes.Ldloc, dynamicPcLocal); il.Emit(OpCodes.Conv_U2); }
                else { il.Emit(OpCodes.Ldc_I4, (int)branchTargetPc); }
                il.Emit(OpCodes.Stfld, CtxPcField);

                if (isRetBranch)
                {
                    il.Emit(OpCodes.Ldnull);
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
            EmitSaveMaskedLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ret);
        }
        else
        {
            il.MarkLabel(portDeniedLabel);
        }

        if (smcExits is not null)
        {
            var smcCommitLabel = il.DefineLabel();
            foreach (var (lbl, cyc, ins, npc) in smcExits)
            {
                il.MarkLabel(lbl);
                il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Ldc_I4, cyc); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localTStates);
                il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Ldc_I4, ins); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, localInstrs);
                il.Emit(OpCodes.Ldc_I4, (int)npc); il.Emit(OpCodes.Stloc, localExitPc);
                il.Emit(OpCodes.Br, smcCommitLabel);
            }
            il.MarkLabel(smcCommitLabel);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localTStates); il.Emit(OpCodes.Stfld, CtxTStatesField);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localInstrs); il.Emit(OpCodes.Stfld, CtxInstructionsRanField);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, localExitPc); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stfld, CtxPcField);
            EmitSaveMaskedLocals(il, writeMask, localA, localB, localC, localD, localE, localH, localL, localSP, localIX, localIY, localF);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ret);
        }

        return new CompiledTemplate
        {
            EntryPC = entryPc,
            EndPageIndex = endPageIndex,
            CodeBytes = codeBuf.ToArray(),
            Runner = (TurboBlockRunner)dm.CreateDelegate(typeof(TurboBlockRunner)),
            MaxCycles = maxBlockCycles,
            IsDynamicPc = isDynamicPc,
            FallthroughPC = fallthroughPc,
            HasBranchTarget = hasBranch && !isRetBranch,
            BranchTargetPC = branchTargetPc
        };
    }

    private static int CompileSkipEd(ILGenerator il, byte edOp, LocalBuilder a, LocalBuilder b, LocalBuilder c, LocalBuilder d, LocalBuilder e, LocalBuilder h, LocalBuilder l, LocalBuilder sp, LocalBuilder f)
    {
        if (edOp == 0x44) // NEG
        {
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, SubFlagsMethod);
            il.Emit(OpCodes.Stloc, f);
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Sub); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
            return 8;
        }
        var y = (edOp >> 3) & 7;
        var p = y >> 1;
        var isAdc = (y & 1) != 0;
        var oldF = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Ldloc, f);
        il.Emit(OpCodes.Stloc, oldF);
        EmitGetWord(il, h, l);
        switch (p)
        {
            case 0: EmitGetWord(il, b, c); break;
            case 1: EmitGetWord(il, d, e); break;
            case 2: EmitGetWord(il, h, l); break;
            case 3: il.Emit(OpCodes.Ldloc, sp); break;
        }
        il.Emit(OpCodes.Ldloc, oldF);
        il.Emit(OpCodes.Call, isAdc ? AdcHlFlagsMethod : SbcHlFlagsMethod);
        il.Emit(OpCodes.Stloc, f);
        EmitAdcSbcHl(il, isAdc, p, b, c, d, e, h, l, sp, oldF);
        return 15;
    }

    private static void EmitLoadField(ILGenerator il, FieldInfo field, LocalBuilder local)
    {
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Stloc, local);
    }

    private static void EmitSaveMaskedLocals(ILGenerator il, int writeMask, LocalBuilder? a, LocalBuilder? b, LocalBuilder? c, LocalBuilder? d, LocalBuilder? e, LocalBuilder? h, LocalBuilder? l, LocalBuilder? sp, LocalBuilder? ix, LocalBuilder? iy, LocalBuilder? f)
    {
        if ((writeMask & RegA) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, a!); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stfld, CtxAField); }
        if ((writeMask & RegB) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, b!); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stfld, CtxBField); }
        if ((writeMask & RegC) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, c!); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stfld, CtxCField); }
        if ((writeMask & RegD) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, d!); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stfld, CtxDField); }
        if ((writeMask & RegE) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, e!); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stfld, CtxEField); }
        if ((writeMask & RegH) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, h!); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stfld, CtxHField); }
        if ((writeMask & RegL) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, l!); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stfld, CtxLField); }
        if ((writeMask & RegSP) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, sp!); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stfld, CtxSPField); }
        if ((writeMask & RegIX) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, ix!); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stfld, CtxIXField); }
        if ((writeMask & RegIY) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, iy!); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stfld, CtxIYField); }
        if ((writeMask & RegF) != 0) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, f!); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stfld, CtxFField); }
    }

    private static void EmitGetWord(ILGenerator il, LocalBuilder high, LocalBuilder low)
    {
        il.Emit(OpCodes.Ldloc, high);
        il.Emit(OpCodes.Ldc_I4, 8);
        il.Emit(OpCodes.Shl);
        il.Emit(OpCodes.Ldloc, low);
        il.Emit(OpCodes.Or);
    }

    private static void EmitSetWord(ILGenerator il, LocalBuilder high, LocalBuilder low)
    {
        var temp = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Stloc, temp);
        il.Emit(OpCodes.Ldloc, temp);
        il.Emit(OpCodes.Ldc_I4, 8);
        il.Emit(OpCodes.Shr_Un);
        il.Emit(OpCodes.Ldc_I4, 0xff);
        il.Emit(OpCodes.And);
        il.Emit(OpCodes.Stloc, high);
        il.Emit(OpCodes.Ldloc, temp);
        il.Emit(OpCodes.Ldc_I4, 0xff);
        il.Emit(OpCodes.And);
        il.Emit(OpCodes.Stloc, low);
    }

    private static void EmitSwapWithShadow(ILGenerator il, LocalBuilder high, LocalBuilder low, string shadowFieldName)
    {
        var field = typeof(TurboContext).GetField(shadowFieldName)!;
        var temp = il.DeclareLocal(typeof(ushort));
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Stloc, temp);

        il.Emit(OpCodes.Ldarg_0);
        EmitGetWord(il, high, low);
        il.Emit(OpCodes.Conv_U2);
        il.Emit(OpCodes.Stfld, field);

        il.Emit(OpCodes.Ldloc, temp);
        il.Emit(OpCodes.Ldc_I4, 8);
        il.Emit(OpCodes.Shr_Un);
        il.Emit(OpCodes.Ldc_I4, 0xff);
        il.Emit(OpCodes.And);
        il.Emit(OpCodes.Stloc, high);

        il.Emit(OpCodes.Ldloc, temp);
        il.Emit(OpCodes.Ldc_I4, 0xff);
        il.Emit(OpCodes.And);
        il.Emit(OpCodes.Stloc, low);
    }

    private static void EmitPushWord(ILGenerator il, LocalBuilder sp, int val, LocalBuilder pages)
    {
        // sp = (sp - 2) & 0xffff
        il.Emit(OpCodes.Ldloc, sp);
        il.Emit(OpCodes.Ldc_I4_2);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Ldc_I4, 0xffff);
        il.Emit(OpCodes.And);
        il.Emit(OpCodes.Stloc, sp);

        il.Emit(OpCodes.Ldloc, pages);
        il.Emit(OpCodes.Ldloc, sp);
        il.Emit(OpCodes.Conv_U2);
        il.Emit(OpCodes.Ldc_I4, val & 0xffff);
        il.Emit(OpCodes.Conv_U2);
        il.Emit(OpCodes.Call, PagesWriteWord);
    }

    private static void EmitPopWord(ILGenerator il, LocalBuilder sp, LocalBuilder pages)
    {
        il.Emit(OpCodes.Ldloc, pages);
        il.Emit(OpCodes.Ldloc, sp);
        il.Emit(OpCodes.Conv_U2);
        il.Emit(OpCodes.Call, PagesReadWord);
        // sp = (sp + 2) & 0xffff
        il.Emit(OpCodes.Ldloc, sp);
        il.Emit(OpCodes.Ldc_I4_2);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Ldc_I4, 0xffff);
        il.Emit(OpCodes.And);
        il.Emit(OpCodes.Stloc, sp);
    }

    private static void EmitBranchCondition(ILGenerator il, int cc, LocalBuilder localF, Label takenLabel)
    {
        // cc: 0: NZ, 1: Z, 2: NC, 3: C, 4: PO, 5: PE, 6: P, 7: M
        il.Emit(OpCodes.Ldloc, localF);
        switch (cc)
        {
            case 0: // NZ
                il.Emit(OpCodes.Ldc_I4, TurboHelper.Zero);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Brfalse, takenLabel);
                break;
            case 1: // Z
                il.Emit(OpCodes.Ldc_I4, TurboHelper.Zero);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Brtrue, takenLabel);
                break;
            case 2: // NC
                il.Emit(OpCodes.Ldc_I4, TurboHelper.Carry);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Brfalse, takenLabel);
                break;
            case 3: // C
                il.Emit(OpCodes.Ldc_I4, TurboHelper.Carry);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Brtrue, takenLabel);
                break;
            case 4: // PO (parity odd / overflow clear)
                il.Emit(OpCodes.Ldc_I4, TurboHelper.Parity);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Brfalse, takenLabel);
                break;
            case 5: // PE (parity even / overflow set)
                il.Emit(OpCodes.Ldc_I4, TurboHelper.Parity);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Brtrue, takenLabel);
                break;
            case 6: // P (positive / sign clear)
                il.Emit(OpCodes.Ldc_I4, TurboHelper.Sign);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Brfalse, takenLabel);
                break;
            case 7: // M (minus / sign set)
                il.Emit(OpCodes.Ldc_I4, TurboHelper.Sign);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Brtrue, takenLabel);
                break;
        }
    }

    private const byte AllDocFlags = TurboHelper.Sign | TurboHelper.Zero | TurboHelper.Half | TurboHelper.Parity | TurboHelper.Subtract | TurboHelper.Carry;
    private const byte NoCarryFlags = TurboHelper.Sign | TurboHelper.Zero | TurboHelper.Half | TurboHelper.Parity | TurboHelper.Subtract;
    private const byte HncFlags = TurboHelper.Half | TurboHelper.Subtract | TurboHelper.Carry;

    private static bool IsSupportedIndexOp2(byte op2) =>
        op2 is 0x21 or 0x22 or 0x2A or 0x23 or 0x2B or 0xE5 or 0xE1 or 0xF9 or 0xE3 or 0xE9
            or 0x09 or 0x19 or 0x29 or 0x39 or 0x36 or 0x34 or 0x35 or 0xCB
            || (op2 is >= 0x40 and <= 0x7F && op2 != 0x76 && ((op2 & 7) == 6 || ((op2 >> 3) & 7) == 6))
            || (op2 is >= 0x80 and <= 0xBF && (op2 & 7) == 6);

    private int CompileBaseOpcode(ILGenerator il, byte opcode, ref ushort pc, PagedMemory pages,
        LocalBuilder a, LocalBuilder b, LocalBuilder c, LocalBuilder d, LocalBuilder e, LocalBuilder h, LocalBuilder l,
        LocalBuilder sp, LocalBuilder f, LocalBuilder localPages, byte liveFlags, byte pageIndex, byte maxPageIndex, ref bool terminal, out LocalBuilder? smcCheckReg)
    {
        smcCheckReg = null;
        // NOP
        if (opcode == 0x00) return 4;

        // 8-bit LD r, r' (0x40 - 0x7F)
        if (opcode >= 0x40 && opcode <= 0x7F)
        {
            var src = opcode & 7;
            var dst = (opcode >> 3) & 7;
            if (src == 6) // LD r, (HL)
            {
                il.Emit(OpCodes.Ldloc, localPages);
                EmitGetWord(il, h, l);
                il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Call, PagesRead);
                StoreReg(il, dst, a, b, c, d, e, h, l);
                return 7;
            }
            if (dst == 6) // LD (HL), r
            {
                il.Emit(OpCodes.Ldloc, localPages);
                EmitGetWord(il, h, l);
                il.Emit(OpCodes.Conv_U2);
                LoadReg(il, src, a, b, c, d, e, h, l);
                il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Call, PagesWrite);
                smcCheckReg = h;
                return 7;
            }
            LoadReg(il, src, a, b, c, d, e, h, l);
            StoreReg(il, dst, a, b, c, d, e, h, l);
            return 4;
        }

        // LD r, n
        if (opcode is 0x06 or 0x0E or 0x16 or 0x1E or 0x26 or 0x2E or 0x3E)
        {
            var dst = (opcode >> 3) & 7;
            var imm = pages.Read(pc++);
            il.Emit(OpCodes.Ldc_I4, (int)imm);
            StoreReg(il, dst, a, b, c, d, e, h, l);
            return 7;
        }

        // LD (HL), n
        if (opcode == 0x36)
        {
            var imm = pages.Read(pc++);
            il.Emit(OpCodes.Ldloc, localPages);
            EmitGetWord(il, h, l);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Ldc_I4, (int)imm);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);
            smcCheckReg = h;
            return 10;
        }

        // 16-bit LD rr, nn
        if (opcode is 0x01 or 0x11 or 0x21 or 0x31)
        {
            var nn = pages.ReadWord(pc);
            pc = unchecked((ushort)(pc + 2));
            switch (opcode)
            {
                case 0x01: // BC
                    il.Emit(OpCodes.Ldc_I4, (nn >> 8) & 0xff); il.Emit(OpCodes.Stloc, b);
                    il.Emit(OpCodes.Ldc_I4, nn & 0xff); il.Emit(OpCodes.Stloc, c);
                    break;
                case 0x11: // DE
                    il.Emit(OpCodes.Ldc_I4, (nn >> 8) & 0xff); il.Emit(OpCodes.Stloc, d);
                    il.Emit(OpCodes.Ldc_I4, nn & 0xff); il.Emit(OpCodes.Stloc, e);
                    break;
                case 0x21: // HL
                    il.Emit(OpCodes.Ldc_I4, (nn >> 8) & 0xff); il.Emit(OpCodes.Stloc, h);
                    il.Emit(OpCodes.Ldc_I4, nn & 0xff); il.Emit(OpCodes.Stloc, l);
                    break;
                case 0x31: // SP
                    il.Emit(OpCodes.Ldc_I4, (int)nn); il.Emit(OpCodes.Stloc, sp);
                    break;
            }
            return 10;
        }

        // LD A, (BC)/(DE) / LD (BC)/(DE), A
        if (opcode == 0x0A) { il.Emit(OpCodes.Ldloc, localPages); EmitGetWord(il, b, c); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Call, PagesRead); il.Emit(OpCodes.Stloc, a); return 7; }
        if (opcode == 0x1A) { il.Emit(OpCodes.Ldloc, localPages); EmitGetWord(il, d, e); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Call, PagesRead); il.Emit(OpCodes.Stloc, a); return 7; }
        if (opcode == 0x02) { il.Emit(OpCodes.Ldloc, localPages); EmitGetWord(il, b, c); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Call, PagesWrite); smcCheckReg = b; return 7; }
        if (opcode == 0x12) { il.Emit(OpCodes.Ldloc, localPages); EmitGetWord(il, d, e); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Call, PagesWrite); smcCheckReg = d; return 7; }

        // LD A, (nn) / LD (nn), A
        if (opcode == 0x3A) { var nn = pages.ReadWord(pc); pc = unchecked((ushort)(pc + 2)); il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldc_I4, (int)nn); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Call, PagesRead); il.Emit(OpCodes.Stloc, a); return 13; }
        if (opcode == 0x32)
        {
            var nn = pages.ReadWord(pc); pc = unchecked((ushort)(pc + 2));
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldc_I4, (int)nn); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Call, PagesWrite);
            if (IsInCodePages(nn >> 8, pageIndex, maxPageIndex)) terminal = true;
            return 13;
        }

        // LD HL, (nn) / LD (nn), HL
        if (opcode == 0x2A)
        {
            var nn = pages.ReadWord(pc); pc = unchecked((ushort)(pc + 2));
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldc_I4, (int)nn); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Call, PagesReadWord);
            EmitSetWord(il, h, l);
            return 16;
        }
        if (opcode == 0x22)
        {
            var nn = pages.ReadWord(pc); pc = unchecked((ushort)(pc + 2));
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldc_I4, (int)nn); il.Emit(OpCodes.Conv_U2); EmitGetWord(il, h, l); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Call, PagesWriteWord);
            if (IsInCodePages(nn >> 8, pageIndex, maxPageIndex) || IsInCodePages(unchecked((ushort)(nn + 1)) >> 8, pageIndex, maxPageIndex)) terminal = true;
            return 16;
        }

        // 16-bit INC / DEC rr
        if (opcode is 0x03 or 0x13 or 0x23 or 0x33)
        {
            switch (opcode)
            {
                case 0x03: EmitIncWord(il, b, c); break;
                case 0x13: EmitIncWord(il, d, e); break;
                case 0x23: EmitIncWord(il, h, l); break;
                case 0x33: il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, sp); break;
            }
            return 6;
        }
        if (opcode is 0x0B or 0x1B or 0x2B or 0x3B)
        {
            switch (opcode)
            {
                case 0x0B: EmitDecWord(il, b, c); break;
                case 0x1B: EmitDecWord(il, d, e); break;
                case 0x2B: EmitDecWord(il, h, l); break;
                case 0x3B: il.Emit(OpCodes.Ldloc, sp); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Sub); il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, sp); break;
            }
            return 6;
        }

        // 8-bit INC / DEC r
        if (opcode is 0x04 or 0x0C or 0x14 or 0x1C or 0x24 or 0x2C or 0x3C)
        {
            var reg = (opcode >> 3) & 7;
            EmitIncReg(il, reg, a, b, c, d, e, h, l, f, liveFlags);
            return 4;
        }
        if (opcode is 0x05 or 0x0D or 0x15 or 0x1D or 0x25 or 0x2D or 0x3D)
        {
            var reg = (opcode >> 3) & 7;
            EmitDecReg(il, reg, a, b, c, d, e, h, l, f, liveFlags);
            return 4;
        }
        if (opcode == 0x34) // INC (HL)
        {
            var val = il.DeclareLocal(typeof(byte));
            il.Emit(OpCodes.Ldloc, localPages);
            EmitGetWord(il, h, l);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Call, PagesRead);
            il.Emit(OpCodes.Stloc, val);

            // Always materialize flags: indirect write may trigger an SMC early exit right after this instruction
            il.Emit(OpCodes.Ldloc, val);
            il.Emit(OpCodes.Ldloc, f);
            il.Emit(OpCodes.Call, IncFlagsMethod);
            il.Emit(OpCodes.Stloc, f);

            il.Emit(OpCodes.Ldloc, localPages);
            EmitGetWord(il, h, l);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Ldloc, val);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);
            smcCheckReg = h;
            return 11;
        }
        if (opcode == 0x35) // DEC (HL)
        {
            var val = il.DeclareLocal(typeof(byte));
            il.Emit(OpCodes.Ldloc, localPages);
            EmitGetWord(il, h, l);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Call, PagesRead);
            il.Emit(OpCodes.Stloc, val);

            // Always materialize flags: indirect write may trigger an SMC early exit right after this instruction
            il.Emit(OpCodes.Ldloc, val);
            il.Emit(OpCodes.Ldloc, f);
            il.Emit(OpCodes.Call, DecFlagsMethod);
            il.Emit(OpCodes.Stloc, f);

            il.Emit(OpCodes.Ldloc, localPages);
            EmitGetWord(il, h, l);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Ldloc, val);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);
            smcCheckReg = h;
            return 11;
        }

        // 8-bit ALU (0x80 - 0xBF)
        if (opcode == 0xAF) // XOR A -> A=0, F=Z|P (0x44)
        {
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, a);
            if (liveFlags != 0)
            {
                il.Emit(OpCodes.Ldc_I4, TurboHelper.Zero | TurboHelper.Parity);
                il.Emit(OpCodes.Stloc, f);
            }
            return 4;
        }
        if (opcode == 0x97) // SUB A -> A=0, F=Z|N (0x42)
        {
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, a);
            if (liveFlags != 0)
            {
                il.Emit(OpCodes.Ldc_I4, TurboHelper.Zero | TurboHelper.Subtract);
                il.Emit(OpCodes.Stloc, f);
            }
            return 4;
        }
        if (opcode == 0xB7) // OR A -> A unchanged, flags = SZP(A)
        {
            if (liveFlags == TurboHelper.Carry)
            {
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stloc, f);
            }
            else if (liveFlags != 0)
            {
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, LogicFlagsMethod);
                il.Emit(OpCodes.Stloc, f);
            }
            return 4;
        }
        if (opcode >= 0x80 && opcode <= 0xBF)
        {
            var op = (opcode >> 3) & 7;
            var src = opcode & 7;
            if (src == 6)
            {
                il.Emit(OpCodes.Ldloc, localPages);
                EmitGetWord(il, h, l);
                il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Call, PagesRead);
                EmitAlu(il, op, a, f, liveFlags);
                return 7;
            }
            LoadReg(il, src, a, b, c, d, e, h, l);
            EmitAlu(il, op, a, f, liveFlags);
            return 4;
        }

        // 8-bit ALU immediate (0xC6, 0xCE, 0xD6, 0xDE, 0xE6, 0xEE, 0xF6, 0xFE)
        if (opcode is 0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xEE or 0xF6 or 0xFE)
        {
            var op = (opcode >> 3) & 7;
            var imm = pages.Read(pc++);
            il.Emit(OpCodes.Ldc_I4, (int)imm);
            EmitAlu(il, op, a, f, liveFlags);
            return 7;
        }

        // ADD HL, rr
        if (opcode is 0x09 or 0x19 or 0x29 or 0x39)
        {
            if ((liveFlags & HncFlags) != 0)
            {
                EmitGetWord(il, h, l);
                switch (opcode)
                {
                    case 0x09: EmitGetWord(il, b, c); break;
                    case 0x19: EmitGetWord(il, d, e); break;
                    case 0x29: EmitGetWord(il, h, l); break;
                    case 0x39: il.Emit(OpCodes.Ldloc, sp); break;
                }
                il.Emit(OpCodes.Ldloc, f);
                il.Emit(OpCodes.Call, AddHlFlagsMethod);
                il.Emit(OpCodes.Stloc, f);
            }
            EmitAddHlWord(il, opcode, b, c, d, e, h, l, sp);
            return 11;
        }

        // PUSH / POP
        if (opcode is 0xC5 or 0xD5 or 0xE5 or 0xF5)
        {
            switch (opcode)
            {
                case 0xC5: EmitGetWord(il, b, c); break;
                case 0xD5: EmitGetWord(il, d, e); break;
                case 0xE5: EmitGetWord(il, h, l); break;
                case 0xF5: EmitGetWord(il, a, f); break;
            }
            EmitPushWordDynamic(il, sp, localPages);
            return 11;
        }
        if (opcode is 0xC1 or 0xD1 or 0xE1 or 0xF1)
        {
            EmitPopWord(il, sp, localPages);
            switch (opcode)
            {
                case 0xC1: EmitSetWord(il, b, c); break;
                case 0xD1: EmitSetWord(il, d, e); break;
                case 0xE1: EmitSetWord(il, h, l); break;
                case 0xF1: EmitSetWord(il, a, f); break;
            }
            return 10;
        }

        // EX DE, HL
        if (opcode == 0xEB)
        {
            var temp = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, d); il.Emit(OpCodes.Stloc, temp);
            il.Emit(OpCodes.Ldloc, h); il.Emit(OpCodes.Stloc, d);
            il.Emit(OpCodes.Ldloc, temp); il.Emit(OpCodes.Stloc, h);
            il.Emit(OpCodes.Ldloc, e); il.Emit(OpCodes.Stloc, temp);
            il.Emit(OpCodes.Ldloc, l); il.Emit(OpCodes.Stloc, e);
            il.Emit(OpCodes.Ldloc, temp); il.Emit(OpCodes.Stloc, l);
            return 4;
        }

        // EXX
        if (opcode == 0xD9)
        {
            EmitSwapWithShadow(il, b, c, nameof(TurboContext.BCShadow));
            EmitSwapWithShadow(il, d, e, nameof(TurboContext.DEShadow));
            EmitSwapWithShadow(il, h, l, nameof(TurboContext.HLShadow));
            return 4;
        }

        // EX AF, AF'
        if (opcode == 0x08)
        {
            EmitSwapWithShadow(il, a, f, nameof(TurboContext.AFShadow));
            return 4;
        }

        // EX (SP), HL
        if (opcode == 0xE3)
        {
            var low = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, localPages);
            il.Emit(OpCodes.Ldloc, sp);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Call, PagesRead);
            il.Emit(OpCodes.Stloc, low);

            il.Emit(OpCodes.Ldloc, localPages);
            il.Emit(OpCodes.Ldloc, sp);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Ldloc, l);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);

            var spPlus1 = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, sp);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldc_I4, 0xffff);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Stloc, spPlus1);

            var high = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, localPages);
            il.Emit(OpCodes.Ldloc, spPlus1);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Call, PagesRead);
            il.Emit(OpCodes.Stloc, high);

            il.Emit(OpCodes.Ldloc, localPages);
            il.Emit(OpCodes.Ldloc, spPlus1);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Ldloc, h);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);

            il.Emit(OpCodes.Ldloc, low);
            il.Emit(OpCodes.Stloc, l);
            il.Emit(OpCodes.Ldloc, high);
            il.Emit(OpCodes.Stloc, h);
            return 19;
        }

        // LD SP, HL
        if (opcode == 0xF9)
        {
            EmitGetWord(il, h, l);
            il.Emit(OpCodes.Stloc, sp);
            return 6;
        }

        // Rotates: RLCA, RRCA, RLA, RRA
        if (opcode == 0x07) // RLCA
        {
            il.Emit(OpCodes.Ldloc, a);
            il.Emit(OpCodes.Ldc_I4, 7);
            il.Emit(OpCodes.Shr_Un);
            var carry = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Stloc, carry);
            il.Emit(OpCodes.Ldloc, a);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Shl);
            il.Emit(OpCodes.Ldloc, carry);
            il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Ldc_I4, 0xff);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Stloc, a);
            il.Emit(OpCodes.Ldloc, f);
            il.Emit(OpCodes.Ldc_I4, ~(TurboHelper.Half | TurboHelper.Subtract | TurboHelper.Carry));
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldloc, carry);
            il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Stloc, f);
            return 4;
        }
        if (opcode == 0x0F) // RRCA
        {
            il.Emit(OpCodes.Ldloc, a);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.And);
            var carry = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Stloc, carry);
            il.Emit(OpCodes.Ldloc, a);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Shr_Un);
            il.Emit(OpCodes.Ldloc, carry);
            il.Emit(OpCodes.Ldc_I4, 7);
            il.Emit(OpCodes.Shl);
            il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Stloc, a);
            il.Emit(OpCodes.Ldloc, f);
            il.Emit(OpCodes.Ldc_I4, ~(TurboHelper.Half | TurboHelper.Subtract | TurboHelper.Carry));
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldloc, carry);
            il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Stloc, f);
            return 4;
        }
        if (opcode == 0x17) // RLA
        {
            var oldC = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, oldC);
            var newC = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, 7); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Stloc, newC);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shl); il.Emit(OpCodes.Ldloc, oldC); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, ~(TurboHelper.Half | TurboHelper.Subtract | TurboHelper.Carry)); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldloc, newC); il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, f);
            return 4;
        }
        if (opcode == 0x1F) // RRA
        {
            var oldC = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, oldC);
            var newC = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, newC);
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Ldloc, oldC); il.Emit(OpCodes.Ldc_I4, 7); il.Emit(OpCodes.Shl); il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Stloc, a);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, ~(TurboHelper.Half | TurboHelper.Subtract | TurboHelper.Carry)); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldloc, newC); il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, f);
            return 4;
        }

        // CPL
        if (opcode == 0x2F)
        {
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Not); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, TurboHelper.Half | TurboHelper.Subtract); il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, f);
            return 4;
        }

        // SCF / CCF
        if (opcode == 0x37) // SCF
        {
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, ~(TurboHelper.Half | TurboHelper.Subtract)); il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldc_I4, TurboHelper.Carry); il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, f);
            return 4;
        }
        if (opcode == 0x3F) // CCF
        {
            if ((liveFlags & HncFlags) != 0)
            {
                var oldC = il.DeclareLocal(typeof(int));
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, TurboHelper.Carry); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, oldC);
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, ~(TurboHelper.Half | TurboHelper.Subtract | TurboHelper.Carry)); il.Emit(OpCodes.And);
                il.Emit(OpCodes.Ldloc, oldC); il.Emit(OpCodes.Ldc_I4, 4); il.Emit(OpCodes.Shl); il.Emit(OpCodes.Or); // H = old C
                il.Emit(OpCodes.Ldloc, oldC); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Xor); il.Emit(OpCodes.Or); // C = ~old C
                il.Emit(OpCodes.Stloc, f);
            }
            return 4;
        }

        // DAA
        if (opcode == 0x27)
        {
            il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, DaaMethod);
            EmitSetWord(il, a, f);
            return 4;
        }

        // DI / EI
        if (opcode == 0xF3) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stfld, CtxIFF1Field); il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stfld, CtxIFF2Field); return 4; }
        if (opcode == 0xFB) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Stfld, CtxIFF1Field); il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Stfld, CtxIFF2Field); return 4; }

        return 4;
    }

    private static void EmitIncWord(ILGenerator il, LocalBuilder h, LocalBuilder l)
    {
        EmitGetWord(il, h, l);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Ldc_I4, 0xffff);
        il.Emit(OpCodes.And);
        EmitSetWord(il, h, l);
    }

    private static void EmitDecWord(ILGenerator il, LocalBuilder h, LocalBuilder l)
    {
        EmitGetWord(il, h, l);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Ldc_I4, 0xffff);
        il.Emit(OpCodes.And);
        EmitSetWord(il, h, l);
    }

    private static void EmitAddHlWord(ILGenerator il, byte opcode, LocalBuilder b, LocalBuilder c, LocalBuilder d, LocalBuilder e, LocalBuilder h, LocalBuilder l, LocalBuilder sp)
    {
        EmitGetWord(il, h, l);
        switch (opcode)
        {
            case 0x09: EmitGetWord(il, b, c); break;
            case 0x19: EmitGetWord(il, d, e); break;
            case 0x29: EmitGetWord(il, h, l); break;
            case 0x39: il.Emit(OpCodes.Ldloc, sp); break;
        }
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Ldc_I4, 0xffff);
        il.Emit(OpCodes.And);
        EmitSetWord(il, h, l);
    }

    private static void EmitPushWordDynamic(ILGenerator il, LocalBuilder sp, LocalBuilder pages)
    {
        var val = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Stloc, val);
        il.Emit(OpCodes.Ldloc, sp);
        il.Emit(OpCodes.Ldc_I4_2);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Ldc_I4, 0xffff);
        il.Emit(OpCodes.And);
        il.Emit(OpCodes.Stloc, sp);

        il.Emit(OpCodes.Ldloc, pages);
        il.Emit(OpCodes.Ldloc, sp);
        il.Emit(OpCodes.Conv_U2);
        il.Emit(OpCodes.Ldloc, val);
        il.Emit(OpCodes.Conv_U2);
        il.Emit(OpCodes.Call, PagesWriteWord);
    }

    private static void EmitIncReg(ILGenerator il, int reg, LocalBuilder a, LocalBuilder b, LocalBuilder c, LocalBuilder d, LocalBuilder e, LocalBuilder h, LocalBuilder l, LocalBuilder f, byte liveFlags)
    {
        if ((liveFlags & NoCarryFlags) != 0)
        {
            LoadReg(il, reg, a, b, c, d, e, h, l);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Ldloc, f);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, IncFlagsMethod);
            il.Emit(OpCodes.Stloc, f);
        }

        LoadReg(il, reg, a, b, c, d, e, h, l);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Ldc_I4, 0xff);
        il.Emit(OpCodes.And);
        StoreReg(il, reg, a, b, c, d, e, h, l);
    }

    private static void EmitDecReg(ILGenerator il, int reg, LocalBuilder a, LocalBuilder b, LocalBuilder c, LocalBuilder d, LocalBuilder e, LocalBuilder h, LocalBuilder l, LocalBuilder f, byte liveFlags)
    {
        if ((liveFlags & NoCarryFlags) != 0)
        {
            LoadReg(il, reg, a, b, c, d, e, h, l);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Ldloc, f);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, DecFlagsMethod);
            il.Emit(OpCodes.Stloc, f);
        }

        LoadReg(il, reg, a, b, c, d, e, h, l);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Ldc_I4, 0xff);
        il.Emit(OpCodes.And);
        StoreReg(il, reg, a, b, c, d, e, h, l);
    }

    private static void EmitAlu(ILGenerator il, int op, LocalBuilder a, LocalBuilder f, byte liveFlags)
    {
        var operand = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Stloc, operand);

        switch (op)
        {
            case 0: // ADD
                if (liveFlags == 0)
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                }
                else if (liveFlags == TurboHelper.Carry)
                {
                    var sum = il.DeclareLocal(typeof(int));
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, sum);
                    il.Emit(OpCodes.Ldloc, sum); il.Emit(OpCodes.Ldc_I4, 8); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Stloc, f);
                    il.Emit(OpCodes.Ldloc, sum); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                }
                else
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Call, AddFlagsMethod);
                    il.Emit(OpCodes.Stloc, f);
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                }
                break;
            case 1: // ADC
                var carryIn = il.DeclareLocal(typeof(int));
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, carryIn);
                if (liveFlags == 0)
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldloc, carryIn); il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                }
                else if (liveFlags == TurboHelper.Carry)
                {
                    var sum = il.DeclareLocal(typeof(int));
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldloc, carryIn); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, sum);
                    il.Emit(OpCodes.Ldloc, sum); il.Emit(OpCodes.Ldc_I4, 8); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Stloc, f);
                    il.Emit(OpCodes.Ldloc, sum); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                }
                else
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldloc, carryIn);
                    il.Emit(OpCodes.Call, AddFlagsMethod);
                    il.Emit(OpCodes.Stloc, f);
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldloc, carryIn); il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                }
                break;
            case 2: // SUB
                if (liveFlags == 0)
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                }
                else if (liveFlags == TurboHelper.Carry)
                {
                    var diff = il.DeclareLocal(typeof(int));
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Sub); il.Emit(OpCodes.Stloc, diff);
                    il.Emit(OpCodes.Ldloc, diff); il.Emit(OpCodes.Ldc_I4, 8); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, f);
                    il.Emit(OpCodes.Ldloc, diff); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                }
                else
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Call, SubFlagsMethod);
                    il.Emit(OpCodes.Stloc, f);
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                }
                break;
            case 3: // SBC
                var sbcCarry = il.DeclareLocal(typeof(int));
                il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, sbcCarry);
                if (liveFlags == 0)
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Sub); il.Emit(OpCodes.Ldloc, sbcCarry); il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                }
                else if (liveFlags == TurboHelper.Carry)
                {
                    var diff = il.DeclareLocal(typeof(int));
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Sub); il.Emit(OpCodes.Ldloc, sbcCarry); il.Emit(OpCodes.Sub); il.Emit(OpCodes.Stloc, diff);
                    il.Emit(OpCodes.Ldloc, diff); il.Emit(OpCodes.Ldc_I4, 8); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, f);
                    il.Emit(OpCodes.Ldloc, diff); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                }
                else
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldloc, sbcCarry);
                    il.Emit(OpCodes.Call, SubFlagsMethod);
                    il.Emit(OpCodes.Stloc, f);
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Sub); il.Emit(OpCodes.Ldloc, sbcCarry); il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                }
                break;
            case 4: // AND
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                if (liveFlags == TurboHelper.Carry) { il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, f); }
                else if (liveFlags != 0)
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Call, LogicFlagsMethod);
                    il.Emit(OpCodes.Stloc, f);
                }
                break;
            case 5: // XOR
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Xor); il.Emit(OpCodes.Stloc, a);
                if (liveFlags == TurboHelper.Carry) { il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, f); }
                else if (liveFlags != 0)
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Call, LogicFlagsMethod);
                    il.Emit(OpCodes.Stloc, f);
                }
                break;
            case 6: // OR
                il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, a);
                if (liveFlags == TurboHelper.Carry) { il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, f); }
                else if (liveFlags != 0)
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Call, LogicFlagsMethod);
                    il.Emit(OpCodes.Stloc, f);
                }
                break;
            case 7: // CP
                if (liveFlags != 0)
                {
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldloc, operand); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Call, SubFlagsMethod);
                    il.Emit(OpCodes.Stloc, f);
                }
                break;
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

    private int CompileCb(ILGenerator il, byte opcode, LocalBuilder a, LocalBuilder b, LocalBuilder c, LocalBuilder d, LocalBuilder e, LocalBuilder h, LocalBuilder l, LocalBuilder f, LocalBuilder localPages)
    {
        var x = opcode >> 6;
        var y = (opcode >> 3) & 7;
        var z = opcode & 7;

        if (x == 1) // BIT y, r
        {
            if (z == 6)
            {
                il.Emit(OpCodes.Ldloc, localPages);
                EmitGetWord(il, h, l);
                il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Call, PagesRead);
            }
            else LoadReg(il, z, a, b, c, d, e, h, l);

            var val = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Stloc, val);

            // test bit y
            il.Emit(OpCodes.Ldloc, f);
            il.Emit(OpCodes.Ldc_I4, TurboHelper.Carry);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldc_I4, TurboHelper.Half);
            il.Emit(OpCodes.Or);

            // zero flag: (val & (1 << y)) == 0
            var notZeroLabel = il.DefineLabel();
            var doneLabel = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, val);
            il.Emit(OpCodes.Ldc_I4, 1 << y);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Brtrue, notZeroLabel);

            il.Emit(OpCodes.Ldc_I4, TurboHelper.Zero | TurboHelper.Parity);
            il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Br, doneLabel);

            il.MarkLabel(notZeroLabel);
            if (y == 7) // sign bit
            {
                il.Emit(OpCodes.Ldc_I4, TurboHelper.Sign);
                il.Emit(OpCodes.Or);
            }

            il.MarkLabel(doneLabel);
            il.Emit(OpCodes.Stloc, f);
            return z == 6 ? 12 : 8;
        }

        if (x == 2) // RES y, r
        {
            if (z == 6)
            {
                il.Emit(OpCodes.Ldloc, localPages);
                EmitGetWord(il, h, l);
                il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Ldloc, localPages);
                EmitGetWord(il, h, l);
                il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Call, PagesRead);
                il.Emit(OpCodes.Ldc_I4, ~(1 << y) & 0xff);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Call, PagesWrite);
                return 15;
            }
            LoadReg(il, z, a, b, c, d, e, h, l);
            il.Emit(OpCodes.Ldc_I4, ~(1 << y) & 0xff);
            il.Emit(OpCodes.And);
            StoreReg(il, z, a, b, c, d, e, h, l);
            return 8;
        }

        if (x == 3) // SET y, r
        {
            if (z == 6)
            {
                il.Emit(OpCodes.Ldloc, localPages);
                EmitGetWord(il, h, l);
                il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Ldloc, localPages);
                EmitGetWord(il, h, l);
                il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Call, PagesRead);
                il.Emit(OpCodes.Ldc_I4, 1 << y);
                il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Call, PagesWrite);
                return 15;
            }
            LoadReg(il, z, a, b, c, d, e, h, l);
            il.Emit(OpCodes.Ldc_I4, 1 << y);
            il.Emit(OpCodes.Or);
            StoreReg(il, z, a, b, c, d, e, h, l);
            return 8;
        }

        // Shifts and rotates
        if (z == 6)
        {
            il.Emit(OpCodes.Ldloc, localPages);
            EmitGetWord(il, h, l);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Call, PagesRead);
            var res = EmitShiftRotate(il, y, f);
            il.Emit(OpCodes.Ldloc, localPages);
            EmitGetWord(il, h, l);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Ldloc, res);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);
            return 15;
        }
        LoadReg(il, z, a, b, c, d, e, h, l);
        var rres = EmitShiftRotate(il, y, f);
        il.Emit(OpCodes.Ldloc, rres);
        StoreReg(il, z, a, b, c, d, e, h, l);
        return 8;
    }

    private static LocalBuilder EmitShiftRotate(ILGenerator il, int y, LocalBuilder f)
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
            case 7: // SRL
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, carryOut);
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Stloc, res);
                break;
            default: // SLL (undocumented)
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4, 7); il.Emit(OpCodes.Shr_Un); il.Emit(OpCodes.Stloc, carryOut);
                il.Emit(OpCodes.Ldloc, input); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Shl); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Or); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, res);
                break;
        }

        il.Emit(OpCodes.Ldloc, res);
        il.Emit(OpCodes.Conv_U1);
        il.Emit(OpCodes.Call, typeof(TurboHelper).GetMethod(nameof(TurboHelper.Szp), [typeof(int)])!);
        il.Emit(OpCodes.Ldloc, carryOut);
        il.Emit(OpCodes.Or);
        il.Emit(OpCodes.Stloc, f);

        return res;
    }

    private int CompileEd(ILGenerator il, byte opcode, ushort instrPc, int cycles, int instrCount, LocalBuilder localTStates, LocalBuilder localInstrs, LocalBuilder localExitPc, Label portDeniedLabel, ref bool hasPortDenied,
        ref ushort pc, PagedMemory pages,
        LocalBuilder a, LocalBuilder b, LocalBuilder c, LocalBuilder d, LocalBuilder e, LocalBuilder h, LocalBuilder l,
        LocalBuilder sp, LocalBuilder f, LocalBuilder localPages, LocalBuilder localPorts, byte liveFlags, byte pageIndex, byte maxPageIndex, ref bool terminal, ref ushort fallthroughPc,
        ref bool isDynamicPc, LocalBuilder dynamicPcLocal)
    {
        // Port I/O: IN r, (C) / OUT (C), r (0x40 - 0x7F)
        var x = opcode >> 6;
        if (x == 1)
        {
            var y = (opcode >> 3) & 7;
            var z = opcode & 7;
            if (z == 0) // IN r, (C)
            {
                hasPortDenied = true;
                var port = il.DeclareLocal(typeof(ushort));
                EmitGetWord(il, b, c);
                il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Stloc, port);

                var allowedLabel = il.DefineLabel();
                il.Emit(OpCodes.Ldloc, localPorts);
                il.Emit(OpCodes.Ldloc, port);
                il.Emit(OpCodes.Ldc_I4_0); // isWrite = false
                il.Emit(OpCodes.Callvirt, PortsCanAccess);
                il.Emit(OpCodes.Brtrue, allowedLabel);

                // Not allowed: exit block
                if (cycles != 0)
                {
                    il.Emit(OpCodes.Ldloc, localTStates);
                    il.Emit(OpCodes.Ldc_I4, cycles);
                    il.Emit(OpCodes.Conv_I8);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, localTStates);
                }
                if (instrCount - 1 != 0)
                {
                    il.Emit(OpCodes.Ldloc, localInstrs);
                    il.Emit(OpCodes.Ldc_I4, instrCount - 1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, localInstrs);
                }
                il.Emit(OpCodes.Ldc_I4, (int)instrPc);
                il.Emit(OpCodes.Stloc, localExitPc);
                il.Emit(OpCodes.Br, portDeniedLabel);

                il.MarkLabel(allowedLabel);
                // Sync cpu.TStates to the port access cycle (9 T-states into IN r,(C)) for cycle-counter port reads
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, CtxCpuField);
                il.Emit(OpCodes.Ldloc, localTStates);
                il.Emit(OpCodes.Ldc_I4, cycles + 9);
                il.Emit(OpCodes.Conv_I8);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stfld, CpuTStatesField);

                il.Emit(OpCodes.Ldloc, localPorts);
                il.Emit(OpCodes.Ldloc, port);
                il.Emit(OpCodes.Callvirt, PortsRead);
                var inVal = il.DeclareLocal(typeof(byte));
                il.Emit(OpCodes.Stloc, inVal);
                if (y != 6)
                {
                    il.Emit(OpCodes.Ldloc, inVal);
                    StoreReg(il, y, a, b, c, d, e, h, l);
                }
                // Update flags
                il.Emit(OpCodes.Ldloc, f);
                il.Emit(OpCodes.Ldc_I4, TurboHelper.Carry);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Ldloc, inVal);
                il.Emit(OpCodes.Call, SzpMethod);
                il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Stloc, f);
                return 12;
            }
            if (z == 1) // OUT (C), r
            {
                hasPortDenied = true;
                var port = il.DeclareLocal(typeof(ushort));
                EmitGetWord(il, b, c);
                il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Stloc, port);

                var allowedLabel = il.DefineLabel();
                il.Emit(OpCodes.Ldloc, localPorts);
                il.Emit(OpCodes.Ldloc, port);
                il.Emit(OpCodes.Ldc_I4_1); // isWrite = true
                il.Emit(OpCodes.Callvirt, PortsCanAccess);
                il.Emit(OpCodes.Brtrue, allowedLabel);

                // Not allowed: exit block
                if (cycles != 0)
                {
                    il.Emit(OpCodes.Ldloc, localTStates);
                    il.Emit(OpCodes.Ldc_I4, cycles);
                    il.Emit(OpCodes.Conv_I8);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, localTStates);
                }
                if (instrCount - 1 != 0)
                {
                    il.Emit(OpCodes.Ldloc, localInstrs);
                    il.Emit(OpCodes.Ldc_I4, instrCount - 1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, localInstrs);
                }
                il.Emit(OpCodes.Ldc_I4, (int)instrPc);
                il.Emit(OpCodes.Stloc, localExitPc);
                il.Emit(OpCodes.Br, portDeniedLabel);

                il.MarkLabel(allowedLabel);
                // Sync cpu.TStates to the port access cycle (9 T-states into OUT (C),r) for cycle-counter port writes
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, CtxCpuField);
                il.Emit(OpCodes.Ldloc, localTStates);
                il.Emit(OpCodes.Ldc_I4, cycles + 9);
                il.Emit(OpCodes.Conv_I8);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stfld, CpuTStatesField);

                il.Emit(OpCodes.Ldloc, localPorts);
                il.Emit(OpCodes.Ldloc, port);
                if (y == 6) il.Emit(OpCodes.Ldc_I4_0);
                else LoadReg(il, y, a, b, c, d, e, h, l);
                il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Callvirt, PortsWrite);
                return 12;
            }
            if (z == 2) // SBC HL, rr / ADC HL, rr
            {
                var p = y >> 1;
                var isAdc = (y & 1) != 0;
                if (liveFlags == 0)
                {
                    EmitAdcSbcHl(il, isAdc, p, b, c, d, e, h, l, sp, f);
                    return 15;
                }
                var oldF = il.DeclareLocal(typeof(int));
                il.Emit(OpCodes.Ldloc, f);
                il.Emit(OpCodes.Stloc, oldF);

                EmitGetWord(il, h, l);
                switch (p)
                {
                    case 0: EmitGetWord(il, b, c); break;
                    case 1: EmitGetWord(il, d, e); break;
                    case 2: EmitGetWord(il, h, l); break;
                    case 3: il.Emit(OpCodes.Ldloc, sp); break;
                }
                il.Emit(OpCodes.Ldloc, oldF);
                il.Emit(OpCodes.Call, isAdc ? AdcHlFlagsMethod : SbcHlFlagsMethod);
                il.Emit(OpCodes.Stloc, f);
                // Perform 16-bit add/sub with original input carry
                EmitAdcSbcHl(il, isAdc, p, b, c, d, e, h, l, sp, oldF);
                return 15;
            }
            if (z == 3) // LD (nn), rr / LD rr, (nn)
            {
                var p = y >> 1;
                var isLoad = (y & 1) != 0;
                var nn = pages.ReadWord(pc); pc = unchecked((ushort)(pc + 2));
                if (isLoad)
                {
                    il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldc_I4, (int)nn); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Call, PagesReadWord);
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
                    il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldc_I4, (int)nn); il.Emit(OpCodes.Conv_U2);
                    switch (p)
                    {
                        case 0: EmitGetWord(il, b, c); break;
                        case 1: EmitGetWord(il, d, e); break;
                        case 2: EmitGetWord(il, h, l); break;
                        case 3: il.Emit(OpCodes.Ldloc, sp); break;
                    }
                    il.Emit(OpCodes.Conv_U2);
                    il.Emit(OpCodes.Call, PagesWriteWord);
                    if (IsInCodePages(nn >> 8, pageIndex, maxPageIndex) || IsInCodePages(unchecked((ushort)(nn + 1)) >> 8, pageIndex, maxPageIndex))
                        terminal = true;
                }
                return 20;
            }
            if (z == 4) // NEG
            {
                if (liveFlags != 0)
                {
                    il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Call, SubFlagsMethod);
                    il.Emit(OpCodes.Stloc, f);
                }
                il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Sub); il.Emit(OpCodes.Ldc_I4, 0xff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, a);
                return 8;
            }
            if (z == 5) // RETI / RETN
            {
                EmitPopWord(il, sp, localPages);
                il.Emit(OpCodes.Stloc, dynamicPcLocal);
                // RETN / RETI copies IFF2 -> IFF1
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, CtxIFF2Field);
                il.Emit(OpCodes.Stfld, CtxIFF1Field);
                isDynamicPc = true;
                terminal = true;
                return 14;
            }
            if (z == 6) // IM
            {
                var im = y is 2 or 6 ? 1 : y is 3 or 7 ? 2 : 0;
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldc_I4, im);
                il.Emit(OpCodes.Stfld, CtxIMField);
                return 8;
            }
            if (z == 7)
            {
                if (y == 0) // LD I, A (0x47)
                {
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Stfld, CtxIField);
                    return 9;
                }
                if (y == 1) // LD R, A (0x4F)
                {
                    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Conv_U1);
                    il.Emit(OpCodes.Stfld, CtxRField);
                    return 9;
                }
                if (y is 2 or 3) // LD A, I (0x57) / LD A, R (0x5F)
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, y == 2 ? CtxIField : CtxRField);
                    il.Emit(OpCodes.Stloc, a);
                    il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, TurboHelper.Carry); il.Emit(OpCodes.And);
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Call, SzMethod);
                    il.Emit(OpCodes.Or);
                    var noIff2 = il.DefineLabel();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, CtxIFF2Field);
                    il.Emit(OpCodes.Brfalse, noIff2);
                    il.Emit(OpCodes.Ldc_I4, TurboHelper.Parity);
                    il.Emit(OpCodes.Or);
                    il.MarkLabel(noIff2);
                    il.Emit(OpCodes.Stloc, f);
                    return 9;
                }
                if (y == 4) // RRD (0x67)
                {
                    var hl = il.DeclareLocal(typeof(ushort));
                    EmitGetWord(il, h, l); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stloc, hl);
                    var val = il.DeclareLocal(typeof(byte));
                    il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, hl); il.Emit(OpCodes.Call, PagesRead); il.Emit(OpCodes.Stloc, val);
                    var res = il.DeclareLocal(typeof(byte));
                    // res = (byte)((A << 4) | (val >> 4))
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, 4); il.Emit(OpCodes.Shl);
                    il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldc_I4, 4); il.Emit(OpCodes.Shr_Un);
                    il.Emit(OpCodes.Or); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stloc, res);
                    // A = (byte)((A & 0xf0) | (val & 15))
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, 0xf0); il.Emit(OpCodes.And);
                    il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldc_I4, 15); il.Emit(OpCodes.And);
                    il.Emit(OpCodes.Or); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stloc, a);
                    il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, hl); il.Emit(OpCodes.Ldloc, res); il.Emit(OpCodes.Call, PagesWrite);
                    // Flags((F & Carry) | Szp(A))
                    il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, TurboHelper.Carry); il.Emit(OpCodes.And);
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Call, typeof(TurboHelper).GetMethod(nameof(TurboHelper.Szp), [typeof(int)])!);
                    il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, f);
                    return 18;
                }
                if (y == 5) // RLD (0x6F)
                {
                    var hl = il.DeclareLocal(typeof(ushort));
                    EmitGetWord(il, h, l); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Stloc, hl);
                    var val = il.DeclareLocal(typeof(byte));
                    il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, hl); il.Emit(OpCodes.Call, PagesRead); il.Emit(OpCodes.Stloc, val);
                    var res = il.DeclareLocal(typeof(byte));
                    // res = (byte)((val << 4) | (A & 15))
                    il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldc_I4, 4); il.Emit(OpCodes.Shl);
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, 15); il.Emit(OpCodes.And);
                    il.Emit(OpCodes.Or); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stloc, res);
                    // A = (byte)((A & 0xf0) | (val >> 4))
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Ldc_I4, 0xf0); il.Emit(OpCodes.And);
                    il.Emit(OpCodes.Ldloc, val); il.Emit(OpCodes.Ldc_I4, 4); il.Emit(OpCodes.Shr_Un);
                    il.Emit(OpCodes.Or); il.Emit(OpCodes.Conv_U1); il.Emit(OpCodes.Stloc, a);
                    il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldloc, hl); il.Emit(OpCodes.Ldloc, res); il.Emit(OpCodes.Call, PagesWrite);
                    // Flags((F & Carry) | Szp(A))
                    il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4, TurboHelper.Carry); il.Emit(OpCodes.And);
                    il.Emit(OpCodes.Ldloc, a); il.Emit(OpCodes.Call, typeof(TurboHelper).GetMethod(nameof(TurboHelper.Szp), [typeof(int)])!);
                    il.Emit(OpCodes.Or); il.Emit(OpCodes.Stloc, f);
                    return 18;
                }
                return 8;
            }
        }

        if (opcode is 0xA0 or 0xA8) // LDI / LDD
        {
            var inc = opcode == 0xA0 ? 1 : -1;
            var moved = il.DeclareLocal(typeof(byte));
            il.Emit(OpCodes.Ldloc, localPages);
            EmitGetWord(il, h, l);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Call, PagesRead);
            il.Emit(OpCodes.Stloc, moved);

            il.Emit(OpCodes.Ldloc, localPages);
            EmitGetWord(il, d, e);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Ldloc, moved);
            il.Emit(OpCodes.Call, PagesWrite);

            if (inc > 0) EmitIncWord(il, h, l);
            else EmitDecWord(il, h, l);

            if (inc > 0) EmitIncWord(il, d, e);
            else EmitDecWord(il, d, e);

            EmitDecWord(il, b, c);

            il.Emit(OpCodes.Ldloc, f);
            il.Emit(OpCodes.Ldc_I4, ~(TurboHelper.Half | TurboHelper.Subtract | TurboHelper.Parity));
            il.Emit(OpCodes.And);
            EmitGetWord(il, b, c);
            var pvLabel = il.DefineLabel();
            var endPvLabel = il.DefineLabel();
            il.Emit(OpCodes.Brtrue, pvLabel);
            il.Emit(OpCodes.Br, endPvLabel);
            il.MarkLabel(pvLabel);
            il.Emit(OpCodes.Ldc_I4, TurboHelper.Parity);
            il.Emit(OpCodes.Or);
            il.MarkLabel(endPvLabel);
            il.Emit(OpCodes.Stloc, f);
            return 16;
        }

        if (opcode is 0xA1 or 0xA9) // CPI / CPD
        {
            var inc = opcode == 0xA1 ? 1 : -1;
            var val = il.DeclareLocal(typeof(byte));
            il.Emit(OpCodes.Ldloc, localPages);
            EmitGetWord(il, h, l);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Call, PagesRead);
            il.Emit(OpCodes.Stloc, val);

            if (inc > 0) EmitIncWord(il, h, l);
            else EmitDecWord(il, h, l);

            EmitDecWord(il, b, c);

            var cmpFlags = il.DeclareLocal(typeof(byte));
            il.Emit(OpCodes.Ldloc, a);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Ldloc, val);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, SubFlagsMethod);
            il.Emit(OpCodes.Stloc, cmpFlags);

            il.Emit(OpCodes.Ldloc, f);
            il.Emit(OpCodes.Ldc_I4, TurboHelper.Carry);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldloc, cmpFlags);
            il.Emit(OpCodes.Ldc_I4, TurboHelper.Sign | TurboHelper.Zero | TurboHelper.Half | TurboHelper.Subtract);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Or);
            EmitGetWord(il, b, c);
            var pvLabel = il.DefineLabel();
            var endPvLabel = il.DefineLabel();
            il.Emit(OpCodes.Brtrue, pvLabel);
            il.Emit(OpCodes.Br, endPvLabel);
            il.MarkLabel(pvLabel);
            il.Emit(OpCodes.Ldc_I4, TurboHelper.Parity);
            il.Emit(OpCodes.Or);
            il.MarkLabel(endPvLabel);
            il.Emit(OpCodes.Stloc, f);
            return 16;
        }

        return 8;
    }

    private static void EmitAdcSbcHl(ILGenerator il, bool isAdc, int p, LocalBuilder b, LocalBuilder c, LocalBuilder d, LocalBuilder e, LocalBuilder h, LocalBuilder l, LocalBuilder sp, LocalBuilder f)
    {
        var opWord = il.DeclareLocal(typeof(int));
        switch (p)
        {
            case 0: EmitGetWord(il, b, c); break;
            case 1: EmitGetWord(il, d, e); break;
            case 2: EmitGetWord(il, h, l); break;
            case 3: il.Emit(OpCodes.Ldloc, sp); break;
        }
        il.Emit(OpCodes.Stloc, opWord);

        var carryVal = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Ldloc, f); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, carryVal);

        EmitGetWord(il, h, l);
        il.Emit(OpCodes.Ldloc, opWord);
        if (isAdc) { il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldloc, carryVal); il.Emit(OpCodes.Add); }
        else { il.Emit(OpCodes.Sub); il.Emit(OpCodes.Ldloc, carryVal); il.Emit(OpCodes.Sub); }
        il.Emit(OpCodes.Ldc_I4, 0xffff);
        il.Emit(OpCodes.And);
        EmitSetWord(il, h, l);
    }

    private int CompileIndex(ILGenerator il, bool isIx, byte op2, ref ushort pc, PagedMemory pages,
        LocalBuilder a, LocalBuilder b, LocalBuilder c, LocalBuilder d, LocalBuilder e, LocalBuilder h, LocalBuilder l,
        LocalBuilder sp, LocalBuilder idx, LocalBuilder f, LocalBuilder localPages, byte pageIndex, byte maxPageIndex, ref bool terminal, ref ushort fallthroughPc,
        ref bool isDynamicPc, LocalBuilder dynamicPcLocal, byte liveFlags)
    {
        // LD IX/IY, nn
        if (op2 == 0x21)
        {
            var nn = pages.ReadWord(pc); pc = unchecked((ushort)(pc + 2));
            il.Emit(OpCodes.Ldc_I4, (int)nn);
            il.Emit(OpCodes.Stloc, idx);
            return 14;
        }

        // INC / DEC IX/IY
        if (op2 == 0x23)
        {
            il.Emit(OpCodes.Ldloc, idx); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, idx);
            return 10;
        }
        if (op2 == 0x2B)
        {
            il.Emit(OpCodes.Ldloc, idx); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Sub); il.Emit(OpCodes.Ldc_I4, 0xffff); il.Emit(OpCodes.And); il.Emit(OpCodes.Stloc, idx);
            return 10;
        }

        // ADD IX/IY, rr
        if (op2 is 0x09 or 0x19 or 0x29 or 0x39)
        {
            if ((liveFlags & HncFlags) != 0)
            {
                il.Emit(OpCodes.Ldloc, idx);
                switch (op2)
                {
                    case 0x09: EmitGetWord(il, b, c); break;
                    case 0x19: EmitGetWord(il, d, e); break;
                    case 0x29: il.Emit(OpCodes.Ldloc, idx); break;
                    case 0x39: il.Emit(OpCodes.Ldloc, sp); break;
                }
                il.Emit(OpCodes.Ldloc, f);
                il.Emit(OpCodes.Call, AddHlFlagsMethod);
                il.Emit(OpCodes.Stloc, f);
            }
            il.Emit(OpCodes.Ldloc, idx);
            switch (op2)
            {
                case 0x09: EmitGetWord(il, b, c); break;
                case 0x19: EmitGetWord(il, d, e); break;
                case 0x29: il.Emit(OpCodes.Ldloc, idx); break;
                case 0x39: il.Emit(OpCodes.Ldloc, sp); break;
            }
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldc_I4, 0xffff);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Stloc, idx);
            return 15;
        }

        // PUSH / POP IX/IY
        if (op2 == 0xE5) { il.Emit(OpCodes.Ldloc, idx); EmitPushWordDynamic(il, sp, localPages); return 15; }
        if (op2 == 0xE1) { EmitPopWord(il, sp, localPages); il.Emit(OpCodes.Stloc, idx); return 14; }

        // JP (IX/IY)
        if (op2 == 0xE9)
        {
            il.Emit(OpCodes.Ldloc, idx);
            il.Emit(OpCodes.Stloc, dynamicPcLocal);
            isDynamicPc = true;
            terminal = true;
            return 8;
        }

        // Indexed memory access: (IX/IY + d)
        if (op2 >= 0x40 && op2 <= 0x7F)
        {
            var offset = (sbyte)pages.Read(pc++);
            var src = op2 & 7;
            var dst = (op2 >> 3) & 7;
            if (src == 6) // LD r, (IX+d)
            {
                il.Emit(OpCodes.Ldloc, localPages);
                il.Emit(OpCodes.Ldloc, idx);
                il.Emit(OpCodes.Ldc_I4, (int)offset);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Conv_U2);
                il.Emit(OpCodes.Call, PagesRead);
                StoreReg(il, dst, a, b, c, d, e, h, l);
                return 19;
            }
            if (dst == 6) // LD (IX+d), r
            {
                il.Emit(OpCodes.Ldloc, localPages);
                il.Emit(OpCodes.Ldloc, idx);
                il.Emit(OpCodes.Ldc_I4, (int)offset);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Conv_U2);
                LoadReg(il, src, a, b, c, d, e, h, l);
                il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Call, PagesWrite);
                return 19;
            }
        }

        if (op2 >= 0x80 && op2 <= 0xBF && (op2 & 7) == 6) // ALU A, (IX+d)
        {
            var offset = (sbyte)pages.Read(pc++);
            var op = (op2 >> 3) & 7;
            il.Emit(OpCodes.Ldloc, localPages);
            il.Emit(OpCodes.Ldloc, idx);
            il.Emit(OpCodes.Ldc_I4, (int)offset);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Call, PagesRead);
            EmitAlu(il, op, a, f, liveFlags);
            return 19;
        }

        if (op2 == 0x36) // LD (IX+d), n
        {
            var offset = (sbyte)pages.Read(pc++);
            var imm = pages.Read(pc++);
            il.Emit(OpCodes.Ldloc, localPages);
            il.Emit(OpCodes.Ldloc, idx);
            il.Emit(OpCodes.Ldc_I4, (int)offset);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Ldc_I4, (int)imm);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);
            return 19;
        }

        if (op2 == 0x22) // LD (nn), IX/IY
        {
            var nn = pages.ReadWord(pc); pc = unchecked((ushort)(pc + 2));
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldc_I4, (int)nn); il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Ldloc, idx); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Call, PagesWriteWord);
            if (IsInCodePages(nn >> 8, pageIndex, maxPageIndex) || IsInCodePages(unchecked((ushort)(nn + 1)) >> 8, pageIndex, maxPageIndex))
                terminal = true;
            return 20;
        }

        if (op2 == 0x2A) // LD IX/IY, (nn)
        {
            var nn = pages.ReadWord(pc); pc = unchecked((ushort)(pc + 2));
            il.Emit(OpCodes.Ldloc, localPages); il.Emit(OpCodes.Ldc_I4, (int)nn); il.Emit(OpCodes.Conv_U2); il.Emit(OpCodes.Call, PagesReadWord);
            il.Emit(OpCodes.Stloc, idx);
            return 20;
        }

        if (op2 == 0xF9) // LD SP, IX/IY
        {
            il.Emit(OpCodes.Ldloc, idx);
            il.Emit(OpCodes.Stloc, sp);
            return 10;
        }

        if (op2 == 0xE3) // EX (SP), IX/IY
        {
            var low = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, localPages);
            il.Emit(OpCodes.Ldloc, sp);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Call, PagesRead);
            il.Emit(OpCodes.Stloc, low);

            il.Emit(OpCodes.Ldloc, localPages);
            il.Emit(OpCodes.Ldloc, sp);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Ldloc, idx);
            il.Emit(OpCodes.Ldc_I4, 0xff);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);

            var spPlus1 = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, sp);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldc_I4, 0xffff);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Stloc, spPlus1);

            var high = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, localPages);
            il.Emit(OpCodes.Ldloc, spPlus1);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Call, PagesRead);
            il.Emit(OpCodes.Stloc, high);

            il.Emit(OpCodes.Ldloc, localPages);
            il.Emit(OpCodes.Ldloc, spPlus1);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Ldloc, idx);
            il.Emit(OpCodes.Ldc_I4, 8);
            il.Emit(OpCodes.Shr_Un);
            il.Emit(OpCodes.Ldc_I4, 0xff);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);

            il.Emit(OpCodes.Ldloc, high);
            il.Emit(OpCodes.Ldc_I4, 8);
            il.Emit(OpCodes.Shl);
            il.Emit(OpCodes.Ldloc, low);
            il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Stloc, idx);
            return 23;
        }

        if (op2 == 0x34) // INC (IX/IY+d)
        {
            var offset = (sbyte)pages.Read(pc++);
            var addr = il.DeclareLocal(typeof(ushort));
            il.Emit(OpCodes.Ldloc, idx);
            il.Emit(OpCodes.Ldc_I4, (int)offset);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Stloc, addr);

            var val = il.DeclareLocal(typeof(byte));
            il.Emit(OpCodes.Ldloc, localPages);
            il.Emit(OpCodes.Ldloc, addr);
            il.Emit(OpCodes.Call, PagesRead);
            il.Emit(OpCodes.Stloc, val);

            if ((liveFlags & NoCarryFlags) != 0)
            {
                il.Emit(OpCodes.Ldloc, val);
                il.Emit(OpCodes.Ldloc, f);
                il.Emit(OpCodes.Call, IncFlagsMethod);
                il.Emit(OpCodes.Stloc, f);
            }

            il.Emit(OpCodes.Ldloc, localPages);
            il.Emit(OpCodes.Ldloc, addr);
            il.Emit(OpCodes.Ldloc, val);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);
            return 23;
        }

        if (op2 == 0x35) // DEC (IX/IY+d)
        {
            var offset = (sbyte)pages.Read(pc++);
            var addr = il.DeclareLocal(typeof(ushort));
            il.Emit(OpCodes.Ldloc, idx);
            il.Emit(OpCodes.Ldc_I4, (int)offset);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Stloc, addr);

            var val = il.DeclareLocal(typeof(byte));
            il.Emit(OpCodes.Ldloc, localPages);
            il.Emit(OpCodes.Ldloc, addr);
            il.Emit(OpCodes.Call, PagesRead);
            il.Emit(OpCodes.Stloc, val);

            if ((liveFlags & NoCarryFlags) != 0)
            {
                il.Emit(OpCodes.Ldloc, val);
                il.Emit(OpCodes.Ldloc, f);
                il.Emit(OpCodes.Call, DecFlagsMethod);
                il.Emit(OpCodes.Stloc, f);
            }

            il.Emit(OpCodes.Ldloc, localPages);
            il.Emit(OpCodes.Ldloc, addr);
            il.Emit(OpCodes.Ldloc, val);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);
            return 23;
        }

        if (op2 == 0xCB) // DDCB / FDCB
        {
            var offset = (sbyte)pages.Read(pc++);
            var bitOp = pages.Read(pc++);
            var addr = il.DeclareLocal(typeof(ushort));
            il.Emit(OpCodes.Ldloc, idx);
            il.Emit(OpCodes.Ldc_I4, (int)offset);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Conv_U2);
            il.Emit(OpCodes.Stloc, addr);

            var x = bitOp >> 6;
            var y = (bitOp >> 3) & 7;
            var z = bitOp & 7;
            if (x == 1) // BIT y, (IX/IY+d)
            {
                var val = il.DeclareLocal(typeof(byte));
                il.Emit(OpCodes.Ldloc, localPages);
                il.Emit(OpCodes.Ldloc, addr);
                il.Emit(OpCodes.Call, PagesRead);
                il.Emit(OpCodes.Stloc, val);

                il.Emit(OpCodes.Ldloc, f);
                il.Emit(OpCodes.Ldc_I4, TurboHelper.Carry);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Ldc_I4, TurboHelper.Half);
                il.Emit(OpCodes.Or);

                var notZeroLabel = il.DefineLabel();
                var doneLabel = il.DefineLabel();
                il.Emit(OpCodes.Ldloc, val);
                il.Emit(OpCodes.Ldc_I4, 1 << y);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Brtrue, notZeroLabel);

                il.Emit(OpCodes.Ldc_I4, TurboHelper.Zero | TurboHelper.Parity);
                il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Br, doneLabel);

                il.MarkLabel(notZeroLabel);
                if (y == 7)
                {
                    il.Emit(OpCodes.Ldc_I4, TurboHelper.Sign);
                    il.Emit(OpCodes.Or);
                }

                il.MarkLabel(doneLabel);
                il.Emit(OpCodes.Stloc, f);
                return 20;
            }
            if (x == 2) // RES y, (IX/IY+d) [, r]
            {
                var res = il.DeclareLocal(typeof(int));
                il.Emit(OpCodes.Ldloc, localPages);
                il.Emit(OpCodes.Ldloc, addr);
                il.Emit(OpCodes.Call, PagesRead);
                il.Emit(OpCodes.Ldc_I4, ~(1 << y) & 0xff);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Stloc, res);
                il.Emit(OpCodes.Ldloc, localPages);
                il.Emit(OpCodes.Ldloc, addr);
                il.Emit(OpCodes.Ldloc, res);
                il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Call, PagesWrite);
                if (z != 6) { il.Emit(OpCodes.Ldloc, res); StoreReg(il, z, a, b, c, d, e, h, l); }
                return 23;
            }
            if (x == 3) // SET y, (IX/IY+d) [, r]
            {
                var res = il.DeclareLocal(typeof(int));
                il.Emit(OpCodes.Ldloc, localPages);
                il.Emit(OpCodes.Ldloc, addr);
                il.Emit(OpCodes.Call, PagesRead);
                il.Emit(OpCodes.Ldc_I4, 1 << y);
                il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Stloc, res);
                il.Emit(OpCodes.Ldloc, localPages);
                il.Emit(OpCodes.Ldloc, addr);
                il.Emit(OpCodes.Ldloc, res);
                il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Call, PagesWrite);
                if (z != 6) { il.Emit(OpCodes.Ldloc, res); StoreReg(il, z, a, b, c, d, e, h, l); }
                return 23;
            }
            // x == 0: shift/rotate on (IX/IY+d) [, r]
            il.Emit(OpCodes.Ldloc, localPages);
            il.Emit(OpCodes.Ldloc, addr);
            il.Emit(OpCodes.Call, PagesRead);
            var shiftRes = EmitShiftRotate(il, y, f);
            il.Emit(OpCodes.Ldloc, localPages);
            il.Emit(OpCodes.Ldloc, addr);
            il.Emit(OpCodes.Ldloc, shiftRes);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, PagesWrite);
            if (z != 6) { il.Emit(OpCodes.Ldloc, shiftRes); StoreReg(il, z, a, b, c, d, e, h, l); }
            return 23;
        }

        return 10;
    }
}
