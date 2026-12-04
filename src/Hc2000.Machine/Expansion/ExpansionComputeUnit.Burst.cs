using System.Runtime.CompilerServices;
using Hc2000.Z80;

namespace Hc2000.Machine.Expansion;

/// <summary>
/// Compute-unit bursts (hc2000-fast-emulation, doc design; hc2000-3d-real-time): a Running unit at an instruction
/// boundary runs whole instructions on the plain core over its own pages, unscheduled, and stops before the first
/// instruction that would touch a port other than its own (math, windows, cycles, and held inbox data) or HALT, or
/// that could end at or after the horizon.
/// </summary>
public sealed partial class ExpansionComputeUnit
{
    private struct BurstCheckpoint
    {
        public Z80.Z80.StepCheckpoint Start;
        public long LastMasterTick, ClockRemainder, CommittedTStates, EndTick;
        public ushort MathLow, MathHigh;
        public byte MathStatus;
        public ushort Win0, Win1, Win2, Win3;
        public bool Windowed;
        public long CycleBase;
        public uint CycleLatch;
        public int InboxCursor;
    }

    private BurstCheckpoint savedBurst;
    private bool hasPreparing, hasOpenBurst;

    /// <summary>The tick of the last effect committed in the machine's own order: before an open burst, the tick the
    /// unit had when it began; otherwise <see cref="LastMasterTick"/>. A controller operation that leaves the unit's
    /// execution alone (QUERY, MAIL SEND, MAIL ACK) checks against this one.</summary>
    internal long OrderedLastMasterTick => hasOpenBurst ? savedBurst.LastMasterTick : LastMasterTick;

    /// <summary>The tick of an open burst's last effect, or null.</summary>
    internal long? BurstEndTick => hasOpenBurst ? savedBurst.EndTick : null;

    /// <summary>The burst is past: the machine's order has reached its end, nothing can roll it back any more.</summary>
    internal void CloseBurst()
    {
        hasOpenBurst = false;
        hasPreparing = false;
        burstSignal = null;
    }

    internal bool CanBurst => Lifecycle == ExpansionLifecycle.Running && !hasOpenBurst &&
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

    /// <summary>Instructions between two published progress ticks of a running burst.</summary>
    private const int ProgressChunk = 4096;
    private long burstBound;
    private ManualResetEventSlim? burstSignal;
    /// <summary>A tick the unit's next bus effect cannot come before while its burst runs on another thread: its due when
    /// the burst began, then the tick of the last instruction a stretch finished (TickAt only grows).</summary>
    internal long BurstBound => Volatile.Read(ref burstBound);
    /// <summary>Owner thread, after PrepareBurst and before the burst runs elsewhere: its due and wakeup signal.</summary>
    internal void SeedBurstBound(long dueTick, ManualResetEventSlim? signal = null)
    {
        burstSignal = signal;
        Volatile.Write(ref burstBound, dueTick);
    }
    private long preparedTStates;
    private int preparedCount;

    /// <summary>Owner thread: the start of a burst (the core back at its instruction boundary, its state kept in-place
    /// without heap allocation for a rollback, the direct page path opened). False when the unit cannot burst now.</summary>
    internal bool PrepareBurst()
    {
        if (!CanBurst) return false;
        if (core.FrontierUnstarted) core.DiscardUnstartedFrontier();
        savedBurst = new BurstCheckpoint
        {
            Start = core.Checkpoint(),
            LastMasterTick = LastMasterTick,
            ClockRemainder = clockRemainder,
            CommittedTStates = CommittedTStates,
            MathLow = mathLow, MathHigh = mathHigh, MathStatus = mathStatus,
            Win0 = windows[0], Win1 = windows[1], Win2 = windows[2], Win3 = windows[3], Windowed = windowed,
            CycleBase = cycleBase, CycleLatch = cycleLatch,
            InboxCursor = Mailbox.InboxCursor,
        };
        hasPreparing = true;
        burstHoldsInbox = Mailbox.HasInbox;
        preparedTStates = core.TStates;
        preparedCount = 0;
        burstBound = 0;
        burstSignal = null;
        bus.Begin(memory, this, logUndo: true);
        if (windowed) WindowBases(bus.Bases, bus.Writable);   // the level store's pages, read-only (ExpansionComputeUnit.Store)
        core.AttachPages(bus.Pages);   // the core reads and writes the pages directly, first writes logged for a rollback
        return true;
    }

    private const ushort InboxStatusPort = 0x74fd;

