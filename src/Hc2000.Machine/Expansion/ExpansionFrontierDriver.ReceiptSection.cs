using Hc2000.Z80.Frontier;

namespace Hc2000.Machine.Expansion;

public sealed partial class ExpansionFrontierDriver
{
    internal sealed record InstructionSection(RetirementContinuity Continuity, long BeforeTStates,
        long AfterTStates, MainInstructionRetirement Retirement);

    private volatile object? frontierSectionAuthority;
    private volatile bool receiptSectionRefusalLatched;
    private MainInstructionRetirement? sectionRetirement;
    private bool ownedFrame;
    private FrontierAttributionCollector? attributionCollector;

    internal sealed record FrameSection(RetirementContinuity Continuity,
        long BeforeTStates, long AfterTStates, Z80.Registers Before, Z80.Registers After,
        FrontierAttributionCapture? Attribution = null);

    // commonFrontier is the existing synchronous frame work, not a receipt consumer.
    // The result carries CPU state, and the attribution capture when a spec was admitted; it does not
    // attest to network or disk activity.
    internal FrameSection CaptureOwnedFrame(Func<bool> commonFrontier, FrontierAttributionSpec? attribution = null)
        => CaptureOwnedFrames(commonFrontier, attribution, 1, null);

    // The real CURL /S loopback can still be closing at about frame 460.
    internal const int MaximumOwnedFrames = 512;
    internal const int MaximumOwnedAttributionFacts = 131072;

    // Only the machine's own output accounting runs between video publications.
    internal FrameSection CaptureOwnedFrames(FrontierAttributionSpec attribution, int count, Machine output)
        => CaptureOwnedFrames(static () => true, attribution, count, output);

    private FrameSection CaptureOwnedFrames(Func<bool> commonFrontier, FrontierAttributionSpec? attribution,
        int count, Machine? output)
    {
        VerifyOwner();
        if (count is < 1 or > MaximumOwnedFrames) throw new ArgumentOutOfRangeException(nameof(count));
        if (receiptSectionRefusalLatched)
            throw new InvalidOperationException("A receipt section was refused on this driver; sections cannot run again.");
        RefuseHostControlInReceiptSection();
        ArgumentNullException.ThrowIfNull(commonFrontier);
        var collector = attribution is null ? null : new FrontierAttributionCollector(attribution);
        var authority = new object();
        main.EnterExclusiveFrontier(authority);
        frontierSectionAuthority = authority;
        var drainEntered = false;
        try
        {
            scheduler.EnterOwnedDrain(authority);
            drainEntered = true;
            var baseline = CaptureContinuity();
            if (tokens[0] == 0 || MainInterruptAsserted || main.IntLine || main.NmiPendingState)
                throw new InvalidOperationException("An interrupt-free entry boundary is required.");
            var before = main.R;
            var beforeTStates = main.CpuTStates;
            ownedFrame = true;
            var startsAtBoundary = main.PeekNextFrontier(authority).InstructionStart;
            if (collector is not null && (retirementSubscriber is not null || OnM1Fetch is not null))
                throw new InvalidOperationException("Attribution requires an observer-free owned frame.");
            if (collector is not null) retirementPending = false;
            attributionCollector = collector;
            for (var frame = 0; frame < count; frame++)
            {
                if (!RunFrameCore(commonFrontier) || tokens[0] == 0 || baseline != CaptureContinuity())
                    throw new InvalidOperationException("The owned frame did not reach a continuous completion boundary.");
                output?.CollectOwnedFrame();
            }
            return new(baseline, beforeTStates, main.CpuTStates, before, main.R,
                collector?.Finish(startsAtBoundary, main.PeekNextFrontier(authority).InstructionStart));
        }
        catch
        {
            LatchReceiptSectionRefusal();
            throw;
        }
        finally
        {
            if (collector is not null) retirementPending = false;
            attributionCollector = null;
            ownedFrame = false;
            ReleaseSection(authority, drainEntered);
        }
    }

    private void RefuseHostControlInReceiptSection()
    {
        if (frontierSectionAuthority is null) return;
        LatchReceiptSectionRefusal();
        throw new InvalidOperationException("Host control is refused inside a receipt section.");
    }

    private void LatchReceiptSectionRefusal() => receiptSectionRefusalLatched = true;

    // Initial admission is deliberately narrow: one instruction, no observer or device
    // callbacks. Port and clock admission must be proven separately before live receipts.
    internal InstructionSection CaptureOwnedInstruction()
    {
        VerifyOwner();
        RefuseHostControlInReceiptSection();
        if (receiptSectionRefusalLatched) throw new InvalidOperationException("A receipt section was refused on this driver; sections cannot run again.");
        var authority = new object();
        main.EnterExclusiveFrontier(authority);
        frontierSectionAuthority = authority;
        var drainEntered = false;
        try
        {
            scheduler.EnterOwnedDrain(authority);
            drainEntered = true;
            var baseline = CaptureContinuity();
            if (tokens[0] == 0 || retirementPending || retirementSubscriber is not null || OnM1Fetch is not null ||
                MainInterruptAsserted || main.IntLine || main.NmiPendingState ||
                !main.PeekNextFrontier(authority).InstructionStart)
                throw new InvalidOperationException("An observer-free main instruction boundary is required.");

            var before = main.CpuTStates;
            for (var effects = 0; effects < 64 && sectionRetirement is null; effects++)
            {
                if (tokens[0] == 0 || due[0] <= scheduler.LogicalNow)
                    throw new InvalidOperationException("The section cannot drain its main frontier.");
                var effect = main.PeekNextFrontier(authority);
                if (effect.Kind is FrontierEffectKind.PortRead or FrontierEffectKind.PortWrite or FrontierEffectKind.InterruptAck)
                    throw new InvalidOperationException("Port and interrupt effects are not admitted to this section.");
                scheduler.AdvanceTo(due[0], FirstCpuDeviceId, authority);
            }
            if (sectionRetirement is not { } retirement || tokens[0] == 0 ||
                !main.PeekNextFrontier(authority).InstructionStart || baseline != CaptureContinuity())
                throw new InvalidOperationException("The section did not reach a continuous instruction boundary.");
            return new(baseline, before, main.CpuTStates, retirement);
        }
        catch
        {
            LatchReceiptSectionRefusal();
            throw;
        }
        finally
        {
            retirementPending = false;
            sectionRetirement = null;
            ReleaseSection(authority, drainEntered);
        }
    }

    private void ReleaseSection(object authority, bool drainEntered)
    {
        try { if (drainEntered) scheduler.LeaveOwnedDrain(authority); }
        finally
        {
            main.LeaveExclusiveFrontier(authority);
            frontierSectionAuthority = null;
        }
    }
}
