using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Hc2000.Machine.Io;
using Hc2000.Machine.Timing;
using Hc2000.Z80.Frontier;

namespace Hc2000.Machine.Expansion;

/// <summary>
/// Unrestrained <see cref="MainCpuSpeed.Max"/> execution:
/// every runnable Z80 (Main 0, Compute Units 1..16, Driver Units 17..24) runs flat out on host worker threads with no
/// T-state ceiling, no burst bounds or rollbacks, and no fixed slice barriers. The 50 Hz video frame, interrupt,
/// X2 display and X3 sound stay tied to real time. Cross-CPU effects (controller, mailboxes, row interrupts, X2/X3)
/// pass through a lightweight gate and are visible immediately whenever the receiver next looks.
/// </summary>
public sealed partial class ExpansionFrontierDriver
{
    private const int MaxMainChunkInstructions = 8192;
    private const int MaxUnitChunkInstructions = 16384;
    private const int MaxMainBoundaryBurst = 32;

    /// <summary>Real-time wall-clock budget per 50 Hz frame in <see cref="MainCpuSpeed.Max"/> mode (default 20 ms = 50 Hz).</summary>
    public double MaxFrameBudgetMs { get; set; } = 20.0;

    /// <summary>Total frames executed through unrestrained <see cref="MainCpuSpeed.Max"/> mode (diagnostic/test proof).</summary>
    public long MaxFramesRun { get; private set; }

    internal bool IsMaxClock =>
        mapper.Numerator == MainCpuSpeedInfo.MaxNominalNumerator &&
        mapper.Denominator == MainCpuSpeedInfo.MaxNominalDenominator;

    internal bool UseUnrestrainedMax => IsMaxClock && Bursts && OnM1Fetch is null &&
        (Mmu is null || !Mmu.Faulted(ExpansionMmu.MainUnit));

    private sealed class MaxWorker(ExpansionFrontierDriver driver) : IThreadPoolWorkItem
    {
        public void Execute() => driver.RunMaxWorkerLoop();
    }

    private readonly object maxGate = new();
    private readonly ManualResetEventSlim maxDone = new(false, spinCount: 0);
    private readonly ushort[] maxReadyRing = new ushort[32];
    private readonly bool[] maxCpuQueued = new bool[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];
    private readonly bool[] maxCpuRunning = new bool[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];
    private readonly bool[] maxUnitInPrivateRun = new bool[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];
    private object[]? maxUnitLocks;
    private MaxWorker[] maxWorkers = [];
    private int maxReadyHead, maxReadyTail, maxReadyCount;
    private int maxRunningWorkers, maxLiveWorkers;
    private volatile bool maxStopRequested;
    private long maxFrameStart, maxFrameEnd, maxWallStart, maxWallBudgetTicks, maxWallDeadline;
    private Exception? maxError;

    private object[] EnsureMaxUnitLocks()
    {
        if (maxUnitLocks is not null) return maxUnitLocks;
        var locks = new object[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];
        for (var i = 0; i < locks.Length; i++) locks[i] = new object();
        maxUnitLocks = locks;
        return locks;
    }

    private SliceFrameOutcome TryRunFrameMax(Func<bool> commonFrontier, long requested)
    {
        if (!UseUnrestrainedMax) { AlignAllAtCurrentTime(); return SliceFrameOutcome.Fallback; }
        if (!commonFrontier()) { AlignAllAtCurrentTime(); return SliceFrameOutcome.Suspended; }
        if (!UseUnrestrainedMax) { AlignAllAtCurrentTime(); return SliceFrameOutcome.Fallback; }

        MaxFramesRun++;
        CancelAllCpus();

        var frameStart = checked((requested - 1) * FrameTiming.FrameTicks);
        var frameEnd = checked(requested * FrameTiming.FrameTicks);
        var frameEndTime = LogicalTime.Tick(frameEnd);

        // Dispatch any device events already due at or before LogicalNow.
        while (scheduler.TryPeekNextTime(out var dueNow) && dueNow <= scheduler.LogicalNow)
        {
            scheduler.AdvanceTo(dueNow);
            if (clock.CompletedFrames >= requested)
            {
                AlignAllAtFrameEnd();
                return SliceFrameOutcome.Completed;
            }
        }

        // Deliver the frame's 50 Hz INT pulse cleanly before unrestrained workers start so host scheduling jitter
        // can never skip across the 200-tick (~11 us) IntOn..IntOff pulse window and drop keyboard/timer interrupts.
        var intOn = checked(frameStart + clock.Timing.IntStartTick);
        var intOff = checked(intOn + clock.Timing.IntWidthTicks);
        if (scheduler.Now < intOn && intOn < frameEnd)
        {
            scheduler.AdvanceTo(LogicalTime.Tick(intOn));
            var mainFaulted = Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit);
            if (!mainFaulted && (clock.IntAsserted || main.IntLine || controller.RowInterrupt?.LineAsserted == true) &&
                (main.R.IFF1 || main.Halted))
            {
                StepMainOneInstructionAtCurrentTime();
            }
        }
        if (scheduler.Now < intOff && intOff < frameEnd)
        {
            scheduler.AdvanceTo(LogicalTime.Tick(intOff));
        }

