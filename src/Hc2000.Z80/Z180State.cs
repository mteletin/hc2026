using System.Runtime.CompilerServices;

namespace Hc2000.Z80;

/// <summary>
/// Serializable snapshot of all Z180 (HD64180) internal registers and peripheral state.
/// </summary>
public sealed record Z180SnapshotState(
    byte Cntla0, byte Cntla1, byte Cntlb0, byte Cntlb1,
    byte Stat0, byte Stat1, byte Tdr0, byte Tdr1, byte Rdr0, byte Rdr1,
    byte Cntr, byte Trdr,
    ushort Tmdr0, ushort Rldr0, ushort Tmdr1, ushort Rldr1,
    byte Tcr, byte Frc,
    int Sar0, int Dar0, ushort Bcr0,
    int Mar1, int Iar1, ushort Bcr1,
    byte Dstat, byte Dmode, byte Dcntl,
    byte Il, byte Itc, byte Rcr,
    byte Cbr, byte Bbr, byte Cbar,
    byte Omcr, byte Icr,
    bool Sleeping,
    int PrtPrescaler,
    int FrcPrescaler,
    bool TcrReadLatched0,
    bool TcrReadLatched1);

/// <summary>
/// Internal I/O register block, 20-bit (1 MiB) MMU, PRT0/1, FRC, DMA0/1, and interrupt/trap
/// control for a Zilog Z180 / Hitachi HD64180 CPU. Allocated only when <see cref="CpuArchitecture.Z180"/>
/// is selected; remains <see langword="null"/> on classic NMOS Z80 instances.
/// </summary>
public sealed class Z180State
{
    // Internal I/O register offsets (0x00..0x3F relative to ICR & 0xC0)
    public const byte RegCntla0 = 0x00;
    public const byte RegCntla1 = 0x01;
    public const byte RegCntlb0 = 0x02;
    public const byte RegCntlb1 = 0x03;
    public const byte RegStat0 = 0x04;
    public const byte RegStat1 = 0x05;
    public const byte RegTdr0 = 0x06;
    public const byte RegTdr1 = 0x07;
    public const byte RegRdr0 = 0x08;
    public const byte RegRdr1 = 0x09;
    public const byte RegCntr = 0x0A;
    public const byte RegTrdr = 0x0B;
    public const byte RegTmdr0L = 0x0C;
    public const byte RegTmdr0H = 0x0D;
    public const byte RegRldr0L = 0x0E;
    public const byte RegRldr0H = 0x0F;
    public const byte RegTcr = 0x10;
    public const byte RegTmdr1L = 0x14;
    public const byte RegTmdr1H = 0x15;
    public const byte RegRldr1L = 0x16;
    public const byte RegRldr1H = 0x17;
    public const byte RegFrc = 0x18;
    public const byte RegSar0L = 0x20;
    public const byte RegSar0H = 0x21;
    public const byte RegSar0B = 0x22;
    public const byte RegDar0L = 0x23;
    public const byte RegDar0H = 0x24;
    public const byte RegDar0B = 0x25;
    public const byte RegBcr0L = 0x26;
    public const byte RegBcr0H = 0x27;
    public const byte RegMar1L = 0x28;
    public const byte RegMar1H = 0x29;
    public const byte RegMar1B = 0x2A;
    public const byte RegIar1L = 0x2B;
    public const byte RegIar1H = 0x2C;
    public const byte RegIar1B = 0x2D;
    public const byte RegBcr1L = 0x2E;
    public const byte RegBcr1H = 0x2F;
    public const byte RegDstat = 0x30;
    public const byte RegDmode = 0x31;
    public const byte RegDcntl = 0x32;
    public const byte RegIl = 0x33;
    public const byte RegItc = 0x34;
    public const byte RegRcr = 0x36;
    public const byte RegCbr = 0x38;
    public const byte RegBbr = 0x39;
    public const byte RegCbar = 0x3A;
    public const byte RegOmcr = 0x3E;
    public const byte RegIcr = 0x3F;

