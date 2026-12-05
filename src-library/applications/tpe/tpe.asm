; TPE.COM - the Pascal editor, in the manner of Free Pascal's.
;
; What it is:  a full-screen text editor for the HC2000's console: a menu
;              bar, the file in a framed window, a status line. TPE NAME
;              edits NAME.PAS. It is a program of its own (the compiler is
;              TPC.COM). Stage 1: the screen, loading and saving, moving,
;              typing and deleting; the text is held in the program area.
; Builds:      TPE.COM, by hc asm (applications).
; Runs on:     HC2000 original and extended, CP/M 2.2. On the X2 VGA console
;              it uses the card's size (80 x 30) and colours; on the 64 x 24
;              console it is drawn in the console's own colours, the bars in
;              inverse.
; Keys:        the arrows (^E ^X ^S ^D), ^A line start, ^F line end, ^R page
;              up, ^C page down, DELETE the character before the cursor, ^G
;              the one under it, ^Y the line, EDIT (ESC) the menu.
; Provenance:  house code (hc2000-emu).
BDOS        EQU 0x0005
FCB1        EQU 0x005C
CR          EQU 13
LF          EQU 10
ESC         EQU 27

ORG 0x0100
    JP Start

INCLUDE "../../extended/bios-upgrade/v2/vga.inc"
INCLUDE "targets.inc"
INCLUDE "machineid/1/machineid.inc"

; ---------------------------------------------------------------------------
; The console: every byte through BDOS 6, so nothing is interpreted on the way.
; ---------------------------------------------------------------------------
; PutC: the character in A. Keeps BC, DE, HL.
PutC:
    PUSH BC
    PUSH DE
    PUSH HL
    LD E,A
    LD C,6
    CALL BDOS
    POP HL
    POP DE
    POP BC
    RET

; PutS: the zero-terminated text at HL.
PutS:
    LD A,(HL)
    OR A
    RET Z
    CALL PutC
    INC HL
    JR PutS

; GetKey: A = the next key, waited for.
GetKey:
    PUSH BC
    PUSH DE
    PUSH HL
.wait:
    LD E,0xFF
    LD C,6
    CALL BDOS
    OR A
    JR Z,.wait
    POP HL
    POP DE
    POP BC
    RET

; Goto: the cursor to row B, column C.
Goto:
    LD A,ESC
    CALL PutC
    LD A,'A'
    CALL PutC
    LD A,B
    ADD A,32
    CALL PutC
    LD A,C
    ADD A,32
    JP PutC

; Esc2: ESC and the letter in A.
Esc2:
    PUSH AF
    LD A,ESC
    CALL PutC
    POP AF
    JP PutC

; Colours: on the VGA console the pair in A (paper * 8 + ink); elsewhere the
; console's own colours stay, and a bar (bit 7 of A) is drawn in inverse.
Colours:
    LD D,A
    LD A,(UseColour)
    OR A
    JR Z,.mono
    LD A,'I'
    CALL Esc2
    LD A,D
    AND 7
    ADD A,'0'
    CALL PutC
    LD A,'P'
    CALL Esc2
    LD A,D
    RRCA
    RRCA
    RRCA
    AND 7
    ADD A,'0'
    JP PutC
.mono:
    LD A,D
    RLCA
    LD A,'k'
    JR NC,.set
    LD A,'j'
.set:
    JP Esc2

ColText     EQU 0x0E          ; yellow on blue
ColFrame    EQU 0x0F          ; white on blue
ColBar      EQU 0xB8          ; black on white, a bar
ColHot      EQU 0xBA          ; red on white
ColMark     EQU 0x0C          ; green on blue: the window's marks
ColScroll   EQU 0x0D          ; cyan on blue: the scroll bars

; Spaces: B spaces (B may be 0).
Spaces:
    LD A,B
    OR A
    RET Z
.next:
    LD A,' '
    CALL PutC
    DJNZ .next
    RET

; Shape: the shape A of the console's alternate set. Keeps BC, DE, HL.
Shape:
    PUSH AF
    LD A,'p'
    CALL Esc2
    POP AF
    CALL PutC
    LD A,'q'
    JP Esc2
; Shapes: B times the shape A (B may be 0). Keeps DE, HL.
Shapes:
    INC B
    DEC B
    RET Z
    LD C,A
    LD A,'p'
    CALL Esc2
.next:
    LD A,C
    CALL PutC
    DJNZ .next
    LD A,'q'
    JP Esc2

; ---------------------------------------------------------------------------
; The screen's frame. On the colour console (Rich) it is the drawing's: a
; double-line window with its marks, the file's place in its top edge, a
; scroll bar down its right edge and one along the bottom. The ROM console
; has twelve single-line shapes and no more: there the frame is single.
; ---------------------------------------------------------------------------
; Bar: the row B filled as a bar, then the text at HL from its first column.
; A '~' in the text marks the next letter as a hot key (red on the colour
; console).
Bar:
    PUSH HL
    LD A,B
    LD (BarRow),A
    LD C,0
    CALL Goto
    LD A,ColBar
    CALL Colours
    LD A,(ScrRows)            ; the last cell of the last row would scroll the screen
    DEC A
    LD B,A
    LD A,(BarRow)
    CP B
    LD A,(ScrCols)
    JR NZ,.fill
    DEC A
.fill:
    LD B,A
    CALL Spaces
    LD A,(BarRow)
    LD B,A
    LD C,0
    CALL Goto
    POP HL
.text:
    LD A,(HL)
    OR A
    RET Z
    INC HL
    CP '~'
    JR Z,.hot
    CALL PutC
    JR .text
.hot:
    LD A,ColHot
    CALL Colours
    LD A,(HL)
    INC HL
    CALL PutC
    LD A,ColBar
    CALL Colours
    JR .text

DrawFrame:
    LD A,0x1A                 ; clear the screen
    CALL PutC
    LD B,0
    LD HL,MenuText
    CALL Bar
    LD A,ColFrame
    CALL Colours
    LD B,1                    ; the top edge
    LD C,0
    CALL Goto
    LD A,(FrTL)
    CALL Shape
    CALL FrameEdge
    LD A,(FrTR)
    CALL Shape
    LD A,(TextRows)           ; the sides; on the colour console the right one is the scroll bar
    LD D,A
    LD E,2
.side:
    LD B,E
    LD C,0
    CALL Goto
    LD A,(FrV)
    CALL Shape
    LD A,(Rich)
    OR A
    JR NZ,.left
    LD B,E
    LD A,(ScrCols)
    DEC A
    LD C,A
    CALL Goto
    LD A,(FrV)
    CALL Shape
.left:
    INC E
    DEC D
    JR NZ,.side
    LD A,(EdgeRow)            ; the bottom edge
    LD B,A
    LD C,0
    CALL Goto
    LD A,(FrBL)
    CALL Shape
    CALL FrameEdge
    LD A,(FrBR)
    CALL Shape
    CALL Title
    LD A,(Rich)
    OR A
    CALL NZ,Marks
    LD A,0xFF                 ; the bars are drawn anew with the position
    LD (LastThumb),A
    LD (LastHThumb),A
    LD A,(MsgOpen)
    OR A
    CALL NZ,MsgDraw

; StatusLine: the last line as it is outside the menus: the keys, or what
; ENTER does while the compiler's messages have the keyboard.
StatusLine:
    LD A,(MsgFocus)
    OR A
    JP Z,StatusKeys
    LD HL,MsgFocusText
    JP Message

; FrameEdge: an edge's line between its two corners.
FrameEdge:
    LD A,(ScrCols)
    SUB 2
    LD B,A
    LD A,(FrH)
    JP Shapes

; TopRestore: the screen's top as it is without a menu over it: the bar, the
; window's top edge, and the window's first A rows with their sides. Nothing
; below is touched, so a menu closes in a fraction of a whole redraw (the
; console draws about a thousand characters a second).
TopRestore:
    LD HL,TextRows
    CP (HL)
    JR C,.fits
    LD A,(HL)
.fits:
    LD (TopRows),A
    LD B,0
    LD HL,MenuText
    CALL Bar
    LD A,ColFrame
    CALL Colours
    LD B,1
    LD C,0
    CALL Goto
    LD A,(FrTL)
    CALL Shape
    CALL FrameEdge
    LD A,(FrTR)
    CALL Shape
    LD A,(TopRows)
    LD D,A
    LD E,2
.side:
    LD B,E
    LD C,0
    CALL Goto
    LD A,(FrV)
    CALL Shape
    LD A,(Rich)
    OR A
    JR NZ,.left
    LD B,E
    LD A,(ScrCols)
    DEC A
    LD C,A
    CALL Goto
    LD A,(FrV)
    CALL Shape
.left:
    INC E
    DEC D
    JR NZ,.side
    CALL Title
    LD A,(Rich)
    OR A
    CALL NZ,Marks
    LD A,(TopRows)
    CALL DrawTop
    LD A,(Rich)
    OR A
    RET Z
    LD A,0xFF                 ; the right edge's bar, whole
    LD (LastThumb),A
    JP Bars

; Title: the file in the top edge's middle: its drive, its folder's name when
; the drive's FOLDERS.CFG gives one, its name.
Title:
    LD A,(CurUser)
    LD (PtUser),A
    LD A,ColFrame
    CALL Colours
    LD HL,MsgBuf
    LD DE,FileFcb
    CALL PathText
    LD DE,MsgBuf
    OR A
    SBC HL,DE
    LD B,L
    LD A,(ScrCols)
    SUB B
    SUB 2
    SRL A
    LD C,A
    LD B,1
    CALL Goto
    LD A,' '
    CALL PutC
    LD HL,MsgBuf
    CALL PutS
    LD A,' '
    JP PutC

; PathText: the file whose 12 bytes are at DE as d:/folder/NAME.TYP at HL,
; ended with 0; HL is left on that 0. The folder is the current one, and is
; named only for a file on the current drive.
PathText:
    LD (PtFcb),DE
    PUSH HL
    LD C,25
    CALL BDOS
    POP HL
    INC A
    LD C,A                    ; the current drive, as an FCB names it
    LD DE,(PtFcb)
    LD A,(DE)
    OR A
    JR NZ,.drive
    LD A,C
.drive:
    LD B,A
    ADD A,'A'-1
    LD (HL),A
    INC HL
    LD (HL),':'
    INC HL
    LD A,B                    ; another drive's folders are not known here
    CP C
    JR NZ,.name
    LD A,(HaveFolders)
    OR A
    JR Z,.name
    PUSH HL
    LD A,(PtUser)
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    LD E,A
    LD D,0
    LD HL,FolderNames
    ADD HL,DE
    EX DE,HL
    POP HL
.folder:
    LD A,(DE)
    OR A
    JR Z,.slash
    LD (HL),A
    INC HL
    INC DE
    JR .folder
.slash:
    DEC HL                    ; "/" alone is the drive's top folder
    LD A,(HL)
    INC HL
    CP '/'
    JR Z,.name
    LD (HL),'/'
    INC HL
.name:
    LD DE,(PtFcb)
    INC DE
    LD B,8
    CALL NamePart
    LD (HL),'.'
    INC HL
    LD B,3
    CALL NamePart
    LD (HL),0
    RET

; Marks: the close mark at the top edge's left, the window's number and the
; zoom mark at its right. There is no mouse: they are the drawing's look.
; MarksAt: the same on row B for window A.
Marks:
    LD B,1
    LD A,'1'
MarksAt:
    LD (MkDigit),A
    LD A,B
    LD (MkRow),A
    LD C,2
    CALL Goto
    LD D,0x38
    CALL .mark
    LD A,(MkRow)
    LD B,A
    LD A,(ScrCols)
    SUB 7
    LD C,A
    CALL Goto
    LD A,(MkDigit)
    CALL PutC
    LD A,(MkRow)
    LD B,A
    LD A,(ScrCols)
    SUB 5
    LD C,A
    CALL Goto
    LD D,0x39
.mark:
    LD A,'['
    CALL PutC
    LD A,ColMark
    PUSH DE
    CALL Colours
    POP DE
    LD A,D
    CALL Shape
    LD A,ColFrame
    CALL Colours
    LD A,']'
    JP PutC

; Bars: the two scroll bars, drawn when their blocks have moved.
Bars:
    CALL VThumb
    LD HL,LastThumb
    CP (HL)
    JR Z,.across
    LD (HL),A
    CALL DrawVBar
.across:
    CALL HThumb
    LD HL,LastHThumb
    CP (HL)
    RET Z
    LD (HL),A
    JP DrawHBar

; VThumb: A = where the block is on the right bar's track (0 = its top): the
; cursor's line among the text's lines.
VThumb:
    LD A,(TextRows)
    SUB 2
    LD C,A                    ; the track's rows
    LD HL,(TotalLines)        ; lines to a row: all of them over the rows, rounded up
    LD B,0
    ADD HL,BC
    DEC HL
    LD E,C
    LD D,0
    PUSH BC
    CALL Div16
    POP BC
    LD A,H
    OR L
    JR NZ,.step
    INC HL
.step:
    EX DE,HL
    LD HL,(LineNo)
    DEC HL
    PUSH BC
    CALL Div16
    POP BC
    LD A,H
    OR A
    JR NZ,.last
    LD A,L
    CP C
    RET C
.last:
    LD A,C
    DEC A
    RET

; Div16: HL = HL / DE (DE is not 0). Clobbers A, BC.
Div16:
    LD A,H
    LD C,L
    LD HL,0
    LD B,16
.bit:
    SLA C
    RLA
    ADC HL,HL
    OR A
    SBC HL,DE
    JR NC,.fits
    ADD HL,DE
    JR .next
.fits:
    INC C
.next:
    DJNZ .bit
    LD H,A
    LD L,C
    RET

; HThumb: A = where the block is on the bottom bar's track: the cursor's
; column of the 256 a line may have.
HThumb:
    LD A,(ScrCols)
    SUB HBarLeft+4
    LD E,A
    LD D,0
    LD A,(CurCol)
    LD H,A
    LD L,0
    LD B,8
.times:
    ADD HL,HL
    JR NC,.next
    ADD HL,DE
.next:
    DJNZ .times
    LD A,H
    RET

HBarLeft    EQU 20            ; the bottom bar's left arrow: after the place of line and column

DrawVBar:
    LD A,ColScroll
    CALL Colours
    LD E,0
.row:
    LD A,E
    ADD A,2
    LD B,A
    LD A,(ScrCols)
    DEC A
    LD C,A
    CALL Goto
    LD A,(TextRows)
    DEC A
    LD D,A                    ; the last row
    LD A,E
    OR A
    LD A,0x32                 ; arrow up
    JR Z,.put
    LD A,E
    CP D
    LD A,0x33                 ; arrow down
    JR Z,.put
    LD A,(LastThumb)
    INC A
    CP E
    LD A,0x2B                 ; the block
    JR Z,.put
    LD A,0x37                 ; the track
.put:
    CALL Shape
    INC E
    LD A,(TextRows)
    CP E
    JR NZ,.row
    RET

DrawHBar:
    LD A,ColScroll
    CALL Colours
    LD A,(EdgeRow)
    LD B,A
    LD C,HBarLeft
    CALL Goto
    LD A,0x34                 ; arrow left
    CALL Shape
    LD A,(LastHThumb)
    LD B,A
    LD A,0x37
    CALL Shapes
    LD A,0x38                 ; the block
    CALL Shape
    LD A,(ScrCols)
    SUB HBarLeft+5
    LD HL,LastHThumb
    SUB (HL)
    LD B,A
    LD A,0x37
    CALL Shapes
    LD A,0x35                 ; arrow right
    JP Shape

