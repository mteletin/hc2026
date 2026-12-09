using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Hc2000.Z80.Turbo;

/// <summary>
/// Execution state carried across compiled eZ80 turbo blocks.
/// </summary>
public sealed class Ez80TurboContext
{
    public byte A, F, Q;
    public int Bc, De, Hl, Ix, Iy;
    public int Spl;
    public ushort Sps;
    public int Pc;

    public ushort AfShadow;
    public int BcShadow, DeShadow, HlShadow;
    public ushort I16;
    public byte R, IM, Mbase;
    public bool IFF1, IFF2, Adl, Madl;
    public bool Halted, Sleeping, StopBurst;
    public int EiDelay;

    public long TStates;
    public long TStatesLimit;
    public int InstructionsRan;
    public int MaxInstructions;

    public Z80 Cpu = null!;
    public Ez80State Ez80 = null!;
    public PagedMemory Pages = null!;
    public IPagedPortHandler Ports = null!;
    public Ez80TurboBlockCache Cache = null!;
    public Func<int, byte>? ReadMem24;
    public Action<int, byte>? WriteMem24;
    public byte[]? FastMem;
    public ulong[] CodePages = null!;
    public Ez80TurboBlock?[] Buckets = null!;

    public void LoadFrom(Z80 cpu, PagedMemory pages, IPagedPortHandler ports, Ez80TurboBlockCache cache, long tStatesLimit, int maxInstructions)
    {
        var ez = cpu.Ez80!;
        ref var r = ref cpu.R;
        A = (byte)(r.AF >> 8);
        F = (byte)r.AF;
        Q = r.Q;
        Bc = ez.Bc & 0xFFFFFF;
        De = ez.De & 0xFFFFFF;
        Hl = ez.Hl & 0xFFFFFF;
        Ix = ez.Ix & 0xFFFFFF;
        Iy = ez.Iy & 0xFFFFFF;
        Spl = ez.Spl & 0xFFFFFF;
        Sps = ez.Sps;
        Pc = ez.Pc & 0xFFFFFF;

        AfShadow = r.AFShadow;
        BcShadow = ez.BcAlt & 0xFFFFFF;
        DeShadow = ez.DeAlt & 0xFFFFFF;
        HlShadow = ez.HlAlt & 0xFFFFFF;
        I16 = ez.I16;
        R = r.R;
        IM = r.IM;
        Mbase = ez.Mbase;
        IFF1 = r.IFF1;
        IFF2 = r.IFF2;
        Adl = ez.Adl;
        Madl = ez.Madl;
        Halted = cpu.Halted;
        Sleeping = ez.Sleeping;
        StopBurst = false;
        EiDelay = cpu.EiDelayRaw;

        TStates = cpu.TStates;
        TStatesLimit = tStatesLimit;
        InstructionsRan = 0;
        MaxInstructions = maxInstructions;

        Cpu = cpu;
        Ez80 = ez;
        Pages = pages;
        Ports = ports;
        Cache = cache;
        ReadMem24 = ez.ReadMemory24;
        WriteMem24 = ez.WriteMemory24;
        FastMem = cpu.FastMemoryArray;
        CodePages = cache.codePages;
        Buckets = cache.buckets;
    }

    public void ReloadRegsFrom(Z80 cpu)
    {
        var ez = cpu.Ez80!;
        ref var r = ref cpu.R;
        A = (byte)(r.AF >> 8);
        F = (byte)r.AF;
        Q = r.Q;
        Bc = ez.Bc & 0xFFFFFF;
        De = ez.De & 0xFFFFFF;
        Hl = ez.Hl & 0xFFFFFF;
        Ix = ez.Ix & 0xFFFFFF;
        Iy = ez.Iy & 0xFFFFFF;
        Spl = ez.Spl & 0xFFFFFF;
        Sps = ez.Sps;
        Pc = ez.Pc & 0xFFFFFF;

        AfShadow = r.AFShadow;
        BcShadow = ez.BcAlt & 0xFFFFFF;
        DeShadow = ez.DeAlt & 0xFFFFFF;
        HlShadow = ez.HlAlt & 0xFFFFFF;
        I16 = ez.I16;
        R = r.R;
        IM = r.IM;
        Mbase = ez.Mbase;
        IFF1 = r.IFF1;
        IFF2 = r.IFF2;
        Adl = ez.Adl;
        Madl = ez.Madl;
        Halted = cpu.Halted;
        Sleeping = ez.Sleeping;
        EiDelay = cpu.EiDelayRaw;
        TStates = cpu.TStates;
    }

