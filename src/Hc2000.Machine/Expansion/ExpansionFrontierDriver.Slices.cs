using System.Runtime.ExceptionServices;
using Hc2000.Machine.Io;
using Hc2000.Machine.Timing;
using Hc2000.Z80.Frontier;

namespace Hc2000.Machine.Expansion;

/// <summary>
/// Deterministic fixed-slice parallel execution at 140 MHz and 280 MHz.
/// Each frame (355,680 master ticks) is divided into fixed slices of <see cref="SliceTicks"/> (8,892 ticks = 1/40 frame,
/// ~0.502 ms), clamped at non-CPU device events (50 Hz INT edges, X2/DMA completions, frame publish).
/// Phase 1 executes Main (0), isolated compute units (1..16), and isolated driver units (17..24) concurrently on host
/// worker threads while the emulation owner thread sleeps on the slice barrier.
/// Phase 2 commits worker progress and delivers pending cross-CPU / boundary effects on the owner thread in strict fixed
/// order (0, then 1..16, then 17..24), guaranteeing bit-for-bit identical machine state across runs and thread counts.
/// </summary>
public sealed partial class ExpansionFrontierDriver
{
    /// <summary>Fixed slice duration in master ticks (355,680 / 40 = 8,892 ticks, ~0.502 ms).</summary>
    public const long SliceTicks = FrameTiming.FrameTicks / 40;
    private const int SliceWorkerIdleTimeoutMs = 500;
    private const long DeliveryMarginTicks = 4;
    private const long MinParallelSliceTicks = 24;
    private const int MaxUnitBoundaryInstructions = 8;
    private const int MaxInlineMainGapInstructions = 48;

    /// <summary>Runs fixed-slice parallel execution at 140 MHz and 280 MHz when true (default).
    /// Faithful speeds (3.5, 7, 14, 28 MHz) and the exact reference model are unaffected.</summary>
    public bool ParallelSlices { get; set; } = true;

    private int maxParallelThreads = Math.Max(1, Environment.ProcessorCount);

    /// <summary>Maximum host worker threads dispatched per parallel slice (default: host processor count).</summary>
    public int MaxParallelThreads
    {
        get => maxParallelThreads;
        set => maxParallelThreads = Math.Max(1, value);
    }

    /// <summary>Number of parallel slices dispatched since this driver was created (diagnostic/test proof).</summary>
    public long ParallelSliceCount { get; private set; }

    internal bool UseParallelSlices => ParallelSlices && Bursts && MainRelaxed && OnM1Fetch is null &&
        (Mmu is null || !Mmu.Faulted(ExpansionMmu.MainUnit));

    private enum SliceFrameOutcome { Completed, Suspended, Fallback }

    private readonly ManualResetEventSlim sliceStart0 = new(false, spinCount: 0);
    private readonly ManualResetEventSlim sliceStart1 = new(false, spinCount: 0);
    private readonly ManualResetEventSlim sliceDone = new(false, spinCount: 0);
    private readonly ManualResetEventSlim sliceFrameEnded = new(true, spinCount: 0);
    private readonly ManualResetEventSlim soloStart0 = new(false, spinCount: 0);
    private readonly ManualResetEventSlim soloStart1 = new(false, spinCount: 0);
    private readonly ManualResetEventSlim soloEnded = new(true, spinCount: 0);
    private readonly ushort[] sliceTaskIds = new ushort[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];
    private readonly ExpansionComputeUnit?[] sliceTaskUnits = new ExpansionComputeUnit?[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];
    private int slicePoolState; // 0 = idle, 1 = active dispatch, 2 = stopping
    private int sliceFrameWorkerCount;
    private int sliceFrameAliveWorkers;
    private int sliceGeneration;
    private int sliceParkedWorkers;
    private volatile bool sliceFrameStopping;
    private int soloPoolState; // 0 = idle, 1 = active dispatch, 2 = stopping
    private int soloAlive;
    private int soloGeneration;
    private int soloParked;
    private volatile bool soloStopping;
    private int sliceTaskCount;
    private int sliceNextTask;
    private int sliceRemainingWorkers;
    private long slicePhase1Horizon;
    private Exception? sliceError;

    private MainQuantumBus? sliceMainBus;
    private bool sliceMainGuarded;
    private bool sliceMainStopOnEi;
    private long sliceMainStopTStates;
    private int sliceMainInstructions;
    private bool sliceMainStoppedEarly;

    private readonly int[] driverBasesScratch = new int[ExpansionMmu.SlotCount];
    private readonly bool[] driverWritableScratch = new bool[ExpansionMmu.SlotCount];

