; ===========================================================================
; x2.resident.asm -- the X2 VGA as CP/M devices UC1: and UL1:, resident part
;
; What it is:  the code X2INST leaves in memory. It takes over the supplied
;              BIOS's CONOUT, LIST and LISTST entries and reads the IOBYTE on
;              each call: CON: = UC1: or LST: = UL1: sends the character to an
;              80 x 30 text terminal on the X2 VGA screen; every other setting
;              goes to the supplied routine exactly as before. The terminal
;              draws the HC2000 console's own 4 x 8 font with the X2's
;              DrawGlyph command and scrolls and clears with its ScrollUp
;              and Clear commands.
; Builds:      no file of its own: assembled for 0xB800 inside x2.init.asm's
;              PHASE block and copied there by X2INST
; Runs on:     extended HC2000 with the X2 VGA card, on the supplied CP/M 2.2
;              BIOS, after X2INST
; Interface:   jump table at 0xB800 (x2.layout.inc names the addresses):
;              +0 the BDOS forwarder (0x0006 points here), +3 CONOUT, +6 LIST,
;              +9 LISTST, +12 the warm-boot resume, +15 X2Reset (set the
;              palette, clear, home), +18 X2Put (C = character to the VGA).
;              CONOUT and LIST keep BC, DE and HL; the VGA path runs on the
;              resident's own stack.
; Provenance:  house code (hc2000-emu), written for hc2000-cpm-x2-devices.
; ===========================================================================

; The jump table. The forwarder must stay first: (0x0006) points at X2Base,
; so a program's TPA ends just below the resident, and the BDOS is reached
; through it.
    JP SuppliedBdos
    JP X2ConOut
    JP X2List
    JP X2ListSt
    JP X2Resume
    JP X2Reset
    JP X2Put

; X2ConOut: CONOUT, C = character. CON: = UC1: (IOBYTE bits 0-1 = 3) is the
; VGA terminal; TTY:, CRT: and BAT: stay on the supplied HC2000 screen.
X2ConOut:
    LD A,(Iobyte)
    AND 0x03
    CP 0x03
    JP NZ,BiosConOut
    JR X2Put

; X2List: LIST, C = character. LST: = UL1: (IOBYTE bits 6-7 = 3) is the VGA
; terminal; TTY:, CRT: and LPT: stay on the supplied serial line.
X2List:
    LD A,(Iobyte)
    AND 0xC0
    CP 0xC0
    JP NZ,BiosList
    JR X2Put

; X2ListSt: LISTST. The VGA terminal is always ready (A = 0xFF); the other
; LST: devices answer as the supplied routine does.
X2ListSt:
    LD A,(Iobyte)
    AND 0xC0
    CP 0xC0
    JP NZ,BiosListSt
    LD A,0xFF
    RET

; X2Resume: the supplied warm boot has reloaded the CCP and BDOS and rebuilt
; page zero, which points (0x0006) at the supplied BDOS again. Point it back
; at the forwarder and enter the CCP as the warm boot would (C = the drive
; and user it set).
X2Resume:
    LD HL,X2Base
    LD (0x0006),HL
    JP Ccp

; X2Put: draw the character in C on the VGA terminal. Keeps BC, DE and HL and
; switches to the resident's own stack, since the BDOS calls CONOUT on its
; short stack.
X2Put:
    LD (SavedSp),SP
    LD SP,Stack
    PUSH BC
    PUSH DE
    PUSH HL
    LD A,C
    AND 0x7F
    CALL Terminal
    POP HL
    POP DE
    POP BC
    LD SP,(SavedSp)
    RET

; X2Reset: give the palette its paper and ink, clear the screen and home the
; cursor. Called by X2INST once, on the caller's stack.
X2Reset:
    LD HL,PalettePaper
    LD D,12
    CALL Send
    LD HL,PaletteInk
    LD D,12
    CALL Send
    LD A,0x0C
; Terminal: one character, A = 0x00-0x7F.
;   CR: column 0. LF: next row, scrolling at the bottom. BS: one column back
;   (CP/M erases with BS, space, BS). FF (0x0C) and SUB (0x1A, the ADM-3A's
;   clear): clear and home. Printable 0x20-0x7E: drawn at the cursor, which
;   moves right and wraps to the next row after column 79. Other controls
;   and DEL are ignored. Clobbers A, BC, DE, HL.
Terminal:
    CP 0x0D
    JR Z,Cr
    CP 0x0A
    JR Z,Lf
    CP 0x08
    JR Z,Bs
    CP 0x0C
    JR Z,Clear
    CP 0x1A
    JR Z,Clear
    CP 0x20
    RET C
    CP 0x7F
    RET Z
    CALL Glyph
    LD A,(Col)
    INC A
    CP Columns
    JR C,NextColumn
    XOR A
    LD (Col),A
    CALL LineFeed
    JR Present
NextColumn:
    LD (Col),A
    JR Present
Cr:
    XOR A
    LD (Col),A
    RET
Lf:
    CALL LineFeed
    JR Present
Bs:
    LD A,(Col)
    OR A
    RET Z
    DEC A
    LD (Col),A
    RET
