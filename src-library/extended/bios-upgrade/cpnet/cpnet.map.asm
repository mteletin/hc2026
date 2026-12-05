; ===========================================================================
; cpnet.map.asm -- NETMAP.COM, map a local drive letter to a server's drive
;
; What it is:  "NETMAP l n r" makes local drive l (A-P) a network drive:
;              drive r (A-P) of server n (0-255). It writes the drive's
;              entry in the SNIOS configuration table, which the requester
;              reads to route disk calls, then resets the disk system so no
;              stale drive state survives. Refuses to run when the house
;              requester is not installed.
; Builds:      NETMAP.COM (NETMAP-CANDIDATE.COM, and on HC2000-CPNET.DSK), by
;              tools/CpNetSprBuilder with cpnet.utility.inc pasted in.
; Runs on:     extended HC2000 on CP/M 2.2 after NETINST; loads at
;              ORG 0x0100 (TPA).
; Interface:   CP/M transient; arguments in the command tail, separated by
;              spaces, no colons. BDOS: 69 CP/NET get configuration table
;              address (HL = table; answered by the SNIOS CNFTBL entry),
;              13 reset disk system, 9 print string. Own 128-byte stack.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.map.asm by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Foreground disk mapping utility for the independent requester.
; 0: CP/M 2.2. tools/CpNetSprBuilder sets it to 1 for the CP/M 3 build, whose
; requester check asks the RSX NDOS3 (cpnet.utility.inc).
CpNetRsx EQU 0
ORG 0x0100
; Entry from the CCP. Parse "local server remote", each separated by at
; least one space, with nothing after; any error prints the usage line and
; leaves the configuration untouched.
NetMap:
    LD SP,MapStackTop
    CALL UtilityCheckRequester
    JP C,MapUnavailable
    CALL UtilityTail
    JP C,MapUsage
    CALL MapDrive
    JP C,MapUsage
    LD (MapLogical),A
    CALL MapSeparator
    JP C,MapUsage
    CALL UtilityNumber
    JP C,MapUsage
    LD (MapServer),A
    CALL MapSeparator
    JP C,MapUsage
    CALL MapDrive
    JP C,MapUsage
; Bit 7 marks the entry as remote; the low nibble is the server's drive.
    OR 0x80
    LD (MapRemote),A
    CALL UtilitySkipSpaces
    LD A,(HL)
    OR A
    JP NZ,MapUsage
; BDOS 69 returns HL = configuration table: byte 0 network status, byte 1
; this requester's id, then two bytes per drive A-P from byte 2. Write
; byte 1 of the entry (server id) first, then byte 0 (0x80 + remote drive).
    LD C,69
    CALL 5
    LD A,(MapLogical)
    ADD A,A
    ADD A,2
    LD E,A
    LD D,0
    ADD HL,DE
    INC HL
    LD A,(MapServer)
    LD (HL),A
    DEC HL
    LD A,(MapRemote)
    LD (HL),A
; BDOS 13 (reset disk system), then report success.
    LD C,13
    CALL 5
    LD DE,MapOk
    JR MapMessage
MapUnavailable:
    LD DE,MapNotInstalled
    JR MapMessage
MapUsage:
    LD DE,MapHelp
MapMessage:
    LD C,9
    CALL 5
    JP 0
; MapSeparator: the next character must be a space; skip all spaces.
; Carry set when it is not, or when only the end of the tail follows.
MapSeparator:
    LD A,(HL)
    CP ' '
    JR NZ,MapBad
    JP UtilitySkipSpaces
; MapDrive: skip spaces, take one letter A-P (AND 0xDF folds lower case),
; return carry clear, A = 0-15 and HL past the letter; carry set otherwise.
MapDrive:
    CALL UtilitySkipSpaces
    LD A,(HL)
    AND 0xDF
    CP 'A'
    JR C,MapBad
    CP 'P'+1
    JR NC,MapBad
    SUB 'A'
    INC HL
    OR A
    RET
MapBad:
    SCF
    RET
; The parsed arguments: local drive 0-15, server id, 0x80 + remote drive.
MapLogical: DB 0
MapServer: DB 0
MapRemote: DB 0
MapOk: DB "MAPPING SET; DISK SYSTEM RESET",13,10,'$'
MapHelp: DB "USE NETMAP local-drive server-id remote-drive",13,10,'$'
MapNotInstalled: DB "CP/NET NOT INSTALLED",13,10,'$'
INCLUDE "cpnet.utility.inc"
MapStack: DEFS 128,0
MapStackTop:
