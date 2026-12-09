using System.Runtime.CompilerServices;

namespace Hc2000.Z80;

public sealed partial class Z80
{
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private int StepZ180()
    {
        var state = z180!;
        var start = TStates;

        // Interrupt boundary: NMI > external INT0 (if ITE0) > internal Z180 interrupts (PRT0/PRT1/DMA0/DMA1).
        if ((nmiPending || (R.IFF1 && eiDelay == 0 && (IntLine || state.HasPendingInternalInterrupt))) && AcceptZ180Interrupt(state))
        {
            var intDelta = checked((int)(TStates - start));
            state.TickTimers(intDelta);
            return intDelta;
        }

        // Low-power SLEEP mode: stays asleep until NMI or enabled INT wakes the CPU.
        if (state.Sleeping)
        {
            TStates += 3;
            if (eiDelay > 0) eiDelay--;
            state.TickTimers(3);
            return 3;
        }

        // HALT state on Z180: 3 T-states per HALT NOP cycle.
        if (Halted)
        {
            TStates += 3;
            R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
            if (eiDelay > 0) eiDelay--;
            state.TickTimers(3);
            return 3;
        }

        lastLdAiOrR = false;
        var previousQ = R.Q;
        R.Q = 0;

        var instructionStartPc = R.PC;
        var memWaits = state.MemoryWaitStates;
        var ioWaits = state.IoWaitStates;
        var extraWaits = 0;

        var opcode = FetchZ180(instructionStart: true, memWaits, ref extraWaits);

        int cycles;
        if (opcode is not (0xCB or 0xDD or 0xED or 0xFD))
        {
            cycles = ExecuteZ180Base(opcode, previousQ, state, memWaits, ioWaits, ref extraWaits);
        }
        else if (opcode == 0xCB)
        {
            var cb = FetchZ180(instructionStart: false, memWaits, ref extraWaits);
            var cbCycles = Z180Timings.Cb[cb];
            if (cbCycles == 0)
            {
                cycles = TriggerZ180Trap(state, instructionStartPc, ufo: false, memWaits, ref extraWaits);
            }
            else
            {
                ExecuteZ180Cb(PrefixFamily.CB, cb, R.HL, memWaits, ref extraWaits);
                cycles = cbCycles;
            }
        }
        else if (opcode is 0xDD or 0xFD)
        {
            var family = opcode == 0xDD ? PrefixFamily.DD : PrefixFamily.FD;
            var op2 = FetchZ180(instructionStart: false, memWaits, ref extraWaits);
            if (op2 == 0xCB)
            {
                var disp = (sbyte)ReadImmZ180(memWaits, ref extraWaits);
                var address = unchecked((ushort)((family == PrefixFamily.DD ? R.IX : R.IY) + disp));
                R.WZ = address;
                var cbOp = ReadImmZ180(memWaits, ref extraWaits);
                if (!Z180Timings.IndexCbLegal[cbOp])
                {
                    cycles = TriggerZ180Trap(state, instructionStartPc, ufo: true, memWaits, ref extraWaits);
                }
                else
                {
                    ExecuteZ180Cb(family == PrefixFamily.DD ? PrefixFamily.DDCB : PrefixFamily.FDCB, cbOp, address, memWaits, ref extraWaits);
                    cycles = Z180Timings.IndexCb[cbOp];
                }
            }
            else if (!Z180Timings.IndexLegal[op2])
            {
                cycles = TriggerZ180Trap(state, instructionStartPc, ufo: false, memWaits, ref extraWaits);
            }
            else
            {
                ExecuteZ180Indexed(family, op2, memWaits, ref extraWaits);
                cycles = Z180Timings.Index[op2];
            }
        }
        else // 0xED
        {
            var ed = FetchZ180(instructionStart: false, memWaits, ref extraWaits);
            cycles = ExecuteZ180Ed(ed, instructionStartPc, state, memWaits, ioWaits, ref extraWaits);
        }

        if (eiDelay > 0) eiDelay--;
        var dmaCycles = (state.Dstat & 0x41) == 0x41 && (state.Dmode & 0x02) == 0 ? state.StepCycleStealDma(bus) : 0;
        var totalCycles = cycles + extraWaits + dmaCycles;
        TStates = start + totalCycles;
        state.TickTimers(totalCycles);
        return totalCycles;
    }

