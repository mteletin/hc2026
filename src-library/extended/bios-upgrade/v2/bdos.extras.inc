; ===========================================================================
; bdos.extras.inc -- call 115's extras of the paged BDOS: the X2 VGA console's
;                    mode, VER's words, THEME's colours, the pointer
;
; What it is:  BdosVideo (call 115: the console's mode and font, VER's words
;              at E = FAh, CLS at FDh, THEME's colours at FCh and FBh, the
;              pointer at 20h-24h; below), the colour table the card is
;              given, and the X2 pointer's calls with their frames. Shared
;              by every paged BDOS image that has the X2 console: CP/M 2.9's
;              BDOS.SYS and CP/M 3.9's (hc2000-cpm39), each from its own page.
; Builds:      no bytes on its own: an image includes it at BdosExtrasAt
;              (bdos.sys.asm), after the stub, with StubPageCall, StubMove
;              and StubText.
; Interface:   the image defines SystemVersionWords, a macro of the bytes VER
;              prints ($ ended), for example CP/M 2.9's in bdos.sys.asm.
; Provenance:  house code (hc2000-emu), moved here from bdos.sys.asm
;              unchanged, for CP/M 3.9's BDOS.
; ===========================================================================
INCLUDE "vga.inc"
INCLUDE "vga.set.inc"
; BdosVideo: call 115 (StubPageCall opens the window), E = the mode 0-2 to switch
; the card's console to (cleared, bright green on black, CON: on it), A = 0;
; E = 4, the card shows the ULA's own picture and CON: goes back to the HC
; screen, A = 0; E = 0xFF, A = the mode it is in (4: the ULA); E = 0x10-0x12,
; the console's font 0-2 (FONT, hc2000-x2-font: 8x8, 8x16, 4x8), the console
; laid out again in its cell and cleared, CON: on the card, A = 0; E = 0xFE,
; A = the font in use; E = 0x20-0x24, the card's pointer (the mouse driver,
; hc2000-mouse-cursor-driver, below). A = 0xFF without the card or for
; another E (3 among them: programs probe with it). Every mode set also puts
; the console's sixteen palette entries back (VgaColours), so a program that
; rewrote them (FRAGHOLD's and ROOM's levels) leaves the console readable.
; E = 0xFA (VER): the system's own words to the console, through the BIOS's
; CONOUT (the shell keeps no room for them). A = 0.
; E = 0xFD (CLS and CLEAR, hc2000-shell-themes): the console as a fresh one:
; on the card, its mode set again (cleared, its colours and palette, the
; cursor shown); on the HC screen, cleared. A = 0.
; E = 0xFC (THEME): the console's sixteen colours from the 48 bytes at the
; DMA (red, green, blue for colours 0-15), kept for every mode set and CLS,
; and on the card at once; A = 0. E = 0xFB: the sixteen in use, 48 bytes to
; the DMA; A = 0.
BdosVideo:
    LD A,E
    CP 0xFA
    JP Z,BdosVerWords
    CP 0xFD
    JP Z,BdosVideoFresh
    CP 0xFC
    JP Z,BdosTheme
    CP 0xFB
    JP Z,BdosThemeIs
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
    CP VgaPolishedMode
    JR Z,BdosVideoPolished
    CP 3
    LD A,0xFF
    RET NC
    LD A,E
    CALL VgaConsole
    CALL VgaColours
    CALL VgaToConsole
    XOR A
    RET
BdosVideoUla:
    CALL VgaToUla
    XOR A
    RET
BdosVideoPolished:
    CALL VgaToPolishedUla
    XOR A
    RET
BdosVideoFresh:
    CALL VgaFind
    JR NZ,BdosVideoClear
    LD A,(VgaIobyte)
    AND 3
    CP 3
    JR NZ,BdosVideoClear          ; CON: is not on the card
    LD A,(VgaMode)
    CP 3
    JR NC,BdosVideoClear          ; the card shows the HC screen
    CALL VgaConsole
    CALL VgaColours
    LD BC,VgaData
    LD A,27
    OUT (C),A
    LD A,'t'
    OUT (C),A                     ; hc-term ESC t: the cursor shown
    XOR A
    RET
BdosVideoClear:
    LD HL,(1)
    LD DE,9
    ADD HL,DE                     ; the BIOS's CONOUT, beside its warm boot
    LD C,0x1A
    CALL BdosVideoJump
    XOR A
    RET
BdosVideoJump:
    JP (HL)
BdosVerWords:
    LD HL,BdosVersionText
BdosVersionNext:
    LD A,(HL)
    CP '$'
    JR Z,BdosVersionDone
    PUSH HL
    LD C,A
    LD HL,(1)
    LD DE,9
    ADD HL,DE
    CALL BdosVideoJump
    POP HL
    INC HL
    JR BdosVersionNext
BdosVersionDone:
    XOR A
    RET
BdosVersionText:
    SystemVersionWords


BdosTheme:
    LD BC,48
    CALL BdosPointerIn            ; the DMA's 48 bytes to StubText
    LD HL,StubText
    LD DE,VgaColourTable
    LD BC,48
    LDIR
    CALL VgaFind
    CALL Z,VgaColours
    XOR A
    RET
BdosThemeIs:
    LD HL,VgaColourTable
    LD DE,StubText
    LD BC,48
    LDIR
    LD HL,StubText
    LD DE,(BdosBase+0x0DAB)
    LD BC,48
    CALL StubMove
    XOR A
    RET

; VgaColours: the card's palette entries 0-15, the console's colours: the
; theme's (VgaColourTable), the card's own standard palette until THEME
; gives another; one SetPalette frame (opcode 4) each.
VgaColours:
    LD HL,VgaColourTable
    XOR A
VgaColoursNext:
    LD (VgaColourIndex),A
    LD DE,VgaColourRgb
    LD BC,3
    LDIR
    PUSH HL
    LD HL,VgaColourFrame
    LD D,12
    CALL VgaSendD
    POP HL
    LD A,(VgaColourIndex)
    INC A
    CP 16
    JR C,VgaColoursNext
    RET
VgaColourFrame: DB 1,4,4,0,"V2PL"
VgaColourIndex: DB 0
VgaColourRgb:   DB 0,0,0
VgaColourTable:
    DB 0x00,0x00,0x00, 0x00,0x00,0xD7, 0xD7,0x00,0x00, 0xD7,0x00,0xD7
    DB 0x00,0xD7,0x00, 0x00,0xD7,0xD7, 0xD7,0xD7,0x00, 0xD7,0xD7,0xD7
    DB 0x00,0x00,0x00, 0x00,0x00,0xFF, 0xFF,0x00,0x00, 0xFF,0x00,0xFF
    DB 0x00,0xFF,0x00, 0x00,0xFF,0xFF, 0xFF,0xFF,0x00, 0xFF,0xFF,0xFF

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
