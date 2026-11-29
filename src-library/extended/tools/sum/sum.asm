; ===========================================================================
; sum.asm -- SUM.COM, print a file's size and a 16-bit checksum of its bytes
;
; What it is:  a CP/M command, "SUM NAME.EXT". It reads the file record by
;              record and prints "SUM: rrrr RECORDS bbbbbb BYTES ssss" (all
;              hex): the number of 128-byte records, the size in bytes
;              (records * 128, as CP/M 2.2 keeps no byte length) and the sum
;              of every byte mod 65536. Used to check that a file arrived
;              intact (the host computes the same sum over the same bytes).
; Builds:      SUM.COM, assembled by src/HostShared/CpmUtilitiesImages.cs
;              (Hc2000.Asm) onto the CP/M utilities disks HC2000-UTIL.DSK and
;              HC2000-UTIL-8M.DSK.
; Runs on:     any HC2000 CP/M 2.2 (BDOS calls only, no BIOS or ports); loads
;              at ORG 0x0100 (CP/M TPA).
; Interface:   CP/M transient: the CCP-parsed default FCB at 0x005C and the
;              tail length at 0x0080. BDOS at 0x0005: 2 = console output,
;              9 = print string, 15 = open file, 20 = read sequential,
;              26 = set DMA address. Owns its stack (SP = 0x7EF0,
;              saving the CCP's SP) and a 128-byte record buffer at 0x0400-0x047F.
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/sum.asm by hc2000-asmlib-extensions;
;              the move and these comments are proven not to change a single
;              assembled byte.
; ===========================================================================
;
; SUM.COM: report a file's size in 128-byte records and in bytes (each as
; hex), and the 16-bit checksum of its contents (the sum of every content
; byte mod 65536, printed as four hex digits). With no argument it prints a
; one-line usage, and for a missing file a clear message. Always returns to CP/M.
;
; CP/M 2.2 contract (verified against the DRI CP/M 2.2 manual CH5 and the
; in-repo mfmt.asm, which reads a file back with OPEN then READ SEQUENTIAL):
; the CCP leaves the first argument in the FCB at 0x5C and the argument count in
; (0x80). OPEN (function 15, DE = FCB) opens an existing file, returns A=255
; (0xFF) if it is not found and A=0..3 when it is open and ready. SetDMA (26)
; moves the record buffer away from the FCB, then READ SEQUENTIAL (function 20)
; walks every 128-byte record, crossing extents inside CP/M, returning A=0 on
; success and a nonzero value when it stops (1 at end-of-file, 2/3/4 on error).
; The shared libraries (src-library/shared), found on the search path of a
; build for a target: hc build --target hc2000-v2, or hc asm --target.
    INCLUDE "bdos/1/bdos.inc"
    INCLUDE "console/1/console.inc"

ORG 0x0100

