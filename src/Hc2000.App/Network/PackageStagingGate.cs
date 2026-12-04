using System.Text;
using Hc2000.App.Media;
using Hc2000.Machine.Floppy;
using Hc2000.Machine.Memory;
using Hc2000.Machine.Storage;
using CpuZ80 = Hc2000.Z80.Z80;
using LiveMachine = Hc2000.Machine.Machine;

namespace Hc2000.App.Network;

/// <summary>
/// Production host-side staging verification gate and physical region rollback (design addenda 7 and 8,
/// owner decision #475 choice c: sha256 only, no index signatures or guest VERIFY op).
/// <para>
/// Runs at the App's instruction boundary. Arms on BDOS 22 (Make File) of a <c>*.UPD</c> staging
/// file, records physical before-images of every touched disk region via <see cref="DiskRegionWriteSet"/>,
/// and binds the next X6 HTTP delivery attempt (following up to 5 redirects) to a monotonic delivery id.
/// At BDOS 16 (Close File) return — before the guest resumes into open/decode/rename — it runs the
/// three-way host SHA-256 check (on-disk staged bytes == completed gateway receipt == host-retained
/// session <c>INDEX.PKG</c> row, plus inner <c>FILE</c> digests). On pass, nothing on disk is changed
/// and the guest proceeds normally. On any failure — or if the guest attempts an early rename, delete,
/// or re-open before a verified close — every touched physical disk region since arm time is restored
/// to its exact arm-time before-image, so the staged file disappears and the installed file is untouched.
/// </para>
/// </summary>
internal sealed class PackageStagingGate : IDisposable
{
    internal sealed record Outcome(bool Passed, byte Status, string ToolName, string StagingName,
        string Reason, int RestoredRegions, long? DeliveryId);

    private sealed class ArmedState(int driveIndex, int user, string stagingName, string targetComName,
        byte[] canonicalFcbName, PackageDeliveryDestination? floppyDestination, uint? hddGeneration,
        X6NetRuntime.StagingScope? x6Scope, long armTick)
    {
        internal int DriveIndex { get; } = driveIndex;
        internal int User { get; } = user;
        internal string StagingName { get; } = stagingName;
        internal string TargetComName { get; } = targetComName;
        internal byte[] CanonicalFcbName { get; } = canonicalFcbName;
        internal PackageDeliveryDestination? FloppyDestination { get; } = floppyDestination;
        internal uint? HddGeneration { get; } = hddGeneration;
        internal X6NetRuntime.StagingScope? X6Scope { get; } = x6Scope;
        internal long ArmTick { get; } = armTick;
        internal PackageWriteCoverage Coverage { get; } = new(PackageBdosWriteSet.MaximumRecords);
        internal bool MakeSucceeded { get; set; }
        internal bool WriteFailed { get; set; }
        internal long LastOperationTick { get; set; } = armTick;
    }

    private sealed record PendingCall(byte Function, ushort RetPc, ushort RetSp, long CallTick,
        int Record, bool MatchesStaged, bool Violation);

    private readonly LiveMachine machine;
    private readonly CpuZ80 cpu;
    private readonly HcMemory memory;
    private readonly X6NetRuntime runtime;
    private readonly FloppyDrive? driveA;
    private readonly FloppyDrive? driveB;
    private readonly BlockDiskPort? hdd;
    private readonly Func<MediaSession?> mediaProvider;
    private readonly MediaSession? fallbackMedia;
    private readonly HttpDeliveryReceiptLedger packageLedger = new(capacity: 4, maxRetain: null);
    private readonly DiskRegionWriteSet writeSet = new();
    private readonly List<Outcome> history = [];

    private byte currentDrive;
    private byte currentUser;
    private bool syncedFromPageZero;
    private ArmedState? armed;
    private PendingCall? pending;
    private bool disposed;

    internal PackageStagingGate(LiveMachine machine, CpuZ80 cpu, HcMemory memory, X6NetRuntime runtime,
        FloppyDrive? driveA, FloppyDrive? driveB, BlockDiskPort? hdd = null, Func<MediaSession?>? mediaProvider = null)
    {
        this.machine = machine ?? throw new ArgumentNullException(nameof(machine));
        this.cpu = cpu ?? throw new ArgumentNullException(nameof(cpu));
        this.memory = memory ?? throw new ArgumentNullException(nameof(memory));
        this.runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        this.driveA = driveA;
        this.driveB = driveB;
        this.hdd = hdd;
        if (mediaProvider is not null) this.mediaProvider = mediaProvider;
        else
        {
            fallbackMedia = driveA is not null && driveB is not null ? new MediaSession(driveA, driveB) : null;
            this.mediaProvider = () => fallbackMedia;
        }
        // Keep 280 MHz relaxed quanta at full speed while waking at exact BDOS entry (0x0005).
        machine.SetQuantumBreakPoints(0x0005, -1);
    }

