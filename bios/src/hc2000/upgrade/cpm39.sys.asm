; ===========================================================================
; cpm39.sys.asm -- CP/M 3.9's common stub and its page (hc2000-cpm39)
;
; What it is:  what CP/M 3.9 adds to the nonbanked CP/M 3.1 system, in one
;              assembly with two parts:
;              - the common stub, between DRI's BDOS and the BIOS
;                (StubLowBase..StubLowLimit-1) and above the BIOS's end
;                (cpm3.bios.asm's Cpm39StubBase up to the BOOT block): the
;                BDOS's entry in page zero comes here first. Calls 112-121
;                go to the page; while a pipe runs, console calls are
;                captured or fed as CP/M 2.9 does (bdos.pipe.inc);
;                everything else goes straight on to DRI's BDOS. It also
;                keeps the time limit's interrupt vector, handler and data,
;                and the CONOUT hook that captures what a program hands the
;                BIOS itself.
;              - the page (BdosPage in the 8000h-BFFFh window): CP/M 2.9's
;                calls, by including 2.9's own sources: 115 (bdos.extras.inc),
;                116-120 (cpm29.inc). 116 answers 39h. The cold start copies
;                it from the image into the page once; it outlives warm boots.
; Builds:      part of the CP/M 3.9 system image (Cpm3SystemBuilder with
;              Cpm3Layout.Cpm39Layout): the stub's bytes at their addresses,
;              the page's at BdosPageBase, where the cold start finds them.
; Runs on:     the CP/M 3 workstation (hc2000-v2-cpm3-workstation-v1).
; Provenance:  house code (hc2000-emu) around the CP/M 2.9 sources.
; ===========================================================================
INCLUDE "cpm3.layout.inc"
INCLUDE "cpm39.layout.inc"
ASSERT CPM39
StubPagedBdos   EQU 0
; The CONOUT hook tells the system's writes from a program's by the stack they
; run on, as 2.9's does: here DRI's BDOS's own (CPMBDOS1.ASM's 31-level lstack,
; image offset AEh-EBh, which the BDOS takes at every call) and the stub's own
; (Cpm39Stack), which must be common memory, above the window: the window hides
; the BDOS's stack while a page is in.
StubStack       EQU BdosLoad+0xAE
BdosStackTop    EQU BdosLoad+0xEC
ASSERT BdosLoad+0x20E7 < StubLowBase

; ---------------------------------------------------------------------------
; The stub, below the BIOS.
ORG StubLowBase
ASSERT $ == SystemEntry
    JP StubEntry              ; page zero's BDOS entry jumps here
ASSERT $ == StubWarmAt
    JP StubWarm               ; the BOOT block, at every warm boot
StubEntry:
    LD A,C
    LD (StubFn),A
    LD (StubDe),DE
    LD A,(StubPipeMode)
    OR A
    JR NZ,StubFull
    LD A,C
    CP NoteInFunction
    JP C,BdosEntry
    CP PipeFunction+1
    JP NC,BdosEntry
StubFull:
    LD (StubSp),SP
    LD SP,Cpm39StackTop
    LD A,C
    CP NoteInFunction
    JR C,StubNotPaged
    CP LoadFunction
    JP C,StubPageCall
    JP Z,StubLoadCall
    CP PipeFunction
    JP Z,StubPipeControl
StubNotPaged:
; A fresh stub state (every warm boot) has not read the pipe's mode yet.
    LD A,(StubPipeMode)
    INC A
    CALL Z,StubPipeLoad
    LD A,(StubPipeMode)
    OR A
    JP Z,StubConsole
    DEC A
    JP Z,StubCapture
    DEC A
    JP Z,StubFeed
    JP StubCapture
