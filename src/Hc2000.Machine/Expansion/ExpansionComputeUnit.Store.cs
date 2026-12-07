namespace Hc2000.Machine.Expansion;

/// <summary>
/// A compute unit's windows onto the level store (hc2000-3d-engine; identity bit 19 <c>unit-memory</c>; doc
/// spec-hardware; <see cref="ExpansionArena.StorePages"/>). Its own Z80 puts any page of the store in any of its four
/// 16 KiB slots with one <c>OUT (C),A</c>: the port's low byte is <c>0xx10111</c>, bits 5-6 the slot (0x17 slot 0 at
/// 0000, 0x37 slot 1 at 4000, 0x57 slot 2 at 8000, 0x77 slot 3 at C000), B:A the store page (0-255); 0xFFFF (any value
/// past the store) gives the slot its own page back. A slot that shows a store page is read-only: the unit's fetches
/// and reads see the store, its writes change nothing (as a ROM's). IN gives 1 when the slot shows a store page, 0 when
/// it shows its own. Bit 7 is decoded: 0x97-0xF7 are not the units' (the main's serial port is at 0xF7). Only the unit's
/// own Z80 sees a window: the controller's operations (REPLACE
/// IMAGE, READ IMAGE, OBSERVE, mail), loans and card uploads always reach the unit's own pages, which keep their bytes
/// under a window. A driver unit's map is its MMU: its window ports do nothing.
/// </summary>
public sealed partial class ExpansionComputeUnit
{
    internal const ushort WindowPortMatch = 0x17, WindowPortMask = 0x9f, OwnPage = 0xffff;
    private readonly ushort[] windows = [OwnPage, OwnPage, OwnPage, OwnPage];
    private bool windowed;

    internal static bool IsWindowPort(ushort port) => (port & WindowPortMask) == WindowPortMatch;

    /// <summary>The ports only a unit reaches: the math port, the window ports and the cycle counter.</summary>
    internal static bool IsUnitPort(ushort port) => IsMathPort(port) || IsWindowPort(port) || IsCyclePort(port);

    private byte ReadWindow(ushort port) => (byte)(windows[(port >> 5) & 3] == OwnPage ? 0 : 1);

    private void WriteWindow(ushort port, byte value)
    {
        var slot = (port >> 5) & 3;
        if (Kind != "compute" || !memory.HasStore) return;
        var page = (ushort)((port & 0xff00) | value);
        var next = page < ExpansionArena.StorePages ? page : OwnPage;
        if (windows[slot] != next)
        {
            windows[slot] = next;
            core.InvalidateTurboSlot(slot);
        }
        windowed = windows[0] != OwnPage || windows[1] != OwnPage || windows[2] != OwnPage || windows[3] != OwnPage;
    }

    /// <summary>A byte as the unit's own Z80 reads it: through a window, the store's; else its own page's.</summary>
    internal byte CpuRead(ushort address)
    {
        if (!windowed) return memory.Read(address);
        var page = windows[address >> 14];
        return page == OwnPage ? memory.Read(address) : memory.ReadStore(page, (ushort)(address & 0x3fff));
    }

    /// <summary>Whether the slot of <paramref name="address"/> shows a store page: the unit's write there changes nothing.</summary>
    internal bool ShowsStore(ushort address) => windowed && windows[address >> 14] != OwnPage;

    /// <summary>Whether any of this unit's four slots currently maps <paramref name="storePage"/> (0..255).</summary>
    internal bool MapsStorePage(int storePage) =>
        windowed && (windows[0] == storePage || windows[1] == storePage || windows[2] == storePage || windows[3] == storePage);

    internal ExpansionWindowState? CaptureWindows() =>
        windowed ? new(windows[0], windows[1], windows[2], windows[3]) : null;

    internal void AdoptWindows(ExpansionWindowState? state)
    {
        windows[0] = state?.Slot0 ?? OwnPage; windows[1] = state?.Slot1 ?? OwnPage;
        windows[2] = state?.Slot2 ?? OwnPage; windows[3] = state?.Slot3 ?? OwnPage;
        windowed = state is not null;
        core.ClearTurboCache();
    }

    private void ResetWindows() => AdoptWindows(null);

    /// <summary>In a burst, after a window port write: the burst bus's slots as the windows now are.</summary>
    private void BurstWindowBases()
    {
        for (var slot = 0; slot < 4; slot++)
        {
            bus.Writable[slot] = windows[slot] == OwnPage;
            bus.Bases[slot] = bus.Writable[slot] ? bus.OwnBases[slot] : ExpansionArena.StorePhysical(windows[slot]);
        }
    }

    /// <summary>The burst bus's view: the physical base of each slot (a store page's where a window shows one) and
    /// which slots take writes.</summary>
    private void WindowBases(int[] bases, bool[] writable)
    {
        for (var slot = 0; slot < 4; slot++)
        {
            writable[slot] = windows[slot] == OwnPage;
            if (!writable[slot]) bases[slot] = ExpansionArena.StorePhysical(windows[slot]);
        }
    }
}

/// <summary>A unit's four window selections in a snapshot (additive: absent when every slot shows the unit's own page,
/// and in documents before it). 0xFFFF is the own page; anything else a store page (0-255).</summary>
internal sealed record ExpansionWindowState(ushort Slot0, ushort Slot1, ushort Slot2, ushort Slot3);