    internal bool IsArmed => armed is not null;
    internal Outcome? LastOutcome => history.Count > 0 ? history[^1] : null;
    internal IReadOnlyList<Outcome> History => history;
    internal string DebugState =>
        $"armed={(armed is null ? "null" : $"{armed.StagingName}(make={armed.MakeSucceeded})")}, " +
        $"pending={(pending is null ? "null" : $"fn={pending.Function},ret={pending.RetPc:X4},sp={pending.RetSp:X4},viol={pending.Violation}")}";

    /// <summary>Called by the App's emulation owner at every instruction boundary.</summary>
    internal void OnInstructionBoundary()
    {
        if (disposed) return;
        var regs = cpu.CurrentRegisters;
        var pc = regs.PC;
        if (pending is { } call)
        {
            if (pc == call.RetPc && regs.SP == call.RetSp)
            {
                pending = null;
                machine.SetQuantumBreakPoints(0x0005, -1);
                OnBdosReturn(call, regs.A);
                return;
            }
            if (pc == 0x0000)
            {
                pending = null;
                machine.SetQuantumBreakPoints(0x0005, -1);
                if (armed is not null)
                    FailAndRollback(PackageInstallVerification.Status.Unavailable, "warm boot interrupted staged download");
                return;
            }
            return;
        }

        if (pc != 0x0005)
        {
            if (armed is not null && pc == 0x0000)
                FailAndRollback(PackageInstallVerification.Status.Unavailable, "warm boot while staging file was open");
            return;
        }

        // Verify CP/M BDOS vector (JP bdos at 0x0005) rather than Spectrum BASIC ROM.
        if (memory.Read(0x0005) != 0xC3) return;
        if (!syncedFromPageZero)
        {
            var tdrive = memory.Read(0x0004);
            currentDrive = (byte)(tdrive & 0x0F);
            currentUser = (byte)((tdrive >> 4) & 0x0F);
            syncedFromPageZero = true;
        }

        var func = regs.C;
        var de = regs.DE;
        var sp = regs.SP;
        var retPc = ReadBaseU16(sp);
        var retSp = unchecked((ushort)(sp + 2));

        // Track logged drive and user across every CP/M 2.2 variant.
        if (func == 13) { currentDrive = 0; return; }
        if (func == 14) { currentDrive = (byte)(regs.E & 0x0F); return; }
        if (func == 32)
        {
            if (regs.E != 0xFF) currentUser = (byte)(regs.E & 0x0F);
            return;
        }

        if (armed is null)
        {
            if (func != 22) return;
            var fcb = ReadFcb(de);
            if (!TryParseStagingFcb(fcb, currentDrive, currentUser,
                out var driveIndex, out var user, out var stagingName, out var targetComName, out var canonical))
                return;
            TryArm(driveIndex, user, stagingName, targetComName, canonical, retPc, retSp);
            return;
        }

        // While armed, track writes and close for the staged file, and catch any early bypass attempt.
        if (func is 21 or 40)
        {
            var fcb = ReadFcb(de);
            var matches = MatchesArmed(armed, fcb, currentDrive, currentUser);
            var record = -1;
            if (matches && !PackageBdosRecord.TryDecode(func, fcb, out record))
                armed.WriteFailed = true;
            pending = new(func, retPc, retSp, machine.MasterTick, record, matches, Violation: false);
            machine.SetQuantumBreakPoints(0x0005, retPc);
            return;
        }

        if (func == 16)
        {
            var fcb = ReadFcb(de);
            var matches = MatchesArmed(armed, fcb, currentDrive, currentUser);
            pending = new(func, retPc, retSp, machine.MasterTick, -1, matches, Violation: false);
            machine.SetQuantumBreakPoints(0x0005, retPc);
            return;
        }

        if (func is 15 or 19 or 23)
        {
            var fcb = ReadFcb(de);
            // Any rename while armed, or opening/deleting the staged file or target before verified close,
            // violates the staging boundary and triggers physical rollback after the call returns.
            var violation = func == 23
                || MatchesArmed(armed, fcb, currentDrive, currentUser)
                || (func == 19 && MatchesFile(armed.DriveIndex, armed.User, armed.TargetComName, fcb, currentDrive, currentUser));
            if (violation)
            {
                pending = new(func, retPc, retSp, machine.MasterTick, -1, MatchesStaged: false, Violation: true);
                machine.SetQuantumBreakPoints(0x0005, retPc);
            }
        }
    }

