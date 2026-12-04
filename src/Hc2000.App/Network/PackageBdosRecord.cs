namespace Hc2000.App.Network;

/// <summary>Decodes a stock CP/M write position from an entry-time FCB copy. This does not attest
/// to the call's origin, destination, return status, or whether any write occurred.</summary>
internal static class PackageBdosRecord
{
    internal static bool TryDecode(byte function, ReadOnlySpan<byte> fcb, out int record)
    {
        record = -1;
        if (fcb.Length != 36) return false;
        switch (function)
        {
            case 21:
                // EX/S2 encode logical 128-record extents. CR is the sequential cursor;
                // RC in the directory entry is a count, not the cursor. CR may be 128
                // at entry while BDOS is about to advance to the next extent.
                if (fcb[32] > 128) return false;
                record = (((fcb[14] & 0x3f) << 5) | (fcb[12] & 0x1f)) * 128 + fcb[32];
                break;
            case 40:
                record = fcb[33] | fcb[34] << 8 | fcb[35] << 16;
                break;
            default:
                return false;
        }

        return record < PackageBdosWriteSet.MaximumRecords;
    }
}
