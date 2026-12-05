; ===========================================================================
; cpnet.utility.inc -- shared helpers for the NETLOGIN and NETMAP commands
;
; What it is:  the small pieces both CP/NET utilities need: a check that the
;              house requester (NDOS, signature "HCNR" ABI 1) is really
;              installed, so that CP/NET-only BDOS functions are never sent
;              to a stock BDOS; command-tail setup; space skipping; and a
;              decimal 0-255 number parser.
; Builds:      included by cpnet.login.asm (NETLOGIN.COM) and cpnet.map.asm
;              (NETMAP.COM), built by tools/CpNetSprBuilder.
; Runs on:     extended HC2000 on CP/M 2.2 after NETINST; an include with
;              no ORG of its own.
; Interface:   every routine reports failure with carry set (see each one).
;              Reads page zero only: 0x0006 (BDOS entry address) and the
;              command tail at 0x0080. No BDOS calls, no state of its own.
;              The including file sets CpNetRsx: 0 for CP/M 2.2, 1 for the
;              CP/M 3 build (the requester check asks the RSX, BDOS 60).
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/cpnet.utility.inc by
;              hc2000-asmlib-extensions; the move and these comments are
;              proven not to change a single assembled byte.
; ===========================================================================
;
; Utility argument parsing and installed independent-requester identification.
; UtilityCheckRequester: carry clear when the BDOS entry published at
; 0x0006 is the house requester: its address lies in 0x8000-0xBCFF (below
; the SNIOS at 0xBD00), it starts with JP, and bytes 9-13 are "HCNR",1.
; With the stock BDOS (0x0006 -> 0xC506) carry is set. Clobbers AF, B, DE,
; HL.
IF CpNetRsx
; Under CP/M 3 (CpNetRsx = 1: the NETLOGIN and NETMAP of cpnet3) the
; requester is the RSX NDOS3: BDOS 60 with its RSX function (0x4E) answers
; A = 0; with no NDOS3 in the chain the BDOS answers A = 0xFF. Carry as
; above. Clobbers AF, BC, DE, HL.
UtilityCheckRequester:
    LD C,60
    LD DE,UtilityRsxBlock
    CALL 5
    OR A
    RET Z
UtilityBad:
    SCF
    RET
UtilityRsxBlock: DB 0x4E,0
ELSE
UtilityCheckRequester:
    LD HL,(6)
    LD A,H
    CP 0x80
    JR C,UtilityBad
    CP 0xBD
    JR NC,UtilityBad
    LD A,(HL)
    CP 0xC3
    JR NZ,UtilityBad
    LD DE,9
    ADD HL,DE
    LD DE,UtilitySignature
    LD B,5
UtilityCheckByte:
    LD A,(DE)
    CP (HL)
    JR NZ,UtilityBad
    INC HL
    INC DE
    DJNZ UtilityCheckByte
    OR A
    RET
UtilityBad:
    SCF
    RET
UtilitySignature: DB "HCNR",1
ENDIF
; UtilityTail: (0x0080) = tail length, text at 0x0081. A length of 127 or
; more is refused (carry); otherwise the tail gets a 0 terminator and HL
; is returned at its first non-space. Carry comes from UtilitySkipSpaces:
; it is also set when that character is below ' ', so an empty tail (only
; the terminator left) returns carry too. Clobbers AF, DE, HL.
UtilityTail:
    LD A,(0x80)
    CP 127
    JR NC,UtilityBad
    LD E,A
    LD D,0
    LD HL,0x81
    ADD HL,DE
    LD (HL),0
    LD HL,0x81
; UtilitySkipSpaces: advance HL over ' '. Returns A = the first other
; character, carry set if it is below ' ' (for example the 0 terminator).
UtilitySkipSpaces:
    LD A,(HL)
    CP ' '
    RET NZ
    INC HL
    JR UtilitySkipSpaces
; HL points to decimal digits; return carry on missing or value above 255.
; In:  HL in the tail. Skips spaces, then reads decimal digits up to the
;      first non-digit. Out: carry clear, A = value, HL at that non-digit;
;      carry set for no digits or a value above 255. Clobbers BC, DE.
UtilityNumber:
    CALL UtilitySkipSpaces
    LD B,0
    LD C,0
UtilityDigit:
    LD A,(HL)
    CP '0'
    JR C,UtilityNumberEnd
    CP '9'+1
    JR NC,UtilityNumberEnd
    SUB '0'
    LD E,A
; Overflow guard before value = value * 10 + digit: fine while value < 25;
; at exactly 25 only digits 0-5 (250-255) still fit.
    LD A,C
    CP 25
    JR C,UtilityAccumulate
    JR NZ,UtilityBad
    LD A,E
    CP 6
    JR NC,UtilityBad
    LD A,C
UtilityAccumulate:
    ADD A,A
    LD D,A
    ADD A,A
    ADD A,A
    ADD A,D
    ADD A,E
    LD C,A
    INC B
    INC HL
    JR UtilityDigit
UtilityNumberEnd:
    LD A,B
    OR A
    JR Z,UtilityBad
    LD A,C
    OR A
    RET
