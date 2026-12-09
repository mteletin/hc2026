; ===========================================================================
; hcasm.asm -- HCASM.COM, the house assembler that runs on the HC2000
;
; What it is:  a two-pass absolute Z80 assembler that reads the dialect the
;              source library is written in (the host's `hc asm`) and writes
;              the same bytes, so the library builds on the machine itself.
; Builds:      HCASM.COM, by hc build (extended tools).
; Runs on:     HC2000 original and extended, CP/M 2.2.
; Interface:   HCASM NAME [V1|V2] assembles NAME.ASM to NAME.COM on the same
;              drive and folder; V1 or V2 names the machine it is for, and
;              SZ makes a side process, NAME.SZ, for the extended machine's
;              side Z80s (hc2000-side-processes). An error is printed as NAME.ASM(line): message and
;              leaves no output file.
; Parts:       hcasm.asm        the driver, the source reader, the line
;                               parser, the directives and the output
;              hcasm.sym.inc    the symbol table
;              hcasm.expr.inc   expressions, 32-bit as on the host
;              hcasm.ins.inc    instructions, matched against the table
;              hcasm.mac.inc    macros
;              hcasm.lib.inc    the source library's map and folders
;              hcasm.optab.inc  the instruction table (generated from the
;                               catalogue the host assembler uses)
; Provenance:  house code (hc2000-emu).
; ===========================================================================

; The paged store's pages HCASM uses while it runs (HcasmSymPage, HcasmOutPage,
; HcasmMapPage, HcasmPages pages each) are named in the system's layout, beside
; every other range of the store; the code below maps four pages of each.
    INCLUDE "../../bios-upgrade/v2/v2.layout.inc"
    ASSERT HcasmPages == 4

BDOS        EQU 0x0005
FCB1        EQU 0x005C
FCB2        EQU 0x006C
LineMax     EQU 2304      ; the library's longest line is 2171 characters; three buffers of this size come out of the program area
CondMax     EQU 16
IncMax      EQU 6
PhaseMax    EQU 8

ORG 0x0100
    JP Start

; ---------------------------------------------------------------------------
; The driver
; ---------------------------------------------------------------------------
Start:
    LD SP,StackTop
    LD E,0xFF
    LD C,32
    CALL BDOS
    LD (StartUser),A
    CALL CheckPagedRam
    CALL ParseCommandLine
    LD A,(FileCount)
    OR A
    JP Z,Usage
    CP 1
    JP NZ,MultiSourceRun
    ; Single file path:
    LD HL,(BDOS+1)        ; the top of the program area, a page kept free below it
    DEC H
    LD L,0
    LD (MemTop),HL
    LD HL,FilesTable      ; the source: the name parsed from command line
    LD DE,SrcFcb
    LD BC,12
    LDIR
    LD HL,SrcFcb          ; the output: the same drive and name, .COM
    LD DE,OutFcb
    LD BC,9
    LDIR
    CALL SetOutType
    CALL LibInit          ; in the source library an INCLUDE is found by the library's map
    LD A,(LibMode)
    OR A
    JR Z,.nolibrary
    LD (TargetOn),A       ; and a library source is always built for a target
.nolibrary:
    CALL SymInit
    XOR A
    LD (Pass),A
    CALL RunPass          ; pass 1: every label gets its address
    LD A,1
    LD (Pass),A
    CALL OutOpen
    CALL RunPass          ; pass 2: the bytes
    CALL OutClose
    LD DE,MsgDone
    CALL PrintZ
    LD HL,(OutCount)
    CALL PrintDec
    LD DE,MsgBytes
    CALL PrintZ
    JP Exit

; Exit: back to CP/M, in the folder HCASM was started in.
Exit:
    LD A,(StartUser)
    CALL SetUser
    JP 0

Usage:
    LD DE,MsgUsage
    CALL PrintZ
    JP Exit

ParseCommandLine:
    XOR A
    LD (FileCount),A
    LD (TargetOn),A
    LD A,2
    LD (TargetId),A
    LD HL,NameV2
    LD (TargetName),HL
    LD HL,DefineV2
    LD (TargetDefine),HL
    XOR A
    LD (OutSz),A
    LD (OutEz8),A
    LD A,(0x0080)
    OR A
    JP Z,.fromFcb
    LD B,A
    LD HL,0x0081
.tokLoop:
    LD A,B
    OR A
    RET Z
    LD A,(HL)
    CP 13
    RET Z
    CP 10
    RET Z
    OR A
    RET Z
    CP ' '
    JR Z,.skipSpace
    CP 9
    JR Z,.skipSpace
    JR .haveTok
.skipSpace:
    INC HL
    DEC B
    JR .tokLoop
.haveTok:
    PUSH HL
    LD C,0
.lenLoop:
    LD A,B
    OR A
    JR Z,.tokEnd
    LD A,(HL)
    CP ' '
    JR Z,.tokEnd
    CP 9
    JR Z,.tokEnd
    CP 13
    JR Z,.tokEnd
    CP 10
    JR Z,.tokEnd
    OR A
    JR Z,.tokEnd
    INC HL
    INC C
    DEC B
    JR .lenLoop
.tokEnd:
    POP DE                ; DE = start of token, C = len
    LD A,C
    OR A
    JR Z,.tokLoop
    CP 3
    JR NZ,.notEz8
    LD A,(FileCount)
    OR A
    JR Z,.notTarget
    LD A,(DE)
    CALL Upper
    CP 'E'
    JR NZ,.notTarget
    INC DE
    LD A,(DE)
    CALL Upper
    CP 'Z'
    JR NZ,.ez8Back1
    INC DE
    LD A,(DE)
    DEC DE
    DEC DE
    CP '8'
    JR NZ,.notTarget
    LD A,1
    LD (OutEz8),A
    JP .tokLoop
.ez8Back1:
    DEC DE
    JR .notTarget
.notEz8:
    CP 2
    JR NZ,.notTarget
    LD A,(DE)
    CP 'S'
    JR Z,.maybeSz
    CP 'V'
    JR NZ,.notTarget
    INC DE
    LD A,(DE)
    DEC DE
    CP '1'
    JR Z,.isV1
    CP '2'
    JR Z,.isV2
.notTarget:
    PUSH BC
    PUSH HL
    LD A,(FileCount)
    CP 32
    JR NC,.tooMany
    CALL AddFileToken
    POP HL
    POP BC
    JP .tokLoop
.tooMany:
    POP HL
    POP BC
    RET
.isV1:
    LD A,1
    LD (TargetId),A
    LD (TargetOn),A
    LD HL,NameV1
    LD (TargetName),HL
    LD HL,DefineV1
    LD (TargetDefine),HL
    JP .tokLoop
.maybeSz:
    INC DE
    LD A,(DE)
    DEC DE
    CP 'Z'
    JR NZ,.notTarget
    LD A,1
    LD (OutSz),A                  ; a side process: the V2 machine, NAME.SZ
.isV2:
    LD A,2
    LD (TargetId),A
    LD A,1
    LD (TargetOn),A
    LD HL,NameV2
    LD (TargetName),HL
    LD HL,DefineV2
    LD (TargetDefine),HL
    JP .tokLoop
.fromFcb:
    LD A,(FCB1+1)
    CP ' '
    RET Z
    LD HL,FCB1
    LD DE,FilesTable
    LD BC,12
    LDIR
    LD A,(FilesTable+9)
    CP ' '
    JR NZ,.fcbTyped
    LD HL,TypeAsm
    LD DE,FilesTable+9
    LD BC,3
    LDIR
.fcbTyped:
    LD A,1
    LD (FileCount),A
    LD A,(FCB2+1)
    CP 'V'
    RET NZ
    LD A,(FCB2+2)
    CP '1'
    JR Z,.fcbV1
    CP '2'
    RET NZ
    LD A,2
    LD (TargetId),A
    LD A,1
    LD (TargetOn),A
    LD HL,NameV2
    LD (TargetName),HL
    LD HL,DefineV2
    LD (TargetDefine),HL
    RET
.fcbV1:
    LD A,1
    LD (TargetId),A
    LD (TargetOn),A
    LD HL,NameV1
    LD (TargetName),HL
    LD HL,DefineV1
    LD (TargetDefine),HL
    RET

AddFileToken:
    PUSH DE               ; preserve token pointer
    PUSH BC               ; preserve token length in C
    LD A,(FileCount)
    LD L,A
    LD H,0
    ADD HL,HL             ; * 2
    ADD HL,HL             ; * 4
    LD E,L
    LD D,H                ; DE = * 4
    ADD HL,HL             ; * 8
    ADD HL,HL             ; * 16
    ADD HL,HL             ; * 32
    ADD HL,DE             ; * 36
    LD DE,FilesTable
    ADD HL,DE             ; HL = destination FCB
    PUSH HL
    LD D,H
    LD E,L
    INC DE
    LD (HL),0
    LD BC,35
    LDIR
    POP HL
    PUSH HL
    INC HL
    LD (HL),' '
    LD D,H
    LD E,L
    INC DE
    LD BC,10
    LDIR
    POP HL
    POP BC                ; C = token length
    POP DE                ; DE = token pointer
    LD A,C
    CP 2
    JR C,.noDrive
    INC DE
    LD A,(DE)
    DEC DE
    CP ':'
    JR NZ,.noDrive
    LD A,(DE)
    CALL Upper
    SUB 'A'-1
    LD (HL),A
    INC DE
    INC DE
    DEC C
    DEC C
.noDrive:
    PUSH HL
    INC HL
    LD B,8
.copyStem:
    LD A,C
    OR A
    JR Z,.stemEnd
    LD A,(DE)
    CP '.'
    JR Z,.dotFound
    CALL Upper
    LD (HL),A
    INC HL
    INC DE
    DEC C
    DJNZ .copyStem
.skipStem:
    LD A,C
    OR A
    JR Z,.stemEnd
    LD A,(DE)
    CP '.'
    JR Z,.dotFound
    INC DE
    DEC C
    JR .skipStem
.dotFound:
    INC DE
    DEC C
.stemEnd:
    LD A,C
    OR A
    JR Z,.defaultExt
    POP HL
    PUSH HL
    LD DE,9
    ADD HL,DE
    LD B,3
.copyExt:
    LD A,C
    OR A
    JR Z,.extDone
    LD A,(DE)
    CALL Upper
    LD (HL),A
    INC HL
    INC DE
    DEC C
    DJNZ .copyExt
.extDone:
    POP HL
    JR .incCount
.defaultExt:
    POP HL
    PUSH HL
    LD DE,9
    ADD HL,DE
    LD (HL),'A'
    INC HL
    LD (HL),'S'
    INC HL
    LD (HL),'M'
    POP HL
.incCount:
    LD HL,FileCount
    INC (HL)
    RET

GetFileFcb:
    LD L,A
    LD H,0
    ADD HL,HL
    ADD HL,HL
    LD E,L
    LD D,H
    ADD HL,HL
    ADD HL,HL
    ADD HL,HL
    ADD HL,DE
    LD DE,FilesTable
    ADD HL,DE
    EX DE,HL
    RET

PrintFileName:
    LD A,(CurFileIdx)
    CALL GetFileFcb
    INC DE
    LD B,8
.pfnLoop:
    LD A,(DE)
    CP ' '
    RET Z
    PUSH DE
    PUSH BC
    LD E,A
    LD C,2
    CALL BDOS
    POP BC
    POP DE
    INC DE
    DJNZ .pfnLoop
    RET

