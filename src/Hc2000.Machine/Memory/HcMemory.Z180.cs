using Hc2000.Z80;

namespace Hc2000.Machine.Memory;

public sealed partial class HcMemory
{
    /// <summary>Total Z180 20-bit physical address space: 1 MiB (64 KiB base + 960 KiB extended RAM).</summary>
    public const int Z180PhysicalBytes = 0x100000;
    /// <summary>Private Z180 extended physical RAM above 0x0FFFF (960 KiB, independent of the 1 GiB HC2000 pager).</summary>
    public const int Z180ExtendedRamBytes = 0xF0000;

    private Z180State? z180Mmu;
    private byte[]? z180ExtendedRam;

    /// <summary>Attached Z180 MMU state, or null on classic Z80 machines.</summary>
    public Z180State? Z180Mmu => z180Mmu;

    /// <summary>Direct access to the 960 KiB Z180 extended physical RAM (0x10000..0xFFFFF), or null on Z80.</summary>
    public byte[]? Z180ExtendedRam => z180ExtendedRam;

    /// <summary>
    /// Attaches a Z180 MMU to this memory instance, allocating the 960 KiB extended physical store
    /// (0x10000..0xFFFFF) while aliasing physical 0x00000..0x0FFFF to the base 64 KiB + ROM/ULA map
    /// and preserving HC2000's 1 GiB pager window whenever PAGER_WIN is active.
    /// </summary>
    public void AttachZ180Mmu(Z180State state)
    {
        ArgumentNullException.ThrowIfNull(state);
        z180Mmu = state;
        z180ExtendedRam ??= new byte[Z180ExtendedRamBytes];
        state.ReadPhysicalMemory = ReadZ180Physical;
        state.WritePhysicalMemory = WriteZ180Physical;
    }

    /// <summary>Reads a byte from the Z180's 20-bit physical address space (0x00000..0xFFFFF).</summary>
    public byte ReadZ180Physical(int physicalAddress)
    {
        var addr = physicalAddress & 0xFFFFF;
        if (addr < 0x10000) return ram[addr];
        return z180ExtendedRam is not null ? z180ExtendedRam[addr - 0x10000] : (byte)0xFF;
    }

    /// <summary>Writes a byte to the Z180's 20-bit physical address space (0x00000..0xFFFFF).</summary>
    public void WriteZ180Physical(int physicalAddress, byte value)
    {
        var addr = physicalAddress & 0xFFFFF;
        if (addr < 0x10000) { ram[addr] = value; return; }
        if (z180ExtendedRam is not null) z180ExtendedRam[addr - 0x10000] = value;
    }

    /// <summary>
    /// True when the HC2000 paged/banked RAM window currently owns the 8 KiB slot holding <paramref name="address"/>,
    /// in which case HC2000's 1 GiB pager takes precedence over Z180 MMU translation so existing workstation
    /// software runs untouched.
    /// </summary>
    private bool IsHcExtendedWindowSlot(ushort address)
    {
        var m = Pages[address >> 13].Mapping;
        return m.Store == MemoryStore.Ram && m.Offset >= 0x10000;
    }

    private bool TryReadZ180Translated(ushort address, out byte value)
    {
        if (z180Mmu is not null && !z180Mmu.IsIdentityMapped && !IsHcExtendedWindowSlot(address))
        {
            var phys = z180Mmu.TranslateAddress(address);
            if (phys >= 0x10000)
            {
                value = z180ExtendedRam![phys - 0x10000];
                return true;
            }
            var loc = Resolve((ushort)phys);
            value = Store(loc.Store)[loc.Offset];
            return true;
        }
        value = 0;
        return false;
    }

    private bool TryWriteZ180Translated(ushort address, byte value)
    {
        if (z180Mmu is not null && !z180Mmu.IsIdentityMapped && !IsHcExtendedWindowSlot(address))
        {
            var phys = z180Mmu.TranslateAddress(address);
            if (phys >= 0x10000)
            {
                z180ExtendedRam![phys - 0x10000] = value;
                return true;
            }
            var loc = Resolve((ushort)phys);
            if (loc.Writable)
            {
                if (loc.Store == MemoryStore.Ram && WriteClaimedPagedByte(loc.Offset, value)) return true;
                Store(loc.Store)[loc.Offset] = value;
            }
            return true;
        }
        return false;
    }
}
