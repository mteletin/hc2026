using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Hc2000.Z80.Turbo;

/// <summary>
/// Decoded-block cache per 256-byte page, dropped when the page is written (supporting self-modifying code).
/// </summary>
public sealed class TurboBlockCache
{
    private const int PageShift = 8;
    internal readonly uint[] pageVersions = new uint[256];
    internal uint codeEpoch;
    internal readonly ulong[] codePages = new ulong[4];
    internal readonly TurboBlock?[] blocks = new TurboBlock?[65536];
    internal Ez80TurboBlockCache? Ez80Cache;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void InvalidatePage(ushort address)
    {
        var page = address >> PageShift;
        if ((Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(codePages), page >> 6) & (1UL << (page & 63))) != 0)
            InvalidatePageSlow(page);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void InvalidatePageSlow(int page)
    {
        codePages[page >> 6] &= ~(1UL << (page & 63));
        pageVersions[page]++;
        codeEpoch++;
        Ez80Cache?.InvalidatePage24(page);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TurboBlock? Get(ushort pc)
    {
        var block = blocks[pc];
        if (block is not null && IsBlockValid(block))
            return block;
        return null;
    }

    public void Put(TurboBlock block)
    {
        var p0 = block.PageIndex;
        codePages[p0 >> 6] |= 1UL << (p0 & 63);
        var p1 = block.EndPageIndex;
        if (p1 != p0)
            codePages[p1 >> 6] |= 1UL << (p1 & 63);
        if (block.HasExtraPages)
        {
            var e0 = block.ExtraPage0;
            codePages[e0 >> 6] |= 1UL << (e0 & 63);
            var e1 = block.ExtraPage1;
            if (e1 != e0)
                codePages[e1 >> 6] |= 1UL << (e1 & 63);
        }
        block.CodeEpoch = codeEpoch;
        blocks[block.EntryPC] = block;
    }

    public void Clear()
    {
        Array.Clear(blocks);
        Array.Clear(codePages);
        for (var i = 0; i < pageVersions.Length; i++) pageVersions[i]++;
        codeEpoch++;
        Ez80Cache?.Clear();
    }

    public uint GetPageVersion(ushort pc) => pageVersions[pc >> PageShift];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsBlockValid(TurboBlock? block) =>
        block is not null && (block.CodeEpoch == codeEpoch ||
            (block.PageVersion == pageVersions[block.PageIndex] &&
             block.EndPageVersion == pageVersions[block.EndPageIndex] &&
             (!block.HasExtraPages || (block.ExtraPage0Version == pageVersions[block.ExtraPage0] && block.ExtraPage1Version == pageVersions[block.ExtraPage1]))));
}
