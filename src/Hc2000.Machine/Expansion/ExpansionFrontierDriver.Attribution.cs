using Hc2000.Machine.Memory;
using Hc2000.Z80.Frontier;

namespace Hc2000.Machine.Expansion;

public sealed partial class ExpansionFrontierDriver
{
    internal sealed record FrontierAttributionSpec(ushort EntryPc, int FcbLength,
        ushort UserAddress, ushort DriveAddress, int MaxEvents = 512, ushort? DispatchPc = null);

    internal readonly record struct StackAccess(ushort Address, byte Value, MemoryLocation? RamLocation, bool Write);
    internal sealed record EntrySnapshot(ReadOnlyMemory<byte> Fcb, byte User, byte Drive);
    internal readonly record struct BoundaryFact(int Instruction, MainInstructionRetirement Retirement, EntrySnapshot? Entry,
        StackAccess? PenultimateAccess, StackAccess? LastAccess, long StartTick);
    internal sealed record FrontierAttributionCapture(IReadOnlyList<BoundaryFact> Facts,
        bool StartsAtInstructionBoundary, bool EndsAtInstructionBoundary);

    // This checks the stack portion only; it does not establish the dispatch, status or destination.
    internal static bool HasMatchingStackTransfer(in BoundaryFact call, in BoundaryFact exit)
    {
        if (call.Retirement.CallTarget is null || exit.Retirement.ReturnKind != FrontierReturnKind.BaseRet ||
            call.Retirement.Generation != exit.Retirement.Generation ||
            call.PenultimateAccess is not { Write: true, RamLocation: not null } pushHigh ||
            call.LastAccess is not { Write: true, RamLocation: not null } pushLow ||
            exit.PenultimateAccess is not { Write: false } popLow ||
            exit.LastAccess is not { Write: false } popHigh) return false;

        var stack = call.Retirement.After.SP;
        var word = exit.Retirement.After.PC;
        return exit.Retirement.Before.SP == stack &&
            exit.Retirement.After.SP == unchecked((ushort)(stack + 2)) &&
            exit.Retirement.After.SP == call.Retirement.Before.SP &&
            pushLow.Address == stack && pushHigh.Address == unchecked((ushort)(stack + 1)) &&
            pushLow.Value == (byte)word && pushHigh.Value == (byte)(word >> 8) &&
            (pushLow with { Write = false }) == popLow && (pushHigh with { Write = false }) == popHigh;
    }

    private bool TryReadAttributionRam(ushort address, out byte value)
    {
        value = 0;
        if (Mmu is { } mmu)
        {
            var map = mmu.Capture(ExpansionMmu.MainUnit);
            var slot = (address >> 14) switch { 0 => map.Slot0, 1 => map.Slot1, 2 => map.Slot2, _ => map.Slot3 };
            if (slot.Kind == ExpansionSlotKind.BaseRam && (slot.Caps & ExpansionSlotCaps.Read) != 0)
            {
                value = memory.BaseRamRead(checked((ushort)(slot.Target * ExpansionMmu.SlotBytes + (address & (ExpansionMmu.SlotBytes - 1)))));
                return true;
            }
            if (slot.Kind != ExpansionSlotKind.Legacy) return false;
        }
        if (LegacyAttributionLocation(address) is null) return false;
        value = memory.Read(address);
        return true;
    }

    // Raw evidence only. In particular, equal SP and PC do not associate a RET with a CALL.
    private sealed class FrontierAttributionCollector
    {
        private readonly FrontierAttributionSpec spec;
        private readonly List<BoundaryFact> facts = [];
        private StackAccess? penultimateAccess, lastAccess;
        private EntrySnapshot? entry;
        private string? refusal;
        private int instruction;
        private long startTick;

        internal FrontierAttributionCollector(FrontierAttributionSpec spec)
        {
            if (spec.FcbLength is < 0 or > 64 || spec.MaxEvents is < 1 or > MaximumOwnedAttributionFacts)
                throw new ArgumentOutOfRangeException(nameof(spec));
            this.spec = spec;
        }

        internal void Start(ExpansionFrontierDriver driver, Z80.Registers before, long tick)
        {
            instruction = checked(instruction + 1);
            startTick = tick;
            penultimateAccess = lastAccess = null;
            entry = null;
            if (refusal is not null || before.PC != spec.EntryPc) return;
            var fcb = new byte[spec.FcbLength];
            for (var index = 0; index < fcb.Length; index++)
            {
                if (driver.TryReadAttributionRam(unchecked((ushort)(before.DE + index)), out fcb[index])) continue;
                refusal = $"Unsupported attribution FCB memory for BDOS function {before.C} at DE={before.DE:X4}.";
                return;
            }
            if (!driver.TryReadAttributionRam(spec.UserAddress, out var user) ||
                !driver.TryReadAttributionRam(spec.DriveAddress, out var drive))
            {
                refusal = "Unsupported attribution user or drive memory.";
                return;
            }
            entry = new(fcb, user, drive);
        }

        internal void Access(StackAccess access)
        {
            penultimateAccess = lastAccess;
            lastAccess = access;
        }

        internal void Retire(MainInstructionRetirement retirement)
        {
            if (refusal is not null || (retirement.CallTarget != spec.EntryPc && entry is null && retirement.Before.PC != spec.DispatchPc &&
                retirement.ReturnKind != FrontierReturnKind.BaseRet)) return;
            if (facts.Count == spec.MaxEvents)
            {
                refusal = $"The attribution capture exceeded its bound of {spec.MaxEvents} facts.";
                return;
            }
            facts.Add(new(instruction, retirement, entry, penultimateAccess, lastAccess, startTick));
        }

        internal FrontierAttributionCapture Finish(bool startsAtBoundary, bool endsAtBoundary) => refusal is null
            ? new(facts.AsReadOnly(), startsAtBoundary, endsAtBoundary)
            : throw new InvalidOperationException(refusal);
    }
}