; Redraw: the whole screen: the frame, the text, and the scroll bars with it
; (they are otherwise drawn with the cursor's position, before the next key).
Redraw:
    CALL DrawFrame
    CALL DrawAll
    LD A,(Rich)
    OR A
    RET Z
    JP Bars

; Layout: the text's rows and the bottom edge's row, for the screen's size and
; whether the messages window is open under the text.
Layout:
    LD A,(ScrRows)
    SUB 4
    LD B,A
    LD A,(MsgOpen)
    OR A
    JR Z,.set
    LD A,B
    SUB MsgRows
    LD B,A
.set:
    LD A,B
    LD (TextRows),A
    ADD A,2
    LD (EdgeRow),A
    LD A,(CurRow)
    CP B
    RET C
    LD A,B
    DEC A
    LD (CurRow),A
    RET
MsgRows     EQU 4             ; the messages window: its two edges and two lines

; Touched: the text has changed: it is to be saved, and the mark on an
; error's line, which may no longer be that line, goes. Keeps everything.
Touched:
    PUSH AF
    PUSH HL
    LD A,1
    LD (Dirty),A
    LD HL,(ErrLineNo)
    LD A,H
    OR L
    JR Z,.none
    LD HL,0
    LD (ErrLineNo),HL
    LD A,1
    LD (NeedAll),A
.none:
    POP HL
    POP AF
    RET

; LineMore, LineLess: the text has a line more, a line less. Keep everything.
LineMore:
    PUSH HL
    LD HL,(TotalLines)
    INC HL
    LD (TotalLines),HL
    POP HL
    RET
LineLess:
    PUSH HL
    PUSH AF
    LD HL,(TotalLines)
    DEC HL
    LD A,H
    OR L
    JR NZ,.keep
    INC HL
.keep:
    LD (TotalLines),HL
    POP AF
    POP HL
    RET

; FoldersRead: the names of the current drive's folders, from its
; FOLDERS.CFG (the folder shell's: record 0 its mark and path, records 1 and
; 2 the sixteen names, 16 bytes each). HaveFolders = 1 when it is there.
FoldersRead:
    XOR A
    LD (HaveFolders),A
    LD E,0xFF
    LD C,32
    CALL BDOS
    PUSH AF
    LD E,0
    LD C,32
    CALL BDOS
    LD HL,CfgFcb+12
    LD B,24
.zero:
    LD (HL),0
    INC HL
    DJNZ .zero
    LD DE,CfgFcb
    LD C,15
    CALL BDOS
    INC A
    JR Z,.done
    LD DE,RecBuf
    CALL .record
    JR NZ,.done
    LD A,(RecBuf)
    CP 'F'
    JR NZ,.done
    LD DE,FolderNames
    CALL .record
    JR NZ,.done
    LD DE,FolderNames+128
    CALL .record
    JR NZ,.done
    LD A,1
    LD (HaveFolders),A
.done:
    POP AF
    LD E,A
    LD C,32
    JP BDOS
.record:
    LD C,26
    CALL BDOS
    LD DE,CfgFcb
    LD C,20
    CALL BDOS
    OR A
    RET

StatusKeys:
    LD A,(ScrRows)
    DEC A
    LD B,A
    LD HL,KeysText
    JP Bar

; Message: the text at HL on the status line.
Message:
    LD A,(ScrRows)
    DEC A
    LD B,A
    JP Bar

; Position: the line and column in the bottom edge, the scroll bars, and the
; cursor in place.
Position:
    LD A,ColFrame
    CALL Colours
    LD A,(EdgeRow)
    LD B,A
    LD C,3
    CALL Goto
    LD A,' '
    CALL PutC
    LD HL,(LineNo)
    CALL PutDec
    LD A,':'
    CALL PutC
    LD A,(CurCol)
    LD L,A
    LD H,0
    INC HL
    CALL PutDec
    LD A,(Dirty)
    OR A
    LD A,' '
    JR Z,.clean
    LD A,'*'
.clean:
    CALL PutC
    LD A,' '
    CALL PutC
    LD A,(FrH)                ; over what a longer number left
    LD B,3
    CALL Shapes
    LD A,(Rich)
    OR A
    CALL NZ,Bars
    LD A,ColText
    CALL Colours
    LD A,(CurRow)
    ADD A,2
    LD B,A
    LD A,(TextCols)
    DEC A
    LD C,A
    LD A,(CurCol)
    CP C
    JR NC,.clip
    LD C,A
.clip:
    INC C
    JP Goto

; PutDec: HL in decimal.
PutDec:
    LD DE,10000
    LD C,0
    CALL .digit
    LD DE,1000
    CALL .digit
    LD DE,100
    CALL .digit
    LD DE,10
    CALL .digit
    LD A,L
    ADD A,'0'
    JP PutC
.digit:
    LD A,'0'-1
.sub:
    INC A
    OR A
    SBC HL,DE
    JR NC,.sub
    ADD HL,DE
    CP '0'
    JR NZ,.print
    INC C
    DEC C
    RET Z
.print:
    INC C
    JP PutC

; ---------------------------------------------------------------------------
; The text: a buffer with a gap at the cursor. [BufStart, GapStart) is what
; is before the cursor, [GapEnd, BufEnd) what is after it. A line ends with
; CR; the file's LF is dropped on loading and written back on saving.
; ---------------------------------------------------------------------------
; AtStart, AtEnd: Z when the cursor is at the text's start, its end.
; With the paged store, the window's edge is the text's edge only when nothing
; is left in the store on that side: more is brought in first. Keep BC.
AtStart:
    LD HL,(GapStart)
    LD DE,(BufStart)
    OR A
    SBC HL,DE
    RET NZ
    LD HL,BefLen
    CALL Zero24
    RET Z
    PUSH BC
    CALL Refill
    POP BC
    LD HL,(GapStart)
    LD DE,(BufStart)
    OR A
    SBC HL,DE
    RET
AtEnd:
    LD HL,(GapEnd)
    LD DE,(BufEnd)
    OR A
    SBC HL,DE
    RET NZ
    LD HL,AftLen
    CALL Zero24
    RET Z
    PUSH BC
    CALL Refill
    POP BC
    LD HL,(GapEnd)
    LD DE,(BufEnd)
    OR A
    SBC HL,DE
    RET

; ---------------------------------------------------------------------------
; The paged store: on a machine with paged RAM the text may be larger than
; the program area. The memory then holds a window of it, the gap buffer as
; ever, and the store holds what is before the window, [0, BefLen), and what
; is after it, [AftLo, AftLo + AftLen), both in the pages from SBasePage up.
; Whole lines move between the window and the store, so the window starts at
; a line's start and ends after a line's end. Offsets are 24 bits.
; ---------------------------------------------------------------------------
SBasePage   EQU 0x4000        ; the scratch pages TPC and the file manager use, never at the same time
SWindow     EQU 0x8000
SGate       EQU 0x7CFD        ; write 1 to map, 0 to unmap; reads 0x40 when present and closed
SPageLow    EQU 0x7EFD
SPageHigh   EQU 0x7DFD
SAfterBase  EQU 0x02          ; the text after the window is loaded from 128 KiB up (the high byte of the offset)
SCapacity   EQU 0x10          ; 1 MiB of store: offsets below 0x100000
SLow        EQU 0x0C          ; less than 3 KiB of text on a side: bring more in (high byte)
SPull       EQU 0x1000
SRoom       EQU 0x18          ; a gap under 6 KiB: push text out before bringing any in
STight      EQU 0x08          ; a gap under 2 KiB: push text out

; StoreInit: StoreOn = 1 when the machine has the pages: asked through the
; shared machine-identity library, as SYSINFO asks. The store needs the pages
; up to SBasePage + 63, so at least 512 MiB of paged RAM.
StoreInit:
    XOR A
    LD (StoreOn),A
    MACHINEID_PROBE
    RET Z
    MACHINEID_READ SId
    RET Z
    LD A,(SId+7)
    AND 2                     ; capability bit 1: paged RAM
    RET Z
    LD A,(SId+12)
    CP 29
    RET C
    LD BC,SGate
    IN A,(C)
    CP 0x40
    RET NZ
    LD A,1
    LD (StoreOn),A
    RET

    MACHINEID_CODE

; StoreEmpty: nothing in the store.
StoreEmpty:
    LD HL,0
    LD (BefLen),HL
    LD (AftLen),HL
    LD (AftLo),HL
    XOR A
    LD (BefLen+2),A
    LD (AftLen+2),A
    LD A,SAfterBase
    LD (AftLo+2),A
    RET

; 24-bit numbers, low byte first.
; Add24, Sub24: the number at HL plus, minus BC. Sub24: carry when it went below zero.
Add24:
    LD A,(HL)
    ADD A,C
    LD (HL),A
    INC HL
    LD A,(HL)
    ADC A,B
    LD (HL),A
    INC HL
    LD A,(HL)
    ADC A,0
    LD (HL),A
    RET
Sub24:
    LD A,(HL)
    SUB C
    LD (HL),A
    INC HL
    LD A,(HL)
    SBC A,B
    LD (HL),A
    INC HL
    LD A,(HL)
    SBC A,0
    LD (HL),A
    RET
; Copy24: the number at HL to DE.
Copy24:
    LD BC,3
    LDIR
    RET
; Zero24: Z when the number at HL is zero. Keeps BC, DE.
Zero24:
    LD A,(HL)
    INC HL
    OR (HL)
    INC HL
    OR (HL)
    RET
; Cmp24: the number at HL against the one at DE: carry when it is smaller, Z when equal.
Cmp24:
    INC HL
    INC HL
    INC DE
    INC DE
    LD A,(DE)
    LD B,A
    LD A,(HL)
    CP B
    RET NZ
    DEC HL
    DEC DE
    LD A,(DE)
    LD B,A
    LD A,(HL)
    CP B
    RET NZ
    DEC HL
    DEC DE
    LD A,(DE)
    LD B,A
    LD A,(HL)
    CP B
    RET
; Least: BC = the smaller of BC and the 24-bit number at HL.
Least:
    INC HL
    INC HL
    LD A,(HL)
    OR A
    RET NZ
    DEC HL
    LD D,(HL)
    DEC HL
    LD E,(HL)
    LD H,B
    LD L,C
    OR A
    SBC HL,DE
    RET C
    LD B,D
    LD C,E
    RET

; SCopy: BC bytes between the memory at HL and the store at offset ScOff;
; A = 0 into the store, 1 out of it. ScOff is left after the bytes. Each piece
; crosses through SBounce, because a mapped page hides 0x8000-0xBFFF, where
; the text is: while a page is mapped nothing but registers, SBounce and these
; variables is touched, and nothing is called. Interrupts are off for the
; whole copy; the page latches and the interrupt state are put back.
SMAP MACRO
    LD A,(ScOff+1)
    RLCA
    RLCA
    AND 3
    LD E,A
    LD A,(ScOff+2)
    ADD A,A
    ADD A,A
    OR E
    LD BC,SPageLow
    OUT (C),A
    LD B,SPageHigh >> 8
    LD A,SBasePage >> 8
    OUT (C),A
    LD B,SGate >> 8
    LD A,1
    OUT (C),A
    LD HL,(ScOff)
    LD A,H
    AND 0x3F
    OR SWindow >> 8
    LD H,A                    ; HL = where the offset is seen in the window
ENDM
SUNMAP MACRO
    LD BC,SGate
    XOR A
    OUT (C),A
ENDM

SCopy:
    LD (ScSrc),HL
    LD (ScLen),BC
    LD (ScDir),A
    LD A,I
    JP PE,SCopyIff
    LD A,I                ; an interrupt right after LD A,I clears P/V
SCopyIff:
    PUSH AF                   ; the interrupt state, in P/V
    DI
    LD BC,SPageLow
    IN A,(C)
    LD (ScLatch),A
    LD B,SPageHigh >> 8
    IN A,(C)
    LD (ScLatch+1),A
.loop:
    LD HL,(ScLen)
    LD A,H
    OR L
    JP Z,.done
    LD A,H                    ; this piece: at most 128 bytes ...
    OR A
    JR NZ,.full
    LD A,L
    CP 129
    JR C,.have
.full:
    LD A,128
.have:
    LD B,A
    LD HL,(ScOff)             ; ... and not past the end of the page
    LD A,H
    AND 0x3F
    LD H,A
    EX DE,HL
    LD HL,0x4000
    OR A
    SBC HL,DE
    LD A,H
    OR A
    JR NZ,.fits
    LD A,L
    CP B
    JR NC,.fits
    LD B,A
.fits:
    LD A,B
    LD (ScN),A
    LD A,(ScDir)
    OR A
    JR NZ,.out
    LD HL,(ScSrc)             ; into the store
    LD DE,SBounce
    LD A,(ScN)
    LD C,A
    LD B,0
    LDIR
    SMAP
    EX DE,HL
    LD HL,SBounce
    LD A,(ScN)
    LD C,A
    LD B,0
    LDIR
    SUNMAP
    JR .next
.out:
    SMAP                      ; out of the store
    LD DE,SBounce
    LD A,(ScN)
    LD C,A
    LD B,0
    LDIR
    SUNMAP
    LD HL,SBounce
    LD DE,(ScSrc)
    LD A,(ScN)
    LD C,A
    LD B,0
    LDIR
.next:
    LD A,(ScN)
    LD C,A
    LD B,0
    LD HL,(ScSrc)
    ADD HL,BC
    LD (ScSrc),HL
    LD HL,(ScLen)
    OR A
    SBC HL,BC
    LD (ScLen),HL
    LD HL,ScOff
    CALL Add24
    JP .loop
.done:
    LD A,(ScLatch)
    LD BC,SPageLow
    OUT (C),A
    LD A,(ScLatch+1)
    LD B,SPageHigh >> 8
    OUT (C),A
    POP BC                    ; C = the flags saved with the interrupt state
    BIT 2,C
    RET Z
    EI
    RET

; SPeek: A = the store's byte at offset T24.
SPeek:
    LD HL,T24
    LD DE,ScOff
    CALL Copy24
    LD HL,SByte
    LD BC,1
    LD A,1
    CALL SCopy
    LD A,(SByte)
    RET

; Refill: before a key is taken, and when the cursor meets the window's edge:
; room in the gap, and text on both sides of the cursor while the store has
; any. Clobbers everything.
Refill:
    LD A,(StoreOn)
    OR A
    RET Z
    CALL GapSize
    LD A,H
    CP STight
    CALL C,MakeRoom
    LD HL,BefLen
    CALL Zero24
    JR Z,.after
    LD HL,(GapStart)
    LD DE,(BufStart)
    OR A
    SBC HL,DE
    LD A,H
    CP SLow
    JR NC,.after
    CALL NeedRoom
    LD BC,SPull
    CALL PullBefore
.after:
    LD HL,AftLen
    CALL Zero24
    RET Z
    LD HL,(BufEnd)
    LD DE,(GapEnd)
    OR A
    SBC HL,DE
    LD A,H
    CP SLow
    RET NC
    CALL NeedRoom
    LD BC,SPull
    JP PullAfter
GapSize:
    LD HL,(GapEnd)
    LD DE,(GapStart)
    OR A
    SBC HL,DE
    RET
NeedRoom:
    CALL GapSize
    LD A,H
    CP SRoom
    RET NC
; MakeRoom: 8 KiB, or half of it when it is less than 16 KiB, of the larger
; side of the window goes out to the store. Carry when nothing could go.
MakeRoom:
    LD HL,(GapStart)
    LD DE,(BufStart)
    OR A
    SBC HL,DE
    PUSH HL                   ; before the cursor
    LD HL,(BufEnd)
    LD DE,(GapEnd)
    OR A
    SBC HL,DE                 ; after it
    POP DE
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR NC,.tail               ; the after side is the larger, or the same
    EX DE,HL
    CALL .amount
    JP PushBefore
.tail:
    CALL .amount
    JP PushAfter
.amount:
    LD BC,0x2000
    LD A,H
    CP 0x40
    RET NC
    SRL H
    RR L
    LD B,H
    LD C,L
    RET

; PushBefore: about BC bytes, whole lines, from the window's start out to the
; store. Carry when no line ends there or the store has no room.
PushBefore:
    LD HL,(BufStart)
    ADD HL,BC
    DEC HL
.scan:
    PUSH HL
    LD DE,(GapStart)
    OR A
    SBC HL,DE
    POP HL
    CCF
    RET C                     ; up to the cursor: no line end
    LD A,(HL)
    INC HL
    CP CR
    JR NZ,.scan
    LD DE,(BufStart)
    OR A
    SBC HL,DE
    LD (PlK),HL
    LD HL,BefLen              ; it must stay below the text after the window
    LD DE,T24
    CALL Copy24
    LD BC,(PlK)
    LD HL,T24
    CALL Add24
    LD HL,AftLo
    LD DE,T24
    CALL Cmp24
    RET C
    LD HL,BefLen
    LD DE,ScOff
    CALL Copy24
    LD HL,(BufStart)
    LD BC,(PlK)
    XOR A
    CALL SCopy
    LD BC,(PlK)
    LD HL,BefLen
    CALL Add24
    LD HL,(BufStart)          ; the rest of that side down to the start
    LD DE,(PlK)
    ADD HL,DE
    PUSH HL
    EX DE,HL
    LD HL,(GapStart)
    OR A
    SBC HL,DE
    LD B,H
    LD C,L
    POP HL
    LD DE,(BufStart)
    LD A,B
    OR C
    JR Z,.moved
    LDIR
.moved:
    LD HL,(GapStart)
    LD DE,(PlK)
    OR A
    SBC HL,DE
    LD (GapStart),HL
    OR A
    RET

; PushAfter: about BC bytes, whole lines, from the window's end out to the
; store. Carry when no line starts there or the store has no room.
PushAfter:
    LD HL,(BufEnd)
    OR A
    SBC HL,BC
    DEC HL
    PUSH HL                   ; not from before the cursor
    LD DE,(GapEnd)
    OR A
    SBC HL,DE
    POP HL
    JR NC,.scan
    LD HL,(GapEnd)
.scan:
    PUSH HL
    LD DE,(BufEnd)
    OR A
    SBC HL,DE
    POP HL
    CCF
    RET C
    LD A,(HL)
    INC HL
    CP CR
    JR NZ,.scan
; PushAfterAt: the window from HL to its end goes out to the store.
PushAfterAt:
    LD (PlP),HL
    EX DE,HL
    LD HL,(BufEnd)
    OR A
    SBC HL,DE
    RET Z                     ; nothing after it (carry is clear)
    LD (PlK),HL
    LD HL,AftLo
    LD DE,T24
    CALL Copy24
    LD BC,(PlK)
    LD HL,T24
    CALL Sub24
    RET C
    LD HL,T24                 ; and it must stay above the text before the window
    LD DE,BefLen
    CALL Cmp24
    RET C
    LD HL,T24
    LD DE,AftLo
    CALL Copy24
    LD HL,AftLo
    LD DE,ScOff
    CALL Copy24
    LD HL,(PlP)
    LD BC,(PlK)
    XOR A
    CALL SCopy
    LD BC,(PlK)
    LD HL,AftLen
    CALL Add24
    LD HL,(PlP)               ; the rest of that side up to the end
    LD DE,(GapEnd)
    OR A
    SBC HL,DE
    LD B,H
    LD C,L
    LD A,B
    OR C
    JR Z,.moved
    LD HL,(PlP)
    DEC HL
    LD DE,(BufEnd)
    DEC DE
    LDDR
.moved:
    LD HL,(GapEnd)
    LD DE,(PlK)
    ADD HL,DE
    LD (GapEnd),HL
    OR A
    RET

; PullBefore: about BC bytes from the store's text before the window, back to
; a line's start, into the window's start. The caller has made the room.
PullBefore:
    LD H,B
    LD L,C
    LD DE,0x0400
    ADD HL,DE
    LD (PlMax),HL
    LD HL,BefLen
    CALL Least
    LD A,B
    OR C
    RET Z
    LD (PlK),BC
.more:
    LD A,(BefLen+2)           ; all of it?
    OR A
    JR NZ,.room
    LD HL,(BefLen)
    LD DE,(PlK)
    OR A
    SBC HL,DE
    JR Z,.take
.room:
    LD HL,(PlK)
    LD DE,(PlMax)
    OR A
    SBC HL,DE
    JR NC,.take
    LD HL,BefLen              ; the byte before those: a line end?
    LD DE,T24
    CALL Copy24
    LD BC,(PlK)
    INC BC
    LD HL,T24
    CALL Sub24
    CALL SPeek
    CP CR
    JR Z,.take
    LD HL,(PlK)
    INC HL
    LD (PlK),HL
    JR .more
.take:
    LD HL,(GapStart)          ; that side up by as much
    LD DE,(BufStart)
    OR A
    SBC HL,DE
    LD B,H
    LD C,L
    LD A,B
    OR C
    JR Z,.moved
    LD HL,(GapStart)
    DEC HL
    PUSH HL
    LD DE,(PlK)
    ADD HL,DE
    EX DE,HL
    POP HL
    LDDR
.moved:
    LD HL,(GapStart)
    LD DE,(PlK)
    ADD HL,DE
    LD (GapStart),HL
    LD BC,(PlK)
    LD HL,BefLen
    CALL Sub24
    LD HL,BefLen
    LD DE,ScOff
    CALL Copy24
    LD HL,(BufStart)
    LD BC,(PlK)
    LD A,1
    JP SCopy

; PullAfter: about BC bytes from the store's text after the window, up to a
; line's end, onto the window's end.
PullAfter:
    LD H,B
    LD L,C
    LD DE,0x0400
    ADD HL,DE
    LD (PlMax),HL
    LD HL,AftLen
    CALL Least
    LD A,B
    OR C
    RET Z
    LD (PlK),BC
.more:
    LD A,(AftLen+2)
    OR A
    JR NZ,.room
    LD HL,(AftLen)
    LD DE,(PlK)
    OR A
    SBC HL,DE
    JR Z,.take
.room:
    LD HL,(PlK)
    LD DE,(PlMax)
    OR A
    SBC HL,DE
    JR NC,.take
    LD HL,AftLo               ; the last of those: a line end?
    LD DE,T24
    CALL Copy24
    LD BC,(PlK)
    DEC BC
    LD HL,T24
    CALL Add24
    CALL SPeek
    CP CR
    JR Z,.take
    LD HL,(PlK)
    INC HL
    LD (PlK),HL
    JR .more
.take:
    LD HL,(BufEnd)            ; that side down by as much
    LD DE,(GapEnd)
    OR A
    SBC HL,DE
    LD B,H
    LD C,L
    LD HL,(GapEnd)
    LD DE,(PlK)
    PUSH HL
    OR A
    SBC HL,DE
    LD (GapEnd),HL
    EX DE,HL
    POP HL
    LD A,B
    OR C
    JR Z,.moved
    LDIR
.moved:
    LD HL,AftLo
    LD DE,ScOff
    CALL Copy24
    LD HL,(BufEnd)
    LD DE,(PlK)
    OR A
    SBC HL,DE
    LD BC,(PlK)
    LD A,1
    CALL SCopy
    LD BC,(PlK)
    LD HL,AftLo
    CALL Add24
    LD BC,(PlK)
    LD HL,AftLen
    JP Sub24

; StepLeft: the cursor over one character to the left; A = that character.
; The caller has checked AtStart.
StepLeft:
    LD HL,(GapStart)
    DEC HL
    LD (GapStart),HL
    LD A,(HL)
    LD HL,(GapEnd)
    DEC HL
    LD (GapEnd),HL
    LD (HL),A
    RET

; StepRight: the same to the right; the caller has checked AtEnd.
StepRight:
    LD HL,(GapEnd)
    LD A,(HL)
    INC HL
    LD (GapEnd),HL
    LD HL,(GapStart)
    LD (HL),A
    INC HL
    LD (GapStart),HL
    RET

; LineCol: CurCol from the text: how far the cursor is from its line's start.
LineCol:
    LD HL,(GapStart)
    LD DE,(BufStart)
    LD B,0
.back:
    PUSH HL
    OR A
    SBC HL,DE
    POP HL
    JR Z,.done
    DEC HL
    LD A,(HL)
    CP CR
    JR Z,.done
    INC B
    JR NZ,.back
    DEC B                     ; a line longer than 255: the column stays at 255
    JR .back
.done:
    LD A,B
    LD (CurCol),A
    RET

RowDown:
    LD A,(TextRows)
    DEC A
    LD B,A
    LD A,(CurRow)
    CP B
    JR NC,.scroll
    INC A
    LD (CurRow),A
    RET
.scroll:
    LD A,1
    LD (NeedAll),A
    RET

RowUp:
    LD A,(CurRow)
    OR A
    JR Z,.scroll
    DEC A
    LD (CurRow),A
    RET
.scroll:
    LD A,1
    LD (NeedAll),A
    RET

LineDown:
    LD HL,(LineNo)
    INC HL
    LD (LineNo),HL
    JP RowDown
LineUp:
    LD HL,(LineNo)
    DEC HL
    LD (LineNo),HL
    JP RowUp

; ---------------------------------------------------------------------------
; The commands
; ---------------------------------------------------------------------------
CmdRight:
    CALL AtEnd
    RET Z
    CALL StepRight
    CP CR
    JR Z,.line
    LD HL,CurCol
    INC (HL)
    RET
.line:
    XOR A
    LD (CurCol),A
    JP LineDown

CmdLeft:
    CALL AtStart
    RET Z
    CALL StepLeft
    CP CR
    JR Z,.line
    LD HL,CurCol
    DEC (HL)
    RET
.line:
    CALL LineCol
    JP LineUp

CmdHome:
    LD A,(CurCol)
    OR A
    RET Z
    CALL StepLeft
    LD HL,CurCol
    DEC (HL)
    JR CmdHome

CmdEnd:
    CALL AtEnd
    RET Z
    LD HL,(GapEnd)
    LD A,(HL)
    CP CR
    RET Z
    CALL StepRight
    LD HL,CurCol
    INC (HL)
    JR CmdEnd

; ToWant: right along the line to the wanted column, or the line's end.
ToWant:
    LD A,(WantCol)
    LD B,A
    LD A,(CurCol)
    CP B
    RET NC
    CALL AtEnd
    RET Z
    LD HL,(GapEnd)
    LD A,(HL)
    CP CR
    RET Z
    CALL StepRight
    LD HL,CurCol
    INC (HL)
    JR ToWant

CmdUp:
    CALL CmdHome
    CALL AtStart
    RET Z                     ; the first line
    CALL StepLeft             ; over the line end above
    CALL LineUp
    CALL LineCol
    CALL CmdHome
    JP ToWant

CmdDown:
    CALL CmdEnd
    CALL AtEnd
    RET Z                     ; the last line
    CALL StepRight
    XOR A
    LD (CurCol),A
    CALL LineDown
    JP ToWant

CmdPageUp:
    LD A,(TextRows)
    DEC A
    LD B,A
.next:
    PUSH BC
    CALL CmdUp
    POP BC
    DJNZ .next
    LD A,1
    LD (NeedAll),A
    RET

CmdPageDown:
    LD A,(TextRows)
    DEC A
    LD B,A
.next:
    PUSH BC
    CALL CmdDown
    POP BC
    DJNZ .next
    LD A,1
    LD (NeedAll),A
    RET

; Insert: the character in A at the cursor. Carry when the text is full.
Insert:
    LD C,A
    LD HL,(GapEnd)
    LD DE,(GapStart)
    OR A
    SBC HL,DE
    LD A,H
    OR A
    JR NZ,.room
    LD A,L
    CP 2
    JR C,.full
.room:
    LD A,C
    CP CR
    CALL Z,LineMore
    LD HL,(GapStart)
    LD (HL),C
    INC HL
    LD (GapStart),HL
    CALL Touched
    OR A
    RET
.full:
    LD HL,FullText
    CALL Message
    SCF
    RET

CmdChar:
    CALL Insert
    RET C
    LD HL,CurCol
    INC (HL)
    RET

CmdEnter:
    LD A,CR
    CALL Insert
    RET C
    XOR A
    LD (CurCol),A
    CALL LineDown
    LD A,1
    LD (NeedAll),A
    RET

CmdBack:
    CALL AtStart
    RET Z
    LD HL,(GapStart)
    DEC HL
    LD (GapStart),HL
    CALL Touched
    LD A,(HL)
    CP CR
    JR Z,.join
    LD HL,CurCol
    DEC (HL)
    RET
.join:
    CALL LineLess
    CALL LineCol
    CALL LineUp
    LD A,1
    LD (NeedAll),A
    RET

CmdDelete:
    CALL AtEnd
    RET Z
    LD HL,(GapEnd)
    LD A,(HL)
    INC HL
    LD (GapEnd),HL
    CALL Touched
    CP CR
    RET NZ
    CALL LineLess
    LD A,1
    LD (NeedAll),A
    RET

CmdDelLine:
    CALL CmdHome
.next:
    CALL AtEnd
    JR Z,.done
    LD HL,(GapEnd)
    LD A,(HL)
    INC HL
    LD (GapEnd),HL
    CP CR
    JR NZ,.next
    CALL LineLess
.done:
    CALL Touched
    LD A,1
    LD (NeedAll),A
    RET

; ---------------------------------------------------------------------------
; Drawing the text
; ---------------------------------------------------------------------------
; Next: the text's next character from the drawing place (DrawPtr), over the
; gap. Carry at the text's end.
Next:
    LD HL,(DrawPtr)
    LD DE,(GapStart)
    OR A
    SBC HL,DE
    JR NZ,.same
    LD HL,(GapEnd)            ; at the gap: go on after it
    LD (DrawPtr),HL
.same:
    LD HL,(DrawPtr)
    LD DE,(BufEnd)
    OR A
    SBC HL,DE
    JR C,.have
    SCF
    RET
.have:
    LD HL,(DrawPtr)
    LD A,(HL)
    INC HL
    LD (DrawPtr),HL
    OR A
    RET

; DrawRow: the line at DrawPtr on screen row B (0 = the window's first).
; Leaves DrawPtr after the line; DrawEnd = 1 when the text ended on it.
DrawRow:
    LD A,B
    ADD A,2
    LD B,A
    LD C,1
    CALL Goto
    XOR A
    LD (NoInk),A
    LD HL,(ErrLineNo)         ; the line an error is on: white on red, whole
    LD A,H
    OR L
    JR Z,.plain
    LD DE,(DrawLineNo)
    OR A
    SBC HL,DE
    JR NZ,.plain
    LD A,ColErr
    CALL Colours
    LD A,1
    LD (NoInk),A
.plain:
    LD HL,(DrawLineNo)
    INC HL
    LD (DrawLineNo),HL
    LD HL,RowBuf              ; the line, as much of it as the window shows
    LD C,0
.char:
    PUSH HL
    PUSH BC
    CALL Next
    POP BC
    POP HL
    JR C,.ended
    CP CR
    JR Z,.got
    CP ' '
    JR NC,.keep
    LD A,' '                  ; a tab or another control code shows as a space
.keep:
    LD E,A
    LD A,(TextCols)
    CP C
    JR Z,.char                ; past the window's edge: not shown
    LD (HL),E
    INC HL
    INC C
    JR .char
.ended:
    LD A,1
    LD (DrawEnd),A
.got:
    LD (HL),0
    PUSH BC
    CALL Paint
    LD A,InkText
    CALL Ink
    POP BC
    LD A,(TextCols)
    SUB C
    LD B,A
    CALL Spaces
    LD A,(NoInk)
    OR A
    RET Z
    XOR A                     ; after a marked line: the text's own colours again
    LD (NoInk),A
    LD A,0xFF
    LD (CurInk),A
    LD A,ColText
    JP Colours

; Ink: the colour in A for what is printed next, on the colour console; said
; only when it changes.
Ink:
    LD E,A
    LD A,(UseColour)
    OR A
    RET Z
    LD A,(NoInk)              ; a marked line keeps its one colour
    OR A
    RET NZ
    LD A,(Plain)              ; Options, Colours in text: off
    OR A
    JR Z,.set
    LD E,InkText
.set:
    LD A,(CurInk)
    CP E
    RET Z
    LD A,E
    LD (CurInk),A
    LD A,'I'
    CALL Esc2
    LD A,(CurInk)
    ADD A,'0'
    JP PutC

InkText     EQU 6             ; yellow
InkWord     EQU 7             ; white: Pascal's own words
InkString   EQU 5             ; cyan
InkComment  EQU 4             ; green

; Paint: the line in RowBuf, Pascal's words, strings and comments each in
; their colour. A comment that is open at the line's end stays open for the
; next line drawn (InComment: 0, '}' or ')').
Paint:
    LD HL,RowBuf
.next:
    LD A,(HL)
    OR A
    RET Z
    LD A,(InComment)
    OR A
    JR NZ,.comment
    LD A,(HL)
    CP '{'
    JR Z,.brace
    CP '('
    JR Z,.paren
    CP 0x27                   ; a quote: a string
    JR Z,.string
    CALL IsLetter
    JR C,.word
    LD A,InkText
    CALL Ink
    LD A,(HL)
    CALL PutC
    INC HL
    JR .next
.brace:
    LD A,'}'
    LD (InComment),A
    JR .comment
.paren:
    INC HL
    LD A,(HL)
    DEC HL
    CP '*'
    JR Z,.star
    LD A,InkText
    CALL Ink
    LD A,(HL)
    CALL PutC
    INC HL
    JR .next
.star:
    LD A,')'
    LD (InComment),A
    LD A,InkComment
    CALL Ink
    LD A,(HL)                 ; the two characters that open it are not its end
    CALL PutC
    INC HL
    LD A,(HL)
    CALL PutC
    INC HL
    JR .next
.comment:
    LD A,InkComment
    CALL Ink
.inside:
    LD A,(HL)
    OR A
    RET Z
    CALL PutC
    LD A,(InComment)
    CP (HL)
    INC HL
    JR NZ,.inside
    CP '}'
    JR Z,.closed
    DEC HL                    ; a ')' closes only after a '*'
    DEC HL
    LD A,(HL)
    INC HL
    INC HL
    CP '*'
    JR NZ,.inside
.closed:
    XOR A
    LD (InComment),A
    JR .next
.string:
    LD A,InkString
    CALL Ink
    LD A,(HL)
    CALL PutC
    INC HL
.quoted:
    LD A,(HL)
    OR A
    RET Z
    CALL PutC
    LD A,(HL)
    INC HL
    CP 0x27
    JR NZ,.quoted
    JP .next
.word:
    PUSH HL                   ; the word's length
    LD B,0
.length:
    LD A,(HL)
    CALL IsLetter
    JR C,.more
    LD A,(HL)
    CP '0'
    JR C,.measured
    CP '9'+1
    JR NC,.measured
.more:
    INC HL
    INC B
    JR .length
.measured:
    POP HL
    PUSH HL
    PUSH BC
    CALL IsKeyword
    POP BC
    POP HL
    LD A,InkText
    JR NZ,.plain
    LD A,InkWord
.plain:
    PUSH BC
    CALL Ink
    POP BC
.print:
    LD A,(HL)
    CALL PutC
    INC HL
    DJNZ .print
    JP .next

; IsLetter: carry when A is a letter or an underscore.
IsLetter:
    CP '_'
    JR Z,.yes
    AND 0x5F
    CP 'A'
    JR C,.no
    CP 'Z'+1
    RET                       ; carry when below 'Z'+1
.yes:
    SCF
    RET
.no:
    OR A
    RET

; IsKeyword: Z when the B characters at HL are one of Pascal's words,
; whatever their case.
IsKeyword:
    LD DE,Keywords
.entry:
    LD A,(DE)
    OR A
    JR Z,.none
    CP B
    JR NZ,.skip
    PUSH HL
    PUSH DE
    PUSH BC
    INC DE
.compare:
    LD A,(HL)
    AND 0x5F
    LD C,A
    LD A,(DE)
    CP C
    JR NZ,.differs
    INC HL
    INC DE
    DJNZ .compare
    POP BC
    POP DE
    POP HL
    XOR A                     ; Z
    RET
.differs:
    POP BC
    POP DE
    POP HL
.skip:
    LD A,(DE)                 ; to the next entry: a length, then that many letters
    INC A
    ADD A,E
    LD E,A
    JR NC,.entry
    INC D
    JR .entry
.none:
    OR 1                      ; NZ
    RET

KW MACRO word, length
    DB length, word
ENDM
Keywords:
    KW "AND",3
    KW "ARRAY",5
    KW "BEGIN",5
    KW "CASE",4
    KW "CONST",5
    KW "DIV",3
    KW "DO",2
    KW "DOWNTO",6
    KW "ELSE",4
    KW "END",3
    KW "FILE",4
    KW "FOR",3
    KW "FORWARD",7
    KW "FUNCTION",8
    KW "GOTO",4
    KW "IF",2
    KW "IN",2
    KW "LABEL",5
    KW "MOD",3
    KW "NIL",3
    KW "NOT",3
    KW "OF",2
    KW "OR",2
    KW "PACKED",6
    KW "PROCEDURE",9
    KW "PROGRAM",7
    KW "RECORD",6
    KW "REPEAT",6
    KW "SET",3
    KW "STRING",6
    KW "THEN",4
    KW "TO",2
    KW "TYPE",4
    KW "UNTIL",5
    KW "VAR",3
    KW "WHILE",5
    KW "WITH",4
    DB 0

; DrawStart: DrawPtr at the start of the line that is D lines above the
; cursor's (0 = the cursor's own).
DrawStart:
    LD HL,(GapStart)
    LD BC,(BufStart)
.line:
    PUSH HL                   ; back to this line's start
    OR A
    SBC HL,BC
    POP HL
    JR Z,.have
    DEC HL
    LD A,(HL)
    CP CR
    JR NZ,.line
    INC D
    DEC D
    JR Z,.after
    DEC D
    JR .line
.after:
    INC HL
.have:
    LD (DrawPtr),HL
    RET

DrawAll:
    LD A,(TextRows)
; DrawTop: the window's first A rows only.
DrawTop:
    LD (DrawRows),A
    LD A,ColText
    CALL Colours
    LD A,InkText
    LD (CurInk),A
    XOR A
    LD (InComment),A          ; (a comment opened above the window is not known here)
    LD A,(CurRow)
    LD D,A
    CALL DrawStart
    LD A,(CurRow)             ; the first row's line
    LD E,A
    LD D,0
    LD HL,(LineNo)
    OR A
    SBC HL,DE
    LD (DrawLineNo),HL
    XOR A
    LD (DrawEnd),A
    LD (NeedAll),A
    LD B,0
.row:
    PUSH BC
    LD A,(DrawEnd)
    OR A
    JR NZ,.blank
    CALL DrawRow
    JR .next
.blank:
    LD A,B
    ADD A,2
    LD B,A
    LD C,1
    CALL Goto
    LD A,(TextCols)
    LD B,A
    CALL Spaces
.next:
    POP BC
    INC B
    LD A,(DrawRows)
    CP B
    JR NZ,.row
    RET

DrawLine:
    LD A,ColText
    CALL Colours
    LD A,InkText
    LD (CurInk),A
    XOR A
    LD (InComment),A
    LD D,0
    CALL DrawStart
    LD HL,(LineNo)
    LD (DrawLineNo),HL
    XOR A
    LD (DrawEnd),A
    LD A,(CurRow)
    LD B,A
    JP DrawRow

; ---------------------------------------------------------------------------
; The file
; ---------------------------------------------------------------------------
; Load: the file named in FileFcb becomes the text; a file that is not there
; is a new one.
Load:
    CALL StoreEmpty
    LD HL,1
    LD (TotalLines),HL
    XOR A
    LD (SpillN),A
    LD (Spilling),A
    LD HL,(BufStart)
    LD (LoadPtr),HL
    CALL FcbFresh
    LD DE,FileFcb
    LD C,15
    CALL BDOS
    INC A
    JR Z,.loaded
.record:
    LD DE,RecBuf
    LD C,26
    CALL BDOS
    LD DE,FileFcb
    LD C,20
    CALL BDOS
    OR A
    JR NZ,.loaded
    LD HL,RecBuf
    LD B,128
.byte:
    LD A,(HL)
    AND 0x7F
    CP 0x1A
    JR Z,.loaded
    CP LF
    JR Z,.skip
    CP CR
    CALL Z,LineMore
    PUSH HL
    PUSH BC
    LD C,A
    LD A,(Spilling)
    OR A
    JR NZ,.spill
    LD HL,(BufEnd)            ; room for it, and some left to type in
    LD DE,(LoadPtr)
    OR A
    SBC HL,DE
    LD A,(StoreOn)
    OR A
    JR Z,.plain
    LD A,H                    ; with the paged store: the memory keeps a gap, the rest goes out
    CP SRoom
    JR NC,.fits
    LD A,1
    LD (Spilling),A
.spill:
    LD A,(SpillN)
    LD E,A
    LD D,0
    LD HL,SBuf
    ADD HL,DE
    LD (HL),C
    INC A
    LD (SpillN),A
    CP 128
    CALL Z,SpillFlush
    POP BC
    POP HL
    JR .skip
.plain:
    LD A,H
    OR A
    JR NZ,.fits
    POP BC
    POP HL
    JP TooBig
.fits:
    LD HL,(LoadPtr)
    LD (HL),C
    INC HL
    LD (LoadPtr),HL
    POP BC
    POP HL
.skip:
    INC HL
    DJNZ .byte
    JR .record
.loaded:
    CALL SpillFlush
    LD HL,(LoadPtr)           ; the text to the buffer's end: the cursor is at its start
    LD DE,(BufStart)
    OR A
    SBC HL,DE
    LD B,H
    LD C,L
    LD HL,(BufEnd)
    LD A,B
    OR C
    JR Z,.empty
    PUSH BC
    LD HL,(LoadPtr)
    DEC HL
    LD DE,(BufEnd)
    DEC DE
    LDDR
    POP BC
    LD HL,(BufEnd)
    OR A
    SBC HL,BC
.empty:
    LD (GapEnd),HL
    LD HL,(BufStart)
    LD (GapStart),HL
    LD HL,1
    LD (LineNo),HL
    XOR A
    LD (CurCol),A
    LD (WantCol),A
    LD (CurRow),A
    LD (Dirty),A
    LD HL,AftLen              ; with text in the store, the window ends where a line ends
    CALL Zero24
    RET Z
    LD HL,(BufEnd)
.cr:
    DEC HL
    PUSH HL
    LD DE,(GapEnd)
    OR A
    SBC HL,DE
    POP HL
    RET C
    LD A,(HL)
    CP CR
    JR NZ,.cr
    INC HL
    JP PushAfterAt

; SpillFlush: the bytes waiting in SBuf onto the end of the store's text
; after the window. A file larger than the store ends the editor, as one
; larger than memory does without the store.
SpillFlush:
    LD A,(SpillN)
    OR A
    RET Z
    LD HL,AftLo
    LD DE,T24
    CALL Copy24
    LD BC,(AftLen)
    LD HL,T24
    CALL Add24
    LD A,(AftLen+2)
    LD HL,T24+2
    ADD A,(HL)
    LD (HL),A
    CP SCapacity-1
    JP NC,TooBig
    LD HL,T24
    LD DE,ScOff
    CALL Copy24
    LD HL,SBuf
    LD A,(SpillN)
    LD C,A
    LD B,0
    XOR A
    CALL SCopy
    LD A,(SpillN)
    LD C,A
    LD B,0
    LD HL,AftLen
    CALL Add24
    XOR A
    LD (SpillN),A
    RET

FcbFresh:
    LD HL,FileFcb+12
    LD B,24
.zero:
    LD (HL),0
    INC HL
    DJNZ .zero
    RET

; Save: the text to its file, each line end as CR LF, 0x1A after the last
; character. Carry when the disk took no more.
Save:
    CALL FcbFresh
    LD DE,FileFcb
    LD C,19
    CALL BDOS
    CALL FcbFresh
    LD DE,FileFcb
    LD C,22
    CALL BDOS
    INC A
    JR Z,.failed
    XOR A
    LD (RecFill),A
    LD HL,0                   ; the store's text before the window, the window, the store's text after it
    LD (SvOff),HL
    LD (SvOff+2),A
    LD HL,BefLen
    LD DE,SvLeft
    CALL Copy24
    CALL .store
    JP C,.failed
    LD HL,(BufStart)
    LD (DrawPtr),HL
.next:
    CALL Next
    JR C,.tail
    PUSH AF
    CALL .out
    POP BC
    JR C,.failed
    LD A,B
    CP CR
    JR NZ,.next
    LD A,LF
    CALL .out
    JR C,.failed
    JR .next
.tail:
    LD HL,AftLo
    LD DE,SvOff
    CALL Copy24
    LD HL,AftLen
    LD DE,SvLeft
    CALL Copy24
    CALL .store
    JR C,.failed
.end:
    LD A,(RecFill)
    OR A
    JR Z,.close
.fill:
    LD A,0x1A
    CALL .out
    JR C,.failed
    LD A,(RecFill)
    OR A
    JR NZ,.fill
.close:
    LD DE,FileFcb
    LD C,16
    CALL BDOS
    XOR A
    LD (Dirty),A
    RET
.failed:
    LD HL,DiskText
    CALL Message
    SCF
    RET
; .out: A into the record; a full record is written. Carry when it is not.
.out:
    LD C,A
    LD A,(RecFill)
    LD E,A
    LD D,0
    LD HL,RecBuf
    ADD HL,DE
    LD (HL),C
    INC A
    AND 0x7F
    LD (RecFill),A
    RET NZ                    ; (carry is clear after AND)
    LD DE,RecBuf
    LD C,26
    CALL BDOS
    LD DE,FileFcb
    LD C,21
    CALL BDOS
    OR A
    RET Z
    SCF
    RET

; .store: SvLeft bytes of the store from offset SvOff, written as the window's
; text is. Carry when the disk took no more.
.store:
    LD HL,SvLeft
    CALL Zero24
    RET Z
    LD BC,128
    LD HL,SvLeft
    CALL Least
    PUSH BC
    LD HL,SvLeft
    CALL Sub24
    LD HL,SvOff
    LD DE,ScOff
    CALL Copy24
    POP BC
    PUSH BC
    LD HL,SBuf
    LD A,1
    CALL SCopy
    LD HL,ScOff
    LD DE,SvOff
    CALL Copy24
    POP BC
    LD B,C
    LD HL,SBuf
.sbyte:
    LD A,(HL)
    PUSH HL
    PUSH BC
    PUSH AF
    CALL .out
    POP DE                    ; D = the byte
    JR C,.sfail
    LD A,D
    CP CR
    JR NZ,.snext
    LD A,LF
    CALL .out
    JR C,.sfail
.snext:
    POP BC
    POP HL
    INC HL
    DJNZ .sbyte
    JR .store
.sfail:
    POP BC
    POP HL
    SCF
    RET

TooBig:
    CALL Leave
    LD HL,BigText
    CALL PutS
    JP 0

; ---------------------------------------------------------------------------
; The menu: EDIT, then a letter.
; ---------------------------------------------------------------------------
Menu:
    LD HL,MenuHint
    CALL Message
.bar:
    CALL MenuEntry
    CALL MenuLight
    CALL GetKey
    CP ESC
    JR Z,.leave
    CP 0x13
    JR Z,.left
    CP 0x04
    JR Z,.right
    CP CR
    JR Z,.open
    CP 0x18
    JR Z,.open
    AND 0x5F                  ; a title's letter, either case
    LD C,A
    LD B,MenuCount
    LD HL,MenuTable+1
    LD DE,MenuSize
.title:
    LD A,(HL)
    CP C
    JR Z,.titled
    ADD HL,DE
    DJNZ .title
    JR .bar
.titled:
    LD A,MenuCount
    SUB B
    LD (MenuSel),A
    CALL .unlit
    JR .open
.left:
    LD A,(MenuSel)
    OR A
    JR NZ,.lower
    LD A,MenuCount
.lower:
    DEC A
    JR .moved
.right:
    LD A,(MenuSel)
    INC A
    CP MenuCount
    JR C,.moved
    XOR A
.moved:
    LD (MenuSel),A
    CALL .unlit
    JR .bar
.leave:
    CALL .unlit
    JP StatusKeys
.unlit:
    LD B,0
    LD HL,MenuText
    JP Bar

; The chosen menu, open: its lines in a frame under its title.
.open:
    CALL MenuEntry
    CALL MenuLight
    CALL TargetRefresh
    XOR A
    LD (ItemSel),A
.draw:
    CALL MenuBox
    CALL GetKey
    CP ESC
    JP Z,.shut
    CP 0x13
    JR Z,.toleft
    CP 0x04
    JR Z,.toright
    CP 0x05
    JR Z,.up
    CP 0x18
    JR Z,.down
    CP CR
    JR Z,.run
    AND 0x5F
    LD C,A
    LD B,0                    ; a line's letter
    LD HL,(MenuItems)
.letter:
    LD A,(HL)
    OR A
    JR Z,.draw
    CP C
    JR Z,.lettered
    CALL ItemNext
    INC B
    JR .letter
.lettered:
    LD A,B
    LD (ItemSel),A
.run:
    LD A,(ItemSel)
    CALL ItemAt
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    PUSH DE
    CALL .shut
    RET                       ; into the line's command; it returns to the loop
.up:
    LD A,(ItemSel)
    OR A
    JR NZ,.upper
    LD A,(MenuLines)
.upper:
    DEC A
    LD (ItemSel),A
    CALL ItemAt
    LD A,(HL)
    DEC A                     ; a rule is passed over
    JR Z,.up
    JR .draw
.down:
    LD A,(MenuLines)
    LD B,A
    LD A,(ItemSel)
    INC A
    CP B
    JR C,.downer
    XOR A
.downer:
    LD (ItemSel),A
    CALL ItemAt
    LD A,(HL)
    DEC A
    JR Z,.down
    JR .draw
; Left and right with a menu open: the neighbour's menu, open.
.toleft:
    CALL .restore
    LD A,(MenuSel)
    OR A
    JR NZ,.before
    LD A,MenuCount
.before:
    DEC A
    JR .neighbour
.toright:
    CALL .restore
    LD A,(MenuSel)
    INC A
    CP MenuCount
    JR C,.neighbour
    XOR A
.neighbour:
    LD (MenuSel),A
    JP .open
; .shut: the text back where the menu was, and the keys on the last line.
.shut:
    CALL .restore
    JP StatusLine
.restore:
    LD A,(MenuLines)
    INC A
    JP TopRestore

; MenuLight: the chosen menu's title, lit in the bar.
MenuLight:
    LD A,ColSel
    CALL Colours
    LD B,0
    LD A,(MenuCol)
    DEC A
    LD C,A
    CALL Goto
    LD A,' '
    CALL PutC
    LD HL,(MenuName)
    CALL PutS
    LD A,' '
    JP PutC

; MenuEntry: the chosen menu's column, name, width and lines, from the table.
MenuEntry:
    LD A,(MenuSel)
    LD L,A
    LD H,0
    LD E,L
    LD D,H
    ADD HL,HL
    ADD HL,DE
    ADD HL,HL
    ADD HL,DE                 ; * 7
    LD DE,MenuTable
    ADD HL,DE
    LD A,(HL)
    LD (MenuCol),A
    INC HL
    INC HL
    LD A,(HL)
    LD (MenuWide),A
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (MenuName),DE
    INC HL
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (MenuItems),DE
    EX DE,HL                  ; count its lines
    LD B,0
.count:
    LD A,(HL)
    OR A
    JR Z,.counted
    CALL ItemNext
    INC B
    JR .count
.counted:
    LD A,B
    LD (MenuLines),A
    RET

; ItemNext: HL from one menu line to the next. A line is its letter, its
; command and its text; a rule between groups is the byte 1 alone. Keeps BC.
ItemNext:
    LD A,(HL)
    INC HL
    DEC A
    RET Z
    INC HL
    INC HL
.text:
    LD A,(HL)
    INC HL
    OR A
    JR NZ,.text
    RET
; ItemAt: HL = line A of the open menu.
ItemAt:
    LD HL,(MenuItems)
    OR A
    RET Z
    LD B,A
.next:
    CALL ItemNext
    DJNZ .next
    RET

; MenuBox: the open menu in its single-line frame: the chosen line green, a
; line's key at its right (the text after a tab), rules between groups.
MenuBox:
    LD A,ColBar
    CALL Colours
    LD B,1
    CALL .at
    LD A,0x2A
    CALL Shape
    CALL .rule
    LD A,0x22
    CALL Shape
    LD HL,(MenuItems)
    LD E,0                    ; E = the line's number
.line:
    LD A,(HL)
    OR A
    JP Z,.bottom
    LD A,E
    LD (MbRow),A
    ADD A,2
    LD B,A
    CALL .at
    LD A,(HL)
    CP 1
    JR NZ,.item
    INC HL
    LD (MbNext),HL
    LD A,0x26                 ; a rule, joined to the sides
    CALL Shape
    CALL .rule
    LD A,0x21
    CALL Shape
    JP .on
.item:
    INC HL
    INC HL
    INC HL
    LD (MbText),HL
    LD A,0x20
    CALL Shape
    LD A,(ItemSel)
    LD HL,MbRow
    CP (HL)
    LD A,ColSel
    JR Z,.colour
    LD A,ColBar
.colour:
    LD (ItemCol),A
    CALL Colours
    LD A,' '
    CALL PutC
    LD A,(MenuWide)
    LD (MbLeft),A
    LD HL,(MbText)
.char:
    LD A,(HL)
    INC HL
    OR A
    JR Z,.pad
    CP 9
    JR Z,.hint
    CP '~'
    JR Z,.hot
    CALL PutC
    CALL .used
    JR .char
.hot:
    LD A,(ItemCol)
    CP ColSel
    JR Z,.char                ; the lit line keeps one colour
    LD A,ColHot
    CALL Colours
    LD A,(HL)
    INC HL
    CALL PutC
    LD A,(ItemCol)
    CALL Colours
    CALL .used
    JR .char
.hint:
    PUSH HL
    LD B,0
.len:
    LD A,(HL)
    INC HL
    OR A
    JR Z,.lend
    INC B
    JR .len
.lend:
    LD (MbNext),HL
    LD A,(MbLeft)
    SUB B
    LD B,A
    CALL Spaces
    POP HL
    CALL PutS
    JR .close
.pad:
    LD (MbNext),HL
    LD A,(MbLeft)
    LD B,A
    CALL Spaces
.close:
    LD A,' '
    CALL PutC
    LD A,ColBar
    CALL Colours
    LD A,0x20
    CALL Shape
.on:
    LD HL,(MbNext)
    LD A,(MbRow)
    INC A
    LD E,A
    JP .line
.used:
    LD A,(MbLeft)
    DEC A
    LD (MbLeft),A
    RET
.bottom:
    LD A,E
    ADD A,2
    LD B,A
    CALL .at
    LD A,0x23
    CALL Shape
    CALL .rule
    LD A,0x29
    JP Shape
; .at: the cursor at row B, on the frame's left side. Keeps DE, HL.
.at:
    LD A,(MenuCol)
    DEC A
    LD C,A
    JP Goto
.rule:
    LD A,(MenuWide)
    ADD A,2
    LD B,A
    LD A,0x27
    JP Shapes

; The menus' commands.
MenuSave:
    CALL Save
    RET C
    JP StatusKeys
; SaveAs: the text under another name; that is its file from then on.
SaveAs:
    LD HL,SaveAsText
    CALL Prompt
    RET C
    LD A,B
    OR A
    RET Z
    LD HL,InBuf
    LD DE,FileFcb
    CALL ParseName
    CALL Save
    RET C
    JP Redraw
MenuQuit:
    LD A,(Dirty)
    OR A
    JR Z,.leave
    LD HL,AskSave
    CALL Message
    CALL GetKey
    AND 0x5F
    CP 'N'
    JR Z,.leave
    CP 'Y'
    JP NZ,StatusKeys
    CALL Save
    RET C
.leave:
    CALL Leave
    JP 0
MenuAgain:
    LD A,1
    LD (FindAgain),A
    JP Find
MenuDelLine:
    CALL CmdDelLine
    LD A,(CurCol)
    LD (WantCol),A
    RET
MenuColours:
    LD A,(Plain)
    XOR 1
    LD (Plain),A
MenuRedraw:
    LD A,1
    LD (NeedAll),A
    RET
; MenuKeys: the keys, listed over the text until a key is pressed.
MenuKeys:
    LD A,ColBar
    CALL Colours
    LD HL,HelpText
    LD B,3
.line:
    LD A,(HL)
    OR A
    JR Z,.shown
    PUSH BC
    LD C,4
    CALL Goto
    CALL PutS
    INC HL
    POP BC
    INC B
    JR .line
.shown:
    CALL GetKey
    JP Redraw

; PrimaryAsk: the file Make, Build and Run compile, when it is not the one in
; the window (a program whose include file is being edited). Nothing typed:
; none.
PrimaryAsk:
    LD HL,PrimaryText
    CALL Prompt
    RET C
    LD A,B
    OR A
    JR NZ,.named
    LD A,' '
    LD (PrimaryFcb+1),A
    RET
.named:
    LD HL,InBuf
    LD DE,PrimaryFcb
    JP ParseName

; ParseName: the name at HL (it ends with 0) into the 12 bytes at DE: d:, the
; eight and the three in capitals, PAS when it has no type; a '*' fills the
; rest of its part with '?'.
ParseName:
    LD (PnFcb),DE
    XOR A
    LD (DE),A
    INC DE
    LD B,11
.blank:
    LD A,' '
    LD (DE),A
    INC DE
    DJNZ .blank
    INC HL
    LD A,(HL)
    DEC HL
    CP ':'
    JR NZ,.name
    LD A,(HL)
    AND 0x5F
    SUB 'A'-1
    LD DE,(PnFcb)
    LD (DE),A
    INC HL
    INC HL
.name:
    LD DE,(PnFcb)
    INC DE
    LD B,8
    CALL .part
    PUSH HL
    LD HL,(PnFcb)
    LD DE,9
    ADD HL,DE
    EX DE,HL
    POP HL
    LD A,(HL)
    CP '.'
    JR NZ,.pas
    INC HL
    LD B,3
    JR .part
.pas:
    LD HL,TypePas
    LD BC,3
    LDIR
    RET
; .part: up to B characters of the name at HL to DE; what is longer is passed over.
.part:
    LD A,(HL)
    OR A
    RET Z
    CP '.'
    RET Z
    INC HL
    CP '*'
    JR Z,.star
    INC B
    DEC B
    JR Z,.part
    CP 'a'
    JR C,.keep
    CP 'z'+1
    JR NC,.keep
    AND 0x5F
.keep:
    LD (DE),A
    INC DE
    DEC B
    JR .part
.star:
    INC B
    DEC B
    JR Z,.part
    LD A,'?'
    LD (DE),A
    INC DE
    DEC B
    JR .star

; TextAt: A = the text's character at offset A from its start, when that part
; is in memory; carry past the end.
TextAt:
    LD E,A
    LD D,0
    LD HL,(GapStart)
    LD BC,(BufStart)
    OR A
    SBC HL,BC                 ; what is before the cursor
    LD B,H
    LD C,L
    OR A
    SBC HL,DE
    JR C,.after
    JR Z,.after
    LD HL,(BufStart)
    ADD HL,DE
    LD A,(HL)
    OR A
    RET
.after:
    EX DE,HL
    OR A
    SBC HL,BC                 ; the offset in what is after the cursor
    LD DE,(GapEnd)
    ADD HL,DE
    PUSH HL
    LD DE,(BufEnd)
    OR A
    SBC HL,DE
    POP HL
    CCF
    RET C
    LD A,(HL)
    OR A
    RET

; TargetIs: TargetPaged = 1 when the text's first line is {$P+}: a paged
; program (TPC puts its procedures into pages of paged RAM). Left as it was
; when the text's start is out in the paged store.
TargetIs:
    XOR A
    LD (TargetSide),A
    LD HL,TargetMarkSide          ; {side}: a side process (hc2000-side-processes)
    CALL TargetMatch
    LD A,(TargetPaged)
    LD (TargetSide),A
    LD HL,TargetMark
; TargetMatch: TargetPaged = 1 when the text starts with the line at HL.
TargetMatch:
    LD (TargetAt),HL
    XOR A
    LD (TargetPaged),A
    LD HL,BefLen
    CALL Zero24
    RET NZ
    LD B,0
.next:
    LD HL,(TargetAt)
    LD E,B
    LD D,0
    ADD HL,DE
    LD A,(HL)
    OR A
    JR Z,.yes
    LD C,A
    PUSH BC
    LD A,B
    CALL TextAt
    POP BC
    RET C
    CP 'p'
    JR NZ,.same
    LD A,'P'
.same:
    CP C
    RET NZ
    INC B
    JR .next
.yes:
    LD A,1
    LD (TargetPaged),A
    RET

; TargetRefresh: the Compile menu's Target line says what the source says.
TargetRefresh:
    CALL TargetIs
    LD HL,TargetClassic
    LD A,(TargetPaged)
    OR A
    JR Z,.side
    LD HL,TargetPages
.side:
    LD A,(TargetSide)
    OR A
    JR Z,.copy
    LD HL,TargetSides
.copy:
    LD DE,TargetHint
    LD BC,12
    LDIR
    RET

; TargetToggle: the next target: classic, then paged ({$P+} goes in as the
; text's first line), then a side process ({side} in its place: Compile
; then makes NAME.SZ with PROC SZ, hc2000-side-processes), then classic
; again (the line comes out). The cursor ends on the line it was on.
TargetToggle:
    CALL TargetIs
    LD HL,(LineNo)
    LD (BackLine),HL
    LD A,(CurCol)
    LD (BackCol),A
.top:
    LD HL,(LineNo)
    DEC HL
    LD A,H
    OR L
    JR Z,.attop
    CALL CmdUp
    JR .top
.attop:
    CALL CmdHome
    LD A,(TargetSide)
    OR A
    JR NZ,.remove
    LD A,(TargetPaged)
    OR A
    JR Z,.add
    CALL CmdDelLine               ; paged: {$P+} out, {side} in, the lines as many
    LD HL,(BackLine)
    DEC HL
    LD (BackLine),HL
    LD HL,TargetMarkSide
    JR .char
.remove:
    CALL CmdDelLine
    LD HL,(BackLine)
    DEC HL
    LD A,H
    OR L
    JR NZ,.back
    INC HL
    JR .back
.add:
    LD HL,TargetMark
.char:
    LD A,(HL)
    CP CR
    JR Z,.added
    PUSH HL
    CALL CmdChar
    POP HL
    INC HL
    JR .char
.added:
    CALL CmdEnter
    LD HL,(BackLine)
    INC HL
.back:
    LD (BackLine),HL
.down:
    LD HL,(LineNo)
    LD DE,(BackLine)
    OR A
    SBC HL,DE
    JR NC,.column
    LD HL,(LineNo)
    PUSH HL
    CALL CmdDown
    POP DE
    LD HL,(LineNo)
    OR A
    SBC HL,DE
    JR NZ,.down               ; (the last line: no further)
.column:
    LD A,(BackCol)
    LD (WantCol),A
    CALL CmdHome
    CALL ToWant
    LD A,1
    LD (NeedAll),A
    RET

; ---------------------------------------------------------------------------
; The messages window: under the text, the compiler's messages of the last
; compile. Window 2 of the drawing.
; ---------------------------------------------------------------------------
; MsgToggle: opened, or closed; the text's window takes or gives the rows.
MsgToggle:
    LD A,(MsgOpen)
    XOR 1
    LD (MsgOpen),A
    JR NZ,.resize
    LD HL,0                   ; closed: the error's line is no longer marked
    LD (ErrLineNo),HL
    XOR A
    LD (MsgFocus),A
.resize:
    CALL Layout
    JP Redraw

; MsgDraw: the window: its frame, its title and marks, its two lines.
MsgDraw:
    LD A,ColFrame
    CALL Colours
    LD A,(EdgeRow)
    INC A
    LD B,A
    LD C,0
    CALL Goto
    LD A,0x2A
    CALL Shape
    LD A,(ScrCols)
    SUB 2
    LD B,A
    LD A,0x27
    CALL Shapes
    LD A,0x22
    CALL Shape
    LD HL,MsgLine1
    LD D,2
    CALL .text
    LD HL,MsgLine2
    LD D,3
    CALL .text
    LD A,(EdgeRow)
    ADD A,4
    LD B,A
    LD C,0
    CALL Goto
    LD A,0x23
    CALL Shape
    LD A,(ScrCols)
    SUB 2
    LD B,A
    LD A,0x27
    CALL Shapes
    LD A,0x29
    CALL Shape
    LD A,(EdgeRow)            ; the title in the top edge's middle
    INC A
    LD B,A
    LD A,(ScrCols)
    SUB MsgTitleLen
    SRL A
    LD C,A
    CALL Goto
    LD HL,MsgTitle
    CALL PutS
    LD A,(Rich)
    OR A
    RET Z
    LD A,(EdgeRow)
    INC A
    LD B,A
    LD A,'2'
    JP MarksAt
; .text: the line at HL on the window's row D (from its top edge), between the sides.
.text:
    PUSH HL
    LD A,(EdgeRow)
    ADD A,D
    LD B,A
    LD C,0
    CALL Goto
    LD A,0x20
    CALL Shape
    LD A,' '
    CALL PutC
    POP HL
    LD A,(ScrCols)
    SUB 3
    LD B,A
.char:
    LD A,(HL)
    OR A
    JR Z,.fill
    CALL PutC
    INC HL
    DJNZ .char
    JR .side
.fill:
    CALL Spaces
.side:
    LD A,0x20
    JP Shape

; MsgCompose: the window's two lines from what TPC handed back (Rec, the
; error's words): the file compiled, and the outcome.
MsgCompose:
    LD A,(CurUser)
    LD (PtUser),A
    LD HL,CompilingText
    LD DE,MsgLine1
    CALL CopyText
    EX DE,HL
    LD DE,MainFcb
    CALL PathText
    LD DE,MsgLine2
    LD A,(Rec+TbStatus)
    CP 2
    JR Z,.error
    LD HL,NoErrorsText
    JP CopyText
.error:
    LD HL,(Rec+TbLine)
    LD A,H
    OR L
    JR Z,.words
    EX DE,HL                  ; FILE.TYP(line):
    PUSH HL
    LD DE,Rec+TbFile+1
    POP HL
    LD B,8
    CALL NamePart
    LD (HL),'.'
    INC HL
    LD B,3
    CALL NamePart
    LD (HL),'('
    INC HL
    EX DE,HL
    LD HL,(Rec+TbLine)
    CALL DecTo
    EX DE,HL
    LD (HL),')'
    INC HL
    LD (HL),':'
    INC HL
    LD (HL),' '
    INC HL
    EX DE,HL
.words:
    LD HL,ErrorText
    CALL CopyText
    LD A,(Rec+TbError)
    LD L,A
    LD H,0
    CALL DecTo
    LD A,(ErrWords)
    OR A
    JR Z,.end
    LD A,':'
    LD (DE),A
    INC DE
    LD A,' '
    LD (DE),A
    INC DE
    LD HL,ErrWords
    JP CopyText
.end:
    XOR A
    LD (DE),A
    RET

; CopyText: the text at HL (it ends with 0) to DE, its 0 too; DE is left on that 0.
CopyText:
    LD A,(HL)
    LD (DE),A
    OR A
    RET Z
    INC HL
    INC DE
    JR CopyText

; DecTo: HL in decimal to DE; DE is left after it.
DecTo:
    LD BC,-10000
    CALL .digit
    LD BC,-1000
    CALL .digit
    LD BC,-100
    CALL .digit
    LD BC,-10
    CALL .digit
    LD A,L
    ADD A,'0'
    LD (DE),A
    INC DE
    XOR A
    LD (DecAny),A
    RET
.digit:
    LD A,'0'-1
.count:
    INC A
    ADD HL,BC
    JR C,.count
    SBC HL,BC
    CP '0'
    JR NZ,.put
    PUSH AF
    LD A,(DecAny)
    OR A
    JR NZ,.zero
    POP AF
    RET
.zero:
    POP AF
.put:
    LD (DE),A
    INC DE
    LD A,1
    LD (DecAny),A
    RET

MenuCount   EQU 8
MenuSize    EQU 7
ColSel      EQU 0x20          ; black on green: the chosen title or line
ColErr      EQU 0x97          ; white on red: the line an error is on
; A menu: its title's column, its letter, its lines' width, its name, its lines.
MenuTable:
    DB 1,'F',14
    DW NameFile,ItemsFile
    DB 7,'E',16
    DW NameEdit,ItemsEdit
    DB 13,'S',15
    DW NameSearch,ItemsSearch
    DB 21,'R',8
    DW NameRun,ItemsRun
    DB 26,'C',24
    DW NameCompile,ItemsCompile
    DB 35,'O',16
    DW NameOptions,ItemsOptions
    DB 44,'W',8
    DW NameWindow,ItemsWindow
    DB 52,'H',6
    DW NameHelp,ItemsHelp
NameFile:    DB "File",0
NameEdit:    DB "Edit",0
NameSearch:  DB "Search",0
NameRun:     DB "Run",0
NameCompile: DB "Compile",0
NameOptions: DB "Options",0
NameWindow:  DB "Window",0
NameHelp:    DB "Help",0
; A line: its letter, its command, its text ('~' before the letter; after a
; tab, its key, shown at the right). The byte 1 alone is a rule.
ItemsFile:
    DB 'O'
    DW Open
    DB "~Open...",9,"^O",0
    DB 'S'
    DW MenuSave
    DB "~Save",9,"^W",0
    DB 'A'
    DW SaveAs
    DB "Save ~as...",0
    DB 1
    DB 'Q'
    DW MenuQuit
    DB "~Quit",9,"^Q",0
    DB 0
ItemsEdit:
    DB 'D'
    DW MenuDelLine
    DB "~Delete line",9,"^Y",0
    DB 0
ItemsSearch:
    DB 'F'
    DW Find
    DB "~Find...",9,"^N",0
    DB 'A'
    DW MenuAgain
    DB "Find ~again",9,"^L",0
    DB 0
ItemsRun:
    DB 'R'
    DW Run
    DB "~Run",9,"^U",0
    DB 0
ItemsCompile:
    DB 'C'
    DW Compile
    DB "~Compile",9,"^K",0
    DB 'M'
    DW Make
    DB "~Make",0
    DB 'B'
    DW Make
    DB "~Build",0
    DB 1
    DB 'T'
    DW TargetToggle
    DB "~Target...",9
TargetHint: DB "classic .COM",0
    DB 'P'
    DW PrimaryAsk
    DB "~Primary file...",0
    DB 'E'
    DW MsgToggle
    DB "Compiler m~essages",9,"^P",0
    DB 0
ItemsOptions:
    DB 'C'
    DW MenuColours
    DB "~Colours in text",0
    DB 0
ItemsWindow:
    DB 'R'
    DW MenuRedraw
    DB "~Redraw",0
    DB 0
ItemsHelp:
    DB 'K'
    DW MenuKeys
    DB "~Keys",0
    DB 0
TargetClassic: DB "classic .COM"
TargetPages:   DB "paged   .PGS"
TargetSides:   DB "side Z80 .SZ"
TargetMark:    DB "{$P+}",13,0
TargetMarkSide: DB "{side}",13,0
HelpText:
    DB " EDIT            the menus; in them EDIT goes back        ",0
    DB " ^E ^X ^S ^D     up, down, left, right (the arrow keys)   ",0
    DB " ^A  ^F          to the line's start, to its end          ",0
    DB " ^R  ^C          a page up, a page down                   ",0
    DB " DELETE  ^G      the character before, the one under      ",0
    DB " ^Y   TAB        deletes the line; two spaces             ",0
    DB " ^O  ^W  ^Q      Open, Save, Quit                         ",0
    DB " ^N  ^L          Find, Find again                         ",0
    DB " ^K  ^U  ^P      Compile, Run, the compiler's messages    ",0
    DB "                                                          ",0
    DB " Any key goes back to the text.                           ",0
    DB 0

; Prompt: the label at HL on the status line and a line typed after it, into
; InBuf (zero-terminated, B = its length). DELETE takes a character back,
; ENTER ends it, EDIT gives it up (carry).
Prompt:
    CALL Message
    LD HL,InBuf
    LD B,0
.key:
    CALL GetKey
    CP ESC
    JR Z,.cancel
    CP CR
    JR Z,.done
    CP 0x7F
    JR Z,.back
    CP ' '
    JR C,.key
    LD C,A
    LD A,B
    CP InMax
    JR Z,.key
    LD (HL),C
    INC HL
    INC B
    LD A,C
    CALL PutC
    JR .key
.back:
    LD A,B
    OR A
    JR Z,.key
    DEC HL
    DEC B
    LD A,8
    CALL PutC
    LD A,' '
    CALL PutC
    LD A,8
    CALL PutC
    JR .key
.done:
    LD (HL),0
    PUSH BC
    CALL StatusKeys
    POP BC
    OR A
    RET
.cancel:
    CALL StatusKeys
    SCF
    RET

; Open: another file. A changed text is asked about first.
Open:
    LD A,(Dirty)
    OR A
    JR Z,.ask
    LD HL,AskSave
    CALL Message
    CALL GetKey
    AND 0x5F
    CP 'N'
    JR Z,.ask
    CP 'Y'
    JP NZ,StatusKeys
    CALL Save
    RET C
.ask:
; The Open dialog, over the editor, as drawn: the name's field (it holds the
; mask the files are listed by), the folder's files, the drive's folders, Open
; and Cancel, and under them the folder with the mask and the chosen file's
; size. TAB goes from part to part; the arrows choose in a list; ENTER takes
; the name typed, lists by a mask, opens the chosen file, shows the chosen
; folder, or presses the button; EDIT gives up. A file opened from another
; folder makes that folder the working one, for the shell too (0x0004), as CD
; does.
DlgW        EQU 54
DlgH        EQU 14
DlgTop      EQU 5
DlgRows     EQU 6             ; rows of the two lists
DlgNameMax  EQU 20
ColField    EQU 0x0F          ; white on blue: the name's field
ColButton   EQU 0x20          ; black on green: a button
ColButtonOn EQU 0xA7          ; white on green: the button ENTER presses
OpenDialog:
    LD A,(ScrCols)
    SUB DlgW
    SRL A
    LD (DlgLeft),A
    LD A,(CurUser)
    LD (DlgUser),A
    LD (FoldSel),A
    CP 16-DlgRows+1
    JR C,.top
    LD A,16-DlgRows
