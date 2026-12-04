using System.Collections.Immutable;
using Hc2000.App.Input;
using Hc2000.Machine.Floppy;
using Hc2000.Machine.Storage;
using Hc2000.Machine.Tape;

namespace Hc2000.App.Media;

public enum MediaAction { Inspect, InsertDisk, EjectDisk, WriteProtect, ExportDisk, QueueTape, PlayTape, StopTape, EjectTape,
    InsertCassette, BlankTape, FlipTape, TabTape, RecordTape, RewindTape, ForwardTape, PauseTape,
    CounterTape, FastWindTape, StopEjectTape, ExportTape, AcknowledgeTape, MonitorTape, Hdd, Writeback,
    MountTapeVolume, UnmountTapeVolume, DiscardTapeVolume, HoldDisk, PrepareWorkstationDisk }
public enum DiskSlot { A, B }
public sealed record MediaCommand(MediaAction Action, DiskSlot Slot = DiskSlot.A,
    ImmutableArray<byte> Bytes = default, string? Name = null, bool Value = false,
    bool DiscardChanges = false, long RequestId = 0, TapeCassetteImage? Cassette = null,
    MediaImageDescriptor? Descriptor = null,
    TapeCapacity Capacity = TapeCapacity.C60, TapeSide Side = TapeSide.A,
    TapeSaveAcknowledgement? Acknowledgement = null, HddRequest? Hdd = null,
    WritebackOwnerRequest? Writeback = null, long HoldKey = 0, Action<string>? HoldRefused = null) : InputCommand;
/// <summary><paramref name="HeldBy"/> names what holds the drive (an open read-write drive share), or null.</summary>
public sealed record DriveView(string? Name, bool Present, bool WriteProtected, int DirtySectors, bool Busy, long Generation,
    string? HeldBy = null);
public sealed record MediaReply(long RequestId, DriveView A, DriveView B,
    ImmutableArray<byte> Export = default, string? Error = null, TapeView? Tape = null,
    TapeExportSnapshot? TapeExport = null, TapeFailure? TapeFailure = null, HddReply? Hdd = null,
    WritebackOwnerReply? Writeback = null, TapeVolumeView? TapeVolume = null);
public sealed record TapeView(string? Name, TapeCursor Cursor, TapeDeckView? Deck = null,
    bool AudioAvailable = false, string? AudioReason = null, TapeFormat? SourceFormat = null);

/// <summary>One newest-valid-catalog volume as the App mount lane sees it.</summary>
public sealed record TapeVolumeListView(string Name, int ImageBytes, bool WriteProtected, bool Mounted);
/// <summary>The bound session's state: what is mounted where, what is listed, and what the lane refused.</summary>
public sealed record TapeVolumeView(bool Mounted, char Letter, string? Name, int ImageBytes, bool Dirty,
    bool WriteProtected, bool MediaLive, ImmutableArray<TapeVolumeListView> Volumes = default, string? ListError = null);

