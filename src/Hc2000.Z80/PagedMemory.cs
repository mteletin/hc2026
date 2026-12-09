using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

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
    /// <summary>Decoded-block cache of the turbo core, invalidated per 256-byte page on write.</summary>
    public Turbo.TurboBlockCache? Cache;

    /// <summary>Optional direct math-port state for fast-path inline unit math execution in TurboCore.</summary>
    public UnitMathState? Math;

    /// <summary>Whether writes record first-write undo entries for speculative burst rollback (true by default).
    /// Set to false during fixed-slice and unrestrained execution where rollbacks never occur.</summary>
    public bool LogUndo = true;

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
        if (count > 512) Array.Clear(written);
        else
        {
            ref var w = ref MemoryMarshal.GetArrayDataReference(written);
            ref var l = ref MemoryMarshal.GetArrayDataReference(log);
            for (var i = 0; i < count; i++) Unsafe.Add(ref w, Unsafe.Add(ref l, i) >> 14) = 0;
        }
        count = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte Read(ushort address)
    {
        var baseOffset = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Bases), address >> 14);
        return Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Ram), baseOffset + (address & 0x3fff));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte ReadConst(int slot, int intra)
    {
        var baseOffset = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Bases), slot);
        return Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Ram), baseOffset + intra);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort ReadWordConst(int slot, int intra)
    {
        var baseOffset = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Bases), slot);
        return Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Ram), baseOffset + intra));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort ReadWord(ushort address)
    {
        // Fast path when both bytes sit inside the same 16 KiB slot (true for 16383 of 16384 offsets).
        var intra = address & 0x3fff;
        if (intra < 0x3fff)
        {
            var baseOffset = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Bases), address >> 14);
            return Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Ram), baseOffset + intra));
        }
        return (ushort)(Read(address) | (Read(unchecked((ushort)(address + 1))) << 8));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write(ushort address, byte value)
    {
        var slot = address >> 14;
        if (!Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Writable), slot)) return;
        var at = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Bases), slot) + (address & 0x3fff);
        ref var cell = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Ram), at);
        if (!LogUndo)
        {
            var cache = Cache;
            if (cache is not null)
            {
                var page = address >> 8;
                if ((Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(cache.codePages), page >> 6) & (1UL << (page & 63))) != 0)
                {
                    if (cell != value) { cell = value; cache.InvalidatePage(address); }
                    return;
                }
            }
            cell = value;
            return;
        }
        var old = cell;
        ref var word = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(written), address >> 6);
        var bit = 1UL << (address & 63);
        if ((word & bit) == 0) RecordUndoByte(ref word, bit, address, old);
        if (old != value)
        {
            cell = value;
            Cache?.InvalidatePage(address);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteConst(int slot, int intra, ushort address, byte value)
    {
        if (!Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Writable), slot)) return;
        var at = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Bases), slot) + intra;
        ref var cell = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Ram), at);
        if (!LogUndo)
        {
            var cache = Cache;
            if (cache is not null)
            {
                var page = address >> 8;
                if ((Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(cache.codePages), page >> 6) & (1UL << (page & 63))) != 0)
                {
                    if (cell != value) { cell = value; cache.InvalidatePage(address); }
                    return;
                }
            }
            cell = value;
            return;
        }
        Write(address, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteWordConst(int slot, int intra, ushort address, ushort value)
    {
        if (!Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Writable), slot)) return;
        var at = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Bases), slot) + intra;
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Ram), at);
        if (!LogUndo)
        {
            var cache = Cache;
            if (cache is not null)
            {
                var page = address >> 8;
                if ((Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(cache.codePages), page >> 6) & (1UL << (page & 63))) != 0)
                {
                    if (Unsafe.ReadUnaligned<ushort>(ref dst) != value) { Unsafe.WriteUnaligned(ref dst, value); cache.InvalidatePage(address); }
                    return;
                }
            }
            Unsafe.WriteUnaligned(ref dst, value);
            return;
        }
        WriteWord(address, value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void RecordUndoByte(ref ulong word, ulong bit, ushort address, byte old)
    {
        word |= bit;
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(log), count++) = (address << 8) | old;
    }

    /// <summary>Writes two little-endian bytes to <paramref name="address"/> and <paramref name="address"/>+1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteWord(ushort address, ushort value)
    {
        var intra = address & 0x3fff;
        if (intra >= 0x3fff || (address & 63) == 63)
        {
            WriteWordSlow(address, value);
            return;
        }
        var slot = address >> 14;
        if (!Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Writable), slot)) return;
        var at = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Bases), slot) + intra;
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Ram), at);
        var oldWord = Unsafe.ReadUnaligned<ushort>(ref dst);
        if (LogUndo)
        {
            ref var w0 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(written), address >> 6);
            var bitOff = address & 63;
            var mask = 3UL << bitOff;
            if ((w0 & mask) != mask) RecordUndoWord(ref w0, bitOff, address, oldWord);
        }
        if (oldWord != value)
        {
            Unsafe.WriteUnaligned(ref dst, value);
            Cache?.InvalidatePage(address);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void RecordUndoWord(ref ulong w0, int bitOff, ushort address, ushort oldWord)
    {
        ref var lBase = ref MemoryMarshal.GetArrayDataReference(log);
        var b0 = 1UL << bitOff;
        if ((w0 & b0) == 0) { w0 |= b0; Unsafe.Add(ref lBase, count++) = (address << 8) | (byte)oldWord; }
        var b1 = b0 << 1;
        if ((w0 & b1) == 0) { w0 |= b1; Unsafe.Add(ref lBase, count++) = ((address + 1) << 8) | (byte)(oldWord >> 8); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteWordSlow(ushort address, ushort value)
    {
        Write(address, (byte)value);
        Write(unchecked((ushort)(address + 1)), (byte)(value >> 8));
    }

    /// <summary>Writes 8 little-endian bytes to 0xFFF8..0xFFFF (the unit math result window), logging first writes
    /// identically to 8 sequential <see cref="Write"/> calls.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteMathWindow(ulong packedLittleEndian)
    {
        if (!Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Writable), 3)) return;
        var at = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Bases), 3) + 0x3ff8;
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Ram), at);
        if (LogUndo)
        {
            ref var word = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(written), 1023);
            const ulong TopByteBits = 0xFF00_0000_0000_0000UL;
            if ((word & TopByteBits) != TopByteBits)
            {
                ref var l = ref MemoryMarshal.GetArrayDataReference(log);
                for (var i = 0; i < 8; i++)
                {
                    var bit = 1UL << (56 + i);
                    if ((word & bit) == 0)
                    {
                        word |= bit;
                        Unsafe.Add(ref l, count++) = ((0xfff8 + i) << 8) | Unsafe.Add(ref dst, i);
                    }
                }
            }
        }
        if (!BitConverter.IsLittleEndian) packedLittleEndian = BinaryPrimitives.ReverseEndianness(packedLittleEndian);
        Unsafe.WriteUnaligned(ref dst, packedLittleEndian);
        Cache?.InvalidatePage(0xfff8);
    }
}
