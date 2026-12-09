using Hc2000.Machine.Expansion;
using Hc2000.Machine.Floppy;
using Hc2000.Machine.Input;
using Hc2000.Machine.Memory;
using Hc2000.Machine.Snapshots;
using Hc2000.Machine.Tape;
using Hc2000.Machine.Timing;
using Hc2000.Machine.Video;
using System.Collections.ObjectModel;

namespace Hc2000.Machine;

public sealed record MachineFrameResult(long StartMasterTick, long EndMasterTick,
    VideoFrame Video, ReadOnlyCollection<BeeperEdge> BeeperEdges)
{
    private readonly VideoFrame? expansionVideo;
    internal X2PendingFrame? PendingExpansion { get; init; }

    public VideoFrame? ExpansionVideo
    {
        get => PendingExpansion is not null ? PendingExpansion.WaitResult() : expansionVideo;
        init => expansionVideo = value;
    }

    /// <summary>True when this frame carries an X2 surface frame (either ready or converting off-thread).</summary>
    internal bool HasExpansionVideo => PendingExpansion is not null || expansionVideo is not null;

    /// <summary>The X2 card's output is the ULA's own picture (its ULA mode, hc2000-x2-ula-mode): <see cref="Video"/> is what
    /// the card shows, and it renders no frame of its own (<see cref="ExpansionVideo"/> is null).</summary>
    public bool ExpansionShowsUla { get; init; }
}

