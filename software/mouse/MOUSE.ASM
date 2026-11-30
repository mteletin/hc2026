; ===========================================================================
; mouse.asm -- MOUSE.COM, the expansion row's mouse on the screen
;
; What it is:  a CP/M command that shows the mouse working the two ways a
;              program uses it.
;              MOUSE: through the mouse driver (BDOS 115, E = 0x20-0x24,
;              hc2000-mouse-cursor-driver): the X2 card's pointer is shown
;              and follows the mouse by itself; each frame the program asks
;              the driver where it is and shows that, with the buttons, the
;              console cell under it and the wheel; the right button gives
;              the next of the pointer's shapes. Any key hides it and quits.
;              MOUSE /I, and a machine without the card's pointer: by the
;              mouse's interrupt. It turns on the row interrupt and the
;              mouse's own, takes over IM 2 with its own vector, and in the
;              handler takes the mouse's latch (TAKE) each time the row says
;              the pointer changed. The main loop draws a '+' that follows
;              the mouse, the buttons and the counts on the console, and
;              waits in HALT between interrupts. Any key quits: the
;              interrupts and the vector are put back as they were.
; Builds:      MOUSE.COM, assembled with Hc2000.Asm for the target hc2000-v2
;              (hc asm software/mouse/MOUSE.ASM -o MOUSE.COM --target hc2000-v2); the
;              workstation guest test (FullWorkstationGuestTests.Mouse.cs)
;              runs it from C:.
; Runs on:     an extended HC2000 whose identity record has the mouse bit
;              (CAP_MOUSE: every machine with the expansion row). Elsewhere it
;              says so and stops.
; Interface:   the mouse driver: BDOS 26 (the DMA), 115 E = 0x20 the state
;              (18 bytes at the DMA: x, y, column, row as words, buttons,
;              wheel, flags, shape, hot spot x and y, width, height), 0x21
;              D = the flags (3 shown and following, 2 hidden), 0x22 D = a
;              built-in shape (0-4).
;              The mouse's ports (hc2000-mouse): 0x519D control/status (OUT 1
;              TAKE, 2 interrupt on, 3 interrupt off) and 0x539D the latch
;              (buttons, dx low, dx high, dy low, dy high, wheel); the row's
;              status/ack register 0x7F9D (one source a read, class in bits
;              5-7, 0xC0 the pointer changed, zero when drained) and its
;              controller verb port 0x79FD (6 row interrupt on, 7 off).
;              Console: BDOS 2, 9 and 11; hc-term ESC A row col.
; Provenance:  house code (hc2000-emu), written for hc2000-mouse and
;              hc2000-mouse-cursor-driver.
; ===========================================================================
    INCLUDE "targets.inc"
    INCLUDE "bdos/1/bdos.inc"
    INCLUDE "console/1/console.inc"

ORG 0x0100

    INCLUDE "machineid/1/machineid.inc"

MOUSE_CTRL  EQU 0x519D      ; write: 1 TAKE, 2 interrupt on, 3 off
MOUSE_DATA  EQU 0x539D      ; the latch, one byte a read
ROW_STATUS  EQU 0x7F9D      ; a source a read, zero when drained
ROW_VERB    EQU 0x79FD      ; 6 row interrupt on, 7 off
SRC_POINTER EQU 0xC0        ; the row's pointer-changed class

