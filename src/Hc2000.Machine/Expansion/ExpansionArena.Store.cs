namespace Hc2000.Machine.Expansion;

/// <summary>
/// The render units' level store (hc2000-3d-engine; identity bit 19 <c>unit-memory</c>; doc spec-hardware): 256 pages of
/// 16 KiB (4 MiB) of the paged RAM at arena pages 1024-1279, one copy every compute unit can show in any of its four
/// slots, read-only (<see cref="ExpansionComputeUnit"/>'s window ports). Only the root controller writes it (STORE WRITE,
/// while no compute unit runs) and reads it back (STORE READ). A named device reservation in the paged-store map's
/// device region (above the X2 planes 865-874 and the workstation's 876-882): the main cannot map it and no card's DMA
/// reaches it, so between two STORE WRITEs the bytes every unit reads are fixed. The one exception is the world card
/// (hc2000-open-world, <see cref="ExpansionWorldCard"/>), which writes its own pages (store pages 0-2 and 16-207,
/// v2.calls.inc's WorldAssetPage and WorldPoolPage) only while it holds the store for the program that drives it, and
/// gives them up at the next STORE WRITE or STORE GATHER: one program's store at a time.
/// </summary>
public sealed partial class ExpansionArena
{
    public const int StoreFirstPage = 1024, StorePages = 256;
    /// <summary>The claims' owner: no card is registered under it, so no DMA names the store.</summary>
    internal const ushort StoreClaimId = 0x5d05;
    private bool storeClaimed;

    internal bool HasStore => storeClaimed;

    /// <summary>Cold composition (the controller's): claims the store's 256 pages, main-unmappable and no DMA source,
    /// before any program runs. False when any of them already has an owner.</summary>
    internal bool TryClaimStore()
    {
        if (storeClaimed) return true;
        var claims = new ExpansionDevicePageClaim[StorePages];
        for (var index = 0; index < StorePages; index++)
            claims[index] = new((ushort)(StoreFirstPage + index), StoreClaimId, false, 0, 0, false);
        return storeClaimed = TryClaimDevicePages(claims);
    }

    /// <summary>The physical offset of a store page (0..255): the units' window reads and bursts index the arena with it.</summary>
    internal static int StorePhysical(int storePage) => Physical((ushort)(StoreFirstPage + storePage));

    internal byte ReadStore(ushort storePage, ushort intra)
    {
        VerifyOwner();
        return ram[StorePhysical(storePage) + intra];
    }

    /// <summary>STORE WRITE: <paramref name="data"/> at byte <paramref name="at"/> of the store, on across page ends.
    /// The controller checked the range and that no unit runs.</summary>
    internal void WriteStore(int at, ReadOnlySpan<byte> data)
    {
        VerifyOwner();
        if (!storeClaimed || at < 0 || (long)at + data.Length > (long)StorePages * PageBytes)
            throw new InvalidOperationException("The write is outside the level store.");
        data.CopyTo(ram.AsSpan(StorePhysical(0) + at, data.Length));
    }

    /// <summary>The whole store as the X2's span engine reads it (page p's byte o at p x 16384 + o).</summary>
    internal ReadOnlySpan<byte> StoreBytes => storeClaimed ? ram.AsSpan(StorePhysical(0), StorePages * PageBytes) : [];

    /// <summary>A single level-store page (0..255) for read-only inspection (e.g. world card block queries).</summary>
    internal ReadOnlySpan<byte> StorePageBytes(int storePage)
    {
        VerifyOwner();
        if (!storeClaimed || (uint)storePage >= StorePages)
            throw new ArgumentOutOfRangeException(nameof(storePage));
        return ram.AsSpan(StorePhysical(storePage), PageBytes);
    }

    /// <summary>World card DMA write to a single level-store page (0..255). The caller guarantees no running compute
    /// unit maps <paramref name="storePage"/> (or all units are idle at a frame boundary).</summary>
    internal void WriteStorePage(int storePage, ReadOnlySpan<byte> data)
    {
        VerifyOwner();
        if (!storeClaimed || (uint)storePage >= StorePages || data.Length > PageBytes)
            throw new InvalidOperationException("The page write is outside the level store.");
        var dst = ram.AsSpan(StorePhysical(storePage), PageBytes);
        data.CopyTo(dst);
        if (data.Length < PageBytes) dst[data.Length..].Clear();
    }

    /// <summary>World card DMA partial write into a single level-store page (0..255). The caller guarantees no
    /// running compute unit maps <paramref name="storePage"/> (or all units are idle at a frame boundary).</summary>
    internal void WriteStorePageSlice(int storePage, int offset, ReadOnlySpan<byte> data)
    {
        VerifyOwner();
        if (!storeClaimed || (uint)storePage >= StorePages || offset < 0 || offset + data.Length > PageBytes)
            throw new InvalidOperationException("The slice write is outside the level store page.");
        data.CopyTo(ram.AsSpan(StorePhysical(storePage) + offset, data.Length));
    }

    /// <summary>World card DMA single-byte write into a level-store page (0..255).</summary>
    internal void WriteStoreByte(int storePage, int offset, byte value)
    {
        VerifyOwner();
        if (!storeClaimed || (uint)storePage >= StorePages || (uint)offset >= PageBytes)
            throw new InvalidOperationException("The byte write is outside the level store page.");
        ram[StorePhysical(storePage) + offset] = value;
    }

    /// <summary>A page's 16 KiB as a card reads a page lent to it (the caller checked the loan).</summary>
    internal ReadOnlySpan<byte> LentPageBytes(ushort page) => ram.AsSpan(Physical(page), PageBytes);

    internal byte[] CopyStore(int at, int count)
    {
        VerifyOwner();
        if (!storeClaimed || at < 0 || count < 0 || (long)at + count > (long)StorePages * PageBytes)
            throw new InvalidOperationException("The read is outside the level store.");
        return ram.AsSpan(StorePhysical(0) + at, count).ToArray();
    }
}