PrintDecByte:
    LD L,A
    LD H,0
    JP PrintDec

CheckSideUnits:
    LD BC,0x76FD
    IN A,(C)
    CP 1
    JR NZ,.noSide
    LD A,(IdBuf+8)
    AND 0x08
    JR Z,.noSide
    LD A,1
    LD (HasSideUnits),A
    RET
.noSide:
    XOR A
    LD (HasSideUnits),A
    RET

MultiSourceRun:
    LD HL,(BDOS+1)
    DEC H
    LD L,0
    LD (MemTop),HL
    CALL CheckSideUnits
    LD A,1
    LD (NextSideUnit),A
    XOR A
    LD (CurFileIdx),A
.assignLoop:
    LD A,(CurFileIdx)
    LD B,A
    LD A,(FileCount)
    CP B
    JR Z,.assignDone
    LD A,(CurFileIdx)
    CALL GetFileFcb
    PUSH DE
    LD C,35
    CALL BDOS
    POP IX
    LD L,(IX+33)
    LD H,(IX+34)
    LD A,H
    OR A
    JR NZ,.assignMain
    LD A,L
    CP 65
    JR NC,.assignMain
    LD A,(HasSideUnits)
    OR A
    JR Z,.assignMain
    LD A,(NextSideUnit)
    CP 17
    JR NC,.assignMain
    LD C,A
    INC A
    LD (NextSideUnit),A
    JR .setUnit
.assignMain:
    LD C,0
.setUnit:
    LD HL,FileUnits
    LD A,(CurFileIdx)
    LD E,A
    LD D,0
    ADD HL,DE
    LD (HL),C
    LD HL,CurFileIdx
    INC (HL)
    JR .assignLoop
.assignDone:
    XOR A
    LD (CurFileIdx),A
.checkIncLoop:
    LD A,(CurFileIdx)
    LD B,A
    LD A,(FileCount)
    CP B
    JR Z,.checkIncDone
    LD HL,FileUnits
    LD A,(CurFileIdx)
    LD E,A
    LD D,0
    ADD HL,DE
    LD A,(HL)
    OR A
    JR Z,.nextInc
    CALL CheckFileForIncludes
    JR NC,.nextInc
    LD HL,FileUnits
    LD A,(CurFileIdx)
    LD E,A
    LD D,0
    ADD HL,DE
    LD (HL),0
.nextInc:
    LD HL,CurFileIdx
    INC (HL)
    JR .checkIncLoop
.checkIncDone:
    XOR A
    LD (CurFileIdx),A
.printRouteLoop:
    LD A,(CurFileIdx)
    LD B,A
    LD A,(FileCount)
    CP B
    JR Z,.printRouteDone
    CALL PrintFileName
    LD DE,MsgColonSpace
    CALL PrintZ
    LD HL,FileUnits
    LD A,(CurFileIdx)
    LD E,A
    LD D,0
    ADD HL,DE
    LD A,(HL)
    OR A
    JR Z,.routeMain
    PUSH AF
    LD DE,MsgSideUnit
    CALL PrintZ
    POP AF
    CALL PrintDecByte
    LD DE,MsgCrLf
    CALL PrintZ
    JR .nextRoute
.routeMain:
    LD DE,MsgMainZ80
    CALL PrintZ
.nextRoute:
    LD HL,CurFileIdx
    INC (HL)
    JR .printRouteLoop
.printRouteDone:
    ; Launch side units
    XOR A
    LD (CurFileIdx),A
.launchLoop:
    LD A,(CurFileIdx)
    LD B,A
    LD A,(FileCount)
    CP B
    JR Z,.launchDone
    LD HL,FileUnits
    LD A,(CurFileIdx)
    LD E,A
    LD D,0
    ADD HL,DE
    LD A,(HL)
    OR A
    JR Z,.skipLaunch
    CALL LaunchSideUnit
.skipLaunch:
    LD HL,CurFileIdx
    INC (HL)
    JR .launchLoop
.launchDone:
    ; Run main files
    XOR A
    LD (CurFileIdx),A
    LD A,1
    LD (MultiSourceMode),A
.runMainLoop:
    LD A,(CurFileIdx)
    LD B,A
    LD A,(FileCount)
    CP B
    JR Z,.runMainDone
    LD HL,FileUnits
    LD A,(CurFileIdx)
    LD E,A
    LD D,0
    ADD HL,DE
    LD A,(HL)
    OR A
    JR NZ,.skipMainFile
    CALL RunSingleMainFile
.skipMainFile:
    LD HL,CurFileIdx
    INC (HL)
    JR .runMainLoop
.runMainDone:
    ; Collect side units
    XOR A
    LD (CurFileIdx),A
.collectLoop:
    LD A,(CurFileIdx)
    LD B,A
    LD A,(FileCount)
    CP B
    JR Z,.collectDone
    LD HL,FileUnits
    LD A,(CurFileIdx)
    LD E,A
    LD D,0
    ADD HL,DE
    LD A,(HL)
    OR A
    JR Z,.skipCollect
    CALL CollectSideUnit
.skipCollect:
    LD HL,CurFileIdx
    INC (HL)
    JR .collectLoop
.collectDone:
    JP Exit

; ---------------------------------------------------------------------------
; Multi-source and side unit support routines
; ---------------------------------------------------------------------------
RunSingleMainFile:
    LD (SavedMainSp),SP
    LD A,(CurFileIdx)
    CALL GetFileFcb
    LD HL,SrcFcb
    EX DE,HL
    LD BC,12
    LDIR
    LD HL,SrcFcb
    LD DE,OutFcb
    LD BC,9
    LDIR
    CALL SetOutType
    CALL LibInit
    LD A,(LibMode)
    OR A
    JR Z,.noLib
    LD (TargetOn),A
.noLib:
    CALL SymInit
    XOR A
    LD (Pass),A
    CALL RunPass
    LD A,1
    LD (Pass),A
    CALL OutOpen
    CALL RunPass
    CALL OutClose
    LD DE,MsgDone
    CALL PrintZ
    LD HL,(OutCount)
    CALL PrintDec
    LD DE,MsgBytes
    CALL PrintZ
    RET

MainFileErrorReturn:
    LD SP,(SavedMainSp)
    RET

CheckFileForIncludes:
    LD A,(CurFileIdx)
    CALL GetFileFcb
    LD HL,CurFcb
    EX DE,HL
    LD BC,12
    LDIR
    LD HL,CurFcb+12
    LD B,24
.zeroIncFcb:
    LD (HL),0
    INC HL
    DJNZ .zeroIncFcb
    LD DE,CurFcb
    LD C,15
    CALL BDOS
    INC A
    JP Z,.incErr
    LD HL,HeapStart
    LD BC,0
.incReadLoop:
    PUSH HL
    PUSH BC
    LD DE,MapBuf
    LD C,26
    CALL BDOS
    LD DE,CurFcb
    LD C,20
    CALL BDOS
    POP BC
    POP HL
    OR A
    JR NZ,.incReadDone
    PUSH BC
    LD DE,MapBuf
    EX DE,HL
    LD BC,128
    LDIR
    EX DE,HL
    POP BC
    LD DE,128
    EX DE,HL
    ADD HL,BC
    EX DE,HL
    LD B,D
    LD C,E
    LD A,B
    CP 0x20
    JR C,.incReadLoop
    PUSH BC
    LD DE,CurFcb
    LD C,16
    CALL BDOS
    POP BC
    SCF
    RET
.incReadDone:
    PUSH BC
    LD DE,CurFcb
    LD C,16
    CALL BDOS
    POP BC
    LD HL,HeapStart
.scanLoop:
    LD A,B
    OR C
    JR Z,.noInc
    LD A,(HL)
    CP 'I'
    JR Z,.checkMatch
    CP 'i'
    JR Z,.checkMatch
.scanNext:
    INC HL
    DEC BC
    JR .scanLoop
.checkMatch:
    LD A,B
    OR A
    JR NZ,.haveEnough
    LD A,C
    CP 7
    JR C,.scanNext
.haveEnough:
    PUSH HL
    PUSH BC
    LD DE,WordInclude
    LD B,7
.cmpInc:
    LD A,(DE)
    LD C,A
    LD A,(HL)
    AND 0xDF
    CP C
    JR NZ,.incMismatch
    INC HL
    INC DE
    DJNZ .cmpInc
    POP BC
    POP HL
    SCF
    RET
.incMismatch:
    POP BC
    POP HL
    JR .scanNext
.noInc:
    OR A
    RET
.incErr:
    SCF
    RET

LaunchSideUnit:
    LD A,(CurFileIdx)
    LD HL,FileUnits
    LD E,A
    LD D,0
    ADD HL,DE
    LD A,(HL)
    LD (ActiveUnit),A
    CALL SelectUnit
    CALL InitRpc
    CALL RpcReset
    CALL RpcClear

    LD A,(CurFileIdx)
    CALL GetFileFcb
    LD HL,CurFcb
    EX DE,HL
    LD BC,12
    LDIR
    LD HL,CurFcb+12
    LD B,24
.zeroLdFcb:
    LD (HL),0
    INC HL
    DJNZ .zeroLdFcb
    LD DE,CurFcb
    LD C,15
    CALL BDOS
    INC A
    RET Z
    LD HL,HeapStart
    LD (SrcLoadPtr),HL
    LD HL,0
    LD (SrcLoadLen),HL
.readSrcLoop:
    LD DE,MapBuf
    LD C,26
    CALL BDOS
    LD DE,CurFcb
    LD C,20
    CALL BDOS
    OR A
    JR NZ,.readSrcEnd
    LD HL,MapBuf
    LD DE,(SrcLoadPtr)
    LD BC,128
    LDIR
    LD (SrcLoadPtr),DE
    LD HL,(SrcLoadLen)
    LD BC,128
    ADD HL,BC
    LD (SrcLoadLen),HL
    LD A,H
    CP 0x20
    JR C,.readSrcLoop
.readSrcEnd:
    LD DE,CurFcb
    LD C,16
    CALL BDOS

    LD HL,SideHeaderBuf
    LD (HL),0xC3
    INC HL
    LD (HL),LOW(SideStart)
    INC HL
    LD (HL),HIGH(SideStart)
    INC HL
    LD (HL),'S'
    INC HL
    LD (HL),'I'
    INC HL
    LD (HL),'D'
    INC HL
    LD (HL),'E'
    INC HL
    LD (HL),0
    INC HL
    LD (HL),0x00
    INC HL
    LD (HL),0x60
    INC HL
    LD DE,(SrcLoadLen)
    LD (HL),E
    INC HL
    LD (HL),D
    INC HL
    LD (HL),0x00
    INC HL
    LD (HL),0x80
    INC HL
    LD (HL),0
    INC HL
    LD (HL),0
    INC HL
    LD B,48
.zeroHdr:
    LD (HL),0
    INC HL
    DJNZ .zeroHdr

    LD HL,0x0000
    LD DE,SideHeaderBuf
    LD BC,64
    CALL RpcLoadMem

    LD HL,0x0100
    LD DE,0x0100
    LD BC,HcasmCodeEnd - 0x0100
    CALL RpcLoadMem

    LD HL,0x6000
    LD DE,HeapStart
    LD BC,(SrcLoadLen)
    CALL RpcLoadMem

    CALL RpcStart
    RET