    private bool AcceptZ180Interrupt(Z180State state)
    {
        if (nmiPending)
        {
            nmiPending = false;
            Halted = false;
            state.Sleeping = false;
            R.IFF2 = R.IFF1;
            R.IFF1 = false;
            R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
            var waits = 0;
            PushZ180(R.PC, state.MemoryWaitStates, ref waits);
            R.PC = R.WZ = 0x0066;
            R.Q = 0;
            lastLdAiOrR = false;
            TStates += 11 + waits;
            return true;
        }

        if (!R.IFF1 || eiDelay != 0) return false;

        if (IntLine && state.Ite0)
        {
            Halted = false;
            state.Sleeping = false;
            R.IFF1 = R.IFF2 = false;
            lastLdAiOrR = false;
            R.Q = 0;
            R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
            var vector = bus.IntVector();
            if (R.IM == 0 && (vector & 0xC7) != 0xC7)
                throw new NotSupportedException("IM 0 supports RST bus instructions only.");
            var waits = 0;
            var memWaits = state.MemoryWaitStates;
            PushZ180(R.PC, memWaits, ref waits);
            if (R.IM == 2)
            {
                var addr = (ushort)((R.I << 8) | vector);
                var low = ReadMemZ180(addr, memWaits, ref waits);
                var high = ReadMemZ180(unchecked((ushort)(addr + 1)), memWaits, ref waits);
                R.PC = (ushort)(low | (high << 8));
                TStates += 19 + waits;
            }
            else if (R.IM == 1)
            {
                R.PC = 0x0038;
                TStates += 12 + waits;
            }
            else
            {
                R.PC = (ushort)(vector & 0x38);
                TStates += 13 + waits;
            }
            R.WZ = R.PC;
            return true;
        }

        if (state.TryTakeInternalInterrupt(out var vectorLow))
        {
            Halted = false;
            state.Sleeping = false;
            R.IFF1 = R.IFF2 = false;
            lastLdAiOrR = false;
            R.Q = 0;
            R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
            var waits = 0;
            var memWaits = state.MemoryWaitStates;
            PushZ180(R.PC, memWaits, ref waits);
            var addr = (ushort)((R.I << 8) | vectorLow);
            var low = ReadMemZ180(addr, memWaits, ref waits);
            var high = ReadMemZ180(unchecked((ushort)(addr + 1)), memWaits, ref waits);
            R.PC = R.WZ = (ushort)(low | (high << 8));
            TStates += 16 + waits;
            return true;
        }

        return false;
    }

