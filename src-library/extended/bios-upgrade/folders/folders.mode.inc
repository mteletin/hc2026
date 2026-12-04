; ===========================================================================
; folders.mode.inc -- MODE, the X2 VGA console's mode (shell v2)
;
; What it is:  the v2 shell's MODE built-in (hc2000-v2-system). "MODE" says
;              which mode the X2 VGA card's console is in. "MODE 0", "MODE 1"
;              or "MODE 2", or the width "MODE 320", "MODE 640" or "MODE 1280",
;              switches it to 320x240 (40 x 30 text), 640x480 (80 x 30) or
;              1280x1024 in 16 colours (160 x 64), clears it in
;              bright green on black and puts CON: on the card; "MODE ULA" (or
;              "MODE 4") makes the card show the ULA's own picture, the HC
;              screen, with CON: back on it (hc2000-x2-ula-mode). The mode
;              stays across warm boots (ws.vga.inc). Without the card it says
;              so. All go through the BDOS's call 115 (../v2/bdos.sys.asm).
;              FONT, below, picks the console's cell (hc2000-x2-font); MODE
;              says the console's size as the font makes it.
; Builds:      included by folders.shell.inc when FolderV2 is set.
; Interface:   CcpModeCommand, entered with the rest of the line on the stack.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
CcpModeCommand:
    POP HL
    CALL CcpSkipSpaces
    OR A
    JP Z,CcpModeShow
; ULA (any case), then nothing: the card shows the direct ULA (mode 4).
; POLISH (any case), then nothing: polished ULA at 1280x960 (mode 5).
    LD B,A
    OR 0x20
    CP 'u'
    LD A,B
    JR NZ,CcpModeCheckPolish
    INC HL
    LD A,(HL)
    OR 0x20
    CP 'l'
    JP NZ,CcpError
    INC HL
    LD A,(HL)
    OR 0x20
    CP 'a'
    JP NZ,CcpError
    INC HL
    CALL CcpSkipSpaces
    OR A
    JP NZ,CcpError
    LD E,4
    JP CcpModeSet
CcpModeCheckPolish:
    OR 0x20
    CP 'p'
    LD A,B
    JR NZ,CcpModeDigits
    INC HL
    LD A,(HL)
    OR 0x20
    CP 'o'
    JP NZ,CcpError
    INC HL
    LD A,(HL)
    OR 0x20
    CP 'l'
    JP NZ,CcpError
    INC HL
    LD A,(HL)
    OR 0x20
    CP 'i'
    JP NZ,CcpError
    INC HL
    LD A,(HL)
    OR 0x20
    CP 's'
    JP NZ,CcpError
    INC HL
    LD A,(HL)
    OR 0x20
    CP 'h'
    JP NZ,CcpError
    INC HL
    CALL CcpSkipSpaces
    OR A
    JP NZ,CcpError
    LD E,5
    JP CcpModeSet
; A number, then nothing: one of CcpModeValues, two to a mode.
CcpModeDigits:
    SUB '0'
    CP 10
    JP NC,CcpError
    LD DE,0
CcpModeDigit:
    LD A,(HL)
    SUB '0'
    CP 10
    JR NC,CcpModeNumber
    PUSH HL
    LD H,D
    LD L,E
    ADD HL,HL
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE
    LD E,A
    LD D,0
    ADD HL,DE
    EX DE,HL
    POP HL
    INC HL
    JR CcpModeDigit
CcpModeNumber:
    CALL CcpSkipSpaces
    OR A
    JP NZ,CcpError
    LD A,D
    OR A
    JR NZ,CcpModeTable
    LD A,E
    CP 4
    JR Z,CcpModeSet
    CP 5
    JR Z,CcpModeSet
CcpModeTable:
    LD HL,CcpModeValues
    LD B,6
CcpModeFind:
    LD A,(HL)
    INC HL
    CP E
    LD A,(HL)
    INC HL
    JR NZ,CcpModeNext
    CP D
    JR Z,CcpModeFound
CcpModeNext:
    DJNZ CcpModeFind
    JP CcpError
CcpModeFound:
    LD A,6
    SUB B
    SRL A
    LD E,A
CcpModeSet:
    LD C,VideoFunction
    CALL 5
    INC A
    JR Z,CcpModeNone
