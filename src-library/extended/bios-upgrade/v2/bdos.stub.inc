; ===========================================================================
; bdos.stub.inc -- the common half of the paged BDOS (system v2)
;
; What it is:  what stays in common memory when the BDOS runs from a paged
;              page (hc2000-v2-system, doc design): the entry the BDOS vector
;              reaches, the gate the BDOS's BIOS calls and warm boot go
;              through, and the bounce areas. The window (0x8000-0xBFFF)
;              shows the BDOS's page while BDOS code runs, which hides the
;              caller's 0x8000-0xBFFF; so whatever the BDOS reads or writes
;              of the caller's memory crosses here with the window closed:
;              the FCB of the file functions, the string of 9, the line of
;              10, the directory record 17/18 put in the DMA. Interrupts
;              stay as they are: the ROM's handler closes the window while
;              it runs and reopens it, and every stack here is common.
; Builds:      assembled into BDOS.SYS (bdos.sys.asm) for StubBase, stored in
;              the page after the BDOS, and copied to StubBase by the boot hook
;              at every boot.
; Interface:   StubEntry (= StubBase): the BDOS, C = function, DE = its
;              parameter; returns A = L, B = H, HL as the BDOS does.
;              BdosGateXXXX: the BIOS entry 0xXXXX for the BDOS; BdosGate0000:
;              the warm boot. BdosDirToUser: DE = directory record, HL = DMA.
; Provenance:  house code (hc2000-emu).
; ===========================================================================

StubEntry:
    LD (StubSp),SP
    LD SP,StubStackTop
    LD (StubDe),DE
    LD A,C
    LD (StubFn),A
; The pipe: its control call, then console calls while a command's output is
; captured or its input fed (StubCapture, StubFeed).
    CP PipeFunction
    JP Z,StubPipeControl
    CP PipeFunction+1
    JP Z,StubPipeNoteIn
    CP PipeFunction+2
    JP Z,StubPipeNoteOut
    CP VideoFunction
    JP Z,StubVideo
; A fresh copy of the stub (every boot) has not read the pipe's mode yet.
    LD A,(StubPipeMode)
    INC A
    CALL Z,StubPipeLoad
    LD A,(StubPipeMode)
    OR A
    JP Z,StubConsole
    DEC A
    JP Z,StubCapture
    JP StubFeed
StubConsole:
    LD DE,(StubDe)
    LD A,(StubFn)
    LD C,A
    CP 9
    JP Z,StubPrint
    CP 10
    JP Z,StubLine
; The file functions with an FCB: 15-17, 19-23 and 30 use 33 bytes, 33-36 and
; 40 use 36 (the random record). 17 keeps its own copy for the 18s after it.
    LD B,0
    CP 15
    JR C,StubPlain
    CP 24
    JR C,StubFcbSequential
    CP 30
    JR Z,StubFcbSequential
    CP 33
    JR C,StubPlain
    CP 37
    JR C,StubFcbRandom
    CP 40
    JR NZ,StubPlain
StubFcbRandom:
    LD B,36
    JR StubFcb
StubFcbSequential:
    CP 18
    JR Z,StubPlain
    LD B,33
StubFcb:
    LD A,B
    LD (StubFcbLength),A
    LD HL,(StubDe)
    LD DE,StubFcbCopy
    LD A,(StubFn)
    CP 17
    JR NZ,StubFcbIn
    LD DE,StubSearchCopy
StubFcbIn:
    PUSH DE
    LD BC,36
    LDIR
    POP DE
    LD A,(StubFn)
    LD C,A
    CALL StubPaged
    LD (StubHl),HL
    LD A,(StubFn)
    CP 17
    JP Z,StubReturn
    LD A,(StubFcbLength)
    LD C,A
    LD B,0
    LD HL,StubFcbCopy
    LD DE,(StubDe)
    LDIR
    JP StubReturn
StubPlain:
    LD DE,(StubDe)
    LD A,(StubFn)
    LD C,A
    CALL StubPaged
    LD (StubHl),HL
StubReturn:
    LD HL,(StubHl)
    LD A,L
    LD B,H
    LD SP,(StubSp)
    RET
