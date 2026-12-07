namespace Hc2000.Z80;

/// <summary>
/// NMOS Z80 state and bus boundary. Full external-suite timing and undocumented
/// behaviour verification are still under construction.
/// </summary>
public sealed partial class Z80
{
    // Not readonly: SwapBus points the core at another bus between instructions (Z80.Quantum.cs).
    private IBus bus;
    private IM1FetchBus? m1Bus;
    private byte[]? fastMemory;
    // A host's direct page view (AttachPages): reads and writes go to it instead of the bus.
    private PagedMemory? pagedMemory;
    private readonly FastTimer fastTimer;
    private bool fastNoContend;
    private bool nmiPending;
    private readonly Opcodes opcodes;
    private readonly Z180State? z180;
    private readonly Ez80State? ez80;

    public CpuArchitecture Architecture { get; }
    public Z180State? Z180 => z180;
    public Ez80State? Ez80 => ez80;

    internal Registers R;
    internal long TStates;
    internal bool Halted;
    internal bool IntLine;
    public long CpuTStates => TStates;
    public Registers CurrentRegisters => R;

    /// <summary>Drives the interrupt input line. Owner-verified like every other operation on a
    /// claimed CPU: a cross-thread write is a mutation attempt, latched and refused (doc
    /// receipt-window-enforcement). Unclaimed CPUs (legacy and demo compositions) are unaffected.</summary>
    public void SetInterruptLine(bool asserted) => SetInterruptLine(asserted, null);

    internal void SetInterruptLine(bool asserted, object? authority)
    {
        VerifyOwnerThread(authority);
        IntLine = asserted;
    }
    private int ownerThread = -1;
    private volatile bool ownershipViolationLatched;

    /// <summary>Latches when a foreign thread attempted to claim, execute, reset or NMI a CPU it
    /// does not own. The attempt is refused (thrown), not silently proceeded, and the latch is
    /// permanent for the CPU's lifetime: continuity and receipt capture on a latched CPU are
    /// refused. This is the CPU's side of the receipt window's exclusive ownership (doc
    /// receipt-window-enforcement): a comparison of registers or T-states cannot provide it,
    /// because a comparison observes and the ownership boundary excludes. It is not the whole
    /// boundary: the machine's internal state access and synchronous receipt consumption
    /// must still be closed before receipts can be authorized.</summary>
    public bool OwnershipViolationLatched => ownershipViolationLatched;

    /// <summary>Claims single ownership of this CPU for the calling thread (the emulation owner
    /// thread). Reclaiming from the owning thread is idempotent; a claim from any other thread is
    /// a cross-thread mutation attempt: it latches and is refused.</summary>
    internal void ClaimOwnership()
    {
        if (ownerThread == -1) { ownerThread = Environment.CurrentManagedThreadId; return; }
        if (ownerThread != Environment.CurrentManagedThreadId)
        {
            ownershipViolationLatched = true;
            throw new InvalidOperationException("The CPU is single-owned; a foreign thread cannot claim it.");
        }
        VerifyOwnerThread();
    }

    private object? exclusiveFrontierOwner;

    internal void EnterExclusiveFrontier(object authority)
    {
        ArgumentNullException.ThrowIfNull(authority);
        VerifyOwnerThread();
        if (ownerThread == -1) throw new InvalidOperationException("Claim CPU ownership first.");
        exclusiveFrontierOwner = authority;
    }

    internal void LeaveExclusiveFrontier(object authority)
    {
        VerifyOwnerThread(authority);
        if (!ReferenceEquals(exclusiveFrontierOwner, authority))
            throw new InvalidOperationException("No matching exclusive frontier section.");
        exclusiveFrontierOwner = null;
    }

    internal void VerifyOwnerThread() => VerifyOwnerThread(null);

    private void VerifyOwnerThread(object? authority)
    {
        if (ownerThread != -1 && Environment.CurrentManagedThreadId != ownerThread && !Z80OwnerDelegation.IsDelegatedFor(ownerThread))
        {
            ownershipViolationLatched = true;
            throw new InvalidOperationException("The CPU is single-owned; a foreign thread may not access this operation.");
        }
        if (exclusiveFrontierOwner is not null && !ReferenceEquals(exclusiveFrontierOwner, authority))
        {
            ownershipViolationLatched = true;
            throw new InvalidOperationException("An exclusive frontier section owns this CPU.");
        }
    }