/// <summary>Owner-side adapter around the SAME drives supplied to the FDC. No host I/O,
/// CPU, replacement drive, scheduler, or UI reference. Invoke at ordered boundaries.</summary>
public sealed class MediaSession(FloppyDrive driveA, FloppyDrive driveB, TapeTransport? tape = null, bool manualDeck = false,
    HddMediaAdapter? hdd = null, Func<TapeVolumeSession?>? tapeVolume = null)
{
    private readonly Func<TapeVolumeSession?>? volume = tapeVolume;

    public MediaSession(FloppyDrive driveA, FloppyDrive driveB, TapeTransport? tape)
        : this(driveA, driveB, tape, manualDeck: false) { }

    private readonly int owner = Environment.CurrentManagedThreadId;
    private bool receiptCoveredEject;
    private TapeTransport? transport = tape;
    private bool useDeck = manualDeck;
    private string? tapeName;
    private TapeFormat? formatA, formatB;
    internal void RestoredMetadata(TapeCassetteImage? image)
    {
        VerifyOwner(); tapeName = image is null ? null : "HCS cassette";
        formatA = image?.A.ImportOptions.Format; formatB = image?.B.ImportOptions.Format;
    }

    internal void RebindTape(TapeTransport value)
    {
        VerifyOwner(); transport = value;
    }
    internal HddSaveCapture CaptureHddSave(byte drive)
    {
        VerifyOwner();
        var reply = hdd?.Apply(new(HddAction.CaptureSave, drive)) ?? HddReply.Unavailable;
        return reply.Save ?? throw new InvalidOperationException(reply.Error ?? "HDD capture unavailable.");
    }
    internal void FreezeHddSave(HddSaveCapture capture)
    {
        VerifyOwner();
        (hdd ?? throw new InvalidOperationException("HDD unavailable.")).FreezeSave(capture);
    }
    internal HddPublicationView PublishHddSave(long saveId, bool reconcile)
    {
        VerifyOwner();
        return (hdd ?? throw new InvalidOperationException("HDD unavailable.")).PublishSave(saveId, reconcile);
    }
    internal bool AbortHddSave(long saveId)
    {
        VerifyOwner();
        return hdd?.AbortPublication(saveId) == true;
    }
    private void VerifyOwner()
    {
        if (owner != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Media belongs to the emulation owner.");
    }
    private ITapeDeck RequireDeck() { useDeck = true; return RequireTape(); }
    private string? nameA;
    private string? nameB;
    private long generationA;
    private long generationB;

    internal bool OwnsFloppyDrive(DiskSlot slot, FloppyDrive drive)
    {
        VerifyOwner();
        return ReferenceEquals(drive, slot switch { DiskSlot.A => driveA, DiskSlot.B => driveB, _ => null });
    }

    /// <summary>Opaque, session-local identity of a floppy mount, not of its contents.</summary>
    public sealed class FloppyMountIdentity
    {
        internal FloppyMountIdentity(MediaSession session, DiskSlot slot, object image, long generation)
        { Session = session; Slot = slot; Image = image; Generation = generation; }
        internal MediaSession Session { get; }
        internal DiskSlot Slot { get; }
        internal object Image { get; }
        internal long Generation { get; }
    }

    /// <summary>Capture at an owner-thread boundary. Only A/B have identities; empty or unsupported slots return null.
    /// Generation tracks mounts through this session, not changes to media bytes.</summary>
    public FloppyMountIdentity? CaptureFloppyMountIdentity(DiskSlot slot)
    {
        VerifyOwner();
        var drive = slot switch { DiskSlot.A => driveA, DiskSlot.B => driveB, _ => null };
        var image = drive?.Image;
        return image is null ? null : new(this, slot, image, slot == DiskSlot.A ? generationA : generationB);
    }

    /// <summary>Validate on the owner thread at an ordered boundary; this does not validate content bytes.</summary>
    public bool ValidateFloppyMountIdentity(FloppyMountIdentity? identity)
    {
        VerifyOwner();
        if (identity is null || !ReferenceEquals(identity.Session, this)) return false;
        var drive = identity.Slot switch { DiskSlot.A => driveA, DiskSlot.B => driveB, _ => null };
        return drive?.Image is { } image && ReferenceEquals(image, identity.Image)
            && identity.Generation == (identity.Slot == DiskSlot.A ? generationA : generationB);
    }

    /// <summary>A drive held by an open read-write drive share (decision hc2000-drive-sharing-sftp-v1 §1d): queued
    /// inserts and ejects for it are refused unless they carry the hold's key, so only the share's own close (or its
    /// stop sharing) gives the drive back. The owner-ledger eject stays exempt: it is how the share takes a drive that
    /// is bound to its file.</summary>
    private sealed record DriveHold(long Key, string Holder, Action<string>? Refused);
    private DriveHold? holdA;
    private DriveHold? holdB;

    /// <summary>Owner-ledger only. A queued command cannot set this; DiscardChanges remains the explicit user discard.</summary>
    internal MediaReply EjectCovered(DiskSlot slot)
    {
        receiptCoveredEject = true;
        try { return Apply(new(MediaAction.EjectDisk, slot)); }
        finally { receiptCoveredEject = false; }
    }

    public MediaReply Apply(MediaCommand command)
    {
        VerifyOwner();
        var export = default(ImmutableArray<byte>);
        TapeExportSnapshot? tapeExport = null;
        TapeFailure? failure = null;
        HddReply? hddReply = null;
        string? error = null;
        try
        {
            if (!Enum.IsDefined(command.Action) || !Enum.IsDefined(command.Slot))
                throw new ArgumentException("Invalid media command.");
            var drive = command.Slot == DiskSlot.A ? driveA : driveB;
            switch (command.Action)
            {
                case MediaAction.Hdd:
                    hddReply = hdd is null ? HddReply.Unavailable : hdd.Apply(command.Hdd ?? throw new ArgumentException("HDD request required."));
                    error = hddReply.Error;
                    break;
                case MediaAction.InsertCassette:
                    ApplyDeck(RequireDeck().Insert(command.Cassette ?? throw new ArgumentException("Cassette required."), command.DiscardChanges));
                    if (failure is null)
                    { tapeName = command.Name; formatA = command.Cassette!.A.ImportOptions.Format; formatB = command.Cassette.B.ImportOptions.Format; }
                    break;
                case MediaAction.BlankTape:
                    ApplyDeck(RequireDeck().Blank(command.Capacity, command.DiscardChanges));
                    if (failure is null) { tapeName = $"Blank {command.Capacity}"; formatA = formatB = TapeFormat.Blank; }
                    break;
                case MediaAction.FlipTape: ApplyDeck(RequireDeck().Flip()); break;
                case MediaAction.TabTape: ApplyDeck(RequireDeck().SetTab(command.Side, command.Value)); break;
                case MediaAction.RecordTape: ApplyDeck(RequireDeck().RecordPlay()); break;
                case MediaAction.RewindTape: ApplyDeck(RequireDeck().Rewind()); break;
                case MediaAction.ForwardTape: ApplyDeck(RequireDeck().FastForward()); break;
                case MediaAction.PauseTape: ApplyDeck(RequireDeck().Pause()); break;
                case MediaAction.CounterTape: ApplyDeck(RequireDeck().ResetCounter()); break;
                case MediaAction.FastWindTape: ApplyDeck(RequireDeck().SetFastWind(command.Value)); break;
                case MediaAction.StopEjectTape:
                    ApplyDeck(RequireDeck().StopEject(command.DiscardChanges));
                    if (failure is null && !RequireDeck().Observe().Present) tapeName = null;
                    break;
                case MediaAction.ExportTape:
                    var result = RequireDeck().Export(command.Side);
                    if (result.Success) tapeExport = result.Value; else SetFailure(result.Failure!);
                    break;
                case MediaAction.AcknowledgeTape:
                    ApplyDeck(RequireDeck().AcknowledgeSave(command.Acknowledgement ?? throw new ArgumentException("Save correlation required.")));
                    break;
                case MediaAction.QueueTape:
                    RequireTape().LoadTap(command.Bytes.AsSpan());
                    tapeName = command.Name; formatA = TapeFormat.Tap; formatB = TapeFormat.Blank;
                    break;
                case MediaAction.PlayTape:
                    if (useDeck) ApplyDeck(RequireDeck().Play()); else RequireTape().Play();
                    break;
                case MediaAction.StopTape:
                    RequireTape().Stop();
                    break;
                case MediaAction.EjectTape:
                    if (useDeck)
                    {
                        ApplyDeck(RequireDeck().StopEject(command.DiscardChanges));
                        if (failure is null && !RequireDeck().Observe().Present) tapeName = null;
                    }
                    else { RequireTape().Eject(); tapeName = null; }
                    break;
                case MediaAction.HoldDisk:
                    ApplyHold(command);
                    break;
                case MediaAction.InsertDisk:
                case MediaAction.EjectDisk:
                    RefuseHeld(command);
                    if (drive.DirtySectors.Count != 0 && !command.DiscardChanges && !receiptCoveredEject)
                        throw new InvalidOperationException("Unsaved changes: save a copy or explicitly allow discard before replacing media.");
                    // Parse into a detached container first; invalid input never ejects the old disk.
                    // The one descriptor-aware seam: an explicit raw descriptor loads through the native
                    // adapter against this drive's device profile; every other command keeps the legacy
                    // container parse. No filename or byte length selects a format or supplies geometry.
                    var disk = command.Action == MediaAction.InsertDisk
                        ? (command.Descriptor is { Kind: MediaImageKind.RawFloppy } descriptor
                            ? RawFloppyAdapter.Load(command.Bytes.AsSpan(), descriptor, drive.Profile)
                            : Dsk.Load(command.Bytes.AsSpan()))
                        : null;
                    drive.Mount(disk); // Existing mechanics reject motor-on/head-loaded replacement.
                    if (command.Slot == DiskSlot.A) { nameA = disk is null ? null : command.Name; generationA++; }
                    else { nameB = disk is null ? null : command.Name; generationB++; }
                    break;
                case MediaAction.WriteProtect:
                    drive.WriteProtected = command.Value;
                    break;
                case MediaAction.ExportDisk:
                    export = ImmutableArray.CreateRange(drive.ExportMedia());
                    break;
                case MediaAction.MountTapeVolume:
                case MediaAction.UnmountTapeVolume:
                case MediaAction.DiscardTapeVolume:
                    ApplyTapeVolume(command);
                    break;
                case MediaAction.PrepareWorkstationDisk:
                    if (hdd?.SupportsCombinedWorkstation != true)
                        throw new InvalidOperationException("Workstation preparation requires the combined workstation profile.");
                    if (driveA.Image is not null)
                        throw new InvalidOperationException("Workstation preparation requires an empty A: drive.");
                    var currentVolume = volume?.Invoke() ?? throw new InvalidOperationException("Tape volume binding unavailable on this machine.");
                    var preparedDisk = ImmutableArray.CreateRange(WorkstationMedia.ComposeSystemDisk(command.Bytes.AsSpan(), currentVolume));
                    return Apply(new MediaCommand(MediaAction.InsertDisk, DiskSlot.A, preparedDisk,
                        WorkstationMedia.PreparedDiskName, RequestId: command.RequestId));
                case MediaAction.Writeback:
                    throw new InvalidOperationException("Writeback is applied by the owner ledger, not as a drive mutation.");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or InvalidOperationException or OverflowException)
        {
            error = ex.Message;
        }
        var deckView = transport is not null && useDeck ? ((ITapeDeck)transport).Observe() : null;
        return new(command.RequestId, View(driveA, nameA, generationA, holdA), View(driveB, nameB, generationB, holdB), export, error,
            transport is null ? null : new(tapeName, transport.Cursor, deckView, SourceFormat: deckView?.ActiveSide == TapeSide.B ? formatB : formatA),
            tapeExport, failure, hddReply, TapeVolume: VolumeView());

        void ApplyDeck(TapeResult<TapeDeckView> result)
        {
            if (!result.Success) SetFailure(result.Failure!);
        }
        void SetFailure(TapeFailure value) { failure = value; error = $"{value.Code}: {value.Detail}"; }
    }

    private void ApplyHold(MediaCommand command)
    {
        if (command.HoldKey == 0) throw new ArgumentException("A drive hold needs its key.");
        ref var hold = ref command.Slot == DiskSlot.A ? ref holdA : ref holdB;
        if (!command.Value)
        {
            if (hold?.Key == command.HoldKey) hold = null;
            return;
        }
        if (hold is not null && hold.Key != command.HoldKey)
            throw new InvalidOperationException($"{command.Slot}: is already held by {hold.Holder}.");
        hold = new(command.HoldKey, command.Name ?? "a drive share", command.HoldRefused);
    }

    private void RefuseHeld(MediaCommand command)
    {
        var hold = command.Slot == DiskSlot.A ? holdA : holdB;
        if (hold is null || hold.Key == command.HoldKey || receiptCoveredEject) return;
        var why = $"{command.Slot}: is held by {hold.Holder}; it comes back when the share closes or sharing is stopped.";
        hold.Refused?.Invoke($"{(command.Action == MediaAction.InsertDisk ? "insert" : "eject")} refused: {why}");
        throw new InvalidOperationException(why);
    }

    /// <summary>The mount lane: mount binds the first free letter; unmount commits (writeback-then-unmount);
    /// discard cancels. Volumes over the 4 MiB product cap are refused here, on the shared
    /// TapeCatalogCodec validation path, with the codec's existing contract reason. Refusals throw;
    /// Apply's catch turns them into the reply error, like every other lane.</summary>
    private void ApplyTapeVolume(MediaCommand command)
    {
        var session = volume?.Invoke() ?? throw new InvalidOperationException("Tape volume binding unavailable on this machine.");
        switch (command.Action)
        {
            case MediaAction.MountTapeVolume:
                if (session.Mounted) throw new InvalidOperationException($"A tape volume is already mounted as {session.Letter}.");
                var name = command.Name ?? throw new ArgumentException("Volume name required.");
                var list = session.List();
                if (list.Success)
                {
                    var entry = list.Value.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
                    var cap = entry is null ? null : TapeCatalogCodec.ProductCapRefusal(entry.ImageBytes);
                    if (cap is not null) throw new InvalidOperationException($"{cap.Code}: {cap.Detail}");
                }
                TapeFailure? last = null;
                foreach (var letter in "CDEFGHIJKLMNOP")
                {
                    if (letter == 'M') continue;
                    var mounted = session.Mount(name, letter);
                    if (mounted.Success) return;
                    last = mounted.Failure!;
                }
                throw new InvalidOperationException($"{last!.Code}: {last.Detail}");
            case MediaAction.UnmountTapeVolume:
                if (!session.Mounted) throw new InvalidOperationException("No tape volume is mounted.");
                if (session.Dirty)
                {
                    var writeback = session.Writeback();
                    if (!writeback.Success) throw new InvalidOperationException($"Commit refused: {writeback.Failure!.Code}: {writeback.Failure.Detail}");
                }
                var unmount = session.Unmount();
                if (!unmount.Success) throw new InvalidOperationException($"Unmount refused: {unmount.Failure!.Code}: {unmount.Failure.Detail}");
                break;
            case MediaAction.DiscardTapeVolume:
                if (!session.Mounted) throw new InvalidOperationException("No tape volume is mounted.");
                session.Cancel();
                break;
        }
    }

    private TapeVolumeView? VolumeView()
    {
        var session = volume?.Invoke();
        if (session is null) return null;
        TapeFailure? listError = null;
        ImmutableArray<TapeVolumeListView> listed = default;
        var list = session.List();
        if (list.Success)
        {
            listed = [.. list.Value.Select(e => new TapeVolumeListView(e.Name, checked((int)e.ImageBytes), e.WriteProtected,
                session.Mounted && string.Equals(session.Name, e.Name, StringComparison.OrdinalIgnoreCase)))];
        }
        else { listError = new(list.Failure!.Code, list.Failure.Detail); }
        return new(session.Mounted, session.Letter, session.Name, session.ImageBytes, session.Dirty,
            session.WriteProtected, session.MediaLive, listed,
            listError is null ? null : $"{listError.Code}: {listError.Detail}");
    }

    private TapeTransport RequireTape() => transport ?? throw new InvalidOperationException("Tape runtime unavailable.");

    private static DriveView View(FloppyDrive drive, string? name, long generation, DriveHold? hold) => new(name, drive.Image is not null,
        drive.WriteProtected, drive.DirtySectors.Count, drive.MotorOn || drive.HeadLoaded, generation, hold?.Holder);
}