; StubVideo: 115, the X2 VGA console's mode, run from the BDOS's page
; (BdosVideo, bdos.sys.asm) as the BDOS is.
StubVideo:
    CALL StubOpen
    LD DE,(StubDe)
    CALL BdosVideo
    PUSH AF
    CALL StubClose
    POP AF
    JR StubReturnA
; StubReturnA: return A (H = 0), as the console calls do.
StubReturnA:
    LD L,A
    LD H,0
    LD (StubHl),HL
    JP StubReturn

; StubPrint: 9, the string up to "$", through the BDOS in pieces of up to
; 127 characters, each ended with a "$".
StubPrint:
    LD HL,(StubDe)
StubPrintPiece:
    LD DE,StubText
    LD B,127
StubPrintCopy:
    LD A,(HL)
    LD (DE),A
    INC HL
    INC DE
    CP '$'
    JR Z,StubPrintLast
    DJNZ StubPrintCopy
    LD A,'$'
    LD (DE),A
    PUSH HL
    LD DE,StubText
    LD C,9
    CALL StubPaged
    POP HL
    JR StubPrintPiece
StubPrintLast:
    LD DE,StubText
    LD C,9
    CALL StubPaged
    LD (StubHl),HL
    JP StubReturn

; StubLine: 10, the caller's buffer (its size, the count, the characters) in
; and out.
StubLine:
    LD HL,(StubDe)
    LD C,(HL)
    LD B,0
    INC BC
    INC BC
    LD (StubLineLength),BC
    LD DE,StubText
    LDIR
    LD DE,StubText
    LD C,10
    CALL StubPaged
    LD (StubHl),HL
    LD BC,(StubLineLength)
    LD HL,StubText
    LD DE,(StubDe)
    LDIR
    JP StubReturn

; StubPaged: the BDOS in its page, C = function, DE = parameter (common).
; Returns A and HL; the window is closed again.
StubPaged:
    PUSH BC
    PUSH DE
    CALL StubOpen
    POP DE
    POP BC
    CALL BdosBase
    PUSH AF
    PUSH HL
    CALL StubClose
    POP HL
    POP AF
    RET

; StubOpen: the BDOS's page in the window. StubMap: page HL in the window.
; StubClose: the window closed. They clobber A and BC only.
StubOpen:
    PUSH HL
    LD HL,BdosPage
    CALL StubMap
    POP HL
    RET
StubMap:
    LD BC,0x7EFD
    OUT (C),L
    LD B,0x7D
    OUT (C),H
    LD B,0x7C
    LD A,1
    OUT (C),A
    RET
StubClose:
    LD BC,0x7CFD
    XOR A
    OUT (C),A
    RET

; The BIOS for the BDOS: each entry names its BIOS address; StubBios closes the
; window, calls it with the BDOS's registers, and reopens the window keeping
; what the BIOS returns in A, HL and the flags.
BdosGateD306:
    PUSH HL
    LD HL,0xD306
    JR StubBios
BdosGateD309:
    PUSH HL
    LD HL,0xD309
    JR StubBios
BdosGateD30C:
    PUSH HL
    LD HL,0xD30C
    JR StubBios
BdosGateD30F:
    PUSH HL
    LD HL,0xD30F
    JR StubBios
BdosGateD315:
    PUSH HL
    LD HL,0xD315
    JR StubBios
BdosGateD318:
    PUSH HL
    LD HL,0xD318
    JR StubBios
BdosGateD31B:
    PUSH HL
    LD HL,0xD31B
    JR StubBios
BdosGateD31E:
    PUSH HL
    LD HL,0xD31E
    JR StubBios
BdosGateD321:
    PUSH HL
    LD HL,0xD321
    JR StubBios
BdosGateD324:
    PUSH HL
    LD HL,0xD324
    JR StubBios
BdosGateD327:
    PUSH HL
    LD HL,0xD327
    JR StubBios
BdosGateD32A:
    PUSH HL
    LD HL,0xD32A
    JR StubBios
BdosGateD330:
    PUSH HL
    LD HL,0xD330
    JR StubBios
BdosGateD333:
    PUSH HL
    LD HL,0xD333
