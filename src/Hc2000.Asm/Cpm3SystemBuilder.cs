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

    public static byte[] Build(string repositoryRoot, ReadOnlySpan<byte> bdos3Spr) =>
        Build(repositoryRoot, bdos3Spr, Cpm3Layout.Cpm31);

    /// <summary>The system image in <paramref name="layout"/>: the same sources, assembled with the layout's define, the
    /// BDOS at its load base, and the system block below it.</summary>
    public static byte[] Build(string repositoryRoot, ReadOnlySpan<byte> bdos3Spr, Cpm3Layout layout)
    {
        var upgrade = Path.Combine(repositoryRoot, "bios", "src", "hc2000", "upgrade");
        AssemblyResult Assemble(string name)
        {
            var path = Path.Combine(upgrade, name);
            var result = Assembler.Assemble(path, layout.Options(path));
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
        try { image = Cpm3SystemImage.Link(bdos3Spr, biosBytes, marks, layout); }
        catch (ArgumentException ex) { throw new FormatException($"CP/M 3 link: {ex.Message}", ex); }

        var resident = Assemble("cpm3.boot.asm");
        var residentBytes = image.AsSpan(ResidentBase, ResidentEnd - ResidentBase);
        Place(resident, residentBytes, ResidentBase, "resident BOOT");
        var mark = Symbol(resident, "ScbWord_Mxtpa") - ResidentBase;
        if (mark < 0 || mark > residentBytes.Length - 3 ||
            !residentBytes.Slice(mark, 3).SequenceEqual(new byte[] { 0x2a, 0x62, 0xfe }))
            throw new FormatException("The named resident @MXTPA operand must be LD HL,(FE62h).");
        residentBytes[mark + 1] = unchecked((byte)layout.ScbMxtpa);
        residentBytes[mark + 2] = (byte)(layout.ScbMxtpa >> 8);

        var cold = Assemble("cpm3.cold.asm");
        if (Symbol(bios, "ColdStart") != ColdBase || Symbol(cold, "ColdStart") != ColdBase)
            throw new FormatException($"The BIOS's BOOT jump and the cold start must meet at {ColdBase:X4}.");
        if (Symbol(cold, "BootBlock") != ResidentBase || Symbol(cold, "ScbBase") != layout.ScbBase
            || Symbol(cold, "BdosEntry") != layout.BdosEntry
            || new[] { "MResidentReady", "TapeSelectHook", "TapeXferHook", "CurrentDrive", "BcbDirM", "BcbDataM" }
                .Any(name => Symbol(cold, name) != Symbol(bios, name))
            || Symbol(cold, "BiosPaged") != Symbol(bios, "MResidentReady") + 6
            || Symbol(cold, "TapeArea") != layout.TapeArea)
            throw new FormatException("The cold start must name the BOOT block, the SCB, the BDOS and the BIOS's interface where they are.");
        Place(cold, image.AsSpan(ColdBase, ColdEnd - ColdBase), ColdBase, "cold start");

        var buffers = Assemble("cpm3.buf.asm");
        Place(buffers, image.AsSpan(layout.BufferBase, layout.BdosLoad - layout.BufferBase), layout.BufferBase, "system block");
        if (Symbol(buffers, "TpaTop") != layout.BufferBase ||
            !image.AsSpan(layout.TpaEntry, 3).SequenceEqual(new byte[] { 0xc3, unchecked((byte)layout.SystemEntry), (byte)(layout.SystemEntry >> 8) }))
            throw new FormatException($"The system block must start with the page-zero entry JP {layout.SystemEntry:X4} at {layout.TpaEntry:X4}.");
        if (Symbol(buffers, "DirBufCDEF") != Symbol(bios, "BufDirCDEF")
            || new[] { "BcbDirCDEF", "BcbDataCDEF", "AlvC", "AlvD", "AlvE", "AlvF", "AlvM", "AlvA", "AlvB" }
                .Any(name => Symbol(buffers, name) != Symbol(bios, name)))
            throw new FormatException("The BIOS's disk parameter headers must name the system block's buffers where they are.");
        if (layout.Cpm39) PlaceCpm39(Assemble("cpm39.sys.asm"), bios, cold, image, layout);
        foreach (var word in new[] { layout.ScbMxtpa, layout.ScbRealBdos })
        {
            if ((image[word] | (image[word + 1] << 8)) != layout.BdosEntry)
                throw new FormatException($"SCB word {word:X4} is not the BDOS entry the relocation wrote.");
            image[word] = unchecked((byte)layout.TpaEntry);
            image[word + 1] = (byte)(layout.TpaEntry >> 8);
        }
        return image;
    }

    /// <summary>CP/M 3.9's shell (cpm39.ccp.asm): CP/M 2.9's folder shell as CP/M 3's transient CCP, after DRI's
    /// program LOADER from <paramref name="driCcp"/> (DRI's CCP.COM, whose first 31Ah bytes are the loader), as CCP.COM
    /// for the 3.9 C:, whole records.</summary>
    public static byte[] BuildCpm39Shell(string repositoryRoot, ReadOnlySpan<byte> driCcp)
    {
        const int LoaderLength = 0x31A;
        var path = Path.Combine(repositoryRoot, "bios", "src", "hc2000", "upgrade", "cpm39.ccp.asm");
        var result = Assembler.Assemble(path, Cpm3Layout.Cpm39Layout.Options(path));
        if (!result.Success)
            throw new FormatException($"cpm39.ccp.asm: {string.Join("; ", result.Diagnostics)}");
        var shell = result.ToBinary(0x100);
        if (driCcp.Length < LoaderLength || !shell.AsSpan(0, LoaderLength).SequenceEqual(driCcp[..LoaderLength]))
            throw new FormatException("CP/M 3.9's shell must start with DRI's loader, as DRI's CCP.COM does.");
        var records = new byte[(shell.Length + 127) / 128 * 128];
        Array.Fill(records, (byte)0x1A);
        shell.CopyTo(records, 0);
        return records;
    }

    /// <summary>CP/M 3.9's boot screen (cpm39.bootscr.asm, the boot screen's 3.9 variant): BOOTSCR.SYS for 3.9's C:,
    /// which the shell loads at its cold start, assembled for the extended machine's facts.</summary>
    public static byte[] BuildCpm39BootScreen(string repositoryRoot) =>
        BuildCpm39Program(repositoryRoot, "cpm39.bootscr.asm", 0x3000);

    /// <summary>CP/M 3.9's BOOTSCR.COM (cpm39.bootcom.asm): the boot screen's setting and SHOW, for 3.9's C:/bin.</summary>
    public static byte[] BuildCpm39BootCommand(string repositoryRoot) =>
        BuildCpm39Program(repositoryRoot, "cpm39.bootcom.asm", 0x0100);

    private static byte[] BuildCpm39Program(string repositoryRoot, string file, int origin)
    {
        var path = Path.Combine(repositoryRoot, "bios", "src", "hc2000", "upgrade", file);
        var target = LibraryTargets.Find("hc2000-v2")!;
        var options = LibraryTargets.Options(path, target);
        options = new AssemblerOptions
        {
            Fill = options.Fill, Defines = options.Defines,
            IncludePaths = LibraryTargets.IncludePaths(Path.Combine(repositoryRoot, "src-library"), target),
        };
        var result = Assembler.Assemble(path, options);
        if (!result.Success)
            throw new FormatException($"{file}: {string.Join("; ", result.Diagnostics)}");
        if (result.Segments.Min(segment => segment.Address) != origin)
            throw new FormatException($"{file} must be assembled where it runs ({origin:X4}h).");
        var image = result.ToBinary(origin);
        var records = new byte[(image.Length + 127) / 128 * 128];
        Array.Fill(records, (byte)0x1A);
        image.CopyTo(records, 0);
        return records;
    }

    /// <summary>CP/M 3.9's stub and page (cpm39.sys.asm): the stub between the BDOS image's end and the BIOS and above
    /// the BIOS's end up to the BOOT block; the page's image at its window address in the TPA part of the payload,
    /// above the cold start and below the tape volume drive's area, which the cold start copies into the page.</summary>
    private static void PlaceCpm39(AssemblyResult system, AssemblyResult bios, AssemblyResult cold, byte[] image, Cpm3Layout layout)
    {
        int low = Symbol(system, "StubLowBase"), high = Symbol(bios, "Cpm39StubBase"), page = Symbol(system, "BdosPageBase");
        int pageEnd = page + Symbol(system, "PageRecords") * 128;
        if (low != layout.SystemEntry || Symbol(system, "StubWarmAt") != low + 3
            || low < layout.BdosLoad + Cpm3BdosRelocator.ImageLength || Symbol(bios, "BiosEnd") > high
            || page < ColdEnd || pageEnd > layout.TapeArea
            || new[] { "BdosPage", "BdosPageBase", "PageRecords", "StubConHookAt", "StubConVectorAt" }
                .Any(name => Symbol(cold, name) != Symbol(system, name)))
            throw new FormatException("CP/M 3.9's stub and page must sit where the layout, the BIOS and the cold start name them.");
        // The stub runs on DRI's BDOS's own 31-level stack (C7C7 words before lstack), which its CONOUT hook tells apart.
        int stack = Symbol(system, "StubStack"), stackTop = Symbol(system, "BdosStackTop");
        if (stack != layout.BdosLoad + 0xAE || stackTop != stack + 62 || image.AsSpan(stack, 62).ContainsAnyExcept((byte)0xC7))
            throw new FormatException("CP/M 3.9's stub stack must be DRI's BDOS stack.");
        foreach (var segment in system.Segments)
        {
            var (start, end, name) = segment.Address >= high ? (high, ResidentBase, "stub above the BIOS")
                : segment.Address >= low ? (low, Cpm3SystemImage.BiosBase, "stub below the BIOS")
                : (page, pageEnd, "page");
            if (segment.Address < start || segment.Address + segment.Bytes.Length > end)
                throw new FormatException($"CP/M 3.9's {name} segment at {segment.Address:X4} leaves its region.");
            segment.Bytes.CopyTo(image.AsSpan(segment.Address));
        }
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