    private void TryArm(int driveIndex, int user, string stagingName, string targetComName,
        byte[] canonicalFcbName, ushort retPc, ushort retSp)
    {
        PackageDeliveryDestination? floppyDest = null;
        uint? hddGen = null;
        X6NetRuntime.StagingScope? scope = null;

        if (driveIndex is 0 or 1)
        {
            var media = mediaProvider();
            if (media is not null)
            {
                floppyDest = PackageDeliveryDestination.Capture(media, (DiskSlot)driveIndex, user, stagingName);
                if (floppyDest is not null)
                    scope = runtime.ArmNextStagingOpen(1, floppyDest, packageLedger, retainLimit: 0, maxRedirects: 5);
            }
        }
        else if (driveIndex is >= 2 and <= 5 && hdd is { HddEnabled: true })
        {
            var state = hdd.CaptureHdd((byte)driveIndex);
            if (state.Present)
            {
                hddGen = state.Generation;
                var expectedGen = state.Generation;
                var hddKey = FormattableString.Invariant($"hdd:{driveIndex}:{user}:{stagingName}");
                scope = runtime.ArmNextStagingOpen(1, hddKey,
                    () => hdd.HddEnabled && hdd.CaptureHdd((byte)driveIndex) is { Present: true } cur && cur.Generation == expectedGen,
                    packageLedger, retainLimit: 0, maxRedirects: 5);
            }
        }

        // Start recording physical sector/block before-images BEFORE BDOS 22 writes the directory entry.
        writeSet.Arm(driveA, driveB, hdd);
        armed = new ArmedState(driveIndex, user, stagingName, targetComName, canonicalFcbName,
            floppyDest, hddGen, scope, machine.MasterTick);
        pending = new(22, retPc, retSp, machine.MasterTick, -1, MatchesStaged: true, Violation: false);
        machine.SetQuantumBreakPoints(0x0005, retPc);
    }

    private void OnBdosReturn(PendingCall call, byte status)
    {
        if (armed is null) return;

        if (call.Violation)
        {
            FailAndRollback(PackageInstallVerification.Status.Unavailable,
                $"staging boundary violated by BDOS {call.Function} before verified close");
            return;
        }

        if (call.Function == 22 && call.MatchesStaged)
        {
            if (status <= 3)
            {
                armed.MakeSucceeded = true;
                armed.LastOperationTick = call.CallTick;
            }
            else
            {
                // BDOS 22 failed (e.g. directory full) — disarm cleanly without recording a verification failure.
                var restored = writeSet.RestoreAllAndDisarm();
                armed.X6Scope?.Dispose();
                armed = null;
                _ = restored;
            }
            return;
        }

        if (call.Function is 21 or 40 && call.MatchesStaged)
        {
            if (status != 0 || call.Record < 0 || call.Record >= PackageBdosWriteSet.MaximumRecords ||
                call.CallTick < armed.LastOperationTick)
                armed.WriteFailed = true;
            else
            {
                armed.Coverage.Add(call.Record, 1);
                armed.LastOperationTick = call.CallTick;
            }
            return;
        }

        if (call.Function == 16 && call.MatchesStaged)
            VerifyAtClose(status, call.CallTick);
    }

