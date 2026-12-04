namespace Hc2000.Z80;

/// <summary>Scoped thread-local delegation allowing a single worker thread (such as a parallel slice
/// worker) to execute a Z80 core while the emulation owner thread is parked at its synchronization
/// barrier. Unrelated threads see no delegation and fail owner-thread checks.</summary>
internal static class Z80OwnerDelegation
{
    [ThreadStatic]
    private static int delegatedOwnerThreadId;

    internal static int Enter(int ownerThreadId)
    {
        var previous = delegatedOwnerThreadId;
        delegatedOwnerThreadId = ownerThreadId;
        return previous;
    }

    internal static void Exit(int previous) => delegatedOwnerThreadId = previous;

    internal static bool IsDelegatedFor(int ownerThreadId) => delegatedOwnerThreadId == ownerThreadId;
}
