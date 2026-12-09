using Hc2000.Machine.Io;
using Hc2000.Machine.Memory;
using Hc2000.Machine.Timing;
using Hc2000.Z80.Frontier;

namespace Hc2000.Machine.Expansion;

/// <summary>Value snapshots around a main CPU instruction and its first opcode byte. Before is the
/// pre-fetch boundary state (PC is the fetch address; A/BC/DE/HL/SP are what the previous retired
/// instruction left) and After the state the instruction left; Generation is the CPU's
/// LifecycleGeneration at retirement, so a consumer can reject any event whose generation does
/// not continue its own baseline (a reset or restored frontier in between). Matching generations
/// alone do not prove continuity: changing the subscriber or a failed dispatch can omit an instruction
/// without changing the generation.</summary>
public readonly record struct MainInstructionRetirement(Z80.Registers Before, Z80.Registers After,
    byte FirstOpcode, ulong Generation)
{
    public FrontierReturnKind ReturnKind { get; internal init; }
    public ushort? CallTarget { get; internal init; }
}

/// <summary>Experimental owner-thread observation of selected retirement-stream discontinuities.
/// Equality includes the driver instance, live CPU lifecycle generation and driver epoch. It is not
/// a proof of continuity: a previously failed scheduler drain rejects every capture on that
/// scheduler instance (a new machine composes a fresh one), and direct CPU mutation and legacy
/// Step are not covered. An exhausted lifecycle generation also refuses capture. Do not use it
/// alone to authorize a receipt.</summary>
public readonly record struct RetirementContinuity(ExpansionFrontierDriver Driver, ulong Generation, ulong Epoch);

/// <summary>The machine owner dispatches one queued causal effect per runnable CPU, never Step.
/// Scheduler callbacks only commit effects/reconcile future events; they never AdvanceTo.</summary>
public sealed partial class ExpansionFrontierDriver
{
    public const int FirstCpuDeviceId = 1000;
    /// <summary>Composed units: 16 compute + the driver count this composition enabled; device ids FirstCpuDeviceId..FirstCpuDeviceId + UnitCount.</summary>
    public int UnitCount => controller.UnitCount;
    private bool MainInterruptAsserted => clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true;
    private readonly int owner = Environment.CurrentManagedThreadId;
    private readonly DeviceScheduler scheduler;
    private readonly FrameClock clock;
    private CpuTimeMapper mapper;
    private readonly ExpansionController controller;
    private readonly HcMemory memory;
    private readonly PortDecoder ports;
    private readonly Z80.Z80 main;
    private readonly long[] tokens = new long[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];
    // The admitted due of each CPU frontier: integer master ticks for the side units (their own
    // faithful clock), the exact logical time for the main CPU (any admitted rate).
    private readonly LogicalTime[] due = new LogicalTime[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];
    private readonly ulong[] epochs = new ulong[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];
    private readonly CpuPortView mainPorts;
    private readonly CpuPortView?[] unitPorts = new CpuPortView?[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];
    private readonly ulong[] viewEpochs = new ulong[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];
    private readonly ulong[] viewOwnerEpochs = new ulong[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];
    private readonly ulong[] viewIncarnations = new ulong[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];

    /// <summary>The X0 shared platform composed on top of this expansion (host composition only).</summary>
    private ExpansionX0? x0;
    public ExpansionX0? X0
    {
        get => x0;
        set { x0 = value; controller.Services = value?.Services; }
    }

    internal ExpansionX2Card? X2 { get; set; }
    internal ExpansionX3Card? X3 { get; set; }
    internal ExpansionX4Card? X4 { get; set; }
    /// <summary>The row's mouse (hc2000-mouse), when the composition fitted one.</summary>
    internal ExpansionMouse? Mouse => controller.Mouse;
    internal ExpansionGameLink? GameLink => controller.GameLink;
    internal ExpansionWorldCard? WorldCard => controller.WorldCard;

    /// <summary>The expansion arena (host composition only): managed arena accesses use the
    /// holder's current rights, so a page the holder no longer owns faults.</summary>
    public ExpansionArena? Arena { get; set; }

    /// <summary>The full-X5 managed map (host composition only, X5 profile only; null = the
    /// compatibility profile whose main path is the faithful projection verbatim). When composed,
    /// the main and driver units route their memory through their managed slots; a denial records
    /// the holder's fault and pauses it BEFORE its bus effect (the effect is never committed).</summary>
    public ExpansionMmu? Mmu { get; set; }
    /// <summary>Observes the fetch address and copied CPU state before the M1 frontier commits.</summary>
    private Action<ushort, Z80.Registers, long>? onM1Fetch;
    public Action<ushort, Z80.Registers, long>? OnM1Fetch
    {
        get => onM1Fetch;
        set { VerifyOwner(); RefuseHostControlInReceiptSection(); onM1Fetch = value; }
    }
    private Action<MainInstructionRetirement>? retirementSubscriber;
    private ulong retirementVersion, pendingGeneration;
    private ulong retirementContinuityEpoch;
    private bool retirementContinuityPoisoned;
    private bool retirementPending;
    private Z80.Registers retirementBefore;
    private byte retirementOpcode;

    /// <summary>Single owner-thread subscriber for instructions driven by this scheduler. Replacing
    /// or detaching it (an assignment of a different delegate) discards any partial instruction and
    /// breaks the <see cref="CaptureContinuity"/> stream; reassigning the same delegate is a no-op. The
    /// CPU's LifecycleGeneration is sampled when a partial opens and again at retirement; if it changed
    /// in between (a frontier restore) the partial is dropped and no retirement is emitted. Direct
    /// external CPU mutation, Step, and a mid-flight Reset() of the admitted main CPU (the driver
    /// refuses a desynced admitted frontier; a host reset composes a fresh Z80) are outside this
    /// contract.</summary>
    public Action<MainInstructionRetirement>? MainInstructionRetired
    {
        get { VerifyOwner(); return retirementSubscriber; }
        set
        {
            VerifyOwner();
            RefuseHostControlInReceiptSection();
            if (ReferenceEquals(retirementSubscriber, value)) return;
            retirementSubscriber = value; retirementVersion++; retirementPending = false;
            BreakContinuity();
        }
    }

