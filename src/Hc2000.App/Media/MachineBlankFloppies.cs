using Hc2000.Machine.Storage;

namespace Hc2000.App.Media;

/// <summary>A machine's own blank floppies (hc2000-blank-floppies): on the machines that boot CP/M from C:, a drive
/// A: or B: that holds nothing once the machine runs gets the machine's own formatted, writable image, so typing A:
/// lists an empty disk instead of failing. One per drive and machine, in the user's data folder beside the machine's
/// other media (<c>&lt;config&gt;/disks/&lt;machine id&gt;/A.DSK</c> and <c>B.DSK</c>), made on its first start and kept:
/// what is written there is written back to the file, and the next start mounts it again.</summary>
internal static class MachineBlankFloppies
{
    /// <summary>The image a slot of the machine keeps, made blank now when it does not exist yet; null when the
    /// machine's id cannot name a folder.</summary>
    public static string? Ensure(string configDirectory, string machineId, DiskSlot slot)
    {
        if (string.IsNullOrWhiteSpace(machineId) || machineId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || machineId is "." or "..")
            return null;
        var folder = Path.Combine(Path.GetFullPath(configDirectory), "disks", machineId);
        var path = Path.Combine(folder, slot == DiskSlot.A ? "A.DSK" : "B.DSK");
        if (File.Exists(path)) return path;
        Directory.CreateDirectory(folder);
        // The format every CP/M of these machines reads on A: and B: (cpm-hc80: 80 tracks, two sides, nine 512-byte
        // sectors, an empty directory), written whole beside the target and moved in, so a half-written blank is
        // never mounted.
        var temporary = path + ".new";
        File.WriteAllBytes(temporary, MediaBlanks.Floppy720());
        File.Move(temporary, path, overwrite: false);
        return path;
    }
}
