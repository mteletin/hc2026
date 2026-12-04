using Hc2000.App.Runtime;
using Hc2000.App.Snapshots;
using Hc2000.Machine.Snapshots;

namespace Hc2000.App.Input;

public abstract record InputCommand;
public sealed record KeyTransition : InputCommand
{
    public string Source { get; }
    public KeyChord Chord { get; }
    public bool Down { get; }
    public KeyTransition(string source, KeyChord chord, bool down)
    {
        if (string.IsNullOrWhiteSpace(source) || source.Length > 128)
            throw new ArgumentException("A bounded physical-source name is required.", nameof(source));
        Source = source; Chord = chord ?? throw new ArgumentNullException(nameof(chord)); Down = down;
    }
}
public sealed record ReleaseAll : InputCommand;

/// <summary>One report from the PC's mouse while the screen holds it (hc2000-mouse): motion in machine counts (x to the
/// right, y downward), wheel notches (positive away from the user) and the buttons held now. Applied at the next
/// instruction boundary, in order with the keys.</summary>
public sealed record PointerReport : InputCommand
{
    public int Dx { get; }
    public int Dy { get; }
    public int Wheel { get; }
    public Hc2000.Machine.Expansion.MouseButtons Buttons { get; }
    public PointerReport(int dx, int dy, int wheel, Hc2000.Machine.Expansion.MouseButtons buttons)
    {
        if (dx is < short.MinValue or > short.MaxValue || dy is < short.MinValue or > short.MaxValue ||
            wheel is < sbyte.MinValue or > sbyte.MaxValue || ((byte)buttons & ~7) != 0)
            throw new ArgumentOutOfRangeException(nameof(dx), "A pointer report is bounded to the mouse's latch.");
        Dx = dx; Dy = dy; Wheel = wheel; Buttons = buttons;
    }
}
public enum InputControlKind { Pause, Resume, Step, Reset, Load, Shutdown, SetSpeed, SetMainCpuSpeed }
public sealed record RuntimeControl(InputControlKind Kind, string? Path = null, int SpeedPercent = 100,
    // hc2000-accelerated-clock-domains: the MainCpuSpeed ordinal (0 faithful .. 4 MHz280, 5 MHz140) for a live
    // main-CPU clock switch at the next safe boundary; -1 unless the kind is SetMainCpuSpeed.
    int MainCpuSpeedIndex = -1) : InputCommand;

public sealed record PasteText : InputCommand
{
    public const int MaxLength = 4096;
    // Six scan frames per edge: exceeds the ROM's five-tick debounce, below typematic's 35 ticks.
    // It is conservative policy, not a claim of booted-ROM acceptance.
    public const long DefaultIntervalTicks = 6 * 355680;
    public string Text { get; }
    public long IntervalTicks { get; }
    public PasteText(string text, long intervalTicks = DefaultIntervalTicks)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaxLength) throw new ArgumentException("Paste exceeds 4096 characters.", nameof(text));
        if (intervalTicks <= 0) throw new ArgumentOutOfRangeException(nameof(intervalTicks));
        Text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (Text.Any(c => KeyMap.Character(c) is null))
            throw new ArgumentException("Paste contains an unmappable character.", nameof(text));
        IntervalTicks = intervalTicks;
    }
}

/// <summary>One linearized reliable FIFO for input and lifecycle controls. No coalescing or lost releases.</summary>
public sealed class InputQueue
{
    private readonly object gate = new();
    private readonly List<(long Sequence, InputCommand Command)> pending = new();
    private int pendingHead;
    private int pendingCount;
    private long sequence;
    private int outstandingPasteCharacters;
    public const int MaxOutstandingPasteCharacters = 16384;
    private HcsLimits snapshotLimits = new();
    private bool snapshotRuntimeBound;
    private Task? snapshotRuntimeCompletion;

    internal HcsLimits SnapshotLimits { get { lock (gate) return snapshotLimits; } }

    // Only the prepared runtime composition may install admission. A new immutable identity
    // also retires old bridges, even if the replacement happens to use the same profile.
    internal HcsLimits BindSnapshotRuntime(PreparedBasicMachine prepared)
    {
        var limits = HcsLimits.ForProfile(prepared.Roms.Profile);
        lock (gate)
        {
            if (snapshotRuntimeBound && snapshotRuntimeCompletion?.IsCompleted != true
                || HasPendingSnapshotLocked())
                throw new InvalidOperationException("Retire and drain the previous snapshot runtime first.");
            snapshotRuntimeBound = true;
            snapshotRuntimeCompletion = null;
            return snapshotLimits = limits;
        }
    }

    private bool HasPendingSnapshotLocked()
    {
        for (var i = pendingHead; i < pending.Count; i++)
            if (pending[i].Command is HcsCommand) return true;
        return false;
    }

    internal void TrackSnapshotRuntime(HcsLimits limits, Task completion)
    {
        lock (gate)
            if (ReferenceEquals(snapshotLimits, limits)) snapshotRuntimeCompletion = completion;
    }

