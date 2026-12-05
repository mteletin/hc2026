; ===========================================================================
; bdos.pipe.inc -- the pipe's code in the BDOS's common stub
;
; What it is:  CP/M 2.9's pipe (v2.layout.inc, hc2000-cpm-29): a command's
;              console output captured into paged RAM, or its console input
;              fed from there, across the warm boot that ends it; and the
;              control call that sets it (StubCapture through StubPipeAt).
; Builds:      no bytes on its own: bdos.stub.inc includes it for CP/M 2.9's
;              BDOS.SYS (StubPagedBdos); CP/M 3.9's image (hc2000-cpm39)
;              includes it itself, above its BIOS.
; Interface:   StubCapture and StubFeed (a console call while the pipe runs,
;              C in StubFn, DE in StubDe), StubPipeControl (the pipe's control
;              call, E = what), StubPipeLoad, StubPipePut, StubPipeGet; it
;              uses StubConsole, StubReturnA, StubMap, StubClose, the pipe's
;              state (StubPipeMode, StubPipeSel, StubPipeByte, StubRun) and
;              the layout's Pipe* names.
; Provenance:  house code (hc2000-emu), moved here from bdos.stub.inc
;              unchanged.
; ===========================================================================
; ---------------------------------------------------------------------------
; The pipe (v2.layout.inc): a command's console output captured into paged
; RAM, or its console input fed from there, across the warm boot that ends it.
; While capturing, output calls (2, 6 with E below FE, 9) go to the buffer;
; while feeding, input calls (1, 6 with FF or FE, 10, 11) come from it, and
; its end reads as ^Z. Everything else goes to the BDOS as usual.
StubCapture:
    LD A,(StubFn)
    CP 2
    JR Z,StubCaptureE
    CP 6
    JR NZ,StubCapture9
    LD A,E
    CP 0xFE
    JR NC,StubCaptureOther
StubCaptureE:
    LD A,E
    CALL StubPipePut
    XOR A
    JP StubReturnA
StubCapture9:
    CP 9
    JR Z,StubCapture9Text
; Not an output call: fed in mode 3, else the BDOS's own.
StubCaptureOther:
    LD A,(StubPipeMode)
    CP 3
    JP NZ,StubConsole
    JR StubFeed
StubCapture9Text:
    LD HL,(StubDe)
StubCaptureString:
    LD A,(HL)
    CP '$'
    JR Z,StubCaptured
    PUSH HL
    CALL StubPipePut
    POP HL
    INC HL
    JR StubCaptureString
StubCaptured:
    XOR A
    JP StubReturnA

StubFeed:
    LD A,(StubFn)
    CP 1
    JR Z,StubFeedChar
    CP 11
    JR Z,StubFeedReady
    CP 10
    JR Z,StubFeedLine
    CP 6
    JP NZ,StubConsole
    LD A,E
    CP 0xFF
    JR Z,StubFeedChar
    CP 0xFE
    JP NZ,StubConsole
; Status: always ready, so a program waiting for input reads its ^Z at the end.
StubFeedReady:
    LD A,0xFF
    JP StubReturnA
StubFeedChar:
    CALL StubPipeGet
    JP StubReturnA
; 10: up to the buffer's size, ended by CR or LF (not stored) or the pipe's end.
StubFeedLine:
    LD HL,(StubDe)
    LD B,(HL)
    INC HL
    PUSH HL
    INC HL
    LD C,0
StubFeedLineNext:
    LD A,C
    CP B
    JR NC,StubFeedLineDone
    PUSH HL
    PUSH BC
    CALL StubPipeGet
    POP BC
    POP HL
    CP 0x1A
    JR Z,StubFeedLineDone
    CP 13
    JR Z,StubFeedLineDone
    CP 10
    JR Z,StubFeedLineDone
    LD (HL),A
    INC HL
    INC C
    JR StubFeedLineNext
StubFeedLineDone:
    POP HL
    LD (HL),C
    XOR A
    JP StubReturnA

; StubPipeControl: call 112, E = what:
;   0 off; 1 capture from empty; 2 feed from the start of what is held;
;   3 the next byte for the shell (A, H = 1 at the end); 4 append D;
;   5 HL = bytes held; 6 A = the mode; (CP/M 2.9) 7 capture from empty and
;   feed from the start at once; 8 D = the runs' roles (PipeSelAt). Capturing
;   and holding work on the capturing run, feeding and 3 on the feeding one.
; Calls 113 and 114, the 128-byte note from DE and back to DE, run from the
; BDOS's page (cpm29.inc), where the note is kept.
StubPipeControl:
    LD A,E
    CP 3
    JR C,StubPipeSetMode
    JR Z,StubPipeNext
    CP 4
    JR Z,StubPipeAppend
    CP 5
    JR Z,StubPipeLength
    CP 6
    JR Z,StubPipeMode6
    CP 8
    JR Z,StubPipeRoles
    LD A,3
    JR C,StubPipeSetMode
    XOR A
    JP StubReturnA
