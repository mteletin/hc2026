using System.Runtime.CompilerServices;

namespace Hc2000.Z80;

/// <summary>
/// A 64 KiB view made of four 16 KiB slots over one large array, read and written by the core directly instead of
/// through <see cref="IBus"/> (the expansion's compute-unit bursts, hc2000-fast-emulation). A slot may be read-only: a
/// write to it changes nothing, as on the bus it stands for. Each address's byte before its first write since
/// <see cref="Clear"/> is kept, so the host can put the memory back as it was (<see cref="Undo"/>).
/// </summary>
public sealed class PagedMemory
{
    /// <summary>The array the slots point into.</summary>
    public byte[] Ram = [];
    /// <summary>Each slot's index of its first byte in <see cref="Ram"/>.</summary>
    public readonly int[] Bases = new int[4];
    /// <summary>Whether a write to the slot takes effect.</summary>
    public readonly bool[] Writable = [true, true, true, true];

    // One bit per address written since Clear, and that address's byte before the write: (address << 8) | old byte.
    private readonly ulong[] written = new ulong[1024];
    private readonly int[] log = new int[65536];
    private int count;

    /// <summary>How many addresses were written since <see cref="Clear"/>.</summary>
    public int Written => count;

    /// <summary>The bytes the written addresses held before their first write: (address &lt;&lt; 8) | old byte, one entry
    /// per address, in the order they were first written.</summary>
    public ReadOnlySpan<int> Undo => log.AsSpan(0, count);

    /// <summary>Forgets what was written: the next write of any address is a first write again.</summary>
    public void Clear()
    {
        for (var i = 0; i < count; i++) written[log[i] >> 14] = 0;
        count = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte Read(ushort address) => Ram[Bases[address >> 14] + (address & 0x3fff)];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write(ushort address, byte value)
    {
        var slot = address >> 14;
        if (!Writable[slot]) return;
        var at = Bases[slot] + (address & 0x3fff);
        ref var word = ref written[address >> 6];
        var bit = 1UL << (address & 63);
        if ((word & bit) == 0)
        {
            word |= bit;
            log[count++] = (address << 8) | Ram[at];
        }
        Ram[at] = value;
    }
}
