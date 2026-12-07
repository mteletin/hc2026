; ===========================================================================
; bootscr.inc -- the boot screen, the body of BOOTSCR.COM and BOOTSCR.SYS
;
; What it is:  when CP/M comes up after power-on or a reset, for ten
;              seconds, the HC screen shows our own drawing of the HC2000
;              (bootlogo.bin, made by hc logo from software/boot/
;              hc2000.wire) and the machine, part by part, each ticked as it
;              answers; the paged RAM counts up and the bottom row fills as
;              the time passes. A key pauses it, the time and the bar held,
;              for reading; the next key goes on. hc2000-boot-screen.
; Builds:      no bytes on its own: bootscr.asm (BOOTSCR.COM, at 0100h)
;              and bootsys.asm (BOOTSCR.SYS, at WsScreenAt, which the
;              workstation's boot hook loads and calls, ws.screen.inc) set
;              BootScrSys, BootScrCpm3 and the ORG and include it.
; Variants:    BootScrCpm3 0 is CP/M 2.9's screen; 1 is CP/M 3.9's
;              (hc2000-cpm39), whose image includes this same source: the
;              title says CP/M 3.9 (3.1 COMPATIBLE), the CP/M line takes call
;              116's 39h, and the labels and the bar's done part are yellow
;              where 2.9's are cyan and green. Its includer defines
;              ConsoleAttr (where its console keeps the attribute, in the HC
;              screen's bank, as at 0DB0Ch for 2.9), Cpm3ConToHc (CON: onto
;              the HC screen for the screen, keeping what it was) and
;              Cpm3ConBack (CON: as it was); its console speaks hc-term, as
;              2.9's does.
; Runs on:     the full workstation, CP/M 2.9. BOOTSCR.SYS runs from the boot
;              hook on a cold boot, before the console moves to the X2 VGA;
;              the hook moves it there afterwards. BOOTSCR.COM keeps the
;              setting and shows the screen on request.
; Timing:      ten seconds from the screen's first frame, not counting a
;              pause: ten seconds of machine time by the clock library
;              (src-library/shared/clock: the X3's master clock, or the
;              frame interrupt in HALT; no counted loops,
;              hc2000-clock-based-timing), and ten changes of the host's
;              second (port 709D, time.inc), so a machine run faster than
;              real time (the App's 200%, 400% or unlimited speed) still
;              shows it for ten seconds of the person's time.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
    INCLUDE "targets.inc"
    INCLUDE "machineid/1/machineid.inc"
    INCLUDE "clock/1/clock.inc"
    INCLUDE "time/1/time.inc"
    INCLUDE "../../bios-upgrade/v2/vga.inc"
    INCLUDE "../../bios-upgrade/v2/vga.set.inc"

Bdos        EQU 5
Esc         EQU 27
Cr          EQU 13
Lf          EQU 10
Can         EQU 0x18          ; hc-term: clear the screen
VideoBank   EQU 0xC5          ; maps the HC screen's bank at C000-DFFF
RamBank     EQU 0xC7          ; maps the RAM back
Screen      EQU 0xC000
Attrs       EQU 0xD800
IF BootScrCpm3 == 0
ConsoleAttr EQU 0xDB0C        ; the ROM console's attribute, in the bank
ENDIF
LogoWidth   EQU 16            ; bytes: 128 pixels
LogoRows    EQU 72            ; pixels: character rows 0-8
LogoColumn  EQU 8             ; bytes from the left: centred
TitleRow    EQU 9
FirstRow    EQU 10
TickColumn  EQU 58
BarRow      EQU 23
ShowMs      EQU 10000         ; ten seconds (the owner, 2026-12-01: "3 seconds is not enough, make it 10 seconds")
PartFrames  EQU 1             ; frames after each part of the report
WallNeeded  EQU 10            ; changes of the host's second
PauseRow    EQU 22            ; between the report and the bar
; Colours (hc-term ESC I and ESC P take '0' plus these).
Black       EQU 0
Blue        EQU 1
Green       EQU 4
Cyan        EQU 5
Yellow      EQU 6
White       EQU 7
Bright      EQU 0x40
; The accent: the labels and the pause line, and the bar's done part.
IF BootScrCpm3
Accent      EQU Yellow
BarDone     EQU Yellow*8+Bright
ELSE
Accent      EQU Cyan
BarDone     EQU Green*8+Bright
ENDIF
EtcUser     EQU 2             ; C:/etc in the default folder map
CDrive      EQU 3             ; an FCB's drive byte for C:

Start:
    LD (CallerSp),SP
    LD SP,StackTop
IF BootScrSys
; BOOTSCR.SYS: the boot hook's call, on a cold boot. First the console's
; theme (C:/etc/THEME.CFG, written by THEME, hc2000-shell-themes), so the
; boot screen's report and the console after it have its colours.
    CALL ThemeBoot
    CALL ConfigOff
    CALL NZ,Show
ELSE
; BOOTSCR.COM: the setting, or the screen now. The command's tail ends
; where its count says.
    LD HL,0x0080
    LD E,(HL)
    LD D,0
    INC HL
    ADD HL,DE
    LD (HL),D
    LD HL,0x0081
    CALL SkipBlanks
    OR A
    JR Z,SayState
    LD DE,WordShow
    CALL Word
    JR NZ,NotShow
    CALL Show
    JR Leave
NotShow:
    LD DE,WordOn
    CALL Word
    JR NZ,NotOn
    XOR A
    CALL ConfigWrite
    JR SayState
NotOn:
    LD DE,WordOff
    CALL Word
    JR NZ,Usage
    LD A,1
    CALL ConfigWrite
SayState:
    CALL ConfigOff
    LD DE,StateOn
    JR NZ,SayIt
    LD DE,StateOff
SayIt:
    CALL Print
    JR Leave
Usage:
    LD DE,UsageText
    CALL Print
ENDIF
Leave:
    LD SP,(CallerSp)
    RET

; ---------------------------------------------------------------------------
; Show: the screen on the HC screen, until its time is up or a key; then the
; console back where it was.
Show:
    CALL CardToUla
    LD DE,ShowTime
    LD HL,ShowMs
    CALL clock_set
    XOR A
    LD (WallCount),A
    LD H,A
    LD L,A
    LD (WallPaused),HL
    CALL WallSeconds
    LD (WallStart),HL
    CALL C,WallNone
    MACHINEID_PROBE
    JR Z,ShowNoId
    MACHINEID_READ IdBuf
ShowNoId:
    CALL BankIn
    LD A,(ConsoleAttr)
    LD (WasAttr),A
    CALL BankOut
    CALL Clear
    CALL Logo
    LD A,TitleRow
    LD B,(64-TitleLength)/2
    CALL At
    LD DE,TitleText
    CALL Print
    CALL Bar
; The parts, one a line, each ticked once it has answered.
    LD HL,Parts
    LD A,FirstRow
    LD (Row),A
ShowPart:
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD A,D
    OR E
    JR Z,ShowRest
    LD (PartNext),HL
    EX DE,HL
    LD E,(HL)                     ; the label
    INC HL
    LD D,(HL)
    INC HL
    LD C,(HL)                     ; the routine that prints the value
    INC HL
    LD B,(HL)
    LD (PartRoutine),BC
    PUSH DE
    LD A,(Row)
    LD B,0
    CALL At
    LD A,Accent
    CALL Ink
    POP DE
    CALL Print
    LD A,White
    CALL Ink
    CALL PartCall                 ; Z: the part is there
    PUSH AF
    LD B,PartFrames
ShowPartPace:
    PUSH BC
    CALL Pace
    POP BC
    DJNZ ShowPartPace
    LD A,(Row)
    LD B,TickColumn
    CALL At
    POP AF
    LD DE,NoneText
    LD A,White
    JR NZ,ShowTick
    LD DE,TickText
    LD A,Green
ShowTick:
    PUSH DE
    CALL Ink
    POP DE
    CALL Print
    LD HL,Row
    INC (HL)
    LD HL,(PartNext)
    JR ShowPart
; The rest of the time, the bar filling, until both clocks say ten seconds.
ShowRest:
    CALL Pace
    LD DE,ShowTime
    CALL clock_passed
    JR NC,ShowRest
    LD A,(WallCount)
    CP WallNeeded
    JR C,ShowRest
ShowEnd:
; The HC screen as the console had it: its colours back, cleared.
    CALL BankIn
    LD A,(WasAttr)
    LD (ConsoleAttr),A
    CALL BankOut
    LD E,Can
    CALL OutE
    JP CardBack

PartCall:
    LD HL,(PartRoutine)
    JP (HL)

; CardToUla: with the X2, the card shows the HC screen, CON: on it; what the
; card and CON: were is kept for CardBack.
CardToUla:
    LD A,(3)
    LD (WasIobyte),A
    LD A,0xFF
    LD (WasMode),A
    CALL VgaFind
    RET NZ
    LD (WasMode),A
    LD A,(VgaAttr)
    LD (WasCardAttr),A
    LD A,(WasMode)
    CP VgaUlaMode
    JR Z,CardToUlaCon
    CP VgaPolishedMode
IF BootScrCpm3
    CALL NZ,VgaToUla              ; the card shows the HC screen; CON: onto it is @COVEC's on 3.9
ELSE
    JP NZ,VgaToUla
ENDIF
CardToUlaCon:
IF BootScrCpm3
    JP Cpm3ConToHc
ELSE
    LD A,(3)
    AND 0xFC
    OR 1
    LD (3),A
    RET
ENDIF
; CardBack: a console the card had (its colours set, so not fresh) in its
; mode again; a fresh one is the boot step's (ws.vga.inc), which gives it
; its console. CON: as it was.
CardBack:
    LD A,(WasMode)
    CP 0xFF
    JR Z,CardBackCon
    CP VgaUlaMode
    JR Z,CardBackCon
    CP VgaPolishedMode
    JR Z,CardBackCon
    LD A,(WasCardAttr)
    CP VgaFreshAttr
    JR Z,CardBackCon
    LD A,(WasMode)
    CALL VgaConsole
CardBackCon:
IF BootScrCpm3
    LD A,(WasIobyte)              ; VgaToUla's IOBYTE, which 3.9 does not read, as it was
    LD (3),A
    JP Cpm3ConBack
ELSE
    LD A,(WasIobyte)
    LD (3),A
    RET
ENDIF

; Pace: one wait toward the end (the next frame interrupt, in HALT), the
; host's second looked at, the bar redrawn, a key looked at. A key pauses
; the screen: the machine time left is kept and neither clock counts, the
; line under the report says so, until the next key, which sets the time
; left again and goes on. the owner, 2026-12-01: "any keys pressed should
; pause/unpause that progress bar for someone to be able to read all that at
; their own pace".
Pace:
    LD DE,ShowTime
    CALL clock_pause
    CALL Wall
    CALL Bar
    CALL Key
    RET Z
    CALL Left
    LD (PauseLeft),HL
    CALL WallSeconds
    LD (WallPauseAt),HL
    LD DE,PausedText
    CALL PauseLine
PaceHeld:
    LD A,I
    JP PO,PaceHeldKey             ; interrupts off: no frame to wait for
    HALT
PaceHeldKey:
    CALL Key
    JR Z,PaceHeld
    LD DE,UnpausedText
    CALL PauseLine
    CALL WallSeconds              ; the host's seconds in the pause, but one
    JR C,PaceTime
    LD DE,(WallPauseAt)
    CALL WallSince
    LD A,H
    OR L
    JR Z,PaceTime
    DEC HL
    LD DE,(WallPaused)
    ADD HL,DE
    LD (WallPaused),HL
PaceTime:
    LD HL,(PauseLeft)
    LD A,H
    OR L
    JR NZ,PaceGo
    INC HL                        ; clock_set takes 1-65535
PaceGo:
    LD DE,ShowTime
    JP clock_set

; Key: NZ when a key was pressed, taken. BDOS 11 and 1, not 6: a key pressed
; while the report prints is taken by the BDOS's console output (its ^S
; test) and kept for them, where BDOS 6 never sees it. BDOS 1 echoes it, so
; the cursor waits at the start of the pause line, which the line covers.
Key:
    LD C,11
    CALL Bdos
    OR A
    RET Z
    LD A,PauseRow
    LD B,0
    CALL At
    LD C,1
    CALL Bdos
    OR 1
    RET

; PauseLine: the text at DE across the pause line, then white ink again for
; the report.
PauseLine:
    PUSH DE
    LD A,PauseRow
    LD B,0
    CALL At
    LD A,Accent
    CALL Ink
    POP DE
    CALL Print
    LD A,White
    JP Ink

; Wall: the host's whole seconds since the screen began (port 709D), less
; those in pauses (a pause counts as one at most, so at the App's 100% the
; machine time still ends the screen), to WallNeeded. Without the host's
; clock the count is full at once, the machine time alone timing the screen.
Wall:
    CALL WallSeconds
    JR C,WallNone
    LD DE,(WallStart)
    CALL WallSince
    LD DE,(WallPaused)
    OR A
    SBC HL,DE
    JR NC,WallSome
    LD HL,0
WallSome:
    LD A,H
    OR A
    JR NZ,WallNone
    LD A,L
    CP WallNeeded
    JR NC,WallNone
    LD (WallCount),A
    RET
WallNone:
    LD A,WallNeeded
    LD (WallCount),A
    RET

; WallSeconds: HL = the host's time as seconds into its half day (0-43199),
; a fresh reading of port 709D; carry without the host's clock. Clobbers A,
; BC, DE.
WallSeconds:
    LD BC,CLOCK_PORT
    OUT (C),A                     ; a fresh reading from byte 0
    TIME_READ WallTime
    RET C
    LD A,(WallTime+4)             ; the hour
    CP 12
    JR C,WallHalf
    SUB 12
WallHalf:
    LD L,A
    LD H,0
    CALL Times60
    LD A,(WallTime+5)             ; the minute
    CALL WallAdd
    CALL Times60
    LD A,(WallTime+6)             ; the second
WallAdd:
    ADD A,L
    LD L,A
    RET NC
    INC H
    OR A
    RET
; Times60: HL = HL * 60 (64 less 4). Clobbers DE.
Times60:
    ADD HL,HL
    ADD HL,HL
    LD D,H
    LD E,L
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    OR A
    SBC HL,DE
    RET
; WallSince: HL = HL - DE, two such times, across the half day's end.
WallSince:
    OR A
    SBC HL,DE
    RET NC
    LD DE,43200
    ADD HL,DE
    RET

; Bar: the bottom row, 32 cells, green for the time gone, blue for the time
; left, as the cells' paper in the HC screen's attributes. The machine time
; fills it; the host's seconds hold it to one second ahead of them, so a
; machine faster than real time fills it a second at a time.
Bar:
    CALL Left                     ; HL = milliseconds left
    LD DE,ShowMs/32+1
    CALL DivideWord               ; HL = the cells left
    LD A,H
    OR A
    LD A,32
    JR NZ,BarLeft
    LD A,L
    CP 33
    JR C,BarLeft
    LD A,32
BarLeft:
    NEG
    ADD A,32
    LD C,A                        ; the cells by machine time
    LD A,(WallCount)
    INC A
    ADD A,A
    ADD A,A
    ADD A,A
    ADD A,A                       ; (the seconds + 1) * 16
    LD B,0xFF
BarFifth:
    INC B
    SUB 5
    JR NC,BarFifth                ; B = that / 5: 3.2 cells a second
    LD A,B
    CP C
    JR NC,BarMachine
    LD C,A                        ; held by the host's seconds
BarMachine:
    LD A,C
BarCells:
    LD C,A                        ; the cells done
    CALL BankIn
    LD HL,Attrs+BarRow*32
    LD B,32
BarCell:
    LD A,C
    OR A
    LD A,Blue*8+Bright
    JR Z,BarPut
    DEC C
    LD A,BarDone
BarPut:
    LD (HL),A
    INC HL
    DJNZ BarCell
    JP BankOut

; Left: HL = the milliseconds left to ShowTime, 0 once passed.
Left:
    LD A,(clock_kind)
    CP CLOCK_KIND_FRAMES
    JR NZ,LeftX3
    LD HL,(ShowTime)              ; by frames the deadline holds them
    RET
LeftX3:
    CP CLOCK_KIND_X3
    JR NZ,LeftNone
    CALL clock_read
    JR C,LeftNone
    LD HL,(ShowTime)
    LD DE,(clock_now)
    OR A
    SBC HL,DE
    LD (Dividend),HL
    LD HL,(ShowTime+2)
    LD DE,(clock_now+2)
    SBC HL,DE
    LD (Dividend+2),HL
    JR C,LeftNone
    LD HL,CLOCK_TICKS_MS
    LD (Divisor),HL
    LD HL,0
    LD (Divisor+2),HL
    JP Divide
LeftNone:
    LD HL,0
    RET

; BankIn / BankOut: the HC screen's bank at C000-DFFF with interrupts off,
; then the RAM back and interrupts on. Keep everything but A.
BankIn:
    DI
    LD A,0xEE
    OUT (VideoBank),A
    RET
BankOut:
    LD A,0xEE
    OUT (RamBank),A
    EI
    RET

; ---------------------------------------------------------------------------
; Logo: the drawing, 128 x 72 pixels at pixel 64 of rows 0-71, white on
; black, bright.
Logo:
    CALL BankIn
    LD HL,LogoBits
    LD C,0                        ; the pixel row
LogoRow:
    LD A,C
    CALL RowAddress
    PUSH HL
    LD HL,LogoColumn
    ADD HL,DE
    EX DE,HL
    POP HL
    PUSH BC
    LD BC,LogoWidth
    LDIR
    POP BC
    INC C
    LD A,C
    CP LogoRows
    JR C,LogoRow
    LD HL,Attrs
    LD DE,Attrs+1
    LD BC,LogoRows/8*32-1
    LD (HL),White+Bright
    LDIR
    JP BankOut

; RowAddress: A = a pixel row 0-191; DE = its first byte in the HC screen,
; in the ULA's interleaved order. Clobbers A.
RowAddress:
    PUSH BC
    LD D,A
    AND 0x38
    RLCA
    RLCA
    LD E,A                        ; (y & 38h) << 2
    LD A,D
    AND 7
    LD B,A                        ; (y & 7) << 8, its high byte
    LD A,D
    AND 0xC0
    RRCA
    RRCA
    RRCA                          ; (y & C0h) << 5, its high byte
    OR B
    OR Screen >> 8
    LD D,A
    POP BC
    RET

; ---------------------------------------------------------------------------
; The parts: a label, then the routine that prints the value; the routine
; returns Z when the part is there.
Parts:
    DW PartCpm, PartZ80, PartRam, PartX2, PartX3, PartX4, PartX5, PartX6
    DW PartSide, PartMouse, PartDrives, PartDate, 0
PartCpm:    DW LabelCpm, ValueCpm
PartZ80:    DW LabelZ80, ValueZ80
PartRam:    DW LabelRam, ValueRam
PartX2:     DW LabelX2, ValueX2
PartX3:     DW LabelX3, ValueX3
PartX4:     DW LabelX4, ValueX4
PartX5:     DW LabelX5, ValueX5
PartX6:     DW LabelX6, ValueX6
PartSide:   DW LabelSide, ValueSide
PartMouse:  DW LabelMouse, ValueMouse
PartDrives: DW LabelDrives, ValueDrives
PartDate:   DW LabelDate, ValueDate

ValueCpm:
    LD C,116
    CALL Bdos
IF BootScrCpm3
    CP 0x39
    LD DE,Cpm31Text
    JR NZ,ValueSay
    LD DE,Cpm39Text
ELSE
    CP 0x29
    LD DE,Cpm22Text
    JR NZ,ValueSay
    LD DE,Cpm29Text
ENDIF
ValueSay:
    CALL Print
ValueThere:
    XOR A
    RET
ValueNotKnown:
    LD DE,UnknownText
ValueAbsent:
    CALL Print
    OR 1
    RET
ValueNone:
    LD DE,NotFittedText
    JR ValueAbsent

; The main Z80's clock, measured: 5,000 rounds of a 26 T-state loop
; (130,000 T-states, interrupts off) between two readings of the X3's master
; clock, less what one reading itself takes (two readings in a row), so the
; work done in a time (TIMING.HCD). In tenths of a MHz it is
; 130,000 * 17,734,475 / 100,000 / the ticks = 23,054,818 / the ticks.
ValueZ80:
    DI
    CALL clock_read
    JP C,Z80None
    LD HL,(clock_now)
    LD (Before),HL
    CALL clock_read               ; at once again: what a reading takes
    LD HL,(clock_now)
    LD (Middle),HL
    LD HL,(clock_now+2)
    LD (Middle+2),HL
    LD BC,5000
Z80Loop:
    DEC BC                        ; 6
    LD A,B                        ; 4
    OR C                          ; 4
    JR NZ,Z80Loop                 ; 12
    CALL clock_read
    EI
    JP C,ValueNotKnown
    LD HL,(Middle)
    LD DE,(Before)
    OR A
    SBC HL,DE
    PUSH HL                       ; a reading's ticks (below 65536)
    LD HL,(clock_now)
    LD DE,(Middle)
    OR A
    SBC HL,DE
    EX DE,HL
    LD HL,(clock_now+2)
    LD BC,(Middle+2)
    SBC HL,BC                     ; HL:DE = the loop and a reading
    POP BC
    EX DE,HL
    OR A
    SBC HL,BC
    LD (Divisor),HL
    EX DE,HL
    LD BC,0
    SBC HL,BC
    LD (Divisor+2),HL
    LD HL,23054818 & 0xFFFF
    LD (Dividend),HL
    LD HL,23054818 >> 16
    LD (Dividend+2),HL
    CALL Divide                   ; HL = tenths of a MHz
    LD DE,10
    CALL DivideHl                 ; HL = MHz, A = the tenths
    LD (Tenths),A
    PUSH HL
    CALL PrintDec
    POP HL
    LD DE,100                     ; a tenth below 100 MHz
    OR A
    SBC HL,DE
    JR NC,Z80Unit
    LD E,'.'
    CALL OutE
    LD A,(Tenths)
    ADD A,'0'
    LD E,A
    CALL OutE
Z80Unit:
    LD DE,MhzText
    JP ValueSay
Z80None:
    EI
    JP ValueNotKnown

; RAM: the 64K map, then the paged RAM counting up from 1K, sixteen times
; more each frame, to its size (identity byte 12: its size as a power of two).
ValueRam:
    LD DE,Ram64Text
    CALL Print
    LD A,(IdBuf+12)
    SUB 10
    JR C,RamNone
    LD (RamTop),A
    XOR A
    LD (RamStep),A
RamCount:
    LD A,(Row)
    LD B,RamColumn
    CALL At
    LD A,(RamStep)
    LD D,'K'
    CP 10
    JR C,RamUnit
    SUB 10
    LD D,'M'
RamUnit:
    LD HL,1
    OR A
    JR Z,RamShow
    LD B,A
RamDouble:
    ADD HL,HL
    DJNZ RamDouble
RamShow:
    PUSH DE
    CALL PrintDec
    POP DE
    LD E,D
    CALL OutE
    LD DE,PagedText
    CALL Print
    LD A,(RamTop)
    LD B,A
    LD A,(RamStep)
    CP B
    JP Z,ValueThere
    ADD A,4                       ; sixteen times more each frame
    CP B
    JR C,RamNext
    LD A,B                        ; the last one its size
RamNext:
    LD (RamStep),A
    CALL Pace
    JR RamCount
RamNone:
    LD DE,NoPagedText
    JP ValueSay

ValueX2:
    LD B,7
    LD DE,X2Text
    JR ValueCard
ValueX3:
    LD B,8
    LD DE,X3Text
    JR ValueCard
ValueX4:
    LD B,9
    LD DE,X4Text
    JR ValueCard
ValueX5:
    LD B,10
    LD DE,X5Text
; ValueCard: B = the capability bit, DE = what to say when it is there.
ValueCard:
    CALL Capability
    JP Z,ValueNone
    JP ValueSay

ValueSide:
    LD B,11
    CALL Capability
    JP Z,ValueNone
    LD B,12
    LD DE,SideText
    CALL Capability
    JP Z,ValueSay
    LD DE,Side16Text
    JP ValueSay

ValueMouse:
    LD B,20
    CALL Capability
    JP Z,ValueNone
    LD DE,MouseText
    CALL Print
    LD B,24
    CALL Capability
    JP Z,ValueThere
    LD DE,PointerText
    JP ValueSay

; The X6: the card, and whether its driver runs on driver unit 18 (a QUERY
; of the unit at the X5's root; NETX6 starts it).
ValueX6:
    LD B,15
    CALL Capability
    JP Z,ValueNone
    CALL x6_machine
    OR A
    JR NZ,X6Stopped
    LD HL,X6_DRIVER_UNIT
    CALL x6_query
    OR A
    JR NZ,X6Stopped
    LD A,(x6_rhdr+2)
    CP X6_LIFE_RUNNING
    JR Z,X6Running
    CP X6_LIFE_WAITING
    JR Z,X6Running
X6Stopped:
    LD DE,X6StoppedText
    JP ValueSay
X6Running:
    LD DE,X6RunningText
    JP ValueSay

; The drives: A: and B:, the hard disks from C: (identity byte 11), M: and
; its size (bytes 13-14, in K).
ValueDrives:
    LD DE,FloppyText
    CALL Print
    LD A,(IdBuf+11)
    OR A
    JR Z,DrivesM
    LD DE,HddFromText
    CALL Print
    LD A,(IdBuf+11)
    ADD A,'C'-1
    LD E,A
    CALL OutE
    LD DE,HddSizeText
    CALL Print
DrivesM:
    LD HL,(IdBuf+13)
    LD A,H
    OR L
    JP Z,ValueThere
    LD DE,MText
    CALL Print
    CALL PrintDec
    LD E,'K'
    CALL OutE
    JP ValueThere

ValueDate:
    TIME_READ TimeBuf
    JP C,ValueNotKnown
    LD HL,TimeBuf
    LD DE,TimeText
    TIME_FORMAT
    LD A,'$'
    LD (TimeText+23),A
    LD DE,TimeText
    JP ValueSay

; Capability: B = a capability bit of the identity record (bytes 7-10).
; NZ when it is set. Keeps DE.
Capability:
    PUSH DE
    LD A,B
    AND 7
    LD C,A
    LD A,B
    RRCA
    RRCA
    RRCA
    AND 3
    LD E,A
    LD D,0
    LD HL,IdBuf+7
    ADD HL,DE
    LD A,(HL)
    INC C
CapabilityShift:
    DEC C
    JR Z,CapabilityBit
    RRCA
    JR CapabilityShift
CapabilityBit:
    POP DE
    AND 1
    RET

; ---------------------------------------------------------------------------
; The setting: C:/etc/BOOTSCR.CFG says OFF when the boot screen is off.
; ConfigOff: Z when it is off.
ConfigOff:
    CALL CfgOpen
    INC A
    JR Z,ConfigOn
    LD DE,0x0080
    LD C,26
    CALL Bdos
    LD DE,CfgFcb
    LD C,20
    CALL Bdos
    PUSH AF
    LD DE,CfgFcb
    LD C,16
    CALL Bdos
    CALL UserZero
    POP AF
    OR A
    JR NZ,ConfigOnRead
    LD HL,0x0080
    LD DE,WordOff
    JP Word
ConfigOn:
    CALL UserZero
ConfigOnRead:
    OR 1
    RET
IF BootScrSys
ELSE
; ConfigWrite: A = 0 on (the file goes), 1 off (the file says OFF).
ConfigWrite:
    PUSH AF
    CALL CfgUser
    LD DE,CfgFcb
    LD C,19
    CALL Bdos
    POP AF
    OR A
    JR Z,UserZero
    CALL CfgClear
    LD DE,CfgFcb
    LD C,22
    CALL Bdos
    INC A
    JR Z,UserZero
    LD HL,CfgRecord
    LD DE,0x0080
    LD BC,128
    LDIR
    LD DE,0x0080
    LD C,26
    CALL Bdos
    LD DE,CfgFcb
    LD C,21
    CALL Bdos
    LD DE,CfgFcb
    LD C,16
    CALL Bdos
ENDIF
UserZero:
    LD E,0
    LD C,32
    JP Bdos
IF BootScrSys
; ThemeBoot: THEME.CFG's colours (its bytes 8-55) to call 115, E = 0xFC,
; which keeps them for every mode set and CLS and gives them to the card.
; Nothing without the file.
ThemeBoot:
    CALL CfgUser
    LD HL,ThemeFcb+12
    LD B,24
ThemeBootClear:
    LD (HL),0
    INC HL
    DJNZ ThemeBootClear
    LD DE,ThemeFcb
    LD C,15
    CALL Bdos
    INC A
    JR Z,UserZero
    LD DE,0x0080
    LD C,26
    CALL Bdos
    LD DE,ThemeFcb
    LD C,20
    CALL Bdos
    PUSH AF
    LD DE,ThemeFcb
    LD C,16
    CALL Bdos
    CALL UserZero
    POP AF
    OR A
    RET NZ
    LD DE,0x0088
    LD C,26
    CALL Bdos
    LD E,0xFC
    LD C,115
    JP Bdos
ThemeFcb: DB CDrive,"THEME   CFG"
          DS 24,0
ENDIF
CfgOpen:
    CALL CfgUser
    CALL CfgClear
    LD DE,CfgFcb
    LD C,15
    JP Bdos
CfgUser:
    LD E,EtcUser
    LD C,32
    JP Bdos
CfgClear:
    LD HL,CfgFcb+12
    LD B,24
CfgClearByte:
    LD (HL),0
    INC HL
    DJNZ CfgClearByte
    RET

; ---------------------------------------------------------------------------
; Words and output.
; SkipBlanks: HL past blanks; A = the character there.
SkipBlanks:
    LD A,(HL)
    CP ' '
    RET NZ
    INC HL
    JR SkipBlanks
; Word: Z when the text at HL starts with the 0-ended word at DE. Keeps HL.
Word:
    PUSH HL
WordNext:
    LD A,(DE)
    OR A
    JR Z,WordDone
    CP (HL)
    JR NZ,WordDone
    INC HL
    INC DE
    JR WordNext
WordDone:
    POP HL
    RET
; At: the cursor to row A, column B (hc-term ESC A, each plus 20h).
At:
    PUSH AF
    LD E,Esc
    CALL OutE
    LD E,'A'
    CALL OutE
    POP AF
    ADD A,0x20
    LD E,A
    CALL OutE
    LD A,B
    ADD A,0x20
    LD E,A
    JR OutE
; Ink, Paper: A = the colour (hc-term ESC I n, ESC P n).
Ink:
    LD E,'I'
    JR Colour
Paper:
    LD E,'P'
Colour:
    PUSH AF
    PUSH DE
    LD E,Esc
    CALL OutE
    POP DE
    CALL OutE
    POP AF
    ADD A,'0'
    LD E,A
    JR OutE
; Clear: black paper, white ink, the screen cleared.
Clear:
    LD A,Black
    CALL Paper
    LD A,White
    CALL Ink
    LD E,Can
; OutE: the character in E (BDOS 2). Keeps BC, DE, HL.
OutE:
    PUSH BC
    PUSH DE
    PUSH HL
    LD C,2
    CALL Bdos
    POP HL
    POP DE
    POP BC
    RET
; Print: the '$'-ended text at DE (BDOS 9). Keeps BC, HL.
Print:
    PUSH BC
    PUSH HL
    LD C,9
    CALL Bdos
    POP HL
    POP BC
    RET
; PrintDec: HL in decimal, no leading zeros.
PrintDec:
    LD B,0
    LD DE,10000
    CALL PrintDigit
    LD DE,1000
    CALL PrintDigit
    LD DE,100
    CALL PrintDigit
    LD DE,10
    CALL PrintDigit
    LD A,L
    ADD A,'0'
    LD E,A
    JP OutE
PrintDigit:
    LD A,'0'-1
PrintCount:
    INC A
    OR A
    SBC HL,DE
    JR NC,PrintCount
    ADD HL,DE
    CP '0'
    JR NZ,PrintPut
    INC B
    DEC B
    RET Z
PrintPut:
    LD B,1
    LD E,A
    JP OutE
; DivideHl: HL / DE; HL = the quotient, A = the remainder's low byte.
DivideHl:
    LD BC,0
DivideHlNext:
    OR A
    SBC HL,DE
    JR C,DivideHlDone
    INC BC
    JR DivideHlNext
DivideHlDone:
    ADD HL,DE
    LD A,L
    LD H,B
    LD L,C
    RET
; DivideWord: HL = HL / DE.
DivideWord:
    LD (Dividend),HL
    LD (Divisor),DE
    LD HL,0
    LD (Dividend+2),HL
    LD (Divisor+2),HL
; Divide: HL = Dividend / Divisor, 32 bits each, the quotient's low 16 bits;
; shift and subtract, a bit a round. Dividend is used up.
Divide:
    LD HL,0
    LD (Remainder),HL
    LD (Remainder+2),HL
    LD (Quotient),HL
    LD B,32
DivideRound:
    LD HL,Dividend
    SLA (HL)
    INC HL
    RL (HL)
    INC HL
    RL (HL)
    INC HL
    RL (HL)
    LD HL,Remainder
    RL (HL)
    INC HL
    RL (HL)
    INC HL
    RL (HL)
    INC HL
    RL (HL)
    LD HL,(Quotient)
    ADD HL,HL
    LD (Quotient),HL
    LD HL,(Remainder)
    LD DE,(Divisor)
    OR A
    SBC HL,DE
    PUSH HL
    LD HL,(Remainder+2)
    LD DE,(Divisor+2)
    SBC HL,DE
    JR C,DivideKeep
    LD (Remainder+2),HL
    POP HL
    LD (Remainder),HL
    LD HL,Quotient
    INC (HL)
    JR DivideNext
DivideKeep:
    POP HL
DivideNext:
    DJNZ DivideRound
    LD HL,(Quotient)
    RET

; ---------------------------------------------------------------------------
; Texts ('$' ends a BDOS 9 text).
IF BootScrCpm3
TitleText:     DB "HC2000   CP/M 3.9   (3.1 COMPATIBLE)$"
Cpm39Text:     DB "3.9, COMPATIBLE WITH 3.1$"
Cpm31Text:     DB "3.1$"
ELSE
TitleText:     DB "HC2000   CP/M 2.9   (2.2 COMPATIBLE)$"
ENDIF
TitleLength    EQU 36
LabelCpm:      DB "CP/M       $"
LabelZ80:      DB "MAIN Z80   $"
LabelRam:      DB "RAM        $"
RamColumn      EQU 11+6           ; after "64K + "
LabelX2:       DB "X2 VGA     $"
LabelX3:       DB "X3 SOUND   $"
LabelX4:       DB "X4 MATHS   $"
LabelX5:       DB "X5 MEMORY  $"
LabelX6:       DB "X6 NETWORK $"
LabelSide:     DB "SIDE Z80S  $"
LabelMouse:    DB "MOUSE      $"
LabelDrives:   DB "DRIVES     $"
LabelDate:     DB "DATE       $"
IF BootScrCpm3 == 0
Cpm29Text:     DB "2.9, COMPATIBLE WITH 2.2$"
Cpm22Text:     DB "2.2$"
ENDIF
MhzText:       DB " MHZ$"
UnknownText:   DB "NOT KNOWN$"
Ram64Text:     DB "64K + $"
PagedText:     DB " PAGED",Esc,'B','$'
NoPagedText:   DB "NO PAGED RAM$"
X2Text:        DB "3 MODES TO 1280 X 1024, A DRAWING ENGINE$"
X3Text:        DB "4 CHANNELS OF SAMPLED SOUND, STEREO$"
X4Text:        DB "32/64-BIT INTEGERS, FLOATING POINT$"
X5Text:        DB "MEMORY MANAGER AND DRIVER Z80S$"
X6RunningText: DB "FITTED, ITS DRIVER RUNS$"
X6StoppedText: DB "FITTED, NETX6 STARTS ITS DRIVER$"
SideText:      DB "FITTED$"
Side16Text:    DB "FITTED, 16 COMPUTE UNITS$"
MouseText:     DB "ON THE EXPANSION ROW$"
PointerText:   DB ", X2 POINTER$"
NotFittedText: DB "NOT FITTED$"
FloppyText:    DB "A: B: FLOPPY$"
HddFromText:   DB ", C:-$"
HddSizeText:   DB ": 8M EACH$"
MText:         DB ", M: $"
PausedText:    DB "                 PAUSED - PRESS A KEY TO GO ON$"
UnpausedText:  DB "                                              $"
TickText:      DB "[OK]$"
NoneText:      DB "[--]$"
WordOff:       DB "OFF",0
IF BootScrSys
ELSE
StateOn:       DB "BOOTSCR: THE BOOT SCREEN IS ON.",Cr,Lf,'$'
StateOff:      DB "BOOTSCR: THE BOOT SCREEN IS OFF.",Cr,Lf,'$'
UsageText:     DB "BOOTSCR: USE BOOTSCR, BOOTSCR ON, OFF OR SHOW.",Cr,Lf,'$'
WordShow:      DB "SHOW",0
WordOn:        DB "ON",0
CfgRecord:     DB "OFF",Cr,Lf,0x1A
               DS 122,0x1A
ENDIF
CfgFcb:        DB CDrive,"BOOTSCR CFG"
               DS 24,0
; The drawing: hc logo software/boot/hc2000.wire -o bootlogo.bin (16 bytes a
; row, the leftmost pixel in bit 7).
LogoBits:      INCBIN "bootlogo.bin"

    MACHINEID_CODE
    CLOCK_CODE
    TIME_CODE
    INCLUDE "../../bios-upgrade/x6/x6.client.inc"

CallerSp:    DW 0
WasIobyte:   DB 0
WasMode:     DB 0
WasCardAttr: DB 0
WasAttr:     DB 0
WallCount:   DB 0
WallStart:   DW 0
WallPaused:  DW 0
WallPauseAt: DW 0
WallTime:    DS 8,0
PauseLeft:   DW 0
Row:         DB 0
RamTop:      DB 0
RamStep:     DB 0
Tenths:      DB 0
PartNext:    DW 0
PartRoutine: DW 0
ShowTime:    DS 4,0
Before:      DS 4,0
Middle:      DS 4,0
Dividend:    DS 4,0
Divisor:     DS 4,0
Remainder:   DS 4,0
Quotient:    DW 0
IdBuf:       DS 16,0
TimeBuf:     DS 8,0
TimeText:    DS 24,0
Stack:       DS 128,0
StackTop:
