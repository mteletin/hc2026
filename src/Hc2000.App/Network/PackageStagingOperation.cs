using Hc2000.App.Media;
using Hc2000.Machine;
using Hc2000.Machine.Storage;
using LiveMachine = Hc2000.Machine.Machine;
using static Hc2000.Machine.Expansion.ExpansionFrontierDriver;

namespace Hc2000.App.Network;

// Staging evidence only. Stock code identity and live X6 composition must be established
// separately before this evidence could be used to authorize installation.
internal static class PackageStagingOperation
{
    internal sealed record Evidence(long BodyLength, byte[] Digest, long DrainTick, long CloseTick);

    internal static Evidence? Run(LiveMachine machine, X6NetRuntime runtime, MediaSession media,
        DiskSlot slot, int user, string tempName, string targetName, int frameCount,
        out IReadOnlyList<MachineFrameResult> frames, out string? refusal)
    {
        frames = [];
        refusal = "The staging destination is not on the machine's mounted floppy.";
        var destination = PackageDeliveryDestination.Capture(media, slot, user, tempName);
        var target = PackageDeliveryDestination.Capture(media, slot, user, targetName);
        var drive = machine.OwnedFloppyDrive((int)slot);
        if (destination is null || target is null || destination.Filename == target.Filename ||
            drive?.Image is not { } image || !media.OwnsFloppyDrive(slot, drive) ||
            !ReferenceEquals(image, destination.Identity.Image)) return null;

        try
        {
            refusal = "The staging temporary already exists or the baseline cannot be read.";
            var before = CpmFs.Open(image);
            if (Read(before, destination) is not null) return null;
            var previousTarget = Read(before, target);
            using var ledger = new HttpDeliveryReceiptLedger(1);
            // CURL uses X6 session 1 independently of the floppy destination.
            using var scope = runtime.ArmNextStagingOpen(1, destination, ledger, 0);
            refusal = "The X6 staging scope could not be armed.";
            if (scope is null) return null;

            var spec = new FrontierAttributionSpec(5, 36, 0xc841, 0xc842,
                MaxEvents: MaximumOwnedAttributionFacts, DispatchPc: 0xc506);
            var start = machine.MasterTick;
            refusal = "The section did not return a complete attribution capture.";
            if (!machine.TryRunOwnedAttributionBatch(spec, frameCount, out frames, out var capture) ||
                capture is null || frames.Count != frameCount) return null;
            var end = machine.MasterTick;
            var receipt = scope.Consume(out var drain);
            refusal = "No closed X6 HTTP receipt with a clean drain tick.";
            if (receipt is null || drain is null) return null;
            refusal = "The staging mount changed.";
            if (!target.Validate() || !ReferenceEquals(image, drive.Image)) return null;
            refusal = "The BDOS lifecycle did not have a matched return.";
            if (!PackageBdosAttribution.TryReadLifecycle(capture, destination, out var operations)) return null;

            var after = CpmFs.Open(image);
            var staged = Read(after, destination);
            var currentTarget = Read(after, target);
            refusal = "The staged temporary is missing or the target changed.";
            if (staged is null || (previousTarget is null) != (currentTarget is null) ||
                !previousTarget.AsSpan().SequenceEqual(currentTarget)) return null;
            refusal = $"The staging evidence did not join ({operations.Count} BDOS operations, {staged.Length} disk bytes).";
            if (!PackageStagingEvidence.Matches(operations, start, end, drain, receipt, staged)) return null;
            refusal = null;
            return new(receipt.BodyLength, receipt.Digest, drain.Value, operations[^1].CallTick);
        }
        catch (InvalidDataException) { return null; }
    }

    private static byte[]? Read(CpmFs fileSystem, PackageDeliveryDestination destination)
    {
        try { return fileSystem.Get(destination.Filename, destination.User); }
        catch (FileNotFoundException) { return null; }
    }
}