    /// <summary>Captures the retirement-stream continuity stamp at a quiescent owner boundary: the
    /// scheduler must not be advancing, so a re-entrant capture from a retirement callback or any
    /// device handler is refused. A poisoned stream (epoch overflow) refuses to capture. A changed
    /// stamp invalidates attribution; an unchanged stamp alone does not establish continuity.</summary>
    public RetirementContinuity CaptureContinuity()
    {
        VerifyOwner();
        if (receiptSectionRefusalLatched) throw new InvalidOperationException("The receipt section was refused.");
        if (main.OwnershipViolationLatched) throw new InvalidOperationException("The CPU's ownership was violated; continuity cannot be captured.");
        if (scheduler.Advancing) throw new InvalidOperationException("Retirement continuity captures only at a quiescent owner boundary.");
        if (scheduler.DrainOwnershipViolated) throw new InvalidOperationException("The scheduler's ownership was violated.");
        if (scheduler.DrainFailed) throw new InvalidOperationException("The scheduler previously failed while draining; retirement continuity cannot be captured.");
        if (main.LifecycleGenerationExhausted) throw new InvalidOperationException("The CPU lifecycle generation is exhausted; retirement continuity cannot be captured.");
        if (retirementContinuityPoisoned) throw new InvalidOperationException("The retirement continuity stream is permanently invalidated.");
        return new(this, main.LifecycleGeneration, retirementContinuityEpoch);
    }

    private void BreakContinuity()
    {
        if (retirementContinuityPoisoned) return;
        try { retirementContinuityEpoch = checked(retirementContinuityEpoch + 1); }
        catch (OverflowException) { retirementContinuityPoisoned = true; }
    }

    /// <summary>Compute units run bursts on the plain core, side by side on host threads, and a steadily halted main skips
    /// its halt cycles (hc2000-fast-emulation, doc design). On by default: nothing a guest sees depends on it (the
    /// equivalence test runs both ways); false runs the frontier model alone, the reference.</summary>
    public bool Bursts { get; set; } = true;
    /// <summary>At 140 and 280 MHz the side compute units run on the turbo core (hc2000-z80-turbo-core);
    /// true by default, false falls back to the exact interpreter burst core.</summary>
    public bool TurboCore { get; set; } = true;
    /// <summary>The most instructions one burst runs.</summary>
    public int BurstInstructions { get; set; } = 1 << 20;
    /// <summary>A ready unit's burst runs on a host thread while the owner goes on with the rest of the machine; the owner
    /// takes it back only when the machine's order reaches the burst's progress or something touches the unit
    /// (hc2000-fast-emulation, asynchronous bursts). False runs each round of bursts to its end before going on (the
    /// earlier way); a guest sees the same either way.</summary>
    public bool AsyncBursts { get; set; } = true;

    /// <summary>How many bursts have run on a worker since this driver was made (tests read it to see the path ran).</summary>
    public long AsyncFlights { get; private set; }

    // A burst running on a host thread: reusable per-unit IThreadPoolWorkItem (zero allocation per flight) that pulses
    // flightSignal whenever its bound advances or the burst finishes, so LandOrWait/Await block instead of spinning.
    private sealed class Flight(ExpansionComputeUnit unit, ushort id, ManualResetEventSlim signal) : IThreadPoolWorkItem
    {
        public readonly ExpansionComputeUnit Unit = unit;
        public readonly ushort Id = id;
        private readonly ManualResetEventSlim signal = signal;
        private long horizon;
        private int max;
        private bool turbo;
        private volatile bool done;
        public Exception? Error;
        public bool Done => done;
        public void Reset(long horizonTick, int maxInstructions, bool turboCore)
        {
            horizon = horizonTick;
            max = maxInstructions;
            turbo = turboCore;
            Error = null;
            done = false;
        }
        public void Execute()
        {
            try { Unit.ExecuteBurst(horizon, max, turbo); }
            catch (Exception error) { Error = error; }
            finally { done = true; signal.Set(); }
        }
    }
    private readonly ManualResetEventSlim flightSignal = new(false, spinCount: 0);
    private readonly Flight[] unitFlights = new Flight[1 + ExpansionArena.ComputeCount];
    private readonly Flight?[] flights = new Flight?[1 + ExpansionArena.ComputeCount];
    private int inFlight;
    // The exact time of the event being dispatched: a controller operation the main performs happens at it.
    private LogicalTime dispatchTime;
    // The tick the frame being run ends at (0 outside TryRunFrame): a burst ends before it, so the unit is where the
    // frontier model has it whenever a frame is complete (a snapshot, a host look at the machine).
    private long burstHorizon;
    // Units CatchUp rolled back during the current dispatch (see Synchronize).
    private readonly bool[] caughtUp = new bool[1 + ExpansionArena.ComputeCount + ExpansionArena.DriverCount];

    public ExpansionFrontierDriver(DeviceScheduler scheduler, FrameClock clock, CpuTimeMapper mapper,
        ExpansionController controller, HcMemory memory, PortDecoder ports, Z80.Z80 main)
    {
        ArgumentNullException.ThrowIfNull(scheduler); ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(mapper); ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(memory); ArgumentNullException.ThrowIfNull(ports); ArgumentNullException.ThrowIfNull(main);
        if (scheduler.Now != 0 || main.TStates != 0 || mapper.CpuTStates != 0)
            throw new ArgumentException("Compose the initial expansion frontier at a fresh epoch.");
        this.scheduler = scheduler; this.clock = clock; this.mapper = mapper; this.controller = controller;
        this.memory = memory; this.ports = ports; this.main = main;
        main.ClaimOwnership();
        clock.InterruptChanged += ApplyClockInterrupt;
        mainPorts = ports.CreateView(controller.MainOrigin);
        controller.BeforeUnitOperation = CatchUp;
        controller.UnitTouched = id => { burstCandidates |= 1u << id; syncDirty |= 1u << id; };
        for (ushort id = 1; id <= ExpansionArena.ComputeCount && id <= UnitCount; id++)
            unitFlights[id] = new Flight(controller.GetUnit(id), id, flightSignal);
        for (ushort id = 0; id <= UnitCount; id++)
        {
            var captured = id;
            scheduler.RegisterDevice(FirstCpuDeviceId + id, e => Dispatch(captured, e));
        }
        Synchronize();
    }