    public Z80(IBus bus) : this(bus, null, CpuArchitecture.Z80) { }

    /// <summary>Construct a CPU with optional cold-entry registers, before the instance escapes.</summary>
    public Z80(IBus bus, Registers? coldEntry) : this(bus, coldEntry, CpuArchitecture.Z80) { }

    public Z80(IBus bus, CpuArchitecture architecture) : this(bus, null, architecture) { }

    /// <summary>Construct a CPU with optional cold-entry registers and explicit architecture.</summary>
    public Z80(IBus bus, Registers? coldEntry, CpuArchitecture architecture)
    {
        ArgumentNullException.ThrowIfNull(bus);
        if (architecture is not (CpuArchitecture.Z80 or CpuArchitecture.Z180 or CpuArchitecture.Ez80))
            throw new ArgumentOutOfRangeException(nameof(architecture), architecture, "Unsupported CPU architecture.");
        Architecture = architecture;
        opcodes = new Opcodes(architecture);
        if (architecture == CpuArchitecture.Z180)
        {
            z180 = new Z180State();
            NmosLdAirInterruptBug = false;
        }
        else if (architecture == CpuArchitecture.Ez80)
        {
            ez80 = new Ez80State();
            NmosLdAirInterruptBug = false;
        }
        this.bus = bus;
        m1Bus = bus as IM1FetchBus;
        var arrayBus = bus as IArrayBus;
        fastMemory = arrayBus?.Memory;
        fastNoContend = arrayBus is { Contends: false } || bus is IUncontendedBus;
        fastTimer = new FastTimer();
        Reset();
        if (coldEntry is { } registers)
        {
            R = registers;
            ez80?.SyncFromZ80(R);
        }
    }

    /// <summary>Points the core's memory reads and writes at <paramref name="pages"/> (null: back to the bus), at an
    /// instruction boundary. Ports, contention and interrupts stay on the bus. For a bus that only stands for such pages
    /// (the expansion's compute-unit bursts), this takes the interface call out of every access.</summary>
    public void AttachPages(PagedMemory? pages)
    {
        if (frontierActive) throw new InvalidOperationException("A partial frontier instruction keeps its bus.");
        pagedMemory = pages;
    }

    /// <summary>Latch an NMI edge until an instruction boundary.</summary>
    public void Nmi()
    {
        VerifyOwnerThread();
        nmiPending = true;
    }

    /// <summary>Rises on every successful reset or frontier restore. Observers that hold
    /// in-flight pairing state must treat a change as a discontinuity, because a reset or a
    /// restored frontier can install any boundary, register file or partial instruction. An
    /// exhausted generation cannot wrap; subsequent lifecycle changes are refused.</summary>
    public ulong LifecycleGeneration { get; private set; }
    public bool LifecycleGenerationExhausted { get; private set; }

    private void AdvanceLifecycleGeneration()
    {
        if (LifecycleGeneration == ulong.MaxValue)
        {
            LifecycleGenerationExhausted = true;
            throw new InvalidOperationException("CPU lifecycle generation is exhausted.");
        }
        LifecycleGeneration++;
    }

    /// <summary>Records a host-side logical restore (a snapshot seam installing any boundary or
    /// register file) as a lifecycle discontinuity, exactly like a reset or a frontier restore:
    /// it can install any register file, T-state epoch or partial instruction, so observers treat
    /// the generation change the same way. An exhausted generation refuses the restore instead
    /// of wrapping.</summary>
    internal void NoteLogicalRestore() => AdvanceLifecycleGeneration();

