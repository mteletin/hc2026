namespace Hc2000.Z80;

/// <summary>
/// Zilog Z180 / Hitachi HD64180 (UM0050) exact instruction T-state tables and illegal-opcode checks.
/// </summary>
internal static class Z180Timings
{
    /// <summary>
    /// Base opcode T-states (0x00..0xFF) for Z180 (not-taken timing for conditional branches/calls/returns).
    /// Prefix bytes 0xCB/0xDD/0xED/0xFD hold 0 and are handled by their respective tables.
    /// </summary>
    public static readonly byte[] BaseNotTaken = BuildBase(taken: false);

    /// <summary>Base opcode T-states when a conditional branch/call/return is taken.</summary>
    public static readonly byte[] BaseTaken = BuildBase(taken: true);

    /// <summary>CB opcode T-states (0 means illegal -> TRAP on Z180, i.e., CB 30..37 SLL).</summary>
    public static readonly byte[] Cb = BuildCb();

    /// <summary>True if a DD/FD prefixed opcode is legal on Z180 (false triggers TRAP).</summary>
    public static readonly bool[] IndexLegal = BuildIndexLegal();

    /// <summary>DD/FD prefixed opcode T-states (0 means illegal -> TRAP).</summary>
    public static readonly byte[] Index = BuildIndex();

    /// <summary>True if a DDCB/FDCB opcode is legal on Z180 (false triggers TRAP).</summary>
    public static readonly bool[] IndexCbLegal = BuildIndexCbLegal();

    /// <summary>DDCB/FDCB opcode T-states (0 means illegal -> TRAP).</summary>
    public static readonly byte[] IndexCb = BuildIndexCb();

    /// <summary>ED opcode T-states (non-repeating / final iteration; 0 means illegal -> TRAP).</summary>
    public static readonly byte[] Ed = BuildEd();

    /// <summary>ED repeating opcode T-states (when loop repeats).</summary>
    public static readonly byte[] EdRepeat = BuildEdRepeat();

    private static byte[] BuildBase(bool taken)
    {
        var t = new byte[256];
        for (var op = 0; op < 256; op++)
        {
            if (op is 0xCB or 0xDD or 0xED or 0xFD) { t[op] = 0; continue; }
            var x = op >> 6;
            var y = (op >> 3) & 7;
            var z = op & 7;
            var p = y >> 1;
            var q = y & 1;

            if (x == 0)
            {
                t[op] = z switch
                {
                    0 => y switch
                    {
                        0 => 3, // NOP
                        1 => 4, // EX AF,AF'
                        2 => (byte)(taken ? 9 : 7), // DJNZ e
                        3 => 8, // JR e
                        _ => (byte)(taken ? 8 : 6) // JR cc,e
                    },
                    1 => (byte)(q == 0 ? 9 : 7), // LD dd,nn (9) / ADD HL,ss (7)
                    2 => y switch
                    {
                        0 or 2 => 7, // LD (BC/DE),A
                        1 or 3 => 6, // LD A,(BC/DE)
                        4 => 16,     // LD (nn),HL
                        5 => 15,     // LD HL,(nn)
                        6 => 13,     // LD (nn),A
                        _ => 12      // LD A,(nn)
                    },
                    3 => 4, // INC/DEC ss
                    4 or 5 => (byte)(y == 6 ? 10 : 4), // INC/DEC (HL) (10) / r (4)
                    6 => (byte)(y == 6 ? 9 : 6), // LD (HL),n (9) / LD r,n (6)
                    _ => (byte)(y == 4 ? 4 : 3) // DAA (4), RLCA/RRCA/RLA/RRA/CPL/SCF/CCF (3)
                };
            }
            else if (x == 1)
            {
                t[op] = op == 0x76 ? (byte)3 // HALT
                    : y == 6 ? (byte)7       // LD (HL),r
                    : z == 6 ? (byte)6       // LD r,(HL)
                    : (byte)4;               // LD r,r'
            }
            else if (x == 2)
            {
                t[op] = (byte)(z == 6 ? 6 : 4); // ALU A,(HL) (6) / ALU A,r (4)
            }
            else
            {
                t[op] = z switch
                {
                    0 => (byte)(taken ? 10 : 5), // RET cc
                    1 => q == 0 ? (byte)9 : (byte)(p switch // POP qq (9)
                    {
                        0 => 9, // RET
                        1 => 3, // EXX
                        2 => 3, // JP (HL)
                        _ => 4  // LD SP,HL
                    }),
                    2 => (byte)(taken ? 9 : 6), // JP cc,nn
                    3 => y switch
                    {
                        0 => 9,  // JP nn
                        2 => 10, // OUT (n),A
                        3 => 9,  // IN A,(n)
                        4 => 16, // EX (SP),HL
                        5 => 3,  // EX DE,HL
                        6 or 7 => 3, // DI / EI
                        _ => 0
                    },
                    4 => (byte)(taken ? 16 : 6), // CALL cc,nn
                    5 => (byte)(q == 0 ? 11 : 16), // PUSH qq (11) / CALL nn (16)
                    6 => 6, // ALU A,n
                    _ => 11 // RST p
                };
            }
        }
        return t;
    }