RpcLoadMem:
    PUSH HL
    PUSH DE
    PUSH BC
    LD BC,0x79FD
    LD A,1
    OUT (C),A

    POP BC
    PUSH BC
    LD HL,8
    ADD HL,BC
    EX DE,HL
    LD A,4
    LD (RpcRequest+1),A
    LD (RpcRequest+4),DE
    XOR A
    LD (RpcRequest+6),A
    LD (RpcRequest+7),A

    LD HL,RpcRequest+8
    LD B,8
.incLdId:
    INC (HL)
    JR NZ,.ldIdDone
    INC HL
    DJNZ .incLdId
.ldIdDone:

    LD HL,RpcRequest
    LD DE,40
    CALL WriteToPort

    POP BC
    POP DE
    POP HL
    PUSH DE
    PUSH BC
    LD (MemFrame),HL
    XOR A
    LD (MemFrame+2),A
    LD (MemFrame+3),A
    LD (MemFrame+4),BC
    LD (MemFrame+6),A
    LD (MemFrame+7),A
    LD HL,MemFrame
    LD DE,8
    CALL WriteToPort

    POP BC
    POP HL
    LD D,B
    LD E,C
    CALL WriteToPort

    LD BC,0x79FD
    LD A,2
    OUT (C),A

; The root answers a request as it is submitted: the 65536 reads guard the
; protocol, they are not a time. A root that left it unanswered has no reply
; to read (hc2000-clock-based-timing: this used to read it anyway).
    LD BC,0x77FD
    LD DE,0
.waitLoad:
    IN A,(C)
    AND 2
    JR NZ,.haveLoadResp
    DEC DE
    LD A,D
    OR E
    JR NZ,.waitLoad
    JP RpcNoAnswer
.haveLoadResp:
    LD HL,RpcResponse
    LD DE,40
    CALL ReadFromPort

    LD BC,0x79FD
    LD A,5
    OUT (C),A

    LD HL,RpcResponse+16
    LD DE,RpcRequest+16
    LD BC,24
    LDIR
    RET

CollectSideUnit:
    LD A,(CurFileIdx)
    LD HL,FileUnits
    LD E,A
    LD D,0
    ADD HL,DE
    LD A,(HL)
    LD (ActiveUnit),A
    CALL SelectUnit

.pollUnit:
    CALL RpcQuery
    LD A,(RpcResponse+2)
    CP 3
    JR Z,.unitHalted
    CP 4
    JR Z,.unitHalted
    JR .pollUnit
.unitHalted:
    CALL RpcPause

    LD HL,0x0000
    LD DE,64
    CALL RpcReadMem

    LD A,(RpcResponse+40+7)
    CP 1
    JP NZ,.unitFailed

    LD HL,(RpcResponse+40+14)
    LD (OutCount),HL

    LD A,(CurFileIdx)
    CALL GetFileFcb
    LD HL,OutFcb
    EX DE,HL
    LD BC,9
    LDIR
    CALL SetOutType
    LD HL,OutFcb+12
    LD B,24
.zeroOutFcb:
    LD (HL),0
    INC HL
    DJNZ .zeroOutFcb

    LD DE,OutFcb
    LD C,19
    CALL BDOS
    LD DE,OutFcb
    LD C,22
    CALL BDOS
    INC A
    JP Z,.closeOutFile

    LD HL,(OutCount)
    LD A,H
    OR L
    JR Z,.closeOutFile
    CALL StreamUnitToDisk

.closeOutFile:
    LD DE,OutFcb
    LD C,16
    CALL BDOS

    LD DE,MsgDone
    CALL PrintZ
    LD HL,(OutCount)
    CALL PrintDec
    LD DE,MsgBytes
    CALL PrintZ
    RET

.unitFailed:
    LD HL,(RpcResponse+40+16)
    LD (LineNo),HL
    LD A,(CurFileIdx)
    CALL GetFileFcb
    INC DE
    LD HL,CurFcb+1
    EX DE,HL
    LD BC,8
    LDIR
    LD HL,CurFcb+9
    LD (HL),'A'
    INC HL
    LD (HL),'S'
    INC HL
    LD (HL),'M'
    LD HL,CurFcb+1
    LD B,8
    CALL Error.name
    LD E,'.'
    LD C,2
    CALL BDOS
    LD HL,CurFcb+9
    LD B,3
    CALL Error.name
    LD E,'('
    LD C,2
    CALL BDOS
    LD HL,(LineNo)
    CALL PrintDec
    LD DE,MsgErrMid
    CALL PrintZ
    LD DE,RpcResponse+40+18
    CALL PrintZ
    LD DE,MsgCrLf
    CALL PrintZ
    LD A,(CurFileIdx)
    CALL GetFileFcb
    LD HL,OutFcb
    EX DE,HL
    LD BC,9
    LDIR
    CALL SetOutType
    LD DE,OutFcb
    LD C,19
    CALL BDOS
    RET

StreamUnitToDisk:
    LD BC,0x79FD
    LD A,1
    OUT (C),A

    LD A,5
    LD (RpcRequest+1),A
    LD HL,8
    LD (RpcRequest+4),HL
    XOR A
    LD (RpcRequest+6),A
    LD (RpcRequest+7),A

    LD HL,RpcRequest+8
    LD B,8
.incStId:
    INC (HL)
    JR NZ,.stIdDone
    INC HL
    DJNZ .incStId
.stIdDone:

    LD HL,RpcRequest
    LD DE,40
    CALL WriteToPort

    LD HL,0x8000
    LD (MemFrame),HL
    XOR A
    LD (MemFrame+2),A
    LD (MemFrame+3),A
    LD HL,(OutCount)
    LD (MemFrame+4),HL
    LD (MemFrame+6),A
    LD (MemFrame+7),A
    LD HL,MemFrame
    LD DE,8
    CALL WriteToPort

    LD BC,0x79FD
    LD A,2
    OUT (C),A

    LD BC,0x77FD
    LD DE,0
.waitStream:
    IN A,(C)
    AND 2
    JR NZ,.haveStream
    DEC DE
    LD A,D
    OR E
    JR NZ,.waitStream
    JP RpcNoAnswer
.haveStream:
    LD HL,RpcResponse
    LD DE,40
    CALL ReadFromPort

    LD HL,(OutCount)
    LD (StreamBytesLeft),HL
.streamSectorLoop:
    LD HL,(StreamBytesLeft)
    LD A,H
    OR L
    JR Z,.streamDone
    LD BC,128
    OR A
    SBC HL,BC
    JR NC,.streamFullSector
    ADD HL,BC
    LD (StreamBytesLeft),HL
    LD DE,(StreamBytesLeft)
    LD HL,OutBuf
    CALL ReadFromPort
    LD HL,(StreamBytesLeft)
    LD A,128
    SUB L
    LD B,A
    LD A,L
    LD E,A
    LD D,0
    LD HL,OutBuf
    ADD HL,DE
.padLoop:
    LD (HL),0
    INC HL
    DJNZ .padLoop
    LD DE,OutBuf
    LD C,26
    CALL BDOS
    LD DE,OutFcb
    LD C,21
    CALL BDOS
    JR .streamDone
.streamFullSector:
    LD (StreamBytesLeft),HL
    LD HL,OutBuf
    LD DE,128
    CALL ReadFromPort
    LD DE,OutBuf
    LD C,26
    CALL BDOS
    LD DE,OutFcb
    LD C,21
    CALL BDOS
    JR .streamSectorLoop
.streamDone:
    LD BC,0x79FD
    LD A,5
    OUT (C),A

    LD HL,RpcResponse+16
    LD DE,RpcRequest+16
    LD BC,24
    LDIR
    RET

; RpcNoAnswer: the X5's root left a request unanswered; nothing from the
; units can be trusted, so the run ends here and says so.
RpcNoAnswer:
    LD DE,MsgNoAnswer
    CALL PrintZ
    JP Exit

SelectUnit:
    LD BC,0x7BFD
    OUT (C),A
    LD BC,0x7AFD
    XOR A
    OUT (C),A
    RET

InitRpc:
    LD HL,RpcRequest
    LD (HL),0
    LD DE,RpcRequest+1
    LD BC,39
    LDIR
    LD A,1
    LD (RpcRequest),A
    LD (RpcRequest+8),A
    CALL RpcQuery
    RET

RpcQuery:
    LD A,1
    LD HL,DummyZero
    LD DE,0
    JP RpcExec

RpcReset:
    LD A,2
    LD HL,DummyZero
    LD DE,0
    JP RpcExec

RpcClear:
    LD A,3
    LD HL,ClearByte
    LD DE,1
    JP RpcExec

RpcPause:
    LD A,6
    LD HL,DummyZero
    LD DE,0
    JP RpcExec

RpcStart:
    LD A,7
    LD HL,DummyZero
    LD DE,0
    JP RpcExec

RpcReadMem:
    LD (MemFrame),HL
    XOR A
    LD (MemFrame+2),A
    LD (MemFrame+3),A
    LD (MemFrame+4),DE
    LD (MemFrame+6),A
    LD (MemFrame+7),A
    LD A,5
    LD HL,MemFrame
    LD DE,8
    JP RpcExec

RpcExec:
    LD (RpcRequest+1),A
    LD (RpcPayloadPtr),HL
    LD (RpcRequest+4),DE
    XOR A
    LD (RpcRequest+6),A
    LD (RpcRequest+7),A

    LD HL,RpcRequest+8
    LD B,8
.incRpcId:
    INC (HL)
    JR NZ,.rpcIdDone
    INC HL
    DJNZ .incRpcId
.rpcIdDone:

    LD BC,0x79FD
    LD A,1
    OUT (C),A

    LD HL,RpcRequest
    LD DE,40
    CALL WriteToPort

    LD HL,(RpcPayloadPtr)
    LD DE,(RpcRequest+4)
    CALL WriteToPort

    LD BC,0x79FD
    LD A,2
    OUT (C),A

    LD BC,0x77FD
    LD DE,0
.waitRpc:
    IN A,(C)
    AND 2
    JR NZ,.haveRpcResp
    DEC DE
    LD A,D
    OR E
    JR NZ,.waitRpc
    SCF
    RET
.haveRpcResp:
    LD HL,RpcResponse
    LD DE,40
    CALL ReadFromPort

    LD DE,(RpcResponse+4)
    LD A,D
    OR E
    JR Z,.rpcDrainDone
    LD HL,RpcResponse+40
    CALL ReadFromPort
.rpcDrainDone:
    LD BC,0x79FD
    LD A,5
    OUT (C),A

    LD HL,RpcResponse+16
    LD DE,RpcRequest+16
    LD BC,24
    LDIR
    OR A
    RET

WriteToPort:
    LD A,D
    OR E
    RET Z
    LD BC,0x78FD
.wLoop:
    LD A,(HL)
    OUT (C),A
    INC HL
    DEC DE
    LD A,D
    OR E
    JR NZ,.wLoop
    RET

ReadFromPort:
    LD A,D
    OR E
    RET Z
    LD BC,0x78FD
.rLoop:
    IN A,(C)
    LD (HL),A
    INC HL
    DEC DE
    LD A,D
    OR E
    JR NZ,.rLoop
    RET

