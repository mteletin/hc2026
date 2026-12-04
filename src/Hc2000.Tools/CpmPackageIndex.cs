using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Hc2000.Tools;

internal sealed record CpmPackageIndexEntry(string Name, string Version, string Target, string Path, int Size, string Sha256);

/// <summary>Parses bounded INDEX.PKG v1 data and checks content consistency, not authenticity.</summary>
internal static class CpmPackageIndex
{
    internal const int MaxIndexBytes = 4 * 1024 * 1024;
    internal const int MaxLineBytes = 4096;
    internal const int MaxEntries = 10000;

    internal static IReadOnlyList<CpmPackageIndexEntry> Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxIndexBytes) throw new InvalidDataException("Index too large.");
        // Validate before ASCII decoding, which otherwise replaces non-ASCII bytes.
        for (int i = 0; i < bytes.Length; i++)
            if (bytes[i] > 126 || (bytes[i] < 32 && bytes[i] != 13 && bytes[i] != 10))
                throw new InvalidDataException("Invalid ASCII.");
        var text = Encoding.ASCII.GetString(bytes);
        if (!text.EndsWith("\r\n", StringComparison.Ordinal)) throw new InvalidDataException("Truncated line.");
        var lines = text.Split("\r\n", StringSplitOptions.None);
        if (lines[0] != "INDEX.PKG 1") throw new InvalidDataException("Invalid header.");
        var entries = new List<CpmPackageIndexEntry>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? previous = null;
        foreach (var line in lines.Skip(1).SkipLast(1))
        {
            if (line.Length > MaxLineBytes || entries.Count >= MaxEntries) throw new InvalidDataException("Index limit exceeded.");
            var f = line.Split(' ');
            if (f.Length != 7 || f[0] != "PACKAGE" ||
                !Regex.IsMatch(f[1], @"\A[A-Z0-9_#$@!%&'(){}^~-]{1,8}\.COM\z") ||
                !Token(f[2]) || !Token(f[3]) || !SafePath(f[4]) ||
                !CanonicalSize(f[5], out int size) ||
                !Regex.IsMatch(f[6], @"\A[0-9A-F]{64}\z") ||
                !names.Add(f[1]) || !paths.Add(f[4]) ||
                (previous != null && StringComparer.Ordinal.Compare(previous, f[1]) >= 0))
                throw new InvalidDataException("Invalid package row.");
            entries.Add(new(f[1], f[2], f[3], f[4], size, f[6]));
            previous = f[1];
        }
        return entries.AsReadOnly();
    }

    // Exact ordinal filenames avoid platform-specific dictionary comparer surprises.
    internal static void Verify(IReadOnlyList<CpmPackageIndexEntry> entries, IReadOnlyDictionary<string, byte[]> files)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(files);
        var actual = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var pair in files) actual.Add(pair.Key, pair.Value);
        if (actual.Count != entries.Count) throw new InvalidDataException("File set differs from index.");
        foreach (var entry in entries)
            if (!actual.Remove(entry.Path, out var data) || data is null || data.Length != entry.Size ||
                Convert.ToHexString(SHA256.HashData(data)) != entry.Sha256)
                throw new InvalidDataException("File does not match index.");
        if (actual.Count != 0) throw new InvalidDataException("Extra files.");
    }

    private static bool Token(string s) => s.Length > 0 && s.All(c => c is >= '!' and <= '~');
    private static bool CanonicalSize(string s, out int size)
    {
        size = 0;
        return s.Length > 0 && (s.Length == 1 || s[0] != '0') && s.All(c => c is >= '0' and <= '9') &&
            int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out size);
    }
    private static bool SafePath(string path)
    {
        if (!Regex.IsMatch(path, @"\A[A-Za-z0-9_-]+\.HCPKG\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return false;
        var stem = path[..^6];
        return !Regex.IsMatch(stem, @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