    private SliceFrameOutcome TryRunFrameSlices(Func<bool> commonFrontier, long requested)
    {
        var frameStart = checked((requested - 1) * FrameTiming.FrameTicks);
        var frameEnd = checked(requested * FrameTiming.FrameTicks);

        var prevMainStoppedEarly = false;
        while (clock.CompletedFrames < requested)
        {
            if (!UseParallelSlices) { AlignAllAtCurrentTime(); return SliceFrameOutcome.Fallback; }
            if (!commonFrontier()) { AlignAllAtCurrentTime(); return SliceFrameOutcome.Suspended; }
            if (!UseParallelSlices) { AlignAllAtCurrentTime(); return SliceFrameOutcome.Fallback; }

            // Withdraw scheduled CPU frontiers so the scheduler holds only non-CPU device events.
            CancelAllCpus();

            // Dispatch any device events already due at or before LogicalNow.
            var dispatchedDue = false;
            while (scheduler.TryPeekNextTime(out var dueNow) && dueNow <= scheduler.LogicalNow)
            {
                scheduler.AdvanceTo(dueNow);
                dispatchedDue = true;
                if (clock.CompletedFrames >= requested)
                {
                    AlignAllAtFrameEnd();
                    return SliceFrameOutcome.Completed;
                }
            }
            if (dispatchedDue) continue;

            var sliceStart = scheduler.Now;
            var gridOffset = sliceStart >= frameStart ? (sliceStart - frameStart) / SliceTicks + 1 : 1;
            var sliceEnd = Math.Min(frameEnd, checked(frameStart + gridOffset * SliceTicks));
            if (sliceEnd <= sliceStart) sliceEnd = Math.Min(frameEnd, sliceStart + 1);
            // Clamp slices only at FrameClock INT edges and frame end — never shatter a 4,446-tick slice on
            // high-rate X3 audio sample events (~44 kHz), which all fire in exact scheduler order at sliceEnd.
            var intOn = checked(frameStart + clock.Timing.IntStartTick);
            var intOff = checked(intOn + clock.Timing.IntWidthTicks);
            var hasDeviceEventAtSliceEnd = sliceEnd == frameEnd;
            if (sliceStart < intOn && intOn <= sliceEnd)
            {
                sliceEnd = intOn;
                hasDeviceEventAtSliceEnd = true;
            }
            else if (sliceStart < intOff && intOff <= sliceEnd)
            {
                sliceEnd = intOff;
                hasDeviceEventAtSliceEnd = true;
            }
            if (X2?.Engine is { State: X2CommandState.Pending } x2 && x2.DueTick > sliceStart && x2.DueTick <= sliceEnd)
            {
                sliceEnd = x2.DueTick;
                hasDeviceEventAtSliceEnd = true;
            }
            if (X2 is not null && controller.Dma is { } dma &&
                dma.TryGetQueuedDueTick(X2.CardId, out var x2DmaDue) &&
                x2DmaDue > sliceStart && x2DmaDue <= sliceEnd)
            {
                sliceEnd = x2DmaDue;
                hasDeviceEventAtSliceEnd = true;
            }

            var sliceEndTime = LogicalTime.Tick(sliceEnd);

            // Very short intervals (e.g. right up against an interrupt edge or device event): step directly without worker wakeup.
            if (sliceEnd - sliceStart <= MinParallelSliceTicks)
            {
                var outcome = RunShortIntervalDirect(sliceEndTime, requested, commonFrontier);
                if (outcome != SliceFrameOutcome.Completed) return outcome;
                continue;
            }

            var phase1Horizon = hasDeviceEventAtSliceEnd ? sliceEnd - DeliveryMarginTicks : sliceEnd;
            var phase1HorizonTime = LogicalTime.Tick(phase1Horizon);

            // --- Phase 1: Prepare runnable CPUs (0, 1..16, 17..24) ---
            sliceTaskCount = 0;
            slicePhase1Horizon = phase1Horizon;
            sliceMainInstructions = 0;
            sliceMainStoppedEarly = false;
            var sliceMainRan = false;
            var runnableUnitCount = 0;
            var mainBudgetStopT = main.TStates;

            var mainFaulted = Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit);
            var intLineAsserted = main.IntLine || clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true;
            // When IFF1 is false and Main is not halted, an asserted INT line cannot be taken until EI or RETN.
            var mainIntOrNmi = main.NmiPendingState || (intLineAsserted && (main.R.IFF1 || main.Halted));

            if (!mainFaulted)
                mainBudgetStopT = Math.Max(main.TStates, mapper.LastBefore(phase1HorizonTime));

            var mainHaltedForSlice = false;
            if (!mainFaulted && !mainIntOrNmi && (main.AtInstructionBoundary || main.FrontierUnstarted))
            {
                if (main.Halted)
                {
                    // Defer skipping HALT until Phase 2 so if side units finish mid-slice and raise
                    // RowInterrupt, Main wakes at the exact unit completion tick instead of sliceEnd.
                    mainHaltedForSlice = true;
                }
                else
                {
                    var bus = quantumBus ??= new MainQuantumBus(this);
                    var guarded = bus.Begin();
                    if (main.TStates + LongestMainInstruction < mainBudgetStopT &&
                        MainNextVisible(bus, main.R.PC, allowLocalControl: true, stopOnEi: intLineAsserted) >= 0)
                    {
                        if (main.FrontierUnstarted) main.DiscardUnstartedFrontier();
                        sliceMainBus = bus;
                        sliceMainGuarded = guarded;
                        sliceMainStopOnEi = intLineAsserted;
                        sliceMainStopTStates = mainBudgetStopT;
                        sliceMainRan = true;
                        sliceTaskIds[sliceTaskCount] = 0;
                        sliceTaskUnits[sliceTaskCount] = null;
                        sliceTaskCount++;
                    }
                    else
                    {
                        bus.End();
                    }
                }
            }

            for (ushort id = 1; id <= UnitCount; id++)
            {
                var unit = controller.GetUnit(id);
                if (!unit.Runnable) continue;
                if (unit.Lifecycle == ExpansionLifecycle.Halted)
                {
                    // Defer skipping HALT until Phase 2 (at deliveryTick/sliceEnd) so halted driver units
                    // never push deliveryTick to phase1Horizon or force the multi-CPU path when Main is solo.
                    continue;
                }
                runnableUnitCount++;
                if (unit.NextMasterTick >= phase1Horizon || !unit.CanBurst || !controller.UnitIsolated(id))
                    continue;

                bool prepared;
                if (Mmu is not null && Mmu.IsMapHolder(id))
                    prepared = TryPrepareDriverSlice(id, unit);
                else
                    prepared = unit.PrepareSlice();

                if (prepared)
                {
                    sliceTaskIds[sliceTaskCount] = id;
                    sliceTaskUnits[sliceTaskCount] = unit;
                    sliceTaskCount++;
                }
            }

            // --- Phase 1: Parallel Execute on worker threads (owner blocks at 0% CPU) ---
            if (sliceTaskCount == 1)
            {
                // Run single-CPU slices inline when Main is in a tight port-I/O loop (prevMainStoppedEarly) or has a
                // tiny tail (< 1024 T-states) so port bursts do not hit a barrier; offload full pure-CPU solo slices
                // to a single worker without disturbing the multi-CPU worker pool.
                var runInline = sliceTaskIds[0] == 0 && (prevMainStoppedEarly || sliceMainStopTStates - main.TStates < 1024);
                if (runInline)
                {
                    ExecuteMainSlice(sliceMainBus!, sliceMainGuarded, sliceMainStopTStates);
                }
                else
                {
                    DispatchSoloSliceWorker();
                }
            }
            else if (sliceTaskCount > 1)
            {
                ParallelSliceCount++;
                DispatchSliceWorkers();
            }
            prevMainStoppedEarly = sliceMainRan && sliceMainStoppedEarly;

            // --- Phase 2: Commit Phase 1 progress in fixed order (0, 1..16, 17..24) ---
            if (sliceMainRan)
            {
                sliceMainBus!.End();
                if (sliceMainInstructions > 0) mapper.Map(main.TStates);
            }
            for (var i = 0; i < sliceTaskCount; i++)
            {
                if (sliceTaskUnits[i] is { } unit) unit.FinishSlice();
            }

            // --- Phase 2: Deterministic boundary delivery ---
            if (runnableUnitCount == 0)
            {
                // Main is the sole active CPU: land directly at its exact time with zero anchor shift.
                if (sliceMainRan)
                {
                    if (sliceMainInstructions > 0)
                    {
                        var mainExact = mapper.ExactTime();
                        if (mainExact > scheduler.LogicalNow) scheduler.AdvanceTo(mainExact);
                    }
                    if (sliceMainStoppedEarly)
                    {
                        BridgeSingleCpuPortBurst(phase1HorizonTime, sliceEndTime, mainBudgetStopT, requested);
                        continue;
                    }
                }
                else
                {
                    if (main.Halted && !mainIntOrNmi)
                    {
                        SkipMainHaltUpTo(sliceEndTime);
                        var mainExact = mapper.ExactTime();
                        if (mainExact > scheduler.LogicalNow) scheduler.AdvanceTo(mainExact);
                    }
                    else if (!mainFaulted)
                    {
                        var before = scheduler.LogicalNow;
                        BridgeSingleCpuPortBurst(phase1HorizonTime, sliceEndTime, mainBudgetStopT, requested);
                        if (clock.CompletedFrames >= requested)
                        {
                            AlignAllAtFrameEnd();
                            return SliceFrameOutcome.Completed;
                        }
                        if (scheduler.LogicalNow > before && scheduler.Now < phase1Horizon) continue;
                    }
                }

                AdvanceMainTailTo(sliceEndTime);
                if (mainFaulted || (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) ||
                    mapper.ExactTimeAt(main.PeekNextFrontier().AtCpuTState) >= sliceEndTime)
                {
                    if (sliceEndTime > scheduler.LogicalNow) scheduler.AdvanceTo(sliceEndTime);
                }
                SkipHaltedUnitsTo(scheduler.Now);
                if (clock.CompletedFrames >= requested)
                {
                    AlignAllAtFrameEnd();
                    return SliceFrameOutcome.Completed;
                }
            }
            else
            {
                // Multi-CPU slice: deliver cross-CPU and boundary effects in strict fixed order: 0, 1..16, 17..24.
                var maxUnitTick = scheduler.Now;
                for (ushort id = 1; id <= UnitCount; id++)
                {
                    var u = controller.GetUnit(id);
                    if (u.Runnable && u.Lifecycle != ExpansionLifecycle.Halted && u.LastMasterTick > maxUnitTick)
                        maxUnitTick = u.LastMasterTick;
                }
                var deliveryTick = Math.Min(phase1Horizon, Math.Max(scheduler.Now, maxUnitTick));
                if (sliceMainRan && sliceMainInstructions > 0)
                {
                    var mainWhole = mapper.ExactTime().WholeTicks;
                    if (mainWhole > deliveryTick) deliveryTick = Math.Min(phase1Horizon, mainWhole);
                }
                var deliveryTime = LogicalTime.Tick(deliveryTick);
                if (deliveryTime > scheduler.LogicalNow) scheduler.AdvanceTo(deliveryTime);

                // If Main was halted during Phase 1, skip HALT only up to deliveryTime so it wakes right at unit completion.
                if (mainHaltedForSlice && main.Halted)
                {
                    SkipMainHaltUpTo(deliveryTime);
                }

                // 1) Order 0: Main Z80 boundary delivery (bridging short port loops; long private stretches run in Phase 1b)
                if (!mainFaulted)
                {
                    intLineAsserted = main.IntLine || clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true;
                    mainIntOrNmi = main.NmiPendingState || (intLineAsserted && (main.R.IFF1 || main.Halted));
                    if (main.Halted && !mainIntOrNmi)
                    {
                        // Stay halted at deliveryTime until after units deliver (units may raise RowInterrupt below).
                    }
                    else if (sliceMainStoppedEarly || (!sliceMainRan && !mainHaltedForSlice))
                    {
                        FinishMainMultiCpuSlice(mainBudgetStopT);
                    }
                    else if (hasDeviceEventAtSliceEnd && !mainHaltedForSlice)
                    {
                        // Main ran all the way to phase1Horizon before a device event: finish its tiny margin tail cleanly.
                        AdvanceMainTailTo(sliceEndTime);
                    }
                }

                // 2) Order 1..16 (Compute Units), then 17..24 (Driver Units)
                var unitBoundaryThreshold = hasDeviceEventAtSliceEnd ? phase1Horizon - 8 : sliceEnd - 8;
                var stillRunnableUnits = 0;
                var postDeliveryTick = scheduler.Now;
                for (ushort id = 1; id <= UnitCount; id++)
                {
                    var unit = controller.GetUnit(id);
                    if (!unit.Runnable) continue;
                    if (unit.Lifecycle == ExpansionLifecycle.Halted)
                    {
                        unit.SkipHaltCyclesUpTo(deliveryTick);
                        if (unit.Runnable && unit.NextMasterTick <= deliveryTick && unit.AtBoundary)
                            unit.AlignToSlice(deliveryTick);
                        continue;
                    }
                    if (unit.NextMasterTick < unitBoundaryThreshold)
                    {
                        EnsureUnitPortView(id, unit);
                        DeliverUnitBoundary(id, unit, phase1Horizon);
                    }
                    if (unit.LastMasterTick > postDeliveryTick)
                        postDeliveryTick = unit.LastMasterTick;
                    if (unit.Runnable && unit.Lifecycle != ExpansionLifecycle.Halted)
                        stillRunnableUnits++;
                }
                if (postDeliveryTick > scheduler.Now)
                {
                    var advanceTo = Math.Min(phase1Horizon, postDeliveryTick);
                    if (advanceTo > scheduler.Now)
                        scheduler.AdvanceTo(LogicalTime.Tick(advanceTo));
                }

                // Fast round handoff: if all active side units just completed mid-slice (e.g. e3d barrier done)
                // and Main was halted waiting for RowInterrupt (or hasn't reached phase1Horizon yet), yield right
                // at deliveryTime so Main starts the next round immediately with zero wasted slice slack.
                if (stillRunnableUnits == 0 && scheduler.Now < phase1Horizon &&
                    (mainHaltedForSlice || !sliceMainRan || sliceMainStoppedEarly))
                {
                    AlignAllAtCurrentTime();
                    continue;
                }

                // 2b) Follow-up parallel waves (up to 2): if Main or any freshly-woken / post-port units
                //     (e.g. e3d's RX_REWIND -> 73-byte inbox read -> RX_CLEAR -> e4j_run sequence) still have
                //     substantial budget in this slice, run them concurrently on worker threads before closing
                //     the slice. If all side units finish mid-slice, hand off immediately at their completion tick.
                if (RunMultiCpuFollowUpWaves(phase1Horizon, mainBudgetStopT, hasDeviceEventAtSliceEnd, sliceEnd, sliceEndTime, mainHaltedForSlice))
                    continue;

                // 2c) Spend any remaining Main slice budget before AlignAllAtCurrentTime() adopts sliceEnd,
                //     so port-interleaved Main work (e.g. 7-bot AI + X2 submits) never loses T-states at slice close.
                if (!mainFaulted && !main.Halted && main.TStates + LongestMainInstruction < mainBudgetStopT)
                {
                    DrainRemainingMainBudget(mainBudgetStopT);
                }

                if (mainHaltedForSlice && main.Halted)
                {
                    intLineAsserted = main.IntLine || clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true;
                    mainIntOrNmi = main.NmiPendingState || (intLineAsserted && (main.R.IFF1 || main.Halted));
                    if (!mainIntOrNmi)
                    {
                        SkipMainHaltUpTo(sliceEndTime);
                        var mainExact = mapper.ExactTime();
                        if (mainExact > scheduler.LogicalNow) scheduler.AdvanceTo(mainExact);
                    }
                }

                // 3) Advance scheduler to sliceEnd (fires any device event at sliceEnd: IntOn, IntOff, X2, Publish).
                if (sliceEndTime > scheduler.LogicalNow)
                    scheduler.AdvanceTo(sliceEndTime);

                // 4) Re-align any runnable CPU whose next frontier is still <= scheduler.LogicalNow so every
                //    CPU frontier stays strictly future at the slice end (and for snapshots/speed switches).
                AlignAllAtCurrentTime();
            }
        }

