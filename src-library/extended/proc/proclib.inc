; ===========================================================================
; proclib.inc -- side processes, the main side (hc2000-side-processes)
;
; What it is:  what a CP/M program on the main Z80 calls to run, watch, feed
;              and stop side processes (NAME.SZ, see szrt.inc), and to
;              have their output handed to a procedure of its own from the
;              interrupt. It keeps the process table in paged RAM (page 960,
;              one entry per side unit) and talks to the expansion controller
;              itself; CP/M 2.9's call 120 only sets its dispatcher.
; Builds:      nothing on its own; included by PROC.COM and by programs.
; Runs on:     the extended HC2000's full workstation (CP/M 2.9, the X5
;              controller). Everything here and the buffers it is given must be
;              below 8000h: the process pages are seen through the window at
;              8000h-BFFFh, which hides what the program has there meanwhile.
; Interface:   each clobbers AF, BC, DE, HL unless it says; IX, IY are kept.
;              ProcSpawn: DE = an FCB of NAME.SZ (unopened), HL = the 11-byte
;                name to show. Out: CF=0, A = pid, E = unit; CF=1, A = why
;                (ProcNoX5, ProcNoFile, ProcNoUnit, ProcRefused).
;              ProcKill: A = pid. CF=1 when there is none.
;              ProcRead: A = pid, HL = buffer, BC = room. Out: BC = the bytes
;                taken; CF=1 when there is no such process.
;              ProcSend: A = pid, HL = bytes, B = count (1-64). CF=1 refused.
;              ProcState: A = unit 1-16. Out: CF=1 for no process there,
;                else HL = ProcInfo: state, pid, name (11), exit code, flags
;                (bit 0 waiting for a message), bytes waiting (u16), bytes
;                delivered (u32), run time in seconds (u16).
;              ProcClock: every process's run time brought up to now (row
;                verb 12): before ProcState, for PS.
;              ProcFind: A = pid. Out: CF=0 and A = its unit, or CF=1.
;              ProcOnOutput: HL = the program's handler (0 for none), DE = a
;                buffer, BC = its size (1-16368). From then on, at each
;                interrupt that brings output, the handler is called with A =
;                the pid, HL = the buffer, BC = the bytes in it (at least 1),
;                interrupts off, the window closed, on the interrupted stack.
;                It must be short, keep IX, IY and the second registers, call
;                no BDOS and no BIOS, and leave the paging ports alone. A warm
;                boot forgets it.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
ProcTablePageNo EQU 960           ; the table; unit n's output page is 960 + n (above the X3's sample pages)
ProcWindow      EQU 0x8000
ProcRing        EQU 16368          ; an output page's ring (16 KiB less its header)
ProcCall        EQU 120            ; CP/M 2.9: DE = the process dispatcher
; The table page: 'P', the last pid; entry n (unit n) at 64 * n.
PtMagic         EQU 0
PtLastPid       EQU 1
PeState         EQU 0              ; 0 free, 1 running, 2 ended, 3 killed
PePid           EQU 1
PeName          EQU 2              ; 11 bytes
PeFlags         EQU 13             ; bit 0 its output goes to the file at PeFcb
PeFcb           EQU 16             ; 36 bytes
; An output page's header (the controller keeps all but the tail).
PoState         EQU 0x8001
PoHead          EQU 0x8002
PoTail          EQU 0x8004
PoExit          EQU 0x8006
PoFlags         EQU 0x8007
PoTotal         EQU 0x8008
PoTime          EQU 0x800C            ; its run time, seconds of machine time
PoData          EQU 0x8010
; Why a spawn failed.
ProcNoX5        EQU 1
ProcNoFile      EQU 2
ProcNoUnit      EQU 3
ProcRefused     EQU 4

; ---------------------------------------------------------------------------
; Paging: ProcMap maps page HL in the window; ProcClose closes it. A and BC.
ProcMap:
    LD BC,0x7EFD
    OUT (C),L
    LD B,0x7D
    OUT (C),H
    LD B,0x7C
    LD A,1
    OUT (C),A
    RET
ProcClose:
    LD BC,0x7CFD
    XOR A
    OUT (C),A
    RET
