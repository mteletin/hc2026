; ===========================================================================
; x2.layout.inc -- addresses and ports shared by X2INST and the X2 resident
;
; What it is:  the fixed addresses the X2 console upgrade agrees on: where the
;              resident lives, the supplied BIOS entries it hooks and keeps,
;              the HC2000 font it draws with, and the X2 card's ports and
;              terminal geometry.
; Builds:      no bytes of its own (EQUs only); included by x2.init.asm, whose
;              PHASE 0xB800 block also includes x2.resident.asm
; Runs on:     extended HC2000 with the X2 VGA card (profile
;              hc2000-v2-paged-expansion-x5-v1 with X2) on the supplied CP/M
;              2.2 BIOS; position-independent include
; Interface:   symbols only
; Provenance:  house code (hc2000-emu), written for hc2000-cpm-x2-devices.
; ===========================================================================
;
; Memory map: the resident sits in common RAM just below the CCP (0xBD00).
; X2INST points the BDOS vector at 0x0006 to X2Base, whose first instruction
; is a jump to the supplied BDOS, so a program's TPA ends below the resident.
;   B800-BCFF  resident: BDOS forwarder, hooks, terminal, frames, stack
X2Base   EQU 0xB800
X2Limit  EQU 0xBD00

; The supplied BIOS (stock HC2000 CP/M 2.2, base 0xD300). The three jump
; table vectors the upgrade takes over, the routines they pointed at (kept
; for every other device), and the warm boot's last jump (EI at 0xD465, then
; JP 0xBD00 into the CCP), whose operand at 0xD467 the upgrade re-points so
; each warm boot protects the resident again.
BiosConOutVector EQU 0xD30C
BiosListVector   EQU 0xD30F
BiosListStVector EQU 0xD32D
BiosConOut       EQU 0xD472
BiosList         EQU 0xD475
BiosListSt       EQU 0xD478
BiosWarmExit     EQU 0xD465
Ccp              EQU 0xBD00
SuppliedBdos     EQU 0xC506

; The IOBYTE in page zero: bits 0-1 CON:, 2-3 RDR:, 4-5 PUN:, 6-7 LST:.
; Field value 3 is UC1: for CON: and UL1: for LST:, the two the upgrade adds.
Iobyte   EQU 0x0003

; The console's 4x8 font in RAM (the CP/M ROM's font, copied there by the
; boot): 8 bytes per character from space (0x20), one row per byte in the
; low four bits, bit 3 the leftmost pixel.
Font     EQU 0xE5AC

; The X2 card (ports decoded on all 16 bits): writing 1 to the command port
; opens a frame, bytes written to the data port fill it, 2 submits it.
; Reading the command port: bit 0 the engine is busy, bit 1 a frame is open.
X2Command EQU 0x759D
X2Data    EQU 0x769D

; The terminal: 320 x 240 pixels of 4 x 8 characters.
Columns  EQU 80
Rows     EQU 30
; Palette indices for the paper and the ink.
Paper    EQU 0
Ink      EQU 1