    /// <summary>
    /// Reset state and the T-state epoch. Unspecified power-on registers are
    /// deterministically zero; AF and SP start at FFFF. Does not access the bus.
    /// </summary>
    public void Reset()
    {
        VerifyOwnerThread();
        AdvanceLifecycleGeneration();
        R = default;
        R.AF = R.SP = 0xffff;
        TStates = 0;
        Halted = false;
        IntLine = false;
        nmiPending = false;
        eiDelay = 0;
        lastLdAiOrR = false;
        frontierActive = frontierPrepared = frontierRetired = frontierOpcodePresent = false;
        frontierImmediate = frontierRefresh = false;
        frontierStage = FrontierStage.None;
        frontierFamily = PrefixFamily.Base;
        frontierOpcode = 0;
        frontierEffect = default;
        if (frontierTemps is not null) Array.Clear(frontierTemps);
        z180?.Reset();
        ez80?.Reset();
        turboEngine?.Cache.Clear();
    }

    /// <summary>Execute one instruction. Prefixes are not interrupt boundaries.</summary>
    public int Step()
    {
        VerifyOwnerThread();
        if (frontierActive) throw new InvalidOperationException("A partial frontier instruction cannot use Step.");
        if (z180 is not null) return StepZ180();
        if (ez80 is not null) return StepEz80();
        var start = TStates;
        // Interrupt boundary: NMI takes priority, then INT.
        if ((nmiPending || (IntLine && R.IFF1 && eiDelay == 0)) && AcceptInterrupt())
            return checked((int)(TStates - start));
        lastLdAiOrR = false;
        var previousQ = R.Q;
        R.Q = 0;
        // M1 fetch: exact per-access TStates (IM1FetchBus.FetchM1 observes TStates).
        if (!fastNoContend) bus.Contend(R.PC, 4);
        TStates += 4;
        var memory = fastMemory;
        var opcode = m1Bus is not null && !Halted
            ? m1Bus.FetchM1(R.PC, instructionStart: true, TStates)
            : memory is not null ? memory[R.PC] : pagedMemory is { } pages ? pages.Read(R.PC) : bus.Read(R.PC);
        R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
        if (!Halted) R.PC = unchecked((ushort)(R.PC + 1));
        if (Halted)
        {
            if (eiDelay > 0) eiDelay--;
            fastTimer.Flush(ref TStates);
            return checked((int)(TStates - start));
        }
        // Common path: base opcode, no prefix. Inlined to avoid ExecuteInstruction overhead.
        if (opcode is not 0xdd and not 0xfd and not 0xcb and not 0xed)
        {
            // The generated decoder verifies the catalog's M1-only base NOP.
            if (opcode != 0) ExecuteGeneratedBase(opcode, previousQ);
        }
        else
        {
            // Rare path: prefix or CB/ED. Dispatch through ExecuteInstruction.
            ExecutePrefix(opcode, previousQ);
        }
        if (eiDelay > 0) eiDelay--;
        fastTimer.Flush(ref TStates);
        return checked((int)(TStates - start));
    }

    private void ExecutePrefix(byte opcode, byte previousQ)
    {
        var family = PrefixFamily.Base;
        if (opcode is 0xdd or 0xfd)
        {
            previousQ = 0;
            family = opcode == 0xdd ? PrefixFamily.DD : PrefixFamily.FD;
            opcode = Fetch();
        }
        while (opcode is 0xdd or 0xfd)
        {
            previousQ = 0;
            family = opcode == 0xdd ? PrefixFamily.DD : PrefixFamily.FD;
            opcode = Fetch();
        }
        if (opcode == 0xcb)
        {
            if (family == PrefixFamily.Base)
            {
                family = PrefixFamily.CB;
                opcode = Fetch();
                ExecuteCb(DecodeExecutionKey(family, opcode), R.HL);
            }
            else
            {
                var address = IndexedAddress(family, 0);
                family = family == PrefixFamily.DD ? PrefixFamily.DDCB : PrefixFamily.FDCB;
                opcode = ReadImmediate();
                ExecuteCb(DecodeExecutionKey(family, opcode), address);
            }
        }
        else if (opcode == 0xed)
        {
            opcode = Fetch();
            ExecuteEd(DecodeExecutionKey(PrefixFamily.ED, opcode));
        }
        else
        {
            var key = DecodeExecutionKey(family, opcode);
            if (key.Opcode != 0)
            {
                if (family == PrefixFamily.Base) ExecuteGeneratedBase(key.Opcode, previousQ);
                else ExecuteBase(key, previousQ);
            }
        }
    }

}
