using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Hc2000.Tools;

/// <summary>Admission only: a source declaration is not evidence of the bytes to install.</summary>
public static class PublicInstallableComSelector
{
    public sealed record VettedCom(string Name, int Size, string Sha256, byte[] Bytes);

    /// <summary>Rejects invalid declared candidates rather than returning a partial selection.</summary>
    public static IReadOnlyList<VettedCom> Select(JsonElement sourceManifest, JsonElement imageManifest,
        IReadOnlyDictionary<string, byte[]> artifacts)
    {
        var results = new List<VettedCom>();
        var declared = new HashSet<string>(StringComparer.Ordinal);
        var entries = Property(sourceManifest, "entries");
        if (entries.ValueKind != JsonValueKind.Array) throw new FormatException("Invalid source entries.");
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) throw new FormatException("Invalid source entry.");
            var markers = entry.EnumerateObject().Where(p => p.NameEquals("installableCom")).ToArray();
            if (markers.Length == 0) continue;
            if (markers.Length != 1 || markers[0].Value.ValueKind != JsonValueKind.True)
                throw new FormatException("Invalid installableCom declaration.");
            var publication = StringProperty(entry, "publish");
            if (publication == "house") continue;
            if (publication != "public") throw new FormatException("Invalid publication.");
            var name = StringProperty(entry, "name");
            if (!Regex.IsMatch(name, @"\A[A-Z0-9_$#@!%&'(){}^~-]{1,8}\.COM\z", RegexOptions.CultureInvariant))
                throw new FormatException("Invalid COM name.");
            if (!declared.Add(name)) throw new FormatException("Duplicate COM declaration.");
            var targets = Property(entry, "targets");
            if (targets.ValueKind != JsonValueKind.Array ||
                !targets.EnumerateArray().Any(t => t.ValueKind == JsonValueKind.String && t.GetString() == "extended-cpm22"))
                throw new FormatException("Missing target.");
            var files = Property(imageManifest, "files");
            if (files.ValueKind != JsonValueKind.Array) throw new FormatException("Invalid image files.");
            var pins = files.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.Object &&
                f.EnumerateObject().Any(p => p.NameEquals("name") && p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() == name)).ToArray();
            if (pins.Length != 1 || StringProperty(pins[0], "name") != name) throw new FormatException("Missing or duplicate pin.");
            var sizeElement = Property(pins[0], "size");
            if (sizeElement.ValueKind != JsonValueKind.Number || !sizeElement.TryGetInt32(out var size) || size < 0)
                throw new FormatException("Invalid size pin.");
            var hash = StringProperty(pins[0], "sha256");
            if (!Regex.IsMatch(hash, @"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant)) throw new FormatException("Invalid hash pin.");
            // Do not trust a dictionary's comparer to enforce exact case.
            var matches = artifacts.Where(pair => string.Equals(pair.Key, name, StringComparison.Ordinal)).ToArray();
            if (matches.Length != 1 || matches[0].Value is null) throw new FormatException("Missing artifact.");
            var bytes = (byte[])matches[0].Value.Clone();
            if (bytes.Length != size || Convert.ToHexStringLower(SHA256.HashData(bytes)) != hash)
                throw new FormatException("Artifact does not match pin.");
            results.Add(new(name, size, hash, bytes));
        }
        return results;
    }

    private static JsonElement Property(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object) throw new FormatException("Expected object.");
        var properties = obj.EnumerateObject().Where(p => p.NameEquals(name)).ToArray();
        if (properties.Length != 1) throw new FormatException("Missing or duplicate " + name + ".");
        return properties[0].Value;
    }

    private static string StringProperty(JsonElement obj, string name)
    {
        var value = Property(obj, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new FormatException("Invalid " + name + ".");
    }
}
