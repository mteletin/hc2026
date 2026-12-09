using System.Buffers.Binary;
using System.Text.Json;
using Hc2000.Machine.Io;

namespace Hc2000.Machine.Expansion;

/// <summary>Single owner-side request/response admission. Guest selection is never authority.</summary>
public sealed partial class ExpansionController : IOriginPortDevice, IPortOriginPolicy, ISteadyReadDevice, ISteadyWriteDevice
{
    public const int HeaderBytes = 40, MaxRequestPayload = 65544, MaxObservePayload = 69636;
    private readonly int owner = Environment.CurrentManagedThreadId;
    private readonly ExpansionArena arena;
    private readonly ExpansionComputeUnit[] units;
    /// <summary>Root + composed units: 16 compute + the driver count this composition enabled (0..8).</summary>
    public int UnitCount => units.Length;
    // Full-X5 root state (host-composed only): the managed map and the static v1 device owner table.
    public ExpansionMmu? Mmu { get; set; }
    internal ExpansionServiceDispatcher? Services { get; set; }
    // The row's single interrupt source (design contract 2): the composition sets it unconditionally;
    // verbs 6/7 on 0x79fd enable/disable its line and the 7F9D read drains its status/ack queue.
    public ExpansionRowInterrupt? RowInterrupt { get; set; }
    /// <summary>The mouse on the row (hc2000-mouse), composed with the row interrupt; its ports are plain main-only
    /// rows the composition adds, and its state rides in the root's snapshot.</summary>
    public ExpansionMouse? Mouse { get; set; }
    public ExpansionGameLink? GameLink { get; set; }
    /// <summary>The open-world DMA streaming card on the expansion row (hc2000-open-world; bit 27).</summary>
    public ExpansionWorldCard? WorldCard { get; set; }

    /// <summary>True if any compute unit (1..16) currently maps <paramref name="storePage"/> in one of its 4 slots.</summary>
    internal bool AnyComputeUnitMapsStorePage(int storePage)
    {
        var count = Math.Min(units.Length, ExpansionArena.ComputeCount);
        for (var i = 0; i < count; i++)
            if (units[i].MapsStorePage(storePage)) return true;
        return false;
    }

    /// <summary>Called with the unit's id before an operation that reads or changes a unit's execution (the frontier
    /// driver rolls back a burst that ran past the request's time).</summary>
    internal Action<ushort>? BeforeUnitOperation { get; set; }

    /// <summary>Called with the unit's id for every operation on a unit (the driver looks at that unit's bursts again).</summary>
    internal Action<ushort>? UnitTouched { get; set; }

    /// <summary>Whether nothing outside compute unit <paramref name="id"/> can see or change its memory or execution
    /// now: no operation pending on it, no exchange installed, none of its pages lent to a card.</summary>
    internal bool UnitIsolated(ushort id)
    {
        if (pendingId == id || arena.OwnsExchange(id)) return false;
        var grant = arena.GetGrant(id);
        for (var i = 0; i < 4; i++) if (arena.PageIsLent(grant.Pages[i])) return false;
        return true;
    }
    // The X0 DMA engine, for the loan operations' card and channel checks (design contract 1).
    internal ExpansionDma? Dma { get; set; }
    private readonly byte[] deviceOwners = new byte[256];
    private ulong ownerEpoch;
    private ulong portIncarnation;
    internal ulong OwnershipEpoch => ownerEpoch;
    internal ulong PortIncarnation => portIncarnation;
    private readonly byte[] staging = new byte[HeaderBytes + MaxRequestPayload];
    private readonly IReadOnlyList<PortMapping> mappings;
    private readonly JsonSerializerOptions jsonOptions = new() { IncludeFields = true };
    private readonly byte[] receipt4Scratch = new byte[4];
    private readonly byte[] query32Scratch = new byte[32];
    private byte[] responseBuf = new byte[HeaderBytes + 64];
    private bool hasResponse;
    private int stagingCount, responseLength, responseCursor;
    private bool collecting, overflow;
    private ushort selected, latched, pendingId;
    private byte pendingOperation;
    private ExpansionResult lastResult;

    public ExpansionController(ExpansionArena arena, int driverCount = 0, Z80.CpuArchitecture sideCpu = Z80.CpuArchitecture.Z80)
    {
        ArgumentNullException.ThrowIfNull(arena);
        if (driverCount is < 0 or > ExpansionArena.DriverCount) throw new ArgumentOutOfRangeException(nameof(driverCount),
            "A composition enables at most the arena's driver roster.");
        this.arena = arena;
        if (driverCount != 0) arena.EnableDriverRoster();
        units = new ExpansionComputeUnit[ExpansionArena.ComputeCount + driverCount];
        for (ushort id = 1; id <= units.Length; id++)
            units[id - 1] = new(id, arena.Acquire(id), id <= ExpansionArena.ComputeCount ? "compute" : "driver",
                id <= ExpansionArena.ComputeCount ? sideCpu : Z80.CpuArchitecture.Z80);
        mappings = Array.AsReadOnly(new PortMapping[]
        {
            new(0x7bfd, 0xffff, this, PortAccess.ReadWrite), new(0x7afd, 0xffff, this, PortAccess.ReadWrite),
            new(0x79fd, 0xffff, this, PortAccess.Write), new(0x78fd, 0xffff, this, PortAccess.ReadWrite),
            new(0x77fd, 0xffff, this, PortAccess.Read), new(0x76fd, 0xffff, this, PortAccess.Read),
            new(0x75fd, 0xffff, this, PortAccess.ReadWrite), new(0x74fd, 0xffff, this, PortAccess.ReadWrite),
            new(0x7f9d, 0xffff, this, PortAccess.Read),
            // the units' math port: low byte xxx10011, B the operand's high byte (ExpansionComputeUnit.Math)
            new(ExpansionComputeUnit.MathPortMatch, ExpansionComputeUnit.MathPortMask, this, PortAccess.ReadWrite),
            // the units' window ports onto the level store: low byte 0xx10111, B:A the store page (ExpansionComputeUnit.Store)
            new(ExpansionComputeUnit.WindowPortMatch, ExpansionComputeUnit.WindowPortMask, this, PortAccess.ReadWrite),
            // the units' cycle counters: low byte 0xx11011 (ExpansionComputeUnit.Cycles)
            new(ExpansionComputeUnit.CyclePortMatch, ExpansionComputeUnit.CyclePortMask, this, PortAccess.ReadWrite)
        });
        // The level store every compute unit may show in a slot (ExpansionArena.Store): claimed with the controller.
        if (!arena.TryClaimStore()) throw new InvalidOperationException("The level store's pages cannot be reserved.");
    }
    public CpuPortOrigin MainOrigin => new(0, 1, CpuPortRole.Main);
    /// <summary>Sets every stable unit's clock to <paramref name="target"/>: the machine's own clock at composition
    /// (hc2000-speed-140-turbo-280, the side Z80s follow the main by default). A running unit keeps its epoch's ratio,
    /// as SET UNIT CLOCK does.</summary>
    public void SetUnitClocks(MainCpuSpeed target)
    {
        if (!Enum.IsDefined(target)) throw new ArgumentOutOfRangeException(nameof(target));
        foreach (var unit in units) if (unit.Stable) unit.SetClockTarget((byte)target);
    }