    // Internal interrupt vector offsets (added to (IL & 0xE0), per UM0050)
    public const byte IntVecInt1 = 0x00;
    public const byte IntVecInt2 = 0x02;
    public const byte IntVecPrt0 = 0x04;
    public const byte IntVecPrt1 = 0x06;
    public const byte IntVecDma0 = 0x08;
    public const byte IntVecDma1 = 0x0A;
    public const byte IntVecCsio = 0x0C;
    public const byte IntVecAsci0 = 0x0E;
    public const byte IntVecAsci1 = 0x10;

    // ASCI0 / ASCI1 & CSIO registers (predictable state + optional loopback)
    public byte Cntla0 { get; private set; }
    public byte Cntla1 { get; private set; }
    public byte Cntlb0 { get; private set; }
    public byte Cntlb1 { get; private set; }
    public byte Stat0 { get; private set; }
    public byte Stat1 { get; private set; }
    public byte Tdr0 { get; private set; }
    public byte Tdr1 { get; private set; }
    public byte Rdr0 { get; private set; }
    public byte Rdr1 { get; private set; }
    public byte Cntr { get; private set; }
    public byte Trdr { get; private set; }

    // Programmable Reload Timers (PRT0, PRT1) & Free-Running Counter (FRC)
    public ushort Tmdr0 { get; private set; }
    public ushort Rldr0 { get; private set; }
    public ushort Tmdr1 { get; private set; }
    public ushort Rldr1 { get; private set; }
    public byte Tcr { get; private set; }
    public byte Frc { get; private set; }

    // DMA Channel 0 & 1 (20-bit physical addresses)
    public int Sar0 { get; private set; }
    public int Dar0 { get; private set; }
    public ushort Bcr0 { get; private set; }
    public int Mar1 { get; private set; }
    public int Iar1 { get; private set; }
    public ushort Bcr1 { get; private set; }
    public byte Dstat { get; private set; }
    public byte Dmode { get; private set; }
    public byte Dcntl { get; private set; }

    // Interrupt / Trap Control & Refresh / Mode / I/O Base
    public byte Il { get; private set; }
    public byte Itc { get; private set; }
    public byte Rcr { get; private set; }
    public byte Omcr { get; private set; }
    public byte Icr { get; private set; }

    // 20-bit MMU registers (4 KiB granularity)
    public byte Cbr { get; private set; }
    public byte Bbr { get; private set; }
    public byte Cbar { get; private set; }

    // Low-power SLEEP state (entered by ED 76 SLP, exited by NMI or enabled INT)
    public bool Sleeping { get; internal set; }

    // Prescaler accumulators (PRT ticks every 20 T-states; FRC ticks every 10 T-states)
    internal int PrtPrescaler { get; set; }
    internal int FrcPrescaler { get; set; }
    // Z180 UM0050: reading TCR then TMDRnL or TMDRnH clears TIFn.
    private bool tcrReadLatched0;
    private bool tcrReadLatched1;

    /// <summary>
    /// When true (HC2000 board composition), legacy Z80 <c>OUT (05h),A</c> / <c>OUT (07h),A</c>
    /// with <c>A == 0</c> passes through to the HC2000 floppy drive latch while <c>IN0</c>/<c>OUT0</c>
    /// still access all 64 internal I/O ports.
    /// </summary>
    public bool PreserveHc2000ClassicPorts { get; set; }

    /// <summary>Invoked whenever CBR, BBR, or CBAR changes.</summary>
    public Action? OnMmuChanged { get; set; }

    /// <summary>Optional 20-bit physical memory accessors for DMA0/DMA1 (default falls back to 64 KiB CPU bus).</summary>
    public Func<int, byte>? ReadPhysicalMemory { get; set; }
    public Action<int, byte>? WritePhysicalMemory { get; set; }

    /// <summary>Monotonic tag incremented on every MMU register mutation (CBR/BBR/CBAR).</summary>
    public uint MmuGeneration { get; private set; }

    public byte IoBase => (byte)(Icr & 0xC0);
    public bool IoStopped => (Icr & 0x20) != 0;
    public bool TrapOccurred => (Itc & 0x80) != 0;
    public bool UndefinedFetchObject => (Itc & 0x40) != 0;
    public bool Ite0 => (Itc & 0x01) != 0;
    public bool Ite1 => (Itc & 0x02) != 0;
    public bool Ite2 => (Itc & 0x04) != 0;
    public bool IsIdentityMapped { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => Bbr == 0 && Cbr == 0; }

