using Hc2000.Z80;
using Hc2000.Z80.Frontier;

namespace Hc2000.Machine.Expansion;

/// <summary>
/// Compute-unit bursts (hc2000-fast-emulation, doc design): a Running unit at an instruction boundary runs whole
/// instructions on the plain core over its own pages, unscheduled, and stops before the first instruction that would
/// touch a port other than its own (the math port and the window ports, which only the unit sees, run in the burst:
/// hc2000-3d-engine, doc frame-rate) or HALT, or that could end at or after the horizon. Its intermediate effects are private (the driver
/// lets only a unit with no lent or exchanged page burst), so the frontier model's result is unchanged; the one way
/// the outside reaches into a burst, a controller operation on the unit at a time the burst has run past, rolls the
/// burst back (<see cref="RollbackBurst"/>) for the driver to replay on the frontier path.
/// </summary>
public sealed partial class ExpansionComputeUnit
{

    private sealed class OpenBurst
    {
        public required FrontierState Start;
        public required long LastMasterTick, ClockRemainder, CommittedTStates;
        /// <summary>The unit's own ports' state when the burst began (its math registers, its windows).</summary>
        public required ExpansionMathState? Math;
        public required ExpansionWindowState? Windows;
        public required ExpansionCycleState? Cycles;
        public long EndTick;
    }

    private OpenBurst? openBurst;

    /// <summary>The tick of the last effect committed in the machine's own order: before an open burst, the tick the
    /// unit had when it began; otherwise <see cref="LastMasterTick"/>. A controller operation that leaves the unit's
    /// execution alone (QUERY, MAIL SEND, MAIL ACK) checks against this one.</summary>
    internal long OrderedLastMasterTick => openBurst?.LastMasterTick ?? LastMasterTick;

    /// <summary>The tick of an open burst's last effect, or null.</summary>
    internal long? BurstEndTick => openBurst?.EndTick;

    /// <summary>The burst is past: the machine's order has reached its end, nothing can roll it back any more.</summary>
    internal void CloseBurst() => openBurst = null;

    internal bool CanBurst => Lifecycle == ExpansionLifecycle.Running && openBurst is null &&
        requestedMailboxEffect == ExpansionMailboxEffect.None && (core.AtInstructionBoundary || core.FrontierUnstarted);

    private long TickAt(long tStates) =>
        checked(masterAnchor + (checked((tStates - cpuAnchor) * clockNumerator) + clockDenominator - 1) / clockDenominator);

    /// <summary>The smallest T-state count whose <see cref="TickAt"/> reaches <paramref name="tick"/>: solved from the
    /// clock's rate, then checked against TickAt itself. Far horizons (past any burst) answer long.MaxValue / 4.</summary>
    private long FirstTStatesReaching(long tick)
    {
        // ceil(x * num / den) >= k  <=>  x * num > (k - 1) * den  <=>  x >= floor((k - 1) * den / num) + 1
        var k = (Int128)tick - masterAnchor;
        var m = (k - 1) * clockDenominator;
        var x = (m >= 0 ? m / clockNumerator : -((-m + clockNumerator - 1) / clockNumerator)) + 1;
        var t = x + cpuAnchor;
        const long Far = long.MaxValue / 4;
        if (t >= Far) return Far;
        var at = (long)t;
        while (TickAt(at - 1) >= tick) at--;
        while (TickAt(at) < tick) at++;
        return at;
    }

    /// <summary>Runs a burst whose every instruction ends before <paramref name="horizonTick"/>; returns the
    /// instructions it ran (0: nothing changed). The bookkeeping after it is what CommitFrontier would have left.</summary>
    internal int RunBurst(long horizonTick, int maxInstructions)
    {
        if (!PrepareBurst()) return 0;
        ExecuteBurst(horizonTick, maxInstructions);
        return FinishBurst();
    }

    private OpenBurst? preparing;
    private long preparedTStates;
    private int preparedCount;

    /// <summary>Owner thread: the start of a burst (the core back at its instruction boundary, its state kept for a
    /// rollback, the direct page path opened). False when the unit cannot burst now.</summary>
    internal bool PrepareBurst()
    {
        if (!CanBurst) return false;
        if (core.FrontierUnstarted) core.DiscardUnstartedFrontier();
        preparing = new OpenBurst
        {
            Start = core.CaptureFrontier(), LastMasterTick = LastMasterTick, ClockRemainder = clockRemainder, CommittedTStates = CommittedTStates,
            Math = CaptureMath(), Windows = CaptureWindows(), Cycles = CaptureCycles(),
        };
        preparedTStates = core.TStates;
        preparedCount = 0;
        bus.Begin(memory, this);
        if (windowed) WindowBases(bus.Bases, bus.Writable);   // the level store's pages, read-only (ExpansionComputeUnit.Store)
        core.AttachPages(bus.Pages);   // the core reads and writes the pages directly, first writes logged for a rollback
        return true;
    }