.top:
    LD (FoldTop),A
    LD HL,DefaultMask
    LD DE,DlgName
    CALL CopyText
    LD A,5
    LD (DlgNameLen),A
    LD A,1
    LD (DlgFresh),A           ; the first character typed replaces the mask
    CALL DlgSetMask
    CALL ListFill
    XOR A
    LD (FileSel),A
    LD (FileTop),A
    LD (DlgFocus),A
    CALL DlgFrame
    CALL DlgParts
.key:
    LD B,2                    ; the cursor after the name
    LD A,(DlgNameLen)
    ADD A,2
    LD C,A
    CALL DlgAt
    CALL GetKey
    CP ESC
    JP Z,.cancel
    CP 9
    JR NZ,.nottab
    LD A,(DlgFocus)
    INC A
    CP 5
    JR C,.focus
    XOR A
.focus:
    LD (DlgFocus),A
    CALL DlgParts
    JR .key
.nottab:
    LD C,A
    LD A,(DlgFocus)
    OR A
    JP Z,.name
    DEC A
    JP Z,.files
    DEC A
    JP Z,.folders
    DEC A
    JR Z,.open
    LD A,C                    ; Cancel
    CP CR
    JR NZ,.key
.cancel:
    JP Redraw
.open:
    LD A,C
    CP CR
    JR NZ,.key
    LD A,(ListCount)
    OR A
    JP NZ,.take
    JP .typed

