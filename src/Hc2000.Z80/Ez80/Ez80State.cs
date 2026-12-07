using System.Runtime.CompilerServices;

namespace Hc2000.Z80;

/// <summary>
/// Immutable snapshot of the eZ80's 24-bit register extensions and dual-mode control state.
/// </summary>
public sealed record Ez80SnapshotState(
    int Pc,
    int Spl,
    ushort Sps,
    int Bc,
    int De,
    int Hl,
    int Ix,
    int Iy,
    int BcAlt,
    int DeAlt,
    int HlAlt,
    ushort I16,
    byte Mbase,
    bool Adl,
    bool Madl,
    bool Sleeping);

/// <summary>
/// Zilog eZ80 (UM0077) 24-bit register file, dual-mode (Z80/ADL) state, and 16 MiB linear memory bridge.
/// Resets into Z80 compatibility mode (ADL=0, MADL=0, MBASE=0x00) so existing HC2000 ROM, CP/M 2.9,
/// and CP/M 3.9 boot unmodified in Bank 0 (0x000000..0x00FFFF).
/// </summary>
public sealed class Ez80State
{
    public const int AddressMask = 0xFFFFFF;
    public const int LinearAddressSpaceBytes = 0x1000000;

    /// <summary>24-bit program counter.</summary>
    public int Pc { get; set; }

    /// <summary>24-bit Long Stack Pointer (ADL mode).</summary>
    public int Spl { get; set; }

    /// <summary>16-bit Short Stack Pointer (Z80 mode, combined with MBASE).</summary>
    public ushort Sps { get; set; }

    /// <summary>24-bit general-purpose &amp; index registers (low 16 bits mirrored in Z80.R).</summary>
    public int Bc { get; set; }
    public int De { get; set; }
    public int Hl { get; set; }
    public int Ix { get; set; }
    public int Iy { get; set; }

    /// <summary>24-bit shadow registers (EXX).</summary>
    public int BcAlt { get; set; }
    public int DeAlt { get; set; }
    public int HlAlt { get; set; }

    /// <summary>16-bit interrupt vector base register I[15:0] (low byte mirrored in Z80.R.I).</summary>
    public ushort I16 { get; set; }

    /// <summary>8-bit Memory Base register (MB): forms A[23:16] for 16-bit Z80-mode accesses.</summary>
    public byte Mbase { get; set; }

    /// <summary>Address and Data Long mode bit (false = 16-bit Z80 mode, true = 24-bit flat ADL mode).</summary>
    public bool Adl { get; set; }

    /// <summary>Mixed-ADL mode bit (set by STMIX, reset by RSMIX) enabling mixed-mode interrupt framing.</summary>
    public bool Madl { get; set; }

    /// <summary>True when executing SLP low-power sleep until NMI or an enabled interrupt arrives.</summary>
    public bool Sleeping { get; set; }

    /// <summary>Optional 24-bit linear memory read callback installed by HcMemory.AttachEz80.</summary>
    public Func<int, byte>? ReadMemory24 { get; set; }

    /// <summary>Optional 24-bit linear memory write callback installed by HcMemory.AttachEz80.</summary>
    public Action<int, byte>? WriteMemory24 { get; set; }

    public Ez80State() => Reset();

    public void Reset()
    {
        Pc = 0;
        Spl = 0x00FFFF;
        Sps = 0xFFFF;
        Bc = 0;
        De = 0;
        Hl = 0;
        Ix = 0;
        Iy = 0;
        BcAlt = 0;
        DeAlt = 0;
        HlAlt = 0;
        I16 = 0;
        Mbase = 0;
        Adl = false;
        Madl = false;
        Sleeping = false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Expand16(ushort addr16) => (Mbase << 16) | addr16;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SetLow16(int reg24, ushort val16) => (reg24 & 0xFF0000) | val16;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SetHighByte(int reg24, byte hi) => (reg24 & 0xFF00FF) | (hi << 8);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SetLowByte(int reg24, byte lo) => (reg24 & 0xFFFF00) | lo;

    /// <summary>Synchronizes the 16-bit legacy Z80 register view from this 24-bit eZ80 state.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SyncToZ80(ref Registers r)
    {
        r.PC = (ushort)(Pc & 0xFFFF);
        r.SP = Adl ? (ushort)(Spl & 0xFFFF) : Sps;
        r.BC = (ushort)(Bc & 0xFFFF);
        r.DE = (ushort)(De & 0xFFFF);
        r.HL = (ushort)(Hl & 0xFFFF);
        r.IX = (ushort)(Ix & 0xFFFF);
        r.IY = (ushort)(Iy & 0xFFFF);
        r.BCShadow = (ushort)(BcAlt & 0xFFFF);
        r.DEShadow = (ushort)(DeAlt & 0xFFFF);
        r.HLShadow = (ushort)(HlAlt & 0xFFFF);
        r.I = (byte)(I16 & 0xFF);
    }

    /// <summary>Imports externally modified 16-bit Z80 registers (e.g., cold-entry or test harness setup).</summary>
    public void SyncFromZ80(in Registers r)
    {
        Pc = SetLow16(Pc, r.PC);
        if (Adl) Spl = SetLow16(Spl, r.SP);
        else Sps = r.SP;
        Bc = SetLow16(Bc, r.BC);
        De = SetLow16(De, r.DE);
        Hl = SetLow16(Hl, r.HL);
        Ix = SetLow16(Ix, r.IX);
        Iy = SetLow16(Iy, r.IY);
        BcAlt = SetLow16(BcAlt, r.BCShadow);
        DeAlt = SetLow16(DeAlt, r.DEShadow);
        HlAlt = SetLow16(HlAlt, r.HLShadow);
        I16 = (ushort)((I16 & 0xFF00) | r.I);
    }

    public Ez80SnapshotState CaptureSnapshot() => new(
        Pc & AddressMask,
        Spl & AddressMask,
        Sps,
        Bc & AddressMask,
        De & AddressMask,
        Hl & AddressMask,
        Ix & AddressMask,
        Iy & AddressMask,
        BcAlt & AddressMask,
        DeAlt & AddressMask,
        HlAlt & AddressMask,
        I16,
        Mbase,
        Adl,
        Madl,
        Sleeping);

    public void RestoreSnapshot(Ez80SnapshotState snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Pc = snapshot.Pc & AddressMask;
        Spl = snapshot.Spl & AddressMask;
        Sps = snapshot.Sps;
        Bc = snapshot.Bc & AddressMask;
        De = snapshot.De & AddressMask;
        Hl = snapshot.Hl & AddressMask;
        Ix = snapshot.Ix & AddressMask;
        Iy = snapshot.Iy & AddressMask;
        BcAlt = snapshot.BcAlt & AddressMask;
        DeAlt = snapshot.DeAlt & AddressMask;
        HlAlt = snapshot.HlAlt & AddressMask;
        I16 = snapshot.I16;
        Mbase = snapshot.Mbase;
        Adl = snapshot.Adl;
        Madl = snapshot.Madl;
        Sleeping = snapshot.Sleeping;
    }
}