/// <summary>Single-owner composition of the existing CPU step/time and device seams.
/// The caller supplies the one CPU and bus, already wired to the same time adapter.
/// No CPU implementation, ROM substitution or host clock is created here.
/// What the composition hands over with <see cref="Own{T}"/> (its memory) is released when the machine is disposed.</summary>
public sealed class Machine : IDisposable
{
    private readonly List<IDisposable> owned = [];
    private readonly int owner = Environment.CurrentManagedThreadId;
    private readonly FrameRunner runner;
    private readonly CpuDeviceTimeAdapter adapter;
    private readonly DeviceScheduler scheduler;
    private readonly Ula ula;
    private readonly Action step;
    private readonly Func<long> cpuTStates;
    private readonly ExpansionFrontierDriver? expansion;
    internal ExpansionX3Card? ExpansionX3 { get { VerifyOwner(); return expansion?.X3; } }
    /// <summary>Compute units run bursts on the plain core, a halted main skips its halt cycles, and a main at 140 MHz and
    /// up runs relaxed quanta between events (hc2000-fast-emulation); true by default, false runs the frontier model alone
    /// (the reference). Nothing a guest program can read depends on it; at 140 MHz and up the picture may show a screen
    /// write a little early (the owner's off-spec rule, 2026-11-26).</summary>
    public bool ExpansionBursts
    {
        get { VerifyOwner(); return expansion?.Bursts ?? false; }
        set { VerifyOwner(); if (expansion is not null) expansion.Bursts = value; }
    }
    /// <summary>At 140 and 280 MHz the side compute units run on the turbo core (hc2000-z80-turbo-core);
    /// true by default, false falls back to the exact interpreter burst core.</summary>
    public bool TurboCore
    {
        get { VerifyOwner(); return expansion?.TurboCore ?? false; }
        set { VerifyOwner(); if (expansion is not null) expansion.TurboCore = value; }
    }
    /// <summary>A side Z80's clock target (design contract 4), or null without the expansion.</summary>
    public MainCpuSpeed? ExpansionUnitClock(ushort id)
    {
        VerifyOwner();
        return expansion?.UnitClock(id).Target;
    }
    public long ExpansionUnitCommittedTStates(ushort id)
    {
        VerifyOwner();
        return expansion?.UnitClock(id).CommittedTStates ?? 0;
    }
    /// <summary>Committed T-states of a side Z80 unit, or 0 without the expansion.</summary>
    public long ExpansionUnitTStates(ushort id) => ExpansionUnitCommittedTStates(id);
    /// <summary>Offloads X2 palette conversion and console/pointer overlays onto a dedicated background thread;
    /// true by default, false converts synchronously on the emulation thread.</summary>
    public bool OffloadX2Presentation
    {
        get { VerifyOwner(); return expansion?.X2?.Engine.OffloadPresentation ?? false; }
        set { VerifyOwner(); if (expansion?.X2?.Engine is { } engine) engine.OffloadPresentation = value; }
    }
    /// <summary>Runs fixed-slice parallel execution at 140 MHz and 280 MHz when true (default); false runs the
    /// frontier/burst path alone. Faithful speeds (3.5, 7, 14, 28 MHz) are unaffected.</summary>
    public bool ParallelSlices
    {
        get { VerifyOwner(); return expansion?.ParallelSlices ?? false; }
        set { VerifyOwner(); if (expansion is not null) expansion.ParallelSlices = value; }
    }
    /// <summary>Maximum host worker threads dispatched per parallel slice (default: host processor count).</summary>
    public int MaxParallelThreads
    {
        get { VerifyOwner(); return expansion?.MaxParallelThreads ?? 1; }
        set { VerifyOwner(); if (expansion is not null) expansion.MaxParallelThreads = value; }
    }
    /// <summary>Number of fixed parallel slices dispatched by the expansion frontier driver.</summary>
    public long ParallelSliceCount { get { VerifyOwner(); return expansion?.ParallelSliceCount ?? 0; } }
    /// <summary>Real-time wall-clock budget per 50 Hz frame in <see cref="MainCpuSpeed.Max"/> mode (default 20 ms).</summary>
    public double MaxFrameBudgetMs
    {
        get { VerifyOwner(); return expansion?.MaxFrameBudgetMs ?? 20.0; }
        set { VerifyOwner(); if (expansion is not null) expansion.MaxFrameBudgetMs = value; }
    }
    /// <summary>Number of frames executed through unrestrained <see cref="MainCpuSpeed.Max"/> mode.</summary>
    public long MaxFramesRun { get { VerifyOwner(); return expansion?.MaxFramesRun ?? 0; } }
    /// <summary>X2 Mode 5 polished ULA settings, or null without an X2 card.</summary>
    public X2PolishSettings? ExpansionX2Polish
    {
        get { VerifyOwner(); return expansion?.X2?.Engine.Polish.Settings; }
        set
        {
            VerifyOwner();
            if (expansion?.X2?.Engine is { } card && value is not null) card.Polish.Configure(value);
        }
    }
    /// <summary>Reported X2 card mode (0-2 VGA, 4 direct ULA, 5 polished ULA), or null without an X2 card.</summary>
    public int? ExpansionX2ReportedMode { get { VerifyOwner(); return expansion?.X2?.Engine.ReportedMode; } }
    /// <summary>Number of once-per-frame ULA DMA copies taken by X2 Mode 5 since power-on.</summary>
    public uint ExpansionX2UlaDmaCount { get { VerifyOwner(); return expansion?.X2?.Engine.Polish.DmaCopyCount ?? 0; } }
    private readonly List<BeeperEdge> edges = [];
    private long startTick;
    private LogicalTime completedFrameBoundary;
    private readonly Queue<(VideoFrame Video, X2PendingFrame? PendingExpansion, bool ExpansionShowsUla)> pending = new();
    public Machine(DeviceScheduler scheduler, FrameClock clock, CpuDeviceTimeAdapter adapter,
        Ula ula, Action step, Func<long> cpuTStates, ExpansionFrontierDriver? expansion = null)
    {
        this.scheduler = scheduler; this.adapter = adapter; runner = new(clock, adapter);
        this.ula = ula; this.step = step; this.cpuTStates = cpuTStates; this.expansion = expansion;
        startTick = scheduler.Now;
        completedFrameBoundary = scheduler.LogicalNow;
        ula.FrameReady += frame =>
        {
            // In Mode 4 (direct ULA) the card passes the ULA's scanline-exact picture through;
            // in Mode 5 (polished ULA) the card DMAs the 6,912-byte ULA screen once per frame and renders 1280x960 polished.
            if (expansion?.X2?.Engine is not { } card) pending.Enqueue((frame, null, false));
            else if (card.ShowsDirectUla)
            {
                card.VideoBoundary();
                // The card's pointer over the ULA's picture as it passes through the card (hc2000-mouse-cursor-driver).
                card.Cursor.DrawOver(frame, ula.PictureOrigin.Left, ula.PictureOrigin.Top);
                pending.Enqueue((frame, null, true));
            }
            else if (card.ShowsPolishedUla)
            {
                var polished = card.PublishPolishedUlaFrame(frame.MasterTick, ula.ScreenMemory, ula.FeLatch, ula.FlashInverted);
                pending.Enqueue((frame, X2PendingFrame.Completed(polished), false));
            }
            else pending.Enqueue((frame, card.SubmitPublishFrame(frame.MasterTick), false));
        };
        ula.BeeperChanged += edges.Add;
    }
    /// <summary>The composition hands the machine a resource that lives and dies with it, such as its memory.</summary>
    public T Own<T>(T resource) where T : IDisposable
    {
        ArgumentNullException.ThrowIfNull(resource);
        owned.Add(resource);
        return resource;
    }