    internal void RetireSnapshotRuntime(HcsLimits limits)
    {
        lock (gate)
        {
            if (!ReferenceEquals(snapshotLimits, limits)) return;
            snapshotRuntimeBound = false;
            snapshotRuntimeCompletion = null;
            snapshotLimits = new();
        }
    }

    internal void ValidateSnapshotLength(long length)
    {
        lock (gate)
            if (length <= 0 || !snapshotLimits.AllowsFileLength(length))
                throw new ArgumentException("Invalid or oversized snapshot command.");
    }

    // Commands are reliable/unbounded; paste data (including active/queued requests) is bounded.
    // No synchronous wait on the UI and no native/device/clock operations in this producer.
    public long Enqueue(InputCommand command) => EnqueueCore(command, null);

    internal long EnqueueSnapshot(HcsCommand command, HcsLimits admission) => EnqueueCore(command, admission);

    private long EnqueueCore(InputCommand command, HcsLimits? admission)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command is not (KeyTransition or PointerReport or PasteText or ReleaseAll or RuntimeControl or Media.MediaCommand or Snapshots.HcsCommand or Network.CpNetCommand or Network.CpNetServerCommand))
            throw new ArgumentException("Unknown input command.", nameof(command));
        if (command is RuntimeControl control && (!Enum.IsDefined(control.Kind)
            || control.Kind == InputControlKind.SetSpeed && control.SpeedPercent is not (0 or 100 or 200 or 400)
            || (control.Kind == InputControlKind.SetMainCpuSpeed) != (control.MainCpuSpeedIndex is >= 0 and <= 6)))
            throw new ArgumentOutOfRangeException(nameof(command));
        if (command is Media.MediaCommand media && (!Enum.IsDefined(media.Action) || !Enum.IsDefined(media.Slot)
            || media.Action == Media.MediaAction.InsertDisk && (media.Bytes.IsDefaultOrEmpty || media.Bytes.Length > Media.MediaFiles.MaxDiskBytes)))
            throw new ArgumentException("Invalid or oversized media command.", nameof(command));
        if (command is Snapshots.HcsCommand hcs && (!Enum.IsDefined(hcs.Action)
            || hcs.Action == Snapshots.HcsAction.Save && !hcs.Bytes.IsDefault
            || hcs.Action == Snapshots.HcsAction.Load && hcs.Bytes.IsDefaultOrEmpty))
            throw new ArgumentException("Invalid or oversized snapshot command.", nameof(command));
        lock (gate)
        {
            if (admission is not null && !ReferenceEquals(admission, snapshotLimits))
                throw new InvalidOperationException("Stale snapshot runtime.");
            if (command is HcsCommand { Action: HcsAction.Load } load)
                ValidateSnapshotLength(load.Bytes.Length);
            if (command is PasteText paste)
            {
                if (outstandingPasteCharacters + paste.Text.Length > MaxOutstandingPasteCharacters)
                    throw new InvalidOperationException("Paste queue is full; request was not enqueued.");
                outstandingPasteCharacters += paste.Text.Length;
            }
            var id = checked(++sequence);
            // Coalesce consecutive pure-motion pointer reports with unchanged buttons and zero wheel
            // so high-rate OS mouse polling cannot flood the boundary drain while keeping exact FIFO
            // ordering with keys, clicks, wheel notches, and lifecycle controls.
            if (command is PointerReport next && next.Wheel == 0 && pending.Count > pendingHead &&
                pending[^1].Command is PointerReport prev && prev.Wheel == 0 && prev.Buttons == next.Buttons)
            {
                pending[^1] = (id, new PointerReport(
                    Math.Clamp(prev.Dx + next.Dx, short.MinValue, short.MaxValue),
                    Math.Clamp(prev.Dy + next.Dy, short.MinValue, short.MaxValue),
                    0, next.Buttons));
                return id;
            }
            pending.Add((id, command));
            Volatile.Write(ref pendingCount, pending.Count - pendingHead);
            return id;
        }
    }

    internal int BoundaryCount => Volatile.Read(ref pendingCount);

    internal (long Sequence, InputCommand Command) TakeNext()
    {
        lock (gate)
        {
            if (pendingHead >= pending.Count) throw new InvalidOperationException("Queue empty.");
            var item = pending[pendingHead];
            pending[pendingHead++] = default;
            if (pendingHead == pending.Count)
            {
                pending.Clear();
                pendingHead = 0;
            }
            else if (pendingHead >= 64 && pendingHead * 2 >= pending.Count)
            {
                pending.RemoveRange(0, pendingHead);
                pendingHead = 0;
            }
            Volatile.Write(ref pendingCount, pending.Count - pendingHead);
            return item;
        }
    }

    /// <summary>Discard commands not yet consumed by a session being retired.</summary>
    internal void DiscardPending()
    {
        lock (gate)
        {
            for (var i = pendingHead; i < pending.Count; i++)
                if (pending[i].Command is PasteText paste) outstandingPasteCharacters -= paste.Text.Length;
            pending.Clear();
            pendingHead = 0;
            Volatile.Write(ref pendingCount, 0);
        }
    }

    internal void CompletePaste(PasteText paste)
    {
        lock (gate) outstandingPasteCharacters -= paste.Text.Length;
    }
}