; The mode now (call 115 with E = 0xFF), said in words.
CcpModeShow:
    LD E,0xFF
    LD C,VideoFunction
    CALL 5
    CP 4
    JR Z,CcpModeUla
    CP 5
    JR Z,CcpModePolished
    CP 3
    JR NC,CcpModeNone
    ADD A,A
    LD L,A
    LD H,0
    LD DE,CcpModeTexts
; The text at the word HL + DE points to, then the console's size.
CcpModeSaySize:
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD C,9
    CALL 5
    JR CcpSaySize
CcpModeNone:
    LD DE,CcpModeNoCard
    JR CcpModeSay
CcpModeUla:
    LD DE,CcpModeU
    JR CcpModeSay
CcpModePolished:
    LD DE,CcpModeP
CcpModeSay:
    LD C,9
    CALL 5
    JP CcpPrompt
; CcpSaySize: the card's console size as "80X30 TEXT" and a line end, read
; from its receipts (VgaFind), then the prompt.
CcpSaySize:
    CALL VgaFind
    LD HL,(VgaColumns)
    CALL CcpDecimal
    LD A,'X'
    CALL CcpPrintA
    LD HL,(VgaColumns+2)
    CALL CcpDecimal
    LD DE,CcpModeText
    JR CcpModeSay
; CcpDecimal: HL (below 1000) in decimal, without leading zeros. Clobbers A,
; B, DE, HL.
CcpDecimal:
    LD B,0
    LD DE,100
    CALL CcpDecimalDigit
    LD DE,10
    CALL CcpDecimalDigit
    LD B,1
    LD DE,1
CcpDecimalDigit:
    LD A,'0'-1
CcpDecimalNext:
    INC A
    OR A
    SBC HL,DE
    JR NC,CcpDecimalNext
    ADD HL,DE
    CP '0'
    JR NZ,CcpDecimalOut
    INC B
    DEC B
    RET Z
CcpDecimalOut:
    LD B,1
    JP CcpPrintA

; FONT (hc2000-x2-font): "FONT" says the X2 console's font and its size;
; "FONT 0", "FONT 1" or "FONT 2" picks the cell, 8x8 (the BASIC ROM's), 8x16
; (the same drawn twice as tall) or 4x8 (the HC2000's own CP/M font), lays the
; console out again in it, cleared, and puts CON: on the card. The font stays
; across MODE; until it is chosen each mode keeps its own cell (8x8 in MODE
; 0, 8x16 in 1 and 2). Through the BDOS's call 115 (E = 0x10-0x12 picks,
; E = 0xFE asks).
CcpFontCommand:
    POP HL
    CALL CcpSkipSpaces
    OR A
    JR Z,CcpFontShow
    SUB '0'
    CP 3
    JP NC,CcpError
    ADD A,0x10
    LD E,A
    INC HL
    CALL CcpSkipSpaces
    OR A
    JP NZ,CcpError
    LD C,VideoFunction
    CALL 5
    INC A
    JP Z,CcpModeNone
CcpFontShow:
    LD E,0xFE
    LD C,VideoFunction
    CALL 5
    CP 3
    JP NC,CcpModeNone
    ADD A,A
    LD L,A
    LD H,0
    LD DE,CcpFontTexts
    JP CcpModeSaySize

CcpModeName: DB "MODE       "
CcpFontName: DB "FONT       "
CcpModeValues: DW 0,320,1,640,2,1280
CcpModeTexts: DW CcpMode0,CcpMode1,CcpMode2
; The console's size follows each of these (CcpSaySize): it depends on FONT.
CcpMode0: DB "MODE 0: 320X240, 256 COLOURS, $"
CcpMode1: DB "MODE 1: 640X480, 256 COLOURS, $"
CcpMode2: DB "MODE 2: 1280X1024, 16 COLOURS, $"
CcpModeText: DB " TEXT",13,10,'$'
CcpFontTexts: DW CcpFont0,CcpFont1,CcpFont2
CcpFont0: DB "FONT 0: 8X8, $"
CcpFont1: DB "FONT 1: 8X16, $"
CcpFont2: DB "FONT 2: 4X8, THE HC2000'S OWN, $"
CcpModeU: DB "MODE ULA: THE HC SCREEN, 256X192 IN 15 COLOURS",13,10,'$'
CcpModeP: DB "MODE POLISH: POLISHED HC SCREEN, 1280X960",13,10,'$'
CcpModeNoCard: DB "NO X2 VGA CARD",13,10,'$'
