; ===========================================================================
; ramstat.asm -- RAMSTAT.COM, report the paged M: RAM drive and its free space
;
; What it is:  a CP/M command with no arguments. It asks the paged-RAM
;              hardware whether it is present, then counts the free blocks of
;              the M: RAM drive in the BIOS allocation vector (ALV) and prints
;              "M: PRESENT" and "M: FREE n/1024", or "M: ABSENT". It counts the
;              ALV as the BDOS last built it; it does not log M: in first.
; Builds:      RAMSTAT.COM, assembled by src/HostShared/CpmUtilitiesImages.cs
;              (Hc2000.Asm) onto the CP/M utilities disks HC2000-UTIL.DSK and
;              HC2000-UTIL-8M.DSK.
; Runs on:     extended HC2000 with paged RAM, on CP/M 2.2 booted with the
;              paged-RAM BIOS (ram.paged.asm), which places the M: ALV at
;              0xDB34; loads at ORG 0x0100 (CP/M TPA).
; Interface:   CP/M transient, no arguments. Reads port 0x7CFD (paged-RAM M:
;              transfer/status) and the 128-byte ALV at 0xDB34-0xDBB3. BDOS at
;              0x0005: 2 = console output, 9 = print string. Owns its stack
;              (SP = 0x7EF0, saving the CCP's SP).
; Provenance:  house code (hc2000-emu). Moved here from
;              bios/src/hc2000/upgrade/ramstat.asm by hc2000-asmlib-extensions;
;              the move and these comments are proven not to change a single
;              assembled byte.
; ===========================================================================
;
; RAMSTAT.COM: report whether the paged M: RAM drive is present and how
; many of its 1024 blocks are free. Free is a zero bit in the BIOS ALV.
; The shared libraries (src-library/shared), found on the search path of a
; build for a target: hc build --target hc2000-v2, or hc asm --target.
    INCLUDE "bdos/1/bdos.inc"
    INCLUDE "console/1/console.inc"

ORG 0x0100

; Alv: the M: drive's allocation vector, at the address the paged-RAM BIOS
; gives in the M: DPH: 128 bytes, one bit per 4 KB block, 1024 blocks
; (DSM = 1023). A set bit is a block in use (directory or file data).
; Present: the exact value port 0x7CFD reads when the paged-RAM M: transfer
; port exists (bit 6 set), no transfer is armed (bit 0 clear) and the paging
; control is not locked (bit 5 clear). A machine without it reads another
; value (normally 0xFF).
Alv     EQU 0xDB34
Present EQU 0x40

; Entry from the CCP. The program saves the CCP's stack pointer and runs on
; its own stack below 0x7F00; every exit restores it before the final RET, so
; the tool returns to the CP/M prompt on the drive and user it started from
; (before this fix, the final RET unwound the tool's own CALL return
; addresses, or the word left at 0x7EF0 - 0x0000 on a fresh machine - instead
; of returning to the CCP).
; IN A,(C) with BC = 0x7CFD puts the full 16-bit port number on the bus.
    LD (OldSp),SP
    LD SP,0x7EF0
    LD BC,0x7CFD
    IN A,(C)
    CP Present
    JR Z,HaveM
    LD DE,Absent
    CALL Print
    LD SP,(OldSp)
    RET
HaveM:
    LD DE,Here
    CALL Print
; Count the zero bits of the 128 ALV bytes into BC. RRA eight times moves
; each of the byte's original bits through carry in turn (the bits rotated
; in at the top are never tested).
    LD HL,Alv
    LD BC,0
    LD D,128
Byte:
    LD A,(HL)
    LD E,8
Bit:
    RRA
    JR C,Used
    INC BC
Used:
    DEC E
    JR NZ,Bit
    INC HL
    DEC D
    JR NZ,Byte
; Print "M: FREE ", the count in decimal, then "/1024".
    LD DE,Free
    CALL Print
    CALL DecBC
    LD DE,Of
    CALL Print
    LD SP,(OldSp)
    RET

; DecBC: print BC (0..1024) in decimal through BDOS 2, leading zeros
; suppressed, the units digit always printed. Clobbers A, BC, DE, HL.
; Print BC as decimal, no leading zeros. BC is 0..1024.
DecBC:
    LD HL,1000
    CALL Digit
    LD HL,100
    CALL Digit
    LD HL,10
    CALL Digit
    LD A,C
    ADD A,48
    LD E,A
    LD C,C_WRITE
    CALL BDOS
    RET
; Digit: one decimal digit of BC for the power of ten in HL.
;   In:   HL = divisor (1000, 100 or 10), BC = value, carry clear (the first
;         SBC HL,DE also subtracts the carry flag; the BDOS calls before
;         each Digit call are relied on to leave it clear).
;   Out:  BC = remainder, HL = divisor; the digit is printed unless it is a
;         leading zero (Lead = 0 and digit = 0). Clobbers A, DE.
; HL = divisor (never zero), BC = dividend (0..1024). Every digit here is 0..9.
; On return BC holds the remainder and HL the divisor.
Digit:
    PUSH HL
    POP DE
    PUSH BC
    POP HL
    LD A,255
; Repeated subtraction: A counts how many times DE fits into HL. On the
; borrow, ADD HL,DE undoes the last subtraction and HL is the remainder.
DigSub:
    INC A
    SBC HL,DE
    JR NC,DigSub
    JR Z,DigZero
    OR A
    ADD HL,DE
    JR DigStore
DigZero:
    INC A
    LD HL,0
    JR DigStore
; Store the digit, move the remainder to BC and the divisor back to HL, and
; keep both on the stack across the BDOS call.
DigStore:
    LD (Dig),A
    PUSH HL
    POP BC
    PUSH DE
    POP HL
    PUSH BC
    PUSH HL
    LD A,(Dig)
    OR A
    JR NZ,DigHas
    LD A,(Lead)
    OR A
    JR NZ,DigHas
    POP HL
    POP BC
    RET
DigHas:
    LD A,1
    LD (Lead),A
    LD A,(Dig)
    ADD A,48
    LD E,A
    LD C,C_WRITE
    CALL BDOS
    POP HL
    POP BC
    RET

; Print: BDOS 9 (print string), DE = text ending in '$'. Clobbers A, BC, DE, HL.
    CONSOLE_PRINT_CODE Print

; Lead: set once a nonzero digit has been printed. Dig: the current digit.
Lead:
    DB 0
Dig:
    DB 0
; The CCP's stack pointer, saved on entry and restored before every exit.
OldSp:
    DW 0
; Messages for BDOS 9, each ending in '$' (36); the numbers are ASCII codes:
; Here = "M: PRESENT", Absent = "M: ABSENT", Free = "M: FREE ",
; Of = "/1024" with CR LF.
Here:
    DB 77,58,32,80,82,69,83,69,78,84,13,10,36
Absent:
    DB 77,58,32,65,66,83,69,78,84,13,10,36
Free:
    DB 77,58,32,70,82,69,69,32,36
Of:
    DB 47,49,48,50,52,13,10,36

    ASSERT $ < 0x8000
