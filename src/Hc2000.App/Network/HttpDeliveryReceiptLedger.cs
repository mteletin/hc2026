namespace Hc2000.App.Network;

/// <summary>Standalone ledger. The caller must supply a trusted canonical destination,
/// delivered bytes, and the known response boundary; this does not observe delivery. Each attempt may ask
/// for body retention at Start (a completed receipt then carries the exact body); by default it retains
/// nothing but the sha256. No retention may exceed the ledger's maximum.</summary>
internal sealed class HttpDeliveryReceiptLedger : IDisposable
{
    private sealed class Entry(long id, HttpDeliveryReceipt parser)
    {
        internal readonly long Id = id;
        internal HttpDeliveryReceipt? Parser = parser;
        internal Snapshot? Receipt;
    }

    internal sealed class Snapshot(long length, byte[] digest, byte[]? body)
    {
        private readonly byte[] digest = digest;
        private readonly byte[]? body = body;
        internal long BodyLength { get; } = length;
        internal byte[] Digest => (byte[])digest.Clone();
        internal byte[]? Body => body == null ? null : (byte[])body.Clone();
    }

    private static readonly object IdLock = new();
    private static long lastId;
    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly LinkedList<string> order = new();
    private readonly int capacity;
    private readonly int? maxRetain;
    private bool disposed;

    internal HttpDeliveryReceiptLedger(int capacity, int? maxRetain = null)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (maxRetain < 0) throw new ArgumentOutOfRangeException(nameof(maxRetain));
        this.capacity = capacity;
        this.maxRetain = maxRetain;
    }

    /// <param name="retainLimit">Up to <c>maxRetain</c> body bytes the completed receipt carries; null retains none.</param>
    /// <param name="bestEffortRetention">Discard the body on overflow instead of rejecting the response.</param>
    internal long Start(string destination, int? retainLimit = null, bool bestEffortRetention = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(destination);
        if (retainLimit is { } limit && (limit < 0 || maxRetain is null || limit > maxRetain.Value))
            throw new ArgumentOutOfRangeException(nameof(retainLimit));
        if (destination.Length > 4096) throw new ArgumentOutOfRangeException(nameof(destination));
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            long id;
            lock (IdLock) { id = checked(++lastId); }
            if (entries.Remove(destination, out var previous))
            {
                previous.Parser?.Dispose();
                order.Remove(destination);
            }
            if (entries.Count == capacity)
            {
                string oldest = order.First!.Value;
                order.RemoveFirst();
                entries[oldest].Parser?.Dispose();
                entries.Remove(oldest);
            }
            entries.Add(destination, new Entry(id, new HttpDeliveryReceipt(retainLimit, bestEffortRetention)));
            order.AddLast(destination);
            return id;
        }
    }

    internal bool Append(string destination, long id, ReadOnlySpan<byte> deliveredBytes)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!entries.TryGetValue(destination, out var entry) || entry.Id != id || entry.Parser == null) return false;
            try { entry.Parser.Append(deliveredBytes); return true; }
            catch { entry.Parser.Dispose(); entry.Parser = null; throw; }
        }
    }

    // The caller must invoke this only at the known end of the delivered response.
    internal bool Complete(string destination, long id)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!entries.TryGetValue(destination, out var entry) || entry.Id != id || entry.Parser == null) return false;
            var parser = entry.Parser;
            try
            {
                parser.Finish();
                entry.Receipt = new Snapshot(parser.BodyLength, parser.Digest, parser.Body);
                return true;
            }
            finally { parser.Dispose(); entry.Parser = null; }
        }
    }

    internal bool Abort(string destination, long id)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!entries.TryGetValue(destination, out var entry) || entry.Id != id || entry.Parser == null) return false;
            entry.Parser.Dispose(); entry.Parser = null;
            return true;
        }
    }

    internal Snapshot? Lookup(string destination, long id)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return entries.TryGetValue(destination, out var entry) && entry.Id == id ? entry.Receipt : null;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            foreach (var entry in entries.Values) entry.Parser?.Dispose();
            entries.Clear(); order.Clear();
        }
    }
}