    /// <summary>Memory wait states configured in DCNTL bits 7..6 (0..3).</summary>
    public int MemoryWaitStates { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (Dcntl >> 6) & 3; }
    /// <summary>I/O wait states configured in DCNTL bits 5..4 (0..3).</summary>
    public int IoWaitStates { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (Dcntl >> 4) & 3; }

    public Z180State() => Reset();

    public void Reset()
    {
        Cntla0 = 0x00;
        Cntla1 = 0x00;
        Cntlb0 = 0x07;
        Cntlb1 = 0x07;
        Stat0 = 0x02; // TDRE = 1
        Stat1 = 0x02; // TDRE = 1
        Tdr0 = 0x00;
        Tdr1 = 0x00;
        Rdr0 = 0x00;
        Rdr1 = 0x00;
        Cntr = 0x07;
        Trdr = 0x00;
        Tmdr0 = 0xFFFF;
        Rldr0 = 0xFFFF;
        Tmdr1 = 0xFFFF;
        Rldr1 = 0xFFFF;
        Tcr = 0x00;
        Frc = 0x00;
        Sar0 = 0;
        Dar0 = 0;
        Bcr0 = 0;
        Mar1 = 0;
        Iar1 = 0;
        Bcr1 = 0;
        Dstat = 0x30; // DWE0=1, DWE1=1 read as 1 on Z180; DE0/DE1=0
        Dmode = 0x00;
        Dcntl = 0x00; // 0 wait states default on HC2000
        Il = 0x00;
        Itc = 0x01; // ITE0=1 enabled, TRAP=0, UFO=0
        Rcr = 0x00;
        Cbr = 0x00;
        Bbr = 0x00;
        Cbar = 0xF0; // BA=0, CA=15 -> 1:1 64 KiB identity map
        Omcr = 0xE0;
        Icr = 0x00; // Internal I/O base 0x00..0x3F, IOSTP=0
        Sleeping = false;
        PrtPrescaler = 0;
        FrcPrescaler = 0;
        tcrReadLatched0 = false;
        tcrReadLatched1 = false;
        MmuGeneration++;
        OnMmuChanged?.Invoke();
    }

    /// <summary>
    /// Translates a 16-bit logical address to a 20-bit (1 MiB) physical address using CBAR/BBR/CBR.
    /// </summary>
    public int TranslateAddress(ushort logical)
    {
        var page4k = logical >> 12;
        var ba = Cbar & 0x0F;
        var ca = Cbar >> 4;
        if (page4k < ba) return logical; // Common Area 0
        if (page4k < ca) return (logical + (Bbr << 12)) & 0xFFFFF; // Bank Area
        return (logical + (Cbr << 12)) & 0xFFFFF; // Common Area 1
    }

    /// <summary>
    /// Returns true if <paramref name="port"/> hits the Z180's 64-byte internal I/O register block.
    /// Internal I/O matches only when A15..A8 == 0x00, IOSTP == 0, and (port &amp; 0xC0) == (ICR &amp; 0xC0).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsInternalIoPort(ushort port, bool isLegacyOutN = false)
    {
        if (IoStopped || (port & 0xFF00) != 0) return false;
        var lo = (byte)port;
        if ((lo & 0xC0) != IoBase) return false;
        if (isLegacyOutN && PreserveHc2000ClassicPorts && IoBase == 0x00 && (lo == 0x05 || lo == 0x07))
            return false;
        return true;
    }

    /// <summary>Records a hardware TRAP exception (sets ITC bit 7, and bit 6 if 3-byte fault).</summary>
    public void LatchTrap(bool ufo)
    {
        Itc = (byte)((Itc & 0x3F) | 0x80 | (ufo ? 0x40 : 0x00));
    }