    private readonly struct UnitSlicePorts(ExpansionComputeUnit unit) : IPagedPortHandler
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool CanAccess(ushort port, bool write) =>
            IsUnitPort(port) ||
            (port == InboxDataPort && (write || unit.burstHoldsInbox)) ||
            (port == InboxStatusPort && !write);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public byte Read(ushort port) => unit.ReadLocal(port);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Write(ushort port, byte value)
        {
            if (IsMathPort(port)) unit.WriteMath(port, value);
            else if (IsWindowPort(port)) { unit.WriteWindow(port, value); unit.BurstWindowBases(); }
            else if (IsCyclePort(port)) unit.WriteCycles(port);
            else unit.Mailbox.WriteLocalByte(value);
        }
    }

    private IPagedPortHandler? boxedSlicePorts;

    /// <summary>Owner thread: opens a fixed-slice run over this unit's own lease pages without undo logging.</summary>
    internal bool PrepareSlice()
    {
        if (!CanBurst) return false;
        if (core.FrontierUnstarted) core.DiscardUnstartedFrontier();
        hasPreparing = true;
        burstHoldsInbox = Mailbox.HasInbox;
        preparedTStates = core.TStates;
        preparedCount = 0;
        burstBound = 0;
        burstSignal = null;
        bus.Begin(memory, this, logUndo: false);
        if (windowed) WindowBases(bus.Bases, bus.Writable);
        core.AttachPages(bus.Pages);
        return true;
    }

    /// <summary>Owner thread: opens a fixed-slice run for a driver unit whose four managed slots all resolve to
    /// private non-lent arena pages.</summary>
    internal bool PrepareMappedSlice(byte[] ram, ReadOnlySpan<int> bases, ReadOnlySpan<bool> writable)
    {
        if (!CanBurst) return false;
        if (core.FrontierUnstarted) core.DiscardUnstartedFrontier();
        for (var slot = 0; slot < 4; slot++)
        {
            if (bus.Bases[slot] != bases[slot])
                core.InvalidateTurboSlot(slot);
        }
        hasPreparing = true;
        burstHoldsInbox = Mailbox.HasInbox;
        preparedTStates = core.TStates;
        preparedCount = 0;
        burstBound = 0;
        burstSignal = null;
        bus.BeginDirect(ram, bases, writable, this, logUndo: false);
        core.AttachPages(bus.Pages);
        return true;
    }

    /// <summary>Worker thread: executes instructions within the fixed slice up to <paramref name="horizonTick"/>.</summary>
    internal void ExecuteSlice(long horizonTick, int maxInstructions, bool turboCore = true)
    {
        if (!hasPreparing) throw new InvalidOperationException("Prepare the slice first.");
        // Both RunTurbo and RunPaged check TStates + maxCycles >= limit before executing, so using exactLimit
        // guarantees core.TStates < exactLimit and therefore LastMasterTick < horizonTick (never past phase1Horizon
        // where a subsequent Main controller submit at scheduler.Now <= phase1Horizon would see tick < LastMasterTick).
        var exactLimit = FirstTStatesReaching(horizonTick);
        var ports = new UnitSlicePorts(this);
        var useTurbo = turboCore && (clockTarget is MainCpuSpeed.MHz140 or MainCpuSpeed.MHz280 or MainCpuSpeed.Max);
        if (useTurbo)
        {
            var ran = core.RunTurbo(exactLimit, maxInstructions, boxedSlicePorts ??= ports);
            if (ran < maxInstructions && core.TStates + 24 < exactLimit)
                ran += core.RunPaged(exactLimit, maxInstructions - ran, ports);
            preparedCount = ran;
        }
        else
        {
            preparedCount = core.RunPaged(exactLimit, maxInstructions, ports);
        }
    }

    /// <summary>Worker thread (Max clock mode): runs unrestrained instructions up to <paramref name="maxInstructions"/>
    /// with no T-state limit, no burst bounds, and no undo logging.</summary>
    internal int ExecuteUnrestrained(int maxInstructions, bool turboCore = true)
    {
        if (!hasPreparing) throw new InvalidOperationException("Prepare the slice first.");
        var ports = new UnitSlicePorts(this);
        var ran = turboCore
            ? core.RunTurbo(long.MaxValue / 4, maxInstructions, boxedSlicePorts ??= ports)
            : core.RunPaged(long.MaxValue / 4, maxInstructions, ports);
        preparedCount = ran;
        return ran;
    }

    /// <summary>Owner/gate (Max clock mode): commits an unrestrained run and anchors the unit's tick to real time.</summary>
    internal int FinishUnrestrained(long nowTick)
    {
        if (!hasPreparing) throw new InvalidOperationException("Prepare the slice first.");
        hasPreparing = false;
        burstSignal = null;
        core.AttachPages(null);
        bus.End();
        if (preparedCount > 0)
            CommittedTStates = checked(CommittedTStates + (core.TStates - preparedTStates));
        cpuAnchor = core.TStates;
        masterAnchor = Math.Max(LastMasterTick, nowTick);
        LastMasterTick = masterAnchor;
        clockRemainder = 0;
        return preparedCount;
    }

    /// <summary>Owner thread: commits a fixed-slice run without opening a rollback burst.</summary>
    internal int FinishSlice()
    {
        if (!hasPreparing) throw new InvalidOperationException("Prepare the slice first.");
        hasPreparing = false;
        burstSignal = null;
        core.AttachPages(null);
        bus.End();
        if (preparedCount == 0) return 0;
        CommittedTStates = checked(CommittedTStates + (core.TStates - preparedTStates));
        clockRemainder = checked((core.TStates - cpuAnchor) * clockNumerator) % clockDenominator;
        LastMasterTick = TickAt(core.TStates);
        return preparedCount;
    }

    /// <summary>Aligns a runnable unit that stopped early in a slice to <paramref name="sliceTick"/> so its next
    /// frontier stays strictly future after slice-end delivery without altering committed T-states or epochs.</summary>
    internal void AlignToSlice(long sliceTick)
    {
        if (sliceTick < LastMasterTick) return;
        if (core.FrontierUnstarted) core.DiscardUnstartedFrontier();
        cpuAnchor = core.TStates;
        masterAnchor = sliceTick;
        LastMasterTick = sliceTick;
        clockRemainder = 0;
    }

    /// <summary>Skips identical HALT cycles of a halted unit up to strictly before <paramref name="horizonTick"/>.</summary>
    internal bool SkipHaltCyclesUpTo(long horizonTick)
    {
        if (Lifecycle != ExpansionLifecycle.Halted || hasOpenBurst || requestedMailboxEffect != ExpansionMailboxEffect.None) return false;
        if (!(core.AtInstructionBoundary || core.FrontierUnstarted)) return false;
        var limit = FirstTStatesReaching(horizonTick);
        var cycles = (limit - 1 - core.TStates) / 4;
        if (cycles <= 0) return false;
        if (core.FrontierUnstarted) core.DiscardUnstartedFrontier();
        var before = core.TStates;
        core.SkipHaltCycles(cycles);
        CommittedTStates = checked(CommittedTStates + (core.TStates - before));
        clockRemainder = checked((core.TStates - cpuAnchor) * clockNumerator) % clockDenominator;
        LastMasterTick = TickAt(core.TStates);
        return true;
    }

    private readonly struct UnitBurstPorts(ExpansionComputeUnit unit) : IPagedPortHandler
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool CanAccess(ushort port, bool write) =>
            IsUnitPort(port) || (!write && unit.burstHoldsInbox && port == InboxDataPort);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public byte Read(ushort port) => unit.ReadLocal(port);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Write(ushort port, byte value)
        {
            if (IsMathPort(port)) unit.WriteMath(port, value);
            else if (IsWindowPort(port)) { unit.WriteWindow(port, value); unit.BurstWindowBases(); }
            else unit.WriteCycles(port);
        }
    }

    private IPagedPortHandler? boxedTurboPorts;

    /// <summary>Any thread: the burst's instructions. It touches only this unit's core, bus, undo log and pages, so
    /// units' bursts may run side by side on host threads.</summary>
    internal void ExecuteBurst(long horizonTick, int maxInstructions, bool turboCore = true)
    {
        if (!hasPreparing) throw new InvalidOperationException("Prepare the burst first.");
        var limit = FirstTStatesReaching(horizonTick);
        var ports = new UnitBurstPorts(this);
        var count = 0;
        var signal = burstSignal;
        var useTurbo = turboCore && (clockTarget is MainCpuSpeed.MHz140 or MainCpuSpeed.MHz280 or MainCpuSpeed.Max);
        var turboPorts = useTurbo ? (boxedTurboPorts ??= ports) : null;
        var progressChunk = useTurbo ? ProgressChunk * 4 : ProgressChunk;
        while (count < maxInstructions)
        {
            var chunk = Math.Min(progressChunk, maxInstructions - count);
            var ran = useTurbo
                ? core.RunTurbo(limit, chunk, turboPorts!)
                : core.RunPaged(limit, chunk, ports);
            count += ran;
            if (ran < chunk) break;
            var nextBound = TickAt(core.TStates);
            if (nextBound > Volatile.Read(ref burstBound))
            {
                Volatile.Write(ref burstBound, nextBound);
                if (signal is not null && !signal.IsSet) signal.Set();
            }
        }
        preparedCount = count;
    }

    /// <summary>Owner thread: closes the page path and, when the burst ran, leaves the bookkeeping CommitFrontier would
    /// have left and keeps the burst open for a rollback. Returns the instructions it ran.</summary>
    internal int FinishBurst()
    {
        if (!hasPreparing) throw new InvalidOperationException("Prepare the burst first.");
        hasPreparing = false;
        burstSignal = null;
        core.AttachPages(null);
        bus.End();
        if (preparedCount == 0) return 0;
        CommittedTStates = checked(CommittedTStates + (core.TStates - preparedTStates));
        clockRemainder = checked((core.TStates - cpuAnchor) * clockNumerator) % clockDenominator;
        LastMasterTick = TickAt(core.TStates);
        savedBurst.EndTick = LastMasterTick;
        hasOpenBurst = true;
        return preparedCount;
    }

    /// <summary>Puts the unit back where its open burst began: memory (the undo log, newest first), core and
    /// bookkeeping. The driver then replays it on the frontier path.</summary>
    internal void RollbackBurst()
    {
        if (!hasOpenBurst) return;
        // Each address the burst wrote, once, with the byte it held before (the log lives until the next burst opens).
        foreach (var entry in bus.Pages.Undo)
        {
            var addr = (ushort)(entry >> 8);
            memory.Write(addr, (byte)entry);
            core.InvalidateTurboPage(addr);
        }
        core.Rollback(savedBurst.Start);
        LastMasterTick = savedBurst.LastMasterTick;
        clockRemainder = savedBurst.ClockRemainder;
        CommittedTStates = savedBurst.CommittedTStates;
        mathLow = savedBurst.MathLow; mathHigh = savedBurst.MathHigh; mathStatus = savedBurst.MathStatus;
        if (windows[0] != savedBurst.Win0) core.InvalidateTurboSlot(0);
        if (windows[1] != savedBurst.Win1) core.InvalidateTurboSlot(1);
        if (windows[2] != savedBurst.Win2) core.InvalidateTurboSlot(2);
        if (windows[3] != savedBurst.Win3) core.InvalidateTurboSlot(3);
        windows[0] = savedBurst.Win0; windows[1] = savedBurst.Win1; windows[2] = savedBurst.Win2; windows[3] = savedBurst.Win3;
        windowed = savedBurst.Windowed;
        cycleBase = savedBurst.CycleBase; cycleLatch = savedBurst.CycleLatch;
        Mailbox.InboxCursor = savedBurst.InboxCursor;
        hasOpenBurst = false;
    }

    /// <summary>The unit's inbox data port: a read takes the next byte of the frame it holds.</summary>
    internal const ushort InboxDataPort = 0x75fd;
    private bool burstHoldsInbox;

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
        public void Begin(ExpansionMemoryLease memory, ExpansionComputeUnit owner, bool logUndo = true)
        {
            var (ram, bases) = memory.Direct();
            Pages.Ram = ram;
            bases.CopyTo(Pages.Bases, 0);
            bases.CopyTo(OwnBases, 0);
            Pages.Writable.AsSpan().Fill(true);
            Pages.LogUndo = logUndo;
            Pages.Clear();
            unit = owner; open = true;
        }
        public void BeginDirect(byte[] ram, ReadOnlySpan<int> bases, ReadOnlySpan<bool> writable, ExpansionComputeUnit owner, bool logUndo = false)
        {
            Pages.Ram = ram;
            bases.CopyTo(Pages.Bases);
            bases.CopyTo(OwnBases);
            writable.CopyTo(Pages.Writable);
            Pages.LogUndo = logUndo;
            Pages.Clear();
            unit = owner; open = true;
        }
        public void End() { open = false; unit = null; Pages.LogUndo = true; }
        public byte Read(ushort addr) => open ? Pages.Read(addr) : throw Forbidden();
        public void Write(ushort addr, byte value)
        {
            if (!open) throw Forbidden();
            Pages.Write(addr, value);
        }
        // Fallback for DD/FD-prefixed ED port instructions inside ExecutePrefix
        public byte In(ushort port) => open && unit is not null &&
            (IsUnitPort(port) || (port == InboxDataPort && unit.burstHoldsInbox) || (!Pages.LogUndo && port == InboxStatusPort))
            ? unit.ReadLocal(port) : throw Forbidden();
        public void Out(ushort port, byte value)
        {
            if (!open || unit is null || !(IsUnitPort(port) || (!Pages.LogUndo && port == InboxDataPort))) throw Forbidden();
            unit.WriteLocal(port, value);
            if (IsWindowPort(port)) unit.BurstWindowBases();
        }
        public void Contend(ushort addr, int tstates) { if (!open) throw Forbidden(); }
        public byte IntVector() => throw Forbidden();
        private static InvalidOperationException Forbidden() => new("Compute effects belong to the machine owner.");
    }
}
