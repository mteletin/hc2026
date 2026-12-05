namespace Hc2000.Asm;

/// <summary>Where the nonbanked CP/M 3 system sits below the BIOS: the relocated BDOS, and the system block (the page-zero
/// BDOS entry, the buffers and allocation vectors) directly below it. The same sources build both layouts; the
/// <see cref="LibraryTargets.Cpm39Define"/> define selects one (bios/src/hc2000/upgrade/cpm3.layout.inc, which must
/// agree with these values: the system builder checks the assembled symbols against them).</summary>
/// <remarks>CP/M 3.1 is the layout of the 64K and the workstation tiles' CP/M 3. CP/M 3.9 lowers the BDOS by four pages,
/// to make room for its common stub between the BDOS and the BIOS (CF00-D2FF), and lets M: and the tape volume drive
/// share drives C-F's buffers and BCBs, which keeps the TPA at 0100-A3FF on the workstation (the 512 bytes below the
/// system block hold the tape volume drive). dBASE II needs memory to A400, so that is the floor.</remarks>
public sealed record Cpm3Layout(string Name, int BdosLoad, int BufferBase, bool Cpm39)
{
    /// <summary>CP/M 3.1: BDOS at B200, system block A900-B1FF.</summary>
    public static readonly Cpm3Layout Cpm31 = new("CP/M 3.1", 0xB200, 0xA900, Cpm39: false);

    /// <summary>CP/M 3.9: BDOS at AE00, system block A600-ADFF, M: and the tape volume drive on C-F's buffers.</summary>
    public static readonly Cpm3Layout Cpm39Layout = new("CP/M 3.9", 0xAE00, 0xA600, Cpm39: true);

    /// <summary>The BDOS dispatcher: offset 6 of the relocated image.</summary>
    public int BdosEntry => BdosLoad + 6;

    /// <summary>Where page zero's BDOS entry jumps: the BDOS itself, or on 3.9 the common stub's entry, at the BDOS
    /// image's end (cpm39.sys.asm).</summary>
    public int SystemEntry => Cpm39 ? BdosLoad + 0x20E8 : BdosEntry;

    /// <summary>The SCB: image offset <c>0x1E9C</c> of the relocated BDOS.</summary>
    public int ScbBase => BdosLoad + 0x1E9C;

    /// <summary>What page zero and @MXTPA name: the <c>JP</c> to the BDOS entry at offset 6 of the system block.</summary>
    public int TpaEntry => BufferBase + 6;

    /// <summary>The SCB word the CCP and its loader read as the real BDOS entry (SCB - 4, DRI's <c>bdosbase</c>).</summary>
    public int ScbRealBdos => ScbBase - 4;

    public int ScbMxtpa => ScbBase + 0x62;

    /// <summary>The 512 bytes below the system block the workstation's cold start gives the tape volume drive.</summary>
    public int TapeArea => BufferBase - 0x200;

    /// <summary>The assembler options for a nonbanked system source in this layout: the cpm3 target's, with
    /// <see cref="LibraryTargets.Cpm39Define"/> set.</summary>
    public AssemblerOptions Options(string source)
    {
        var options = LibraryTargets.Options(source, LibraryTargets.Find("cpm3")!);
        var defines = new Dictionary<string, int>(options.Defines, StringComparer.OrdinalIgnoreCase)
        {
            [LibraryTargets.Cpm39Define] = Cpm39 ? 1 : 0,
        };
        return new() { Fill = options.Fill, Defines = defines, IncludePaths = options.IncludePaths };
    }
}