    /// <summary>Owner composition/host controls may reconcile at the current common frontier.
    /// Ordinary root requests reconcile in the same main CPU callback, before later unit IDs.</summary>
    public void Synchronize()
    {
        VerifyOwner();
        RefuseHostControlInReceiptSection();
        ReconcileFrontiers();
    }

    // Keep dispatch reconciliation distinct from the host control entry point.
    private void ReconcileFrontiers()
    {
        syncDirty = 0;
        syncedOwnership = controller.OwnershipEpoch; syncedIncarnation = controller.PortIncarnation;
        for (ushort id = 0; id <= UnitCount; id++) SynchronizeOne(id);
    }

    // The CPUs whose frontier may have moved since they were last scheduled (bit = id): the one an event was dispatched
    // for, those an operation touched (controller.UnitTouched), bursts that landed. Nothing else moves a CPU's frontier
    // between two looks but host operations and ownership changes, after which every CPU is looked at (Synchronize).
    private uint syncDirty;
    private ulong syncedOwnership, syncedIncarnation;

    /// <summary>Checks, after each incremental look, that a whole one would change nothing: on in Debug builds and where
    /// <see cref="VerifySynchronizeByDefault"/> is set (the machine's tests set it for every driver they make).</summary>
    internal bool VerifySynchronize { get; set; } = VerifySynchronizeByDefault;

    internal static bool VerifySynchronizeByDefault { get; set; } =
#if DEBUG
        true;
#else
        false;
#endif

    /// <summary>Synchronize for the CPUs that may have moved (the main always: one entry), instead of all 25 after every
    /// event (hc2000-fast-emulation: it was the owner's largest single cost once ports stopped ending quanta).</summary>
    private void SynchronizeChanged()
    {
        if (syncedOwnership != controller.OwnershipEpoch || syncedIncarnation != controller.PortIncarnation) { ReconcileFrontiers(); return; }
        var dirty = syncDirty | 1u;
        while (dirty != 0)
        {
            syncDirty = 0;
            for (; dirty != 0; dirty &= dirty - 1)
            {
                var id = (ushort)System.Numerics.BitOperations.TrailingZeroCount(dirty);
                if (id <= UnitCount) SynchronizeOne(id);
            }
            dirty = syncDirty;   // a catch-up replay may touch more
        }
        if (VerifySynchronize) VerifySynchronized();
    }

    private void VerifySynchronized()
    {
        for (ushort id = 0; id <= UnitCount; id++)
        {
            if (id is > 0 and <= ExpansionArena.ComputeCount && flights[id] is not null) continue;
            var unit = id == 0 ? null : controller.GetUnit(id);
            var runs = unit is null ? !(Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) : unit.Runnable;
            var epoch = unit?.ExecutionEpoch ?? controller.MainOrigin.Epoch;
            if (tokens[id] != 0 != runs || caughtUp[id] || runs && (epochs[id] != epoch || due[id] !=
                (unit is null ? mapper.ExactTimeAt(main.PeekNextFrontier(frontierSectionAuthority).AtCpuTState) : LogicalTime.Tick(unit.NextMasterTick))))
                throw new InvalidOperationException($"CPU {id}'s frontier moved without being looked at.");
        }
    }

