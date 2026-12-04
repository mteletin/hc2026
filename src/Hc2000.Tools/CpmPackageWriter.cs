using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Hc2000.Tools;

internal sealed record CpmPackageInput(string Name, string Version, string Target, string PackagePath,
    byte[] ComBytes, byte[] HelpBytes);
internal sealed record CpmRenderedPackage(string Path, byte[] Bytes);
internal sealed record CpmPackageOutput(IReadOnlyList<CpmRenderedPackage> Packages, byte[] Index);

/// <summary>
/// Renders version 1 ASCII files, always CRLF terminated. Fields are space-delimited tokens;
/// metadata tokens contain printable ASCII excluding spaces. Hashes and data are uppercase hex.
/// A package consists of HCPKG 1, NAME, VERSION, TARGET, then two FILE blocks
/// (name, decimal byte size, SHA256), each containing DATA lines of up to 64 hex digits,
/// followed by ENDFILE and END. INDEX.PKG consists of INDEX.PKG 1 followed by PACKAGE
/// lines (COM name, version, target, package filename, decimal package byte size, SHA256).
/// Entries are sorted by COM name ordinal.
/// Package paths are single portable filenames, not directory paths. No filesystem is touched.
/// </summary>
internal static class CpmPackageWriter
{
    internal static CpmPackageOutput Render(IEnumerable<CpmPackageInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = inputs.ToArray();
        foreach (var item in items)
        {
            if (item is null || item.Name is null || !Regex.IsMatch(item.Name, @"\A[A-Z0-9_#$@!%&'(){}^~-]{1,8}\.COM\z") ||
                !names.Add(item.Name))
                throw new InvalidDataException("Invalid or duplicate COM name.");
            if (item.PackagePath is null || !Regex.IsMatch(item.PackagePath, @"\A[A-Za-z0-9_-]+\.HCPKG\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
                !paths.Add(item.PackagePath))
                throw new InvalidDataException("Invalid or duplicate package path.");
            if (!Token(item.Version) || !Token(item.Target) || item.ComBytes is null || item.HelpBytes is null)
                throw new InvalidDataException("Invalid package metadata or data.");
        }

        var packages = new List<CpmRenderedPackage>();
        var index = new StringBuilder("INDEX.PKG 1\r\n");
        foreach (var item in items.OrderBy(i => i.Name, StringComparer.Ordinal))
        {
            var text = new StringBuilder("HCPKG 1\r\n");
            text.Append("NAME ").Append(item.Name).Append("\r\nVERSION ").Append(item.Version)
                .Append("\r\nTARGET ").Append(item.Target).Append("\r\n");
            Block(text, item.Name, item.ComBytes);
            Block(text, "HELP.TXT", item.HelpBytes);
            text.Append("END\r\n");
            var bytes = Encoding.ASCII.GetBytes(text.ToString());
            packages.Add(new(item.PackagePath, bytes));
            index.Append("PACKAGE ").Append(item.Name).Append(' ').Append(item.Version).Append(' ')
                .Append(item.Target).Append(' ').Append(item.PackagePath).Append(' ')
                .Append(bytes.Length.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(Hash(bytes)).Append("\r\n");
        }
        var indexBytes = Encoding.ASCII.GetBytes(index.ToString());
        CpmPackageIndex.Verify(CpmPackageIndex.Parse(indexBytes),
            packages.ToDictionary(package => package.Path, package => package.Bytes, StringComparer.Ordinal));
        return new(packages, indexBytes);
    }

    private static bool Token(string? value) => !string.IsNullOrEmpty(value) && value.All(c => c is >= '!' and <= '~');
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static void Block(StringBuilder text, string name, byte[] bytes)
    {
        text.Append("FILE ").Append(name).Append(' ').Append(bytes.Length.ToString(CultureInfo.InvariantCulture))
            .Append(' ').Append(Hash(bytes)).Append("\r\n");
        for (var offset = 0; offset < bytes.Length; offset += 32)
            text.Append("DATA ").Append(Convert.ToHexString(bytes.AsSpan(offset, Math.Min(32, bytes.Length - offset)))).Append("\r\n");
        text.Append("ENDFILE\r\n");
    }
}
