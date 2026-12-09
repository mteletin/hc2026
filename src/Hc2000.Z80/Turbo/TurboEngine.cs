namespace Hc2000.Z80.Turbo;

/// <summary>
/// Execution engine for the turbo core. Translates and runs decoded blocks using host locals,
/// lazy flags, page-version invalidation, cycle costing, and block chaining.
/// </summary>
public sealed class TurboEngine
{
    private readonly TurboBlockCache cache = new();
    private readonly TurboCompiler compiler;
    private readonly TurboContext context = new();
    private Z180TurboEngine? z180Engine;
    private Ez80TurboEngine? ez80Engine;

    public TurboBlockCache Cache => cache;

    public TurboEngine()
    {
        compiler = new TurboCompiler(cache);
    }

    internal void InvalidateEz80Page(int addr24) => ez80Engine?.Cache.InvalidateAddr24(addr24);

    public int RunTurbo<TPort>(Z80 cpu, PagedMemory pages, long tStatesLimit, int maxInstructions, TPort ownPort)
        where TPort : struct, IPagedPortHandler =>
        RunTurbo(cpu, pages, tStatesLimit, maxInstructions, (IPagedPortHandler)ownPort);

    public int RunTurbo(Z80 cpu, PagedMemory pages, long tStatesLimit, int maxInstructions, IPagedPortHandler ownPort)
    {
        if (cpu.Architecture == CpuArchitecture.Z180)
            return (z180Engine ??= new Z180TurboEngine(cache)).RunTurbo(cpu, pages, tStatesLimit, maxInstructions, ownPort);
        if (cpu.Architecture == CpuArchitecture.Ez80)
            return (ez80Engine ??= new Ez80TurboEngine(cache)).RunTurbo(cpu, pages, tStatesLimit, maxInstructions, ownPort);
        if (cpu.Halted || cpu.NmiPendingState || cpu.IntLine) return 0;

        context.LoadFrom(cpu, pages, ownPort, tStatesLimit, maxInstructions);
        context.CodePages = cache.codePages;
        context.Blocks = cache.blocks;
        pages.Cache = cache;

        var blocks = cache.blocks;
        var versions = cache.pageVersions;
        var pc = context.PC;
        var block = blocks[pc];
        if (block is null)
        {
            block = compiler.Compile(pc, pages);
            cache.Put(block);
        }
        else if (block.CodeEpoch != cache.codeEpoch)
        {
            if (block.PageVersion == versions[block.PageIndex] &&
                block.EndPageVersion == versions[block.EndPageIndex] &&
                (!block.HasExtraPages || (block.ExtraPage0Version == versions[block.ExtraPage0] && block.ExtraPage1Version == versions[block.ExtraPage1])))
            {
                block.CodeEpoch = cache.codeEpoch;
            }
            else
            {
                block = compiler.Compile(pc, pages);
                cache.Put(block);
            }
        }

        while (true)
        {
            if (context.TStates + block.MaxCycles >= tStatesLimit)
                break;

            var next = block.Runner(context, block);
            if (context.StopBurst || context.InstructionsRan >= maxInstructions || context.TStates >= tStatesLimit)
                break;

            if (next is not null)
            {
                if (next.CodeEpoch == cache.codeEpoch)
                {
                    block = next;
                    continue;
                }
                if (next.PageVersion == versions[next.PageIndex] &&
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
            var resolved = blocks[targetPc];
            if (resolved is null)
            {
                resolved = compiler.Compile(targetPc, pages);
                cache.Put(resolved);
            }
            else if (resolved.CodeEpoch != cache.codeEpoch)
            {
                if (resolved.PageVersion == versions[resolved.PageIndex] &&
                    resolved.EndPageVersion == versions[resolved.EndPageIndex] &&
                    (!resolved.HasExtraPages || (resolved.ExtraPage0Version == versions[resolved.ExtraPage0] && resolved.ExtraPage1Version == versions[resolved.ExtraPage1])))
                {
                    resolved.CodeEpoch = cache.codeEpoch;
                }
                else
                {
                    resolved = compiler.Compile(targetPc, pages);
                    cache.Put(resolved);
                }
            }

            if (!block.IsDynamicPc && targetPc == block.FallthroughPC && block.NextBlock is null)
                block.NextBlock = resolved;
            else if (block.HasBranchTarget && targetPc == block.BranchTargetPC && block.BranchBlock is null)
                block.BranchBlock = resolved;

            block = resolved;
        }

        var total = context.InstructionsRan;
        context.SaveTo(cpu);
        return total;
    }
}
