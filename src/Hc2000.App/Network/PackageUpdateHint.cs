using System.Text;

namespace Hc2000.App.Network;

/// <summary>
/// The host side of the app hint (criterion app-hint): the app reads the same INDEX.PKG the guest
/// fetches and the PKG.DB on the guest's disk, and shows when newer tools are available. Host-only
/// and display-only: it computes nothing the guest trusts and installs nothing; the app's own
/// update stays with the installer.
///
/// "Newer" is the guest's own rule (tools/update/version.inc): each version core is three decimal
/// components of one to eight digits (leading zeroes allowed), a non-digit after the third
/// component starts an ignored suffix, and the index version must be strictly newer. Anything that
/// does not parse is "not newer". Both files are validated strictly, and a malformed file throws
/// <see cref="InvalidDataException"/> so the caller shows no hint at all.
/// </summary>
internal static class PackageUpdateHint
{
    internal sealed record Tool(string Name, string? Installed, string Available, bool Newer);
    internal sealed record Report(IReadOnlyList<Tool> Tools, bool AnythingNewer);

    private static readonly string DbHeader = "PKGDB 1";
    private static readonly char[] NameStem =
    {
        'A', 'B', 'C', 'D', 'E', 'F', 'G', 'H', 'I', 'J', 'K', 'L', 'M', 'N', 'O', 'P', 'Q', 'R', 'S',
        'T', 'U', 'V', 'W', 'X', 'Y', 'Z', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '_', '-',
    };

    /// <summary>Compares every index row against the installed database: absent rows and rows whose
    /// index version is strictly newer than the installed one form the hint.</summary>
    internal static Report Compare(ReadOnlySpan<byte> index, ReadOnlySpan<byte> database)
    {
        var rows = VerifiedPackageMetadata.ParseIndex(index);
        var installed = ParseDatabase(database);
        var tools = new List<Tool>(rows.Count);
        foreach (var row in rows)
        {
            string? have = installed.TryGetValue(row.Name, out var version) ? version : null;
            bool newer = have is null || IsStrictlyNewer(row.Version, have);
            tools.Add(new Tool(row.Name, have, row.Version, newer));
        }
        return new Report(tools, tools.Any(tool => tool.Newer));
    }

    /// <summary>PKG.DB v1 (tools/update/pkgdb.inc): the header line, then rows of NAME VERSION
    /// SHA256, names strictly ascending; the 9-byte header alone is the valid empty database. As a
    /// CP/M text file the on-disk records are 1A-padded after the final CRLF (update.asm's
    /// UpdatePkgTrim strips exactly that before pkgdb_open); only that padding is accepted.</summary>
    internal static IReadOnlyDictionary<string, string> ParseDatabase(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.Length;
        while (end > 0 && bytes[end - 1] == 0x1A) end--;
        if (!bytes[..end].EndsWith("\r\n"u8))
            throw new InvalidDataException("Database padding differs.");
        foreach (byte value in bytes[..end])
            if (value is not (13 or 10 or >= 32 and <= 126))
                throw new InvalidDataException("Database is not ASCII text.");
        var lines = Encoding.ASCII.GetString(bytes[..end]).Split("\r\n", StringSplitOptions.None);
        if (lines[0] != DbHeader)
            throw new InvalidDataException("Database header differs.");
        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        string? previous = null;
        for (var i = 1; i < lines.Length - 1; i++)
        {
            var fields = lines[i].Split(' ');
            if (fields.Length != 3 || !ValidName(fields[0]) || !ValidVersion(fields[1]) || !ValidSha(fields[2]))
                throw new InvalidDataException("Database row differs.");
            if (previous is not null && string.CompareOrdinal(previous, fields[0]) >= 0)
                throw new InvalidDataException("Database names are not strictly ascending.");
            rows.Add(fields[0], fields[1]);
            previous = fields[0];
        }
        return rows;
    }

    /// <summary>The guest's version rule (version.inc): the core is three decimal components of one
    /// to eight digits; a non-digit after the third component starts the ignored suffix; strictly
    /// newer only, so equal or older index versions never form a hint.</summary>
    internal static bool IsStrictlyNewer(string available, string installed)
        => TryCore(available, out var offered) && TryCore(installed, out var current) && offered.CompareTo(current) > 0;

    private static bool TryCore(string version, out (int, int, int) core)
    {
        core = (0, 0, 0);
        var parts = new[] { "", "", "" };
        var part = 0;
        for (var i = 0; i < version.Length && part < 3; i++)
        {
            var c = version[i];
            if (c is >= '0' and <= '9')
            {
                if (parts[part].Length == 8) return false;
                parts[part] += c;
                continue;
            }
            if (c == '.' && part < 2 && parts[part].Length > 0)
            {
                part++;
                continue;
            }
            if (part < 2 || parts[part].Length == 0) return false;
            return Triples(parts, out core);
        }
        return part == 2 && parts[2].Length > 0 && Triples(parts, out core);
    }

    private static bool Triples(string[] parts, out (int, int, int) core)
    {
        core = (int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2]));
        return true;
    }

    private static bool ValidName(string name)
    {
        if (name.Length is < 5 or > 12 || !name.EndsWith(".COM", StringComparison.Ordinal)) return false;
        var stem = name.AsSpan(0, name.Length - 4);
        foreach (var character in stem)
            if (!NameStem.Contains(character)) return false;
        return true;
    }

    private static bool ValidVersion(string version)
        => version.Length is >= 1 and <= 32 && version.All(c => c is >= '!' and <= '~');

    private static bool ValidSha(string sha)
        => sha.Length == 64 && sha.All(character => character is >= '0' and <= '9' or >= 'A' and <= 'F');
}
