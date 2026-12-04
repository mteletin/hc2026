using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hc2000.Asm;

namespace Hc2000.Tools;

/// <summary>Generates a private package source from explicitly admitted library recipes.</summary>
public static class PackagesCommand
{
    public const string Usage = "usage: hc packages --library <src-library> --image-manifest <file> --version <version> --out <new-directory>\n"
        + "       hc packages --verify <directory>  (consistency only; not a signature check)";

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        string? stage = null;
        try
        {
            if (args is ["--help"]) { output.WriteLine(Usage); return 0; }
            if (args is ["--verify", var directory])
            {
                VerifyDirectory(directory);
                output.WriteLine("Package index and files match; authenticity not checked.");
                return 0;
            }
            var options = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < args.Length; i++)
            {
                var key = args[i];
                if (key is not ("--library" or "--image-manifest" or "--version" or "--out") ||
                    ++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal) || !options.TryAdd(key, args[i]))
                    throw new FormatException(Usage);
            }
            if (options.Count != 4) throw new FormatException(Usage);
            var version = options["--version"];
            if (!Regex.IsMatch(version, @"\A[0-9]+\.[0-9]+\.[0-9]+(?:[-.][A-Za-z0-9]+)*\z", RegexOptions.CultureInvariant) || version.Length > 64)
                throw new FormatException("Invalid version.");
            var root = Path.GetFullPath(options["--library"]);
            var repo = Directory.GetParent(root)?.FullName ?? throw new FormatException("Invalid library.");
            var destination = Path.GetFullPath(options["--out"]);
            if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("Destination already exists.");
            using var source = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "extended", "manifest.json")));
            using var image = JsonDocument.Parse(File.ReadAllText(options["--image-manifest"]));
            var entries = source.RootElement.GetProperty("entries");
            if (entries.ValueKind != JsonValueKind.Array) throw new FormatException("Invalid entries.");
            var candidates = new List<BuildCommand.Recipe>();
            var fakeFiles = new List<object>();
            var fakeArtifacts = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var entry in entries.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) throw new FormatException("Invalid entry.");
                var markers = entry.EnumerateObject().Where(p => p.NameEquals("installableCom")).ToArray();
                if (markers.Length == 0) continue;
                if (markers.Length != 1 || markers[0].Value.ValueKind != JsonValueKind.True) throw new FormatException("Invalid installableCom declaration.");
                var publish = Field(entry, "publish");
                if (publish == "house") continue;
                if (publish != "public") throw new FormatException("Invalid publication.");
                var name = Field(entry, "name");
                if (!Regex.IsMatch(name, @"\A[A-Z0-9_-]{1,8}\.COM\z", RegexOptions.CultureInvariant) || fakeArtifacts.ContainsKey(name)) throw new FormatException("Invalid or duplicate name.");
                var targets = Property(entry, "targets");
                if (targets.ValueKind != JsonValueKind.Array || targets.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String)) throw new FormatException("Invalid targets.");
                var targetNames = targets.EnumerateArray().Select(x => x.GetString()!).ToArray();
                if (!targetNames.Contains("extended-cpm22", StringComparer.Ordinal)) throw new FormatException("Missing target.");
                var path = Field(entry, "path");
                CheckPath(repo, path);
                var sha = Field(entry, "originalSha256");
                if (!Regex.IsMatch(sha, @"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant)) throw new FormatException("Invalid originalSha256.");
                int? size = null;
                var sizes = entry.EnumerateObject().Where(p => p.NameEquals("originalBytes")).ToArray();
                if (sizes.Length > 1 || (sizes.Length == 1 && (!sizes[0].Value.TryGetInt32(out var n) || n < 0))) throw new FormatException("Invalid originalBytes.");
                if (sizes.Length == 1) size = sizes[0].Value.GetInt32();
                var descriptions = entry.EnumerateObject().Where(p => p.NameEquals("description")).ToArray();
                if (descriptions.Length > 1 || (descriptions.Length == 1 && descriptions[0].Value.ValueKind != JsonValueKind.String)) throw new FormatException("Invalid description.");
                var description = descriptions.Length == 1 ? descriptions[0].Value.GetString() : "";
                candidates.Add(new("extended", name, path, targetNames, size, sha, publish, description));
                fakeArtifacts.Add(name, []);
                fakeFiles.Add(new { name, size = 0, sha256 = Convert.ToHexStringLower(SHA256.HashData([])) });
            }
            // Exercise the same declaration admission before invoking the assembler.
            using var fakeImage = JsonDocument.Parse(JsonSerializer.Serialize(new { files = fakeFiles }));
            PublicInstallableComSelector.Select(source.RootElement, fakeImage.RootElement, fakeArtifacts);
            var artifacts = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var recipe in candidates)
            {
                var built = BuildCommand.Build(root, recipe, LibraryTargets.Find("extended-cpm22")!);
                if (built.Failed || built.Bytes is null) throw new FormatException($"{recipe.Name}: {built.Outcome}");
                artifacts.Add(recipe.Name, built.Bytes);
            }
            var vetted = PublicInstallableComSelector.Select(source.RootElement, image.RootElement, artifacts);
            var rendered = CpmPackageWriter.Render(vetted.Select(v => new CpmPackageInput(v.Name, version, "extended-cpm22", v.Name[..^4] + ".HCPKG", v.Bytes,
                Help(v.Name, candidates.Single(c => c.Name == v.Name).Description))));
            var parent = Path.GetDirectoryName(destination) ?? throw new FormatException("Invalid destination.");
            if (!Directory.Exists(parent)) throw new IOException("Destination parent does not exist.");
            stage = Path.Combine(parent, ".hc-packages-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            File.WriteAllBytes(Path.Combine(stage, "INDEX.PKG"), rendered.Index);
            foreach (var package in rendered.Packages) File.WriteAllBytes(Path.Combine(stage, package.Path), package.Bytes);
            Directory.Move(stage, destination);
            stage = null;
            output.WriteLine($"Generated {vetted.Count} packages.");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or FormatException or JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException)
        { error.WriteLine("hc packages: " + ex.Message); return 1; }
        finally { if (stage is not null && Directory.Exists(stage)) Directory.Delete(stage, true); }
    }

    private static void VerifyDirectory(string directory)
    {
        var root = new DirectoryInfo(directory);
        if (!root.Exists || root.LinkTarget is not null) throw new InvalidDataException("Invalid package directory.");
        var entries = root.GetFileSystemInfos();
        if (entries.Any(entry => entry is not FileInfo || entry.LinkTarget is not null))
            throw new InvalidDataException("Package directory contains a directory or link.");
        var index = entries.SingleOrDefault(entry => entry.Name == "INDEX.PKG") as FileInfo
            ?? throw new InvalidDataException("Missing INDEX.PKG.");
        if (index.Length > CpmPackageIndex.MaxIndexBytes) throw new InvalidDataException("Index too large.");
        var rows = CpmPackageIndex.Parse(File.ReadAllBytes(index.FullName));
        var expected = rows.ToDictionary(row => row.Path, StringComparer.Ordinal);
        var payloads = entries.Where(entry => entry.Name != "INDEX.PKG").Cast<FileInfo>().ToArray();
        if (payloads.Length != expected.Count || payloads.Any(file => !expected.TryGetValue(file.Name, out var row)
            || file.Length != row.Size || file.Length > 1024 * 1024))
            throw new InvalidDataException("Package file set or size differs from index.");
        var files = payloads.ToDictionary(file => file.Name, file => File.ReadAllBytes(file.FullName), StringComparer.Ordinal);
        CpmPackageIndex.Verify(rows, files);
    }

    private static JsonElement Property(JsonElement entry, string name)
    {
        var values = entry.EnumerateObject().Where(p => p.NameEquals(name)).ToArray();
        if (values.Length != 1) throw new FormatException("Missing or duplicate " + name + ".");
        return values[0].Value;
    }
    private static string Field(JsonElement entry, string name)
    {
        var value = Property(entry, name);
        return value.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(value.GetString()) ? value.GetString()! : throw new FormatException("Invalid " + name + ".");
    }
    private static byte[] Help(string name, string? description)
    {
        var safe = new string((description ?? "").Take(512).Select(c => c is >= ' ' and <= '~' ? c : ' ').ToArray());
        return Encoding.ASCII.GetBytes(name + "\r\n" + safe + "\r\n");
    }
    private static void CheckPath(string repo, string path)
    {
        if (Path.IsPathRooted(path)) throw new FormatException("Source path must be relative.");
        var root = Path.GetFullPath(repo).TrimEnd(Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(path, root);
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new FormatException("Source path escapes repository.");
        var current = root;
        foreach (var part in Path.GetRelativePath(root, full).Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.LinkTarget is not null)
            {
                current = info.ResolveLinkTarget(true)?.FullName ?? throw new FormatException("Invalid source link.");
                if (!current.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new FormatException("Source link escapes repository.");
            }
        }
        if (!File.Exists(current)) throw new FormatException("Missing source file.");
    }
}
