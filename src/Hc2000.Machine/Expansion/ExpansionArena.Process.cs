namespace Hc2000.Machine.Expansion;

/// <summary>
/// The side processes' pages (hc2000-side-processes, doc design): the process table and one output page per compute
/// unit, 960-976, reserved with the workstation's own pages (876-886) so no card claim or DMA takes them. They sit
/// above the X3's sample pages (896-959, which programs fill and the card plays: X3.HCD) and below the 3D engine's
/// store (1024 up); at 887-903 they took the first eight sample pages from the card, and TRACKER's and FRAGHOLD's
/// sounds with them. The main maps them as any paged RAM; the controller writes an attached unit's output into its page.
/// </summary>
public sealed partial class ExpansionArena
{
    /// <summary>The process table's page; the 16 output pages follow it.</summary>
    public const ushort ProcessTablePage = 960;
    public const ushort FirstProcessOutputPage = ProcessTablePage + 1;
    public const int ProcessPages = 1 + ComputeCount;

    /// <summary>An output page's header (design, section 3): 'O', state, head, tail, exit code, flags, bytes delivered.</summary>
    internal const int OutputMagicAt = 0, OutputStateAt = 1, OutputHeadAt = 2, OutputTailAt = 4, OutputExitAt = 6,
        OutputFlagsAt = 7, OutputTotalAt = 8, OutputTimeAt = 12, OutputDataAt = 16, OutputDataBytes = PageBytes - OutputDataAt;

    internal static bool IsProcessOutputPage(ushort page) =>
        page >= FirstProcessOutputPage && page < ProcessTablePage + ProcessPages;

    /// <summary>One process output page's 16 KiB, read and written by the controller on the owner thread.</summary>
    internal Span<byte> ProcessOutputPage(ushort page)
    {
        VerifyOwner();
        if (!IsProcessOutputPage(page)) throw new ArgumentOutOfRangeException(nameof(page), "Not a process output page.");
        return ram.AsSpan(Physical(page), PageBytes);
    }
}