    public byte ReadInternal(ushort port)
    {
        var offset = (byte)(port & 0x3F);
        switch (offset)
        {
            case RegCntla0: return Cntla0;
            case RegCntla1: return Cntla1;
            case RegCntlb0: return Cntlb0;
            case RegCntlb1: return Cntlb1;
            case RegStat0: return Stat0;
            case RegStat1: return Stat1;
            case RegTdr0: return Tdr0;
            case RegTdr1: return Tdr1;
            case RegRdr0:
                Stat0 &= unchecked((byte)~0x80); // clear RDRF
                return Rdr0;
            case RegRdr1:
                Stat1 &= unchecked((byte)~0x80); // clear RDRF
                return Rdr1;
            case RegCntr: return Cntr;
            case RegTrdr: return Trdr;
            case RegTmdr0L:
                if (tcrReadLatched0) { Tcr &= unchecked((byte)~0x40); tcrReadLatched0 = false; }
                return (byte)Tmdr0;
            case RegTmdr0H:
                if (tcrReadLatched0) { Tcr &= unchecked((byte)~0x40); tcrReadLatched0 = false; }
                return (byte)(Tmdr0 >> 8);
            case RegRldr0L: return (byte)Rldr0;
            case RegRldr0H: return (byte)(Rldr0 >> 8);
            case RegTcr:
                if ((Tcr & 0x40) != 0) tcrReadLatched0 = true;
                if ((Tcr & 0x80) != 0) tcrReadLatched1 = true;
                return Tcr;
            case RegTmdr1L:
                if (tcrReadLatched1) { Tcr &= unchecked((byte)~0x80); tcrReadLatched1 = false; }
                return (byte)Tmdr1;
            case RegTmdr1H:
                if (tcrReadLatched1) { Tcr &= unchecked((byte)~0x80); tcrReadLatched1 = false; }
                return (byte)(Tmdr1 >> 8);
            case RegRldr1L: return (byte)Rldr1;
            case RegRldr1H: return (byte)(Rldr1 >> 8);
            case RegFrc: return Frc;
            case RegSar0L: return (byte)Sar0;
            case RegSar0H: return (byte)(Sar0 >> 8);
            case RegSar0B: return (byte)((Sar0 >> 16) & 0x0F);
            case RegDar0L: return (byte)Dar0;
            case RegDar0H: return (byte)(Dar0 >> 8);
            case RegDar0B: return (byte)((Dar0 >> 16) & 0x0F);
            case RegBcr0L: return (byte)Bcr0;
            case RegBcr0H: return (byte)(Bcr0 >> 8);
            case RegMar1L: return (byte)Mar1;
            case RegMar1H: return (byte)(Mar1 >> 8);
            case RegMar1B: return (byte)((Mar1 >> 16) & 0x0F);
            case RegIar1L: return (byte)Iar1;
            case RegIar1H: return (byte)(Iar1 >> 8);
            case RegIar1B: return (byte)((Iar1 >> 16) & 0x0F);
            case RegBcr1L: return (byte)Bcr1;
            case RegBcr1H: return (byte)(Bcr1 >> 8);
            case RegDstat: return (byte)(Dstat | 0x30); // DWE1/DWE0 always read as 1
            case RegDmode: return Dmode;
            case RegDcntl: return Dcntl;
            case RegIl: return (byte)(Il & 0xE0);
            case RegItc: return (byte)(Itc | 0x38); // bits 5..3 read as 1
            case RegRcr: return Rcr;
            case RegCbr: return Cbr;
            case RegBbr: return Bbr;
            case RegCbar: return Cbar;
            case RegOmcr: return Omcr;
            case RegIcr: return (byte)(Icr | 0x1F); // low 5 bits read as 1
            default: return 0xFF;
        }
    }