    private void SynchronizeOne(ushort id)
    {
        while (true)
        {
            // A unit whose burst is in flight is the burst's thread's: its next frontier is scheduled when it lands.
            if (id is > 0 and <= ExpansionArena.ComputeCount && flights[id] is not null) return;
            var unit = id == 0 ? null : controller.GetUnit(id);
            if (unit is not null && !unit.Runnable) { caughtUp[id] = false; Cancel(id); return; }
            // A faulted main stays at its uncommitted denial: no future frontier until the host
            // machine reset (fresh Z80 frontier) plus the root fault clear (controller RESET).
            if (id == 0 && Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) { Cancel(0); return; }
            var epoch = unit?.ExecutionEpoch ?? controller.MainOrigin.Epoch;
            if (id != 0 && (viewEpochs[id] != epoch || viewOwnerEpochs[id] != controller.OwnershipEpoch ||
                viewIncarnations[id] != controller.PortIncarnation))
            {
                unitPorts[id] = ports.CreateView(new(id, epoch, id <= ExpansionArena.ComputeCount ? CpuPortRole.Compute : CpuPortRole.Driver,
                    controller.OwnershipEpoch, controller.PortIncarnation));
                viewEpochs[id] = epoch; viewOwnerEpochs[id] = controller.OwnershipEpoch;
                viewIncarnations[id] = controller.PortIncarnation;
            }
            long tick; LogicalTime exact;
            if (unit is null)
            {
                // Main frontier at its exact logical time (floor + fraction), any admitted rate;
                // at faithful 5/1 the fraction is zero and this is the legacy integer tick.
                exact = mapper.ExactTimeAt(main.PeekNextFrontier(frontierSectionAuthority).AtCpuTState);
                tick = exact.WholeTicks;
            }
            else
            {
                // Side units keep their own faithful clock; the main rate never accelerates them.
                tick = unit.NextMasterTick;
                exact = LogicalTime.Tick(tick);
            }
            if (!caughtUp[id] && tokens[id] != 0 && epochs[id] == epoch && due[id] == exact) return;
            Cancel(id);
            if (unit is not null && caughtUp[id] && exact <= scheduler.LogicalNow)
            {
                // A unit rolled back and replayed to just before the main's operation (CatchUp) may have its next effect
                // at this very time, ordered after the main's (a higher device id). That effect is private (it lies in the
                // rolled-back burst's window), so committing it now, right after the operation, is the frontier model's
                // result; then the unit is scheduled as usual.
                try
                {
                    while (unit.Runnable && unit.ExecutionEpoch == epoch && LogicalTime.Tick(unit.NextMasterTick) <= scheduler.LogicalNow)
                        if (!DispatchUnitEffect(id, unit, unit.NextMasterTick)) break;
                }
                finally { caughtUp[id] = false; }
                continue;   // and look at it again
            }
            caughtUp[id] = false;
            if (exact <= scheduler.LogicalNow) throw new InvalidOperationException("A new CPU frontier must be strictly future.");
            due[id] = exact; epochs[id] = epoch;
            tokens[id] = scheduler.ScheduleCpu(tick, FirstCpuDeviceId + id, exact);
            return;
        }
    }
    /// <summary>One bus effect of side unit <paramref name="id"/> at <paramref name="dueTick"/>: performed, committed, its
    /// lifecycle change raised on the row (compute units), acknowledged. False when a map denial left it uncommitted.</summary>
    private bool DispatchUnitEffect(ushort id, ExpansionComputeUnit unit, long dueTick, long? portTick = null)
    {
        var effect = unit.PeekNextFrontier();
        var view = unitPorts[id] ?? throw new InvalidOperationException("Missing current unit port binding.");
        var accessTick = portTick ?? dueTick;
        var value = (byte)0; var commit = true;
        if (effect.Kind is FrontierEffectKind.M1Read or FrontierEffectKind.MemoryRead)
            commit = UnitRead(unit, effect.Address, effect.Kind == FrontierEffectKind.M1Read, out value);
        else if (effect.Kind == FrontierEffectKind.PortRead) value = view.Read(effect.Address, accessTick);
        else if (effect.Kind == FrontierEffectKind.InterruptAck) value = PortDecoder.IntVector();
        if (effect.Kind == FrontierEffectKind.MemoryWrite && !UnitWrite(unit, effect.Address, effect.WriteValue)) commit = false;
        if (effect.Kind == FrontierEffectKind.PortWrite) view.Write(effect.Address, effect.WriteValue, accessTick);
        // A map denial faults the driver at its uncommitted effect (no bus effect, no value).
        if (!commit) return false;
        var before = unit.Lifecycle;
        unit.CommitFrontier(value, dueTick);
        // 7F9D reports compute unit lifecycle transitions only; driver IDs 17-24 are not
        // representable in the row interrupt contract and their lifecycle remains internal.
        // A side process's OUTPUT (hc2000-side-processes): delivered when the instruction retires, the unit runs on at once
        // when its page had room.
        if (id <= ExpansionArena.ComputeCount && unit.Lifecycle == ExpansionLifecycle.WaitingOutput && before != unit.Lifecycle)
            controller.DeliverOutput(unit, dueTick);
        // An attached unit's done and mailbox wait go to the row's process queue instead.
        if (id <= ExpansionArena.ComputeCount && unit.Lifecycle != before && !controller.RaiseProcessLifecycle(unit, dueTick))
        {
            switch (unit.Lifecycle)
            {
                case ExpansionLifecycle.Halted:
                case ExpansionLifecycle.ServiceIdle:
                    controller.RowInterrupt?.Raise(ExpansionRowInterruptSource.UnitDone, unit.Id);
                    break;
                case ExpansionLifecycle.WaitingMailbox:
                    controller.RowInterrupt?.Raise(ExpansionRowInterruptSource.UnitMailboxWait, unit.Id);
                    break;
            }
        }
        controller.AcknowledgeFrontier(id, dueTick);
        return true;
    }

    /// <summary>A halted main with its INT line low repeats identical halt cycles (a read of PC, 4 T-states, one refresh)
    /// until an event raises a line: the frame clock's INT, a row source (a unit, a DMA, a Present), an NMI. Nothing can
    /// raise one before the next queued event, so every halt cycle that ends before it is committed at once
    /// (hc2000-fast-emulation, the main CPU). The halt cycles' reads of PC have no effect. Run from the frame loop, not
    /// inside an event: the scheduler then lands on the main's new time, so guest time, the CPU's clock and the
    /// scheduler agree (a snapshot's save boundary, a speed switch's safe boundary). True when it skipped.</summary>
    private bool SkipMainHalt()
    {
        if (tokens[0] == 0 || !main.SteadyHalt || main.IntLine || clock.IntAsserted || controller.RowInterrupt?.LineAsserted == true) return false;
        if (Mmu is not null && Mmu.Faulted(ExpansionMmu.MainUnit)) return false;
        Cancel(0);
        if (!scheduler.TryPeekNextTime(out var next)) { SynchronizeChanged(); return false; }
        next = CapAtFlights(next);
        var start = main.TStates;
        var haltT = (long)main.HaltCycleTStates;
        // The largest n whose n-th halt cycle still ends strictly before the next event.
        long low = 0, high = 1;
        while (mapper.ExactTimeAt(checked(start + haltT * high)) < next) { low = high; high = checked(high * 2); }
        while (high - low > 1)
        {
            var mid = low + (high - low) / 2;
            if (mapper.ExactTimeAt(checked(start + haltT * mid)) < next) low = mid; else high = mid;
        }
        if (low < 2) { SynchronizeChanged(); return false; }
        main.SkipHaltCycles(low);
        LandMainAtItsTime();
        return true;
    }

    /// <summary>After the main ran ahead of the scheduler on its own (a halt skip, a quantum), strictly before the next
    /// event: the mapper takes its T-states and the scheduler lands on their exact time (no event lies in between, so
    /// nothing is dispatched); then its next frontier is scheduled.</summary>
    private void LandMainAtItsTime()
    {
        mapper.Map(main.TStates);
        scheduler.AdvanceTo(mapper.ExactTime());
        SynchronizeChanged();
    }

    private readonly List<ExpansionComputeUnit> ready = [];
    // Units whose readiness may have changed since RunReadyBursts last looked (bit = unit id): an event of theirs was
    // dispatched, or an operation touched them. Scanning only these keeps a busy main's loop cheap.
    private uint burstCandidates = ~0u;