; ProcMapTable: the table in the window, set up on its first use.
ProcMapTable:
    LD HL,ProcTablePageNo
    CALL ProcMap
    LD A,(ProcWindow+PtMagic)
    CP 'P'
    RET Z
    LD HL,ProcWindow
    LD DE,ProcWindow+1
    LD (HL),0
    LD BC,64*17-1
    LDIR
    LD A,'P'
    LD (ProcWindow+PtMagic),A
    RET
; ProcEntry: HL = unit A's entry in the mapped table. A kept.
ProcEntry:
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    LD DE,ProcWindow
    ADD HL,DE
    RET
; ProcFind: A = pid -> CF=0, A = unit (1-16), or CF=1. Leaves the window closed.
ProcFind:
    OR A
    SCF
    RET Z
    LD (ProcPid),A
    CALL ProcMapTable
    LD A,16
ProcFindNext:
    PUSH AF
    CALL ProcEntry
    LD A,(HL)
    OR A
    JR Z,ProcFindSkip
    INC HL
    LD A,(ProcPid)
    CP (HL)
    JR Z,ProcFindHit
ProcFindSkip:
    POP AF
    DEC A
    JR NZ,ProcFindNext
    CALL ProcClose
    SCF
    RET
ProcFindHit:
    CALL ProcClose
    POP AF
    OR A
    RET

; ---------------------------------------------------------------------------
; The controller. ProcAsk: one request to unit ProcUnit: A = the operation,
; HL = the payload, BC = its length. QUERY (1) goes with zero epochs, the rest
; with those the last answer gave. Waits for the answer: its header in
; ProcAns, the first 32 bytes of its payload in ProcAnsData; then releases it
; and keeps its epochs. Out: A = the result, Z when accepted.
ProcAsk:
    PUSH HL
    PUSH BC
    CALL ProcBegin
    POP BC
    POP HL
ProcAskBytes:
    LD A,B
    OR C
    JR Z,ProcAskSubmit
    LD A,(HL)
    INC HL
    PUSH BC
    LD BC,0x78FD
    OUT (C),A
    POP BC
    DEC BC
    JR ProcAskBytes
ProcAskSubmit:
    JP ProcSubmit
; ProcBegin: A = the operation, BC = the payload's length: selects the unit,
; opens a request and writes its 40-byte header.
ProcBegin:
    LD (ProcReq+1),A
    LD (ProcReq+4),BC
    LD HL,0
    LD (ProcReq+6),HL
    LD HL,(ProcReqId)
    INC HL
    LD (ProcReqId),HL
    LD (ProcReq+8),HL
    LD HL,ProcEpochs
    LD DE,ProcReq+16
    LD BC,24
    CP 1
    JR NZ,ProcBeginEpochs
    LD HL,ProcZero
ProcBeginEpochs:
    LDIR
    LD A,1
    LD (ProcReq),A
    LD A,(ProcUnit)
    LD BC,0x7BFD
    OUT (C),A
    LD B,0x7A
    XOR A
    OUT (C),A
    LD B,0x79
    INC A
    OUT (C),A                     ; begin
    LD HL,ProcReq
    LD E,40
    LD BC,0x78FD
ProcBeginHeader:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC E
    JR NZ,ProcBeginHeader
    RET
; ProcSubmit: submits the request and takes its answer (see ProcAsk).
ProcSubmit:
    LD BC,0x79FD
    LD A,2
    OUT (C),A
ProcSubmitWait:
    LD BC,0x77FD
    IN A,(C)
    AND 2
    JR Z,ProcSubmitWait
    LD HL,ProcAns
    LD E,40
    LD BC,0x78FD
ProcSubmitHeader:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC E
    JR NZ,ProcSubmitHeader
    LD HL,ProcAnsData
    LD E,32
ProcSubmitData:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC E
    JR NZ,ProcSubmitData
    LD BC,0x79FD
    LD A,5
    OUT (C),A                     ; released
    LD HL,ProcAns+16
    LD DE,ProcEpochs
    LD BC,24
    LDIR
    LD A,(ProcAns+1)
    OR A
    RET