    /// <summary>The machine's clock moved (a live switch, Turbo): every unit still on <paramref name="from"/> follows to
    /// <paramref name="to"/>, at once when stable, else at its next fresh epoch (see ExpansionComputeUnit.FollowClock).</summary>
    public void FollowMachineClock(MainCpuSpeed from, MainCpuSpeed to)
    {
        foreach (var unit in units) unit.FollowClock(from, to);
    }

    public ExpansionComputeUnit GetUnit(ushort id)
    {
        VerifyOwner();
        if (id == 0 || id > units.Length) throw new ArgumentOutOfRangeException(nameof(id));
        return units[id - 1];
    }
    public IReadOnlyList<PortMapping> Mappings()
    {
        VerifyOwner();
        cardRosterSealed = true;
        return Array.AsReadOnly(mappings.Concat(ownedCards.OrderBy(card => card.Key)
            .SelectMany(card => card.Value.Mappings)).ToArray());
    }
    public bool Allows(in CpuPortOrigin origin, ushort port, PortAccess access)
    {
        VerifyOwner();
        if (access is not (PortAccess.Read or PortAccess.Write)) return false;
        var card = CardForPort(port, access);
        if (origin == MainOrigin) return port is not (0x74fd or 0x75fd) && !ExpansionComputeUnit.IsUnitPort(port) &&
            (card is null || card.Value.Authority == ExpansionPortAuthority.MainOnly || deviceOwners[card.Value.Card.Descriptor.Id] == 0);
        var validUnit = origin.Role is CpuPortRole.Compute or CpuPortRole.Driver &&
            origin.UnitId > 0 && origin.UnitId <= units.Length &&
            (origin.Role == CpuPortRole.Compute ? origin.UnitId <= ExpansionArena.ComputeCount : origin.UnitId >= ExpansionArena.DriverFirst) &&
            units[origin.UnitId - 1].ExecutionEpoch == origin.Epoch;
        if (!validUnit) return false;
        if (port is 0x74fd or 0x75fd || ExpansionComputeUnit.IsUnitPort(port)) return true;
        return origin.Role == CpuPortRole.Driver && origin.UnitId >= ExpansionArena.DriverFirst &&
            origin.OwnershipEpoch == ownerEpoch && origin.Incarnation == portIncarnation &&
            card is { } owned && owned.Authority == ExpansionPortAuthority.Exclusive &&
            deviceOwners[owned.Card.Descriptor.Id] == origin.UnitId;
    }
    /// <summary>True when a control write to 0x79FD touches only Main's private staging/response buffers (Begin, Abort,
    /// Rewind, Clear) and never touches any unit, card, or row interrupt.</summary>
    internal static bool IsLocalControlVerb(byte verb) => verb is 1 or 3 or 4 or 5;

    /// <summary>The unit select and the request bytes are steady (<see cref="ISteadyWriteDevice"/>): they go to the root's
    /// own latches and staging, which only the main reads, and use no time; the request counts at its submit (a control
    /// write, not steady). A unit's own ports never reach the main's quanta.</summary>
    public bool WriteIsSteady(ushort port) => port is 0x7bfd or 0x7afd or 0x78fd;

    /// <summary>The response bytes and the request status are steady (<see cref="ISteadyReadDevice"/>): the response
    /// changes only at the main's submit and at a unit's acknowledged frontier (a scheduled effect), its cursor is the
    /// main's alone, and neither uses the time. A program reads each response byte by byte. The row's register (7F9D)
    /// drains a queue that drives the interrupt line, so it is not.</summary>
    public bool ReadIsSteady(ushort port) => port is 0x78fd or 0x77fd;

