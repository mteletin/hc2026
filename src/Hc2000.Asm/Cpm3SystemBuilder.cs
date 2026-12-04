namespace Hc2000.Asm;

/// <summary>Builds the nonbanked system RAM image. CCP.COM is supplied on the boot drive,
/// not installed into RAM by the linker. Platform initialization belongs to the loader.</summary>
/// <remarks>The TPA ends below everything the system owns. The system block (buffers and allocation vectors,
/// <c>cpm3.buf.asm</c>) sits directly below the BDOS at <see cref="BufferBase"/> and starts with the
/// page-zero BDOS entry <see cref="TpaEntry"/>, a jump to the BDOS; the resident BOOT block (<c>cpm3.boot.asm</c>) sits
/// in the BIOS area at <see cref="ResidentBase"/>. The SCB's @MXTPA and real-BDOS words name <see cref="TpaEntry"/>,
/// so page zero, the CCP and its loader all see a TPA of 0100 to <c>BufferBase - 1</c>.</remarks>
public static class Cpm3SystemBuilder
{
    /// <summary>The resident BOOT block: in the BIOS area, after the BIOS code and before its clock record.</summary>
    public const int ResidentBase = 0xD9C0;
    public const int ResidentEnd = 0xDAF0;

    /// <summary>The system block: the page-zero BDOS entry, then the buffers and allocation vectors, up to the BDOS.
    /// The TPA is 0100-A8FF (42.25 KiB): directory hashing is left to the banked system, so dBASE II (which needs
    /// memory to A400) fits.</summary>
    public const int BufferBase = 0xA900;

    /// <summary>What page zero and @MXTPA name: <c>JP</c> to the BDOS entry, at offset 6 of the system block, so the TPA
    /// is 0100 to <see cref="BufferBase"/> - 1.</summary>
    public const int TpaEntry = BufferBase + 6;

    /// <summary>The SCB word the CCP and its loader read as the real BDOS entry (SCB - 4, DRI's <c>bdosbase</c>).</summary>
    public const int ScbRealBdos = Cpm3SystemImage.ScbBase - 4;
    public const int ScbMxtpa = Cpm3SystemImage.ScbBase + 0x62;

    public const string ImageFileName = "CPM3-RAM.BIN";

    /// <summary>The cold start (<c>cpm3.cold.asm</c>): in the TPA part of the payload the C:-boot loader installs, entered
    /// once through the BIOS's BOOT jump. It selects the character devices (the X2 card's console when it answers),
    /// points the BOOT jump back at <see cref="ResidentBase"/> and goes on there.</summary>
    public const int ColdBase = 0x7800;
    public const int ColdEnd = 0x8000;