SideStart:
    LD SP,StackTop
    LD A,1
    LD (IsSideUnit),A
    XOR A
    LD (HasPagedRam),A
    LD HL,0xFF00
    LD (MemTop),HL
    LD HL,0xC000
    LD (HeapPtr),HL
    LD HL,0x6000
    LD (SrcStart),HL
    LD HL,(0x000A)
    LD DE,0x6000
    ADD HL,DE
    LD (SrcEnd),HL
    XOR A
    LD (Pass),A
    CALL SymInit
    CALL RunPass
    LD A,1
    LD (Pass),A
    LD HL,0x8000
    LD (OutPtr),HL
    LD HL,0
    LD (OutCount),HL
    CALL RunPass
    LD HL,(OutCount)
    LD (0x000E),HL
    LD A,1
    LD (0x0007),A
    HALT

; RunPass: the whole source once, from its first line.
RunPass:
    CALL DefineTargets
    LD HL,0
    LD (Physical),HL
    LD (Physical+2),HL
    LD (Logical),HL
    LD (Logical+2),HL
    LD (LineNo),HL
    XOR A
    LD (CpuArch),A
    LD (AdlMode),A
    LD (ScopeLen),A
    LD (CondDepth),A
    INC A
    LD (Active),A
    XOR A
    LD (IncDepth),A
    LD (PhaseDepth),A
    LD (MacSkip),A
    LD (Patching),A
    LD H,A
    LD L,A
    LD (PhaseOffset),HL
    LD (PhaseOffset+2),HL
    LD (MacEntry),HL
    DEC HL
    LD (CurRecord),HL
    LD A,(IsSideUnit)
    OR A
    JR NZ,.sideInit
    LD HL,SrcFcb
    LD DE,CurFcb
    LD BC,12
    LDIR
    LD A,(StartUser)
    LD (CurUser),A
    CALL SetUser
    LD HL,MainPath
    LD DE,CurPath
    CALL CopyZ
    LD HL,CurFcb+12       ; a fresh FCB: everything after the name is zero
    LD B,24
.zero:
    LD (HL),0
    INC HL
    DJNZ .zero
    LD DE,CurFcb
    LD C,15
    CALL BDOS
    INC A
    JP Z,ErrNoSource
    LD A,128
    LD (BufPos),A
    JR .line
.sideInit:
    LD HL,(SrcStart)
    LD (SrcPtr),HL
.line:
    CALL ReadLine
    JR C,.end
    LD HL,(MacEntry)      ; a macro's body: its parameters are replaced
    LD A,H
    OR L
    CALL NZ,SubstLine
    CALL ProcessLine
    JR .line
.end:
    LD A,(IncDepth)       ; the end of an included file: on with the file that included it
    OR A
    JR Z,.finish
    CALL IncludePop
    JR .line
.finish:
    LD A,(MacSkip)
    OR A
    JR Z,.closed
    LD HL,MsgMacroOpen
    JP Error
.closed:
    LD A,(CondDepth)
    OR A
    JR NZ,.errIf
    LD A,(Patching)
    OR A
    RET Z
    LD HL,MsgPatchUnclosed
    JP Error
.errIf:
    LD HL,MsgUnclosedIf
    JP Error

; ---------------------------------------------------------------------------
; The source reader
; ---------------------------------------------------------------------------
; ReadChar: A = the next character of the source; carry at its end (the
; first 0x1A, or the end of the file). The end is returned again and again.
ReadChar:
    LD A,(IsSideUnit)
    OR A
    JR Z,.cpmRead
    LD HL,(SrcPtr)
    LD DE,(SrcEnd)
    OR A
    SBC HL,DE
    JR NC,.sideEof
    ADD HL,DE
    LD A,(HL)
    INC HL
    LD (SrcPtr),HL
    CP 0x1A
    JR Z,.sideEof
    OR A
    RET
.sideEof:
    SCF
    RET
.cpmRead:
    LD A,(BufPos)
    CP 128
    JR C,.have
    LD A,(CurUser)        ; the file's own folder
    CALL SetUser
    LD DE,SrcBuf
    LD C,26
    CALL BDOS
    LD DE,CurFcb
    LD C,20
    CALL BDOS
    OR A
    JR NZ,.eof
    LD HL,(CurRecord)     ; which record of the file the buffer holds
    INC HL
    LD (CurRecord),HL
    XOR A
    LD (BufPos),A
.have:
    LD E,A
    LD D,0
    LD HL,SrcBuf
    ADD HL,DE
    LD A,(HL)
    CP 0x1A
    JR Z,.eof
    LD HL,BufPos
    INC (HL)
    OR A
    RET
.eof:
    SCF
    RET

; ReadLine: the next line into LineBuf, zero-terminated, without its CR LF.
; Carry when the source has no more lines.
ReadLine:
    LD HL,LineBuf
    LD BC,0
.next:
    PUSH HL
    PUSH BC
    CALL ReadChar
    POP BC
    POP HL
    JR C,.eof
    CP 0x0A
    JR Z,.done
    CP 0x0D
    JR Z,.next
    LD D,A
    LD A,B
    CP LineMax >> 8
    JR C,.notlong
    JR NZ,.long
    LD A,C
    CP LineMax & 0xFF
    JR NC,.long
.notlong:
    LD (HL),D
    INC HL
    INC BC
    JR .next
.eof:
    LD A,B
    OR C
    JR NZ,.done           ; a last line without a line end
    SCF
    RET
.done:
    LD (HL),0
    LD HL,(LineNo)
    INC HL
    LD (LineNo),HL
    OR A
    RET
.long:
    LD HL,(LineNo)
    INC HL
    LD (LineNo),HL
    LD HL,MsgLineLong
    JP Error

; ---------------------------------------------------------------------------
; The line parser: LabelPtr/LabelLen (0 = no label), OpBuf/OpLen (the
; operation in upper case, 0 = none) and ArgPtr (the rest, trimmed).
; ---------------------------------------------------------------------------
; IsIdStart / IsIdChar: carry when A cannot start / continue a name.
IsIdStart:
    CP '.'
    RET Z
    CP '_'
    RET Z
IsLetter:
    CP 'A'
    RET C
    CP 'Z'+1
    JR C,.yes
    CP 'a'
    RET C
    CP 'z'+1
    CCF
    RET
.yes:
    OR A
    RET
IsIdChar:
    CALL IsIdStart
    RET NC
IsDigit:
    CP '0'
    RET C
    CP '9'+1
    CCF
    RET

; IsSpace: Z when A is a space or a tab.
IsSpace:
    CP ' '
    RET Z
    CP 9
    RET

; SkipSpace: HL past spaces and tabs.
SkipSpace:
    LD A,(HL)
    CALL IsSpace
    RET NZ
    INC HL
    JR SkipSpace

; Upper: A in upper case.
Upper:
    CP 'a'
    RET C
    CP 'z'+1
    RET NC
    SUB 0x20
    RET

; StripComment: ends LineBuf at the first ; that is not inside "..." or 'c'.
StripComment:
    LD HL,LineBuf
    LD B,0                ; 1 inside a string
.scan:
    LD A,(HL)
    OR A
    RET Z
    CP '"'
    JR NZ,.notquote
    LD A,B
    XOR 1
    LD B,A
    JR .step
.notquote:
    LD C,A
    LD A,B
    OR A
    JR NZ,.step
    LD A,C
    CP 0x27
    JR NZ,.notchar
    INC HL                ; 'c' : skip the character and its closing quote
    LD A,(HL)
    OR A
    RET Z
    INC HL
    LD A,(HL)
    CP 0x27
    JR Z,.step
    DEC HL                ; not a character constant after all
    DEC HL
    JR .step
.notchar:
    CP ';'
    JR NZ,.step
    LD (HL),0
    RET
.step:
    INC HL
    JR .scan

; ScanName: HL at a name start -> HL after the name; B = its length.
ScanName:
    LD B,0
.more:
    LD A,(HL)
    CALL IsIdChar
    RET C
    INC HL
    INC B
    JR .more

Parse:
    XOR A
    LD (LabelLen),A
    LD (OpLen),A
    LD (OpBuf),A
    CALL StripComment
    LD HL,LineBuf
    CALL SkipSpace
    LD (ArgPtr),HL
    LD A,(HL)
    OR A
    RET Z                 ; an empty line
    LD (TextPtr),HL
    CALL IsIdStart
    JR NC,.name
    CALL IsDigit
    JP C,.nolabel
    INC HL                ; a single digit: a temporary label when a colon follows
    CALL SkipSpace
    LD A,(HL)
    CP ':'
    JP NZ,.nolabel
    LD HL,MsgNoTemp
    JP Error
.name:
    PUSH HL
    CALL ScanName         ; HL after the name, B its length
    POP DE                ; DE = the name
    LD (NamePtr),DE
    LD A,B
    LD (NameLen),A
    LD (AfterName),HL
    CALL SkipSpace
    LD A,(HL)
    CP ':'
    JR NZ,.nocolon
    INC HL                ; NAME:
    LD (TextPtr),HL
    JR .label
.nocolon:
    CP '='
    JR NZ,.noequals
    INC HL                ; NAME = value
    LD (ArgPtr),HL
    LD A,'='
    LD (OpBuf),A
    XOR A
    LD (OpBuf+1),A
    INC A
    LD (OpLen),A
    CALL .takelabel
    JP .args
.noequals:
    LD DE,(AfterName)     ; NAME EQU / NAME MACRO need a space after the name
    LD A,(DE)
    CALL IsSpace
    JR NZ,.column
    PUSH HL
    LD DE,WordEqu
    CALL WordIs
    POP HL
    JR Z,.definition
    PUSH HL
    LD DE,WordMacro
    CALL WordIs
    POP HL
    JR NZ,.column
.definition:
    LD (TextPtr),HL
    JR .label
.column:
    LD HL,(TextPtr)       ; a name in the first column that is no operation is a label
    LD DE,LineBuf
    OR A
    SBC HL,DE
    JR NZ,.nolabel
    CALL NameIsOperation
    JR Z,.nolabel
    LD HL,(AfterName)
    LD (TextPtr),HL
.label:
    CALL .takelabel
.nolabel:
    LD HL,(TextPtr)
    CALL SkipSpace
    LD A,(HL)
    OR A
    RET Z
    LD DE,OpBuf           ; the operation, in upper case
    LD B,0
.op:
    LD A,(HL)
    OR A
    JR Z,.opdone
    CALL IsSpace
    JR Z,.opdone
    CALL Upper
    LD C,A
    LD A,B
    CP 31
    JR NC,.opskip
    LD A,C
    LD (DE),A
    INC DE
    INC B
.opskip:
    INC HL
    JR .op
.opdone:
    XOR A
    LD (DE),A
    LD A,B
    LD (OpLen),A
    LD (ArgPtr),HL
.args:
    LD HL,(ArgPtr)        ; the rest, without the spaces around it
    CALL SkipSpace
    LD (ArgPtr),HL
    LD D,H
    LD E,L
.end:
    LD A,(HL)
    OR A
    JR Z,.trim
    INC HL
    JR .end
.trim:
    OR A
    SBC HL,DE
    ADD HL,DE
    RET Z
    DEC HL
    LD A,(HL)
    CALL IsSpace
    RET NZ
    LD (HL),0
    JR .trim
.takelabel:
    LD HL,(NamePtr)
    LD (LabelPtr),HL
    LD A,(NameLen)
    LD (LabelLen),A
    RET

; WordIs: Z when the word at HL is the upper-case counted word at DE and
; ends there (no name character follows).
WordIs:
    LD A,(DE)
    LD B,A
    INC DE
