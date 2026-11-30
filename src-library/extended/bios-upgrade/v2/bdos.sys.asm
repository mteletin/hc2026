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
; A = the font in use; E = 0x20-0x24, the card's pointer (the mouse driver,
; hc2000-mouse-cursor-driver, below). A = 0xFF without the card or for
; another E (3 among them: programs probe with it).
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
    CP 0x20
    JP NC,BdosPointer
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

; The mouse driver (hc2000-mouse-cursor-driver): the card's pointer, which
; follows the mouse by itself, run from here so it costs the TPA nothing.
; What crosses with the program goes through its DMA (BDOS 26), which the
; window may hide, by way of StubText. D = the call's byte (DE's high half).
; E = 0x20: the state, 18 bytes to the DMA: x, y, column, row (words), the
;   buttons (bit 0 left, 1 right, 2 middle), the wheel's notches since the
;   last 0x20, the flags (bit 0 shown, 1 follows the mouse), the shape, the
;   hot spot's x and y, the picture's width and height (words); A = the
;   buttons.
; E = 0x21: the flags from D (3 shows it following the mouse, 2 hides it).
; E = 0x22: the built-in shape D (0 arrow, 1 hand, 2 text beam, 3 cross,
;   4 busy).
; E = 0x23: the program's own shape, 66 bytes at the DMA: 16 rows of four
;   bytes, two bits a pixel from the left (0 the picture through, 1 black,
;   2 white, 3 inverted), then the hot spot's x and y (0-15).
; E = 0x24: the pointer to x, y (words at the DMA), a pixel of the picture.
; A = 0, or 0xFF for another E or D.
BdosPointer:
    SUB 0x20
    JP Z,BdosPointerState
    LD DE,(StubDe)
    DEC A
    JR Z,BdosPointerFlags
    DEC A
    JR Z,BdosPointerShape
    DEC A
    JR Z,BdosPointerOwn
    DEC A
    LD A,0xFF
    RET NZ
    LD BC,4
    CALL BdosPointerIn
    LD HL,StubText
    LD DE,PointerPlaceXY
    LD BC,4
    LDIR
    LD HL,PointerPlaceFrame
    LD D,12
    JR BdosPointerSend
BdosPointerFlags:
    LD A,D
    CP 4
    LD A,0xFF
    RET NC
    LD A,D
    LD (PointerFlagsByte),A
    LD HL,PointerFlagsFrame
    LD D,9
    JR BdosPointerSend
BdosPointerShape:
    LD A,D
    CP 5
    LD A,0xFF
    RET NC
    LD A,D
    LD (PointerShapeByte),A
    LD HL,PointerShapeFrame
    LD D,9
BdosPointerSend:
    CALL VgaSendD
    XOR A
    RET
BdosPointerOwn:
    LD BC,66
    CALL BdosPointerIn
    LD HL,StubText
    XOR A
BdosPointerRows:
    LD (PointerRowsFirst),A
    LD DE,PointerRowsData
    LD BC,16
    LDIR
    PUSH HL
    LD HL,PointerRowsFrame
    LD D,26
    CALL VgaSendD
    POP HL
    LD A,(PointerRowsFirst)
    ADD A,4
    CP 16
    JR C,BdosPointerRows
    LD DE,PointerHotXY
    LDI
    LDI
    LD HL,PointerHotFrame
    LD D,10
    JR BdosPointerSend
; The state: the card's 0xB5 receipt after its tag and version.
BdosPointerState:
    LD BC,VgaSelector
    LD A,0xB5
    OUT (C),A
    IN A,(C)
    CP 0xB5
    LD A,0xFF
    RET NZ
    IN A,(C)
    LD HL,StubText
    LD D,18
BdosPointerRead:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC D
    JR NZ,BdosPointerRead
    LD HL,StubText
    LD DE,(BdosBase+0x0DAB)
    LD BC,18
    CALL StubMove
    LD A,(StubText+8)
    RET
; BdosPointerIn: BC bytes from the program's DMA to StubText.
BdosPointerIn:
    LD HL,(BdosBase+0x0DAB)
    LD DE,StubText
    JP StubMove
; The pointer's frames (X2.HCD): version 1, opcode, payload length, 0, a tag.
PointerFlagsFrame: DB 1,40,1,0,"V2CF"
PointerFlagsByte:  DB 0
PointerPlaceFrame: DB 1,41,4,0,"V2CP"
PointerPlaceXY:    DEFS 4,0
PointerShapeFrame: DB 1,42,1,0,"V2CS"
PointerShapeByte:  DB 0
PointerRowsFrame:  DB 1,43,18,0,"V2CR"
PointerRowsFirst:  DB 0,4
PointerRowsData:   DEFS 16,0
PointerHotFrame:   DB 1,44,2,0,"V2CH"
PointerHotXY:      DB 0,0
ASSERT $ <= BdosExtrasLimit
    DEFS BdosExtrasLimit-$,0