; The name's field.
.name:
    LD A,C
    CP CR
    JR Z,.entered
    CP 0x7F
    JR Z,.rub
    CP ' '+1
    JP C,.key
    LD A,(DlgFresh)
    OR A
    JR Z,.append
    XOR A
    LD (DlgFresh),A
    LD (DlgNameLen),A
    LD (DlgName),A
.append:
    LD A,(DlgNameLen)
    CP DlgNameMax
    JP NC,.key
    LD E,A
    LD D,0
    LD HL,DlgName
    ADD HL,DE
    LD (HL),C
    INC HL
    LD (HL),0
    INC A
    LD (DlgNameLen),A
    CALL DlgNameDraw
    JP .key
.rub:
    XOR A
    LD (DlgFresh),A
    LD A,(DlgNameLen)
    OR A
    JP Z,.key
    DEC A
    LD (DlgNameLen),A
    LD E,A
    LD D,0
    LD HL,DlgName
    ADD HL,DE
    LD (HL),0
    CALL DlgNameDraw
    JP .key
.entered:
    LD HL,DlgName             ; a mask lists; a name opens
.wild:
    LD A,(HL)
    OR A
    JR Z,.typed
    CP '*'
    JR Z,.mask
    CP '?'
    JR Z,.mask
    INC HL
    JR .wild
