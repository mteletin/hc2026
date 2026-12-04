using System.Buffers.Binary;

namespace Hc2000.Machine.Expansion;

/// <summary>
/// Side processes (hc2000-side-processes, doc design): a compute unit ATTACHed (25) to an output page delivers its
/// output there with the local OUTPUT command (74FD = 8), and its done, mailbox wait and output are raised on the row's
/// process queue instead of 7F9D. DETACH (26) ends it. The page is a ring with a 16-byte header the controller keeps
/// (head, state, exit code, flags, total) and the main side reads (it moves the tail itself). A delivery that does not
/// fit parks the unit (WaitingOutput) until row verb 12 finds room for it; nothing is ever dropped.
/// </summary>
public sealed partial class ExpansionController
{
    /// <summary>The output descriptor in a process unit's memory: u16 span address, u16 span length, flags (bit 0 the
    /// last delivery, the process ended), exit code.</summary>
    public const ushort OutputDescriptorAt = 0xbff0;

    private readonly ushort[] processPages = new ushort[ExpansionArena.ComputeCount];
    // Each attached unit's start (the tick of its ATTACH): its run time in the page counts from here.
    private readonly long[] processStarts = new long[ExpansionArena.ComputeCount];

    /// <summary>The output page unit <paramref name="id"/> is attached to, 0 for none.</summary>
    public ushort ProcessPage(ushort id) => id is >= 1 and <= ExpansionArena.ComputeCount ? processPages[id - 1] : (ushort)0;

    /// <summary>ATTACH (25): payload u16 output page. The unit must be stable (before START, or stopped); the page's
    /// header is set to a fresh, empty, running ring. DETACH (26): no payload; the unit's sources go to 7F9D again.</summary>
    private void ProcessOp(byte op, ExpansionComputeUnit unit, ReadOnlySpan<byte> data, long tick)
    {
        if (latched > ExpansionArena.ComputeCount) { Emit(ExpansionResult.DeniedOrigin); return; }
        if (op == 26) { processPages[latched - 1] = 0; Emit(ExpansionResult.Accepted); return; }
        var page = BinaryPrimitives.ReadUInt16LittleEndian(data);
        if (!ExpansionArena.IsProcessOutputPage(page)) { Emit(ExpansionResult.InvalidFrame); return; }
        if (!unit.Stable) { Emit(ExpansionResult.InvalidState); return; }
        for (var i = 0; i < processPages.Length; i++)
            if (i != latched - 1 && processPages[i] == page) { Emit(ExpansionResult.Busy); return; }
        var header = arena.ProcessOutputPage(page)[..ExpansionArena.OutputDataAt];
        header.Clear();
        header[ExpansionArena.OutputMagicAt] = (byte)'O';
        processPages[latched - 1] = page;
        processStarts[latched - 1] = tick;
        Emit(ExpansionResult.Accepted);
    }

    /// <summary>A lifecycle change of compute unit <paramref name="unit"/>: on the process queue when it is attached
    /// (and its page's state follows), else on 7F9D as always. True when the process queue took it.</summary>
    internal bool RaiseProcessLifecycle(ExpansionComputeUnit unit, long tick)
    {
        var page = ProcessPage(unit.Id);
        if (page == 0 || RowInterrupt is not { } row) return false;
        ProcessClock(unit.Id, tick);
        var bytes = arena.ProcessOutputPage(page);
        switch (unit.Lifecycle)
        {
            case ExpansionLifecycle.Halted:
            case ExpansionLifecycle.ServiceIdle:
                if (bytes[ExpansionArena.OutputStateAt] == 0)
                {
                    // Ended without its runtime's last delivery: exit code FFh.
                    bytes[ExpansionArena.OutputStateAt] = 1;
                    bytes[ExpansionArena.OutputExitAt] = 0xff;
                }
                bytes[ExpansionArena.OutputFlagsAt] &= 0xfe;
                row.RaiseProcess(ExpansionRowInterruptSource.UnitDone, unit.Id);
                return true;
            case ExpansionLifecycle.WaitingMailbox:
                bytes[ExpansionArena.OutputFlagsAt] |= 1;
                row.RaiseProcess(ExpansionRowInterruptSource.UnitMailboxWait, unit.Id);
                return true;
            default:
                return true;
        }
    }

    /// <summary>A message woke an attached unit: its page no longer says it waits for one.</summary>
    private void ProcessWoke(ExpansionComputeUnit unit)
    {
        var page = ProcessPage(unit.Id);
        if (page != 0 && unit.Lifecycle != ExpansionLifecycle.WaitingMailbox)
            arena.ProcessOutputPage(page)[ExpansionArena.OutputFlagsAt] &= 0xfe;
    }