    private void VerifyAtClose(byte closeStatus, long closeCallTick)
    {
        var current = armed!;
        var attemptId = current.X6Scope?.CurrentAttemptId;

        if (!current.MakeSucceeded || current.WriteFailed || closeStatus > 3)
        {
            FailAndRollback(PackageInstallVerification.Status.Unavailable,
                "staged file write or close did not complete cleanly", attemptId);
            return;
        }

        long? drainTick = null;
        var receipt = current.X6Scope?.Consume(out drainTick);
        if (receipt is null || drainTick is null)
        {
            FailAndRollback(PackageInstallVerification.Status.Unavailable,
                "no completed X6 HTTP delivery receipt with clean drain", attemptId);
            return;
        }

        if (drainTick.Value < current.ArmTick || drainTick.Value >= closeCallTick)
        {
            FailAndRollback(PackageInstallVerification.Status.Unavailable,
                "HTTP delivery did not cleanly drain before staging file close", attemptId);
            return;
        }

        if (receipt.BodyLength is < 0 or > PackageWriteCoverage.MaximumExtent)
        {
            FailAndRollback(PackageInstallVerification.Status.HashMismatch,
                "delivered body length out of CP/M extent range", attemptId);
            return;
        }

        var neededRecords = (receipt.BodyLength + PackageBdosWriteSet.RecordSize - 1) / PackageBdosWriteSet.RecordSize;
        if (!current.Coverage.Covers(neededRecords))
        {
            FailAndRollback(PackageInstallVerification.Status.HashMismatch,
                "BDOS write set did not cover every record of the delivered body", attemptId);
            return;
        }

        var indexSnapshot = runtime.SessionIndex.Current;
        if (indexSnapshot is null)
        {
            FailAndRollback(PackageInstallVerification.Status.Unavailable,
                runtime.SessionIndex.LastError ?? "no host INDEX.PKG snapshot in this machine session", attemptId);
            return;
        }

        // Re-read the staged bytes directly from the emulated physical disk image.
        if (!TryReadStagedBytes(current, out var stagedBytes, out var readError))
        {
            FailAndRollback(PackageInstallVerification.Status.Unavailable, readError!, attemptId);
            return;
        }

        if (stagedBytes!.Length != neededRecords * PackageBdosWriteSet.RecordSize)
        {
            FailAndRollback(PackageInstallVerification.Status.HashMismatch,
                "on-disk staged record count differs from the delivered body", attemptId);
            return;
        }

        // Select the row purely from the host's own retained INDEX.PKG using the tool name selector.
        var row = indexSnapshot.Rows.SingleOrDefault(candidate =>
            string.Equals(candidate.Name, current.TargetComName, StringComparison.Ordinal));
        if (row is null)
        {
            FailAndRollback(PackageInstallVerification.Status.RowNotInIndex,
                $"no INDEX.PKG row for {current.TargetComName}", attemptId);
            return;
        }

        var check = PackageInstallVerification.VerifyDownload(
            indexSnapshot.Bytes, row.Name, row.Version, stagedBytes, receipt.BodyLength, receipt.Digest);
        if (!check.Passed)
        {
            FailAndRollback(check.Status, check.Reason, attemptId);
            return;
        }

        // Also validate the complete HCPKG envelope and every inner FILE digest (.COM + HELP.TXT).
        try
        {
            _ = VerifiedPackageMetadata.Parse(
                indexSnapshot.Bytes, stagedBytes.AsSpan(0, (int)receipt.BodyLength), row.Name, row.Version);
        }
        catch (InvalidDataException)
        {
            FailAndRollback(PackageInstallVerification.Status.FileDigestMismatch,
                "staged package envelope or inner FILE sha256 mismatch", attemptId);
            return;
        }

        // Verification PASSED: keep all disk writes intact and let the guest proceed into decode/rename.
        writeSet.CommitAndDisarm();
        current.X6Scope?.Dispose();
        armed = null;

        var outcome = new Outcome(true, PackageInstallVerification.Status.Pass,
            row.Name, current.StagingName, $"verified {row.Version}", 0, attemptId);
        history.Add(outcome);
        runtime.Gateway.Note(row.Name, 0, "package-verify", $"passed ({row.Version})");
    }

    private bool TryReadStagedBytes(ArmedState state, out byte[]? bytes, out string? error)
    {
        bytes = null;
        error = null;
        try
        {
            if (state.DriveIndex is 0 or 1)
            {
                var drive = state.DriveIndex == 0 ? driveA : driveB;
                if (state.FloppyDestination is null || !state.FloppyDestination.Validate() ||
                    drive?.Image is not { } image || !ReferenceEquals(image, state.FloppyDestination.Identity.Image))
                {
                    error = "staging floppy mount changed before verification";
                    return false;
                }
                var fs = CpmFs.Open(image);
                bytes = fs.Get(state.StagingName, state.User);
                return true;
            }
            if (state.DriveIndex is >= 2 and <= 5 && hdd is { HddEnabled: true })
            {
                var captured = hdd.CaptureHdd((byte)state.DriveIndex);
                if (!captured.Present || state.HddGeneration != captured.Generation)
                {
                    error = "staging HDD volume changed before verification";
                    return false;
                }
                var fs = CpmFs.OpenHddVolume(captured.Bytes);
                bytes = fs.Get(state.StagingName, state.User);
                return true;
            }
            error = "unsupported staging drive";
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException)
        {
            error = "staged file missing or unreadable on disk";
            return false;
        }
    }