.mask:
    CALL DlgSetMask
    CALL ListFill
    XOR A
    LD (FileSel),A
    LD (FileTop),A
    LD A,(ListCount)          ; with files: on to them
    OR A
    JR Z,.listed
    LD A,1
    LD (DlgFocus),A
.listed:
    CALL DlgParts
    JP .key
.typed:
    LD A,(DlgNameLen)
    OR A
    JP Z,.key
    LD HL,DlgName
    LD DE,DlgFcb
    CALL ParseName
    JP .go

; The files.
.files:
    LD A,(ListCount)
    OR A
    JP Z,.key
    LD A,C
    CP CR
    JR Z,.take
    LD B,2
    CP 0x18
    JR Z,.fplus
    CP 0x05
    JR Z,.fminus
    LD B,1
    CP 0x04
    JR Z,.fplus
    CP 0x13
    JR Z,.fminus
    JP .key
.fplus:
    LD A,(ListCount)
    LD C,A
    LD A,(FileSel)
    ADD A,B
    CP C
    JP NC,.key
    JR .fset
.fminus:
    LD A,(FileSel)
    SUB B
    JP C,.key
.fset:
    LD (FileSel),A
    SRL A                     ; its row: kept among the rows shown
    LD HL,FileTop
    CP (HL)
    JR NC,.fbelow
    LD (HL),A
    JR .fshow