        EnsureMaxUnitLocks();

        maxFrameStart = Math.Max(frameStart, scheduler.Now);
        maxFrameEnd = frameEnd;
        maxWallStart = Stopwatch.GetTimestamp();
        maxWallBudgetTicks = Math.Max(1L, (long)(Stopwatch.Frequency * (Math.Clamp(MaxFrameBudgetMs, 0.5, 250.0) / 1000.0)));
        maxWallDeadline = maxWallStart + maxWallBudgetTicks;
        maxStopRequested = false;
        maxError = null;
        maxReadyHead = maxReadyTail = maxReadyCount = 0;
        maxRunningWorkers = 0;
        Array.Clear(maxCpuQueued);
        Array.Clear(maxCpuRunning);
        Array.Clear(maxUnitInPrivateRun);

        // Seed ready queue with Main (0) if not faulted/halted and all currently runnable side units.
        lock (maxGate)
        {
            TryEnqueueMainLocked();
            EnqueueNewlyRunnableUnitsLocked();
        }

        var workerCount = Math.Max(1, maxParallelThreads);
        if (maxWorkers.Length < workerCount)
        {
            var grown = new MaxWorker[workerCount];
            Array.Copy(maxWorkers, grown, maxWorkers.Length);
            for (var i = maxWorkers.Length; i < workerCount; i++) grown[i] = new MaxWorker(this);
            maxWorkers = grown;
        }

        maxLiveWorkers = workerCount;
        maxDone.Reset();
        for (var i = 0; i < workerCount; i++)
            ThreadPool.UnsafeQueueUserWorkItem(maxWorkers[i], preferLocal: false);

        // Emulation owner thread sleeps at 0% CPU until frame deadline or all CPUs idle for the frame.
        maxDone.Wait();

        if (maxError is { } error)
        {
            maxError = null;
            ExceptionDispatchInfo.Throw(error);
        }

        // Advance scheduler cleanly to frameEnd on the owner thread (fires FrameReady -> off-thread X2 presentation).
        if (frameEndTime > scheduler.LogicalNow)
            scheduler.AdvanceTo(frameEndTime);