    /// <summary>A unit that just asked for OUTPUT: deliver its span now when its page has room, and run it on. A unit
    /// that is not attached, or names a span outside its memory, runs on with nothing delivered.</summary>
    internal void DeliverOutput(ExpansionComputeUnit unit, long tick)
    {
        if (unit.Lifecycle != ExpansionLifecycle.WaitingOutput) return;
        ProcessClock(unit.Id, tick);
        if (TryDeliver(unit) != false) unit.OutputDelivered(tick);
    }

    /// <summary>The page's run time (+12, u16): whole seconds of machine time since the unit was attached, kept while
    /// the process has not ended; written at each output, wait and end, and at row verb 12, which PS sends first.</summary>
    private void ProcessClock(ushort id, long tick)
    {
        var page = ProcessPage(id);
        if (page == 0) return;
        var bytes = arena.ProcessOutputPage(page);
        if (bytes[ExpansionArena.OutputStateAt] != 0) return;
        var seconds = Math.Clamp((tick - processStarts[id - 1]) / Hc2000.Machine.Timing.FrameTiming.MasterHz, 0, ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[ExpansionArena.OutputTimeAt..], (ushort)seconds);
    }

    /// <summary>Row verb 12: the main moved a tail. Every unit waiting for room whose span now fits is delivered and
    /// runs on.</summary>
    private void RetryOutputs(long tick)
    {
        for (var id = 1; id <= Math.Min(units.Length, ExpansionArena.ComputeCount); id++)
        {
            var unit = units[id - 1];
            ProcessClock((ushort)id, tick);
            if (unit.Lifecycle == ExpansionLifecycle.WaitingOutput && tick >= unit.LastMasterTick && TryDeliver(unit) != false)
                unit.OutputDelivered(tick);
        }
    }

    /// <summary>True: delivered. False: no room yet. Null: nothing to deliver (not attached, or a bad span).</summary>
    private bool? TryDeliver(ExpansionComputeUnit unit)
    {
        var page = ProcessPage(unit.Id);
        if (page == 0) return null;
        int address = unit.ReadMemory(OutputDescriptorAt) | unit.ReadMemory(OutputDescriptorAt + 1) << 8;
        int length = unit.ReadMemory(OutputDescriptorAt + 2) | unit.ReadMemory(OutputDescriptorAt + 3) << 8;
        var flags = unit.ReadMemory(OutputDescriptorAt + 4);
        var exit = unit.ReadMemory(OutputDescriptorAt + 5);
        if (address + length > 0x10000 || length >= ExpansionArena.OutputDataBytes) return null;
        var bytes = arena.ProcessOutputPage(page);
        int head = BinaryPrimitives.ReadUInt16LittleEndian(bytes[ExpansionArena.OutputHeadAt..]);
        int tail = BinaryPrimitives.ReadUInt16LittleEndian(bytes[ExpansionArena.OutputTailAt..]);
        const int ring = ExpansionArena.OutputDataBytes;
        if (head >= ring || tail >= ring) return null;
        var used = (head - tail + ring) % ring;
        if (length > ring - 1 - used) return false;
        for (var i = 0; i < length; i++)
        {
            bytes[ExpansionArena.OutputDataAt + head] = unit.ReadMemory((ushort)(address + i));
            head = (head + 1) % ring;
        }
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[ExpansionArena.OutputHeadAt..], (ushort)head);
        var total = BinaryPrimitives.ReadUInt32LittleEndian(bytes[ExpansionArena.OutputTotalAt..]);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[ExpansionArena.OutputTotalAt..], unchecked(total + (uint)length));
        if ((flags & 1) != 0)
        {
            bytes[ExpansionArena.OutputStateAt] = 1;
            bytes[ExpansionArena.OutputExitAt] = exit;
        }
        if (length > 0 || (flags & 1) != 0) RowInterrupt?.RaiseProcess(ExpansionRowInterruptSource.ProcessOutput, unit.Id);
        return true;
    }

    internal ushort[]? CaptureProcessPages() => processPages.All(page => page == 0) ? null : processPages.ToArray();
    internal long[]? CaptureProcessStarts() => processPages.All(page => page == 0) ? null : processStarts.ToArray();

    internal void AdoptProcessPages(ushort[]? pages, long[]? starts = null)
    {
        Array.Clear(processPages);
        Array.Clear(processStarts);
        if (starts is { Length: ExpansionArena.ComputeCount }) starts.CopyTo(processStarts, 0);
        if (pages is null) return;
        if (pages.Length != processPages.Length || pages.Any(page => page != 0 && !ExpansionArena.IsProcessOutputPage(page)))
            throw new ArgumentException("Process attachments name pages outside the process pages.");
        pages.CopyTo(processPages, 0);
    }
}
