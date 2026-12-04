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
    private readonly ulong[] codePages = new ulong[4];
    internal readonly TurboBlock?[] blocks = new TurboBlock?[65536];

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
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TurboBlock? Get(ushort pc)
    {
        var block = blocks[pc];
        if (block is not null && (block.CodeEpoch == codeEpoch ||
            (block.EndPageIndex == block.PageIndex && block.PageVersion == pageVersions[pc >> PageShift])))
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
        block.CodeEpoch = codeEpoch;
        blocks[block.EntryPC] = block;
    }

    public void Clear()
    {
        Array.Clear(blocks);
        Array.Clear(codePages);
        for (var i = 0; i < pageVersions.Length; i++) pageVersions[i]++;
        codeEpoch++;
    }

    public uint GetPageVersion(ushort pc) => pageVersions[pc >> PageShift];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsBlockValid(TurboBlock? block) =>
        block is not null && (block.CodeEpoch == codeEpoch ||
            (block.EndPageIndex == block.PageIndex && block.PageVersion == pageVersions[block.PageIndex]));
}