.cmp:
    LD A,(HL)
    CALL Upper
    LD C,A
    LD A,(DE)
    CP C
    RET NZ
    INC HL
    INC DE
    DJNZ .cmp
    LD A,(HL)
    CALL IsWordChar
    JR C,.ends
    OR 1                  ; a longer word: NZ
    RET
.ends:
    XOR A
    RET
; IsWordChar: carry when A is not a letter, digit or underscore.
IsWordChar:
    CP '_'
    RET Z
    CALL IsLetter
    RET NC
    JP IsDigit

; NameIsOperation: Z when the name at NamePtr/NameLen is a directive or an
; instruction (so it is not a label when it stands in the first column).
NameIsOperation:
    LD HL,(NamePtr)
    LD DE,WordBuf
    LD A,(NameLen)
    CP 32
    JR NC,.no
    LD B,A
    LD (WordLen),A
.copy:
    LD A,(HL)
    CALL Upper
    LD (DE),A
    INC HL
    INC DE
    DJNZ .copy
    LD HL,Conditionals
    CALL FindWord
    RET Z
    LD HL,Directives
    CALL FindWord
    RET Z
    LD HL,OpMnemonics
    CALL FindWord
    RET Z
    CALL SplitEz80Suffix
    LD A,(HasSuffix)
    OR A
    JR Z,.chkMac
    LD HL,OpMnemonics
    CALL FindWord
    RET Z
.chkMac:
    JP MacroFind
.no:
    OR 1
    RET

; FindWord: looks WordBuf/WordLen up in the list at HL (a length byte, the
; name, a word; a zero length ends it). Z and HL = the word when found.
FindWord:
    LD A,(HL)
    OR A
    JR Z,.missing
    LD B,A
    LD A,(WordLen)
    CP B
    JR NZ,.skip
    PUSH HL
    INC HL
    LD DE,WordBuf
.cmp:
    LD A,(DE)
    CP (HL)
    JR NZ,.differ
    INC HL
    INC DE
    DJNZ .cmp
    POP DE
    LD E,(HL)
    INC HL
    LD D,(HL)
    EX DE,HL
    XOR A
    RET
.differ:
    POP HL
    LD B,(HL)
.skip:
    LD E,B
    LD D,0
    ADD HL,DE
    INC HL
    INC HL
    INC HL
    JR FindWord
.missing:
    OR 1
    RET

; ---------------------------------------------------------------------------
; One line
; ---------------------------------------------------------------------------
ProcessLine:
    CALL Parse
    LD HL,(Logical)       ; $ is the address the line begins at, all along the line
    LD (LineLogical),HL
    LD HL,(Logical+2)
    LD (LineLogical+2),HL
    LD HL,OpBuf
    LD DE,WordBuf
    LD BC,32
    LDIR
    LD A,(OpLen)
    LD (WordLen),A
    LD A,(MacSkip)        ; inside a macro's definition only its end is looked for
    OR A
    JR Z,.live
    LD HL,OpBuf
    LD DE,WordMacro
    CALL WordIs
    JR NZ,.notnested
    LD HL,MacSkip
    INC (HL)
    RET
.notnested:
    LD HL,OpBuf
    LD DE,WordEndm
    CALL WordIs
    RET NZ
    LD HL,MacSkip
    DEC (HL)
    RET
.live:
    LD HL,Conditionals    ; IF, ELSE and ENDIF are seen in skipped text too
    CALL FindWord
    JR NZ,.plain
    JP (HL)
.plain:
    LD HL,OpBuf
    LD DE,WordMacro
    CALL WordIs
    JP Z,DoMacroDef
    LD HL,OpBuf
    LD DE,WordEndm
    CALL WordIs
    JR NZ,.notendm
    LD HL,(MacEntry)      ; the end of a macro's body: on with the line after its use
    LD A,H
    OR L
    JP NZ,IncludePop
    LD A,(Active)
    OR A
    RET Z
    LD HL,MsgEndm
    JP Error
.notendm:
    LD A,(Active)
    OR A
    RET Z
    LD A,(LabelLen)
    OR A
    JR Z,.operation
    LD A,(OpLen)          ; NAME EQU value / NAME = value
    CP 1
    JR NZ,.notequals
    LD A,(OpBuf)
    CP '='
    JR NZ,.notequals
    LD HL,(ArgPtr)
    CALL Eval
    LD A,1
    JP Define
.notequals:
    LD A,(OpLen)
    CP 3
    JR NZ,.address
    LD HL,OpBuf
    LD DE,WordEqu
    CALL WordIs
    JR NZ,.address
    LD HL,(ArgPtr)
    CALL Eval
    XOR A
    JP Define
.address:
    LD HL,(Logical)       ; NAME alone, or before an operation: the address here
    LD DE,(Logical+2)
    XOR A
    CALL Define
.operation:
    LD A,(OpLen)
    OR A
    RET Z
    CALL MacroFind
    JP Z,MacroExpand
    LD HL,Directives
    CALL FindWord
    JP NZ,Instruction
    JP (HL)

; IF expression / ELSE / ENDIF, nested to CondMax. Each level keeps whether
; the text around it was active, its own condition, and whether ELSE came.
DoIf:
    LD A,(CondDepth)
    CP CondMax
    JR C,.room
    LD HL,MsgIfDeep
    JP Error
.room:
    LD A,(Active)
    OR A
    JR Z,.have            ; inside skipped text the condition is not looked at
    LD HL,(ArgPtr)
    CALL Eval
    LD A,H
    OR L
    OR D
    OR E
    JR Z,.have
    LD A,1
.have:
    LD C,A                ; this IF's condition
    LD A,(Active)
    LD B,A                ; the state around it
    LD A,(CondDepth)
    LD E,A
    LD D,0
    LD HL,CondStack
    ADD HL,DE
    LD A,B
    ADD A,A
    OR C
    LD (HL),A             ; bit 1 parent, bit 0 condition, bit 2 else seen
    LD HL,CondDepth
    INC (HL)
    LD A,C
    LD (Active),A
    RET
DoElse:
    CALL CondTop
    BIT 2,(HL)
    JR Z,.first
    LD HL,MsgElseTwice
    JP Error
.first:
    SET 2,(HL)
    LD A,(HL)
    AND 3
    CP 2                  ; active only when the parent is and the IF was not
    LD A,0
    JR NZ,.set
    INC A
.set:
    LD (Active),A
    RET
DoEndif:
    CALL CondTop
    LD A,(HL)
    RRCA
    AND 1
    LD (Active),A
    LD HL,CondDepth
    DEC (HL)
    RET
CondTop:
    LD A,(CondDepth)
    OR A
    JR NZ,.have
    LD HL,MsgNoIf
    JP Error
.have:
    DEC A
    LD E,A
    LD D,0
    LD HL,CondStack
    ADD HL,DE
    RET

; ---------------------------------------------------------------------------
; Operands: the text after the operation, split at the commas that are not
; inside a string, a character constant or parentheses.
; ---------------------------------------------------------------------------
; NextOperand: the next operand copied to the buffer at DE, zero-terminated
; and trimmed; A = its length. Carry when there is none. ArgPtr moves on.
NextOperand:
    LD HL,(ArgPtr)
    CALL SkipSpace
    LD A,(HL)
    OR A
    JR NZ,.some
    LD A,(ArgComma)       ; nothing left: an error after a comma
    OR A
    JP NZ,.empty
    SCF
    RET
.some:
    XOR A
    LD (ArgComma),A
    PUSH DE               ; the start of the copy
    LD B,0                ; parenthesis depth
    LD C,0                ; 1 inside a string
.copy:
    LD A,(HL)
    OR A
    JR Z,.last
    CP '"'
    JR NZ,.notquote
    LD A,C
    XOR 1
    LD C,A
    LD A,'"'
    JR .put
.notquote:
    INC C
    DEC C
    JR NZ,.put
    CP 0x27
    JR NZ,.notchar
    INC HL
    INC HL
    LD A,(HL)
    DEC HL
    DEC HL
    CP 0x27
    LD A,0x27
    JR NZ,.put
    LD (DE),A             ; 'c' goes over whole
    INC DE
    INC HL
    LD A,(HL)
    LD (DE),A
    INC DE
    INC HL
    LD A,(HL)
    JR .put
.notchar:
    CP '('
    JR NZ,.notopen
    INC B
    JR .put
.notopen:
    CP ')'
    JR NZ,.notclose
    DEC B
    JR .put
.notclose:
    CP ','
    JR NZ,.put
    INC B
    DEC B
    JR NZ,.put
    INC HL                ; a comma between operands
    LD A,1
    LD (ArgComma),A
    JR .end
.put:
    LD (DE),A
    INC DE
    INC HL
    JR .copy
.last:
    LD A,B
    OR C
    JR Z,.end
    LD HL,MsgUnclosed
    JP Error
.end:
    LD (ArgPtr),HL
    POP HL                ; the start of the copy
.trim:
    EX DE,HL              ; HL = the end, DE = the start
    OR A
    SBC HL,DE
    ADD HL,DE
    JR Z,.empty
    DEC HL
    LD A,(HL)
    CALL IsSpace
    JR NZ,.keep
    EX DE,HL
    JR .trim
.keep:
    INC HL
    LD (HL),0
    OR A
    SBC HL,DE
    LD A,L
    OR A
    RET
.empty:
    LD HL,MsgEmptyOperand
    JP Error

; ArgsBegin: before the first NextOperand of a line.
ArgsBegin:
    XOR A
    LD (ArgComma),A
    RET

; OneOperand: the line's single operand in Operand1, or an error.
OneOperand:
    CALL ArgsBegin
    LD DE,Operand1
    CALL NextOperand
    JR C,.wrong
    LD DE,Operand2
    CALL NextOperand
    RET C
.wrong:
    LD HL,MsgOperands
    JP Error

; ---------------------------------------------------------------------------
; The directives
; ---------------------------------------------------------------------------
DoOrg:
    CALL OneOperand
    LD HL,Operand1
    CALL Eval
    CALL AsAddress
    LD (Physical),HL
    LD (Physical+2),DE
    CALL AddPhaseOffset
    LD (Logical),HL
    LD (Logical+2),DE
    RET

; AddPhaseOffset: DEHL = DEHL + PhaseOffset (32-bit).
AddPhaseOffset:
    LD BC,(PhaseOffset)
    ADD HL,BC
    PUSH HL
    EX DE,HL
    LD BC,(PhaseOffset+2)
    ADC HL,BC
    EX DE,HL
    POP HL
    RET

; AsAddress: DEHL must be 0..65535 (or 0..16777215 on EZ80).
AsAddress:
    LD A,(CpuArch)
    CP 2
    JR Z,.ez80Addr
    LD A,D
    OR E
    RET Z
    LD HL,MsgAddress
    JP Error
.ez80Addr:
    LD A,D
    OR A
    RET Z
    LD HL,MsgAddress24
    JP Error

DoEqu:
    LD HL,MsgNeedsLabel
    JP Error

; DB / DM: bytes and "strings".
DoDb:
    CALL ArgsBegin
    LD DE,Operand1
    CALL NextOperand
    JR C,NoData
.operand:
    LD A,(Operand1)
    CP '"'
    JR NZ,.value
    LD HL,Operand1+1
.string:
    LD A,(HL)
    OR A
    JR Z,.badstring
    CP '"'
    JR NZ,.char
    INC HL
    LD A,(HL)
    CP '"'                ; "" inside a string is one quote
    JR Z,.char
    OR A
    JR NZ,.badstring
    JR .more