    public void WriteInternal(ushort port, byte value, IBus? externalBus = null)
    {
        var offset = (byte)(port & 0x3F);
        switch (offset)
        {
            case RegCntla0:
                Cntla0 = value;
                if ((value & 0x08) == 0) Stat0 &= unchecked((byte)~0x70); // EFR=0 clears errors
                break;
            case RegCntla1:
                Cntla1 = value;
                if ((value & 0x08) == 0) Stat1 &= unchecked((byte)~0x70);
                break;
            case RegCntlb0: Cntlb0 = value; break;
            case RegCntlb1: Cntlb1 = value; break;
            case RegStat0: Stat0 = (byte)((Stat0 & 0xF2) | (value & 0x0D)); break;
            case RegStat1: Stat1 = (byte)((Stat1 & 0xF2) | (value & 0x0D)); break;
            case RegTdr0:
                Tdr0 = value;
                // Internal loopback when TE and RE enabled: immediately reflects into RDR0 if MPBT/loopback testing
                Stat0 |= 0x02; // TDRE stays ready
                break;
            case RegTdr1:
                Tdr1 = value;
                Stat1 |= 0x02;
                break;
            case RegCntr: Cntr = (byte)(value & 0xDF); break;
            case RegTrdr: Trdr = value; break;
            case RegTmdr0L: Tmdr0 = (ushort)((Tmdr0 & 0xFF00) | value); break;
            case RegTmdr0H: Tmdr0 = (ushort)((Tmdr0 & 0x00FF) | (value << 8)); break;
            case RegRldr0L: Rldr0 = (ushort)((Rldr0 & 0xFF00) | value); break;
            case RegRldr0H: Rldr0 = (ushort)((Rldr0 & 0x00FF) | (value << 8)); break;
            case RegTcr:
                // TIF1 (bit 7) and TIF0 (bit 6) are read-only flags cleared by TCR+TMDR read sequence
                Tcr = (byte)((Tcr & 0xC0) | (value & 0x3F));
                break;
            case RegTmdr1L: Tmdr1 = (ushort)((Tmdr1 & 0xFF00) | value); break;
            case RegTmdr1H: Tmdr1 = (ushort)((Tmdr1 & 0x00FF) | (value << 8)); break;
            case RegRldr1L: Rldr1 = (ushort)((Rldr1 & 0xFF00) | value); break;
            case RegRldr1H: Rldr1 = (ushort)((Rldr1 & 0x00FF) | (value << 8)); break;
            case RegFrc: Frc = value; break;
            case RegSar0L: Sar0 = (Sar0 & 0xFFF00) | value; break;
            case RegSar0H: Sar0 = (Sar0 & 0xF00FF) | (value << 8); break;
            case RegSar0B: Sar0 = (Sar0 & 0x0FFFF) | ((value & 0x0F) << 16); break;
            case RegDar0L: Dar0 = (Dar0 & 0xFFF00) | value; break;
            case RegDar0H: Dar0 = (Dar0 & 0xF00FF) | (value << 8); break;
            case RegDar0B: Dar0 = (Dar0 & 0x0FFFF) | ((value & 0x0F) << 16); break;
            case RegBcr0L: Bcr0 = (ushort)((Bcr0 & 0xFF00) | value); break;
            case RegBcr0H: Bcr0 = (ushort)((Bcr0 & 0x00FF) | (value << 8)); break;
            case RegMar1L: Mar1 = (Mar1 & 0xFFF00) | value; break;
            case RegMar1H: Mar1 = (Mar1 & 0xF00FF) | (value << 8); break;
            case RegMar1B: Mar1 = (Mar1 & 0x0FFFF) | ((value & 0x0F) << 16); break;
            case RegIar1L: Iar1 = (Iar1 & 0xFFF00) | value; break;
            case RegIar1H: Iar1 = (Iar1 & 0xF00FF) | (value << 8); break;
            case RegIar1B: Iar1 = (Iar1 & 0x0FFFF) | ((value & 0x0F) << 16); break;
            case RegBcr1L: Bcr1 = (ushort)((Bcr1 & 0xFF00) | value); break;
            case RegBcr1H: Bcr1 = (ushort)((Bcr1 & 0x00FF) | (value << 8)); break;
            case RegDstat:
            {
                // DWE0 (bit 4) = 0 enables writing DE0 (bit 6); DWE1 (bit 5) = 0 enables writing DE1 (bit 7).
                var next = Dstat;
                if ((value & 0x10) == 0) next = (byte)((next & ~0x40) | (value & 0x40));
                if ((value & 0x20) == 0) next = (byte)((next & ~0x80) | (value & 0x80));
                // DIE1 (bit 3), DIE0 (bit 2), DME (bit 0) are directly writable.
                next = (byte)((next & 0xC0) | (value & 0x0D));
                Dstat = next;
                // Execute burst DMA0 immediately if DME=1 and DE0=1 (MMOD bit 1 == 1: burst mode)
                if ((Dstat & 0x41) == 0x41 && (Dmode & 0x02) != 0)
                    ExecuteDma0Burst(externalBus);
                // Execute DMA1 immediately if DME=1 and DE1=1
                if ((Dstat & 0x81) == 0x81)
                    ExecuteDma1Burst(externalBus);
                break;
            }
            case RegDmode: Dmode = value; break;
            case RegDcntl: Dcntl = value; break;
            case RegIl: Il = (byte)(value & 0xE0); break;
            case RegItc:
                // Writing 0 to TRAP (bit 7) clears TRAP; writing 1 does not set it. UFO (bit 6) is read-only.
                Itc = (byte)((Itc & 0x40) | ((value & 0x80) == 0 ? 0 : (Itc & 0x80)) | (value & 0x07));
                break;
            case RegRcr: Rcr = value; break;
            case RegCbr:
                if (Cbr != value) { Cbr = value; MmuGeneration++; OnMmuChanged?.Invoke(); }
                break;
            case RegBbr:
                if (Bbr != value) { Bbr = value; MmuGeneration++; OnMmuChanged?.Invoke(); }
                break;
            case RegCbar:
                if (Cbar != value) { Cbar = value; MmuGeneration++; OnMmuChanged?.Invoke(); }
                break;
            case RegOmcr: Omcr = value; break;
            case RegIcr: Icr = (byte)(value & 0xE0); break;
        }
    }

