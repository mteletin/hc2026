namespace Hc2000.Asm;

/// <summary>CP/NET for CP/M 3 (hc2000-cpm3-cpnet): NETINST.COM with the requester NDOS3 attached as an RSX the way
/// GENCOM attaches one, and NETLOGIN.COM and NETMAP.COM built from the CP/M 2.2 sources with their requester check
/// asking the RSX (<c>CpNetRsx EQU 1</c>).</summary>
/// <remarks>NETINST.COM's first page is the RSX header DRI's LOADER (the front of CCP.COM) reads when a command
/// file starts with C9: at 0101 the program's length, at 0103 the pre-initialisation (a RET), and from 0110
/// 16-byte records (the RSX code's offset in the file, its length, the nonbanked flag, its name), ended by a zero
/// offset. The LOADER finds the code at offset + 100h of the loaded file, its PRL bitmap (bit 7 first, a set bit
/// adds page - 1) right after it, copies it page-aligned just under the page (0006) points into and links it; then
/// it moves the program from 0200 down to 0100. NDOS3 is assembled at 0100 and 0200 and the bitmap marks the bytes
/// that differ.</remarks>
public static class CpNet3Programs
{
    public const string RsxName = "NDOS3   ";
    private const string Folder = "src-library/extended/bios-upgrade/cpnet";

    public sealed record Programs(byte[] NetInst, byte[] NetLogin, byte[] NetMap, byte[] Rsx, byte[] RsxBitmap,
        IReadOnlyDictionary<string, int> RsxSymbols);

    public static Programs Build(string repositoryRoot)
    {
        var folder = Path.Combine(repositoryRoot, Folder);
        var ndosPath = Path.Combine(folder, "cpnet3.ndos.asm");
        var ndosSource = File.ReadAllText(ndosPath);
        const string origin = "ORG 0x0100";
        if (!ndosSource.Contains(origin, StringComparison.Ordinal))
            throw new InvalidOperationException("NDOS3 must be assembled at 0x0100.");
        var low = Assemble(ndosSource, ndosPath);
        var high = Assemble(ndosSource.Replace(origin, "ORG 0x0200", StringComparison.Ordinal), ndosPath);
        var rsx = low.ToBinary();
        if (low.Segments.Min(segment => segment.Address) != 0x100 || low.Symbols["Ndos3Base"] != 0x100
            || low.Symbols["Ndos3Next"] != 0x109 || low.Symbols["Ndos3Name"] != 0x110 || low.Symbols["Snios"] < low.Symbols["CpNetSessionFrame"])
            throw new InvalidOperationException("NDOS3 must start with its RSX prefix at 0x0100 and keep the SNIOS above its buffers.");
        var prl = SprBuilder.Create(rsx, high.ToBinary());
        var bitmap = prl.AsSpan(256 + rsx.Length).ToArray();

        var installPath = Path.Combine(folder, "cpnet3.install.asm");
        var install = Assemble(File.ReadAllText(installPath), installPath);
        if (install.Segments.Min(segment => segment.Address) != 0x100 || install.Symbols["NetInst3"] != 0x100)
            throw new InvalidOperationException("The CP/M 3 NETINST program must start at 0x0100.");
        var program = install.ToBinary();

        // The command file: the header page, the program (whole records), then the RSX's code and bitmap.
        var codeOffset = 0x100 + RoundUp(program.Length, 128);
        var file = new byte[RoundUp(codeOffset + rsx.Length + bitmap.Length, 128)];
        file[0] = 0xc9;
        file[1] = (byte)program.Length;
        file[2] = (byte)(program.Length >> 8);
        file[3] = 0xc9;
        file[0x0f] = 1;
        var record = file.AsSpan(0x10, 16);
        record[0] = (byte)codeOffset;
        record[1] = (byte)(codeOffset >> 8);
        record[2] = (byte)rsx.Length;
        record[3] = (byte)(rsx.Length >> 8);
        System.Text.Encoding.ASCII.GetBytes(RsxName).CopyTo(record[6..]);
        program.CopyTo(file, 0x100);
        rsx.CopyTo(file, codeOffset);
        bitmap.CopyTo(file, codeOffset + rsx.Length);

        var utility = File.ReadAllText(Path.Combine(folder, "cpnet.utility.inc"));
        byte[] Utility(string name, string entry)
        {
            var path = Path.Combine(folder, name);
            var source = File.ReadAllText(path);
            const string switchOff = "CpNetRsx EQU 0";
            if (!source.Contains(switchOff, StringComparison.Ordinal))
                throw new InvalidOperationException($"{name} has no {switchOff} to turn on for CP/M 3.");
            source = source.Replace(switchOff, "CpNetRsx EQU 1", StringComparison.Ordinal)
                .Replace("INCLUDE \"cpnet.utility.inc\"", utility, StringComparison.Ordinal);
            var result = Assemble(source, path);
            if (result.Segments.Min(segment => segment.Address) != 0x100 || result.Symbols[entry] != 0x100)
                throw new InvalidOperationException($"{name} must start at 0x0100.");
            return result.ToBinary();
        }
        return new(file, Utility("cpnet.login.asm", "NetLogin"), Utility("cpnet.map.asm", "NetMap"), rsx, bitmap,
            low.Symbols.ToDictionary(pair => pair.Key, pair => pair.Value - 0x100));
    }

    private static int RoundUp(int value, int unit) => (value + unit - 1) / unit * unit;

    private static AssemblyResult Assemble(string source, string path)
    {
        var result = Assembler.AssembleText(source, file: path);
        if (!result.Success)
            throw new InvalidOperationException($"{Path.GetFileName(path)}: {string.Join("; ", result.Diagnostics.Select(d => d.Message))}");
        return result;
    }
}