        AlignAllAtFrameEnd();
        return SliceFrameOutcome.Completed;
    }

    private bool RunMultiCpuFollowUpWaves(long phase1Horizon, long mainBudgetStopT, bool hasDeviceEventAtSliceEnd, long sliceEnd, LogicalTime sliceEndTime, bool mainHaltedForSlice)
    {
        var unitFollowUpCutoff = phase1Horizon - 64;
        var unitBoundaryThreshold = hasDeviceEventAtSliceEnd ? phase1Horizon - 8 : sliceEnd - 8;

        for (var wave = 0; wave < 6; wave++)
        {
            sliceTaskCount = 0;
            slicePhase1Horizon = phase1Horizon;
            sliceMainInstructions = 0;
            sliceMainStoppedEarly = false;
            var waveMainRan = false;

            var mainFaulted = Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit);
            var intLineAsserted = main.IntLine || clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true;
            var mainIntOrNmi = main.NmiPendingState || (intLineAsserted && (main.R.IFF1 || main.Halted));

            if (!mainFaulted && !mainIntOrNmi && !main.Halted &&
                (main.AtInstructionBoundary || main.FrontierUnstarted) &&
                main.TStates + 256 < mainBudgetStopT)
            {
                var bus = quantumBus ??= new MainQuantumBus(this);
                var guarded = bus.Begin();
                if (MainNextVisible(bus, main.R.PC, allowLocalControl: true, stopOnEi: intLineAsserted) >= 0)
                {
                    if (main.FrontierUnstarted) main.DiscardUnstartedFrontier();
                    sliceMainBus = bus;
                    sliceMainGuarded = guarded;
                    sliceMainStopOnEi = intLineAsserted;
                    sliceMainStopTStates = mainBudgetStopT;
                    waveMainRan = true;
                    sliceTaskIds[sliceTaskCount] = 0;
                    sliceTaskUnits[sliceTaskCount] = null;
                    sliceTaskCount++;
                }
                else
                {
                    bus.End();
                }
            }

            for (ushort id = 1; id <= UnitCount; id++)
            {
                var unit = controller.GetUnit(id);
                if (!unit.Runnable || unit.Lifecycle == ExpansionLifecycle.Halted) continue;
                if (unit.NextMasterTick >= unitFollowUpCutoff || !unit.CanBurst || !controller.UnitIsolated(id))
                    continue;
                bool prepared;
                if (Mmu is not null && Mmu.IsMapHolder(id))
                    prepared = TryPrepareDriverSlice(id, unit);
                else
                    prepared = unit.PrepareSlice();
                if (prepared)
                {
                    sliceTaskIds[sliceTaskCount] = id;
                    sliceTaskUnits[sliceTaskCount] = unit;
                    sliceTaskCount++;
                }
            }

            if (sliceTaskCount == 0) return false;

            if (sliceTaskCount == 1)
            {
                if (sliceTaskIds[0] == 0)
                    ExecuteMainSlice(sliceMainBus!, sliceMainGuarded, sliceMainStopTStates);
                else
                    sliceTaskUnits[0]!.ExecuteSlice(slicePhase1Horizon, BurstInstructions, TurboCore);
            }
            else
            {
                ParallelSliceCount++;
                DispatchSliceWorkers();
            }

            if (waveMainRan)
            {
                sliceMainBus!.End();
                if (sliceMainInstructions > 0) mapper.Adopt(main.TStates, scheduler.LogicalNow);
            }
            var waveMaxUnitTick = scheduler.Now;
            for (var i = 0; i < sliceTaskCount; i++)
            {
                if (sliceTaskUnits[i] is { } unit)
                {
                    unit.FinishSlice();
                    if (unit.LastMasterTick > waveMaxUnitTick) waveMaxUnitTick = unit.LastMasterTick;
                }
            }

            var waveDeliveryTick = Math.Min(phase1Horizon, Math.Max(scheduler.Now, waveMaxUnitTick));
            var waveDeliveryTime = LogicalTime.Tick(waveDeliveryTick);
            if (waveDeliveryTime > scheduler.LogicalNow) scheduler.AdvanceTo(waveDeliveryTime);

            // Deliver any boundary port hit during this wave in strict fixed order (0, 1..16, 17..24).
            if (waveMainRan && sliceMainStoppedEarly && !(Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)))
            {
                FinishMainMultiCpuSlice(mainBudgetStopT);
            }

            var stillRunnableUnits = 0;
            var wavePostDeliveryTick = scheduler.Now;
            for (ushort id = 1; id <= UnitCount; id++)
            {
                var unit = controller.GetUnit(id);
                if (!unit.Runnable) continue;
                if (unit.Lifecycle == ExpansionLifecycle.Halted)
                {
                    unit.SkipHaltCyclesUpTo(waveDeliveryTick);
                    if (unit.Runnable && unit.NextMasterTick <= waveDeliveryTick && unit.AtBoundary)
                        unit.AlignToSlice(waveDeliveryTick);
                    continue;
                }
                if (unit.NextMasterTick < unitBoundaryThreshold)
                {
                    EnsureUnitPortView(id, unit);
                    DeliverUnitBoundary(id, unit, phase1Horizon);
                }
                if (unit.LastMasterTick > wavePostDeliveryTick)
                    wavePostDeliveryTick = unit.LastMasterTick;
                if (unit.Runnable && unit.Lifecycle != ExpansionLifecycle.Halted)
                    stillRunnableUnits++;
            }
            if (wavePostDeliveryTick > scheduler.Now)
            {
                var advanceTo = Math.Min(phase1Horizon, wavePostDeliveryTick);
                if (advanceTo > scheduler.Now)
                    scheduler.AdvanceTo(LogicalTime.Tick(advanceTo));
            }

            if (stillRunnableUnits == 0 && scheduler.Now < phase1Horizon &&
                (mainHaltedForSlice || main.Halted || !waveMainRan || sliceMainStoppedEarly))
            {
                AlignAllAtCurrentTime();
                return true;
            }
        }
        return false;
    }

    private void BridgeSingleCpuPortBurst(LogicalTime phase1HorizonTime, LogicalTime sliceEndTime, long mainBudgetStopT, long requested)
    {
        for (var round = 0; round < 512; round++)
        {
            if (clock.CompletedFrames >= requested) return;
            if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;
            var intLine = main.IntLine || clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true;
            var intOrNmi = main.NmiPendingState || (intLine && (main.R.IFF1 || main.Halted));
            if (main.Halted && !intOrNmi) return;

            var tBefore = main.TStates;
            StepMainOneInstruction(sliceEndTime);
            if (clock.CompletedFrames >= requested) return;
            if (main.TStates == tBefore) return;
            if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;
            if (scheduler.LogicalNow >= phase1HorizonTime) return;
            if (main.TStates + LongestMainInstruction >= mainBudgetStopT) return;

            intLine = main.IntLine || clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true;
            intOrNmi = main.NmiPendingState || (intLine && (main.R.IFF1 || main.Halted));
            if (main.Halted && !intOrNmi) return;
            if (intOrNmi) continue;
            if (!(main.AtInstructionBoundary || main.FrontierUnstarted)) return;

            // Bridge only tiny gaps (<= MaxInlineMainGapInstructions) between consecutive port operations
            // (e.g. HDD sector loops, X3 clock queries, X2 submits, MailSet) to avoid threadpool wakeup storms;
            // once Main re-enters long private code, return immediately so Phase 1 dispatches it to a worker.
            var bus = quantumBus ??= new MainQuantumBus(this);
            var guarded = bus.Begin();
            try
            {
                if (MainNextVisible(bus, main.R.PC, allowLocalControl: true, stopOnEi: intLine) < 0)
                    continue;
                if (main.FrontierUnstarted) main.DiscardUnstartedFrontier();
                sliceMainStopOnEi = intLine;
                ExecuteMainSlice(bus, guarded, mainBudgetStopT, MaxInlineMainGapInstructions);
            }
            finally
            {
                bus.End();
            }
            if (sliceMainInstructions > 0)
            {
                mapper.Map(main.TStates);
                var mainExact = mapper.ExactTime();
                if (mainExact > scheduler.LogicalNow) scheduler.AdvanceTo(mainExact);
            }
            if (clock.CompletedFrames >= requested || !sliceMainStoppedEarly || scheduler.LogicalNow >= phase1HorizonTime) return;
        }
    }

    private void FinishMainMultiCpuSlice(long mainBudgetStopT)
    {
        for (var round = 0; round < 128; round++)
        {
            if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;
            var intLine = main.IntLine || clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true;
            var intOrNmi = main.NmiPendingState || (intLine && (main.R.IFF1 || main.Halted));
            if (main.Halted && !intOrNmi) return;

            // Deliver one complete boundary instruction atomically at scheduler.Now (never mid-instruction,
            // never passing a stale tick != scheduler.Now, and never advancing scheduler past sliceEnd).
            var tBefore = main.TStates;
            StepMainOneInstructionAtCurrentTime();
            if (main.TStates == tBefore) return;
            if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;

            intLine = main.IntLine || clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true;
            intOrNmi = main.NmiPendingState || (intLine && (main.R.IFF1 || main.Halted));
            if (main.Halted && !intOrNmi) return;
            if (main.TStates + LongestMainInstruction >= mainBudgetStopT) return;
            if (intOrNmi) continue;
            if (!(main.AtInstructionBoundary || main.FrontierUnstarted)) return;

            // Bridge only short gaps between consecutive boundary ports (e.g. X3 clock query, X2 submit,
            // controller request); if Main re-enters long private code, return so Phase 1b runs it on a worker.
            var bus = quantumBus ??= new MainQuantumBus(this);
            var guarded = bus.Begin();
            try
            {
                if (MainNextVisible(bus, main.R.PC, allowLocalControl: true, stopOnEi: intLine) < 0)
                    continue;
                if (main.FrontierUnstarted) main.DiscardUnstartedFrontier();
                sliceMainStopOnEi = intLine;
                ExecuteMainSlice(bus, guarded, mainBudgetStopT, MaxInlineMainGapInstructions);
            }
            finally
            {
                bus.End();
            }
            if (sliceMainInstructions > 0) mapper.Adopt(main.TStates, scheduler.LogicalNow);
            if (!sliceMainStoppedEarly) return;
        }
    }

    private void DrainRemainingMainBudget(long mainBudgetStopT)
    {
        for (var pass = 0; pass < 8; pass++)
        {
            if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;
            var intLine = main.IntLine || clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true;
            var intOrNmi = main.NmiPendingState || (intLine && (main.R.IFF1 || main.Halted));
            if (main.Halted && !intOrNmi) return;
            if (main.TStates + LongestMainInstruction >= mainBudgetStopT) return;
            if (intOrNmi || !(main.AtInstructionBoundary || main.FrontierUnstarted))
            {
                FinishMainMultiCpuSlice(mainBudgetStopT);
                continue;
            }
            var bus = quantumBus ??= new MainQuantumBus(this);
            var guarded = bus.Begin();
            var hitPort = false;
            try
            {
                if (MainNextVisible(bus, main.R.PC, allowLocalControl: true, stopOnEi: intLine) < 0)
                {
                    hitPort = true;
                }
                else
                {
                    if (main.FrontierUnstarted) main.DiscardUnstartedFrontier();
                    sliceMainStopOnEi = intLine;
                    ExecuteMainSlice(bus, guarded, mainBudgetStopT);
                }
            }
            finally
            {
                bus.End();
            }
            if (hitPort)
            {
                FinishMainMultiCpuSlice(mainBudgetStopT);
                continue;
            }
            if (sliceMainInstructions > 0) mapper.Adopt(main.TStates, scheduler.LogicalNow);
            if (sliceMainStoppedEarly)
                FinishMainMultiCpuSlice(mainBudgetStopT);
            else
                return;
        }
    }

    private void StepMainOneInstructionAtCurrentTime()
    {
        if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;
        if (main.FrontierUnstarted) main.DiscardUnstartedFrontier();
        if (main.AtInstructionBoundary) mapper.Adopt(main.TStates, scheduler.LogicalNow);
        var started = false;
        while (true)
        {
            var effect = main.PeekNextFrontier();
            var now = scheduler.LogicalNow;
            dispatchTime = now;
            var value = (byte)0;
            var commit = true;
            if (effect.Kind is FrontierEffectKind.M1Read or FrontierEffectKind.MemoryRead)
                commit = MainRead(effect.Address, effect.Kind == FrontierEffectKind.M1Read, out value, out _);
            else if (effect.Kind == FrontierEffectKind.PortRead) value = mainPorts.Read(effect.Address, now.WholeTicks);
            else if (effect.Kind == FrontierEffectKind.InterruptAck) value = PortDecoder.IntVector();
            if (effect.Kind == FrontierEffectKind.MemoryWrite && !MainWrite(effect.Address, effect.WriteValue, out _)) commit = false;
            if (effect.Kind == FrontierEffectKind.PortWrite) mainPorts.Write(effect.Address, effect.WriteValue, now.WholeTicks);
            if (!commit) return;
            if (effect.Kind == FrontierEffectKind.M1Read) OnM1Fetch?.Invoke(effect.Address, main.R, main.TStates);
            main.CommitFrontier(value, clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true);
            started = true;
            if (started && main.AtInstructionBoundary)
            {
                mapper.Adopt(main.TStates, scheduler.LogicalNow);
                return;
            }
        }
    }

    private void SkipHaltedUnitsTo(long targetTick)
    {
        for (ushort id = 1; id <= UnitCount; id++)
        {
            var unit = controller.GetUnit(id);
            if (!unit.Runnable || unit.Lifecycle != ExpansionLifecycle.Halted) continue;
            unit.SkipHaltCyclesUpTo(targetTick);
            if (unit.Runnable && unit.NextMasterTick <= targetTick && unit.AtBoundary)
                unit.AlignToSlice(targetTick);
        }
    }

    private void AlignAllAtCurrentTime()
    {
        if (!(Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)))
        {
            if (!(main.AtInstructionBoundary || main.FrontierUnstarted))
                StepMainOneInstructionAtCurrentTime();
            if (!(Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) &&
                (main.AtInstructionBoundary || main.FrontierUnstarted) &&
                mapper.ExactTimeAt(main.PeekNextFrontier().AtCpuTState) <= scheduler.LogicalNow)
            {
                if (main.FrontierUnstarted) main.DiscardUnstartedFrontier();
                mapper.Adopt(main.TStates, scheduler.LogicalNow);
            }
        }
        for (ushort id = 1; id <= UnitCount; id++)
        {
            var unit = controller.GetUnit(id);
            if (!unit.Runnable) continue;
            if (unit.NextMasterTick <= scheduler.Now)
            {
                if (unit.AtBoundary)
                {
                    unit.AlignToSlice(scheduler.Now);
                }
                else
                {
                    EnsureUnitPortView(id, unit);
                    while (unit.Runnable && unit.NextMasterTick <= scheduler.Now)
                        if (!DispatchUnitEffect(id, unit, unit.NextMasterTick, scheduler.Now)) break;
                    if (unit.Runnable && unit.NextMasterTick <= scheduler.Now && unit.AtBoundary)
                        unit.AlignToSlice(scheduler.Now);
                }
            }
        }
    }

    private void AlignAllAtFrameEnd()
    {
        if (!(Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)))
        {
            if (!(main.AtInstructionBoundary || main.FrontierUnstarted))
                StepMainOneInstructionAtCurrentTime();
            if (!(Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) &&
                (main.AtInstructionBoundary || main.FrontierUnstarted) &&
                (mapper.ExactTimeAt(mapper.CpuTStates) != scheduler.LogicalNow ||
                 mapper.ExactTimeAt(main.PeekNextFrontier().AtCpuTState) <= scheduler.LogicalNow))
            {
                if (main.FrontierUnstarted) main.DiscardUnstartedFrontier();
                mapper.Adopt(main.TStates, scheduler.LogicalNow);
            }
        }
        for (ushort id = 1; id <= UnitCount; id++)
        {
            var unit = controller.GetUnit(id);
            if (!unit.Runnable) continue;
            if (unit.NextMasterTick <= scheduler.Now)
            {
                if (unit.AtBoundary)
                {
                    unit.AlignToSlice(scheduler.Now);
                }
                else
                {
                    EnsureUnitPortView(id, unit);
                    while (unit.Runnable && unit.NextMasterTick <= scheduler.Now)
                        if (!DispatchUnitEffect(id, unit, unit.NextMasterTick, scheduler.Now)) break;
                    if (unit.Runnable && unit.NextMasterTick <= scheduler.Now && unit.AtBoundary)
                        unit.AlignToSlice(scheduler.Now);
                }
            }
        }
    }

    internal void DisposeSliceWorkers()
    {
        EndFrameSliceWorkers();
        EndSoloSliceWorker();
        DisposeMaxWorkers();
    }

    private void AcquireSlicePool()
    {
        while (true)
        {
            var state = Interlocked.CompareExchange(ref slicePoolState, 1, 0);
            if (state == 0) return;
            if (state == 2) sliceFrameEnded.Wait();
            else Thread.Yield();
        }
    }

    private void EnsureFrameSliceWorkers(int needed)
    {
        if (sliceFrameWorkerCount >= needed) return;
        if (sliceFrameWorkerCount == 0)
        {
            sliceFrameStopping = false;
            sliceFrameEnded.Reset();
        }
        var currentGen = Volatile.Read(ref sliceGeneration);
        for (var i = sliceFrameWorkerCount; i < needed; i++)
        {
            var initialGen = currentGen;
            var workerIndex = i;
            Interlocked.Increment(ref sliceFrameAliveWorkers);
            var thread = new Thread(() => RunFrameSliceWorkerLoop(initialGen))
            {
                IsBackground = true,
                Name = $"HC2000-Slice-{workerIndex}"
            };
            thread.Start();
        }
        sliceFrameWorkerCount = needed;
    }

    private void EndFrameSliceWorkers()
    {
        while (true)
        {
            var state = Interlocked.CompareExchange(ref slicePoolState, 2, 0);
            if (state == 0) break;
            if (state == 2)
            {
                sliceFrameEnded.Wait();
                while (Volatile.Read(ref slicePoolState) != 0) Thread.Yield();
                return;
            }
            Thread.Yield();
        }
        if (sliceFrameWorkerCount == 0)
        {
            Volatile.Write(ref slicePoolState, 0);
            return;
        }
        sliceFrameStopping = true;
        Interlocked.Increment(ref sliceGeneration);
        sliceStart0.Set();
        sliceStart1.Set();
        sliceFrameEnded.Wait();
        while (Volatile.Read(ref slicePoolState) != 0) Thread.Yield();
    }

    private void RunFrameSliceWorkerLoop(int initialGeneration)
    {
        var seenGen = initialGeneration;
        try
        {
            while (true)
            {
                var spin = new SpinWait();
                var waitEvent = (seenGen & 1) == 0 ? sliceStart0 : sliceStart1;
                var timedOut = false;
                while (Volatile.Read(ref sliceGeneration) == seenGen)
                {
                    if (spin.Count < 40)
                    {
                        spin.SpinOnce(sleep1Threshold: -1);
                    }
                    else
                    {
                        Interlocked.Increment(ref sliceParkedWorkers);
                        bool signaled;
                        try
                        {
                            signaled = Volatile.Read(ref sliceGeneration) != seenGen || waitEvent.Wait(SliceWorkerIdleTimeoutMs);
                        }
                        finally
                        {
                            Interlocked.Decrement(ref sliceParkedWorkers);
                        }
                        if (!signaled && Volatile.Read(ref sliceGeneration) == seenGen)
                        {
                            if (Interlocked.CompareExchange(ref slicePoolState, 2, 0) == 0)
                            {
                                if (Volatile.Read(ref sliceGeneration) != seenGen)
                                {
                                    Volatile.Write(ref slicePoolState, 0);
                                }
                                else
                                {
                                    sliceFrameStopping = true;
                                    Interlocked.Increment(ref sliceGeneration);
                                    sliceStart0.Set();
                                    sliceStart1.Set();
                                    timedOut = true;
                                    break;
                                }
                            }
                        }
                    }
                }
                if (timedOut) break;
                seenGen = Volatile.Read(ref sliceGeneration);
                if (sliceFrameStopping) break;

                try
                {
                    while (true)
                    {
                        var index = Interlocked.Increment(ref sliceNextTask);
                        if (index >= sliceTaskCount) break;
                        RunSliceTask(index);
                    }
                }
                catch (Exception ex)
                {
                    Interlocked.CompareExchange(ref sliceError, ex, null);
                }
                finally
                {
                    if (Interlocked.Decrement(ref sliceRemainingWorkers) == 0)
                        sliceDone.Set();
                }
            }
        }
        finally
        {
            if (Interlocked.Decrement(ref sliceFrameAliveWorkers) == 0)
            {
                sliceFrameWorkerCount = 0;
                sliceFrameStopping = false;
                sliceStart0.Reset();
                sliceStart1.Reset();
                sliceFrameEnded.Set();
                Volatile.Write(ref slicePoolState, 0);
            }
        }
    }

    private void AcquireSoloPool()
    {
        while (true)
        {
            var state = Interlocked.CompareExchange(ref soloPoolState, 1, 0);
            if (state == 0) return;
            if (state == 2) soloEnded.Wait();
            else Thread.Yield();
        }
    }

    private void EndSoloSliceWorker()
    {
        while (true)
        {
            var state = Interlocked.CompareExchange(ref soloPoolState, 2, 0);
            if (state == 0) break;
            if (state == 2)
            {
                soloEnded.Wait();
                while (Volatile.Read(ref soloPoolState) != 0) Thread.Yield();
                return;
            }
            Thread.Yield();
        }
        if (Volatile.Read(ref soloAlive) == 0)
        {
            Volatile.Write(ref soloPoolState, 0);
            return;
        }
        soloStopping = true;
        Interlocked.Increment(ref soloGeneration);
        soloStart0.Set();
        soloStart1.Set();
        soloEnded.Wait();
        while (Volatile.Read(ref soloPoolState) != 0) Thread.Yield();
    }

    private void RunSoloSliceWorkerLoop(int initialGeneration)
    {
        var seenGen = initialGeneration;
        try
        {
            while (true)
            {
                var spin = new SpinWait();
                var waitEvent = (seenGen & 1) == 0 ? soloStart0 : soloStart1;
                var timedOut = false;
                while (Volatile.Read(ref soloGeneration) == seenGen)
                {
                    if (spin.Count < 40)
                    {
                        spin.SpinOnce(sleep1Threshold: -1);
                    }
                    else
                    {
                        Interlocked.Increment(ref soloParked);
                        bool signaled;
                        try
                        {
                            signaled = Volatile.Read(ref soloGeneration) != seenGen || waitEvent.Wait(SliceWorkerIdleTimeoutMs);
                        }
                        finally
                        {
                            Interlocked.Decrement(ref soloParked);
                        }
                        if (!signaled && Volatile.Read(ref soloGeneration) == seenGen)
                        {
                            if (Interlocked.CompareExchange(ref soloPoolState, 2, 0) == 0)
                            {
                                if (Volatile.Read(ref soloGeneration) != seenGen)
                                {
                                    Volatile.Write(ref soloPoolState, 0);
                                }
                                else
                                {
                                    soloStopping = true;
                                    Interlocked.Increment(ref soloGeneration);
                                    soloStart0.Set();
                                    soloStart1.Set();
                                    timedOut = true;
                                    break;
                                }
                            }
                        }
                    }
                }
                if (timedOut) break;
                seenGen = Volatile.Read(ref soloGeneration);
                if (soloStopping) break;

                try { RunSliceTask(0); }
                catch (Exception ex) { Interlocked.CompareExchange(ref sliceError, ex, null); }
                finally { sliceDone.Set(); }
            }
        }
        finally
        {
            if (Interlocked.Decrement(ref soloAlive) == 0)
            {
                soloStopping = false;
                soloStart0.Reset();
                soloStart1.Reset();
                soloEnded.Set();
                Volatile.Write(ref soloPoolState, 0);
            }
        }
    }

    private void DispatchSoloSliceWorker()
    {
        AcquireSoloPool();
        try
        {
            if (Volatile.Read(ref soloAlive) == 0)
            {
                soloStopping = false;
                soloEnded.Reset();
                var initialGen = Volatile.Read(ref soloGeneration);
                Interlocked.Increment(ref soloAlive);
                var thread = new Thread(() => RunSoloSliceWorkerLoop(initialGen))
                {
                    IsBackground = true,
                    Name = "HC2000-SoloSlice"
                };
                thread.Start();
            }
            var prevGen = Volatile.Read(ref soloGeneration);
            var wakeEvent = (prevGen & 1) == 0 ? soloStart0 : soloStart1;
            var nextEvent = (prevGen & 1) == 0 ? soloStart1 : soloStart0;
            nextEvent.Reset();
            sliceError = null;
            sliceDone.Reset();
            Interlocked.Increment(ref soloGeneration);
            if (Volatile.Read(ref soloParked) > 0)
                wakeEvent.Set();
            sliceDone.Wait();
            if (sliceError is { } error)
            {
                sliceError = null;
                ExceptionDispatchInfo.Throw(error);
            }
        }
        finally
        {
            Volatile.Write(ref soloPoolState, 0);
        }
    }

    private void DispatchSliceWorkers()
    {
        var needed = Math.Min(sliceTaskCount, maxParallelThreads);
        if (Volatile.Read(ref sliceFrameWorkerCount) > maxParallelThreads)
            EndFrameSliceWorkers();
        AcquireSlicePool();
        try
        {
            EnsureFrameSliceWorkers(needed);
            var prevGen = Volatile.Read(ref sliceGeneration);
            var wakeEvent = (prevGen & 1) == 0 ? sliceStart0 : sliceStart1;
            var nextEvent = (prevGen & 1) == 0 ? sliceStart1 : sliceStart0;
            nextEvent.Reset();
            sliceError = null;
            sliceNextTask = -1;
            sliceRemainingWorkers = sliceFrameWorkerCount;
            sliceDone.Reset();
            Interlocked.Increment(ref sliceGeneration);
            if (Volatile.Read(ref sliceParkedWorkers) > 0)
                wakeEvent.Set();
            sliceDone.Wait();
            if (sliceError is { } error)
            {
                sliceError = null;
                ExceptionDispatchInfo.Throw(error);
            }
        }
        finally
        {
            Volatile.Write(ref slicePoolState, 0);
        }
    }

    private void RunSliceTask(int index)
    {
        if (sliceTaskIds[index] == 0)
        {
            var previousOwner = OwnerDelegation.Enter(owner);
            try { ExecuteMainSlice(sliceMainBus!, sliceMainGuarded, sliceMainStopTStates); }
            finally { OwnerDelegation.Exit(previousOwner); }
        }
        else
        {
            sliceTaskUnits[index]!.ExecuteSlice(slicePhase1Horizon, BurstInstructions, TurboCore);
        }
    }

    private void ExecuteMainSlice(MainQuantumBus bus, bool guarded, long stopTStates, int maxInstructions = -1)
    {
        if (maxInstructions < 0) maxInstructions = QuantumInstructions;
        var count = 0;
        var stoppedEarly = false;
        var stopOnEi = sliceMainStopOnEi;
        var previous = main.SwapBus(bus);
        try
        {
            while (count < maxInstructions)
            {
                var prefixes = MainNextVisible(bus, main.R.PC, allowLocalControl: true, stopOnEi: stopOnEi);
                if (prefixes < 0) { stoppedEarly = true; break; }
                if (main.TStates + LongestMainInstruction + MainPrefixTStates * prefixes > stopTStates) break;
                if (!guarded)
                {
                    main.Step();
                }
                else
                {
                    var checkpoint = main.Checkpoint();
                    bus.Instruction();
                    try { main.Step(); }
                    catch (QuantumRefused) { bus.UndoInstruction(); main.Rollback(checkpoint); stoppedEarly = true; break; }
                }
                count++;
            }
        }
        finally
        {
            main.SwapBus(previous);
        }
        sliceMainInstructions = count;
        sliceMainStoppedEarly = stoppedEarly;
    }

    private bool TryPrepareDriverSlice(ushort id, ExpansionComputeUnit unit)
    {
        if (Mmu is null || Arena is null) return false;
        for (var slot = 0; slot < ExpansionMmu.SlotCount; slot++)
        {
            var address = (ushort)(slot * ExpansionMmu.SlotBytes);
            if (!Mmu.TryPeek(id, address, ExpansionSlotCaps.Read, out var r) || r.Kind != ExpansionSlotKind.Arena)
                return false;
            if (!Mmu.TryPeek(id, address, ExpansionSlotCaps.Execute, out var rx) || rx.Kind != ExpansionSlotKind.Arena || rx.Target != r.Target)
                return false;
            var page = (ushort)r.Target;
            if (Arena.PageIsLent(page)) return false;
            // Confirm the driver's own lease currently owns this page.
            var grant = Arena.GetGrant(id);
            var owned = false;
            for (var i = 0; i < 4; i++) if (grant.Pages[i] == page) { owned = true; break; }
            if (!owned) return false;
            driverBasesScratch[slot] = checked(0x10000 + page * ExpansionArena.PageBytes);
            driverWritableScratch[slot] = Mmu.TryPeek(id, address, ExpansionSlotCaps.Write, out var rw) &&
                rw.Kind == ExpansionSlotKind.Arena && rw.Target == r.Target;
        }
        return unit.PrepareMappedSlice(Arena.Ram, driverBasesScratch, driverWritableScratch);
    }

    private void SkipMainHaltUpTo(LogicalTime limit)
    {
        if (!main.SteadyHalt || main.IntLine)
        {
            while (main.Halted && !main.IntLine && !main.NmiPendingState && mapper.ExactTime() < limit)
            {
                var beforeT = main.TStates;
                StepMainOneInstruction(limit);
                if (main.TStates == beforeT) break;
            }
            return;
        }
        var start = main.TStates;
        var haltT = (long)main.HaltCycleTStates;
        if (mapper.ExactTimeAt(checked(start + haltT)) >= limit) return;
        long low = 1, high = 2;
        while (mapper.ExactTimeAt(checked(start + haltT * high)) < limit) { low = high; high = checked(high * 2); }
        while (high - low > 1)
        {
            var mid = low + (high - low) / 2;
            if (mapper.ExactTimeAt(checked(start + haltT * mid)) < limit) low = mid; else high = mid;
        }
        if (low > 0)
        {
            main.SkipHaltCycles(low);
            mapper.Map(main.TStates);
        }
    }

    private void StepMainOneInstruction(LogicalTime limit)
    {
        if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;
        var started = false;
        while (true)
        {
            var effect = main.PeekNextFrontier();
            var effectTime = mapper.ExactTimeAt(effect.AtCpuTState);
            if (!started && effectTime >= limit) return;
            if (effectTime > scheduler.LogicalNow) scheduler.AdvanceTo(effectTime);
            var tick = scheduler.Now;
            dispatchTime = scheduler.LogicalNow;
            var value = (byte)0;
            var commit = true;
            if (effect.Kind is FrontierEffectKind.M1Read or FrontierEffectKind.MemoryRead)
                commit = MainRead(effect.Address, effect.Kind == FrontierEffectKind.M1Read, out value, out _);
            else if (effect.Kind == FrontierEffectKind.PortRead) value = mainPorts.Read(effect.Address, tick);
            else if (effect.Kind == FrontierEffectKind.InterruptAck) value = PortDecoder.IntVector();
            if (effect.Kind == FrontierEffectKind.MemoryWrite && !MainWrite(effect.Address, effect.WriteValue, out _)) commit = false;
            if (effect.Kind == FrontierEffectKind.PortWrite) mainPorts.Write(effect.Address, effect.WriteValue, tick);
            if (!commit) return;
            if (effect.Kind == FrontierEffectKind.M1Read) OnM1Fetch?.Invoke(effect.Address, main.R, main.TStates);
            mapper.Map(effect.AtCpuTState);
            main.CommitFrontier(value, clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true);
            started = true;
            if (started && main.AtInstructionBoundary) return;
        }
    }

    private void AdvanceMainTailTo(LogicalTime limit)
    {
        if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;
        var guard = 0;
        while (guard++ < 32)
        {
            if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;
            var nextTime = mapper.ExactTimeAt(main.PeekNextFrontier().AtCpuTState);
            if (nextTime >= limit) return;
            var intOrNmi = main.NmiPendingState || main.IntLine || clock.IntAsserted ||
                controller.RowInterrupt?.LineAsserted == true;
            if (main.Halted && !intOrNmi)
            {
                SkipMainHaltUpTo(limit);
                var mainExact = mapper.ExactTime();
                if (mainExact > scheduler.LogicalNow) scheduler.AdvanceTo(mainExact);
                return;
            }
            StepMainOneInstruction(limit);
        }
    }

    private void DeliverUnitBoundary(ushort id, ExpansionComputeUnit unit, long sliceEnd)
    {
        var epoch = unit.ExecutionEpoch;
        var instructions = 0;
        while (unit.Runnable && unit.ExecutionEpoch == epoch && unit.NextMasterTick < sliceEnd &&
               instructions < MaxUnitBoundaryInstructions)
        {
            // Step one whole instruction on the frontier path (all its bus effects in order).
            while (unit.Runnable && unit.ExecutionEpoch == epoch && unit.NextMasterTick < sliceEnd)
            {
                if (!DispatchUnitEffect(id, unit, unit.NextMasterTick, scheduler.Now)) return;
                if (unit.Retired) break;
            }
            instructions++;
            if (!unit.Runnable || unit.ExecutionEpoch != epoch) return;
            // If the unit has entered private code (not a boundary/port instruction), stop delivering here and let
            // the next parallel slice run it concurrently on a worker thread.
            if (unit.CanBurst && unit.NextMasterTick >= slicePhase1Horizon) break;
            if (unit.Lifecycle == ExpansionLifecycle.Halted)
            {
                unit.SkipHaltCyclesUpTo(sliceEnd);
                break;
            }
        }
    }

    private void EnsureUnitPortView(ushort id, ExpansionComputeUnit unit)
    {
        var epoch = unit.ExecutionEpoch;
        if (unitPorts[id] is null || viewEpochs[id] != epoch || viewOwnerEpochs[id] != controller.OwnershipEpoch ||
            viewIncarnations[id] != controller.PortIncarnation)
        {
            unitPorts[id] = ports.CreateView(new(id, epoch,
                id <= ExpansionArena.ComputeCount ? CpuPortRole.Compute : CpuPortRole.Driver,
                controller.OwnershipEpoch, controller.PortIncarnation));
            viewEpochs[id] = epoch;
            viewOwnerEpochs[id] = controller.OwnershipEpoch;
            viewIncarnations[id] = controller.PortIncarnation;
        }
    }

    private void CancelAllCpus()
    {
        for (ushort id = 0; id <= UnitCount; id++) Cancel(id);
    }

    private SliceFrameOutcome RunShortIntervalDirect(LogicalTime targetEnd, long requested, Func<bool> commonFrontier)
    {
        AlignAllAtCurrentTime();
        Synchronize();
        while (clock.CompletedFrames < requested && scheduler.LogicalNow < targetEnd)
        {
            if (!UseParallelSlices) return SliceFrameOutcome.Fallback;
            var next = targetEnd;
            for (var id = 0; id < tokens.Length; id++)
                if (tokens[id] != 0 && due[id] < next) next = due[id];
            if (next <= scheduler.LogicalNow) next = targetEnd;
            scheduler.AdvanceTo(next);
            if (clock.CompletedFrames >= requested)
            {
                AlignAllAtFrameEnd();
                return SliceFrameOutcome.Completed;
            }
            if (scheduler.LogicalNow < targetEnd && !commonFrontier()) return SliceFrameOutcome.Suspended;
        }
        AlignAllAtCurrentTime();
        return SliceFrameOutcome.Completed;
    }
}
