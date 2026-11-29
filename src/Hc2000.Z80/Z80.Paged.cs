namespace Hc2000.Z80;

/// <summary>
/// A run of plain instructions over attached pages (<see cref="AttachPages"/>), for a host that runs a core's private
/// instructions in stretches (the expansion's compute-unit bursts, hc2000-fast-emulation). Each instruction is exactly
/// what <see cref="Step"/> does for an uncontended, non-observing bus with no interrupt to take; the loop reads each
/// opcode once, for the stop test and for the execution.
/// </summary>
public sealed partial class Z80
{
    /// <summary>The longest instruction is 23 T-states; each DD/FD prefix before it adds 4.</summary>
    private const int LongestPlain = 23, PrefixCost = 4, MostPrefixes = 8;

    /// <summary>
    /// Runs instructions until <paramref name="maxInstructions"/> have run, or before the first that must not run here:
    /// HALT; IN A,(n), OUT (n),A, block I/O; IN r,(C) or OUT (C),r on a port <paramref name="ownPort"/> refuses; a
    /// longer DD/FD chain than any program needs; or one that could reach <paramref name="tStatesLimit"/> (TStates plus
    /// its longest possible length, 23 and 4 a prefix, at or past it). Returns how many ran. The same stops, in the same
    /// order, as testing every instruction from outside before calling <see cref="Step"/>.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    public int RunPaged(long tStatesLimit, int maxInstructions, Func<ushort, bool> ownPort)
    {
        var pages = pagedMemory ?? throw new InvalidOperationException("Attach the pages first.");
        if (frontierActive || fastMemory is not null || m1Bus is not null || !fastNoContend)
            throw new InvalidOperationException("A paged run needs an uncontended, non-observing bus.");
        // No interrupt can be taken in the run: nothing outside changes the lines while it lasts. A halted core or a
        // pending interrupt goes through Step, one instruction at a time.
        if (Halted || nmiPending || IntLine) return 0;
        var count = 0;
        while (count < maxInstructions)
        {
            var pc = R.PC;
            var opcode = pages.Read(pc);
            if (opcode is 0x76 or 0xdb or 0xd3) break;
            var prefixes = 0;
            if (opcode is 0xdd or 0xfd or 0xed)
            {
                var at = pc;
                var op = opcode;
                while (op is 0xdd or 0xfd)
                {
                    if (++prefixes > MostPrefixes) return count;
                    at = unchecked((ushort)(at + 1));
                    op = pages.Read(at);
                }
                if (op is 0x76 or 0xdb or 0xd3) break;
                if (op == 0xed)
                {
                    var e = pages.Read(unchecked((ushort)(at + 1)));
                    if (e is >= 0x40 and <= 0x7f && (e & 7) <= 1 && !ownPort(R.BC)) break;    // IN r,(C) / OUT (C),r
                    if (e is 0xa2 or 0xa3 or 0xaa or 0xab or 0xb2 or 0xb3 or 0xba or 0xbb) break;  // block I/O
                }
            }
            if (TStates + LongestPlain + PrefixCost * prefixes >= tStatesLimit) break;
            // Step, for this bus: no interrupt, not halted, no contention, no M1 observer.
            lastLdAiOrR = false;
            var previousQ = R.Q;
            R.Q = 0;
            TStates += 4;
            R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
            R.PC = unchecked((ushort)(pc + 1));
            if (opcode is not 0xdd and not 0xfd and not 0xcb and not 0xed)
            {
                if (opcode != 0) ExecuteGeneratedBase(opcode, previousQ);
            }
            else
            {
                ExecutePrefix(opcode, previousQ);
            }
            if (eiDelay > 0) eiDelay--;
            fastTimer.Flush(ref TStates);
            count++;
        }
        return count;
    }
}
