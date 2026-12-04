; ===========================================================================
; szcpm.inc -- CP/M for a program on a side Z80 (hc2000-side-processes)
;
; What it is:  what a CP/M program needs around it to run as a side process,
;              so a .COM made for CP/M (a Turbo Pascal program from TPC, an
;              assembly one) runs unchanged on a side Z80: page zero (JP 0 to
;              end, CALL 5, the top of memory at 0006h), a BIOS jump table
;              (0001h points at its WBOOT entry) and a BDOS for the console.
;              The console is the process's: what the program writes goes to
;              its output (CR LF as LF, line by line), and what it reads comes
;              from its messages, each one a line (CR after it). A disk call
;              answers an error: a side Z80 has no drives.
; Builds:      assembled for F000h inside PROC.COM (PHASE), which puts it
;              after the program in NAME.SZ (PROC SZ NAME).
; Runs on:     a side Z80, entered at 0000h, where NAME.SZ has JP F003h; the
;              program itself is at 0100h, as on CP/M.
; Memory:      F000h-F3FFh this, F400h-F7FFh its stack, F800h-FFEFh the
;              output buffer; the program has 0100h-EFFFh (0006h = F000h, the
;              BDOS's jump, the lowest byte of it); the OUTPUT descriptor is
;              at BFF0h, where the controller reads it.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
SzStackTop   EQU 0xF800
SzBuf        EQU 0xF800
SzBufEnd     EQU 0xFFF0
SzDesc       EQU 0xBFF0
SzHeadAt     EQU 0xF3F0
SzCpmLeft    EQU 0xF3F2        ; message bytes left to read, and where
SzCpmAt      EQU 0xF3F3
SzCpmCr      EQU 0xF3F5        ; 1: the CR after the message is still to come
SzMsg        EQU 0xF380
SzLocal      EQU 0x74FD
SzLocalData  EQU 0x75FD

SzCpmBdosJump:
    JP SzCpmBdos                  ; F000h: 0006h points here
SzCpmEntry:                       ; F003h: NAME.SZ's 0000h jumps here
    LD SP,SzStackTop
    LD HL,SzBuf
    LD (SzHeadAt),HL
    XOR A
    LD (SzDesc+4),A
    LD (SzDesc+5),A
    LD (SzCpmLeft),A
    LD (SzCpmCr),A
    LD (0x0003),A                 ; IOBYTE, drive
    LD (0x0004),A
    LD (0x0080),A                 ; no command tail
    LD (0x0081),A
    LD A,0xC3
    LD (0x0000),A
    LD HL,SzCpmWboot
    LD (0x0001),HL
    LD (0x0005),A
    LD HL,SzCpmBdosJump
    LD (0x0006),HL
    LD HL,0x005C                  ; empty FCBs
    LD B,36
SzCpmFcbs:
    LD (HL),0
    INC HL
    DJNZ SzCpmFcbs
    LD HL,0x005D
    LD B,11
SzCpmFcbBlank:
    LD (HL),' '
    INC HL
    DJNZ SzCpmFcbBlank
    LD SP,0xF000
    LD HL,0x0000                  ; RET from the program: the end
    PUSH HL
    JP 0x0100

; The BIOS jump table: 0001h points at WBOOT.
SzCpmBios:
    JP SzCpmEnd0                  ; BOOT
SzCpmWboot:
    JP SzCpmEnd0                  ; WBOOT: the program ended
    JP SzCpmNoKey                 ; CONST: see SzCpmNoKey
    JP SzCpmConin                 ; CONIN
    JP SzCpmConout                ; CONOUT
    JP SzCpmNone                  ; LIST
    JP SzCpmNone                  ; PUNCH
    JP SzCpmEof                   ; READER
    JP SzCpmNone                  ; HOME
    JP SzCpmZero                  ; SELDSK: no drive
    JP SzCpmNone                  ; SETTRK
    JP SzCpmNone                  ; SETSEC
    JP SzCpmNone                  ; SETDMA
    JP SzCpmOne                   ; READ: an error
    JP SzCpmOne                   ; WRITE: an error
    JP SzCpmZero                  ; LISTST
    JP SzCpmNone                  ; SECTRAN

; The BIOS's CONST answers "nothing typed" always: Turbo Pascal looks at it
; between the characters it writes, for ^C, and takes away whatever was
; typed, so a message would be lost before Readln reads it. A program reads
; messages with Read/Readln (CONIN), or asks the BDOS (11, 6), which knows.
SzCpmNoKey:
    XOR A
    RET
SzCpmEnd0:
    LD A,(SzDesc+5)               ; the status 117 gave, else 0
    JP SzExit
SzCpmNone:
    RET
SzCpmZero:
    XOR A
    LD H,A
    LD L,A
    RET
SzCpmOne:
    LD A,1
    RET
SzCpmEof:
    LD A,0x1A
    RET

; CONOUT: C to the output; a CR is dropped (a line ends with LF).
SzCpmConout:
    LD A,C
    CP 13
    RET Z
    JP SzPutc

; CONST: FFh when there is something to read. Keeps BC, DE, HL.
SzCpmConst:
    PUSH BC
    PUSH DE
    PUSH HL
    LD A,(SzCpmLeft)
    LD HL,SzCpmCr
    OR (HL)
    JR NZ,SzCpmReady
    CALL SzPoll
    LD A,0
    JR Z,SzCpmConstDone
    LD A,B
    CALL SzCpmTake
SzCpmReady:
    LD A,0xFF
SzCpmConstDone:
    POP HL
    POP DE
    POP BC
    RET

; CONIN: the next character of the message; CR after its last one; a new
; message is waited for (parked) when there is none.
SzCpmConin:
    PUSH BC
    PUSH DE
    PUSH HL
SzCpmConinNext:
    LD A,(SzCpmLeft)
    OR A
    JR NZ,SzCpmNext
    LD A,(SzCpmCr)
    OR A
    JR NZ,SzCpmGiveCr
    CALL SzRecv
    LD A,B
    CALL SzCpmTake
    JR SzCpmConinNext
SzCpmNext:
    DEC A
    LD (SzCpmLeft),A
    LD HL,(SzCpmAt)
    LD A,(HL)
    INC HL
    LD (SzCpmAt),HL
    JR SzCpmConinDone
SzCpmGiveCr:
    XOR A
    LD (SzCpmCr),A
    LD A,13
SzCpmConinDone:
    POP HL
    POP DE
    POP BC
    RET
; SzCpmTake: the message at HL, A bytes, is what CONIN gives next.
SzCpmTake:
    LD (SzCpmAt),HL
    LD (SzCpmLeft),A
    LD A,1
    LD (SzCpmCr),A
    RET

; The BDOS: the console calls; a disk call answers an error.
SzCpmBdos:
    LD A,C
    OR A
    JP Z,SzCpmEnd0
    CP 1
    JR Z,SzCpmBdos1
    CP 2
    JR Z,SzCpmBdos2
    CP 6
    JR Z,SzCpmBdos6
    CP 9
    JR Z,SzCpmBdos9
    CP 10
    JR Z,SzCpmBdos10
    CP 11
    JR Z,SzCpmBdos11
    CP 12
    JR Z,SzCpmBdos12
    CP 117
    JR Z,SzCpmBdos117
    LD A,0xFF
    LD H,A
    LD L,A
    RET
SzCpmBdos1:
    CALL SzCpmConin
    PUSH AF
    LD C,A
    CALL SzCpmConout
    POP AF
    LD L,A
    RET
SzCpmBdos2:
    LD C,E
    JP SzCpmConout
SzCpmBdos6:
    LD A,E
    CP 0xFE
    JR C,SzCpmBdos2
    CALL SzCpmConst
    OR A
    RET Z
    JP SzCpmConin
SzCpmBdos9:
    LD A,(DE)
    CP '$'
    RET Z
    PUSH DE
    LD C,A
    CALL SzCpmConout
    POP DE
    INC DE
    JR SzCpmBdos9
; 10: a line into the buffer at DE (its size first, then the count): the
; next message, cut to fit.
SzCpmBdos10:
    PUSH DE
    INC DE
    INC DE
    LD B,0
SzCpmLine:
    CALL SzCpmConin
    CP 13
    JR Z,SzCpmLineEnd
    POP HL
    PUSH HL
    LD C,A
    LD A,B
    CP (HL)
    JR NC,SzCpmLine               ; full: the rest is dropped
    LD A,C
    LD (DE),A
    INC DE
    INC B
    JR SzCpmLine
SzCpmLineEnd:
    POP HL
    INC HL
    LD (HL),B
    RET
SzCpmBdos11:
    CALL SzCpmConst
    LD L,A
    RET
SzCpmBdos12:
    LD HL,0x0022
    LD A,L
    RET
; CP/M 2.9's 117, the program's status: kept as the exit code.
SzCpmBdos117:
    LD A,E
    LD (SzDesc+5),A
    XOR A
    RET

    INCLUDE "szrtlib.inc"
