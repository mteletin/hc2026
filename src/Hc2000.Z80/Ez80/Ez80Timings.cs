namespace Hc2000.Z80;

/// <summary>
/// Zilog eZ80 (UM0077) pipelined instruction cycle counts (~3-4x higher IPC than NMOS Z80).
/// Values are base Z80-mode cycle counts; ADL-mode 24-bit immediates and 3-byte stack/memory
/// transfers add +1 cycle per extra memory byte accessed.
/// </summary>
internal static class Ez80Timings
{
    public const int PrefixCycle = 1;
    public const int HaltCycle = 2;
    public const int SleepCycle = 2;

    // Base opcode cycles in Z80 mode (taken branches/calls use conditional extras in executor).
    public static readonly byte[] Base = BuildBase();
    public static readonly byte[] Cb = BuildCb();

    private static byte[] BuildBase()
    {
        var t = new byte[256];
        for (var op = 0; op < 256; op++)
        {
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
                        0 => 1, // NOP
                        1 => 1, // EX AF,AF'
                        2 => 3, // DJNZ (not taken=3, taken=4)
                        3 => 3, // JR e
                        _ => 2, // JR cc,e (not taken=2, taken=3)
                    },
                    1 => q == 0 ? (byte)3 : (byte)1, // LD rr,nn (3/4) | ADD HL,rr (1!)
                    2 => p switch
                    {
                        0 => 2, // LD (BC),A / LD A,(BC)
                        1 => 2, // LD (DE),A / LD A,(DE)
                        2 => 5, // LD (nn),HL / LD HL,(nn) (5/7)
                        _ => 4, // LD (nn),A / LD A,(nn) (4/5)
                    },
                    3 => 1, // INC/DEC rr (1!)
                    4 or 5 => y == 6 ? (byte)3 : (byte)1, // INC/DEC (HL)=3, r=1
                    6 => y == 6 ? (byte)3 : (byte)2, // LD (HL),n=3, LD r,n=2
                    _ => 1, // RLCA/RRCA/RLA/RRA/DAA/CPL/SCF/CCF
                };
            }
            else if (x == 1)
            {
                t[op] = op == 0x76 ? (byte)2 : (y == 6 || z == 6 ? (byte)2 : (byte)1);
            }
            else if (x == 2)
            {
                t[op] = z == 6 ? (byte)2 : (byte)1; // ALU A,(HL)=2, ALU A,r=1
            }
            else
            {
                t[op] = z switch
                {
                    0 => 2, // RET cc (not taken=2, taken=5/6)
                    1 => q == 0 ? (byte)3 : (byte)(p switch
                    {
                        0 => 4, // RET (4/5)
                        1 => 1, // EXX
                        2 => 3, // JP (HL)
                        _ => 1, // LD SP,HL
                    }),
                    2 => 4, // JP cc,nn
                    3 => y switch
                    {
                        0 => 4, // JP nn
                        2 or 3 => 3, // OUT (n),A / IN A,(n)
                        4 => 5, // EX (SP),HL
                        5 => 1, // EX DE,HL
                        6 or 7 => 1, // DI / EI
                        _ => 1,
                    },
                    4 => 4, // CALL cc,nn (not taken=4, taken=6/7)
                    5 => q == 0 ? (byte)3 : (byte)6, // PUSH=3/4, CALL=6/7
                    6 => 2, // ALU A,n
                    _ => 5, // RST p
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
            var isMem = (op & 7) == 6;
            var isBit = (op & 0xC0) == 0x40;
            t[op] = isMem ? (isBit ? (byte)3 : (byte)4) : (byte)2;
        }
        return t;
    }
}
