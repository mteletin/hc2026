; ===========================================================================
; x2.init.asm -- X2INST.COM, make the X2 VGA screen a CP/M console and printer
;
; What it is:  the opt-in installer of the X2 console upgrade. On an extended
;              HC2000 with the X2 VGA card, it copies the resident
;              (x2.resident.asm) below the CCP and hooks the supplied BIOS's
;              CONOUT, LIST and LISTST, so the IOBYTE selects the VGA screen:
;              STAT CON:=UC1: moves the console there (STAT CON:=CRT: brings
;              it back) and STAT LST:=UL1: makes it a second monitor for
;              printer output. Every other device setting keeps the supplied
;              routine. Nothing changes until X2INST runs.
; Builds:      X2INST.COM, assembled by Hc2000.Asm (the X2 guest tests put it
;              on the boot disk)
; Runs on:     extended HC2000 with the X2 card (hc2000-v2-paged-expansion-
;              x5-v1 with X2) on the supplied CP/M 2.2 BIOS; loads at ORG
;              0x0100 and returns to the CCP. It refuses, changing nothing,
;              on any other BIOS, a machine without the X2 card, a missing
;              console font, or a second run.
; Interface:   CP/M transient, no arguments. Reads the stock BIOS signature
;              and patch points, and the machine identity record through
;              src-library/shared/machineid/1/machineid.inc. Writes the
;              resident to 0xB800-0xBCFF, the vectors at 0xD30D, 0xD310 and
;              0xD32E, the warm-boot jump operand at 0xD467 and the BDOS
;              vector at 0x0006. BDOS 9 (print string).
; Provenance:  house code (hc2000-emu), written for hc2000-cpm-x2-devices.
; ===========================================================================
; The shared libraries (src-library/shared), found on the search path of a
; build for a target: hc build --target hc2000-v2, or hc asm --target.
    INCLUDE "targets.inc"
    INCLUDE "bdos/1/bdos.inc"
    INCLUDE "console/1/console.inc"

ORG 0x0100

    INCLUDE "x2.layout.inc"
    INCLUDE "machineid/1/machineid.inc"
    INCLUDE "rowwait/1/rowwait.inc"

; The resident's entry points, at fixed offsets from X2Base (its jump table).
ResidentConOut EQU X2Base+3
ResidentList   EQU X2Base+6
ResidentListSt EQU X2Base+9
ResidentResume EQU X2Base+12
ResidentReset  EQU X2Base+15
ResidentPut    EQU X2Base+18

; 1. The supplied BIOS, recognised by memory before any port is read: the
; warm-boot vector at 0x0001 (0xD303), the stock BIOS's warm-boot error text
; at 0xD3AE, and each place the upgrade patches holding exactly what the
; stock BIOS has there. An installed resident is told apart first.
    LD HL,(0x0006)
    LD DE,X2Base
    OR A
    SBC HL,DE
    LD DE,Already
    JP Z,Refuse
    LD HL,(0x0001)
    LD DE,0xD303
    OR A
    SBC HL,DE
    JP NZ,NotStock
    LD HL,(0x0006)
    LD DE,SuppliedBdos
    OR A
    SBC HL,DE
    JP NZ,NotStock
    LD HL,0xD3AE
    LD DE,WarmText
    LD B,16
    CALL Same
    JP NZ,NotStock
    LD HL,PatchPoints
    LD B,PatchCount
CheckPatch:
; Each row: the address (2 bytes), then the 3 or 4 bytes it must hold.
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD C,(HL)
    INC HL
CheckByte:
    LD A,(DE)
    CP (HL)
    JP NZ,NotStock
    INC DE
    INC HL
    DEC C
    JR NZ,CheckByte
    DJNZ CheckPatch

; 2. The X2 card, from the identity record: capability bit 7 (record byte 7,
; bit 7). Without a valid record this is not an extended HC2000.
    MACHINEID_PROBE
    JR Z,NoCard
    MACHINEID_READ Record
    JR Z,NoCard
    LD A,(Record+7)
    BIT 7,A
    JR Z,NoCard