    private static byte[] BuildCb()
    {
        var t = new byte[256];
        for (var op = 0; op < 256; op++)
        {
            var x = op >> 6;
            var y = (op >> 3) & 7;
            var z = op & 7;
            if (x == 0 && y == 6) { t[op] = 0; continue; } // SLL (CB 30..37) -> TRAP on Z180!
            t[op] = x == 1
                ? (byte)(z == 6 ? 9 : 6)   // BIT b,(HL) = 9, BIT b,r = 6
                : (byte)(z == 6 ? 13 : 7); // ROT/RES/SET (HL) = 13, r = 7
        }
        return t;
    }

    private static bool[] BuildIndexLegal()
    {
        var legal = new bool[256];
        // Legal DD/FD opcodes per Zilog Z180 UM0050 (no IXH/IXL/IYH/IYL undocumented ops!)
        legal[0x09] = true; // ADD IX,BC
        legal[0x19] = true; // ADD IX,DE
        legal[0x21] = true; // LD IX,nn
        legal[0x22] = true; // LD (nn),IX
        legal[0x23] = true; // INC IX
        legal[0x29] = true; // ADD IX,IX
        legal[0x2A] = true; // LD IX,(nn)
        legal[0x2B] = true; // DEC IX
        legal[0x34] = true; // INC (IX+d)
        legal[0x35] = true; // DEC (IX+d)
        legal[0x36] = true; // LD (IX+d),n
        legal[0x39] = true; // ADD IX,SP
        // LD r,(IX+d): 46,4E,56,5E,66,6E,7E
        legal[0x46] = legal[0x4E] = legal[0x56] = legal[0x5E] = legal[0x66] = legal[0x6E] = legal[0x7E] = true;
        // LD (IX+d),r: 70..75, 77
        legal[0x70] = legal[0x71] = legal[0x72] = legal[0x73] = legal[0x74] = legal[0x75] = legal[0x77] = true;
        // ALU A,(IX+d): 86,8E,96,9E,A6,AE,B6,BE
        legal[0x86] = legal[0x8E] = legal[0x96] = legal[0x9E] = legal[0xA6] = legal[0xAE] = legal[0xB6] = legal[0xBE] = true;
        legal[0xE1] = true; // POP IX
        legal[0xE3] = true; // EX (SP),IX
        legal[0xE5] = true; // PUSH IX
        legal[0xE9] = true; // JP (IX)
        legal[0xF9] = true; // LD SP,IX
        // CB is handled as DDCB/FDCB prefix, not here.
        return legal;
    }

    private static byte[] BuildIndex()
    {
        var t = new byte[256];
        t[0x09] = t[0x19] = t[0x29] = t[0x39] = 10; // ADD IX,pp
        t[0x21] = 12; // LD IX,nn
        t[0x22] = 19; // LD (nn),IX
        t[0x23] = t[0x2B] = 7; // INC/DEC IX
        t[0x2A] = 18; // LD IX,(nn)
        t[0x34] = t[0x35] = 18; // INC/DEC (IX+d)
        t[0x36] = 15; // LD (IX+d),n
        t[0x46] = t[0x4E] = t[0x56] = t[0x5E] = t[0x66] = t[0x6E] = t[0x7E] = 14; // LD r,(IX+d)
        t[0x70] = t[0x71] = t[0x72] = t[0x73] = t[0x74] = t[0x75] = t[0x77] = 15; // LD (IX+d),r
        t[0x86] = t[0x8E] = t[0x96] = t[0x9E] = t[0xA6] = t[0xAE] = t[0xB6] = t[0xBE] = 14; // ALU (IX+d)
        t[0xE1] = 12; // POP IX
        t[0xE3] = 19; // EX (SP),IX
        t[0xE5] = 14; // PUSH IX
        t[0xE9] = 6;  // JP (IX)
        t[0xF9] = 7;  // LD SP,IX
        return t;
    }

