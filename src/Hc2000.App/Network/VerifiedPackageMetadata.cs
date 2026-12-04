using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Hc2000.App.Network;

/// <summary>Content metadata derived from an authenticated index and its matching package, not a signature verdict.</summary>
internal sealed record VerifiedPackageMetadata(string Name, string Version, string Target,
    int ComSize, string ComSha256, int HelpSize, string HelpSha256)
{
    internal const int MaxIndexBytes = 4 * 1024 * 1024;
    internal const int MaxPackageBytes = 16 * 1024 * 1024;
    private const int MaxLineBytes = 4096;
    private const int MaxEntries = 10000;

    internal sealed record Row(string Name, string Version, string Target, string Path, int Size, string Sha256);

    /// <summary>Parses the index; the caller must authenticate its exact bytes before trusting the rows.</summary>
    internal static IReadOnlyList<Row> ParseIndex(ReadOnlySpan<byte> indexBytes)
    {
        var lines = Lines(indexBytes, MaxIndexBytes);
        if (lines.Length < 2 || lines[0] != "INDEX.PKG 1") throw Bad();
        var rows = new List<Row>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? previous = null;
        if (lines.Length - 2 > MaxEntries) throw Bad();
        foreach (var line in lines.Skip(1).SkipLast(1))
        {
            var f = line.Split(' ');
            if (f.Length != 7 || f[0] != "PACKAGE" || !ComName(f[1]) || !Token(f[2]) || !Token(f[3]) ||
                !SafePath(f[4]) || !Size(f[5], out var size) || !Hash(f[6]) || !names.Add(f[1]) ||
                !paths.Add(f[4]) || (previous != null && StringComparer.Ordinal.Compare(previous, f[1]) >= 0)) throw Bad();
            previous = f[1];
            rows.Add(new Row(f[1], f[2], f[3], f[4], size, f[6]));
        }
        return rows;
    }

    /// <summary>
    /// The caller must authenticate the exact index bytes before calling and supply the exact
    /// package bytes. This method checks consistency only; it does not authenticate signatures
    /// or define a signature protocol. No digest supplied by a guest is accepted.
    /// </summary>
    internal static VerifiedPackageMetadata Parse(ReadOnlySpan<byte> indexBytes, ReadOnlySpan<byte> packageBytes,
        string name, string version)
    {
        var selected = ParseIndex(indexBytes).FirstOrDefault(row => row.Name == name && row.Version == version);
        if (selected == null || packageBytes.Length > MaxPackageBytes || selected.Size != packageBytes.Length ||
            Convert.ToHexString(SHA256.HashData(packageBytes)) != selected.Sha256) throw Bad();

        // Do not inspect any package metadata until the complete encoded package matches the index.
        var p = Lines(packageBytes, MaxPackageBytes);
        if (p.Length < 8 || p[0] != "HCPKG 1" || p[1] != "NAME " + selected.Name ||
            p[2] != "VERSION " + selected.Version || p[3] != "TARGET " + selected.Target) throw Bad();
        int pos = 4;
        var files = new Dictionary<string, (int Size, string Hash)>(StringComparer.Ordinal);
        while (pos < p.Length - 1 && p[pos] != "END")
        {
            var f = p[pos++].Split(' ');
            if (f.Length != 4 || f[0] != "FILE" || (f[1] != name && f[1] != "HELP.TXT") ||
                !Size(f[2], out int size) || !Hash(f[3]) || files.ContainsKey(f[1])) throw Bad();
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int actual = 0;
            while (pos < p.Length - 1 && p[pos].StartsWith("DATA ", StringComparison.Ordinal))
            {
                var hex = p[pos++][5..];
                if (hex.Length is < 2 or > 64 || hex.Length % 2 != 0 || !hex.All(IsHex)) throw Bad();
                var data = Convert.FromHexString(hex);
                if (data.Length > size - actual) throw Bad();
                actual += data.Length;
                digest.AppendData(data);
            }
            if (pos >= p.Length - 1 || p[pos++] != "ENDFILE" || actual != size ||
                Convert.ToHexString(digest.GetHashAndReset()) != f[3]) throw Bad();
            files.Add(f[1], (size, f[3]));
        }
        if (pos != p.Length - 2 || p[pos] != "END" || files.Count != 2 ||
            !files.TryGetValue(name, out var com) || !files.TryGetValue("HELP.TXT", out var help)) throw Bad();
        return new(name, version, selected.Target, com.Size, com.Hash, help.Size, help.Hash);
    }

    private static string[] Lines(ReadOnlySpan<byte> bytes, int max)
    {
        if (bytes.Length > max) throw Bad();
        foreach (byte b in bytes)
            if (b > 126 || (b < 32 && b != 13 && b != 10)) throw Bad();
        var text = Encoding.ASCII.GetString(bytes);
        if (!text.EndsWith("\r\n", StringComparison.Ordinal)) throw Bad();
        var lines = text.Split("\r\n", StringSplitOptions.None);
        if (lines.Any(l => l.Length > MaxLineBytes || l.Contains('\r') || l.Contains('\n'))) throw Bad();
        return lines;
    }
    private static bool ComName(string s) => Regex.IsMatch(s, @"\A[A-Z0-9_#$@!%&'(){}^~-]{1,8}\.COM\z");
    private static bool Token(string s) => s.Length > 0 && s.All(c => c is >= '!' and <= '~');
    private static bool IsHex(char c) => c is >= '0' and <= '9' or >= 'A' and <= 'F';
    private static bool Hash(string s) => s.Length == 64 && s.All(IsHex);
    private static bool Size(string s, out int n)
    {
        n = 0;
        return s.Length > 0 && (s.Length == 1 || s[0] != '0') && s.All(c => c is >= '0' and <= '9') &&
            int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out n);
    }
    private static bool SafePath(string s) =>
        Regex.IsMatch(s, @"\A[A-Za-z0-9_-]+\.HCPKG\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
        !Regex.IsMatch(s[..^6], @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static InvalidDataException Bad() => new("Invalid package metadata.");
}
