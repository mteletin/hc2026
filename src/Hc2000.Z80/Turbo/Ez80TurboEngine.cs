namespace Hc2000.Z80.Turbo;

/// <summary>
/// Execution engine for the eZ80 turbo JIT core. Translates and chains 24-bit ADL and 16-bit Z80 blocks
/// keyed on (24-bit PC, ADL), delegating mixed-mode transitions, HALT/SLP, and rare/I/O instructions to exact single-step helpers.
/// </summary>
public sealed class Ez80TurboEngine
{
    private readonly Ez80TurboBlockCache cache = new();
    private readonly Ez80TurboCompiler compiler;
    private readonly Ez80TurboContext context = new();

    public Ez80TurboBlockCache Cache => cache;

    public Ez80TurboEngine(TurboBlockCache bank0Cache)
    {
        bank0Cache.Ez80Cache = cache;
        compiler = new Ez80TurboCompiler(cache);
    }

    public int RunTurbo(Z80 cpu, PagedMemory pages, long tStatesLimit, int maxInstructions, IPagedPortHandler ownPort)
    {
        var ez = cpu.Ez80!;
        if (cpu.Halted || ez.Sleeping || cpu.NmiPendingState || cpu.IntLine)
            return 0;

        pages.Cache = cpu.TurboEngine.Cache;
        context.LoadFrom(cpu, pages, ownPort, cache, tStatesLimit, maxInstructions);

        var prevPages = cpu.AttachedPages;
        if (!ReferenceEquals(prevPages, pages))
            cpu.AttachPagesInternal(pages);

        try
        {
            while (context.InstructionsRan < maxInstructions && !context.StopBurst)
            {
                if (context.EiDelay > 0)
                {
                    if (!StepFallback()) break;
                    continue;
                }

                var pc24 = context.FetchPc24();
                var adl = context.Adl;
                var block = cache.Get(pc24, adl);
                if (block is null)
                {
                    block = compiler.TryCompile(pc24, adl, context);
                    if (block is null)
                    {
                        if (!StepFallback()) break;
                        continue;
                    }
                    cache.Put(block);
                }

                while (true)
                {
                    if (context.TStates + block.MaxCycles >= tStatesLimit)
                    {
                        // Drain remaining small instruction budget via single-step if within 16-T-state horizon.
                        while (context.InstructionsRan < maxInstructions && context.TStates + 16 < tStatesLimit && !context.StopBurst)
                        {
                            if (!StepFallback()) goto done;
                        }
                        goto done;
                    }

                    var next = block.Runner(context, block);
                    if (context.StopBurst || context.InstructionsRan >= maxInstructions || context.TStates >= tStatesLimit)
                        goto done;

                    if (context.EiDelay > 0)
                        break; // Handle EI delay boundary cleanly at outer loop.

                    if (next is not null)
                    {
                        if (cache.IsBlockValid(next))
                        {
                            block = next;
                            continue;
                        }
                        if (ReferenceEquals(block.NextBlock, next)) block.NextBlock = null;
                        else if (ReferenceEquals(block.BranchBlock, next)) block.BranchBlock = null;
                    }

                    var targetPc24 = context.FetchPc24();
                    var targetAdl = context.Adl;
                    var resolved = cache.Get(targetPc24, targetAdl);
                    if (resolved is null)
                    {
                        resolved = compiler.TryCompile(targetPc24, targetAdl, context);
                        if (resolved is null)
                            break; // Let outer loop single-step fallback instruction.
                        cache.Put(resolved);
                    }

                    if (!block.IsDynamicPc && targetPc24 == block.FallthroughPc24 && targetAdl == block.FallthroughAdl && block.NextBlock is null)
                        block.NextBlock = resolved;
                    else if (block.HasBranchTarget && targetPc24 == block.BranchTargetPc24 && targetAdl == block.BranchTargetAdl && block.BranchBlock is null)
                        block.BranchBlock = resolved;

                    block = resolved;
                }
            }

        done:
            var total = context.InstructionsRan;
            context.SaveTo(cpu);
            return total;
        }
        finally
        {
            if (!ReferenceEquals(prevPages, pages))
                cpu.AttachPagesInternal(prevPages);
        }
    }

    private bool StepFallback()
    {
        if (context.TStates + 16 >= context.TStatesLimit)
        {
            context.StopBurst = true;
            return false;
        }
        context.SaveTo(context.Cpu);
        if (!context.Cpu.StepEz80ForTurbo(context.Ports))
        {
            context.StopBurst = true;
            return false;
        }
        context.ReloadRegsFrom(context.Cpu);
        context.InstructionsRan++;
        if (context.Halted || context.Sleeping)
        {
            context.StopBurst = true;
            return false;
        }
        return true;
    }
}