PTR_COLS    EQU 60          ; the pointer moves over 60 columns ...
PTR_ROWS    EQU 18          ; ... and 18 rows, from row PTR_TOP
PTR_TOP     EQU 2
STATUS_ROW  EQU 21
MAX_X       EQU PTR_COLS * 4 - 1    ; a column is 4 counts wide
MAX_Y       EQU PTR_ROWS * 8 - 1    ; a row is 8 counts tall
CHAR_ESC    EQU 27
CHAR_CLEAR  EQU 26
VIDEO       EQU 115         ; the X2 calls: 0x20-0x24 the mouse driver
PTR_STATE   EQU 0x20
PTR_FLAGS   EQU 0x21
PTR_SHAPE   EQU 0x22
SHAPES      EQU 5           ; the driver's built-in shapes

    LD (CcpSp),SP
    LD SP,Stack
    ; The mouse is there when the identity record says so (CAP_MOUSE).
    MACHINEID_PROBE
    JP Z,NoMouse
    MACHINEID_READ Ident
    JP Z,NoMouse
    LD A,(Ident + 7 + CAP_MOUSE / 8)
    AND 1 << (CAP_MOUSE % 8)
    JP Z,NoMouse
    ; MOUSE /I reads the mouse itself; otherwise the driver, when it answers.
    CALL WantsInterrupt
    JP Z,ByInterrupt
    LD DE,State
    LD C,F_DMAOFF
    CALL BDOS
    LD DE,PTR_STATE
    CALL Driver
    INC A
    JP NZ,ByDriver
ByInterrupt:
    ; The screen: cleared, the title on top.
    LD E,CHAR_CLEAR
    LD C,C_WRITE
    CALL BDOS
    LD DE,Title
    CALL Print
    ; The vector: IM 2 reads the handler's address at I * 256 + 0xFF (the
    ; bus floats 0xFF), so a page of our own with the address there. The ROM's
    ; handler, read from the vector the machine has now, takes the frame
    ; interrupts as before.
    DI
    LD A,I
    LD (OldI),A
    LD H,A
    LD L,0xFF
    LD E,(HL)
    INC HL
    LD D,(HL)
    LD (RomInt),DE
    LD HL,VecArea + 0xFF
    LD A,H
    LD (OurI),A
    LD L,0xFF
    LD DE,MouseInt
    LD (HL),E
    INC HL
    LD (HL),D
    LD A,(OurI)
    LD I,A
    ; The row's interrupt and the mouse's, then whatever motion waited.
    LD BC,ROW_VERB
    LD A,6
    OUT (C),A
    LD BC,MOUSE_CTRL
    LD A,2
    OUT (C),A
    EI
    LD A,1
    LD (Dirty),A

Loop:
    LD A,(Dirty)
    OR A
    CALL NZ,Draw
    LD C,C_STAT
    CALL BDOS
    OR A
    JR NZ,Quit
    HALT                    ; the next frame or the mouse wakes us
    JR Loop

Quit:
    LD C,C_READ             ; the key that quit, read so the CCP does not see it
    CALL BDOS
    DI
    LD BC,MOUSE_CTRL
    LD A,3
    OUT (C),A
    LD BC,ROW_VERB
    LD A,7
    OUT (C),A
QuitDrain:
    LD BC,ROW_STATUS
    IN A,(C)
    OR A
    JR NZ,QuitDrain
    LD A,(OldI)
    LD I,A
    EI
    LD E,CHAR_ESC           ; below the drawing
    LD C,C_WRITE
    CALL BDOS
    LD E,'A'
    LD C,C_WRITE
    CALL BDOS
    LD E,STATUS_ROW + 2 + 32
    LD C,C_WRITE
    CALL BDOS
    LD E,32
    LD C,C_WRITE
    CALL BDOS
    LD SP,(CcpSp)
    RET

NoMouse:
    LD DE,NoMouseText
    CALL Print
    LD SP,(CcpSp)
    RET

; WantsInterrupt: Z when the command tail has "/I".
WantsInterrupt:
    LD HL,CPM_TAIL
    LD B,(HL)
    INC B
WantsNext:
    DEC B
    JR Z,WantsNo
    INC HL
    LD A,(HL)
    CP '/'
    JR NZ,WantsNext
    INC HL
    LD A,(HL)
    CP 'I'
    RET Z
    DEC HL
    JR WantsNext
WantsNo:
    OR 1
    RET

; Driver: BDOS 115 with DE; A as it answers. Clobbers BC, DE, HL.
Driver:
    LD C,VIDEO
    JP BDOS

; ---------------------------------------------------------------------------
; ByDriver: the card's pointer, shown and following the mouse; the program
; only asks where it is, once a frame.
ByDriver:
    LD E,CHAR_CLEAR
    LD C,C_WRITE
    CALL BDOS
    LD DE,TitleDriver
    CALL Print
    LD DE,0x0300 + PTR_FLAGS    ; shown, following the mouse
    CALL Driver
