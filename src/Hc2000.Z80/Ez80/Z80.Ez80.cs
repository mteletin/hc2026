using System.Runtime.CompilerServices;

namespace Hc2000.Z80;

public sealed partial class Z80
{
    private int StepEz80()
    {
        var s = ez80!;
        var start = TStates;

        if (AcceptEz80Interrupt(s))
            return checked((int)(TStates - start));

        if (s.Sleeping)
        {
            TStates += Ez80Timings.SleepCycle;
            if (eiDelay > 0) eiDelay--;
            return Ez80Timings.SleepCycle;
        }

        if (Halted)
        {
            TStates += Ez80Timings.HaltCycle;
            R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
            if (eiDelay > 0) eiDelay--;
            return Ez80Timings.HaltCycle;
        }

        lastLdAiOrR = false;
        var previousQ = R.Q;
        R.Q = 0;

        var cycles = ExecuteEz80Instruction(s, previousQ, frontierIo: false, frontierInVal: 0);
        if (eiDelay > 0) eiDelay--;
        TStates = start + cycles;
        s.SyncToZ80(ref R);
        return cycles;
    }

    private bool AcceptEz80Interrupt(Ez80State s)
    {
        if (nmiPending)
        {
            nmiPending = false;
            Halted = false;
            s.Sleeping = false;
            R.IFF2 = R.IFF1;
            R.IFF1 = false;
            R.Q = 0;
            lastLdAiOrR = false;
            R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
            PushEz80InterruptFrame(s);
            if (s.Madl) s.Adl = true;
            s.Pc = s.Adl ? 0x000066 : s.Expand16(0x0066);
            TStates += s.Adl ? 7 : 6;
            s.SyncToZ80(ref R);
            return true;
        }

        if (!R.IFF1 || eiDelay != 0 || !IntLine) return false;

        Halted = false;
        s.Sleeping = false;
        R.IFF1 = R.IFF2 = false;
        R.Q = 0;
        lastLdAiOrR = false;
        R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
        var vector = bus.IntVector();
        var cycles = DeliverEz80MaskableInterrupt(s, vector);
        TStates += cycles;
        s.SyncToZ80(ref R);
        return true;
    }

    private int DeliverEz80MaskableInterrupt(Ez80State s, byte vector)
    {
        if (R.IM == 0 && (vector & 0xC7) != 0xC7)
            throw new NotSupportedException("IM 0 supports RST bus instructions only.");

        PushEz80InterruptFrame(s);
        if (s.Madl) s.Adl = true;

        if (R.IM == 2)
        {
            if (s.Adl)
            {
                var tableAddr = ((s.I16 << 8) | vector) & 0xFFFFFF;
                var lo = ReadEz80Byte(tableAddr);
                var hi = ReadEz80Byte((tableAddr + 1) & 0xFFFFFF);
                var up = s.Madl ? ReadEz80Byte((tableAddr + 2) & 0xFFFFFF) : (byte)0;
                // Standard IM 2 in ADL with 2-byte vector table or 3-byte MADL trampoline:
                // Per UM0077, IM 2 reads a 16-bit address at {I[15:8], I[7:0], vec} unless user installs a 24-bit jump stub.
                // To support both Z80-compatible 16-bit vectors in Bank 0 and ADL handlers, combine MBASE when MADL=0.
                s.Pc = s.Madl
                    ? (lo | (hi << 8) | (up << 16))
                    : ((s.Mbase << 16) | lo | (hi << 8));
                return 9;
            }
            else
            {
                var tableAddr = s.Expand16((ushort)(((s.I16 & 0xFF) << 8) | vector));
                var lo = ReadEz80Byte(tableAddr);
                var hi = ReadEz80Byte(s.Expand16(unchecked((ushort)((tableAddr & 0xFFFF) + 1))));
                s.Pc = s.Expand16((ushort)(lo | (hi << 8)));
                return 8;
            }
        }

        if (R.IM == 1)
        {
            s.Pc = s.Adl ? 0x000038 : s.Expand16(0x0038);
            return s.Adl ? 7 : 6;
        }

        var rstTarget = (ushort)(vector & 0x38);
        s.Pc = s.Adl ? rstTarget : s.Expand16(rstTarget);
        return s.Adl ? 7 : 6;
    }

    private void PushEz80InterruptFrame(Ez80State s)
    {
        if (s.Madl)
        {
            if (s.Adl)
            {
                PushEz80(s, s.Pc, useLongSp: true);
                PushSplByte(s, 0x03);
            }
            else
            {
                PushEz80(s, s.Pc & 0xFFFF, useLongSp: false);
                PushSplByte(s, 0x02);
            }
        }
        else if (s.Adl)
        {
            PushEz80(s, s.Pc, useLongSp: true);
        }
        else
        {
            PushEz80(s, s.Pc & 0xFFFF, useLongSp: false);
        }
    }

    internal byte[]? FastMemoryArray => fastMemory;
    internal PagedMemory? AttachedPages => pagedMemory;
    internal void AttachPagesInternal(PagedMemory? pages) => pagedMemory = pages;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal byte ReadEz80BusByte(int addr24) => bus.Read((ushort)(addr24 & 0xFFFF));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void WriteEz80BusByte(int addr24, byte value)
    {
        bus.Write((ushort)(addr24 & 0xFFFF), value);
        turboEngine?.InvalidateEz80Page(addr24);
    }