Clear:
    XOR A
    LD (Col),A
    LD (Row),A
    LD HL,ClearFrame
    LD D,9
    CALL Send
; Present: show what has been drawn (the X2 draws into a back buffer).
Present:
    LD HL,PresentFrame
    LD D,8
    JP Send

; LineFeed: the next row; on the last row the whole screen moves up one text
; row (8 pixels) with ScrollUp, which fills the freed row with paper.
LineFeed:
    LD A,(Row)
    INC A
    CP Rows
    JR NC,Scroll
    LD (Row),A
    RET
Scroll:
    LD HL,ScrollFrame
    LD D,19
    JP Send

; Glyph: draw character A (0x20-0x7E) at the cursor. Its 8 font rows, one
; per byte at Font + (A - 0x20) * 8, become the 32-bit row word DrawGlyph
; takes: row r in bits 4r-4r+3, so byte n of the word holds row 2n in its
; low nibble and row 2n+1 in its high one.
Glyph:
    SUB 0x20
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,Font
    ADD HL,DE
    LD DE,GlyphRows
    LD B,4
GlyphPack:
    LD A,(HL)
    AND 0x0F
    LD C,A
    INC HL
    LD A,(HL)
    INC HL
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    OR C
    LD (DE),A
    INC DE
    DJNZ GlyphPack
; The cell's corner: x = column * 4, y = row * 8.
    LD A,(Col)
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD (GlyphX),HL
    LD A,(Row)
    ADD A,A
    ADD A,A
    ADD A,A
    LD (GlyphY),A
    LD HL,GlyphFrame
    LD D,18
    JP Send

; Send: one X2 frame, HL = its bytes, D = its length. Waits if the card is
; already busy, writes the frame, arms the X2 card-free row interrupt (0xA1)
; before submitting so the post-wait HALTs until the card is free with at most
; one status read per wake, falling back to polling if interrupts or the row
; interrupt are unavailable.
; Clobbers A, BC, D, HL.
Send:
    LD BC,X2Command
    IN A,(C)
    AND 0x03
    JR Z,SendBeginFrame
    PUSH HL
    PUSH DE
    LD A,ROWWAIT_CLASS_X2_FREE
    LD E,0
    CALL rowwait_begin
    JR C,SendPrePoll
SendPreInt:
    CALL rowwait_sleep
    JR C,SendPrePollEnd
    LD BC,X2Command
    IN A,(C)
    AND 0x03
    JR NZ,SendPreInt
    CALL rowwait_end
    JR SendPreDone
SendPrePollEnd:
    CALL rowwait_end
SendPrePoll:
    LD BC,X2Command
SendPrePollLoop:
    IN A,(C)
    AND 0x03
    JR NZ,SendPrePollLoop
SendPreDone:
    POP DE
    POP HL
SendBeginFrame:
    LD BC,X2Command
    LD A,1
    OUT (C),A
    LD B,X2Data>>8
SendByte:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC D
    JR NZ,SendByte
    LD A,ROWWAIT_CLASS_X2_FREE
    LD E,0
    CALL rowwait_begin
    LD BC,X2Command
    LD A,2
    OUT (C),A
    RET C
SendPostWait:
    CALL rowwait_sleep
    JR C,SendPostPoll
    LD BC,X2Command
    IN A,(C)
    AND 0x03
    JR NZ,SendPostWait
    CALL rowwait_end
    RET
SendPostPoll:
    CALL rowwait_end
    LD BC,X2Command
SendPostPollLoop:
    IN A,(C)
    AND 0x03
    JR NZ,SendPostPollLoop
    RET

    ROWWAIT_CODE_AT 0xBBFF

; X2 version-1 frames: an 8-byte header (version 1, opcode, payload length,
; a reserved 0, a zero 32-bit tag), then the payload, little-endian.
; GlyphFrame: DrawGlyph (opcode 6): x, y, ink, paper, the 32-bit row word.
GlyphFrame:
    DB 1,6,10,0, 0,0,0,0
GlyphX:
    DW 0
GlyphY:
    DW 0
    DB Ink,Paper
GlyphRows:
    DB 0,0,0,0
; ScrollFrame: ScrollUp (opcode 7) of the whole 320 x 240 screen by 8 rows,
; filling with paper.
ScrollFrame:
    DB 1,7,11,0, 0,0,0,0
    DW 0,0,320,240,8
    DB Paper
; ClearFrame: Clear (opcode 1) to paper. PresentFrame: Present (opcode 5).
ClearFrame:
    DB 1,1,1,0, 0,0,0,0, Paper
PresentFrame:
    DB 1,5,0,0, 0,0,0,0
; The palette (SetPalette, opcode 4): paper black, ink white.
PalettePaper:
    DB 1,4,4,0, 0,0,0,0, Paper,0,0,0
PaletteInk:
    DB 1,4,4,0, 0,0,0,0, Ink,255,255,255

; The cursor, and the stack X2Put switches to.
Col:
    DB 0
Row:
    DB 0
SavedSp:
    DW 0
    DS 48
Stack:
X2End:
