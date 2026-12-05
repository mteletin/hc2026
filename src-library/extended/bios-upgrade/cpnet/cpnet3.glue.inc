; ===========================================================================
; cpnet3.glue.inc -- the CP/M 3 side of NDOS3: entry, dispatch, the SCB
;
; What it is:  what CP/M 2.2's hooks, publish, fallback and CCP-reload parts
;              do for the 2.2 requester, the CP/M 3 way. The BDOS calls this
;              RSX does not answer go to the prefix's next jump (the next RSX,
;              the LOADER, the BDOS). The current disk, user, DMA and
;              multi-sector count are the SCB's (BDOS function 49), read at
;              each routed call: CP/M 3's CCP writes them there itself. A
;              routed call runs on this RSX's own stack. There is no CCP
;              reload (the BIOS's BOOT block loads CCP.COM, and keeps this
;              RSX in the chain through @MXTPA) and no BIOS hook.
; Builds:      nothing on its own; INCLUDEd by cpnet3.ndos.asm.
; Runs on:     CP/M 3 (3.0 and 3.9), inside the RSX.
; Interface:   Ndos3Entry (the prefix's start), and for the shared requester
;              parts: CpNetLocalBdos, CpNetCallLocalBdos, CpNetCurrentDisk,
;              CpNetCurrentUser, CpNetCurrentDma, CpNetSyncPackedDriveUser,
;              CpNetResetDiskSystem, CpNetGetNetworkStatus. Needs from
;              cpnet3.ndos.asm: Ndos3Base, Ndos3Next, SniosBase.
; Provenance:  house code (hc2000-emu).
; ===========================================================================

; The SCB fields read and written through BDOS 49 (CP/M 3 Programmer's Guide,
; appendix A).
ScbCurrentDma   EQU 0x3C
ScbCurrentDisk  EQU 0x3E
ScbCurrentUser  EQU 0x44
ScbMultiCount   EQU 0x4A
; BDOS 60's RSX parameter block function byte that NDOS3 answers.
Ndos3RsxFunction EQU 0x4E

; ---------------------------------------------------------------------------
; Ndos3Entry -- every BDOS call reaches here first (the prefix's start).
; In: C = function, DE = parameter. What NDOS3 does not handle goes on at
; once, on the caller's stack, with every register as it came.
Ndos3Entry:
    LD A,C
    CP 60
    JP Z,Ndos3RsxCall
    OR A
    JR Z,Ndos3Reset
    CP 13
    JR C,Ndos3Pass
    CP 41
    JR C,Ndos3Files
    CP 46
    JR Z,Ndos3Routed
    CP 64
    JR C,Ndos3Pass
    CP 66
    JR C,Ndos3Routed
    CP 68
    JR Z,Ndos3Routed
    CP 69
    JR Z,Ndos3Routed
    CP 99
    JR C,Ndos3Pass
    CP 104
    JR C,Ndos3Routed
Ndos3Pass:
    JP Ndos3Next
; 13-40: the BDOS keeps the current disk (25), the DMA (26) and the user (32)
; in the SCB itself, and 38 is MP/M's; the rest are routed.
Ndos3Files:
    CP 25
    JR Z,Ndos3Pass
    CP 26
    JR Z,Ndos3Pass
    CP 32
    JR Z,Ndos3Pass
    CP 38
    JR Z,Ndos3Pass
; Ndos3Routed: own stack, the SCB's current disk, user, DMA and multi-sector
; count, then the dispatch; back on the caller's stack with A, HL (and B,
; when the dispatch sets it) as the dispatch left them.
Ndos3Routed:
    LD (Ndos3CallerSp),SP
    LD SP,Ndos3StackTop
    PUSH BC
    PUSH DE
    CALL Ndos3Refresh
    POP DE
    POP BC
    CALL Ndos3Dispatch
    LD SP,(Ndos3CallerSp)
    RET

; Function 0, system reset: a failed transport stops here for good (the
; SNIOS's warm-boot check); no directory search survives it.
Ndos3Reset:
    CALL SniosBase+0x12
    LD A,2
    LD (CpNetSearchState),A
    LD C,0
    JP Ndos3Next

; Function 60 with NDOS3's RSX function: initialise once (the SNIOS), answer
; A = 0 and HL = this RSX's base. Any other RSX call goes on down the chain.
Ndos3RsxCall:
    LD A,(DE)
    CP Ndos3RsxFunction
    JP NZ,Ndos3Next
    LD (Ndos3CallerSp),SP
    LD SP,Ndos3StackTop
    LD A,(Ndos3Ready)
    OR A
    JR NZ,Ndos3RsxReady
    LD A,2
    LD (CpNetSearchState),A
    CALL SniosBase+0x00
    LD A,1
    LD (Ndos3Ready),A
Ndos3RsxReady:
    LD HL,Ndos3Base
    XOR A
    LD SP,(Ndos3CallerSp)
    RET

; ---------------------------------------------------------------------------
; Ndos3Dispatch -- C = function (13-40, 46, 64-69, 99-103), DE = parameter.
; As CP/M 2.2's CpNetBdosEntry, with CP/M 3's multi-sector reads and the
; CP/M 3 drive functions a remote drive cannot answer.
Ndos3Dispatch:
    CALL Ndos3CheckBuffers
    JP NZ,Ndos3BadBuffer
    LD A,C
    CP 13
    JP Z,CpNetResetDiskSystem
    CP 14
    JP Z,CpNetSelectDisk
    CP 17
    JP Z,CpNetSearchFirstDispatch
    CP 18
    JP Z,CpNetSearchNextDispatch
    CP 20
    JP Z,Ndos3MultiDispatch
    CP 21
    JP Z,Ndos3MultiDispatch
    CP 24
    JP Z,CpNetGetDriveVector
    CP 27
    JP Z,CpNetGetDiskParameters
    CP 28
    JP Z,CpNetWriteProtectDisk
    CP 29
    JP Z,CpNetGetDriveVector
    CP 31
    JP Z,CpNetGetDiskParameters
    CP 33
    JP Z,Ndos3MultiDispatch
    CP 34
    JP Z,Ndos3MultiDispatch
    CP 37
    JP Z,CpNetResetDrive
    CP 39
    JP Z,CpNetFreeDrive
    CP 40
    JP Z,Ndos3MultiDispatch
    CP 41
    JP C,CpNetFileDispatch      ; 15, 16, 19, 22, 23, 30, 35, 36
    CP 46
    JP Z,Ndos3DriveInE
    CP 64
    JP Z,CpNetLogin
    CP 65
    JP Z,CpNetLogoff
    CP 68
    JP Z,CpNetGetNetworkStatus
    CP 69
    JP Z,SniosBase+0x06
    CP 101
    JP Z,Ndos3DriveInE
    JP Ndos3DriveInFcb          ; 99, 100, 102, 103

; ---------------------------------------------------------------------------
; Ndos3CheckBuffers -- C = function, DE = parameter. For the functions that
; take an FCB (15-17, 19-23, 30, 33-36, 40, 99-103): NZ when the FCB or the
; DMA record touches NDOS3's own bytes, so a server's reply can never be
; written into it; Z otherwise. Keeps BC, DE.
Ndos3CheckBuffers:
    LD A,C
    CP 18
    JR Z,Ndos3BuffersFine
    CP 24
    JR C,Ndos3CheckFcb          ; 15-17, 19-23 (13, 14 are not file calls)
    CP 30
    JR Z,Ndos3CheckFcb
    CP 33
    JR C,Ndos3BuffersFine
    CP 37
    JR C,Ndos3CheckFcb          ; 33-36
    CP 40
    JR Z,Ndos3CheckFcb
    CP 99
    JR C,Ndos3BuffersFine
    CP 101
    JR Z,Ndos3BuffersFine
Ndos3CheckFcb:
    CP 15
    JR C,Ndos3BuffersFine
    PUSH BC
    PUSH DE
    EX DE,HL
    LD BC,36
    CALL Ndos3Overlaps
    JR NZ,Ndos3BuffersDone
    LD HL,(CpNetCurrentDma)
    LD BC,128
    CALL Ndos3Overlaps
Ndos3BuffersDone:
    POP DE
    POP BC
    RET
Ndos3BuffersFine:
    XOR A
    RET
; Ndos3BadBuffer -- the answer to such a call: A = 0xFF, H = 9 (invalid FCB).
Ndos3BadBuffer:
    LD HL,0x09FF
    LD A,0xFF
    LD B,H
    RET

; Ndos3Overlaps -- HL = start, BC = length. NZ when the span wraps past FFFF
; or touches NDOS3's own bytes (Ndos3Base to Ndos3End); Z when it does not.
; Clobbers AF, DE, HL.
Ndos3Overlaps:
    LD D,H
    LD E,L
    ADD HL,BC
    JR C,Ndos3OverlapYes
    PUSH DE
    LD DE,Ndos3Base
    OR A
    SBC HL,DE
    POP HL
    JR C,Ndos3OverlapNo
    JR Z,Ndos3OverlapNo
    LD DE,Ndos3End
    OR A
    SBC HL,DE
    JR NC,Ndos3OverlapNo
Ndos3OverlapYes:
    OR 1
    RET
Ndos3OverlapNo:
    XOR A
    RET

; ---------------------------------------------------------------------------
; The local BDOS for the shared parts: the next module down the chain.
CpNetLocalBdos:
CpNetCallLocalBdos:
    JP Ndos3Next

; CpNetResetDiskSystem -- function 13: the BDOS resets (the current disk A:,
; the DMA 0080); no directory search survives it. CP/M 3's CCP and 3.9's
; shell call it at every warm start, before selecting the user's drive.
CpNetResetDiskSystem:
    CALL CpNetLocalBdos
    PUSH AF
    PUSH HL
    XOR A
    LD (CpNetCurrentDisk),A
    LD HL,0x0080
    LD (CpNetCurrentDma),HL
    LD A,2
    LD (CpNetSearchState),A
    POP HL
    POP AF
    RET

; CpNetSyncPackedDriveUser -- the shared parts call it after they change
; CpNetCurrentDisk. A remote drive the BDOS cannot select becomes the SCB's
; current disk here; a local one the BDOS sets itself (and a select it
; refuses leaves the SCB as it was). Clobbers AF, BC, DE, HL.
CpNetSyncPackedDriveUser:
    CALL SniosBase+0x06
    LD A,(CpNetCurrentDisk)
    LD E,A
    XOR A
    CALL CpNetResolveDisk
    DEC A
    RET NZ
    LD A,(CpNetCurrentDisk)
    LD E,A
    LD A,ScbCurrentDisk
    JP Ndos3ScbSetByte

; CpNetGetNetworkStatus -- function 68: the SNIOS's status byte.
CpNetGetNetworkStatus:
    CALL SniosBase+0x03
    LD L,A
    LD H,0
    RET

; ---------------------------------------------------------------------------
; Ndos3Refresh -- the SCB's current disk, user, DMA and multi-sector count
; into the variables the shared parts read. Clobbers everything but IX, IY.
Ndos3Refresh:
    LD A,ScbCurrentDisk
    CALL Ndos3ScbGet
    LD (CpNetCurrentDisk),A
    LD A,ScbCurrentUser
    CALL Ndos3ScbGet
    LD (CpNetCurrentUser),A
    LD A,ScbCurrentDma
    CALL Ndos3ScbGet
    LD (CpNetCurrentDma),HL
    LD A,ScbMultiCount
    CALL Ndos3ScbGet
    LD (Ndos3MultiCount),A
    RET

; Ndos3ScbGet -- A = SCB offset. Out: A = the byte, HL = the word (BDOS 49).
Ndos3ScbGet:
    LD (Ndos3ScbBlock),A
    XOR A
    LD (Ndos3ScbBlock+1),A
    JR Ndos3ScbCall
; Ndos3ScbSetByte -- A = SCB offset, E = the byte to set (BDOS 49).
Ndos3ScbSetByte:
    LD (Ndos3ScbBlock),A
    LD A,0xFF
    LD (Ndos3ScbBlock+1),A
    LD A,E
    LD (Ndos3ScbBlock+2),A
Ndos3ScbCall:
    LD DE,Ndos3ScbBlock
    LD C,49
    JP Ndos3Next
Ndos3ScbBlock: DB 0,0
    DW 0

; ---------------------------------------------------------------------------
; Ndos3MultiDispatch -- 20, 21, 33, 34, 40 (C), FCB at DE. One record, or a
; local drive (the BDOS does its own multi-sector transfer): the shared file
; dispatch. A remote drive with a multi-sector count n > 1: n records, one
; message each, the DMA 128 bytes on each time; for the random functions the
; random record steps on too and is put back at the end (CP/M 3 Programmer's
; Guide, function 33). An error stops it: A = its code and, but for a
; physical error (A = 0xFF), H = the records done.
Ndos3MultiDispatch:
    LD A,(Ndos3MultiCount)
    CP 2
    JP C,CpNetFileDispatch
    PUSH BC
    PUSH DE
    CALL SniosBase+0x06
    POP DE
    PUSH DE
    LD A,(CpNetCurrentDisk)
    LD B,A
    LD A,(DE)
    LD E,B
    CALL CpNetResolveDisk
    POP DE
    POP BC
    DEC A
    JP NZ,CpNetFileDispatch
    LD (Ndos3MultiFcb),DE
    LD A,C
    LD (Ndos3MultiFunction),A
    LD HL,(CpNetCurrentDma)
    LD (Ndos3MultiDma),HL
    LD HL,33
    ADD HL,DE
    LD DE,Ndos3MultiRandom
    LD BC,3
    LDIR
    XOR A
    LD (Ndos3MultiDone),A
Ndos3MultiLoop:
    LD A,(Ndos3MultiFunction)
    LD C,A
    LD DE,(Ndos3MultiFcb)
    CALL CpNetFileDispatch
    OR A
    JR NZ,Ndos3MultiStop
    LD HL,Ndos3MultiDone
    INC (HL)
    LD HL,(CpNetCurrentDma)
    LD DE,128
    ADD HL,DE
    LD (CpNetCurrentDma),HL
    LD A,(Ndos3MultiFunction)
    CP 33
    JR C,Ndos3MultiNext
    LD HL,(Ndos3MultiFcb)
    LD DE,33
    ADD HL,DE
    INC (HL)
    JR NZ,Ndos3MultiNext
    INC HL
    INC (HL)
    JR NZ,Ndos3MultiNext
    INC HL
    INC (HL)
Ndos3MultiNext:
    LD A,(Ndos3MultiDone)
    LD HL,Ndos3MultiCount
    CP (HL)
    JR C,Ndos3MultiLoop
    XOR A
    LD H,A
    LD L,A
    JR Ndos3MultiEnd
Ndos3MultiStop:
    LD L,A
    CP 0xFF
    JR Z,Ndos3MultiEnd
    LD A,(Ndos3MultiDone)
    LD H,A
    LD A,L
Ndos3MultiEnd:
    PUSH AF
    PUSH HL
    LD HL,(Ndos3MultiDma)
    LD (CpNetCurrentDma),HL
    LD A,(Ndos3MultiFunction)
    CP 33
    JR C,Ndos3MultiOut
    LD HL,(Ndos3MultiFcb)
    LD DE,33
    ADD HL,DE
    EX DE,HL
    LD HL,Ndos3MultiRandom
    LD BC,3
    LDIR
Ndos3MultiOut:
    POP HL
    POP AF
    LD B,H
    RET

; ---------------------------------------------------------------------------
; Ndos3DriveInE -- 46 (free space) and 101 (directory label), E = drive: a
; remote drive answers A = 0xFF, H = 4 (invalid drive) instead of reaching a
; BDOS that does not have it; a local one goes on.
Ndos3DriveInE:
    PUSH BC
    PUSH DE
    CALL SniosBase+0x06
    POP DE
    PUSH DE
    LD A,E
    INC A
    CALL CpNetResolveDisk
    POP DE
    POP BC
    DEC A
    JP NZ,CpNetLocalBdos
Ndos3RemoteRefused:
    LD HL,0x04FF
    LD A,0xFF
    LD B,H
    RET
; Ndos3DriveInFcb -- 99 (truncate), 100 (set label), 102 (date stamps), 103
; (write XFCB), FCB at DE: refused on a remote drive, as above.
Ndos3DriveInFcb:
    PUSH BC
    PUSH DE
    CALL SniosBase+0x06
    POP DE
    PUSH DE
    LD A,(CpNetCurrentDisk)
    LD B,A
    LD A,(DE)
    LD E,B
    CALL CpNetResolveDisk
    POP DE
    POP BC
    DEC A
    JP NZ,CpNetLocalBdos
    JR Ndos3RemoteRefused

; ---------------------------------------------------------------------------
; The state the shared parts read (CP/M 2.2's fallback part keeps these).
CpNetCurrentDisk: DB 0
CpNetCurrentUser: DB 0
CpNetCurrentDma: DW 0x0080
Ndos3Ready: DB 0
Ndos3MultiCount: DB 1
Ndos3MultiFunction: DB 0
Ndos3MultiDone: DB 0
Ndos3MultiFcb: DW 0
Ndos3MultiDma: DW 0
Ndos3MultiRandom: DB 0,0,0
Ndos3CallerSp: DW 0
; A routed call's stack: the shared parts (the SNIOS switches to its own),
; the BDOS calls they make on down the chain (the BDOS has its own), and an
; interrupt on top. 160 bytes keep NDOS3 to 19 pages.
Ndos3Stack: DEFS 160,0
Ndos3StackTop:
