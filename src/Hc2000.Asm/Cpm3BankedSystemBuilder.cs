namespace Hc2000.Asm;

/// <summary>The banked CP/M 3 system: what common memory (C000-DFFF, seen by every bank) and bank 0 hold once it
/// runs, and <see cref="Staged"/>, the base-RAM image the C:-boot loader installs (its 7800-DAFF and DBA0-DEFF
/// regions, the same contract as the nonbanked <c>CPM3-RAM.BIN</c>): the bank-0 half staged at 7800-BFFF and the
/// common half in place. The BIOS's cold boot copies the staged half into bank 0.</summary>
public sealed record Cpm3BankedImage(byte[] Common, byte[] Bank0, byte[] Staged)
{
    public const int CommonBase = 0xC000;
    public const int CommonEnd = 0xE000;
    public const int StageBase = 0x7800;
}

/// <summary>Links the banked CP/M 3 system for the banked profile (hc2000-cpm3-banked): DRI's <c>RESBDOS3.SPR</c> at
/// C000 and the banked BIOS (<c>bios/src/hc2000/upgrade/cpm3.bnkbios.asm</c>, vectors at D300) in common,
/// <c>BNKBDOS3.SPR</c> at 9200 in bank 0 below the common base with the BIOS's bank-0 disk data at 7800. The SCB
/// fields GENCPM sets for a banked system are set here: the CCP's drive (C:) and the common base page. The faithful
/// and nonbanked builds are untouched.</summary>
public static class Cpm3BankedSystemBuilder
{
    public const int BiosFileLength = 0x10000;

    /// <summary>SCB offsets GENCPM's <c>setup$scb</c> writes: the CCP's (boot) drive and the common base word.</summary>
    public const int ScbCcpDrive = 0x13, ScbCommonBase = 0x5D;

    /// <summary>The CCP's drive, 0-based: C:, the drive the system and CCP.COM boot from.</summary>
    public const byte CcpDrive = 2;

    public static Cpm3BankedImage Build(string repositoryRoot, ReadOnlySpan<byte> residentSpr, ReadOnlySpan<byte> bankedSpr)
    {
        var path = Path.Combine(repositoryRoot, "bios", "src", "hc2000", "upgrade", "cpm3.bnkbios.asm");
        var bios = Assembler.Assemble(path, LibraryTargets.Options(path, LibraryTargets.Find("cpm3")!));
        if (!bios.Success)
            throw new FormatException($"cpm3.bnkbios.asm: {string.Join("; ", bios.Diagnostics)}");
        if (Symbol(bios, "BiosVectors") != Cpm3BankedLinker.BiosVectorAddress)
            throw new FormatException($"The banked BIOS vectors must be at {Cpm3BankedLinker.BiosVectorAddress:X4}.");
        if (Symbol(bios, "ScbBase") != Cpm3BankedLinker.ScbBase)
            throw new FormatException($"The banked BIOS's SCB must be the resident part's, {Cpm3BankedLinker.ScbBase:X4}.");

        byte[] resident, banked;
        try
        {
            resident = Cpm3BankedLinker.RelocateResident(residentSpr);
            banked = Cpm3BankedLinker.RelocateBanked(bankedSpr);
        }
        catch (ArgumentException ex) { throw new FormatException($"banked CP/M 3 link: {ex.Message}", ex); }

        var common = new byte[0x10000];
        var bank0 = new byte[0x10000];
        resident.CopyTo(common, Cpm3BankedLinker.ResidentBase);
        banked.CopyTo(bank0, Cpm3BankedLinker.BankedBase);
        var residentEnd = Cpm3BankedLinker.ResidentBase + Cpm3BankedLinker.ResidentImage;
        foreach (var segment in bios.Segments)
        {
            var end = segment.Address + segment.Bytes.Length;
            if (segment.Address >= residentEnd && end <= 0xDB00 || segment.Address >= 0xDBA0 && end <= 0xDF00)
                segment.Bytes.CopyTo(common, segment.Address);
            else if (segment.Address >= Cpm3BankedImage.StageBase && end <= Cpm3BankedLinker.BankedBase)
                segment.Bytes.CopyTo(bank0, segment.Address);
            else
                throw new FormatException(
                    $"Banked BIOS segment {segment.Address:X4}-{end - 1:X4} is outside common C600-DAFF/DBA0-DEFF and bank 0 7800-91FF.");
        }

        var scb = Cpm3BankedLinker.ScbBase;
        if (common[scb + 0x05] != 0x31)
            throw new FormatException($"The banked SCB is not at {scb:X4}.");
        common[scb + ScbCcpDrive] = CcpDrive;
        common[scb + ScbCommonBase] = Cpm3BankedImage.CommonBase & 0xFF;
        common[scb + ScbCommonBase + 1] = Cpm3BankedImage.CommonBase >> 8;

        var staged = new byte[0x10000];
        bank0.AsSpan(Cpm3BankedImage.StageBase, Cpm3BankedImage.CommonBase - Cpm3BankedImage.StageBase)
            .CopyTo(staged.AsSpan(Cpm3BankedImage.StageBase));
        common.AsSpan(Cpm3BankedImage.CommonBase, Cpm3BankedImage.CommonEnd - Cpm3BankedImage.CommonBase)
            .CopyTo(staged.AsSpan(Cpm3BankedImage.CommonBase));
        return new Cpm3BankedImage(common, bank0, staged);
    }

    private static int Symbol(AssemblyResult result, string name) => result.Symbols.TryGetValue(name, out var address)
        ? address : throw new FormatException($"Missing banked CP/M 3 link symbol {name}.");
}
