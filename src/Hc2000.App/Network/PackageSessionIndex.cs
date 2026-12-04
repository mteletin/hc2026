using System.Security.Cryptography;

namespace Hc2000.App.Network;

/// <summary>
/// Per-machine-session host copy of the latest completed INDEX.PKG delivery (design addendum 7).
/// Bounded to 32 KiB: an oversized or malformed index delivery is refused rather than truncated
/// and clears any prior snapshot so stale metadata cannot authorize an install. Replaced on every
/// new completed INDEX.PKG delivery and cleared automatically when a new machine session starts
/// (reboot / cold boot).
/// </summary>
internal sealed class PackageSessionIndex
{
    internal const int MaxBytes = 32 * 1024;

    internal sealed record Snapshot(byte[] Bytes, IReadOnlyList<VerifiedPackageMetadata.Row> Rows,
        long DeliveryId, byte[] Digest);

    private readonly object gate = new();
    private Snapshot? current;
    private string? lastError;

    internal bool HasSnapshot
    {
        get { lock (gate) return current is not null; }
    }

    internal string? LastError
    {
        get { lock (gate) return lastError; }
    }

    internal Snapshot? Current
    {
        get
        {
            lock (gate)
            {
                if (current is null) return null;
                return new((byte[])current.Bytes.Clone(), current.Rows, current.DeliveryId, (byte[])current.Digest.Clone());
            }
        }
    }

    internal bool Accept(ReadOnlySpan<byte> indexBytes, long deliveryId, ReadOnlySpan<byte> digest)
    {
        lock (gate)
        {
            if (indexBytes.Length > MaxBytes)
            {
                current = null;
                lastError = $"INDEX.PKG exceeded the {MaxBytes}-byte limit.";
                return false;
            }
            if (digest.Length != 32 || !SHA256.HashData(indexBytes).AsSpan().SequenceEqual(digest))
            {
                current = null;
                lastError = "INDEX.PKG digest did not match the delivered body.";
                return false;
            }
            IReadOnlyList<VerifiedPackageMetadata.Row> rows;
            try
            {
                rows = VerifiedPackageMetadata.ParseIndex(indexBytes);
            }
            catch (InvalidDataException)
            {
                current = null;
                lastError = "INDEX.PKG failed host validation.";
                return false;
            }
            current = new(indexBytes.ToArray(), rows, deliveryId, digest.ToArray());
            lastError = null;
            return true;
        }
    }

    internal void Reject(string reason)
    {
        lock (gate)
        {
            current = null;
            lastError = reason;
        }
    }

    internal void Clear()
    {
        lock (gate)
        {
            current = null;
            lastError = null;
        }
    }
}
