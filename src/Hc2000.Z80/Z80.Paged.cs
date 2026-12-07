using System.Runtime.CompilerServices;

namespace Hc2000.Z80;

/// <summary>
/// A run of plain instructions over attached pages (<see cref="AttachPages"/>), for a host that runs a core's private
/// instructions in stretches (the expansion's compute-unit bursts, hc2000-fast-emulation / hc2000-3d-real-time). Each
/// instruction is bit-for-bit identical to <see cref="Step"/> on an uncontended, non-observing bus with no interrupt to
/// take; memory and allowed local ports bypass virtual <see cref="IBus"/> dispatch.
/// </summary>
public sealed partial class Z80
{
    /// <summary>The longest instruction is 23 T-states; each DD/FD prefix before it adds 4.</summary>
    private const int LongestPlain = 23, PrefixCost = 4, MostPrefixes = 8;

    private readonly struct DelegatePagedPortHandler(Func<ushort, bool, bool> predicate, IBus bus) : IPagedPortHandler
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool CanAccess(ushort port, bool write) => predicate(port, write);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public byte Read(ushort port) => bus.In(port);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Write(ushort port, byte value) => bus.Out(port, value);
    }

    /// <summary>
    /// Runs instructions until <paramref name="maxInstructions"/> have run, or before the first that must not run here:
    /// HALT; IN A,(n), OUT (n),A, block I/O; IN r,(C) or OUT (C),r on a port <paramref name="ownPort"/> refuses; a
    /// longer DD/FD chain than any program needs; or one that could reach <paramref name="tStatesLimit"/>.
    /// </summary>
    public int RunPaged(long tStatesLimit, int maxInstructions, Func<ushort, bool, bool> ownPort) =>
        RunPaged(tStatesLimit, maxInstructions, new DelegatePagedPortHandler(ownPort, bus));

    /// <summary>
    /// Generic struct-specialized overload of <see cref="RunPaged(long, int, Func{ushort, bool, bool})"/> so the JIT
    /// devirtualizes and inlines local port checks and accesses directly inside the burst loop.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public int RunPaged<TPort>(long tStatesLimit, int maxInstructions, TPort ownPort)
        where TPort : struct, IPagedPortHandler
    {
        var pages = pagedMemory ?? throw new InvalidOperationException("Attach the pages first.");
        if (frontierActive || fastMemory is not null || m1Bus is not null || !fastNoContend)
            throw new InvalidOperationException("A paged run needs an uncontended, non-observing bus.");
        if (z180 is not null) return RunPagedZ180(pages, tStatesLimit, maxInstructions, ownPort);
        if (ez80 is not null) return RunPagedEz80(pages, tStatesLimit, maxInstructions, ownPort);
        if (Halted || nmiPending || IntLine) return 0;

        var count = 0;
        while (count < maxInstructions)
        {
            var pc = R.PC;
            var opcode = pages.Read(pc);
            if (opcode is not (0xdd or 0xfd or 0xed or 0xcb))
            {
                if (opcode is 0x76 or 0xdb or 0xd3) break;
                if (TStates + LongestPlain >= tStatesLimit) break;
                lastLdAiOrR = false;
                var previousQ = R.Q;
                R.Q = 0;
                TStates += 4;
                R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
                R.PC = unchecked((ushort)(pc + 1));
                if (opcode != 0) ExecutePagedBase(pages, opcode, previousQ);
                if (eiDelay > 0) eiDelay--;
                count++;
                continue;
            }

            if (opcode == 0xcb)
            {
                if (TStates + LongestPlain >= tStatesLimit) break;
                var cb = pages.Read(unchecked((ushort)(pc + 1)));
                lastLdAiOrR = false;
                R.Q = 0;
                TStates += 8;
                R.R = (byte)((R.R & 0x80) | ((R.R + 2) & 0x7f));
                R.PC = unchecked((ushort)(pc + 2));
                ExecutePagedCb(pages, cb);
                if (eiDelay > 0) eiDelay--;
                count++;
                continue;
            }

            if (opcode == 0xed)
            {
                var e = pages.Read(unchecked((ushort)(pc + 1)));
                if (e is >= 0x40 and <= 0x7f && (e & 7) <= 1 && !ownPort.CanAccess(R.BC, (e & 7) == 1)) break;
                if (e is 0xa2 or 0xa3 or 0xaa or 0xab or 0xb2 or 0xb3 or 0xba or 0xbb) break;
                if (TStates + LongestPlain >= tStatesLimit) break;

                // Tight multi-byte loop for LDIR (ED B0) and LDDR (ED B8) with exact per-step stop checks.
                if (e is 0xb0 or 0xb8)
                {
                    var dir = e == 0xb0 ? 1 : -1;
                    while (R.BC != 1)
                    {
                        lastLdAiOrR = false;
                        TStates += 21;
                        R.R = (byte)((R.R & 0x80) | ((R.R + 2) & 0x7f));
                        var moved = pages.Read(R.HL);
                        pages.Write(R.DE, moved);
                        R.HL = unchecked((ushort)(R.HL + dir));
                        R.DE = unchecked((ushort)(R.DE + dir));
                        R.BC--;
                        R.PC = pc;
                        R.WZ = unchecked((ushort)(pc + 1));
                        Flags((R.F & (Sign | Zero | Carry)) | Parity | ((pc >> 8) & (X | Y)));
                        if (eiDelay > 0) eiDelay--;
                        if (++count >= maxInstructions || TStates + LongestPlain >= tStatesLimit) return count;
                    }
                    lastLdAiOrR = false;
                    TStates += 16;
                    R.R = (byte)((R.R & 0x80) | ((R.R + 2) & 0x7f));
                    var lastByte = pages.Read(R.HL);
                    pages.Write(R.DE, lastByte);
                    R.HL = unchecked((ushort)(R.HL + dir));
                    R.DE = unchecked((ushort)(R.DE + dir));
                    R.BC = 0;
                    R.PC = unchecked((ushort)(pc + 2));
                    var sum = R.A + lastByte;
                    Flags((R.F & (Sign | Zero | Carry)) | (sum & X) | ((sum & 2) << 4));
                    if (eiDelay > 0) eiDelay--;
                    count++;
                    continue;
                }

                lastLdAiOrR = false;
                R.Q = 0;
                TStates += 8;
                R.R = (byte)((R.R & 0x80) | ((R.R + 2) & 0x7f));
                R.PC = unchecked((ushort)(pc + 2));
                ExecutePagedEd(pages, ref ownPort, e);
                if (eiDelay > 0) eiDelay--;
                count++;
                continue;
            }

            // Single DD / FD fast path (common IX / IY instructions without chained prefixes or DDCB/FDCB).
            var op2 = pages.Read(unchecked((ushort)(pc + 1)));
            if (op2 is not (0xdd or 0xfd or 0xed or 0xcb or 0x76 or 0xdb or 0xd3))
            {
                if (TStates + LongestPlain + PrefixCost >= tStatesLimit) break;
                lastLdAiOrR = false;
                R.Q = 0;
                TStates += 8;
                R.R = (byte)((R.R & 0x80) | ((R.R + 2) & 0x7f));
                R.PC = unchecked((ushort)(pc + 2));
                ExecutePagedIndex(pages, opcode == 0xdd, op2);
                if (eiDelay > 0) eiDelay--;
                count++;
                continue;
            }

            // Rare path: DDCB / FDCB, chained DD/FD, or DD/FD before ED/HALT/IN/OUT.
            var prefixes = 0;
            var at = pc;
            var op = opcode;
            while (op is 0xdd or 0xfd)
            {
                if (++prefixes > MostPrefixes) return count;
                at = unchecked((ushort)(at + 1));
                op = pages.Read(at);
            }
            if (op is 0x76 or 0xdb or 0xd3) break;
            if (op == 0xed)
            {
                var e = pages.Read(unchecked((ushort)(at + 1)));
                if (e is >= 0x40 and <= 0x7f && (e & 7) <= 1 && !ownPort.CanAccess(R.BC, (e & 7) == 1)) break;
                if (e is 0xa2 or 0xa3 or 0xaa or 0xab or 0xb2 or 0xb3 or 0xba or 0xbb) break;
            }
            if (TStates + LongestPlain + PrefixCost * prefixes >= tStatesLimit) break;
            lastLdAiOrR = false;
            var prevQ = R.Q;
            R.Q = 0;
            TStates += 4;
            R.R = (byte)((R.R & 0x80) | ((R.R + 1) & 0x7f));
            R.PC = unchecked((ushort)(pc + 1));
            ExecutePrefix(opcode, prevQ);
            if (eiDelay > 0) eiDelay--;
            count++;
        }
        return count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte PagedRead(PagedMemory pages, ushort address)
    {
        TStates += 3;
        return pages.Read(address);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PagedWrite(PagedMemory pages, ushort address, byte value)
    {
        TStates += 3;
        pages.Write(address, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte PagedImm(PagedMemory pages)
    {
        TStates += 3;
        var pc = R.PC;
        R.PC = unchecked((ushort)(pc + 1));
        return pages.Read(pc);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ushort PagedWordImm(PagedMemory pages)
    {
        TStates += 6;
        var pc = R.PC;
        R.PC = unchecked((ushort)(pc + 2));
        return pages.ReadWord(pc);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PagedPush(PagedMemory pages, ushort value)
    {
        TStates += 6;
        var sp = unchecked((ushort)(R.SP - 1));
        pages.Write(sp, (byte)(value >> 8));
        sp = unchecked((ushort)(sp - 1));
        R.SP = sp;
        pages.Write(sp, (byte)value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ushort PagedPop(PagedMemory pages)
    {
        TStates += 6;
        var sp = R.SP;
        R.SP = unchecked((ushort)(sp + 2));
        return pages.ReadWord(sp);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte ReadBaseReg(int code) => code switch
    {
        0 => R.B, 1 => R.C, 2 => R.D, 3 => R.E, 4 => R.H, 5 => R.L, _ => R.A
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteBaseReg(int code, byte value)
    {
        switch (code)
        {
            case 0: R.B = value; break;
            case 1: R.C = value; break;
            case 2: R.D = value; break;
            case 3: R.E = value; break;
            case 4: R.H = value; break;
            case 5: R.L = value; break;
            default: R.A = value; break;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AddHl(ushort b)
    {
        var a = R.HL;
        var result = a + b;
        TStates += 7;
        R.WZ = unchecked((ushort)(a + 1));
        R.HL = (ushort)result;
        Flags((R.F & (Sign | Zero | Parity)) | ((result >> 8) & (X | Y))
            | (((a ^ b ^ result) >> 8) & Half) | (result > 65535 ? Carry : 0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ExecutePagedCb(PagedMemory pages, byte opcode)
    {
        var x = opcode >> 6;
        var y = (opcode >> 3) & 7;
        var z = opcode & 7;
        if (z == 6)
        {
            var address = R.HL;
            var value = PagedRead(pages, address);
            TStates += 1;
            if (x == 1)
            {
                var tested = value & (1 << y);
                Flags((R.F & Carry) | Half | ((R.WZ >> 8) & (X | Y)) | (tested == 0 ? Zero | Parity : 0) | (y == 7 && tested != 0 ? Sign : 0));
                return;
            }
            var result = x switch { 0 => Rotate(y, value), 2 => (byte)(value & ~(1 << y)), _ => (byte)(value | (1 << y)) };
            PagedWrite(pages, address, result);
            return;
        }
        var reg = ReadBaseReg(z);
        if (x == 1)
        {
            var tested = reg & (1 << y);
            Flags((R.F & Carry) | Half | (reg & (X | Y)) | (tested == 0 ? Zero | Parity : 0) | (y == 7 && tested != 0 ? Sign : 0));
            return;
        }
        WriteBaseReg(z, x switch { 0 => Rotate(y, reg), 2 => (byte)(reg & ~(1 << y)), _ => (byte)(reg | (1 << y)) });
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ExecutePagedEd<TPort>(PagedMemory pages, ref TPort ownPort, byte opcode)
        where TPort : struct, IPagedPortHandler
    {
        var x = opcode >> 6;
        if (x == 1)
        {
            var y = (opcode >> 3) & 7;
            var z = opcode & 7;
            switch (z)
            {
                case 0:
                {
                    var port = R.BC;
                    TStates += 1;
                    var value = ownPort.Read(port);
                    TStates += 3;
                    if (y != 6) WriteBaseReg(y, value);
                    Flags((R.F & Carry) | Sz53P(value));
                    R.WZ = unchecked((ushort)(port + 1));
                    return;
                }
                case 1:
                {
                    var port = R.BC;
                    var value = y == 6 ? (byte)0 : ReadBaseReg(y);
                    TStates += 1;
                    ownPort.Write(port, value);
                    TStates += 3;
                    R.WZ = unchecked((ushort)(port + 1));
                    return;
                }
                case 2:
                {
                    var p = y >> 1;
                    var sub = (y & 1) == 0;
                    var a = R.HL;
                    var b = p switch { 0 => R.BC, 1 => R.DE, 2 => R.HL, _ => R.SP };
                    var c = R.F & Carry;
                    var result = sub ? a - b - c : a + b + c;
                    var overflow = sub ? (a ^ b) & (a ^ result) & 0x8000 : ~(a ^ b) & (a ^ result) & 0x8000;
                    TStates += 7;
                    R.WZ = unchecked((ushort)(a + 1));
                    R.HL = (ushort)result;
                    Flags(((result >> 8) & (Sign | X | Y)) | (R.HL == 0 ? Zero : 0)
                        | (((a ^ b ^ result) >> 8) & Half) | (overflow != 0 ? Parity : 0)
                        | ((result & 0x10000) != 0 ? Carry : 0) | (sub ? Subtract : 0));
                    return;
                }
                case 3:
                {
                    var p = y >> 1;
                    var address = PagedWordImm(pages);
                    if ((y & 1) == 0)
                    {
                        var value = p switch { 0 => R.BC, 1 => R.DE, 2 => R.HL, _ => R.SP };
                        PagedWrite(pages, address, (byte)value);
                        PagedWrite(pages, unchecked((ushort)(address + 1)), (byte)(value >> 8));
                    }
                    else
                    {
                        var low = PagedRead(pages, address);
                        var word = (ushort)(low | (PagedRead(pages, unchecked((ushort)(address + 1))) << 8));
                        switch (p)
                        {
                            case 0: R.BC = word; break;
                            case 1: R.DE = word; break;
                            case 2: R.HL = word; break;
                            default: R.SP = word; break;
                        }
                    }
                    R.WZ = unchecked((ushort)(address + 1));
                    return;
                }
                case 4:
                {
                    var v = R.A;
                    R.A = 0;
                    Alu(2, v);
                    return;
                }
                default:
                    ExecuteEd(new DecoderKey(PrefixFamily.ED, opcode));
                    return;
            }
        }
        if (x == 2)
        {
            var y = (opcode >> 3) & 7;
            var z = opcode & 7;
            if (y >= 4 && z < 4) ExecuteBlock(new DecoderKey(PrefixFamily.ED, opcode));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ExecutePagedIndex(PagedMemory pages, bool isIx, byte opcode)
    {
        var x = opcode >> 6;
        var y = (opcode >> 3) & 7;
        var z = opcode & 7;
        if (x == 1)
        {
            // LD r,(IX+d) or LD (IX+d),r (the hottest indexed operations in 3D geometry/span code)
            if (z == 6)
            {
                var disp = (sbyte)PagedImm(pages);
                TStates += 5;
                var addr = R.WZ = unchecked((ushort)((isIx ? R.IX : R.IY) + disp));
                WriteBaseReg(y, PagedRead(pages, addr));
                return;
            }
            if (y == 6)
            {
                var disp = (sbyte)PagedImm(pages);
                TStates += 5;
                var addr = R.WZ = unchecked((ushort)((isIx ? R.IX : R.IY) + disp));
                PagedWrite(pages, addr, ReadBaseReg(z));
                return;
            }
        }
        else if (x == 2 && z == 6)
        {
            var disp = (sbyte)PagedImm(pages);
            TStates += 5;
            var addr = R.WZ = unchecked((ushort)((isIx ? R.IX : R.IY) + disp));
            Alu(y, PagedRead(pages, addr));
            return;
        }
        else if (opcode == 0x21)
        {
            var w = PagedWordImm(pages);
            if (isIx) R.IX = w; else R.IY = w;
            return;
        }
        else if (opcode == 0x23)
        {
            TStates += 2;
            if (isIx) R.IX = unchecked((ushort)(R.IX + 1)); else R.IY = unchecked((ushort)(R.IY + 1));
            return;
        }
        else if (opcode == 0x2b)
        {
            TStates += 2;
            if (isIx) R.IX = unchecked((ushort)(R.IX - 1)); else R.IY = unchecked((ushort)(R.IY - 1));
            return;
        }
        else if (opcode == 0xe5)
        {
            TStates += 1;
            PagedPush(pages, isIx ? R.IX : R.IY);
            return;
        }
        else if (opcode == 0xe1)
        {
            var w = PagedPop(pages);
            if (isIx) R.IX = w; else R.IY = w;
            return;
        }
        else if (opcode == 0x36)
        {
            var disp = (sbyte)PagedImm(pages);
            var addr = R.WZ = unchecked((ushort)((isIx ? R.IX : R.IY) + disp));
            var val = PagedImm(pages);
            TStates += 2;
            PagedWrite(pages, addr, val);
            return;
        }
        ExecuteBase(new DecoderKey(isIx ? PrefixFamily.DD : PrefixFamily.FD, opcode), previousQ: 0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ExecutePagedBase(PagedMemory pages, byte opcode, byte previousQ)
    {
        switch (opcode)
        {
            case 0x01: R.BC = PagedWordImm(pages); return;
            case 0x02: { var addr = R.BC; PagedWrite(pages, addr, R.A); R.WZ = (ushort)((R.A << 8) | ((addr + 1) & 0xff)); return; }
            case 0x03: TStates += 2; R.BC = unchecked((ushort)(R.BC + 1)); return;
            case 0x04: R.B = IncDec(R.B, false); return;
            case 0x05: R.B = IncDec(R.B, true); return;
            case 0x06: R.B = PagedImm(pages); return;
            case 0x07: ExecuteAccumulatorMisc(0, previousQ); return;
            case 0x08: (R.AF, R.AFShadow) = (R.AFShadow, R.AF); return;
            case 0x09: AddHl(R.BC); return;
            case 0x0a: { var addr = R.BC; R.A = PagedRead(pages, addr); R.WZ = unchecked((ushort)(addr + 1)); return; }
            case 0x0b: TStates += 2; R.BC = unchecked((ushort)(R.BC - 1)); return;
            case 0x0c: R.C = IncDec(R.C, false); return;
            case 0x0d: R.C = IncDec(R.C, true); return;
            case 0x0e: R.C = PagedImm(pages); return;
            case 0x0f: ExecuteAccumulatorMisc(1, previousQ); return;
            case 0x10: { TStates += 1; R.B--; var disp = (sbyte)PagedImm(pages); if (R.B != 0) { TStates += 5; R.PC = R.WZ = unchecked((ushort)(R.PC + disp)); } return; }
            case 0x11: R.DE = PagedWordImm(pages); return;
            case 0x12: { var addr = R.DE; PagedWrite(pages, addr, R.A); R.WZ = (ushort)((R.A << 8) | ((addr + 1) & 0xff)); return; }
            case 0x13: TStates += 2; R.DE = unchecked((ushort)(R.DE + 1)); return;
            case 0x14: R.D = IncDec(R.D, false); return;
            case 0x15: R.D = IncDec(R.D, true); return;
            case 0x16: R.D = PagedImm(pages); return;
            case 0x17: ExecuteAccumulatorMisc(2, previousQ); return;
            case 0x18: { var disp = (sbyte)PagedImm(pages); TStates += 5; R.PC = R.WZ = unchecked((ushort)(R.PC + disp)); return; }
            case 0x19: AddHl(R.DE); return;
            case 0x1a: { var addr = R.DE; R.A = PagedRead(pages, addr); R.WZ = unchecked((ushort)(addr + 1)); return; }
            case 0x1b: TStates += 2; R.DE = unchecked((ushort)(R.DE - 1)); return;
            case 0x1c: R.E = IncDec(R.E, false); return;
            case 0x1d: R.E = IncDec(R.E, true); return;
            case 0x1e: R.E = PagedImm(pages); return;
            case 0x1f: ExecuteAccumulatorMisc(3, previousQ); return;
            case 0x20: { var disp = (sbyte)PagedImm(pages); if ((R.F & Zero) == 0) { TStates += 5; R.PC = R.WZ = unchecked((ushort)(R.PC + disp)); } return; }
            case 0x21: R.HL = PagedWordImm(pages); return;
            case 0x22: { var addr = PagedWordImm(pages); var v = R.HL; PagedWrite(pages, addr, (byte)v); PagedWrite(pages, unchecked((ushort)(addr + 1)), (byte)(v >> 8)); R.WZ = unchecked((ushort)(addr + 1)); return; }
            case 0x23: TStates += 2; R.HL = unchecked((ushort)(R.HL + 1)); return;
            case 0x24: R.H = IncDec(R.H, false); return;
            case 0x25: R.H = IncDec(R.H, true); return;
            case 0x26: R.H = PagedImm(pages); return;
            case 0x27: ExecuteAccumulatorMisc(4, previousQ); return;
            case 0x28: { var disp = (sbyte)PagedImm(pages); if ((R.F & Zero) != 0) { TStates += 5; R.PC = R.WZ = unchecked((ushort)(R.PC + disp)); } return; }
            case 0x29: AddHl(R.HL); return;
            case 0x2a: { var addr = PagedWordImm(pages); var low = PagedRead(pages, addr); R.HL = (ushort)(low | (PagedRead(pages, unchecked((ushort)(addr + 1))) << 8)); R.WZ = unchecked((ushort)(addr + 1)); return; }
            case 0x2b: TStates += 2; R.HL = unchecked((ushort)(R.HL - 1)); return;
            case 0x2c: R.L = IncDec(R.L, false); return;
            case 0x2d: R.L = IncDec(R.L, true); return;
            case 0x2e: R.L = PagedImm(pages); return;
            case 0x2f: ExecuteAccumulatorMisc(5, previousQ); return;
            case 0x30: { var disp = (sbyte)PagedImm(pages); if ((R.F & Carry) == 0) { TStates += 5; R.PC = R.WZ = unchecked((ushort)(R.PC + disp)); } return; }
            case 0x31: R.SP = PagedWordImm(pages); return;
            case 0x32: { var addr = PagedWordImm(pages); PagedWrite(pages, addr, R.A); R.WZ = (ushort)((R.A << 8) | ((addr + 1) & 0xff)); return; }
            case 0x33: TStates += 2; R.SP = unchecked((ushort)(R.SP + 1)); return;
            case 0x34: { var addr = R.HL; var v = PagedRead(pages, addr); TStates += 1; PagedWrite(pages, addr, IncDec(v, false)); return; }
            case 0x35: { var addr = R.HL; var v = PagedRead(pages, addr); TStates += 1; PagedWrite(pages, addr, IncDec(v, true)); return; }
            case 0x36: PagedWrite(pages, R.HL, PagedImm(pages)); return;
            case 0x37: ExecuteAccumulatorMisc(6, previousQ); return;
            case 0x38: { var disp = (sbyte)PagedImm(pages); if ((R.F & Carry) != 0) { TStates += 5; R.PC = R.WZ = unchecked((ushort)(R.PC + disp)); } return; }
            case 0x39: AddHl(R.SP); return;
            case 0x3a: { var addr = PagedWordImm(pages); R.A = PagedRead(pages, addr); R.WZ = unchecked((ushort)(addr + 1)); return; }
            case 0x3b: TStates += 2; R.SP = unchecked((ushort)(R.SP - 1)); return;
            case 0x3c: R.A = IncDec(R.A, false); return;
            case 0x3d: R.A = IncDec(R.A, true); return;
            case 0x3e: R.A = PagedImm(pages); return;
            case 0x3f: ExecuteAccumulatorMisc(7, previousQ); return;
            case 0x40: return;
            case 0x41: R.B = R.C; return;
            case 0x42: R.B = R.D; return;
            case 0x43: R.B = R.E; return;
            case 0x44: R.B = R.H; return;
            case 0x45: R.B = R.L; return;
            case 0x46: R.B = PagedRead(pages, R.HL); return;
            case 0x47: R.B = R.A; return;
            case 0x48: R.C = R.B; return;
            case 0x49: return;
            case 0x4a: R.C = R.D; return;
            case 0x4b: R.C = R.E; return;
            case 0x4c: R.C = R.H; return;
            case 0x4d: R.C = R.L; return;
            case 0x4e: R.C = PagedRead(pages, R.HL); return;
            case 0x4f: R.C = R.A; return;
            case 0x50: R.D = R.B; return;
            case 0x51: R.D = R.C; return;
            case 0x52: return;
            case 0x53: R.D = R.E; return;
            case 0x54: R.D = R.H; return;
            case 0x55: R.D = R.L; return;
            case 0x56: R.D = PagedRead(pages, R.HL); return;
            case 0x57: R.D = R.A; return;
            case 0x58: R.E = R.B; return;
            case 0x59: R.E = R.C; return;
            case 0x5a: R.E = R.D; return;
            case 0x5b: return;
            case 0x5c: R.E = R.H; return;
            case 0x5d: R.E = R.L; return;
            case 0x5e: R.E = PagedRead(pages, R.HL); return;
            case 0x5f: R.E = R.A; return;
            case 0x60: R.H = R.B; return;
            case 0x61: R.H = R.C; return;
            case 0x62: R.H = R.D; return;
            case 0x63: R.H = R.E; return;
            case 0x64: return;
            case 0x65: R.H = R.L; return;
            case 0x66: R.H = PagedRead(pages, R.HL); return;
            case 0x67: R.H = R.A; return;
            case 0x68: R.L = R.B; return;
            case 0x69: R.L = R.C; return;
            case 0x6a: R.L = R.D; return;
            case 0x6b: R.L = R.E; return;
            case 0x6c: R.L = R.H; return;
            case 0x6d: return;
            case 0x6e: R.L = PagedRead(pages, R.HL); return;
            case 0x6f: R.L = R.A; return;
            case 0x70: PagedWrite(pages, R.HL, R.B); return;
            case 0x71: PagedWrite(pages, R.HL, R.C); return;
            case 0x72: PagedWrite(pages, R.HL, R.D); return;
            case 0x73: PagedWrite(pages, R.HL, R.E); return;
            case 0x74: PagedWrite(pages, R.HL, R.H); return;
            case 0x75: PagedWrite(pages, R.HL, R.L); return;
            case 0x77: PagedWrite(pages, R.HL, R.A); return;
            case 0x78: R.A = R.B; return;
            case 0x79: R.A = R.C; return;
            case 0x7a: R.A = R.D; return;
            case 0x7b: R.A = R.E; return;
            case 0x7c: R.A = R.H; return;
            case 0x7d: R.A = R.L; return;
            case 0x7e: R.A = PagedRead(pages, R.HL); return;
            case 0x7f: return;
            case 0x80: Alu(0, R.B); return;
            case 0x81: Alu(0, R.C); return;
            case 0x82: Alu(0, R.D); return;
            case 0x83: Alu(0, R.E); return;
            case 0x84: Alu(0, R.H); return;
            case 0x85: Alu(0, R.L); return;
            case 0x86: Alu(0, PagedRead(pages, R.HL)); return;
            case 0x87: Alu(0, R.A); return;
            case 0x88: Alu(1, R.B); return;
            case 0x89: Alu(1, R.C); return;
            case 0x8a: Alu(1, R.D); return;
            case 0x8b: Alu(1, R.E); return;
            case 0x8c: Alu(1, R.H); return;
            case 0x8d: Alu(1, R.L); return;
            case 0x8e: Alu(1, PagedRead(pages, R.HL)); return;
            case 0x8f: Alu(1, R.A); return;
            case 0x90: Alu(2, R.B); return;
            case 0x91: Alu(2, R.C); return;
            case 0x92: Alu(2, R.D); return;
            case 0x93: Alu(2, R.E); return;
            case 0x94: Alu(2, R.H); return;
            case 0x95: Alu(2, R.L); return;
            case 0x96: Alu(2, PagedRead(pages, R.HL)); return;
            case 0x97: Alu(2, R.A); return;
            case 0x98: Alu(3, R.B); return;
            case 0x99: Alu(3, R.C); return;
            case 0x9a: Alu(3, R.D); return;
            case 0x9b: Alu(3, R.E); return;
            case 0x9c: Alu(3, R.H); return;
            case 0x9d: Alu(3, R.L); return;
            case 0x9e: Alu(3, PagedRead(pages, R.HL)); return;
            case 0x9f: Alu(3, R.A); return;
            case 0xa0: Alu(4, R.B); return;
            case 0xa1: Alu(4, R.C); return;
            case 0xa2: Alu(4, R.D); return;
            case 0xa3: Alu(4, R.E); return;
            case 0xa4: Alu(4, R.H); return;
            case 0xa5: Alu(4, R.L); return;
            case 0xa6: Alu(4, PagedRead(pages, R.HL)); return;
            case 0xa7: Alu(4, R.A); return;
            case 0xa8: Alu(5, R.B); return;
            case 0xa9: Alu(5, R.C); return;
            case 0xaa: Alu(5, R.D); return;
            case 0xab: Alu(5, R.E); return;
            case 0xac: Alu(5, R.H); return;
            case 0xad: Alu(5, R.L); return;
            case 0xae: Alu(5, PagedRead(pages, R.HL)); return;
            case 0xaf: Alu(5, R.A); return;
            case 0xb0: Alu(6, R.B); return;
            case 0xb1: Alu(6, R.C); return;
            case 0xb2: Alu(6, R.D); return;
            case 0xb3: Alu(6, R.E); return;
            case 0xb4: Alu(6, R.H); return;
            case 0xb5: Alu(6, R.L); return;
            case 0xb6: Alu(6, PagedRead(pages, R.HL)); return;
            case 0xb7: Alu(6, R.A); return;
            case 0xb8: Alu(7, R.B); return;
            case 0xb9: Alu(7, R.C); return;
            case 0xba: Alu(7, R.D); return;
            case 0xbb: Alu(7, R.E); return;
            case 0xbc: Alu(7, R.H); return;
            case 0xbd: Alu(7, R.L); return;
            case 0xbe: Alu(7, PagedRead(pages, R.HL)); return;
            case 0xbf: Alu(7, R.A); return;
            case 0xc0: TStates += 1; if ((R.F & Zero) == 0) R.PC = R.WZ = PagedPop(pages); return;
            case 0xc1: R.BC = PagedPop(pages); return;
            case 0xc2: R.WZ = PagedWordImm(pages); if ((R.F & Zero) == 0) R.PC = R.WZ; return;
            case 0xc3: R.PC = R.WZ = PagedWordImm(pages); return;
            case 0xc4: R.WZ = PagedWordImm(pages); if ((R.F & Zero) == 0) { TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ; } return;
            case 0xc5: TStates += 1; PagedPush(pages, R.BC); return;
            case 0xc6: Alu(0, PagedImm(pages)); return;
            case 0xc7: TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ = 0x00; return;
            case 0xc8: TStates += 1; if ((R.F & Zero) != 0) R.PC = R.WZ = PagedPop(pages); return;
            case 0xc9: R.PC = R.WZ = PagedPop(pages); return;
            case 0xca: R.WZ = PagedWordImm(pages); if ((R.F & Zero) != 0) R.PC = R.WZ; return;
            case 0xcc: R.WZ = PagedWordImm(pages); if ((R.F & Zero) != 0) { TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ; } return;
            case 0xcd: R.WZ = PagedWordImm(pages); TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ; return;
            case 0xce: Alu(1, PagedImm(pages)); return;
            case 0xcf: TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ = 0x08; return;
            case 0xd0: TStates += 1; if ((R.F & Carry) == 0) R.PC = R.WZ = PagedPop(pages); return;
            case 0xd1: R.DE = PagedPop(pages); return;
            case 0xd2: R.WZ = PagedWordImm(pages); if ((R.F & Carry) == 0) R.PC = R.WZ; return;
            case 0xd4: R.WZ = PagedWordImm(pages); if ((R.F & Carry) == 0) { TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ; } return;
            case 0xd5: TStates += 1; PagedPush(pages, R.DE); return;
            case 0xd6: Alu(2, PagedImm(pages)); return;
            case 0xd7: TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ = 0x10; return;
            case 0xd8: TStates += 1; if ((R.F & Carry) != 0) R.PC = R.WZ = PagedPop(pages); return;
            case 0xd9: (R.BC, R.BCShadow) = (R.BCShadow, R.BC); (R.DE, R.DEShadow) = (R.DEShadow, R.DE); (R.HL, R.HLShadow) = (R.HLShadow, R.HL); return;
            case 0xda: R.WZ = PagedWordImm(pages); if ((R.F & Carry) != 0) R.PC = R.WZ; return;
            case 0xdc: R.WZ = PagedWordImm(pages); if ((R.F & Carry) != 0) { TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ; } return;
            case 0xde: Alu(3, PagedImm(pages)); return;
            case 0xdf: TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ = 0x18; return;
            case 0xe0: TStates += 1; if ((R.F & Parity) == 0) R.PC = R.WZ = PagedPop(pages); return;
            case 0xe1: R.HL = PagedPop(pages); return;
            case 0xe2: R.WZ = PagedWordImm(pages); if ((R.F & Parity) == 0) R.PC = R.WZ; return;
            case 0xe3:
            {
                var low = PagedRead(pages, R.SP);
                var highAddr = unchecked((ushort)(R.SP + 1));
                var high = PagedRead(pages, highAddr);
                TStates += 1;
                var old = R.HL;
                PagedWrite(pages, highAddr, (byte)(old >> 8));
                PagedWrite(pages, R.SP, (byte)old);
                TStates += 2;
                R.HL = R.WZ = (ushort)(low | (high << 8));
                return;
            }
            case 0xe4: R.WZ = PagedWordImm(pages); if ((R.F & Parity) == 0) { TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ; } return;
            case 0xe5: TStates += 1; PagedPush(pages, R.HL); return;
            case 0xe6: Alu(4, PagedImm(pages)); return;
            case 0xe7: TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ = 0x20; return;
            case 0xe8: TStates += 1; if ((R.F & Parity) != 0) R.PC = R.WZ = PagedPop(pages); return;
            case 0xe9: R.PC = R.HL; return;
            case 0xea: R.WZ = PagedWordImm(pages); if ((R.F & Parity) != 0) R.PC = R.WZ; return;
            case 0xeb: (R.DE, R.HL) = (R.HL, R.DE); return;
            case 0xec: R.WZ = PagedWordImm(pages); if ((R.F & Parity) != 0) { TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ; } return;
            case 0xee: Alu(5, PagedImm(pages)); return;
            case 0xef: TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ = 0x28; return;
            case 0xf0: TStates += 1; if ((R.F & Sign) == 0) R.PC = R.WZ = PagedPop(pages); return;
            case 0xf1: R.AF = PagedPop(pages); return;
            case 0xf2: R.WZ = PagedWordImm(pages); if ((R.F & Sign) == 0) R.PC = R.WZ; return;
            case 0xf3: R.IFF1 = R.IFF2 = false; eiDelay = 0; return;
            case 0xf4: R.WZ = PagedWordImm(pages); if ((R.F & Sign) == 0) { TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ; } return;
            case 0xf5: TStates += 1; PagedPush(pages, R.AF); return;
            case 0xf6: Alu(6, PagedImm(pages)); return;
            case 0xf7: TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ = 0x30; return;
            case 0xf8: TStates += 1; if ((R.F & Sign) != 0) R.PC = R.WZ = PagedPop(pages); return;
            case 0xf9: TStates += 2; R.SP = R.HL; return;
            case 0xfa: R.WZ = PagedWordImm(pages); if ((R.F & Sign) != 0) R.PC = R.WZ; return;
            case 0xfb: R.IFF1 = R.IFF2 = true; eiDelay = 2; return;
            case 0xfc: R.WZ = PagedWordImm(pages); if ((R.F & Sign) != 0) { TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ; } return;
            case 0xfe: Alu(7, PagedImm(pages)); return;
            case 0xff: TStates += 1; PagedPush(pages, R.PC); R.PC = R.WZ = 0x38; return;
        }
    }
}
