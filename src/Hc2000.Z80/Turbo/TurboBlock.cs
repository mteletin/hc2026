namespace Hc2000.Z80.Turbo;

public delegate TurboBlock? TurboBlockRunner(TurboContext ctx, TurboBlock currentBlock);

/// <summary>
/// A translated basic block of Z80 instructions with direct chaining to fallthrough and branch targets.
/// </summary>
public sealed class TurboBlock
{
    public ushort EntryPC;
    public byte PageIndex;
    public byte EndPageIndex;
    public bool HasExtraPages;
    public byte ExtraPage0;
    public byte ExtraPage1;
    public uint PageVersion;
    public uint EndPageVersion;
    public uint ExtraPage0Version;
    public uint ExtraPage1Version;
    public uint CodeEpoch;
    public int MaxCycles;
    public ushort FallthroughPC;
    public ushort BranchTargetPC;
    public bool HasBranchTarget;
    public bool IsDynamicPc;
    public TurboBlockRunner Runner = null!;
    public TurboBlock? NextBlock;
    public TurboBlock? BranchBlock;
}