; StubConsole: on to DRI's BDOS with the caller's registers and stack. What the
; BDOS writes meanwhile (a typed line's echo) runs on its own stack, which the
; CONOUT hook lets through.
StubConsole:
    LD DE,(StubDe)
    LD A,(StubFn)
    LD C,A
    LD SP,(StubSp)
    JP BdosEntry
; StubReturn: HL (StubHl) to the caller, A = L, B = H, on its own stack.
; StubReturnA: A to the caller, H = 0. The shared stub's calls end here.
StubReturn:
    LD HL,(StubHl)
    LD A,L
    LD B,H
    LD SP,(StubSp)
    RET
StubReturnA:
    LD L,A
    LD H,0
    LD (StubHl),HL
    JP StubReturn
; StubWarm: a warm boot's fresh state, as 2.9's stub is copied afresh: the
; pipe's mode read again at the first call, no process dispatcher.
StubWarm:
    LD A,0xFF
    LD (StubPipeMode),A
    LD HL,0
    LD (StubProcHook),HL
    RET

StubSp: DW 0
StubConSp: DW 0
; The time limit's data (the handler is in StubTail).
WatchCount: DW 0
WatchWait:  DB 0
WatchWhy:   DB 0

; StubTail: this image's own common code, which the shared stub places after
; StubText (bdos.stub.inc, StubPagedBdos 0): the time limit's handler and the
; CONOUT hook's stack test.
StubTail MACRO
; The time limit's handler (CP/M 2.9's WatchHandler, in its folder resident):
; the frame interrupt while a command runs under a time limit (118 arms it,
; cpm29.inc). It counts the frames down; at the limit it stops the command
; where it is safe to: in the program's own code (below the BDOS's page, (7))
; at once; in the system at a later frame, or after two seconds still there,
; as waiting for a key or busy (StubWatchClass). Stopping is the interrupt's
; return sent to WatchAbort: the status, then a warm boot. Then the system's
; own handler.
WatchHandler:
    PUSH AF
    PUSH HL
    LD HL,(WatchCount)
    LD A,H
    OR L
    JR Z,WatchChain
    DEC HL
    LD (WatchCount),HL
    LD A,H
    OR L
    JR NZ,WatchChain
    INC HL
    LD (WatchCount),HL
    LD HL,5
    ADD HL,SP
    LD A,(7)
    CP (HL)
    JR Z,WatchSystem
    JR C,WatchSystem
    LD A,WatchTimedOut
WatchStop:
    LD (WatchWhy),A
    LD (HL),WatchAbort/256
    DEC HL
    LD (HL),WatchAbort&0xFF
    XOR A
    LD (WatchCount),A
    JR WatchChain
WatchSystem:
    LD A,(WatchWait)
    INC A
    LD (WatchWait),A
    CP 100
    JR C,WatchChain
    CALL WatchClassAt
    JR WatchStop
WatchChain:
    POP HL
    POP AF
    PUSH HL
    LD HL,(WatchSystemPage*256+0xFF)
    EX (SP),HL
    RET
; On 3.9 the stop can come while the stub has a page in the window (a captured
; character on its way into the pipe, say), and the window covers (0006)'s
; jump at A406: the status goes straight to the stub's entry, whose page call
; maps its own page and closes the window after it.
WatchAbort:
    LD SP,0x0100
    LD A,(WatchWhy)
    LD E,A
    LD C,StatusFunction
    CALL SystemEntry
    JP 0
; StubConSystem: for the CONOUT hook (its HL pushed, so SP + 2 is the stack it
; was called on), NC when that is a system stack: DRI's BDOS's or the stub's
; own; the hook passes the character on. Otherwise a program handed the BIOS
; the character while a capture runs: on 3.9 its stack is under the TPA's
; top, inside the window the pipe's pages come in at, so the character is
; captured here on the stub's own stack, and the call returns straight to
; the program, with BC, DE and HL as they were. Clobbers A (and HL when NC).
StubConSystem:
    LD HL,2-StubStack
    ADD HL,SP
    LD A,H
    OR A
    JR NZ,StubConSystemOwn
    LD A,L
    CP BdosStackTop-StubStack+1
    CCF
    RET NC
StubConSystemOwn:
    LD HL,2-Cpm39Stack
    ADD HL,SP
    LD A,H
    OR A
    JR NZ,StubConProgram
    LD A,L
    CP Cpm39StackTop-Cpm39Stack+1
    CCF
    RET NC
StubConProgram:
    LD (StubConSp),SP
    LD SP,Cpm39StackTop
    PUSH BC
    PUSH DE
    LD A,C
    CALL StubPipePut
    POP DE
    POP BC
    LD SP,(StubConSp)
    POP HL                        ; the hook's return
    POP HL                        ; the HL the hook kept
    RET