    public static byte[] Build(string repositoryRoot, ReadOnlySpan<byte> bdos3Spr)
    {
        var upgrade = Path.Combine(repositoryRoot, "bios", "src", "hc2000", "upgrade");
        var target = LibraryTargets.Find("cpm3")!;
        AssemblyResult Assemble(string name)
        {
            var path = Path.Combine(upgrade, name);
            var result = Assembler.Assemble(path, LibraryTargets.Options(path, target));
            if (!result.Success)
                throw new FormatException($"{name}: {string.Join("; ", result.Diagnostics)}");
            return result;
        }

        var bios = Assemble("cpm3.bios.asm");
        if (Symbol(bios, "BootBlock") != ResidentBase)
            throw new FormatException($"The BIOS's BootBlock must be the resident block at {ResidentBase:X4}.");
        if (bios.Segments.Any(segment => segment.Address < ResidentEnd && segment.Address + segment.Bytes.Length > ResidentBase))
            throw new FormatException($"The BIOS reaches into the resident BOOT block at {ResidentBase:X4}.");
        var biosBytes = new byte[Cpm3SystemImage.BiosMaxLength];
        Place(bios, biosBytes, Cpm3SystemImage.BiosBase, "BIOS");
        string[] names = ["Date", "Hour", "Min", "Sec", "OvDate", "OvHour", "OvMin", "OvSec", "StDate", "StHour", "StMin", "StSec",
            "Covec", "Lovec", "LovecSt"];
        var marks = names.Select(name => Symbol(bios, "ScbWord_" + name) - Cpm3SystemImage.BiosBase + 2).ToArray();

        byte[] image;
        try { image = Cpm3SystemImage.Link(bdos3Spr, biosBytes, marks); }
        catch (ArgumentException ex) { throw new FormatException($"CP/M 3 link: {ex.Message}", ex); }

        var resident = Assemble("cpm3.boot.asm");
        var residentBytes = image.AsSpan(ResidentBase, ResidentEnd - ResidentBase);
        Place(resident, residentBytes, ResidentBase, "resident BOOT");
        var mark = Symbol(resident, "ScbWord_Mxtpa") - ResidentBase;
        if (mark < 0 || mark > residentBytes.Length - 3 ||
            !residentBytes.Slice(mark, 3).SequenceEqual(new byte[] { 0x2a, 0x62, 0xfe }))
            throw new FormatException("The named resident @MXTPA operand must be LD HL,(FE62h).");
        residentBytes[mark + 1] = unchecked((byte)ScbMxtpa);
        residentBytes[mark + 2] = (byte)(ScbMxtpa >> 8);

        var cold = Assemble("cpm3.cold.asm");
        if (Symbol(bios, "ColdStart") != ColdBase || Symbol(cold, "ColdStart") != ColdBase)
            throw new FormatException($"The BIOS's BOOT jump and the cold start must meet at {ColdBase:X4}.");
        if (Symbol(cold, "BootBlock") != ResidentBase || Symbol(cold, "ScbBase") != Cpm3SystemImage.ScbBase
            || Symbol(cold, "BdosEntry") != Cpm3BdosRelocator.BdosEntry
            || new[] { "MResidentReady", "TapeSelectHook", "TapeXferHook", "CurrentDrive", "BcbDirM", "BcbDataM" }
                .Any(name => Symbol(cold, name) != Symbol(bios, name))
            || Symbol(cold, "BiosPaged") != Symbol(bios, "MResidentReady") + 6
            || Symbol(cold, "TapeArea") + 0x200 != BufferBase)
            throw new FormatException("The cold start must name the BOOT block, the SCB, the BDOS and the BIOS's interface where they are.");
        Place(cold, image.AsSpan(ColdBase, ColdEnd - ColdBase), ColdBase, "cold start");

        var buffers = Assemble("cpm3.buf.asm");
        Place(buffers, image.AsSpan(BufferBase, Cpm3BdosRelocator.LoadBase - BufferBase), BufferBase, "system block");
        if (Symbol(buffers, "TpaTop") != BufferBase ||
            !image.AsSpan(TpaEntry, 3).SequenceEqual(new byte[] { 0xc3, unchecked((byte)Cpm3BdosRelocator.BdosEntry), Cpm3BdosRelocator.BdosEntry >> 8 }))
            throw new FormatException($"The system block must start with the page-zero entry JP {Cpm3BdosRelocator.BdosEntry:X4} at {TpaEntry:X4}.");
        foreach (var word in new[] { ScbMxtpa, ScbRealBdos })
        {
            if ((image[word] | (image[word + 1] << 8)) != Cpm3BdosRelocator.BdosEntry)
                throw new FormatException($"SCB word {word:X4} is not the BDOS entry the relocation wrote.");
            image[word] = unchecked((byte)TpaEntry);
            image[word + 1] = (byte)(TpaEntry >> 8);
        }
        return image;
    }

    private static int Symbol(AssemblyResult result, string name) => result.Symbols.TryGetValue(name, out var address)
        ? address : throw new FormatException($"Missing CP/M 3 link symbol {name}.");

    private static void Place(AssemblyResult result, Span<byte> region, int origin, string name)
    {
        var end = origin;
        foreach (var segment in result.Segments.OrderBy(segment => segment.Address))
        {
            var offset = segment.Address - origin;
            if (segment.Address < end || (long)offset + segment.Bytes.Length > region.Length)
                throw new FormatException($"CP/M 3 {name} segment at {segment.Address:X4} overlaps or leaves its region.");
            segment.Bytes.CopyTo(region[offset..]);
            end = segment.Address + segment.Bytes.Length;
        }
        if (result.Segments.Count == 0 || result.Segments.Min(segment => segment.Address) != origin)
            throw new FormatException($"CP/M 3 {name} must start at {origin:X4}.");
    }
}
