; ===========================================================================
; ws.bdos.inc -- system v2: the BDOS from its page (hc2000-v2-system)
;
; What it is:  the boot hook's step that moves the full workstation's BDOS
;              into paged RAM (v2.layout.inc). At the first boot it reads
;              C:BDOS.SYS (user 0) through the supplied BDOS, record by
;              record, into page BdosPage, and sets its directory drive to C:
;              (the boot images' cold-boot drive patch). At every boot it then
;              copies the stub from the page to StubBase and points the BDOS
;              vector (0x0005) at it, so the TPA ends below the shell's resident
;              part. A warm boot finds the page already holding "BDOS2" and only
;              copies the stub. Without BDOS.SYS, or with a damaged one, nothing
;              changes, it says why, and the hook boots the classic CCP on the
;              supplied BDOS.
; Builds:      part of ws.boot.asm's boot payload (region R1).
; Interface:   WsBdosInstall: Z when the paged BDOS is in place, NZ when the
;              supplied one stays. Clobbers everything.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
WsBdosInstall:
    CALL WsBdosValid
    JR Z,WsBdosStub
    LD E,0
    LD C,32
    CALL 5
    LD DE,WsBdosFcb
    LD C,15
    CALL 5
    CP 0xFF
    JP Z,WsBdosMissing
    LD HL,BdosPageBase
    LD (WsBdosAt),HL
    LD B,BdosSysRecords
WsBdosRead:
    PUSH BC
    LD DE,0x0080
    LD C,26
    CALL 5
    LD DE,WsBdosFcb
    LD C,20
    CALL 5
    POP BC
    OR A
    JR NZ,WsBdosBad
    PUSH BC
    CALL WsBdosOpen
    LD HL,0x0080
    LD DE,(WsBdosAt)
    LD BC,128
    LDIR
    LD (WsBdosAt),DE
    CALL WsBdosClose
    POP BC
    DJNZ WsBdosRead
    LD DE,WsBdosFcb
    LD C,16
    CALL 5
    CALL WsBdosValid
    JR NZ,WsBdosBad
; C: is the directory drive of the new BDOS, as the cold-boot drive patch
; keeps it in the supplied one (its byte at BdosBase+0x033C, C842 there).
    CALL WsBdosOpen
    LD A,2
    LD (BdosBase+0x033C),A
    CALL WsBdosClose
WsBdosStub:
    CALL WsBdosOpen
    LD HL,StubImageAt
    LD DE,StubBase
    LD BC,StubLimit-StubBase
    LDIR
    CALL WsBdosClose
    LD HL,StubBase
    LD (6),HL
; CP/M 2.9 (hc2000-cpm-29): the BIOS's CONOUT through the stub's hook, which
; captures what a program hands the BIOS while a command's output is captured,
; and goes on to the switch's CONOUT.
    LD HL,WsConOutAt
    LD (StubConVectorAt),HL
    LD HL,StubConHookAt
    LD (0xD30D),HL
; Side processes (hc2000-side-processes): the program that set a process
; dispatcher is gone; their queue's interrupt is off until another sets one.
    LD BC,0x79FD
    LD A,11
    OUT (C),A
    XOR A
    RET
WsBdosBad:
    LD DE,WsBdosFcb
    LD C,16
    CALL 5
    LD DE,WsBdosDamaged
    JR WsBdosSay
WsBdosMissing:
    LD DE,WsBdosNone
WsBdosSay:
    LD C,9
    CALL 5
    OR 1
    RET

; WsBdosValid: Z when the page starts "BDOS2" and this version.
WsBdosValid:
    CALL WsBdosOpen
    LD HL,BdosPageBase
    LD DE,WsBdosSignature
    LD B,6
WsBdosValidNext:
    LD A,(DE)
    CP (HL)
    JR NZ,WsBdosValidDone
    INC HL
    INC DE
    DJNZ WsBdosValidNext
WsBdosValidDone:
    PUSH AF
    CALL WsBdosClose
    POP AF
    RET

; WsBdosOpen: the BDOS's page in the window, interrupts off; WsBdosClose: the
; window closed, interrupts on. Clobber A and BC.
WsBdosOpen:
    DI
    LD BC,0x7EFD
    LD A,BdosPage & 0xFF
    OUT (C),A
    LD B,0x7D
    LD A,BdosPage >> 8
    OUT (C),A
    LD B,0x7C
    LD A,1
    OUT (C),A
    RET
WsBdosClose:
    LD BC,0x7CFD
    XOR A
    OUT (C),A
    EI
    RET

WsBdosFcb: DB 3,"BDOS    SYS"
    DEFS 24,0
WsBdosAt: DW 0
WsBdosSignature: DB "BDOS2",BdosVersion
WsBdosNone: DB "C:BDOS.SYS MISSING: CLASSIC CP/M",13,10,'$'
WsBdosDamaged: DB "C:BDOS.SYS DAMAGED: CLASSIC CP/M",13,10,'$'
