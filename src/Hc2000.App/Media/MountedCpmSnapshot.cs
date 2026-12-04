using Hc2000.Machine.Storage;

namespace Hc2000.App.Media;

/// <summary>Owner-thread snapshot of mounted bytes, not evidence of network receipt.</summary>
internal static class MountedCpmSnapshot
{
    internal static byte[] Read(MediaSession session, MediaSession.FloppyMountIdentity? identity,
        DiskSlot slot, int user, string name, long expectedLength)
    {
        ArgumentNullException.ThrowIfNull(session);
        // Validate first even for bad arguments, to enforce the owner-thread boundary.
        if (!session.ValidateFloppyMountIdentity(identity) || identity!.Slot != slot ||
            slot is not (DiskSlot.A or DiskSlot.B))
            throw new InvalidOperationException("Floppy mount identity does not match the requested slot.");
        if (user is < 0 or > 31 || string.IsNullOrEmpty(name) || name.Length > 12 ||
            name.Any(c => c is < '!' or > '~' || "<>/\\:*?\"|".Contains(c)))
            throw new ArgumentException("Invalid CP/M user or name.");
        var parts = name.Split('.');
        if (parts.Length > 2 || parts[0].Length is < 1 or > 8 ||
            (parts.Length == 2 && parts[1].Length is < 1 or > 3))
            throw new ArgumentException("Invalid CP/M name.");
        if (expectedLength < 0 || expectedLength > int.MaxValue - 127)
            throw new ArgumentOutOfRangeException(nameof(expectedLength));

        var disk = Export(session, identity, slot);
        // No file can contain more data than the image's physical geometry.
        if (expectedLength > disk.UniformGeometry().Length)
            throw new InvalidDataException("Expected length exceeds disk capacity.");
        var data = CpmFs.Open(disk).Get(name, user);
        var rounded = (expectedLength + 127) / 128 * 128;
        if (data.Length != rounded)
            throw new InvalidDataException("File record count does not match expected length.");
        return data.AsSpan(0, (int)expectedLength).ToArray();
    }

    /// <summary>Reads PKG.DB records without trimming text padding. Null means the file is absent.</summary>
    internal static byte[]? ReadPackageDatabase(MediaSession session, MediaSession.FloppyMountIdentity? identity,
        DiskSlot slot, int user)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!session.ValidateFloppyMountIdentity(identity) || identity!.Slot != slot ||
            slot is not (DiskSlot.A or DiskSlot.B))
            throw new InvalidOperationException("Floppy mount identity does not match the requested slot.");
        return ReadPackageDatabase(Export(session, identity, slot), user);
    }

    /// <summary>Reads a database from a detached floppy export for the explicitly selected user.</summary>
    internal static byte[]? ReadPackageDatabase(Dsk disk, int user)
    {
        if (user is < 0 or > 15) throw new ArgumentOutOfRangeException(nameof(user));
        const string name = "PKG.DB";
        const int maxRecords = 32; // UPDATE's guest reader uses a 4096-byte buffer.
        const int recordSize = 128;
        var fs = CpmFs.Open(disk);
        if (fs.GetVirtualRecordCount(name, user) is not { } records) return null;
        if (records > maxRecords) throw new InvalidDataException("PKG.DB exceeds the UPDATE record limit.");
        var data = fs.Get(name, user);
        if (data.Length != records * recordSize) throw new InvalidDataException("Incomplete PKG.DB records.");
        return data;
    }

    private static Dsk Export(MediaSession session, MediaSession.FloppyMountIdentity? identity, DiskSlot slot)
    {
        var reply = session.Apply(new(MediaAction.ExportDisk, slot));
        if (!session.ValidateFloppyMountIdentity(identity))
            throw new InvalidOperationException("Floppy mount changed during export.");
        if (reply.Error is not null || reply.Export.IsDefaultOrEmpty)
            throw new InvalidDataException(reply.Error ?? "Empty floppy export.");
        return Dsk.Load(reply.Export.AsSpan());
    }
}