        AlignAllAtFrameEnd();
        return SliceFrameOutcome.Completed;
    }

    private long MaxRealTickNow()
    {
        var elapsed = Stopwatch.GetTimestamp() - maxWallStart;
        if (elapsed <= 0) return maxFrameStart;
        if (elapsed >= maxWallBudgetTicks) return maxFrameEnd - 1;
        var span = maxFrameEnd - maxFrameStart;
        if (span <= 1) return maxFrameStart;
        var tick = maxFrameStart + (long)((Int128)elapsed * (span - 1) / maxWallBudgetTicks);
        return Math.Clamp(tick, maxFrameStart, maxFrameEnd - 1);
    }

    private void AdvanceMaxSchedulerToRealTimeLocked()
    {
        var targetTick = MaxRealTickNow();
        var target = LogicalTime.Tick(targetTick);
        if (target > scheduler.LogicalNow)
        {
            scheduler.AdvanceTo(target);
            TryEnqueueMainLocked();
            EnqueueNewlyRunnableUnitsLocked();
        }
    }

    private void EnqueueMaxCpuLocked(ushort id)
    {
        if (maxCpuQueued[id]) return;
        maxCpuQueued[id] = true;
        maxReadyRing[maxReadyTail] = id;
        maxReadyTail = (maxReadyTail + 1) & 31;
        maxReadyCount++;
        Monitor.Pulse(maxGate);
    }

    private ushort DequeueMaxCpuLocked()
    {
        var id = maxReadyRing[maxReadyHead];
        maxReadyHead = (maxReadyHead + 1) & 31;
        maxReadyCount--;
        maxCpuQueued[id] = false;
        maxCpuRunning[id] = true;
        return id;
    }

    private void TryEnqueueMainLocked()
    {
        if (maxCpuQueued[0] || maxCpuRunning[0]) return;
        if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;
        var intLine = main.IntLine || clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true;
        var intOrNmi = main.NmiPendingState || (intLine && (main.R.IFF1 || main.Halted));
        if (main.Halted && !intOrNmi) return;
        EnqueueMaxCpuLocked(0);
    }

    private void EnqueueNewlyRunnableUnitsLocked()
    {
        for (ushort id = 1; id <= UnitCount; id++)
        {
            if (maxCpuQueued[id] || maxCpuRunning[id]) continue;
            var unit = controller.GetUnit(id);
            if (!unit.Runnable || unit.Lifecycle == ExpansionLifecycle.Halted) continue;
            EnqueueMaxCpuLocked(id);
        }
    }

    private void RunMaxWorkerLoop()
    {
        var prevOwner = OwnerDelegation.Enter(owner);
        try
        {
            while (true)
            {
                ushort id;
                lock (maxGate)
                {
                    while (true)
                    {
                        if (maxStopRequested || Stopwatch.GetTimestamp() >= maxWallDeadline)
                        {
                            maxStopRequested = true;
                            Monitor.PulseAll(maxGate);
                            return;
                        }
                        if (maxReadyCount > 0)
                        {
                            id = DequeueMaxCpuLocked();
                            maxRunningWorkers++;
                            break;
                        }
                        if (maxRunningWorkers == 0)
                        {
                            // Every CPU is idle or halted. Check if an intra-frame device event (50 Hz INT, X2, DMA)
                            // can wake Main; otherwise the frame has no more CPU work until frameEnd.
                            AdvanceMaxSchedulerToRealTimeLocked();
                            while (maxReadyCount == 0 &&
                                   scheduler.TryPeekNextTime(out var nextEvt) &&
                                   nextEvt.WholeTicks < maxFrameEnd)
                            {
                                scheduler.AdvanceTo(nextEvt);
                                TryEnqueueMainLocked();
                                EnqueueNewlyRunnableUnitsLocked();
                            }

                            if (maxReadyCount > 0) continue;
                            maxStopRequested = true;
                            Monitor.PulseAll(maxGate);
                            return;
                        }
                        Monitor.Wait(maxGate, 1);
                    }
                }

                try
                {
                    if (id == 0) RunMaxMainStep();
                    else RunMaxUnitStep(id);
                }
                finally
                {
                    lock (maxGate)
                    {
                        maxCpuRunning[id] = false;
                        maxRunningWorkers--;
                        if (!maxStopRequested)
                        {
                            if (id == 0) TryEnqueueMainLocked();
                            else
                            {
                                var u = controller.GetUnit(id);
                                if (u.Runnable && u.Lifecycle != ExpansionLifecycle.Halted && !maxCpuQueued[id] && !maxCpuRunning[id])
                                    EnqueueMaxCpuLocked(id);
                            }
                        }
                        if (maxRunningWorkers == 0 || maxReadyCount > 0 || maxStopRequested)
                            Monitor.PulseAll(maxGate);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Interlocked.CompareExchange(ref maxError, ex, null);
            maxStopRequested = true;
            lock (maxGate) Monitor.PulseAll(maxGate);
        }
        finally
        {
            OwnerDelegation.Exit(prevOwner);
            if (Interlocked.Decrement(ref maxLiveWorkers) == 0)
                maxDone.Set();
        }
    }

    private void RunMaxMainStep()
    {
        MainQuantumBus? bus = null;
        var guarded = false;
        var stopOnEi = false;
        var runPrivate = false;

        lock (maxGate)
        {
            var prevOwner = OwnerDelegation.Enter(owner);
            try
            {
                AdvanceMaxSchedulerToRealTimeLocked();
                if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;
                var intLine = main.IntLine || clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true;
                var intOrNmi = main.NmiPendingState || (intLine && (main.R.IFF1 || main.Halted));
                if (main.Halted && !intOrNmi) return;

                if (!mainIntOrNmiCheck(intOrNmi) && (main.AtInstructionBoundary || main.FrontierUnstarted))
                {
                    bus = quantumBus ??= new MainQuantumBus(this);
                    guarded = bus.Begin();
                    if (MainNextVisible(bus, main.R.PC, allowLocalControl: true, stopOnEi: intLine) >= 0)
                    {
                        if (main.FrontierUnstarted) main.DiscardUnstartedFrontier();
                        stopOnEi = intLine;
                        runPrivate = true;
                    }
                    else
                    {
                        bus.End();
                        bus = null;
                    }
                }

                if (!runPrivate)
                {
                    StepMaxMainBoundaryBurstLocked();
                    return;
                }
            }
            finally
            {
                OwnerDelegation.Exit(prevOwner);
            }
        }

        // Execute Main's private code flat out on this worker thread, concurrently with all side Z80s.
        var stoppedEarly = false;
        var prevExecOwner = OwnerDelegation.Enter(owner);
        try
        {
            stoppedEarly = ExecuteMainUnrestrained(bus!, guarded, stopOnEi, MaxMainChunkInstructions);
        }
        finally
        {
            OwnerDelegation.Exit(prevExecOwner);
            lock (maxGate)
            {
                var prevCommitOwner = OwnerDelegation.Enter(owner);
                try
                {
                    bus!.End();
                    AdvanceMaxSchedulerToRealTimeLocked();
                    mapper.Adopt(main.TStates, scheduler.LogicalNow);
                    if (stoppedEarly && !maxStopRequested && Stopwatch.GetTimestamp() < maxWallDeadline)
                        StepMaxMainBoundaryBurstLocked();
                }
                finally
                {
                    OwnerDelegation.Exit(prevCommitOwner);
                }
            }
        }
    }

    private static bool mainIntOrNmiCheck(bool intOrNmi) => intOrNmi;

    private void StepMaxMainBoundaryBurstLocked()
    {
        var locks = maxUnitLocks!;
        for (var i = 0; i < MaxMainBoundaryBurst; i++)
        {
            if (maxStopRequested || Stopwatch.GetTimestamp() >= maxWallDeadline) return;
            if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;
            var intLine = main.IntLine || clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true;
            var intOrNmi = main.NmiPendingState || (intLine && (main.R.IFF1 || main.Halted));
            if (main.Halted && !intOrNmi) return;

            AdvanceMaxSchedulerToRealTimeLocked();

            // Wait for any concurrently-running side unit only if Main is about to execute a controller port op
            // that might mutate a running unit's state; preserves strict global lock order maxGate -> maxUnitLocks[id].
            var effect = main.PeekNextFrontier();
            if (effect.Kind is FrontierEffectKind.PortRead or FrontierEffectKind.PortWrite &&
                (effect.Address == 0x79fd || effect.Address == 0x7bfd))
            {
                for (ushort u = 1; u <= UnitCount; u++)
                {
                    if (maxUnitInPrivateRun[u])
                    {
                        lock (locks[u]) { }
                    }
                }
            }

            var tBefore = main.TStates;
            StepMainOneInstructionAtCurrentTime();
            EnqueueNewlyRunnableUnitsLocked();
            if (main.TStates == tBefore) return;
            if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;

            intLine = main.IntLine || clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true;
            intOrNmi = main.NmiPendingState || (intLine && (main.R.IFF1 || main.Halted));
            if (main.Halted && !intOrNmi) return;
            if (intOrNmi) continue;
            if (!(main.AtInstructionBoundary || main.FrontierUnstarted)) return;

            // If Main has re-entered private code, stop the boundary burst so it returns to lock-free execution.
            var bus = quantumBus ??= new MainQuantumBus(this);
            var guarded = bus.Begin();
            var nextVis = MainNextVisible(bus, main.R.PC, allowLocalControl: true, stopOnEi: intLine);
            bus.End();
            if (nextVis >= 0) return;
        }
    }

    private bool ExecuteMainUnrestrained(MainQuantumBus bus, bool guarded, bool stopOnEi, int maxInstructions)
    {
        var count = 0;
        var stoppedEarly = false;
        var previous = main.SwapBus(bus);
        bus.AllowMaxInterrupt = true;
        try
        {
            while (count < maxInstructions)
            {
                if ((count & 255) == 0 && (maxStopRequested || Stopwatch.GetTimestamp() >= maxWallDeadline))
                    break;
                if (main.NmiPendingState || (main.IntLine && (main.R.IFF1 || main.Halted))) { stoppedEarly = true; break; }
                var prefixes = MainNextVisible(bus, main.R.PC, allowLocalControl: true, stopOnEi: stopOnEi);
                if (prefixes < 0) { stoppedEarly = true; break; }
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
            bus.AllowMaxInterrupt = false;
            main.SwapBus(previous);
        }
        return stoppedEarly;
    }

    private void RunMaxUnitStep(ushort id)
    {
        ExpansionComputeUnit unit;
        var prepared = false;

        lock (maxGate)
        {
            var prevOwner = OwnerDelegation.Enter(owner);
            try
            {
                unit = controller.GetUnit(id);
                if (!unit.Runnable || unit.Lifecycle == ExpansionLifecycle.Halted) return;
                if (unit.CanBurst && controller.UnitIsolated(id))
                {
                    prepared = Mmu is not null && Mmu.IsMapHolder(id)
                        ? TryPrepareDriverSlice(id, unit)
                        : unit.PrepareSlice();
                }
                if (prepared)
                {
                    maxUnitInPrivateRun[id] = true;
                }
                else
                {
                    AdvanceMaxSchedulerToRealTimeLocked();
                    EnsureUnitPortView(id, unit);
                    DeliverUnitBoundaryInMaxLocked(id, unit);
                    return;
                }
            }
            finally
            {
                OwnerDelegation.Exit(prevOwner);
            }
        }

        // Execute this side Z80 flat out on this worker thread with TurboCore and zero T-state ceiling.
        var ran = 0;
        try
        {
            lock (maxUnitLocks![id])
            {
                ran = unit.ExecuteUnrestrained(MaxUnitChunkInstructions, TurboCore);
            }
        }
        finally
        {
            lock (maxGate)
            {
                maxUnitInPrivateRun[id] = false;
                var prevOwner = OwnerDelegation.Enter(owner);
                try
                {
                    AdvanceMaxSchedulerToRealTimeLocked();
                    unit.FinishUnrestrained(scheduler.Now);
                    if (ran < MaxUnitChunkInstructions && !maxStopRequested &&
                        unit.Runnable && unit.Lifecycle != ExpansionLifecycle.Halted)
                    {
                        EnsureUnitPortView(id, unit);
                        DeliverUnitBoundaryInMaxLocked(id, unit);
                    }
                }
                finally
                {
                    OwnerDelegation.Exit(prevOwner);
                }
            }
        }
    }

    private void DeliverUnitBoundaryInMaxLocked(ushort id, ExpansionComputeUnit unit)
    {
        var epoch = unit.ExecutionEpoch;
        var instructions = 0;
        while (unit.Runnable && unit.ExecutionEpoch == epoch && instructions < MaxUnitBoundaryInstructions)
        {
            if (unit.AtBoundary) unit.AlignToSlice(scheduler.Now);
            while (unit.Runnable && unit.ExecutionEpoch == epoch)
            {
                if (!DispatchUnitEffect(id, unit, unit.NextMasterTick, scheduler.Now)) return;
                if (unit.Retired) break;
            }
            instructions++;
            if (controller.RowInterrupt?.LineAsserted == true) TryEnqueueMainLocked();
            if (!unit.Runnable || unit.ExecutionEpoch != epoch) return;
            if (unit.Lifecycle == ExpansionLifecycle.Halted) return;
            if (unit.CanBurst)
            {
                unit.AlignToSlice(scheduler.Now);
                // Re-entered local/private code after handling a single mailbox port (e.g. RX_REWIND or RX_CLEAR);
                // return promptly so the worker resumes lock-free TurboCore execution.
                break;
            }
        }
        if (unit.Runnable && unit.AtBoundary) unit.AlignToSlice(scheduler.Now);
    }
}
