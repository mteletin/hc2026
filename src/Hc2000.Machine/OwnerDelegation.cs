using Hc2000.Z80;

namespace Hc2000.Machine;

/// <summary>Scoped thread-local delegation allowing the single Main Z80 worker thread to access
/// main-only steady port state during Phase 1 of a parallel slice while the emulation owner thread
/// is parked at the slice barrier. Any unrelated thread sees no delegation and fails owner checks.</summary>
internal static class OwnerDelegation
{
    internal static int Enter(int ownerThreadId) => Z80OwnerDelegation.Enter(ownerThreadId);

    internal static void Exit(int previous) => Z80OwnerDelegation.Exit(previous);

    internal static bool IsDelegatedFor(int ownerThreadId) => Z80OwnerDelegation.IsDelegatedFor(ownerThreadId);
}