    /// <summary>The compute units that can burst now: Running at an instruction boundary (their next effect, an
    /// instruction start, is scheduled but not yet dispatched), isolated (no lent page, exchange or pending operation),
    /// not map holders, and due before the frame's end. Starting a unit's burst here instead of at its last retire
    /// gives the same result, since nothing of it happened in between. Units' bursts run side by side on host threads
    /// (each touches only its own core and pages); the owner thread opens and closes them. True when any ran, so the
    /// frame loop takes its next event again.</summary>
    private bool RunReadyBursts()
    {
        if (burstCandidates == 0) return false;
        ready.Clear();
        var candidates = burstCandidates;
        burstCandidates = 0;
        for (ushort id = 1; id <= ExpansionArena.ComputeCount && id <= UnitCount; id++)
        {
            if ((candidates & (1u << id)) == 0 || tokens[id] == 0 || flights[id] is not null) continue;
            var unit = controller.GetUnit(id);
            if (!unit.CanBurst || due[id].WholeTicks >= burstHorizon || (Mmu is not null && Mmu.IsMapHolder(id)) || !controller.UnitIsolated(id))
                continue;
            if (unit.PrepareBurst()) ready.Add(unit);
        }
        if (ready.Count == 0) return false;
        var horizon = burstHorizon; var max = BurstInstructions;
        if (AsyncBursts)
        {
            // Each to a host thread; its scheduled frontier is withdrawn until it lands (LandOrWait, CatchUp, JoinFlights).
            foreach (var unit in ready)
            {
                var id = unit.Id;
                unit.SeedBurstBound(due[id].WholeTicks, flightSignal);
                Cancel(id);
                var flight = unitFlights[id];
                flight.Reset(horizon, max, TurboCore);
                flights[id] = flight; inFlight++; AsyncFlights++;
                ThreadPool.UnsafeQueueUserWorkItem(flight, preferLocal: false);
            }
            return true;
        }
        if (ready.Count == 1) ready[0].ExecuteBurst(horizon, max, TurboCore);
        else Parallel.ForEach(ready, unit => unit.ExecuteBurst(horizon, max, TurboCore));
        var ran = false;
        foreach (var unit in ready) { ran |= unit.FinishBurst() > 0; syncDirty |= 1u << unit.Id; }
        if (ran) SynchronizeChanged();
        return ran;
    }

    /// <summary>Brings every unit whose burst ran past the machine's present back to the frontier model's place there: it
    /// is rolled back and replayed on the frontier path up to now, as before a main operation on it (CatchUp). A snapshot
    /// taken between events then finds no unit ahead of the scheduler (a save in the middle of a frame met units already at
    /// the frame's end and was refused). Returns whether a unit was settled. Owner thread, between events.</summary>
    public bool SettleBursts()
    {
        VerifyOwner();
        var landed = inFlight > 0;
        JoinFlights();
        var now = scheduler.LogicalNow;
        var saved = dispatchTime;
        var settled = false;
        dispatchTime = now;
        try
        {
            for (ushort id = 1; id <= ExpansionArena.ComputeCount && id <= UnitCount; id++)
            {
                if (controller.GetUnit(id).BurstEndTick is not { } end || LogicalTime.Tick(end) <= now) continue;
                CatchUp(id);
                burstCandidates |= 1u << id;
                settled = true;
            }
        }
        finally { dispatchTime = saved; }
        if (settled || landed) Synchronize();
        return settled;
    }

    /// <summary>Before the main's controller operation on unit <paramref name="id"/> (at <see cref="dispatchTime"/>):
    /// a burst that ran up to or past that time is rolled back and the unit replayed on the frontier path up to just
    /// before it, so the operation meets the unit exactly where the frontier model has it. Its effects in that window
    /// are private (a burst runs only private instructions), so the replay commits them without the scheduler.</summary>
    private void CatchUp(ushort id)
    {
        if (id == 0 || id > ExpansionArena.ComputeCount) return;
        if (flights[id] is { } flight) Land(Await(flight));   // the burst's thread gives the unit back first
        var unit = controller.GetUnit(id);
        if (unit.BurstEndTick is not { } end) return;
        if (LogicalTime.Tick(end) < dispatchTime) { unit.CloseBurst(); return; }
        unit.RollbackBurst();
        caughtUp[id] = true;
        while (unit.Runnable && LogicalTime.Tick(unit.NextMasterTick) < dispatchTime)
            if (!DispatchUnitEffect(id, unit, unit.NextMasterTick)) break;
    }

    private void Cancel(ushort id)
    {
        if (tokens[id] == 0) return;
        scheduler.Cancel(tokens[id]); scheduler.InvalidateDevice(FirstCpuDeviceId + id);
        tokens[id] = 0; epochs[id] = 0; due[id] = default;
    }
    /// <summary>Installs the mapper a runtime speed switch built and anchored at the committed boundary
    /// (see <c>Machine.SetMainCpuTarget</c>): the main frontier is re-queued at its new exact logical time,
    /// side units keep their own faithful integer ticks, and pending device events stay admitted.</summary>
    /// <summary>The side Z80s on the machine's previous clock follow its new one (see ExpansionController.FollowMachineClock).</summary>
    internal void FollowMachineClock(MainCpuSpeed from, MainCpuSpeed to) { VerifyOwner(); controller.FollowMachineClock(from, to); }

    internal void InstallMapper(CpuTimeMapper next)
    {
        VerifyOwner();
        RefuseHostControlInReceiptSection();
        ArgumentNullException.ThrowIfNull(next);
        mapper = next;
        Synchronize();
    }
    private void Dispatch(ushort id, DeviceEvent item)
    {
        try { DispatchCore(id, item); }
        catch { BreakContinuity(); throw; }
    }