.char:
    PUSH HL
    CALL Emit
    POP HL
    INC HL
    JR .string
.value:
    LD HL,Operand1
    CALL Eval
    CALL AsByte
    CALL Emit
.more:
    LD DE,Operand1
    CALL NextOperand
    JR NC,.operand
    RET
.badstring:
    LD HL,MsgString
    JP Error
NoData:
    LD HL,MsgNoData
    JP Error

; AsByte: A = the low byte of DEHL, which in pass 2 must be -128..255.
AsByte:
    LD A,(Pass)
    OR A
    JR Z,.take
    LD A,D
    OR E
    OR H
    JR Z,.take            ; 0..255
    LD A,D
    AND E
    AND H
    INC A
    JR NZ,.range
    BIT 7,L               ; -128..-1
    JR NZ,.take
.range:
    LD HL,MsgByteRange
    JP Error
.take:
    LD A,L
    RET

DoDw:
    CALL ArgsBegin
    LD DE,Operand1
    CALL NextOperand
    JR C,NoData
.operand:
    LD HL,Operand1
    CALL Eval
    PUSH HL
    LD A,L
    CALL Emit
    POP HL
    LD A,H
    CALL Emit
    LD DE,Operand1
    CALL NextOperand
    JR NC,.operand
    RET

; DL / DW24 / DEFL: 24-bit little-endian values (eZ80)
DoDl:
    CALL ArgsBegin
    LD DE,Operand1
    CALL NextOperand
    JR C,NoData
.operand:
    LD HL,Operand1
    CALL Eval
    PUSH DE
    PUSH HL
    LD A,L
    CALL Emit
    POP HL
    LD A,H
    CALL Emit
    POP DE
    LD A,E
    CALL Emit
    LD DE,Operand1
    CALL NextOperand
    JR NC,.operand
    RET

; DS count[,fill]
DoDs:
    CALL ArgsBegin
    LD DE,Operand1
    CALL NextOperand
    JR C,.wrong
    LD HL,Operand1
    CALL Eval
    LD A,D                ; 0..65536
    OR A
    JR NZ,.range
    LD A,E
    CP 2
    JR NC,.range
    OR A
    JR Z,.count
    LD A,H
    OR L
    JR NZ,.range
.count:
    LD (Count),HL
    LD A,E
    LD (Count+2),A
    XOR A
    LD (Fill),A
    LD DE,Operand1
    CALL NextOperand
    JR C,.fill
    LD HL,Operand1
    CALL Eval
    CALL AsByte
    LD (Fill),A
    LD DE,Operand1
    CALL NextOperand
    JR NC,.wrong
.fill:
    LD HL,(Count)
    LD A,(Count+2)
    OR H
    OR L
    RET Z
    LD A,(Fill)
    CALL Emit
    LD HL,(Count)
    LD A,H
    OR L
    JR NZ,.dec
    LD A,(Count+2)
    DEC A
    LD (Count+2),A
.dec:
    DEC HL
    LD (Count),HL
    JR .fill
.wrong:
    LD HL,MsgDsOperands
    JP Error
.range:
    LD HL,MsgReserve
    JP Error

DoAssert:
    CALL OneOperand
    LD A,(Pass)
    OR A
    RET Z
    LD HL,Operand1
    CALL Eval
    LD A,H
    OR L
    OR D
    OR E
    RET NZ
    LD HL,MsgAssert
    JP Error

; INCLUDE "NAME.TYP": the file is read in place of the line, from the drive of
; the file that names it. A path before the name is passed over: the machine
; keeps a library's files together in one folder.
DoInclude:
    CALL OneOperand
    LD A,(IncDepth)
    CP IncMax
    JR C,.room
    LD HL,MsgIncDeep
    JP Error
.room:
    LD HL,Operand1
    LD A,(HL)
    CP '"'
    JP NZ,.bad
    INC HL
    LD D,H                ; DE = the name, after the last / before it
    LD E,L
.scan:
    LD A,(HL)
    OR A
    JP Z,.bad
    CP '"'
    JR Z,.scanned
    INC HL
    CP '/'
    JR NZ,.scan
    LD D,H
    LD E,L
    JR .scan
.scanned:
    LD (HL),0
    INC HL
    LD A,(HL)
    OR A
    JP NZ,.bad
    LD (IncLeaf),DE
    XOR A
    LD (IncFound),A
    LD A,(LibMode)        ; in the library: where the map says the path is
    OR A
    JR Z,.aside
    LD HL,Operand1+1
    CALL LibResolve
    JR C,.aside
    LD A,1
    LD (IncFound),A
.aside:
    LD A,(IncDepth)       ; the including file is put aside
    CALL IncSlot
    EX DE,HL
    LD HL,CurFcb
    LD BC,CurSize
    LDIR
    LD HL,IncDepth
    INC (HL)
    LD HL,CurFcb+1
    LD B,11
.blank:
    LD (HL),' '
    INC HL
    DJNZ .blank
    LD B,24
.zero:
    LD (HL),0
    INC HL
    DJNZ .zero
    LD HL,(IncLeaf)       ; not in the map: a file beside the including one
    LD A,(IncFound)
    OR A
    JR Z,.named
    LD A,(FoundUser)
    LD (CurUser),A
    LD HL,FoundPath
    LD DE,CurPath
    CALL CopyZ
    LD HL,FoundName
.named:
    LD DE,CurFcb+1
    LD B,8
.name:
    LD A,(HL)
    OR A
    JR Z,.open
    INC HL
    CP '.'
    JR Z,.type
    INC B
    DEC B
    JR Z,.long
    CALL Upper
    LD (DE),A
    INC DE
    DEC B
    JR .name
.type:
    LD DE,CurFcb+9
    LD B,3
.ext:
    LD A,(HL)
    OR A
    JR Z,.open
    INC HL
    CP '.'
    JR Z,.long
    INC B
    DEC B
    JR Z,.long
    CALL Upper
    LD (DE),A
    INC DE
    DEC B
    JR .ext
.open:
    LD A,(CurUser)
    CALL SetUser
    LD DE,CurFcb
    LD C,15
    CALL BDOS
    INC A
    JR Z,.missing
    LD A,128
    LD (BufPos),A
    LD HL,0
    LD (LineNo),HL
    LD (MacEntry),HL
    DEC HL
    LD (CurRecord),HL
    RET
.missing:
    CALL IncludePop       ; the error is the including line's
    LD HL,MsgIncMissing
    JP Error
.long:
    CALL IncludePop
    LD HL,MsgIncName
    JP Error
.bad:
    LD HL,MsgIncSyntax
    JP Error

; IncludePop: back to the file that included the one just read.
IncludePop:
    LD HL,IncDepth
    DEC (HL)
    LD A,(HL)
    CALL IncSlot
    LD DE,CurFcb
    LD BC,CurSize
    LDIR
    RET
; IncSlot: HL = where file A of the include stack is kept.
IncSlot:
    LD HL,IncStack
    LD DE,CurSize
    OR A
.add:
    RET Z
    ADD HL,DE
    DEC A
    JR .add

; PHASE address: the bytes go on where they were going, but labels count
; from the address given, for code that will run somewhere else. DEPHASE
; ends it. They nest to PhaseMax.
DoPhase:
    CALL OneOperand
    LD A,(PhaseDepth)
    CP PhaseMax
    JR C,.room
    LD HL,MsgPhaseDeep
    JP Error
.room:
    LD HL,Operand1
    CALL Eval
    CALL AsAddress
    LD (Logical),HL
    LD (Logical+2),DE
    LD BC,(Physical)
    OR A
    SBC HL,BC
    PUSH HL
    EX DE,HL
    LD BC,(Physical+2)
    SBC HL,BC
    EX DE,HL
    POP HL
    LD (PhaseOffset),HL
    LD (PhaseOffset+2),DE
    PUSH DE
    PUSH HL
    LD A,(PhaseDepth)
    CALL PhaseSlot
    POP BC
    LD (HL),C
    INC HL
    LD (HL),B
    INC HL
    POP BC
    LD (HL),C
    INC HL
    LD (HL),B
    LD HL,PhaseDepth
    INC (HL)
    RET
DoDephase:
    LD HL,(ArgPtr)
    LD A,(HL)
    OR A
    JR Z,.plain
    LD HL,MsgOperands
    JP Error
.plain:
    LD A,(PhaseDepth)
    OR A
    JR NZ,.open
    LD HL,MsgNoPhase
    JP Error
.open:
    DEC A
    LD (PhaseDepth),A
    LD HL,0
    LD DE,0
    JR Z,.outer
    DEC A                 ; back to the phase around it
    CALL PhaseSlot
    LD E,(HL)
    INC HL
    LD D,(HL)
    INC HL
    LD C,(HL)
    INC HL
    LD B,(HL)
    EX DE,HL
    LD D,B
    LD E,C
.outer:
    LD (PhaseOffset),HL
    LD (PhaseOffset+2),DE
    LD HL,(Physical)
    LD DE,(Physical+2)
    CALL AddPhaseOffset
    LD (Logical),HL
    LD (Logical+2),DE
    RET
; PhaseSlot: HL = where the 4-byte offset of phase A is kept.
PhaseSlot:
    ADD A,A
    ADD A,A
    LD C,A
    LD B,0
    LD HL,PhaseStack
    ADD HL,BC
    RET

Unsupported:
    LD HL,MsgUnsupported
    JP Error

DoPatch:
    LD HL,(ArgPtr)
    LD A,(HL)
    OR A
    JR NZ,.badOperands
    LD A,(Patching)
    OR A
    JR NZ,.errInside
    INC A
    LD (Patching),A
    RET
.badOperands:
    LD HL,MsgOperands
    JP Error
.errInside:
    LD HL,MsgPatchInside
    JP Error

DoEndPatch:
    LD HL,(ArgPtr)
    LD A,(HL)
    OR A
    JR NZ,.badOperands
    LD A,(Patching)
    OR A
    JR Z,.errWithout
    XOR A
    LD (Patching),A
    RET
.badOperands:
    LD HL,MsgOperands
    JP Error
.errWithout:
    LD HL,MsgEndWithout
    JP Error

DoCpu:
    LD HL,(ArgPtr)
    CALL SkipSpace
    LD A,(HL)
    OR A
    JR Z,.badCpu
    LD DE,WordBuf
    LD B,0
.cpuCopy:
    LD A,(HL)
    OR A
    JR Z,.cpuEnd
    CP ' '
    JR Z,.cpuEnd
    CP 9
    JR Z,.cpuEnd
    CP 'a'
    JR C,.cpuUp
    CP 'z'+1
    JR NC,.cpuUp
    SUB 32
.cpuUp:
    LD (DE),A
    INC HL
    INC DE
    INC B
    LD A,B
    CP 16
    JR C,.cpuCopy
    JR .badCpu
.cpuEnd:
    LD A,B
    LD (WordLen),A
    LD HL,CpuNames
    CALL FindWord
    JR NZ,.badCpu
    LD A,L
    LD (CpuArch),A
    CP 2
    RET Z
    XOR A
    LD (AdlMode),A
    RET
.badCpu:
    LD HL,MsgOperands
    JP Error

CpuNames:
    DB 3,"Z80"
    DW 0
    DB 4,"Z180"
    DW 1
    DB 7,"HD64180"
    DW 1
    DB 4,"EZ80"
    DW 2
    DB 0