.fbelow:
    SUB DlgRows-1
    JR C,.fshow
    CP (HL)
    JR C,.fshow
    JR Z,.fshow
    LD (HL),A
.fshow:
    CALL DlgFiles
    CALL DlgInfo
    JP .key
.take:
    LD A,(FileSel)
    CALL ListAt
    LD DE,DlgFcb+1
    LD B,11
.tname:
    LD A,(HL)
    AND 0x7F
    LD (DE),A
    INC HL
    INC DE
    DJNZ .tname
    LD A,(DlgMask)
    LD (DlgFcb),A
.go:
    LD A,(DlgUser)            ; the folder shown becomes the working folder
    LD HL,CurUser
    CP (HL)
    JR Z,.same
    LD (HL),A
    LD E,A
    LD C,32
    CALL BDOS
    LD A,(CurUser)
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    LD B,A
    LD A,(0x0004)
    AND 0x0F
    OR B
    LD (0x0004),A
.same:
    LD HL,DlgFcb
    LD DE,FileFcb
    LD BC,12
    LDIR
    CALL Load
    JP Redraw

; The folders.
.folders:
    LD A,C
    CP CR
    JR Z,.fchoose
    CP 0x18
    JR Z,.dplus
    CP 0x05
    JP NZ,.key
    LD A,(FoldSel)
    OR A
    JP Z,.key
    DEC A
    JR .dset
.dplus:
    LD A,(FoldSel)
    CP 15
    JP NC,.key
    INC A
.dset:
    LD (FoldSel),A
    LD HL,FoldTop
    CP (HL)
    JR NC,.dbelow
    LD (HL),A
    JR .dshow
.dbelow:
    SUB DlgRows-1
    JR C,.dshow
    CP (HL)
    JR C,.dshow
    JR Z,.dshow
    LD (HL),A
.dshow:
    CALL DlgFolders
    JP .key
.fchoose:
    LD A,(FoldSel)
    LD (DlgUser),A
    CALL ListFill
    XOR A
    LD (FileSel),A
    LD (FileTop),A
    LD A,(ListCount)
    OR A
    JR Z,.stay
    LD A,1
    LD (DlgFocus),A
.stay:
    CALL DlgParts
    JP .key

; DlgAt: the cursor at the dialog's row B, column C (from its corner). Keeps BC, DE, HL.
DlgAt:
    PUSH BC
    LD A,(DlgLeft)
    ADD A,C
    LD C,A
    LD A,B
    ADD A,DlgTop
    LD B,A
    CALL Goto
    POP BC
    RET

; DlgSetMask: the name's field is the mask the files are listed by.
DlgSetMask:
    LD HL,DlgName
    LD DE,MaskText
    CALL CopyText
    LD HL,DlgName
    LD DE,DlgMask
    JP ParseName

; ListFill: the files of the folder shown that match the mask, 64 at most.
ListFill:
    LD A,(DlgUser)
    LD E,A
    LD C,32
    CALL BDOS
    LD HL,DlgMask
    LD DE,ListFcb
    LD BC,12
    LDIR
    LD DE,RecBuf
    LD C,26
    CALL BDOS
    XOR A
    LD (ListCount),A
    LD HL,ListFcb+12
    LD B,24
.zero:
    LD (HL),0
    INC HL
    DJNZ .zero
    LD C,17
.search:
    LD DE,ListFcb
    CALL BDOS
    CP 0xFF
    JR Z,.found
    ADD A,A                   ; the entry: 32 bytes each in the record
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    INC A
    LD L,A
    LD H,0
    LD DE,RecBuf
    ADD HL,DE
    PUSH HL
    LD A,(ListCount)
    CALL ListAt
    EX DE,HL
    POP HL
    LD BC,11
    LDIR
    LD HL,ListCount
    INC (HL)
    LD A,(HL)
    CP ListMax
    JR Z,.found
    LD C,18
    JR .search
.found:
    LD A,(CurUser)
    LD E,A
    LD C,32
    JP BDOS

; ListAt: HL = the place of name A in the list.
ListAt:
    LD L,A
    LD H,0
    LD E,L
    LD D,H
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE
    ADD HL,HL
    ADD HL,DE                 ; * 11
    LD DE,ListBuf
    ADD HL,DE
    RET

; DlgFrame: the dialog's frame and what does not change in it.
DlgFrame:
    LD A,ColBar
    CALL Colours
    LD E,0
.row:
    LD B,E
    LD C,0
    CALL DlgAt
    LD A,E
    OR A
    JR Z,.top
    CP DlgH-1
    JR Z,.bottom
    LD A,(FrV)
    CALL Shape
    LD B,DlgW-2
    CALL Spaces
    LD A,(FrV)
    CALL Shape
    JR .next
.top:
    LD A,(FrTL)
    CALL Shape
    LD B,DlgW-2
    LD A,(FrH)
    CALL Shapes
    LD A,(FrTR)
    CALL Shape
    JR .next
.bottom:
    LD A,(FrBL)
    CALL Shape
    LD B,DlgW-2
    LD A,(FrH)
    CALL Shapes
    LD A,(FrBR)
    CALL Shape
.next:
    INC E
    LD A,E
    CP DlgH
    JR NZ,.row
    LD B,0
    LD C,(DlgW-13)/2
    CALL DlgAt
    LD HL,DlgTitle
    CALL PutS
    LD A,(Rich)               ; the close mark
    OR A
    JR Z,.labels
    LD B,0
    LD C,2
    CALL DlgAt
    LD A,'['
    CALL PutC
    LD A,0xBC                 ; green on the bar's white
    CALL Colours
    LD A,0x38
    CALL Shape
    LD A,ColBar
    CALL Colours
    LD A,']'
    CALL PutC
.labels:
    LD B,1
    LD C,2
    CALL DlgAt
    LD HL,DlgNameLabel
    CALL PutHot
    LD B,4
    LD C,2
    CALL DlgAt
    LD HL,DlgFilesLabel
    CALL PutHot
    LD E,5                    ; the rules between the lists' columns
.rule:
    LD B,E
    LD C,16
    CALL DlgAt
    LD A,0x20
    CALL Shape
    LD B,E
    LD C,31
    CALL DlgAt
    LD A,0x20
    CALL Shape
    INC E
    LD A,E
    CP 5+DlgRows
    JR NZ,.rule
    RET

; PutHot: the text at HL on the bar's colours; a '~' marks the next letter red.
PutHot:
    LD A,(HL)
    OR A
    RET Z
    INC HL
    CP '~'
    JR Z,.hot
    CALL PutC
    JR PutHot
.hot:
    LD A,ColHot
    CALL Colours
    LD A,(HL)
    INC HL
    CALL PutC
    LD A,ColBar
    CALL Colours
    JR PutHot

; PutPad: the text at HL in B cells: cut at B, filled with spaces.
PutPad:
    INC B
    DEC B
    RET Z
    LD A,(HL)
    OR A
    JP Z,Spaces
    CALL PutC
    INC HL
    DEC B
    JR PutPad

; DlgParts: every part that changes, drawn.
DlgParts:
    CALL DlgNameDraw
    CALL DlgFiles
    CALL DlgFolders
    CALL DlgButtons
    JP DlgInfo

DlgNameDraw:
    LD B,2
    LD C,2
    CALL DlgAt
    LD A,ColField
    CALL Colours
    LD HL,DlgName
    LD B,DlgNameMax+1
    JP PutPad

; DlgFiles: the files, two columns of them; the chosen one green while the
; files are the part the keys go to.
DlgFiles:
    LD E,0
.cell:
    LD A,E
    SRL A
    ADD A,5
    LD B,A
    LD C,2
    BIT 0,E
    JR Z,.left
    LD C,17
.left:
    CALL DlgAt
    LD A,(FileTop)
    ADD A,A
    ADD A,E
    LD D,A                    ; the file's number
    LD A,(ListCount)
    LD B,A
    LD A,D
    CP B
    JR NC,.empty
    PUSH DE
    LD A,(FileSel)
    CP D
    JR NZ,.plain
    LD A,(DlgFocus)
    DEC A
    JR NZ,.plain
    LD A,ColSel
    JR .colour
