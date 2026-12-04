namespace Hc2000.Z80;

public sealed partial class Z80
{
    private Turbo.TurboEngine? turboEngine;

    public Turbo.TurboEngine TurboEngine => turboEngine ??= new Turbo.TurboEngine();

    /// <summary>
    /// Runs instructions using the high-throughput turbo core over attached pages.
    /// Used by side compute units at 140 and 280 MHz.
    /// </summary>
    public int RunTurbo<TPort>(long tStatesLimit, int maxInstructions, TPort ownPort)
        where TPort : struct, IPagedPortHandler
    {
        var pages = pagedMemory ?? throw new InvalidOperationException("Attach the pages first.");
        return TurboEngine.RunTurbo(this, pages, tStatesLimit, maxInstructions, ownPort);
    }

    public int RunTurbo(long tStatesLimit, int maxInstructions, IPagedPortHandler ownPort)
    {
        var pages = pagedMemory ?? throw new InvalidOperationException("Attach the pages first.");
        return TurboEngine.RunTurbo(this, pages, tStatesLimit, maxInstructions, ownPort);
    }

    public void InvalidateTurboPage(ushort address) => turboEngine?.Cache.InvalidatePage(address);

    public void InvalidateTurboSlot(int slot)
    {
        var cache = turboEngine?.Cache;
        if (cache is null) return;
        var start = (slot & 3) << 14;
        for (var addr = start; addr < start + 0x4000; addr += 256)
            cache.InvalidatePage((ushort)addr);
    }

    public void ClearTurboCache() => turboEngine?.Cache.Clear();
}
