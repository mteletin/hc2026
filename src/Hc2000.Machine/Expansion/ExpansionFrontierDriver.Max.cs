using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Hc2000.Machine.Io;
using Hc2000.Machine.Timing;
using Hc2000.Z80.Frontier;

namespace Hc2000.Machine.Expansion;

/// <summary>
/// Unrestrained <see cref="MainCpuSpeed.Max"/> execution:
/// every runnable Z80 (Main 0, Compute Units 1..16, Driver Units 17..24) runs flat out on persistent dedicated host
/// worker threads with no T-state ceiling, no burst bounds or rollbacks, and no fixed slice barriers. The 50 Hz video
/// frame, interrupt, X2 display and X3 sound stay tied to real time. Cross-CPU effects (controller, mailboxes, row
/// interrupts, X2/X3) pass through a lightweight gate and are visible immediately whenever the receiver next looks.
/// </summary>
public sealed partial class ExpansionFrontierDriver
{
    private const int MaxMainChunkInstructions = 8192;
    private const int MaxUnitChunkInstructions = 8192;
    private const int MaxMainBoundaryBurst = 64;
    private const int MaxWorkerIdleTimeoutMs = 500;

    /// <summary>Real-time wall-clock budget per 50 Hz frame in <see cref="MainCpuSpeed.Max"/> mode (default 20 ms = 50 Hz).</summary>
    public double MaxFrameBudgetMs { get; set; } = 20.0;

    /// <summary>Total frames executed through unrestrained <see cref="MainCpuSpeed.Max"/> mode (diagnostic/test proof).</summary>
    public long MaxFramesRun { get; private set; }

    internal bool IsMaxClock =>
        mapper.Numerator == MainCpuSpeedInfo.MaxNominalNumerator &&
        mapper.Denominator == MainCpuSpeedInfo.MaxNominalDenominator;

    internal bool UseUnrestrainedMax => IsMaxClock && Bursts && OnM1Fetch is null &&
        (Mmu is null || !Mmu.Faulted(ExpansionMmu.MainUnit));

    private readonly object maxGate = new();
    private readonly ManualResetEventSlim maxStart0 = new(false, spinCount: 0);
    private readonly ManualResetEventSlim maxStart1 = new(false, spinCount: 0);
    private readonly ManualResetEventSlim maxDone = new(false, spinCount: 0);
    private readonly ManualResetEventSlim maxPoolEnded = new(true, spinCount: 0);
    private readonly ushort[] maxReadyRing = new ushort[32];
    private readonly bool[] maxCpuQueued = new bool[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];
    private readonly bool[] maxCpuRunning = new bool[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];
    private readonly bool[] maxUnitInPrivateRun = new bool[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];
    private object[]? maxUnitLocks;
    private int maxPoolState; // 0 = idle, 1 = active dispatch, 2 = stopping
    private int maxPoolWorkerCount;
    private int maxPoolAliveWorkers;
    private int maxGeneration;
    private int maxParkedWorkers;
    private volatile bool maxPoolStopping;
    private int maxReadyHead, maxReadyTail, maxReadyCount;
    private int maxRunningWorkers, maxLiveWorkers;
    private volatile bool maxStopRequested;
    private volatile bool maxMainWantsController;
    private volatile bool maxMainQueued;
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

    private bool MainSleepingOrHalted =>
        main.Halted || main.Z180 is { Sleeping: true } || main.Ez80 is { Sleeping: true };

    private bool MainHasPendingInterrupt(out bool intLine)
    {
        intLine = main.IntLine || clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true;
        return main.NmiPendingState ||
            main.Z180 is { HasPendingInternalInterrupt: true } ||
            (intLine && (main.R.IFF1 || MainSleepingOrHalted));
    }

    private void AcquireMaxPool()
    {
        while (true)
        {
            var state = Interlocked.CompareExchange(ref maxPoolState, 1, 0);
            if (state == 0) return;
            if (state == 2) maxPoolEnded.Wait();
            else Thread.Yield();
        }
    }

    private void EnsureMaxWorkers(int needed)
    {
        if (maxPoolWorkerCount >= needed) return;
        if (maxPoolWorkerCount == 0)
        {
            maxPoolStopping = false;
            maxPoolEnded.Reset();
        }
        var currentGen = Volatile.Read(ref maxGeneration);
        for (var i = maxPoolWorkerCount; i < needed; i++)
        {
            var initialGen = currentGen;
            var workerIndex = i;
            Interlocked.Increment(ref maxPoolAliveWorkers);
            var thread = new Thread(() => RunPersistentMaxWorkerLoop(initialGen))
            {
                IsBackground = true,
                Name = $"HC2000-Max-{workerIndex}"
            };
            thread.Start();
        }
        maxPoolWorkerCount = needed;
    }

