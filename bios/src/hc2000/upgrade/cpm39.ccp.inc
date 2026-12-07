; ===========================================================================
; cpm39.ccp.inc -- what CP/M 3.9's shell does as CP/M 3's CCP (hc2000-cpm39)
;
; What it is:  CP/M 3.9's shell is CP/M 2.9's folder shell run as CP/M 3's
;              transient CCP: CCP.COM on C:, which the BOOT block loads to
;              0100h at every boot and warm boot. As DRI's CCP.COM does, it
;              starts with DRI's program LOADER (the RSX image at
;              0100h-0419h, taken from DRI's CCP.COM) and the CCP follows at
;              041Ah. This part is what CP/M 3 asks of a CCP, after DRI's
;              CCP3.ASM (start, scbinit, rsxck, xcom): the loader moved under
;              the BDOS once, the SCB's console and BDOS settings, the RSXs a
;              program left that ask to go, the user and drive the CCP keeps
;              in the SCB, a chained command (BDOS 47), a cold start told
;              from a warm one, and a program started the way the loader
;              expects:
;              its FCB under the loader's page, 0000h and 0100h on the stack,
;              BDOS 59.
; Interface:   Cpm3CcpInit: the CCP's first steps (C = user * 16 + drive
;              back). Cpm3NextLine: a chained command for the first prompt.
;              Cpm3Launch:
;              DE = the program's opened FCB, its tail and default FCBs
;              published: loads and starts it; never returns.
; Provenance:  house code (hc2000-emu), after DRI's CCP3.ASM (1982).
; ===========================================================================

; DRI's LOADER (CCP.COM 0100h-0419h, CCP3ORG.ASM's equates).
LdrFixchain1    EQU 0x01EB
LdrRsxChain     EQU 0x0200
LdrReloc        EQU 0x02CA
LdrCalcdest     EQU 0x030F
LdrScbaddr      EQU 0x038D
LdrBanked       EQU 0x038F
LdrRsxEnd       EQU 0x0394
LdrRsxStart     EQU 0x0100
Cpm3CcpOrigin   EQU 0x041A