; 3. The console font the terminal draws with: the letter A at
; Font + (0x41 - 0x20) * 8.
    LD HL,Font+(0x41-0x20)*8
    LD DE,FontA
    LD B,8
    CALL Same
    LD DE,NoFont
    JP NZ,Refuse

; 4. Install, with interrupts off so no CONOUT runs half-patched: the
; resident to 0xB800, then the vectors (operands only, the JP opcodes stay),
; the warm-boot exit and the BDOS vector.
    DI
    LD HL,Resident
    LD DE,X2Base
    LD BC,ResidentEnd-Resident
    LDIR
    LD HL,ResidentConOut
    LD (BiosConOutVector+1),HL
    LD HL,ResidentList
    LD (BiosListVector+1),HL
    LD HL,ResidentListSt
    LD (BiosListStVector+1),HL
    LD HL,ResidentResume
    LD (BiosWarmExit+2),HL
    LD HL,X2Base
    LD (0x0006),HL
    EI

; 5. Ready the VGA screen (palette, clear, home) and greet on it, then say
; on the console how to select it.
    CALL ResidentReset
    LD HL,VgaBanner
Banner:
    LD A,(HL)
    OR A
    JR Z,Banner1
    LD C,A
    PUSH HL
    CALL ResidentPut
    POP HL
    INC HL
    JR Banner
Banner1:
    LD DE,Installed
    JR Say

NoCard:
    LD DE,NeedsX2
    JR Refuse
NotStock:
    LD DE,UnknownBios
Refuse:
    CONSOLE_PRINT_CODE Say

; Same: compare B bytes at HL with B bytes at DE. Out: Z when all equal.
; Clobbers A, B, DE, HL.
Same:
    LD A,(DE)
    CP (HL)
    RET NZ
    INC DE
    INC HL
    DJNZ Same
    RET

; The places the upgrade patches, as the stock BIOS has them: CONOUT, LIST
; and LISTST jump to 0xD472, 0xD475 and 0xD478, and the warm boot ends with
; EI; JP 0xBD00 at 0xD465.
PatchCount EQU 4
PatchPoints:
    DW BiosConOutVector
    DB 3, 0xC3,BiosConOut&0xFF,BiosConOut>>8
    DW BiosListVector
    DB 3, 0xC3,BiosList&0xFF,BiosList>>8
    DW BiosListStVector
    DB 3, 0xC3,BiosListSt&0xFF,BiosListSt>>8
    DW BiosWarmExit
    DB 4, 0xFB,0xC3,Ccp&0xFF,Ccp>>8
WarmText:
    DB "WARM BOOT ERROR$"
; The letter A in the console's 4 x 8 font, rows top to bottom.
FontA:
    DB 0x02,0x05,0x05,0x07,0x05,0x05,0x00,0x00

VgaBanner:
    DB "HC2000 X2 VGA TERMINAL, 80 X 30",13,10,0
Installed:
    DB "X2INST: X2 VGA INSTALLED, 80 X 30.",13,10
    DB "STAT CON:=UC1: FOR THE CONSOLE, STAT LST:=UL1: FOR THE PRINTER.",13,10,'$'
Already:
    DB "X2INST: ALREADY INSTALLED.",13,10,'$'
UnknownBios:
    DB "X2INST: NOT THE SUPPLIED HC2000 BIOS, OR ANOTHER UPGRADE IS IN; NOTHING CHANGED.",13,10,'$'
NeedsX2:
    DB "X2INST: NO X2 VGA CARD ON THIS MACHINE; NOTHING CHANGED.",13,10,'$'
NoFont:
    DB "X2INST: THE CONSOLE FONT IS NOT AT 0xE5AC; NOTHING CHANGED.",13,10,'$'

; The identity bank's routines (machineid.inc) and the record they fill.
    MACHINEID_CODE
Record:
    DS 16

; The resident: assembled for X2Base (PHASE) but stored here in the COM;
; step 4 copies Resident..ResidentEnd to 0xB800. The ASSERTs keep the COM
; below the resident and the resident below the CCP.
Resident:
PHASE X2Base
    INCLUDE "x2.resident.asm"
    ASSERT X2End <= X2Limit
DEPHASE
ResidentEnd:
    ASSERT ResidentEnd < X2Base
    ASSERT (X2Command&0xFF) == (X2Data&0xFF)
