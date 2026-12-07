using Hc2000.Z80;

namespace Hc2000.Machine.Memory;

public sealed partial class HcMemory
{
    /// <summary>Total eZ80 24-bit flat linear address space: 16 MiB (0x000000..0xFFFFFF).</summary>
    public const int Ez80LinearBytes = 0x1000000;
    /// <summary>Flat eZ80 extended RAM above Bank 0 (0x010000..0xFFFFFF = 15.9375 MiB).</summary>
    public const int Ez80ExtendedRamBytes = 0xFF0000;

    private Ez80State? ez80State;
    private byte[]? ez80ExtendedRam;

    /// <summary>Attached eZ80 state, or null on Z80/Z180 machines.</summary>
    public Ez80State? Ez80 => ez80State;

    /// <summary>Direct access to the flat eZ80 extended RAM (0x010000..0xFFFFFF), or null when not eZ80.</summary>
    public byte[]? Ez80ExtendedRam => ez80ExtendedRam;

    /// <summary>
    /// Attaches an eZ80 CPU to this memory instance, allocating the flat 15.9375 MiB extended RAM
    /// (0x010000..0xFFFFFF) while aliasing Bank 0 (0x000000..0x00FFFF) through HC2000's classic
    /// 64 KiB + ROM + ULA + PAGER_WIN map so CP/M 2.9 and 3.9 boot unmodified.
    /// </summary>
    public void AttachEz80(Ez80State state)
    {
        ArgumentNullException.ThrowIfNull(state);
        ez80State = state;
        ez80ExtendedRam ??= new byte[Ez80ExtendedRamBytes];
        state.ReadMemory24 = ReadEz80;
        state.WriteMemory24 = WriteEz80;
    }

    /// <summary>Reads a byte from the eZ80's 24-bit linear address space (0x000000..0xFFFFFF).</summary>
    public byte ReadEz80(int addr24)
    {
        var a = addr24 & 0xFFFFFF;
        if (a < 0x10000) return Read((ushort)a);
        return ez80ExtendedRam is not null ? ez80ExtendedRam[a - 0x10000] : (byte)0xFF;
    }

    /// <summary>Writes a byte into the eZ80's 24-bit linear address space (0x000000..0xFFFFFF).</summary>
    public void WriteEz80(int addr24, byte value)
    {
        var a = addr24 & 0xFFFFFF;
        if (a < 0x10000) { Write((ushort)a, value); return; }
        if (ez80ExtendedRam is not null) ez80ExtendedRam[a - 0x10000] = value;
    }
}
