using System.Runtime.CompilerServices;

namespace Hc2000.Z80.Turbo;

/// <summary>
/// Execution engine for the Z180 turbo JIT core. Translates and runs decoded Z180 basic blocks
/// using host locals, exact Z180 timings and flags (including R, WZ, Q, and bits 3/5),
/// page-version invalidation, MMU generation invalidation, O(1) FRC ticking, and block chaining.
/// </summary>
public sealed class Z180TurboEngine
{
    private readonly TurboBlockCache cache;
    private readonly Z180TurboBlock?[] blocks = new Z180TurboBlock?[65536];
    private readonly Z180TurboCompiler compiler;
    private readonly Z180TurboContext context = new();
    private uint lastMmuGeneration = uint.MaxValue;

    public Z180TurboEngine(TurboBlockCache cache)
    {
        this.cache = cache;
        compiler = new Z180TurboCompiler(cache);
    }

    public int RunTurbo(Z80 cpu, PagedMemory pages, long tStatesLimit, int maxInstructions, IPagedPortHandler ownPort)
    {
        var state = cpu.Z180!;
        if (cpu.Halted || state.Sleeping || cpu.NmiPendingState || cpu.IntLine || state.HasPendingInternalInterrupt)
            return 0;
        if (maxInstructions <= 0 || cpu.TStates + 23 >= tStatesLimit)
            return 0;
        if (RequiresPagedFallback(state))
            return cpu.RunPagedZ180Interface(pages, tStatesLimit, maxInstructions, ownPort);

        if (state.MmuGeneration != lastMmuGeneration)
        {
            cache.Clear();
            Array.Clear(blocks);
            lastMmuGeneration = state.MmuGeneration;
        }

        context.LoadFrom(cpu, state, pages, ownPort, cache, blocks, tStatesLimit, maxInstructions);
        pages.Cache = cache;

        var versions = cache.pageVersions;
        var block = GetOrCompile(context.PC, pages, state.MmuGeneration);

        while (true)
        {
            if (context.TStates + block.MaxCycles >= tStatesLimit ||
                context.InstructionsRan + block.MaxInstructions > maxInstructions)
                break;

            var beforeInstrs = context.InstructionsRan;
            context.SetEiInBlock = false;
            var next = block.Runner(context, block);
            var deltaInstrs = context.InstructionsRan - beforeInstrs;
            if (context.EiDelay > 0 && !context.SetEiInBlock && deltaInstrs > 0)
                context.EiDelay = Math.Max(0, context.EiDelay - deltaInstrs);

            if (context.StopBurst || context.InstructionsRan >= maxInstructions || context.TStates >= tStatesLimit)
                break;

            if (context.ExitToEngine)
            {
                context.ExitToEngine = false;
                if (RequiresPagedFallback(state))
                    break;
                if (state.MmuGeneration != lastMmuGeneration)
                {
                    cache.Clear();
                    Array.Clear(blocks);
                    lastMmuGeneration = state.MmuGeneration;
                }
                context.ExpectedMmuGeneration = state.MmuGeneration;
                block = GetOrCompile(context.PC, pages, state.MmuGeneration);
                continue;
            }

            if (next is not null)
            {
                if (next.CodeEpoch == cache.codeEpoch && next.MmuGeneration == state.MmuGeneration)
                {
                    block = next;
                    continue;
                }
                if (next.MmuGeneration == state.MmuGeneration &&
                    next.PageVersion == versions[next.PageIndex] &&
                    next.EndPageVersion == versions[next.EndPageIndex] &&
                    (!next.HasExtraPages || (next.ExtraPage0Version == versions[next.ExtraPage0] && next.ExtraPage1Version == versions[next.ExtraPage1])))
                {
                    next.CodeEpoch = cache.codeEpoch;
                    block = next;
                    continue;
                }
                if (ReferenceEquals(block.NextBlock, next)) block.NextBlock = null;
                else if (ReferenceEquals(block.BranchBlock, next)) block.BranchBlock = null;
            }

            var targetPc = context.PC;
            var resolved = GetOrCompile(targetPc, pages, state.MmuGeneration);

            if (!block.IsDynamicPc && targetPc == block.FallthroughPC && block.NextBlock is null)
                block.NextBlock = resolved;
            else if (block.HasBranchTarget && targetPc == block.BranchTargetPC && block.BranchBlock is null)
                block.BranchBlock = resolved;

            block = resolved;
        }

        var frcDelta = context.TStates - context.FrcSyncTStates;
        if (frcDelta > 0)
        {
            state.TickFrcOnly(frcDelta);
            context.FrcSyncTStates = context.TStates;
        }

        var total = context.InstructionsRan;
        context.SaveTo(cpu);

        if (!context.StopBurst &&
            !cpu.Halted && !state.Sleeping && !cpu.NmiPendingState && !cpu.IntLine && !state.HasPendingInternalInterrupt &&
            total < maxInstructions && cpu.TStates + 23 < tStatesLimit)
        {
            total += cpu.RunPagedZ180Interface(pages, tStatesLimit, maxInstructions - total, ownPort);
        }

        return total;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool RequiresPagedFallback(Z180State state) =>
        (state.Tcr & 0x03) != 0 ||
        ((state.Dstat & 0x41) == 0x41 && (state.Dmode & 0x02) == 0) ||
        (state.Dcntl & 0xF0) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Z180TurboBlock GetOrCompile(ushort pc, PagedMemory pages, uint mmuGeneration)
    {
        var block = blocks[pc];
        if (block is null)
        {
            block = compiler.Compile(pc, pages, mmuGeneration);
            Put(block);
            return block;
        }
        if (block.CodeEpoch != cache.codeEpoch || block.MmuGeneration != mmuGeneration)
        {
            var versions = cache.pageVersions;
            if (block.MmuGeneration == mmuGeneration &&
                block.PageVersion == versions[block.PageIndex] &&
                block.EndPageVersion == versions[block.EndPageIndex] &&
                (!block.HasExtraPages || (block.ExtraPage0Version == versions[block.ExtraPage0] && block.ExtraPage1Version == versions[block.ExtraPage1])))
            {
                block.CodeEpoch = cache.codeEpoch;
            }
            else
            {
                block = compiler.Compile(pc, pages, mmuGeneration);
                Put(block);
            }
        }
        return block;
    }

    private void Put(Z180TurboBlock block)
    {
        var p0 = block.PageIndex;
        cache.codePages[p0 >> 6] |= 1UL << (p0 & 63);
        var p1 = block.EndPageIndex;
        if (p1 != p0)
            cache.codePages[p1 >> 6] |= 1UL << (p1 & 63);
        if (block.HasExtraPages)
        {
            var e0 = block.ExtraPage0;
            cache.codePages[e0 >> 6] |= 1UL << (e0 & 63);
            var e1 = block.ExtraPage1;
            if (e1 != e0)
                cache.codePages[e1 >> 6] |= 1UL << (e1 & 63);
        }
        block.CodeEpoch = cache.codeEpoch;
        blocks[block.EntryPC] = block;
    }
}