StubPipeRoles:
    LD A,D
    LD (StubPipeSel),A
    LD A,(StubPipeMode)
; The mode and the roles into the header; the feeding run from its start, the
; capturing run emptied when the mode captures.
StubPipeSetMode:
    LD (StubPipeMode),A
    LD HL,PipePageFirst
    CALL StubMap
    LD HL,'P'
    LD (PipeMagic),HL
    LD A,(StubPipeMode)
    LD (PipeModeAt),A
    LD A,(StubPipeSel)
    LD (PipeSelAt),A
    CALL StubFeedBase
    CALL StubMap
    LD HL,0
    LD (PipePositionAt),HL
    LD A,(StubPipeMode)
    RRCA
    JR NC,StubPipeSetDone
    CALL StubCapBase
    CALL StubMap
    LD HL,0
    LD (PipeLengthAt),HL
StubPipeSetDone:
    CALL StubClose
    XOR A
    JP StubReturnA
StubPipeNext:
    CALL StubPipeGet
    LD L,A
    LD H,B
    LD (StubHl),HL
    JP StubReturn
StubPipeAppend:
    LD A,D
    CALL StubPipePut
    XOR A
    JP StubReturnA
StubPipeLength:
    CALL StubCapBase
    CALL StubMap
    LD HL,(PipeLengthAt)
    LD (StubHl),HL
    CALL StubClose
    JP StubReturn
StubPipeMode6:
    LD A,(StubPipeMode)
    INC A
    CALL Z,StubPipeLoad
    LD A,(StubPipeMode)
    JP StubReturnA
; StubPipeLoad: the mode from the pipe's header ("P" first), else off.
StubPipeLoad:
    LD HL,PipePageFirst
    CALL StubMap
    LD HL,(PipeModeAt)
    LD A,(PipeSelAt)
    LD H,A
    LD A,(PipeMagic)
    CP 'P'
    JR Z,StubPipeLoaded
    LD HL,0
StubPipeLoaded:
    LD (StubPipeMode),HL
    JP StubClose

; StubPipePut: A to the end of the pipe, if it has room. StubPipeGet: A = the
; next byte fed, 0x1A and B = 1 at the end (else B = 0). The window ends
; closed; both clobber everything but the stack.
StubPipePut:
    LD (StubPipeByte),A
    CALL StubCapBase
    LD (StubRun),HL
    CALL StubMap
    LD HL,(PipeLengthAt)
    LD DE,PipeLimit
    OR A
    SBC HL,DE
    JP NC,StubClose
    ADD HL,DE
    PUSH HL
    INC HL
    LD (PipeLengthAt),HL
    POP HL
    CALL StubPipeAt
    LD A,(StubPipeByte)
    LD (HL),A
    JP StubClose
StubPipeGet:
    CALL StubFeedBase
    LD (StubRun),HL
    CALL StubMap
    LD HL,(PipePositionAt)
    LD DE,(PipeLengthAt)
    OR A
    SBC HL,DE
    JR NC,StubPipeEnd
    ADD HL,DE
    PUSH HL
    INC HL
    LD (PipePositionAt),HL
    POP HL
    CALL StubPipeAt
    LD A,(HL)
    LD (StubPipeByte),A
    CALL StubClose
    LD A,(StubPipeByte)
    LD B,0
    RET
StubPipeEnd:
    CALL StubClose
    LD A,0x1A
    LD B,1
    RET
; StubCapBase / StubFeedBase: HL = the first page of the run that captures /
; feeds (StubPipeSel). Clobbers A.
StubFeedBase:
    LD A,(StubPipeSel)
    RRCA
    JR StubRunBase
StubCapBase:
    LD A,(StubPipeSel)
StubRunBase:
    LD HL,PipePageFirst
    RRCA
    RET NC
    LD L,PipePageSecond&0xFF
    RET
; StubPipeAt: HL = data byte HL's address in the run at StubRun, with its page
; in the window.
StubPipeAt:
    LD DE,PipeData
    ADD HL,DE
    PUSH HL
    LD A,H
    RLCA
    RLCA
    AND 3
    LD L,A
    LD H,0
    LD DE,(StubRun)
    ADD HL,DE
    CALL StubMap
    POP HL
    LD A,H
    AND 0x3F
    OR 0x80
    LD H,A
    RET