    internal bool StepEz80ForTurbo(IPagedPortHandler ownPort)
    {
        var s = ez80!;
        if (TryPeekEz80Io(s, out var isRead, out var isWrite, out var port, out var writeVal, out var isHaltOrSleep))
        {
            if (isHaltOrSleep) return false;
            if (isRead || isWrite)
            {
                if (!ownPort.CanAccess(port, isWrite)) return false;
                byte inVal = 0;
                if (isRead) inVal = ownPort.Read(port);
                else ownPort.Write(port, writeVal);

                var start = TStates;
                lastLdAiOrR = false;
                var previousQ = R.Q;
                R.Q = 0;
                var cycles = ExecuteEz80Instruction(s, previousQ, frontierIo: true, frontierInVal: inVal);
                if (eiDelay > 0) eiDelay--;
                TStates = start + cycles;
                s.SyncToZ80(ref R);
                return true;
            }
        }
        StepEz80();
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte ReadEz80Byte(int addr24)
    {
        var a = addr24 & 0xFFFFFF;
        if (ez80!.ReadMemory24 is { } r24) return r24(a);
        if (pagedMemory is { } pages && a < 0x10000) return pages.Read((ushort)a);
        if (fastMemory is { } fm && a < fm.Length) return fm[a];
        return bus.Read((ushort)(a & 0xFFFF));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteEz80Byte(int addr24, byte value)
    {
        var a = addr24 & 0xFFFFFF;
        turboEngine?.InvalidateEz80Page(a);
        if (ez80!.WriteMemory24 is { } w24) { w24(a, value); return; }
        if (pagedMemory is { } pages && a < 0x10000) { pages.Write((ushort)a, value); return; }
        if (fastMemory is { } fm && a < fm.Length) { fm[a] = value; return; }
        bus.Write((ushort)(a & 0xFFFF), value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte FetchEz80Code(Ez80State s, bool m1 = false, bool instructionStart = false)
    {
        var addr = s.Adl ? (s.Pc & 0xFFFFFF) : s.Expand16((ushort)(s.Pc & 0xFFFF));
        byte val;
        if (m1 && !frontierActive && addr < 0x10000 && m1Bus is not null)
            val = m1Bus.FetchM1((ushort)addr, instructionStart, TStates);
        else
            val = ReadEz80Byte(addr);
        if (m1) R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
        s.Pc = s.Adl ? ((s.Pc + 1) & 0xFFFFFF) : s.Expand16(unchecked((ushort)((s.Pc & 0xFFFF) + 1)));
        return val;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int FetchEz80ImmAddress(Ez80State s, bool longImm)
    {
        var b0 = FetchEz80Code(s);
        var b1 = FetchEz80Code(s);
        if (!longImm) return b0 | (b1 << 8);
        var b2 = FetchEz80Code(s);
        return b0 | (b1 << 8) | (b2 << 16);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int ReadEz80Multi(Ez80State s, int addr, bool longWidth, bool longAddr)
    {
        var a0 = longAddr ? (addr & 0xFFFFFF) : s.Expand16((ushort)(addr & 0xFFFF));
        var a1 = longAddr ? ((a0 + 1) & 0xFFFFFF) : s.Expand16(unchecked((ushort)((addr & 0xFFFF) + 1)));
        var b0 = ReadEz80Byte(a0);
        var b1 = ReadEz80Byte(a1);
        if (!longWidth) return b0 | (b1 << 8);
        var a2 = longAddr ? ((a0 + 2) & 0xFFFFFF) : s.Expand16(unchecked((ushort)((addr & 0xFFFF) + 2)));
        var b2 = ReadEz80Byte(a2);
        return b0 | (b1 << 8) | (b2 << 16);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteEz80Multi(Ez80State s, int addr, int value, bool longWidth, bool longAddr)
    {
        var a0 = longAddr ? (addr & 0xFFFFFF) : s.Expand16((ushort)(addr & 0xFFFF));
        var a1 = longAddr ? ((a0 + 1) & 0xFFFFFF) : s.Expand16(unchecked((ushort)((addr & 0xFFFF) + 1)));
        WriteEz80Byte(a0, (byte)(value & 0xFF));
        WriteEz80Byte(a1, (byte)((value >> 8) & 0xFF));
        if (longWidth)
        {
            var a2 = longAddr ? ((a0 + 2) & 0xFFFFFF) : s.Expand16(unchecked((ushort)((addr & 0xFFFF) + 2)));
            WriteEz80Byte(a2, (byte)((value >> 16) & 0xFF));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PushEz80(Ez80State s, int value, bool useLongSp)
    {
        if (useLongSp)
        {
            s.Spl = (s.Spl - 1) & 0xFFFFFF; WriteEz80Byte(s.Spl, (byte)((value >> 16) & 0xFF));
            s.Spl = (s.Spl - 1) & 0xFFFFFF; WriteEz80Byte(s.Spl, (byte)((value >> 8) & 0xFF));
            s.Spl = (s.Spl - 1) & 0xFFFFFF; WriteEz80Byte(s.Spl, (byte)(value & 0xFF));
        }
        else
        {
            s.Sps = unchecked((ushort)(s.Sps - 1)); WriteEz80Byte(s.Expand16(s.Sps), (byte)((value >> 8) & 0xFF));
            s.Sps = unchecked((ushort)(s.Sps - 1)); WriteEz80Byte(s.Expand16(s.Sps), (byte)(value & 0xFF));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int PopEz80(Ez80State s, bool useLongSp)
    {
        if (useLongSp)
        {
            var b0 = ReadEz80Byte(s.Spl); s.Spl = (s.Spl + 1) & 0xFFFFFF;
            var b1 = ReadEz80Byte(s.Spl); s.Spl = (s.Spl + 1) & 0xFFFFFF;
            var b2 = ReadEz80Byte(s.Spl); s.Spl = (s.Spl + 1) & 0xFFFFFF;
            return b0 | (b1 << 8) | (b2 << 16);
        }
        else
        {
            var b0 = ReadEz80Byte(s.Expand16(s.Sps)); s.Sps = unchecked((ushort)(s.Sps + 1));
            var b1 = ReadEz80Byte(s.Expand16(s.Sps)); s.Sps = unchecked((ushort)(s.Sps + 1));
            return b0 | (b1 << 8);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PushSplByte(Ez80State s, byte value)
    {
        s.Spl = (s.Spl - 1) & 0xFFFFFF;
        WriteEz80Byte(s.Spl, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte PopSplByte(Ez80State s)
    {
        var v = ReadEz80Byte(s.Spl);
        s.Spl = (s.Spl + 1) & 0xFFFFFF;
        return v;
    }

    private int ExecuteEz80Instruction(Ez80State s, byte previousQ, bool frontierIo, byte frontierInVal, byte? firstByteOverride = null)
    {
        var startPc = s.Pc;
        var suffixPresent = false;
        var lMode = s.Adl;
        var ilMode = s.Adl;
        var extraCycles = 0;

        byte op;
        if (firstByteOverride is { } fb)
        {
            R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
            s.Pc = s.Adl ? ((s.Pc + 1) & 0xFFFFFF) : s.Expand16(unchecked((ushort)((s.Pc & 0xFFFF) + 1)));
            op = fb;
        }
        else
        {
            op = FetchEz80Code(s, m1: true, instructionStart: true);
        }

        // eZ80 mode override prefixes: 40=.SIS, 49=.LIS, 52=.SIL, 5B=.LIL
        while (op is 0x40 or 0x49 or 0x52 or 0x5B)
        {
            suffixPresent = true;
            lMode = op is 0x49 or 0x5B;
            ilMode = op is 0x52 or 0x5B;
            extraCycles += Ez80Timings.PrefixCycle;
            op = FetchEz80Code(s, m1: true);
        }

        // DD/FD index prefixes
        var indexMode = 0; // 0=none, 1=IX (DD), 2=IY (FD)
        while (op is 0xDD or 0xFD)
        {
            indexMode = op == 0xDD ? 1 : 2;
            extraCycles += Ez80Timings.PrefixCycle;
            op = FetchEz80Code(s, m1: true);
        }

        if (op == 0xCB)
        {
            if (indexMode == 0)
            {
                var cb = FetchEz80Code(s, m1: true);
                ExecuteEz80Cb(s, cb, indexMode: 0, ea: lMode ? s.Hl : s.Expand16((ushort)s.Hl), lMode);
                return extraCycles + Ez80Timings.Cb[cb];
            }
            else
            {
                var disp = (sbyte)FetchEz80Code(s);
                var idx = indexMode == 1 ? s.Ix : s.Iy;
                var ea = lMode ? ((idx + disp) & 0xFFFFFF) : s.Expand16(unchecked((ushort)((idx & 0xFFFF) + disp)));
                var cb = FetchEz80Code(s);
                ExecuteEz80Cb(s, cb, indexMode, ea, lMode);
                return extraCycles + Ez80Timings.Cb[cb] + 2;
            }
        }

        if (op == 0xED)
        {
            var ed = FetchEz80Code(s, m1: true);
            return extraCycles + ExecuteEz80Ed(s, ed, startPc, suffixPresent, lMode, ilMode, frontierIo, frontierInVal);
        }

        return extraCycles + ExecuteEz80Base(s, op, indexMode, previousQ, suffixPresent, lMode, ilMode, frontierIo, frontierInVal);
    }

    private int GetEz80Pair(Ez80State s, int p, int indexMode, bool spNotAf, bool lMode)
    {
        return p switch
        {
            0 => lMode ? (s.Bc & 0xFFFFFF) : (s.Bc & 0xFFFF),
            1 => lMode ? (s.De & 0xFFFFFF) : (s.De & 0xFFFF),
            2 => indexMode switch
            {
                1 => lMode ? (s.Ix & 0xFFFFFF) : (s.Ix & 0xFFFF),
                2 => lMode ? (s.Iy & 0xFFFFFF) : (s.Iy & 0xFFFF),
                _ => lMode ? (s.Hl & 0xFFFFFF) : (s.Hl & 0xFFFF),
            },
            _ => spNotAf ? (lMode ? (s.Spl & 0xFFFFFF) : s.Sps) : R.AF,
        };
    }

    private void SetEz80Pair(Ez80State s, int p, int value, int indexMode, bool spNotAf, bool lMode)
    {
        switch (p)
        {
            case 0: s.Bc = lMode ? (value & 0xFFFFFF) : Ez80State.SetLow16(s.Bc, (ushort)value); break;
            case 1: s.De = lMode ? (value & 0xFFFFFF) : Ez80State.SetLow16(s.De, (ushort)value); break;
            case 2:
                if (indexMode == 1) s.Ix = lMode ? (value & 0xFFFFFF) : Ez80State.SetLow16(s.Ix, (ushort)value);
                else if (indexMode == 2) s.Iy = lMode ? (value & 0xFFFFFF) : Ez80State.SetLow16(s.Iy, (ushort)value);
                else s.Hl = lMode ? (value & 0xFFFFFF) : Ez80State.SetLow16(s.Hl, (ushort)value);
                break;
            default:
                if (spNotAf)
                {
                    if (lMode) s.Spl = value & 0xFFFFFF;
                    else s.Sps = (ushort)value;
                }
                else
                {
                    R.AF = (ushort)value;
                }
                break;
        }
    }

    private byte ReadEz80Reg8(Ez80State s, int idx, int indexMode, bool allowIxHalves, int ea)
    {
        return idx switch
        {
            0 => (byte)((s.Bc >> 8) & 0xFF),
            1 => (byte)(s.Bc & 0xFF),
            2 => (byte)((s.De >> 8) & 0xFF),
            3 => (byte)(s.De & 0xFF),
            4 => allowIxHalves && indexMode == 1 ? (byte)((s.Ix >> 8) & 0xFF)
                : allowIxHalves && indexMode == 2 ? (byte)((s.Iy >> 8) & 0xFF)
                : (byte)((s.Hl >> 8) & 0xFF),
            5 => allowIxHalves && indexMode == 1 ? (byte)(s.Ix & 0xFF)
                : allowIxHalves && indexMode == 2 ? (byte)(s.Iy & 0xFF)
                : (byte)(s.Hl & 0xFF),
            6 => ReadEz80Byte(ea),
            _ => R.A,
        };
    }

    private void WriteEz80Reg8(Ez80State s, int idx, byte val, int indexMode, bool allowIxHalves, int ea)
    {
        switch (idx)
        {
            case 0: s.Bc = Ez80State.SetHighByte(s.Bc, val); break;
            case 1: s.Bc = Ez80State.SetLowByte(s.Bc, val); break;
            case 2: s.De = Ez80State.SetHighByte(s.De, val); break;
            case 3: s.De = Ez80State.SetLowByte(s.De, val); break;
            case 4:
                if (allowIxHalves && indexMode == 1) s.Ix = Ez80State.SetHighByte(s.Ix, val);
                else if (allowIxHalves && indexMode == 2) s.Iy = Ez80State.SetHighByte(s.Iy, val);
                else s.Hl = Ez80State.SetHighByte(s.Hl, val);
                break;
            case 5:
                if (allowIxHalves && indexMode == 1) s.Ix = Ez80State.SetLowByte(s.Ix, val);
                else if (allowIxHalves && indexMode == 2) s.Iy = Ez80State.SetLowByte(s.Iy, val);
                else s.Hl = Ez80State.SetLowByte(s.Hl, val);
                break;
            case 6: WriteEz80Byte(ea, val); break;
            default: R.A = val; break;
        }
    }

    private int ComputeEz80MemAddr(Ez80State s, int indexMode, bool lMode)
    {
        if (indexMode == 0)
            return lMode ? (s.Hl & 0xFFFFFF) : s.Expand16((ushort)(s.Hl & 0xFFFF));
        var disp = (sbyte)FetchEz80Code(s);
        var baseReg = indexMode == 1 ? s.Ix : s.Iy;
        return lMode
            ? ((baseReg + disp) & 0xFFFFFF)
            : s.Expand16(unchecked((ushort)((baseReg & 0xFFFF) + disp)));
    }

    private int ExecuteEz80Base(Ez80State s, byte op, int indexMode, byte previousQ, bool suffixPresent, bool lMode, bool ilMode, bool frontierIo, byte frontierInVal)
    {
        // eZ80 DD/FD multi-byte indexed loads & stores: LD rr,(IX/IY+d) and LD (IX/IY+d),rr
        if (indexMode != 0 && op is 0x07 or 0x17 or 0x27 or 0x37 or 0x31 or 0x0F or 0x1F or 0x2F or 0x3F or 0x3E)
        {
            var disp = (sbyte)FetchEz80Code(s);
            var baseReg = indexMode == 1 ? s.Ix : s.Iy;
            var ea = lMode
                ? ((baseReg + disp) & 0xFFFFFF)
                : s.Expand16(unchecked((ushort)((baseReg & 0xFFFF) + disp)));
            switch (op)
            {
                case 0x07: SetEz80Pair(s, 0, ReadEz80Multi(s, ea, lMode, lMode), 0, true, lMode); break;
                case 0x17: SetEz80Pair(s, 1, ReadEz80Multi(s, ea, lMode, lMode), 0, true, lMode); break;
                case 0x27: SetEz80Pair(s, 2, ReadEz80Multi(s, ea, lMode, lMode), 0, true, lMode); break;
                case 0x37:
                    if (indexMode == 1) s.Ix = lMode ? ReadEz80Multi(s, ea, true, true) : Ez80State.SetLow16(s.Ix, (ushort)ReadEz80Multi(s, ea, false, false));
                    else s.Iy = lMode ? ReadEz80Multi(s, ea, true, true) : Ez80State.SetLow16(s.Iy, (ushort)ReadEz80Multi(s, ea, false, false));
                    break;
                case 0x31:
                    if (indexMode == 1) s.Iy = lMode ? ReadEz80Multi(s, ea, true, true) : Ez80State.SetLow16(s.Iy, (ushort)ReadEz80Multi(s, ea, false, false));
                    else s.Ix = lMode ? ReadEz80Multi(s, ea, true, true) : Ez80State.SetLow16(s.Ix, (ushort)ReadEz80Multi(s, ea, false, false));
                    break;
                case 0x0F: WriteEz80Multi(s, ea, s.Bc, lMode, lMode); break;
                case 0x1F: WriteEz80Multi(s, ea, s.De, lMode, lMode); break;
                case 0x2F: WriteEz80Multi(s, ea, s.Hl, lMode, lMode); break;
                case 0x3F: WriteEz80Multi(s, ea, indexMode == 1 ? s.Ix : s.Iy, lMode, lMode); break;
                case 0x3E: WriteEz80Multi(s, ea, indexMode == 1 ? s.Iy : s.Ix, lMode, lMode); break;
            }
            return lMode ? 6 : 5;
        }

        var x = op >> 6;
        var y = (op >> 3) & 7;
        var z = op & 7;
        var p = y >> 1;
        var q = y & 1;

        if (x == 1)
        {
            if (op == 0x76)
            {
                Halted = true;
                return Ez80Timings.HaltCycle;
            }
            var touchesMem = y == 6 || z == 6;
            var ea = touchesMem ? ComputeEz80MemAddr(s, indexMode, lMode) : 0;
            var allowHalves = !touchesMem;
            var val = ReadEz80Reg8(s, z, indexMode, allowHalves, ea);
            WriteEz80Reg8(s, y, val, indexMode, allowHalves, ea);
            return Ez80Timings.Base[op] + (touchesMem && indexMode != 0 ? 1 : 0);
        }

        if (x == 2)
        {
            var ea = z == 6 ? ComputeEz80MemAddr(s, indexMode, lMode) : 0;
            var val = ReadEz80Reg8(s, z, indexMode, allowIxHalves: z != 6, ea);
            Alu(y, val);
            return Ez80Timings.Base[op] + (z == 6 && indexMode != 0 ? 1 : 0);
        }

        if (x == 0)
        {
            switch (z)
            {
                case 0:
                    switch (y)
                    {
                        case 0: return 1; // NOP
                        case 1: (R.AF, R.AFShadow) = (R.AFShadow, R.AF); return 1; // EX AF,AF'
                        case 2: // DJNZ e
                        {
                            var e = (sbyte)FetchEz80Code(s);
                            var b = unchecked((byte)(((s.Bc >> 8) & 0xFF) - 1));
                            s.Bc = Ez80State.SetHighByte(s.Bc, b);
                            if (b != 0)
                            {
                                s.Pc = s.Adl
                                    ? ((s.Pc + e) & 0xFFFFFF)
                                    : s.Expand16(unchecked((ushort)((s.Pc & 0xFFFF) + e)));
                                return 4;
                            }
                            return 3;
                        }
                        case 3: // JR e
                        {
                            var e = (sbyte)FetchEz80Code(s);
                            s.Pc = s.Adl
                                ? ((s.Pc + e) & 0xFFFFFF)
                                : s.Expand16(unchecked((ushort)((s.Pc & 0xFFFF) + e)));
                            return 3;
                        }
                        default: // JR cc,e
                        {
                            var e = (sbyte)FetchEz80Code(s);
                            if (Condition(y - 4))
                            {
                                s.Pc = s.Adl
                                    ? ((s.Pc + e) & 0xFFFFFF)
                                    : s.Expand16(unchecked((ushort)((s.Pc & 0xFFFF) + e)));
                                return 3;
                            }
                            return 2;
                        }
                    }

                case 1:
                    if (q == 0) // LD rr,Mmn
                    {
                        var imm = FetchEz80ImmAddress(s, ilMode);
                        SetEz80Pair(s, p, imm, indexMode, spNotAf: true, lMode);
                        return ilMode ? 4 : 3;
                    }
                    else // ADD HL/IX/IY, rr
                    {
                        var left = GetEz80Pair(s, 2, indexMode, spNotAf: true, lMode);
                        var right = GetEz80Pair(s, p, indexMode, spNotAf: true, lMode);
                        var result = AddEz80Pair(left, right, lMode);
                        SetEz80Pair(s, 2, result, indexMode, spNotAf: true, lMode);
                        return 1;
                    }

                case 2:
                    switch (p)
                    {
                        case 0: // LD (BC),A / LD A,(BC)
                        {
                            var ea = lMode ? (s.Bc & 0xFFFFFF) : s.Expand16((ushort)s.Bc);
                            if (q == 0) WriteEz80Byte(ea, R.A); else R.A = ReadEz80Byte(ea);
                            return 2;
                        }
                        case 1: // LD (DE),A / LD A,(DE)
                        {
                            var ea = lMode ? (s.De & 0xFFFFFF) : s.Expand16((ushort)s.De);
                            if (q == 0) WriteEz80Byte(ea, R.A); else R.A = ReadEz80Byte(ea);
                            return 2;
                        }
                        case 2: // LD (Mmn),HL/IX/IY / LD HL/IX/IY,(Mmn)
                        {
                            var addr = FetchEz80ImmAddress(s, ilMode);
                            if (q == 0)
                                WriteEz80Multi(s, addr, GetEz80Pair(s, 2, indexMode, true, lMode), lMode, ilMode);
                            else
                                SetEz80Pair(s, 2, ReadEz80Multi(s, addr, lMode, ilMode), indexMode, true, lMode);
                            return 5 + (ilMode ? 1 : 0) + (lMode ? 1 : 0);
                        }
                        default: // LD (Mmn),A / LD A,(Mmn)
                        {
                            var addr = FetchEz80ImmAddress(s, ilMode);
                            var ea = ilMode ? (addr & 0xFFFFFF) : s.Expand16((ushort)addr);
                            if (q == 0) WriteEz80Byte(ea, R.A); else R.A = ReadEz80Byte(ea);
                            return ilMode ? 5 : 4;
                        }
                    }

                case 3: // INC/DEC rr
                {
                    var val = GetEz80Pair(s, p, indexMode, spNotAf: true, lMode);
                    val = q == 0 ? val + 1 : val - 1;
                    SetEz80Pair(s, p, val, indexMode, spNotAf: true, lMode);
                    return 1;
                }

                case 4: // INC r/(HL)/(IX+d)
                {
                    var ea = y == 6 ? ComputeEz80MemAddr(s, indexMode, lMode) : 0;
                    var v = IncDec(ReadEz80Reg8(s, y, indexMode, allowIxHalves: y != 6, ea), decrement: false);
                    WriteEz80Reg8(s, y, v, indexMode, allowIxHalves: y != 6, ea);
                    return y == 6 ? (indexMode != 0 ? 4 : 3) : 1;
                }

                case 5: // DEC r/(HL)/(IX+d)
                {
                    var ea = y == 6 ? ComputeEz80MemAddr(s, indexMode, lMode) : 0;
                    var v = IncDec(ReadEz80Reg8(s, y, indexMode, allowIxHalves: y != 6, ea), decrement: true);
                    WriteEz80Reg8(s, y, v, indexMode, allowIxHalves: y != 6, ea);
                    return y == 6 ? (indexMode != 0 ? 4 : 3) : 1;
                }

                case 6: // LD r/(HL)/(IX+d), n
                {
                    var ea = y == 6 ? ComputeEz80MemAddr(s, indexMode, lMode) : 0;
                    var n = FetchEz80Code(s);
                    WriteEz80Reg8(s, y, n, indexMode, allowIxHalves: y != 6, ea);
                    return y == 6 ? (indexMode != 0 ? 4 : 3) : 2;
                }

                default: // RLCA, RRCA, RLA, RRA, DAA, CPL, SCF, CCF
                    ExecuteAccumulatorMisc(y, previousQ);
                    return 1;
            }
        }

        // x == 3
        switch (z)
        {
            case 0: // RET cc
                if (!Condition(y)) return 2;
                return ExecuteEz80Ret(s, suffixPresent, lMode, isRetiOrRetn: false);

            case 1:
                if (q == 0) // POP rr
                {
                    var val = PopEz80(s, lMode);
                    SetEz80Pair(s, p, val, indexMode, spNotAf: false, lMode);
                    return lMode ? 4 : 3;
                }
                switch (p)
                {
                    case 0: // RET
                        return ExecuteEz80Ret(s, suffixPresent, lMode, isRetiOrRetn: false);
                    case 1: // EXX
                        (s.Bc, s.BcAlt) = (s.BcAlt, s.Bc);
                        (s.De, s.DeAlt) = (s.DeAlt, s.De);
                        (s.Hl, s.HlAlt) = (s.HlAlt, s.Hl);
                        return 1;
                    case 2: // JP (HL/IX/IY)
                    {
                        var target = GetEz80Pair(s, 2, indexMode, true, lMode);
                        if (suffixPresent) s.Adl = ilMode;
                        s.Pc = s.Adl ? (target & 0xFFFFFF) : s.Expand16((ushort)target);
                        return 3;
                    }
                    default: // LD SP, HL/IX/IY
                    {
                        var val = GetEz80Pair(s, 2, indexMode, true, lMode);
                        SetEz80Pair(s, 3, val, indexMode, spNotAf: true, lMode);
                        return 1;
                    }
                }

            case 2: // JP cc, Mmn
            {
                var target = FetchEz80ImmAddress(s, ilMode);
                if (Condition(y))
                {
                    if (suffixPresent) s.Adl = ilMode;
                    s.Pc = s.Adl ? (target & 0xFFFFFF) : s.Expand16((ushort)target);
                }
                return ilMode ? 5 : 4;
            }

            case 3:
                switch (y)
                {
                    case 0: // JP Mmn
                    {
                        var target = FetchEz80ImmAddress(s, ilMode);
                        if (suffixPresent) s.Adl = ilMode;
                        s.Pc = s.Adl ? (target & 0xFFFFFF) : s.Expand16((ushort)target);
                        return ilMode ? 5 : 4;
                    }
                    case 2: // OUT (n), A
                    {
                        var n = FetchEz80Code(s);
                        var port = (ushort)((R.A << 8) | n);
                        if (!frontierIo) bus.Out(port, R.A);
                        return 3;
                    }
                    case 3: // IN A, (n)
                    {
                        var n = FetchEz80Code(s);
                        var port = (ushort)((R.A << 8) | n);
                        R.A = frontierIo ? frontierInVal : bus.In(port);
                        return 3;
                    }
                    case 4: // EX (SP), HL/IX/IY
                    {
                        var spAddr = lMode ? s.Spl : s.Expand16(s.Sps);
                        var memVal = ReadEz80Multi(s, spAddr, lMode, lMode);
                        var regVal = GetEz80Pair(s, 2, indexMode, true, lMode);
                        WriteEz80Multi(s, spAddr, regVal, lMode, lMode);
                        SetEz80Pair(s, 2, memVal, indexMode, true, lMode);
                        return lMode ? 7 : 5;
                    }
                    case 5: // EX DE, HL
                    {
                        if (lMode)
                        {
                            (s.De, s.Hl) = (s.Hl, s.De);
                        }
                        else
                        {
                            var d16 = (ushort)(s.De & 0xFFFF);
                            var h16 = (ushort)(s.Hl & 0xFFFF);
                            s.De = Ez80State.SetLow16(s.De, h16);
                            s.Hl = Ez80State.SetLow16(s.Hl, d16);
                        }
                        return 1;
                    }
                    case 6: // DI
                        R.IFF1 = R.IFF2 = false;
                        return 1;
                    default: // EI
                        R.IFF1 = R.IFF2 = true;
                        eiDelay = 2;
                        return 1;
                }

            case 4: // CALL cc, Mmn
            {
                var target = FetchEz80ImmAddress(s, ilMode);
                if (!Condition(y)) return ilMode ? 5 : 4;
                return ExecuteEz80Call(s, target, suffixPresent, lMode, ilMode);
            }

            case 5:
                if (q == 0) // PUSH rr
                {
                    var val = GetEz80Pair(s, p, indexMode, spNotAf: false, lMode);
                    PushEz80(s, val, lMode);
                    return lMode ? 4 : 3;
                }
                else // CALL Mmn
                {
                    var target = FetchEz80ImmAddress(s, ilMode);
                    return ExecuteEz80Call(s, target, suffixPresent, lMode, ilMode);
                }

            case 6: // ALU A, n
                Alu(y, FetchEz80Code(s));
                return 2;

            default: // RST p
            {
                var vec = y << 3;
                return ExecuteEz80Call(s, vec, suffixPresent, lMode, ilMode, isRst: true);
            }
        }
    }

    private int ExecuteEz80Call(Ez80State s, int target, bool suffixPresent, bool lMode, bool ilMode, bool isRst = false)
    {
        if (!suffixPresent)
        {
            if (s.Adl)
            {
                PushEz80(s, s.Pc, useLongSp: true);
                s.Pc = target & 0xFFFFFF;
                return isRst ? 6 : 7;
            }
            else
            {
                PushEz80(s, s.Pc & 0xFFFF, useLongSp: false);
                s.Pc = s.Expand16((ushort)target);
                return isRst ? 5 : 6;
            }
        }

        // Prefixed CALL/RST (.SIS / .LIS / .SIL / .LIL) per Zilog UM0077
        var callerAdl = s.Adl;
        var targetAdl = ilMode;
        if (!callerAdl && !targetAdl && !lMode)
        {
            // CALL.SIS from Z80 mode: same-mode short call (no mode byte pushed)
            PushEz80(s, s.Pc & 0xFFFF, useLongSp: false);
            s.Adl = false;
            s.Pc = s.Expand16((ushort)target);
            return isRst ? 5 : 6;
        }

        // Mixed-mode or long-frame call: push caller PC on caller stack + mode byte onto SPL
        if (callerAdl)
        {
            PushEz80(s, s.Pc, useLongSp: true);
            PushSplByte(s, 0x03);
        }
        else
        {
            PushEz80(s, s.Pc & 0xFFFF, useLongSp: false);
            PushSplByte(s, 0x02);
        }

        s.Adl = targetAdl;
        s.Pc = targetAdl ? (target & 0xFFFFFF) : s.Expand16((ushort)target);
        return isRst ? 7 : 8;
    }

    private int ExecuteEz80Ret(Ez80State s, bool suffixPresent, bool lMode, bool isRetiOrRetn)
    {
        if (!suffixPresent)
        {
            if (s.Adl)
            {
                s.Pc = PopEz80(s, useLongSp: true);
                return isRetiOrRetn ? 6 : 5;
            }
            else
            {
                s.Pc = s.Expand16((ushort)PopEz80(s, useLongSp: false));
                return isRetiOrRetn ? 5 : 4;
            }
        }

        if (lMode)
        {
            // RET.L / RETI.L / RETN.L (.LIS or .LIL): pop mixed-mode byte from SPL
            var modeByte = PopSplByte(s);
            if ((modeByte & 1) != 0)
            {
                s.Pc = PopEz80(s, useLongSp: true);
                s.Adl = true;
                return 7;
            }
            else
            {
                s.Pc = s.Expand16((ushort)PopEz80(s, useLongSp: false));
                s.Adl = false;
                return 6;
            }
        }
        else
        {
            // RET.S / RETI.S (.SIS or .SIL): pop 16-bit PC from SPS and enter Z80 mode
            s.Pc = s.Expand16((ushort)PopEz80(s, useLongSp: false));
            s.Adl = false;
            return 5;
        }
    }

    private void ExecuteEz80Cb(Ez80State s, byte cb, int indexMode, int ea, bool lMode)
    {
        var x = cb >> 6;
        var y = (cb >> 3) & 7;
        var z = cb & 7;
        var value = indexMode != 0 ? ReadEz80Byte(ea) : ReadEz80Reg8(s, z, 0, false, ea);
        if (x == 0)
        {
            value = Rotate(y, value);
            if (indexMode != 0)
            {
                WriteEz80Byte(ea, value);
                if (z != 6) WriteEz80Reg8(s, z, value, 0, false, ea);
            }
            else
            {
                WriteEz80Reg8(s, z, value, 0, false, ea);
            }
        }
        else if (x == 1)
        {
            var isMem = indexMode != 0 || z == 6;
            var masked = value & (1 << y);
            var xy = isMem ? (byte)(ea >> 8) : value;
            Flags((R.F & Carry) | Half | (masked == 0 ? (Zero | Parity) : (masked & Sign)) | (xy & (X | Y)));
        }
        else
        {
            value = x == 2 ? (byte)(value & ~(1 << y)) : (byte)(value | (1 << y));
            if (indexMode != 0)
            {
                WriteEz80Byte(ea, value);
                if (z != 6) WriteEz80Reg8(s, z, value, 0, false, ea);
            }
            else
            {
                WriteEz80Reg8(s, z, value, 0, false, ea);
            }
        }
    }

    private int ExecuteEz80Ed(Ez80State s, byte ed, int startPc, bool suffixPresent, bool lMode, bool ilMode, bool frontierIo, byte frontierInVal)
    {
        // LEA rr, IX+d / IY+d (flags untouched)
        switch (ed)
        {
            case 0x02: case 0x12: case 0x22: case 0x32: case 0x54:
            {
                var d = (sbyte)FetchEz80Code(s);
                var ea = lMode ? ((s.Ix + d) & 0xFFFFFF) : ((s.Ix + d) & 0xFFFF);
                if (ed == 0x02) SetEz80Pair(s, 0, ea, 0, true, lMode);
                else if (ed == 0x12) SetEz80Pair(s, 1, ea, 0, true, lMode);
                else if (ed == 0x22) SetEz80Pair(s, 2, ea, 0, true, lMode);
                else if (ed == 0x32) SetEz80Pair(s, 2, ea, 1, true, lMode);
                else SetEz80Pair(s, 2, ea, 2, true, lMode);
                return 3;
            }
            case 0x03: case 0x13: case 0x23: case 0x33: case 0x55:
            {
                var d = (sbyte)FetchEz80Code(s);
                var ea = lMode ? ((s.Iy + d) & 0xFFFFFF) : ((s.Iy + d) & 0xFFFF);
                if (ed == 0x03) SetEz80Pair(s, 0, ea, 0, true, lMode);
                else if (ed == 0x13) SetEz80Pair(s, 1, ea, 0, true, lMode);
                else if (ed == 0x23) SetEz80Pair(s, 2, ea, 0, true, lMode);
                else if (ed == 0x33) SetEz80Pair(s, 2, ea, 2, true, lMode);
                else SetEz80Pair(s, 2, ea, 1, true, lMode);
                return 3;
            }
            case 0x65: // PEA IX+d
            {
                var d = (sbyte)FetchEz80Code(s);
                var ea = lMode ? ((s.Ix + d) & 0xFFFFFF) : ((s.Ix + d) & 0xFFFF);
                PushEz80(s, ea, lMode);
                return lMode ? 6 : 5;
            }
            case 0x66: // PEA IY+d
            {
                var d = (sbyte)FetchEz80Code(s);
                var ea = lMode ? ((s.Iy + d) & 0xFFFFFF) : ((s.Iy + d) & 0xFFFF);
                PushEz80(s, ea, lMode);
                return lMode ? 6 : 5;
            }

            // Multi-byte indirect loads/stores via (HL)
            case 0x07: case 0x17: case 0x27: case 0x37: case 0x31:
            {
                var ea = lMode ? (s.Hl & 0xFFFFFF) : s.Expand16((ushort)s.Hl);
                var val = ReadEz80Multi(s, ea, lMode, lMode);
                if (ed == 0x07) SetEz80Pair(s, 0, val, 0, true, lMode);
                else if (ed == 0x17) SetEz80Pair(s, 1, val, 0, true, lMode);
                else if (ed == 0x27) SetEz80Pair(s, 2, val, 0, true, lMode);
                else if (ed == 0x37) SetEz80Pair(s, 2, val, 1, true, lMode);
                else SetEz80Pair(s, 2, val, 2, true, lMode);
                return lMode ? 5 : 4;
            }
            case 0x0F: case 0x1F: case 0x2F: case 0x3F: case 0x3E:
            {
                var ea = lMode ? (s.Hl & 0xFFFFFF) : s.Expand16((ushort)s.Hl);
                var val = ed switch
                {
                    0x0F => s.Bc,
                    0x1F => s.De,
                    0x2F => s.Hl,
                    0x3F => s.Ix,
                    _ => s.Iy,
                };
                WriteEz80Multi(s, ea, val, lMode, lMode);
                return lMode ? 5 : 4;
            }

            // Mode & MBASE control + 16-bit I register
            case 0x6D: // LD MB, A (only in ADL mode; NOP in Z80 mode per UM0077!)
                if (s.Adl) s.Mbase = R.A;
                return 2;
            case 0x6E: // LD A, MB
                R.A = s.Mbase;
                return 2;
            case 0x7D: // STMIX
                s.Madl = true;
                return 2;
            case 0x7E: // RSMIX
                s.Madl = false;
                return 2;
            case 0xC7: // LD I, HL
                s.I16 = (ushort)(s.Hl & 0xFFFF);
                return 2;
            case 0xD7: // LD HL, I
                s.Hl = lMode ? s.I16 : Ez80State.SetLow16(s.Hl, s.I16);
                return 2;
            case 0x76: // SLP
                s.Sleeping = true;
                return 2;

            // MLT rr (6 cycles; zeroes upper byte [23:16] per UM0077; flags untouched)
            case 0x4C: s.Bc = ((s.Bc >> 8) & 0xFF) * (s.Bc & 0xFF); return 6;
            case 0x5C: s.De = ((s.De >> 8) & 0xFF) * (s.De & 0xFF); return 6;
            case 0x6C: s.Hl = ((s.Hl >> 8) & 0xFF) * (s.Hl & 0xFF); return 6;
            case 0x7C:
                if (lMode) s.Spl = ((s.Spl >> 8) & 0xFF) * (s.Spl & 0xFF);
                else s.Sps = (ushort)(((s.Sps >> 8) & 0xFF) * (s.Sps & 0xFF));
                return 6;

            // TST r / (HL) / n / TSTIO n
            case 0x04: case 0x0C: case 0x14: case 0x1C: case 0x24: case 0x2C: case 0x34: case 0x3C:
            {
                var reg = (ed >> 3) & 7;
                var ea = reg == 6 ? (lMode ? s.Hl : s.Expand16((ushort)s.Hl)) : 0;
                var v = ReadEz80Reg8(s, reg, 0, false, ea);
                Flags(Sz53P(R.A & v) | Half);
                return reg == 6 ? 3 : 2;
            }
            case 0x64:
            {
                var n = FetchEz80Code(s);
                Flags(Sz53P(R.A & n) | Half);
                return 3;
            }
            case 0x74: // TSTIO n
            {
                var n = FetchEz80Code(s);
                var portVal = frontierIo ? frontierInVal : bus.In((ushort)(s.Bc & 0xFF));
                Flags(Sz53P(portVal & n) | Half);
                return 4;
            }

            // IN0 r,(n) and OUT0 (n),r
            case 0x00: case 0x08: case 0x10: case 0x18: case 0x20: case 0x28: case 0x30: case 0x38:
            {
                var n = FetchEz80Code(s);
                var val = frontierIo ? frontierInVal : bus.In(n);
                var reg = (ed >> 3) & 7;
                if (reg != 6) WriteEz80Reg8(s, reg, val, 0, false, 0);
                Flags(Sz53P(val) | (R.F & Carry));
                return 4;
            }
            case 0x01: case 0x09: case 0x11: case 0x19: case 0x21: case 0x29: case 0x39:
            {
                var n = FetchEz80Code(s);
                var reg = (ed >> 3) & 7;
                var val = ReadEz80Reg8(s, reg, 0, false, 0);
                if (!frontierIo) bus.Out(n, val);
                return 4;
            }

            // Z180/eZ80 OTIM/OTDM/OTIMR/OTDMR
            case 0x83: case 0x8B: case 0x93: case 0x9B:
            {
                var inc = (ed & 0x08) == 0;
                var rep = (ed & 0x10) != 0;
                var ea = lMode ? s.Hl : s.Expand16((ushort)s.Hl);
                var val = ReadEz80Byte(ea);
                var port = (ushort)(s.Bc & 0xFF);
                if (!frontierIo) bus.Out(port, val);
                s.Hl = lMode ? ((s.Hl + (inc ? 1 : -1)) & 0xFFFFFF) : Ez80State.SetLow16(s.Hl, unchecked((ushort)(s.Hl + (inc ? 1 : -1))));
                var c = unchecked((byte)((s.Bc & 0xFF) + (inc ? 1 : -1)));
                var b = unchecked((byte)(((s.Bc >> 8) & 0xFF) - 1));
                s.Bc = (s.Bc & 0xFF0000) | (b << 8) | c;
                Flags(Sz53(b) | Subtract | (b == 0 ? Zero : 0));
                if (rep && b != 0) { s.Pc = startPc; return 6; }
                return 5;
            }

            // eZ80 INI2 / IND2 / INI2R / IND2R / OUTI2 / OUTD2 / OUTI2R / OUTD2R
            case 0x84: case 0x8C: case 0x94: case 0x9C:
            case 0xA4: case 0xAC: case 0xB4: case 0xBC:
            {
                var isOut = (ed & 0x20) != 0;
                var inc = (ed & 0x08) == 0;
                var rep = (ed & 0x10) != 0;
                var ea = lMode ? s.Hl : s.Expand16((ushort)s.Hl);
                var port = (ushort)(s.Bc & 0xFFFF);
                if (isOut)
                {
                    var val = ReadEz80Byte(ea);
                    if (!frontierIo) bus.Out(port, val);
                }
                else
                {
                    var val = frontierIo ? frontierInVal : bus.In(port);
                    WriteEz80Byte(ea, val);
                }
                s.Hl = lMode ? ((s.Hl + (inc ? 1 : -1)) & 0xFFFFFF) : Ez80State.SetLow16(s.Hl, unchecked((ushort)(s.Hl + (inc ? 1 : -1))));
                var c = unchecked((byte)((s.Bc & 0xFF) + (inc ? 1 : -1)));
                var b = unchecked((byte)(((s.Bc >> 8) & 0xFF) - 1));
                s.Bc = (s.Bc & 0xFF0000) | (b << 8) | c;
                Flags(Sz53(b) | Subtract | (b == 0 ? Zero : 0));
                if (rep && b != 0) { s.Pc = startPc; return 6; }
                return 5;
            }

            // eZ80 INIRX / INDRX / OTIRX / OTDRX (DE=stationary port, BC=counter, HL=memory)
            case 0xC2: case 0xCA: case 0xC3: case 0xCB:
            {
                var isOut = (ed & 0x01) != 0;
                var inc = (ed & 0x08) == 0;
                var ea = lMode ? s.Hl : s.Expand16((ushort)s.Hl);
                var port = (ushort)(s.De & 0xFFFF);
                if (isOut)
                {
                    var val = ReadEz80Byte(ea);
                    if (!frontierIo) bus.Out(port, val);
                }
                else
                {
                    var val = frontierIo ? frontierInVal : bus.In(port);
                    WriteEz80Byte(ea, val);
                }
                s.Hl = lMode ? ((s.Hl + (inc ? 1 : -1)) & 0xFFFFFF) : Ez80State.SetLow16(s.Hl, unchecked((ushort)(s.Hl + (inc ? 1 : -1))));
                s.Bc = lMode ? ((s.Bc - 1) & 0xFFFFFF) : Ez80State.SetLow16(s.Bc, unchecked((ushort)(s.Bc - 1)));
                var remaining = lMode ? (s.Bc & 0xFFFFFF) : (s.Bc & 0xFFFF);
                Flags((R.F & Carry) | Subtract | (remaining == 0 ? Zero : 0));
                if (remaining != 0) { s.Pc = startPc; return 6; }
                return 5;
            }
        }

        // Standard Z80 ED instructions (40..7F, A0..BF) adapted to 16/24-bit eZ80 mode
        var x = ed >> 6;
        var y = (ed >> 3) & 7;
        var z = ed & 7;
        var p = y >> 1;
        var q = y & 1;

        if (x == 1)
        {
            switch (z)
            {
                case 0: // IN r,(C)
                {
                    var val = frontierIo ? frontierInVal : bus.In((ushort)(s.Bc & 0xFFFF));
                    if (y != 6) WriteEz80Reg8(s, y, val, 0, false, 0);
                    Flags(Sz53P(val) | (R.F & Carry));
                    return 4;
                }
                case 1: // OUT (C),r
                {
                    var val = y == 6 ? (byte)0 : ReadEz80Reg8(s, y, 0, false, 0);
                    if (!frontierIo) bus.Out((ushort)(s.Bc & 0xFFFF), val);
                    return 4;
                }
                case 2: // SBC/ADC HL, rr
                {
                    var right = GetEz80Pair(s, p, 0, spNotAf: true, lMode);
                    var res = q == 0 ? SbcEz80Hl(s.Hl, right, lMode) : AdcEz80Hl(s.Hl, right, lMode);
                    SetEz80Pair(s, 2, res, 0, spNotAf: true, lMode);
                    return 2;
                }
                case 3: // LD (Mmn), rr / LD rr, (Mmn)
                {
                    var addr = FetchEz80ImmAddress(s, ilMode);
                    if (q == 0)
                        WriteEz80Multi(s, addr, GetEz80Pair(s, p, 0, spNotAf: true, lMode), lMode, ilMode);
                    else
                        SetEz80Pair(s, p, ReadEz80Multi(s, addr, lMode, ilMode), 0, spNotAf: true, lMode);
                    return 5 + (ilMode ? 1 : 0) + (lMode ? 1 : 0);
                }
                case 4: // NEG
                {
                    var old = R.A;
                    R.A = 0;
                    Alu(2, old);
                    return 2;
                }
                case 5: // RETN / RETI
                    if (y == 0) R.IFF1 = R.IFF2;
                    return ExecuteEz80Ret(s, suffixPresent, lMode, isRetiOrRetn: true);
                case 6: // IM 0/1/2
                    R.IM = y switch { 2 or 6 => 1, 3 or 7 => 2, _ => 0 };
                    return 2;
                default: // LD I,A / LD R,A / LD A,I / LD A,R / RRD / RLD
                    switch (y)
                    {
                        case 0: s.I16 = R.A; return 2;
                        case 1: R.R = R.A; return 2;
                        case 2:
                            R.A = (byte)(s.I16 & 0xFF);
                            Flags(Sz53(R.A) | (R.F & Carry) | (R.IFF2 ? Parity : 0));
                            return 2;
                        case 3:
                            R.A = R.R;
                            Flags(Sz53(R.A) | (R.F & Carry) | (R.IFF2 ? Parity : 0));
                            return 2;
                        case 4: // RRD
                        {
                            var ea = lMode ? s.Hl : s.Expand16((ushort)s.Hl);
                            var m = ReadEz80Byte(ea);
                            var a = R.A;
                            WriteEz80Byte(ea, (byte)((a << 4) | (m >> 4)));
                            R.A = (byte)((a & 0xF0) | (m & 0x0F));
                            Flags(Sz53P(R.A) | (R.F & Carry));
                            return 5;
                        }
                        case 5: // RLD
                        {
                            var ea = lMode ? s.Hl : s.Expand16((ushort)s.Hl);
                            var m = ReadEz80Byte(ea);
                            var a = R.A;
                            WriteEz80Byte(ea, (byte)((m << 4) | (a & 0x0F)));
                            R.A = (byte)((a & 0xF0) | (m >> 4));
                            Flags(Sz53P(R.A) | (R.F & Carry));
                            return 5;
                        }
                        default:
                            return 2;
                    }
            }
        }

        if (x == 2 && z <= 3 && y >= 4)
        {
            var inc = (y & 1) == 0;
            var rep = y >= 6;
            var step = inc ? 1 : -1;
            switch (z)
            {
                case 0: // LDI / LDD / LDIR / LDDR
                {
                    var src = lMode ? s.Hl : s.Expand16((ushort)s.Hl);
                    var dst = lMode ? s.De : s.Expand16((ushort)s.De);
                    var val = ReadEz80Byte(src);
                    WriteEz80Byte(dst, val);
                    s.Hl = lMode ? ((s.Hl + step) & 0xFFFFFF) : Ez80State.SetLow16(s.Hl, unchecked((ushort)(s.Hl + step)));
                    s.De = lMode ? ((s.De + step) & 0xFFFFFF) : Ez80State.SetLow16(s.De, unchecked((ushort)(s.De + step)));
                    s.Bc = lMode ? ((s.Bc - 1) & 0xFFFFFF) : Ez80State.SetLow16(s.Bc, unchecked((ushort)(s.Bc - 1)));
                    var rem = lMode ? (s.Bc & 0xFFFFFF) : (s.Bc & 0xFFFF);
                    var n = unchecked((byte)(R.A + val));
                    Flags((R.F & (Sign | Zero | Carry)) | (rem != 0 ? Parity : 0) | (n & X) | ((n & 0x02) << 4));
                    if (rep && rem != 0) { s.Pc = startPc; return 5; }
                    return 4;
                }
                case 1: // CPI / CPD / CPIR / CPDR
                {
                    var src = lMode ? s.Hl : s.Expand16((ushort)s.Hl);
                    var val = ReadEz80Byte(src);
                    var diff = unchecked((byte)(R.A - val));
                    var half = ((R.A ^ val ^ diff) & Half) != 0;
                    s.Hl = lMode ? ((s.Hl + step) & 0xFFFFFF) : Ez80State.SetLow16(s.Hl, unchecked((ushort)(s.Hl + step)));
                    s.Bc = lMode ? ((s.Bc - 1) & 0xFFFFFF) : Ez80State.SetLow16(s.Bc, unchecked((ushort)(s.Bc - 1)));
                    var rem = lMode ? (s.Bc & 0xFFFFFF) : (s.Bc & 0xFFFF);
                    var n = unchecked((byte)(diff - (half ? 1 : 0)));
                    Flags((R.F & Carry) | Subtract | (diff & Sign) | (diff == 0 ? Zero : 0) | (half ? Half : 0)
                        | (rem != 0 ? Parity : 0) | (n & X) | ((n & 0x02) << 4));
                    if (rep && rem != 0 && diff != 0) { s.Pc = startPc; return 5; }
                    return 4;
                }
                case 2: // INI / IND / INIR / INDR
                {
                    var port = (ushort)(s.Bc & 0xFFFF);
                    var val = frontierIo ? frontierInVal : bus.In(port);
                    var dst = lMode ? s.Hl : s.Expand16((ushort)s.Hl);
                    WriteEz80Byte(dst, val);
                    var b = unchecked((byte)(((s.Bc >> 8) & 0xFF) - 1));
                    s.Bc = Ez80State.SetHighByte(s.Bc, b);
                    s.Hl = lMode ? ((s.Hl + step) & 0xFFFFFF) : Ez80State.SetLow16(s.Hl, unchecked((ushort)(s.Hl + step)));
                    Flags(Sz53(b) | ((val & 0x80) != 0 ? Subtract : 0) | (b == 0 ? Zero : 0));
                    if (rep && b != 0) { s.Pc = startPc; return 6; }
                    return 5;
                }
                default: // OUTI / OUTD / OTIR / OTDR
                {
                    var src = lMode ? s.Hl : s.Expand16((ushort)s.Hl);
                    var val = ReadEz80Byte(src);
                    var b = unchecked((byte)(((s.Bc >> 8) & 0xFF) - 1));
                    s.Bc = Ez80State.SetHighByte(s.Bc, b);
                    var port = (ushort)(s.Bc & 0xFFFF);
                    if (!frontierIo) bus.Out(port, val);
                    s.Hl = lMode ? ((s.Hl + step) & 0xFFFFFF) : Ez80State.SetLow16(s.Hl, unchecked((ushort)(s.Hl + step)));
                    Flags(Sz53(b) | ((val & 0x80) != 0 ? Subtract : 0) | (b == 0 ? Zero : 0));
                    if (rep && b != 0) { s.Pc = startPc; return 6; }
                    return 5;
                }
            }
        }

        return 2; // Undefined ED opcode behaves as 2-cycle NOP on eZ80
    }

    private int AddEz80Pair(int left, int right, bool lMode)
    {
        if (!lMode)
        {
            var l16 = left & 0xFFFF;
            var r16 = right & 0xFFFF;
            var sum = l16 + r16;
            var half = ((l16 & 0x0FFF) + (r16 & 0x0FFF)) > 0x0FFF;
            Flags((R.F & (Sign | Zero | Parity)) | ((sum >> 8) & (X | Y)) | (half ? Half : 0) | (sum > 0xFFFF ? Carry : 0));
            return sum & 0xFFFF;
        }
        else
        {
            var l24 = left & 0xFFFFFF;
            var r24 = right & 0xFFFFFF;
            var sum = l24 + r24;
            var half = ((l24 & 0x0FFFFF) + (r24 & 0x0FFFFF)) > 0x0FFFFF;
            Flags((R.F & (Sign | Zero | Parity)) | ((sum >> 16) & (X | Y)) | (half ? Half : 0) | (sum > 0xFFFFFF ? Carry : 0));
            return sum & 0xFFFFFF;
        }
    }

    private int AdcEz80Hl(int left, int right, bool lMode)
    {
        var carry = R.F & Carry;
        if (!lMode)
        {
            var l16 = left & 0xFFFF;
            var r16 = right & 0xFFFF;
            var sum = l16 + r16 + carry;
            var res = sum & 0xFFFF;
            var half = ((l16 & 0x0FFF) + (r16 & 0x0FFF) + carry) > 0x0FFF;
            var overflow = (~(l16 ^ r16) & (l16 ^ res) & 0x8000) != 0;
            Flags(((res >> 8) & (Sign | X | Y)) | (res == 0 ? Zero : 0) | (half ? Half : 0) | (overflow ? Parity : 0) | (sum > 0xFFFF ? Carry : 0));
            return res;
        }
        else
        {
            var l24 = left & 0xFFFFFF;
            var r24 = right & 0xFFFFFF;
            var sum = l24 + r24 + carry;
            var res = sum & 0xFFFFFF;
            var half = ((l24 & 0x0FFFFF) + (r24 & 0x0FFFFF) + carry) > 0x0FFFFF;
            var overflow = (~(l24 ^ r24) & (l24 ^ res) & 0x800000) != 0;
            Flags(((res >> 16) & (Sign | X | Y)) | (res == 0 ? Zero : 0) | (half ? Half : 0) | (overflow ? Parity : 0) | (sum > 0xFFFFFF ? Carry : 0));
            return res;
        }
    }

    private int SbcEz80Hl(int left, int right, bool lMode)
    {
        var carry = R.F & Carry;
        if (!lMode)
        {
            var l16 = left & 0xFFFF;
            var r16 = right & 0xFFFF;
            var diff = l16 - r16 - carry;
            var res = diff & 0xFFFF;
            var half = ((l16 & 0x0FFF) - (r16 & 0x0FFF) - carry) < 0;
            var overflow = ((l16 ^ r16) & (l16 ^ res) & 0x8000) != 0;
            Flags(Subtract | ((res >> 8) & (Sign | X | Y)) | (res == 0 ? Zero : 0) | (half ? Half : 0) | (overflow ? Parity : 0) | (diff < 0 ? Carry : 0));
            return res;
        }
        else
        {
            var l24 = left & 0xFFFFFF;
            var r24 = right & 0xFFFFFF;
            var diff = l24 - r24 - carry;
            var res = diff & 0xFFFFFF;
            var half = ((l24 & 0x0FFFFF) - (r24 & 0x0FFFFF) - carry) < 0;
            var overflow = ((l24 ^ r24) & (l24 ^ res) & 0x800000) != 0;
            Flags(Subtract | ((res >> 16) & (Sign | X | Y)) | (res == 0 ? Zero : 0) | (half ? Half : 0) | (overflow ? Parity : 0) | (diff < 0 ? Carry : 0));
            return res;
        }
    }

    internal int RunPagedEz80Interface(PagedMemory pages, long tStatesLimit, int maxInstructions, IPagedPortHandler ownPort)
    {
        var s = ez80!;
        if (Halted || s.Sleeping || nmiPending || IntLine) return 0;
        var count = 0;
        while (count < maxInstructions)
        {
            if (TStates + 16 >= tStatesLimit) break;
            if (TryPeekEz80Io(s, out var isRead, out var isWrite, out var port, out _, out var isHaltOrSleep))
            {
                if (isHaltOrSleep) break;
                if ((isRead || isWrite) && !ownPort.CanAccess(port, isWrite)) break;
            }
            StepEz80();
            count++;
            if (Halted || s.Sleeping) break;
        }
        return count;
    }

    private int RunPagedEz80<TPort>(PagedMemory pages, long tStatesLimit, int maxInstructions, TPort ownPort)
        where TPort : struct, IPagedPortHandler
    {
        var s = ez80!;
        if (Halted || s.Sleeping || nmiPending || IntLine) return 0;
        var count = 0;
        while (count < maxInstructions)
        {
            if (TStates + 16 >= tStatesLimit) break;
            if (TryPeekEz80Io(s, out var isRead, out var isWrite, out var port, out _, out var isHaltOrSleep))
            {
                if (isHaltOrSleep) break;
                if ((isRead || isWrite) && !ownPort.CanAccess(port, isWrite)) break;
            }
            StepEz80();
            count++;
            if (Halted || s.Sleeping) break;
        }
        return count;
    }

    /// <summary>
    /// Non-mutating lookahead of the next eZ80 instruction to classify whether it performs a port read,
    /// port write, or HALT/SLP. Used by both Frontier scheduling and relaxed main quanta.
    /// </summary>
    public bool TryPeekEz80Io(out bool isPortRead, out bool isPortWrite, out ushort port, out byte writeVal, out bool isHaltOrSleep)
    {
        if (ez80 is null)
        {
            isPortRead = isPortWrite = isHaltOrSleep = false;
            port = 0; writeVal = 0;
            return false;
        }
        return TryPeekEz80Io(ez80, out isPortRead, out isPortWrite, out port, out writeVal, out isHaltOrSleep);
    }

    private bool TryPeekEz80Io(Ez80State s, out bool isPortRead, out bool isPortWrite, out ushort port, out byte writeVal, out bool isHaltOrSleep, byte? firstByteOverride = null)
    {
        isPortRead = isPortWrite = isHaltOrSleep = false;
        port = 0;
        writeVal = 0;

        var pc = s.Pc;
        var lMode = s.Adl;
        byte PeekNext(bool first)
        {
            byte v;
            if (first && firstByteOverride is { } fb) v = fb;
            else v = ReadEz80Byte(s.Adl ? (pc & 0xFFFFFF) : s.Expand16((ushort)(pc & 0xFFFF)));
            pc = s.Adl ? ((pc + 1) & 0xFFFFFF) : s.Expand16(unchecked((ushort)((pc & 0xFFFF) + 1)));
            return v;
        }

        var op = PeekNext(first: true);
        var limit = 0;
        while (op is 0x40 or 0x49 or 0x52 or 0x5B && limit++ < 8)
        {
            lMode = op is 0x49 or 0x5B;
            op = PeekNext(first: false);
        }
        while (op is 0xDD or 0xFD && limit++ < 16)
            op = PeekNext(first: false);

        if (op == 0x76)
        {
            isHaltOrSleep = true;
            return true;
        }

        if (op == 0xDB) // IN A,(n)
        {
            var n = PeekNext(first: false);
            isPortRead = true;
            port = (ushort)((R.A << 8) | n);
            return true;
        }

        if (op == 0xD3) // OUT (n),A
        {
            var n = PeekNext(first: false);
            isPortWrite = true;
            port = (ushort)((R.A << 8) | n);
            writeVal = R.A;
            return true;
        }

        if (op == 0xED)
        {
            var ed = PeekNext(first: false);
            if (ed == 0x76) { isHaltOrSleep = true; return true; }
            if (ed == 0x74) { isPortRead = true; port = (ushort)(s.Bc & 0xFF); return true; } // TSTIO n
            if (ed is 0x00 or 0x08 or 0x10 or 0x18 or 0x20 or 0x28 or 0x30 or 0x38) // IN0
            {
                isPortRead = true;
                port = PeekNext(first: false);
                return true;
            }
            if (ed is 0x01 or 0x09 or 0x11 or 0x19 or 0x21 or 0x29 or 0x39) // OUT0
            {
                isPortWrite = true;
                port = PeekNext(first: false);
                writeVal = ReadEz80Reg8(s, (ed >> 3) & 7, 0, false, 0);
                return true;
            }
            if (ed is >= 0x40 and <= 0x7F && (ed & 7) == 0) // IN r,(C)
            {
                isPortRead = true;
                port = (ushort)(s.Bc & 0xFFFF);
                return true;
            }
            if (ed is >= 0x40 and <= 0x7F && (ed & 7) == 1) // OUT (C),r
            {
                var y = (ed >> 3) & 7;
                isPortWrite = true;
                port = (ushort)(s.Bc & 0xFFFF);
                writeVal = y == 6 ? (byte)0 : ReadEz80Reg8(s, y, 0, false, 0);
                return true;
            }
            if (ed is 0xA2 or 0xAA or 0xB2 or 0xBA) // INI/IND/INIR/INDR
            {
                isPortRead = true;
                port = (ushort)(s.Bc & 0xFFFF);
                return true;
            }
            if (ed is 0xA3 or 0xAB or 0xB3 or 0xBB) // OUTI/OUTD/OTIR/OTDR
            {
                var bAfter = unchecked((byte)(((s.Bc >> 8) & 0xFF) - 1));
                isPortWrite = true;
                port = (ushort)((bAfter << 8) | (s.Bc & 0xFF));
                writeVal = ReadEz80Byte(lMode ? s.Hl : s.Expand16((ushort)s.Hl));
                return true;
            }
            if (ed is 0x83 or 0x8B or 0x93 or 0x9B) // OTIM/OTDM/OTIMR/OTDMR
            {
                isPortWrite = true;
                port = (ushort)(s.Bc & 0xFF);
                writeVal = ReadEz80Byte(lMode ? s.Hl : s.Expand16((ushort)s.Hl));
                return true;
            }
            if (ed is 0x84 or 0x8C or 0x94 or 0x9C) // INI2/IND2/INI2R/IND2R
            {
                isPortRead = true;
                port = (ushort)(s.Bc & 0xFFFF);
                return true;
            }
            if (ed is 0xA4 or 0xAC or 0xB4 or 0xBC) // OUTI2/OUTD2/OUTI2R/OUTD2R
            {
                isPortWrite = true;
                port = (ushort)(s.Bc & 0xFFFF);
                writeVal = ReadEz80Byte(lMode ? s.Hl : s.Expand16((ushort)s.Hl));
                return true;
            }
            if (ed is 0xC2 or 0xCA) // INIRX/INDRX
            {
                isPortRead = true;
                port = (ushort)(s.De & 0xFFFF);
                return true;
            }
            if (ed is 0xC3 or 0xCB) // OTIRX/OTDRX
            {
                isPortWrite = true;
                port = (ushort)(s.De & 0xFFFF);
                writeVal = ReadEz80Byte(lMode ? s.Hl : s.Expand16((ushort)s.Hl));
                return true;
            }
        }

        return false;
    }
}