    private void DispatchCore(ushort id, DeviceEvent item)
    {
        VerifyOwner();
        var itemTime = item.DueTime is { } exact ? exact : LogicalTime.Tick(item.DueTick);
        if (tokens[id] != item.InsertionSequence || due[id] != itemTime || item.Phase != EventPhase.Cpu || item.Kind != 0)
            throw new InvalidOperationException("CPU queue identity differs from its admitted frontier.");
        tokens[id] = 0; due[id] = default;
        Action<MainInstructionRetirement>? notify = null;
        MainInstructionRetirement retirement = default;
        syncDirty |= 1u << id;
        dispatchTime = itemTime;
        // A unit's own next event is after its burst: the machine's order has caught up with it.
        if (id != 0) { controller.GetUnit(id).CloseBurst(); burstCandidates |= 1u << id; }
        if (id == 0)
        {
            if (retirementPending && pendingGeneration != main.LifecycleGeneration) retirementPending = false;
            var effect = main.PeekNextFrontier(frontierSectionAuthority);
            if (mapper.ExactTimeAt(effect.AtCpuTState) != itemTime) throw new InvalidOperationException("Main CPU clock mismatch.");
            var ownedSection = frontierSectionAuthority is not null;
            if (ownedSection && !ownedFrame && (retirementSubscriber is not null || OnM1Fetch is not null))
                throw new InvalidOperationException("Observers are not admitted to the receipt section.");
            var collector = attributionCollector;
            var start = ((ownedSection && !ownedFrame) || retirementSubscriber is not null || collector is not null) &&
                effect.Kind == FrontierEffectKind.M1Read && effect.InstructionStart;
            var before = start ? main.R : default;
            var generation = main.LifecycleGeneration;
            var version = retirementVersion;
            try
            {
                var value = (byte)0; var commit = true;
                MemoryLocation? location = null;
                if (effect.Kind is FrontierEffectKind.M1Read or FrontierEffectKind.MemoryRead)
                    commit = MainRead(effect.Address, effect.Kind == FrontierEffectKind.M1Read, out value, out location);
                else if (effect.Kind == FrontierEffectKind.PortRead) value = mainPorts.Read(effect.Address, item.DueTick);
                else if (effect.Kind == FrontierEffectKind.InterruptAck) value = PortDecoder.IntVector();
                if (effect.Kind == FrontierEffectKind.MemoryWrite && !MainWrite(effect.Address, effect.WriteValue, out location)) commit = false;
                if (effect.Kind == FrontierEffectKind.PortWrite) mainPorts.Write(effect.Address, effect.WriteValue, item.DueTick);
                // A denial keeps the main frontier at its uncommitted effect: no bus effect, no value.
                if (commit)
                {
                    if (start) collector?.Start(this, before, item.DueTick);
                    if (collector is not null && effect.Kind is FrontierEffectKind.MemoryRead or FrontierEffectKind.MemoryWrite)
                    {
                        var write = effect.Kind == FrontierEffectKind.MemoryWrite;
                        collector.Access(new(effect.Address, write ? effect.WriteValue : value, location, write));
                    }
                    if (effect.Kind == FrontierEffectKind.M1Read) OnM1Fetch?.Invoke(effect.Address, main.R, main.TStates);
                    mapper.Map(effect.AtCpuTState);
                    // The machine INT line is the frame clock OR the expansion row (contract 2),
                    // read at this effect's tick; the frontier model gets the line here, not from
                    // the edge events that drive the non-frontier CPU.
                    var result = main.CommitFrontier(frontierSectionAuthority, value, MainInterruptAsserted);
                    if (generation != main.LifecycleGeneration || version != retirementVersion) retirementPending = false;
                    else
                    {
                        if (start) { retirementBefore = before; retirementOpcode = value; pendingGeneration = generation; retirementPending = true; }
                        if (result.Retired && retirementPending)
                        {
                            retirement = new(retirementBefore, main.R, retirementOpcode, main.LifecycleGeneration)
                            { ReturnKind = result.ReturnKind, CallTarget = result.CallTarget };
                            collector?.Retire(retirement);
                            if (ownedSection && !ownedFrame) sectionRetirement = retirement;
                            else notify = retirementSubscriber;
                            retirementPending = false;
                        }
                    }
                }
                else { retirementPending = false; BreakContinuity(); }
            }
            catch { retirementPending = false; throw; }
        }
        else
        {
            var unit = controller.GetUnit(id);
            if (!unit.Runnable || epochs[id] != unit.ExecutionEpoch) throw new InvalidOperationException("A stale unit event reached dispatch.");
            // A unit faster than the master tick (28 and 280 MHz: 0.625 and 0.0625 ticks a T-state) has several bus
            // effects inside one tick. They share the tick (NextMasterTick's ceiling boundary), so they are committed here,
            // in order, until the unit's next effect is strictly future or it stops; scheduling one of them at the current
            // tick is refused (Synchronize), which crashed every frame of a 28 MHz unit. Slower units never take a second
            // turn: at 14 MHz and below consecutive effects are more than one tick apart.
            var epoch = unit.ExecutionEpoch;
            do
            {
                if (!DispatchUnitEffect(id, unit, item.DueTick)) return;
            }
            while (unit.Runnable && unit.ExecutionEpoch == epoch && unit.NextMasterTick == item.DueTick);
        }
        SynchronizeChanged();
        notify?.Invoke(retirement);
    }

    // Full-X5 managed main/driver path (design section 5; the compatibility profile never composes
    // the Mmu, so every guard below is absent there and the faithful path is byte-identical). A
    // denial is recorded by the engine and pauses the holder BEFORE any bus effect: no read value,
    // no write, no commit; the frontier stays at its uncommitted effect.
    private MemoryLocation? LegacyAttributionLocation(ushort address)
    {
        var location = memory.Resolve(address);
        return location.Store == MemoryStore.Ram && location.Writable ? location : null;
    }

