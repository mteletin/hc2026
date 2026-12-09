namespace Hc2000.Z80.Turbo;

public delegate Ez80TurboBlock? Ez80TurboBlockRunner(Ez80TurboContext ctx, Ez80TurboBlock currentBlock);

/// <summary>
/// A translated basic block of eZ80 instructions keyed by (24-bit PC, ADL),
/// with page-version invalidation across the 16 MiB linear space and direct block chaining.
/// </summary>
public sealed class Ez80TurboBlock
{
    public int EntryPc24;
    public bool Adl;
    public int StartPage24;
    public int EndPage24;
    public uint[] PageVersions = [];
    public bool HasExtraPage;
    public int ExtraPage24;
    public uint ExtraPageVersion;
    public uint CodeEpoch;
    public int MaxCycles;
    public int FallthroughPc24;
    public bool FallthroughAdl;
    public int BranchTargetPc24;
    public bool BranchTargetAdl;
    public bool HasBranchTarget;
    public bool IsDynamicPc;
    public Ez80TurboBlockRunner Runner = null!;
    public Ez80TurboBlock? NextBlock;
    public Ez80TurboBlock? BranchBlock;
    public Ez80TurboBlock? NextInBucket;
}
