using Hc2000.App.Media;

namespace Hc2000.App.Network;

/// <summary>Open-time destination identity, not evidence of delivery or unchanged contents.</summary>
internal sealed class PackageDeliveryDestination
{
    private PackageDeliveryDestination(MediaSession session, MediaSession.FloppyMountIdentity identity,
        DiskSlot slot, int user, string filename)
    { Session = session; Identity = identity; Slot = slot; User = user; Filename = filename; }

    internal MediaSession Session { get; }
    internal MediaSession.FloppyMountIdentity Identity { get; }
    internal DiskSlot Slot { get; }
    internal int User { get; }
    internal string Filename { get; }

    internal static PackageDeliveryDestination? Capture(MediaSession session, DiskSlot slot, int user, string? filename)
    {
        ArgumentNullException.ThrowIfNull(session);
        // Enforce the owner boundary even for invalid arguments.
        var identity = session.CaptureFloppyMountIdentity(slot);
        if (identity is null || user is < 0 or > 15 || string.IsNullOrEmpty(filename) ||
            filename.Any(c => c is < '!' or > '~' || "<>/\\:*?\"|".Contains(c)))
            return null;
        var dot = filename.IndexOf('.');
        var stem = dot < 0 ? filename : filename[..dot];
        var extension = dot < 0 ? "" : filename[(dot + 1)..];
        if (stem.Length is < 1 or > 8 || extension.Length > 3 || extension.Contains('.')) return null;
        var canonical = (extension.Length == 0 ? stem : stem + "." + extension).ToUpperInvariant();
        return new(session, identity, slot, user, canonical);
    }

    internal bool Validate() => Session.ValidateFloppyMountIdentity(Identity);

    // This compares file identity only; the caller must separately validate the mount and write.
    internal bool MatchesEntry(ReadOnlySpan<byte> fcb, byte user, byte currentDrive)
    {
        if (fcb.Length != 36 || user != User) return false;
        var drive = fcb[0] == 0 ? currentDrive : fcb[0] - 1;
        if (drive != (int)Slot) return false;
        var dot = Filename.IndexOf('.');
        var stem = dot < 0 ? Filename.AsSpan() : Filename.AsSpan(0, dot);
        var extension = dot < 0 ? ReadOnlySpan<char>.Empty : Filename.AsSpan(dot + 1);
        return MatchesPadded(fcb.Slice(1, 8), stem) && MatchesPadded(fcb.Slice(9, 3), extension);
    }

    private static bool MatchesPadded(ReadOnlySpan<byte> bytes, ReadOnlySpan<char> text)
    {
        for (var index = 0; index < bytes.Length; index++)
            if (bytes[index] != (index < text.Length ? text[index] : ' ')) return false;
        return true;
    }
}