    private static bool[] BuildIndexCbLegal()
    {
        var legal = new bool[256];
        for (var op = 0; op < 256; op++)
        {
            var x = op >> 6;
            var y = (op >> 3) & 7;
            var z = op & 7;
            // Only z == 6 forms are legal on Z180, and SLL (x==0, y==6) is illegal.
            if (z == 6 && !(x == 0 && y == 6)) legal[op] = true;
        }
        return legal;
    }

    private static byte[] BuildIndexCb()
    {
        var t = new byte[256];
        for (var op = 0; op < 256; op++)
        {
            if (!IndexCbLegal[op]) continue;
            var x = op >> 6;
            t[op] = (byte)(x == 1 ? 13 : 17); // BIT b,(IX+d) = 13, ROT/RES/SET (IX+d) = 17
        }
        return t;
    }

    private static byte[] BuildEd()
    {
        var t = new byte[256];
        // Z180 IN0 r,(n): ED 00/08/10/18/20/28/30/38
        t[0x00] = t[0x08] = t[0x10] = t[0x18] = t[0x20] = t[0x28] = t[0x30] = t[0x38] = 12;
        // Z180 OUT0 (n),r: ED 01/09/11/19/21/29/39
        t[0x01] = t[0x09] = t[0x11] = t[0x19] = t[0x21] = t[0x29] = t[0x39] = 13;
        // Z180 TST r / TST (HL) / TST n / TSTIO n
        t[0x04] = t[0x0C] = t[0x14] = t[0x1C] = t[0x24] = t[0x2C] = t[0x3C] = 7;
        t[0x34] = 10;
        t[0x64] = 9;
        t[0x74] = 12;
        // Z180 MLT BC/DE/HL/SP
        t[0x4C] = t[0x5C] = t[0x6C] = t[0x7C] = 17;
        // Z180 SLP
        t[0x76] = 8;
        // Z180 OTIM / OTDM / OTIMR / OTDMR
        t[0x83] = t[0x8B] = t[0x93] = t[0x9B] = 14;
        // Standard Z80 ED instructions on Z180 (documented subset only; undocumented -> 0 -> TRAP!)
        t[0x40] = t[0x48] = t[0x50] = t[0x58] = t[0x60] = t[0x68] = t[0x78] = 9;  // IN r,(C)
        t[0x41] = t[0x49] = t[0x51] = t[0x59] = t[0x61] = t[0x69] = t[0x79] = 10; // OUT (C),r
        t[0x42] = t[0x52] = t[0x62] = t[0x72] = 10; // SBC HL,ss
        t[0x4A] = t[0x5A] = t[0x6A] = t[0x7A] = 10; // ADC HL,ss
        t[0x43] = t[0x53] = t[0x63] = t[0x73] = 19; // LD (nn),dd
        t[0x4B] = t[0x5B] = t[0x6B] = t[0x7B] = 18; // LD dd,(nn)
        t[0x44] = 6;  // NEG
        t[0x45] = 12; // RETN
        t[0x4D] = 12; // RETI
        t[0x46] = t[0x56] = t[0x5E] = 6; // IM 0/1/2
        t[0x47] = t[0x4F] = t[0x57] = t[0x5F] = 6; // LD I/R,A / LD A,I/R
        t[0x67] = t[0x6F] = 16; // RRD / RLD
        // Block transfer / compare / I/O (non-repeating / final iteration)
        t[0xA0] = t[0xA1] = t[0xA2] = t[0xA3] = 12;
        t[0xA8] = t[0xA9] = t[0xAA] = t[0xAB] = 12;
        t[0xB0] = t[0xB1] = t[0xB2] = t[0xB3] = 12;
        t[0xB8] = t[0xB9] = t[0xBA] = t[0xBB] = 12;
        return t;
    }

    private static byte[] BuildEdRepeat()
    {
        var t = (byte[])Ed.Clone();
        t[0x93] = t[0x9B] = 16; // OTIMR / OTDMR repeat
        t[0xB0] = t[0xB1] = t[0xB2] = t[0xB3] = 14; // LDIR/CPIR/INIR/OTIR repeat
        t[0xB8] = t[0xB9] = t[0xBA] = t[0xBB] = 14; // LDDR/CPDR/INDR/OTDR repeat
        return t;
    }
}