    private int TriggerZ180Trap(Z180State state, ushort instructionStartPc, bool ufo, int memWaits, ref int extraWaits)
    {
        state.LatchTrap(ufo);
        PushZ180(instructionStartPc, memWaits, ref extraWaits);
        R.IFF2 = R.IFF1;
        R.IFF1 = false;
        R.PC = R.WZ = 0x0000;
        R.Q = 0;
        return ufo ? 16 : 13;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte FetchZ180(bool instructionStart, int memWaits, ref int extraWaits)
    {
        TStates += 3;
        extraWaits += memWaits;
        var memory = fastMemory;
        var value = m1Bus is not null
            ? m1Bus.FetchM1(R.PC, instructionStart, TStates)
            : memory is not null ? memory[R.PC] : pagedMemory is { } pages ? pages.Read(R.PC) : bus.Read(R.PC);
        R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
        R.PC = unchecked((ushort)(R.PC + 1));
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte ReadMemZ180(ushort address, int memWaits, ref int extraWaits)
    {
        extraWaits += memWaits;
        var memory = fastMemory;
        if (memory is not null) return memory[address];
        return pagedMemory is { } pages ? pages.Read(address) : bus.Read(address);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteMemZ180(ushort address, byte value, int memWaits, ref int extraWaits)
    {
        extraWaits += memWaits;
        var memory = fastMemory;
        if (memory is not null) { memory[address] = value; return; }
        if (pagedMemory is { } pages) pages.Write(address, value);
        else bus.Write(address, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte ReadImmZ180(int memWaits, ref int extraWaits)
    {
        var value = ReadMemZ180(R.PC, memWaits, ref extraWaits);
        R.PC = unchecked((ushort)(R.PC + 1));
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ushort ReadWordImmZ180(int memWaits, ref int extraWaits)
    {
        var lo = ReadImmZ180(memWaits, ref extraWaits);
        var hi = ReadImmZ180(memWaits, ref extraWaits);
        return (ushort)(lo | (hi << 8));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PushZ180(ushort value, int memWaits, ref int extraWaits)
    {
        R.SP = unchecked((ushort)(R.SP - 1));
        WriteMemZ180(R.SP, (byte)(value >> 8), memWaits, ref extraWaits);
        R.SP = unchecked((ushort)(R.SP - 1));
        WriteMemZ180(R.SP, (byte)value, memWaits, ref extraWaits);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ushort PopZ180(int memWaits, ref int extraWaits)
    {
        var lo = ReadMemZ180(R.SP, memWaits, ref extraWaits);
        R.SP = unchecked((ushort)(R.SP + 1));
        var hi = ReadMemZ180(R.SP, memWaits, ref extraWaits);
        R.SP = unchecked((ushort)(R.SP + 1));
        return (ushort)(lo | (hi << 8));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte InputZ180(ushort port, Z180State state, int ioWaits, ref int extraWaits)
    {
        if (state.IsInternalIoPort(port)) return state.ReadInternal(port);
        extraWaits += ioWaits;
        return bus.In(port);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void OutputZ180(ushort port, byte value, Z180State state, int ioWaits, ref int extraWaits, bool isLegacyOutN = false)
    {
        if (state.IsInternalIoPort(port, isLegacyOutN))
        {
            state.WriteInternal(port, value, bus);
            return;
        }
        extraWaits += ioWaits;
        bus.Out(port, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private int ExecuteZ180Base(byte opcode, byte previousQ, Z180State state, int memWaits, int ioWaits, ref int extraWaits)
    {
        var x = opcode >> 6;
        var y = (opcode >> 3) & 7;
        var z = opcode & 7;
        var p = y >> 1;
        var q = y & 1;
        var taken = false;

        if (x == 1)
        {
            if (opcode == 0x76) { Halted = true; return 3; }
            if (y == 6) WriteMemZ180(R.HL, ReadBaseReg(z), memWaits, ref extraWaits);
            else if (z == 6) WriteBaseReg(y, ReadMemZ180(R.HL, memWaits, ref extraWaits));
            else WriteBaseReg(y, ReadBaseReg(z));
            return Z180Timings.BaseNotTaken[opcode];
        }

        if (x == 2)
        {
            var value = z == 6 ? ReadMemZ180(R.HL, memWaits, ref extraWaits) : ReadBaseReg(z);
            Alu(y, value);
            return Z180Timings.BaseNotTaken[opcode];
        }

        if (x == 0)
        {
            switch (z)
            {
                case 0:
                    if (y == 0) return 3; // NOP
                    if (y == 1) { (R.AF, R.AFShadow) = (R.AFShadow, R.AF); return 4; }
                    if (y == 2)
                    {
                        R.B--;
                        var disp = (sbyte)ReadImmZ180(memWaits, ref extraWaits);
                        if (R.B != 0) { R.PC = R.WZ = unchecked((ushort)(R.PC + disp)); taken = true; }
                        return taken ? Z180Timings.BaseTaken[opcode] : Z180Timings.BaseNotTaken[opcode];
                    }
                    if (y == 3)
                    {
                        var disp = (sbyte)ReadImmZ180(memWaits, ref extraWaits);
                        R.PC = R.WZ = unchecked((ushort)(R.PC + disp));
                        return 8;
                    }
                    {
                        var disp = (sbyte)ReadImmZ180(memWaits, ref extraWaits);
                        if (Condition(y - 4)) { R.PC = R.WZ = unchecked((ushort)(R.PC + disp)); taken = true; }
                        return taken ? Z180Timings.BaseTaken[opcode] : Z180Timings.BaseNotTaken[opcode];
                    }
                case 1:
                    if (q == 0) SetPair(p, PrefixFamily.Base, ReadWordImmZ180(memWaits, ref extraWaits));
                    else Add16Z180(p, PrefixFamily.Base);
                    return Z180Timings.BaseNotTaken[opcode];
                case 2:
                {
                    ushort addr;
                    if (p < 2)
                    {
                        addr = p == 0 ? R.BC : R.DE;
                        if (q == 0) { WriteMemZ180(addr, R.A, memWaits, ref extraWaits); R.WZ = (ushort)((R.A << 8) | ((addr + 1) & 0xFF)); }
                        else { R.A = ReadMemZ180(addr, memWaits, ref extraWaits); R.WZ = unchecked((ushort)(addr + 1)); }
                    }
                    else
                    {
                        addr = ReadWordImmZ180(memWaits, ref extraWaits);
                        if (p == 2)
                        {
                            if (q == 0)
                            {
                                WriteMemZ180(addr, R.L, memWaits, ref extraWaits);
                                WriteMemZ180(unchecked((ushort)(addr + 1)), R.H, memWaits, ref extraWaits);
                            }
                            else
                            {
                                var lo = ReadMemZ180(addr, memWaits, ref extraWaits);
                                var hi = ReadMemZ180(unchecked((ushort)(addr + 1)), memWaits, ref extraWaits);
                                R.HL = (ushort)(lo | (hi << 8));
                            }
                            R.WZ = unchecked((ushort)(addr + 1));
                        }
                        else if (q == 0)
                        {
                            WriteMemZ180(addr, R.A, memWaits, ref extraWaits);
                            R.WZ = (ushort)((R.A << 8) | ((addr + 1) & 0xFF));
                        }
                        else
                        {
                            R.A = ReadMemZ180(addr, memWaits, ref extraWaits);
                            R.WZ = unchecked((ushort)(addr + 1));
                        }
                    }
                    return Z180Timings.BaseNotTaken[opcode];
                }
                case 3:
                    SetPair(p, PrefixFamily.Base, unchecked((ushort)(Pair(p, PrefixFamily.Base) + (q == 0 ? 1 : -1))));
                    return 4;
                case 4:
                case 5:
                    if (y == 6)
                    {
                        var v = ReadMemZ180(R.HL, memWaits, ref extraWaits);
                        WriteMemZ180(R.HL, IncDec(v, z == 5), memWaits, ref extraWaits);
                        return 10;
                    }
                    WriteBaseReg(y, IncDec(ReadBaseReg(y), z == 5));
                    return 4;
                case 6:
                    if (y == 6) { WriteMemZ180(R.HL, ReadImmZ180(memWaits, ref extraWaits), memWaits, ref extraWaits); return 9; }
                    WriteBaseReg(y, ReadImmZ180(memWaits, ref extraWaits));
                    return 6;
                default:
                    ExecuteAccumulatorMisc(y, previousQ);
                    return y == 4 ? 4 : 3;
            }
        }

        // x == 3
        switch (z)
        {
            case 0:
                if (Condition(y)) { R.PC = R.WZ = PopZ180(memWaits, ref extraWaits); taken = true; }
                return taken ? 10 : 5;
            case 1:
                if (q == 0)
                {
                    var v = PopZ180(memWaits, ref extraWaits);
                    if (p == 3) R.AF = v; else SetPair(p, PrefixFamily.Base, v);
                    return 9;
                }
                switch (p)
                {
                    case 0: R.PC = R.WZ = PopZ180(memWaits, ref extraWaits); return 9;
                    case 1:
                        (R.BC, R.BCShadow) = (R.BCShadow, R.BC);
                        (R.DE, R.DEShadow) = (R.DEShadow, R.DE);
                        (R.HL, R.HLShadow) = (R.HLShadow, R.HL);
                        return 3;
                    case 2: R.PC = R.HL; return 3;
                    default: R.SP = R.HL; return 4;
                }
            case 2:
                R.WZ = ReadWordImmZ180(memWaits, ref extraWaits);
                if (Condition(y)) { R.PC = R.WZ; taken = true; }
                return taken ? 9 : 6;
            case 3:
                switch (y)
                {
                    case 0: R.PC = R.WZ = ReadWordImmZ180(memWaits, ref extraWaits); return 9;
                    case 2:
                    {
                        var n = ReadImmZ180(memWaits, ref extraWaits);
                        var port = (ushort)((R.A << 8) | n);
                        OutputZ180(port, R.A, state, ioWaits, ref extraWaits, isLegacyOutN: true);
                        R.WZ = (ushort)((port & 0xFF00) | ((n + 1) & 0xFF));
                        return 10;
                    }
                    case 3:
                    {
                        var n = ReadImmZ180(memWaits, ref extraWaits);
                        var port = (ushort)((R.A << 8) | n);
                        R.A = InputZ180(port, state, ioWaits, ref extraWaits);
                        R.WZ = unchecked((ushort)(port + 1));
                        return 9;
                    }
                    case 4:
                    {
                        var lo = ReadMemZ180(R.SP, memWaits, ref extraWaits);
                        var hiAddr = unchecked((ushort)(R.SP + 1));
                        var hi = ReadMemZ180(hiAddr, memWaits, ref extraWaits);
                        WriteMemZ180(hiAddr, R.H, memWaits, ref extraWaits);
                        WriteMemZ180(R.SP, R.L, memWaits, ref extraWaits);
                        R.HL = R.WZ = (ushort)(lo | (hi << 8));
                        return 16;
                    }
                    case 5: (R.DE, R.HL) = (R.HL, R.DE); return 3;
                    case 6: R.IFF1 = R.IFF2 = false; eiDelay = 0; return 3;
                    default: R.IFF1 = R.IFF2 = true; eiDelay = 2; return 3;
                }
            case 4:
                R.WZ = ReadWordImmZ180(memWaits, ref extraWaits);
                if (Condition(y)) { PushZ180(R.PC, memWaits, ref extraWaits); R.PC = R.WZ; taken = true; }
                return taken ? 16 : 6;
            case 5:
                if (q == 0) { PushZ180(p == 3 ? R.AF : Pair(p, PrefixFamily.Base), memWaits, ref extraWaits); return 11; }
                R.WZ = ReadWordImmZ180(memWaits, ref extraWaits);
                PushZ180(R.PC, memWaits, ref extraWaits);
                R.PC = R.WZ;
                return 16;
            case 6:
                Alu(y, ReadImmZ180(memWaits, ref extraWaits));
                return 6;
            default:
                PushZ180(R.PC, memWaits, ref extraWaits);
                R.PC = R.WZ = (ushort)(y * 8);
                return 11;
        }
    }

    private void ExecuteZ180Indexed(PrefixFamily family, byte opcode, int memWaits, ref int extraWaits)
    {
        var x = opcode >> 6;
        var y = (opcode >> 3) & 7;
        var z = opcode & 7;
        var p = y >> 1;
        var q = y & 1;

        if (x == 1)
        {
            var disp = (sbyte)ReadImmZ180(memWaits, ref extraWaits);
            var addr = unchecked((ushort)(Index(family) + disp));
            R.WZ = addr;
            if (z == 6) WriteBaseReg(y, ReadMemZ180(addr, memWaits, ref extraWaits));
            else WriteMemZ180(addr, ReadBaseReg(z), memWaits, ref extraWaits);
            return;
        }
        if (x == 2)
        {
            var disp = (sbyte)ReadImmZ180(memWaits, ref extraWaits);
            var addr = unchecked((ushort)(Index(family) + disp));
            R.WZ = addr;
            Alu(y, ReadMemZ180(addr, memWaits, ref extraWaits));
            return;
        }
        if (x == 0)
        {
            if (z == 1 && q == 0) { SetPair(2, family, ReadWordImmZ180(memWaits, ref extraWaits)); return; }
            if (z == 1 && q == 1) { Add16Z180(p, family); return; }
            if (z == 2)
            {
                var addr = ReadWordImmZ180(memWaits, ref extraWaits);
                if (q == 0)
                {
                    var val = Pair(2, family);
                    WriteMemZ180(addr, (byte)val, memWaits, ref extraWaits);
                    WriteMemZ180(unchecked((ushort)(addr + 1)), (byte)(val >> 8), memWaits, ref extraWaits);
                }
                else
                {
                    var lo = ReadMemZ180(addr, memWaits, ref extraWaits);
                    var hi = ReadMemZ180(unchecked((ushort)(addr + 1)), memWaits, ref extraWaits);
                    SetPair(2, family, (ushort)(lo | (hi << 8)));
                }
                R.WZ = unchecked((ushort)(addr + 1));
                return;
            }
            if (z == 3) { SetPair(2, family, unchecked((ushort)(Pair(2, family) + (q == 0 ? 1 : -1)))); return; }
            if (z is 4 or 5)
            {
                var disp = (sbyte)ReadImmZ180(memWaits, ref extraWaits);
                var addr = unchecked((ushort)(Index(family) + disp));
                R.WZ = addr;
                var val = ReadMemZ180(addr, memWaits, ref extraWaits);
                WriteMemZ180(addr, IncDec(val, z == 5), memWaits, ref extraWaits);
                return;
            }
            if (z == 6)
            {
                var disp = (sbyte)ReadImmZ180(memWaits, ref extraWaits);
                var addr = unchecked((ushort)(Index(family) + disp));
                R.WZ = addr;
                var val = ReadImmZ180(memWaits, ref extraWaits);
                WriteMemZ180(addr, val, memWaits, ref extraWaits);
                return;
            }
        }
        // x == 3: E1 POP IX/IY, E3 EX (SP),IX/IY, E5 PUSH IX/IY, E9 JP (IX/IY), F9 LD SP,IX/IY
        switch (opcode)
        {
            case 0xE1: SetPair(2, family, PopZ180(memWaits, ref extraWaits)); return;
            case 0xE3:
            {
                var lo = ReadMemZ180(R.SP, memWaits, ref extraWaits);
                var hiAddr = unchecked((ushort)(R.SP + 1));
                var hi = ReadMemZ180(hiAddr, memWaits, ref extraWaits);
                var old = Pair(2, family);
                WriteMemZ180(hiAddr, (byte)(old >> 8), memWaits, ref extraWaits);
                WriteMemZ180(R.SP, (byte)old, memWaits, ref extraWaits);
                SetPair(2, family, R.WZ = (ushort)(lo | (hi << 8)));
                return;
            }
            case 0xE5: PushZ180(Pair(2, family), memWaits, ref extraWaits); return;
            case 0xE9: R.PC = Pair(2, family); return;
            case 0xF9: R.SP = Pair(2, family); return;
        }
    }

    private void ExecuteZ180Cb(PrefixFamily family, byte opcode, ushort address, int memWaits, ref int extraWaits)
    {
        var indexed = family != PrefixFamily.CB;
        var x = opcode >> 6;
        var y = (opcode >> 3) & 7;
        var z = opcode & 7;
        var isMem = indexed || z == 6;
        var value = isMem ? ReadMemZ180(address, memWaits, ref extraWaits) : ReadBaseReg(z);
        if (x == 1) // BIT
        {
            var tested = value & (1 << y);
            var xy = isMem ? (R.WZ >> 8) : value;
            Flags((R.F & Carry) | Half | (tested == 0 ? Zero | Parity : tested & Sign) | (xy & (X | Y)));
            return;
        }
        var result = x == 0 ? Rotate(y, value) : (byte)(x == 2 ? value & ~(1 << y) : value | (1 << y));
        if (isMem) WriteMemZ180(address, result, memWaits, ref extraWaits);
        else WriteBaseReg(z, result);
    }

    private int ExecuteZ180Ed(byte opcode, ushort instructionStartPc, Z180State state, int memWaits, int ioWaits, ref int extraWaits)
    {
        var baseCycles = Z180Timings.Ed[opcode];
        if (baseCycles == 0)
            return TriggerZ180Trap(state, instructionStartPc, ufo: false, memWaits, ref extraWaits);

        var x = opcode >> 6;
        var y = (opcode >> 3) & 7;
        var z = opcode & 7;
        var p = y >> 1;
        var q = y & 1;

        // Z180-specific x == 0 instructions: IN0, OUT0, TST r/(HL)
        if (x == 0)
        {
            if (z == 0) // IN0 r,(n)
            {
                var port = (ushort)ReadImmZ180(memWaits, ref extraWaits);
                var val = InputZ180(port, state, ioWaits, ref extraWaits);
                if (y != 6) WriteBaseReg(y, val);
                Flags((R.F & Carry) | Sz53P(val));
                return 12;
            }
            if (z == 1) // OUT0 (n),r
            {
                var port = (ushort)ReadImmZ180(memWaits, ref extraWaits);
                OutputZ180(port, ReadBaseReg(y), state, ioWaits, ref extraWaits);
                return 13;
            }
            // z == 4: TST r / TST (HL)
            var operand = y == 6 ? ReadMemZ180(R.HL, memWaits, ref extraWaits) : ReadBaseReg(y);
            Flags(Sz53P((byte)(R.A & operand)) | Half);
            return baseCycles;
        }

        // Z180-specific MLT, TST n, TSTIO n, SLP
        switch (opcode)
        {
            case 0x4C: R.BC = (ushort)(R.B * R.C); return 17;
            case 0x5C: R.DE = (ushort)(R.D * R.E); return 17;
            case 0x6C: R.HL = (ushort)(R.H * R.L); return 17;
            case 0x7C: R.SP = (ushort)((R.SP >> 8) * (R.SP & 0xFF)); return 17;
            case 0x64: // TST n
            {
                var n = ReadImmZ180(memWaits, ref extraWaits);
                Flags(Sz53P((byte)(R.A & n)) | Half);
                return 9;
            }
            case 0x74: // TSTIO n
            {
                var n = ReadImmZ180(memWaits, ref extraWaits);
                var val = InputZ180(R.C, state, ioWaits, ref extraWaits);
                Flags(Sz53P((byte)(val & n)) | Half);
                return 12;
            }
            case 0x76: // SLP
                state.Sleeping = true;
                return 8;
            case 0x83: // OTIM
            case 0x8B: // OTDM
            case 0x93: // OTIMR
            case 0x9B: // OTDMR
                return ExecuteZ180OtimOtdm(opcode, state, memWaits, ioWaits, ref extraWaits);
        }

        // Standard documented Z80 ED instructions with Z180 timings & CMOS LD A,I
        if (x == 1)
        {
            switch (z)
            {
                case 0: // IN r,(C)
                {
                    var port = R.BC;
                    var val = InputZ180(port, state, ioWaits, ref extraWaits);
                    WriteBaseReg(y, val);
                    Flags((R.F & Carry) | Sz53P(val));
                    R.WZ = unchecked((ushort)(port + 1));
                    return 9;
                }
                case 1: // OUT (C),r
                    OutputZ180(R.BC, ReadBaseReg(y), state, ioWaits, ref extraWaits);
                    R.WZ = unchecked((ushort)(R.BC + 1));
                    return 10;
                case 2: // SBC/ADC HL,ss
                {
                    var a = R.HL; var b = Pair(p, PrefixFamily.Base); var c = R.F & Carry;
                    var sub = q == 0;
                    var result = sub ? a - b - c : a + b + c;
                    var overflow = sub ? (a ^ b) & (a ^ result) & 0x8000 : ~(a ^ b) & (a ^ result) & 0x8000;
                    R.WZ = unchecked((ushort)(a + 1));
                    R.HL = (ushort)result;
                    Flags(((result >> 8) & (Sign | X | Y)) | (R.HL == 0 ? Zero : 0)
                        | (((a ^ b ^ result) >> 8) & Half) | (overflow != 0 ? Parity : 0)
                        | ((result & 0x10000) != 0 ? Carry : 0) | (sub ? Subtract : 0));
                    return 10;
                }
                case 3: // LD (nn),dd / LD dd,(nn)
                {
                    var addr = ReadWordImmZ180(memWaits, ref extraWaits);
                    if (q == 0)
                    {
                        var val = Pair(p, PrefixFamily.Base);
                        WriteMemZ180(addr, (byte)val, memWaits, ref extraWaits);
                        WriteMemZ180(unchecked((ushort)(addr + 1)), (byte)(val >> 8), memWaits, ref extraWaits);
                        R.WZ = unchecked((ushort)(addr + 1));
                        return 19;
                    }
                    else
                    {
                        var lo = ReadMemZ180(addr, memWaits, ref extraWaits);
                        var hi = ReadMemZ180(unchecked((ushort)(addr + 1)), memWaits, ref extraWaits);
                        SetPair(p, PrefixFamily.Base, (ushort)(lo | (hi << 8)));
                        R.WZ = unchecked((ushort)(addr + 1));
                        return 18;
                    }
                }
                case 4: // NEG (ED 44)
                {
                    var val = R.A;
                    R.A = 0;
                    Alu(2, val);
                    return 6;
                }
                case 5: // RETN / RETI
                    R.PC = R.WZ = PopZ180(memWaits, ref extraWaits);
                    R.IFF1 = R.IFF2;
                    return 12;
                case 6: // IM 0/1/2
                    R.IM = (byte)(opcode == 0x56 ? 1 : opcode == 0x5E ? 2 : 0);
                    return 6;
                default: // z == 7: LD I/R,A / LD A,I/R / RRD / RLD
                    if (y == 0) { R.I = R.A; return 6; }
                    if (y == 1) { R.R = R.A; return 6; }
                    if (y is 2 or 3)
                    {
                        R.A = y == 2 ? R.I : R.R;
                        Flags((R.F & Carry) | Sz53(R.A) | (R.IFF2 ? Parity : 0));
                        // CMOS Z180 has no NMOS LD A,I interrupt race.
                        return 6;
                    }
                    {
                        var value = ReadMemZ180(R.HL, memWaits, ref extraWaits);
                        byte result;
                        if (y == 4) // RRD
                        {
                            result = (byte)((R.A << 4) | (value >> 4));
                            R.A = (byte)((R.A & 0xF0) | (value & 15));
                        }
                        else // RLD
                        {
                            result = (byte)((value << 4) | (R.A & 15));
                            R.A = (byte)((R.A & 0xF0) | (value >> 4));
                        }
                        WriteMemZ180(R.HL, result, memWaits, ref extraWaits);
                        R.WZ = unchecked((ushort)(R.HL + 1));
                        Flags((R.F & Carry) | Sz53P(R.A));
                        return 16;
                    }
            }
        }

        // x == 2 block instructions (LDI/LDD/LDIR/LDDR/CPI/CPD/CPIR/CPDR/INI/IND/INIR/INDR/OUTI/OUTD/OTIR/OTDR)
        return ExecuteZ180Block(opcode, state, memWaits, ioWaits, ref extraWaits);
    }

    private int ExecuteZ180OtimOtdm(byte opcode, Z180State state, int memWaits, int ioWaits, ref int extraWaits)
    {
        var dir = (opcode & 8) == 0 ? 1 : -1;
        var val = ReadMemZ180(R.HL, memWaits, ref extraWaits);
        OutputZ180(R.C, val, state, ioWaits, ref extraWaits); // A15..A8 = 0x00, A7..A0 = C
        R.HL = unchecked((ushort)(R.HL + dir));
        R.C = unchecked((byte)(R.C + dir));
        R.B = unchecked((byte)(R.B - 1));
        var repeat = (opcode & 0x10) != 0 && R.B != 0;
        Flags(Sz53(R.B) | Subtract | ((val + R.L) > 255 ? Half | Carry : 0) | (Sz53P(((val + R.L) & 7) ^ R.B) & Parity));
        if (repeat)
        {
            R.PC = unchecked((ushort)(R.PC - 2));
            R.WZ = unchecked((ushort)(R.PC + 1));
            return 16;
        }
        return 14;
    }

    private int ExecuteZ180Block(byte opcode, Z180State state, int memWaits, int ioWaits, ref int extraWaits)
    {
        var direction = (opcode & 8) == 0 ? 1 : -1;
        var operation = opcode & 3;
        byte ioData = 0;
        switch (operation)
        {
            case 0: // LDI / LDD
            {
                var transferred = ReadMemZ180(R.HL, memWaits, ref extraWaits);
                WriteMemZ180(R.DE, transferred, memWaits, ref extraWaits);
                R.HL = unchecked((ushort)(R.HL + direction));
                R.DE = unchecked((ushort)(R.DE + direction));
                R.BC--;
                var sum = R.A + transferred;
                Flags((R.F & (Sign | Zero | Carry)) | (R.BC != 0 ? Parity : 0) | (sum & X) | ((sum & 2) << 4));
                break;
            }
            case 1: // CPI / CPD
            {
                var compared = ReadMemZ180(R.HL, memWaits, ref extraWaits);
                var difference = R.A - compared;
                var halfBorrow = (R.A & 15) < (compared & 15);
                var adjusted = difference - (halfBorrow ? 1 : 0);
                R.HL = unchecked((ushort)(R.HL + direction));
                R.BC--;
                R.WZ = unchecked((ushort)(R.WZ + direction));
                Flags((R.F & Carry) | Subtract | (difference & Sign) | ((byte)difference == 0 ? Zero : 0)
                    | (halfBorrow ? Half : 0) | (R.BC != 0 ? Parity : 0) | (adjusted & X) | ((adjusted & 2) << 4));
                break;
            }
            case 2: // INI / IND
            {
                var oldPort = R.BC;
                var input = ioData = InputZ180(oldPort, state, ioWaits, ref extraWaits);
                WriteMemZ180(R.HL, input, memWaits, ref extraWaits);
                R.HL = unchecked((ushort)(R.HL + direction));
                R.B--;
                R.WZ = unchecked((ushort)(oldPort + direction));
                BlockIoFlags(input, input + ((R.C + direction) & 255));
                break;
            }
            default: // OUTI / OUTD
            {
                var output = ioData = ReadMemZ180(R.HL, memWaits, ref extraWaits);
                R.HL = unchecked((ushort)(R.HL + direction));
                R.B--;
                OutputZ180(R.BC, output, state, ioWaits, ref extraWaits);
                R.WZ = unchecked((ushort)(R.BC + direction));
                BlockIoFlags(output, output + R.L);
                break;
            }
        }
        var repeat = (opcode & 0x10) != 0 && (operation >= 2 ? R.B != 0 : R.BC != 0 && (operation != 1 || (R.F & Zero) == 0));
        if (!repeat) return 12;
        R.PC = unchecked((ushort)(R.PC - 2));
        R.WZ = unchecked((ushort)(R.PC + 1));
        var flags = R.F;
        if (operation >= 2)
        {
            var k = R.B & 7;
            if ((flags & Carry) != 0)
            {
                var negativeData = (ioData & 0x80) != 0;
                var half = negativeData ? (R.B & 15) == 0 : (R.B & 15) == 15;
                flags = (byte)((flags & ~Half) | (half ? Half : 0));
                k = (R.B + (negativeData ? -1 : 1)) & 7;
            }
            if ((Sz53P(k) & Parity) == 0) flags ^= Parity;
        }
        Flags((flags & ~(X | Y)) | ((R.PC >> 8) & (X | Y)));
        return 14;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Add16Z180(int p, PrefixFamily family)
    {
        var a = Pair(2, family);
        var b = Pair(p, family);
        var result = a + b;
        R.WZ = unchecked((ushort)(a + 1));
        SetPair(2, family, (ushort)result);
        Flags((R.F & (Sign | Zero | Parity)) | ((result >> 8) & (X | Y))
            | (((a ^ b ^ result) >> 8) & Half) | (result > 65535 ? Carry : 0));
    }

    private readonly struct InterfacePagedPortHandler(IPagedPortHandler handler) : IPagedPortHandler
    {
        public bool CanAccess(ushort port, bool write) => handler.CanAccess(port, write);
        public byte Read(ushort port) => handler.Read(port);
        public void Write(ushort port, byte value) => handler.Write(port, value);
    }

    internal IBus InternalBus => bus;

    internal int RunPagedZ180Interface(PagedMemory pages, long tStatesLimit, int maxInstructions, IPagedPortHandler ownPort) =>
        RunPagedZ180(pages, tStatesLimit, maxInstructions, new InterfacePagedPortHandler(ownPort));

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private int RunPagedZ180<TPort>(PagedMemory pages, long tStatesLimit, int maxInstructions, TPort ownPort)
        where TPort : struct, IPagedPortHandler
    {
        var state = z180!;
        if (Halted || state.Sleeping || nmiPending || IntLine || state.HasPendingInternalInterrupt) return 0;

        var count = 0;
        var prevPages = pagedMemory;
        pagedMemory = pages;
        try
        {
            while (count < maxInstructions)
            {
                if (Halted || state.Sleeping || nmiPending || IntLine || state.HasPendingInternalInterrupt) break;
                if (TStates + LongestPlain >= tStatesLimit) break;

                var pc = R.PC;
                var op = pages.Read(pc);
                if (op is 0x76 or 0xDB or 0xD3) break;
                if (op == 0xED)
                {
                    var e = pages.Read(unchecked((ushort)(pc + 1)));
                    if (e is 0x76 or 0x83 or 0x8B or 0x93 or 0x9B or 0xA2 or 0xA3 or 0xAA or 0xAB or 0xB2 or 0xB3 or 0xBA or 0xBB) break;
                    if (e is 0x00 or 0x08 or 0x10 or 0x18 or 0x20 or 0x28 or 0x30 or 0x38
                          or 0x01 or 0x09 or 0x11 or 0x19 or 0x21 or 0x29 or 0x39 or 0x74)
                    {
                        var port = e == 0x74 ? (ushort)R.C : (ushort)pages.Read(unchecked((ushort)(pc + 2)));
                        if (!state.IsInternalIoPort(port)) break;
                    }
                    else if (e is >= 0x40 and <= 0x7F && (e & 7) <= 1 && e is not (0x70 or 0x71))
                    {
                        var isWrite = (e & 7) == 1;
                        if (!state.IsInternalIoPort(R.BC))
                        {
                            if (!ownPort.CanAccess(R.BC, isWrite)) break;
                            // Execute allowed external IN r,(C) / OUT (C),r through ownPort with exact Z180 timing.
                            lastLdAiOrR = false;
                            R.Q = 0;
                            R.R = (byte)((R.R & 0x80) | ((R.R + 2) & 0x7f));
                            R.PC = unchecked((ushort)(pc + 2));
                            var y = (e >> 3) & 7;
                            int cycles;
                            if (isWrite)
                            {
                                ownPort.Write(R.BC, ReadBaseReg(y));
                                R.WZ = unchecked((ushort)(R.BC + 1));
                                cycles = 10 + state.IoWaitStates + 2 * state.MemoryWaitStates;
                            }
                            else
                            {
                                var val = ownPort.Read(R.BC);
                                WriteBaseReg(y, val);
                                Flags((R.F & Carry) | Sz53P(val));
                                R.WZ = unchecked((ushort)(R.BC + 1));
                                cycles = 9 + state.IoWaitStates + 2 * state.MemoryWaitStates;
                            }
                            if (eiDelay > 0) eiDelay--;
                            cycles += state.StepCycleStealDma(bus);
                            TStates += cycles;
                            state.TickTimers(cycles);
                            count++;
                            continue;
                        }
                    }
                }
                StepZ180();
                count++;
            }
        }
        finally
        {
            pagedMemory = prevPages;
        }
        return count;
    }
}