    /// <summary>Releases what the machine owns (its paged RAM goes back to <see cref="PagedRamPool"/>). The machine
    /// must not run afterwards. A second call does nothing.</summary>
    public void Dispose()
    {
        expansion?.DisposeSliceWorkers();
        expansion?.X2?.Engine.DisposePresenter();
        foreach (var resource in owned) resource.Dispose();
        owned.Clear();
    }

    /// <summary>Hands a frame this machine published back for reuse, once its consumer is done with it: its pixel arrays
    /// go to the next frames (<see cref="FrameBuffers"/>). Only frames handed back are reused; a frame that is not this
    /// machine's, or was handed back already, is ignored. Do not read the frame afterwards.</summary>
    public void Recycle(VideoFrame? frame)
    {
        if (frame is null) return;
        ula.Buffers.Return(frame);
        expansion?.X2?.Engine.Buffers.Return(frame);
    }

    /// <summary>Hands back both frames of one <see cref="TryRunFrame"/> result (<see cref="Recycle(VideoFrame)"/>).</summary>
    public void Recycle(MachineFrameResult? result)
    {
        if (result is null) return;
        Recycle(result.Video);
        if (result.PendingExpansion is { } pendingX2)
        {
            if (pendingX2.TryDiscardOrTake(out var completed))
                Recycle(completed);
        }
        else
        {
            Recycle(result.ExpansionVideo);
        }
    }

    /// <summary>How many frame pixel arrays have been allocated fresh by this machine's video producers.</summary>
    public int FrameBuffersAllocated => ula.Buffers.Allocated + (expansion?.X2?.Engine.Buffers.Allocated ?? 0);

    /// <summary>How many frame pixel arrays wait for reuse now in this machine's pools.</summary>
    public int FrameBuffersKept => ula.Buffers.Kept + (expansion?.X2?.Engine.Buffers.Kept ?? 0);

    /// <summary>Retires the machine when some of its parts may outlive it (the App's worker at a reset or a snapshot load):
    /// its memory is released without being handed to another machine (<see cref="HcMemory.Retire"/>); anything else it
    /// owns is disposed. A second call does nothing.</summary>
    public void Retire()
    {
        expansion?.DisposeSliceWorkers();
        expansion?.X2?.Engine.DisposePresenter();
        foreach (var resource in owned)
            if (resource is HcMemory memory) memory.Retire();
            else resource.Dispose();
        owned.Clear();
    }