Buffer      EQU 0x0400    ; fixed DMA (mfmt's proven page), not COM-relative

; Entry from the CCP. The program saves the CCP's stack pointer and runs on
; its own stack below 0x7F00; every exit restores it before the final RET, so
; the tool returns to the CP/M prompt on the drive and user it started from
; (before this fix, the final RET unwound the tool's own CALL return
; addresses, or the word left at 0x7EF0 - 0x0000 on a fresh machine - instead
; of returning to the CCP).
; (0x0080) is the length of the command tail in bytes: zero = no file named.
    LD (OldSp),SP
    LD SP,0x7EF0
    LD A,(CPM_TAIL)
    OR A
    JP Z,Usage
; BDOS 15 (open file) on the FCB the CCP filled from the first argument.
; The extent and current-record fields are used as the CCP left them.
    LD DE,CPM_FCB
    LD C,F_OPEN
    CALL BDOS
    CP 0xFF
    JP Z,FileMissing     ; A=255: file not found (mfmt.asm pattern, manual CH5)
    JP ReadSetup         ; A=0..3: open and ready to read
ReadSetup:
    LD DE,Buffer
    LD C,F_DMAOFF
    CALL BDOS
; Clear the 16-bit checksum, the 16-bit record count and the 24-bit byte
; count (all little-endian bytes in the variables below).
    LD A,0
    LD (SumLo),A
    LD (SumHi),A
    LD (RecLo),A
    LD (RecHi),A
    LD (BytLo),A
    LD (BytMid),A
    LD (BytHi),A
; ReadLoop: BDOS 20 (read sequential) puts the next 128-byte record at
; Buffer and moves on, across extents. A = 0: a record was read; A = 1: end
; of file; anything else is a read error.
ReadLoop:
    LD DE,CPM_FCB
    LD C,F_READ
    CALL BDOS
    OR A
    JP Z,ReadOk
    CP 1
    JP Z,Result      ; A=1: end of file
    LD DE,ReadErrTxt ; A=2/3/4: read error
    CALL Print
    LD SP,(OldSp)
    RET
; ReadOk: add the 128 bytes of the record to the checksum (low byte with
; carry into the high byte).
ReadOk:
    LD HL,Buffer
    LD B,128
ByteSum:
    LD A,(SumLo)
    ADD A,(HL)
    LD (SumLo),A
    JP NC,SumNoCarry
    LD A,(SumHi)
    INC A
    LD (SumHi),A
SumNoCarry:
    INC HL
    DJNZ ByteSum
    ; Rec += 1 (binary, 16-bit)
    LD A,(RecLo)
    ADD A,1
    LD (RecLo),A
    LD A,(RecHi)
    ADC A,0
    LD (RecHi),A
    ; Byt += 128 (binary, 24-bit)
    LD A,(BytLo)
    ADD A,0x80
    LD (BytLo),A
    LD A,(BytMid)
    ADC A,0
    LD (BytMid),A
    LD A,(BytHi)
    ADC A,0
    LD (BytHi),A
    JP ReadLoop
; Result: "SUM: " rrrr " RECORDS " bbbbbb " BYTES " ssss CR LF, each value
; printed high byte first, two hex digits per byte.
Result:
    LD DE,Pfx
    CALL Print
    LD A,(RecHi)
    CALL HexPair
    LD A,(RecLo)
    CALL HexPair
    LD DE,RecsTxt
    CALL Print
    LD A,(BytHi)
    CALL HexPair
    LD A,(BytMid)
    CALL HexPair
    LD A,(BytLo)
    CALL HexPair
    LD DE,BytesTxt
    CALL Print
    LD A,(SumHi)
    CALL HexPair
    LD A,(SumLo)
    CALL HexPair
    LD DE,CrLf
    CALL Print
    LD SP,(OldSp)
    RET
; FileMissing: "SUM: FILE NOT FOUND". Usage: "SUM: NO NAME (SUM NAME.EXT)".
FileMissing:
    LD DE,NotFound
    CALL Print
    LD SP,(OldSp)
    RET
Usage:
    LD DE,UsageTxt
    CALL Print
    LD SP,(OldSp)
    RET

; Print: string at DE (CR LF 36-terminated), BDOS 9 (print string).
    CONSOLE_PRINT_CODE Print

; HexPair: byte in A as two hex digits, high nibble first.
HexPair:
    PUSH AF
    RRCA
    RRCA
    RRCA
    RRCA
    AND 0x0F
    CALL HexDigit
    POP AF
    AND 0x0F
    CALL HexDigit
    RET
; HexDigit: A = 0..15 printed as '0'..'9' or 'A'..'F' (ASCII 0x30-0x39,
; 0x41-0x46) through BDOS 2. Clobbers A, BC, DE, HL.
HexDigit:
    ADD A,0x30
    CP 0x3A
    JR C,HexOut
    ADD A,7
HexOut:
    LD E,A
    LD C,C_WRITE
    CALL BDOS
    RET

; Variables: the checksum (SumLo/SumHi), record count (RecLo/RecHi) and
; byte count (BytLo/BytMid/BytHi).
SumLo:    DB 0
SumHi:    DB 0
RecLo:    DB 0
RecHi:    DB 0
BytLo:    DB 0
BytMid:   DB 0
BytHi:    DB 0
; The CCP's stack pointer, saved on entry and restored before every exit.
OldSp:    DW 0
; Messages for BDOS 9, each ending in '$' (36); the numbers are ASCII codes:
; Pfx = "SUM: ", RecsTxt = " RECORDS ", BytesTxt = " BYTES ",
; UsageTxt = "SUM: NO NAME (SUM NAME.EXT)", NotFound = "SUM: FILE NOT FOUND",
; ReadErrTxt = "SUM: REA@ ERROR" (as stored: byte 64 is '@', where 'D' = 68
; was evidently meant), CrLf = CR LF.
Pfx:      DB 83,85,77,58,32,36
RecsTxt:  DB 32,82,69,67,79,82,68,83,32,36
BytesTxt: DB 32,66,89,84,69,83,32,36
UsageTxt: DB 83,85,77,58,32,78,79,32,78,65,77,69,32,40,83,85,77,32,78,65,77,69,46,69,88,84,41,13,10,36
NotFound: DB 83,85,77,58,32,70,73,76,69,32,78,79,84,32,70,79,85,78,68,13,10,36
ReadErrTxt:DB 83,85,77,58,32,82,69,65,64,32,69,82,82,79,82,13,10,36
    CONSOLE_CRLF_TEXT CrLf

; The program is far smaller than this bound; it must also stay below the
; buffer at 0x0400, which this ASSERT does not check.
    ASSERT $ < 0x8000
