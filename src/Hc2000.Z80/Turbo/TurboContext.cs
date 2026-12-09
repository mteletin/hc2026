namespace Hc2000.Z80.Turbo;

/// <summary>
/// Execution state carried across turbo core blocks.
/// Registers are kept in host locals through a block and committed here at block boundaries.
/// </summary>
public sealed class TurboContext
{
    public byte A, B, C, D, E, H, L, F;
    public ushort SP, PC, IX, IY;
    public ushort AFShadow, BCShadow, DEShadow, HLShadow;
    public byte I, IM, R;
    public bool IFF1, IFF2;

    public long TStates;
    public long TStatesLimit;
    public bool Halted;
    public bool StopBurst;
    public int InstructionsRan;
    public int MaxInstructions;
    public int LastExitSlot;

    public Z80 Cpu = null!;
    public PagedMemory Pages = null!;
    public IPagedPortHandler Ports = null!;
    public ulong[] CodePages = null!;
    public TurboBlock?[] Blocks = null!;

    public ushort BC
    {
        get => (ushort)((B << 8) | C);
        set { B = (byte)(value >> 8); C = (byte)value; }
    }

    public ushort DE
    {
        get => (ushort)((D << 8) | E);
        set { D = (byte)(value >> 8); E = (byte)value; }
    }

    public ushort HL
    {
        get => (ushort)((H << 8) | L);
        set { H = (byte)(value >> 8); L = (byte)value; }
    }

    public ushort AF
    {
        get => (ushort)((A << 8) | F);
        set { A = (byte)(value >> 8); F = (byte)value; }
    }

    public void LoadFrom(Z80 cpu, PagedMemory pages, IPagedPortHandler ports, long tStatesLimit, int maxInstructions)
    {
        var r = cpu.R;
        A = (byte)(r.AF >> 8);
        F = (byte)r.AF;
        B = (byte)(r.BC >> 8);
        C = (byte)r.BC;
        D = (byte)(r.DE >> 8);
        E = (byte)r.DE;
        H = (byte)(r.HL >> 8);
        L = (byte)r.HL;
        SP = r.SP;
        PC = r.PC;
        IX = r.IX;
        IY = r.IY;
        AFShadow = r.AFShadow;
        BCShadow = r.BCShadow;
        DEShadow = r.DEShadow;
        HLShadow = r.HLShadow;
        I = r.I;
        IM = r.IM;
        R = r.R;
        IFF1 = r.IFF1;
        IFF2 = r.IFF2;

        TStates = cpu.TStates;
        TStatesLimit = tStatesLimit;
        Halted = cpu.Halted;
        StopBurst = false;
        InstructionsRan = 0;
        MaxInstructions = maxInstructions;
        LastExitSlot = -1;

        Cpu = cpu;
        Pages = pages;
        Ports = ports;
    }

    public void SaveTo(Z80 cpu)
    {
        ref var r = ref cpu.R;
        // Dropped: bits 3 and 5 of F are not tracked per spec, but we keep the rest exact.
        r.AF = (ushort)((A << 8) | F);
        r.BC = (ushort)((B << 8) | C);
        r.DE = (ushort)((D << 8) | E);
        r.HL = (ushort)((H << 8) | L);
        r.SP = SP;
        r.PC = PC;
        r.IX = IX;
        r.IY = IY;
        r.AFShadow = AFShadow;
        r.BCShadow = BCShadow;
        r.DEShadow = DEShadow;
        r.HLShadow = HLShadow;
        r.I = I;
        r.IM = IM;
        r.R = R;
        r.IFF1 = IFF1;
        r.IFF2 = IFF2;

        cpu.TStates = TStates;
        cpu.Halted = Halted;
    }
}