    private void FailAndRollback(byte status, string reason, long? deliveryId = null)
    {
        var current = armed!;
        var restored = writeSet.RestoreAllAndDisarm();
        current.X6Scope?.Dispose();
        armed = null;

        var outcome = new Outcome(false, status, current.TargetComName, current.StagingName,
            reason, restored, deliveryId);
        history.Add(outcome);
        runtime.Gateway.Note(current.TargetComName, 0, "package-verify",
            $"failed: {reason} (restored {restored} disk regions)");
    }

    private ushort ReadBaseU16(ushort address) =>
        (ushort)(memory.Read(address) | (memory.Read(unchecked((ushort)(address + 1))) << 8));

    private byte[] ReadFcb(ushort address)
    {
        var fcb = new byte[36];
        for (var i = 0; i < 36; i++)
            fcb[i] = memory.Read(unchecked((ushort)(address + i)));
        return fcb;
    }

    private static bool TryParseStagingFcb(ReadOnlySpan<byte> fcb, byte currentDrive, byte currentUser,
        out int driveIndex, out int user, out string stagingName, out string targetComName, out byte[] canonical)
    {
        driveIndex = 0; user = 0; stagingName = ""; targetComName = ""; canonical = [];
        if (fcb.Length < 12) return false;
        var ext0 = (byte)(fcb[9] & 0x7F);
        var ext1 = (byte)(fcb[10] & 0x7F);
        var ext2 = (byte)(fcb[11] & 0x7F);
        if (ext0 != 'U' || ext1 != 'P' || ext2 != 'D') return false;

        var driveByte = fcb[0];
        driveIndex = driveByte == 0 ? currentDrive : driveByte - 1;
        if (driveIndex is < 0 or > 5) return false;
        user = currentUser;

        var stem = new StringBuilder(8);
        var pad = false;
        canonical = new byte[11];
        for (var i = 0; i < 8; i++)
        {
            var c = (byte)(fcb[1 + i] & 0x7F);
            canonical[i] = c;
            if (c == ' ') { pad = true; continue; }
            if (pad || c is < (byte)'!' or > (byte)'~' || "<>.,;:=?*[]/\\|\"".Contains((char)c)) return false;
            stem.Append((char)c);
        }
        if (stem.Length == 0) return false;
        canonical[8] = (byte)'U';
        canonical[9] = (byte)'P';
        canonical[10] = (byte)'D';
        var stemText = stem.ToString().ToUpperInvariant();
        stagingName = stemText + ".UPD";
        targetComName = stemText + ".COM";
        return true;
    }

    private static bool MatchesArmed(ArmedState state, ReadOnlySpan<byte> fcb, byte currentDrive, byte currentUser)
    {
        if (fcb.Length < 12 || currentUser != state.User) return false;
        var drive = fcb[0] == 0 ? currentDrive : fcb[0] - 1;
        if (drive != state.DriveIndex) return false;
        for (var i = 0; i < 11; i++)
            if ((byte)(fcb[1 + i] & 0x7F) != state.CanonicalFcbName[i]) return false;
        return true;
    }

    private static bool MatchesFile(int expectedDrive, int expectedUser, string expectedName,
        ReadOnlySpan<byte> fcb, byte currentDrive, byte currentUser)
    {
        if (fcb.Length < 12 || currentUser != expectedUser) return false;
        var drive = fcb[0] == 0 ? currentDrive : fcb[0] - 1;
        if (drive != expectedDrive) return false;
        var dot = expectedName.IndexOf('.');
        var stem = dot < 0 ? expectedName.AsSpan() : expectedName.AsSpan(0, dot);
        var ext = dot < 0 ? ReadOnlySpan<char>.Empty : expectedName.AsSpan(dot + 1);
        for (var i = 0; i < 8; i++)
            if ((byte)(fcb[1 + i] & 0x7F) != (i < stem.Length ? (byte)stem[i] : (byte)' ')) return false;
        for (var i = 0; i < 3; i++)
            if ((byte)(fcb[9 + i] & 0x7F) != (i < ext.Length ? (byte)ext[i] : (byte)' ')) return false;
        return true;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (armed is not null)
        {
            writeSet.RestoreAllAndDisarm();
            armed.X6Scope?.Dispose();
            armed = null;
        }
        writeSet.Dispose();
        packageLedger.Dispose();
    }
}