; SCB offsets in its page (CCP3.ASM).
ScbPage         EQU 0x9C
ScbBdosBase     EQU ScbPage-0x04
ScbBdosVersion  EQU ScbPage+0x05
ScbProgRet      EQU ScbPage+0x10
ScbCcpDrv       EQU ScbPage+0x13
ScbCcpUsr       EQU ScbPage+0x14
ScbCcpFlag1     EQU ScbPage+0x17
ScbCcpFlag2     EQU ScbPage+0x18
ScbCcpFlag3     EQU ScbPage+0x19
ScbConWidth     EQU ScbPage+0x1A
ScbConPage      EQU ScbPage+0x1C
ScbConMode      EQU ScbPage+0x33
ScbOutDelim     EQU ScbPage+0x37
ScbOlog         EQU ScbPage-0x0C
ScbSelDsk       EQU ScbPage+0x3E
ScbUsrCode      EQU ScbPage+0x44
ScbMultCnt      EQU ScbPage+0x4A
ScbTempDrv      EQU ScbPage+0x50
ScbComBase      EQU ScbPage+0x5D
ScbAddrOffset   EQU 0x3A        ; BDOS 49's offset of the SCB's own address
Cpm3Version     EQU 0x31
ChainFlag       EQU 0x80
ChainEnvFlag    EQU 0x40
RsxOnlySet      EQU 0x02
RsxOnlyClear    EQU 0xFD
ColdBootFlag    EQU 0x01        ; ccpflag3: the CCP ran since the cold boot
DiskResetFlag   EQU 0x20        ; ccpflag2: ^C at the prompt asks for a disk reset
; ccpflag2 bits 7 and 5 (CCP3.ASM's ccp10): the CCP is at its prompt. GET's, PUT's
; and SUBMIT's RSXs tell the CCP's console calls from a program's by them.
CcpCallingFlags EQU 0xA0

; Cpm3CcpInit: what CCP3.ASM's start does before its first prompt. Returns C =
; user * 16 + drive for the folder shell; Cpm3Pending when a command chained
; by BDOS 47 runs first; Cpm3Cold on the first start after a cold boot.
Cpm3CcpInit:
    LD DE,Cpm3ScbAdd
    LD C,49
    CALL 5
    LD (Cpm3ScbAddr),HL
    LD (LdrScbaddr),HL
    LD L,ScbComBase+1
    LD A,(HL)
    LD (LdrBanked),A
    LD L,ScbBdosBase+1
    LD A,(HL)
    LD (Cpm3RealDos),A
; The loader under the BDOS, unless it is there already ((0006) is not the
; real BDOS's page then).
    LD A,(7)
    SUB (HL)
    JR NZ,Cpm3ResetAlloc
    LD BC,LdrRsxEnd-LdrRsxStart
    CALL LdrCalcdest
    LD H,E
    LD L,E
    CALL LdrReloc
    LD HL,(6)
    LD L,E
    LD BC,6
    CALL Cpm3Move
    LD E,0x0B               ; the next field's high byte in the loader
    CALL LdrFixchain1
Cpm3ResetAlloc:
    LD C,98
    CALL 5
; The SCB: page mode, '$' ends BDOS 9's text, one record a multisector call,
; errors returned, ^C status, version 3.1.
    LD HL,(Cpm3ScbAddr)
    LD L,ScbOutDelim
    LD (HL),'$'
    LD L,ScbMultCnt
    LD (HL),1
    INC HL
    LD (HL),0
    LD L,ScbConMode
    LD (HL),1
    INC HL
    LD (HL),0
    LD L,ScbBdosVersion
    LD (HL),Cpm3Version
; ^C at the prompt last time: reset the disks.
    LD L,ScbCcpFlag2
    LD A,(HL)
    AND DiskResetFlag
    JR Z,Cpm3RsxCheck
    LD C,13
    CALL 5
; The RSXs a program left that ask to go (their remove flag), unless only an
; RSX was loaded.
Cpm3RsxCheck:
    LD HL,(Cpm3ScbAddr)
    LD L,ScbCcpFlag1
    LD A,(HL)
    AND RsxOnlySet
    CALL Z,LdrRsxChain
    LD HL,(Cpm3ScbAddr)
    LD L,ScbCcpFlag1
    LD A,(HL)
    AND RsxOnlyClear
    LD (HL),A
; The first start after a cold boot (ccpflag3): the CCP's drive is C:, the
; system's own (A: and B: are not this system's drives), user 0.
    LD L,ScbCcpFlag3
    LD A,(HL)
    AND ColdBootFlag
    JR NZ,Cpm3Warm
    LD A,(HL)
    OR ColdBootFlag
    LD (HL),A
    LD A,1
    LD (Cpm3Cold),A
    LD L,ScbCcpDrv
    LD (HL),2
    INC HL
    LD (HL),0
Cpm3Warm:
    LD L,ScbCcpFlag1
    LD A,(HL)
; The user and drive the CCP keeps in the SCB, for the BDOS and the shell.
    AND ChainEnvFlag
    LD L,ScbUsrCode
    LD A,(HL)
    JR NZ,Cpm3KeepUser
    LD L,ScbCcpUsr
    LD A,(HL)
    LD L,ScbUsrCode
    LD (HL),A
Cpm3KeepUser:
    RLCA
    RLCA
    RLCA
    RLCA
    LD C,A
    LD L,ScbCcpDrv
    LD A,(HL)
    LD L,ScbSelDsk
    LD (HL),A
    OR C
    LD C,A
    LD (4),A
; A chained command (BDOS 47 left it at 0080h, ended with a 0): the shell's
; first line (Cpm3NextLine).
    LD L,ScbCcpFlag1
    LD A,(HL)
    AND ChainFlag
    RET Z
    LD A,(HL)
    AND ~ChainFlag & 0xFF
    LD (HL),A
    PUSH BC
    LD HL,0x0080
    LD DE,Cpm3Chained
    LD BC,127
    LDIR
    XOR A
    LD (DE),A
    POP BC
    LD A,1
    LD (Cpm3Pending),A
    RET

; Cpm3CcpActive: the CCP is at its prompt (CCP3's setccpflg, before each
; prompt): ccpflag2's CcpCallingFlags on. The folder shell's FolderPublish
; calls it under FolderCpm3, at its start and at each prompt; Cpm3Launch turns
; them off. Clobbers A and HL.
Cpm3CcpActive:
    LD HL,(Cpm3ScbAddr)
    LD L,ScbCcpFlag2
    LD A,(HL)
    OR CcpCallingFlags
    LD (HL),A
    RET

; Cpm3NextLine: the folder shell's batch line (folders.ccp-folders.inc,
; FolderBatchLine): a chained command once, into CcpInput and echoed after the
; prompt; Z then, else NZ.
Cpm3NextLine:
    LD A,(Cpm3Pending)
    OR A
    JR NZ,Cpm3NextTake
    INC A
    RET
Cpm3NextTake:
    XOR A
    LD (Cpm3Pending),A
    LD HL,Cpm3Chained
    LD DE,CcpInput+2
    LD B,0