DoAssume:
    LD A,(CpuArch)
    CP 2
    JR NZ,.needEz80
    LD HL,(ArgPtr)
    LD DE,WordBuf
    LD B,0
.asLoop:
    LD A,(HL)
    OR A
    JR Z,.asEnd
    CALL IsSpace
    JR Z,.asSkip
    CALL Upper
    LD (DE),A
    INC DE
    INC B
    LD A,B
    CP 16
    JR NC,.badAssume
.asSkip:
    INC HL
    JR .asLoop
.asEnd:
    XOR A
    LD (DE),A
    LD A,B
    CP 5
    JR NZ,.badAssume
    LD HL,WordBuf
    LD DE,WordAdlEq
    LD B,4
.asCmp:
    LD A,(DE)
    CP (HL)
    JR NZ,.badAssume
    INC HL
    INC DE
    DJNZ .asCmp
    LD A,(HL)
    CP '1'
    JR Z,.adlOn
    CP '0'
    JR NZ,.badAssume
    XOR A
    LD (AdlMode),A
    RET
.adlOn:
    LD A,1
    LD (AdlMode),A
    RET
.needEz80:
    LD HL,MsgAssumeCpu
    JP Error
.badAssume:
    LD HL,MsgAssumeArg
    JP Error

WordAdlEq:  DB "ADL="

; ---------------------------------------------------------------------------
; The output: the bytes in rising order of address, straight to the file.
; ---------------------------------------------------------------------------
; Emit: the byte in A at the place counter, which moves on by one.
Emit:
    LD C,A
    LD A,(Pass)
    OR A
    JR Z,.count
    LD A,C
    CALL OutByte
.count:
    LD HL,(Physical)
    INC HL
    LD (Physical),HL
    LD A,H
    OR L
    JR NZ,.incLog
    LD HL,(Physical+2)
    INC HL
    LD (Physical+2),HL
.incLog:
    LD HL,(Logical)
    INC HL
    LD (Logical),HL
    LD A,H
    OR L
    RET NZ
    LD HL,(Logical+2)
    INC HL
    LD (Logical+2),HL
    RET

OutByte:
    LD C,A
    LD A,(IsSideUnit)
    OR A
    JR Z,.notSide
    LD HL,(OutPtr)
    LD (HL),C
    INC HL
    LD (OutPtr),HL
    LD HL,(OutCount)
    INC HL
    LD (OutCount),HL
    RET
.notSide:
    LD A,(Patching)
    OR A
    JP NZ,.patchByte
    LD A,(OutStarted)
    OR A
    JR NZ,.started
    INC A
    LD (OutStarted),A
    LD HL,(Physical)      ; the file begins at the first byte placed
    LD (OutAddr),HL
    LD (OutAddr0),HL
    LD HL,(Physical+2)
    LD (OutAddr+2),HL
    LD (OutAddr0+2),HL
.started:
    LD HL,(Physical)
    LD DE,(OutAddr)
    OR A
    SBC HL,DE
    PUSH HL
    LD HL,(Physical+2)
    LD DE,(OutAddr+2)
    SBC HL,DE
    POP DE
    JR C,.back
    LD A,H
    OR L
    OR D
    OR E
    JR Z,.put
    PUSH BC               ; a gap: 0xFF up to the place counter, as the host fills it
    LD C,0xFF
    CALL .write
    POP BC
    JR .started
.back:
    LD HL,MsgBackwards
    JP Error
.put:
.write:
    LD A,(HasPagedRam)
    OR A
    JP NZ,.pagedWrite
    LD A,(OutIdx)
    LD E,A
    LD D,0
    LD HL,OutBuf
    ADD HL,DE
    LD (HL),C
    INC A
    LD (OutIdx),A
    LD HL,(OutAddr)
    INC HL
    LD (OutAddr),HL
    LD A,H
    OR L
    JR NZ,.incCnt
    LD HL,(OutAddr+2)
    INC HL
    LD (OutAddr+2),HL
.incCnt:
    LD HL,(OutCount)
    INC HL
    LD (OutCount),HL
    LD A,(OutIdx)
    CP 128
    RET NZ
    JP OutFlush
; With paged RAM the byte goes to the output's place in the store. That place
; is the output's own address (OutAddr), which is the place counter for a
; byte of the program and lags behind it while a gap is being filled.
.pagedWrite:
    LD HL,(OutAddr)
    LD DE,(OutAddr0)
    OR A
    SBC HL,DE
    PUSH HL
    CALL MapOutOffset
    LD A,C
    LD (DE),A
    CALL UnmapOut
    POP HL
    INC HL
    LD (OutCount),HL
    LD HL,(OutAddr)
    INC HL
    LD (OutAddr),HL
    LD A,H
    OR L
    RET NZ
    LD HL,(OutAddr+2)
    INC HL
    LD (OutAddr+2),HL
    RET
.patchByte:
    LD A,(HasPagedRam)
    OR A
    JR Z,.unpagedPatch
    LD HL,(Physical)
    LD DE,(OutAddr0)
    OR A
    SBC HL,DE
    PUSH HL
    LD HL,(Physical+2)
    LD DE,(OutAddr0+2)
    SBC HL,DE
    JR C,.patchErrPop
    LD A,H
    OR L
    POP HL
    JR NZ,.patchErr
    PUSH HL
    LD DE,(OutCount)
    EX DE,HL
    OR A
    SBC HL,DE
    POP HL
    JR Z,.patchErr
    JR C,.patchErr
    PUSH HL
    CALL MapOutOffset
    LD A,C
    LD (DE),A
    CALL UnmapOut
    POP HL
    RET
.patchErrPop:
    POP HL
.patchErr:
    LD HL,MsgPatchOutside
    JP Error
.unpagedPatch:
    LD HL,(OutAddr)
    LD DE,(Physical)
    OR A
    SBC HL,DE
    PUSH HL
    LD HL,(OutAddr+2)
    LD DE,(Physical+2)
    SBC HL,DE
    JR C,.patchErrPop
    LD A,H
    OR L
    POP HL
    JR NZ,.patchErr
    LD A,H
    OR L
    JR Z,.patchErr
    LD A,H
    OR A
    JR NZ,.patchErr
    LD A,(OutIdx)
    CP L
    JR C,.patchErr
    SUB L
    LD E,A
    LD D,0
    LD HL,OutBuf
    ADD HL,DE
    LD (HL),C
    RET
OutFlush:
    LD A,(StartUser)
    CALL SetUser
    LD DE,OutBuf
    LD C,26
    CALL BDOS
    LD DE,OutFcb
    LD C,21
    CALL BDOS
    OR A
    JR NZ,.full
    LD (OutIdx),A
    RET
.full:
    LD HL,MsgDiskFull
    JP Error

OutOpen:
    LD A,(StartUser)
    CALL SetUser
    LD HL,OutFcb+12
    LD B,24
.zero:
    LD (HL),0
    INC HL
    DJNZ .zero
    LD DE,OutFcb
    LD C,19
    CALL BDOS
    LD DE,OutFcb
    LD C,22
    CALL BDOS
    INC A
    JR Z,.failed
    LD (OutIsOpen),A
    XOR A
    LD (OutIdx),A
    LD (OutStarted),A
    LD HL,0
    LD (OutCount),HL
    RET
.failed:
    LD HL,MsgNoOutput
    JP Error

OutClose:
    LD A,(IsSideUnit)
    OR A
    RET NZ
    LD A,(HasPagedRam)
    OR A
    JR NZ,.pagedClose
    LD A,(OutIdx)
    OR A
    JR Z,.close
.pad:
    LD E,A                ; the last record is filled with zeros
    LD D,0
    LD HL,OutBuf
    ADD HL,DE
    LD (HL),0
    INC A
    CP 128
    JR NZ,.pad
    CALL OutFlush
.close:
    LD A,(StartUser)
    CALL SetUser
    LD DE,OutFcb
    LD C,16
    JP BDOS
.pagedClose:
    LD A,(OutStarted)
    OR A
    JR Z,.close
    LD HL,0
    LD (FlushOffset),HL
.flushLoop:
    LD HL,(FlushOffset)
    LD DE,(OutCount)
    OR A
    SBC HL,DE
    JR NC,.close
    LD B,128
    LD DE,OutBuf
.flushSector:
    PUSH BC
    PUSH DE
    LD HL,(FlushOffset)
    LD DE,(OutCount)
    OR A
    SBC HL,DE
    JR NC,.flushPad
    LD HL,(FlushOffset)
    CALL MapOutOffset
    LD A,(DE)
    CALL UnmapOut
    POP DE
    POP BC
    LD (DE),A
    INC DE
    LD HL,(FlushOffset)
    INC HL
    LD (FlushOffset),HL
    DJNZ .flushSector
    JR .writeSector
.flushPad:
    POP DE
    POP BC
.padRest:                         ; the last record's rest is zeros (the loop must not pop again)
    XOR A
    LD (DE),A
    INC DE
    DJNZ .padRest
.writeSector:
    CALL OutFlush
    JR .flushLoop

MapOutOffset:
    PUSH BC
    PUSH AF
    CALL PageEnter
    LD A,H
    RLCA
    RLCA
    AND 3
    ADD A,HcasmOutPage&0xFF
    LD BC,0x7EFD
    OUT (C),A
    LD B,0x7D
    LD A,HcasmOutPage/256
    OUT (C),A
    LD B,0x7C
    LD A,1
    OUT (C),A
    LD A,H
    AND 0x3F
    OR 0x80
    LD D,A
    LD E,L
    POP AF
    POP BC
    RET

UnmapOut:
    PUSH BC
    PUSH AF
    CALL PageLeave
    POP AF
    POP BC
    RET

; ---------------------------------------------------------------------------
; Messages and errors
; ---------------------------------------------------------------------------
; PrintZ: the zero-terminated text at DE.
PrintZ:
    LD A,(DE)
    OR A
    RET Z
    PUSH DE
    LD E,A
    LD C,2
    CALL BDOS
    POP DE
    INC DE
    JR PrintZ

; PrintDec: HL in decimal.
PrintDec:
    LD DE,DecBuf+5
    XOR A
    LD (DE),A
.digit:
    LD BC,10
    CALL Div16
    LD A,C
    ADD A,'0'
    DEC DE
    LD (DE),A
    LD A,H
    OR L
    JR NZ,.digit
    JP PrintZ
; Div16: HL / BC -> HL quotient, BC remainder (BC small). Keeps DE.
Div16:
    PUSH DE
    LD DE,0
    LD A,16
.bit:
    ADD HL,HL
    RL E
    RL D
    PUSH HL
    LD H,D
    LD L,E
    OR A
    SBC HL,BC
    JR C,.less
    LD D,H
    LD E,L
    POP HL
    INC L
    JR .next
.less:
    POP HL
.next:
    DEC A
    JR NZ,.bit
    LD B,D
    LD C,E
    POP DE
    RET

; Error: prints NAME.TYP(line): the zero-terminated message at HL, removes
; the output file and ends.
Error:
    LD A,(IsSideUnit)
    OR A
    JP NZ,.sideError
    PUSH HL
    LD HL,CurFcb+1
    LD B,8
    CALL .name
    LD E,'.'
    LD C,2
    CALL BDOS
    LD HL,CurFcb+9
    LD B,3
    CALL .name
    LD E,'('
    LD C,2
    CALL BDOS
    LD HL,(LineNo)
    CALL PrintDec
    LD DE,MsgErrMid
    CALL PrintZ
    POP DE
    CALL PrintZ
    LD DE,MsgCrLf
    CALL PrintZ
    LD A,(OutIsOpen)
    OR A
    JR Z,.leave
    LD A,(StartUser)
    CALL SetUser
    LD DE,OutFcb
    LD C,16
    CALL BDOS
    LD DE,OutFcb
    LD C,19
    CALL BDOS
