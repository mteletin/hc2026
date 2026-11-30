using Hc2000.Asm;
using Hc2000.Asm.E3dLook;

namespace Hc2000.Tools;

/// <summary>hc world: a 3D engine world compiled into the image the engine loads (hc2000-3d-engine). A .world text
/// (rooms, doors, colours, the start) makes W3D v1 (src-library/shared/e3d/1/e3d.inc); a Quake-style .map (brushes,
/// lights, the player's start), with its textures as NAME.png files beside it, makes a W3D v2 level: convex cells
/// joined by portals at any angle, lightmaps, the palette and colormap (E3dLevel).</summary>
public static class WorldCommand
{
    public const string Usage = "usage: hc world source.world|source.map|source.sounds -o out.w3d|out.snd";

    public static int Run(string[] args, TextWriter stdout, TextWriter error)
    {
        string? source = null, output = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "-o" && i + 1 < args.Length) output = args[++i];
            else if (args[i].StartsWith('-') || source is not null) { error.WriteLine(Usage); return 2; }
            else source = args[i];
        }
        if (source is null || output is null) { error.WriteLine(Usage); return 2; }
        string text;
        try { text = File.ReadAllText(source); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error.WriteLine($"hc world: {source}: {ex.Message}"); return 1; }
        if (source.EndsWith(".map", StringComparison.OrdinalIgnoreCase)) return Level(source, text, output, stdout, error);
        if (source.EndsWith(".sounds", StringComparison.OrdinalIgnoreCase)) return Sounds(source, text, output, stdout, error);
        var world = E3dWorld.Compile(text, Path.GetFileName(source));
        if (!world.Success)
        {
            foreach (var message in world.Errors) error.WriteLine(message);
            return 1;
        }
        File.WriteAllBytes(output, world.Image!);
        stdout.WriteLine($"{Path.GetFileName(output)}: {world.Rooms.Count} rooms, {world.Doors.Count} doors, {world.Vertices} corners, " +
            $"{world.Faces} faces, {world.Image!.Length} bytes");
        return 0;
    }

    /// <summary>A game's sound bank: the source lists the sounds by name, one a line (# comments), in the bank's order;
    /// today the FRAGHOLD bank (Hc2000.Asm.Fraghold.FragholdSounds), whose names it must list.</summary>
    private static int Sounds(string source, string text, string output, TextWriter stdout, TextWriter error)
    {
        var names = text.Split('\n').Select(l => l.Split('#')[0].Trim()).Where(l => l.Length > 0).ToArray();
        if (!names.SequenceEqual(Hc2000.Asm.Fraghold.FragholdSounds.Names))
        {
            error.WriteLine($"hc world: {source}: the sounds must be {string.Join(", ", Hc2000.Asm.Fraghold.FragholdSounds.Names)}, in that order");
            return 1;
        }
        var bank = Hc2000.Asm.Fraghold.FragholdSounds.Bank();
        File.WriteAllBytes(output, bank);
        stdout.WriteLine($"{Path.GetFileName(output)}: {names.Length} sounds, {bank.Length} bytes");
        return 0;
    }

    private static int Level(string source, string text, string output, TextWriter stdout, TextWriter error)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(source))!;
        byte[]? Png(string name)
        {
            var file = Directory.EnumerateFiles(folder, "*.png")
                .FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).Equals(name, StringComparison.OrdinalIgnoreCase));
            return file is null ? null : File.ReadAllBytes(file);
        }
        E3dLevelResult level;
        try { level = E3dLevel.Compile(text, Png); }
        catch (Exception ex) when (ex is FormatException or FileNotFoundException or InvalidOperationException or InvalidDataException)
        {
            error.WriteLine($"hc world: {source}: {ex.Message}");
            return 1;
        }
        File.WriteAllBytes(output, level.Image);
        stdout.WriteLine($"{Path.GetFileName(output)}: W3D v2, {level.Cells.Cells.Count} cells, " +
            $"{level.Cells.Cells.Sum(c => c.Portals.Count) / 2} portals, {level.Cells.Faces.Count} faces, {level.World.Textures.Count} textures, " +
            $"{level.Image.Length} bytes (main part {level.MainBytes}, store {level.StorePages} pages)");
        return 0;
    }
}
