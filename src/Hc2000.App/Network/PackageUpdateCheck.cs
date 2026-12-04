using System.Net.Http;
using System.Security.Cryptography;
using Hc2000.App.Media;
using Hc2000.Machine.Storage;

namespace Hc2000.App.Network;

/// <summary>Bounded display-only check; a computed digest never establishes trust.</summary>
internal static class PackageUpdateCheck
{
    internal const int MaxIndexBytes = 4096;

    internal static async Task<string> RunAsync(Func<CancellationToken, Task<Stream>> openIndex,
        Func<CancellationToken, Task<byte[]?>> snapshotDatabase, CancellationToken cancellation)
    {
        try
        {
            var index = new byte[MaxIndexBytes + 1];
            int length;
            await using (var stream = await openIndex(cancellation).ConfigureAwait(false))
                length = await stream.ReadAtLeastAsync(index, index.Length, false, cancellation).ConfigureAwait(false);
            if (length > MaxIndexBytes) return Unknown("INDEX.PKG exceeds the UPDATE buffer");

            var database = await snapshotDatabase(cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            return Evaluate(index.AsSpan(0, length), database);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException
            or OperationCanceledException or InvalidOperationException)
        {
            return Unknown("index fetch or disk snapshot failed");
        }
    }

    internal static string Evaluate(ReadOnlySpan<byte> index, byte[]? database)
    {
        if (index.Length > MaxIndexBytes) return Unknown("INDEX.PKG exceeds the UPDATE buffer");
        try
        {
            var report = PackageUpdateHint.Compare(index, database is null ? "PKGDB 1\r\n"u8 : database.AsSpan());
            var updates = report.Tools.Count(tool => tool.Newer);
            var summary = updates > 0
                ? $"Available tools not installed or newer: {updates}."
                : "No missing or newer tools listed.";
            return $"{summary}\nUnauthenticated INDEX.PKG SHA-256: {Convert.ToHexString(SHA256.HashData(index))}";
        }
        catch (InvalidDataException)
        {
            return Unknown("invalid INDEX.PKG or PKG.DB");
        }
    }

    private static string Unknown(string reason) => $"Tool update check: unknown ({reason}).";

    /// <summary>Reads the requested user's PKG.DB from an immutable media bridge export.</summary>
    internal static byte[]? ReadPackageDatabase(MediaReply reply, int user)
    {
        if (reply.Error is not null || reply.Export.IsDefaultOrEmpty)
            throw new InvalidDataException("Floppy export unavailable.");
        return MountedCpmSnapshot.ReadPackageDatabase(Dsk.Load(reply.Export.AsSpan()), user);
    }
}
