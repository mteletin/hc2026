namespace Hc2000.App.Network;

// Validates the join inputs; the owner must obtain them from one section on the same mount.
// A match is staging evidence, not authorization to install.
internal static class PackageStagingEvidence
{
    internal static bool Matches(IReadOnlyList<PackageBdosAttribution.Operation> operations,
        long sectionStart, long sectionEnd, long? drainTick, HttpDeliveryReceiptLedger.Snapshot receipt,
        ReadOnlySpan<byte> stagedBytes)
    {
        if (operations.Count < 2 || operations[0] is not { Function: 22, Status: <= 3 } ||
            operations[^1] is not { Function: 16, Status: <= 3 } close ||
            drainTick is not { } drain || drain < sectionStart || drain >= close.CallTick ||
            close.CallTick > sectionEnd || receipt.BodyLength is < 0 or > PackageWriteCoverage.MaximumExtent)
            return false;

        var needed = (receipt.BodyLength + PackageBdosWriteSet.RecordSize - 1) / PackageBdosWriteSet.RecordSize;
        if (stagedBytes.Length != needed * PackageBdosWriteSet.RecordSize) return false;
        var coverage = new PackageWriteCoverage(PackageBdosWriteSet.MaximumRecords);
        var previousTick = operations[0].CallTick;
        if (previousTick < sectionStart) return false;
        for (var index = 1; index < operations.Count - 1; index++)
        {
            var write = operations[index];
            if (write.Function is not (21 or 40) || write.Status != 0 || write.Record < 0 ||
                write.Record >= needed || write.CallTick <= previousTick) return false;
            coverage.Add(write.Record, 1);
            previousTick = write.CallTick;
        }
        if (close.CallTick <= previousTick || !coverage.Covers(needed)) return false;

        var bodyLength = (int)receipt.BodyLength;
        return stagedBytes[bodyLength..].IndexOfAnyExcept((byte)0) < 0 &&
            System.Security.Cryptography.SHA256.HashData(stagedBytes[..bodyLength]).AsSpan().SequenceEqual(receipt.Digest);
    }
}
