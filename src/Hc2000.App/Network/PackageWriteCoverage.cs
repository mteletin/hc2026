namespace Hc2000.App.Network;

/// <summary>
/// Tracks reported committed byte ranges for one already-bound file and attempt.
/// This class does not observe writes; the caller is responsible for trustworthy
/// attribution of every reported commit to that file and attempt.
/// </summary>
internal sealed class PackageWriteCoverage
{
    internal const int MaximumExtent = 16 * 1024 * 1024;
    private readonly int extent;
    private readonly byte[] bits;
    private int prefix;

    internal PackageWriteCoverage(long maximumExtent)
    {
        if (maximumExtent < 0 || maximumExtent > MaximumExtent)
            throw new ArgumentOutOfRangeException(nameof(maximumExtent));
        extent = (int)maximumExtent;
        bits = new byte[(extent + 7) / 8];
    }

    internal void Add(long start, long length)
    {
        if (start < 0 || start > extent)
            throw new ArgumentOutOfRangeException(nameof(start));
        // Subtraction avoids overflow even for long.MaxValue lengths.
        if (length < 0 || length > extent - start)
            throw new ArgumentOutOfRangeException(nameof(length));

        int end = (int)(start + length);
        for (int index = (int)start; index < end; index++)
            bits[index / 8] |= (byte)(1 << (index % 8));
        while (prefix < extent && (bits[prefix / 8] & (1 << (prefix % 8))) != 0)
            prefix++;
    }

    internal bool Covers(long length)
    {
        if (length < 0 || length > extent)
            throw new ArgumentOutOfRangeException(nameof(length));
        return length <= prefix;
    }
}