ENDM
WatchCountAt   EQU WatchCount
WatchWaitAt    EQU WatchWait
WatchWhyAt     EQU WatchWhy
WatchHandlerAt EQU WatchHandler


; The folder shell's map and search path (16 folders of 16 bytes, 8 drives),
; where the folder tools find them through page zero's FOLD header, outside
; the TPA, as 2.9 keeps them in its folder resident.
    DEFS FolderMapAt-$,0
FolderMap: DEFS 256,0
FolderPath: DEFS 8,0
ASSERT FolderPath == FolderPathAt

; CP/M 2.9's common stub, the part 3.9 shares (StubPagedBdos 0): the page call,
; the window's map and moves, the pipe's state, the watch vector and class, the
; interrupt chain, StubText and the CONOUT hook, whose stack test is
; StubConSystem above.
INCLUDE "../../../../src-library/extended/bios-upgrade/v2/bdos.stub.inc"
ASSERT StubEnd == StubLowLimit

; ---------------------------------------------------------------------------
; The stub above the BIOS's end: the pipe's code (CP/M 2.9's bdos.pipe.inc).
ORG Cpm39StubBase
INCLUDE "../../../../src-library/extended/bios-upgrade/v2/bdos.pipe.inc"
; StubLoadCall: 121, run from the page (Cpm39Load), which returns to the caller
; itself.
StubLoadCall:
    CALL StubOpen
    JP Cpm39Load
Cpm39Stack: DEFS 32,0
Cpm39StackTop:
StubHighEnd:
ASSERT StubHighEnd <= StubHighLimit

; ---------------------------------------------------------------------------
; The page.
ORG BdosPageBase
    DB "CPM39",1
    DEFS BdosExtrasAt-$,0
INCLUDE "../../../../src-library/extended/bios-upgrade/v2/bdos.extras.inc"
ASSERT $ <= BdosExtrasLimit
    DEFS BdosExtrasLimit-$,0
INCLUDE "../../../../src-library/extended/bios-upgrade/v2/cpm29.inc"
ASSERT $ <= Cpm29Limit
    DEFS Cpm29Limit-$,0
; Call 121: the X4 card's glue for Turbo Pascal and MBASIC, placed under the
; TPA's top (cpm39.layout.inc's X4TpAt, X4MbAt).
INCLUDE "../../../../src-library/extended/bios-upgrade/v2/x4load.inc"
; Cpm39Load: call 121 on 3.9. X4Load puts the glue at X4TpAt or X4MbAt, which
; on 3.9 are under the window (the TPA's top, A180h-A3FFh): its copy of the
; glue lands in the page at those addresses, while its patches (in the
; program's code, under 8000h) and (0006h) land where they belong. So the glue
; goes on from the page to the TPA, in pieces of up to 256 bytes through
; StubText, the window closed for each (StubMove), as the shell's note does.
; Then the call's return: HL (0 none, 1 Turbo Pascal's glue, 2 MBASIC's) to
; the caller, through StubReturn with the window closed.
Cpm39Load:
    CALL X4Load
    LD (StubHl),HL
    LD A,L
    LD HL,X4TpAt
    LD BC,X4GlueLimit-X4TpAt
    DEC A
    JR Z,Cpm39GlueOut
    LD HL,X4MbAt
    LD BC,X4GlueLimit-X4MbAt
    DEC A
    JR NZ,Cpm39LoadDone
Cpm39GlueOut:
    PUSH BC                       ; the bytes left
    LD A,B
    OR A
    JR Z,Cpm39GluePiece
    LD BC,256
Cpm39GluePiece:
    PUSH HL                       ; the piece's address, in the page and the TPA
    PUSH BC                       ; its length
    LD DE,StubText
    LDIR
    POP BC
    POP DE
    PUSH DE
    PUSH BC
    LD HL,StubText
    CALL StubMove
    POP BC
    POP HL
    ADD HL,BC                     ; the next piece's address
    EX (SP),HL                    ; the bytes left, the address kept
    OR A
    SBC HL,BC
    LD B,H
    LD C,L
    POP HL
    LD A,B
    OR C
    JR NZ,Cpm39GlueOut
Cpm39LoadDone:
    LD HL,StubReturn
    PUSH HL
    JP StubClose
PageEnd:
ASSERT PageEnd <= X4Limit