StubBios:
    LD (StubBiosTarget),HL
    POP HL
    PUSH AF
    PUSH BC
    CALL StubClose
    POP BC
    POP AF
    CALL StubBiosCall
    PUSH AF
    PUSH BC
    CALL StubOpen
    POP BC
    POP AF
    RET
StubBiosCall:
    PUSH HL
    LD HL,(StubBiosTarget)
    EX (SP),HL
    RET

; BdosGate0000: the warm boot, with the window closed first.
BdosGate0000:
    CALL StubClose
    JP 0x0000

; StubMove: BC bytes from HL to DE with the window closed, so the caller's
; memory the window hides is reached, then the window open again (the
; pointer's calls of 115, run from the page). Clobbers A, BC, DE, HL.
StubMove:
    PUSH BC
    CALL StubClose
    POP BC
    LDIR
    JP StubOpen

; BdosDirToUser: the 128-byte directory record (DE) to the caller's DMA (HL),
; with the window closed, as the BDOS's move would.
BdosDirToUser:
    PUSH HL
    PUSH DE
    CALL StubClose
    POP HL
    POP DE
    LD BC,128
    LDIR
    JP StubOpen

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
    JP NC,StubConsole
StubCaptureE:
    LD A,E
    CALL StubPipePut
    XOR A
    JP StubReturnA
StubCapture9:
    CP 9
    JP NZ,StubConsole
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
;   5 HL = bytes held; 6 A = the mode.
; Calls 113 and 114: the 128-byte note from DE into the pipe, and back to DE.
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
    XOR A
    JP StubReturnA
StubPipeSetMode:
    LD (StubPipeMode),A
    PUSH AF
    LD HL,PipePageFirst
    CALL StubMap
    POP AF
    LD (PipeModeAt),A
    LD HL,'P'
    LD (PipeMagic),HL
    LD (PipeModeAt),A
    LD HL,0
    LD (PipePositionAt),HL
    CP 1
    JR NZ,StubPipeSetDone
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
    LD HL,PipePageFirst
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
StubPipeNoteIn:
    LD HL,(StubDe)
    LD DE,StubText
    LD BC,128
    LDIR
    LD HL,PipePageFirst
    CALL StubMap
    LD HL,StubText
    LD DE,PipeNote
    LD BC,128
    LDIR
    CALL StubClose
    XOR A
    JP StubReturnA
StubPipeNoteOut:
    LD HL,PipePageFirst
    CALL StubMap
    LD HL,PipeNote
    LD DE,StubText
    LD BC,128
    LDIR
    CALL StubClose
    LD HL,StubText
    LD DE,(StubDe)
    LD BC,128
    LDIR
    XOR A
    JP StubReturnA

; StubPipeLoad: the mode from the pipe's header ("P" first), else off.
StubPipeLoad:
    LD HL,PipePageFirst
    CALL StubMap
    LD A,(PipeMagic)
    CP 'P'
    LD A,(PipeModeAt)
    JR Z,StubPipeLoaded
    XOR A
StubPipeLoaded:
    LD (StubPipeMode),A
    JP StubClose

; StubPipePut: A to the end of the pipe, if it has room. StubPipeGet: A = the
; next byte fed, 0x1A and B = 1 at the end (else B = 0). The window ends
; closed; both clobber everything but the stack.
StubPipePut:
    LD (StubPipeByte),A
    LD HL,PipePageFirst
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
    LD HL,PipePageFirst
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
; StubPipeAt: HL = data byte HL's address, with its page in the window.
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
    LD DE,PipePageFirst
    ADD HL,DE
    CALL StubMap
    POP HL
    LD A,H
    AND 0x3F
    OR 0x80
    LD H,A
    RET

; State, bounces and stacks.
StubSp: DW 0
StubDe: DW 0
StubHl: DW 0
StubBiosTarget: DW 0
StubLineLength: DW 0
StubFn: DB 0
StubPipeMode: DB 0xFF
StubPipeByte: DB 0
StubFcbLength: DB 0
StubFcbCopy: DEFS 36,0
StubSearchCopy: DEFS 36,0
StubText: DEFS 258,0
StubStack: DEFS 32,0
StubStackTop:
BdosStack: DEFS 64,0
BdosStackTop:
StubEnd:
