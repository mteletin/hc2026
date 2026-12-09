using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Hc2000.Z80.Turbo;

/// <summary>
/// Decoded-block cache for the eZ80 turbo JIT across the full 16 MiB linear address space (65,536 256-byte pages),
/// keyed by (24-bit PC, ADL) and invalidated per 256-byte page on any write to compiled code.
/// </summary>
public sealed class Ez80TurboBlockCache
{
    private const int PageShift = 8;
    private const int PageCount = 65536;
    private const int BucketCount = 65536;

    internal readonly uint[] pageVersions = new uint[PageCount];
    internal readonly ulong[] codePages = new ulong[PageCount / 64];
    internal readonly Ez80TurboBlock?[] buckets = new Ez80TurboBlock?[BucketCount];
    internal uint codeEpoch;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int BucketIndex(int pc24, bool adl) =>
        ((pc24 & 0xFFFF) ^ ((pc24 >> 16) * 0x9E37) ^ (adl ? 0x8000 : 0)) & (BucketCount - 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void InvalidateAddr24(int addr24)
    {
        var page = (addr24 & 0xFFFFFF) >> PageShift;
        if ((Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(codePages), page >> 6) & (1UL << (page & 63))) != 0)
            InvalidatePageSlow(page);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void InvalidatePage24(int page24)
    {
        var page = page24 & (PageCount - 1);
        if ((Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(codePages), page >> 6) & (1UL << (page & 63))) != 0)
            InvalidatePageSlow(page);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void InvalidatePageSlow(int page)
    {
        codePages[page >> 6] &= ~(1UL << (page & 63));
        pageVersions[page]++;
        codeEpoch++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Ez80TurboBlock? Get(int pc24, bool adl)
    {
        var cur = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(buckets), BucketIndex(pc24, adl));
        while (cur is not null)
        {
            if (cur.EntryPc24 == pc24 && cur.Adl == adl)
                return IsBlockValid(cur) ? cur : null;
            cur = cur.NextInBucket;
        }
        return null;
    }

    public void Put(Ez80TurboBlock block)
    {
        var spanCount = block.PageVersions.Length;
        for (var i = 0; i < spanCount; i++)
        {
            var p = (block.StartPage24 + i) & (PageCount - 1);
            codePages[p >> 6] |= 1UL << (p & 63);
        }
        if (block.HasExtraPage)
        {
            var ep = block.ExtraPage24 & (PageCount - 1);
            codePages[ep >> 6] |= 1UL << (ep & 63);
        }
        block.CodeEpoch = codeEpoch;

        var idx = BucketIndex(block.EntryPc24, block.Adl);
        var head = buckets[idx];
        Ez80TurboBlock? prev = null;
        for (var cur = head; cur is not null; prev = cur, cur = cur.NextInBucket)
        {
            if (cur.EntryPc24 == block.EntryPc24 && cur.Adl == block.Adl)
            {
                block.NextInBucket = cur.NextInBucket;
                if (prev is null) buckets[idx] = block;
                else prev.NextInBucket = block;
                return;
            }
        }
        block.NextInBucket = head;
        buckets[idx] = block;
    }

    public void Clear()
    {
        Array.Clear(buckets);
        Array.Clear(codePages);
        for (var i = 0; i < pageVersions.Length; i++) pageVersions[i]++;
        codeEpoch++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint GetPageVersion(int page24) => pageVersions[page24 & (PageCount - 1)];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsBlockValid(Ez80TurboBlock? block)
    {
        if (block is null) return false;
        if (block.CodeEpoch == codeEpoch) return true;
        var vers = block.PageVersions;
        for (var i = 0; i < vers.Length; i++)
        {
            var p = (block.StartPage24 + i) & (PageCount - 1);
            if (vers[i] != pageVersions[p]) return false;
        }
        if (block.HasExtraPage && block.ExtraPageVersion != pageVersions[block.ExtraPage24 & (PageCount - 1)])
            return false;
        block.CodeEpoch = codeEpoch;
        return true;
    }
}