    // Never infer an origin from a direct host call.
    public byte Read(ushort port, long masterTick) => 0xff;
    public void Write(ushort port, byte value, long masterTick) { }
    public byte Read(in CpuPortOrigin origin, ushort port, long masterTick)
    {
        if (!Allows(in origin, port, PortAccess.Read)) return 0xff;
        if (origin.Role is CpuPortRole.Compute or CpuPortRole.Driver) return units[origin.UnitId - 1].ReadLocal(port);
        return port switch
        {
            0x7bfd => (byte)selected, 0x7afd => (byte)(selected >> 8), 0x76fd => 1,
            0x78fd => hasResponse && responseCursor < responseLength ? responseBuf[responseCursor++] : (byte)0xff,
            0x77fd => (byte)((collecting ? 1 : 0) | (!hasResponse ? 0 : 2) | (pendingId == 0 ? 0 : 4) |
                ((selected > 0 && selected <= units.Length && units[selected - 1].Lifecycle == ExpansionLifecycle.Faulted ? 8 : 0)) |
                ((byte)lastResult << 4)),
            // The row's status/ack register (7F9D, main-only, design contract 2/3): one byte per read -
            // bits 0-4 the source id, 5-7 the class; zero when the queue is drained. The read acks the
            // source, so the main learns each finish once and only by asking.
            0x7f9d => RowInterrupt is { } row ? (byte)row.Read() : (byte)0,
            _ => 0xff
        };
    }
    public void Write(in CpuPortOrigin origin, ushort port, byte value, long masterTick)
    {
        if (!Allows(in origin, port, PortAccess.Write)) return;
        if (origin.Role is CpuPortRole.Compute or CpuPortRole.Driver) { units[origin.UnitId - 1].WriteLocal(port, value); return; }
        switch (port)
        {
            case 0x7bfd: selected = (ushort)((selected & 0xff00) | value); break;
            case 0x7afd: selected = (ushort)((selected & 0xff) | (value << 8)); break;
            case 0x78fd:
                if (!collecting) { lastResult = ExpansionResult.InvalidFrame; break; }
                if (stagingCount == staging.Length) { overflow = true; lastResult = ExpansionResult.InvalidFrame; break; }
                staging[stagingCount++] = value;
                break;
            case 0x79fd: Control(value, masterTick); break;
        }
    }
    private void Control(byte verb, long tick)
    {
        switch (verb)
        {
            case 1:
                if (hasResponse || pendingId != 0 || collecting) { lastResult = ExpansionResult.Busy; break; }
                Array.Clear(staging); stagingCount = 0; overflow = false; collecting = true; latched = selected;
                lastResult = ExpansionResult.Accepted;
                break;
            case 2:
                if (hasResponse || pendingId != 0) { lastResult = ExpansionResult.Busy; break; }
                if (!collecting) { lastResult = ExpansionResult.InvalidFrame; break; }
                collecting = false; Submit(tick);
                break;
            case 3:
                if (collecting) { Array.Clear(staging); collecting = overflow = false; stagingCount = 0; }
                break;
            case 4: responseCursor = 0; break;
            case 5: hasResponse = false; responseLength = 0; responseCursor = 0; break;
            // The row's enable bit (design contract 2): it gates the row's contribution to the machine
            // INT line only; a queue that fills while disabled asserts the line when enabled.
            case 6:
                if (RowInterrupt is null) { lastResult = ExpansionResult.Unsupported; break; }
                RowInterrupt.Enabled = true;
                lastResult = ExpansionResult.Accepted;
                break;
            case 7:
                if (RowInterrupt is null) { lastResult = ExpansionResult.Unsupported; break; }
                RowInterrupt.Enabled = false;
                lastResult = ExpansionResult.Accepted;
                break;
            // The process queue (hc2000-side-processes): 8 has 7F9D read it, 9 the row's own queue again; 10 and 11 its
            // enable bit. None of them touches a request being collected or a response.
            case 8 or 9 or 10 or 11:
                if (RowInterrupt is null) { lastResult = ExpansionResult.Unsupported; break; }
                if (verb < 10) RowInterrupt.ProcessSelected = verb == 8; else RowInterrupt.ProcessEnabled = verb == 10;
                break;
            // 12: the main moved an output page's tail; units waiting for room are delivered when they fit now.
            case 12: RetryOutputs(tick); break;
            default: lastResult = ExpansionResult.InvalidFrame; break;
        }
    }
    private void Submit(long tick)
    {
        if (overflow || stagingCount < HeaderBytes || staging[0] != 1 || staging[2] != 0 || staging[3] != 0 ||
            U32(4) > MaxRequestPayload || U32(4) != stagingCount - HeaderBytes || U64(8) == 0)
        { Emit(ExpansionResult.InvalidFrame); return; }
        if (latched > units.Length) { Emit(ExpansionResult.NotFound); return; }
        var op = staging[1];
        var allZero = U64(16) == 0 && U64(24) == 0 && U64(32) == 0;
        if ((!allZero || op != 1) && (U64(16) == 0 || U64(24) == 0 || U64(32) == 0))
        { Emit(ExpansionResult.InvalidFrame); return; }
        var grant = latched == 0 ? default : arena.GetGrant(latched);
        var unit = latched == 0 ? null : units[latched - 1];
        if (!allZero && (U64(16) != (latched == 0 ? 1ul : grant.ResourceEpoch) ||
            U64(24) != (unit?.ExecutionEpoch ?? 1) || U64(32) != (latched == 0 ? 1ul : grant.MapEpoch)))
        { Emit(ExpansionResult.StaleEpoch); return; }
        if (latched == 0 && op is not (1 or 14 or 16 or 20 or 21 or 22 or 23 or 24)) { Emit(ExpansionResult.DeniedOrigin); return; }
        if (latched != 0 && op is 20 or 21 or 22 or 23 or 24) { Emit(ExpansionResult.DeniedOrigin); return; }
        var data = staging.AsSpan(HeaderBytes, stagingCount - HeaderBytes);
        if (!ValidPayload(op, data)) { Emit(ExpansionResult.InvalidFrame); return; }
        // A unit running a burst may be ahead of this request: every operation that reads or changes its execution
        // first puts it back where the machine's order has it (hc2000-fast-emulation). QUERY reads nothing a burst
        // changes; MAIL SEND and MAIL ACK touch only the mailbox, which a burst never reads.
        if (unit is not null) UnitTouched?.Invoke(latched);
        if (unit is not null && op is not (1 or 11 or 13)) BeforeUnitOperation?.Invoke(latched);
        if (op == 1) { Emit(ExpansionResult.Accepted, Query()); return; }
        if (op is 14 or 16) { MapOp(op, data); return; }
        if (op == 20) { MailSet(data, tick); return; }
        if (op is 21 or 22) { StoreOp(op, data, tick); return; }
        if (op == 23) { StoreGather(data, tick); return; }
        if (op == 24) { ReplaceImageSet(data, tick); return; }
        if (op == 15) { Handoff(data); return; }
        if (unit is null) throw new InvalidOperationException("Missing admitted compute.");
        if (op is 25 or 26) { ProcessOp(op, unit, data, tick); return; }
        if (tick < (op is 11 or 13 ? unit.OrderedLastMasterTick : unit.LastMasterTick)) { Emit(ExpansionResult.InvalidState); return; }
        if (op is 2 or 3 or 4 or 10 && unit.ExecutionEpoch == ulong.MaxValue)
        { Emit(ExpansionResult.ResourceLimit); return; }
        if (op is 2 or 10 && !OwnedCardsQuiescent(latched))
        { Emit(ExpansionResult.Busy); return; }
        switch (op)
        {
            case 2: // RESET: never wait for instruction retirement.
            case 6: // PAUSE acknowledges one cycle-safe frontier, including a partial instruction.
                if (op == 6 && arena.OwnsExchange(latched))
                { Emit(ExpansionResult.InvalidState); return; }
                if (unit.Runnable)
                {
                    pendingId = latched; pendingOperation = op;
                    lastResult = ExpansionResult.Accepted; // No response until owner acknowledgment.
                    return;
                }
                if (op == 2) { arena.RevokeExchange(latched); unit.Reset(tick); Mmu?.ClearFault(latched); }
                else if (unit.Lifecycle is ExpansionLifecycle.Paused or ExpansionLifecycle.Faulted)
                { Emit(ExpansionResult.InvalidState); return; }
                else unit.Pause(tick);
                break;
            case 3:
                if (unit.Lifecycle != ExpansionLifecycle.ResetStopped) { Emit(ExpansionResult.InvalidState); return; }
                arena.RevokeExchange(latched);
                unit.Fill(data[0]); break;
            case 4:
                if (!unit.MutableImage) { Emit(ExpansionResult.InvalidState); return; }
                arena.RevokeExchange(latched);
                unit.ReplaceImage(BinaryPrimitives.ReadUInt16LittleEndian(data), data[8..]); break;
            case 5:
                if (!unit.Stable || !unit.Retired && unit.Lifecycle != ExpansionLifecycle.Paused)
                { Emit(ExpansionResult.InvalidState); return; }
                Emit(ExpansionResult.Accepted, unit.Copy(BinaryPrimitives.ReadUInt16LittleEndian(data),
                    checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data[4..])))); return;
            case 7:
                if (unit.Lifecycle != ExpansionLifecycle.ResetStopped) { Emit(ExpansionResult.InvalidState); return; }
                unit.Start(tick); break;
            case 8:
                if (unit.Lifecycle is not (ExpansionLifecycle.Paused or ExpansionLifecycle.ServiceIdle))
                { Emit(ExpansionResult.InvalidState); return; }
                arena.RevokeExchange(latched);
                unit.Resume(tick); break;
            case 9:
                if (!unit.Stable || !unit.Retired && unit.Lifecycle != ExpansionLifecycle.Paused)
                { Emit(ExpansionResult.InvalidState); return; }
                var json = JsonSerializer.SerializeToUtf8Bytes(unit.CaptureFrontier(), jsonOptions);
                if (json.Length > 4096) { Emit(ExpansionResult.ResourceLimit); return; }
                var observed = new byte[4 + json.Length + 65536];
                BinaryPrimitives.WriteUInt32LittleEndian(observed, (uint)json.Length); json.CopyTo(observed, 4);
                for (var i = 0; i < 65536; i++) observed[4 + json.Length + i] = unit.ReadMemory((ushort)i);
                Emit(ExpansionResult.Accepted, observed); return;
            case 10:
                if (!unit.MutableImage || unit.HasWork) { Emit(ExpansionResult.InvalidState); return; }
                if (grant.ResourceEpoch == ulong.MaxValue || grant.MapEpoch == ulong.MaxValue)
                { Emit(ExpansionResult.ResourceLimit); return; }
                var pages = new ExpansionPageMap(BinaryPrimitives.ReadUInt16LittleEndian(data),
                    BinaryPrimitives.ReadUInt16LittleEndian(data[2..]), BinaryPrimitives.ReadUInt16LittleEndian(data[4..]),
                    BinaryPrimitives.ReadUInt16LittleEndian(data[6..]));
                // Allocate the replacement lease before publication; no allocation can fail after the zero/map commit.
                var replacement = new ExpansionMemoryLease(arena,
                    new(latched, checked(grant.ResourceEpoch + 1), checked(grant.MapEpoch + 1), pages));
                if (!arena.TryRepurpose(grant, pages)) { Emit(ExpansionResult.InvalidState); return; }
                unit.Reset(tick, replacement); break;
            case 11:
                var sent = unit.Mailbox.SendInbox(data);
                if (sent == ExpansionResult.Accepted) { unit.Wake(tick); ProcessWoke(unit); }
                Emit(sent); return;
            case 12:
                var read = unit.Mailbox.ReadOutbox(out var frame);
                if (read == ExpansionResult.Accepted && unit.Lifecycle == ExpansionLifecycle.ServiceIdle &&
                    latched <= ExpansionArena.ComputeCount) // the exchange window is the compute job ABI; drivers never latch
                {
                    if (arena.ExchangeLive && !arena.OwnsExchange(latched)) { Emit(ExpansionResult.Busy); return; }
                    var retained = unit.CaptureFrontier();
                    if (retained.Halted || retained.Registers.PC >= 0xc000 || retained.Registers.SP > 0xbfff)
                    { Emit(ExpansionResult.InvalidState); return; }
                    if (!arena.TryInstallExchange(latched)) { Emit(ExpansionResult.Busy); return; }
                }
                Emit(read, frame); return;
            case 13:
                Emit(unit.Mailbox.AcknowledgeOutbox(BinaryPrimitives.ReadUInt64LittleEndian(data))); return;
            case 17:
            {
                // LEND: the selected unit lends one of its pages to a registered card (design contract 1).
                // Payload: u16 cardId + u16 page. The card must be registered, no channel may hold a
                // transfer on the page, and the page must not be lent; the arena re-checks ownership.
                var cardId = BinaryPrimitives.ReadUInt16LittleEndian(data);
                var page = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
                if (Dma is null || !Dma.HasCard(cardId) || Dma.HasChannelOnPage(page) || arena.PageIsLent(page))
                { Emit(ExpansionResult.InvalidState); return; }
                Emit(arena.TryLendPage(latched, cardId, page) ? ExpansionResult.Accepted : ExpansionResult.InvalidState);
                return;
            }
            case 18:
            {
                // UNLEND: the owner ends the loan explicitly (the DMA settling it is the other end).
                // Payload: u16 cardId + u16 page; the loan must name both and no channel may be on it.
                var cardId = BinaryPrimitives.ReadUInt16LittleEndian(data);
                var page = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
                if (Dma is null || Dma.HasChannelOnPage(page) || !arena.PageLentTo(page, cardId))
                { Emit(ExpansionResult.InvalidState); return; }
                arena.EndLentPage(cardId, page);
                Emit(ExpansionResult.Accepted);
                return;
            }
            case 19:
            {
                // SET UNIT CLOCK (design contract 4): payload byte = the MainCpuSpeed target (0-4, 5 = 140 MHz).
                // Stable units only: a running unit keeps its epoch's ratio until its next rebase.
                if (!unit.Stable) { Emit(ExpansionResult.InvalidState); return; }
                unit.SetClockTarget(data[0]);
                Emit(ExpansionResult.Accepted);
                return;
            }
            default: Emit(ExpansionResult.Unsupported); return;
        }
        Emit(ExpansionResult.Accepted);
    }
    public void AcknowledgeFrontier(ushort id, long masterTick)
    {
        VerifyOwner();
        if (pendingId != id || pendingId == 0) return;
        var unit = GetUnit(id);
        if (unit.LastMasterTick != masterTick) throw new InvalidOperationException("Control acknowledgment needs the committed frontier.");
        var op = pendingOperation;
        pendingId = 0; pendingOperation = 0;
        if (op == 2 && !OwnedCardsQuiescent(id)) { Emit(ExpansionResult.Busy); return; }
        if (op == 2) { arena.RevokeExchange(id); unit.Reset(masterTick); Mmu?.ClearFault(id); } else unit.Pause(masterTick);
        Emit(ExpansionResult.Accepted);
    }
    // Full-X5 root map ops (host-composed Mmu only; refused as Unsupported without it - the
    // compatibility profile gate). One outstanding request; no effect beyond an explicit error.
    private void MapOp(byte op, ReadOnlySpan<byte> data)
    {
        if (Mmu is null) { Emit(ExpansionResult.Unsupported); return; }
        var holder = latched;
        if (holder >= 1 && holder <= ExpansionArena.ComputeCount)
        { Emit(ExpansionResult.Unsupported); return; } // compute units never own a map
        if (op == 14)
        {
            if (holder == 0 && Services?.MainMapBusy == true) { Emit(ExpansionResult.Busy); return; }
            var slots = new ExpansionMmuSlot[ExpansionMmu.SlotCount];
            for (var i = 0; i < ExpansionMmu.SlotCount; i++)
            {
                var b = 16 + i * 16;
                slots[i] = new((ExpansionSlotKind)data[b], (ExpansionSlotCaps)data[b + 1],
                    BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(b + 2, 4)));
            }
            var expectedUnit = BinaryPrimitives.ReadUInt64LittleEndian(data);
            if (holder == 0 ? expectedUnit != 1 : expectedUnit != units[holder - 1].ExecutionEpoch)
            { Emit(ExpansionResult.StaleEpoch); return; }
            var expectedMap = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(8, 8));
            Emit(Mmu.TryMap((ushort)holder, expectedMap, slots));
            return;
        }
        // op 16 MAP_OBSERVE: bounded observation, no receipt overwrite while a response is unread.
        var state = Mmu.Capture((ushort)holder);
        var payload = new byte[4 * 16 + 8 + 1 + 2 + 1 + 8];
        var observed = new[] { state.Slot0, state.Slot1, state.Slot2, state.Slot3 };
        for (var i = 0; i < ExpansionMmu.SlotCount; i++)
        {
            payload[i * 16] = (byte)observed[i].Kind;
            payload[i * 16 + 1] = (byte)observed[i].Caps;
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(i * 16 + 2, 4), observed[i].Target);
        }
        var cursor = 4 * 16;
        BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(cursor, 8), state.MapEpoch); cursor += 8;
        payload[cursor++] = state.Fault is null ? (byte)0 : (byte)1;
        if (state.Fault is not null)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(cursor, 2), state.Fault.Value.Address); cursor += 2;
            payload[cursor++] = (byte)state.Fault.Value.Access;
            BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(cursor, 8), state.Fault.Value.MapEpoch);
        }
        Emit(ExpansionResult.Accepted, payload);
    }

    // v1 static owner table: the initial table is empty; HANDOFF transfers one device slot between
    // two quiescent driver units and publishes atomically (single cell + epoch, machine-owner thread).
    private void Handoff(ReadOnlySpan<byte> data)
    {
        if (Mmu is null) { Emit(ExpansionResult.Unsupported); return; }
        if (pendingId != 0) { Emit(ExpansionResult.Busy); return; }
        var source = latched;
        var target = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(2, 2));
        var device = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(4, 2));
        if (BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(0, 2)) != source ||
            source is < ExpansionArena.DriverFirst or > ExpansionArena.DriverLast ||
            target is < ExpansionArena.DriverFirst or > ExpansionArena.DriverLast ||
            source == target || device > deviceOwners.Length - 1)
        { Emit(ExpansionResult.InvalidFrame); return; }
        if (target > units.Length) { Emit(ExpansionResult.NotFound); return; }
        CardBinding? card = null;
        if (device != 0 && !ownedCards.TryGetValue(device, out card)) { Emit(ExpansionResult.NotFound); return; }
        var s = units[source - 1]; var t = units[target - 1];
        if (s.Lifecycle is not (ExpansionLifecycle.ServiceIdle or ExpansionLifecycle.ResetStopped) ||
            t.Lifecycle is not (ExpansionLifecycle.ServiceIdle or ExpansionLifecycle.ResetStopped) ||
            s.HasWork || t.HasWork || Mmu.Faulted(source) || Mmu.Faulted(target) ||
            !OwnedCardsQuiescent(source) || !OwnedCardsQuiescent(target) || card is not null && !card.IsQuiescent())
        { Emit(ExpansionResult.Busy); return; }
        if (device != 0)
        {
            var current = deviceOwners[device];
            if (current != 0 && current != source) { Emit(ExpansionResult.InvalidState); return; }
            if (ownerEpoch == ulong.MaxValue) { Emit(ExpansionResult.ResourceLimit); return; }
            deviceOwners[device] = (byte)target;
            ownerEpoch++;
        }
        BinaryPrimitives.WriteUInt16LittleEndian(receipt4Scratch, target);
        BinaryPrimitives.WriteUInt16LittleEndian(receipt4Scratch.AsSpan(2), device);
        Emit(ExpansionResult.Accepted, receipt4Scratch);
    }

    /// <summary>MAIL SEND SET (op 20, hc2000-3d-engine doc spec-hardware): one root request mails the same frame to a
    /// set of compute units, so a program hands a frame's jobs to all its side Z80s with one request instead of one
    /// each. Each unit gets the frame with its ordinal among the selected units (0 for the lowest) written at the
    /// named offset, when one is named, so each knows its share. All or nothing: every selected unit must carry the
    /// execution epoch the request names (StaleEpoch), have reached the request's time (InvalidState) and have an
    /// empty inbox (Busy), and the frame, with each ordinal, must be a valid mail frame (InvalidFrame), before any is
    /// delivered; then each is delivered and woken, lowest unit first, as a MAIL SEND to it would be.</summary>
    private readonly ExpansionComputeUnit[] selectedScratch = new ExpansionComputeUnit[16];
    private readonly byte[][] mailScratch = Enumerable.Range(0, 16).Select(_ => new byte[ExpansionMailbox.FrameBytes]).ToArray();
    private byte[]? gatherScratch;

    private void MailSet(ReadOnlySpan<byte> data, long tick)
    {
        var mask = BinaryPrimitives.ReadUInt16LittleEndian(data);
        var at = data[2];
        var frame = data.Slice(4, ExpansionMailbox.FrameBytes);
        if (at != 0 && at >= 9 + frame[0]) { Emit(ExpansionResult.InvalidFrame); return; }
        var selectedCount = 0;
        for (var bit = 0; bit < 16; bit++)
            if ((mask & (1 << bit)) != 0)
            {
                if (bit >= units.Length || bit + 1 > ExpansionArena.ComputeCount) { Emit(ExpansionResult.NotFound); return; }
                selectedScratch[selectedCount++] = units[bit];
            }
        for (var i = 0; i < selectedCount; i++)
        {
            var unit = selectedScratch[i];
            UnitTouched?.Invoke(unit.Id);
            var epoch = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(4 + ExpansionMailbox.FrameBytes + 8 * i, 8));
            if (epoch != unit.ExecutionEpoch) { Emit(ExpansionResult.StaleEpoch); return; }
            if (tick < unit.OrderedLastMasterTick) { Emit(ExpansionResult.InvalidState); return; }
            if (unit.Mailbox.HasInbox) { Emit(ExpansionResult.Busy); return; }
            var copy = mailScratch[i];
            frame.CopyTo(copy);
            if (at != 0) copy[at] = (byte)i;
            if (!ExpansionMailbox.IsValidFrame(copy)) { Emit(ExpansionResult.InvalidFrame); return; }
        }
        for (var i = 0; i < selectedCount; i++)
        {
            if (selectedScratch[i].Mailbox.SendInbox(mailScratch[i]) != ExpansionResult.Accepted)
                throw new InvalidOperationException("A checked mail was refused.");
            selectedScratch[i].Wake(tick);
            ProcessWoke(selectedScratch[i]);
        }
        Emit(ExpansionResult.Accepted);
    }

    /// <summary>STORE WRITE (21) and STORE READ (22), to the root: the level store every compute unit may show in a slot
    /// (ExpansionArena.Store, identity bit 19). Payload u16 store page, u16 offset in it, u32 count, then (WRITE) the
    /// bytes, which run on across page ends. A write is taken only while no compute unit runs (each reset-stopped, paused,
    /// faulted, service-idle or waiting on its mailbox, none of them past this request's time), so a unit never reads a
    /// store half old and half new: Busy otherwise, and nothing is written. A read is taken any time (only the root
    /// writes the store).</summary>
    private void StoreOp(byte op, ReadOnlySpan<byte> data, long tick)
    {
        var at = BinaryPrimitives.ReadUInt16LittleEndian(data) * ExpansionArena.PageBytes + BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        var count = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        if (!arena.HasStore) { Emit(ExpansionResult.Unsupported); return; }
        if (op == 22) { Emit(ExpansionResult.Accepted, arena.CopyStore(at, count)); return; }
        for (var id = 1; id <= Math.Min(units.Length, ExpansionArena.ComputeCount); id++)
        {
            var unit = units[id - 1];
            if (unit.Runnable || tick < unit.LastMasterTick) { Emit(ExpansionResult.Busy); return; }
        }
        // The store is this program's now: the world card gives up its pages there (hc2000-open-world).
        WorldCard?.ReleaseStore();
        arena.WriteStore(at, data[8..]);
        Emit(ExpansionResult.Accepted);
    }

    /// <summary>STORE GATHER (23), to the root (hc2000-3d-engine step 10; identity bit 22 <c>unit-gather</c>; doc
    /// spec-sharing): a table the selected compute units shared out round-robin, copied from their own memory into the
    /// level store. Payload u16 unit mask (bit n = unit n + 1), u16 the table's address in each unit, u16 an element's
    /// bytes, u16 the elements, u16 store page, u16 offset. The i-th selected unit (lowest first) gives elements i, i +
    /// n, i + 2n, ... (n units selected): each from its own memory (its own pages, as READ IMAGE reads them) at the
    /// table's address + element x size, to the store at the place given + element x size. Taken only while no compute
    /// unit runs, as STORE WRITE is: Busy otherwise, and nothing is copied.</summary>
    private void StoreGather(ReadOnlySpan<byte> data, long tick)
    {
        if (!arena.HasStore) { Emit(ExpansionResult.Unsupported); return; }
        int mask = BinaryPrimitives.ReadUInt16LittleEndian(data), address = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        int size = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]), elements = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
        var at = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]) * ExpansionArena.PageBytes + BinaryPrimitives.ReadUInt16LittleEndian(data[10..]);
        var computeUnits = Math.Min(units.Length, ExpansionArena.ComputeCount);
        var selectedCount = 0;
        for (var id = 1; id <= 16; id++)
        {
            if ((mask & 1 << (id - 1)) == 0) continue;
            if (id > computeUnits) { Emit(ExpansionResult.NotFound); return; }
            selectedScratch[selectedCount++] = units[id - 1];
        }
        for (var id = 1; id <= computeUnits; id++)
        {
            var unit = units[id - 1];
            if (unit.Runnable || tick < unit.LastMasterTick) { Emit(ExpansionResult.Busy); return; }
        }
        WorldCard?.ReleaseStore();
        if (gatherScratch is null || gatherScratch.Length < size) gatherScratch = new byte[size];
        var elemBuf = gatherScratch.AsSpan(0, size);
        for (var i = 0; i < selectedCount; i++)
            for (var element = i; element < elements; element += selectedCount)
            {
                selectedScratch[i].CopyInto((ushort)(address + element * size), elemBuf);
                arena.WriteStore(at + element * size, elemBuf);
            }
        Emit(ExpansionResult.Accepted);
    }

    private void ReplaceImageSet(ReadOnlySpan<byte> data, long tick)
    {
        var offset = BinaryPrimitives.ReadUInt16LittleEndian(data);
        int mask = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        var computeUnits = Math.Min(units.Length, ExpansionArena.ComputeCount);
        for (ushort id = 1; id <= 16; id++)
        {
            if ((mask & (1 << (id - 1))) == 0) continue;
            if (id > computeUnits) { Emit(ExpansionResult.NotFound); return; }
            UnitTouched?.Invoke(id);
            BeforeUnitOperation?.Invoke(id);
            var u = units[id - 1];
            if (tick < u.LastMasterTick || !u.MutableImage) { Emit(ExpansionResult.InvalidState); return; }
            if (u.ExecutionEpoch == ulong.MaxValue) { Emit(ExpansionResult.ResourceLimit); return; }
        }
        var image = data[8..];
        for (ushort id = 1; id <= 16; id++)
        {
            if ((mask & (1 << (id - 1))) == 0) continue;
            arena.RevokeExchange(id);
            units[id - 1].ReplaceImage(offset, image);
        }
        Emit(ExpansionResult.Accepted);
    }

    private static bool ValidPayload(byte op, ReadOnlySpan<byte> data)
    {
        switch (op)
        {
            case 24:
            {
                if (data.Length < 8) return false;
                var rOffset = BinaryPrimitives.ReadUInt16LittleEndian(data);
                var rMask = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
                var rCount = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
                return rMask != 0 && rCount is > 0 and <= 65536 && rCount <= 65536u - rOffset &&
                    (rOffset + rCount <= 0xc000 || rOffset >= 0xf000) && data.Length == 8 + (int)rCount;
            }
            case 21: case 22:
            {
                // STORE WRITE / STORE READ: u16 page, u16 offset (< 0x4000), u32 count (1..65536), the range inside the
                // store; WRITE then the bytes.
                if (data.Length < 8) return false;
                var storePage = BinaryPrimitives.ReadUInt16LittleEndian(data);
                var storeOffset = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
                var storeCount = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
                return storeOffset < ExpansionArena.PageBytes && storeCount is > 0 and <= 65536 &&
                    (long)storePage * ExpansionArena.PageBytes + storeOffset + storeCount <=
                        (long)ExpansionArena.StorePages * ExpansionArena.PageBytes &&
                    data.Length == (op == 21 ? 8 + (int)storeCount : 8);
            }
            case 23:
            {
                // STORE GATHER: u16 unit mask, u16 address, u16 element bytes (1..4096), u16 elements (1..), u16 store
                // page, u16 offset (< 0x4000); the table inside a unit's 64 KiB and its copy inside the store.
                if (data.Length != 12) return false;
                int gMask = BinaryPrimitives.ReadUInt16LittleEndian(data), gAddress = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
                int gSize = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]), gElements = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
                int gPage = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]), gOffset = BinaryPrimitives.ReadUInt16LittleEndian(data[10..]);
                var gBytes = (long)gSize * gElements;
                return gMask != 0 && gSize is >= 1 and <= 4096 && gElements > 0 && gAddress + gBytes <= 65536 &&
                    gOffset < ExpansionArena.PageBytes &&
                    (long)gPage * ExpansionArena.PageBytes + gOffset + gBytes <= (long)ExpansionArena.StorePages * ExpansionArena.PageBytes;
            }
            case 1: case 2: case 6: case 7: case 8: case 9: case 12: case 16: case 26: return data.IsEmpty;
            case 25: return data.Length == 2;
            case 3: return data.Length == 1;
            case 4: case 5:
                if (data.Length < 8 || BinaryPrimitives.ReadUInt16LittleEndian(data[2..]) != 0) return false;
                var count = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
                var offset = BinaryPrimitives.ReadUInt16LittleEndian(data);
                return count is > 0 and <= 65536 && count <= 65536u - offset &&
                    (op != 4 || offset + count <= 0xc000 || offset >= 0xf000) &&
                    data.Length == (op == 4 ? 8 + (int)count : 8);
            case 10: return data.Length == 9 && data[8] == 0;
            case 11: return data.Length == ExpansionMailbox.FrameBytes;
            case 13: return data.Length == 8;
            case 14:
                // 16-byte header (expected unit epoch + expected map epoch) + four 16-byte slot records
                // (kind, caps, target u32, 10 reserved zero bytes).
                if (data.Length != 16 + 4 * 16) return false;
                for (var i = 0; i < 4; i++)
                    if (data.Slice(22 + i * 16, 10).ContainsAnyExcept((byte)0)) return false;
                return true;
            case 15: return data.Length == 6;
            case 17: case 18: return data.Length == 4; // LEND/UNLEND: u16 cardId + u16 page.
            case 19: return data.Length == 1 && Enum.IsDefined((MainCpuSpeed)data[0]); // SET UNIT CLOCK: a MainCpuSpeed (0-5).
            case 20:
            {
                // MAIL SEND SET: u16 unit mask (bit n = compute unit n + 1), the ordinal byte's offset in the frame
                // (0: none, else 9..72), a reserved zero, the 73-byte frame, then each selected unit's execution
                // epoch (u64), lowest unit first.
                if (data.Length < 4 + ExpansionMailbox.FrameBytes) return false;
                var mask = BinaryPrimitives.ReadUInt16LittleEndian(data);
                var at = data[2];
                return mask != 0 && data[3] == 0 && (at == 0 || at is >= 9 and < ExpansionMailbox.FrameBytes) &&
                    data.Length == 4 + ExpansionMailbox.FrameBytes + 8 * System.Numerics.BitOperations.PopCount(mask);
            }
            default: return true; // Unknown operation gets Unsupported, not a guessed payload interpretation.
        }
    }
    private byte[] Query()
    {
        var data = query32Scratch;
        data.AsSpan().Clear();
        BinaryPrimitives.WriteUInt16LittleEndian(data, latched);
        data[2] = (byte)(latched == 0 ? CpuPortRole.Main : latched <= ExpansionArena.ComputeCount ? CpuPortRole.Compute : CpuPortRole.Driver);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), ExpansionArena.ComputeCount);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), ExpansionMailbox.PayloadBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), ExpansionArena.PageBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), MaxRequestPayload);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(16), 5);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(24), 1);
        return data;
    }
    private void Emit(ExpansionResult result, byte[]? payload = null)
    {
        if (hasResponse) throw new InvalidOperationException("An unread receipt cannot be overwritten.");
        var payloadLen = payload?.Length ?? 0;
        if (payloadLen > MaxObservePayload) throw new InvalidOperationException("Expansion response exceeds admission.");
        var totalLen = HeaderBytes + payloadLen;
        if (responseBuf.Length < totalLen) responseBuf = new byte[totalLen];
        var next = responseBuf;
        next.AsSpan(0, HeaderBytes).Clear();
        next[0] = 1; next[1] = (byte)result;
        BinaryPrimitives.WriteUInt32LittleEndian(next.AsSpan(4), (uint)payloadLen);
        if (stagingCount >= 16) BinaryPrimitives.WriteUInt64LittleEndian(next.AsSpan(8), U64(8));
        if (latched == 0)
        {
            next[2] = (byte)ExpansionLifecycle.Running;
            for (var offset = 16; offset <= 32; offset += 8) BinaryPrimitives.WriteUInt64LittleEndian(next.AsSpan(offset), 1);
        }
        else if (latched <= units.Length)
        {
            var unit = units[latched - 1]; var grant = arena.GetGrant(latched); next[2] = (byte)unit.Lifecycle;
            // Byte 3 bit 0 (hc2000-side-processes): a process holds the unit (ATTACHed to an output page), so a program
            // that takes every unit (the 3D engine's) leaves it alone instead of resetting it.
            if (ProcessPage(latched) != 0) next[3] = 1;
            BinaryPrimitives.WriteUInt64LittleEndian(next.AsSpan(16), grant.ResourceEpoch);
            BinaryPrimitives.WriteUInt64LittleEndian(next.AsSpan(24), unit.ExecutionEpoch);
            BinaryPrimitives.WriteUInt64LittleEndian(next.AsSpan(32), grant.MapEpoch);
        }
        if (payload is not null && payloadLen > 0) payload.CopyTo(next, HeaderBytes);
        hasResponse = true; responseLength = totalLen; responseCursor = 0; lastResult = result;
    }
    private uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(staging.AsSpan(offset));
    private ulong U64(int offset) => BinaryPrimitives.ReadUInt64LittleEndian(staging.AsSpan(offset));
    private void VerifyOwner()
    {
        if (Environment.CurrentManagedThreadId != owner && !OwnerDelegation.IsDelegatedFor(owner))
            throw new InvalidOperationException("Expansion control belongs to the emulation owner.");
    }
}
