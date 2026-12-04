namespace Hc2000.App.Network;

/// <summary>
/// Checks caller-supplied observations for one staging attempt. It does not observe BDOS
/// or establish that observations, identities, or the drain indication are trustworthy.
/// Any invalid observation permanently disqualifies the attempt.
/// </summary>
internal sealed class PackageBdosWriteSet
{
    internal const int RecordSize = 128;
    internal const int MaximumRecords = PackageWriteCoverage.MaximumExtent / RecordSize;
    private readonly int slot;
    private readonly int user;
    private readonly byte[] name;
    private readonly PackageWriteCoverage records = new(MaximumRecords);
    private bool opened, closed, invalid;

    internal PackageBdosWriteSet(int slot, int user, byte[] name)
    {
        if (slot is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(slot));
        if (user is < 0 or > 15) throw new ArgumentOutOfRangeException(nameof(user));
        ArgumentNullException.ThrowIfNull(name);
        if (!CanonicalName(name)) throw new ArgumentException("Expected a canonical padded FCB name.", nameof(name));
        this.slot = slot;
        this.user = user;
        this.name = (byte[])name.Clone();
    }

    private static bool CanonicalName(byte[] name)
    {
        if (name.Length != 11 || name[0] == ' ') return false;
        for (int part = 0; part < 2; part++)
        {
            bool padding = false;
            for (int i = part == 0 ? 0 : 8; i < (part == 0 ? 8 : 11); i++)
            {
                byte c = name[i];
                if (c == ' ') { padding = true; continue; }
                if (padding || c < '!' || c > '~' || (c >= 'a' && c <= 'z') ||
                    "<>.,;:=?*[]/\\|\"".Contains((char)c)) return false;
            }
        }
        return true;
    }

    private bool Matches(int slot, int user, byte[]? name) =>
        this.slot == slot && this.user == user && name is not null && this.name.AsSpan().SequenceEqual(name);

    internal void ObserveOpen(int slot, int user, byte[]? name, int status)
    {
        if (invalid || opened || closed || status is < 0 or > 3 || !Matches(slot, user, name)) { invalid = true; return; }
        opened = true;
    }

    internal void ObserveWrite(int slot, int user, byte[]? name, long record, int status)
    {
        if (invalid || !opened || closed || status != 0 || !Matches(slot, user, name) ||
            record < 0 || record >= MaximumRecords) { invalid = true; return; }
        records.Add(record, 1);
    }

    internal void ObserveClose(int slot, int user, byte[]? name, int status, bool drainedToEof)
    {
        if (invalid || !opened || closed || status is < 0 or > 3 || !drainedToEof || !Matches(slot, user, name))
        { invalid = true; return; }
        closed = true;
    }

    internal bool Covers(long bodyLength)
    {
        if (bodyLength < 0 || bodyLength > PackageWriteCoverage.MaximumExtent) return false;
        long required = (bodyLength + RecordSize - 1) / RecordSize;
        return !invalid && closed && records.Covers(required);
    }
}