    public void SaveTo(Z80 cpu)
    {
        var ez = cpu.Ez80!;
        ref var r = ref cpu.R;
        r.AF = (ushort)((A << 8) | F);
        r.Q = Q;
        r.AFShadow = AfShadow;
        r.R = R;
        r.IM = IM;
        r.IFF1 = IFF1;
        r.IFF2 = IFF2;

        ez.Bc = Bc & 0xFFFFFF;
        ez.De = De & 0xFFFFFF;
        ez.Hl = Hl & 0xFFFFFF;
        ez.Ix = Ix & 0xFFFFFF;
        ez.Iy = Iy & 0xFFFFFF;
        ez.Spl = Spl & 0xFFFFFF;
        ez.Sps = Sps;
        ez.Pc = Pc & 0xFFFFFF;
        ez.BcAlt = BcShadow & 0xFFFFFF;
        ez.DeAlt = DeShadow & 0xFFFFFF;
        ez.HlAlt = HlShadow & 0xFFFFFF;
        ez.I16 = I16;
        ez.Mbase = Mbase;
        ez.Adl = Adl;
        ez.Madl = Madl;
        ez.Sleeping = Sleeping;
        ez.SyncToZ80(ref r);

        cpu.TStates = TStates;
        cpu.Halted = Halted;
        cpu.EiDelayRaw = EiDelay;
        cpu.LdAirPending = false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Expand16(ushort addr16) => (Mbase << 16) | addr16;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int FetchPc24() => Adl ? (Pc & 0xFFFFFF) : ((Mbase << 16) | (Pc & 0xFFFF));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte ReadByte(int addr24)
    {
        var a = addr24 & 0xFFFFFF;
        if (ReadMem24 is { } r24) return r24(a);
        if (a < 0x10000) return Pages.Read((ushort)a);
        if (FastMem is { } fm && a < fm.Length) return fm[a];
        return Cpu.ReadEz80BusByte(a);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteByte(int addr24, byte value)
    {
        var a = addr24 & 0xFFFFFF;
        if (WriteMem24 is { } w24)
        {
            w24(a, value);
            var page = a >> 8;
            if ((Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(CodePages), page >> 6) & (1UL << (page & 63))) != 0)
                Cache.InvalidatePageSlow(page);
            return;
        }
        if (a < 0x10000)
        {
            Pages.Write((ushort)a, value);
            return;
        }
        if (FastMem is { } fm && a < fm.Length)
        {
            fm[a] = value;
            var page = a >> 8;
            if ((Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(CodePages), page >> 6) & (1UL << (page & 63))) != 0)
                Cache.InvalidatePageSlow(page);
            return;
        }
        Cpu.WriteEz80BusByte(a, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadMulti(int addr, bool longWidth, bool longAddr)
    {
        if (ReadMem24 is null && !longAddr && Mbase == 0 && !longWidth)
            return Pages.ReadWord((ushort)addr);
        var a0 = longAddr ? (addr & 0xFFFFFF) : Expand16((ushort)addr);
        var a1 = longAddr ? ((a0 + 1) & 0xFFFFFF) : Expand16(unchecked((ushort)(addr + 1)));
        var b0 = ReadByte(a0);
        var b1 = ReadByte(a1);
        if (!longWidth) return b0 | (b1 << 8);
        var a2 = longAddr ? ((a0 + 2) & 0xFFFFFF) : Expand16(unchecked((ushort)(addr + 2)));
        var b2 = ReadByte(a2);
        return b0 | (b1 << 8) | (b2 << 16);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteMulti(int addr, int value, bool longWidth, bool longAddr)
    {
        if (WriteMem24 is null && !longAddr && Mbase == 0 && !longWidth)
        {
            Pages.WriteWord((ushort)addr, (ushort)value);
            return;
        }
        var a0 = longAddr ? (addr & 0xFFFFFF) : Expand16((ushort)addr);
        var a1 = longAddr ? ((a0 + 1) & 0xFFFFFF) : Expand16(unchecked((ushort)(addr + 1)));
        WriteByte(a0, (byte)value);
        WriteByte(a1, (byte)(value >> 8));
        if (longWidth)
        {
            var a2 = longAddr ? ((a0 + 2) & 0xFFFFFF) : Expand16(unchecked((ushort)(addr + 2)));
            WriteByte(a2, (byte)(value >> 16));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Push16(int value)
    {
        if (WriteMem24 is null && Mbase == 0)
        {
            Sps = unchecked((ushort)(Sps - 2));
            Pages.WriteWord(Sps, (ushort)value);
            return;
        }
        Sps = unchecked((ushort)(Sps - 1));
        WriteByte(Expand16(Sps), (byte)(value >> 8));
        Sps = unchecked((ushort)(Sps - 1));
        WriteByte(Expand16(Sps), (byte)value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Pop16()
    {
        if (ReadMem24 is null && Mbase == 0)
        {
            var v = Pages.ReadWord(Sps);
            Sps = unchecked((ushort)(Sps + 2));
            return v;
        }
        var b0 = ReadByte(Expand16(Sps));
        Sps = unchecked((ushort)(Sps + 1));
        var b1 = ReadByte(Expand16(Sps));
        Sps = unchecked((ushort)(Sps + 1));
        return b0 | (b1 << 8);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Push24(int value)
    {
        Spl = (Spl - 1) & 0xFFFFFF; WriteByte(Spl, (byte)(value >> 16));
        Spl = (Spl - 1) & 0xFFFFFF; WriteByte(Spl, (byte)(value >> 8));
        Spl = (Spl - 1) & 0xFFFFFF; WriteByte(Spl, (byte)value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Pop24()
    {
        var b0 = ReadByte(Spl); Spl = (Spl + 1) & 0xFFFFFF;
        var b1 = ReadByte(Spl); Spl = (Spl + 1) & 0xFFFFFF;
        var b2 = ReadByte(Spl); Spl = (Spl + 1) & 0xFFFFFF;
        return b0 | (b1 << 8) | (b2 << 16);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Push(int value, bool longSp)
    {
        if (longSp) Push24(value);
        else Push16(value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Pop(bool longSp) => longSp ? Pop24() : Pop16();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Ez80TurboBlock? LookupNextBlock()
    {
        var pc24 = FetchPc24();
        var cur = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Buckets), Ez80TurboBlockCache.BucketIndex(pc24, Adl));
        while (cur is not null)
        {
            if (cur.EntryPc24 == pc24 && cur.Adl == Adl)
                return Cache.IsBlockValid(cur) ? cur : null;
            cur = cur.NextInBucket;
        }
        return null;
    }
}