.plain:
    LD A,ColBar
.colour:
    CALL Colours
    POP DE
    PUSH DE
    LD A,D
    CALL ListAt
    LD A,' '
    CALL PutC
    LD B,8
    CALL .chars
    LD A,'.'
    CALL PutC
    LD B,3
    CALL .chars
    LD A,' '
    CALL PutC
    POP DE
    JR .next
.empty:
    PUSH DE
    LD A,ColBar
    CALL Colours
    POP DE
    LD B,14
    CALL Spaces
.next:
    INC E
    LD A,E
    CP DlgRows*2
    JR NZ,.cell
    RET
.chars:
    LD A,(HL)
    AND 0x7F
    CALL PutC
    INC HL
    DJNZ .chars
    RET

; DlgFolders: the drive's folders by their names (FOLDERS.CFG), or /u and
; the number where the drive has none.
DlgFolders:
    LD E,0
.row:
    LD A,E
    ADD A,5
    LD B,A
    LD C,32
    CALL DlgAt
    LD A,(FoldTop)
    ADD A,E
    LD D,A
    PUSH DE
    LD A,(FoldSel)
    CP D
    JR NZ,.plain
    LD A,(DlgFocus)
    CP 2
    JR NZ,.plain
    LD A,ColSel
    JR .colour
.plain:
    LD A,ColBar
.colour:
    CALL Colours
    POP DE
    PUSH DE
    LD A,' '
    CALL PutC
    LD A,(HaveFolders)
    OR A
    JR Z,.number
    LD A,D
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A
    LD L,A
    LD H,0
    LD BC,FolderNames
    ADD HL,BC
    LD B,15
    CALL PutPad
    JR .done
.number:
    LD A,'/'
    CALL PutC
    LD A,'u'
    CALL PutC
    LD B,12
    LD A,D
    CP 10
    JR C,.one
    DEC B
    LD A,'1'
    CALL PutC
    LD A,D
    SUB 10
.one:
    ADD A,'0'
    CALL PutC
    CALL Spaces
.done:
    POP DE
    INC E
    LD A,E
    CP DlgRows
    JR NZ,.row
    RET

DlgButtons:
    LD B,2
    LD C,DlgW-12
    CALL DlgAt
    LD A,(DlgFocus)
    CP 3
    LD A,ColButtonOn
    JR Z,.open
    LD A,ColButton
.open:
    CALL Colours
    LD HL,OpenButton
    CALL PutS
    LD B,4
    LD C,DlgW-12
    CALL DlgAt
    LD A,(DlgFocus)
    CP 4
    LD A,ColButtonOn
    JR Z,.cancel
    LD A,ColButton
.cancel:
    CALL Colours
    LD HL,CancelButton
    JP PutS

; DlgInfo: the folder shown with the mask, and the chosen file with its size
; (CP/M counts a file in 128-byte records: said in KiB, rounded up).
DlgInfo:
    LD A,ColBar
    CALL Colours
    LD B,11
    LD C,2
    CALL DlgAt
    LD A,(DlgMask)
    LD (BlankFcb),A
    LD A,(DlgUser)
    LD (PtUser),A
    LD HL,MsgBuf
    LD DE,BlankFcb
    CALL PathText
    DEC HL                    ; over the '.' a name would have
    EX DE,HL
    LD HL,MaskText
    CALL CopyText
    LD HL,MsgBuf
    LD B,DlgW-4
    CALL PutPad
    LD A,(CurUser)
    LD (PtUser),A
    LD B,12
    LD C,2
    CALL DlgAt
    LD HL,NoFilesText
    LD A,(ListCount)
    OR A
    JP Z,.say
    LD A,(FileSel)            ; NAME.TYP, then its size
    CALL ListAt
    LD DE,SizeFcb+1
    LD B,11
.name:
    LD A,(HL)
    AND 0x7F
    LD (DE),A
    INC HL
    INC DE
    DJNZ .name
    LD A,(DlgMask)
    LD (SizeFcb),A
    LD HL,SizeFcb+12
    LD B,24
.zero:
    LD (HL),0
    INC HL
    DJNZ .zero
    LD A,(DlgUser)
    LD E,A
    LD C,32
    CALL BDOS
    LD DE,SizeFcb
    LD C,35
    CALL BDOS
    LD A,(CurUser)
    LD E,A
    LD C,32
    CALL BDOS
    LD HL,MsgBuf
    LD DE,SizeFcb+1
    LD B,8
    CALL NamePart
    LD (HL),'.'
    INC HL
    LD B,3
    CALL NamePart
    LD (HL),' '
    INC HL
    LD (HL),' '
    INC HL
    EX DE,HL
    LD HL,(SizeFcb+33)        ; records; 8 to a KiB
    LD BC,7
    ADD HL,BC
    SRL H
    RR L
    SRL H
    RR L
    SRL H
    RR L
    CALL DecTo
    LD HL,KiBText
    CALL CopyText
    LD HL,OfLead              ; and its place in the list: "3 of 20"
    CALL CopyText
    LD A,(FileSel)
    INC A
    LD L,A
    LD H,0
    CALL DecTo
    LD HL,OfText
    CALL CopyText
    LD A,(ListCount)
    LD L,A
    LD H,0
    CALL DecTo
    XOR A
    LD (DE),A
    LD A,(ListCount)          ; a list cut at its room says so
    CP ListMax
    JR NZ,.whole
    LD HL,MoreText
    CALL CopyText
.whole:
    LD HL,MsgBuf
.say:
    LD B,DlgW-4
    JP PutPad

; Find: the text typed, looked for from after the cursor; nothing typed
; looks for the last one again.
Find:
    LD A,(FindAgain)          ; from the menu's Find again: no question
    OR A
    JR Z,.ask
    XOR A
    LD (FindAgain),A
    JR .again
.ask:
    LD HL,FindText
    CALL Prompt
    RET C
    LD A,B
    OR A
    JR Z,.again
    LD (FindLen),A
    LD HL,InBuf
    LD DE,FindBuf
    LD C,B
    LD B,0
    INC BC
    LDIR
.again:
    LD A,(FindLen)
    OR A
    RET Z
    LD HL,(GapEnd)
.at:
    INC HL                    ; from the character after the cursor's
    PUSH HL
    LD A,(FindLen)
    LD E,A
    LD D,0
    ADD HL,DE
    EX DE,HL                  ; DE = where a match here would end
    LD HL,(BufEnd)
    OR A
    SBC HL,DE
    POP HL
    JR C,.none
    PUSH HL
    LD DE,FindBuf
    LD A,(FindLen)
    LD B,A
.same:
    LD A,(DE)
    CP (HL)
    JR NZ,.differs
    INC HL
    INC DE
    DJNZ .same
    POP HL                    ; found at HL: the cursor goes there
    LD DE,(GapEnd)
    OR A
    SBC HL,DE
.walk:
    LD A,H
    OR L
    JR Z,.there
    PUSH HL
    CALL CmdRight
    POP HL
    DEC HL
    JR .walk
.there:
    XOR A
    LD (FindFar),A
    LD A,(CurCol)
    LD (WantCol),A
    LD A,1
    LD (NeedAll),A
    RET
.differs:
    POP HL
    JP .at
; Not in the window. With more text in the store after it, the cursor goes to
; the window's end (less what a match straddling it needs), more comes in and
; the search goes on; where it began is kept for when nothing is found.
.none:
    LD HL,AftLen
    CALL Zero24
    JR Z,.nowhere
    LD A,(FindFar)
    OR A
    JR NZ,.far
    LD HL,(LineNo)
    LD (FindLine),HL
    LD A,(CurCol)
    LD (FindCol),A
    LD A,1
    LD (FindFar),A
.far:
    LD HL,(BufEnd)
    LD DE,(GapEnd)
    OR A
    SBC HL,DE
    LD A,(FindLen)
    LD E,A
    LD D,0
    OR A
    SBC HL,DE
    JR C,.pull
.walkon:
    LD A,H
    OR L
    JR Z,.pull
    PUSH HL
    CALL CmdRight
    POP HL
    DEC HL
    JR .walkon
.pull:
    CALL Refill
    JP .again
.nowhere:
    LD A,(FindFar)
    OR A
    JR Z,.say
    XOR A
    LD (FindFar),A
.goback:
    LD HL,(LineNo)
    LD DE,(FindLine)
    OR A
    SBC HL,DE
    JR Z,.column
    CALL CmdUp
    JR .goback
.column:
    LD A,(FindCol)
    LD (WantCol),A
    CALL CmdHome
    CALL ToWant
    LD A,1
    LD (NeedAll),A
.say:
    LD HL,NoneText
    JP Message

; ---------------------------------------------------------------------------
; Compile: the text is saved and TPC compiles it. CP/M runs one program at a
; time, so the editor loads TPC in its own place, and TPC loads the editor
; again when it is done. A record in the command tail's buffer (TbRecord)
; tells TPC who to load, and tells the editor what came of it.
; ---------------------------------------------------------------------------
TbRecord    EQU 0x00C0
TbUser      EQU 2
TbEditor    EQU 3
TbMain      EQU 15
TbStatus    EQU 27
TbError     EQU 28
TbLine      EQU 29
TbFile      EQU 31
TbRun       EQU 43                ; 1: run the program once it is compiled
TbEdit      EQU 44                ; the file in the window (12 bytes), when it is not the one compiled
TbSize      EQU 56
TbText      EQU 0x0098            ; an error's words, ended with 0 (39 at most), in the tail's buffer
TbTextMax   EQU 39
LoaderAt    EQU 0x9000            ; where the few instructions that load TPC run: above TPC's size

; Compile: the file in the window. Make and Build: the primary file when one
; is set, else the window's (the 1983 compiler has no units, so there is
; nothing a Build does beyond a Make). Run: Make, then the program.
Run:
    LD A,1
    JR MakeWith
Make:
    XOR A
MakeWith:
    LD (RunWanted),A
    LD HL,PrimaryFcb
    LD A,(PrimaryFcb+1)
    CP ' '
    JR NZ,CompileFile
    LD HL,FileFcb
    JR CompileFile
Compile:
    XOR A
    LD (RunWanted),A
    LD HL,FileFcb
CompileFile:
    LD (CompPtr),HL
    CALL Save
    RET C
    LD A,(RunWanted)
    LD (TbRecord+TbRun),A
    LD HL,NameTpe                 ; where the editor's own program is, for the way back
    CALL FindProgram
    JP Z,.none
    LD A,(ProgUser)
    LD (TbRecord+TbUser),A
    LD HL,ProgFcb
    LD DE,TbRecord+TbEditor
    LD BC,12
    LDIR
    LD HL,(CompPtr)
    LD DE,TbRecord+TbMain
    LD BC,12
    LDIR
    LD HL,FileFcb
    LD DE,TbRecord+TbEdit
    LD BC,12
    LDIR
    LD HL,NameTpc
    CALL FindProgram
    JP Z,.none
    LD A,'T'
    LD (TbRecord),A
    LD A,'E'
    LD (TbRecord+1),A
    LD HL,0x0081                  ; the tail: " d:NAME.TYP"
    LD (HL),' '
    INC HL
    LD DE,(CompPtr)
    LD A,(DE)
    INC DE
    OR A
    JR Z,.nodrive
    ADD A,'A'-1
    LD (HL),A
    INC HL
    LD (HL),':'
    INC HL
.nodrive:
    LD B,8
    CALL NamePart
    LD (HL),'.'
    INC HL
    LD B,3
    CALL NamePart
    LD (HL),0
    LD DE,0x0081
    OR A
    SBC HL,DE
    LD A,L
    LD (0x0080),A
    CALL Leave
    LD A,(CurUser)                ; TPC's file, opened in the folder it was found in
    PUSH AF
    LD A,(ProgUser)
    CALL SetUser
    LD HL,ProgFcb
    LD DE,FCB1
    LD BC,12
    LDIR
    LD HL,FCB1+12
    LD B,24
.zero:
    LD (HL),0
    INC HL
    DJNZ .zero
    LD DE,FCB1
    LD C,15
    CALL BDOS
    POP AF
    CALL SetUser
    LD HL,Loader
    LD DE,LoaderAt
    LD BC,LoaderEnd-Loader
    LDIR
    JP LoaderAt
.none:
    LD HL,NoTpcText
    JP Message
; NamePart: B characters of a name at DE to HL, without its blanks.
NamePart:
    LD A,(DE)
    AND 0x7F
    INC DE
    CP ' '
    JR Z,.blank
    LD (HL),A
    INC HL
.blank:
    DJNZ NamePart
    RET

; The loader, copied to LoaderAt: the open file at FCB1 to 0x0100, then into it.
Loader:
    PHASE LoaderAt
    LD SP,LoaderAt+0x0100
    LD HL,0x0100
LoaderNext:
    PUSH HL
    EX DE,HL
    LD C,26
    CALL BDOS
    LD DE,FCB1
    LD C,20
    CALL BDOS
    POP HL
    OR A
    JR NZ,LoaderGo
    LD DE,128
    ADD HL,DE
    JR LoaderNext
LoaderGo:
    LD DE,0x0080
    LD C,26
    CALL BDOS
    JP 0x0100
    DEPHASE
LoaderEnd:

SetUser:
    LD E,A
    LD C,32
    JP BDOS

; FindProgram: the .COM whose 11-character name is at HL: in the folder the
; person is in, then, when the machine has a C:, in each of C:'s folders (the
; workstation keeps its programs in C:/bin). Z when it is nowhere; else
; ProgFcb names it (drive and name) and ProgUser is its folder.
FindProgram:
    LD DE,ProgFcb+1
    LD BC,11
    LDIR
    LD E,0xFF
    LD C,32
    CALL BDOS
    LD (CurUser),A
    LD (ProgUser),A
    XOR A
    CALL .probe
    JR NZ,.found
    LD C,24
    CALL BDOS
    BIT 2,L
    JR Z,.back
    XOR A
.folder:
    LD (ProgUser),A
    CALL SetUser
    LD A,3
    CALL .probe
    JR NZ,.found
    LD A,(ProgUser)
    INC A
    CP 16
    JR NZ,.folder
.back:
    LD A,(CurUser)
    CALL SetUser
    XOR A                         ; Z: not found
    RET
.found:
    LD A,(CurUser)
    CALL SetUser
    OR 1                          ; NZ
    RET
; .probe: NZ when the program opens on drive A (0 = the current one).
.probe:
    LD (ProgFcb),A
    LD HL,ProgFcb+12
    LD B,24
.clear:
    LD (HL),0
    INC HL
    DJNZ .clear
    LD DE,ProgFcb
    LD C,15
    CALL BDOS
    INC A
    RET

; Resume: at the start, when TPC has loaded the editor again: the file TPC
; names (the source, or the include file with the error), the cursor on the
; error's line, and what happened on the status line. Z when there is no
; record (the editor was started by the person).
Resume:
    LD A,(TbRecord)
    CP 'T'
    JR NZ,.plain
    LD A,(TbRecord+1)
    CP 'R'
    JR NZ,.plain
    XOR A
    LD (TbRecord),A               ; taken once
    LD HL,TbRecord                ; kept: the tail's buffer is the disk's too
    LD DE,Rec
    LD BC,TbSize
    LDIR
    LD HL,TbText
    LD DE,ErrWords
    LD BC,TbTextMax
    LDIR
    XOR A
    LD (DE),A
    LD HL,Rec+TbMain
    LD DE,MainFcb
    LD BC,12
    LDIR
    LD HL,Rec+TbMain              ; a compile of another file than the window's: that is the primary file
    LD DE,Rec+TbEdit
    LD B,12
.same:
    LD A,(DE)
    CP (HL)
    JR NZ,.primary
    INC HL
    INC DE
    DJNZ .same
    JR .window
.primary:
    LD HL,Rec+TbMain
    LD DE,PrimaryFcb
    LD BC,12
    LDIR
.window:
    LD HL,Rec+TbEdit
    LD A,(Rec+TbStatus)
    CP 2
    JR NZ,.name
    LD A,(Rec+TbLine)             ; an error with a line: its file
    LD B,A
    LD A,(Rec+TbLine+1)
    OR B
    JR Z,.name
    LD HL,Rec+TbFile
.name:
    LD DE,FileFcb
    LD BC,12
    LDIR
    OR 1
    RET
.plain:
    XOR A
    RET

; SideWrap (hc2000-side-processes): the side target compiled to NAME.COM:
; CP/M 2.9 runs PROC SZ NAME, which makes NAME.SZ, and comes back to the
; editor with the file (TPE NAME).
SideWrap:
    LD HL,SideSz
    LD DE,SideLine
    LD BC,8
    LDIR
    EX DE,HL
    LD DE,Rec+TbMain+1
    LD B,8
    CALL NamePart
    LD (HL),0
    INC HL
    EX DE,HL
    LD HL,SideTpe
    LD BC,4
    LDIR
    EX DE,HL
    LD DE,FileFcb+1
    LD B,8
    CALL NamePart
    LD (HL),0
    CALL Leave
    LD DE,SideLine
    LD C,118
    CALL 5
    JP 0