DrvLoop:
    LD DE,PTR_STATE
    CALL Driver
    LD (Buttons),A
    ; The right button pressed now and not before: the next shape.
    LD B,A
    LD A,(DrvButtons)
    CPL
    AND B
    AND 2
    CALL NZ,NextShape
    LD A,(Buttons)
    LD (DrvButtons),A
    ; The wheel's notches since the last ask, added up.
    LD A,(State + 9)
    OR A
    JR Z,DrvSame
    LD E,A
    LD D,0
    BIT 7,A
    JR Z,DrvWheel
    DEC D
DrvWheel:
    LD HL,(SumWheel)
    ADD HL,DE
    LD (SumWheel),HL
    LD A,1
    LD (Dirty),A
DrvSame:
    ; Anything else changed: x, y, column, row, buttons, shape.
    LD HL,State
    LD DE,Shown
    LD B,9
DrvCompare:
    LD A,(DE)
    CP (HL)
    JR NZ,DrvChanged
    INC HL
    INC DE
    DJNZ DrvCompare
    LD A,(State + 11)
    LD HL,ShownShape
    CP (HL)
    JR Z,DrvDrawn
DrvChanged:
    LD A,1
    LD (Dirty),A
DrvDrawn:
    LD A,(Dirty)
    OR A
    CALL NZ,DrvStatus
    LD C,C_STAT
    CALL BDOS
    OR A
    JR NZ,DrvQuit
    EI
    HALT                    ; the next frame
    JR DrvLoop

DrvQuit:
    LD C,C_READ             ; the key that quit, read so the CCP does not see it
    CALL BDOS
    LD DE,0x0200 + PTR_FLAGS    ; hidden, following the mouse
    CALL Driver
    LD DE,CPM_DMA
    LD C,F_DMAOFF
    CALL BDOS
    LD L,STATUS_ROW + 2
    LD H,0
    CALL At
    LD SP,(CcpSp)
    RET

; NextShape: the driver's next built-in shape. Clobbers A, BC, DE, HL.
NextShape:
    LD A,(State + 11)
    INC A
    CP SHAPES
    JR C,NextShapeSet
    XOR A
NextShapeSet:
    LD D,A
    LD E,PTR_SHAPE
    JP Driver

; DrvStatus: what the driver said, on two lines.
DrvStatus:
    XOR A
    LD (Dirty),A
    LD HL,State
    LD DE,Shown
    LD BC,9
    LDIR
    LD A,(State + 11)
    LD (ShownShape),A
    LD L,STATUS_ROW
    LD H,0
    CALL At
    LD DE,TextX
    CALL Print
    LD HL,(Shown)
    CALL Dec5
    LD DE,TextY
    CALL Print
    LD HL,(Shown + 2)
    CALL Dec5
    LD DE,TextButtons
    CALL Print
    LD A,(Shown + 8)
    CALL Buttons3
    LD DE,TextWheel
    CALL Print
    LD HL,(SumWheel)
    BIT 7,H
    LD E,'+'
    JR Z,DrvWheelSign
    LD E,'-'
    XOR A
    SUB L
    LD L,A
    SBC A,A
    SUB H
    LD H,A
DrvWheelSign:
    PUSH HL
    CALL Out
    POP HL
    CALL Dec5
    LD L,STATUS_ROW + 1
    LD H,0
    CALL At
    LD DE,TextColumn
    CALL Print
    LD HL,(Shown + 4)
    CALL Dec5
    LD DE,TextRow
    CALL Print
    LD HL,(Shown + 6)
    CALL Dec5
    LD DE,TextShape
    CALL Print
    LD A,(ShownShape)
    ADD A,'0'
    LD E,A
    JP Out