Cpm3NextChar:
    LD A,(HL)
    OR A
    JR Z,Cpm3NextEnd
    LD (DE),A
    PUSH BC
    PUSH DE
    PUSH HL
    LD E,A
    LD C,2
    CALL 5
    POP HL
    POP DE
    POP BC
    INC HL
    INC DE
    INC B
    LD A,B
    CP 126
    JR C,Cpm3NextChar
Cpm3NextEnd:
    LD A,B
    LD (CcpInput+1),A
    XOR A
    RET

; Cpm3Launch: DE = the program's opened FCB; the shell has published its tail
; and default FCBs and gone back to the person's folder. As CCP3's xcom: the
; FCB goes to the loader's stack (offset C0h of the page under the real BDOS's
; page), with the load address 0100h in its random record; the command's
; drive at 0050h; 0000h and 0100h on a stack under that page; console mode,
; the removable media vectors and the program's return code cleared; then BDOS
; 59, through the loader, loads the program over this CCP and returns into it.
Cpm3Launch:
; The program, not the CCP, calls the BDOS from here on (CCP3's resetccpflg):
; GET feeds it, PUT takes its output, SUBMIT keeps its lines for the shell.
    LD HL,(Cpm3ScbAddr)
    LD L,ScbCcpFlag2
    LD A,(HL)
    AND 0xFF-CcpCallingFlags
    LD (HL),A
; A COM with RSXs (GENCOM's: its first byte is a RET) is DRI's loader's to load;
; a plain one this shell loads itself, so the X4 card's glue (call 121) goes in
; once it is there. The first record shows which (into Cpm3First).
    PUSH DE
    LD DE,Cpm3First
    LD C,26
    CALL 5
    POP DE
    PUSH DE
    LD C,20
    CALL 5
    POP DE
    PUSH AF
    PUSH DE
    LD DE,0x0080
    LD C,26
    CALL 5
    POP DE
    POP AF
    OR A
    JR NZ,Cpm3LaunchDri           ; empty or unreadable: DRI's loader says so
    LD A,(Cpm3First)
    CP 0xC9
    JR Z,Cpm3LaunchDri
; The shell loads it itself only when DRI's loader is the lowest RSX (with
; another RSX under it, CP/NET's say, DRI's loader loads plain COMs too) and the
; file fits under the top loader (else DRI's loader takes it, or refuses it
; with its own message).
    CALL Cpm3LoaderAlone
    JR NZ,Cpm3LaunchDri
    PUSH DE
    LD C,35
    CALL 5
    POP DE
    LD HL,33
    ADD HL,DE
    LD A,(HL)
    INC HL
    LD H,(HL)
    LD L,A
    LD BC,-((Cpm3TopAt-0x0100)/128+1)
    ADD HL,BC
    JP NC,Cpm3LaunchPlain
Cpm3LaunchDri:
; Back to the file's first record for DRI's loader.
    LD HL,32
    ADD HL,DE
    LD (HL),0
    LD A,(Cpm3RealDos)
    DEC A
    LD H,A
    LD L,0xC0
    EX DE,HL
    PUSH DE
    LD BC,36
    LDIR
    POP DE
    LD HL,33
    ADD HL,DE
    LD (HL),0x00
    INC HL
    LD (HL),0x01
    LD A,(DE)
    LD (0x0050),A
    LD A,(Cpm3RealDos)
    LD H,A
    LD L,0
    LD SP,HL
    LD HL,0
    PUSH HL                 ; a program's RET warm-boots
    INC H
    PUSH HL                 ; the loader returns to 0100h
    XOR A
    LD (0x007C),A
    LD HL,(Cpm3ScbAddr)
    LD L,ScbConMode
    LD (HL),A
    LD L,ScbOlog
    LD (HL),A
    INC HL
    LD (HL),A
    INC HL
    LD (HL),A
    INC HL
    LD (HL),A
    LD L,ScbProgRet
    LD (HL),A
    INC HL
    LD (HL),A
    LD C,59
    JP 5

; Cpm3LoaderAlone: Z when the lowest RSX is DRI's loader, with nothing under
; it (its prev field's page 0). Clobbers A, B and HL.
Cpm3LoaderAlone:
    LD HL,(6)
    LD L,0x10
    PUSH DE
    LD DE,Cpm3LoaderName
    LD B,6
Cpm3LoaderAloneName:
    LD A,(DE)
    CP (HL)
    JR NZ,Cpm3LoaderAloneEnd
    INC HL
    INC DE
    DJNZ Cpm3LoaderAloneName
    LD L,0x0D
    LD A,(HL)
    OR A
Cpm3LoaderAloneEnd:
    POP DE
    RET
Cpm3LoaderName: DB "LOADER"

; Cpm3LaunchPlain: DE = the FCB, its first record read into Cpm3First, the
; file small enough. DRI's loader leaves the chain first, as it does itself
; after loading a plain COM ((0006) and @MXTPA to the next entry), so its
; pages are free and the BDOS is reached without it; then the top loader
; (run from the TPA's top: it overwrites this shell) and the FCB go to
; Cpm3TopAt and it starts there.
Cpm3LaunchPlain:
    LD HL,(6)
    LD L,0x0B
    LD A,(HL)
    DEC L
    LD L,(HL)
    LD H,A
    LD (6),HL
    LD (Cpm3Mxtpa+2),HL
    PUSH DE
    LD DE,Cpm3Mxtpa
    LD C,49
    CALL 5
    POP HL
    LD DE,Cpm3TopFcb-Cpm3TopAt+Cpm3TopImage
    LD BC,36
    LDIR
    LD HL,Cpm3TopImage
    LD DE,Cpm3TopAt
    LD BC,Cpm3TopEnd-Cpm3TopAt
    LDIR
    JP Cpm3TopAt
Cpm3Mxtpa: DB 0x62,0xFE,0,0

; The top loader: the first record to 0100h, the rest after it; the default
; DMA back; then the program, with SP at (0006) and 0000h pushed, so its RET
; warm-boots. When the program ends under the X4 card's glue (X4TpAt), the
; start goes through Cpm3Launch121 there first: call 121 (the glue for Turbo
; Pascal's and MBASIC's runtimes; the program is at 0100h now), run from under
; the glue, which may overwrite this loader.
Cpm3TopImage:
PHASE Cpm3TopAt
    LD SP,Cpm3TopStack
    LD HL,Cpm3First
    LD DE,0x0100
    LD BC,128
    LDIR
    LD HL,0x0180
Cpm3TopNext:
    LD (Cpm3TopDma),HL
    LD DE,Cpm3TopAt-127
    OR A
    SBC HL,DE
    LD DE,(Cpm3TopDma)
    JR C,Cpm3TopRoom
    LD DE,0x0080                  ; at the top: the file must end here (its size was checked)
Cpm3TopRoom:
    LD C,26
    CALL 5
    LD DE,Cpm3TopFcb
    LD C,20
    CALL 5
    OR A
    JR NZ,Cpm3TopRead
    LD HL,(Cpm3TopDma)
    LD DE,Cpm3TopAt-127
    SBC HL,DE                     ; (carry clear from OR A)
    JP NC,0                       ; a record past the top: cannot happen
    LD HL,(Cpm3TopDma)
    LD DE,128
    ADD HL,DE
    JR Cpm3TopNext
Cpm3TopRead:
    DEC A
    JP NZ,0                       ; a read error: back to the shell
    LD DE,0x0080
    LD C,26
    CALL 5
    LD HL,(Cpm3TopDma)
    LD DE,Cpm3Launch121
    OR A
    SBC HL,DE
    JR NC,Cpm3TopStart
    LD HL,Cpm3TopLaunch121
    LD BC,Cpm3TopLaunch121End-Cpm3TopLaunch121
    LDIR
    JP Cpm3Launch121
Cpm3TopStart:
    LD HL,(6)
    LD SP,HL
    LD HL,0
    PUSH HL
    JP 0x0100
Cpm3TopLaunch121:
    LD SP,Cpm3Launch121
    LD C,LoadFunction
    CALL 5
    LD HL,(6)
    LD SP,HL
    LD HL,0
    PUSH HL
    JP 0x0100
Cpm3TopLaunch121End:
Cpm3TopDma: DW 0
Cpm3TopFcb: DEFS 36,0
    DEFS 16,0
Cpm3TopStack:
Cpm3TopEnd:
DEPHASE
ASSERT Cpm3TopEnd <= TapeArea
; Where the start with call 121 runs: under the X4 card's glue, its stack under it.
Cpm3Launch121    EQU X4TpAt-(Cpm3TopLaunch121End-Cpm3TopLaunch121)

Cpm3Move:
    LD A,B
    OR C
    RET Z
    LDIR
    RET

Cpm3ScbAdd:      DB ScbAddrOffset,0
Cpm3ScbAddr:     DW 0
Cpm3RealDos:     DB 0
; The top loader's place: the TPA's last page, under the tape area (DRI's
; loader, which sits there while it is in the chain, is out of it by then).
Cpm3TopAt        EQU TapeArea-0x100
Cpm3First:       DEFS 128,0
Cpm3Cold:        DB 0
Cpm3Pending:     DB 0
Cpm3Chained:     DEFS 128,0