    internal void DisposeMaxWorkers()
    {
        while (true)
        {
            var state = Interlocked.CompareExchange(ref maxPoolState, 2, 0);
            if (state == 0) break;
            if (state == 2)
            {
                maxPoolEnded.Wait();
                while (Volatile.Read(ref maxPoolState) != 0) Thread.Yield();
                return;
            }
            Thread.Yield();
        }
        if (maxPoolWorkerCount == 0)
        {
            Volatile.Write(ref maxPoolState, 0);
            return;
        }
        maxPoolStopping = true;
        Interlocked.Increment(ref maxGeneration);
        maxStart0.Set();
        maxStart1.Set();
        maxPoolEnded.Wait();
        while (Volatile.Read(ref maxPoolState) != 0) Thread.Yield();
    }

    private void RunPersistentMaxWorkerLoop(int initialGeneration)
    {
        var seenGen = initialGeneration;
        try
        {
            while (true)
            {
                var spin = new SpinWait();
                var waitEvent = (seenGen & 1) == 0 ? maxStart0 : maxStart1;
                var timedOut = false;
                while (Volatile.Read(ref maxGeneration) == seenGen)
                {
                    if (spin.Count < 8)
                    {
                        spin.SpinOnce(sleep1Threshold: -1);
                    }
                    else
                    {
                        Interlocked.Increment(ref maxParkedWorkers);
                        bool signaled;
                        try
                        {
                            signaled = Volatile.Read(ref maxGeneration) != seenGen || waitEvent.Wait(MaxWorkerIdleTimeoutMs);
                        }
                        finally
                        {
                            Interlocked.Decrement(ref maxParkedWorkers);
                        }
                        if (!signaled && Volatile.Read(ref maxGeneration) == seenGen)
                        {
                            if (Interlocked.CompareExchange(ref maxPoolState, 2, 0) == 0)
                            {
                                if (Volatile.Read(ref maxGeneration) != seenGen)
                                {
                                    Volatile.Write(ref maxPoolState, 0);
                                }
                                else
                                {
                                    maxPoolStopping = true;
                                    Interlocked.Increment(ref maxGeneration);
                                    maxStart0.Set();
                                    maxStart1.Set();
                                    timedOut = true;
                                    break;
                                }
                            }
                        }
                    }
                }
                if (timedOut) break;
                seenGen = Volatile.Read(ref maxGeneration);
                if (maxPoolStopping) break;

                RunMaxWorkerFrame();
            }
        }
        finally
        {
            if (Interlocked.Decrement(ref maxPoolAliveWorkers) == 0)
            {
                maxPoolWorkerCount = 0;
                maxPoolStopping = false;
                maxStart0.Reset();
                maxStart1.Reset();
                maxPoolEnded.Set();
                Volatile.Write(ref maxPoolState, 0);
            }
        }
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
            // If Main had an already-prepared HALT-NOP frontier (or EI delay == 1), the first step retires it
            // and the second step accepts the pending 50 Hz interrupt before IntOff clears the line.
            for (var step = 0; step < 2 && !mainFaulted && MainHasPendingInterrupt(out _); step++)
            {
                StepMainOneInstructionAtCurrentTime();
                mainFaulted = Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit);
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
        maxMainWantsController = false;
        maxMainQueued = false;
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
        if (Volatile.Read(ref maxPoolWorkerCount) > workerCount)
            DisposeMaxWorkers();

        AcquireMaxPool();
        try
        {
            EnsureMaxWorkers(workerCount);
            var prevGen = Volatile.Read(ref maxGeneration);
            var wakeEvent = (prevGen & 1) == 0 ? maxStart0 : maxStart1;
            var nextEvent = (prevGen & 1) == 0 ? maxStart1 : maxStart0;
            nextEvent.Reset();
            maxLiveWorkers = maxPoolWorkerCount;
            maxDone.Reset();
            Interlocked.Increment(ref maxGeneration);
            if (Volatile.Read(ref maxParkedWorkers) > 0)
                wakeEvent.Set();

            // Emulation owner thread sleeps at 0% CPU until frame deadline or all CPUs idle for the frame.
            maxDone.Wait();
        }
        finally
        {
            Volatile.Write(ref maxPoolState, 0);
        }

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
        if (id == 0)
        {
            maxMainQueued = true;
            // Give Main (coordinator) strict priority at the head of the ring so side units never starve it.
            maxReadyHead = (maxReadyHead - 1) & 31;
            maxReadyRing[maxReadyHead] = 0;
        }
        else
        {
            maxReadyRing[maxReadyTail] = id;
            maxReadyTail = (maxReadyTail + 1) & 31;
        }
        maxReadyCount++;
        Monitor.Pulse(maxGate);
    }