; ---------------------------------------------------------------------------
; MouseInt: the IM 2 handler. It drains the row: each pointer-changed source
; takes the latch and adds it in. When the row had nothing, this was the frame
; interrupt, which goes on to the ROM's handler (its tick and keyboard scan);
; a row source is ours alone, so the ROM's tick does not run twice.
MouseInt:
    PUSH AF
    PUSH BC
    PUSH DE
    PUSH HL
    XOR A
    LD (RowSeen),A          ; any row source seen
IntDrain:
    LD BC,ROW_STATUS
    IN A,(C)
    OR A
    JR Z,IntDrained
    LD B,A
    LD A,1
    LD (RowSeen),A
    LD A,B
    AND 0xE0
    CP SRC_POINTER
    JR NZ,IntDrain
    CALL TakeMouse
    JR IntDrain
IntDrained:
    LD A,(RowSeen)
    OR A
    JR NZ,IntOwn
    POP HL
    POP DE
    POP BC
    POP AF
    PUSH HL
    LD HL,(RomInt)
    EX (SP),HL
    RET                     ; on to the ROM's handler, which returns with EI/RETI
IntOwn:
    POP HL
    POP DE
    POP BC
    POP AF
    EI
    RETI

; TakeMouse: TAKE, then the six bytes of the latch into the counts and the
; pointer. Clobbers A, BC, E, HL.
TakeMouse:
    LD HL,(Ints)
    INC HL
    LD (Ints),HL
    LD BC,MOUSE_CTRL
    LD A,1
    OUT (C),A
    LD BC,MOUSE_DATA
    IN A,(C)
    LD (Buttons),A
    IN E,(C)                ; dx
    IN D,(C)
    LD HL,(SumX)
    ADD HL,DE
    LD (SumX),HL
    LD HL,(PosX)
    ADD HL,DE
    LD DE,MAX_X
    CALL Clamp
    LD (PosX),HL
    IN E,(C)                ; dy
    IN D,(C)
    LD HL,(SumY)
    ADD HL,DE
    LD (SumY),HL
    LD HL,(PosY)
    ADD HL,DE
    LD DE,MAX_Y
    CALL Clamp
    LD (PosY),HL
    IN A,(C)                ; the wheel
    LD HL,Wheel
    ADD A,(HL)
    LD (HL),A
    LD A,1
    LD (Dirty),A
    RET

; Clamp: HL = HL held to 0..DE (HL is signed, DE positive). Clobbers A.
Clamp:
    BIT 7,H
    JR Z,ClampHigh
    LD HL,0
    RET
ClampHigh:
    LD A,E
    SUB L
    LD A,D
    SBC A,H
    RET NC                  ; DE >= HL
    EX DE,HL
    RET

; ---------------------------------------------------------------------------
; Draw: the pointer moved or a button changed: the old cell cleared, '+' at
; the new one, and the status line. The interrupt's values are copied with
; interrupts off, so one picture shows one moment.
Draw:
    DI
    XOR A
    LD (Dirty),A
    LD HL,(PosX)
    LD (ShowX),HL
    LD HL,(PosY)
    LD (ShowY),HL
    LD A,(Buttons)
    LD (ShowB),A
    EI
    LD A,(DrawnRow)
    LD L,A
    LD A,(DrawnCol)
    LD H,A
    CALL At
    LD E,' '
    CALL Out
    ; the new cell: column PosX / 4, row PTR_TOP + PosY / 8
    LD HL,(ShowX)
    SRL H
    RR L
    SRL H
    RR L
    LD A,L
    LD (DrawnCol),A
    LD HL,(ShowY)
    SRL H
    RR L
    SRL H
    RR L
    SRL H
    RR L
    LD A,L
    ADD A,PTR_TOP
    LD (DrawnRow),A
    LD L,A
    LD A,(DrawnCol)
    LD H,A
    CALL At
    LD E,'+'
    CALL Out
    ; the status line
    LD L,STATUS_ROW
    LD H,0
    CALL At
    LD DE,TextX
    CALL Print
    LD HL,(ShowX)
    CALL Dec5
    LD DE,TextY
    CALL Print
    LD HL,(ShowY)
    CALL Dec5
    LD DE,TextButtons
    CALL Print
    LD A,(ShowB)
    CALL Buttons3
    LD DE,TextInts
    CALL Print
    LD HL,(Ints)
    CALL Dec5
    RET