    /// <summary>Any thread: the burst's instructions. It touches only this unit's core, bus, undo log and pages, so
    /// units' bursts may run side by side on host threads.</summary>
    internal void ExecuteBurst(long horizonTick, int maxInstructions)
    {
        _ = preparing ?? throw new InvalidOperationException("Prepare the burst first.");
        // An instruction may run when it ends before the horizon whatever it is: TickAt(T + its longest) < horizon, that
        // is T + its longest < the first T-state count whose tick reaches the horizon (TickAt only grows with T).
        // The core runs them over the attached pages itself (Z80.RunPaged): it stops before a port access but the unit's
        // own (IN r,(C) / OUT (C),r on OwnPort), HALT, or an instruction that could reach the horizon.
        preparedCount = core.RunPaged(FirstTStatesReaching(horizonTick), maxInstructions, OwnPort);
    }

    /// <summary>Owner thread: closes the page path and, when the burst ran, leaves the bookkeeping CommitFrontier would
    /// have left and keeps the burst open for a rollback. Returns the instructions it ran.</summary>
    internal int FinishBurst()
    {
        var burst = preparing ?? throw new InvalidOperationException("Prepare the burst first.");
        preparing = null;
        core.AttachPages(null);
        bus.End();
        if (preparedCount == 0) return 0;
        CommittedTStates = checked(CommittedTStates + (core.TStates - preparedTStates));
        clockRemainder = checked((core.TStates - cpuAnchor) * clockNumerator) % clockDenominator;
        LastMasterTick = TickAt(core.TStates);
        burst.EndTick = LastMasterTick;
        openBurst = burst;
        return preparedCount;
    }

    /// <summary>Puts the unit back where its open burst began: memory (the undo log, newest first), core and
    /// bookkeeping. The driver then replays it on the frontier path.</summary>
    internal void RollbackBurst()
    {
        if (openBurst is not { } burst) return;
        // Each address the burst wrote, once, with the byte it held before (the log lives until the next burst opens).
        foreach (var entry in bus.Pages.Undo) memory.Write((ushort)(entry >> 8), (byte)entry);
        core.RestoreFrontier(burst.Start);
        LastMasterTick = burst.LastMasterTick; clockRemainder = burst.ClockRemainder; CommittedTStates = burst.CommittedTStates;
        AdoptMath(burst.Math);
        AdoptWindows(burst.Windows);
        AdoptCycles(burst.Cycles);
        openBurst = null;
    }

    private static readonly Func<ushort, bool> OwnPort = IsUnitPort;

    /// <summary>A unit has no contended cycles (<see cref="IUncontendedBus"/>: the core skips Contend); during a burst
    /// its memory is <see cref="Pages"/>, which the core reads and writes directly (Z80.AttachPages).</summary>
    private sealed class UnitBus : IUncontendedBus
    {
        private bool open;
        private ExpansionComputeUnit? unit;
        /// <summary>The burst's view of the unit's memory: the four slots' bases and the log of first writes.</summary>
        public readonly PagedMemory Pages = new();
        /// <summary>Each slot's physical base and whether it takes writes (a slot showing a level-store page does not).</summary>
        public int[] Bases => Pages.Bases;
        public bool[] Writable => Pages.Writable;
        /// <summary>The unit's own pages' bases, for a slot whose window goes back to its own page in the burst.</summary>
        public readonly int[] OwnBases = new int[4];
        public bool Open => open;
        public void Begin(ExpansionMemoryLease memory, ExpansionComputeUnit owner)
        {
            var (ram, bases) = memory.Direct();
            Pages.Ram = ram;
            bases.CopyTo(Pages.Bases, 0);
            bases.CopyTo(OwnBases, 0);
            Pages.Writable.AsSpan().Fill(true);
            Pages.Clear();
            unit = owner; open = true;
        }
        public void End() { open = false; unit = null; }
        public byte Read(ushort addr) => open ? Pages.Read(addr) : throw Forbidden();
        public void Write(ushort addr, byte value)
        {
            if (!open) throw Forbidden();
            Pages.Write(addr, value);
        }
        // the unit's own ports (Z80.RunPaged lets no other port into a burst)
        public byte In(ushort port) => open && unit is not null && IsUnitPort(port) ? unit.ReadLocal(port) : throw Forbidden();
        public void Out(ushort port, byte value)
        {
            if (!open || unit is null || !IsUnitPort(port)) throw Forbidden();
            unit.WriteLocal(port, value);
            if (IsWindowPort(port)) unit.BurstWindowBases();
        }
        public void Contend(ushort addr, int tstates) { if (!open) throw Forbidden(); }
        public byte IntVector() => throw Forbidden();
        private static InvalidOperationException Forbidden() => new("Compute effects belong to the machine owner.");
    }
}