    private ushort DequeueMaxCpuLocked()
    {
        var id = maxReadyRing[maxReadyHead];
        maxReadyHead = (maxReadyHead + 1) & 31;
        maxReadyCount--;
        maxCpuQueued[id] = false;
        if (id == 0) maxMainQueued = false;
        maxCpuRunning[id] = true;
        return id;
    }

    private void TryEnqueueMainLocked()
    {
        if (maxCpuQueued[0] || maxCpuRunning[0]) return;
        if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;
        var intOrNmi = MainHasPendingInterrupt(out _);
        if (MainSleepingOrHalted && !intOrNmi) return;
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

    private void RunMaxWorkerFrame()
    {
        var prevOwner = OwnerDelegation.Enter(owner);
        try
        {
            while (true)
            {
                ushort id;
                ExpansionComputeUnit? preparedUnit = null;
                MainQuantumBus? mainBus = null;
                var mainGuarded = false;
                var mainStopOnEi = false;
                var mainRunPrivate = false;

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

                    // Prepare work inside the SAME lock acquisition (eliminates double lock on every step).
                    if (id == 0)
                    {
                        PrepareOrRunMainBoundaryLocked(out mainBus, out mainGuarded, out mainStopOnEi, out mainRunPrivate);
                        if (!mainRunPrivate)
                        {
                            maxCpuRunning[0] = false;
                            maxRunningWorkers--;
                            if (!maxStopRequested) TryEnqueueMainLocked();
                            if (maxRunningWorkers == 0 || maxStopRequested) Monitor.PulseAll(maxGate);
                            continue;
                        }
                    }
                    else
                    {
                        var unit = controller.GetUnit(id);
                        if (!unit.Runnable || unit.Lifecycle == ExpansionLifecycle.Halted)
                        {
                            maxCpuRunning[id] = false;
                            maxRunningWorkers--;
                            if (maxRunningWorkers == 0 || maxStopRequested) Monitor.PulseAll(maxGate);
                            continue;
                        }
                        var prepared = false;
                        if (unit.CanBurst && controller.UnitIsolated(id))
                        {
                            prepared = Mmu is not null && Mmu.IsMapHolder(id)
                                ? TryPrepareDriverSlice(id, unit)
                                : unit.PrepareSlice();
                        }
                        if (prepared)
                        {
                            maxUnitInPrivateRun[id] = true;
                            preparedUnit = unit;
                        }
                        else
                        {
                            AdvanceMaxSchedulerToRealTimeLocked();
                            EnsureUnitPortView(id, unit);
                            DeliverUnitBoundaryInMaxLocked(id, unit);
                            maxCpuRunning[id] = false;
                            maxRunningWorkers--;
                            if (!maxStopRequested && unit.Runnable && unit.Lifecycle != ExpansionLifecycle.Halted && !maxCpuQueued[id])
                                EnqueueMaxCpuLocked(id);
                            if (maxRunningWorkers == 0 || maxStopRequested) Monitor.PulseAll(maxGate);
                            continue;
                        }
                    }
                }

                if (id == 0)
                {
                    var stoppedEarly = false;
                    try
                    {
                        stoppedEarly = ExecuteMainUnrestrained(mainBus!, mainGuarded, mainStopOnEi, MaxMainChunkInstructions);
                    }
                    finally
                    {
                        lock (maxGate)
                        {
                            mainBus!.End();
                            AdvanceMaxSchedulerToRealTimeLocked();
                            mapper.Adopt(main.TStates, scheduler.LogicalNow);
                            if (stoppedEarly && !maxStopRequested && Stopwatch.GetTimestamp() < maxWallDeadline)
                                StepMaxMainBoundaryBurstLocked();
                            maxCpuRunning[0] = false;
                            maxRunningWorkers--;
                            if (!maxStopRequested) TryEnqueueMainLocked();
                            if (maxRunningWorkers == 0 || maxStopRequested) Monitor.PulseAll(maxGate);
                        }
                    }
                }
                else
                {
                    var unit = preparedUnit!;
                    var hitBoundary = false;
                    try
                    {
                        // Run continuously across chunks with ZERO maxGate contention until this side Z80 actually
                        // hits a boundary port/HALT, frame deadline expires, or Main requests controller access.
                        while (true)
                        {
                            int ran;
                            lock (maxUnitLocks![id])
                            {
                                ran = unit.ExecuteUnrestrained(MaxUnitChunkInstructions, TurboCore);
                            }
                            if (ran < MaxUnitChunkInstructions)
                            {
                                hitBoundary = true;
                                break;
                            }
                            if (maxStopRequested || maxMainWantsController || maxMainQueued || Stopwatch.GetTimestamp() >= maxWallDeadline)
                                break;
                        }
                    }
                    finally
                    {
                        lock (maxGate)
                        {
                            maxUnitInPrivateRun[id] = false;
                            AdvanceMaxSchedulerToRealTimeLocked();
                            unit.FinishUnrestrained(scheduler.Now);
                            if (hitBoundary && !maxStopRequested &&
                                unit.Runnable && unit.Lifecycle != ExpansionLifecycle.Halted)
                            {
                                EnsureUnitPortView(id, unit);
                                DeliverUnitBoundaryInMaxLocked(id, unit);
                            }
                            maxCpuRunning[id] = false;
                            maxRunningWorkers--;
                            if (!maxStopRequested && unit.Runnable && unit.Lifecycle != ExpansionLifecycle.Halted && !maxCpuQueued[id])
                                EnqueueMaxCpuLocked(id);
                            if (maxRunningWorkers == 0 || maxStopRequested) Monitor.PulseAll(maxGate);
                        }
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

    private void PrepareOrRunMainBoundaryLocked(out MainQuantumBus? bus, out bool guarded, out bool stopOnEi, out bool runPrivate)
    {
        bus = null;
        guarded = false;
        stopOnEi = false;
        runPrivate = false;

        AdvanceMaxSchedulerToRealTimeLocked();
        if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;
        var intOrNmi = MainHasPendingInterrupt(out var intLine);
        if (MainSleepingOrHalted && !intOrNmi) return;

        if (!intOrNmi && (main.AtInstructionBoundary || main.FrontierUnstarted))
        {
            bus = quantumBus ??= new MainQuantumBus(this);
            guarded = bus.Begin();
            if (MainNextVisible(bus, main.R.PC, allowLocalControl: true, stopOnEi: intLine) >= 0)
            {
                if (main.FrontierUnstarted) main.DiscardUnstartedFrontier();
                stopOnEi = intLine;
                runPrivate = true;
                return;
            }
            bus.End();
            bus = null;
        }

        StepMaxMainBoundaryBurstLocked();
    }

    private void StepMaxMainBoundaryBurstLocked()
    {
        var locks = maxUnitLocks!;
        for (var i = 0; i < MaxMainBoundaryBurst; i++)
        {
            if (maxStopRequested || Stopwatch.GetTimestamp() >= maxWallDeadline) return;
            if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;
            var intOrNmi = MainHasPendingInterrupt(out var intLine);
            if (MainSleepingOrHalted && !intOrNmi) return;

            AdvanceMaxSchedulerToRealTimeLocked();

            // Wait for any concurrently-running side unit ONLY if Main is about to Submit (verb 2) a controller
            // command that might mutate a running unit's state; 0x7bfd data staging and local 0x79fd verbs never
            // touch running side units. Preserves strict global lock order maxGate -> maxUnitLocks[id].
            var effect = main.PeekNextFrontier();
            if (effect.Kind == FrontierEffectKind.PortWrite && effect.Address == 0x79fd && effect.WriteValue == 2)
            {
                maxMainWantsController = true;
                try
                {
                    for (ushort u = 1; u <= UnitCount; u++)
                    {
                        if (maxUnitInPrivateRun[u])
                        {
                            lock (locks[u]) { }
                        }
                    }
                }
                finally
                {
                    maxMainWantsController = false;
                }
            }

            var tBefore = main.TStates;
            StepMainOneInstructionAtCurrentTime();
            EnqueueNewlyRunnableUnitsLocked();
            if (main.TStates == tBefore) return;
            if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return;

            intOrNmi = MainHasPendingInterrupt(out intLine);
            if (MainSleepingOrHalted && !intOrNmi) return;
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
                if ((count & 511) == 0 && (maxStopRequested || Stopwatch.GetTimestamp() >= maxWallDeadline))
                    break;
                if (main.NmiPendingState || main.Z180 is { HasPendingInternalInterrupt: true } ||
                    (main.IntLine && (main.R.IFF1 || MainSleepingOrHalted))) { stoppedEarly = true; break; }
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
