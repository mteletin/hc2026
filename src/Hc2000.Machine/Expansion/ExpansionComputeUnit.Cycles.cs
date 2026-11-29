namespace Hc2000.Machine.Expansion;

/// <summary>
/// A unit's cycle counter (hc2000-3d-engine step 12; identity bit 23 <c>unit-cycles</c>; doc spec-hardware): the
/// T-states its own Z80 has run since a point it sets. Only its own Z80 reaches the port, as the math port: the low byte
/// is <c>0xx11011</c> (bit 7 decoded), bits 5-6 the byte.
/// <list type="table">
/// <item>OUT to 0x1B (any value): the point is now; the count is 0 here.</item>
/// <item>IN from 0x1B: latches the count, 32 bits, wrapping, and gives its low byte; IN from 0x3B, 0x5B and 0x7B give
/// the latched count's bytes 1, 2 and 3 (so the four bytes are one count).</item>
/// <item>OUT to 0x3B, 0x5B, 0x7B: nothing.</item>
/// </list>
/// "Now" is the port access's own cycle in the instruction (both IN r,(C) and OUT (C),r reach the port 9 T-states in,
/// so a count is from the start of the OUT that set the point to the start of the IN that latched it). The count is the
/// unit's own clock's T-states (its clock setting does not matter), whatever the unit ran: instructions, waits, HALT.
/// A unit RESET puts the point at its reset (T-state 0) and clears the latch.
/// </summary>
public sealed partial class ExpansionComputeUnit
{
    internal const ushort CyclePortMatch = 0x1b, CyclePortMask = 0x9f;
    private long cycleBase;
    private uint cycleLatch;

    internal static bool IsCyclePort(ushort port) => (port & CyclePortMask) == CyclePortMatch;

    /// <summary>The port access's own cycle, the same on both paths: in a burst the core has counted it when it reaches
    /// the bus; on the frontier path the access is the pending effect, one T-state (its duration) past the count.</summary>
    private long CycleNow() => bus.Open ? core.TStates : core.TStates + 1;

    private byte ReadCycles(ushort port)
    {
        var which = (port >> 5) & 3;
        if (which == 0) cycleLatch = unchecked((uint)(CycleNow() - cycleBase));
        return (byte)(cycleLatch >> (8 * which));
    }

    private void WriteCycles(ushort port)
    {
        if (((port >> 5) & 3) == 0) cycleBase = CycleNow();
    }

    internal ExpansionCycleState? CaptureCycles() =>
        cycleBase == 0 && cycleLatch == 0 ? null : new(cycleBase, cycleLatch);

    internal void AdoptCycles(ExpansionCycleState? state)
    {
        cycleBase = state?.Base ?? 0; cycleLatch = state?.Latch ?? 0;
    }

    private void ResetCycles() { cycleBase = 0; cycleLatch = 0; }
}

/// <summary>The cycle counter in a snapshot (additive: absent when its point is the unit's reset and its latch 0, and in
/// documents before it): the point as the unit's own T-state count (0 to the unit's count now), and the latch.</summary>
internal sealed record ExpansionCycleState(long Base, uint Latch);