    private TapeTransport? tape;
    private MachineSnapshot? snapshotState;
    private FloppyController? snapshotFloppy;
    internal FloppyDrive? OwnedFloppyDrive(int slot)
    {
        VerifyOwner();
        return slot switch { 0 => snapshotFloppy?.DriveA, 1 => snapshotFloppy?.DriveB, _ => null };
    }
    internal void SetQuantumBreakPoints(int pc1, int pc2 = -1)
    {
        VerifyOwner();
        expansion?.SetQuantumBreakPoints(pc1, pc2);
    }
    private HcsWavPolicy? snapshotPolicy;
    public TapeTransport? Tape { get { VerifyOwner(); return tape; } }
    public TapeVolumeSession? TapeVolume { get; private set; }
    public TapeVolumeSession EnableTapeVolume(MachineProfile profile, HcMemory memory, Func<char, bool>? slotPresent = null)
    {
        VerifyOwner();
        if (tape is null || TapeVolume is not null || snapshotState is not null)
            throw new InvalidOperationException("Compose one volume after tape and before snapshots.");
        // slotPresent reports the letters another attached medium already owns (the composite's
        // C–F raw HDD volumes), so the tape volume mounts at the first legal free letter (G:).
        return TapeVolume = new(profile, tape, memory, slotPresent);
    }
    /// <summary>Logical-state snapshot seam. The composition owner attaches
    /// the live machine profile, clock, memory, CPU time mapper, CPU seam and the ULA flash device id
    /// once, after all optional components (tape, floppy) are composed. <see cref="Save"/> and
    /// <see cref="Load"/> then operate through this one attachment; no per-call configuration.</summary>
    public MachineSnapshot AttachSnapshotState(MachineProfile profile, FrameClock clock, HcMemory memory,
        CpuTimeMapper mapper, ICpuSnapshotSeam cpu, int flashDeviceId, FloppyController? floppy = null,
        HcsWavPolicy? wavPolicy = null, BlockDiskPort? hdd = null)
    {
        VerifyOwner();
        if (snapshotState is not null) throw new InvalidOperationException("Snapshot state is already attached.");
        // Paged profiles use generic blob caps, not the nonpaged WAV-original exception.
        // Keep a caller's explicit policy and share this exact value with preview, Save and Load.
        snapshotPolicy = wavPolicy ?? (profile.Memory.RamPaged is null ? HcsWavPolicy.Default : null);
        snapshotState = new(profile, scheduler, clock, mapper, memory, ula, ula.Keyboard, cpu,
            flashDeviceId, tape, floppy, TapeVolume, expansion, hdd);
        snapshotFloppy = floppy;
        if (tape is not null) tape.PersistenceCheck = candidate => snapshotState.CheckCassette(candidate, snapshotPolicy);
        return snapshotState;
    }

    /// <summary>Owner-only read-only admission composed into the existing session Save preflight.</summary>
    public void ValidateSessionSnapshotSave()
    {
        VerifyOwner();
        if (snapshotState is null) throw new InvalidOperationException("Snapshot state is not attached.");
        snapshotState.ValidateSessionSnapshotSave(snapshotPolicy);
    }

    /// <summary>Checks the retiring live machine before a detached snapshot is adopted.</summary>
    public void ValidateSessionSnapshotLoad()
    {
        VerifyOwner();
        if (snapshotState is null) throw new InvalidOperationException("Snapshot state is not attached.");
        snapshotState.ValidateSessionSnapshotLoad();
    }

    /// <summary>Host composition holds this while a non-rewindable resource is live.</summary>
    public IDisposable AcquireExternalState()
    {
        VerifyOwner();
        if (snapshotState is null) throw new InvalidOperationException("Snapshot state is not attached.");
        return snapshotState.AcquireExternalState();
    }

    /// <summary>Captures the logical machine state as a versioned .hcs document at a drained
    /// instruction boundary. The FDC must be idle; a non-idle FDC fails with StateUnsupported.</summary>
    public byte[] Save()
    {
        VerifyOwner();
        if (snapshotState is null) throw new InvalidOperationException("Snapshot state is not attached.");
        return snapshotState.Save(snapshotPolicy);
    }

    /// <summary>Streams the logical machine state as a versioned .hcs document without an extra whole-buffer copy.</summary>
    public void Save(Stream destination)
    {
        VerifyOwner();
        if (snapshotState is null) throw new InvalidOperationException("Snapshot state is not attached.");
        snapshotState.Save(destination, snapshotPolicy);
    }