; Buttons3: the buttons in A as L, R, M or '-' each. Clobbers A, BC, DE, HL.
Buttons3:
    LD C,'L'
    RRA
    CALL Button
    LD C,'R'
    RRA
    CALL Button
    LD C,'M'
    RRA
    JP Button

; Button: CF set prints C, else '-'; keeps A.
Button:
    PUSH AF
    LD E,C
    JR C,ButtonOut
    LD E,'-'
ButtonOut:
    CALL Out
    POP AF
    RET

; At: the cursor to row L, column H (hc-term ESC A r+32 c+32).
At:
    PUSH HL
    LD E,CHAR_ESC
    CALL Out
    LD E,'A'
    CALL Out
    POP HL
    PUSH HL
    LD A,L
    ADD A,32
    LD E,A
    CALL Out
    POP HL
    LD A,H
    ADD A,32
    LD E,A
    JP Out

; Out: E to the console. Clobbers A, BC, DE, HL.
Out:
    LD C,C_WRITE
    JP BDOS

; Dec5: HL as five decimal digits. Clobbers A, BC, DE, HL.
Dec5:
    LD DE,10000
    CALL DecDigit
    LD DE,1000
    CALL DecDigit
    LD DE,100
    CALL DecDigit
    LD DE,10
    CALL DecDigit
    LD DE,1
DecDigit:
    LD A,'0' - 1
DecLoop:
    INC A
    OR A
    SBC HL,DE
    JR NC,DecLoop
    ADD HL,DE
    PUSH HL
    LD E,A
    CALL Out
    POP HL
    RET

    CONSOLE_PRINT_CODE Print
    MACHINEID_CODE

Title:       DB "MOUSE: MOVE THE MOUSE, PRESS ITS BUTTONS; ANY KEY QUITS.",CHAR_CR,CHAR_LF,'$'
TitleDriver: DB "MOUSE: THE POINTER FOLLOWS THE MOUSE,",CHAR_CR,CHAR_LF
             DB "THE RIGHT BUTTON CHANGES ITS SHAPE,",CHAR_CR,CHAR_LF
             DB "ANY KEY QUITS.",CHAR_CR,CHAR_LF,'$'
TextWheel:   DB "  WHEEL $"
TextColumn:  DB "COLUMN $"
TextRow:     DB "  ROW $"
TextShape:   DB "  SHAPE $"
NoMouseText: DB "MOUSE: THIS MACHINE HAS NO MOUSE.",CHAR_CR,CHAR_LF,'$'
TextX:       DB "X $"
TextY:       DB "  Y $"
TextButtons: DB "  $"
TextInts:    DB "  INTERRUPTS $"

; What the handler keeps, and the test reads by these names.
Ints:     DW 0              ; pointer-changed interrupts taken
SumX:     DW 0              ; all dx, all dy and the wheel, as the latch gave them
SumY:     DW 0
Wheel:    DB 0
Buttons:  DB 0              ; bit 0 left, 1 right, 2 middle
PosX:     DW MAX_X / 2      ; the pointer, 0..MAX_X and 0..MAX_Y
PosY:     DW MAX_Y / 2
Dirty:    DB 0
RowSeen:  DB 0
ShowX:    DW 0
ShowY:    DW 0
ShowB:    DB 0
DrawnRow: DB PTR_TOP
DrawnCol: DB 0
OldI:     DB 0
OurI:     DB 0
RomInt:   DW 0
CcpSp:    DW 0
; The driver's answers (MOUSE without /I), which the test reads by these names.
State:     DS 18            ; the state call's 18 bytes
Shown:     DS 9             ; x, y, column, row, buttons as last shown
ShownShape: DB 0xFF
SumWheel:  DW 0             ; the wheel's notches, all of them
DrvButtons: DB 0
Ident:    DS 16
          DS 128
Stack:
VecArea:  DS 512            ; the vector's page lies in here