.leave:
    LD A,(MultiSourceMode)
    OR A
    JP NZ,MainFileErrorReturn
    JP Exit
.sideError:
    LD A,2
    LD (0x0007),A
    LD DE,(LineNo)
    LD (0x0010),DE
    EX DE,HL
    LD HL,0x0012
    LD B,45
.errCopy:
    LD A,(DE)
    LD (HL),A
    OR A
    JR Z,.errHalt
    INC DE
    INC HL
    DJNZ .errCopy
    XOR A
    LD (HL),A
.errHalt:
    HALT
.name:
    LD A,(HL)
    CP ' '
    JR Z,.skip
    PUSH HL
    PUSH BC
    LD E,A
    LD C,2
    CALL BDOS
    POP BC
    POP HL
.skip:
    INC HL
    DJNZ .name
    RET

ErrNoSource:
    LD DE,MsgNoSource
    CALL PrintZ
    JP Exit

INCLUDE "hcasm.sym.inc"
INCLUDE "hcasm.expr.inc"
INCLUDE "hcasm.ins.inc"
INCLUDE "hcasm.mac.inc"
INCLUDE "hcasm.lib.inc"

; ---------------------------------------------------------------------------
; Tables and texts
; ---------------------------------------------------------------------------
WordEqu:    DB 3,"EQU"
WordMacro:  DB 5,"MACRO"
TypeAsm:    DB "ASM"
; SetOutType: the output's type: .COM, .SZ for a side process, or .EZ8 for eZ80.
SetOutType:
    LD HL,TypeCom
    LD A,(OutSz)
    OR A
    JR NZ,.useSz
    LD A,(OutEz8)
    OR A
    JR Z,SetOutTypeCopy
    LD HL,TypeEz8
    JR SetOutTypeCopy
.useSz:
    LD HL,TypeSz
SetOutTypeCopy:
    LD DE,OutFcb+9
    LD BC,3
    LDIR
    RET
TypeCom:    DB "COM"
TypeSz:     DB "SZ "
TypeEz8:    DB "EZ8"
OutSz:      DB 0
OutEz8:     DB 0

Conditionals:
    DB 2,"IF"
    DW DoIf
    DB 4,"ELSE"
    DW DoElse
    DB 5,"ENDIF"
    DW DoEndif
    DB 0

Directives:
    DB 3,"ORG"
    DW DoOrg
    DB 3,"EQU"
    DW DoEqu
    DB 1,"="
    DW DoEqu
    DB 2,"DB"
    DW DoDb
    DB 4,"DEFB"
    DW DoDb
    DB 4,"BYTE"
    DW DoDb
    DB 2,"DM"
    DW DoDb
    DB 4,"DEFM"
    DW DoDb
    DB 2,"DW"
    DW DoDw
    DB 4,"DEFW"
    DW DoDw
    DB 4,"WORD"
    DW DoDw
    DB 2,"DS"
    DW DoDs
    DB 4,"DEFS"
    DW DoDs
    DB 5,"BLOCK"
    DW DoDs
    DB 6,"ASSERT"
    DW DoAssert
    DB 7,"INCLUDE"
    DW DoInclude
    DB 6,"INCBIN"
    DW Unsupported
    DB 5,"MACRO"
    DW Unsupported
    DB 4,"ENDM"
    DW Unsupported
    DB 4,"REPT"
    DW Unsupported
    DB 4,"ENDR"
    DW Unsupported
    DB 5,"PHASE"
    DW DoPhase
    DB 7,"DEPHASE"
    DW DoDephase
    DB 6,"OUTPUT"
    DW Unsupported
    DB 7,"SAVEBIN"
    DW Unsupported
    DB 5,"PATCH"
    DW DoPatch
    DB 8,"ENDPATCH"
    DW DoEndPatch
    DB 3,"CPU"
    DW DoCpu
    DB 2,"DL"
    DW DoDl
    DB 4,"DW24"
    DW DoDl
    DB 4,"DEFL"
    DW DoDl
    DB 6,"ASSUME"
    DW DoAssume
    DB 7,".ASSUME"
    DW DoAssume
    DB 0

MsgUsage:       DB "HCASM NAME [V1|V2]   assembles NAME.ASM to NAME.COM",13,10
                DB "V1, V2: for the original or the extended HC2000 (in the source",13,10
                DB "library V2 unless V1 is said)",13,10,0
MsgDone:        DB "HCASM: ",0
MsgBytes:       DB " bytes",13,10,0
MsgErrMid:      DB "): ",0
MsgCrLf:        DB 13,10,0
MsgNoAnswer:    DB "HCASM: the X5 did not answer.",13,10,0
MsgNoSource:    DB "HCASM: the source file is not there",13,10,0
MsgNoOutput:    DB "The output file cannot be made.",0
MsgDiskFull:    DB "The disk is full.",0
MsgLineLong:    DB "The line is longer than 2304 characters.",0
MsgUnclosedIf:  DB "Unclosed IF block.",0
MsgIfDeep:      DB "IF blocks are nested deeper than 16.",0
MsgElseTwice:   DB "Duplicate ELSE.",0
MsgNoIf:        DB "ELSE or ENDIF without IF.",0
MsgUnclosed:    DB "Unclosed string or parentheses.",0
MsgEmptyOperand: DB "Empty operand.",0
MsgOperands:    DB "Wrong number of operands.",0
MsgAddress:     DB "Address outside 0..65535.",0
MsgAddress24:   DB "Address outside 0..16777215.",0
MsgAssumeCpu:   DB "ASSUME ADL requires CPU EZ80.",0
MsgAssumeArg:   DB "ASSUME expects ADL=0 or ADL=1.",0
MsgNeedsLabel:  DB "EQU requires a label.",0
MsgString:      DB "Expected a double quoted string.",0
MsgNoData:      DB "The directive requires data.",0
MsgByteRange:   DB "Byte operand outside -128..255.",0
MsgDsOperands:  DB "DS expects count[,fill].",0
MsgReserve:     DB "Reserve count outside 0..65536.",0
MsgAssert:      DB "Assertion failed.",0
MsgPhaseDeep:   DB "PHASE is nested deeper than 8.",0
MsgNoPhase:     DB "DEPHASE without PHASE.",0
MsgIncDeep:     DB "INCLUDE and macros are nested deeper than 6.",0
MsgIncSyntax:   DB "INCLUDE expects a quoted path.",0
MsgIncMissing:  DB "The included file is not there.",0
MsgIncName:     DB "The included file's name is longer than 8.3: not in HCASM yet.",0
MsgUnsupported: DB "This directive is not in HCASM yet.",0
MsgBackwards:   DB "The place counter went back: not in HCASM yet.",0
MsgNoTemp:      DB "Temporary labels are not in HCASM yet.",0
MsgPatchUnclosed: DB "Unclosed PATCH block.",0
MsgPatchInside:   DB "Duplicate or nested PATCH.",0
MsgPatchOutside:  DB "PATCH outside existing output.",0
MsgEndWithout:    DB "ENDPATCH without PATCH.",0
WordInclude:      DB "INCLUDE"
MsgSideUnit:      DB "side unit ",0
MsgMainZ80:       DB "main Z80",13,10,0
MsgColonSpace:    DB ": ",0

INCLUDE "hcasm.optab.inc"

HcasmCodeEnd:

; ---------------------------------------------------------------------------
; Variables
; ---------------------------------------------------------------------------
ActiveUnit:     DB 0
CurFileIdx:     DB 0
FileCount:      DB 0
NextSideUnit:   DB 0
HasSideUnits:   DB 0
MultiSourceMode: DB 0
SavedMainSp:    DW 0
SrcLoadPtr:     DW 0
SrcLoadLen:     DW 0
StreamBytesLeft: DW 0
ClearByte:      DB 0
DummyZero:      DB 0
SideHeaderBuf:  DS 64,0
MemFrame:       DS 8,0
RpcPayloadPtr:  DW 0
RpcRequest:     DS 40,0
RpcResponse:    DS 114,0
FileUnits:      DS 32,0
FilesTable:     DS 32*36,0
Pass:       DB 0          ; 0 the first pass, 1 the second
MemTop:     DW 0
Physical:   DS 4,0        ; where the next byte goes
Logical:    DS 4,0        ; the address labels get there
LineLogical: DS 4,0
PhaseOffset: DS 4,0
PhaseDepth: DB 0
PhaseStack: DS PhaseMax*4,0
CpuArch:    DB 0
AdlMode:    DB 0
Active:     DB 1          ; 0 inside an IF whose condition is false
CondDepth:  DB 0
CondStack:  DS CondMax,0
Patching:   DB 0
OutAddr0:   DS 4,0
FlushOffset: DW 0
IsSideUnit: DB 0
SrcPtr:     DW 0
SrcStart:   DW 0
SrcEnd:     DW 0
OutPtr:     DW 0
LabelPtr:   DW 0
LabelLen:   DB 0
NamePtr:    DW 0
NameLen:    DB 0
AfterName:  DW 0
TextPtr:    DW 0
ArgPtr:     DW 0
ArgComma:   DB 0
OpLen:      DB 0
OpBuf:      DS 32,0
WordLen:    DB 0
WordBuf:    DS 32,0
Count:      DS 3,0
Fill:       DB 0
OutStarted: DB 0
OutIsOpen:  DB 0
OutIdx:     DB 0
OutAddr:    DS 4,0
OutCount:   DW 0
DecBuf:     DS 6,0
SrcFcb:     DS 36,0       ; the source named on the command line
OutFcb:     DS 36,0
; The file being read. The whole block is put aside while a file it includes
; is read, and put back at that file's end.
CurFcb:     DS 36,0
SrcBuf:     DS 128,0
CurRecord:  DW 0          ; the record in SrcBuf, counted from 0
BufPos:     DB 128
LineNo:     DW 0
CurUser:    DB 0          ; its folder (user area)
MacEntry:   DW 0          ; the macro whose body is being read, or 0
CurPath:    DS PathMax,0  ; its path in the repository, when the library's map has it
CurEnd:
CurSize     EQU CurEnd-CurFcb
IncDepth:   DB 0
IncLeaf:    DW 0
IncFound:   DB 0
IncStack:   DS IncMax*CurSize,0
ArgsArea:   DS IncMax*256,0
OutBuf:     DS 128,0
HcasmEnd:
; What follows is not in the file. The stack comes first: with paged RAM the
; symbols and the output are reached through the window at 0x8000-0xBFFF,
; and while a page is mapped there nothing of the program's own may be
; needed from that range. The stack must be below it (a return address read
; from a mapped page is anybody's); the line and operand buffers and the
; heap may reach into it, they are not touched while a page is mapped.
StackArea   EQU HcasmEnd
StackTop    EQU StackArea+512
    ASSERT StackTop <= 0x8000
LineBuf     EQU StackTop
Operand1    EQU LineBuf+LineMax+2
Operand2    EQU Operand1+LineMax+2
Operand3    EQU Operand2+256
HeapStart   EQU Operand3+LineMax+2