    /// <summary>Adopts a versioned .hcs document onto a fresh machine: validates the container and
    /// profile, cross-checks the state against this machine's composition, then restores every
    /// component. The caller owns the bytes; the machine keeps no copy of the file.</summary>
    public void Load(byte[] file)
    {
        using var stream = new MemoryStream(file, writable: false);
        Load(stream);
    }

    /// <summary>Adopts a versioned .hcs document from a seekable stream without copying the whole
    /// file first; large blobs are restored through bounded pooled chunks. The caller owns the
    /// stream and it must stay open for the duration of the call; the machine keeps no reference.</summary>
    public void Load(Stream file)
    {
        VerifyOwner();
        if (snapshotState is null) throw new InvalidOperationException("Snapshot state is not attached.");
        snapshotState.Load(file, snapshotPolicy);
        // Presentation/audio buffers are not logical snapshot state. Begin the next host
        // interval at the adopted epoch, never synthesize catch-up from construction tick0.
        startTick = scheduler.Now;
        while (pending.Count > 0)
        {
            var dropped = pending.Dequeue();
            if (dropped.PendingExpansion is { } pendingX2 && pendingX2.TryDiscardOrTake(out var completed))
                Recycle(completed);
        }
        edges.Clear();
    }
    /// <summary>Optional composition seam. The composition owner allocates a noncolliding device ID.
    /// Host commands use the existing instruction-boundary queue, never UI pulse generation.</summary>
    public TapeTransport EnableTape(int stableDeviceId)
    {
        VerifyOwner();
        if (tape is not null) throw new InvalidOperationException("Tape is already composed.");
        tape = new(scheduler, ula, stableDeviceId);
        ula.BeeperChanged += edge => tape.OnMicChanged(edge.MasterTick, edge.Microphone);
        return tape;
    }
    public long MasterTick { get { VerifyOwner(); return scheduler.Now; } }

    /// <summary>
    /// The committed main-CPU counter (T-states admitted at the current boundary, on the rate in force).
    /// Reading it is the emulation owner's work; host-side rate reporting (the honest achieved-speed meter)
    /// samples it per frame and never drives the machine from it.
    /// </summary>
    public long CommittedCpuTStates { get { VerifyOwner(); return adapter.Mapper.CpuTStates; } }

    /// <summary>
    /// Switches the main CPU clock to an admitted <see cref="MainCpuSpeed"/> at a safe CPU/frontier
    /// boundary, serialized on the emulation owner. The exact old logical time and the committed CPU
    /// counter become the switch anchor; the new rate continues from that anchor without reinterpreting
    /// the phase. The main frontier is reconciled atomically; side units keep their own faithful clock
    /// and pending device events stay admitted. A boundary where the guest time and the committed
    /// counter's exact time differ (a faulted main, a non-quiescent advance) is refused and the
    /// previous selection and state are preserved. The device epoch, video and interrupt cadence never
    /// move: they stay on the unchanged 17,734,475 Hz master timeline. The side Z80s still on the machine's
    /// previous clock follow it (hc2000-speed-140-turbo-280), at once when stable, else at their next fresh
    /// epoch; a unit a program gave its own clock keeps it.
    /// </summary>
    public void SetMainCpuTarget(MainCpuSpeed target)
    {
        VerifyOwner();
        if (!AtSafeSpeedBoundary(scheduler, adapter.Mapper))
            throw new InvalidOperationException("A speed change is safe only at a quiescent boundary where the guest time equals the committed CPU's exact time.");
        var mapper = adapter.Mapper;
        var anchor = scheduler.LogicalNow;
        var committed = mapper.CpuTStates;
        var (numerator, denominator) = target.MasterTicksPerTState();
        if (numerator == mapper.Numerator && denominator == mapper.Denominator) return; // already at this rate
        var previous = MainCpuSpeedInfo.All.Cast<MainCpuSpeed?>()
            .FirstOrDefault(speed => speed!.Value.MasterTicksPerTState() == (mapper.Numerator, mapper.Denominator));
        var next = new CpuTimeMapper(numerator, denominator);
        next.Adopt(committed, anchor);
        adapter.InstallMapper(next);
        expansion?.InstallMapper(next);
        snapshotState?.InstallMapper(next);
        // A legacy cpu.turbo rate is no admitted choice: units were never on it, so none follows from it.
        if (previous is { } from) expansion?.FollowMachineClock(from, target);
    }

