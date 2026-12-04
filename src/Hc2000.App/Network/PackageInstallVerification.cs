using System.Security.Cryptography;

namespace Hc2000.App.Network;

/// <summary>
/// The host-side hash check for one staged download (criterion verification, owner decision #475
/// option (c): sha256 only, the index is unsigned in this scope). The expected digest never comes
/// from the guest: the host selects the row by name and version in the INDEX.PKG bytes it received
/// itself, and the caller re-reads the staged file from the emulated disk image. A pass means all
/// three agree - the bytes now on disk, the gateway receipt of that one delivery, and the index
/// row - so an old, interrupted or substituted delivery cannot satisfy a later check. The guest is
/// never asked and never told: the check runs host-side in the app's staging boundary (design
/// addendum 8), and a failure is realized by restoring the staged file to its arm-time state, so
/// the guest's own rename finds no source file.
/// </summary>
internal static class PackageInstallVerification
{
    /// <summary>
    /// The host-internal outcome of one check: one byte, no digest, no expectation. Kinds 2 (bad
    /// signature) and 3 (unconfigured key) belong to the index signature epic and are not produced
    /// in this scope (#475 choice c).
    /// </summary>
    public static class Status
    {
        public const byte Pass = 0;
        public const byte HashMismatch = 1;
        public const byte Unavailable = 4;
        public const byte FileDigestMismatch = 5;
        public const byte RowNotInIndex = 6;
    }

    internal sealed record Result(byte Status, bool Passed, string Reason)
    {
        internal static Result Pass() => new(PackageInstallVerification.Status.Pass, true, "ok");
        internal static Result Fail(byte status, string reason) => new(status, false, reason);
    }

    /// <summary>
    /// download-hash: the staged package as it now sits on the disk, the gateway receipt of the one
    /// delivery that wrote it, and the index row the host selected by name and version must carry
    /// the same sha256 over the same length. <paramref name="stagedBytes"/> is the whole staged
    /// file, including the zero padding CP/M adds to the last 128-byte record; only the delivered
    /// <paramref name="bodyLength"/> bytes are hashed, as the receipt does.
    /// </summary>
    internal static Result VerifyDownload(ReadOnlySpan<byte> index, string name, string version,
        ReadOnlySpan<byte> stagedBytes, long bodyLength, ReadOnlySpan<byte> receiptDigest)
    {
        if (bodyLength < 0 || bodyLength > stagedBytes.Length)
            return Result.Fail(Status.HashMismatch, "staged file shorter than the delivery");
        if (receiptDigest.Length != 32)
            return Result.Fail(Status.Unavailable, "receipt digest is not a sha256");
        if (stagedBytes[(int)bodyLength..].IndexOfAnyExcept((byte)0) >= 0)
            return Result.Fail(Status.HashMismatch, "staged padding beyond the delivery is not zero");

        VerifiedPackageMetadata.Row? row;
        try
        {
            row = VerifiedPackageMetadata.ParseIndex(index)
                .SingleOrDefault(candidate => candidate.Name == name && candidate.Version == version);
        }
        catch (InvalidDataException)
        {
            return Result.Fail(Status.Unavailable, "index is not a valid INDEX.PKG");
        }
        if (row is null) return Result.Fail(Status.RowNotInIndex, "no index row for that name and version");
        if (row.Size != bodyLength) return Result.Fail(Status.HashMismatch, "delivered length differs from the index row");

        var onDisk = Convert.ToHexString(SHA256.HashData(stagedBytes[..(int)bodyLength]));
        if (!string.Equals(onDisk, Convert.ToHexString(receiptDigest), StringComparison.Ordinal))
            return Result.Fail(Status.HashMismatch, "staged bytes differ from the delivered stream");
        if (!string.Equals(onDisk, row.Sha256, StringComparison.Ordinal))
            return Result.Fail(Status.HashMismatch, "delivered bytes differ from the index row");
        return Result.Pass();
    }

    /// <summary>
    /// file-digest: a staged file decoded from the package (the tool's .COM or its help text) must
    /// carry the FILE digest the package itself declares, and that package must first match its
    /// index row end to end. The caller supplies the staged package and the staged decoded file as
    /// they now sit on the disk, trimmed to their real lengths.
    /// </summary>
    internal static Result VerifyDecoded(ReadOnlySpan<byte> index, ReadOnlySpan<byte> stagedPackage,
        string name, string version, string fileName, ReadOnlySpan<byte> stagedFile)
    {
        VerifiedPackageMetadata metadata;
        try
        {
            metadata = VerifiedPackageMetadata.Parse(index, stagedPackage, name, version);
        }
        catch (InvalidDataException)
        {
            return Result.Fail(Status.RowNotInIndex, "staged package does not match its index row");
        }

        var (expectedLength, expectedHash) = fileName switch
        {
            "HELP.TXT" => (metadata.HelpSize, metadata.HelpSha256),
            _ when fileName == name => (metadata.ComSize, metadata.ComSha256),
            _ => (-1, string.Empty),
        };
        if (expectedLength < 0) return Result.Fail(Status.RowNotInIndex, "file is not part of that package");
        if (stagedFile.Length != expectedLength)
            return Result.Fail(Status.FileDigestMismatch, "staged file length differs from the package");
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(stagedFile)), expectedHash, StringComparison.Ordinal))
            return Result.Fail(Status.FileDigestMismatch, "staged file differs from the package's FILE digest");
        return Result.Pass();
    }
}