    private bool MainRead(ushort address, bool m1, out byte value, out MemoryLocation? location)
    {
        location = null;
        value = (byte)0;
        if (Mmu is null)
        {
            if (!m1 && attributionCollector is not null) location = LegacyAttributionLocation(address);
            value = m1 ? memory.ReadM1(address) : memory.Read(address);
            return true;
        }
        if (!Mmu.TryResolve(ExpansionMmu.MainUnit, address, m1 ? ExpansionSlotCaps.Execute : ExpansionSlotCaps.Read, out var r)) return false;
        switch (r.Kind)
        {
            case ExpansionSlotKind.Legacy:
                if (!m1 && attributionCollector is not null) location = LegacyAttributionLocation(address);
                value = m1 ? memory.ReadM1(address) : memory.Read(address); return true; // faithful semantics verbatim
            case ExpansionSlotKind.BaseRam:
                if (!m1 && attributionCollector is not null) location = new(MemoryStore.Ram, ManagedOffset(r), true);
                value = memory.BaseRamRead(ManagedOffset(r)); return true;
            case ExpansionSlotKind.Arena:
                if (!Arena!.MainCanMap((ushort)r.Target))
                { Mmu.RecordFault(ExpansionMmu.MainUnit, address, m1 ? ExpansionSlotCaps.Execute : ExpansionSlotCaps.Read); return false; }
                value = memory.ExpansionArenaSpan((ushort)r.Target, r.Intra, 1)[0]; return true;
            case ExpansionSlotKind.FirmwareRom:
                value = memory.Rom.Span[RomOffset(r)]; return true; // ROM is read-only; a W slot never maps
            default:
                throw new InvalidOperationException("A main managed slot resolved to no backing store.");
        }
    }
    private bool MainWrite(ushort address, byte value, out MemoryLocation? location)
    {
        location = null;
        if (Mmu is null)
        {
            if (attributionCollector is not null) location = LegacyAttributionLocation(address);
            memory.Write(address, value);
            return true;
        }
        if (!Mmu.TryResolve(ExpansionMmu.MainUnit, address, ExpansionSlotCaps.Write, out var r)) return false;
        switch (r.Kind)
        {
            case ExpansionSlotKind.Legacy:
                if (attributionCollector is not null) location = LegacyAttributionLocation(address);
                memory.Write(address, value); return true;
            case ExpansionSlotKind.BaseRam:
                if (attributionCollector is not null) location = new(MemoryStore.Ram, ManagedOffset(r), true);
                memory.BaseRamWrite(ManagedOffset(r), value); return true;
            case ExpansionSlotKind.Arena:
                if (!Arena!.MainCanMap((ushort)r.Target))
                { Mmu.RecordFault(ExpansionMmu.MainUnit, address, ExpansionSlotCaps.Write); return false; }
                Span<byte> buffer = stackalloc byte[1]; buffer[0] = value;
                memory.ExpansionArenaCopy((ushort)r.Target, r.Intra, buffer); return true;
            default:
                throw new InvalidOperationException("A main managed write resolved to a store that cannot take it.");
        }
    }
    private bool UnitRead(ExpansionComputeUnit unit, ushort address, bool m1, out byte value)
    {
        value = (byte)0;
        if (Mmu is null || !Mmu.IsMapHolder(unit.Id))
        {
            value = unit.CpuRead(address); return true; // compute units keep their lease (and their windows onto the level store)
        }
        var access = m1 ? ExpansionSlotCaps.Execute : ExpansionSlotCaps.Read;
        if (!Mmu.TryResolve(unit.Id, address, access, out var r)) { unit.Fault(); return false; }
        switch (r.Kind)
        {
            case ExpansionSlotKind.BaseRam:
                value = memory.BaseRamRead(ManagedOffset(r)); return true;
            case ExpansionSlotKind.Arena:
                try { value = Arena!.RouteRead(unit.Id, r.Target, r.Intra); }
                catch (InvalidOperationException) { Mmu!.RecordFault(unit.Id, address, access); unit.Fault(); return false; } // the lease no longer owns the page
                return true;
            case ExpansionSlotKind.FirmwareRom:
                value = memory.Rom.Span[RomOffset(r)]; return true;
            default:
                throw new InvalidOperationException("A driver managed slot resolved to no backing store.");
        }
    }
    private bool UnitWrite(ExpansionComputeUnit unit, ushort address, byte value)
    {
        // Lent-page denial (design contract 1): the unit cannot change a page while it is lent to a
        // card. The fault leaves the unit at its uncommitted store; the arena re-checks on both paths.
        if (Mmu is null || !Mmu.IsMapHolder(unit.Id))
        {
            if (unit.ShowsStore(address)) return true; // a level-store window is read-only: the write changes nothing
            if (LentUnitPage(unit.Id, address)) { unit.Fault(); return false; }
            unit.WriteMemory(address, value); return true; // compute units keep their lease
        }
        if (!Mmu.TryResolve(unit.Id, address, ExpansionSlotCaps.Write, out var r)) { unit.Fault(); return false; }
        switch (r.Kind)
        {
            case ExpansionSlotKind.Arena:
                if (Arena!.PageIsLent((ushort)r.Target))
                { Mmu.RecordFault(unit.Id, address, ExpansionSlotCaps.Write); unit.Fault(); return false; }
                try { Arena.RouteWrite(unit.Id, r.Target, r.Intra, value); }
                catch (InvalidOperationException) { Mmu!.RecordFault(unit.Id, address, ExpansionSlotCaps.Write); unit.Fault(); return false; } // never write a page the lease lost
                return true;
            default:
                throw new InvalidOperationException("A driver managed write resolved to a store that cannot take it.");
        }
    }
    /// <summary>Whether the unit's lease maps this logical address to a page currently lent to a card.</summary>
    private bool LentUnitPage(ushort unitId, ushort address)
    {
        if (Arena is null) return false;
        var grant = Arena.GetGrant(unitId);
        return Arena.PageIsLent(grant.Pages[address >> 14]);
    }
    /// <summary>Per-unit clock report (design contract 4): the target and the committed T-state meter;
    /// the achieved throughput is CommittedTStates over the elapsed master ticks - measured, not
    /// promised. 280 MHz is a target: a unit that cannot keep it reports what it achieved.</summary>
    public (MainCpuSpeed Target, long CommittedTStates) UnitClock(ushort id)
    {
        var unit = controller.GetUnit(id);
        return (unit.ClockTarget, unit.CommittedTStates);
    }
    private static ushort ManagedOffset(in ExpansionMmuResolution r) =>
        checked((ushort)(checked((int)r.Target * ExpansionMmu.SlotBytes) + r.Intra));
    private static int RomOffset(in ExpansionMmuResolution r) =>
        checked(checked((int)r.Target * ExpansionMmu.SlotBytes) + r.Intra);
    public bool TryRunFrame(Func<bool> commonFrontier)
    {
        VerifyOwner(); ArgumentNullException.ThrowIfNull(commonFrontier);
        RefuseHostControlInReceiptSection();
        return RunFrameCore(commonFrontier);
    }