    /// <summary>
    /// The safe boundary for a runtime speed switch: the scheduler is quiescent and the guest time is
    /// exactly the committed CPU counter's exact time. A faulted expansion main that advanced its frame's
    /// devices past the committed frontier, or any drift between guest time and the committed counter,
    /// fails it; the previous selection and state are then preserved.
    /// </summary>
    internal static bool AtSafeSpeedBoundary(DeviceScheduler scheduler, CpuTimeMapper mapper)
        => !scheduler.Advancing && scheduler.LogicalNow == mapper.ExactTimeAt(mapper.CpuTStates);

    public KeyboardMatrix Keyboard { get { VerifyOwner(); return ula.Keyboard; } }
    /// <summary>The mouse on the expansion row (hc2000-mouse), or null on a machine without the row. The host reports
    /// to it on the emulation owner, at an instruction boundary, as it does keys.</summary>
    public ExpansionMouse? Mouse { get { VerifyOwner(); return expansion?.Mouse; } }
    /// <summary>The game link device on the expansion row (hc2000-game-link), or null on a machine without the row.</summary>
    public ExpansionGameLink? GameLink { get { VerifyOwner(); return expansion?.GameLink; } }
    /// <summary>The open-world DMA streaming card on the expansion row (hc2000-open-world), or null without the row.</summary>
    public ExpansionWorldCard? WorldCard { get { VerifyOwner(); return expansion?.WorldCard; } }
    /// <summary>The host clock port (0x709D) on extended machines, so a game-link session can override it with session time.</summary>
    public HostClockPort? HostClock { get; internal set; }

    /// <summary>Fast deterministic 64-bit state checksum at a drained boundary (hc2000-game-link).</summary>
    public ulong ComputeStateChecksum()
    {
        VerifyOwner();
        if (snapshotState is null) throw new InvalidOperationException("Snapshot state is not attached.");
        return snapshotState.ComputeStateChecksum();
    }

    /// <summary>The X2 card's text console: its columns and rows and one cell (character, attribute, inverse, alternate
    /// set), as the card holds them (hc2000-x2-console-terminal); null without the card. Reading changes nothing.</summary>
    public (int Columns, int Rows)? X2ConsoleSize
    {
        get { VerifyOwner(); return expansion?.X2?.Engine.Console is { } console ? (console.Columns, console.Rows) : null; }
    }

    /// <summary>The X2 card's palette (256 ARGB entries; 0-15 are the console's colours), a copy; null without the card.
    /// Reading changes nothing.</summary>
    public uint[]? X2Palette()
    {
        VerifyOwner();
        return expansion?.X2?.Engine.CapturePalette();
    }

    /// <summary>One cell of the X2 card's text console; default outside it or without the card.</summary>
    public TextCell X2ConsoleCell(int row, int column)
    {
        VerifyOwner();
        return expansion?.X2?.Engine.Console.GetCell(row, column) ?? default;
    }

    /// <summary>The X2 console's text cursor (hc2000-x2-text-cursor): its row and column, and whether the card lays it
    /// over its picture (shown by ESC t, and console text since the last drawing); null without the card.</summary>
    public (int Row, int Column, bool Shown)? X2TextCursor
    {
        get
        {
            VerifyOwner();
            return expansion?.X2?.Engine.Console is { } console
                ? (console.CursorRow, console.CursorCol, console.CursorVisible && console.TextLive)
                : null;
        }
    }