    /// <summary>Fast O(1) FRC advance for steady HALT skips when neither PRT0 nor PRT1 is enabled.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void TickFrcOnly(long tStates)
    {
        if (tStates <= 0) return;
        var total = FrcPrescaler + tStates;
        if (total >= 10)
        {
            Frc = unchecked((byte)(Frc + (total / 10)));
            FrcPrescaler = (int)(total % 10);
        }
        else
        {
            FrcPrescaler = (int)total;
        }
    }

    /// <summary>Advances PRT0/PRT1 (div-by-20) and FRC (div-by-10) by <paramref name="tStates"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void TickTimers(int tStates)
    {
        if (tStates <= 0) return;
        var frc = FrcPrescaler + tStates;
        if (frc >= 10)
        {
            if (frc < 40)
            {
                byte ticks = 0;
                do { frc -= 10; ticks++; } while (frc >= 10);
                Frc = unchecked((byte)(Frc + ticks));
            }
            else
            {
                Frc = unchecked((byte)(Frc + (frc / 10)));
                frc %= 10;
            }
        }
        FrcPrescaler = frc;

        if ((Tcr & 0x03) == 0) return; // neither PRT0 nor PRT1 down-count enabled
        TickPrtTimers(tStates);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void TickPrtTimers(int tStates)
    {
        PrtPrescaler += tStates;
        if (PrtPrescaler < 20) return;
        var prtTicks = PrtPrescaler / 20;
        PrtPrescaler %= 20;

        if ((Tcr & 0x01) != 0) // TDE0 enabled
        {
            for (var i = 0; i < prtTicks; i++)
            {
                if (Tmdr0 == 0)
                {
                    Tmdr0 = Rldr0;
                    Tcr |= 0x40; // TIF0
                    tcrReadLatched0 = false;
                }
                else
                {
                    Tmdr0--;
                    if (Tmdr0 == 0)
                    {
                        Tmdr0 = Rldr0;
                        Tcr |= 0x40; // TIF0
                        tcrReadLatched0 = false;
                    }
                }
            }
        }
        if ((Tcr & 0x02) != 0) // TDE1 enabled
        {
            for (var i = 0; i < prtTicks; i++)
            {
                if (Tmdr1 == 0)
                {
                    Tmdr1 = Rldr1;
                    Tcr |= 0x80; // TIF1
                    tcrReadLatched1 = false;
                }
                else
                {
                    Tmdr1--;
                    if (Tmdr1 == 0)
                    {
                        Tmdr1 = Rldr1;
                        Tcr |= 0x80; // TIF1
                        tcrReadLatched1 = false;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Steps cycle-steal DMA0 (1 byte per call) when DME=1, DE0=1, and MMOD=0 (cycle-steal).
    /// Returns extra T-states consumed (0 if idle).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int StepCycleStealDma(IBus? externalBus)
    {
        if ((Dstat & 0x41) == 0x41 && (Dmode & 0x02) == 0)
        {
            TransferDma0Byte(externalBus);
            return 6;
        }
        return 0;
    }

    private void ExecuteDma0Burst(IBus? externalBus)
    {
        var count = Bcr0 == 0 ? 65536 : Bcr0;
        for (var i = 0; i < count && (Dstat & 0x40) != 0; i++)
            TransferDma0Byte(externalBus);
    }

    private void TransferDma0Byte(IBus? externalBus)
    {
        var sm = (Dmode >> 2) & 3;
        var dm = (Dmode >> 4) & 3;
        byte data;
        if (sm == 3) // Source is I/O
            data = ReadDmaIo((ushort)Sar0, externalBus);
        else
            data = ReadDmaMemory(Sar0, externalBus);

        if (dm == 3) // Dest is I/O
            WriteDmaIo((ushort)Dar0, data, externalBus);
        else
            WriteDmaMemory(Dar0, data, externalBus);

        if (sm == 0) Sar0 = (Sar0 + 1) & 0xFFFFF;
        else if (sm == 1) Sar0 = (Sar0 - 1) & 0xFFFFF;

        if (dm == 0) Dar0 = (Dar0 + 1) & 0xFFFFF;
        else if (dm == 1) Dar0 = (Dar0 - 1) & 0xFFFFF;

        Bcr0 = unchecked((ushort)(Bcr0 - 1));
        if (Bcr0 == 0)
        {
            Dstat &= unchecked((byte)~0x40); // clear DE0
            if ((Dstat & 0x04) != 0) dma0IntPending = true; // DIE0
        }
    }

    private void ExecuteDma1Burst(IBus? externalBus)
    {
        var count = Bcr1 == 0 ? 65536 : Bcr1;
        var dim = (Dcntl >> 2) & 3; // bit 3: 0=M->I/O, 1=I/O->M; bit 2: 0=inc MAR1, 1=dec MAR1
        var ioToMem = (dim & 2) != 0;
        var decMar = (dim & 1) != 0;
        for (var i = 0; i < count && (Dstat & 0x80) != 0; i++)
        {
            if (ioToMem)
            {
                var data = ReadDmaIo((ushort)Iar1, externalBus);
                WriteDmaMemory(Mar1, data, externalBus);
            }
            else
            {
                var data = ReadDmaMemory(Mar1, externalBus);
                WriteDmaIo((ushort)Iar1, data, externalBus);
            }
            Mar1 = (Mar1 + (decMar ? -1 : 1)) & 0xFFFFF;
            Bcr1 = unchecked((ushort)(Bcr1 - 1));
            if (Bcr1 == 0)
            {
                Dstat &= unchecked((byte)~0x80); // clear DE1
                if ((Dstat & 0x08) != 0) dma1IntPending = true; // DIE1
            }
        }
    }

    private byte ReadDmaMemory(int physicalAddress, IBus? externalBus)
    {
        if (ReadPhysicalMemory is not null) return ReadPhysicalMemory(physicalAddress & 0xFFFFF);
        return externalBus?.Read((ushort)physicalAddress) ?? 0xFF;
    }

    private void WriteDmaMemory(int physicalAddress, byte value, IBus? externalBus)
    {
        if (WritePhysicalMemory is not null) { WritePhysicalMemory(physicalAddress & 0xFFFFF, value); return; }
        externalBus?.Write((ushort)physicalAddress, value);
    }

    private byte ReadDmaIo(ushort port, IBus? externalBus) =>
        IsInternalIoPort(port) ? ReadInternal(port) : externalBus?.In(port) ?? 0xFF;

    private void WriteDmaIo(ushort port, byte value, IBus? externalBus)
    {
        if (IsInternalIoPort(port)) WriteInternal(port, value, externalBus);
        else externalBus?.Out(port, value);
    }

    private bool dma0IntPending;
    private bool dma1IntPending;

    /// <summary>
    /// Checks if any Z180 internal interrupt source (PRT0, PRT1, DMA0, DMA1) is pending and enabled.
    /// Returns true with the vector low byte <c>(IL &amp; 0xE0) | sourceOffset</c>.
    /// </summary>
    public bool TryTakeInternalInterrupt(out byte vectorLow)
    {
        // Priority order per UM0050: PRT0, PRT1, DMA0, DMA1
        if ((Tcr & 0x50) == 0x50) // TIF0 & TIE0
        {
            vectorLow = (byte)((Il & 0xE0) | IntVecPrt0);
            return true;
        }
        if ((Tcr & 0xA0) == 0xA0) // TIF1 & TIE1
        {
            vectorLow = (byte)((Il & 0xE0) | IntVecPrt1);
            return true;
        }
        if (dma0IntPending && (Dstat & 0x04) != 0)
        {
            dma0IntPending = false;
            vectorLow = (byte)((Il & 0xE0) | IntVecDma0);
            return true;
        }
        if (dma1IntPending && (Dstat & 0x08) != 0)
        {
            dma1IntPending = false;
            vectorLow = (byte)((Il & 0xE0) | IntVecDma1);
            return true;
        }
        vectorLow = 0;
        return false;
    }

    public bool HasPendingInternalInterrupt
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (Tcr & 0x50) == 0x50 || (Tcr & 0xA0) == 0xA0 ||
            (dma0IntPending && (Dstat & 0x04) != 0) ||
            (dma1IntPending && (Dstat & 0x08) != 0);
    }

    public Z180SnapshotState CaptureSnapshot() => new(
        Cntla0, Cntla1, Cntlb0, Cntlb1,
        Stat0, Stat1, Tdr0, Tdr1, Rdr0, Rdr1,
        Cntr, Trdr,
        Tmdr0, Rldr0, Tmdr1, Rldr1,
        Tcr, Frc,
        Sar0, Dar0, Bcr0,
        Mar1, Iar1, Bcr1,
        Dstat, Dmode, Dcntl,
        Il, Itc, Rcr,
        Cbr, Bbr, Cbar,
        Omcr, Icr,
        Sleeping,
        PrtPrescaler,
        FrcPrescaler,
        tcrReadLatched0,
        tcrReadLatched1);

    public void RestoreSnapshot(Z180SnapshotState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Cntla0 = state.Cntla0; Cntla1 = state.Cntla1;
        Cntlb0 = state.Cntlb0; Cntlb1 = state.Cntlb1;
        Stat0 = state.Stat0; Stat1 = state.Stat1;
        Tdr0 = state.Tdr0; Tdr1 = state.Tdr1;
        Rdr0 = state.Rdr0; Rdr1 = state.Rdr1;
        Cntr = state.Cntr; Trdr = state.Trdr;
        Tmdr0 = state.Tmdr0; Rldr0 = state.Rldr0;
        Tmdr1 = state.Tmdr1; Rldr1 = state.Rldr1;
        Tcr = state.Tcr; Frc = state.Frc;
        Sar0 = state.Sar0 & 0xFFFFF; Dar0 = state.Dar0 & 0xFFFFF; Bcr0 = state.Bcr0;
        Mar1 = state.Mar1 & 0xFFFFF; Iar1 = state.Iar1 & 0xFFFFF; Bcr1 = state.Bcr1;
        Dstat = state.Dstat; Dmode = state.Dmode; Dcntl = state.Dcntl;
        Il = (byte)(state.Il & 0xE0); Itc = state.Itc; Rcr = state.Rcr;
        Cbr = state.Cbr; Bbr = state.Bbr; Cbar = state.Cbar;
        Omcr = state.Omcr; Icr = (byte)(state.Icr & 0xE0);
        Sleeping = state.Sleeping;
        PrtPrescaler = state.PrtPrescaler;
        FrcPrescaler = state.FrcPrescaler;
        tcrReadLatched0 = state.TcrReadLatched0;
        tcrReadLatched1 = state.TcrReadLatched1;
        dma0IntPending = false;
        dma1IntPending = false;
        MmuGeneration++;
        OnMmuChanged?.Invoke();
    }
}