SideSz:     DB "PROC SZ "
SideTpe:    DB "TPE "
SideLine:   DS 40,0

; AfterCompile: once the screen is drawn, with the messages window open: a
; program to run is run; with an error the cursor goes to its line, which is
; marked, and ENTER is offered to go on in the text.
AfterCompile:
    LD A,(Rec+TbStatus)
    CP 2
    JR Z,.error
    CALL TargetIs
    LD A,(TargetSide)
    OR A
    JP NZ,SideWrap
    LD A,(Rec+TbRun)
    OR A
    JP NZ,RunNow
    RET
.error:
    LD HL,(Rec+TbLine)
    LD A,H
    OR L
    RET Z
    LD (ErrLineNo),HL
.down:
    DEC HL
    LD A,H
    OR L
    JR Z,.there
    PUSH HL
    CALL CmdDown
    POP HL
    JR .down
.there:
    LD A,1
    LD (NeedAll),A
    LD (MsgFocus),A
    LD HL,MsgFocusText
    JP Message

; RunNow: the compiled program, then the editor again. The shell runs a batch
; the way SUBMIT leaves one: $$$.SUB in this folder, its last record the next
; line. So the editor's own line goes first into the file and the program's
; after it; the '$' tells the editor to wait for a key before it draws over
; what the program printed.
RunNow:
    LD HL,BatchFcb+12
    LD B,24
.zero:
    LD (HL),0
    INC HL
    DJNZ .zero
    LD DE,BatchFcb
    LD C,19
    CALL BDOS
    LD DE,BatchFcb
    LD C,22
    CALL BDOS
    INC A
    JR Z,.failed
    LD DE,RecBuf
    LD C,26
    CALL BDOS
    LD HL,RecBuf+1                ; "TPE d:NAME.TYP $"
    LD (HL),'T'
    INC HL
    LD (HL),'P'
    INC HL
    LD (HL),'E'
    INC HL
    LD (HL),' '
    INC HL
    CALL .name
    LD (HL),'.'
    INC HL
    LD DE,FileFcb+9
    LD B,3
    CALL NamePart
    LD (HL),' '
    INC HL
    LD (HL),'$'
    INC HL
    CALL .write
    JR NZ,.failed
    LD HL,RecBuf+1                ; "d:NAME": the program compiled
    LD DE,MainFcb
    CALL .named
    CALL .write
    JR NZ,.failed
    LD DE,BatchFcb
    LD C,16
    CALL BDOS
    CALL Leave
    JP 0
.failed:
    LD HL,NoRunText
    JP Message
; .name: "d:" when the window's file names a drive, and its name, to HL.
; .named: the same for the file at DE.
.name:
    LD DE,FileFcb
.named:
    LD A,(DE)
    INC DE
    OR A
    JR Z,.here
    ADD A,'A'-1
    LD (HL),A
    INC HL
    LD (HL),':'
    INC HL
.here:
    LD B,8
    JP NamePart
; .write: the line that ends at HL as one record: its length, the text, a zero.
.write:
    LD (HL),0
    LD DE,RecBuf+1
    OR A
    SBC HL,DE
    LD A,L
    LD (RecBuf),A
    LD DE,BatchFcb
    LD C,21
    CALL BDOS
    OR A
    RET

; Leave: the console as it was found, the screen cleared.
Leave:
    LD A,(UseColour)
    OR A
    JR Z,.mono
    LD A,(SavedAttr)
    AND 0x3F
    CALL Colours
    JR .clear
.mono:
    LD A,'k'
    CALL Esc2
.clear:
    LD A,0x1A
    JP PutC

; ---------------------------------------------------------------------------
; Start
; ---------------------------------------------------------------------------
Start:
    LD SP,Stack
    LD A,64                   ; the console's size: the ROM console, unless CON: is the VGA card
    LD (ScrCols),A
    LD A,24
    LD (ScrRows),A
    XOR A
    LD (UseColour),A
    CALL VgaIsConsole
    JR NZ,.sized
    CALL VgaFind
    JR NZ,.sized
    LD A,(VgaColumns)
    LD (ScrCols),A
    LD A,(VgaReceipt+6)
    LD (ScrRows),A
    LD A,(VgaAttr)
    LD (SavedAttr),A
    LD A,1
    LD (UseColour),A
.sized:
    LD A,(ScrCols)
    SUB 2
    LD (TextCols),A
    LD A,(UseColour)          ; the drawing's frame where the console has its shapes
    LD (Rich),A
    OR A
    JR Z,.plain
    LD HL,FrameDouble
    LD DE,FrTL
    LD BC,6
    LDIR
.plain:
    XOR A
    LD (MsgOpen),A
    LD (CurRow),A
    CALL Layout
    LD E,0xFF
    LD C,32
    CALL BDOS
    LD (CurUser),A
    CALL FoldersRead
    XOR A
    LD (Resumed),A
    CALL Resume
    JR Z,.fresh
    LD A,1
    LD (Resumed),A
    LD (MsgOpen),A
    CALL Layout
    CALL MsgCompose
    JR .typed
.fresh:
    LD HL,FCB1                ; the file: the name given, .PAS unless it has a type
    LD DE,FileFcb
    LD BC,12
    LDIR
    LD A,(FileFcb+1)
    CP ' '
    JR NZ,.named
    LD HL,NoName
    LD DE,FileFcb+1
    LD BC,8
    LDIR
.named:
    LD A,(FCB1+17)            ; the second word is '$': back from a run, the program's output stays until a key
    CP '$'
    JR NZ,.nowait
    LD HL,BackText
.say:
    LD A,(HL)
    OR A
    JR Z,.said
    PUSH HL
    CALL PutC
    POP HL
    INC HL
    JR .say
.said:
    CALL GetKey
.nowait:
    LD A,(FileFcb+9)
    CP ' '
    JR NZ,.typed
    LD HL,TypePas
    LD DE,FileFcb+9
    LD BC,3
    LDIR
.typed:
    LD HL,TextArea
    LD (BufStart),HL
    LD HL,(BDOS+1)            ; up to a page below the system
    DEC H
    LD L,0
    LD (BufEnd),HL
    CALL StoreInit
    CALL Load
    CALL DrawFrame
    CALL DrawAll
    LD A,(Resumed)
    OR A
    CALL NZ,AfterCompile

Loop:
    CALL Refill
    LD A,(NeedAll)
    OR A
    CALL NZ,DrawAll
    CALL Position
    CALL GetKey
    LD B,A
    LD A,(MsgFocus)               ; after an error: ENTER goes on in the text, on the error's line
    OR A
    JR Z,.key
    XOR A
    LD (MsgFocus),A
    PUSH BC
    CALL StatusKeys
    POP BC
    LD A,B
    CP CR
    JP Z,Loop
.key:
    LD A,B
    CP ESC
    JR Z,.menu
    CP 0x7F
    JR Z,.back
    CP ' '
    JR NC,.char
    LD HL,KeyTable            ; a control key: its command
.find:
    LD B,(HL)
    INC HL
    INC B
    DEC B
    JR Z,Loop                 ; not a command
    CP B
    JR Z,.found
    INC HL
    INC HL
    JR .find
.found:
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD HL,.moved
    PUSH HL
    EX DE,HL
    JP (HL)
.moved:
    LD A,(LastKey)
    JR Loop
.menu:
    CALL Menu
    JR Loop
.back:
    CALL CmdBack
    CALL .line
    JR Loop
.char:
    CALL CmdChar
    CALL .line
    JR Loop
.line:
    LD A,(CurCol)             ; typing sets the column the arrows keep to
    LD (WantCol),A
    LD A,(NeedAll)
    OR A
    RET NZ
    JP DrawLine

; The control keys. Left and right, the line's ends and the edits set the
; wanted column; up and down keep it.
KeyTable:
    DB 0x13
    DW KeyLeft
    DB 0x04
    DW KeyRight
    DB 0x05
    DW CmdUp
    DB 0x18
    DW CmdDown
    DB 0x01
    DW KeyHome
    DB 0x06
    DW KeyEnd
    DB 0x12
    DW CmdPageUp
    DB 0x03
    DW CmdPageDown
    DB 0x0D
    DW KeyEnter
    DB 0x07
    DW KeyDelete
    DB 0x19
    DW KeyDelLine
    DB 0x09
    DW KeyTab
    DB 0x0F                   ; ^O
    DW Open
    DB 0x17                   ; ^W
    DW MenuSave
    DB 0x11                   ; ^Q
    DW MenuQuit
    DB 0x0E                   ; ^N
    DW Find
    DB 0x0C                   ; ^L
    DW MenuAgain
    DB 0x0B                   ; ^K
    DW Compile
    DB 0x15                   ; ^U
    DW Run
    DB 0x10                   ; ^P
    DW MsgToggle
    DB 0

KeyLeft:
    CALL CmdLeft
    JR SetWant
KeyRight:
    CALL CmdRight
    JR SetWant
KeyHome:
    CALL CmdHome
    JR SetWant
KeyEnd:
    CALL CmdEnd
    JR SetWant
KeyEnter:
    CALL CmdEnter
    JR SetWant
KeyDelete:
    CALL CmdDelete
    CALL SetWant
    LD A,(NeedAll)
    OR A
    RET NZ
    JP DrawLine
KeyDelLine:
    CALL CmdDelLine
    JR SetWant
KeyTab:
    LD A,' '
    CALL CmdChar
    LD A,' '
    CALL CmdChar
    CALL SetWant
    JP DrawLine
SetWant:
    LD A,(CurCol)
    LD (WantCol),A
    RET

MenuText:   DB " ~File  ~Edit  ~Search  ~Run  ~Compile  ~Options  ~Window  ~Help",0
MsgTitle:   DB " Compiler messages ",0
MsgTitleLen EQU 19
MsgFocusText: DB " ~E~N~T~E~R Go to the line  ~^~P Close the messages  ~E~D~I~T Menu",0
CompilingText: DB "Compiling ",0
NoErrorsText: DB "No errors.",0
ErrorText:  DB "Error ",0
NoMessagesText: DB "No messages yet: nothing was compiled.",0
SaveAsText: DB " Save as: ",0
PrimaryText: DB " Primary file (nothing: none): ",0
KeysText:   DB " ~E~D~I~T Menu  ~^~W Save  ~^~O Open  ~^~K Compile  ~^~U Run  ~^~N Find",0
MenuHint:   DB " Menu:  a red letter or the arrows   ENTER opens, chooses   EDIT back",0
AskSave:    DB " The text has changed. Save it (Y/N)?",0
FullText:   DB " No room left for the text.",0
DiskText:   DB " The disk took no more: not saved.",0
BigText:    DB "The file does not fit in memory.",13,10,0
DlgTitle:   DB " Open a file ",0
DlgNameLabel: DB "~Name",0
DlgFilesLabel: DB "~Files",0
OpenButton: DB "  Open  ",0
CancelButton: DB " Cancel ",0
DefaultMask: DB "*.PAS",0
KiBText:    DB " KiB",0
OfLead:     DB "   ",0
OfText:     DB " of ",0
MoreText:   DB ", more not shown",0
NoFilesText: DB "No files here for this mask.",0
ListFcb:    DB 0,"????????PAS"
            DS 24,0
ListMax     EQU 64
FindText:   DB " Find: ",0
NoneText:   DB " Not found.",0
DoneText:   DB " Compiled.",0
NoRunText:  DB " Compiled, but the disk has no room to run it from here.",0
BackText:   DB 13,10,"Press a key to go back to the editor.",0
BatchFcb:   DB 0,"$$$     SUB"
            DS 24,0
FailText:   DB " Not compiled.",0
ErrText:    DB " Error ",0
ErrTail:    DB " on this line (the compiler's message was on the screen before).",0
NoTpcText:  DB " TPC.COM or TPE.COM is not in this folder or on C:.",0
NameTpc:    DB "TPC     COM"
NameTpe:    DB "TPE     COM"
NoName:     DB "NONAME  "
TypePas:    DB "PAS"

ScrCols:    DB 64
ScrRows:    DB 24
TextCols:   DB 62
TextRows:   DB 20
UseColour:  DB 0
SavedAttr:  DB 0
BarRow:     DB 0
BufStart:   DW 0
BufEnd:     DW 0
GapStart:   DW 0
GapEnd:     DW 0
DrawPtr:    DW 0
LoadPtr:    DW 0
LineNo:     DW 1
CurCol:     DB 0
WantCol:    DB 0
CurRow:     DB 0
NeedAll:    DB 0
DrawEnd:    DB 0
Dirty:      DB 0
LastKey:    DB 0
RecFill:    DB 0
InMax       EQU 40
InBuf:      DS InMax+1,0
FindBuf:    DS InMax+1,0
FindLen:    DB 0
CurInk:     DB 0
InComment:  DB 0
RowBuf:     DS 162,0
Resumed:    DB 0
MsgFocus:   DB 0              ; 1: after an error, until a key: ENTER goes on in the text
ErrLineNo:  DW 0              ; the line an error is on (marked), 0 none
DrawLineNo: DW 0              ; the line of the row being drawn
NoInk:      DB 0
TargetPaged: DB 0
TargetSide:  DB 0
TargetAt:    DW 0
BackLine:   DW 0
BackCol:    DB 0
CompPtr:    DW FileFcb        ; the file a compile is for
PnFcb:      DW 0
PtFcb:      DW 0
MkDigit:    DB 0
MkRow:      DB 0
MbRow:      DB 0
MbLeft:     DB 0
MbText:     DW 0
MbNext:     DW 0
DecAny:     DB 0
PrimaryFcb: DB 0,"           "
MainFcb:    DS 12,0
Rec:        DS TbSize,0       ; what TPC handed back
ErrWords:   DS TbTextMax+1,0
MsgLine1:   DB "No messages yet: nothing was compiled.",0
            DS 96-39,0
MsgLine2:   DS 96,0
Rich:       DB 0              ; 1: the colour console, with the drawing's shapes
FrTL:       DB 0x2A           ; the window's frame: the six shapes in use (single lines until Start knows better)
FrTR:       DB 0x22
FrBL:       DB 0x23
FrBR:       DB 0x29
FrH:        DB 0x27
FrV:        DB 0x20
FrameDouble: DB 0x2E,0x2F,0x30,0x31,0x2D,0x2C
EdgeRow:    DB 0              ; the row of the window's bottom edge
MsgOpen:    DB 0              ; 1: the messages window is open under the text
TotalLines: DW 1
LastThumb:  DB 0xFF
LastHThumb: DB 0xFF
HaveFolders: DB 0
CfgFcb:     DB 0,"FOLDERS CFG"
            DS 24,0
FolderNames: DS 256,0
StoreOn:    DB 0              ; 1: the paged store is there
BefLen:     DS 3,0            ; bytes of text in the store before the window
AftLo:      DS 3,0            ; where the text after the window starts in the store
AftLen:     DS 3,0            ; and how much it is
T24:        DS 3,0
ScOff:      DS 3,0
ScSrc:      DW 0
ScLen:      DW 0
ScDir:      DB 0
ScN:        DB 0
ScLatch:    DW 0
SByte:      DB 0
PlK:        DW 0
PlP:        DW 0
PlMax:      DW 0
SvOff:      DS 3,0
SvLeft:     DS 3,0
Spilling:   DB 0              ; 1: the memory is full, the file's rest goes to the store
SpillN:     DB 0              ; bytes waiting in SBuf while a file is loaded
FindFar:    DB 0              ; 1: a search has left the window it began in
FindLine:   DW 0
FindCol:    DB 0
SId:        DS 16,0
SBounce:    DS 128,0
SBuf:       DS 128,0
MenuSel:    DB 0
ItemSel:    DB 0
MenuCol:    DB 0
MenuWide:   DB 0
MenuLines:  DB 0
ItemCol:    DB 0
MenuName:   DW 0
MenuItems:  DW 0
FindAgain:  DB 0
Plain:      DB 0
RunWanted:  DB 0
CurUser:    DB 0
ProgUser:   DB 0
ProgFcb:    DS 36,0
MsgBuf:     DS 96,0
FileFcb:    DS 36,0
RecBuf:     DS 128,0
ListCount:  DB 0
DlgLeft:    DB 0
DlgFocus:   DB 0              ; 0 the name, 1 the files, 2 the folders, 3 Open, 4 Cancel
DlgUser:    DB 0              ; the folder shown
DlgFresh:   DB 0
DlgNameLen: DB 0
DlgName:    DS DlgNameMax+2,0
MaskText:   DS DlgNameMax+2,0
DlgMask:    DS 12,0
DlgFcb:     DS 12,0
BlankFcb:   DB 0,"           "
SizeFcb:    DS 36,0
FileSel:    DB 0
FileTop:    DB 0
DrawRows:   DB 0              ; how many of the window's rows DrawAll draws
TopRows:    DB 0
FoldSel:    DB 0
FoldTop:    DB 0
PtUser:     DB 0
ListBuf:    DS ListMax*11,0
            DS 256,0
Stack:
TextArea:
