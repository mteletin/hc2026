using Hc2000.Z80.Frontier;
using static Hc2000.Machine.Expansion.ExpansionFrontierDriver;

namespace Hc2000.App.Network;

// Frame-local candidates, not proof of stock code identity, continuity across frames or disk contents.
internal static class PackageBdosAttribution
{
    internal const ushort VectorPc = 5, DispatchPc = 0xc506, ReturnPc = 0xd29a;

    internal readonly record struct Operation(byte Function, byte Status, int Record, int ReturnInstruction, long CallTick);

    internal static bool TryReadWrites(FrontierAttributionCapture capture,
        PackageDeliveryDestination destination, out IReadOnlyList<int> records)
    {
        records = [];
        if (!TryRead(capture, destination, false, out var operations)) return false;
        records = operations.Select(operation => operation.Record).ToList().AsReadOnly();
        return true;
    }

    internal static bool TryReadLifecycle(FrontierAttributionCapture capture,
        PackageDeliveryDestination destination, out IReadOnlyList<Operation> operations) =>
        TryRead(capture, destination, true, out operations);

    private static bool TryRead(FrontierAttributionCapture capture,
        PackageDeliveryDestination destination, bool lifecycle, out IReadOnlyList<Operation> operations)
    {
        operations = [];
        var candidates = new List<Operation>();
        var facts = capture.Facts;
        for (var index = 0; index < facts.Count; index++)
        {
            var call = facts[index];
            var function = call.Retirement.Before.C;
            var write = function is 21 or 40;
            if (call.Retirement.CallTarget != VectorPc || (!write && !(lifecycle && function is 16 or 22))) continue;
            if (facts.Count - index < 4) return false;
            var entry = facts[index + 1];
            var dispatch = facts[index + 2];
            var stack = call.Retirement.After.SP;
            var fcbAddress = call.Retirement.Before.DE;
            var generation = call.Retirement.Generation;
            if (call.Retirement.After.PC != VectorPc || entry.Instruction != call.Instruction + 1 ||
                dispatch.Instruction != entry.Instruction + 1 || entry.Retirement.Generation != generation ||
                dispatch.Retirement.Generation != generation || entry.Retirement.Before.PC != VectorPc ||
                entry.Retirement.FirstOpcode != 0xc3 || entry.Retirement.After.PC != DispatchPc ||
                dispatch.Retirement.Before.PC != DispatchPc || entry.Retirement.Before.SP != stack ||
                dispatch.Retirement.Before.SP != stack || entry.Retirement.Before.C != function ||
                dispatch.Retirement.Before.C != function || entry.Retirement.Before.DE != fcbAddress ||
                dispatch.Retirement.Before.DE != fcbAddress || entry.Entry is not { } snapshot ||
                snapshot.Fcb.Length != 36) return false;

            // A complete make/close for another file is not evidence for this destination.
            var matches = destination.MatchesEntry(snapshot.Fcb.Span, snapshot.User, snapshot.Drive);
            var record = -1;
            if (write && (!matches || !PackageBdosRecord.TryDecode(function, snapshot.Fcb.Span, out record))) return false;

            var returned = false;
            for (index += 3; index < facts.Count; index++)
            {
                var exit = facts[index];
                var retirement = exit.Retirement;
                if (retirement.Generation != generation || retirement.CallTarget == VectorPc ||
                    retirement.Before.PC is VectorPc or DispatchPc) return false;
                if (retirement.ReturnKind == FrontierReturnKind.None || retirement.Before.SP != stack) continue;
                if (retirement.Before.PC != ReturnPc || !HasMatchingStackTransfer(call, exit)) return false;
                if (matches)
                {
                    var status = retirement.After.A;
                    // Make and close return directory slots 0..3; writes return zero on success.
                    if (status > (write ? 0 : 3)) return false;
                    candidates.Add(new(function, status, record, exit.Instruction, call.StartTick));
                }
                returned = true;
                break;
            }
            if (!returned) return false;
        }
        operations = candidates.AsReadOnly();
        return true;
    }
}
