namespace Hc2000.App.Network;

/// <summary>Evidence of one HTTP response delivered over an explicitly bound X6 session.
/// This does not prove BDOS close, written disk contents, or package authenticity.</summary>
internal sealed class StagingBodyReceipt
{
    private enum Stage { Pending, Complete, Closed }

    private readonly HttpDeliveryReceiptLedger ledger;
    private readonly string key;
    private readonly long attempt;
    private readonly object sync;
    private readonly Func<bool> validate;
    private readonly byte[] statusPrefix = new byte[12];
    private int statusPrefixLength;
    private Stage stage;
    private bool sawRedirect;

    private StagingBodyReceipt(HttpDeliveryReceiptLedger ledger, PackageDeliveryDestination? destination,
        Func<bool> validate, string key, long attempt, object sync)
    {
        this.ledger = ledger;
        this.validate = validate;
        this.key = key;
        this.attempt = attempt;
        this.sync = sync;
        Destination = destination;
    }

    internal PackageDeliveryDestination? Destination { get; }
    internal long AttemptId => attempt;
    internal bool SawRedirect => sawRedirect;

    internal static bool IsRedirectStatusPrefix(ReadOnlySpan<byte> prefix) =>
        prefix.Length >= 12 &&
        (prefix.StartsWith("HTTP/1.1 30"u8) || prefix.StartsWith("HTTP/1.0 30"u8)) &&
        prefix[11] is (byte)'1' or (byte)'2' or (byte)'3' or (byte)'7' or (byte)'8';

    private long? firstDrainTick;

    // Called under the transport lock when STATUS reports clean EOF with no queued or in-flight bytes.
    internal void ObserveDrain(long tick)
    {
        if (stage == Stage.Pending) firstDrainTick ??= tick;
    }

    // Transport operations are called only while the session holds sync.
    internal static StagingBodyReceipt? Arm(HttpDeliveryReceiptLedger ledger,
        PackageDeliveryDestination destination, int retainLimit, object sync)
    {
        if (!destination.Validate()) return null;
        var key = FormattableString.Invariant($"{(int)destination.Slot}:{destination.User}:{destination.Filename}");
        return new(ledger, destination, destination.Validate, key, ledger.Start(key, retainLimit == 0 ? null : retainLimit), sync);
    }

    internal static StagingBodyReceipt? ArmKey(HttpDeliveryReceiptLedger ledger,
        string key, Func<bool> validate, int retainLimit, object sync)
    {
        if (string.IsNullOrEmpty(key) || !validate()) return null;
        return new(ledger, null, validate, key, ledger.Start(key, retainLimit == 0 ? null : retainLimit), sync);
    }

    internal void Feed(ReadOnlySpan<byte> delivered)
    {
        if (statusPrefixLength < statusPrefix.Length && !delivered.IsEmpty)
        {
            var copy = Math.Min(statusPrefix.Length - statusPrefixLength, delivered.Length);
            delivered[..copy].CopyTo(statusPrefix.AsSpan(statusPrefixLength));
            statusPrefixLength += copy;
            if (statusPrefixLength == statusPrefix.Length && IsRedirectStatusPrefix(statusPrefix))
                sawRedirect = true;
        }
        if (stage != Stage.Pending) return;
        try { if (!ledger.Append(key, attempt, delivered)) stage = Stage.Closed; }
        catch (FormatException) { stage = Stage.Closed; }
        catch (ObjectDisposedException) { stage = Stage.Closed; }
    }

    internal void CompleteTransport()
    {
        if (stage != Stage.Pending) return;
        try { stage = ledger.Complete(key, attempt) ? Stage.Complete : Stage.Closed; }
        catch (InvalidOperationException) { stage = Stage.Closed; }
    }

    internal void AbortTransport()
    {
        if (stage != Stage.Pending) return;
        stage = Stage.Closed;
        try { ledger.Abort(key, attempt); }
        catch (ObjectDisposedException) { }
    }

    internal void Revoke()
    {
        lock (sync)
        {
            AbortTransport();
            stage = Stage.Closed;
        }
    }

    // Owner thread, after transport completion. BDOS close is a separate requirement.
    internal HttpDeliveryReceiptLedger.Snapshot? Consume(out long? drainTick)
    {
        drainTick = null;
        lock (sync)
        {
            if (stage != Stage.Complete) return null;
            var valid = validate();
            stage = Stage.Closed;
            if (!valid) return null;
            try
            {
                var snapshot = ledger.Lookup(key, attempt);
                if (snapshot is not null) drainTick = firstDrainTick;
                return snapshot;
            }
            catch (ObjectDisposedException) { return null; }
        }
    }
}