    private void ApplyClockInterrupt(long tick, bool asserted) =>
        main.SetInterruptLine(asserted, frontierSectionAuthority);

    private bool RunFrameCore(Func<bool> commonFrontier)
    {
        var requested = checked(clock.CompletedFrames + 1);
        ReconcileFrontiers();
        burstHorizon = checked(requested * FrameTiming.FrameTicks);
        var ranSlices = false;
        var threw = false;
        try
        {
        if (frontierSectionAuthority is null && UseUnrestrainedMax)
        {
            ranSlices = true;
            var outcome = TryRunFrameMax(commonFrontier, requested);
            if (outcome == SliceFrameOutcome.Completed) return true;
            if (outcome == SliceFrameOutcome.Suspended) return false;
            Synchronize();
        }
        else if (frontierSectionAuthority is null && UseParallelSlices)
        {
            ranSlices = true;
            var outcome = TryRunFrameSlices(commonFrontier, requested);
            if (outcome == SliceFrameOutcome.Completed) return true;
            if (outcome == SliceFrameOutcome.Suspended) return false;
            Synchronize();
        }
        while (clock.CompletedFrames < requested)
        {
            if (!commonFrontier()) return false;
            if (inFlight > 0 && LandOrWait()) continue;
            var next = default(LogicalTime); var has = false;
            for (var id = 0; id < tokens.Length; id++) if (tokens[id] != 0 && (!has || due[id] < next))
            { next = due[id]; has = true; }
            // A faulted main has no frontier; the frame's devices still drain to its boundary.
            if (!has && Mmu?.Faulted(ExpansionMmu.MainUnit) == true)
            { next = LogicalTime.Tick(checked(requested * FrameTiming.FrameTicks)); has = true; }
            if (!has || next <= scheduler.LogicalNow) throw new InvalidOperationException("The main CPU has no future frontier.");
            if (Bursts && frontierSectionAuthority is null && (RunReadyBursts() || SkipMainHalt() || RunMainQuantum())) continue;
            // With bursts in flight, only the earliest event: LandOrWait found it before every flight's bound.
            if (inFlight > 0 && scheduler.TryPeekNextTime(out var earliest) && earliest < next) next = earliest;
            scheduler.AdvanceTo(next, null, frontierSectionAuthority);
        }
        }
        catch
        {
            threw = true;
            throw;
        }
        finally
        {
            // A frame ends with every burst landed (they end before its horizon), so the machine is whole between frames.
            if (inFlight > 0) { JoinFlights(); if (!threw) Synchronize(); }
            else if (ranSlices && !threw) Synchronize();
            burstHorizon = 0;
        }
        return true;
    }
    /// <summary>Lands the bursts that are done; otherwise, when the next event is not strictly before every flight's
    /// bound, waits for the flight with the lowest bound to pass it or to end. True when it landed or waited (the frame
    /// loop looks again); false when the next event can be dispatched while the flights run on.</summary>
    private bool LandOrWait()
    {
        var landed = false;
        for (var id = 1; id < flights.Length; id++)
            if (flights[id] is { Done: true } done) { Land(done); landed = true; }
        if (landed) { SynchronizeChanged(); return true; }
        if (inFlight == 0) return false;
        if (!scheduler.TryPeekNextTime(out var next)) next = LogicalTime.Tick(burstHorizon);
        Flight? lowest = null; var bound = long.MaxValue;
        for (var id = 1; id < flights.Length; id++)
            if (flights[id] is { } f && f.Unit.BurstBound is var b && b < bound) { lowest = f; bound = b; }
        if (lowest is null || LogicalTime.Tick(bound) > next) return false;
        for (var i = 0; i < 64; i++)
        {
            if (lowest.Done || LogicalTime.Tick(lowest.Unit.BurstBound) > next) goto Ready;
            Thread.SpinWait(4);
        }
        while (!lowest.Done && LogicalTime.Tick(lowest.Unit.BurstBound) <= next)
        {
            flightSignal.Reset();
            if (lowest.Done || LogicalTime.Tick(lowest.Unit.BurstBound) > next) break;
            flightSignal.Wait();
        }
    Ready:
        if (lowest.Done) { Land(lowest); SynchronizeChanged(); }
        return true;
    }

    /// <summary>With bursts in flight, the main runs on its own (a halt skip, a quantum) only strictly before every
    /// flight's bound: a unit's next effect may lie there (its scheduled frontier is withdrawn while it flies), and it must
    /// meet the main's effects in the machine's order.</summary>
    private LogicalTime CapAtFlights(LogicalTime limit)
    {
        if (inFlight == 0) return limit;
        for (var id = 1; id < flights.Length; id++)
            if (flights[id] is { } flight && LogicalTime.Tick(flight.Unit.BurstBound) is var bound && bound < limit) limit = bound;
        return limit;
    }

    private Flight Await(Flight flight)
    {
        for (var i = 0; i < 64; i++)
        {
            if (flight.Done) return flight;
            Thread.SpinWait(4);
        }
        while (!flight.Done)
        {
            flightSignal.Reset();
            if (flight.Done) break;
            flightSignal.Wait();
        }
        return flight;
    }

    /// <summary>Owner thread: a finished flight's unit back on the machine's books (FinishBurst); its next frontier is
    /// scheduled by the next Synchronize.</summary>
    private void Land(Flight flight)
    {
        flights[flight.Id] = null; inFlight--;
        syncDirty |= 1u << flight.Id;
        if (flight.Error is { } error) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        flight.Unit.FinishBurst();
    }

    /// <summary>Waits for every burst in flight and lands it.</summary>
    private void JoinFlights()
    {
        for (var id = 1; id < flights.Length; id++)
            if (flights[id] is { } flight) Land(Await(flight));
    }

    private void VerifyOwner()
    {
        if (Environment.CurrentManagedThreadId == owner || OwnerDelegation.IsDelegatedFor(owner)) return;
        if (frontierSectionAuthority is not null) receiptSectionRefusalLatched = true;
        throw new InvalidOperationException("CPU effects belong to the emulation owner.");
    }
}