    /// <summary>The X2 card's pointer (hc2000-mouse-cursor-driver) as the card lays it over its output: shown or not, its
    /// position (a pixel of the picture shown) and its shape (0-4 built in, 0xFF a program's own); null without the
    /// card. Reading it changes nothing (the card's 0xB5 receipt also takes the wheel's notches).</summary>
    public (bool Shown, int X, int Y, byte Shape)? X2Pointer
    {
        get
        {
            VerifyOwner();
            return expansion?.X2?.Engine.Cursor is { } pointer
                ? (pointer.IsShown, pointer.Position.X, pointer.Position.Y, pointer.ShapeNumber)
                : null;
        }
    }
    private void VerifyOwner()
    {
        if (owner != Environment.CurrentManagedThreadId && !OwnerDelegation.IsDelegatedFor(owner))
            throw new InvalidOperationException("Live machine access belongs to the emulation owner.");
    }
    public VideoFrame RunFrame(Action? instructionBoundary = null)
    {
        TryRunFrame(() => { instructionBoundary?.Invoke(); return true; }, out var result);
        return result!.Video;
    }
    /// <summary>May suspend at an instruction boundary (pause/shutdown), retaining partial
    /// frame and audio. A later call continues the same frame. No mid-Step abort.</summary>
    public bool TryRunFrame(Func<bool> instructionBoundary, out MachineFrameResult? result)
    {
        VerifyOwner(); result = null;
        if (pending.Count == 0 && !(expansion is null
            ? runner.TryRunFrame(step, cpuTStates, instructionBoundary)
            : expansion.TryRunFrame(instructionBoundary))) return false;
        result = TakeCompletedFrame();
        return true;
    }

    // The worker must pump host controls before entering, not inside the owned frame.
    // Do not attach attribution to a frame that was queued or partially run outside ownership.
    internal bool TryRunOwnedAttributionFrame(ExpansionFrontierDriver.FrontierAttributionSpec spec,
        out MachineFrameResult? result, out ExpansionFrontierDriver.FrontierAttributionCapture? attribution)
    {
        VerifyOwner();
        result = null;
        attribution = null;
        if (expansion is null || pending.Count != 0 || scheduler.LogicalNow != completedFrameBoundary) return false;
        var section = expansion.CaptureOwnedFrame(static () => true, spec);
        result = TakeCompletedFrame();
        attribution = section.Attribution;
        return true;
    }

    private List<MachineFrameResult>? ownedOutput;

    internal bool TryRunOwnedAttributionBatch(ExpansionFrontierDriver.FrontierAttributionSpec spec, int count,
        out IReadOnlyList<MachineFrameResult> frames, out ExpansionFrontierDriver.FrontierAttributionCapture? attribution)
    {
        VerifyOwner();
        frames = [];
        attribution = null;
        if (count is < 1 or > ExpansionFrontierDriver.MaximumOwnedFrames) throw new ArgumentOutOfRangeException(nameof(count));
        if (expansion is null || ownedOutput is not null || pending.Count != 0 || scheduler.LogicalNow != completedFrameBoundary)
            return false;

        var collected = new List<MachineFrameResult>(count);
        ownedOutput = collected;
        try
        {
            attribution = expansion.CaptureOwnedFrames(spec, count, this).Attribution;
            frames = collected.AsReadOnly();
            return true;
        }
        catch
        {
            foreach (var frame in collected) Recycle(frame);
            throw;
        }
        finally { ownedOutput = null; }
    }

    internal void CollectOwnedFrame()
    {
        VerifyOwner();
        var output = ownedOutput ?? throw new InvalidOperationException("No owned batch is collecting frames.");
        output.Add(TakeCompletedFrame());
    }

    private static readonly System.Collections.ObjectModel.ReadOnlyCollection<BeeperEdge> EmptyBeeperEdges = Array.AsReadOnly(Array.Empty<BeeperEdge>());

    private MachineFrameResult TakeCompletedFrame()
    {
        var frame = pending.Dequeue();
        var result = new MachineFrameResult(startTick, scheduler.Now, frame.Video,
            edges.Count == 0 ? EmptyBeeperEdges : Array.AsReadOnly(edges.ToArray()))
            { PendingExpansion = frame.PendingExpansion, ExpansionShowsUla = frame.ExpansionShowsUla };
        edges.Clear(); startTick = scheduler.Now;
        completedFrameBoundary = scheduler.LogicalNow;
        return result;
    }
}