; ---------------------------------------------------------------------------
; ProcSpawn (see the interface). The file: a 128-byte header ("HCSZ", the
; format, the runtime, the image's length) and the image; a file without the
; header is all image.
ProcSpawn:
    LD (ProcFcbAt),DE
    LD (ProcNameAt),HL
    LD BC,0x76FD
    IN A,(C)
    CP 1
    LD A,ProcNoX5
    SCF
    RET NZ
    LD DE,ProcRec
    LD C,26
    CALL 5
    LD DE,(ProcFcbAt)
    LD C,15
    CALL 5
    INC A
    LD A,ProcNoFile
    SCF
    RET Z
    LD DE,(ProcFcbAt)
    LD C,35
    CALL 5                        ; the size in records
    LD HL,(ProcFcbAt)
    LD DE,33
    ADD HL,DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL                     ; x 128
    LD (ProcLength),HL
    LD HL,(ProcFcbAt)
    LD DE,32
    ADD HL,DE
    LD (HL),0                     ; read from the first record
    CALL ProcRecord
    LD A,ProcNoFile
    SCF
    RET NZ
    LD HL,(ProcRec)
    LD DE,'H'+'C'*256
    OR A
    SBC HL,DE
    JR NZ,ProcSpawnRaw
    LD HL,(ProcRec+2)
    LD DE,'S'+'Z'*256
    OR A
    SBC HL,DE
    JR NZ,ProcSpawnRaw
    LD HL,(ProcRec+6)
    LD (ProcLength),HL
    LD HL,(ProcRec+16)
    LD (ProcPart2At),HL
    LD HL,(ProcRec+18)
    LD (ProcPart2Length),HL
    CALL ProcRecord               ; the image's first record
    JR ProcSpawnUnit
ProcSpawnRaw:
    LD HL,0
    LD (ProcPart2Length),HL
ProcSpawnUnit:
; A unit: from 16 down, one no process holds and that runs nothing.
    LD A,16
ProcSpawnTry:
    LD (ProcUnit),A
    CALL ProcMapTable
    LD A,(ProcUnit)
    CALL ProcEntry
    LD A,(HL)
    PUSH AF
    CALL ProcClose
    POP AF
    CP 1
    JR Z,ProcSpawnBusy            ; a running process
    LD A,1
    LD HL,0
    LD BC,0
    CALL ProcAsk                  ; QUERY: its lifecycle and epochs
    JR NZ,ProcSpawnBusy
    LD A,(ProcAns+2)
    OR A
    JR Z,ProcSpawnFree            ; reset and stopped
    CP 3
    JR Z,ProcSpawnFree            ; halted
    CP 5
    JR Z,ProcSpawnFree            ; idle after a handover
ProcSpawnBusy:
    LD A,(ProcUnit)
    DEC A
    JR NZ,ProcSpawnTry
    LD A,ProcNoUnit
    SCF
    RET
ProcSpawnFree:
    LD A,2                        ; RESET
    LD BC,0
    CALL ProcAsk
    JP NZ,ProcSpawnRefused
; LOAD at 0000: the image streamed from the file, record by record; then a
; second part (a CP/M program's surroundings at F000h, from TPC /SZ) when
; the header names one.
    LD HL,0
    LD DE,(ProcLength)
    CALL ProcLoad
    JP NZ,ProcSpawnRefused
    LD DE,(ProcPart2Length)
    LD A,D
    OR E
    JR Z,ProcSpawnLoaded
    LD HL,(ProcPart2At)
    CALL ProcLoad
    JP NZ,ProcSpawnRefused
ProcSpawnLoaded:
    LD A,(ProcUnit)
    ADD A,ProcTablePageNo&0xFF
    LD L,A
    LD H,ProcTablePageNo/256
    LD (ProcAttach),HL
    LD A,25                       ; ATTACH to its output page
    LD HL,ProcAttach
    LD BC,2
    CALL ProcAsk
    JP NZ,ProcSpawnRefused
    LD A,7                        ; START
    LD BC,0
    CALL ProcAsk
    JP NZ,ProcSpawnRefused
; The table: a pid, the name, running.
    CALL ProcMapTable
    LD HL,ProcWindow+PtLastPid
ProcSpawnPid:
    INC (HL)
    JR Z,ProcSpawnPid             ; never 0
    LD A,(HL)
    LD (ProcPid),A
    LD A,(ProcUnit)
    CALL ProcEntry
    LD (HL),1
    INC HL
    LD A,(ProcPid)
    LD (HL),A
    INC HL
    EX DE,HL
    LD HL,(ProcNameAt)
    LD BC,11
    LDIR
    XOR A
    LD (DE),A                     ; PeFlags: to the screen
    CALL ProcClose
    LD A,(ProcUnit)
    LD E,A
    LD A,(ProcPid)
    OR A
    RET
ProcSpawnRefused:
    LD A,ProcRefused
    SCF
    RET
; ProcLoad: LOAD at HL the next DE bytes of the file, from the record in
; ProcRec on; a part that ends with a record leaves the next one in ProcRec.
; Z when the unit took it.
ProcLoad:
    LD (ProcLoadHead),HL
    LD (ProcLoadHead+4),DE
    LD (ProcLoadLeft),DE
    EX DE,HL
    LD BC,8
    ADD HL,BC
    LD B,H
    LD C,L
    LD A,4
    CALL ProcBegin
    LD HL,ProcLoadHead
    LD BC,0x78FD
    LD E,8
ProcLoadHeadOut:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC E
    JR NZ,ProcLoadHeadOut
    LD DE,(ProcLoadLeft)
ProcLoadRecord:
    LD HL,ProcRec
    LD A,128
ProcLoadBytes:
    PUSH AF
    LD A,D
    OR E
    JR Z,ProcLoadDone
    LD A,(HL)
    INC HL
    LD BC,0x78FD
    OUT (C),A
    DEC DE
    POP AF
    DEC A
    JR NZ,ProcLoadBytes
    PUSH DE
    CALL ProcRecord               ; the next record (zeros past the end)
    POP DE
    JR ProcLoadRecord
ProcLoadDone:
    POP AF
    JP ProcSubmit

; ProcRecord: the next record of the file into ProcRec (zeros at the end).
; NZ at the end of the file.
ProcRecord:
    LD HL,ProcRec
    LD DE,ProcRec+1
    LD (HL),0
    LD BC,127
    LDIR
    LD DE,ProcRec
    LD C,26
    CALL 5
    LD DE,(ProcFcbAt)
    LD C,20
    CALL 5
    OR A
    RET

; ---------------------------------------------------------------------------
; ProcKill: A = pid: the unit reset and detached, the process killed.
ProcKill:
    CALL ProcFind
    RET C
    LD (ProcUnit),A
    LD A,1
    LD BC,0
    CALL ProcAsk                  ; the epochs
    LD A,2
    LD BC,0
    CALL ProcAsk                  ; RESET
    LD A,26
    LD BC,0
    CALL ProcAsk                  ; DETACH
    CALL ProcMapTable
    LD A,(ProcUnit)
    CALL ProcEntry
    LD (HL),3
    CALL ProcClose
    LD A,(ProcUnit)
    CALL ProcMapOutput
    LD A,2
    LD (PoState),A
    CALL ProcClose
    OR A
    RET

; ProcMapOutput: unit A's output page in the window.
ProcMapOutput:
    ADD A,ProcTablePageNo&0xFF
    LD L,A
    LD H,ProcTablePageNo/256
    JP ProcMap

; ProcTake: from the mapped output page, up to BC bytes into HL. Out: BC =
; the bytes taken. The tail moves past them; the controller is told there is
; room (a unit waiting for it runs on).
ProcTake:
    LD (ProcTakeTo),HL
    LD (ProcTakeRoom),BC
    LD HL,0
    LD (ProcTaken),HL
ProcTakeNext:
    LD HL,(ProcTakeRoom)
    LD A,H
    OR L
    JR Z,ProcTakeDone
    LD HL,(PoTail)
    LD DE,(PoHead)
    OR A
    SBC HL,DE
    JR Z,ProcTakeDone
    ADD HL,DE
    LD DE,PoData
    ADD HL,DE
    LD A,(HL)
    LD HL,(ProcTakeTo)
    LD (HL),A
    INC HL
    LD (ProcTakeTo),HL
    LD HL,(ProcTakeRoom)
    DEC HL
    LD (ProcTakeRoom),HL
    LD HL,(ProcTaken)
    INC HL
    LD (ProcTaken),HL
    LD HL,(PoTail)
    INC HL
    LD DE,ProcRing
    OR A
    SBC HL,DE
    JR NC,ProcTakeWrap
    ADD HL,DE
ProcTakeWrap:
    LD (PoTail),HL
    JR ProcTakeNext
ProcTakeDone:
    LD BC,0x79FD
    LD A,12                       ; room again
    OUT (C),A
    LD BC,(ProcTaken)
    RET

; ProcRead: A = pid, HL = buffer, BC = room. Out: BC = taken.
ProcRead:
    PUSH HL
    PUSH BC
    CALL ProcFind
    POP BC
    POP HL
    RET C
    PUSH HL
    PUSH BC
    CALL ProcMapOutput
    POP BC
    POP HL
    DI
    CALL ProcTake
    EI
    PUSH BC
    CALL ProcClose
    POP BC
    OR A
    RET

; ProcSend: A = pid, HL = bytes, B = count: one mailbox message.
ProcSend:
    PUSH HL
    PUSH BC
    CALL ProcFind
    POP BC
    POP HL
    RET C
    LD (ProcUnit),A
    LD A,B
    LD (ProcMail),A
    PUSH HL
    PUSH BC
    LD HL,ProcMail+9
    LD DE,ProcMail+10
    LD (HL),0
    LD BC,63
    LDIR
    POP BC
    POP HL
    LD C,B
    LD B,0
    LD DE,ProcMail+9
    LDIR
    LD A,1
    LD (ProcMail+1),A             ; a message's id: never 0
    LD A,1
    LD BC,0
    CALL ProcAsk                  ; the epochs
    LD A,11
    LD HL,ProcMail
    LD BC,73
    CALL ProcAsk
    RET Z
    SCF
    RET

; ProcClock: the controller writes every process's run time now (verb 12,
; which also runs on a unit that was waiting for room).
ProcClock:
    LD BC,0x79FD
    LD A,12
    OUT (C),A
    RET

; ProcState: A = unit: ProcInfo, or CF=1 when no process is there.
ProcState:
    LD (ProcUnit),A
    CALL ProcMapTable
    LD A,(ProcUnit)
    CALL ProcEntry
    LD A,(HL)
    OR A
    JR Z,ProcStateNone
    LD DE,ProcInfo
    LD BC,13
    LDIR                          ; state, pid, name
    CALL ProcClose
    LD A,(ProcUnit)
    CALL ProcMapOutput
    LD A,(PoExit)
    LD (ProcInfo+13),A
    LD A,(PoFlags)
    LD (ProcInfo+14),A
    LD HL,(PoHead)
    LD DE,(PoTail)
    OR A
    SBC HL,DE
    JR NC,ProcStateWaiting
    LD DE,ProcRing
    ADD HL,DE
ProcStateWaiting:
    LD (ProcInfo+15),HL
    LD HL,(PoTotal)
    LD (ProcInfo+17),HL
    LD HL,(PoTotal+2)
    LD (ProcInfo+19),HL
    LD HL,(PoTime)
    LD (ProcInfo+21),HL
; Running in the table but ended on the unit: ended.
    LD A,(ProcInfo)
    CP 1
    JR NZ,ProcStateDone
    LD A,(PoState)
    OR A
    JR Z,ProcStateDone
    LD A,2
    LD (ProcInfo),A
ProcStateDone:
    CALL ProcClose
    LD HL,ProcInfo
    OR A
    RET
ProcStateNone:
    CALL ProcClose
    SCF
    RET

; ---------------------------------------------------------------------------
; ProcOnOutput: HL = handler (0 none), DE = buffer, BC = size.
ProcOnOutput:
    LD (ProcHandler),HL
    LD (ProcHandBuf),DE
    LD (ProcHandSize),BC
    LD A,H
    OR L
    LD DE,0
    JR Z,ProcOnOutputSet
    LD DE,ProcDispatch
ProcOnOutputSet:
    LD C,ProcCall
    JP 5

; ProcDispatch: called first at every interrupt while a handler is set (CP/M
; 2.9's StubIntChain), AF and HL saved, interrupts off. Drains the process
; queue; for each output, the unit's page is taken into the buffer and the
; handler called with it. NZ when it took a source.
ProcDispatch:
    LD (ProcDispSp),SP
    LD SP,ProcDispStack           ; the interrupted stack may be the BDOS's own, and small
    PUSH BC
    PUSH DE
    LD BC,0x7EFD
    IN E,(C)
    LD B,0x7D
    IN D,(C)
    LD B,0x7C
    IN A,(C)
    AND 1                         ; 7CFD reads 40h + the window's bit; it takes 1 or 0
    PUSH DE
    PUSH AF                       ; the window as it was
    XOR A
    LD (ProcTook),A
    LD BC,0x79FD
    LD A,8
    OUT (C),A                     ; 7F9D reads the process queue
ProcDispatchNext:
    LD BC,0x7F9D
    IN A,(C)
    OR A
    JR Z,ProcDispatchDone
    LD E,A
    LD A,1
    LD (ProcTook),A
    LD A,E
    AND 0xE0
    CP 0xE0
    JR NZ,ProcDispatchNext        ; done and waiting: the page says them
    LD A,E
    AND 0x1F
    CALL ProcDispatchUnit
    JR ProcDispatchNext
ProcDispatchDone:
    LD BC,0x79FD
    LD A,9
    OUT (C),A                     ; 7F9D reads the row again
    POP AF
    POP DE
    ; The interrupted program's latches back through high byte 0, as WsLatch and
    ; MTransfer do: low first from this page's high (03h) would ask for 03xxh,
    ; and 0340h-035Fh are driver units' pages the main may not select, so a low
    ; byte of 40h-5Fh would be refused and the window left on another page.
    LD BC,0x7DFD
    LD L,A
    XOR A
    OUT (C),A
    LD B,0x7E
    OUT (C),E
    LD B,0x7D
    OUT (C),D
    LD B,0x7C
    OUT (C),L
    POP DE
    POP BC
    LD SP,(ProcDispSp)
    LD A,(ProcTook)
    OR A
    RET
; ProcDispatchUnit: unit A's output, to the handler piece by piece.
ProcDispatchUnit:
    LD (ProcDispUnit),A
    CALL ProcMapTable
    LD A,(ProcDispUnit)
    CALL ProcEntry
    INC HL
    LD A,(HL)
    LD (ProcDispPid),A
ProcDispatchPiece:
    LD A,(ProcDispUnit)
    CALL ProcMapOutput
    LD HL,(ProcHandBuf)
    LD BC,(ProcHandSize)
    CALL ProcTake
    PUSH BC
    CALL ProcClose
    POP BC
    LD A,B
    OR C
    RET Z
    PUSH IX
    LD A,(ProcDispPid)
    LD HL,(ProcHandBuf)
    CALL ProcCallHandler
    POP IX
    JR ProcDispatchPiece
ProcCallHandler:
    PUSH HL
    LD HL,(ProcHandler)
    EX (SP),HL
    RET

; ---------------------------------------------------------------------------
ProcZero:       DS 24,0
ProcLoadHead:   DW 0,0,0,0          ; LOAD at 0000: u16 address, 0, u32 count
ProcReq:        DS 40,0
ProcAns:        DS 40,0
ProcAnsData:    DS 32,0
ProcEpochs:     DS 24,0
ProcReqId:      DW 0
ProcUnit:       DB 0
ProcPid:        DB 0
ProcFcbAt:      DW 0
ProcNameAt:     DW 0
ProcLength:     DW 0
ProcAttach:     DW 0
ProcPart2At:    DW 0
ProcPart2Length: DW 0
ProcLoadLeft:   DW 0
ProcRec:        DS 128,0
ProcMail:       DS 73,0
ProcInfo:       DS 23,0
ProcTakeTo:     DW 0
ProcTakeRoom:   DW 0
ProcTaken:      DW 0
ProcHandler:    DW 0
ProcHandBuf:    DW 0
ProcHandSize:   DW 0
ProcTook:       DB 0
ProcDispUnit:   DB 0
ProcDispPid:    DB 0
ProcDispSp:     DW 0
                DS 96,0
ProcDispStack:
