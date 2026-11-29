; ===========================================================================
; bdos.sys.asm -- BDOS.SYS: the paged BDOS of system v2 (hc2000-v2-system)
;
; What it is:  the full workstation's BDOS as a file on C:, loaded at the first
;              boot into page BdosPage and run from the window behind the
;              common stub (bdos.stub.inc): the supplied CP/M 2.2 BDOS
;              (bdos.core.inc) built with BdosPaged, then the stub's image,
;              then the calls run from the page as the BDOS is (115, the X2
;              VGA console's mode).
; Builds:      BDOS.SYS on the workstation's C:, the page image from 0x8000.
; Runs on:     hc2000-v2-full-workstation-v1, loaded by its boot hook.
; Provenance:  house code (hc2000-emu) around the supplied BDOS.
; ===========================================================================
INCLUDE "v2.layout.inc"
BdosPaged EQU 1
ORG BdosPageBase
    DB "BDOS2",BdosVersion
ASSERT $ == BdosBase
INCLUDE "bdos.core.inc"
ASSERT $ <= StubImageAt
    DEFS StubImageAt-$,0
PHASE StubBase
INCLUDE "bdos.stub.inc"
DEPHASE
ASSERT StubEnd <= StubLimit
    DEFS BdosExtrasAt-$,0
INCLUDE "vga.inc"
INCLUDE "vga.set.inc"
; BdosVideo: call 115 (StubVideo opens the window), E = the mode 0-2 to switch
; the card's console to (cleared, bright green on black, CON: on it), A = 0;
; E = 4, the card shows the ULA's own picture and CON: goes back to the HC
; screen, A = 0; E = 0xFF, A = the mode it is in (4: the ULA); E = 0x10-0x12,
; the console's font 0-2 (FONT, hc2000-x2-font: 8x8, 8x16, 4x8), the console
; laid out again in its cell and cleared, CON: on the card, A = 0; E = 0xFE,
; A = the font in use. A = 0xFF without the card or for another E (3 among
; them: programs probe with it).
BdosVideo:
    CALL VgaFind
    LD A,0xFF
    RET NZ
    LD A,E
    INC A
    LD A,(VgaMode)
    RET Z
    LD A,E
    CP 0xFE
    JR Z,BdosVideoFontIs
    CP 0x10
    JR C,BdosVideoMode
    CP 0x13
    LD A,0xFF
    RET NC
    LD A,E
    SUB 0x10
    LD (VgaFontByte),A
    LD HL,VgaFontFrame
    CALL VgaSend
    CALL VgaToConsole
    XOR A
    RET
; The font in use, from the mode receipt's cell (bytes 12 and 13): 4 wide is
; FONT 2, 16 tall FONT 1, else FONT 0.
BdosVideoFontIs:
    LD BC,VgaSelector
    LD A,VgaModeReceipt
    OUT (C),A
    LD D,12
BdosVideoFontSkip:
    IN A,(C)
    DEC D
    JR NZ,BdosVideoFontSkip
    IN A,(C)
    CP 4
    LD A,2
    RET Z
    IN A,(C)
    CP 16
    LD A,1
    RET Z
    XOR A
    RET
BdosVideoMode:
    CP VgaUlaMode
    JR Z,BdosVideoUla
    CP 3
    LD A,0xFF
    RET NC
    LD A,E
    CALL VgaConsole
    CALL VgaToConsole
    XOR A
    RET
BdosVideoUla:
    CALL VgaToUla
    XOR A
    RET
ASSERT $ <= BdosExtrasLimit
    DEFS BdosExtrasLimit-$,0
