; ===========================================================================
; szrt.inc -- a side process's runtime on a side Z80 (hc2000-side-processes)
;
; What it is:  the unit half of a side process (NAME.SZ). A process INCLUDEs it
;              first, so its entry is the image's 0000 (job ABI v1), and
;              defines main. The runtime sets the stack, calls main and, when
;              main returns, ends the process with exit code 0. Output goes
;              through a buffer that is delivered to the process's page on the
;              main side (the controller's OUTPUT, 74FD = 8) at each line end,
;              when the buffer is full, on SzFlush and at the end; messages
;              from the main side come through the unit's mailbox.
; Builds:      nothing on its own; included by side processes (proc/*.asm).
; Runs on:     a compute unit (side Z80) of the X5 expansion, attached to a
;              process page by the main side's process manager (CP/M 2.9 call
;              120, SPAWN). A unit that is not attached runs the same; its
;              output just goes nowhere.
; Interface:   main: called with nothing; may clobber every register.
;              SzPutc: A to the output. Keeps BC, DE, HL.
;              SzPuts: the zero-ended text at HL. Out: HL past it. Keeps BC, DE.
;              SzWrite: BC bytes from HL. Keeps DE.
;              SzFlush: what the buffer holds, delivered now. Keeps all but AF.
;              SzRecv: waits (parked, costing nothing) for the next message;
;                HL = its bytes, B = how many (0-64). Flushes first.
;              SzPoll: the same without waiting: Z when there is none.
;              SzExit: A = exit code; delivers the rest, ends the process.
;              Memory: the program below SzStack (B000h); stack B000-B7FF;
;              output buffer B800-BFEF; the OUTPUT descriptor BFF0-BFF7;
;              C000 up is the exchange (unused).
; Provenance:  house code (hc2000-emu).
; ===========================================================================
SzStack      EQU 0xB000
SzStackTop   EQU 0xB800
SzBuf        EQU 0xB800
SzBufEnd     EQU 0xBFF0
SzDesc       EQU 0xBFF0        ; span address, span length, flags, exit code
SzHeadAt     EQU 0xBFF8        ; the buffer's next free byte
SzMsg        EQU 0xAF00        ; the last message's 73-byte frame (below the stack)
SzLocal      EQU 0x74FD        ; the unit's mailbox control and status
SzLocalData  EQU 0x75FD

    ORG 0x0000
SzEntry:
    LD SP,SzStackTop
    LD HL,SzBuf
    LD (SzHeadAt),HL
    XOR A
    LD (SzDesc+4),A
    LD (SzDesc+5),A
    CALL main
    XOR A
    JP SzExit

    INCLUDE "szrtlib.inc"
